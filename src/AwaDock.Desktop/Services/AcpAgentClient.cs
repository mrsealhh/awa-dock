using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;

namespace AwaDock.Desktop.Services;

/// <summary>ACP 远端返回 JSON-RPC error 时抛出的异常。</summary>
public sealed class AcpRemoteException : Exception
{
    public AcpRemoteException(int code, string message, string data = "") : base(Format(code, message, data))
    {
        Code = code;
        DataText = data;
    }

    public int Code { get; }
    public string DataText { get; }

    static string Format(int code, string message, string data) =>
        $"ACP error {code}: {message}" + (string.IsNullOrWhiteSpace(data) ? string.Empty : " (" + data + ")");
}

/// <summary>
/// 一条 ACP（Agent Client Protocol，JSON-RPC 2.0 over stdio）连接。
/// 负责进程生命周期、请求/响应配对、Agent 发起的请求（权限、fs 只读）与 session/update 分发。
/// </summary>
public sealed class AcpProcessClient : IAsyncDisposable
{
    sealed class RpcReply
    {
        public JsonElement Result;
        public int ErrorCode;
        public string ErrorMessage = string.Empty;
        public string ErrorData = string.Empty;
        public bool IsError => ErrorMessage.Length > 0 || ErrorCode != 0;
    }

    readonly Process _process;
    readonly StreamWriter _stdin;
    readonly StreamReader _stdout;
    readonly StreamReader _stderr;
    volatile Action<AgentEvent> _onEvent;
    readonly string _workspace;
    readonly string _rootPath;
    readonly object _writeLock = new();
    readonly ConcurrentDictionary<int, TaskCompletionSource<RpcReply>> _pending = new();
    readonly StringBuilder _stderrTail = new();
    readonly List<JsonElement> _pendingUpdates = [];
    readonly object _pendingUpdateLock = new();
    readonly object _mapperGate = new();
    const long MaxReadTextFileBytes = 4 * 1024 * 1024;
    readonly Task _readLoop;
    readonly Task _stderrLoop;
    volatile Func<AgentPermissionRequest, CancellationToken, Task<AgentPermissionDecision>>? _permissionHandler;
    readonly CancellationTokenSource _lifetime = new();
    volatile AcpSessionMapper? _mapper;
    AcpInitializeInfo? _initializeInfo;
    string _rootSessionId = string.Empty;
    bool _supportsChildUpdates;
    int _nextId;
    long _lastActivityTicks = DateTime.UtcNow.Ticks;
    CancellationToken _turnToken;
    volatile bool _suppressUpdates;
    int _disposed;
    int _broken;
    int _readLoopEnded;

    AcpProcessClient(
        Process process,
        string workspace,
        Action<AgentEvent> onEvent,
        Func<AgentPermissionRequest, CancellationToken, Task<AgentPermissionDecision>>? permissionHandler = null)
    {
        _process = process;
        _workspace = workspace;
        _rootPath = NormalizeRoot(workspace);
        _onEvent = onEvent;
        _permissionHandler = permissionHandler;
        _stdin = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
        _stdout = process.StandardOutput;
        _stderr = process.StandardError;
        _readLoop = Task.Run(ReadLoopAsync);
        _stderrLoop = Task.Run(StderrLoopAsync);
    }

