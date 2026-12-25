using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AwaDock.Core;

/// <summary>工具索引中的工具类别。</summary>
public enum ToolKind
{
    Mcp = 0,
    Skill = 1,
    Plugin = 2,
    Local = 3,
}

/// <summary>工具索引条目（纯数据，已清洗并裁剪）。</summary>
public sealed record ToolEntry(
    string Id,
    ToolKind Kind,
    string Name,
    string Title,
    string Source,
    string Description,
    IReadOnlyList<string> Tags,
    string SchemaPreview = "",
    bool Enabled = true)
{
    public string KindKey => ToolHub.KindKey(Kind);
    public string KindLabel => ToolHub.KindLabel(Kind);
}

/// <summary>一次工具搜索结果：得分、命中的查询词与命中字段（name / title / id / source / tag / description / schema）。</summary>
public sealed record ToolSearchResult(
    ToolEntry Entry,
    int Score,
    IReadOnlyList<string> MatchedTerms,
    IReadOnlyList<string> MatchedFields);

/// <summary>工具索引预算：固定工具上限、清单字符上限、描述裁剪长度。</summary>
public sealed record ToolHubBudget(
    int MaxActiveTools = ToolHub.DefaultMaxActive,
    int MaxManifestChars = ToolHub.DefaultMaxManifestChars,
    int MaxDescriptionChars = ToolHub.DefaultMaxDescriptionChars)
{
    public ToolHubBudget Normalize() => new(
        ToolHub.NormalizeBudget(MaxActiveTools),
        ToolHub.NormalizeManifestChars(MaxManifestChars),
        ToolHub.NormalizeDescriptionChars(MaxDescriptionChars));
}

/// <summary>固定工具（pin）切换结果。</summary>
public sealed record PinToggleResult(
    bool Ok,
    bool IsPinned,
    IReadOnlyList<string> Pinned,
    string Message);

/// <summary>预算调整请求结果。</summary>
public sealed record ToolBudgetChangeResult(bool Ok, int MaxActive, string Message);

/// <summary>工具索引偏好的持久化 DTO（版本化；未知版本尽量容错读取）。</summary>
public sealed class ToolHubPreferences
{
    public int Version { get; set; } = ToolHubPreferencesCodec.CurrentVersion;
    public List<string> Pinned { get; set; } = new();
    public int MaxActiveTools { get; set; } = ToolHub.DefaultMaxActive;

    public ToolHubPreferences Normalize()
    {
        int max = ToolHub.NormalizeBudget(MaxActiveTools);
        var pins = ToolHub.NormalizePinned(Pinned, max);
        return new ToolHubPreferences
        {
            Version = ToolHubPreferencesCodec.CurrentVersion,
            Pinned = new List<string>(pins),
            MaxActiveTools = max,
        };
    }
}

/// <summary>
/// 工具索引偏好编解码：不使用反射，Utf8JsonWriter / JsonDocument 手工读写，NativeAOT 安全。
/// </summary>
public static class ToolHubPreferencesCodec
{
    public const int CurrentVersion = 1;

    public static string Serialize(ToolHubPreferences? prefs)
    {
        var normalized = (prefs ?? new ToolHubPreferences()).Normalize();
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = false,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", normalized.Version);
            writer.WriteNumber("maxActiveTools", normalized.MaxActiveTools);
            writer.WriteStartArray("pinned");
            foreach (string id in normalized.Pinned) writer.WriteStringValue(id);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static ToolHubPreferences Parse(string? json)
    {
        var fallback = new ToolHubPreferences();
        if (string.IsNullOrWhiteSpace(json)) return fallback;
        try
        {
            using var doc = JsonDocument.Parse(json!);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return fallback;
            int max = ToolHub.DefaultMaxActive;
            if (root.TryGetProperty("maxActiveTools", out var maxEl) && maxEl.ValueKind == JsonValueKind.Number && maxEl.TryGetInt32(out int parsedMax))
                max = ToolHub.NormalizeBudget(parsedMax);
            var pins = new List<string>();
            if (root.TryGetProperty("pinned", out var pinsEl) && pinsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in pinsEl.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        string? id = item.GetString();
                        if (!string.IsNullOrWhiteSpace(id)) pins.Add(id!);
                    }
                }
            }
            int version = CurrentVersion;
            if (root.TryGetProperty("version", out var verEl) && verEl.ValueKind == JsonValueKind.Number && verEl.TryGetInt32(out int parsedVersion))
                version = parsedVersion;
            // 当前只有 v1；未知版本仍按已知字段容错读取，下次写入时归一回当前版本。
            _ = version;
            return new ToolHubPreferences
            {
                Version = CurrentVersion,
                Pinned = new List<string>(ToolHub.NormalizePinned(pins, max)),
                MaxActiveTools = max,
            };
        }
        catch
        {
            return fallback;
        }
    }
}

/// <summary>
/// 工具索引（Tool Hub）纯逻辑：从 MCP 探测结果、扩展快照（技能 / 插件 / MCP）与内置能力构建有上限的索引，
/// 做确定性分级搜索，按预算固定工具，并导出 Markdown / JSON 能力清单与 tool_search 工具定义。
/// 不依赖 UI、进程或网络；NativeAOT / WASM 均可用。
/// </summary>
public static class ToolHub
{
    // ---------------------------------------------------------------- limits & defaults

