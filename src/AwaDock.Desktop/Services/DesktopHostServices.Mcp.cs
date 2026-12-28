using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;

namespace AwaDock.Desktop.Services;

/// <summary>
/// 桌面端 MCP 探测：本地服务器按配置启动子进程走 stdio JSON-RPC（initialize → initialized → tools/list 分页，
/// 若声明则继续 resources/list 与 prompts/list 分页），远程服务器走 Streamable HTTP POST
/// （支持 application/json 与 text/event-stream）。资源 / 提示列表失败只记录非致命说明，不影响工具结果。
/// 所有外部输入都按上限裁剪，超时或取消时终止整个进程树。
/// </summary>
public sealed partial class DesktopHostServices : IMcpProbeHost
{
    static readonly UTF8Encoding McpUtf8NoBom = new(false);
    static readonly HttpClient McpHttp = CreateMcpHttpClient();

    static HttpClient CreateMcpHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(4),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public async Task<McpProbeResult> ProbeMcpAsync(McpServer server, CancellationToken ct)
    {
        string name = server?.Name ?? string.Empty;
        string transport = NormalizeProbeTransport(server?.Transport);
        var sw = Stopwatch.StartNew();
        if (server is null)
            return ProbeFailure(name, transport, McpProbeStatus.Error, "MCP 配置为空", sw);
        try
        {
            if (!server.Enabled)
                return McpProtocol.DisabledResult(server.Name, transport, DateTimeOffset.Now);
            if (transport == "local")
            {
                string validation = ExtensionsCatalog.ValidateCommand(server.Command);
                if (validation.Length > 0)
                    return ProbeFailure(server.Name, transport, McpProbeStatus.Error, validation, sw);
                return await ProbeLocalMcpAsync(server, sw, ct).ConfigureAwait(false);
            }
            if (transport == "remote")
            {
                string urlError = ExtensionsCatalog.ValidateUrl(server.Url);
                if (urlError.Length > 0)
                    return ProbeFailure(server.Name, transport, McpProbeStatus.Error, urlError, sw);
                return await ProbeRemoteMcpAsync(server, sw, ct).ConfigureAwait(false);
            }
            return ProbeFailure(server.Name, transport, McpProbeStatus.Error, "不支持的 MCP 传输类型：" + (server.Transport ?? string.Empty), sw);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return ProbeFailure(server.Name, transport, McpProbeStatus.Error, "探测已取消", sw);
        }
        catch (Exception ex)
        {
            return ProbeFailure(server.Name, transport, McpProbeStatus.Error, "探测失败：" + ProbeExceptionText(ex), sw);
        }
    }

    static string NormalizeProbeTransport(string? transport)
    {
        string t = (transport ?? string.Empty).Trim().ToLowerInvariant();
        if (t == "remote") return "remote";
        if (t == "local") return "local";
        return t.Length > 24 ? t[..24] : t;
    }

    static string ProbeExceptionText(Exception ex) =>
        string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;

    static McpProbeResult ProbeFailure(string serverName, string transport, McpProbeStatus status, string error, Stopwatch sw) =>
        McpProtocol.CreateFailure(
            serverName,
            transport,
            status,
            error,
            (int)Math.Min(int.MaxValue, sw.ElapsedMilliseconds),
            DateTimeOffset.Now);

    // ---------------------------------------------------------------- local stdio

    sealed class ProbeStderrTail
    {
        readonly object _lock = new();
        readonly char[] _buffer;
        int _length;

        public ProbeStderrTail(int capacity)
        {
            _buffer = new char[Math.Max(64, capacity)];
        }

        public void Append(string? text)
        {
            if (string.IsNullOrEmpty(text)) return;
            lock (_lock)
            {
                for (int i = 0; i < text!.Length; i++)
                {
                    char c = text[i];
                    if (c == '\r' || c == '\n' || char.IsControl(c)) c = ' ';
                    if (_length == _buffer.Length)
                    {
                        Array.Copy(_buffer, 1, _buffer, 0, _buffer.Length - 1);
                        _length--;
                    }
                    _buffer[_length++] = c;
                }
            }
        }

        public string Snapshot()
        {
            lock (_lock)
            {
                if (_length == 0) return string.Empty;
                return McpProtocol.SanitizeText(new string(_buffer, 0, _length), 220);
            }
        }
    }