    /// <summary>连接是否仍可继续收发：未释放、读写未失败、读取循环未结束且进程仍在运行。</summary>
    public bool IsAlive
    {
        get
        {
            if (Volatile.Read(ref _disposed) != 0) return false;
            if (Volatile.Read(ref _broken) != 0) return false;
            if (Volatile.Read(ref _readLoopEnded) != 0) return false;
            try
            {
                return !_process.HasExited;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>是否已完成 initialize 握手（缓存的连接复用时应跳过重复 initialize）。</summary>
    public bool IsInitialized => Volatile.Read(ref _initializeInfo) is not null;

    /// <summary>最近一次 initialize 协商结果；未初始化时为 null。</summary>
    public AcpInitializeInfo? InitializeInfo => Volatile.Read(ref _initializeInfo);

    /// <summary>stderr 尾部摘要（截断），仅用于错误说明，不回显提示词。</summary>
    public string StderrSummary => StderrTail();

    /// <summary>绑定当前回合的事件与权限回调；复用连接时每个新回合需重新绑定。</summary>
    public void BindTurnCallbacks(
        Action<AgentEvent> onEvent,
        Func<AgentPermissionRequest, CancellationToken, Task<AgentPermissionDecision>>? permissionHandler)
    {
        _onEvent = onEvent ?? (_ => { });
        _permissionHandler = permissionHandler;
    }

    public static AcpProcessClient Start(
        string backendId,
        string workspace,
        Action<AgentEvent> onEvent,
        Func<AgentPermissionRequest, CancellationToken, Task<AgentPermissionDecision>>? permissionHandler = null)
    {
        string cwd = Directory.Exists(workspace) ? Path.GetFullPath(workspace) : Environment.CurrentDirectory;
        var psi = new ProcessStartInfo
        {
            WorkingDirectory = cwd,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        if (OperatingSystem.IsWindows())
        {
            psi.FileName = Environment.GetEnvironmentVariable("ComSpec") is { Length: > 0 } comspec ? comspec : "cmd.exe";
            psi.ArgumentList.Add("/d");
            psi.ArgumentList.Add("/s");
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(WindowsCommand(backendId));
        }
        else
        {
            var (file, args) = UnixCommand(backendId);
            psi.FileName = file;
            foreach (var a in args) psi.ArgumentList.Add(a);
        }
        psi.Environment["NO_COLOR"] = "1";
        psi.Environment["TERM"] = "dumb";
        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        if (!process.Start()) throw new InvalidOperationException("无法启动 ACP Agent：" + backendId);
        return new AcpProcessClient(process, cwd, onEvent, permissionHandler);
    }

    static bool OnPath(string baseName)
    {
        string path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        string[] exts = OperatingSystem.IsWindows() ? [".exe", ".cmd", ".bat", ".ps1"] : [""];
        foreach (var raw in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string dir = raw.Trim().Trim('"');
            if (dir.Length == 0) continue;
            foreach (var ext in exts)
            {
                try { if (File.Exists(Path.Combine(dir, baseName + ext))) return true; } catch { }
            }
        }
        return false;
    }

    static string AcpExecutable(string backendId) => backendId switch
    {
        AgentEventParser.BackendOpenCode => "opencode",
        AgentEventParser.BackendClaude => OnPath("claude-agent-acp") ? "claude-agent-acp" : "claude-code-acp",
        AgentEventParser.BackendCodex => "codex-acp",
        _ => throw new InvalidOperationException("该后端尚未配置 ACP 启动命令：" + backendId),
    };

    static string WindowsCommand(string backendId) =>
        backendId == AgentEventParser.BackendOpenCode
            ? AcpExecutable(backendId) + " acp"
            : AcpExecutable(backendId);

    static (string File, string[] Args) UnixCommand(string backendId) =>
        backendId == AgentEventParser.BackendOpenCode
            ? (AcpExecutable(backendId), ["acp"])
            : (AcpExecutable(backendId), []);

    static string NormalizeRoot(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        }
        catch
        {
            return path;
        }
    }

    int NextId() => Interlocked.Increment(ref _nextId);

    async Task SendRawAsync(string json)
    {
        if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(nameof(AcpProcessClient));
        if (Volatile.Read(ref _broken) != 0) throw new InvalidOperationException("ACP 连接已断开。");
        try
        {
            lock (_writeLock)
            {
                _stdin.WriteLine(json);
                _stdin.Flush();
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            Volatile.Write(ref _broken, 1);
            throw new InvalidOperationException("ACP 连接已断开，无法发送请求。", ex);
        }
        await Task.CompletedTask;
    }

    void SendCancelBestEffort(string sessionId)
    {
        if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _broken) != 0) return;
        try
        {
            lock (_writeLock)
            {
                _stdin.WriteLine(AcpProtocol.CancelNotification(sessionId));
                _stdin.Flush();
            }
        }
        catch
        {
            Volatile.Write(ref _broken, 1);
        }
    }

    async Task<RpcReply> RequestAsync(string method, Func<int, string> build, CancellationToken ct, int timeoutSeconds = 30)
    {
        int id = NextId();
        var tcs = new TaskCompletionSource<RpcReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            await SendRawAsync(build(id)).ConfigureAwait(false);
            return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(timeoutSeconds), ct).ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    public async Task<AcpInitializeInfo> InitializeAsync(CancellationToken ct)
    {
        var cached = Volatile.Read(ref _initializeInfo);
        if (cached is not null) return cached;
        var reply = await RequestAsync("initialize",
            id => AcpProtocol.InitializeRequest(id, "awadock", "AwaDock", "2.6.0"), ct, 30).ConfigureAwait(false);
        ThrowIfError("initialize", reply);
        var info = AcpInitializeInfo.Parse(reply.Result);
        if (info.ProtocolVersion != 0 && info.ProtocolVersion != AcpProtocol.ProtocolVersion)
            throw new InvalidOperationException($"Agent 返回了不支持的 ACP 协议版本 {info.ProtocolVersion}（客户端支持 {AcpProtocol.ProtocolVersion}）。");
        _supportsChildUpdates = info.SupportsSubagents;
        Volatile.Write(ref _initializeInfo, info);
        return info;
    }

    static void ThrowIfError(string method, RpcReply reply)
    {
        if (reply.IsError)
            throw new AcpRemoteException(reply.ErrorCode, reply.ErrorMessage.Length > 0 ? reply.ErrorMessage : method + " failed", reply.ErrorData);
    }

    /// <summary>创建或恢复会话；返回 sessionId、模型显示名与 configOptions。</summary>
    public async Task<AcpSessionSetup> OpenSessionAsync(AcpInitializeInfo info, string? externalSessionId, CancellationToken ct)
    {
        string cwd = _workspace;
        if (!string.IsNullOrWhiteSpace(externalSessionId))
        {
            var resumed = await ResumeSessionAsync(info, externalSessionId!, ct).ConfigureAwait(false);
            if (resumed is not null) return resumed;
        }

        var reply = await RequestAsync("session/new",
            id => AcpProtocol.SessionNewRequest(id, cwd), ct, 45).ConfigureAwait(false);
        ThrowIfError("session/new", reply);
        var setup = AcpProtocol.ParseSessionSetup(reply.Result);
        if (string.IsNullOrWhiteSpace(setup.SessionId))
            throw new InvalidOperationException("session/new 未返回 sessionId。");
        return setup;
    }

    /// <summary>尝试恢复已有会话（session/resume，退化到 session/load）；失败返回 null（不新建会话）。</summary>
    public async Task<AcpSessionSetup?> ResumeSessionAsync(AcpInitializeInfo info, string externalSessionId, CancellationToken ct)
    {
        string cwd = _workspace;
        if (info.ResumeSession)
        {
            try
            {
                var rr = await RequestAsync("session/resume",
                    id => AcpProtocol.SessionResumeRequest(id, externalSessionId, cwd), ct, 45).ConfigureAwait(false);
                ThrowIfError("session/resume", rr);
                var parsed = AcpProtocol.ParseSessionSetup(rr.Result);
                return new AcpSessionSetup(externalSessionId, parsed.ModelDisplay, parsed.ConfigOptions);
            }
            catch (Exception ex) when (ex is AcpRemoteException or TimeoutException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                // 会话可能已不存在：由调用方决定回落新建还是返回失败。
            }
        }
        else if (info.LoadSession)
        {
            _suppressUpdates = true;
            try
            {
                var lr = await RequestAsync("session/load",
                    id => AcpProtocol.SessionLoadRequest(id, externalSessionId, cwd), ct, 45).ConfigureAwait(false);
                ThrowIfError("session/load", lr);
                var parsed = AcpProtocol.ParseSessionSetup(lr.Result);
                return new AcpSessionSetup(externalSessionId, parsed.ModelDisplay, parsed.ConfigOptions);
            }
            catch (Exception ex) when (ex is AcpRemoteException or TimeoutException or OperationCanceledException && !ct.IsCancellationRequested)
            {
            }
            finally
            {
                _suppressUpdates = false;
            }
        }
        return null;
    }

    /// <summary>发送 session/set_config_option；Agent 在 result.configOptions 中返回更新后的完整配置列表。</summary>
    public async Task<AcpConfigChangeResult> SetConfigOptionAsync(string sessionId, string configId, string value, CancellationToken ct)
    {
        var reply = await RequestAsync("session/set_config_option",
            id => AcpProtocol.SessionSetConfigOptionRequest(id, sessionId, configId, value), ct, 30).ConfigureAwait(false);
        ThrowIfError("session/set_config_option", reply);
        var options = AcpProtocol.ParseConfigOptions(reply.Result);
        return new AcpConfigChangeResult(true, options, string.Empty);
    }

    /// <summary>绑定根会话；会话建立前的 session/update 会在这里补发。</summary>
    public void AttachSession(string sessionId)
    {
        lock (_mapperGate)
        {
            _rootSessionId = sessionId;
            var mapper = new AcpSessionMapper(sessionId, _supportsChildUpdates);
            _mapper = mapper;
            List<JsonElement> buffered;
            lock (_pendingUpdateLock)
            {
                buffered = _pendingUpdates.ToList();
                _pendingUpdates.Clear();
            }
            foreach (var p in buffered)
            {
                if (_suppressUpdates) continue;
                Emit(mapper.HandleUpdate(p));
            }
        }
    }

    /// <summary>
    /// 发送一轮 prompt，结束（end_turn 等）时返回；取消时发送 session/cancel 并在宽限期内等待 Agent 正常收尾，
    /// 只有超过宽限仍未结束时才强制终止进程并最终抛 OperationCanceledException。
    /// </summary>
    public async Task<AcpPromptOutcome> PromptAsync(string sessionId, string text, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
            throw new OperationCanceledException("已停止本轮生成。", ct);
        int id = NextId();
        var tcs = new TaskCompletionSource<RpcReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        _turnToken = ct;
        int cancelSent = 0;
        using var reg = ct.Register(() =>
        {
            if (Interlocked.Exchange(ref cancelSent, 1) == 0)
                SendCancelBestEffort(sessionId);
        });
        try
        {
            await SendRawAsync(AcpProtocol.PromptRequest(id, sessionId, text)).ConfigureAwait(false);
            RpcReply reply;
            try
            {
                reply = await tcs.Task.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (Interlocked.Exchange(ref cancelSent, 1) == 0)
                    SendCancelBestEffort(sessionId);
                // 宽限期内若 Agent 正常回送 cancelled / result，则保留连接；只有超时才强制终止，避免僵尸进程。
                bool settled = false;
                try
                {
                    await tcs.Task.WaitAsync(AcpConnectionPolicy.CancelGracePeriod).ConfigureAwait(false);
                    settled = true;
                }
                catch (TimeoutException)
                {
                }
                catch (Exception)
                {
                    // 进程退出 / 读取循环结束导致 pending 失败：无需再 kill，由上层淘汰连接。
                    settled = true;
                }
                if (!settled)
                {
                    Kill();
                    throw new OperationCanceledException("已停止本轮生成：Agent 未在宽限期内结束，连接已重置。", ct);
                }
                throw new OperationCanceledException("Agent 已取消本轮生成。", ct);
            }
            Touch();
            ThrowIfError("session/prompt", reply);
            var outcome = AcpProtocol.ParsePromptOutcome(reply.Result);
            if (outcome.IsCancelled)
                throw new OperationCanceledException("Agent 已取消本轮生成。", ct);
            long totalTokens = outcome.Usage.InputTokens + outcome.Usage.OutputTokens + outcome.Usage.CacheRead + outcome.Usage.CacheWrite + outcome.Usage.ReasoningTokens;
            if (totalTokens > 0 || outcome.Usage.CostUsd > 0)
                Emit([outcome.Usage]);
            return outcome;
        }
        finally
        {
            _pending.TryRemove(id, out _);
            _turnToken = default;
        }
    }

    void Touch() => Interlocked.Exchange(ref _lastActivityTicks, DateTime.UtcNow.Ticks);

    void Emit(IReadOnlyList<AgentEvent> events)
    {
        if (events.Count == 0) return;
        Touch();
        for (int i = 0; i < events.Count; i++)
        {
            try { _onEvent(events[i]); } catch { }
        }
    }

    /// <summary>
    /// prompt 响应可能早于子 Agent 完成：继续读取迟到通知，直到没有运行中的子会话且输出安静一段时间。
    /// </summary>
    public async Task WaitForQuiescenceAsync(CancellationToken ct)
    {
        var start = DateTime.UtcNow;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var mapper = _mapper;
            bool active = mapper?.HasActiveSubagents ?? false;
            int children = mapper?.SubagentCount ?? 0;
            long ticks = Interlocked.Read(ref _lastActivityTicks);
            double idleMs = (DateTime.UtcNow - new DateTime(ticks, DateTimeKind.Utc)).TotalMilliseconds;
            if (!active)
            {
                double required = children > 0 ? 2000 : 500;
                if (idleMs >= required) break;
            }
            if ((DateTime.UtcNow - start).TotalSeconds > 180) break;
            try { await Task.Delay(120, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
        }
    }

    async Task ReadLoopAsync()
    {
        try
        {
            while (true)
            {
                string? line = await _stdout.ReadLineAsync().ConfigureAwait(false);
                if (line is null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;
                string trimmed = line.TrimStart();
                if (trimmed[0] != '{') continue;
                JsonDocument doc;
                try { doc = JsonDocument.Parse(trimmed); }
                catch (JsonException) { continue; }
                using (doc)
                {
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) continue;
                    bool hasMethod = root.TryGetProperty("method", out var methodEl) && methodEl.ValueKind == JsonValueKind.String;
                    if (hasMethod)
                    {
                        string method = methodEl.GetString() ?? string.Empty;
                        bool hasId = root.TryGetProperty("id", out var idEl);
                        if (hasId) _ = HandleAgentRequestAsync(IdOf(idEl), method, root);
                        else HandleNotification(method, root);
                    }
                    else if (root.TryGetProperty("id", out var respId) && respId.ValueKind == JsonValueKind.Number && respId.TryGetInt32(out int rid))
                    {
                        if (_pending.TryRemove(rid, out var tcs))
                        {
                            tcs.TrySetResult(ParseReply(root));
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            FailPending(ex);
        }
        finally
        {
            Volatile.Write(ref _readLoopEnded, 1);
            string stderr = StderrTail();
            string reason = stderr.Length > 0 ? "ACP 进程已结束：" + stderr : "ACP 进程已结束（stdout 关闭）。";
            FailPending(new InvalidOperationException(reason));
        }
    }

    async Task HandleAgentRequestAsync(int id, string method, JsonElement root)
    {
        // ReadLoop 在派发后立即释放 JsonDocument；异步处理期间继续访问的 JsonElement 必须先 Clone。
        var param = root.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.Object ? p.Clone() : default;
        try
        {
            switch (method)
            {
                case "session/request_permission":
                {
                    var handler = _permissionHandler;
                    var options = ParsePermissionOptions(param);
                    if (handler is null || options.Count == 0)
                    {
                        string optionId = AcpProtocol.PickPermissionOption(param, out bool allowed);
                        await SendRawAsync(allowed ? AcpProtocol.PermissionSelected(id, optionId) : AcpProtocol.PermissionCancelled(id)).ConfigureAwait(false);
                        break;
                    }
                    AgentPermissionDecision decision;
                    try
                    {
                        var request = BuildPermissionRequest(param, options);
                        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, _turnToken);
                        decision = await handler(request, linked.Token).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        decision = new AgentPermissionDecision(null, Cancelled: true);
                    }
                    string chosen = decision.OptionId ?? string.Empty;
                    bool selected = !decision.Cancelled && chosen.Length > 0;
                    if (selected && !options.Any(o => string.Equals(o.OptionId, chosen, StringComparison.Ordinal)))
                    {
                        // 只允许回复 Agent 实际提供的选项，避免把未知 / 越权选项 id 回传给 Agent。
                        selected = false;
                        chosen = string.Empty;
                    }
                    await SendRawAsync(selected ? AcpProtocol.PermissionSelected(id, chosen) : AcpProtocol.PermissionCancelled(id)).ConfigureAwait(false);
                    break;
                }
                case "fs/read_text_file":
                {
                    string path = AcpProtocol.JsonStr(param, "path");
                    if (path.Length == 0 || !TryResolveAllowedPath(path, out string fullPath))
                    {
                        await SendRawAsync(AcpProtocol.JsonRpcError(id, -32000, "Path outside workspace or missing: " + path)).ConfigureAwait(false);
                        break;
                    }
                    if (!File.Exists(fullPath))
                    {
                        await SendRawAsync(AcpProtocol.JsonRpcError(id, -32000, "File not found: " + path)).ConfigureAwait(false);
                        break;
                    }
                    long size;
                    try { size = new FileInfo(fullPath).Length; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        await SendRawAsync(AcpProtocol.JsonRpcError(id, -32000, "Cannot stat file: " + ex.Message)).ConfigureAwait(false);
                        break;
                    }
                    if (size > MaxReadTextFileBytes)
                    {
                        await SendRawAsync(AcpProtocol.JsonRpcError(id, -32000, "File too large for fs/read_text_file: " + size.ToString(System.Globalization.CultureInfo.InvariantCulture) + " bytes")).ConfigureAwait(false);
                        break;
                    }
                    int start = (int)Math.Max(0, AcpProtocol.JsonLong(param, "line") - 1);
                    int limit = (int)AcpProtocol.JsonLong(param, "limit");
                    string[] lines = await File.ReadAllLinesAsync(fullPath).ConfigureAwait(false);
                    if (limit <= 0) limit = Math.Max(0, lines.Length - start);
                    string content = string.Join("\n", lines.Skip(start).Take(limit));
                    await SendRawAsync(AcpProtocol.JsonRpcResult(id, "{\"content\":" + AcpProtocol.Quote(content) + "}")).ConfigureAwait(false);
                    break;
                }
                case "fs/write_text_file":
                case "terminal/create":
                case "terminal/output":
                case "terminal/wait_for_exit":
                case "terminal/kill":
                case "terminal/release":
                case "elicitation/create":
                {
                    await SendRawAsync(AcpProtocol.JsonRpcError(id, -32601, "Client capability not supported: " + method)).ConfigureAwait(false);
                    break;
                }
                default:
                    await SendRawAsync(AcpProtocol.JsonRpcError(id, -32601, "Method not found: " + method)).ConfigureAwait(false);
                    break;
            }
        }
        catch (Exception ex)
        {
            try { await SendRawAsync(AcpProtocol.JsonRpcError(id, -32603, ex.Message)).ConfigureAwait(false); } catch { }
        }
    }

    static IReadOnlyList<AgentPermissionOption> ParsePermissionOptions(JsonElement param)
    {
        var list = new List<AgentPermissionOption>();
        var options = AcpProtocol.JsonObj(param, "options");
        if (options.ValueKind == JsonValueKind.Array)
        {
            foreach (var opt in options.EnumerateArray())
            {
                if (opt.ValueKind != JsonValueKind.Object) continue;
                string optionId = AcpProtocol.JsonStr(opt, "optionId");
                if (optionId.Length == 0) continue;
                string name = AcpProtocol.JsonStr(opt, "name");
                if (name.Length == 0) name = optionId;
                string kind = AcpProtocol.JsonStr(opt, "kind");
                list.Add(new AgentPermissionOption(optionId, name, kind));
            }
        }
        return list;
    }

    static AgentPermissionRequest BuildPermissionRequest(JsonElement param, IReadOnlyList<AgentPermissionOption> options)
    {
        var toolCall = AcpProtocol.JsonObj(param, "toolCall");
        string title = AcpProtocol.JsonStr(toolCall, "title");
        string kind = AcpProtocol.JsonStr(toolCall, "kind");
        if (kind.Length == 0) kind = AcpProtocol.JsonStr(toolCall, "name");
        if (title.Length == 0) title = kind.Length > 0 ? "工具调用权限：" + kind : "Agent 请求操作权限";
        string detail = BuildPermissionDetail(toolCall);
        return new AgentPermissionRequest(title, kind, detail, options);
    }

    static string BuildPermissionDetail(JsonElement toolCall)
    {
        var lines = new List<string>();
        var rawInput = AcpProtocol.JsonObj(toolCall, "rawInput");
        string path = string.Empty;
        if (rawInput.ValueKind == JsonValueKind.Object)
        {
            string command = StrAny(rawInput, "command", "cmd", "script", "cmdline", "commandLine");
            if (command.Length > 0) lines.Add("命令：" + command);
            path = StrAny(rawInput, "filePath", "file_path", "path", "file", "targetFile", "target_file");
            if (path.Length > 0) lines.Add("路径：" + path);
            string query = StrAny(rawInput, "query", "url", "pattern");
            if (query.Length > 0) lines.Add("目标：" + query);
            if (lines.Count == 0)
            {
                string rawText = rawInput.GetRawText().Trim();
                if (rawText.Length > 0) lines.Add("参数：" + Clip(rawText, 600));
            }
        }
        else if (rawInput.ValueKind == JsonValueKind.String)
        {
            string rawText = (rawInput.GetString() ?? string.Empty).Trim();
            if (rawText.Length > 0) lines.Add("参数：" + Clip(rawText, 600));
        }

        var locations = AcpProtocol.JsonObj(toolCall, "locations");
        if (locations.ValueKind == JsonValueKind.Array)
        {
            foreach (var loc in locations.EnumerateArray())
            {
                if (loc.ValueKind != JsonValueKind.Object) continue;
                string locPath = AcpProtocol.JsonStr(loc, "path");
                if (locPath.Length == 0) continue;
                long line = AcpProtocol.JsonLong(loc, "line");
                string display = line > 0 ? locPath + ":" + line.ToString(System.Globalization.CultureInfo.InvariantCulture) : locPath;
                string entry = "位置：" + display;
                if (!lines.Contains(entry)) lines.Add(entry);
                if (path.Length == 0) path = locPath;
            }
        }

        var content = AcpProtocol.JsonObj(toolCall, "content");
        if (content.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in content.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                string type = AcpProtocol.JsonStr(item, "type");
                if (type == "content")
                {
                    var block = AcpProtocol.JsonObj(item, "content");
                    string text = block.ValueKind == JsonValueKind.Object
                        ? StrAny(block, "text", "title", "name", "uri")
                        : string.Empty;
                    if (text.Length > 0) lines.Add("内容：" + Clip(text.Replace("\r\n", "\n"), 400));
                }
                else if (type == "diff")
                {
                    string diffPath = AcpProtocol.JsonStr(item, "path");
                    if (diffPath.Length == 0) diffPath = path;
                    if (diffPath.Length > 0) lines.Add("变更：" + diffPath);
                }
            }
        }

        string detail = string.Join("\n", lines).Trim();
        if (detail.Length == 0) detail = "Agent 请求执行该操作，请确认是否允许。";
        return Clip(detail, 1600);
    }

    static string StrAny(JsonElement obj, params string[] keys)
    {
        if (obj.ValueKind != JsonValueKind.Object) return string.Empty;
        foreach (var key in keys)
        {
            if (!obj.TryGetProperty(key, out var value)) continue;
            if (value.ValueKind == JsonValueKind.String)
            {
                string s = (value.GetString() ?? string.Empty).Trim();
                if (s.Length > 0) return s;
            }
        }
        return string.Empty;
    }

    static string Clip(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    void HandleNotification(string method, JsonElement root)
    {
        if (method != "session/update" && method != "opencode/session/child_update") return;
        if (!root.TryGetProperty("params", out var param) || param.ValueKind != JsonValueKind.Object) return;
        if (_suppressUpdates) return;
        var clone = param.Clone();
        lock (_mapperGate)
        {
            if (_suppressUpdates) return;
            var mapper = _mapper;
            if (mapper is null)
            {
                if (method == "session/update")
                {
                    lock (_pendingUpdateLock) _pendingUpdates.Add(clone);
                }
                return;
            }
            Touch();
            if (method == "opencode/session/child_update")
                Emit(mapper.HandleOpenCodeChildUpdate(clone));
            else
                Emit(mapper.HandleUpdate(clone));
        }
    }

    /// <summary>
    /// 解析并校验 Agent 请求读取的路径：必须位于工作区根目录内、相对路径安全（拒绝 ADS / 穿越 / 保留设备名），
    /// 且路径中任何已存在的组件都不能是符号链接 / 重解析点，避免借链接读取工作区外的文件。
    /// </summary>
    bool TryResolveAllowedPath(string path, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(path) || path.IndexOf('\0') >= 0) return false;
        try
        {
            string candidate = Path.GetFullPath(path);
            var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!candidate.StartsWith(_rootPath, cmp)) return false;
            string rootDir = Path.TrimEndingDirectorySeparator(_rootPath);
            string rel = Path.GetRelativePath(rootDir, candidate);
            if (!TimeTravelRules.IsSafeRelativePath(rel)) return false;
            string current = rootDir;
            foreach (string seg in rel.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, seg);
                FileAttributes attrs;
                try
                {
                    attrs = File.GetAttributes(current);
                }
                catch (FileNotFoundException)
                {
                    break;
                }
                catch (DirectoryNotFoundException)
                {
                    break;
                }
                if ((attrs & FileAttributes.ReparsePoint) != 0) return false;
            }
            fullPath = candidate;
            return true;
        }
        catch
        {
            return false;
        }
    }

    static int IdOf(JsonElement e) =>
        e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out int i) ? i : 0;

    static RpcReply ParseReply(JsonElement root)
    {
        var reply = new RpcReply();
        if (root.TryGetProperty("result", out var res))
        {
            reply.Result = res.Clone();
            return reply;
        }
        if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
        {
            reply.ErrorCode = (int)AcpProtocol.JsonLong(err, "code");
            reply.ErrorMessage = AcpProtocol.JsonStr(err, "message");
            if (err.TryGetProperty("data", out var data))
                reply.ErrorData = data.ValueKind == JsonValueKind.String ? data.GetString() ?? string.Empty : data.GetRawText();
        }
        return reply;
    }

    async Task StderrLoopAsync()
    {
        try
        {
            while (true)
            {
                string? line = await _stderr.ReadLineAsync().ConfigureAwait(false);
                if (line is null) break;
                if (line.Length == 0) continue;
                lock (_stderrTail)
                {
                    if (_stderrTail.Length > 3000) _stderrTail.Remove(0, _stderrTail.Length - 2000);
                    _stderrTail.AppendLine(line);
                }
            }
        }
        catch
        {
        }
    }

    string StderrTail()
    {
        lock (_stderrTail)
        {
            string s = _stderrTail.ToString().Trim();
            return s.Length > 1000 ? s[^1000..] : s;
        }
    }

    void FailPending(Exception ex)
    {
        foreach (var kv in _pending)
        {
            if (_pending.TryRemove(kv.Key, out var tcs))
                tcs.TrySetException(ex);
        }
    }

    void Kill()
    {
        Volatile.Write(ref _broken, 1);
        try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Volatile.Write(ref _broken, 1);
        try { _lifetime.Cancel(); } catch { }
        try { _stdin.Close(); } catch { }
        try
        {
            if (!_process.HasExited)
                await _process.WaitForExitAsync().WaitAsync(AcpConnectionPolicy.GracefulShutdownTimeout).ConfigureAwait(false);
        }
        catch
        {
        }
        try
        {
            if (!_process.HasExited)
            {
                Kill();
                try { await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromMilliseconds(300)).ConfigureAwait(false); } catch { }
            }
        }
        catch
        {
            Kill();
        }
        try { await Task.WhenAny(Task.WhenAll(_readLoop, _stderrLoop), Task.Delay(200)).ConfigureAwait(false); } catch { }
        try { _stdin.Dispose(); } catch { }
        try { _stdout.Dispose(); } catch { }
        try { _stderr.Dispose(); } catch { }
        try { _process.Dispose(); } catch { }
    }

    /// <summary>同步尽力终止进程与标准流，用于进程退出 / 宿主释放等不能等待异步清理的路径。</summary>
    public void Terminate()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Volatile.Write(ref _broken, 1);
        try { _lifetime.Cancel(); } catch { }
        try { _stdin.Close(); } catch { }
        try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch { }
        try { _stdin.Dispose(); } catch { }
        try { _stdout.Dispose(); } catch { }
        try { _stderr.Dispose(); } catch { }
        try { _process.Dispose(); } catch { }
    }
}
