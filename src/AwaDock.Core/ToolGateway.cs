using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AwaDock.Core;

/// <summary>本地工具网关（MCP stdio）的边界配置：响应字符上限、默认 / 最大返回条数与单条请求字符上限。</summary>
public sealed record ToolGatewayOptions(
    int MaxResponseChars = ToolGatewayOptions.DefaultMaxResponseChars,
    int DefaultLimit = ToolGatewayOptions.DefaultSearchLimit,
    int MaxLimit = ToolGatewayOptions.DefaultMaxSearchLimit,
    int MaxRequestChars = ToolGatewayOptions.DefaultMaxRequestChars)
{
    public const int DefaultMaxResponseChars = 24_000;
    public const int MinResponseChars = 256;
    public const int MaxResponseCharsLimit = 200_000;
    public const int DefaultSearchLimit = 10;
    public const int DefaultMaxSearchLimit = 50;
    public const int DefaultMaxRequestChars = 256 * 1024;
    public const int MinRequestChars = 1024;
    public const int MaxRequestCharsLimit = 1024 * 1024;

    public ToolGatewayOptions Normalize()
    {
        int maxResponse = Clamp(MaxResponseChars, MinResponseChars, MaxResponseCharsLimit);
        int maxLimit = Clamp(MaxLimit, 1, ToolHub.SearchLimitMax);
        int defaultLimit = Clamp(DefaultLimit, 1, maxLimit);
        int maxRequest = Clamp(MaxRequestChars, MinRequestChars, MaxRequestCharsLimit);
        return new ToolGatewayOptions(maxResponse, defaultLimit, maxLimit, maxRequest);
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
/// 本地工具网关纯逻辑：把工作区 Tool Hub 索引暴露为单个 tool_search 元工具（MCP stdio / JSON-RPC 2.0）。
/// 只使用 JsonDocument / Utf8JsonWriter 手工读写，无反射，NativeAOT / WASM 均可用。
/// 不读文件、不写 stdout：宿主把一行 JSON 交给 <see cref="HandleLine"/>，拿到返回的响应行（通知返回 null）。
/// </summary>
public sealed class ToolGateway
{
    public const string ServerName = "awadock-tool-gateway";
    public const string ServerVersion = "2.0.0";
    public const string DefaultProtocolVersion = "2025-06-18";
    public const string GatewayCommandName = "tool-gateway";
    public const string McpServerKey = "awadock-tool-gateway";
    public const string SearchToolName = ToolHub.SearchToolName;
    public const int MaxProtocolVersionChars = 32;
    public const int MaxTextLineChars = 160;

    public ToolGatewayOptions Options { get; }
    public IReadOnlyList<ToolEntry> Entries { get; }
    public IReadOnlyList<string> Pinned { get; }
    public ToolGatewayManifest Manifest { get; }

    public ToolGateway(
        IReadOnlyList<ToolEntry>? entries,
        IReadOnlyList<string>? pinned,
        ToolGatewayOptions? options = null,
        ToolGatewayManifest? manifest = null)
    {
        Options = (options ?? new ToolGatewayOptions()).Normalize();
        Entries = entries ?? Array.Empty<ToolEntry>();
        Pinned = ToolHub.NormalizePinned(pinned, ToolHub.MaxActiveToolsLimit);
        Manifest = manifest ?? new ToolGatewayManifest(true, string.Empty, string.Empty, string.Empty, Pinned, Entries);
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
    public static ToolGateway FromManifestJson(string? manifestJson, ToolGatewayOptions? options = null, bool includeBuiltIns = true, string? manifestPath = null)
    {
        var manifest = ParseManifest(manifestJson, manifestPath);
        var entries = BuildEntries(manifest.Tools, includeBuiltIns);
        return new ToolGateway(entries, manifest.Pinned, options, manifest);
    }

    /// <summary>从工作区读取已写入的清单（.awadock/toolhub/manifest.json）构建网关；缺失或非法时仍可用内置能力搜索。</summary>
    public static ToolGateway FromWorkspace(string? workspace, ToolGatewayOptions? options = null, bool includeBuiltIns = true)
    {
        string path = string.Empty;
        try
        {
            if (!ToolHubApply.TryResolveOwnedFilePath(workspace, ToolHubApply.ManifestRelativePath, out string full, out string pathError))
            {
                var bad = new ToolGatewayManifest(false, string.Empty, string.Empty, "无法定位工作区工具清单：" + pathError, Array.Empty<string>(), Array.Empty<ToolEntry>());
                return new ToolGateway(BuildEntries(Array.Empty<ToolEntry>(), includeBuiltIns), Array.Empty<string>(), options, bad);
            }
            path = full;
            if (!File.Exists(full))
            {
                var missing = new ToolGatewayManifest(false, full, string.Empty,
                    "未找到工作区工具清单（" + ToolHubApply.ManifestRelativePath + "）：请先在 AwaDock「工具索引」面板写入工作区；当前仅可搜索内置能力",
                    Array.Empty<string>(), Array.Empty<ToolEntry>());
                return new ToolGateway(BuildEntries(Array.Empty<ToolEntry>(), includeBuiltIns), Array.Empty<string>(), options, missing);
            }
            var info = new FileInfo(full);
            if (info.Length > ToolHubApply.MaxManifestBytes)
            {
                var big = new ToolGatewayManifest(false, full, string.Empty,
                    "工作区工具清单超过 " + WorkspaceFiles.FormatSize(ToolHubApply.MaxManifestBytes) + " 上限，已忽略；请重新写入工作区",
                    Array.Empty<string>(), Array.Empty<ToolEntry>());
                return new ToolGateway(BuildEntries(Array.Empty<ToolEntry>(), includeBuiltIns), Array.Empty<string>(), options, big);
            }
            string text = File.ReadAllText(full, new UTF8Encoding(false));
            return FromManifestJson(text, options, includeBuiltIns, full);
        }
        catch (Exception ex)
        {
            var failed = new ToolGatewayManifest(false, path, string.Empty, "读取工作区工具清单失败：" + ex.Message, Array.Empty<string>(), Array.Empty<ToolEntry>());
            return new ToolGateway(BuildEntries(Array.Empty<ToolEntry>(), includeBuiltIns), Array.Empty<string>(), options, failed);
        }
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
    /// </summary>
    public string? HandleLine(string? line)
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
                if (root.ValueKind == JsonValueKind.Array) return HandleBatch(root);
                return HandleSingle(root);
            }
            catch (Exception ex)
            {
                return WriteError(null, -32603, "Internal error：" + ToolHub.SanitizeText(ex.Message, 160));
            }
        }
    }

    string? HandleBatch(JsonElement array)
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
            string? response = HandleSingle(item);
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

    string? HandleSingle(JsonElement root)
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

        if (method.StartsWith("notifications/", StringComparison.Ordinal)) return null;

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
                return HandleToolsCall(id, paramsEl);
            default:
                return hasId ? WriteError(id, -32601, "Method not found：未知方法 " + ToolHub.SanitizeText(method, 80)) : null;
        }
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
        sb.Append("本服务器是 AwaDock 本地工具网关，只暴露一个 ").Append(SearchToolName)
          .Append(" 元工具：调用 tools/call（name=").Append(SearchToolName)
          .Append("，arguments={query, kind?, limit?}）按关键字搜索工作区 Tool Hub 索引，按需加载命中的工具定义；query 为空时返回固定工具与索引前 N 个工具（默认 ")
          .Append(Options.DefaultLimit.ToString(CultureInfo.InvariantCulture))
          .Append(" 条，最多 ").Append(Options.MaxLimit.ToString(CultureInfo.InvariantCulture)).Append(" 条）。");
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
        return sb.ToString();
    }

    string BuildToolsListResponse(JsonElement? id)
    {
        return BuildResultResponse(id, w => WriteToolsListResult(w));
    }

    void WriteToolsListResult(Utf8JsonWriter w)
    {
        string specJson = ToolHub.BuildSearchToolSpecJson();
        w.WriteStartArray("tools");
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
        w.WriteEndArray();
    }

    // ---------------------------------------------------------------- tools/call

    string HandleToolsCall(JsonElement? id, JsonElement? paramsEl)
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
        if (!string.Equals(toolName, SearchToolName, StringComparison.Ordinal))
            return BuildToolErrorResult(id, "未知工具：" + ToolHub.SanitizeText(toolName, 80) + "。本网关仅提供 " + SearchToolName + " 元工具，请先调用 tools/list 查看。");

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

    /// <summary>面向用户的中文配置说明：先写清单，再把 mcp 片段合并进 opencode.json，然后重启 Agent 会话。</summary>
    public static string BuildGatewaySnippet(string? binaryPath, string? workspacePath)
    {
        var command = BuildGatewayCommand(binaryPath, workspacePath);
        var sb = new StringBuilder();
        sb.AppendLine("本地工具网关（MCP stdio）接入步骤：");
        sb.AppendLine("1. 先在 AwaDock「工具索引」面板点击「写入工作区」，生成 " + ToolHubApply.ManifestRelativePath + "。");
        sb.AppendLine("2. 把下面的配置合并进工作区 opencode.json（保留原有 $schema 与其他字段，可重复写入）：");
        sb.AppendLine(BuildOpenCodeMcpConfig(binaryPath, workspacePath));
        sb.AppendLine("3. 重启 Agent 会话后，Agent 只会看到一个 " + SearchToolName + " 元工具：它调用 tools/call 按关键字搜索工具索引，再按需加载命中的工具。");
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
