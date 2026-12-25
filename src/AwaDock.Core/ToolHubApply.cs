using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AwaDock.Core;

/// <summary>工具索引工作区接入状态。</summary>
public enum ToolHubApplyStatus
{
    NotApplied = 0,
    Applied = 1,
    Outdated = 2,
    Unsupported = 3,
    Error = 4,
}

/// <summary>计划写入 / 已写入的工作区接入文件（相对路径、内容、字节数、比较用哈希）。</summary>
public sealed record ToolHubPlannedFile(string RelativePath, string Content, long SizeBytes, string Hash);

/// <summary>一次工作区接入的计划：Ok 为 false 时 Error 为可直接展示的中文错误。</summary>
public sealed record ToolHubApplyPlan(bool Ok, string Error, IReadOnlyList<ToolHubPlannedFile> Files);

/// <summary>宿主扫描工作区后返回的单个接入文件状态。</summary>
public sealed record ToolHubAppliedFile(string RelativePath, bool Exists, long SizeBytes, string Hash);

/// <summary>宿主返回的工作区接入状态 / 操作结果；宿主不得向 UI 抛出裸异常。</summary>
public sealed record ToolHubApplyResult(
    bool Ok,
    ToolHubApplyStatus Status,
    string AppliedAt,
    IReadOnlyList<ToolHubAppliedFile> Files,
    string Error,
    string Message);

/// <summary>
/// 工具索引（Tool Hub）工作区接入的纯逻辑：生成写入工作区的完整 JSON 清单、
/// Agent 技能 SKILL.md 与 tool_search 定义，并负责内容校验、路径边界、哈希比较与所有权标记判断。
/// 不依赖 UI、进程或网络；NativeAOT / WASM 均可用。
/// </summary>
public static class ToolHubApply
{
    public const string ManifestRelativePath = ".awadock/toolhub/manifest.json";
    public const string SkillRelativePath = ".opencode/skills/awa-tool-search/SKILL.md";
    public const string SearchSpecRelativePath = ".awadock/toolhub/tool-search-spec.json";
    public const string SkillName = "awa-tool-search";
    public const string ManifestName = "awadock-tool-hub";
    public const string ManifestSchema = "awadock-toolhub";
    public const int ManifestVersion = 1;

    /// <summary>清单大小硬上限：256 KB。</summary>
    public const int MaxManifestBytes = 256 * 1024;
    /// <summary>技能文件的紧凑目标上限：16 KB（超出时优先裁剪固定工具列表）。</summary>
    public const int MaxSkillTargetBytes = 16 * 1024;
    /// <summary>技能文件大小硬上限：32 KB。</summary>
    public const int MaxSkillBytes = 32 * 1024;
    /// <summary>tool_search 定义大小上限：32 KB。</summary>
    public const int MaxSearchSpecBytes = 32 * 1024;
    /// <summary>技能中单个工具描述最多展示的字符数。</summary>
    public const int MaxSkillDescriptionChars = 240;

    public static readonly IReadOnlyList<string> OwnedPaths =
    [
        ManifestRelativePath,
        SkillRelativePath,
        SearchSpecRelativePath,
    ];

    public const string ManifestGuidance =
        "本工作区通过 AwaDock Tool Hub 按需加载工具：仅下方固定工具随清单直接提供；需要其他工具时调用 tool_search 搜索工具索引，只加载命中的工具。完整清单见 .awadock/toolhub/manifest.json，搜索技能见 .opencode/skills/awa-tool-search/SKILL.md。";

    public const string SearchGuidance =
        "按需发现：先读取 .awadock/toolhub/manifest.json 中的固定工具；需要未固定的 MCP、技能、插件或内置能力时调用 tool_search（参数 query、kind、limit），只加载命中的工具。";

    const string SkillFrontmatterDescription =
        "在当前工作区通过 AwaDock Tool Hub 按需发现并调用工具：先查看固定工具清单，再用 tool_search 搜索 MCP、技能、插件与内置能力，避免一次性加载全部工具。";

    // ---------------------------------------------------------------- builders

    /// <summary>工具索引状态的中文标签（界面与结果共用）。</summary>
    public static string StatusLabel(ToolHubApplyStatus status) => status switch
    {
        ToolHubApplyStatus.Applied => "已写入",
        ToolHubApplyStatus.Outdated => "需要更新",
        ToolHubApplyStatus.Unsupported => "不支持",
        ToolHubApplyStatus.Error => "错误",
        _ => "未写入",
    };

