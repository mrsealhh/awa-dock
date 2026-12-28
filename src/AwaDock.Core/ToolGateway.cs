using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AwaDock.Core;

/// <summary>
/// 本地工具网关（MCP stdio）的边界配置：搜索响应字符上限、默认 / 最大返回条数、单条请求字符上限，
/// 以及 tool_invoke 的上游调用超时、输出上限与并发上限。
/// </summary>
public sealed record ToolGatewayOptions(
    int MaxResponseChars = ToolGatewayOptions.DefaultMaxResponseChars,
    int DefaultLimit = ToolGatewayOptions.DefaultSearchLimit,
    int MaxLimit = ToolGatewayOptions.DefaultMaxSearchLimit,
    int MaxRequestChars = ToolGatewayOptions.DefaultMaxRequestChars,
    int InvokeTimeoutMs = ToolGatewayOptions.DefaultInvokeTimeoutMs,
    int MaxInvokeOutputChars = ToolGatewayOptions.DefaultMaxInvokeOutputChars,
    int MaxConcurrentInvokes = ToolGatewayOptions.DefaultMaxConcurrentInvokes)
{
    public const int DefaultMaxResponseChars = 24_000;
    public const int MinResponseChars = 256;
    public const int MaxResponseCharsLimit = 200_000;
    public const int DefaultSearchLimit = 10;
    public const int DefaultMaxSearchLimit = 50;
    public const int DefaultMaxRequestChars = 256 * 1024;
    public const int MinRequestChars = 1024;
    public const int MaxRequestCharsLimit = 1024 * 1024;
    public const int DefaultInvokeTimeoutMs = 30_000;
    public const int MinInvokeTimeoutMs = 100;
    public const int MaxInvokeTimeoutMs = 600_000;
    public const int DefaultMaxInvokeOutputChars = 128 * 1024;
    public const int MinInvokeOutputChars = 1024;
    public const int MaxInvokeOutputCharsLimit = 512 * 1024;
    public const int DefaultMaxConcurrentInvokes = 4;
    public const int MinConcurrentInvokes = 1;
    public const int MaxConcurrentInvokesLimit = 16;

    public ToolGatewayOptions Normalize()
    {
        int maxResponse = Clamp(MaxResponseChars, MinResponseChars, MaxResponseCharsLimit);
        int maxLimit = Clamp(MaxLimit, 1, ToolHub.SearchLimitMax);
        int defaultLimit = Clamp(DefaultLimit, 1, maxLimit);
        int maxRequest = Clamp(MaxRequestChars, MinRequestChars, MaxRequestCharsLimit);
        int invokeTimeout = Clamp(InvokeTimeoutMs, MinInvokeTimeoutMs, MaxInvokeTimeoutMs);
        int maxInvokeOutput = Clamp(MaxInvokeOutputChars, MinInvokeOutputChars, MaxInvokeOutputCharsLimit);
        int maxConcurrent = Clamp(MaxConcurrentInvokes, MinConcurrentInvokes, MaxConcurrentInvokesLimit);
        return new ToolGatewayOptions(maxResponse, defaultLimit, maxLimit, maxRequest, invokeTimeout, maxInvokeOutput, maxConcurrent);
    }

    static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;
}

/// <summary>工作区 Tool Hub 清单的解析结果：是否可用、固定项与清单内包含的工具。</summary>
public sealed record ToolGatewayManifest(
    bool Available,
    string Path,
    string GeneratedAt,
    string Error,
    IReadOnlyList<string> Pinned,
    IReadOnlyList<ToolEntry> Tools);

/// <summary>
/// 本地工具网关纯逻辑：把工作区 Tool Hub 索引暴露为两个元工具（MCP stdio / JSON-RPC 2.0）：
/// tool_search 按关键字搜索工具索引；tool_invoke 把实际调用转发给 opencode.json mcp 段中已配置的上游 MCP 服务器
/// （本地 stdio / 远程 Streamable HTTP），支持清单校验与按需 tools/list 发现、超时、输出截断与并发限制。
/// 只使用 JsonDocument / Utf8JsonWriter 手工读写，无反射，NativeAOT / WASM 均可用。
/// 宿主把一行 JSON 交给 <see cref="HandleLine"/> 或 <see cref="HandleLineAsync"/>，拿到返回的响应行（通知返回 null）。
/// </summary>
public sealed class ToolGateway
{
    public const string ServerName = "awadock-tool-gateway";
    public const string ServerVersion = "2.0.0";
    public const string DefaultProtocolVersion = "2025-06-18";
    public const string GatewayCommandName = "tool-gateway";
    public const string McpServerKey = "awadock-tool-gateway";
    public const string SearchToolName = ToolHub.SearchToolName;
    public const string InvokeToolName = "tool_invoke";
    public const int MaxProtocolVersionChars = 32;
    public const int MaxTextLineChars = 160;

    readonly IToolGatewayUpstreamClient _upstreamClient;
    readonly SemaphoreSlim _invokeGate;
    readonly object _inflightLock = new();
    readonly Dictionary<string, CancellationTokenSource> _inflight = new(StringComparer.Ordinal);
    readonly object _toolCacheLock = new();
    readonly Dictionary<string, IReadOnlyList<McpToolInfo>> _toolCache = new(StringComparer.Ordinal);

    public ToolGatewayOptions Options { get; }
    public IReadOnlyList<ToolEntry> Entries { get; }
    public IReadOnlyList<string> Pinned { get; }
    public ToolGatewayManifest Manifest { get; }
    public IReadOnlyList<McpServer> UpstreamServers { get; }
    public string UpstreamConfigError { get; }

    public ToolGateway(
        IReadOnlyList<ToolEntry>? entries,
        IReadOnlyList<string>? pinned,
        ToolGatewayOptions? options = null,
        ToolGatewayManifest? manifest = null,
        IReadOnlyList<McpServer>? upstreamServers = null,
        IToolGatewayUpstreamClient? upstreamClient = null,
        string? upstreamConfigError = null)
    {
        Options = (options ?? new ToolGatewayOptions()).Normalize();
        Entries = entries ?? Array.Empty<ToolEntry>();
        Pinned = ToolHub.NormalizePinned(pinned, ToolHub.MaxActiveToolsLimit);
        Manifest = manifest ?? new ToolGatewayManifest(true, string.Empty, string.Empty, string.Empty, Pinned, Entries);
        UpstreamServers = upstreamServers ?? Array.Empty<McpServer>();
        UpstreamConfigError = upstreamConfigError ?? string.Empty;
        _upstreamClient = upstreamClient ?? new McpUpstreamClient();
        _invokeGate = new SemaphoreSlim(Options.MaxConcurrentInvokes, Options.MaxConcurrentInvokes);
    }

    // ---------------------------------------------------------------- factories

