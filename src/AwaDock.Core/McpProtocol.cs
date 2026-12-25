using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AwaDock.Core;

/// <summary>一次 MCP 探测的结果状态。</summary>
public enum McpProbeStatus
{
    Ok,
    Error,
    Disabled,
    Unsupported,
    Timeout,
}

/// <summary>MCP（JSON-RPC 2.0）单行消息的分类。</summary>
public enum McpRpcKind
{
    Response,
    ErrorResponse,
    Notification,
    ServerRequest,
    OtherResponse,
    Invalid,
}

/// <summary>MCP 工具列表中的单个工具（已清洗并裁剪）。</summary>
public sealed record McpToolInfo(string Name, string Description, string InputSchemaPreview = "");

/// <summary>MCP 服务器在 initialize 响应中声明的能力开关（tools / resources / prompts）。</summary>
public sealed record McpServerCapabilities(bool Tools, bool Resources, bool Prompts)
{
    public static readonly McpServerCapabilities None = new(false, false, false);

    public static readonly McpServerCapabilities ToolsOnly = new(true, false, false);

    public bool Any => Tools || Resources || Prompts;
}

/// <summary>MCP 资源列表中的单个资源（已清洗并裁剪）。</summary>
public sealed record McpResourceInfo(
    string Uri,
    string Name,
    string Title = "",
    string Description = "",
    string MimeType = "");

/// <summary>MCP 提示（prompt）列表中的单个提示（已清洗并裁剪）。</summary>
public sealed record McpPromptInfo(
    string Name,
    string Title = "",
    string Description = "",
    int ArgumentsCount = 0);

/// <summary>一个 MCP 服务器的一次探测结果（纯数据，可缓存展示）。</summary>
public sealed record McpProbeResult(
    string ServerName,
    string Transport,
    McpProbeStatus Status,
    string ProtocolVersion,
    string ServerDisplayName,
    string ServerVersion,
    int ToolCount,
    IReadOnlyList<McpToolInfo> Tools,
    int ResourcesCount,
    string Error,
    int DurationMs,
    string ProbedAtLabel,
    McpServerCapabilities? ServerCapabilities = null,
    string ServerInstructions = "",
    int PromptsCount = 0,
    IReadOnlyList<McpResourceInfo>? Resources = null,
    IReadOnlyList<McpPromptInfo>? Prompts = null,
    int ResourcePages = 0,
    int PromptPages = 0,
    IReadOnlyList<string>? PartialNotes = null)
{
    public bool IsOk => Status == McpProbeStatus.Ok;
    public bool ToolsTruncated => ToolCount > Tools.Count;
    public bool ResourcesTruncated => ResourcesCount > ResourceItems.Count;
    public bool PromptsTruncated => PromptsCount > PromptItems.Count;
    public McpServerCapabilities Capabilities => ServerCapabilities ?? McpServerCapabilities.None;
    public IReadOnlyList<McpResourceInfo> ResourceItems => Resources ?? Array.Empty<McpResourceInfo>();
    public IReadOnlyList<McpPromptInfo> PromptItems => Prompts ?? Array.Empty<McpPromptInfo>();
    public IReadOnlyList<string> NoteItems => PartialNotes ?? Array.Empty<string>();
    public bool HasNotes => NoteItems.Count > 0;
}

/// <summary>initialize 响应解析结果。</summary>
public sealed record McpInitializeResult(
    string ProtocolVersion,
    string ServerName,
    string ServerVersion,
    bool HasToolsCapability,
    string InstructionsPreview = "",
    bool HasResourcesCapability = false,
    bool HasPromptsCapability = false)
{
    public McpServerCapabilities Capabilities => new(HasToolsCapability, HasResourcesCapability, HasPromptsCapability);
}

/// <summary>tools/list 单页解析结果。</summary>
public sealed record McpToolsPage(IReadOnlyList<McpToolInfo> Tools, string NextCursor);

/// <summary>resources/list 单页解析结果。</summary>
public sealed record McpResourcesPage(IReadOnlyList<McpResourceInfo> Resources, string NextCursor);

/// <summary>prompts/list 单页解析结果。</summary>
public sealed record McpPromptsPage(IReadOnlyList<McpPromptInfo> Prompts, string NextCursor);

/// <summary>单行 JSON-RPC 消息的解析结果。</summary>
public sealed record McpRpcParseResult(
    McpRpcKind Kind,
    int Id,
    bool HasId,
    string Method,
    string ResultJson,
    string Error,
    int ErrorCode)
{
    public bool IsError => Kind == McpRpcKind.ErrorResponse;

    public static McpRpcParseResult Invalid(string error) =>
        new(McpRpcKind.Invalid, 0, false, string.Empty, string.Empty, error ?? string.Empty, 0);
}

/// <summary>远程 MCP 的 HTTP 请求描述（纯数据，由宿主负责发送）。</summary>
public sealed record McpHttpRequestSpec(
    string Method,
    string Url,
    IReadOnlyList<KeyValuePair<string, string>> Headers,
    string Body);

/// <summary>带长度上限的单行读取结果。</summary>
public sealed record McpLineReadResult(bool Eof, bool Oversized, string Line)
{
    public static readonly McpLineReadResult End = new(true, false, string.Empty);
}

/// <summary>
/// 有长度上限的行读取器：在固定大小缓冲上按行切分，超长行被整体丢弃并标记 Oversized，
/// 后续行仍可继续读取。AOT 安全、不依赖反射。
/// </summary>
public sealed class McpLineReader
{
    readonly TextReader _reader;
    readonly int _maxChars;
    readonly char[] _buffer = new char[2048];
    int _pos;
    int _len;
    bool _eof;

    public McpLineReader(TextReader? reader, int maxChars = McpProtocol.MaxLineChars)
    {
        _reader = reader ?? TextReader.Null;
        _maxChars = Math.Max(16, maxChars);
    }

    public async Task<McpLineReadResult> ReadLineAsync(CancellationToken ct)
    {
        var sb = new StringBuilder();
        bool any = false;
        bool oversized = false;
        while (true)
        {
            if (_pos >= _len)
            {
                if (_eof) break;
                ct.ThrowIfCancellationRequested();
                _len = await _reader.ReadAsync(_buffer.AsMemory(0, _buffer.Length), ct).ConfigureAwait(false);
                _pos = 0;
                if (_len <= 0)
                {
                    _len = 0;
                    _eof = true;
                    break;
                }
            }
            char c = _buffer[_pos++];
            any = true;
            if (c == '\n')
                return new McpLineReadResult(false, oversized, oversized ? string.Empty : TrimCr(sb));
            if (oversized) continue;
            if (sb.Length >= _maxChars)
            {
                oversized = true;
                sb.Clear();
                continue;
            }
            sb.Append(c);
        }
        if (!any && sb.Length == 0) return McpLineReadResult.End;
        return new McpLineReadResult(false, oversized, oversized ? string.Empty : TrimCr(sb));
    }