    static string NormalizeTimestamp(string? generatedAt)
    {
        string ts = ToolHub.SanitizeText(generatedAt, 64).Trim();
        return ts.Length > 0 ? ts : DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
    }

    static void CollectPinned(
        IReadOnlyList<ToolEntry>? entries,
        IReadOnlyList<string>? pinned,
        int maxPins,
        out List<string> pins,
        out List<ToolEntry> found,
        out List<string> stale)
    {
        pins = new List<string>(ToolHub.NormalizePinned(pinned, maxPins));
        found = new List<ToolEntry>();
        stale = new List<string>();
        var byId = new Dictionary<string, ToolEntry>(StringComparer.Ordinal);
        if (entries is not null)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (e is null || string.IsNullOrEmpty(e.Id)) continue;
                if (!byId.ContainsKey(e.Id)) byId[e.Id] = e;
            }
        }
        for (int i = 0; i < pins.Count; i++)
        {
            if (byId.TryGetValue(pins[i], out var e)) found.Add(e);
            else stale.Add(pins[i]);
        }
    }

    static string EscapeInline(string? text)
    {
        string s = ToolHub.SanitizeText(text, 400);
        return s.Replace("`", "'").Replace("|", "/");
    }

    static string CompactJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions
            {
                Indented = false,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }))
            {
                doc.RootElement.WriteTo(writer);
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }
        catch
        {
            return json;
        }
    }

    static bool WithinManifestBudget(string json, ToolHubBudget budget) =>
        json.Length <= budget.MaxManifestChars &&
        Encoding.UTF8.GetByteCount(json) <= MaxManifestBytes;

    /// <summary>
    /// 生成写入工作区的完整 JSON 清单：包含版本、生成时间、预算、固定工具、tool_search 定义与搜索指引；
    /// 始终是合法 JSON，超预算时按顺序移除末尾固定工具并计入 omittedByBudget，硬上限 256 KB。
    /// </summary>
    public static string BuildWorkspaceManifestJson(
        IReadOnlyList<ToolEntry>? entries,
        IReadOnlyList<string>? pinned,
        ToolHubBudget? budget = null,
        string? generatedAt = null)
    {
        var b = (budget ?? new ToolHubBudget()).Normalize();
        string ts = NormalizeTimestamp(generatedAt);
        int total = entries?.Count ?? 0;
        CollectPinned(entries, pinned, b.MaxActiveTools, out var pins, out var found, out var stale);
        string specCompact = CompactJson(ToolHub.BuildSearchToolSpecJson(b));

        int include = found.Count;
        int omitted = 0;
        string json = string.Empty;
        while (true)
        {
            string probe = WriteWorkspaceManifestCore(found, include, omitted, stale, pins, total, b, ts, specCompact, 0);
            int estimated = ToolHub.EstimateTokensFromChars(probe.Length);
            json = WriteWorkspaceManifestCore(found, include, omitted, stale, pins, total, b, ts, specCompact, estimated);
            if (WithinManifestBudget(json, b) || include == 0) break;
            include--;
            omitted++;
        }
        if (!WithinManifestBudget(json, b))
            json = BuildCompactFallbackManifest(omitted, pins.Count, total, b, ts);
        return json;
    }

    static string WriteWorkspaceManifestCore(
        List<ToolEntry> found,
        int include,
        int omitted,
        List<string> stale,
        List<string> pins,
        int total,
        ToolHubBudget b,
        string ts,
        string specCompact,
        int estimatedTokens)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", ManifestVersion);
            writer.WriteString("schema", ManifestSchema);
            writer.WriteString("name", ManifestName);
            writer.WriteString("generatedAt", ts);
            writer.WriteString("guidance", ManifestGuidance);
            writer.WriteString("manifestPath", ManifestRelativePath);
            writer.WriteString("skillPath", SkillRelativePath);
            writer.WriteString("searchTool", ToolHub.SearchToolName);
            writer.WriteStartObject("budget");
            writer.WriteNumber("maxActiveTools", b.MaxActiveTools);
            writer.WriteNumber("maxManifestChars", b.MaxManifestChars);
            writer.WriteNumber("maxDescriptionChars", b.MaxDescriptionChars);
            writer.WriteNumber("activeTools", Math.Min(Math.Max(0, include), found.Count));
            writer.WriteNumber("totalIndexed", total);
            writer.WriteNumber("omittedByBudget", Math.Max(0, omitted));
            writer.WriteNumber("estimatedTokens", Math.Max(0, estimatedTokens));
            writer.WriteEndObject();
            writer.WriteStartArray("pinned");
            for (int i = 0; i < pins.Count; i++) writer.WriteStringValue(pins[i]);
            writer.WriteEndArray();
            writer.WriteStartArray("tools");
            int count = Math.Min(Math.Min(Math.Max(0, include), found.Count), found.Count);
            for (int i = 0; i < count; i++)
            {
                var e = found[i];
                writer.WriteStartObject();
                writer.WriteString("id", e.Id);
                writer.WriteString("kind", ToolHub.KindKey(e.Kind));
                writer.WriteString("kindLabel", ToolHub.KindLabel(e.Kind));
                writer.WriteString("name", ToolHub.SanitizeText(e.Name, ToolHub.MaxNameChars));
                writer.WriteString("title", ToolHub.SanitizeText(e.Title, ToolHub.MaxNameChars));
                writer.WriteString("source", ToolHub.SanitizeText(e.Source, ToolHub.MaxSourceChars));
                writer.WriteString("description", ToolHub.SanitizeText(e.Description, b.MaxDescriptionChars));
                writer.WriteStartArray("tags");
                if (e.Tags is not null)
                {
                    for (int t = 0; t < e.Tags.Count && t < ToolHub.MaxTags; t++)
                    {
                        string tag = ToolHub.SanitizeText(e.Tags[t], ToolHub.MaxTagChars);
                        if (tag.Length > 0) writer.WriteStringValue(tag);
                    }
                }
                writer.WriteEndArray();
                string schema = ToolHub.SanitizeText(e.SchemaPreview, ToolHub.ManifestSchemaChars);
                if (schema.Length > 0) writer.WriteString("schemaPreview", schema);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            if (stale.Count > 0)
            {
                writer.WriteStartArray("stalePins");
                for (int i = 0; i < stale.Count; i++) writer.WriteStringValue(stale[i]);
                writer.WriteEndArray();
            }
            writer.WriteString("searchGuidance", SearchGuidance);
            writer.WritePropertyName("searchToolSpec");
            writer.WriteRawValue(specCompact, skipInputValidation: true);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    static string BuildCompactFallbackManifest(int omitted, int pinCount, int total, ToolHubBudget b, string ts)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = false,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", ManifestVersion);
            writer.WriteString("schema", ManifestSchema);
            writer.WriteString("name", ManifestName);
            writer.WriteString("generatedAt", ts);
            writer.WriteString("guidance", "调用 tool_search 搜索工具索引并按需加载。");
            writer.WriteString("manifestPath", ManifestRelativePath);
            writer.WriteString("skillPath", SkillRelativePath);
            writer.WriteStartObject("budget");
            writer.WriteNumber("maxActiveTools", b.MaxActiveTools);
            writer.WriteNumber("maxManifestChars", b.MaxManifestChars);
            writer.WriteNumber("maxDescriptionChars", b.MaxDescriptionChars);
            writer.WriteNumber("activeTools", 0);
            writer.WriteNumber("totalIndexed", total);
            writer.WriteNumber("omittedByBudget", Math.Max(0, omitted) + Math.Max(0, pinCount));
            writer.WriteNumber("estimatedTokens", 0);
            writer.WriteEndObject();
            writer.WriteStartArray("pinned");
            writer.WriteEndArray();
            writer.WriteStartArray("tools");
            writer.WriteEndArray();
            writer.WriteString("searchGuidance", "需要其他工具时调用 tool_search。");
            writer.WriteStartObject("searchToolSpec");
            writer.WriteString("type", "function");
            writer.WriteStartObject("function");
            writer.WriteString("name", ToolHub.SearchToolName);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// 生成 Agent 技能文件 `.opencode/skills/awa-tool-search/SKILL.md`：
    /// 包含 YAML frontmatter（name: awa-tool-search）、延迟加载说明、工具搜索指引与固定工具列表。
    /// 描述裁剪到 240 字符，固定工具列表受预算约束，最终 UTF-8 字节数不超过 16 KB（硬上限 32 KB）。
    /// 相同输入除生成时间外确定一致。
    /// </summary>
    public static string BuildToolSearchSkillMarkdown(
        IReadOnlyList<ToolEntry>? entries,
        IReadOnlyList<string>? pinned,
        ToolHubBudget? budget = null,
        string? generatedAt = null)
    {
        var b = (budget ?? new ToolHubBudget()).Normalize();
        string ts = NormalizeTimestamp(generatedAt);
        int total = entries?.Count ?? 0;
        CollectPinned(entries, pinned, b.MaxActiveTools, out var pins, out var found, out var stale);

        int include = found.Count;
        int omittedBySize = 0;
        string markdown = string.Empty;
        while (true)
        {
            markdown = WriteSkillCore(found, include, omittedBySize, stale, total, b, ts);
            if (Encoding.UTF8.GetByteCount(markdown) <= MaxSkillTargetBytes || include == 0) break;
            include--;
            omittedBySize++;
        }
        if (Encoding.UTF8.GetByteCount(markdown) > MaxSkillTargetBytes)
            markdown = ClipUtf8Bytes(markdown, MaxSkillTargetBytes);
        return markdown;
    }

    static string WriteSkillCore(
        List<ToolEntry> found,
        int include,
        int omittedBySize,
        List<string> stale,
        int total,
        ToolHubBudget b,
        string ts)
    {
        int count = Math.Min(Math.Max(0, include), found.Count);
        int descLimit = Math.Min(b.MaxDescriptionChars, MaxSkillDescriptionChars);
        var sb = new StringBuilder(2048);
        sb.Append("---\n");
        sb.Append("name: ").Append(SkillName).Append('\n');
        sb.Append("description: ").Append(SkillFrontmatterDescription).Append('\n');
        sb.Append("---\n");
        sb.Append("<!-- generatedAt: ").Append(ts).Append(" -->\n");
        sb.Append("# AwaDock 工具搜索（Tool Hub）\n\n");
        sb.Append("本工作区使用 **AwaDock Tool Hub** 的延迟加载（lazy tool loading）机制：");
        sb.Append("只有已固定的工具会随能力清单直接提供，其余工具保留在工具索引中，需要时通过 `tool_search` 按关键词搜索后再加载使用。\n\n");
        sb.Append("## 工作区接入文件\n\n");
        sb.Append("- 工具索引清单（JSON）：`").Append(ManifestRelativePath).Append("`\n");
        sb.Append("- tool_search 定义（JSON）：`").Append(SearchSpecRelativePath).Append("`\n");
        sb.Append("- 固定工具：").Append(count).Append('/').Append(b.MaxActiveTools.ToString(CultureInfo.InvariantCulture))
            .Append(" · 索引总量：").Append(total.ToString(CultureInfo.InvariantCulture))
            .Append(" · 技能目标上限：").Append(MaxSkillTargetBytes.ToString(CultureInfo.InvariantCulture)).Append(" 字节\n\n");

        sb.Append("## 如何搜索与请求更多工具\n\n");
        sb.Append("1. 先读取 `").Append(ManifestRelativePath).Append("`：按 `id`、`name`、`title`、`source`、`tags`、`description` 查找固定工具；固定工具已随清单直接可用。\n");
        sb.Append("2. 需要未固定的 MCP 工具、技能、插件或内置能力时，调用 `tool_search`：`query`（必填，空格分隔多个关键词，支持 snake_case / kebab-case / camelCase 互通与中文子串匹配）、`kind`（可选：all、mcp、skill、plugin、local）、`limit`（可选：默认 ").Append(ToolHub.DefaultSearchLimit.ToString(CultureInfo.InvariantCulture)).Append("，最大 ").Append(ToolHub.SearchLimitMax.ToString(CultureInfo.InvariantCulture)).Append("）。\n");
        sb.Append("3. 搜索示例：`tool_search({\"query\": \"git diff\", \"kind\": \"all\", \"limit\": 20})`；只加载命中的工具，不要批量枚举或加载全部工具索引。\n");
        sb.Append("4. 若搜索不到所需工具，请告知用户在 AwaDock 「工具索引」面板搜索并固定该工具，再点击「更新清单」重新写入工作区接入。\n");
        sb.Append("5. 固定工具、预算或索引变化后，工作区接入文件需要重新写入；不要手工修改生成的清单，以免状态变为「需要更新」。\n\n");

        sb.Append("## 固定工具（可直接使用）\n\n");
        if (count == 0)
        {
            sb.Append("（当前没有固定工具；请使用 `tool_search` 搜索，或在 AwaDock 中固定工具后重新写入工作区接入。）\n\n");
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                var e = found[i];
                string title = EscapeInline(e.Title.Length > 0 ? e.Title : e.Name);
                string name = EscapeInline(e.Name);
                string id = EscapeInline(e.Id);
                string desc = ToolHub.SanitizeText(e.Description, descLimit);
                string source = EscapeInline(e.Source.Length > 0 ? e.Source : "未知");
                sb.Append("### ").Append((i + 1).ToString(CultureInfo.InvariantCulture)).Append(". ").Append(title)
                    .Append("（`").Append(name).Append("`）\n");
                sb.Append("- ID：`").Append(id).Append("`\n");
                sb.Append("- 类型：").Append(ToolHub.KindLabel(e.Kind)).Append("（`").Append(ToolHub.KindKey(e.Kind)).Append("`） · 来源：`").Append(source).Append("`\n");
                sb.Append("- 描述：").Append(desc.Length > 0 ? desc : "（无描述）").Append('\n');
                sb.Append("- 用法：固定工具已随本技能直接可用；按名称 `").Append(name).Append("` 或 ID `").Append(id)
                    .Append("` 调用，需要详细参数时用 `tool_search` 查询 `").Append(name).Append("`。\n\n");
            }
        }
        if (omittedBySize > 0)
        {
            sb.Append("> 受技能文件大小上限约束，另有 ").Append(omittedBySize.ToString(CultureInfo.InvariantCulture))
                .Append(" 个固定工具未列出；完整列表见 `").Append(ManifestRelativePath).Append("`。\n\n");
        }
        if (stale.Count > 0)
        {
            sb.Append("## 未在索引中的固定项（已忽略）\n\n");
            for (int i = 0; i < stale.Count; i++)
                sb.Append("- `").Append(EscapeInline(stale[i])).Append("`（可能来自已移除的 MCP 服务器、技能或插件）\n");
            sb.Append('\n');
        }
        sb.Append("---\n");
        sb.Append("由 AwaDock Tool Hub 生成 · 使用 `tool_search` 按需发现更多工具。\n");
        return sb.ToString();
    }

    static string ClipUtf8Bytes(string text, int maxBytes)
    {
        if (string.IsNullOrEmpty(text) || maxBytes <= 0) return string.Empty;
        if (Encoding.UTF8.GetByteCount(text) <= maxBytes) return text;
        int bytes = 0;
        int i = 0;
        while (i < text.Length)
        {
            int len = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? 2 : 1;
            int charBytes = Encoding.UTF8.GetByteCount(text.AsSpan(i, len));
            if (bytes + charBytes > maxBytes) break;
            bytes += charBytes;
            i += len;
        }
        return text[..i];
    }

    /// <summary>生成机器可读的 tool_search 定义（OpenAI function tool JSON），与 ToolHub 主逻辑保持一致。</summary>
    public static string BuildToolSearchSpecJson(ToolHubBudget? budget = null) => ToolHub.BuildSearchToolSpecJson(budget);

    // ---------------------------------------------------------------- content validation / comparison

    /// <summary>读取文件类型的大小硬上限；非受管路径返回 0。</summary>
    public static int GetFileLimit(string? relativePath)
    {
        if (string.Equals(relativePath, ManifestRelativePath, StringComparison.OrdinalIgnoreCase)) return MaxManifestBytes;
        if (string.Equals(relativePath, SkillRelativePath, StringComparison.OrdinalIgnoreCase)) return MaxSkillBytes;
        if (string.Equals(relativePath, SearchSpecRelativePath, StringComparison.OrdinalIgnoreCase)) return MaxSearchSpecBytes;
        return 0;
    }

    /// <summary>校验路径是否为本功能拥有并允许写入 / 删除的固定相对路径；返回空字符串表示通过。</summary>
    public static string ValidateOwnedRelativePath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return "文件路径不能为空";
        string rel = relativePath.Trim();
        if (rel.IndexOf('\0') >= 0) return "无效的文件路径";
        if (!string.Equals(rel, relativePath, StringComparison.Ordinal)) return "路径不能包含首尾空白";
        for (int i = 0; i < OwnedPaths.Count; i++)
        {
            if (string.Equals(rel, OwnedPaths[i], StringComparison.OrdinalIgnoreCase)) return string.Empty;
        }
        return "路径不属于工具索引工作区接入范围：" + rel;
    }

    static string ValidateFileContent(string relativePath, string? content)
    {
        if (content is null) return "接入文件内容无效：" + relativePath;
        if (content.IndexOf('\0') >= 0) return "接入文件内容不能包含空字符：" + relativePath;
        if (content.Length == 0) return "接入文件内容为空：" + relativePath;
        int limit = GetFileLimit(relativePath);
        long bytes = Encoding.UTF8.GetByteCount(content);
        if (limit <= 0) return "路径不属于工具索引工作区接入范围：" + relativePath;
        string displayLimit = WorkspaceFiles.FormatSize(limit);
        if (string.Equals(relativePath, ManifestRelativePath, StringComparison.OrdinalIgnoreCase))
        {
            if (bytes > limit) return "工具索引清单超过 " + displayLimit + " 大小上限";
            if (!IsJsonObject(content)) return "工具索引清单不是合法的 JSON 对象";
        }
        else if (string.Equals(relativePath, SkillRelativePath, StringComparison.OrdinalIgnoreCase))
        {
            if (bytes > limit) return "工具搜索技能文件超过 " + displayLimit + " 大小上限";
            if (!HasSkillFrontmatter(content)) return "工具搜索技能文件缺少 " + SkillName + " frontmatter";
        }
        else if (string.Equals(relativePath, SearchSpecRelativePath, StringComparison.OrdinalIgnoreCase))
        {
            if (bytes > limit) return "tool_search 定义超过 " + displayLimit + " 大小上限";
            if (!IsJsonObject(content)) return "tool_search 定义不是合法的 JSON 对象";
        }
        return string.Empty;
    }

    static bool IsJsonObject(string content)
    {
        try
        {
            using var doc = JsonDocument.Parse(content);
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch
        {
            return false;
        }
    }

    static bool HasSkillFrontmatter(string content)
    {
        string normalized = content.Replace("\r\n", "\n").Replace('\r', '\n');
        if (!normalized.StartsWith("---\n", StringComparison.Ordinal)) return false;
        int end = normalized.IndexOf("\n---", 3, StringComparison.Ordinal);
        if (end < 0 || end > 1200) return false;
        string front = normalized[..end];
        string[] lines = front.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (string.Equals(lines[i].Trim(), "name: " + SkillName, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    /// <summary>
    /// 生成工作区接入计划：校验三类内容（非空、无 NUL、合法 JSON / frontmatter、大小上限）并计算字节数与比较哈希。
    /// </summary>
    public static ToolHubApplyPlan BuildApplyPlan(string? manifestJson, string? skillMarkdown, string? searchSpecJson)
    {
        var inputs = new (string Path, string? Content)[]
        {
            (ManifestRelativePath, manifestJson),
            (SkillRelativePath, skillMarkdown),
            (SearchSpecRelativePath, searchSpecJson),
        };
        var files = new List<ToolHubPlannedFile>(inputs.Length);
        for (int i = 0; i < inputs.Length; i++)
        {
            string rel = inputs[i].Path;
            string content = inputs[i].Content ?? string.Empty;
            string error = ValidateFileContent(rel, inputs[i].Content);
            if (error.Length > 0) return new ToolHubApplyPlan(false, error, Array.Empty<ToolHubPlannedFile>());
            long bytes = Encoding.UTF8.GetByteCount(content);
            files.Add(new ToolHubPlannedFile(rel, content, bytes, HashContent(rel, content)));
        }
        return new ToolHubApplyPlan(true, string.Empty, files);
    }

    /// <summary>校验计划本身（路径受管、无重复、内容合法且不超大小上限）；返回空字符串表示通过。</summary>
    public static string ValidatePlan(ToolHubApplyPlan? plan)
    {
        if (plan is null) return "工作区接入计划为空";
        if (!plan.Ok) return string.IsNullOrWhiteSpace(plan.Error) ? "工作区接入计划无效" : plan.Error;
        if (plan.Files is null || plan.Files.Count != OwnedPaths.Count) return "工作区接入文件列表不完整";
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < plan.Files.Count; i++)
        {
            var file = plan.Files[i];
            if (file is null) return "工作区接入文件无效";
            string pathError = ValidateOwnedRelativePath(file.RelativePath);
            if (pathError.Length > 0) return pathError;
            if (!seen.Add(file.RelativePath)) return "工作区接入文件重复：" + file.RelativePath;
            string contentError = ValidateFileContent(file.RelativePath, file.Content);
            if (contentError.Length > 0) return contentError;
        }
        for (int i = 0; i < OwnedPaths.Count; i++)
        {
            if (!seen.Contains(OwnedPaths[i])) return "工作区接入计划缺少文件：" + OwnedPaths[i];
        }
        return string.Empty;
    }

    /// <summary>受管路径的严格工作区解析：路径必须在受管清单内，且通过工作区路径 / 保留名 / 重解析点校验。</summary>
    public static bool TryResolveOwnedFilePath(string? workspace, string? relativePath, out string fullPath, out string error)
    {
        fullPath = string.Empty;
        error = ValidateOwnedRelativePath(relativePath);
        if (error.Length > 0) return false;
        if (string.IsNullOrWhiteSpace(workspace))
        {
            error = "工作区路径不能为空";
            return false;
        }
        string root;
        try
        {
            root = Path.GetFullPath(workspace);
        }
        catch
        {
            error = "无效的工作区路径";
            return false;
        }
        string pathError = WorkspaceOperations.ValidateNewFilePath(root, relativePath, out _, out string full);
        if (pathError.Length > 0)
        {
            error = pathError;
            return false;
        }
        string reparseError = WorkspaceOperations.ValidateNoReparsePoints(root, full);
        if (reparseError.Length > 0)
        {
            error = reparseError;
            return false;
        }
        fullPath = full;
        return true;
    }

    // ---------------------------------------------------------------- hashing / comparison

    /// <summary>
    /// 比较用规范化：统一换行；清单忽略顶层 generatedAt 并重写为紧凑 JSON；技能忽略生成的 generatedAt 注释行。
    /// </summary>
    public static string NormalizeForComparison(string? relativePath, string? content)
    {
        string text = (content ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
        if (string.Equals(relativePath, ManifestRelativePath, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    using var ms = new MemoryStream();
                    using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions
                    {
                        Indented = false,
                        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                    }))
                    {
                        writer.WriteStartObject();
                        foreach (var prop in doc.RootElement.EnumerateObject())
                        {
                            if (prop.NameEquals("generatedAt")) continue;
                            prop.WriteTo(writer);
                        }
                        writer.WriteEndObject();
                    }
                    return Encoding.UTF8.GetString(ms.ToArray());
                }
            }
            catch
            {
                // 非法 JSON 时退回原始文本比较
            }
            return text;
        }
        if (string.Equals(relativePath, SkillRelativePath, StringComparison.OrdinalIgnoreCase))
        {
            var sb = new StringBuilder(text.Length);
            int start = 0;
            while (start <= text.Length)
            {
                int nl = text.IndexOf('\n', start);
                string line = nl >= 0 ? text[start..nl] : text[start..];
                string trimmed = line.Trim();
                if (!(trimmed.StartsWith("<!-- generatedAt:", StringComparison.Ordinal) && trimmed.EndsWith("-->", StringComparison.Ordinal)))
                    sb.Append(line);
                if (nl < 0) break;
                if (!(trimmed.StartsWith("<!-- generatedAt:", StringComparison.Ordinal) && trimmed.EndsWith("-->", StringComparison.Ordinal)))
                    sb.Append('\n');
                start = nl + 1;
            }
            return sb.ToString().TrimEnd('\n');
        }
        return text.TrimEnd('\n');
    }

    /// <summary>计算内容的比较用稳定哈希（FNV-1a 64 位，忽略生成时间差异）。</summary>
    public static string HashContent(string relativePath, string? content) =>
        WorkspaceFiles.ComputeContentVersion(NormalizeForComparison(relativePath, content));

    /// <summary>把计划哈希串成签名，供界面在固定项 / 预算变化时判断是否需要更新。</summary>
    public static string ComputePlanSignature(ToolHubApplyPlan? plan)
    {
        if (plan is null || !plan.Ok || plan.Files is null || plan.Files.Count == 0) return string.Empty;
        var sb = new StringBuilder();
        for (int i = 0; i < plan.Files.Count; i++)
        {
            if (i > 0) sb.Append('|');
            sb.Append(plan.Files[i].RelativePath).Append(':').Append(plan.Files[i].Hash);
        }
        return sb.ToString();
    }

    /// <summary>
    /// 比较现有文件状态与期望计划：全部匹配 → Applied；无受管文件存在 → NotApplied；其余 → Outdated。
    /// expected 为空时按「全部受管文件存在且可读」近似判断。
    /// </summary>
    public static ToolHubApplyStatus CompareStatus(IReadOnlyList<ToolHubAppliedFile>? existing, ToolHubApplyPlan? expected)
    {
        var map = new Dictionary<string, ToolHubAppliedFile>(StringComparer.OrdinalIgnoreCase);
        if (existing is not null)
        {
            for (int i = 0; i < existing.Count; i++)
            {
                var f = existing[i];
                if (f is null || string.IsNullOrWhiteSpace(f.RelativePath)) continue;
                map[f.RelativePath] = f;
            }
        }

        if (expected is null || !expected.Ok || expected.Files is null || expected.Files.Count == 0)
        {
            int present = 0;
            bool allReadable = true;
            for (int i = 0; i < OwnedPaths.Count; i++)
            {
                if (!map.TryGetValue(OwnedPaths[i], out var f) || !f.Exists) continue;
                present++;
                if (string.IsNullOrEmpty(f.Hash)) allReadable = false;
            }
            if (present == 0) return ToolHubApplyStatus.NotApplied;
            return present == OwnedPaths.Count && allReadable ? ToolHubApplyStatus.Applied : ToolHubApplyStatus.Outdated;
        }

        int existingCount = 0;
        int matched = 0;
        for (int i = 0; i < expected.Files.Count; i++)
        {
            var exp = expected.Files[i];
            if (exp is null) continue;
            if (!map.TryGetValue(exp.RelativePath, out var ex) || !ex.Exists) continue;
            existingCount++;
            if (!string.IsNullOrEmpty(ex.Hash) && string.Equals(ex.Hash, exp.Hash, StringComparison.Ordinal))
                matched++;
        }
        if (existingCount == 0) return ToolHubApplyStatus.NotApplied;
        return matched == expected.Files.Count ? ToolHubApplyStatus.Applied : ToolHubApplyStatus.Outdated;
    }

    // ---------------------------------------------------------------- ownership / manifest timestamp

    /// <summary>从清单 JSON 中读取 generatedAt（作为写入时间展示）；无法读取返回空字符串。</summary>
    public static string ExtractManifestGeneratedAt(string? manifestJson)
    {
        if (string.IsNullOrWhiteSpace(manifestJson)) return string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(manifestJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return string.Empty;
            if (doc.RootElement.TryGetProperty("generatedAt", out var el) && el.ValueKind == JsonValueKind.String)
                return el.GetString() ?? string.Empty;
        }
        catch
        {
        }
        return string.Empty;
    }

    /// <summary>
    /// 判断受管路径上的现有内容是否由本功能写入（用于安全移除，避免删除无关文件）：
    /// 清单要求 name=awadock-tool-hub；技能要求 frontmatter name: awa-tool-search；定义要求 function.name=tool_search。
    /// </summary>
    public static bool IsOwnedFileContent(string? relativePath, string? content)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || string.IsNullOrEmpty(content)) return false;
        if (string.Equals(relativePath, ManifestRelativePath, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var doc = JsonDocument.Parse(content);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
                return doc.RootElement.TryGetProperty("name", out var name) &&
                       name.ValueKind == JsonValueKind.String &&
                       string.Equals(name.GetString(), ManifestName, StringComparison.Ordinal);
            }
            catch
            {
                return false;
            }
        }
        if (string.Equals(relativePath, SkillRelativePath, StringComparison.OrdinalIgnoreCase))
        {
            return HasSkillFrontmatter(content);
        }
        if (string.Equals(relativePath, SearchSpecRelativePath, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var doc = JsonDocument.Parse(content);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
                if (!doc.RootElement.TryGetProperty("function", out var fn) || fn.ValueKind != JsonValueKind.Object) return false;
                return fn.TryGetProperty("name", out var name) &&
                       name.ValueKind == JsonValueKind.String &&
                       string.Equals(name.GetString(), ToolHub.SearchToolName, StringComparison.Ordinal);
            }
            catch
            {
                return false;
            }
        }
        return false;
    }
}