    /// <summary>解析工作区 Tool Hub 清单（.awadock/toolhub/manifest.json）文本；失败时返回带中文错误且 Available=false 的结果。</summary>
    public static ToolGatewayManifest ParseManifest(string? manifestJson, string? manifestPath = null)
    {
        string path = (manifestPath ?? string.Empty).Trim();
        var noTools = Array.Empty<ToolEntry>();
        var noPins = Array.Empty<string>();
        if (string.IsNullOrWhiteSpace(manifestJson))
            return new ToolGatewayManifest(false, path, string.Empty, "未找到工作区工具清单（" + ToolHubApply.ManifestRelativePath + "）：请先在 AwaDock「工具索引」面板写入工作区", noPins, noTools);
        try
        {
            using var doc = JsonDocument.Parse(manifestJson!);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new ToolGatewayManifest(false, path, string.Empty, "工作区工具清单不是合法的 JSON 对象", noPins, noTools);
            string generatedAt = string.Empty;
            if (root.TryGetProperty("generatedAt", out var genEl) && genEl.ValueKind == JsonValueKind.String)
                generatedAt = ToolHub.SanitizeText(genEl.GetString(), 64).Trim();
            var pins = new List<string>();
            if (root.TryGetProperty("pinned", out var pinsEl) && pinsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in pinsEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String) continue;
                    string id = ToolHub.SanitizeText(item.GetString(), ToolHub.MaxIdChars).Trim();
                    if (id.Length > 0) pins.Add(id);
                }
            }
            var tools = new List<ToolEntry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (root.TryGetProperty("tools", out var toolsEl) && toolsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in toolsEl.EnumerateArray())
                {
                    if (tools.Count >= ToolHub.MaxIndexEntries) break;
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    string id = ToolHub.SanitizeText(ReadString(item, "id"), ToolHub.MaxIdChars).Trim();
                    if (id.Length == 0 || !seen.Add(id)) continue;
                    string name = ToolHub.SanitizeText(ReadString(item, "name"), ToolHub.MaxNameChars);
                    if (name.Length == 0) continue;
                    string title = ToolHub.SanitizeText(ReadString(item, "title"), ToolHub.MaxNameChars);
                    if (title.Length == 0) title = name;
                    string source = ToolHub.SanitizeText(ReadString(item, "source"), ToolHub.MaxSourceChars);
                    string description = ToolHub.SanitizeText(ReadString(item, "description"), ToolHub.DefaultMaxDescriptionChars);
                    string schema = ToolHub.SanitizeText(ReadString(item, "schemaPreview"), ToolHub.ManifestSchemaChars);
                    var tags = new List<string>();
                    if (item.TryGetProperty("tags", out var tagsEl) && tagsEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var tagEl in tagsEl.EnumerateArray())
                        {
                            if (tags.Count >= ToolHub.MaxTags) break;
                            if (tagEl.ValueKind != JsonValueKind.String) continue;
                            string tag = ToolHub.SanitizeText(tagEl.GetString(), ToolHub.MaxTagChars);
                            if (tag.Length > 0 && !tags.Contains(tag)) tags.Add(tag);
                        }
                    }
                    tools.Add(new ToolEntry(id, ParseKind(ReadString(item, "kind")), name, title, source, description, tags, schema, true));
                }
            }
            return new ToolGatewayManifest(true, path, generatedAt, string.Empty, ToolHub.NormalizePinned(pins, ToolHub.MaxActiveToolsLimit), tools);
        }
        catch (JsonException)
        {
            return new ToolGatewayManifest(false, path, string.Empty, "工作区工具清单解析失败：不是合法的 JSON", noPins, noTools);
        }
        catch (Exception ex)
        {
            return new ToolGatewayManifest(false, path, string.Empty, "工作区工具清单解析失败：" + ex.Message, noPins, noTools);
        }
    }

    static string ReadString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() ?? string.Empty : string.Empty;

    static ToolKind ParseKind(string? key) => ToolHub.NormalizeKindFilter(key) switch
    {
        "mcp" => ToolKind.Mcp,
        "skill" => ToolKind.Skill,
        "plugin" => ToolKind.Plugin,
        _ => ToolKind.Local,
    };

    /// <summary>以清单文本构建网关：清单固定项 + 清单工具 +（可选）内置能力，按 Id 去重（清单优先）。</summary>
    public static ToolGateway FromManifestJson(
        string? manifestJson,
        ToolGatewayOptions? options = null,
        bool includeBuiltIns = true,
        string? manifestPath = null,
        IReadOnlyList<McpServer>? upstreamServers = null,
        IToolGatewayUpstreamClient? upstreamClient = null)
    {
        var manifest = ParseManifest(manifestJson, manifestPath);
        var entries = BuildEntries(manifest.Tools, includeBuiltIns);
        return new ToolGateway(entries, manifest.Pinned, options, manifest, upstreamServers, upstreamClient, null);
    }

    /// <summary>
    /// 从工作区读取已写入的清单（.awadock/toolhub/manifest.json）并加载 opencode.json 中的上游 MCP 服务器配置构建网关；
    /// 清单缺失或非法时仍可用内置能力搜索与已配置上游服务器的按需发现。
    /// </summary>
    public static ToolGateway FromWorkspace(
        string? workspace,
        ToolGatewayOptions? options = null,
        bool includeBuiltIns = true,
        IToolGatewayUpstreamClient? upstreamClient = null)
    {
        IReadOnlyList<McpServer> upstreamServers;
        string upstreamError;
        try
        {
            upstreamServers = LoadUpstreamServers(workspace, out upstreamError);
        }
        catch (Exception ex)
        {
            upstreamServers = Array.Empty<McpServer>();
            upstreamError = "读取上游 MCP 配置失败：" + ex.Message;
        }
        string path = string.Empty;
        try
        {
            if (!ToolHubApply.TryResolveOwnedFilePath(workspace, ToolHubApply.ManifestRelativePath, out string full, out string pathError))
            {
                var bad = new ToolGatewayManifest(false, string.Empty, string.Empty, "无法定位工作区工具清单：" + pathError, Array.Empty<string>(), Array.Empty<ToolEntry>());
                return new ToolGateway(BuildEntries(Array.Empty<ToolEntry>(), includeBuiltIns), Array.Empty<string>(), options, bad, upstreamServers, upstreamClient, upstreamError);
            }
            path = full;
            if (!File.Exists(full))
            {
                var missing = new ToolGatewayManifest(false, full, string.Empty,
                    "未找到工作区工具清单（" + ToolHubApply.ManifestRelativePath + "）：请先在 AwaDock「工具索引」面板写入工作区；当前仅可搜索内置能力",
                    Array.Empty<string>(), Array.Empty<ToolEntry>());
                return new ToolGateway(BuildEntries(Array.Empty<ToolEntry>(), includeBuiltIns), Array.Empty<string>(), options, missing, upstreamServers, upstreamClient, upstreamError);
            }
            var info = new FileInfo(full);
            if (info.Length > ToolHubApply.MaxManifestBytes)
            {
                var big = new ToolGatewayManifest(false, full, string.Empty,
                    "工作区工具清单超过 " + WorkspaceFiles.FormatSize(ToolHubApply.MaxManifestBytes) + " 上限，已忽略；请重新写入工作区",
                    Array.Empty<string>(), Array.Empty<ToolEntry>());
                return new ToolGateway(BuildEntries(Array.Empty<ToolEntry>(), includeBuiltIns), Array.Empty<string>(), options, big, upstreamServers, upstreamClient, upstreamError);
            }
            string text = File.ReadAllText(full, new UTF8Encoding(false));
            return FromManifestJson(text, options, includeBuiltIns, full, upstreamServers, upstreamClient);
        }
        catch (Exception ex)
        {
            var failed = new ToolGatewayManifest(false, path, string.Empty, "读取工作区工具清单失败：" + ex.Message, Array.Empty<string>(), Array.Empty<ToolEntry>());
            return new ToolGateway(BuildEntries(Array.Empty<ToolEntry>(), includeBuiltIns), Array.Empty<string>(), options, failed, upstreamServers, upstreamClient, upstreamError);
        }
    }

    /// <summary>
    /// 从工作区 opencode.json 的 mcp 段加载上游 MCP 服务器配置（排除网关自身 awadock-tool-gateway）。
    /// 关闭的服务器也保留在列表中，调用时给出明确的「已禁用」错误。读取失败时返回空列表并通过 error 输出原因。
    /// </summary>
    public static IReadOnlyList<McpServer> LoadUpstreamServers(string? workspace, out string error)
    {
        error = string.Empty;
        var list = new List<McpServer>();
        string ws = (workspace ?? string.Empty).Trim();
        if (ws.Length == 0) return list;
        try
        {
            string path = ExtensionsCatalog.ConfigPathFor(ws);
            if (!File.Exists(path)) return list;
            var info = new FileInfo(path);
            if (info.Length > ExtensionsCatalog.MaxConfigBytes)
            {
                error = "工作区 opencode.json 超过大小上限，已忽略上游 MCP 配置";
                return list;
            }
            string text = File.ReadAllText(path, new UTF8Encoding(false));
            if (!OpenCodeConfigDocument.TryParse(text, out var doc, out string parseError) || doc is null)
            {
                error = string.IsNullOrEmpty(parseError) ? "工作区 opencode.json 解析失败" : parseError;
                return list;
            }
            var servers = doc.ReadMcpServers();
            for (int i = 0; i < servers.Count; i++)
            {
                var server = servers[i];
                if (server is null || string.IsNullOrWhiteSpace(server.Name)) continue;
                if (string.Equals(server.Name, McpServerKey, StringComparison.Ordinal)) continue;
                list.Add(server);
            }
        }
        catch (Exception ex)
        {
            error = "读取工作区 opencode.json 失败：" + ex.Message;
        }
        return list;
    }

    static IReadOnlyList<ToolEntry> BuildEntries(IReadOnlyList<ToolEntry>? manifestTools, bool includeBuiltIns)
    {
        var list = new List<ToolEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(ToolEntry? e)
        {
            if (e is null || list.Count >= ToolHub.MaxIndexEntries) return;
            string id = ToolHub.SanitizeText(e.Id, ToolHub.MaxIdChars).Trim();
            if (id.Length == 0 || !seen.Add(id)) return;
            string name = ToolHub.SanitizeText(e.Name, ToolHub.MaxNameChars);
            if (name.Length == 0) return;
            string title = ToolHub.SanitizeText(e.Title, ToolHub.MaxNameChars);
            if (title.Length == 0) title = name;
            list.Add(new ToolEntry(
                id,
                e.Kind,
                name,
                title,
                ToolHub.SanitizeText(e.Source, ToolHub.MaxSourceChars),
                ToolHub.SanitizeText(e.Description, ToolHub.DefaultMaxDescriptionChars),
                e.Tags ?? Array.Empty<string>(),
                ToolHub.SanitizeText(e.SchemaPreview, ToolHub.MaxSchemaChars),
                e.Enabled));
        }
        if (manifestTools is not null)
            for (int i = 0; i < manifestTools.Count; i++) Add(manifestTools[i]);
        if (includeBuiltIns)
            for (int i = 0; i < ToolHub.BuiltInTools.Count; i++) Add(ToolHub.BuiltInTools[i]);
        return list;
    }

    // ---------------------------------------------------------------- request handling

    /// <summary>
    /// 处理一行 JSON-RPC 输入：返回要写回的单行响应；通知（无 id 或 notifications/*）返回 null。
    /// 永不抛出异常：非法 JSON → -32700，超长请求 → -32600，未知方法 → -32601，非法参数 → -32602。
    /// 同步便捷入口：内部以无同步上下文的方式等待 <see cref="HandleLineAsync"/>，适合测试与非并发宿主。
    /// </summary>
    public string? HandleLine(string? line) =>
        HandleLineAsync(line, CancellationToken.None).ConfigureAwait(false).GetAwaiter().GetResult();

    /// <summary>
    /// 异步处理一行 JSON-RPC 输入：支持 tool_invoke 的等待与取消（notifications/cancelled / $/cancel_request）。
    /// 宿主可并发调用不同请求行，并通过取消通知中止正在进行的 tool_invoke；stdout 写入需由宿主串行化。
    /// </summary>
    public async Task<string?> HandleLineAsync(string? line, CancellationToken cancellationToken = default)
    {
        if (line is null) return null;
        if (line.Length > Options.MaxRequestChars)
            return WriteError(null, -32600, "请求超过大小上限（最多 " + Options.MaxRequestChars.ToString(CultureInfo.InvariantCulture) + " 字符）");
        string trimmed = line.Trim();
        if (trimmed.Length == 0) return null;
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(trimmed, new JsonDocumentOptions { MaxDepth = 32 });
        }
        catch (Exception)
        {
            return WriteError(null, -32700, "Parse error：无效的 JSON");
        }
        using (doc)
        {
            var root = doc.RootElement;
            try
            {
                if (root.ValueKind == JsonValueKind.Array) return await HandleBatchAsync(root, cancellationToken).ConfigureAwait(false);
                return await HandleSingleAsync(root, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return WriteError(null, -32603, "Internal error：" + ToolHub.SanitizeText(ex.Message, 160));
            }
        }
    }

    async Task<string?> HandleBatchAsync(JsonElement array, CancellationToken cancellationToken)
    {
        int count = array.GetArrayLength();
        if (count == 0) return WriteError(null, -32600, "Invalid Request：空的批量请求");
        var parts = new List<string>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                parts.Add(WriteError(null, -32600, "Invalid Request：批量请求项必须是 JSON 对象"));
                continue;
            }
            string? response = await HandleSingleAsync(item, cancellationToken).ConfigureAwait(false);
            if (response is not null) parts.Add(response);
        }
        if (parts.Count == 0) return null;
        if (parts.Count == 1) return "[" + parts[0] + "]";
        var sb = new StringBuilder();
        sb.Append('[');
        for (int i = 0; i < parts.Count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(parts[i]);
        }
        sb.Append(']');
        string batch = sb.ToString();
        if (batch.Length > Options.MaxResponseChars)
            return WriteError(null, -32603, "批量响应超过大小上限（" + Options.MaxResponseChars.ToString(CultureInfo.InvariantCulture) + " 字符），请拆分请求");
        return batch;
    }

    async Task<string?> HandleSingleAsync(JsonElement root, CancellationToken cancellationToken)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return WriteError(null, -32600, "Invalid Request：请求必须是 JSON 对象");

        bool hasId = root.TryGetProperty("id", out var idEl);
        JsonElement? id = null;
        if (hasId)
        {
            if (idEl.ValueKind != JsonValueKind.String && idEl.ValueKind != JsonValueKind.Number && idEl.ValueKind != JsonValueKind.Null)
                return WriteError(null, -32600, "Invalid Request：id 必须是字符串、数字或 null");
            id = idEl;
            if (idEl.ValueKind == JsonValueKind.Null) hasId = false;
        }
        if (!root.TryGetProperty("jsonrpc", out var versionEl) || versionEl.ValueKind != JsonValueKind.String ||
            !string.Equals(versionEl.GetString(), "2.0", StringComparison.Ordinal))
            return WriteError(id, -32600, "Invalid Request：缺少 jsonrpc: \"2.0\"");
        if (!root.TryGetProperty("method", out var methodEl) || methodEl.ValueKind != JsonValueKind.String)
            return WriteError(id, -32600, "Invalid Request：缺少 method");
        string method = methodEl.GetString() ?? string.Empty;
        if (method.Length == 0)
            return WriteError(id, -32600, "Invalid Request：method 不能为空");

        JsonElement? paramsEl = null;
        if (root.TryGetProperty("params", out var p) && p.ValueKind != JsonValueKind.Null && p.ValueKind != JsonValueKind.Undefined)
        {
            if (p.ValueKind != JsonValueKind.Object)
                return hasId ? WriteError(id, -32602, "Invalid params：params 必须是 JSON 对象") : null;
            paramsEl = p;
        }

        if (string.Equals(method, "notifications/cancelled", StringComparison.Ordinal) ||
            string.Equals(method, "$/cancel_request", StringComparison.Ordinal))
        {
            CancelPendingRequest(paramsEl);
            return null;
        }
        if (method.StartsWith("notifications/", StringComparison.Ordinal)) return null;

        CancellationTokenSource? requestCts = null;
        string? inflightKey = null;
        CancellationToken requestToken = cancellationToken;
        if (hasId && string.Equals(method, "tools/call", StringComparison.Ordinal))
        {
            inflightKey = RequestKey(idEl);
            if (inflightKey is not null)
            {
                requestCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                requestToken = requestCts.Token;
                lock (_inflightLock)
                {
                    _inflight[inflightKey] = requestCts;
                }
            }
        }
        try
        {
            switch (method)
            {
                case "initialize":
                    return hasId ? BuildInitializeResponse(id, paramsEl) : null;
                case "ping":
                    return hasId ? BuildResultResponse(id, _ => { }) : null;
                case "tools/list":
                    return hasId ? BuildToolsListResponse(id) : null;
                case "tools/call":
                    if (!hasId) return null;
                    return await HandleToolsCallAsync(id, paramsEl, requestToken).ConfigureAwait(false);
                default:
                    return hasId ? WriteError(id, -32601, "Method not found：未知方法 " + ToolHub.SanitizeText(method, 80)) : null;
            }
        }
        finally
        {
            if (inflightKey is not null)
            {
                lock (_inflightLock)
                {
                    if (_inflight.TryGetValue(inflightKey, out var existing) && ReferenceEquals(existing, requestCts))
                        _inflight.Remove(inflightKey);
                }
            }
            requestCts?.Dispose();
        }
    }

    static string? RequestKey(JsonElement idEl) => idEl.ValueKind switch
    {
        JsonValueKind.Number => "n:" + idEl.GetRawText(),
        JsonValueKind.String => "s:" + (idEl.GetString() ?? string.Empty),
        _ => null,
    };

    void CancelPendingRequest(JsonElement? paramsEl)
    {
        if (paramsEl is not { } p) return;
        JsonElement idEl;
        if (!p.TryGetProperty("requestId", out idEl) && !p.TryGetProperty("id", out idEl)) return;
        string? key = RequestKey(idEl);
        if (key is null) return;
        CancellationTokenSource? target;
        lock (_inflightLock)
        {
            _inflight.TryGetValue(key, out target);
        }
        try { target?.Cancel(); } catch { }
    }

    // ---------------------------------------------------------------- initialize / ping / tools/list

    string BuildInitializeResponse(JsonElement? id, JsonElement? paramsEl)
    {
        string protocol = DefaultProtocolVersion;
        if (paramsEl is { } p && p.TryGetProperty("protocolVersion", out var pv) && pv.ValueKind == JsonValueKind.String)
        {
            string requested = ToolHub.SanitizeText(pv.GetString(), MaxProtocolVersionChars).Trim();
            if (requested.Length > 0) protocol = requested;
        }
        string instructions = BuildInstructions();
        return BuildResultResponse(id, w =>
        {
            w.WriteString("protocolVersion", protocol);
            w.WriteStartObject("capabilities");
            w.WriteStartObject("tools");
            w.WriteBoolean("listChanged", false);
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteStartObject("serverInfo");
            w.WriteString("name", ServerName);
            w.WriteString("version", ServerVersion);
            w.WriteEndObject();
            w.WriteString("instructions", instructions);
        });
    }

    string BuildInstructions()
    {
        var sb = new StringBuilder();
        sb.Append("本服务器是 AwaDock 本地工具网关，暴露两个元工具：1) ").Append(SearchToolName)
          .Append("：调用 tools/call（name=").Append(SearchToolName)
          .Append("，arguments={query, kind?, limit?}）按关键字搜索工作区 Tool Hub 索引，按需加载命中的工具定义；query 为空时返回固定工具与索引前 N 个工具（默认 ")
          .Append(Options.DefaultLimit.ToString(CultureInfo.InvariantCulture))
          .Append(" 条，最多 ").Append(Options.MaxLimit.ToString(CultureInfo.InvariantCulture)).Append(" 条）。");
        sb.Append(" 2) ").Append(InvokeToolName)
          .Append("：调用 tools/call（name=").Append(InvokeToolName)
          .Append("，arguments={name, arguments?}）把实际工具调用转发给工作区 opencode.json mcp 段中已配置的上游 MCP 服务器；name 支持 server/tool 或唯一工具名，arguments 必须是 JSON 对象。")
          .Append(" 单次调用超时 ").Append(FormatTimeout()).Append(" 秒，输出上限 ")
          .Append(Options.MaxInvokeOutputChars.ToString(CultureInfo.InvariantCulture))
          .Append(" 字符，并发上限 ").Append(Options.MaxConcurrentInvokes.ToString(CultureInfo.InvariantCulture)).Append("。");
        if (Manifest.Available)
        {
            sb.Append(" 当前工作区清单 ").Append(ToolHubApply.ManifestRelativePath)
              .Append("：固定 ").Append(Pinned.Count.ToString(CultureInfo.InvariantCulture))
              .Append(" 个，清单工具 ").Append(Manifest.Tools.Count.ToString(CultureInfo.InvariantCulture))
              .Append(" 个，索引共 ").Append(Entries.Count.ToString(CultureInfo.InvariantCulture)).Append(" 个工具。");
        }
        else
        {
            sb.Append(" 提示：").Append(string.IsNullOrEmpty(Manifest.Error)
                ? "未找到工作区工具清单（" + ToolHubApply.ManifestRelativePath + "），当前仅可搜索内置能力；请先在 AwaDock「工具索引」面板写入工作区。"
                : Manifest.Error);
        }
        int enabled = 0;
        for (int i = 0; i < UpstreamServers.Count; i++)
        {
            if (UpstreamServers[i] is { Enabled: true }) enabled++;
        }
        sb.Append(" 上游 MCP 服务器：已启用 ").Append(enabled.ToString(CultureInfo.InvariantCulture))
          .Append(" / 共 ").Append(UpstreamServers.Count.ToString(CultureInfo.InvariantCulture)).Append(" 个。");
        if (UpstreamConfigError.Length > 0)
            sb.Append(" 上游配置读取提示：").Append(ToolHub.SanitizeText(UpstreamConfigError, 160));
        return sb.ToString();
    }

    string FormatTimeout() => (Options.InvokeTimeoutMs / 1000.0).ToString("0.###", CultureInfo.InvariantCulture);

    string BuildToolsListResponse(JsonElement? id)
    {
        return BuildResultResponse(id, w => WriteToolsListResult(w));
    }

    void WriteToolsListResult(Utf8JsonWriter w)
    {
        w.WriteStartArray("tools");
        WriteSearchToolSpec(w);
        WriteInvokeToolSpec(w);
        w.WriteEndArray();
    }

    void WriteSearchToolSpec(Utf8JsonWriter w)
    {
        string specJson = ToolHub.BuildSearchToolSpecJson();
        w.WriteStartObject();
        using (var specDoc = JsonDocument.Parse(specJson))
        {
            var fn = specDoc.RootElement.GetProperty("function");
            w.WriteString("name", fn.GetProperty("name").GetString() ?? SearchToolName);
            if (fn.TryGetProperty("description", out var desc) && desc.ValueKind == JsonValueKind.String)
                w.WriteString("description", desc.GetString() ?? string.Empty);
            w.WritePropertyName("inputSchema");
            if (fn.TryGetProperty("parameters", out var parameters))
                parameters.WriteTo(w);
            else
            {
                w.WriteStartObject();
                w.WriteEndObject();
            }
        }
        w.WriteEndObject();
    }

    void WriteInvokeToolSpec(Utf8JsonWriter w)
    {
        int enabled = 0;
        for (int i = 0; i < UpstreamServers.Count; i++)
        {
            if (UpstreamServers[i] is { Enabled: true }) enabled++;
        }
        string description =
            "调用已配置的上游 MCP 服务器上的实际工具，并把上游 CallToolResult 内容块转发返回。" +
            "name 使用 server/tool 形式（也兼容 mcp:server/tool 与清单 id），或在工具名唯一时直接使用工具名；" +
            "arguments 必须是与上游工具 inputSchema 匹配的 JSON 对象（省略时为空对象）。" +
            "仅允许调用清单中列出或上游 tools/list 按需发现的已启用服务器工具；" +
            "单次调用超时 " + FormatTimeout() + " 秒，输出超过 " +
            Options.MaxInvokeOutputChars.ToString(CultureInfo.InvariantCulture) + " 字符时截断并标记 truncated。" +
            "当前已启用上游服务器 " + enabled.ToString(CultureInfo.InvariantCulture) + " 个。";
        w.WriteStartObject();
        w.WriteString("name", InvokeToolName);
        w.WriteString("description", description);
        w.WriteStartObject("inputSchema");
        w.WriteString("type", "object");
        w.WriteStartObject("properties");
        w.WriteStartObject("name");
        w.WriteString("type", "string");
        w.WriteString("description", "上游工具标识：优先使用 server/tool（server 为 opencode.json mcp 段中的服务器名，tool 为上游工具名）；工具名唯一时也可只写工具名；兼容 mcp:server/tool 与清单 id。");
        w.WriteEndObject();
        w.WriteStartObject("arguments");
        w.WriteString("type", "object");
        w.WriteString("description", "传给上游工具的 JSON 对象参数；省略时等价于空对象 {}。");
        w.WriteBoolean("additionalProperties", true);
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteStartArray("required");
        w.WriteStringValue("name");
        w.WriteEndArray();
        w.WriteBoolean("additionalProperties", false);
        w.WriteEndObject();
        w.WriteEndObject();
    }

    // ---------------------------------------------------------------- tools/call

    async Task<string?> HandleToolsCallAsync(JsonElement? id, JsonElement? paramsEl, CancellationToken cancellationToken)
    {
        if (paramsEl is not { } p)
            return WriteError(id, -32602, "Invalid params：tools/call 缺少 params");
        if (!p.TryGetProperty("name", out var nameEl) || nameEl.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(nameEl.GetString()))
            return WriteError(id, -32602, "Invalid params：tools/call 缺少字符串参数 name");
        string toolName = (nameEl.GetString() ?? string.Empty).Trim();
        JsonElement? args = null;
        if (p.TryGetProperty("arguments", out var a) && a.ValueKind != JsonValueKind.Null && a.ValueKind != JsonValueKind.Undefined)
        {
            if (a.ValueKind != JsonValueKind.Object)
                return WriteError(id, -32602, "Invalid params：arguments 必须是 JSON 对象");
            args = a;
        }
        if (string.Equals(toolName, InvokeToolName, StringComparison.Ordinal))
            return await HandleToolInvokeCallAsync(id, args, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(toolName, SearchToolName, StringComparison.Ordinal))
            return BuildToolErrorResult(id, "未知工具：" + ToolHub.SanitizeText(toolName, 80) + "。本网关提供 " + SearchToolName + " 与 " + InvokeToolName + " 元工具，请先调用 tools/list 查看。");

        // 参数校验：schema 声明 additionalProperties=false，仅允许 query / kind / limit。
        string query = string.Empty;
        string kind = "all";
        int limit = Options.DefaultLimit;
        if (args is { } argObj)
        {
            foreach (var prop in argObj.EnumerateObject())
            {
                switch (prop.Name)
                {
                    case "query":
                        if (prop.Value.ValueKind != JsonValueKind.String)
                            return WriteError(id, -32602, "Invalid params：query 必须是字符串");
                        query = prop.Value.GetString() ?? string.Empty;
                        break;
                    case "kind":
                        if (prop.Value.ValueKind != JsonValueKind.String)
                            return WriteError(id, -32602, "Invalid params：kind 必须是字符串");
                        kind = ToolHub.NormalizeKindFilter(prop.Value.GetString());
                        break;
                    case "limit":
                        if (prop.Value.ValueKind != JsonValueKind.Number)
                            return WriteError(id, -32602, "Invalid params：limit 必须是整数");
                        if (!prop.Value.TryGetInt32(out int parsedLimit))
                            return WriteError(id, -32602, "Invalid params：limit 必须是 1–" + Options.MaxLimit.ToString(CultureInfo.InvariantCulture) + " 的整数");
                        if (parsedLimit < 1)
                            return WriteError(id, -32602, "Invalid params：limit 必须大于等于 1");
                        limit = parsedLimit > Options.MaxLimit ? Options.MaxLimit : parsedLimit;
                        break;
                    default:
                        return WriteError(id, -32602, "Invalid params：未知参数 " + ToolHub.SanitizeText(prop.Name, 40));
                }
            }
            if (!argObj.TryGetProperty("query", out _))
                return WriteError(id, -32602, "Invalid params：缺少必填参数 query（可为空字符串）");
        }
        else
        {
            return WriteError(id, -32602, "Invalid params：缺少必填参数 query（可为空字符串）");
        }

        var kindFilter = ToolHub.KindForFilter(kind);
        var results = ToolHub.Search(Entries, query, kindFilter, Pinned, limit);
        return BuildToolSearchResponse(id, query, kind, limit, results);
    }

    // ---------------------------------------------------------------- tool_invoke

    sealed record ResolvedTool(McpServer? Server, string ServerName, string ToolName, string Error)
    {
        public bool Ok => Server is not null && Error.Length == 0;
    }

    async Task<string?> HandleToolInvokeCallAsync(JsonElement? id, JsonElement? args, CancellationToken cancellationToken)
    {
        if (args is not { } argObj)
            return WriteError(id, -32602, "Invalid params：tool_invoke 缺少必填参数 name");
        string name = string.Empty;
        bool hasName = false;
        string argumentsJson = "{}";
        foreach (var prop in argObj.EnumerateObject())
        {
            switch (prop.Name)
            {
                case "name":
                    if (prop.Value.ValueKind != JsonValueKind.String)
                        return WriteError(id, -32602, "Invalid params：name 必须是字符串");
                    name = (prop.Value.GetString() ?? string.Empty).Trim();
                    hasName = true;
                    break;
                case "arguments":
                    if (prop.Value.ValueKind == JsonValueKind.Null || prop.Value.ValueKind == JsonValueKind.Undefined)
                    {
                        argumentsJson = "{}";
                    }
                    else if (prop.Value.ValueKind == JsonValueKind.Object)
                    {
                        argumentsJson = prop.Value.GetRawText();
                    }
                    else
                    {
                        return WriteError(id, -32602, "Invalid params：tool_invoke 的 arguments 必须是 JSON 对象");
                    }
                    break;
                default:
                    return WriteError(id, -32602, "Invalid params：未知参数 " + ToolHub.SanitizeText(prop.Name, 40));
            }
        }
        if (!hasName || name.Length == 0)
            return WriteError(id, -32602, "Invalid params：tool_invoke 缺少非空字符串参数 name");
        if (name.Length > 200)
            return WriteError(id, -32602, "Invalid params：name 过长（最多 200 字符）");
        if (argumentsJson.Length > Options.MaxRequestChars)
            return WriteError(id, -32602, "Invalid params：arguments 超过大小上限（最多 " + Options.MaxRequestChars.ToString(CultureInfo.InvariantCulture) + " 字符）");

        bool acquired = false;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(Options.InvokeTimeoutMs);
        try
        {
            try
            {
                await _invokeGate.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
                acquired = true;
            }
            catch (OperationCanceledException)
            {
                if (cancellationToken.IsCancellationRequested)
                    return BuildToolInvokeErrorResponse(id, string.Empty, name, "工具调用已取消", 0);
                return BuildToolInvokeErrorResponse(id, string.Empty, name, "工具调用超时（等待并发槽位超过 " + FormatTimeout() + " 秒，当前并发上限 " + Options.MaxConcurrentInvokes.ToString(CultureInfo.InvariantCulture) + "）", 0);
            }

            ResolvedTool resolved;
            try
            {
                resolved = await ResolveToolAsync(name, timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (cancellationToken.IsCancellationRequested)
                    return BuildToolInvokeErrorResponse(id, string.Empty, name, "工具调用已取消", 0);
                return BuildToolInvokeErrorResponse(id, string.Empty, name, "解析上游工具超时（" + FormatTimeout() + " 秒）", 0);
            }
            catch (Exception ex)
            {
                return BuildToolInvokeErrorResponse(id, string.Empty, name, "解析上游工具失败：" + SafeErrorMessage(ex), 0);
            }
            if (!resolved.Ok)
                return BuildToolInvokeErrorResponse(id, resolved.ServerName, resolved.ToolName, resolved.Error, 0);

            McpRpcParseResult reply;
            try
            {
                reply = await _upstreamClient.CallToolAsync(resolved.Server!, resolved.ToolName, argumentsJson, timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (cancellationToken.IsCancellationRequested)
                    return BuildToolInvokeErrorResponse(id, resolved.ServerName, resolved.ToolName, "工具调用已取消", 0);
                return BuildToolInvokeErrorResponse(id, resolved.ServerName, resolved.ToolName, "工具调用超时（" + FormatTimeout() + " 秒）", 0);
            }
            catch (Exception ex)
            {
                return BuildToolInvokeErrorResponse(id, resolved.ServerName, resolved.ToolName, "上游工具调用异常：" + SafeErrorMessage(ex), 0);
            }
            return BuildInvokeResponse(id, resolved.ServerName, resolved.ToolName, reply);
        }
        finally
        {
            if (acquired) _invokeGate.Release();
        }
    }

    static string SafeErrorMessage(Exception ex)
    {
        string message = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
        return ToolHub.SanitizeText(message, 300);
    }

    McpServer? FindUpstreamServer(string name)
    {
        for (int i = 0; i < UpstreamServers.Count; i++)
        {
            if (string.Equals(UpstreamServers[i].Name, name, StringComparison.Ordinal)) return UpstreamServers[i];
        }
        return null;
    }

    string ConfiguredServersHint()
    {
        var sb = new StringBuilder();
        for (int i = 0; i < UpstreamServers.Count; i++)
        {
            var s = UpstreamServers[i];
            if (sb.Length > 0) sb.Append("、");
            sb.Append(ToolHub.SanitizeText(s.Name, 64));
            if (!s.Enabled) sb.Append("（已禁用）");
        }
        if (sb.Length == 0)
        {
            if (UpstreamConfigError.Length > 0) return "当前工作区 opencode.json 上游配置不可用：" + ToolHub.SanitizeText(UpstreamConfigError, 160);
            return "当前工作区 opencode.json 未配置上游 MCP 服务器（" + McpServerKey + " 自身除外）";
        }
        return "已配置的上游 MCP 服务器：" + sb;
    }

    async Task<ResolvedTool> ResolveToolAsync(string requestName, CancellationToken ct)
    {
        string raw = (requestName ?? string.Empty).Trim();
        if (raw.StartsWith("mcp:", StringComparison.OrdinalIgnoreCase)) raw = raw[4..];
        if (raw.Length == 0) return new ResolvedTool(null, string.Empty, string.Empty, "工具名不能为空");

        // 先按已配置服务器名做最长前缀匹配，兼容服务器名本身包含 '/' 的情况。
        McpServer? prefixed = null;
        string prefixedTool = string.Empty;
        for (int i = 0; i < UpstreamServers.Count; i++)
        {
            var s = UpstreamServers[i];
            string prefix = s.Name + "/";
            if (raw.StartsWith(prefix, StringComparison.Ordinal) && (prefixed is null || s.Name.Length > prefixed.Name.Length))
            {
                prefixed = s;
                prefixedTool = raw[prefix.Length..];
            }
        }
        if (prefixed is not null)
        {
            return await ResolveServerToolAsync(prefixed, prefixedTool.Trim(), ct).ConfigureAwait(false);
        }
        int slash = raw.IndexOf('/');
        if (slash >= 0)
        {
            string serverName = raw[..slash].Trim();
            string toolName = raw[(slash + 1)..].Trim();
            if (serverName.Length == 0 || toolName.Length == 0)
                return new ResolvedTool(null, serverName, toolName, "工具标识格式应为 server/tool（server 与 tool 均不能为空）：" + ToolHub.SanitizeText(raw, 120));
            var server = FindUpstreamServer(serverName);
            if (server is null)
                return new ResolvedTool(null, serverName, toolName, "未配置上游 MCP 服务器：" + ToolHub.SanitizeText(serverName, 80) + "。" + ConfiguredServersHint());
            return await ResolveServerToolAsync(server, toolName, ct).ConfigureAwait(false);
        }
        return await ResolvePlainToolAsync(raw, ct).ConfigureAwait(false);
    }

    async Task<ResolvedTool> ResolveServerToolAsync(McpServer server, string toolName, CancellationToken ct)
    {
        string safeServer = ToolHub.SanitizeText(server.Name, 80);
        string safeTool = ToolHub.SanitizeText(toolName, ToolHub.MaxNameChars);
        if (toolName.Length == 0)
            return new ResolvedTool(server, safeServer, string.Empty, "工具名不能为空（格式应为 server/tool）");
        if (!server.Enabled)
            return new ResolvedTool(server, safeServer, safeTool, "MCP 服务器已禁用：" + safeServer);
        string transport = McpUpstreamClient.NormalizeTransport(server.Transport);
        if (transport == "local")
        {
            string validation = ExtensionsCatalog.ValidateCommand(server.Command);
            if (validation.Length > 0) return new ResolvedTool(server, safeServer, safeTool, "MCP 服务器 " + safeServer + " 配置无效：" + validation);
        }
        else if (transport == "remote")
        {
            string validation = ExtensionsCatalog.ValidateUrl(server.Url);
            if (validation.Length > 0) return new ResolvedTool(server, safeServer, safeTool, "MCP 服务器 " + safeServer + " 配置无效：" + validation);
        }
        else
        {
            return new ResolvedTool(server, safeServer, safeTool, "MCP 服务器 " + safeServer + " 使用了不支持的传输类型：" + ToolHub.SanitizeText(server.Transport, 24));
        }
        if (IsToolInManifest(server.Name, toolName))
            return new ResolvedTool(server, safeServer, toolName, string.Empty);

        IReadOnlyList<McpToolInfo> tools;
        try
        {
            tools = await DiscoverToolsAsync(server, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ResolvedTool(server, safeServer, safeTool, "无法获取上游 MCP 服务器 " + safeServer + " 的工具列表：" + SafeErrorMessage(ex));
        }
        if (ContainsTool(tools, toolName))
            return new ResolvedTool(server, safeServer, toolName, string.Empty);
        return new ResolvedTool(server, safeServer, safeTool, "工具不存在或未在允许列表中：上游 MCP 服务器 " + safeServer + " 未提供工具 " + safeTool);
    }

    async Task<ResolvedTool> ResolvePlainToolAsync(string toolName, CancellationToken ct)
    {
        string safeTool = ToolHub.SanitizeText(toolName, ToolHub.MaxNameChars);
        // 1) 先查工作区清单 / 已加载索引中的 MCP 条目。
        var manifestServers = new List<string>();
        for (int i = 0; i < Entries.Count; i++)
        {
            var e = Entries[i];
            if (e.Kind != ToolKind.Mcp || !e.Enabled) continue;
            if (!string.Equals(e.Name, toolName, StringComparison.Ordinal)) continue;
            string source = (e.Source ?? string.Empty).Trim();
            if (source.Length == 0) continue;
            bool seen = false;
            for (int k = 0; k < manifestServers.Count; k++)
            {
                if (string.Equals(manifestServers[k], source, StringComparison.Ordinal)) { seen = true; break; }
            }
            if (!seen) manifestServers.Add(source);
        }
        if (manifestServers.Count > 1)
            return new ResolvedTool(null, string.Empty, safeTool, "工具名 " + safeTool + " 在多个上游 MCP 服务器中存在歧义（" + string.Join("、", manifestServers) + "），请使用 server/tool 形式指定");
        if (manifestServers.Count == 1)
        {
            string serverName = manifestServers[0];
            var server = FindUpstreamServer(serverName);
            if (server is null)
                return new ResolvedTool(null, ToolHub.SanitizeText(serverName, 80), safeTool, "工具 " + safeTool + " 所属的 MCP 服务器未在 opencode.json 中配置：" + ToolHub.SanitizeText(serverName, 80) + "。" + ConfiguredServersHint());
            if (!server.Enabled)
                return new ResolvedTool(server, ToolHub.SanitizeText(serverName, 80), safeTool, "MCP 服务器已禁用：" + ToolHub.SanitizeText(serverName, 80));
            return await ResolveServerToolAsync(server, toolName, ct).ConfigureAwait(false);
        }

        // 2) 清单中没有：对已启用的上游服务器按需 tools/list 发现（结果按服务器缓存）。
        var matches = new List<McpServer>();
        var discoveryErrors = new List<string>();
        for (int i = 0; i < UpstreamServers.Count; i++)
        {
            var server = UpstreamServers[i];
            if (server is null || !server.Enabled) continue;
            if (string.Equals(server.Name, McpServerKey, StringComparison.Ordinal)) continue;
            string transport = McpUpstreamClient.NormalizeTransport(server.Transport);
            if (transport == "local" && ExtensionsCatalog.ValidateCommand(server.Command).Length > 0) continue;
            if (transport == "remote" && ExtensionsCatalog.ValidateUrl(server.Url).Length > 0) continue;
            if (transport != "local" && transport != "remote") continue;
            try
            {
                var tools = await DiscoverToolsAsync(server, ct).ConfigureAwait(false);
                if (ContainsTool(tools, toolName)) matches.Add(server);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                discoveryErrors.Add(ToolHub.SanitizeText(server.Name, 64) + "：" + SafeErrorMessage(ex));
            }
        }
        if (matches.Count > 1)
        {
            var names = new List<string>();
            for (int i = 0; i < matches.Count; i++) names.Add(ToolHub.SanitizeText(matches[i].Name, 64));
            return new ResolvedTool(null, string.Empty, safeTool, "工具名 " + safeTool + " 在多个上游 MCP 服务器中存在歧义（" + string.Join("、", names) + "），请使用 server/tool 形式指定");
        }
        if (matches.Count == 1)
            return new ResolvedTool(matches[0], ToolHub.SanitizeText(matches[0].Name, 80), toolName, string.Empty);
        string suffix = discoveryErrors.Count > 0 ? "；部分上游服务器发现失败：" + string.Join("；", discoveryErrors) : string.Empty;
        return new ResolvedTool(null, string.Empty, safeTool, "未知工具或不在允许列表中：" + safeTool + "（工作区清单未列出，且已启用上游 MCP 服务器未提供该工具）" + suffix);
    }

    bool IsToolInManifest(string serverName, string toolName)
    {
        string id = "mcp:" + serverName + "/" + toolName;
        for (int i = 0; i < Entries.Count; i++)
        {
            var e = Entries[i];
            if (e.Kind != ToolKind.Mcp || !e.Enabled) continue;
            if (string.Equals(e.Id, id, StringComparison.Ordinal)) return true;
            if (string.Equals(e.Name, toolName, StringComparison.Ordinal) &&
                string.Equals((e.Source ?? string.Empty).Trim(), serverName, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    static bool ContainsTool(IReadOnlyList<McpToolInfo> tools, string toolName)
    {
        for (int i = 0; i < tools.Count; i++)
        {
            if (string.Equals(tools[i].Name, toolName, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    async Task<IReadOnlyList<McpToolInfo>> DiscoverToolsAsync(McpServer server, CancellationToken ct)
    {
        lock (_toolCacheLock)
        {
            if (_toolCache.TryGetValue(server.Name, out var cached)) return cached;
        }
        var page = await _upstreamClient.ListToolsAsync(server, ct).ConfigureAwait(false);
        IReadOnlyList<McpToolInfo> tools = page?.Tools ?? Array.Empty<McpToolInfo>();
        lock (_toolCacheLock)
        {
            if (_toolCache.TryGetValue(server.Name, out var existing)) return existing;
            _toolCache[server.Name] = tools;
        }
        return tools;
    }

    string BuildInvokeResponse(JsonElement? id, string server, string tool, McpRpcParseResult reply)
    {
        if (reply.Kind == McpRpcKind.ErrorResponse)
            return BuildToolInvokeErrorResponse(id, server, tool, "上游工具调用失败（JSON-RPC " + reply.ErrorCode.ToString(CultureInfo.InvariantCulture) + "）：" + reply.Error, reply.ErrorCode);
        if (reply.Kind != McpRpcKind.Response)
            return BuildToolInvokeErrorResponse(id, server, tool, "上游工具调用失败：" + (reply.Error.Length > 0 ? reply.Error : "未返回有效响应"), 0);
        string raw = string.IsNullOrWhiteSpace(reply.ResultJson) ? "{}" : reply.ResultJson;
        int maxChars = Options.MaxInvokeOutputChars;
        bool upstreamIsError = false;
        bool hasContentBlocks = false;
        bool hasStructured = false;
        JsonDocument? parsed = null;
        try
        {
            try
            {
                parsed = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 32 });
                var root = parsed.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("isError", out var errEl) && errEl.ValueKind == JsonValueKind.True) upstreamIsError = true;
                    if (root.TryGetProperty("content", out var contentEl) && contentEl.ValueKind == JsonValueKind.Array) hasContentBlocks = true;
                    if (root.TryGetProperty("structuredContent", out var scEl) && (scEl.ValueKind == JsonValueKind.Object || scEl.ValueKind == JsonValueKind.Array)) hasStructured = true;
                }
            }
            catch
            {
                parsed?.Dispose();
                parsed = null;
            }
            bool truncated = raw.Length > maxChars;
            string truncatedText = string.Empty;
            if (truncated)
            {
                string marker = "\n…[truncated: original " + raw.Length.ToString(CultureInfo.InvariantCulture) + " chars, limit " + maxChars.ToString(CultureInfo.InvariantCulture) + " chars]";
                int keep = maxChars - marker.Length;
                if (keep < 0) keep = 0;
                if (keep > raw.Length) keep = raw.Length;
                if (keep > 0 && char.IsHighSurrogate(raw[keep - 1])) keep--;
                truncatedText = raw[..keep] + marker;
            }
            return BuildResultResponse(id, w =>
            {
                w.WriteStartArray("content");
                if (truncated)
                {
                    w.WriteStartObject();
                    w.WriteString("type", "text");
                    w.WriteString("text", truncatedText);
                    w.WriteEndObject();
                }
                else if (parsed is { } doc && hasContentBlocks && doc.RootElement.TryGetProperty("content", out var contentEl))
                {
                    foreach (var block in contentEl.EnumerateArray())
                        block.WriteTo(w);
                }
                else
                {
                    w.WriteStartObject();
                    w.WriteString("type", "text");
                    w.WriteString("text", raw);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteStartObject("structuredContent");
                w.WriteString("server", server);
                w.WriteString("tool", tool);
                w.WriteBoolean("isError", upstreamIsError);
                w.WriteBoolean("truncated", truncated);
                w.WriteNumber("originalChars", raw.Length);
                w.WriteNumber("returnedChars", truncated ? truncatedText.Length : raw.Length);
                w.WriteNumber("maxOutputChars", maxChars);
                if (!truncated && hasStructured && parsed is { } doc2 && doc2.RootElement.TryGetProperty("structuredContent", out var upstreamStructured))
                {
                    w.WritePropertyName("upstreamStructuredContent");
                    upstreamStructured.WriteTo(w);
                }
                w.WriteEndObject();
                w.WriteBoolean("isError", upstreamIsError);
            });
        }
        finally
        {
            parsed?.Dispose();
        }
    }

    string BuildToolInvokeErrorResponse(JsonElement? id, string server, string tool, string message, int errorCode)
    {
        string text = ToolHub.SanitizeText(message, 800);
        if (text.Length == 0) text = "上游工具调用失败";
        return BuildResultResponse(id, w =>
        {
            w.WriteStartArray("content");
            w.WriteStartObject();
            w.WriteString("type", "text");
            w.WriteString("text", text);
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteStartObject("structuredContent");
            w.WriteString("server", ToolHub.SanitizeText(server, 80));
            w.WriteString("tool", ToolHub.SanitizeText(tool, ToolHub.MaxNameChars));
            w.WriteBoolean("isError", true);
            w.WriteBoolean("truncated", false);
            w.WriteString("error", text);
            if (errorCode != 0) w.WriteNumber("errorCode", errorCode);
            w.WriteEndObject();
            w.WriteBoolean("isError", true);
        });
    }

    string BuildToolErrorResult(JsonElement? id, string message)
    {
        string text = ToolHub.SanitizeText(message, 400);
        return BuildResultResponse(id, w =>
        {
            w.WriteStartArray("content");
            w.WriteStartObject();
            w.WriteString("type", "text");
            w.WriteString("text", text);
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteBoolean("isError", true);
        });
    }

    // ---------------------------------------------------------------- tool_search result

    string BuildToolSearchResponse(JsonElement? id, string query, string kind, int limit, IReadOnlyList<ToolSearchResult> results)
    {
        int maxChars = Options.MaxResponseChars;
        int include = results.Count;
        string response = string.Empty;
        while (true)
        {
            response = WriteToolSearchResponse(id, query, kind, limit, results, include);
            if (response.Length <= maxChars) return response;
            if (include == 0) break;
            include--;
        }
        // 极端小的响应上限：退化为最小合法结果并裁剪文本直到满足上限。
        response = WriteMinimalToolSearchResponse(id, results.Count, 0);
        if (response.Length <= maxChars) return response;
        string prefix = "搜索完成，但响应超过上限（" + maxChars.ToString(CultureInfo.InvariantCulture) + " 字符），命中 " + results.Count.ToString(CultureInfo.InvariantCulture) + " 条，省略全部明细。";
        var clipped = new StringBuilder();
        for (int i = 0; i < prefix.Length; i++)
        {
            clipped.Append(prefix[i]);
            string candidate = WriteMinimalToolSearchResponse(id, results.Count, 0, clipped.ToString());
            if (candidate.Length > maxChars)
            {
                clipped.Length--;
                break;
            }
            response = candidate;
        }
        return response;
    }

    string WriteToolSearchResponse(JsonElement? id, string query, string kind, int limit, IReadOnlyList<ToolSearchResult> results, int include)
    {
        if (include < 0) include = 0;
        if (include > results.Count) include = results.Count;
        bool truncated = include < results.Count;
        string text = BuildSearchSummaryText(query, kind, limit, results, include, truncated);
        return BuildResultResponse(id, w =>
        {
            w.WriteStartArray("content");
            w.WriteStartObject();
            w.WriteString("type", "text");
            w.WriteString("text", text);
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteStartObject("structuredContent");
            w.WriteString("query", query);
            w.WriteString("kind", kind);
            w.WriteNumber("limit", limit);
            w.WriteNumber("total", results.Count);
            w.WriteNumber("returned", include);
            w.WriteBoolean("truncated", truncated);
            w.WriteNumber("omittedBySize", results.Count - include);
            w.WriteBoolean("manifestAvailable", Manifest.Available);
            w.WriteString("manifestPath", Manifest.Path);
            w.WriteString("manifestGeneratedAt", Manifest.GeneratedAt);
            w.WriteNumber("indexCount", Entries.Count);
            w.WriteNumber("pinnedCount", Pinned.Count);
            w.WriteStartArray("tools");
            for (int i = 0; i < include; i++)
            {
                var r = results[i];
                var e = r.Entry;
                w.WriteStartObject();
                w.WriteString("id", e.Id);
                w.WriteString("name", e.Name);
                w.WriteString("title", e.Title);
                w.WriteString("kind", ToolHub.KindKey(e.Kind));
                w.WriteString("kindLabel", ToolHub.KindLabel(e.Kind));
                w.WriteString("source", e.Source);
                w.WriteString("description", e.Description);
                w.WriteStartArray("tags");
                if (e.Tags is not null)
                {
                    for (int t = 0; t < e.Tags.Count && t < ToolHub.MaxTags; t++)
                        w.WriteStringValue(ToolHub.SanitizeText(e.Tags[t], ToolHub.MaxTagChars));
                }
                w.WriteEndArray();
                if (e.SchemaPreview.Length > 0) w.WriteString("schemaPreview", e.SchemaPreview);
                w.WriteNumber("score", r.Score);
                w.WriteBoolean("pinned", ToolHub.IsPinned(Pinned, e.Id));
                w.WriteStartArray("matchedTerms");
                for (int t = 0; t < r.MatchedTerms.Count; t++) w.WriteStringValue(r.MatchedTerms[t]);
                w.WriteEndArray();
                w.WriteStartArray("matchedFields");
                for (int t = 0; t < r.MatchedFields.Count; t++) w.WriteStringValue(r.MatchedFields[t]);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteBoolean("isError", false);
        });
    }

    string WriteMinimalToolSearchResponse(JsonElement? id, int total, int include, string? overrideText = null)
    {
        string text = overrideText ?? "搜索完成，但响应超过上限，已省略全部明细（命中 " + total.ToString(CultureInfo.InvariantCulture) + " 条）。";
        return BuildResultResponse(id, w =>
        {
            w.WriteStartArray("content");
            w.WriteStartObject();
            w.WriteString("type", "text");
            w.WriteString("text", text);
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteStartObject("structuredContent");
            w.WriteNumber("total", total);
            w.WriteNumber("returned", include);
            w.WriteBoolean("truncated", true);
            w.WriteNumber("omittedBySize", total - include);
            w.WriteStartArray("tools");
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteBoolean("isError", false);
        });
    }

    string BuildSearchSummaryText(string query, string kind, int limit, IReadOnlyList<ToolSearchResult> results, int include, bool truncated)
    {
        var sb = new StringBuilder();
        if (!Manifest.Available)
        {
            sb.Append("提示：").Append(string.IsNullOrEmpty(Manifest.Error)
                ? "未找到工作区工具清单（" + ToolHubApply.ManifestRelativePath + "），当前仅搜索内置能力；请先在 AwaDock「工具索引」面板写入工作区。"
                : Manifest.Error).Append('\n');
        }
        string trimmedQuery = ToolHub.SanitizeText(query, ToolHub.MaxQueryChars).Trim();
        bool kindFiltered = kind != "all";
        if (trimmedQuery.Length == 0)
        {
            sb.Append("未提供搜索词：返回固定工具与索引前 ").Append(include.ToString(CultureInfo.InvariantCulture))
              .Append(" 个工具（索引 ").Append(Entries.Count.ToString(CultureInfo.InvariantCulture))
              .Append(" 个，可用 ").Append(results.Count.ToString(CultureInfo.InvariantCulture)).Append(" 条");
            if (kindFiltered) sb.Append("，筛选：").Append(kind);
            sb.Append("）。\n");
        }
        else
        {
            sb.Append("在 ").Append(Entries.Count.ToString(CultureInfo.InvariantCulture)).Append(" 个工具中搜索「")
              .Append(trimmedQuery).Append('」');
            if (kindFiltered) sb.Append("（类别 ").Append(kind).Append('）');
            sb.Append("：命中 ").Append(results.Count.ToString(CultureInfo.InvariantCulture)).Append(" 个，返回 ")
              .Append(include.ToString(CultureInfo.InvariantCulture)).Append(" 条（limit ")
              .Append(limit.ToString(CultureInfo.InvariantCulture)).Append("）。\n");
        }
        if (results.Count == 0)
        {
            sb.Append("没有找到匹配的工具。可换用英文工具名 / 来源 / 标签关键字，或先写入包含更多工具的工作区清单后再搜索。");
            return sb.ToString();
        }
        for (int i = 0; i < include; i++)
        {
            var r = results[i];
            var e = r.Entry;
            sb.Append((i + 1).ToString(CultureInfo.InvariantCulture)).Append(". [").Append(ToolHub.KindLabel(e.Kind)).Append("] ")
              .Append(ToolHub.SanitizeText(e.Title.Length > 0 ? e.Title : e.Name, ToolHub.MaxNameChars))
              .Append(" (").Append(e.Name).Append(") · id=").Append(e.Id);
            if (e.Source.Length > 0) sb.Append(" · 来源：").Append(ToolHub.SanitizeText(e.Source, ToolHub.MaxSourceChars));
            if (ToolHub.IsPinned(Pinned, e.Id)) sb.Append(" · 已固定");
            if (r.Score > 0) sb.Append(" · 得分 ").Append(r.Score.ToString(CultureInfo.InvariantCulture));
            sb.Append('\n');
            string desc = ToolHub.SanitizeText(e.Description, MaxTextLineChars);
            if (desc.Length > 0) sb.Append("   ").Append(desc).Append('\n');
            string schema = ToolHub.SanitizeText(e.SchemaPreview, ToolHub.ManifestSchemaChars);
            if (schema.Length > 0) sb.Append("   schema: ").Append(schema).Append('\n');
        }
        if (truncated)
        {
            int omitted = results.Count - include;
            sb.Append("…（响应超过 ").Append(Options.MaxResponseChars.ToString(CultureInfo.InvariantCulture))
              .Append(" 字符上限，已省略 ").Append(omitted.ToString(CultureInfo.InvariantCulture))
              .Append(" 条；可用更精确的 query 或更小的 limit 缩小结果）");
        }
        return sb.ToString();
    }

    // ---------------------------------------------------------------- json writers

    string BuildResultResponse(JsonElement? id, Action<Utf8JsonWriter> writeResult)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            WriteId(w, id);
            w.WritePropertyName("result");
            w.WriteStartObject();
            writeResult(w);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    static string WriteError(JsonElement? id, int code, string message)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            WriteId(w, id);
            w.WriteStartObject("error");
            w.WriteNumber("code", code);
            w.WriteString("message", message ?? string.Empty);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    static void WriteId(Utf8JsonWriter w, JsonElement? id)
    {
        w.WritePropertyName("id");
        if (id is { } v && (v.ValueKind == JsonValueKind.String || v.ValueKind == JsonValueKind.Number)) v.WriteTo(w);
        else w.WriteNullValue();
    }

    // ---------------------------------------------------------------- opencode.json / snippet helpers

    static string CleanPathArg(string? raw, string fallback)
    {
        string s = raw ?? string.Empty;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsControl(c)) continue;
            sb.Append(c);
        }
        string cleaned = sb.ToString().Trim();
        return cleaned.Length > 0 ? cleaned : fallback;
    }

    /// <summary>网关启动命令：["&lt;AwaDock&gt;", "tool-gateway", "--workspace", "&lt;工作区&gt;"]。</summary>
    public static IReadOnlyList<string> BuildGatewayCommand(string? binaryPath, string? workspacePath)
    {
        string binary = CleanPathArg(binaryPath, "AwaDock.exe");
        string ws = CleanPathArg(workspacePath, ".");
        return [binary, GatewayCommandName, "--workspace", ws];
    }

    /// <summary>可直接合并进工作区 opencode.json 的 mcp 配置片段（local 类型 + command 数组）。</summary>
    public static string BuildOpenCodeMcpConfig(string? binaryPath, string? workspacePath)
    {
        var command = BuildGatewayCommand(binaryPath, workspacePath);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("mcp");
            writer.WriteStartObject(McpServerKey);
            writer.WriteString("type", "local");
            writer.WriteStartArray("command");
            for (int i = 0; i < command.Count; i++) writer.WriteStringValue(command[i]);
            writer.WriteEndArray();
            writer.WriteBoolean("enabled", true);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    static string FormatDefaultTimeout() => (ToolGatewayOptions.DefaultInvokeTimeoutMs / 1000.0).ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>面向用户的中文配置说明：先写清单，再把 mcp 片段合并进 opencode.json，然后重启 Agent 会话。</summary>
    public static string BuildGatewaySnippet(string? binaryPath, string? workspacePath)
    {
        var command = BuildGatewayCommand(binaryPath, workspacePath);
        var sb = new StringBuilder();
        sb.AppendLine("本地工具网关（MCP stdio）接入步骤：");
        sb.AppendLine("1. 先在 AwaDock「工具索引」面板点击「写入工作区」，生成 " + ToolHubApply.ManifestRelativePath + "。");
        sb.AppendLine("2. 把下面的配置合并进工作区 opencode.json（保留原有 $schema 与其他字段，可重复写入）：");
        sb.AppendLine(BuildOpenCodeMcpConfig(binaryPath, workspacePath));
        sb.AppendLine("3. 重启 Agent 会话后，Agent 会看到 " + SearchToolName + " 与 " + InvokeToolName + " 两个元工具：" +
            SearchToolName + " 调用 tools/call 按关键字搜索工具索引并按需加载工具定义；" +
            InvokeToolName + " 把实际调用转发给工作区 opencode.json mcp 段中已配置的上游 MCP 服务器（name 兼容 server/tool 或唯一工具名，arguments 为 JSON 对象；支持本地 stdio 与远程 Streamable HTTP，清单未列出时按需 tools/list 发现）。");
        sb.AppendLine("   上游调用默认超时 " + FormatDefaultTimeout() + " 秒、单次输出上限 " + ToolGatewayOptions.DefaultMaxInvokeOutputChars.ToString(CultureInfo.InvariantCulture) +
            " 字符（超出截断并标记 truncated）、并发上限 " + ToolGatewayOptions.DefaultMaxConcurrentInvokes.ToString(CultureInfo.InvariantCulture) + "；" +
            "可通过 --invoke-timeout-ms / --max-invoke-output / --max-concurrent-invokes 调整。");
        sb.AppendLine("启动命令：" + string.Join(" ", command));
        sb.AppendLine("协议：换行分隔的 JSON-RPC 2.0（MCP stdio），stdout 仅输出协议消息，日志写入 stderr。");
        return sb.ToString();
    }
}

/// <summary>
/// 把网关 MCP 条目安全写入 opencode.json 文本：复用 OpenCodeConfigDocument，保留 $schema 与未知字段，
/// 同名条目（awadock-tool-gateway）幂等更新。纯文本变换，不触碰文件系统。
/// </summary>
public static class ToolGatewayConfig
{
    public static McpServerDraft BuildDraft(string? binaryPath, string? workspacePath) =>
        new(ToolGateway.McpServerKey, "local", ToolGateway.BuildGatewayCommand(binaryPath, workspacePath), string.Empty, true);

    public static bool TryApplyToConfigText(string? existingConfigJson, string? binaryPath, string? workspacePath, out string updatedJson, out string error)
    {
        updatedJson = string.Empty;
        error = string.Empty;
        OpenCodeConfigDocument doc;
        if (string.IsNullOrWhiteSpace(existingConfigJson))
        {
            doc = OpenCodeConfigDocument.CreateNew();
        }
        else if (!OpenCodeConfigDocument.TryParse(existingConfigJson, out var parsed, out string parseError))
        {
            error = parseError + "；为避免覆盖已有配置，请先修复文件内容";
            return false;
        }
        else
        {
            doc = parsed!;
        }
        string applyError = doc.AddOrUpdateMcpServer(BuildDraft(binaryPath, workspacePath));
        if (applyError.Length > 0)
        {
            error = applyError;
            return false;
        }
        updatedJson = doc.ToJson();
        return true;
    }

    /// <summary>判断 opencode.json 文本中是否已存在网关 MCP 条目。</summary>
    public static bool ConfigHasGateway(string? configJson)
    {
        if (!OpenCodeConfigDocument.TryParse(configJson, out var doc, out _) || doc is null) return false;
        var servers = doc.ReadMcpServers();
        for (int i = 0; i < servers.Count; i++)
        {
            if (string.Equals(servers[i].Name, ToolGateway.McpServerKey, StringComparison.Ordinal)) return true;
        }
        return false;
    }
}