    public const int DefaultMaxActive = 12;
    public const int MinActiveTools = 1;
    public const int MaxActiveToolsLimit = 50;
    public const int DefaultMaxManifestChars = 24_000;
    public const int MinManifestChars = 512;
    public const int MaxManifestCharsLimit = 200_000;
    public const int DefaultMaxDescriptionChars = 240;
    public const int MinDescriptionChars = 40;
    public const int MaxDescriptionCharsLimit = 1000;
    public const int MaxIndexEntries = 500;
    public const int MaxNameChars = 80;
    public const int MaxIdChars = 180;
    public const int MaxSourceChars = 160;
    public const int MaxSchemaChars = 200;
    public const int ManifestSchemaChars = 160;
    public const int MaxTags = 8;
    public const int MaxTagChars = 40;
    public const int MaxQueryChars = 200;
    public const int MaxQueryTerms = 8;
    public const int DefaultSearchLimit = 20;
    public const int SearchLimitMax = 100;
    public const string SearchToolName = "tool_search";

    public static readonly IReadOnlyList<ToolEntry> BuiltInTools = CreateBuiltIns();

    static IReadOnlyList<ToolEntry> CreateBuiltIns()
    {
        ToolEntry Make(string id, string name, string title, string description, string[] tags) =>
            new(id, ToolKind.Local, name, title, "AwaDock 内置", description, tags, string.Empty, true);
        return
        [
            Make("local:files.read", "read_file", "读取工作区文件",
                "读取工作区中的文本文件内容，支持按行查看、编码识别与超大文件截断提示。",
                ["local", "内置", "文件", "files", "read", "workspace"]),
            Make("local:files.write", "write_file", "写入工作区文件",
                "创建或覆盖工作区文件，并在写入前校验路径边界与过期写入冲突。",
                ["local", "内置", "文件", "files", "write", "edit", "workspace"]),
            Make("local:files.search", "search_files", "搜索工作区文件",
                "按文件名或内容搜索工作区文件，快速定位代码、配置与文档。",
                ["local", "内置", "文件", "files", "search", "find", "workspace"]),
            Make("local:git.status", "git_status", "查看 Git 改动",
                "查看当前分支、工作区文件改动与差异统计。",
                ["local", "内置", "git", "diff", "status", "changes"]),
            Make("local:git.stage", "stage_partial_hunk", "Git 部分暂存",
                "按 hunk 或行范围暂存部分改动，保留未选中的其他修改。",
                ["local", "内置", "git", "stage", "hunk", "partial"]),
            Make("local:terminal.run", "run_terminal", "运行终端命令",
                "在工作区目录执行命令，并把标准输出与错误流式返回到终端面板。",
                ["local", "内置", "终端", "terminal", "shell", "command", "run"]),
            Make("local:time-travel", "time_travel", "时间旅行快照",
                "查看文件历史快照并回滚到指定版本，回滚前自动备份当前内容。",
                ["local", "内置", "历史", "snapshot", "rollback", "history", "time-travel"]),
            Make("local:sessions.search", "search_sessions", "搜索会话",
                "在本地会话标题、内容与文件改动中搜索历史记录。",
                ["local", "内置", "会话", "session", "search", "history"]),
            Make("local:agents.delegate", "delegate_agent", "委派子 Agent",
                "把独立子任务交给协作 Agent 并行处理并汇总结果。",
                ["local", "内置", "代理", "agent", "delegate", "parallel", "subagent"]),
            Make("local:diagnostics.export", "export_diagnostics", "导出诊断日志",
                "导出 Markdown 或 JSON 诊断报告，用于排查运行问题。",
                ["local", "内置", "诊断", "diagnostics", "log", "export"]),
        ];
    }

    // ---------------------------------------------------------------- normalization helpers

    public static int NormalizeBudget(int value) =>
        value < MinActiveTools ? MinActiveTools : value > MaxActiveToolsLimit ? MaxActiveToolsLimit : value;

    public static int NormalizeManifestChars(int value) =>
        value < MinManifestChars ? MinManifestChars : value > MaxManifestCharsLimit ? MaxManifestCharsLimit : value;

    public static int NormalizeDescriptionChars(int value) =>
        value < MinDescriptionChars ? MinDescriptionChars : value > MaxDescriptionCharsLimit ? MaxDescriptionCharsLimit : value;

    public static string KindKey(ToolKind kind) => kind switch
    {
        ToolKind.Mcp => "mcp",
        ToolKind.Skill => "skill",
        ToolKind.Plugin => "plugin",
        _ => "local",
    };

    public static string KindLabel(ToolKind kind) => kind switch
    {
        ToolKind.Mcp => "MCP",
        ToolKind.Skill => "技能",
        ToolKind.Plugin => "插件",
        _ => "内置",
    };

    /// <summary>归一化筛选键：all / mcp / skill / plugin / local（未知值回退 all）。</summary>
    public static string NormalizeKindFilter(string? key) => (key ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "mcp" => "mcp",
        "skill" or "skills" => "skill",
        "plugin" or "plugins" => "plugin",
        "local" or "builtin" => "local",
        _ => "all",
    };