    async Task<McpProbeResult> ProbeLocalMcpAsync(McpServer server, Stopwatch sw, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(McpProtocol.DefaultTimeoutMs);
        var token = timeoutCts.Token;
        Process? process = null;
        StreamWriter? stdin = null;
        var stderrTail = new ProbeStderrTail(400);
        try
        {
            var psi = BuildLocalMcpStartInfo(server);
            process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            if (!process.Start())
                return ProbeFailure(server.Name, server.Transport, McpProbeStatus.Error, "无法启动本地 MCP 进程：" + server.Command[0], sw);
            stdin = new StreamWriter(process.StandardInput.BaseStream, McpUtf8NoBom) { AutoFlush = true, NewLine = "\n" };
            var reader = new McpLineReader(process.StandardOutput, McpProtocol.MaxLineChars);
            _ = DrainProbeStderrAsync(process.StandardError, stderrTail, token);
            return await RunLocalMcpHandshakeAsync(server, stdin, reader, stderrTail, sw, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return ProbeFailure(server.Name, server.Transport, McpProbeStatus.Error, "探测已取消", sw);
        }
        catch (OperationCanceledException)
        {
            string detail = "探测超时（" + (McpProtocol.DefaultTimeoutMs / 1000).ToString(CultureInfo.InvariantCulture) + " 秒）";
            string tail = stderrTail.Snapshot();
            if (tail.Length > 0) detail += "；stderr：" + tail;
            return McpProtocol.CreateFailure(
                server.Name,
                server.Transport,
                McpProbeStatus.Timeout,
                detail,
                (int)Math.Min(int.MaxValue, sw.ElapsedMilliseconds),
                DateTimeOffset.Now);
        }
        catch (Exception ex)
        {
            string message = "本地 MCP 进程启动或通信失败：" + ProbeExceptionText(ex);
            string tail = stderrTail.Snapshot();
            if (tail.Length > 0) message += "；stderr：" + tail;
            return ProbeFailure(server.Name, server.Transport, McpProbeStatus.Error, message, sw);
        }
        finally
        {
            CleanupLocalMcpProcess(process, stdin);
        }
    }

    static ProcessStartInfo BuildLocalMcpStartInfo(McpServer server)
    {
        IReadOnlyList<string> command = server.Command ?? Array.Empty<string>();
        string executable = command.Count > 0 ? command[0] : string.Empty;
        var psi = new ProcessStartInfo
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = McpUtf8NoBom,
            StandardErrorEncoding = McpUtf8NoBom,
            StandardInputEncoding = McpUtf8NoBom,
        };
        string cwd = Environment.CurrentDirectory;
        if (!string.IsNullOrWhiteSpace(cwd) && Directory.Exists(cwd)) psi.WorkingDirectory = cwd;
        bool isWindows = OperatingSystem.IsWindows();
        string resolved = ResolveProbeExecutable(executable, isWindows);
        if (isWindows && IsBatchScript(resolved))
        {
            string comspec = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            psi.FileName = comspec;
            psi.Arguments = BuildBatchCommandLine(resolved, command);
        }
        else
        {
            psi.FileName = resolved;
            for (int i = 1; i < command.Count; i++) psi.ArgumentList.Add(command[i]);
        }
        if (server.Environment is not null)
        {
            foreach (var pair in server.Environment)
            {
                string key = (pair.Key ?? string.Empty).Trim();
                if (key.Length == 0 || key.Length > 128 || key.Contains('=')) continue;
                bool badKey = false;
                for (int i = 0; i < key.Length; i++)
                {
                    if (char.IsControl(key[i]))
                    {
                        badKey = true;
                        break;
                    }
                }
                if (badKey) continue;
                string value = McpProtocol.ExpandEnvVars(pair.Value ?? string.Empty, Environment.GetEnvironmentVariable);
                if (value.Length > 4096) value = value[..4096];
                try { psi.Environment[key] = value; } catch { }
            }
        }
        return psi;
    }

    static string ResolveProbeExecutable(string exe, bool isWindows)
    {
        string name = (exe ?? string.Empty).Trim();
        if (name.Length == 0) return exe ?? string.Empty;
        bool hasDir = name.IndexOf(Path.DirectorySeparatorChar) >= 0 ||
                      name.IndexOf(Path.AltDirectorySeparatorChar) >= 0 ||
                      Path.IsPathRooted(name);
        if (hasDir) return name;
        string path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        string[] exts = isWindows ? [".exe", ".cmd", ".bat", ".com", string.Empty] : [string.Empty];
        foreach (string raw in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string dir = raw.Trim().Trim('"');
            if (dir.Length == 0) continue;
            foreach (string ext in exts)
            {
                try
                {
                    string candidate = Path.Combine(dir, name + ext);
                    if (File.Exists(candidate)) return candidate;
                }
                catch
                {
                }
            }
        }
        return name;
    }

    static bool IsBatchScript(string path) =>
        path.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Windows 上 .cmd / .bat 只能经 cmd.exe 启动：使用 /d /s /c 加外层引号，
    /// 脚本路径与每个参数分别按 Windows 参数规则整体加引号，避免空格 / &amp; 等字符破坏命令行。
    /// </summary>
    static string BuildBatchCommandLine(string resolvedScript, IReadOnlyList<string> command)
    {
        var sb = new StringBuilder();
        sb.Append("/d /v:off /s /c \"");
        sb.Append('"').Append(resolvedScript).Append('"');
        for (int i = 1; i < command.Count; i++)
        {
            sb.Append(' ');
            sb.Append(QuoteWindowsArgument(command[i] ?? string.Empty));
        }
        sb.Append('"');
        return sb.ToString();
    }

    static string QuoteWindowsArgument(string arg)
    {
        if (arg.Length == 0) return "\"\"";
        var sb = new StringBuilder(arg.Length + 2);
        sb.Append('"');
        int backslashes = 0;
        for (int i = 0; i < arg.Length; i++)
        {
            char c = arg[i];
            if (c == '\\')
            {
                backslashes++;
                continue;
            }
            if (c == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
                backslashes = 0;
                continue;
            }
            sb.Append('\\', backslashes);
            backslashes = 0;
            // cmd.exe 在引号内仍会解释这些字符，用 ^ 转义后才能把字面值传给脚本
            if (c is '^' or '&' or '|' or '<' or '>' or '(' or ')' or '%' or '!') sb.Append('^');
            sb.Append(c);
        }
        sb.Append('\\', backslashes * 2);
        sb.Append('"');
        return sb.ToString();
    }

