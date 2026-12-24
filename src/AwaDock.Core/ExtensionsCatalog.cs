using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AwaDock.Core;

/// <summary>一个 MCP 服务器条目（来自工作区 opencode.json 的 mcp 对象）。</summary>
public sealed record McpServer(
    string Name,
    string Transport,
    IReadOnlyList<string> Command,
    IReadOnlyList<KeyValuePair<string, string>> Environment,
    string Url,
    IReadOnlyList<KeyValuePair<string, string>> Headers,
    bool Enabled,
    string Source)
{
    /// <summary>本地命令（空格拼接）或远程地址，用于列表摘要展示。</summary>
    public string Summary => string.Equals(Transport, "remote", StringComparison.OrdinalIgnoreCase)
        ? Url
        : string.Join(" ", Command);
}

/// <summary>发现到的 Skill / Command（来自 .opencode/skills 或 .opencode/commands）。</summary>
public sealed record ExtensionSkill(
    string Name,
    string Description,
    string Path,
    string Scope,
    string Preview);

/// <summary>opencode.json plugin 数组中的插件条目（Enabled=false 时保存在 AwaDock 元数据中）。</summary>
public sealed record ExtensionPlugin(
    string Name,
    string Source,
    bool Enabled);

/// <summary>扩展面板的一次完整快照：配置路径、MCP 列表、Skills 列表与插件列表。</summary>
public sealed record ExtensionsSnapshot(
    string ConfigPath,
    bool Exists,
    IReadOnlyList<McpServer> McpServers,
    IReadOnlyList<ExtensionSkill> Skills,
    IReadOnlyList<ExtensionPlugin> Plugins,
    string Error)
{
    public int EnabledMcpCount => McpServers.Count(s => s.Enabled);
    public int EnabledPluginCount => Plugins.Count(p => p.Enabled);

    public static ExtensionsSnapshot Empty(string configPath, string error = "") =>
        new(configPath ?? string.Empty, false, Array.Empty<McpServer>(), Array.Empty<ExtensionSkill>(), Array.Empty<ExtensionPlugin>(), error ?? string.Empty);
}

/// <summary>新增 / 编辑 MCP 服务器的草稿（UI 与测试共用）。</summary>
public sealed record McpServerDraft(
    string Name,
    string Transport,
    IReadOnlyList<string> Command,
    string Url,
    bool Enabled,
    IReadOnlyList<KeyValuePair<string, string>>? Environment = null,
    IReadOnlyList<KeyValuePair<string, string>>? Headers = null);

/// <summary>扩展配置变更类型。</summary>
public enum ExtensionsMutationKind
{
    AddMcp,
    ToggleMcp,
    RemoveMcp,
    AddPlugin,
    TogglePlugin,
    RemovePlugin,
}

/// <summary>交给宿主原子执行的配置变更请求。</summary>
public sealed record ExtensionsConfigMutation(
    ExtensionsMutationKind Kind,
    string Name = "",
    bool Enabled = false,
    McpServerDraft? Draft = null);

/// <summary>宿主执行配置变更后的结果，始终携带最新快照（失败时可能是变更前快照）。</summary>
public sealed record ExtensionsMutationResult(
    bool Ok,
    ExtensionsSnapshot Snapshot,
    string Error,
    string Message);

/// <summary>
/// 扩展中心纯逻辑：安全读写 opencode.json（保留未知字段与 $schema）、MCP / 插件增删开关、
/// Skill frontmatter 解析与预览截断。不依赖 UI / 进程，AOT 安全。
/// </summary>
public static class ExtensionsCatalog
{
    public const string ConfigFileName = "opencode.json";
    public const string DefaultSchemaUrl = "https://opencode.ai/config.json";
    public const string DisabledPluginsMetaKey = "awaDockExtensions";
    public const int MaxConfigBytes = 512 * 1024;
    public const int MaxSkillFiles = 100;
    public const int MaxSkillBytes = 64 * 1024;
    public const int MaxSkillPreviewChars = 4000;
    public const int MaxNameLength = 64;
    public const int MaxPluginNameLength = 128;
    public const int MaxUrlLength = 2048;
    public const int MaxCommandArgs = 64;
    public const int MaxCommandArgLength = 1024;
    public const int MaxMcpServers = 100;
    public const int MaxPlugins = 200;
    public const int MaxEnvEntries = 64;
    public const int MaxPluginDescriptionChars = 200;

