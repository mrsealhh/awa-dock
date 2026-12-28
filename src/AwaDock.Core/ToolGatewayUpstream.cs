using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AwaDock.Core;

/// <summary>
/// 工具网关的上游 MCP 传输客户端抽象：用于执行 tools/call 与按需 tools/list 发现。
/// 默认实现 <see cref="McpUpstreamClient"/> 支持本地 stdio 与远程 Streamable HTTP；
/// 测试或宿主可替换为自定义实现。
/// </summary>
public interface IToolGatewayUpstreamClient
{
    /// <summary>对上游 MCP 服务器执行一次 tools/list（默认实现会自动翻页聚合，最多保留 McpProtocol.MaxToolCount 个）。</summary>
    Task<McpToolsPage> ListToolsAsync(McpServer server, CancellationToken ct);

    /// <summary>对上游 MCP 服务器执行一次 tools/call；返回 Response / ErrorResponse / Invalid。</summary>
    Task<McpRpcParseResult> CallToolAsync(McpServer server, string toolName, string argumentsJson, CancellationToken ct);
}

/// <summary>
/// 上游 MCP 客户端默认实现：本地服务器每次调用启动子进程走 stdio（initialize → initialized → 请求，结束强制清理进程树），
/// 远程服务器走 Streamable HTTP POST（支持 application/json 与 text/event-stream 以及 Mcp-Session-Id）。
/// 所有外部输入按上限裁剪；超时或取消由调用方传入的 CancellationToken 控制，本类保证进程清理。
/// </summary>
public sealed class McpUpstreamClient : IToolGatewayUpstreamClient
{
    static readonly UTF8Encoding Utf8NoBom = new(false);
    static readonly HttpClient Http = CreateHttpClient();

    static HttpClient CreateHttpClient()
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

    // ---------------------------------------------------------------- tools/list

    public async Task<McpToolsPage> ListToolsAsync(McpServer server, CancellationToken ct)
    {
        if (server is null) return new McpToolsPage(Array.Empty<McpToolInfo>(), string.Empty);
        string transport = NormalizeTransport(server.Transport);
        if (transport == "local")
        {
            return await ListLocalToolsAsync(server, ct).ConfigureAwait(false);
        }
        if (transport == "remote")
        {
            return await ListRemoteToolsAsync(server, ct).ConfigureAwait(false);
        }
        throw new InvalidOperationException("不支持的 MCP 传输类型：" + ToolHub.SanitizeText(server.Transport, 24));
    }

    async Task<McpToolsPage> ListLocalToolsAsync(McpServer server, CancellationToken ct)
    {
        using var session = await LocalStdioSession.StartAsync(server, ct).ConfigureAwait(false);
        return await session.ListToolsAsync(ct).ConfigureAwait(false);
    }