    static async Task DrainProbeStderrAsync(StreamReader stderr, ProbeStderrTail tail, CancellationToken token)
    {
        try
        {
            char[] buffer = new char[512];
            while (true)
            {
                int n = await stderr.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false);
                if (n <= 0) break;
                tail.Append(new string(buffer, 0, n));
            }
        }
        catch
        {
            // 进程被终止或超时取消时 stderr 读取中断，忽略
        }
    }

    static void CleanupLocalMcpProcess(Process? process, StreamWriter? stdin)
    {
        try { stdin?.Dispose(); } catch { }
        if (process is null) return;
        try
        {
            bool exited = false;
            try { exited = process.HasExited; } catch { }
            if (!exited)
            {
                // 关闭 stdin 后给进程短暂自行退出机会，否则强制结束整个进程树
                try { exited = process.WaitForExit(200); } catch { }
            }
            if (!exited)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                try { process.WaitForExit(1500); } catch { }
            }
        }
        catch
        {
        }
        try { process.Dispose(); } catch { }
    }

    static async Task WriteProbeLineAsync(StreamWriter stdin, string line, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await stdin.WriteLineAsync(line.AsMemory(), token).ConfigureAwait(false);
        await stdin.FlushAsync(token).ConfigureAwait(false);
    }

    async Task<McpProbeResult> RunLocalMcpHandshakeAsync(
        McpServer server,
        StreamWriter stdin,
        McpLineReader reader,
        ProbeStderrTail stderrTail,
        Stopwatch sw,
        CancellationToken token)
    {
        await WriteProbeLineAsync(stdin, McpProtocol.InitializeRequest(1), token).ConfigureAwait(false);
        var initReply = await WaitForLocalRpcAsync(1, stdin, reader, stderrTail, token).ConfigureAwait(false);
        if (initReply.Kind != McpRpcKind.Response)
            return ProbeFailure(server.Name, server.Transport, McpProbeStatus.Error, LocalRpcFailureMessage("initialize", initReply), sw);
        if (!McpProtocol.TryParseInitializeResult(initReply.ResultJson, out var initInfo))
            return ProbeFailure(server.Name, server.Transport, McpProbeStatus.Error, "initialize 响应格式无效", sw);
        string protocolVersion = initInfo.ProtocolVersion.Length > 0 ? initInfo.ProtocolVersion : McpProtocol.ProtocolVersion;

        await WriteProbeLineAsync(stdin, McpProtocol.InitializedNotification(), token).ConfigureAwait(false);

        var collected = new List<McpToolInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var cursorsSeen = new HashSet<string>(StringComparer.Ordinal);
        int totalTools = 0;
        string cursor = string.Empty;
        for (int page = 0; page < McpProtocol.MaxPages; page++)
        {
            int id = 2 + page;
            await WriteProbeLineAsync(stdin, McpProtocol.ToolsListRequest(id, cursor), token).ConfigureAwait(false);
            var reply = await WaitForLocalRpcAsync(id, stdin, reader, stderrTail, token).ConfigureAwait(false);
            if (reply.Kind != McpRpcKind.Response)
                return ProbeFailure(server.Name, server.Transport, McpProbeStatus.Error, LocalRpcFailureMessage("tools/list", reply), sw);
            if (!McpProtocol.TryParseToolsListResult(reply.ResultJson, out var pageResult))
                return ProbeFailure(server.Name, server.Transport, McpProbeStatus.Error, "tools/list 响应格式无效", sw);
            McpProtocol.AccumulateTools(pageResult.Tools, collected, seen, ref totalTools, McpProtocol.MaxTools, McpProtocol.MaxToolCount);
            string next = pageResult.NextCursor;
            if (next.Length == 0 || totalTools >= McpProtocol.MaxToolCount || !cursorsSeen.Add(next)) break;
            cursor = next;
        }
        var notes = new List<string>();
        int nextId = 2 + McpProtocol.MaxPages;

        var resources = new List<McpResourceInfo>();
        var resourceSeen = new HashSet<string>(StringComparer.Ordinal);
        var resourceCursors = new HashSet<string>(StringComparer.Ordinal);
        int totalResources = 0;
        int resourcePages = 0;
        if (initInfo.HasResourcesCapability)
        {
            string resourceCursor = string.Empty;
            for (int page = 0; page < McpProtocol.MaxResourcePages; page++)
            {
                int id = nextId++;
                await WriteProbeLineAsync(stdin, McpProtocol.ResourcesListRequest(id, resourceCursor), token).ConfigureAwait(false);
                var reply = await WaitForLocalRpcAsync(id, stdin, reader, stderrTail, token).ConfigureAwait(false);
                if (reply.Kind != McpRpcKind.Response)
                {
                    notes.Add(ProbeListFailureNote("resources/list", reply));
                    break;
                }
                if (!McpProtocol.TryParseResourcesListResult(reply.ResultJson, out var pageResult))
                {
                    notes.Add("resources/list 响应格式无效");
                    break;
                }
                resourcePages++;
                McpProtocol.AccumulateResources(pageResult.Resources, resources, resourceSeen, ref totalResources, McpProtocol.MaxResources, McpProtocol.MaxResourceCount);
                string next = pageResult.NextCursor;
                if (next.Length == 0 || totalResources >= McpProtocol.MaxResourceCount || !resourceCursors.Add(next)) break;
                resourceCursor = next;
            }
        }

        var prompts = new List<McpPromptInfo>();
        var promptSeen = new HashSet<string>(StringComparer.Ordinal);
        var promptCursors = new HashSet<string>(StringComparer.Ordinal);
        int totalPrompts = 0;
        int promptPages = 0;
        if (initInfo.HasPromptsCapability)
        {
            string promptCursor = string.Empty;
            for (int page = 0; page < McpProtocol.MaxPromptPages; page++)
            {
                int id = nextId++;
                await WriteProbeLineAsync(stdin, McpProtocol.PromptsListRequest(id, promptCursor), token).ConfigureAwait(false);
                var reply = await WaitForLocalRpcAsync(id, stdin, reader, stderrTail, token).ConfigureAwait(false);
                if (reply.Kind != McpRpcKind.Response)
                {
                    notes.Add(ProbeListFailureNote("prompts/list", reply));
                    break;
                }
                if (!McpProtocol.TryParsePromptsListResult(reply.ResultJson, out var pageResult))
                {
                    notes.Add("prompts/list 响应格式无效");
                    break;
                }
                promptPages++;
                McpProtocol.AccumulatePrompts(pageResult.Prompts, prompts, promptSeen, ref totalPrompts, McpProtocol.MaxPrompts, McpProtocol.MaxPromptCount);
                string next = pageResult.NextCursor;
                if (next.Length == 0 || totalPrompts >= McpProtocol.MaxPromptCount || !promptCursors.Add(next)) break;
                promptCursor = next;
            }
        }

        return McpProtocol.CreateSuccess(
            server.Name,
            server.Transport,
            protocolVersion,
            initInfo.ServerName,
            initInfo.ServerVersion,
            collected,
            totalTools,
            totalResources,
            (int)Math.Min(int.MaxValue, sw.ElapsedMilliseconds),
            DateTimeOffset.Now,
            initInfo.Capabilities,
            initInfo.InstructionsPreview,
            totalPrompts,
            resources,
            prompts,
            resourcePages,
            promptPages,
            notes);
    }

    static string ProbeListFailureNote(string method, McpRpcParseResult reply)
    {
        if (reply.Kind == McpRpcKind.ErrorResponse)
        {
            if (reply.ErrorCode == -32601) return method + " 不受支持：" + reply.Error;
            return method + " 失败：" + reply.Error;
        }
        if (reply.Kind == McpRpcKind.Invalid)
            return method + " 未返回有效响应" + (reply.Error.Length > 0 ? "：" + reply.Error : string.Empty);
        return method + " 未返回有效响应";
    }

    static string LocalRpcFailureMessage(string method, McpRpcParseResult reply)
    {
        if (reply.Kind == McpRpcKind.ErrorResponse) return method + " 失败：" + reply.Error;
        if (reply.Kind == McpRpcKind.Invalid)
            return method + " 未返回有效响应" + (reply.Error.Length > 0 ? "：" + reply.Error : string.Empty);
        return method + " 未返回有效响应";
    }

    async Task<McpRpcParseResult> WaitForLocalRpcAsync(
        int id,
        StreamWriter stdin,
        McpLineReader reader,
        ProbeStderrTail stderrTail,
        CancellationToken token)
    {
        while (true)
        {
            var line = await reader.ReadLineAsync(token).ConfigureAwait(false);
            if (line.Eof)
            {
                string tail = stderrTail.Snapshot();
                return McpRpcParseResult.Invalid("MCP 进程提前退出（EOF）" + (tail.Length > 0 ? "：" + tail : string.Empty));
            }
            if (line.Oversized)
                return McpRpcParseResult.Invalid("响应行超过 1 MB 上限");
            var parsed = McpProtocol.ParseLine(line.Line, id);
            if (parsed.Kind is McpRpcKind.Response or McpRpcKind.ErrorResponse) return parsed;
            if (parsed.Kind == McpRpcKind.ServerRequest)
            {
                if (string.Equals(parsed.Method, "ping", StringComparison.Ordinal))
                {
                    try { await WriteProbeLineAsync(stdin, McpProtocol.PingResponse(parsed.Id), token).ConfigureAwait(false); } catch { }
                }
                continue;
            }
            // 通知、id 不匹配的响应、非 JSON 日志行：继续等待匹配响应，直到超时
        }
    }

    // ---------------------------------------------------------------- remote streamable http

    sealed class ProbeBodyTooLargeException : Exception
    {
    }

    async Task<McpProbeResult> ProbeRemoteMcpAsync(McpServer server, Stopwatch sw, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(McpProtocol.DefaultTimeoutMs);
        var token = timeoutCts.Token;
        try
        {
            McpRpcParseResult initReply;
            string? sessionId;
            using (var response = await SendRemoteMcpAsync(server, McpProtocol.InitializeRequest(1), null, token).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                    return ProbeFailure(server.Name, server.Transport, McpProbeStatus.Error, McpProtocol.DescribeHttpError((int)response.StatusCode), sw);
                sessionId = ReadMcpSessionId(response);
                initReply = await ReadRemoteRpcAsync(response, 1, token).ConfigureAwait(false);
            }
            if (initReply.Kind == McpRpcKind.ErrorResponse)
                return ProbeFailure(server.Name, server.Transport, McpProbeStatus.Error, "initialize 失败：" + initReply.Error, sw);
            if (initReply.Kind != McpRpcKind.Response)
                return ProbeFailure(server.Name, server.Transport, McpProbeStatus.Error, "initialize 未返回有效响应" + (initReply.Error.Length > 0 ? "：" + initReply.Error : string.Empty), sw);
            if (!McpProtocol.TryParseInitializeResult(initReply.ResultJson, out var initInfo))
                return ProbeFailure(server.Name, server.Transport, McpProbeStatus.Error, "initialize 响应格式无效", sw);
            string protocolVersion = initInfo.ProtocolVersion.Length > 0 ? initInfo.ProtocolVersion : McpProtocol.ProtocolVersion;

            // notifications/initialized：规范返回 202，部分无状态服务返回 200/204/400/404/405，均不阻塞后续 tools/list
            using (var notifResponse = await SendRemoteMcpAsync(server, McpProtocol.InitializedNotification(), sessionId, token).ConfigureAwait(false))
            {
                int code = (int)notifResponse.StatusCode;
                if (code is 401 or 403 or 429 || code >= 500)
                    return ProbeFailure(server.Name, server.Transport, McpProbeStatus.Error, "notifications/initialized 失败：" + McpProtocol.DescribeHttpError(code), sw);
            }

            var collected = new List<McpToolInfo>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var cursorsSeen = new HashSet<string>(StringComparer.Ordinal);
            int totalTools = 0;
            string cursor = string.Empty;
            for (int page = 0; page < McpProtocol.MaxPages; page++)
            {
                int id = 2 + page;
                string body = McpProtocol.ToolsListRequest(id, cursor);
                McpRpcParseResult reply;
                using (var response = await SendRemoteMcpAsync(server, body, sessionId, token).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        string label = page == 0 ? "tools/list" : "tools/list（分页）";
                        return ProbeFailure(server.Name, server.Transport, McpProbeStatus.Error, label + " 失败：" + McpProtocol.DescribeHttpError((int)response.StatusCode), sw);
                    }
                    string? nextSession = ReadMcpSessionId(response);
                    if (nextSession is not null) sessionId = nextSession;
                    reply = await ReadRemoteRpcAsync(response, id, token).ConfigureAwait(false);
                }
                if (reply.Kind != McpRpcKind.Response)
                    return ProbeFailure(server.Name, server.Transport, McpProbeStatus.Error, LocalRpcFailureMessage("tools/list", reply), sw);
                if (!McpProtocol.TryParseToolsListResult(reply.ResultJson, out var pageResult))
                    return ProbeFailure(server.Name, server.Transport, McpProbeStatus.Error, "tools/list 响应格式无效", sw);
                McpProtocol.AccumulateTools(pageResult.Tools, collected, seen, ref totalTools, McpProtocol.MaxTools, McpProtocol.MaxToolCount);
                string next = pageResult.NextCursor;
                if (next.Length == 0 || totalTools >= McpProtocol.MaxToolCount || !cursorsSeen.Add(next)) break;
                cursor = next;
            }

            var notes = new List<string>();
            int nextId = 2 + McpProtocol.MaxPages;

            var resources = new List<McpResourceInfo>();
            var resourceSeen = new HashSet<string>(StringComparer.Ordinal);
            var resourceCursors = new HashSet<string>(StringComparer.Ordinal);
            int totalResources = 0;
            int resourcePages = 0;
            if (initInfo.HasResourcesCapability)
            {
                string resourceCursor = string.Empty;
                for (int page = 0; page < McpProtocol.MaxResourcePages; page++)
                {
                    int id = nextId++;
                    string body = McpProtocol.ResourcesListRequest(id, resourceCursor);
                    McpRpcParseResult reply = McpRpcParseResult.Invalid("空响应");
                    bool failed = false;
                    string failureNote = string.Empty;
                    using (var response = await SendRemoteMcpAsync(server, body, sessionId, token).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            failed = true;
                            failureNote = "resources/list 失败：" + McpProtocol.DescribeHttpError((int)response.StatusCode);
                        }
                        else
                        {
                            string? nextSession = ReadMcpSessionId(response);
                            if (nextSession is not null) sessionId = nextSession;
                            reply = await ReadRemoteRpcAsync(response, id, token).ConfigureAwait(false);
                        }
                    }
                    if (failed)
                    {
                        notes.Add(failureNote);
                        break;
                    }
                    if (reply.Kind != McpRpcKind.Response)
                    {
                        notes.Add(ProbeListFailureNote("resources/list", reply));
                        break;
                    }
                    if (!McpProtocol.TryParseResourcesListResult(reply.ResultJson, out var pageResult))
                    {
                        notes.Add("resources/list 响应格式无效");
                        break;
                    }
                    resourcePages++;
                    McpProtocol.AccumulateResources(pageResult.Resources, resources, resourceSeen, ref totalResources, McpProtocol.MaxResources, McpProtocol.MaxResourceCount);
                    string next = pageResult.NextCursor;
                    if (next.Length == 0 || totalResources >= McpProtocol.MaxResourceCount || !resourceCursors.Add(next)) break;
                    resourceCursor = next;
                }
            }

            var prompts = new List<McpPromptInfo>();
            var promptSeen = new HashSet<string>(StringComparer.Ordinal);
            var promptCursors = new HashSet<string>(StringComparer.Ordinal);
            int totalPrompts = 0;
            int promptPages = 0;
            if (initInfo.HasPromptsCapability)
            {
                string promptCursor = string.Empty;
                for (int page = 0; page < McpProtocol.MaxPromptPages; page++)
                {
                    int id = nextId++;
                    string body = McpProtocol.PromptsListRequest(id, promptCursor);
                    McpRpcParseResult reply = McpRpcParseResult.Invalid("空响应");
                    bool failed = false;
                    string failureNote = string.Empty;
                    using (var response = await SendRemoteMcpAsync(server, body, sessionId, token).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            failed = true;
                            failureNote = "prompts/list 失败：" + McpProtocol.DescribeHttpError((int)response.StatusCode);
                        }
                        else
                        {
                            string? nextSession = ReadMcpSessionId(response);
                            if (nextSession is not null) sessionId = nextSession;
                            reply = await ReadRemoteRpcAsync(response, id, token).ConfigureAwait(false);
                        }
                    }
                    if (failed)
                    {
                        notes.Add(failureNote);
                        break;
                    }
                    if (reply.Kind != McpRpcKind.Response)
                    {
                        notes.Add(ProbeListFailureNote("prompts/list", reply));
                        break;
                    }
                    if (!McpProtocol.TryParsePromptsListResult(reply.ResultJson, out var pageResult))
                    {
                        notes.Add("prompts/list 响应格式无效");
                        break;
                    }
                    promptPages++;
                    McpProtocol.AccumulatePrompts(pageResult.Prompts, prompts, promptSeen, ref totalPrompts, McpProtocol.MaxPrompts, McpProtocol.MaxPromptCount);
                    string next = pageResult.NextCursor;
                    if (next.Length == 0 || totalPrompts >= McpProtocol.MaxPromptCount || !promptCursors.Add(next)) break;
                    promptCursor = next;
                }
            }

            return McpProtocol.CreateSuccess(
                server.Name,
                server.Transport,
                protocolVersion,
                initInfo.ServerName,
                initInfo.ServerVersion,
                collected,
                totalTools,
                totalResources,
                (int)Math.Min(int.MaxValue, sw.ElapsedMilliseconds),
                DateTimeOffset.Now,
                initInfo.Capabilities,
                initInfo.InstructionsPreview,
                totalPrompts,
                resources,
                prompts,
                resourcePages,
                promptPages,
                notes);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return ProbeFailure(server.Name, server.Transport, McpProbeStatus.Error, "探测已取消", sw);
        }
        catch (OperationCanceledException)
        {
            return McpProtocol.CreateFailure(
                server.Name,
                server.Transport,
                McpProbeStatus.Timeout,
                "探测超时（" + (McpProtocol.DefaultTimeoutMs / 1000).ToString(CultureInfo.InvariantCulture) + " 秒）",
                (int)Math.Min(int.MaxValue, sw.ElapsedMilliseconds),
                DateTimeOffset.Now);
        }
        catch (HttpRequestException ex)
        {
            return ProbeFailure(server.Name, server.Transport, McpProbeStatus.Error, "网络请求失败：" + ProbeExceptionText(ex), sw);
        }
        catch (Exception ex)
        {
            return ProbeFailure(server.Name, server.Transport, McpProbeStatus.Error, "远程探测失败：" + ProbeExceptionText(ex), sw);
        }
    }

    static async Task<HttpResponseMessage> SendRemoteMcpAsync(McpServer server, string body, string? sessionId, CancellationToken token)
    {
        var spec = McpProtocol.BuildRemoteRequest(server, body, sessionId, Environment.GetEnvironmentVariable);
        if (spec.Url.Length == 0) throw new InvalidOperationException("远程 MCP 地址无效");
        using var request = new HttpRequestMessage(HttpMethod.Post, spec.Url);
        var content = new ByteArrayContent(McpUtf8NoBom.GetBytes(spec.Body));
        foreach (var header in spec.Headers)
        {
            if (string.Equals(header.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                continue;
            }
            if (!request.Headers.TryAddWithoutValidation(header.Key, header.Value))
                content.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
        request.Content = content;
        return await McpHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
    }

    static string? ReadMcpSessionId(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Mcp-Session-Id", out var values)) return null;
        foreach (string raw in values)
        {
            string s = (raw ?? string.Empty).Trim();
            if (s.Length == 0 || s.Length > 256) continue;
            bool bad = false;
            for (int i = 0; i < s.Length; i++)
            {
                if (char.IsControl(s[i]))
                {
                    bad = true;
                    break;
                }
            }
            if (!bad) return s;
        }
        return null;
    }

    static async Task<McpRpcParseResult> ReadRemoteRpcAsync(HttpResponseMessage response, int expectedId, CancellationToken token)
    {
        string mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
        if (mediaType.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
            return await ReadSseRpcAsync(response, expectedId, token).ConfigureAwait(false);

        string body;
        try
        {
            body = await ReadProbeBodyLimitedAsync(response.Content, McpProtocol.MaxResponseBytes, token).ConfigureAwait(false);
        }
        catch (ProbeBodyTooLargeException)
        {
            return McpRpcParseResult.Invalid("响应超过 2 MB 上限");
        }
        if (!McpProtocol.TryParseRemoteBody(mediaType, body, expectedId, out var parsed, out string error))
            return McpRpcParseResult.Invalid(error);
        return parsed;
    }

    static async Task<string> ReadProbeBodyLimitedAsync(HttpContent content, int maxBytes, CancellationToken token)
    {
        await using var stream = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var ms = new MemoryStream();
        byte[] buffer = new byte[16 * 1024];
        int total = 0;
        while (true)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false);
            if (n <= 0) break;
            total += n;
            if (total > maxBytes) throw new ProbeBodyTooLargeException();
            ms.Write(buffer, 0, n);
        }
        return McpUtf8NoBom.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    static async Task<McpRpcParseResult> ReadSseRpcAsync(HttpResponseMessage response, int expectedId, CancellationToken token)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var reader = new StreamReader(stream, McpUtf8NoBom, detectEncodingFromByteOrderMarks: false, bufferSize: 4096);
        var collector = new McpSseResponseCollector(expectedId);
        long bytesRead = 0;
        while (!collector.Done)
        {
            string? line = await reader.ReadLineAsync(token).ConfigureAwait(false);
            if (line is null) break;
            bytesRead += McpUtf8NoBom.GetByteCount(line) + 1;
            if (bytesRead > McpProtocol.MaxResponseBytes)
                return McpRpcParseResult.Invalid("响应超过 2 MB 上限");
            collector.FeedLine(line);
        }
        if (!collector.Done) collector.Complete();
        if (collector.Reply is { } reply) return reply;
        return McpRpcParseResult.Invalid(collector.Error.Length > 0 ? collector.Error : "SSE 响应中没有匹配的 JSON-RPC 消息");
    }

    // ---------------------------------------------------------------- resources/read & prompts/get

    sealed record McpCallOutcome(McpRpcParseResult? Reply, string Error = "")
    {
        public bool HasReply => Error.Length == 0 && Reply is not null;
        public static McpCallOutcome Fail(string error) => new(null, error);
    }

    static string ValidateCallableMcpServer(McpServer? server, out string transport)
    {
        transport = NormalizeProbeTransport(server?.Transport);
        if (server is null) return "MCP 配置为空";
        if (!server.Enabled) return "MCP 已禁用，无法访问";
        if (transport == "local")
            return ExtensionsCatalog.ValidateCommand(server.Command);
        if (transport == "remote")
            return ExtensionsCatalog.ValidateUrl(server.Url);
        return "不支持的 MCP 传输类型：" + (server.Transport ?? string.Empty);
    }

    public async Task<McpResourceReadResult> ReadMcpResourceAsync(McpServer server, string uri, CancellationToken ct)
    {
        string safeUri = (uri ?? string.Empty).Trim();
        if (safeUri.Length > McpProtocol.MaxResourceUriChars) safeUri = safeUri[..McpProtocol.MaxResourceUriChars];
        if (safeUri.Length == 0) return McpResourceReadResult.Failure("资源 URI 不能为空");
        string validation = ValidateCallableMcpServer(server, out string transport);
        if (validation.Length > 0) return McpResourceReadResult.Failure(validation);
        try
        {
            Func<int, string> build = id => McpProtocol.ResourcesReadRequest(id, safeUri);
            McpCallOutcome outcome = transport == "local"
                ? await CallLocalMcpAsync(server, "读取资源", build, ct).ConfigureAwait(false)
                : await CallRemoteMcpAsync(server, "读取资源", build, ct).ConfigureAwait(false);
            if (!outcome.HasReply)
                return McpResourceReadResult.Failure(string.IsNullOrWhiteSpace(outcome.Error) ? "读取资源失败" : outcome.Error);
            var reply = outcome.Reply!;
            if (reply.Kind != McpRpcKind.Response)
                return McpResourceReadResult.Failure(McpProtocol.DescribeCallFailure("读取资源", "resources/read", reply));
            if (!McpProtocol.TryParseResourcesReadResult(reply.ResultJson, out var parsed))
                return McpResourceReadResult.Failure("读取资源失败：resources/read 响应格式无效");
            return parsed;
        }
        catch (Exception ex)
        {
            return McpResourceReadResult.Failure("读取资源失败：" + ProbeExceptionText(ex));
        }
    }

    public async Task<McpPromptResult> GetMcpPromptAsync(McpServer server, string promptName, IReadOnlyDictionary<string, string>? arguments, CancellationToken ct)
    {
        string safeName = McpProtocol.SanitizeText(promptName, McpProtocol.MaxCapNameChars);
        if (safeName.Length == 0) return McpPromptResult.Failure("提示名称不能为空");
        string validation = ValidateCallableMcpServer(server, out string transport);
        if (validation.Length > 0) return McpPromptResult.Failure(validation);
        try
        {
            Func<int, string> build = id => McpProtocol.PromptsGetRequest(id, safeName, arguments);
            McpCallOutcome outcome = transport == "local"
                ? await CallLocalMcpAsync(server, "获取提示", build, ct).ConfigureAwait(false)
                : await CallRemoteMcpAsync(server, "获取提示", build, ct).ConfigureAwait(false);
            if (!outcome.HasReply)
                return McpPromptResult.Failure(string.IsNullOrWhiteSpace(outcome.Error) ? "获取提示失败" : outcome.Error);
            var reply = outcome.Reply!;
            if (reply.Kind != McpRpcKind.Response)
                return McpPromptResult.Failure(McpProtocol.DescribeCallFailure("获取提示", "prompts/get", reply));
            if (!McpProtocol.TryParsePromptResult(reply.ResultJson, out var parsed))
                return McpPromptResult.Failure("获取提示失败：prompts/get 响应格式无效");
            return parsed;
        }
        catch (Exception ex)
        {
            return McpPromptResult.Failure("获取提示失败：" + ProbeExceptionText(ex));
        }
    }

    async Task<McpCallOutcome> CallLocalMcpAsync(
        McpServer server,
        string action,
        Func<int, string> buildRequest,
        CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(McpProtocol.DefaultTimeoutMs);
        var token = timeoutCts.Token;
        Process? process = null;
        StreamWriter? stdin = null;
        var stderrTail = new ProbeStderrTail(400);
        try
        {
            var psi = BuildLocalMcpStartInfo(server);
            process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            if (!process.Start())
                return McpCallOutcome.Fail(action + "失败：无法启动本地 MCP 进程：" + (server.Command is { Count: > 0 } ? server.Command[0] : server.Name));
            stdin = new StreamWriter(process.StandardInput.BaseStream, McpUtf8NoBom) { AutoFlush = true, NewLine = "\n" };
            var reader = new McpLineReader(process.StandardOutput, McpProtocol.MaxLineChars);
            _ = DrainProbeStderrAsync(process.StandardError, stderrTail, token);
            await WriteProbeLineAsync(stdin, McpProtocol.InitializeRequest(1), token).ConfigureAwait(false);
            var initReply = await WaitForLocalRpcAsync(1, stdin, reader, stderrTail, token).ConfigureAwait(false);
            if (initReply.Kind != McpRpcKind.Response)
                return McpCallOutcome.Fail(action + "失败：" + LocalRpcFailureMessage("initialize", initReply));
            if (!McpProtocol.TryParseInitializeResult(initReply.ResultJson, out _))
                return McpCallOutcome.Fail(action + "失败：initialize 响应格式无效");
            await WriteProbeLineAsync(stdin, McpProtocol.InitializedNotification(), token).ConfigureAwait(false);
            const int requestId = 2;
            await WriteProbeLineAsync(stdin, buildRequest(requestId), token).ConfigureAwait(false);
            var reply = await WaitForLocalRpcAsync(requestId, stdin, reader, stderrTail, token).ConfigureAwait(false);
            return new McpCallOutcome(reply);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return McpCallOutcome.Fail(action + "已取消");
        }
        catch (OperationCanceledException)
        {
            string detail = action + "超时（" + (McpProtocol.DefaultTimeoutMs / 1000).ToString(CultureInfo.InvariantCulture) + " 秒）";
            string tail = stderrTail.Snapshot();
            if (tail.Length > 0) detail += "；stderr：" + tail;
            return McpCallOutcome.Fail(detail);
        }
        catch (Exception ex)
        {
            string message = action + "失败：" + ProbeExceptionText(ex);
            string tail = stderrTail.Snapshot();
            if (tail.Length > 0) message += "；stderr：" + tail;
            return McpCallOutcome.Fail(message);
        }
        finally
        {
            CleanupLocalMcpProcess(process, stdin);
        }
    }

    async Task<McpCallOutcome> CallRemoteMcpAsync(
        McpServer server,
        string action,
        Func<int, string> buildRequest,
        CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(McpProtocol.DefaultTimeoutMs);
        var token = timeoutCts.Token;
        try
        {
            McpRpcParseResult initReply;
            string? sessionId;
            using (var response = await SendRemoteMcpAsync(server, McpProtocol.InitializeRequest(1), null, token).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                    return McpCallOutcome.Fail(action + "失败：" + McpProtocol.DescribeHttpError((int)response.StatusCode));
                sessionId = ReadMcpSessionId(response);
                initReply = await ReadRemoteRpcAsync(response, 1, token).ConfigureAwait(false);
            }
            if (initReply.Kind == McpRpcKind.ErrorResponse)
                return McpCallOutcome.Fail(action + "失败：initialize 失败：" + initReply.Error);
            if (initReply.Kind != McpRpcKind.Response)
                return McpCallOutcome.Fail(action + "失败：initialize 未返回有效响应" + (initReply.Error.Length > 0 ? "：" + initReply.Error : string.Empty));
            if (!McpProtocol.TryParseInitializeResult(initReply.ResultJson, out _))
                return McpCallOutcome.Fail(action + "失败：initialize 响应格式无效");

            using (var notifResponse = await SendRemoteMcpAsync(server, McpProtocol.InitializedNotification(), sessionId, token).ConfigureAwait(false))
            {
                int code = (int)notifResponse.StatusCode;
                if (code is 401 or 403 or 429 || code >= 500)
                    return McpCallOutcome.Fail(action + "失败：notifications/initialized 失败：" + McpProtocol.DescribeHttpError(code));
            }

            const int requestId = 2;
            using (var response = await SendRemoteMcpAsync(server, buildRequest(requestId), sessionId, token).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                    return McpCallOutcome.Fail(action + "失败：" + McpProtocol.DescribeHttpError((int)response.StatusCode));
                string? nextSession = ReadMcpSessionId(response);
                if (nextSession is not null) sessionId = nextSession;
                var reply = await ReadRemoteRpcAsync(response, requestId, token).ConfigureAwait(false);
                return new McpCallOutcome(reply);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return McpCallOutcome.Fail(action + "已取消");
        }
        catch (OperationCanceledException)
        {
            return McpCallOutcome.Fail(action + "超时（" + (McpProtocol.DefaultTimeoutMs / 1000).ToString(CultureInfo.InvariantCulture) + " 秒）");
        }
        catch (HttpRequestException ex)
        {
            return McpCallOutcome.Fail(action + "失败：网络请求失败：" + ProbeExceptionText(ex));
        }
        catch (Exception ex)
        {
            return McpCallOutcome.Fail(action + "失败：" + ProbeExceptionText(ex));
        }
    }
}