    public static readonly IReadOnlyList<KeyValuePair<string, string>> EmptyPairs = Array.Empty<KeyValuePair<string, string>>();

    /// <summary>工作区 opencode.json 的完整路径。</summary>
    public static string ConfigPathFor(string? workspace)
    {
        string ws = (workspace ?? string.Empty).Trim();
        if (ws.Length == 0) return ConfigFileName;
        try
        {
            return Path.Combine(ws, ConfigFileName);
        }
        catch
        {
            return ConfigFileName;
        }
    }

    public static string Summarize(ExtensionsSnapshot? snapshot)
    {
        if (snapshot is null) return "尚未加载";
        return snapshot.McpServers.Count + " MCP · " + snapshot.Skills.Count + " Skills · " + snapshot.Plugins.Count + " 插件";
    }

    // ---------------------------------------------------------------- validation

    static bool HasControl(string? value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsControl(c)) return true;
        }
        return false;
    }

    static bool IsNameChar(char c) =>
        (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') ||
        c == '_' || c == '-' || c == '.' || c == '@' || c == '/';

    public static string ValidateMcpName(string? name)
    {
        string raw = name ?? string.Empty;
        string s = raw.Trim();
        if (s.Length == 0) return "MCP 名称不能为空";
        if (raw != raw.Trim()) return "MCP 名称首尾不能有空白";
        if (s.Length > MaxNameLength) return "MCP 名称不能超过 " + MaxNameLength + " 个字符";
        if (HasControl(s)) return "MCP 名称不能包含控制字符";
        for (int i = 0; i < s.Length; i++)
        {
            if (!IsNameChar(s[i])) return "MCP 名称只能包含字母、数字与 _ - . @ /";
        }
        if (s == "." || s == "..") return "MCP 名称不合法";
        return string.Empty;
    }

    public static string ValidatePluginName(string? name)
    {
        string s = (name ?? string.Empty).Trim();
        if (s.Length == 0) return "插件名不能为空";
        if (s.Length > MaxPluginNameLength) return "插件名不能超过 " + MaxPluginNameLength + " 个字符";
        if (HasControl(s)) return "插件名不能包含控制字符";
        if (s.Any(char.IsWhiteSpace)) return "插件名不能包含空白字符";
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') ||
                      c == '@' || c == '/' || c == '.' || c == '_' || c == '-' || c == '+';
            if (!ok) return "插件名只能包含字母、数字与 @ / . _ - +";
        }
        if (s == "." || s == "..") return "插件名不合法";
        return string.Empty;
    }

    public static string ValidateUrl(string? url)
    {
        string s = (url ?? string.Empty).Trim();
        if (s.Length == 0) return "远程 MCP 地址不能为空";
        if (s.Length > MaxUrlLength) return "远程 MCP 地址过长";
        if (HasControl(s)) return "远程 MCP 地址不能包含控制字符";
        if (s.Any(char.IsWhiteSpace)) return "远程 MCP 地址不能包含空白字符";
        if (!Uri.TryCreate(s, UriKind.Absolute, out var uri)) return "远程 MCP 地址不是合法 URL";
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return "远程 MCP 地址仅支持 http 或 https";
        if (string.IsNullOrWhiteSpace(uri.Host)) return "远程 MCP 地址缺少主机名";
        return string.Empty;
    }

    public static string ValidateCommand(IReadOnlyList<string>? command)
    {
        if (command is null || command.Count == 0) return "本地 MCP 命令不能为空";
        if (command.Count > MaxCommandArgs) return "本地 MCP 命令参数超过上限（最多 " + MaxCommandArgs + " 个）";
        if (string.IsNullOrWhiteSpace(command[0])) return "本地 MCP 命令不能为空";
        for (int i = 0; i < command.Count; i++)
        {
            string? arg = command[i];
            if (arg is null) return "本地 MCP 命令参数无效";
            if (arg.Length > MaxCommandArgLength) return "本地 MCP 命令参数过长";
            if (HasControl(arg)) return "本地 MCP 命令不能包含控制字符或换行";
        }
        return string.Empty;
    }

    static string ValidatePairs(IReadOnlyList<KeyValuePair<string, string>>? pairs, string label)
    {
        if (pairs is null) return string.Empty;
        if (pairs.Count > MaxEnvEntries) return label + "条目超过上限（最多 " + MaxEnvEntries + " 项）";
        foreach (var pair in pairs)
        {
            string key = (pair.Key ?? string.Empty).Trim();
            if (key.Length == 0) return label + "的名称不能为空";
            if (HasControl(key) || key.Any(char.IsWhiteSpace)) return label + "名称不能包含空白或控制字符";
            if ((pair.Value ?? string.Empty).Length > MaxCommandArgLength) return label + "的值过长";
            if (HasControl(pair.Value)) return label + "的值不能包含控制字符";
        }
        return string.Empty;
    }

    public static string ValidateDraft(McpServerDraft? draft)
    {
        if (draft is null) return "MCP 配置不能为空";
        string nameError = ValidateMcpName(draft.Name);
        if (nameError.Length > 0) return nameError;
        string transport = (draft.Transport ?? string.Empty).Trim().ToLowerInvariant();
        if (transport == "local")
        {
            string cmdError = ValidateCommand(draft.Command);
            if (cmdError.Length > 0) return cmdError;
            return ValidatePairs(draft.Environment, "环境变量");
        }
        if (transport == "remote")
        {
            string urlError = ValidateUrl(draft.Url);
            if (urlError.Length > 0) return urlError;
            return ValidatePairs(draft.Headers, "请求头");
        }
        return "MCP 类型必须是 local 或 remote";
    }

    /// <summary>把命令行的空格分隔参数拆成参数数组，支持用双引号包裹含空格参数。</summary>
    public static IReadOnlyList<string> SplitCommandLine(string? line)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(line)) return list;
        var sb = new StringBuilder();
        bool inQuotes = false;
        bool hasToken = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
                continue;
            }
            if (!inQuotes && char.IsWhiteSpace(c))
            {
                if (hasToken)
                {
                    list.Add(sb.ToString());
                    sb.Clear();
                    hasToken = false;
                }
                continue;
            }
            sb.Append(c);
            hasToken = true;
        }
        if (hasToken) list.Add(sb.ToString());
        return list;
    }

    // ---------------------------------------------------------------- snapshot parsing

    public static ExtensionsSnapshot ParseJsonSnapshot(
        string? json,
        string configPath,
        bool exists,
        IReadOnlyList<ExtensionSkill>? skills = null)
    {
        var skillList = skills ?? Array.Empty<ExtensionSkill>();
        if (!exists)
            return new ExtensionsSnapshot(configPath ?? string.Empty, false, Array.Empty<McpServer>(), skillList, Array.Empty<ExtensionPlugin>(), string.Empty);
        if (!OpenCodeConfigDocument.TryParse(json, out var doc, out string error))
            return new ExtensionsSnapshot(configPath ?? string.Empty, exists, Array.Empty<McpServer>(), skillList, Array.Empty<ExtensionPlugin>(), error);
        return new ExtensionsSnapshot(
            configPath ?? string.Empty,
            true,
            doc!.ReadMcpServers(),
            skillList,
            doc.ReadPlugins(),
            string.Empty);
    }

    // ---------------------------------------------------------------- skills

    public static string ClipText(string? text, int maxChars)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (maxChars <= 0) return string.Empty;
        if (text.Length <= maxChars) return text;
        string cut = text[..maxChars];
        int lastLine = cut.LastIndexOf('\n');
        if (lastLine > maxChars / 2) cut = cut[..lastLine];
        return cut.TrimEnd() + "\n…";
    }

    static string DeriveSkillName(string path)
    {
        string p = WorkspaceFiles.ToDisplayPath(path);
        if (p.Length == 0) return "skill";
        string[] segments = p.Split('/');
        string file = segments[^1];
        if (string.Equals(file, "SKILL.md", StringComparison.OrdinalIgnoreCase) && segments.Length >= 2)
            return segments[^2];
        string name = Path.GetFileNameWithoutExtension(file);
        return string.IsNullOrWhiteSpace(name) ? file : name;
    }

    static string StripQuotes(string value)
    {
        if (value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
            return value[1..^1];
        return value;
    }

    public static ExtensionSkill ParseSkillMarkdown(string path, string? content, string scope = "workspace")
    {
        string displayPath = WorkspaceFiles.ToDisplayPath(path);
        string raw = content ?? string.Empty;
        if (raw.Length > 0 && raw[0] == '\uFEFF') raw = raw[1..];
        raw = raw.Replace("\r\n", "\n").Replace('\r', '\n');
        string name = string.Empty;
        string description = string.Empty;
        string body = raw;
        var lines = raw.Split('\n');
        if (lines.Length > 0 && lines[0].Trim() == "---")
        {
            int closing = -1;
            for (int i = 1; i < lines.Length; i++)
            {
                if (lines[i].Trim() == "---" || lines[i].Trim() == "...")
                {
                    closing = i;
                    break;
                }
            }
            if (closing > 0)
            {
                for (int i = 1; i < closing; i++)
                {
                    string line = lines[i];
                    if (line.Length == 0 || char.IsWhiteSpace(line[0])) continue;
                    int colon = line.IndexOf(':');
                    if (colon <= 0) continue;
                    string key = line[..colon].Trim().ToLowerInvariant();
                    string value = line[(colon + 1)..].Trim();
                    value = StripQuotes(value);
                    if (key == "name") name = value;
                    else if (key == "description") description = value;
                }
                body = closing + 1 < lines.Length ? string.Join("\n", lines[(closing + 1)..]) : string.Empty;
            }
        }
        body = body.Trim();
        if (name.Length == 0) name = DeriveSkillName(displayPath);
        if (description.Length == 0)
        {
            foreach (string line in body.Split('\n'))
            {
                string t = line.Trim().TrimStart('#').Trim();
                if (t.Length > 0)
                {
                    description = t;
                    break;
                }
            }
        }
        description = description.Replace('\n', ' ').Replace('\r', ' ').Trim();
        if (description.Length > MaxPluginDescriptionChars)
            description = description[..(MaxPluginDescriptionChars - 1)] + "…";
        string normalizedScope = string.Equals(scope, "global", StringComparison.OrdinalIgnoreCase) ? "global" : "workspace";
        return new ExtensionSkill(name, description, displayPath, normalizedScope, ClipText(body, MaxSkillPreviewChars));
    }
}