    async Task<McpToolsPage> ListRemoteToolsAsync(McpServer server, CancellationToken ct)
    {
        using var session = await RemoteHttpSession.ConnectAsync(server, ct).ConfigureAwait(false);
        return await session.ListToolsAsync(ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- tools/call

    public async Task<McpRpcParseResult> CallToolAsync(McpServer server, string toolName, string argumentsJson, CancellationToken ct)
    {
        if (server is null) return McpRpcParseResult.Invalid("MCP 配置为空");
        string transport = NormalizeTransport(server.Transport);
        if (transport == "local")
        {
            using var session = await LocalStdioSession.StartAsync(server, ct).ConfigureAwait(false);
            return await session.CallToolAsync(toolName, argumentsJson, ct).ConfigureAwait(false);
        }
        if (transport == "remote")
        {
            using var session = await RemoteHttpSession.ConnectAsync(server, ct).ConfigureAwait(false);
            return await session.CallToolAsync(toolName, argumentsJson, ct).ConfigureAwait(false);
        }
        return McpRpcParseResult.Invalid("不支持的 MCP 传输类型：" + ToolHub.SanitizeText(server.Transport, 24));
    }

    // ---------------------------------------------------------------- request builders

    internal static string BuildToolsCallRequest(int id, string toolName, string argumentsJson)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WriteNumber("id", id);
            w.WriteString("method", "tools/call");
            w.WriteStartObject("params");
            w.WriteString("name", toolName ?? string.Empty);
            w.WritePropertyName("arguments");
            if (IsJsonObject(argumentsJson))
            {
                w.WriteRawValue(argumentsJson, skipInputValidation: true);
            }
            else
            {
                w.WriteStartObject();
                w.WriteEndObject();
            }
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    static bool IsJsonObject(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json!);
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch
        {
            return false;
        }
    }

    internal static string NormalizeTransport(string? transport)
    {
        string t = (transport ?? string.Empty).Trim().ToLowerInvariant();
        return t.Length > 24 ? t[..24] : t;
    }

    // ---------------------------------------------------------------- local stdio session

    sealed class StderrTail
    {
        readonly object _lock = new();
        readonly char[] _buffer;
        int _length;

        public StderrTail(int capacity)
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

    sealed class LocalStdioSession : IDisposable
    {
        readonly Process _process;
        readonly StreamWriter _stdin;
        readonly McpLineReader _reader;
        readonly StderrTail _stderrTail = new(400);
        bool _disposed;

        LocalStdioSession(Process process)
        {
            _process = process;
            _stdin = new StreamWriter(process.StandardInput.BaseStream, Utf8NoBom) { AutoFlush = true, NewLine = "\n" };
            _reader = new McpLineReader(process.StandardOutput, McpProtocol.MaxLineChars);
        }

        public static async Task<LocalStdioSession> StartAsync(McpServer server, CancellationToken ct)
        {
            string validation = ExtensionsCatalog.ValidateCommand(server.Command);
            if (validation.Length > 0) throw new InvalidOperationException("MCP 命令配置无效：" + validation);
            ct.ThrowIfCancellationRequested();
            var psi = BuildStartInfo(server);
            var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            if (!process.Start()) throw new InvalidOperationException("无法启动本地 MCP 进程：" + server.Command[0]);
            var session = new LocalStdioSession(process);
            _ = DrainStderrAsync(process.StandardError, session._stderrTail);
            try
            {
                await session.InitializeAsync(ct).ConfigureAwait(false);
                return session;
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }

        async Task InitializeAsync(CancellationToken ct)
        {
            await WriteLineAsync(McpProtocol.InitializeRequest(1), ct).ConfigureAwait(false);
            var initReply = await WaitForRpcAsync(1, ct).ConfigureAwait(false);
            if (initReply.Kind == McpRpcKind.ErrorResponse)
                throw new InvalidOperationException("initialize 失败：" + initReply.Error);
            if (initReply.Kind != McpRpcKind.Response)
                throw new InvalidOperationException(initReply.Error.Length > 0 ? initReply.Error : "initialize 未返回有效响应");
            if (!McpProtocol.TryParseInitializeResult(initReply.ResultJson, out _))
                throw new InvalidOperationException("initialize 响应格式无效");
            await WriteLineAsync(McpProtocol.InitializedNotification(), ct).ConfigureAwait(false);
        }

        public async Task<McpToolsPage> ListToolsAsync(CancellationToken ct)
        {
            var collected = new List<McpToolInfo>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var cursorsSeen = new HashSet<string>(StringComparer.Ordinal);
            int totalTools = 0;
            string cursor = string.Empty;
            for (int page = 0; page < McpProtocol.MaxPages; page++)
            {
                int id = 2 + page;
                await WriteLineAsync(McpProtocol.ToolsListRequest(id, cursor), ct).ConfigureAwait(false);
                var reply = await WaitForRpcAsync(id, ct).ConfigureAwait(false);
                if (reply.Kind != McpRpcKind.Response)
                    throw new InvalidOperationException(reply.Kind == McpRpcKind.ErrorResponse ? "tools/list 失败：" + reply.Error : (reply.Error.Length > 0 ? reply.Error : "tools/list 未返回有效响应"));
                if (!McpProtocol.TryParseToolsListResult(reply.ResultJson, out var pageResult))
                    throw new InvalidOperationException("tools/list 响应格式无效");
                McpProtocol.AccumulateTools(pageResult.Tools, collected, seen, ref totalTools, McpProtocol.MaxToolCount, McpProtocol.MaxToolCount);
                string next = pageResult.NextCursor;
                if (next.Length == 0 || totalTools >= McpProtocol.MaxToolCount || !cursorsSeen.Add(next)) break;
                cursor = next;
            }
            return new McpToolsPage(collected, string.Empty);
        }

        public async Task<McpRpcParseResult> CallToolAsync(string toolName, string argumentsJson, CancellationToken ct)
        {
            const int id = 2;
            await WriteLineAsync(BuildToolsCallRequest(id, toolName, argumentsJson), ct).ConfigureAwait(false);
            return await WaitForRpcAsync(id, ct).ConfigureAwait(false);
        }

        async Task WriteLineAsync(string line, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            await _stdin.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
            await _stdin.FlushAsync(ct).ConfigureAwait(false);
        }

        async Task<McpRpcParseResult> WaitForRpcAsync(int expectedId, CancellationToken ct)
        {
            while (true)
            {
                var line = await _reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line.Eof)
                {
                    string tail = _stderrTail.Snapshot();
                    return McpRpcParseResult.Invalid("MCP 进程提前退出（EOF）" + (tail.Length > 0 ? "：" + tail : string.Empty));
                }
                if (line.Oversized)
                    return McpRpcParseResult.Invalid("响应行超过 1 MB 上限");
                var parsed = McpProtocol.ParseLine(line.Line, expectedId);
                if (parsed.Kind is McpRpcKind.Response or McpRpcKind.ErrorResponse) return parsed;
                if (parsed.Kind == McpRpcKind.ServerRequest)
                {
                    if (string.Equals(parsed.Method, "ping", StringComparison.Ordinal))
                    {
                        try { await WriteLineAsync(McpProtocol.PingResponse(parsed.Id), ct).ConfigureAwait(false); } catch { }
                    }
                    continue;
                }
                // 通知、id 不匹配的响应、非 JSON 日志行：继续等待匹配响应，直到超时或被取消。
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _stdin.Dispose(); } catch { }
            try
            {
                bool exited = false;
                try { exited = _process.HasExited; } catch { }
                if (!exited)
                {
                    try { exited = _process.WaitForExit(200); } catch { }
                }
                if (!exited)
                {
                    try { _process.Kill(entireProcessTree: true); } catch { }
                    try { _process.WaitForExit(1500); } catch { }
                }
            }
            catch
            {
            }
            try { _process.Dispose(); } catch { }
        }
    }

    static ProcessStartInfo BuildStartInfo(McpServer server)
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
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
            StandardInputEncoding = Utf8NoBom,
        };
        string cwd = Environment.CurrentDirectory;
        if (!string.IsNullOrWhiteSpace(cwd) && Directory.Exists(cwd)) psi.WorkingDirectory = cwd;
        bool isWindows = OperatingSystem.IsWindows();
        string resolved = ResolveExecutable(executable, isWindows);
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

    static string ResolveExecutable(string exe, bool isWindows)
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
            if (c is '^' or '&' or '|' or '<' or '>' or '(' or ')' or '%' or '!') sb.Append('^');
            sb.Append(c);
        }
        sb.Append('\\', backslashes * 2);
        sb.Append('"');
        return sb.ToString();
    }

    static async Task DrainStderrAsync(StreamReader stderr, StderrTail tail)
    {
        try
        {
            char[] buffer = new char[512];
            while (true)
            {
                int n = await stderr.ReadAsync(buffer.AsMemory(0, buffer.Length)).ConfigureAwait(false);
                if (n <= 0) break;
                tail.Append(new string(buffer, 0, n));
            }
        }
        catch
        {
            // 进程被清理或流关闭时忽略 stderr 读取异常
        }
    }

    // ---------------------------------------------------------------- remote streamable http session

    sealed class RemoteHttpSession : IDisposable
    {
        readonly McpServer _server;
        string? _sessionId;
        int _nextId = 2;

        RemoteHttpSession(McpServer server)
        {
            _server = server;
        }

        public static async Task<RemoteHttpSession> ConnectAsync(McpServer server, CancellationToken ct)
        {
            string urlError = ExtensionsCatalog.ValidateUrl(server.Url);
            if (urlError.Length > 0) throw new InvalidOperationException(urlError);
            var session = new RemoteHttpSession(server);
            try
            {
                await session.InitializeAsync(ct).ConfigureAwait(false);
                return session;
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }

        async Task InitializeAsync(CancellationToken ct)
        {
            McpRpcParseResult initReply;
            using (var response = await SendAsync(McpProtocol.InitializeRequest(1), null, ct).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                    throw new InvalidOperationException("initialize 失败：" + McpProtocol.DescribeHttpError((int)response.StatusCode));
                string? session = ReadSessionId(response);
                if (session is not null) _sessionId = session;
                initReply = await ReadRpcAsync(response, 1, ct).ConfigureAwait(false);
            }
            if (initReply.Kind == McpRpcKind.ErrorResponse)
                throw new InvalidOperationException("initialize 失败：" + initReply.Error);
            if (initReply.Kind != McpRpcKind.Response)
                throw new InvalidOperationException(initReply.Error.Length > 0 ? initReply.Error : "initialize 未返回有效响应");
            if (!McpProtocol.TryParseInitializeResult(initReply.ResultJson, out _))
                throw new InvalidOperationException("initialize 响应格式无效");

            // notifications/initialized：规范返回 202，部分无状态服务返回 200/204/4xx，均不阻塞后续调用。
            using (var notif = await SendAsync(McpProtocol.InitializedNotification(), _sessionId, ct).ConfigureAwait(false))
            {
                int code = (int)notif.StatusCode;
                if (code is 401 or 403 or 429 || code >= 500)
                    throw new InvalidOperationException("notifications/initialized 失败：" + McpProtocol.DescribeHttpError(code));
            }
        }

        public async Task<McpToolsPage> ListToolsAsync(CancellationToken ct)
        {
            var collected = new List<McpToolInfo>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var cursorsSeen = new HashSet<string>(StringComparer.Ordinal);
            int totalTools = 0;
            string cursor = string.Empty;
            for (int page = 0; page < McpProtocol.MaxPages; page++)
            {
                int id = _nextId++;
                string body = McpProtocol.ToolsListRequest(id, cursor);
                McpRpcParseResult reply;
                using (var response = await SendAsync(body, _sessionId, ct).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                        throw new InvalidOperationException("tools/list 失败：" + McpProtocol.DescribeHttpError((int)response.StatusCode));
                    string? nextSession = ReadSessionId(response);
                    if (nextSession is not null) _sessionId = nextSession;
                    reply = await ReadRpcAsync(response, id, ct).ConfigureAwait(false);
                }
                if (reply.Kind != McpRpcKind.Response)
                    throw new InvalidOperationException(reply.Kind == McpRpcKind.ErrorResponse ? "tools/list 失败：" + reply.Error : (reply.Error.Length > 0 ? reply.Error : "tools/list 未返回有效响应"));
                if (!McpProtocol.TryParseToolsListResult(reply.ResultJson, out var pageResult))
                    throw new InvalidOperationException("tools/list 响应格式无效");
                McpProtocol.AccumulateTools(pageResult.Tools, collected, seen, ref totalTools, McpProtocol.MaxToolCount, McpProtocol.MaxToolCount);
                string next = pageResult.NextCursor;
                if (next.Length == 0 || totalTools >= McpProtocol.MaxToolCount || !cursorsSeen.Add(next)) break;
                cursor = next;
            }
            return new McpToolsPage(collected, string.Empty);
        }

        public async Task<McpRpcParseResult> CallToolAsync(string toolName, string argumentsJson, CancellationToken ct)
        {
            int id = _nextId++;
            string body = BuildToolsCallRequest(id, toolName, argumentsJson);
            using var response = await SendAsync(body, _sessionId, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return McpRpcParseResult.Invalid("上游 MCP 返回 " + McpProtocol.DescribeHttpError((int)response.StatusCode));
            string? nextSession = ReadSessionId(response);
            if (nextSession is not null) _sessionId = nextSession;
            return await ReadRpcAsync(response, id, ct).ConfigureAwait(false);
        }

        async Task<HttpResponseMessage> SendAsync(string body, string? sessionId, CancellationToken ct)
        {
            var spec = McpProtocol.BuildRemoteRequest(_server, body, sessionId, Environment.GetEnvironmentVariable);
            if (spec.Url.Length == 0) throw new InvalidOperationException("远程 MCP 地址无效");
            using var request = new HttpRequestMessage(HttpMethod.Post, spec.Url);
            var content = new ByteArrayContent(Utf8NoBom.GetBytes(spec.Body));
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
            return await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }

        static string? ReadSessionId(HttpResponseMessage response)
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

        static async Task<McpRpcParseResult> ReadRpcAsync(HttpResponseMessage response, int expectedId, CancellationToken ct)
        {
            string mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
            if (mediaType.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
                return await ReadSseRpcAsync(response, expectedId, ct).ConfigureAwait(false);

            string body;
            try
            {
                body = await ReadBodyLimitedAsync(response.Content, McpProtocol.MaxResponseBytes, ct).ConfigureAwait(false);
            }
            catch (BodyTooLargeException)
            {
                return McpRpcParseResult.Invalid("响应超过 2 MB 上限");
            }
            if (!McpProtocol.TryParseRemoteBody(mediaType, body, expectedId, out var parsed, out string error))
                return McpRpcParseResult.Invalid(error);
            return parsed;
        }

        static async Task<string> ReadBodyLimitedAsync(HttpContent content, int maxBytes, CancellationToken ct)
        {
            await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var ms = new MemoryStream();
            byte[] buffer = new byte[16 * 1024];
            int total = 0;
            while (true)
            {
                int n = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                if (n <= 0) break;
                total += n;
                if (total > maxBytes) throw new BodyTooLargeException();
                ms.Write(buffer, 0, n);
            }
            return Utf8NoBom.GetString(ms.GetBuffer(), 0, (int)ms.Length);
        }

        static async Task<McpRpcParseResult> ReadSseRpcAsync(HttpResponseMessage response, int expectedId, CancellationToken ct)
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Utf8NoBom, detectEncodingFromByteOrderMarks: false, bufferSize: 4096);
            var collector = new McpSseResponseCollector(expectedId);
            long bytesRead = 0;
            while (!collector.Done)
            {
                string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null) break;
                bytesRead += Utf8NoBom.GetByteCount(line) + 1;
                if (bytesRead > McpProtocol.MaxResponseBytes)
                    return McpRpcParseResult.Invalid("响应超过 2 MB 上限");
                collector.FeedLine(line);
            }
            if (!collector.Done) collector.Complete();
            if (collector.Reply is { } reply) return reply;
            return McpRpcParseResult.Invalid(collector.Error.Length > 0 ? collector.Error : "SSE 响应中没有匹配的 JSON-RPC 消息");
        }

        public void Dispose()
        {
        }
    }

    sealed class BodyTooLargeException : Exception
    {
    }
}