    static string TrimCr(StringBuilder sb)
    {
        if (sb.Length > 0 && sb[^1] == '\r') sb.Length--;
        return sb.ToString();
    }
}

/// <summary>解析 SSE（text/event-stream）块：把 data 行合并为事件消息。</summary>
public sealed class McpSseParser
{
    readonly StringBuilder _data = new();
    readonly int _maxEventChars;
    bool _oversized;
    bool _hasDataLine;

    public McpSseParser(int maxEventChars = McpProtocol.MaxLineChars)
    {
        _maxEventChars = Math.Max(64, maxEventChars);
    }

    /// <summary>当前或刚完成的事件超过上限。</summary>
    public bool OversizedEvent { get; private set; }

    /// <summary>喂入一行（不含换行）；事件完成时返回 true 并输出 data 消息。</summary>
    public bool FeedLine(string? line, out string message)
    {
        message = string.Empty;
        string s = (line ?? string.Empty).TrimEnd('\r');
        if (s.Length == 0)
        {
            if (_oversized)
            {
                OversizedEvent = true;
                _oversized = false;
                _data.Clear();
                _hasDataLine = false;
                return false;
            }
            if (!_hasDataLine) return false;
            message = _data.ToString();
            _data.Clear();
            _hasDataLine = false;
            return true;
        }
        if (s[0] == ':') return false;
        int colon = s.IndexOf(':');
        string field = colon < 0 ? s : s[..colon];
        string value = colon < 0 ? string.Empty : s[(colon + 1)..];
        if (value.Length > 0 && value[0] == ' ') value = value[1..];
        if (!string.Equals(field, "data", StringComparison.Ordinal)) return false;
        if (_oversized) return false;
        int add = value.Length + (_hasDataLine ? 1 : 0);
        if (_data.Length + add > _maxEventChars)
        {
            _oversized = true;
            OversizedEvent = true;
            _data.Clear();
            _hasDataLine = false;
            return false;
        }
        if (_hasDataLine) _data.Append('\n');
        _data.Append(value);
        _hasDataLine = true;
        return false;
    }

    /// <summary>流结束时冲刷未以空行终止的事件。</summary>
    public bool Flush(out string message)
    {
        message = string.Empty;
        if (_oversized)
        {
            OversizedEvent = true;
            _oversized = false;
            _data.Clear();
            _hasDataLine = false;
            return false;
        }
        if (!_hasDataLine) return false;
        message = _data.ToString();
        _data.Clear();
        _hasDataLine = false;
        return true;
    }

    public bool ConsumeOversized()
    {
        bool v = OversizedEvent;
        OversizedEvent = false;
        return v;
    }
}

/// <summary>
/// 增量收集 SSE 事件中的 JSON-RPC 响应，找到与请求 id 匹配的响应后即停止。
/// </summary>
public sealed class McpSseResponseCollector
{
    readonly McpSseParser _parser;
    readonly int _expectedId;
    int _events;
    bool _sawMismatch;
    bool _sawOther;
    bool _sawInvalid;

    public McpSseResponseCollector(int expectedId, int maxEventChars = McpProtocol.MaxLineChars)
    {
        _expectedId = expectedId;
        _parser = new McpSseParser(maxEventChars);
    }

    public McpRpcParseResult? Reply { get; private set; }
    public string Error { get; private set; } = string.Empty;
    public bool Done => Reply is not null || Error.Length > 0;

    public void FeedLine(string? line)
    {
        if (Done) return;
        if (_parser.FeedLine(line, out string message))
        {
            if (_parser.ConsumeOversized())
            {
                Error = "SSE 事件超过 " + McpProtocol.MaxLineChars + " 字符上限";
                return;
            }
            _events++;
            if (_events > McpProtocol.MaxSseEvents)
            {
                Error = "SSE 事件数量超过 " + McpProtocol.MaxSseEvents + " 个上限";
                return;
            }
            Handle(message);
            return;
        }
        if (_parser.ConsumeOversized())
            Error = "SSE 事件超过 " + McpProtocol.MaxLineChars + " 字符上限";
    }

    public void Complete()
    {
        if (Done) return;
        if (_parser.Flush(out string tail))
        {
            _events++;
            if (_events > McpProtocol.MaxSseEvents)
            {
                Error = "SSE 事件数量超过 " + McpProtocol.MaxSseEvents + " 个上限";
                return;
            }
            Handle(tail);
            if (Done) return;
        }
        if (_sawMismatch)
            Error = "响应 id 与请求 id=" + _expectedId.ToString(CultureInfo.InvariantCulture) + " 不匹配";
        else if (_sawOther)
            Error = "仅收到通知，未收到 id=" + _expectedId.ToString(CultureInfo.InvariantCulture) + " 的响应";
        else if (_sawInvalid)
            Error = "SSE 事件中没有合法的 JSON-RPC 消息";
        else
            Error = "SSE 响应中没有匹配的 JSON-RPC 消息";
    }

    void Handle(string message)
    {
        var parsed = McpProtocol.ParseLine(message, _expectedId);
        switch (parsed.Kind)
        {
            case McpRpcKind.Response:
            case McpRpcKind.ErrorResponse:
                Reply = parsed;
                break;
            case McpRpcKind.OtherResponse:
                _sawMismatch = true;
                break;
            case McpRpcKind.Notification:
            case McpRpcKind.ServerRequest:
                _sawOther = true;
                break;
            default:
                _sawInvalid = true;
                break;
        }
    }
}

/// <summary>
/// MCP 协议纯逻辑：JSON-RPC 2.0 消息构建与解析、initialize / tools/list / resources/list / prompts/list
/// 结果清洗裁剪、分页游标与数量上限、能力声明与服务器说明、SSE 解析、远程 HTTP 请求构建、单行长度保护。
/// 不依赖进程、网络与反射序列化，NativeAOT / WASM 均可使用。
/// </summary>
public static class McpProtocol
{
    public const string ProtocolVersion = "2024-11-05";
    public const string ClientName = "awadock";
    public const string ClientVersion = "1.7.0";