/// <summary>
/// opencode.json 的安全可编辑文档：只修改 mcp 对象与 plugin 数组，其余顶层字段与 $schema 原样保留。
/// </summary>
public sealed class OpenCodeConfigDocument
{
    readonly JsonObject _root;

    OpenCodeConfigDocument(JsonObject root)
    {
        _root = root;
    }

    public static OpenCodeConfigDocument CreateNew()
    {
        var root = new JsonObject
        {
            ["$schema"] = ExtensionsCatalog.DefaultSchemaUrl,
        };
        return new OpenCodeConfigDocument(root);
    }

    public static bool TryParse(string? json, out OpenCodeConfigDocument? document, out string error)
    {
        document = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "opencode.json 内容为空或不是合法 JSON";
            return false;
        }
        try
        {
            var node = JsonNode.Parse(json);
            if (node is not JsonObject obj)
            {
                error = "opencode.json 顶层必须是 JSON 对象";
                return false;
            }
            document = new OpenCodeConfigDocument(obj);
            return true;
        }
        catch (JsonException ex)
        {
            error = "opencode.json 解析失败：" + ex.Message;
            return false;
        }
        catch (Exception ex)
        {
            error = "opencode.json 解析失败：" + ex.Message;
            return false;
        }
    }

    public string SchemaUrl
    {
        get
        {
            if (_root.TryGetPropertyValue("$schema", out var node) && node is JsonValue v && v.TryGetValue<string>(out var s))
                return s ?? string.Empty;
            return string.Empty;
        }
    }

    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            _root.WriteTo(writer);
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    // ---------------------------------------------------------------- readers

    static string ReadString(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) ? s ?? string.Empty : string.Empty;

    static void AddStringNode(JsonArray array, string? value) =>
        array.Add((JsonNode?)JsonValue.Create(value ?? string.Empty));

    static bool ReadBool(JsonNode? node, bool fallback) =>
        node is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;

    static List<KeyValuePair<string, string>> ReadPairs(JsonNode? node)
    {
        var list = new List<KeyValuePair<string, string>>();
        if (node is not JsonObject obj) return list;
        foreach (var kv in obj)
        {
            if (kv.Value is JsonValue v && v.TryGetValue<string>(out var s))
                list.Add(new KeyValuePair<string, string>(kv.Key, s ?? string.Empty));
        }
        return list;
    }

    static IReadOnlyList<string> ReadCommand(JsonNode? node)
    {
        if (node is JsonArray arr)
        {
            var list = new List<string>();
            foreach (var item in arr)
            {
                if (item is JsonValue v && v.TryGetValue<string>(out var s) && s is not null)
                    list.Add(s);
            }
            return list;
        }
        string single = ReadString(node);
        if (single.Length > 0) return [single];
        return Array.Empty<string>();
    }

    public IReadOnlyList<McpServer> ReadMcpServers()
    {
        var list = new List<McpServer>();
        if (!_root.TryGetPropertyValue("mcp", out var mcpNode) || mcpNode is not JsonObject mcp) return list;
        foreach (var kv in mcp)
        {
            if (kv.Value is not JsonObject server) continue;
            string transport = ReadString(server["type"]).Trim().ToLowerInvariant();
            if (transport != "local" && transport != "remote")
                transport = server.ContainsKey("url") ? "remote" : "local";
            var command = ReadCommand(server["command"]);
            var env = ReadPairs(server["environment"]);
            string url = ReadString(server["url"]);
            var headers = ReadPairs(server["headers"]);
            bool enabled = ReadBool(server["enabled"], true);
            list.Add(new McpServer(kv.Key, transport, command, env, url, headers, enabled, ExtensionsCatalog.ConfigFileName));
        }
        return list;
    }

    public IReadOnlyList<ExtensionPlugin> ReadPlugins()
    {
        var list = new List<ExtensionPlugin>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (_root.TryGetPropertyValue("plugin", out var pluginNode) && pluginNode is JsonArray arr)
        {
            foreach (var item in arr)
            {
                string name = ReadString(item).Trim();
                if (name.Length == 0 || !seen.Add(name)) continue;
                list.Add(new ExtensionPlugin(name, ExtensionsCatalog.ConfigFileName, true));
            }
        }
        foreach (string name in ReadDisabledPlugins())
        {
            if (seen.Add(name)) list.Add(new ExtensionPlugin(name, ExtensionsCatalog.ConfigFileName, false));
        }
        return list;
    }

    List<string> ReadDisabledPlugins()
    {
        var list = new List<string>();
        if (!_root.TryGetPropertyValue(ExtensionsCatalog.DisabledPluginsMetaKey, out var metaNode) || metaNode is not JsonObject meta) return list;
        if (!meta.TryGetPropertyValue("disabledPlugins", out var disabledNode) || disabledNode is not JsonArray arr) return list;
        foreach (var item in arr)
        {
            string name = ReadString(item).Trim();
            if (name.Length > 0 && !list.Contains(name, StringComparer.Ordinal)) list.Add(name);
        }
        return list;
    }

    // ---------------------------------------------------------------- json helpers

    static JsonObject? EnsureObject(JsonObject parent, string key, out string error)
    {
        error = string.Empty;
        if (parent.TryGetPropertyValue(key, out var existing) && existing is not null)
        {
            if (existing is JsonObject obj) return obj;
            error = "opencode.json 中的 " + key + " 不是 JSON 对象，无法修改";
            return null;
        }
        var created = new JsonObject();
        parent[key] = created;
        return created;
    }

    static JsonArray? EnsureArray(JsonObject parent, string key, out string error)
    {
        error = string.Empty;
        if (parent.TryGetPropertyValue(key, out var existing) && existing is not null)
        {
            if (existing is JsonArray arr) return arr;
            error = "opencode.json 中的 " + key + " 不是 JSON 数组，无法修改";
            return null;
        }
        var created = new JsonArray();
        parent[key] = created;
        return created;
    }

    // ---------------------------------------------------------------- MCP mutations

    public string AddOrUpdateMcpServer(McpServerDraft? draft)
    {
        string validation = ExtensionsCatalog.ValidateDraft(draft);
        if (validation.Length > 0) return validation;
        draft ??= new McpServerDraft(string.Empty, "local", Array.Empty<string>(), string.Empty, true);
        string name = draft.Name.Trim();
        string transport = draft.Transport.Trim().ToLowerInvariant();

        var mcp = EnsureObject(_root, "mcp", out string error);
        if (mcp is null) return error;
        if (!mcp.ContainsKey(name) && mcp.Count >= ExtensionsCatalog.MaxMcpServers)
            return "MCP 服务器数量已达上限（" + ExtensionsCatalog.MaxMcpServers + " 个）";

        var server = new JsonObject
        {
            ["type"] = transport,
        };
        if (transport == "local")
        {
            var cmd = new JsonArray();
            foreach (string arg in draft.Command) AddStringNode(cmd, arg);
            server["command"] = cmd;
            if (draft.Environment is { Count: > 0 } env)
            {
                var envObj = new JsonObject();
                foreach (var pair in env) envObj[pair.Key.Trim()] = pair.Value ?? string.Empty;
                server["environment"] = envObj;
            }
        }
        else
        {
            server["url"] = draft.Url.Trim();
            if (draft.Headers is { Count: > 0 } headers)
            {
                var headerObj = new JsonObject();
                foreach (var pair in headers) headerObj[pair.Key.Trim()] = pair.Value ?? string.Empty;
                server["headers"] = headerObj;
            }
        }
        server["enabled"] = draft.Enabled;
        mcp[name] = server;
        return string.Empty;
    }

    public string SetMcpEnabled(string name, bool enabled)
    {
        string key = (name ?? string.Empty).Trim();
        if (key.Length == 0) return "MCP 名称不能为空";
        if (!_root.TryGetPropertyValue("mcp", out var mcpNode) || mcpNode is not JsonObject mcp)
            return "未找到 MCP 服务器：" + key;
        if (!mcp.TryGetPropertyValue(key, out var serverNode) || serverNode is not JsonObject server)
            return "未找到 MCP 服务器：" + key;
        server["enabled"] = enabled;
        return string.Empty;
    }

    public string RemoveMcp(string name)
    {
        string key = (name ?? string.Empty).Trim();
        if (key.Length == 0) return "MCP 名称不能为空";
        if (!_root.TryGetPropertyValue("mcp", out var mcpNode) || mcpNode is not JsonObject mcp)
            return "未找到 MCP 服务器：" + key;
        if (!mcp.ContainsKey(key)) return "未找到 MCP 服务器：" + key;
        mcp.Remove(key);
        return string.Empty;
    }

    // ---------------------------------------------------------------- plugin mutations

    void WriteDisabledPlugins(List<string> disabled)
    {
        if (disabled.Count == 0)
        {
            if (_root.TryGetPropertyValue(ExtensionsCatalog.DisabledPluginsMetaKey, out var existing) && existing is JsonObject meta)
            {
                meta.Remove("disabledPlugins");
                if (meta.Count == 0) _root.Remove(ExtensionsCatalog.DisabledPluginsMetaKey);
            }
            return;
        }
        JsonObject? metaObj = null;
        if (_root.TryGetPropertyValue(ExtensionsCatalog.DisabledPluginsMetaKey, out var metaNode) && metaNode is JsonObject existingMeta)
            metaObj = existingMeta;
        else if (metaNode is not null)
            metaObj = null;
        if (metaObj is null)
        {
            metaObj = new JsonObject();
            _root[ExtensionsCatalog.DisabledPluginsMetaKey] = metaObj;
        }
        var arr = new JsonArray();
        foreach (string name in disabled) AddStringNode(arr, name);
        metaObj["disabledPlugins"] = arr;
    }

    static bool ContainsPluginName(JsonArray arr, string name)
    {
        foreach (var item in arr)
        {
            if (string.Equals(ReadString(item).Trim(), name, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    static void RemoveFromArray(JsonArray arr, string name)
    {
        for (int i = arr.Count - 1; i >= 0; i--)
        {
            if (string.Equals(ReadString(arr[i]).Trim(), name, StringComparison.Ordinal))
                arr.RemoveAt(i);
        }
    }

    public string AddPlugin(string? name)
    {
        string trimmed = (name ?? string.Empty).Trim();
        string validation = ExtensionsCatalog.ValidatePluginName(trimmed);
        if (validation.Length > 0) return validation;
        JsonArray? arr = null;
        if (_root.TryGetPropertyValue("plugin", out var existing) && existing is not null)
        {
            if (existing is not JsonArray existingArr) return "opencode.json 中的 plugin 不是 JSON 数组，无法修改";
            arr = existingArr;
        }
        if (arr is null)
        {
            arr = new JsonArray();
            _root["plugin"] = arr;
        }
        if (!ContainsPluginName(arr, trimmed))
        {
            int countable = 0;
            foreach (var item in arr)
                if (!string.IsNullOrWhiteSpace(ReadString(item))) countable++;
            if (countable >= ExtensionsCatalog.MaxPlugins)
                return "插件数量已达上限（" + ExtensionsCatalog.MaxPlugins + " 个）";
            AddStringNode(arr, trimmed);
        }
        var disabled = ReadDisabledPlugins();
        if (disabled.Remove(trimmed)) WriteDisabledPlugins(disabled);
        return string.Empty;
    }

    public string SetPluginEnabled(string? name, bool enabled)
    {
        string trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0) return "插件名不能为空";
        if (_root.TryGetPropertyValue("plugin", out var existing) && existing is not null && existing is not JsonArray)
        {
            if (enabled) return "opencode.json 中的 plugin 不是 JSON 数组，无法修改";
        }
        JsonArray? arr = null;
        if (_root.TryGetPropertyValue("plugin", out var pluginNode) && pluginNode is JsonArray pluginArr) arr = pluginArr;
        var disabled = ReadDisabledPlugins();
        bool inEnabled = arr is not null && ContainsPluginName(arr, trimmed);
        bool inDisabled = disabled.Contains(trimmed, StringComparer.Ordinal);
        if (!inEnabled && !inDisabled) return "未找到插件：" + trimmed;
        if (enabled)
        {
            if (!inEnabled)
            {
                if (arr is null)
                {
                    arr = new JsonArray();
                    _root["plugin"] = arr;
                }
                if (arr.Count >= ExtensionsCatalog.MaxPlugins)
                    return "插件数量已达上限（" + ExtensionsCatalog.MaxPlugins + " 个）";
                AddStringNode(arr, trimmed);
            }
            if (disabled.Remove(trimmed)) WriteDisabledPlugins(disabled);
        }
        else
        {
            if (arr is not null && inEnabled) RemoveFromArray(arr, trimmed);
            if (!inDisabled)
            {
                disabled.Add(trimmed);
                WriteDisabledPlugins(disabled);
            }
        }
        return string.Empty;
    }

    public string RemovePlugin(string? name)
    {
        string trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0) return "插件名不能为空";
        bool found = false;
        if (_root.TryGetPropertyValue("plugin", out var pluginNode) && pluginNode is JsonArray arr)
        {
            int before = arr.Count;
            RemoveFromArray(arr, trimmed);
            if (arr.Count != before) found = true;
            if (arr.Count == 0) _root.Remove("plugin");
        }
        var disabled = ReadDisabledPlugins();
        if (disabled.Remove(trimmed))
        {
            found = true;
            WriteDisabledPlugins(disabled);
        }
        if (!found) return "未找到插件：" + trimmed;
        return string.Empty;
    }
}