    /// <summary>把筛选键解析为类别；all 返回 null。</summary>
    public static ToolKind? KindForFilter(string? key) => NormalizeKindFilter(key) switch
    {
        "mcp" => ToolKind.Mcp,
        "skill" => ToolKind.Skill,
        "plugin" => ToolKind.Plugin,
        "local" => ToolKind.Local,
        _ => null,
    };

    static string CleanId(string? value)
    {
        string s = McpProtocol.SanitizeText(value, MaxIdChars);
        return s.Trim();
    }

    static IReadOnlyList<string> CleanTags(IReadOnlyList<string>? tags, int maxTags = MaxTags)
    {
        var list = new List<string>();
        if (tags is null) return list;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < tags.Count && list.Count < maxTags; i++)
        {
            string tag = McpProtocol.SanitizeText(tags[i], MaxTagChars);
            if (tag.Length == 0 || !seen.Add(tag)) continue;
            list.Add(tag);
        }
        return list;
    }

    /// <summary>文本清洗：去控制字符、压缩空白并裁剪到上限（复用 MCP 清洗规则）。</summary>
    public static string SanitizeText(string? text, int maxChars) => McpProtocol.SanitizeText(text, maxChars);

    // ---------------------------------------------------------------- index building

    /// <summary>
    /// 构建工具索引：内置能力 → MCP 探测结果中的工具 → 扩展快照中的 Skills / Plugins。
    /// 按 Id 去重，总量硬上限 <see cref="MaxIndexEntries"/>，描述与 Schema 摘要按字符上限裁剪。
    /// </summary>
    public static IReadOnlyList<ToolEntry> BuildIndex(
        ExtensionsSnapshot? extensions,
        IReadOnlyList<McpProbeResult>? probeResults,
        bool includeBuiltIns = true,
        int maxEntries = MaxIndexEntries,
        int maxDescriptionChars = DefaultMaxDescriptionChars)
    {
        int limit = maxEntries <= 0 ? MaxIndexEntries : Math.Min(maxEntries, MaxIndexEntries);
        int descLimit = NormalizeDescriptionChars(maxDescriptionChars);
        var list = new List<ToolEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Add(ToolEntry? entry)
        {
            if (entry is null || list.Count >= limit) return;
            string id = CleanId(entry.Id);
            if (id.Length == 0 || !seen.Add(id)) return;
            string name = McpProtocol.SanitizeText(entry.Name, MaxNameChars);
            if (name.Length == 0)
            {
                seen.Remove(id);
                return;
            }
            string title = McpProtocol.SanitizeText(entry.Title, MaxNameChars);
            if (title.Length == 0) title = name;
            string source = McpProtocol.SanitizeText(entry.Source, MaxSourceChars);
            string description = McpProtocol.SanitizeText(entry.Description, descLimit);
            string schema = McpProtocol.SanitizeText(entry.SchemaPreview, MaxSchemaChars);
            list.Add(new ToolEntry(id, entry.Kind, name, title, source, description, CleanTags(entry.Tags), schema, entry.Enabled));
        }

        if (includeBuiltIns)
        {
            for (int i = 0; i < BuiltInTools.Count && list.Count < limit; i++) Add(BuiltInTools[i]);
        }

        if (probeResults is not null)
        {
            for (int i = 0; i < probeResults.Count && list.Count < limit; i++)
            {
                var result = probeResults[i];
                if (result is null || result.Status != McpProbeStatus.Ok || result.Tools is null) continue;
                string server = McpProtocol.SanitizeText(result.ServerName, MaxNameChars);
                if (server.Length == 0) server = "mcp";
                string transport = McpProtocol.SanitizeText(result.Transport, 24);
                for (int t = 0; t < result.Tools.Count && list.Count < limit; t++)
                {
                    var tool = result.Tools[t];
                    if (tool is null) continue;
                    string name = McpProtocol.SanitizeText(tool.Name, MaxNameChars);
                    if (name.Length == 0) continue;
                    Add(new ToolEntry(
                        "mcp:" + server + "/" + name,
                        ToolKind.Mcp,
                        name,
                        name,
                        server,
                        tool.Description,
                        string.IsNullOrEmpty(transport) ? ["mcp", "MCP", server] : ["mcp", "MCP", server, transport],
                        tool.InputSchemaPreview,
                        true));
                }
            }
        }

        if (extensions is not null)
        {
            var skills = extensions.Skills;
            if (skills is not null)
            {
                for (int i = 0; i < skills.Count && list.Count < limit; i++)
                {
                    var sk = skills[i];
                    if (sk is null) continue;
                    string name = McpProtocol.SanitizeText(sk.Name, MaxNameChars);
                    if (name.Length == 0) continue;
                    bool global = string.Equals(sk.Scope, "global", StringComparison.OrdinalIgnoreCase);
                    string source = string.IsNullOrWhiteSpace(sk.Path) ? (global ? "全局" : "工作区") : sk.Path;
                    Add(new ToolEntry(
                        "skill:" + name,
                        ToolKind.Skill,
                        name,
                        name,
                        source,
                        sk.Description,
                        ["skill", "技能", global ? "全局" : "工作区"],
                        string.Empty,
                        true));
                }
            }
            var plugins = extensions.Plugins;
            if (plugins is not null)
            {
                for (int i = 0; i < plugins.Count && list.Count < limit; i++)
                {
                    var p = plugins[i];
                    if (p is null) continue;
                    string name = McpProtocol.SanitizeText(p.Name, 128);
                    if (name.Length == 0) continue;
                    string source = string.IsNullOrWhiteSpace(p.Source) ? ExtensionsCatalog.ConfigFileName : p.Source;
                    Add(new ToolEntry(
                        "plugin:" + name,
                        ToolKind.Plugin,
                        name,
                        name,
                        source,
                        p.Enabled ? "已启用插件" : "已停用插件",
                        ["plugin", "插件", p.Enabled ? "已启用" : "已停用"],
                        string.Empty,
                        p.Enabled));
                }
            }
        }

        return list;
    }

    // ---------------------------------------------------------------- pins & budget

    /// <summary>清洗并去重固定列表，最多保留 maxActive 个；保持固定顺序。</summary>
    public static IReadOnlyList<string> NormalizePinned(IReadOnlyList<string>? pinned, int maxActive)
    {
        int max = NormalizeBudget(maxActive);
        var list = new List<string>();
        if (pinned is null) return list;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < pinned.Count && list.Count < max; i++)
        {
            string id = CleanId(pinned[i]);
            if (id.Length == 0 || !seen.Add(id)) continue;
            list.Add(id);
        }
        return list;
    }

    public static bool IsPinned(IReadOnlyList<string>? pinned, string? entryId)
    {
        string id = CleanId(entryId);
        if (id.Length == 0 || pinned is null) return false;
        for (int i = 0; i < pinned.Count; i++)
            if (string.Equals(pinned[i], id, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>切换固定状态；超过预算上限时拒绝并返回说明。</summary>
    public static PinToggleResult TogglePin(IReadOnlyList<string>? pinned, string? entryId, int maxActive)
    {
        int max = NormalizeBudget(maxActive);
        string id = CleanId(entryId);
        var current = NormalizePinned(pinned, max);
        if (id.Length == 0)
            return new PinToggleResult(false, false, current, "缺少工具 ID，无法固定");
        int index = -1;
        for (int i = 0; i < current.Count; i++)
        {
            if (string.Equals(current[i], id, StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }
        if (index >= 0)
        {
            var next = new List<string>(current.Count - 1);
            for (int i = 0; i < current.Count; i++)
                if (i != index) next.Add(current[i]);
            return new PinToggleResult(true, false, next, "已取消固定");
        }
        if (current.Count >= max)
            return new PinToggleResult(false, false, current, "已达到固定工具预算上限（" + max + " 个），请先取消固定其他工具或提高预算");
        var added = new List<string>(current.Count + 1);
        added.AddRange(current);
        added.Add(id);
        return new PinToggleResult(true, true, added, "已固定到工具索引");
    }

    /// <summary>请求调整固定工具预算：限制在 1–50，且不能低于当前已固定数量。</summary>
    public static ToolBudgetChangeResult RequestBudget(int current, IReadOnlyList<string>? pinned, int requested)
    {
        int cur = NormalizeBudget(current);
        int next = NormalizeBudget(requested);
        int pinnedCount = NormalizePinned(pinned, MaxActiveToolsLimit).Count;
        if (next < pinnedCount)
            return new ToolBudgetChangeResult(false, cur, "当前已固定 " + pinnedCount + " 个工具，预算不能低于 " + pinnedCount + " 个");
        string message = next == cur ? string.Empty : "工具预算已调整为 " + next + " 个";
        return new ToolBudgetChangeResult(true, next, message);
    }

    // ---------------------------------------------------------------- search

    static bool IsSeparator(char c)
    {
        if (char.IsWhiteSpace(c) || char.IsControl(c)) return true;
        return c is '_' or '-' or '.' or '/' or '\\' or ':' or ',' or ';' or '(' or ')' or '[' or ']' or '{' or '}' or
            '<' or '>' or '|' or '+' or '=' or '*' or '?' or '!' or '#' or '@' or '&' or '~' or '"' or '\'' or '`' or '^' or '%' or '$';
    }

    static string Lower(string? text) => string.IsNullOrEmpty(text) ? string.Empty : text!.ToLowerInvariant();

    static string Compact(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var sb = new StringBuilder(text!.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (IsSeparator(c)) continue;
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    static List<string> TokenizeQuery(string? query)
    {
        var terms = new List<string>();
        if (string.IsNullOrWhiteSpace(query)) return terms;
        var sb = new StringBuilder();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Flush()
        {
            if (sb.Length == 0) return;
            string term = sb.ToString();
            sb.Clear();
            if (term.Length == 0 || !seen.Add(term)) return;
            if (terms.Count < MaxQueryTerms) terms.Add(term);
        }
        for (int i = 0; i < query!.Length; i++)
        {
            char c = query[i];
            if (IsSeparator(c))
            {
                Flush();
                continue;
            }
            sb.Append(char.ToLowerInvariant(c));
        }
        Flush();
        return terms;
    }

    struct FieldText
    {
        public string Lower;
        public string Compact;
    }

    static FieldText MakeField(string? text) => new() { Lower = Lower(text), Compact = Compact(text) };

    // 0 none / 1 exact / 2 prefix / 3 contains
    static int MatchKind(string term, string termCompact, string fieldLower, string fieldCompact)
    {
        if (fieldLower.Length == 0) return 0;
        if (fieldLower == term || (termCompact.Length > 0 && fieldCompact == termCompact)) return 1;
        if (fieldLower.StartsWith(term, StringComparison.Ordinal) ||
            (termCompact.Length > 0 && fieldCompact.StartsWith(termCompact, StringComparison.Ordinal))) return 2;
        if (fieldLower.Contains(term, StringComparison.Ordinal) ||
            (termCompact.Length > 0 && fieldCompact.Contains(termCompact, StringComparison.Ordinal))) return 3;
        return 0;
    }

    static int ScoreField(int kind, int exact, int prefix, int contains) => kind switch
    {
        1 => exact,
        2 => prefix,
        3 => contains,
        _ => 0,
    };

    static int ScoreTerm(ToolEntry entry, string term, string termCompact, out string bestField)
    {
        bestField = string.Empty;
        string fieldForBest = string.Empty;
        int best = 0;
        void Consider(int score, string field)
        {
            if (score <= 0 || score <= best) return;
            best = score;
            fieldForBest = field;
        }

        var name = MakeField(entry.Name);
        Consider(ScoreField(MatchKind(term, termCompact, name.Lower, name.Compact), 120, 95, 75), "name");

        var title = MakeField(entry.Title);
        Consider(ScoreField(MatchKind(term, termCompact, title.Lower, title.Compact), 100, 80, 60), "title");

        var id = MakeField(entry.Id);
        Consider(ScoreField(MatchKind(term, termCompact, id.Lower, id.Compact), 90, 70, 55), "id");

        var source = MakeField(entry.Source);
        Consider(ScoreField(MatchKind(term, termCompact, source.Lower, source.Compact), 60, 50, 40), "source");

        if (entry.Tags is not null)
        {
            for (int i = 0; i < entry.Tags.Count; i++)
            {
                var tag = MakeField(entry.Tags[i]);
                Consider(ScoreField(MatchKind(term, termCompact, tag.Lower, tag.Compact), 36, 32, 28), "tag");
            }
        }

        var desc = MakeField(entry.Description);
        Consider(ScoreField(MatchKind(term, termCompact, desc.Lower, desc.Compact), 24, 20, 18), "description");

        if (!string.IsNullOrEmpty(entry.SchemaPreview))
        {
            var schema = MakeField(entry.SchemaPreview);
            Consider(ScoreField(MatchKind(term, termCompact, schema.Lower, schema.Compact), 12, 10, 8), "schema");
        }

        if (best > 0) bestField = fieldForBest;
        return best;
    }

    static int CompareToolEntries(ToolEntry a, ToolEntry b)
    {
        int k = ((int)a.Kind).CompareTo((int)b.Kind);
        if (k != 0) return k;
        int n = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        if (n != 0) return n;
        n = string.CompareOrdinal(a.Name, b.Name);
        if (n != 0) return n;
        return string.CompareOrdinal(a.Id, b.Id);
    }

    /// <summary>
    /// 搜索工具索引。查询词按空白与分隔符切分（不区分大小写，同时接受 snake_case / kebab-case / camelCase 压缩匹配，
    /// 中文按子串匹配）；要求至少命中一个词，命中全部词与完整名称匹配会额外加分。
    /// 空查询返回固定工具在前，其余按类别 / 名称 / Id 确定性排序。limit 默认 20，最大 100。
    /// </summary>
    public static IReadOnlyList<ToolSearchResult> Search(
        IReadOnlyList<ToolEntry>? entries,
        string? query,
        ToolKind? kind = null,
        IReadOnlyList<string>? pinned = null,
        int limit = DefaultSearchLimit)
    {
        int take = limit <= 0 ? DefaultSearchLimit : Math.Min(limit, SearchLimitMax);
        var filtered = new List<ToolEntry>();
        if (entries is not null)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (e is null) continue;
                if (kind is not null && e.Kind != kind.Value) continue;
                filtered.Add(e);
            }
        }
        if (filtered.Count == 0) return Array.Empty<ToolSearchResult>();

        string raw = (query ?? string.Empty).Trim();
        if (raw.Length > MaxQueryChars) raw = raw[..MaxQueryChars];
        var terms = TokenizeQuery(raw);

        var results = new List<ToolSearchResult>();
        if (terms.Count == 0)
        {
            var added = new HashSet<string>(StringComparer.Ordinal);
            var pinList = NormalizePinned(pinned, MaxActiveToolsLimit);
            var byId = new Dictionary<string, ToolEntry>(StringComparer.Ordinal);
            for (int i = 0; i < filtered.Count; i++)
                if (!byId.ContainsKey(filtered[i].Id)) byId[filtered[i].Id] = filtered[i];
            for (int i = 0; i < pinList.Count && results.Count < take; i++)
            {
                if (byId.TryGetValue(pinList[i], out var e) && added.Add(e.Id))
                    results.Add(new ToolSearchResult(e, 0, Array.Empty<string>(), Array.Empty<string>()));
            }
            var rest = new List<ToolEntry>();
            for (int i = 0; i < filtered.Count; i++)
                if (!added.Contains(filtered[i].Id)) rest.Add(filtered[i]);
            rest.Sort(CompareToolEntries);
            for (int i = 0; i < rest.Count && results.Count < take; i++)
            {
                if (added.Add(rest[i].Id))
                    results.Add(new ToolSearchResult(rest[i], 0, Array.Empty<string>(), Array.Empty<string>()));
            }
            return results;
        }

        string compactQuery = Compact(raw);
        for (int i = 0; i < filtered.Count; i++)
        {
            var entry = filtered[i];
            int score = 0;
            int matchedCount = 0;
            var matchedTerms = new List<string>(terms.Count);
            var matchedFields = new List<string>(terms.Count);
            for (int t = 0; t < terms.Count; t++)
            {
                string term = terms[t];
                string termCompact = Compact(term);
                int s = ScoreTerm(entry, term, termCompact, out string field);
                if (s <= 0) continue;
                matchedCount++;
                score += s;
                matchedTerms.Add(term);
                if (!matchedFields.Contains(field)) matchedFields.Add(field);
            }
            if (matchedCount == 0) continue;
            if (matchedCount == terms.Count) score += 60;
            if (terms.Count > 1 && compactQuery.Length > 0 && Compact(entry.Name) == compactQuery) score += 40;
            results.Add(new ToolSearchResult(entry, score, matchedTerms, matchedFields));
        }
        results.Sort((a, b) =>
        {
            int s = b.Score.CompareTo(a.Score);
            if (s != 0) return s;
            return CompareToolEntries(a.Entry, b.Entry);
        });
        if (results.Count > take) results.RemoveRange(take, results.Count - take);
        return results;
    }

    // ---------------------------------------------------------------- manifest

    /// <summary>一次预算 / 清单摘要（界面与 Agent 网关可共用的纯数据）。</summary>
    public sealed record ToolHubBudgetSummary(
        int ActiveCount,
        int Budget,
        int Total,
        int EstimatedTokens,
        int ManifestChars);

    /// <summary>按当前索引、固定列表、预算与清单字符数生成摘要；Token 仍按 4 字符 ≈ 1 token 向上取整。</summary>
    public static ToolHubBudgetSummary Summarize(
        IReadOnlyList<ToolEntry>? entries,
        IReadOnlyList<string>? pinned,
        ToolHubBudget? budget = null,
        int manifestChars = 0)
    {
        var b = (budget ?? new ToolHubBudget()).Normalize();
        int total = entries?.Count ?? 0;
        int active = CountActive(entries, pinned);
        int chars = manifestChars < 0 ? 0 : manifestChars;
        return new ToolHubBudgetSummary(active, b.MaxActiveTools, total, EstimateTokensFromChars(chars), chars);
    }

    /// <summary>简单 Token 估算：每 4 个字符约 1 token（向上取整）。</summary>
    public static int EstimateTokens(string? text) => EstimateTokensFromChars(text?.Length ?? 0);

    public static int EstimateTokensFromChars(int chars) => chars <= 0 ? 0 : chars / 4 + (chars % 4 == 0 ? 0 : 1);

    static string EscapeInline(string? text)
    {
        string s = SanitizeText(text, 400);
        return s.Replace("`", "'").Replace("|", "/");
    }

    static List<ToolEntry> CollectPinned(
        IReadOnlyList<ToolEntry>? entries,
        IReadOnlyList<string>? pinned,
        out List<string> stale)
    {
        stale = new List<string>();
        var found = new List<ToolEntry>();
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
        var pins = NormalizePinned(pinned, MaxActiveToolsLimit);
        for (int i = 0; i < pins.Count; i++)
        {
            if (byId.TryGetValue(pins[i], out var e)) found.Add(e);
            else stale.Add(pins[i]);
        }
        return found;
    }

    static string ClipToChars(string text, int maxChars)
    {
        if (maxChars <= 0) return string.Empty;
        if (text.Length <= maxChars) return text;
        string cut = text[..maxChars];
        if (cut.Length > 0 && char.IsHighSurrogate(cut[^1])) cut = cut[..^1];
        return cut;
    }

    /// <summary>
    /// 生成 Markdown 能力清单：仅包含已固定工具、延迟加载说明与 tool_search 使用指引；空固定时给出提示。
    /// 总长度不超过预算的 MaxManifestChars，超出时截断并追加说明。
    /// </summary>
    public static string BuildManifestMarkdown(
        IReadOnlyList<ToolEntry>? entries,
        IReadOnlyList<string>? pinned,
        ToolHubBudget? budget = null)
    {
        var b = (budget ?? new ToolHubBudget()).Normalize();
        int total = entries?.Count ?? 0;
        var found = CollectPinned(entries, pinned, out var stale);

        var body = new StringBuilder();
        body.AppendLine("## 固定工具");
        body.AppendLine();
        if (found.Count == 0)
        {
            body.AppendLine("（尚未固定任何工具。打开右侧「工具索引」面板搜索并固定所需工具；Agent 可先用 `" + SearchToolName + "` 搜索。）");
            body.AppendLine();
        }
        else
        {
            for (int i = 0; i < found.Count; i++)
            {
                var e = found[i];
                string desc = SanitizeText(e.Description, b.MaxDescriptionChars);
                body.AppendLine("### " + (i + 1).ToString(CultureInfo.InvariantCulture) + ". " + EscapeInline(e.Title) + " (`" + EscapeInline(e.Name) + "`)");
                body.AppendLine("- ID：`" + EscapeInline(e.Id) + "`");
                body.AppendLine("- 类型：" + KindLabel(e.Kind));
                body.AppendLine("- 来源：" + EscapeInline(e.Source.Length > 0 ? e.Source : "未知"));
                string tags = e.Tags is { Count: > 0 } ? string.Join("、", e.Tags) : "无";
                body.AppendLine("- 标签：" + EscapeInline(tags));
                body.AppendLine("- 描述：" + (desc.Length > 0 ? desc : "（无描述）"));
                string schema = SanitizeText(e.SchemaPreview, ManifestSchemaChars);
                if (schema.Length > 0) body.AppendLine("- Schema 摘要：`" + EscapeInline(schema) + "`");
                body.AppendLine();
            }
        }
        if (stale.Count > 0)
        {
            body.AppendLine("## 未在索引中的固定项");
            body.AppendLine();
            for (int i = 0; i < stale.Count; i++)
                body.AppendLine("- `" + EscapeInline(stale[i]) + "`（可能来自已移除的 MCP 服务器、技能或插件）");
            body.AppendLine();
        }
        body.AppendLine("---");
        body.AppendLine("由 AwaDock Tool Hub 生成 · 使用 `" + SearchToolName + "` 发现更多工具（最多返回 " + SearchLimitMax + " 条）。");

        string bodyText = body.ToString();
        int estimatedTokens = EstimateTokensFromChars(bodyText.Length + 360);
        var sb = new StringBuilder(bodyText.Length + 420);
        sb.AppendLine("# AwaDock 工具索引清单 · Tool Hub Manifest");
        sb.AppendLine();
        sb.AppendLine("> 按需加载：这里只导出已固定的工具，避免把全部工具一次性暴露给 Agent。");
        sb.AppendLine("> 需要其他工具时，请调用 `" + SearchToolName + "` 按关键字搜索工具索引，只加载命中的工具。");
        sb.AppendLine();
        sb.AppendLine("- 固定工具：" + found.Count + "/" + b.MaxActiveTools);
        sb.AppendLine("- 索引总量：" + total);
        sb.AppendLine("- 清单上限：" + b.MaxManifestChars + " 字符");
        sb.AppendLine("- 估算 Token：~" + estimatedTokens.ToString(CultureInfo.InvariantCulture));
        sb.AppendLine();
        sb.Append(bodyText);

        string markdown = sb.ToString();
        if (markdown.Length <= b.MaxManifestChars) return markdown;
        string notice = "\n\n…（已按清单上限截断：超过 " + b.MaxManifestChars + " 字符；请减少固定工具或提高预算。）\n";
        if (b.MaxManifestChars <= notice.Length) return notice[..b.MaxManifestChars];
        int keep = b.MaxManifestChars - notice.Length;
        string head = ClipToChars(markdown, keep).TrimEnd();
        return head + notice;
    }

    /// <summary>
    /// 生成 JSON 能力清单（始终是合法 JSON 且不超过 MaxManifestChars）：仅包含已固定工具与 tool_search 指引；
    /// 超出预算时按顺序移除末尾工具并在 budget.omittedByBudget 中计数。
    /// </summary>
    public static string BuildManifestJson(
        IReadOnlyList<ToolEntry>? entries,
        IReadOnlyList<string>? pinned,
        ToolHubBudget? budget = null)
    {
        var b = (budget ?? new ToolHubBudget()).Normalize();
        int total = entries?.Count ?? 0;
        var found = CollectPinned(entries, pinned, out var stale);
        int include = found.Count;
        int omitted = 0;
        string json = string.Empty;
        while (true)
        {
            string probe = WriteManifestJsonCore(found, include, omitted, stale, total, b, 0);
            int estimated = EstimateTokensFromChars(probe.Length);
            json = WriteManifestJsonCore(found, include, omitted, stale, total, b, estimated);
            if (json.Length <= b.MaxManifestChars || include == 0) break;
            include--;
            omitted++;
        }
        if (json.Length <= b.MaxManifestChars) return json;
        // 极端情况下（预算很小且过期固定项很多）退化为最小合法 JSON。
        string fallback = "{\"version\":1,\"name\":\"awadock-tool-hub\",\"guidance\":\"调用 " + SearchToolName + " 搜索工具索引并按需加载。\",\"budget\":{\"activeTools\":0,\"totalIndexed\":" +
            total.ToString(CultureInfo.InvariantCulture) + ",\"omittedByBudget\":" + (found.Count + omitted).ToString(CultureInfo.InvariantCulture) + "},\"tools\":[]}";
        return fallback.Length <= b.MaxManifestChars ? fallback : ClipToChars(fallback, b.MaxManifestChars);
    }

    static string WriteManifestJsonCore(
        List<ToolEntry> found,
        int include,
        int omitted,
        List<string> stale,
        int total,
        ToolHubBudget b,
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
            writer.WriteNumber("version", 1);
            writer.WriteString("name", "awadock-tool-hub");
            writer.WriteString("guidance", "按需加载：这里只导出已固定的工具；需要其他工具时调用 " + SearchToolName + " 按关键字搜索工具索引，只加载命中的工具。");
            writer.WriteStartObject("budget");
            writer.WriteNumber("maxActiveTools", b.MaxActiveTools);
            writer.WriteNumber("maxManifestChars", b.MaxManifestChars);
            writer.WriteNumber("maxDescriptionChars", b.MaxDescriptionChars);
            writer.WriteNumber("activeTools", Math.Min(include, found.Count));
            writer.WriteNumber("totalIndexed", total);
            writer.WriteNumber("omittedByBudget", omitted);
            writer.WriteNumber("estimatedTokens", Math.Max(0, estimatedTokens));
            writer.WriteEndObject();
            writer.WriteStartArray("tools");
            int count = Math.Min(include, found.Count);
            for (int i = 0; i < count; i++)
            {
                var e = found[i];
                writer.WriteStartObject();
                writer.WriteString("id", e.Id);
                writer.WriteString("kind", KindKey(e.Kind));
                writer.WriteString("kindLabel", KindLabel(e.Kind));
                writer.WriteString("name", SanitizeText(e.Name, MaxNameChars));
                writer.WriteString("title", SanitizeText(e.Title, MaxNameChars));
                writer.WriteString("source", SanitizeText(e.Source, MaxSourceChars));
                writer.WriteString("description", SanitizeText(e.Description, b.MaxDescriptionChars));
                writer.WriteStartArray("tags");
                if (e.Tags is not null)
                {
                    for (int t = 0; t < e.Tags.Count && t < MaxTags; t++)
                    {
                        string tag = SanitizeText(e.Tags[t], MaxTagChars);
                        if (tag.Length > 0) writer.WriteStringValue(tag);
                    }
                }
                writer.WriteEndArray();
                string schema = SanitizeText(e.SchemaPreview, ManifestSchemaChars);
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
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// 生成 Magpie 风格的延迟加载 search 工具定义（OpenAI function tool JSON）：
    /// Agent 只在清单里看到 tool_search，先搜索工具索引，再按需加载命中的工具。
    /// </summary>
    public static string BuildSearchToolSpecJson(ToolHubBudget? budget = null)
    {
        var b = (budget ?? new ToolHubBudget()).Normalize();
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "function");
            writer.WriteStartObject("function");
            writer.WriteString("name", SearchToolName);
            writer.WriteString("description",
                "在 AwaDock 工具索引中搜索已发现的 MCP 工具、技能（Skills）、插件与内置能力。工具按需延迟加载：先搜索，再只加载命中的工具；当前最多固定 " +
                b.MaxActiveTools.ToString(CultureInfo.InvariantCulture) + " 个工具随能力清单直接提供。");
            writer.WriteStartObject("parameters");
            writer.WriteString("type", "object");
            writer.WriteStartObject("properties");
            writer.WriteStartObject("query");
            writer.WriteString("type", "string");
            writer.WriteString("description", "搜索关键字，空格分隔多个词；支持工具名、来源服务器、标签、描述，中文按子串匹配。");
            writer.WriteEndObject();
            writer.WriteStartObject("kind");
            writer.WriteString("type", "string");
            writer.WriteString("description", "可选类别筛选：all（默认）、mcp、skill、plugin、local。");
            writer.WriteStartArray("enum");
            writer.WriteStringValue("all");
            writer.WriteStringValue("mcp");
            writer.WriteStringValue("skill");
            writer.WriteStringValue("plugin");
            writer.WriteStringValue("local");
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteStartObject("limit");
            writer.WriteString("type", "integer");
            writer.WriteString("description", "返回条数上限（默认 " + DefaultSearchLimit.ToString(CultureInfo.InvariantCulture) + "，最大 " + SearchLimitMax.ToString(CultureInfo.InvariantCulture) + "）。");
            writer.WriteNumber("minimum", 1);
            writer.WriteNumber("maximum", SearchLimitMax);
            writer.WriteNumber("default", DefaultSearchLimit);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteStartArray("required");
            writer.WriteStringValue("query");
            writer.WriteEndArray();
            writer.WriteBoolean("additionalProperties", false);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>当前已固定且存在于索引中的工具数量。</summary>
    public static int CountActive(IReadOnlyList<ToolEntry>? entries, IReadOnlyList<string>? pinned) =>
        CollectPinned(entries, pinned, out _).Count;

    /// <summary>固定列表中当前不在索引里的 Id（用于界面 / 清单提示）。</summary>
    public static IReadOnlyList<string> StalePins(IReadOnlyList<ToolEntry>? entries, IReadOnlyList<string>? pinned)
    {
        CollectPinned(entries, pinned, out var stale);
        return stale;
    }
}