    public const int DefaultTimeoutMs = 6000;
    public const int MaxLineChars = 1_000_000;
    public const int MaxResponseBytes = 2 * 1024 * 1024;
    public const int MaxSseEvents = 64;
    public const int MaxPages = 10;
    public const int MaxTools = 50;
    public const int MaxToolCount = 200;
    public const int MaxToolNameChars = 80;
    public const int MaxDescriptionChars = 500;
    public const int MaxSchemaPreviewChars = 200;
    public const int MaxErrorChars = 300;
    public const int MaxServerFieldChars = 80;
    public const int MaxInstructionsPreviewChars = 500;
    public const int MaxResourcePages = 5;
    public const int MaxResources = 30;
    public const int MaxResourceCount = 100;
    public const int MaxPromptPages = 5;
    public const int MaxPrompts = 30;
    public const int MaxPromptCount = 100;
    public const int MaxCapNameChars = 80;
    public const int MaxCapTitleChars = 80;
    public const int MaxCapDescriptionChars = 240;
    public const int MaxMimeTypeChars = 80;
    public const int MaxResourceUriChars = 200;
    public const int MaxPromptArgs = 99;
    public const int MaxNotes = 6;
    public const int MaxNoteChars = 160;
    public const int MaxCursorChars = 512;
    public const int MaxHttpHeaders = 32;
    public const int MaxHttpHeaderKeyChars = 80;
    public const int MaxHttpHeaderValueChars = 2048;

    // ---------------------------------------------------------------- builders

    static string Num(int value) => value.ToString(CultureInfo.InvariantCulture);

    public static string InitializeRequest(int id) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + Num(id) + ",\"method\":\"initialize\",\"params\":{" +
        "\"protocolVersion\":" + J.Quote(ProtocolVersion) + "," +
        "\"capabilities\":{}," +
        "\"clientInfo\":{\"name\":" + J.Quote(ClientName) + ",\"version\":" + J.Quote(ClientVersion) + "}}}";

    public static string InitializedNotification() =>
        "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}";

    public static string ToolsListRequest(int id, string? cursor = null) => ListRequest(id, "tools/list", cursor);

    public static string ResourcesListRequest(int id, string? cursor = null) => ListRequest(id, "resources/list", cursor);

    public static string PromptsListRequest(int id, string? cursor = null) => ListRequest(id, "prompts/list", cursor);

    static string ListRequest(int id, string method, string? cursor)
    {
        string c = cursor ?? string.Empty;
        if (c.Length > MaxCursorChars || HasUnsafeChar(c)) c = string.Empty;
        string parameters = c.Length == 0 ? "{}" : "{\"cursor\":" + J.Quote(c) + "}";
        return "{\"jsonrpc\":\"2.0\",\"id\":" + Num(id) + ",\"method\":\"" + method + "\",\"params\":" + parameters + "}";
    }

    public static string JsonRpcResult(int id, string? resultJson) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + Num(id) + ",\"result\":" + (string.IsNullOrWhiteSpace(resultJson) ? "{}" : resultJson) + "}";

    public static string JsonRpcError(int id, int code, string? message) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + Num(id) + ",\"error\":{\"code\":" + Num(code) + ",\"message\":" + J.Quote(message ?? "error") + "}}";

    public static string PingResponse(int id) => JsonRpcResult(id, "{}");

    // ---------------------------------------------------------------- sanitize helpers

    static bool IsUnsafeChar(char c) =>
        char.IsControl(c) || c == '\uFEFF' || (c >= '\u202A' && c <= '\u202E') || (c >= '\u2066' && c <= '\u2069');

    static bool HasUnsafeChar(string? s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        for (int i = 0; i < s.Length; i++)
            if (IsUnsafeChar(s[i])) return true;
        return false;
    }

    /// <summary>去除控制字符与方向控制字符，压缩空白并裁剪到 maxChars（截断时追加省略号）。</summary>
    public static string SanitizeText(string? text, int maxChars)
    {
        if (string.IsNullOrEmpty(text) || maxChars <= 0) return string.Empty;
        var sb = new StringBuilder(Math.Min(text.Length, maxChars + 1));
        bool pendingSpace = false;
        bool truncated = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c) || IsUnsafeChar(c))
            {
                if (sb.Length > 0) pendingSpace = true;
                continue;
            }
            if (pendingSpace)
            {
                if (sb.Length >= maxChars)
                {
                    truncated = true;
                    break;
                }
                sb.Append(' ');
                pendingSpace = false;
            }
            if (sb.Length >= maxChars)
            {
                truncated = true;
                break;
            }
            sb.Append(c);
        }
        if (truncated)
        {
            if (maxChars == 1) return "…";
            while (sb.Length >= maxChars) sb.Length--;
            if (sb.Length > 0 && char.IsHighSurrogate(sb[^1])) sb.Length--;
            sb.Append('…');
        }
        return sb.ToString();
    }

    /// <summary>游标保持原样（不做空白折叠），过长或包含控制字符时丢弃以停止分页。</summary>
    public static string SanitizeCursor(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor)) return string.Empty;
        if (cursor.Length > MaxCursorChars) return string.Empty;
        for (int i = 0; i < cursor.Length; i++)
            if (IsUnsafeChar(cursor[i])) return string.Empty;
        return cursor;
    }

    public static string FormatProbedAt(DateTimeOffset when) =>
        when.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    static string NormalizeTransport(string? transport)
    {
        string t = (transport ?? string.Empty).Trim().ToLowerInvariant();
        if (t == "remote") return "remote";
        if (t == "local") return "local";
        return SanitizeText(t, 24);
    }

    static string CleanServerKey(string? serverName)
    {
        string s = (serverName ?? string.Empty).Trim();
        if (s.Length > 128) s = s[..128];
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
            if (!IsUnsafeChar(s[i])) sb.Append(s[i]);
        return sb.ToString();
    }

    // ---------------------------------------------------------------- env expansion

    /// <summary>展开 ${NAME} 形式的环境变量引用；未知变量保持原样。查找函数异常时保持原样。</summary>
    public static string ExpandEnvVars(string? text, Func<string, string?>? lookup)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (lookup is null || text.IndexOf("${", StringComparison.Ordinal) < 0) return text;
        var sb = new StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            if (text[i] == '$' && i + 1 < text.Length && text[i + 1] == '{')
            {
                int end = text.IndexOf('}', i + 2);
                if (end > i + 2 && end - (i + 2) <= 64)
                {
                    bool valid = true;
                    for (int k = i + 2; k < end; k++)
                    {
                        char c = text[k];
                        if (!(char.IsLetterOrDigit(c) || c == '_'))
                        {
                            valid = false;
                            break;
                        }
                    }
                    if (valid)
                    {
                        string name = text.Substring(i + 2, end - (i + 2));
                        string? value = null;
                        try { value = lookup(name); }
                        catch { value = null; }
                        if (value is not null)
                        {
                            sb.Append(value);
                            i = end + 1;
                            continue;
                        }
                        sb.Append(text, i, end - i + 1);
                        i = end + 1;
                        continue;
                    }
                }
            }
            sb.Append(text[i]);
            i++;
        }
        return sb.ToString();
    }

    // ---------------------------------------------------------------- JSON-RPC line parsing

    static string GetErrorField(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var v)) return string.Empty;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? string.Empty,
            JsonValueKind.Number => v.GetRawText(),
            _ => string.Empty,
        };
    }

    /// <summary>解析一行 JSON-RPC 消息（stdout 行或 SSE data 均可）；非 JSON 日志行返回 Invalid。</summary>
    public static McpRpcParseResult ParseLine(string? line, int expectedId)
    {
        if (string.IsNullOrWhiteSpace(line)) return McpRpcParseResult.Invalid("空行");
        if (line.Length > MaxLineChars) return McpRpcParseResult.Invalid("响应行超过 1 MB 上限");
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return McpRpcParseResult.Invalid("不是 JSON-RPC 对象");

            bool hasMethod = root.TryGetProperty("method", out var methodEl) && methodEl.ValueKind == JsonValueKind.String;
            string method = hasMethod ? methodEl.GetString() ?? string.Empty : string.Empty;

            bool hasId = false;
            int id = 0;
            bool idMatches = false;
            if (root.TryGetProperty("id", out var idEl))
            {
                if (idEl.ValueKind == JsonValueKind.Number)
                {
                    hasId = true;
                    if (idEl.TryGetInt32(out int n))
                    {
                        id = n;
                        idMatches = n == expectedId;
                    }
                    else
                    {
                        idMatches = string.Equals(idEl.GetRawText(), Num(expectedId), StringComparison.Ordinal);
                    }
                }
                else if (idEl.ValueKind == JsonValueKind.String)
                {
                    hasId = true;
                    string rawId = idEl.GetString() ?? string.Empty;
                    if (rawId.Length <= 32 && int.TryParse(rawId, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sid))
                    {
                        id = sid;
                        idMatches = sid == expectedId;
                    }
                }
            }

            if (hasMethod)
            {
                string safeMethod = SanitizeText(method, 120);
                if (hasId)
                    return new McpRpcParseResult(McpRpcKind.ServerRequest, id, true, safeMethod, string.Empty, string.Empty, 0);
                return new McpRpcParseResult(McpRpcKind.Notification, 0, false, safeMethod, string.Empty, string.Empty, 0);
            }
            if (!hasId) return McpRpcParseResult.Invalid("缺少 id 与 method");

            if (root.TryGetProperty("error", out var errEl))
            {
                int code = 0;
                string message = string.Empty;
                if (errEl.ValueKind == JsonValueKind.Object)
                {
                    if (errEl.TryGetProperty("code", out var codeEl) && codeEl.ValueKind == JsonValueKind.Number && codeEl.TryGetInt32(out int c))
                        code = c;
                    message = GetErrorField(errEl, "message");
                }
                else if (errEl.ValueKind == JsonValueKind.String)
                {
                    message = errEl.GetString() ?? string.Empty;
                }
                string safe = SanitizeText(message, MaxErrorChars);
                if (safe.Length == 0) safe = "服务端返回错误";
                var kind = idMatches ? McpRpcKind.ErrorResponse : McpRpcKind.OtherResponse;
                return new McpRpcParseResult(kind, id, true, string.Empty, string.Empty, safe, code);
            }
            if (root.TryGetProperty("result", out var resultEl))
            {
                string raw = resultEl.ValueKind == JsonValueKind.Null ? "null" : resultEl.GetRawText();
                if (idMatches) return new McpRpcParseResult(McpRpcKind.Response, id, true, string.Empty, raw, string.Empty, 0);
                return new McpRpcParseResult(McpRpcKind.OtherResponse, id, true, string.Empty, string.Empty, string.Empty, 0);
            }
            return McpRpcParseResult.Invalid("缺少 result 或 error");
        }
        catch (JsonException)
        {
            return McpRpcParseResult.Invalid("非 JSON 响应行");
        }
        catch (Exception)
        {
            return McpRpcParseResult.Invalid("无法解析响应行");
        }
    }

    // ---------------------------------------------------------------- result parsing

    static bool IsSmallJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        return json!.Length <= MaxLineChars;
    }

    static bool CapabilityFlag(JsonElement caps, string name) =>
        caps.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.Object or JsonValueKind.True;

    public static bool TryParseInitializeResult(string? resultJson, out McpInitializeResult info)
    {
        info = new McpInitializeResult(string.Empty, string.Empty, string.Empty, false, string.Empty);
        if (!IsSmallJson(resultJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(resultJson!);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            string protocol = SanitizeText(J.Str(root, "protocolVersion"), 40);
            JsonElement serverInfo = J.Obj(root, "serverInfo");
            string serverName = SanitizeText(J.Str(serverInfo, "name"), MaxServerFieldChars);
            string serverVersion = SanitizeText(J.Str(serverInfo, "version"), MaxServerFieldChars);
            string instructions = SanitizeText(J.Str(root, "instructions"), MaxInstructionsPreviewChars);
            bool hasTools = false;
            bool hasResources = false;
            bool hasPrompts = false;
            JsonElement caps = J.Obj(root, "capabilities");
            if (caps.ValueKind == JsonValueKind.Object)
            {
                hasTools = CapabilityFlag(caps, "tools");
                hasResources = CapabilityFlag(caps, "resources");
                hasPrompts = CapabilityFlag(caps, "prompts");
            }
            info = new McpInitializeResult(protocol, serverName, serverVersion, hasTools, instructions, hasResources, hasPrompts);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static bool TryParseToolsListResult(string? resultJson, out McpToolsPage page)
    {
        page = new McpToolsPage(Array.Empty<McpToolInfo>(), string.Empty);
        if (!IsSmallJson(resultJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(resultJson!);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("tools", out var toolsEl) || toolsEl.ValueKind != JsonValueKind.Array) return false;

            var list = new List<McpToolInfo>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in toolsEl.EnumerateArray())
            {
                if (list.Count >= MaxToolCount) break;
                if (item.ValueKind != JsonValueKind.Object) continue;
                string name = SanitizeText(J.Str(item, "name"), MaxToolNameChars);
                if (name.Length == 0 || !seen.Add(name)) continue;
                string description = SanitizeText(J.Str(item, "description"), MaxDescriptionChars);
                string schema = string.Empty;
                if (item.TryGetProperty("inputSchema", out var schemaEl) && schemaEl.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    schema = SanitizeText(schemaEl.GetRawText(), MaxSchemaPreviewChars);
                list.Add(new McpToolInfo(name, description, schema));
            }
            string nextCursor = string.Empty;
            if (root.TryGetProperty("nextCursor", out var cursorEl) && cursorEl.ValueKind == JsonValueKind.String)
                nextCursor = SanitizeCursor(cursorEl.GetString());
            page = new McpToolsPage(list, nextCursor);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static bool TryParseResourcesListResult(string? resultJson, out McpResourcesPage page)
    {
        page = new McpResourcesPage(Array.Empty<McpResourceInfo>(), string.Empty);
        if (!IsSmallJson(resultJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(resultJson!);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("resources", out var resourcesEl) || resourcesEl.ValueKind != JsonValueKind.Array) return false;

            var list = new List<McpResourceInfo>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in resourcesEl.EnumerateArray())
            {
                if (list.Count >= MaxResourceCount) break;
                if (item.ValueKind != JsonValueKind.Object) continue;
                string uri = SanitizeText(J.Str(item, "uri"), MaxResourceUriChars);
                if (uri.Length == 0 || !seen.Add(uri)) continue;
                string name = SanitizeText(J.Str(item, "name"), MaxCapNameChars);
                if (name.Length == 0) name = SanitizeText(uri, MaxCapNameChars);
                string title = SanitizeText(J.Str(item, "title"), MaxCapTitleChars);
                string description = SanitizeText(J.Str(item, "description"), MaxCapDescriptionChars);
                string mime = SanitizeText(J.Str(item, "mimeType"), MaxMimeTypeChars);
                list.Add(new McpResourceInfo(uri, name, title, description, mime));
            }
            string nextCursor = string.Empty;
            if (root.TryGetProperty("nextCursor", out var cursorEl) && cursorEl.ValueKind == JsonValueKind.String)
                nextCursor = SanitizeCursor(cursorEl.GetString());
            page = new McpResourcesPage(list, nextCursor);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static bool TryParsePromptsListResult(string? resultJson, out McpPromptsPage page)
    {
        page = new McpPromptsPage(Array.Empty<McpPromptInfo>(), string.Empty);
        if (!IsSmallJson(resultJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(resultJson!);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("prompts", out var promptsEl) || promptsEl.ValueKind != JsonValueKind.Array) return false;

            var list = new List<McpPromptInfo>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in promptsEl.EnumerateArray())
            {
                if (list.Count >= MaxPromptCount) break;
                if (item.ValueKind != JsonValueKind.Object) continue;
                string name = SanitizeText(J.Str(item, "name"), MaxCapNameChars);
                if (name.Length == 0 || !seen.Add(name)) continue;
                string title = SanitizeText(J.Str(item, "title"), MaxCapTitleChars);
                string description = SanitizeText(J.Str(item, "description"), MaxCapDescriptionChars);
                int argsCount = 0;
                if (item.TryGetProperty("arguments", out var argsEl) && argsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var arg in argsEl.EnumerateArray())
                    {
                        if (argsCount >= MaxPromptArgs) break;
                        if (arg.ValueKind == JsonValueKind.Object) argsCount++;
                    }
                }
                list.Add(new McpPromptInfo(name, title, description, argsCount));
            }
            string nextCursor = string.Empty;
            if (root.TryGetProperty("nextCursor", out var cursorEl) && cursorEl.ValueKind == JsonValueKind.String)
                nextCursor = SanitizeCursor(cursorEl.GetString());
            page = new McpPromptsPage(list, nextCursor);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // ---------------------------------------------------------------- tools aggregation & result models

    /// <summary>
    /// 把一页工具合并进聚合结果：totalCount 统计去重后的总工具数（上限 maxCount），
    /// collected 仅保留前 maxTools 个用于展示。返回本页新增的有效工具个数。
    /// </summary>
    public static int AccumulateTools(
        IReadOnlyList<McpToolInfo>? page,
        List<McpToolInfo> collected,
        HashSet<string> seenNames,
        ref int totalCount,
        int maxTools = MaxTools,
        int maxCount = MaxToolCount)
    {
        if (page is null || collected is null || seenNames is null) return 0;
        int toolLimit = Math.Max(0, maxTools);
        int countLimit = Math.Max(0, maxCount);
        int added = 0;
        if (totalCount < 0) totalCount = 0;
        foreach (var tool in page)
        {
            if (totalCount >= countLimit) break;
            if (tool is null) continue;
            string name = SanitizeText(tool.Name, MaxToolNameChars);
            if (name.Length == 0 || !seenNames.Add(name)) continue;
            totalCount++;
            added++;
            if (collected.Count < toolLimit)
                collected.Add(new McpToolInfo(name, SanitizeText(tool.Description, MaxDescriptionChars), SanitizeText(tool.InputSchemaPreview, MaxSchemaPreviewChars)));
        }
        return added;
    }

    static List<McpToolInfo> CleanTools(IReadOnlyList<McpToolInfo>? tools)
    {
        var list = new List<McpToolInfo>();
        if (tools is null) return list;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tool in tools)
        {
            if (list.Count >= MaxTools) break;
            if (tool is null) continue;
            string name = SanitizeText(tool.Name, MaxToolNameChars);
            if (name.Length == 0 || !seen.Add(name)) continue;
            list.Add(new McpToolInfo(name, SanitizeText(tool.Description, MaxDescriptionChars), SanitizeText(tool.InputSchemaPreview, MaxSchemaPreviewChars)));
        }
        return list;
    }

    /// <summary>
    /// 把一页资源合并进聚合结果：按 sanitize 后的 uri 去重，totalCount 最多 maxCount，
    /// collected 仅保留前 maxResources 个用于展示。返回本页新增的有效资源个数。
    /// </summary>
    public static int AccumulateResources(
        IReadOnlyList<McpResourceInfo>? page,
        List<McpResourceInfo> collected,
        HashSet<string> seenUris,
        ref int totalCount,
        int maxResources = MaxResources,
        int maxCount = MaxResourceCount)
    {
        if (page is null || collected is null || seenUris is null) return 0;
        int displayLimit = Math.Max(0, maxResources);
        int countLimit = Math.Max(0, maxCount);
        int added = 0;
        if (totalCount < 0) totalCount = 0;
        foreach (var res in page)
        {
            if (totalCount >= countLimit) break;
            if (res is null) continue;
            string uri = SanitizeText(res.Uri, MaxResourceUriChars);
            if (uri.Length == 0 || !seenUris.Add(uri)) continue;
            totalCount++;
            added++;
            if (collected.Count < displayLimit)
            {
                string name = SanitizeText(res.Name, MaxCapNameChars);
                if (name.Length == 0) name = SanitizeText(uri, MaxCapNameChars);
                collected.Add(new McpResourceInfo(
                    uri,
                    name,
                    SanitizeText(res.Title, MaxCapTitleChars),
                    SanitizeText(res.Description, MaxCapDescriptionChars),
                    SanitizeText(res.MimeType, MaxMimeTypeChars)));
            }
        }
        return added;
    }

    /// <summary>
    /// 把一页提示合并进聚合结果：按 sanitize 后的 name 去重，totalCount 最多 maxCount，
    /// collected 仅保留前 maxPrompts 个用于展示。返回本页新增的有效提示个数。
    /// </summary>
    public static int AccumulatePrompts(
        IReadOnlyList<McpPromptInfo>? page,
        List<McpPromptInfo> collected,
        HashSet<string> seenNames,
        ref int totalCount,
        int maxPrompts = MaxPrompts,
        int maxCount = MaxPromptCount)
    {
        if (page is null || collected is null || seenNames is null) return 0;
        int displayLimit = Math.Max(0, maxPrompts);
        int countLimit = Math.Max(0, maxCount);
        int added = 0;
        if (totalCount < 0) totalCount = 0;
        foreach (var prompt in page)
        {
            if (totalCount >= countLimit) break;
            if (prompt is null) continue;
            string name = SanitizeText(prompt.Name, MaxCapNameChars);
            if (name.Length == 0 || !seenNames.Add(name)) continue;
            totalCount++;
            added++;
            if (collected.Count < displayLimit)
            {
                int args = Math.Max(0, Math.Min(prompt.ArgumentsCount, MaxPromptArgs));
                collected.Add(new McpPromptInfo(
                    name,
                    SanitizeText(prompt.Title, MaxCapTitleChars),
                    SanitizeText(prompt.Description, MaxCapDescriptionChars),
                    args));
            }
        }
        return added;
    }

    static List<McpResourceInfo> CleanResources(IReadOnlyList<McpResourceInfo>? resources)
    {
        var list = new List<McpResourceInfo>();
        if (resources is null) return list;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var res in resources)
        {
            if (list.Count >= MaxResources) break;
            if (res is null) continue;
            string uri = SanitizeText(res.Uri, MaxResourceUriChars);
            if (uri.Length == 0 || !seen.Add(uri)) continue;
            string name = SanitizeText(res.Name, MaxCapNameChars);
            if (name.Length == 0) name = SanitizeText(uri, MaxCapNameChars);
            list.Add(new McpResourceInfo(
                uri,
                name,
                SanitizeText(res.Title, MaxCapTitleChars),
                SanitizeText(res.Description, MaxCapDescriptionChars),
                SanitizeText(res.MimeType, MaxMimeTypeChars)));
        }
        return list;
    }

    static List<McpPromptInfo> CleanPrompts(IReadOnlyList<McpPromptInfo>? prompts)
    {
        var list = new List<McpPromptInfo>();
        if (prompts is null) return list;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var prompt in prompts)
        {
            if (list.Count >= MaxPrompts) break;
            if (prompt is null) continue;
            string name = SanitizeText(prompt.Name, MaxCapNameChars);
            if (name.Length == 0 || !seen.Add(name)) continue;
            int args = Math.Max(0, Math.Min(prompt.ArgumentsCount, MaxPromptArgs));
            list.Add(new McpPromptInfo(
                name,
                SanitizeText(prompt.Title, MaxCapTitleChars),
                SanitizeText(prompt.Description, MaxCapDescriptionChars),
                args));
        }
        return list;
    }

    static List<string> CleanNotes(IReadOnlyList<string>? notes)
    {
        var list = new List<string>();
        if (notes is null) return list;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var note in notes)
        {
            if (list.Count >= MaxNotes) break;
            string s = SanitizeText(note, MaxNoteChars);
            if (s.Length == 0 || !seen.Add(s)) continue;
            list.Add(s);
        }
        return list;
    }

    public static McpProbeResult CreateSuccess(
        string? serverName,
        string? transport,
        string? protocolVersion,
        string? serverDisplayName,
        string? serverVersion,
        IReadOnlyList<McpToolInfo>? tools,
        int totalToolCount,
        int resourcesCount,
        int durationMs,
        DateTimeOffset probedAt,
        McpServerCapabilities? capabilities = null,
        string? instructions = null,
        int promptsCount = 0,
        IReadOnlyList<McpResourceInfo>? resources = null,
        IReadOnlyList<McpPromptInfo>? prompts = null,
        int resourcePages = 0,
        int promptPages = 0,
        IReadOnlyList<string>? partialNotes = null)
    {
        var cleanTools = CleanTools(tools);
        int count = Math.Max(totalToolCount, cleanTools.Count);
        if (count > MaxToolCount) count = MaxToolCount;
        if (count < 0) count = cleanTools.Count;
        var cleanResources = CleanResources(resources);
        int resCount = Math.Max(resourcesCount, cleanResources.Count);
        if (resCount > MaxResourceCount) resCount = MaxResourceCount;
        if (resCount < 0) resCount = cleanResources.Count;
        var cleanPrompts = CleanPrompts(prompts);
        int promptCount = Math.Max(promptsCount, cleanPrompts.Count);
        if (promptCount > MaxPromptCount) promptCount = MaxPromptCount;
        if (promptCount < 0) promptCount = cleanPrompts.Count;
        int resPages = Math.Max(0, Math.Min(resourcePages, MaxResourcePages));
        int promptPageCount = Math.Max(0, Math.Min(promptPages, MaxPromptPages));
        return new McpProbeResult(
            CleanServerKey(serverName),
            NormalizeTransport(transport),
            McpProbeStatus.Ok,
            SanitizeText(protocolVersion, 40),
            SanitizeText(serverDisplayName, MaxServerFieldChars),
            SanitizeText(serverVersion, MaxServerFieldChars),
            count,
            cleanTools,
            resCount,
            string.Empty,
            Math.Max(0, durationMs),
            FormatProbedAt(probedAt),
            capabilities ?? McpServerCapabilities.None,
            SanitizeText(instructions, MaxInstructionsPreviewChars),
            promptCount,
            cleanResources,
            cleanPrompts,
            resPages,
            promptPageCount,
            CleanNotes(partialNotes));
    }

    static string DefaultErrorMessage(McpProbeStatus status) => status switch
    {
        McpProbeStatus.Timeout => "探测超时（" + (DefaultTimeoutMs / 1000).ToString(CultureInfo.InvariantCulture) + " 秒）",
        McpProbeStatus.Disabled => "MCP 已禁用，未探测",
        McpProbeStatus.Unsupported => "当前宿主不支持 MCP 探测",
        McpProbeStatus.Error => "MCP 探测失败",
        _ => "MCP 探测异常",
    };

    public static McpProbeResult CreateFailure(
        string? serverName,
        string? transport,
        McpProbeStatus status,
        string? error,
        int durationMs,
        DateTimeOffset probedAt,
        string? protocolVersion = null,
        string? serverDisplayName = null,
        string? serverVersion = null,
        int toolCount = 0,
        IReadOnlyList<McpToolInfo>? tools = null,
        int resourcesCount = 0,
        McpServerCapabilities? capabilities = null,
        string? instructions = null)
    {
        if (status == McpProbeStatus.Ok) status = McpProbeStatus.Error;
        string message = SanitizeText(error, MaxErrorChars);
        if (message.Length == 0) message = DefaultErrorMessage(status);
        var cleanTools = CleanTools(tools);
        int count = Math.Max(toolCount, cleanTools.Count);
        if (count > MaxToolCount) count = MaxToolCount;
        if (count < 0) count = cleanTools.Count;
        return new McpProbeResult(
            CleanServerKey(serverName),
            NormalizeTransport(transport),
            status,
            SanitizeText(protocolVersion, 40),
            SanitizeText(serverDisplayName, MaxServerFieldChars),
            SanitizeText(serverVersion, MaxServerFieldChars),
            count,
            cleanTools,
            Math.Max(0, Math.Min(resourcesCount, MaxResourceCount)),
            message,
            Math.Max(0, durationMs),
            FormatProbedAt(probedAt),
            capabilities ?? McpServerCapabilities.None,
            SanitizeText(instructions, MaxInstructionsPreviewChars),
            0,
            Array.Empty<McpResourceInfo>(),
            Array.Empty<McpPromptInfo>(),
            0,
            0,
            Array.Empty<string>());
    }

    public static McpProbeResult DisabledResult(string? serverName, string? transport, DateTimeOffset probedAt) =>
        CreateFailure(serverName, transport, McpProbeStatus.Disabled, "MCP 已禁用，未探测", 0, probedAt);

    public static McpProbeResult UnsupportedResult(string? serverName, string? transport, DateTimeOffset probedAt, string? error = null) =>
        CreateFailure(serverName, transport, McpProbeStatus.Unsupported, string.IsNullOrWhiteSpace(error) ? "当前宿主不支持 MCP 探测" : error, 0, probedAt);

    public static McpProbeResult TimeoutResult(string? serverName, string? transport, int durationMs, DateTimeOffset probedAt, string? detail = null) =>
        CreateFailure(serverName, transport, McpProbeStatus.Timeout, string.IsNullOrWhiteSpace(detail) ? DefaultErrorMessage(McpProbeStatus.Timeout) : detail, durationMs, probedAt);

    // ---------------------------------------------------------------- display helpers

    public static string StatusLabel(McpProbeStatus status) => status switch
    {
        McpProbeStatus.Ok => "正常",
        McpProbeStatus.Error => "失败",
        McpProbeStatus.Disabled => "已禁用",
        McpProbeStatus.Unsupported => "不支持",
        McpProbeStatus.Timeout => "超时",
        _ => "未知",
    };

    public static string ProbeBadgeText(McpProbeResult? result)
    {
        if (result is null) return "未探测";
        return result.Status switch
        {
            McpProbeStatus.Ok => "正常 · " + result.ToolCount.ToString(CultureInfo.InvariantCulture) + " 工具",
            McpProbeStatus.Error => "失败",
            McpProbeStatus.Disabled => "已禁用",
            McpProbeStatus.Unsupported => "不支持",
            McpProbeStatus.Timeout => "超时",
            _ => "未探测",
        };
    }

    public static string FormatMeta(McpProbeResult? result)
    {
        if (result is null || result.Status == McpProbeStatus.Disabled) return string.Empty;
        var sb = new StringBuilder();
        sb.Append("耗时 ").Append(result.DurationMs.ToString(CultureInfo.InvariantCulture)).Append(" ms");
        if (result.ProtocolVersion.Length > 0) sb.Append(" · 协议 ").Append(result.ProtocolVersion);
        if (result.ServerDisplayName.Length > 0)
        {
            sb.Append(" · ").Append(result.ServerDisplayName);
            if (result.ServerVersion.Length > 0) sb.Append(' ').Append(result.ServerVersion);
        }
        if (result.ProbedAtLabel.Length > 0) sb.Append(" · ").Append(result.ProbedAtLabel);
        return sb.ToString();
    }

    /// <summary>能力数量摘要（仅正常结果）：例如「工具 4 · 资源 3 · 提示 2」。</summary>
    public static string CapabilitySummary(McpProbeResult? result)
    {
        if (result is null || result.Status != McpProbeStatus.Ok) return string.Empty;
        return "工具 " + result.ToolCount.ToString(CultureInfo.InvariantCulture) +
               " · 资源 " + result.ResourcesCount.ToString(CultureInfo.InvariantCulture) +
               " · 提示 " + result.PromptsCount.ToString(CultureInfo.InvariantCulture);
    }

    public static string ToastText(McpProbeResult? result)
    {
        if (result is null) return "MCP 探测未返回结果";
        string name = result.ServerName.Length > 0 ? result.ServerName : "MCP";
        return result.Status switch
        {
            McpProbeStatus.Ok => OkToastText(name, result),
            McpProbeStatus.Disabled => name + " 已禁用，未探测",
            McpProbeStatus.Timeout => name + " 探测超时（" + result.DurationMs.ToString(CultureInfo.InvariantCulture) + " ms）",
            McpProbeStatus.Unsupported => name + " 不支持探测",
            _ => name + " 探测失败：" + (result.Error.Length > 0 ? SanitizeText(result.Error, 120) : "未知错误"),
        };
    }

    static string OkToastText(string name, McpProbeResult result)
    {
        string text = name + " 探测正常 · " + result.ToolCount.ToString(CultureInfo.InvariantCulture) + " 个工具";
        if (result.ResourcesCount > 0)
            text += " · " + result.ResourcesCount.ToString(CultureInfo.InvariantCulture) + " 个资源";
        if (result.PromptsCount > 0)
            text += " · " + result.PromptsCount.ToString(CultureInfo.InvariantCulture) + " 个提示";
        if (result.HasNotes) text += "（部分能力不可用）";
        return text;
    }

    // ---------------------------------------------------------------- remote HTTP / SSE helpers

    static bool IsSseContentType(string? contentType) =>
        !string.IsNullOrEmpty(contentType) && contentType!.IndexOf("text/event-stream", StringComparison.OrdinalIgnoreCase) >= 0;

    static bool LooksLikeSseBody(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return false;
        int i = 0;
        while (i < body!.Length && char.IsWhiteSpace(body[i])) i++;
        if (i >= body.Length) return false;
        int end = body.IndexOf('\n', i);
        string first = (end < 0 ? body[i..] : body[i..end]).Trim();
        return first.StartsWith("data:", StringComparison.Ordinal) || first.StartsWith("event:", StringComparison.Ordinal);
    }

    public static bool TryExtractSseResponse(string? body, int expectedId, out McpRpcParseResult result, out string error)
    {
        result = McpRpcParseResult.Invalid("SSE 响应为空");
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(body))
        {
            error = "SSE 响应为空";
            return false;
        }
        if (body.Length > MaxResponseBytes)
        {
            error = "响应超过 2 MB 上限";
            return false;
        }
        var collector = new McpSseResponseCollector(expectedId);
        string normalized = body.Replace("\r\n", "\n").Replace('\r', '\n');
        foreach (string line in normalized.Split('\n'))
        {
            collector.FeedLine(line);
            if (collector.Done) break;
        }
        if (!collector.Done) collector.Complete();
        if (collector.Reply is { } reply)
        {
            result = reply;
            return true;
        }
        error = collector.Error.Length > 0 ? collector.Error : "SSE 响应中没有匹配的 JSON-RPC 消息";
        return false;
    }

    /// <summary>
    /// 解析远程 MCP 的 HTTP 响应体：按 Content-Type（或正文特征）区分 JSON 与 SSE，
    /// 返回与 expectedId 匹配的 JSON-RPC 响应或错误。
    /// </summary>
    public static bool TryParseRemoteBody(string? contentType, string? body, int expectedId, out McpRpcParseResult result, out string error)
    {
        result = McpRpcParseResult.Invalid("空响应");
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(body))
        {
            error = "响应为空";
            return false;
        }
        if (body.Length > MaxResponseBytes)
        {
            error = "响应超过 2 MB 上限";
            return false;
        }
        if (IsSseContentType(contentType) || LooksLikeSseBody(body))
            return TryExtractSseResponse(body, expectedId, out result, out error);

        var parsed = ParseLine(body, expectedId);
        if (parsed.Kind is McpRpcKind.Response or McpRpcKind.ErrorResponse)
        {
            result = parsed;
            return true;
        }
        if (parsed.Kind == McpRpcKind.OtherResponse)
        {
            error = "响应 id 与请求 id=" + expectedId.ToString(CultureInfo.InvariantCulture) + " 不匹配";
            return false;
        }
        if (parsed.Kind is McpRpcKind.Notification or McpRpcKind.ServerRequest)
        {
            error = "仅收到通知，未收到 id=" + expectedId.ToString(CultureInfo.InvariantCulture) + " 的响应";
            return false;
        }
        error = parsed.Error.Length > 0 ? parsed.Error : "响应不是合法 JSON-RPC 消息";
        return false;
    }

    static bool IsValidHeaderName(string name)
    {
        if (name.Length == 0 || name.Length > MaxHttpHeaderKeyChars) return false;
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') ||
                      c is '!' or '#' or '$' or '%' or '&' or '\'' or '*' or '+' or '-' or '.' or '^' or '_' or '`' or '|' or '~';
            if (!ok) return false;
        }
        return true;
    }

    /// <summary>
    /// 构建远程 MCP 的 Streamable HTTP POST 请求描述：默认 JSON Content-Type 与
    /// Accept: application/json, text/event-stream；合并配置请求头（展开 ${ENV}）、
    /// 过滤非法键值并补充 Mcp-Session-Id。
    /// </summary>
    public static McpHttpRequestSpec BuildRemoteRequest(
        McpServer? server,
        string? body,
        string? sessionId = null,
        Func<string, string?>? envLookup = null)
    {
        string json = body ?? string.Empty;
        string url = (server?.Url ?? string.Empty).Trim();
        var headers = new List<KeyValuePair<string, string>>
        {
            new("Content-Type", "application/json"),
            new("Accept", "application/json, text/event-stream"),
        };
        if (server is null) return new McpHttpRequestSpec("POST", string.Empty, headers, json);

        string safeSession = (sessionId ?? string.Empty).Trim();
        if (safeSession.Length > 256 || HasUnsafeChar(safeSession)) safeSession = string.Empty;
        if (safeSession.Length > 0)
            headers.Add(new KeyValuePair<string, string>("Mcp-Session-Id", safeSession));

        if (server.Headers is not null)
        {
            int added = 0;
            foreach (var pair in server.Headers)
            {
                if (added >= MaxHttpHeaders) break;
                string key = (pair.Key ?? string.Empty).Trim();
                if (!IsValidHeaderName(key)) continue;
                if (string.Equals(key, "Content-Type", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(key, "Accept", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(key, "Mcp-Session-Id", StringComparison.OrdinalIgnoreCase))
                    continue;
                string value = ExpandEnvVars(pair.Value ?? string.Empty, envLookup);
                if (value.Length > MaxHttpHeaderValueChars) value = value[..MaxHttpHeaderValueChars];
                if (HasUnsafeChar(value)) continue;
                value = value.Trim();
                if (value.Length == 0) continue;
                bool duplicate = false;
                for (int i = 0; i < headers.Count; i++)
                {
                    if (string.Equals(headers[i].Key, key, StringComparison.OrdinalIgnoreCase))
                    {
                        duplicate = true;
                        break;
                    }
                }
                if (duplicate) continue;
                headers.Add(new KeyValuePair<string, string>(key, value));
                added++;
            }
        }
        return new McpHttpRequestSpec("POST", url, headers, json);
    }

    /// <summary>把 HTTP 状态码转换为面向用户的中文错误说明。</summary>
    public static string DescribeHttpError(int statusCode)
    {
        if (statusCode >= 300 && statusCode < 400)
            return "远程服务返回重定向（HTTP " + statusCode.ToString(CultureInfo.InvariantCulture) + "），未自动跟随";
        return statusCode switch
        {
            400 => "远程服务拒绝了请求（HTTP 400）",
            401 => "远程服务要求认证（HTTP 401），请检查请求头或环境变量",
            403 => "远程服务拒绝访问（HTTP 403）",
            404 => "远程 MCP 端点不存在（HTTP 404），请检查 URL",
            405 => "远程服务不支持该 HTTP 方法（HTTP 405）",
            408 => "远程服务请求超时（HTTP 408）",
            429 => "远程服务限流（HTTP 429）",
            500 or 502 or 503 or 504 => "远程服务暂时不可用（HTTP " + statusCode.ToString(CultureInfo.InvariantCulture) + "）",
            >= 500 => "远程服务内部错误（HTTP " + statusCode.ToString(CultureInfo.InvariantCulture) + "）",
            _ => "远程服务返回 HTTP " + statusCode.ToString(CultureInfo.InvariantCulture),
        };
    }
}
