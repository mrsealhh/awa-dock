using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace AwaDock.Core;

/// <summary>能力包类型：MCP 服务器、Skill / Command 文本、opencode 插件或组合包。</summary>
public enum CapabilityKind
{
    Mcp,
    Skill,
    Plugin,
    Bundle,
}

/// <summary>能力包中的一条 MCP 配置声明（与 opencode.json 的 mcp 条目对应）。</summary>
public sealed record CapabilityMcp(
    string Name,
    string Transport,
    IReadOnlyList<string> Command,
    IReadOnlyList<KeyValuePair<string, string>> Environment,
    string Url,
    IReadOnlyList<KeyValuePair<string, string>> Headers,
    bool Enabled)
{
    public McpServerDraft ToDraft() =>
        new(
            Name ?? string.Empty,
            string.IsNullOrWhiteSpace(Transport) ? "local" : Transport,
            Command ?? Array.Empty<string>(),
            Url ?? string.Empty,
            Enabled,
            Environment ?? Array.Empty<KeyValuePair<string, string>>(),
            Headers ?? Array.Empty<KeyValuePair<string, string>>());
}

/// <summary>
/// 能力包携带的一个工作区文件：要么内嵌 UTF-8 文本（Content 非空），要么从 HTTPS 地址下载（Url 非空）。
/// RelativePath 在规范化后始终是工作区相对路径（如 .opencode/skills/xxx/SKILL.md）。
/// </summary>
public sealed record CapabilityFile(
    string RelativePath,
    string? Content,
    string Url,
    string Sha256,
    long SizeBytes)
{
    public bool IsDownload => Content is null;
}

/// <summary>能力目录中的一个能力包（规范化后的不可变声明）。</summary>
public sealed record CapabilityPack(
    string Id,
    string Name,
    string Description,
    CapabilityKind Kind,
    string Version,
    string Author,
    string Homepage,
    IReadOnlyList<string> Tags,
    long SizeBytes,
    string Sha256,
    IReadOnlyList<CapabilityFile> Files,
    CapabilityMcp? Mcp,
    string Plugin);

/// <summary>能力目录文档。</summary>
public sealed record CapabilityCatalog(
    string Version,
    string Name,
    string GeneratedAt,
    IReadOnlyList<CapabilityPack> Packs);

/// <summary>某个能力包相对于已安装清单的安装状态。</summary>
public enum CapabilityInstallStatus
{
    NotInstalled,
    Installed,
    UpdateAvailable,
}

/// <summary>已安装到工作区的能力记录（持久化在 .awadock/capabilities.json）。</summary>
public sealed record InstalledCapability(
    string Id,
    string Version,
    string Name,
    CapabilityKind Kind,
    string InstalledAt,
    IReadOnlyList<string> Files,
    string McpName,
    string PluginName,
    CapabilityMcp? Mcp)
{
    /// <summary>安装时能力目录的文档版本，用于目录版本更新提示。</summary>
    public string CatalogVersion { get; init; } = string.Empty;
}

/// <summary>安装计划中的目标文件（下载文件已解析出绝对 HTTPS 地址）。</summary>
public sealed record CapabilityPlannedFile(
    string RelativePath,
    string? Content,
    string DownloadUrl,
    string Sha256,
    long SizeBytes)
{
    public bool IsDownload => Content is null;
}

/// <summary>安装前计算出的纯计划：目标文件、MCP / 插件声明与总大小。</summary>
public sealed record CapabilityInstallPlan(
    string PackId,
    string PackName,
    string Version,
    CapabilityKind Kind,
    IReadOnlyList<CapabilityPlannedFile> Files,
    CapabilityMcp? Mcp,
    string PluginName,
    long TotalBytes);

/// <summary>卸载计划：只包含已安装清单记录过的路径与配置名称。</summary>
public sealed record CapabilityUninstallPlan(
    string PackId,
    string PackName,
    IReadOnlyList<string> Files,
    string McpName,
    string PluginName,
    CapabilityMcp? Mcp);

/// <summary>
/// 能力库纯逻辑：目录解析校验、搜索过滤、安全安装 / 卸载计划、opencode.json 与安装清单读写。
/// 不依赖 UI / 网络 / 进程，NativeAOT 友好。
/// </summary>
public static class CapabilityLibrary
{
    public const int MaxCatalogBytes = 1024 * 1024;
    public const int MaxPacks = 200;
    public const int MaxPackBytes = 2 * 1024 * 1024;
    public const long MaxTotalPackBytes = 10L * 1024 * 1024;
    public const int MaxPackFiles = 16;
    public const int MaxFileBytes = 1024 * 1024;
    public const int MaxManifestBytes = 512 * 1024;
    public const int MaxIdLength = 64;
    public const int MaxNameLength = 80;
    public const int MaxVersionLength = 32;
    public const int MaxDescriptionChars = 400;
    public const int MaxAuthorChars = 64;
    public const int MaxHomepageLength = 300;
    public const int MaxTags = 8;
    public const int MaxTagLength = 24;
    public const int MaxUrlLength = 2048;
    public const int MaxPathLength = 220;
    public const int MaxPathDepth = 6;
    public const string ManifestRelativePath = ".awadock/capabilities.json";
    public const int ManifestVersion = 1;

    static readonly UTF8Encoding Utf8NoBom = new(false);
    static readonly UTF8Encoding Utf8Strict = new(false, true);

    static readonly Lazy<CapabilityCatalog> BuiltInCatalogLazy = new(CreateBuiltInCatalog, LazyThreadSafetyMode.ExecutionAndPublication);
    static readonly Lazy<CapabilityCatalog> DemoCatalogLazy = new(CreateDemoCatalog, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>离线内置目录：留空目录地址时使用，不访问网络即可安装 MCP / Skill / 插件示例。</summary>
    public static CapabilityCatalog BuiltInCatalog => BuiltInCatalogLazy.Value;

    /// <summary>演示宿主使用的目录：内置包 + 一个用于验证失败提示的故障演练包。</summary>
    public static CapabilityCatalog DemoCatalog => DemoCatalogLazy.Value;

    // ---------------------------------------------------------------- labels / small helpers

    public static string KindText(CapabilityKind kind) => kind switch
    {
        CapabilityKind.Mcp => "mcp",
        CapabilityKind.Skill => "skill",
        CapabilityKind.Plugin => "plugin",
        _ => "bundle",
    };

    public static string KindLabel(CapabilityKind kind) => kind switch
    {
        CapabilityKind.Mcp => "MCP",
        CapabilityKind.Skill => "技能",
        CapabilityKind.Plugin => "插件",
        _ => "组合包",
    };

    public static string StatusLabel(CapabilityInstallStatus status) => status switch
    {
        CapabilityInstallStatus.Installed => "已安装",
        CapabilityInstallStatus.UpdateAvailable => "可更新",
        _ => "未安装",
    };

    public static bool TryParseKind(string? raw, out CapabilityKind kind)
    {
        switch ((raw ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "mcp":
                kind = CapabilityKind.Mcp;
                return true;
            case "skill":
                kind = CapabilityKind.Skill;
                return true;
            case "plugin":
                kind = CapabilityKind.Plugin;
                return true;
            case "bundle":
                kind = CapabilityKind.Bundle;
                return true;
            default:
                kind = CapabilityKind.Bundle;
                return false;
        }
    }

    public static string NormalizeKindFilter(string? filter)
    {
        string f = (filter ?? string.Empty).Trim().ToLowerInvariant();
        return f is "mcp" or "skill" or "plugin" or "bundle" ? f : "all";
    }

    /// <summary>清洗单行文本：折叠空白为空格、移除控制字符，并按字符上限截断（含省略号）。</summary>
    public static string SanitizeText(string? value, int maxChars)
    {
        if (string.IsNullOrEmpty(value) || maxChars <= 0) return string.Empty;
        var sb = new StringBuilder(Math.Min(value.Length, maxChars + 8));
        bool pendingSpace = false;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsControl(c) || char.IsWhiteSpace(c))
            {
                if (sb.Length > 0) pendingSpace = true;
                continue;
            }
            if (pendingSpace)
            {
                sb.Append(' ');
                pendingSpace = false;
            }
            sb.Append(c);
            if (sb.Length > maxChars) break;
        }
        string s = sb.ToString().Trim();
        if (s.Length <= maxChars) return s;
        if (maxChars == 1) return "…";
        return s[..(maxChars - 1)].TrimEnd() + "…";
    }

    public static string ClipText(string? value, int maxChars)
    {
        string s = value ?? string.Empty;
        if (maxChars <= 0) return string.Empty;
        if (s.Length <= maxChars) return s;
        if (maxChars == 1) return "…";
        return s[..(maxChars - 1)].TrimEnd() + "…";
    }

    static bool HasControl(string? value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        for (int i = 0; i < value.Length; i++)
            if (char.IsControl(value[i])) return true;
        return false;
    }

    static bool IsHex64(string? value)
    {
        string s = (value ?? string.Empty).Trim();
        if (s.Length != 64) return false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!ok) return false;
        }
        return true;
    }

    static string ValidateId(string? raw)
    {
        string s = (raw ?? string.Empty).Trim();
        if (s.Length == 0) return "能力包 id 不能为空";
        if (s.Length > MaxIdLength) return "能力包 id 不能超过 " + MaxIdLength + " 个字符";
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.';
            if (!ok) return "能力包 id 只能包含小写字母、数字与 - _ .";
        }
        if (!((s[0] >= 'a' && s[0] <= 'z') || (s[0] >= '0' && s[0] <= '9')))
            return "能力包 id 必须以小写字母或数字开头";
        if (s.Contains("..", StringComparison.Ordinal)) return "能力包 id 不能包含连续的点";
        return string.Empty;
    }

    static string ValidateVersion(string? raw)
    {
        string s = (raw ?? string.Empty).Trim();
        if (s.Length == 0) return "版本号不能为空";
        if (s.Length > MaxVersionLength) return "版本号不能超过 " + MaxVersionLength + " 个字符";
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '.' || c == '-' || c == '_' || c == '+';
            if (!ok) return "版本号只能包含字母、数字与 . - _ +";
        }
        return string.Empty;
    }

    public static string ValidateCatalogUrl(string? url)
    {
        string s = (url ?? string.Empty).Trim();
        if (s.Length == 0) return "能力目录地址不能为空";
        if (s.Length > MaxUrlLength) return "能力目录地址过长";
        if (HasControl(s) || s.Any(char.IsWhiteSpace)) return "能力目录地址不能包含空白或控制字符";
        if (!Uri.TryCreate(s, UriKind.Absolute, out var uri)) return "能力目录地址不是合法 URL";
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return "能力目录地址仅支持 HTTPS";
        if (string.IsNullOrWhiteSpace(uri.Host)) return "能力目录地址缺少主机名";
        if (!string.IsNullOrEmpty(uri.UserInfo)) return "能力目录地址不能包含用户名或密码";
        return string.Empty;
    }

    static string ValidateHomepage(string? url)
    {
        string s = (url ?? string.Empty).Trim();
        if (s.Length == 0) return string.Empty;
        if (s.Length > MaxHomepageLength) return "homepage 地址过长";
        if (HasControl(s) || s.Any(char.IsWhiteSpace)) return "homepage 不能包含空白或控制字符";
        if (!Uri.TryCreate(s, UriKind.Absolute, out var uri)) return "homepage 不是合法 URL";
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            return "homepage 仅支持 http 或 https";
        if (string.IsNullOrWhiteSpace(uri.Host)) return "homepage 缺少主机名";
        return string.Empty;
    }

    /// <summary>
    /// 校验并解析下载地址：绝对地址仅允许 HTTPS；相对地址需无穿越且依赖目录 HTTPS 地址解析。
    /// </summary>
    public static string ValidateDownloadUrl(string? url, string? catalogBaseUrl, out string resolved)
    {
        resolved = string.Empty;
        string s = (url ?? string.Empty).Trim();
        if (s.Length == 0) return "下载地址不能为空";
        if (s.Length > MaxUrlLength) return "下载地址过长";
        if (HasControl(s) || s.Any(char.IsWhiteSpace)) return "下载地址不能包含空白或控制字符";

        if (s.StartsWith("//", StringComparison.Ordinal)) return "下载地址不支持协议相对 URL";
        if (s.StartsWith("/", StringComparison.Ordinal) || s.StartsWith("\\", StringComparison.Ordinal))
            return "下载地址仅支持 HTTPS 地址或相对路径";
        if (s.Contains('\\')) return "下载地址不能包含反斜杠";

        int schemeSep = s.IndexOf(':');
        int firstSlash = s.IndexOf('/');
        bool hasScheme = schemeSep > 0 && (firstSlash < 0 || schemeSep < firstSlash);
        if (hasScheme)
        {
            if (!Uri.TryCreate(s, UriKind.Absolute, out var abs)) return "下载地址不是合法 URL";
            if (!string.Equals(abs.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return "下载地址仅支持 HTTPS";
            if (string.IsNullOrWhiteSpace(abs.Host)) return "下载地址缺少主机名";
            if (!string.IsNullOrEmpty(abs.UserInfo)) return "下载地址不能包含用户名或密码";
            resolved = s;
            return string.Empty;
        }

        string pathPart = s;
        int cut = pathPart.IndexOfAny(['?', '#']);
        if (cut >= 0) pathPart = pathPart[..cut];
        if (pathPart.Length == 0) return "下载地址不是合法相对路径";
        foreach (string seg in pathPart.Split('/'))
        {
            if (seg.Length == 0 || seg == "." || seg == "..") return "下载地址不能包含空段或 .. 穿越";
            if (HasControl(seg)) return "下载地址不能包含控制字符";
        }

        string baseUrl = (catalogBaseUrl ?? string.Empty).Trim();
        if (baseUrl.Length == 0)
        {
            resolved = s;
            return string.Empty;
        }
        string baseError = ValidateCatalogUrl(baseUrl);
        if (baseError.Length > 0) return "能力目录地址无效：" + baseError;
        if (!Uri.TryCreate(new Uri(baseUrl, UriKind.Absolute), s, out var combined))
            return "下载地址不是合法 URL";
        if (!string.Equals(combined.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return "下载地址仅支持 HTTPS";
        if (string.IsNullOrWhiteSpace(combined.Host)) return "下载地址缺少主机名";
        if (!string.IsNullOrEmpty(combined.UserInfo)) return "下载地址不能包含用户名或密码";
        resolved = combined.AbsoluteUri;
        return string.Empty;
    }

    static bool IsWindowsReservedName(string segment)
    {
        string name = segment;
        int dot = name.IndexOf('.');
        if (dot >= 0) name = name[..dot];
        name = name.TrimEnd(' ');
        if (name.Length == 0) return false;
        string upper = name.ToUpperInvariant();
        if (upper is "CON" or "PRN" or "AUX" or "NUL") return true;
        if (upper.Length == 4 && (upper.StartsWith("COM", StringComparison.Ordinal) || upper.StartsWith("LPT", StringComparison.Ordinal)))
        {
            char d = upper[3];
            return d >= '1' && d <= '9';
        }
        return false;
    }

    /// <summary>
    /// 校验并规范化目标文件路径：只允许 .opencode/skills 或 .opencode/commands 下的相对路径，
    /// 拒绝绝对路径、.. 穿越、Windows 保留名、控制字符与忽略目录。
    /// </summary>
    public static bool TryNormalizeTargetPath(string? rawPath, out string normalized, out string error)
    {
        normalized = string.Empty;
        error = string.Empty;
        string raw = (rawPath ?? string.Empty).Trim();
        if (raw.Length == 0)
        {
            error = "文件路径不能为空";
            return false;
        }
        if (raw.Length > MaxPathLength)
        {
            error = "文件路径过长";
            return false;
        }
        if (raw.IndexOf('\0') >= 0 || HasControl(raw))
        {
            error = "文件路径不能包含控制字符";
            return false;
        }
        string rel = raw.Replace('\\', '/');
        if (rel.StartsWith("/", StringComparison.Ordinal) || (rel.Length >= 2 && rel[1] == ':'))
        {
            error = "文件路径必须是工作区内的相对路径";
            return false;
        }
        string[] segs = rel.Split('/');
        if (segs.Length > MaxPathDepth)
        {
            error = "文件路径层级过深";
            return false;
        }
        foreach (string seg in segs)
        {
            if (seg.Length == 0)
            {
                error = "文件路径不能包含空段";
                return false;
            }
            if (seg == "." || seg == "..")
            {
                error = "文件路径不能包含 . 或 .. 穿越";
                return false;
            }
            if (seg.Length > 100)
            {
                error = "文件路径的单个片段过长";
                return false;
            }
            if (seg.EndsWith('.') || seg.EndsWith(' '))
            {
                error = "文件路径片段不能以点或空格结尾";
                return false;
            }
            for (int i = 0; i < seg.Length; i++)
            {
                char c = seg[i];
                if (c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|')
                {
                    error = "文件路径包含非法字符";
                    return false;
                }
            }
            if (IsWindowsReservedName(seg))
            {
                error = "文件路径包含系统保留名称：" + seg;
                return false;
            }
            if (WorkspaceFiles.IsIgnoredDirectory(seg))
            {
                error = "不允许写入被忽略的目录：" + seg;
                return false;
            }
        }

        string first = segs[0];
        if (string.Equals(first, "skills", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(first, "commands", StringComparison.OrdinalIgnoreCase))
        {
            rel = ".opencode/" + rel;
            segs = rel.Split('/');
        }
        if (segs.Length < 3 ||
            !string.Equals(segs[0], ".opencode", StringComparison.OrdinalIgnoreCase) ||
            (!string.Equals(segs[1], "skills", StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(segs[1], "commands", StringComparison.OrdinalIgnoreCase)))
        {
            error = "文件路径必须位于 .opencode/skills 或 .opencode/commands 目录下";
            return false;
        }
        if (string.Equals(segs[1], "skills", StringComparison.OrdinalIgnoreCase) && segs.Length < 4)
        {
            error = "Skill 文件路径必须位于 .opencode/skills/<name>/ 目录下";
            return false;
        }
        string root = string.Equals(segs[1], "skills", StringComparison.OrdinalIgnoreCase) ? "skills" : "commands";
        var rest = new string[segs.Length - 2];
        Array.Copy(segs, 2, rest, 0, rest.Length);
        normalized = ".opencode/" + root + "/" + string.Join("/", rest);
        return true;
    }

    static bool IsSkillMarkdownPath(string normalizedPath)
    {
        if (!normalizedPath.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) return false;
        return normalizedPath.StartsWith(".opencode/skills/", StringComparison.Ordinal) ||
               normalizedPath.StartsWith(".opencode/commands/", StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- pack normalization

    /// <summary>校验并规范化一个能力包（解析目录后的二次校验，也供宿主校验外部传入的包）。</summary>
    public static bool TryNormalizePack(
        CapabilityPack? raw,
        string? catalogBaseUrl,
        out CapabilityPack? normalized,
        out string error)
    {
        normalized = null;
        error = string.Empty;
        if (raw is null)
        {
            error = "能力包不能为空";
            return false;
        }
        string id = (raw.Id ?? string.Empty).Trim();
        string idError = ValidateId(id);
        if (idError.Length > 0)
        {
            error = idError;
            return false;
        }
        string ctx = "能力包 " + id;
        string name = SanitizeText(raw.Name, MaxNameLength);
        if (name.Length == 0)
        {
            error = ctx + " 缺少名称";
            return false;
        }
        if (!Enum.IsDefined(typeof(CapabilityKind), raw.Kind))
        {
            error = ctx + " 的 kind 不支持";
            return false;
        }
        string version = (raw.Version ?? string.Empty).Trim();
        if (version.Length == 0) version = "1.0.0";
        string versionError = ValidateVersion(version);
        if (versionError.Length > 0)
        {
            error = ctx + "：" + versionError;
            return false;
        }
        string description = SanitizeText(raw.Description, MaxDescriptionChars);
        string author = SanitizeText(raw.Author, MaxAuthorChars);
        string homepage = (raw.Homepage ?? string.Empty).Trim();
        string homepageError = ValidateHomepage(homepage);
        if (homepageError.Length > 0)
        {
            error = ctx + "：" + homepageError;
            return false;
        }

        var tags = new List<string>();
        if (raw.Tags is not null)
        {
            foreach (string? tagRaw in raw.Tags)
            {
                if (tags.Count >= MaxTags) break;
                string tag = SanitizeText(tagRaw, MaxTagLength).Trim().ToLowerInvariant();
                if (tag.Length == 0) continue;
                bool dup = false;
                for (int i = 0; i < tags.Count; i++)
                {
                    if (string.Equals(tags[i], tag, StringComparison.OrdinalIgnoreCase))
                    {
                        dup = true;
                        break;
                    }
                }
                if (!dup) tags.Add(tag);
            }
        }

        string topSha = (raw.Sha256 ?? string.Empty).Trim();
        if (topSha.Length > 0)
        {
            if (!IsHex64(topSha))
            {
                error = ctx + " 的 sha256 必须是 64 位十六进制";
                return false;
            }
            topSha = topSha.ToLowerInvariant();
        }

        if (raw.SizeBytes < 0 || raw.SizeBytes > MaxPackBytes)
        {
            error = ctx + " 的 sizeBytes 超过单包 " + WorkspaceFiles.FormatSize(MaxPackBytes) + " 上限";
            return false;
        }

        var rawFiles = raw.Files ?? Array.Empty<CapabilityFile>();
        if (rawFiles.Count > MaxPackFiles)
        {
            error = ctx + " 的文件数量超过上限（最多 " + MaxPackFiles + " 个）";
            return false;
        }
        var files = new List<CapabilityFile>(rawFiles.Count);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long computedBytes = 0;
        foreach (var rf in rawFiles)
        {
            if (rf is null)
            {
                error = ctx + " 包含空文件条目";
                return false;
            }
            if (!TryNormalizeTargetPath(rf.RelativePath, out string rel, out string pathError))
            {
                error = ctx + " 的文件路径无效：" + pathError;
                return false;
            }
            if (!seenPaths.Add(rel))
            {
                error = ctx + " 包含重复文件路径：" + rel;
                return false;
            }
            if (rf.Content is not null)
            {
                string content = rf.Content;
                if (content.Length == 0)
                {
                    error = ctx + " 的文件 " + rel + " 内容为空";
                    return false;
                }
                if (content.IndexOf('\0') >= 0)
                {
                    error = ctx + " 的文件 " + rel + " 包含空字符";
                    return false;
                }
                byte[] bytes;
                try
                {
                    bytes = Utf8NoBom.GetBytes(content);
                }
                catch
                {
                    error = ctx + " 的文件 " + rel + " 不是合法文本";
                    return false;
                }
                if (bytes.Length > MaxFileBytes)
                {
                    error = ctx + " 的文件 " + rel + " 超过 " + WorkspaceFiles.FormatSize(MaxFileBytes) + " 上限";
                    return false;
                }
                string computedSha = UpdateLogic.ComputeSha256(bytes);
                string declaredSha = (rf.Sha256 ?? string.Empty).Trim();
                if (declaredSha.Length > 0)
                {
                    if (!IsHex64(declaredSha))
                    {
                        error = ctx + " 的文件 " + rel + " sha256 必须是 64 位十六进制";
                        return false;
                    }
                    if (!string.Equals(declaredSha, computedSha, StringComparison.OrdinalIgnoreCase))
                    {
                        error = ctx + " 的文件 " + rel + " 的 sha256 与内容不匹配";
                        return false;
                    }
                }
                computedBytes += bytes.Length;
                files.Add(new CapabilityFile(rel, content, string.Empty, computedSha, bytes.Length));
            }
            else
            {
                string url = (rf.Url ?? string.Empty).Trim();
                if (url.Length == 0)
                {
                    error = ctx + " 的文件 " + rel + " 需要提供 content 或 url";
                    return false;
                }
                string urlError = ValidateDownloadUrl(url, catalogBaseUrl, out string resolved);
                if (urlError.Length > 0)
                {
                    error = ctx + " 的文件 " + rel + "：" + urlError;
                    return false;
                }
                string fileSha = (rf.Sha256 ?? string.Empty).Trim();
                if (fileSha.Length == 0 && rawFiles.Count == 1 && topSha.Length > 0) fileSha = topSha;
                if (fileSha.Length == 0)
                {
                    error = ctx + " 的下载文件 " + rel + " 缺少 sha256";
                    return false;
                }
                if (!IsHex64(fileSha))
                {
                    error = ctx + " 的下载文件 " + rel + " sha256 必须是 64 位十六进制";
                    return false;
                }
                long declaredSize = rf.SizeBytes;
                if (declaredSize < 0)
                {
                    error = ctx + " 的下载文件 " + rel + " sizeBytes 不能为负数";
                    return false;
                }
                if (declaredSize > MaxFileBytes)
                {
                    error = ctx + " 的下载文件 " + rel + " 超过 " + WorkspaceFiles.FormatSize(MaxFileBytes) + " 上限";
                    return false;
                }
                computedBytes += declaredSize;
                files.Add(new CapabilityFile(rel, null, resolved, fileSha.ToLowerInvariant(), declaredSize));
            }
        }
        if (computedBytes > MaxPackBytes)
        {
            error = ctx + " 的总大小超过单包 " + WorkspaceFiles.FormatSize(MaxPackBytes) + " 上限";
            return false;
        }

        CapabilityMcp? mcp = null;
        if (raw.Mcp is not null)
        {
            string mcpName = (raw.Mcp.Name ?? string.Empty).Trim();
            if (mcpName.Length == 0) mcpName = id;
            string transport = (raw.Mcp.Transport ?? string.Empty).Trim().ToLowerInvariant();
            string url = (raw.Mcp.Url ?? string.Empty).Trim();
            if (transport.Length == 0) transport = url.Length > 0 ? "remote" : "local";
            if (transport is not ("local" or "remote"))
            {
                error = ctx + " 的 MCP 传输类型必须是 local 或 remote";
                return false;
            }
            var command = new List<string>();
            if (raw.Mcp.Command is not null)
            {
                foreach (string? arg in raw.Mcp.Command)
                {
                    if (arg is null)
                    {
                        error = ctx + " 的 MCP 命令参数无效";
                        return false;
                    }
                    command.Add(arg);
                }
            }
            var env = CopyPairs(raw.Mcp.Environment, out bool envBad);
            if (envBad)
            {
                error = ctx + " 的 MCP 环境变量无效";
                return false;
            }
            var headers = CopyPairs(raw.Mcp.Headers, out bool headerBad);
            if (headerBad)
            {
                error = ctx + " 的 MCP 请求头无效";
                return false;
            }
            mcp = new CapabilityMcp(mcpName, transport, command, env, url, headers, raw.Mcp.Enabled);
            string draftError = ExtensionsCatalog.ValidateDraft(mcp.ToDraft());
            if (draftError.Length > 0)
            {
                error = ctx + " 的 MCP 配置无效：" + draftError;
                return false;
            }
        }
        if (raw.Kind == CapabilityKind.Mcp && mcp is null)
        {
            error = ctx + " 是 mcp 类型，但缺少 mcp 配置";
            return false;
        }

        string plugin = (raw.Plugin ?? string.Empty).Trim();
        if (plugin.Length > 0)
        {
            string pluginError = ExtensionsCatalog.ValidatePluginName(plugin);
            if (pluginError.Length > 0)
            {
                error = ctx + " 的插件名无效：" + pluginError;
                return false;
            }
        }
        if (raw.Kind == CapabilityKind.Plugin && plugin.Length == 0)
        {
            error = ctx + " 是 plugin 类型，但缺少 plugin 插件名";
            return false;
        }
        if (raw.Kind == CapabilityKind.Skill)
        {
            if (files.Count == 0)
            {
                error = ctx + " 是 skill 类型，但缺少技能文件";
                return false;
            }
            foreach (var f in files)
            {
                if (!IsSkillMarkdownPath(f.RelativePath))
                {
                    error = ctx + " 的文件 " + f.RelativePath + " 必须是 .opencode/skills 或 .opencode/commands 下的 Markdown 文件";
                    return false;
                }
            }
        }
        if (files.Count == 0 && mcp is null && plugin.Length == 0)
        {
            error = ctx + " 没有任何安装内容（需要 files / mcp / plugin 至少一项）";
            return false;
        }

        string packSha = topSha;
        if (packSha.Length == 0) packSha = ComputePackDigest(files, mcp, plugin);
        long totalBytes = Math.Max(computedBytes, raw.SizeBytes);
        normalized = new CapabilityPack(
            id,
            name,
            description,
            raw.Kind,
            version,
            author,
            homepage,
            tags,
            totalBytes,
            packSha,
            files,
            mcp,
            plugin);
        return true;
    }

    static List<KeyValuePair<string, string>> CopyPairs(IReadOnlyList<KeyValuePair<string, string>>? pairs, out bool bad)
    {
        bad = false;
        var list = new List<KeyValuePair<string, string>>();
        if (pairs is null) return list;
        foreach (var pair in pairs)
        {
            if (pair.Key is null)
            {
                bad = true;
                return list;
            }
            list.Add(new KeyValuePair<string, string>(pair.Key, pair.Value ?? string.Empty));
        }
        return list;
    }

    static string ComputePackDigest(IReadOnlyList<CapabilityFile> files, CapabilityMcp? mcp, string plugin)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < files.Count; i++)
        {
            var f = files[i];
            sb.Append(f.RelativePath).Append('\n').Append(f.Sha256).Append('\n');
        }
        if (mcp is not null)
        {
            sb.Append("mcp:").Append(mcp.Name).Append('\n').Append(mcp.Transport).Append('\n').Append(mcp.Url).Append('\n');
            sb.Append(string.Join("\u001f", mcp.Command)).Append('\n');
            sb.Append(mcp.Enabled ? "1" : "0").Append('\n');
        }
        if (plugin.Length > 0) sb.Append("plugin:").Append(plugin).Append('\n');
        return UpdateLogic.ComputeSha256(Utf8NoBom.GetBytes(sb.ToString()));
    }

    // ---------------------------------------------------------------- catalog parsing

    static bool TryReadString(JsonElement obj, string name, bool required, string context, out string value, out string error)
    {
        value = string.Empty;
        error = string.Empty;
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null)
        {
            if (required)
            {
                error = context + " 缺少 " + name;
                return false;
            }
            return true;
        }
        if (el.ValueKind != JsonValueKind.String)
        {
            error = context + " 的 " + name + " 必须是字符串";
            return false;
        }
        value = el.GetString() ?? string.Empty;
        return true;
    }

    static bool TryReadBool(JsonElement obj, string name, bool fallback, string context, out bool value, out string error)
    {
        value = fallback;
        error = string.Empty;
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null) return true;
        if (el.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            error = context + " 的 " + name + " 必须是布尔值";
            return false;
        }
        value = el.GetBoolean();
        return true;
    }

    static bool TryReadLong(JsonElement obj, string name, string context, out long value, out string error)
    {
        value = 0;
        error = string.Empty;
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null) return true;
        if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt64(out value))
        {
            error = context + " 的 " + name + " 必须是非负整数";
            return false;
        }
        return true;
    }

    static bool TryReadPairs(JsonElement obj, string name, string context, out List<KeyValuePair<string, string>> pairs, out string error)
    {
        pairs = new List<KeyValuePair<string, string>>();
        error = string.Empty;
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind == JsonValueKind.Null) return true;
        if (el.ValueKind != JsonValueKind.Object)
        {
            error = context + " 的 " + name + " 必须是键值对象";
            return false;
        }
        foreach (var prop in el.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.String)
            {
                error = context + " 的 " + name + "." + prop.Name + " 必须是字符串";
                return false;
            }
            pairs.Add(new KeyValuePair<string, string>(prop.Name, prop.Value.GetString() ?? string.Empty));
        }
        return true;
    }

    static bool TryReadCommand(JsonElement obj, string context, out List<string> command, out string error)
    {
        command = new List<string>();
        error = string.Empty;
        if (!obj.TryGetProperty("command", out var el) || el.ValueKind == JsonValueKind.Null) return true;
        if (el.ValueKind == JsonValueKind.String)
        {
            string line = el.GetString() ?? string.Empty;
            foreach (string part in ExtensionsCatalog.SplitCommandLine(line)) command.Add(part);
            return true;
        }
        if (el.ValueKind != JsonValueKind.Array)
        {
            error = context + " 的 command 必须是字符串数组";
            return false;
        }
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                error = context + " 的 command 参数必须是字符串";
                return false;
            }
            command.Add(item.GetString() ?? string.Empty);
        }
        return true;
    }

    static bool TryParseMcpElement(JsonElement el, string defaultName, string context, out CapabilityMcp? mcp, out string error)
    {
        mcp = null;
        error = string.Empty;
        if (el.ValueKind != JsonValueKind.Object)
        {
            error = context + " 的 mcp 必须是 JSON 对象";
            return false;
        }
        bool hasName = TryReadString(el, "name", false, context + ".mcp", out string name, out error);
        if (!hasName) return false;
        string transport = string.Empty;
        if (el.TryGetProperty("transport", out var trEl) && trEl.ValueKind != JsonValueKind.Null)
        {
            if (trEl.ValueKind != JsonValueKind.String)
            {
                error = context + ".mcp 的 transport 必须是字符串";
                return false;
            }
            transport = trEl.GetString() ?? string.Empty;
        }
        else if (el.TryGetProperty("type", out var typeEl) && typeEl.ValueKind != JsonValueKind.Null)
        {
            if (typeEl.ValueKind != JsonValueKind.String)
            {
                error = context + ".mcp 的 type 必须是字符串";
                return false;
            }
            transport = typeEl.GetString() ?? string.Empty;
        }
        if (!TryReadString(el, "url", false, context + ".mcp", out string url, out error)) return false;
        if (!TryReadCommand(el, context + ".mcp", out var command, out error)) return false;
        var env = new List<KeyValuePair<string, string>>();
        if (el.TryGetProperty("environment", out _))
        {
            if (!TryReadPairs(el, "environment", context + ".mcp", out env, out error)) return false;
        }
        else if (!TryReadPairs(el, "env", context + ".mcp", out env, out error))
        {
            return false;
        }
        var headers = new List<KeyValuePair<string, string>>();
        if (!TryReadPairs(el, "headers", context + ".mcp", out headers, out error)) return false;
        if (!TryReadBool(el, "enabled", true, context + ".mcp", out bool enabled, out error)) return false;
        if (string.IsNullOrWhiteSpace(name)) name = defaultName;
        mcp = new CapabilityMcp(name.Trim(), transport.Trim().ToLowerInvariant(), command, env, url.Trim(), headers, enabled);
        return true;
    }

    static bool TryParseFileElement(JsonElement el, string context, int index, out CapabilityFile? file, out string error)
    {
        file = null;
        error = string.Empty;
        string fctx = context + ".files[" + index + "]";
        if (el.ValueKind != JsonValueKind.Object)
        {
            error = fctx + " 必须是 JSON 对象";
            return false;
        }
        if (!TryReadString(el, "path", true, fctx, out string path, out error)) return false;
        if (!TryReadString(el, "url", false, fctx, out string url, out error)) return false;
        if (!TryReadString(el, "sha256", false, fctx, out string sha, out error)) return false;
        if (!TryReadLong(el, "sizeBytes", fctx, out long size, out error)) return false;
        bool hasContent = el.TryGetProperty("content", out var contentEl) && contentEl.ValueKind != JsonValueKind.Null;
        string? content = null;
        if (hasContent)
        {
            if (contentEl.ValueKind != JsonValueKind.String)
            {
                error = fctx + " 的 content 必须是字符串";
                return false;
            }
            content = contentEl.GetString() ?? string.Empty;
        }
        if (hasContent && url.Trim().Length > 0)
        {
            error = fctx + " 不能同时提供 content 与 url";
            return false;
        }
        if (!hasContent && url.Trim().Length == 0)
        {
            error = fctx + " 需要提供 content 或 url";
            return false;
        }
        if (size < 0)
        {
            error = fctx + " 的 sizeBytes 不能为负数";
            return false;
        }
        file = new CapabilityFile(path, content, url.Trim(), sha.Trim(), size);
        return true;
    }

    static bool TryParsePackElement(JsonElement el, int index, string? catalogBaseUrl, out CapabilityPack? pack, out string error)
    {
        pack = null;
        error = string.Empty;
        string idxCtx = "packs[" + index + "]";
        if (el.ValueKind != JsonValueKind.Object)
        {
            error = idxCtx + " 必须是 JSON 对象";
            return false;
        }
        if (!TryReadString(el, "id", true, idxCtx, out string idRaw, out error)) return false;
        string id = idRaw.Trim();
        string idError = ValidateId(id);
        if (idError.Length > 0)
        {
            error = idxCtx + "：" + idError;
            return false;
        }
        string ctx = "能力包 " + id;
        if (!TryReadString(el, "name", true, ctx, out string name, out error)) return false;
        if (!TryReadString(el, "kind", true, ctx, out string kindRaw, out error)) return false;
        if (!TryParseKind(kindRaw, out var kind))
        {
            error = ctx + " 的 kind 不支持：" + SanitizeText(kindRaw, 24) + "（可选 mcp / skill / plugin / bundle）";
            return false;
        }
        if (!TryReadString(el, "description", false, ctx, out string description, out error)) return false;
        if (!TryReadString(el, "version", false, ctx, out string version, out error)) return false;
        if (!TryReadString(el, "author", false, ctx, out string author, out error)) return false;
        if (!TryReadString(el, "homepage", false, ctx, out string homepage, out error)) return false;
        if (!TryReadString(el, "sha256", false, ctx, out string sha, out error)) return false;
        if (!TryReadString(el, "plugin", false, ctx, out string plugin, out error)) return false;
        if (!TryReadLong(el, "sizeBytes", ctx, out long sizeBytes, out error)) return false;

        var tags = new List<string>();
        if (el.TryGetProperty("tags", out var tagsEl) && tagsEl.ValueKind != JsonValueKind.Null)
        {
            if (tagsEl.ValueKind != JsonValueKind.Array)
            {
                error = ctx + " 的 tags 必须是字符串数组";
                return false;
            }
            foreach (var tagEl in tagsEl.EnumerateArray())
            {
                if (tagEl.ValueKind != JsonValueKind.String)
                {
                    error = ctx + " 的 tags 必须是字符串数组";
                    return false;
                }
                tags.Add(tagEl.GetString() ?? string.Empty);
            }
        }

        var files = new List<CapabilityFile>();
        if (el.TryGetProperty("files", out var filesEl) && filesEl.ValueKind != JsonValueKind.Null)
        {
            if (filesEl.ValueKind != JsonValueKind.Array)
            {
                error = ctx + " 的 files 必须是数组";
                return false;
            }
            int fi = 0;
            foreach (var fEl in filesEl.EnumerateArray())
            {
                if (!TryParseFileElement(fEl, ctx, fi, out var file, out error)) return false;
                files.Add(file!);
                fi++;
            }
        }

        // 技能包简写：顶层 path + content / url
        if (!TryReadString(el, "path", false, ctx, out string shorthandPath, out error)) return false;
        if (!TryReadString(el, "url", false, ctx, out string shorthandUrl, out error)) return false;
        bool shorthandHasContent = el.TryGetProperty("content", out var shorthandContentEl) && shorthandContentEl.ValueKind != JsonValueKind.Null;
        string shorthandContent = string.Empty;
        if (shorthandHasContent)
        {
            if (shorthandContentEl.ValueKind != JsonValueKind.String)
            {
                error = ctx + " 的 content 必须是字符串";
                return false;
            }
            shorthandContent = shorthandContentEl.GetString() ?? string.Empty;
        }
        bool shorthandUrlPresent = shorthandUrl.Trim().Length > 0;
        if (shorthandHasContent && shorthandUrlPresent)
        {
            error = ctx + " 不能同时提供顶层 content 与 url";
            return false;
        }
        if (shorthandHasContent || shorthandUrlPresent)
        {
            if (files.Count > 0)
            {
                error = ctx + " 不能同时使用 files 与顶层 content / url";
                return false;
            }
            string path = shorthandPath.Trim();
            if (path.Length == 0)
            {
                if (kind != CapabilityKind.Skill)
                {
                    error = ctx + " 使用顶层 content / url 时必须提供 path";
                    return false;
                }
                path = ".opencode/skills/" + id + "/SKILL.md";
            }
            files.Add(shorthandHasContent
                ? new CapabilityFile(path, shorthandContent, string.Empty, sha.Trim(), 0)
                : new CapabilityFile(path, null, shorthandUrl.Trim(), string.Empty, sizeBytes));
            sizeBytes = 0; // 顶层 sizeBytes 只作为声明提示，不重复计入
        }

        CapabilityMcp? mcp = null;
        if (el.TryGetProperty("mcp", out var mcpEl) && mcpEl.ValueKind != JsonValueKind.Null)
        {
            if (!TryParseMcpElement(mcpEl, id, ctx, out mcp, out error)) return false;
        }

        var raw = new CapabilityPack(
            id,
            name,
            description,
            kind,
            version,
            author,
            homepage,
            tags,
            sizeBytes,
            sha,
            files,
            mcp,
            plugin);
        if (!TryNormalizePack(raw, catalogBaseUrl, out var normalized, out string normError))
        {
            error = normError;
            return false;
        }
        pack = normalized;
        return true;
    }

    /// <summary>解析能力目录 JSON；失败时返回可直接展示的中文错误。</summary>
    public static bool TryParseCatalog(
        string? json,
        string? catalogBaseUrl,
        out CapabilityCatalog? catalog,
        out string error)
    {
        catalog = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "能力目录内容为空";
            return false;
        }
        if (Encoding.UTF8.GetByteCount(json) > MaxCatalogBytes)
        {
            error = "能力目录超过 " + WorkspaceFiles.FormatSize(MaxCatalogBytes) + " 大小上限";
            return false;
        }
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                MaxDepth = 32,
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
        }
        catch (JsonException ex)
        {
            string where = ex.LineNumber is long line ? "（第 " + (line + 1) + " 行）" : string.Empty;
            error = "能力目录解析失败：不是合法 JSON" + where;
            return false;
        }
        catch (Exception ex)
        {
            error = "能力目录解析失败：" + ex.Message;
            return false;
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "能力目录顶层必须是 JSON 对象";
                return false;
            }
            if (!TryReadString(root, "version", false, "能力目录", out string version, out error)) return false;
            if (!TryReadString(root, "name", false, "能力目录", out string name, out error)) return false;
            if (!TryReadString(root, "generatedAt", false, "能力目录", out string generatedAt, out error)) return false;
            if (version.Trim().Length == 0) version = "1";
            if (name.Trim().Length == 0) name = "能力目录";
            if (!root.TryGetProperty("packs", out var packsEl) || packsEl.ValueKind != JsonValueKind.Array)
            {
                error = "能力目录缺少 packs 数组";
                return false;
            }
            int count = packsEl.GetArrayLength();
            if (count > MaxPacks)
            {
                error = "能力目录最多包含 " + MaxPacks + " 个能力包（当前 " + count + " 个）";
                return false;
            }
            var packs = new List<CapabilityPack>(count);
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long totalBytes = 0;
            int index = 0;
            foreach (var packEl in packsEl.EnumerateArray())
            {
                if (!TryParsePackElement(packEl, index, catalogBaseUrl, out var pack, out error)) return false;
                var p = pack!;
                if (!seenIds.Add(p.Id))
                {
                    error = "能力目录包含重复的能力包 ID：" + p.Id;
                    return false;
                }
                totalBytes += p.SizeBytes;
                if (totalBytes > MaxTotalPackBytes)
                {
                    error = "能力目录声明的能力包总大小超过 " + WorkspaceFiles.FormatSize(MaxTotalPackBytes) + " 上限";
                    return false;
                }
                packs.Add(p);
                index++;
            }
            catalog = new CapabilityCatalog(
                SanitizeText(version, 16),
                SanitizeText(name, MaxNameLength),
                SanitizeText(generatedAt, 40),
                packs);
            return true;
        }
    }

    // ---------------------------------------------------------------- search / installed state

    /// <summary>按关键词（id / name / description / tags）与类型过滤，保持目录原始顺序。</summary>
    public static IReadOnlyList<CapabilityPack> FilterPacks(
        IReadOnlyList<CapabilityPack>? packs,
        string? query,
        string? kindFilter)
    {
        if (packs is null || packs.Count == 0) return Array.Empty<CapabilityPack>();
        string kind = NormalizeKindFilter(kindFilter);
        var tokens = new List<string>();
        foreach (string raw in (query ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            string t = raw.Trim().ToLowerInvariant();
            if (t.Length > 0) tokens.Add(t);
        }
        var result = new List<CapabilityPack>();
        for (int i = 0; i < packs.Count; i++)
        {
            var p = packs[i];
            if (p is null) continue;
            if (kind != "all" && !string.Equals(KindText(p.Kind), kind, StringComparison.Ordinal)) continue;
            if (tokens.Count > 0)
            {
                string haystack = (p.Id + "\n" + p.Name + "\n" + p.Description + "\n" + p.Author + "\n" +
                                   string.Join(" ", p.Tags ?? Array.Empty<string>())).ToLowerInvariant();
                bool all = true;
                for (int t = 0; t < tokens.Count; t++)
                {
                    if (!haystack.Contains(tokens[t], StringComparison.Ordinal))
                    {
                        all = false;
                        break;
                    }
                }
                if (!all) continue;
            }
            result.Add(p);
        }
        return result;
    }

    public static InstalledCapability? FindInstalled(IReadOnlyList<InstalledCapability>? installed, string? id)
    {
        string key = (id ?? string.Empty).Trim();
        if (key.Length == 0 || installed is null) return null;
        for (int i = 0; i < installed.Count; i++)
        {
            if (string.Equals(installed[i].Id, key, StringComparison.OrdinalIgnoreCase)) return installed[i];
        }
        return null;
    }

    /// <summary>比较能力包与已安装记录：id 相同且版本一致视为已安装，目录版本更新时可更新。</summary>
    public static CapabilityInstallStatus GetInstallStatus(CapabilityPack? pack, InstalledCapability? installed)
    {
        if (pack is null || installed is null) return CapabilityInstallStatus.NotInstalled;
        if (!string.Equals(pack.Id, installed.Id, StringComparison.OrdinalIgnoreCase)) return CapabilityInstallStatus.NotInstalled;
        if (!string.Equals(pack.Version, installed.Version, StringComparison.OrdinalIgnoreCase) &&
            UpdateLogic.IsNewer(pack.Version, installed.Version))
            return CapabilityInstallStatus.UpdateAvailable;
        return CapabilityInstallStatus.Installed;
    }

    // ---------------------------------------------------------------- install / uninstall planning

    /// <summary>校验并生成安全安装计划；所有下载地址都会解析为绝对 HTTPS 地址并且要求 sha256。</summary>
    public static bool TryPlanInstall(
        CapabilityPack? pack,
        string? catalogBaseUrl,
        out CapabilityInstallPlan? plan,
        out string error)
    {
        plan = null;
        error = string.Empty;
        if (!TryNormalizePack(pack, catalogBaseUrl, out var normalized, out string normError))
        {
            error = normError;
            return false;
        }
        var p = normalized!;
        var files = new List<CapabilityPlannedFile>(p.Files.Count);
        long totalBytes = 0;
        foreach (var f in p.Files)
        {
            if (f.IsDownload)
            {
                string resolveError = ValidateDownloadUrl(f.Url, catalogBaseUrl, out string resolved);
                if (resolveError.Length > 0)
                {
                    error = "能力包 " + p.Id + " 的文件 " + f.RelativePath + "：" + resolveError;
                    return false;
                }
                if (!UpdateLogic.IsHttpsUrl(resolved))
                {
                    error = "能力包 " + p.Id + " 的文件 " + f.RelativePath + "：下载地址必须是 HTTPS（或相对已配置的 HTTPS 能力目录）";
                    return false;
                }
                totalBytes += f.SizeBytes;
                files.Add(new CapabilityPlannedFile(f.RelativePath, null, resolved, f.Sha256, f.SizeBytes));
            }
            else
            {
                byte[] bytes = Utf8NoBom.GetBytes(f.Content ?? string.Empty);
                totalBytes += bytes.Length;
                files.Add(new CapabilityPlannedFile(f.RelativePath, f.Content ?? string.Empty, string.Empty, f.Sha256, bytes.Length));
            }
            if (totalBytes > MaxPackBytes)
            {
                error = "能力包 " + p.Id + " 的总大小超过单包 " + WorkspaceFiles.FormatSize(MaxPackBytes) + " 上限";
                return false;
            }
        }
        plan = new CapabilityInstallPlan(
            p.Id,
            p.Name,
            p.Version,
            p.Kind,
            files,
            p.Mcp,
            p.Plugin,
            totalBytes);
        return true;
    }

    /// <summary>校验卸载计划：只允许删除 .opencode/skills 或 .opencode/commands 下、清单中记录过的文件路径。</summary>
    public static bool TryPlanUninstall(
        InstalledCapability? installed,
        out CapabilityUninstallPlan? plan,
        out string error)
    {
        plan = null;
        error = string.Empty;
        if (installed is null)
        {
            error = "未找到已安装能力记录";
            return false;
        }
        string id = (installed.Id ?? string.Empty).Trim();
        string idError = ValidateId(id);
        if (idError.Length > 0)
        {
            error = idError;
            return false;
        }
        string mcpName = (installed.McpName ?? string.Empty).Trim();
        if (mcpName.Length > 0)
        {
            string mcpError = ExtensionsCatalog.ValidateMcpName(mcpName);
            if (mcpError.Length > 0)
            {
                error = "已安装清单中的 MCP 名称无效：" + mcpError;
                return false;
            }
        }
        string pluginName = (installed.PluginName ?? string.Empty).Trim();
        if (pluginName.Length > 0)
        {
            string pluginError = ExtensionsCatalog.ValidatePluginName(pluginName);
            if (pluginError.Length > 0)
            {
                error = "已安装清单中的插件名无效：" + pluginError;
                return false;
            }
        }
        CapabilityMcp? mcp = null;
        if (installed.Mcp is not null)
        {
            var rawMcp = installed.Mcp;
            mcp = new CapabilityMcp(
                string.IsNullOrWhiteSpace(rawMcp.Name) ? mcpName : rawMcp.Name.Trim(),
                (rawMcp.Transport ?? string.Empty).Trim().ToLowerInvariant(),
                rawMcp.Command ?? Array.Empty<string>(),
                rawMcp.Environment ?? Array.Empty<KeyValuePair<string, string>>(),
                rawMcp.Url ?? string.Empty,
                rawMcp.Headers ?? Array.Empty<KeyValuePair<string, string>>(),
                rawMcp.Enabled);
            string draftError = ExtensionsCatalog.ValidateDraft(mcp.ToDraft());
            if (draftError.Length > 0)
            {
                error = "已安装清单中的 MCP 配置无效：" + draftError;
                return false;
            }
        }
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (installed.Files is not null)
        {
            foreach (string rawPath in installed.Files)
            {
                if (!TryNormalizeTargetPath(rawPath, out string rel, out string pathError))
                {
                    error = "已安装清单中的文件路径不安全：" + pathError;
                    return false;
                }
                if (seen.Add(rel)) files.Add(rel);
            }
        }
        plan = new CapabilityUninstallPlan(
            id,
            SanitizeText(installed.Name, MaxNameLength),
            files,
            mcpName,
            pluginName,
            mcp);
        return true;
    }

    // ---------------------------------------------------------------- config mutations

    /// <summary>把安装计划中的 MCP / 插件声明写入 opencode.json 文档（不写文件）；保留未知字段。</summary>
    public static string ApplyInstallToConfig(OpenCodeConfigDocument? doc, CapabilityInstallPlan? plan)
    {
        if (doc is null) return "配置文档为空";
        if (plan is null) return "安装计划为空";
        if (plan.Mcp is not null)
        {
            string err = doc.AddOrUpdateMcpServer(plan.Mcp.ToDraft());
            if (err.Length > 0) return "写入 MCP 配置失败：" + err;
        }
        if (plan.PluginName.Length > 0)
        {
            string err = doc.AddPlugin(plan.PluginName);
            if (err.Length > 0) return "写入插件配置失败：" + err;
        }
        return string.Empty;
    }

    /// <summary>
    /// 从 opencode.json 文档移除能力包安装的配置条目：MCP 仅在当前条目与清单记录匹配时移除，
    /// 插件按清单记录的名称移除；不匹配（被用户修改过）时保留并返回 changed=false。
    /// </summary>
    public static string ApplyUninstallFromConfig(
        OpenCodeConfigDocument? doc,
        CapabilityUninstallPlan? plan,
        out bool changed)
    {
        changed = false;
        if (doc is null) return "配置文档为空";
        if (plan is null) return "卸载计划为空";
        if (plan.Mcp is not null && plan.McpName.Length > 0)
        {
            McpServer? current = null;
            foreach (var server in doc.ReadMcpServers())
            {
                if (string.Equals(server.Name, plan.McpName, StringComparison.Ordinal))
                {
                    current = server;
                    break;
                }
            }
            if (current is not null && McpMatches(current, plan.Mcp))
            {
                string err = doc.RemoveMcp(plan.McpName);
                if (err.Length > 0) return "移除 MCP 配置失败：" + err;
                changed = true;
            }
        }
        if (plan.PluginName.Length > 0)
        {
            bool present = false;
            foreach (var plugin in doc.ReadPlugins())
            {
                if (string.Equals(plugin.Name, plan.PluginName, StringComparison.Ordinal))
                {
                    present = true;
                    break;
                }
            }
            if (present)
            {
                string err = doc.RemovePlugin(plan.PluginName);
                if (err.Length > 0) return "移除插件配置失败：" + err;
                changed = true;
            }
        }
        return string.Empty;
    }

    /// <summary>比较 opencode.json 中的 MCP 条目与能力包记录的声明是否一致（忽略顺序差异）。</summary>
    public static bool McpMatches(McpServer? server, CapabilityMcp? spec)
    {
        if (server is null || spec is null) return false;
        if (!string.Equals(server.Name ?? string.Empty, (spec.Name ?? string.Empty).Trim(), StringComparison.Ordinal)) return false;
        string aTransport = (server.Transport ?? string.Empty).Trim().ToLowerInvariant();
        string bTransport = (spec.Transport ?? string.Empty).Trim().ToLowerInvariant();
        if (aTransport != bTransport) return false;
        if (server.Enabled != spec.Enabled) return false;
        if (aTransport == "remote")
        {
            if (!string.Equals((server.Url ?? string.Empty).Trim(), (spec.Url ?? string.Empty).Trim(), StringComparison.Ordinal)) return false;
        }
        else
        {
            if (!SequenceEqual(server.Command, spec.Command)) return false;
        }
        if (!PairsEqual(server.Environment, spec.Environment)) return false;
        if (!PairsEqual(server.Headers, spec.Headers)) return false;
        return true;
    }

    static bool SequenceEqual(IReadOnlyList<string>? a, IReadOnlyList<string>? b)
    {
        int ac = a?.Count ?? 0;
        int bc = b?.Count ?? 0;
        if (ac != bc) return false;
        for (int i = 0; i < ac; i++)
            if (!string.Equals(a![i], b![i], StringComparison.Ordinal)) return false;
        return true;
    }

    static bool PairsEqual(IReadOnlyList<KeyValuePair<string, string>>? a, IReadOnlyList<KeyValuePair<string, string>>? b)
    {
        var da = new Dictionary<string, string>(StringComparer.Ordinal);
        var db = new Dictionary<string, string>(StringComparer.Ordinal);
        if (a is not null)
        {
            foreach (var kv in a)
            {
                if (kv.Key is null) continue;
                da[kv.Key] = kv.Value ?? string.Empty;
            }
        }
        if (b is not null)
        {
            foreach (var kv in b)
            {
                if (kv.Key is null) continue;
                db[kv.Key] = kv.Value ?? string.Empty;
            }
        }
        if (da.Count != db.Count) return false;
        foreach (var kv in da)
        {
            if (!db.TryGetValue(kv.Key, out string? other) || !string.Equals(kv.Value, other, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    // ---------------------------------------------------------------- manifest

    static JsonObject McpToJson(CapabilityMcp mcp)
    {
        var obj = new JsonObject
        {
            ["name"] = mcp.Name ?? string.Empty,
            ["transport"] = mcp.Transport ?? "local",
            ["url"] = mcp.Url ?? string.Empty,
            ["enabled"] = mcp.Enabled,
        };
        var cmd = new JsonArray();
        if (mcp.Command is not null)
            foreach (string arg in mcp.Command) cmd.Add((JsonNode?)JsonValue.Create(arg ?? string.Empty));
        obj["command"] = cmd;
        var env = new JsonObject();
        if (mcp.Environment is not null)
            foreach (var kv in mcp.Environment) env[kv.Key ?? string.Empty] = kv.Value ?? string.Empty;
        obj["environment"] = env;
        var headers = new JsonObject();
        if (mcp.Headers is not null)
            foreach (var kv in mcp.Headers) headers[kv.Key ?? string.Empty] = kv.Value ?? string.Empty;
        obj["headers"] = headers;
        return obj;
    }

    /// <summary>序列化能力目录为规范 JSON（用于目录签名载荷、演示签名目录与导出）。</summary>
    public static string SerializeCatalog(CapabilityCatalog catalog)
    {
        var root = new JsonObject
        {
            ["version"] = catalog.Version ?? string.Empty,
            ["name"] = catalog.Name ?? string.Empty,
            ["generatedAt"] = catalog.GeneratedAt ?? string.Empty,
        };
        var packs = new JsonArray();
        if (catalog.Packs is not null)
        {
            foreach (var p in catalog.Packs)
            {
                if (p is null) continue;
                var o = new JsonObject
                {
                    ["id"] = p.Id ?? string.Empty,
                    ["name"] = p.Name ?? string.Empty,
                    ["description"] = p.Description ?? string.Empty,
                    ["kind"] = KindText(p.Kind),
                    ["version"] = p.Version ?? string.Empty,
                    ["author"] = p.Author ?? string.Empty,
                    ["homepage"] = p.Homepage ?? string.Empty,
                    ["sizeBytes"] = p.SizeBytes,
                    ["sha256"] = p.Sha256 ?? string.Empty,
                    ["plugin"] = p.Plugin ?? string.Empty,
                };
                var tags = new JsonArray();
                if (p.Tags is not null)
                    foreach (string tag in p.Tags) tags.Add((JsonNode?)JsonValue.Create(tag ?? string.Empty));
                o["tags"] = tags;
                var files = new JsonArray();
                if (p.Files is not null)
                {
                    foreach (var f in p.Files)
                    {
                        if (f is null) continue;
                        var fo = new JsonObject
                        {
                            ["path"] = f.RelativePath ?? string.Empty,
                            ["url"] = f.Url ?? string.Empty,
                            ["sha256"] = f.Sha256 ?? string.Empty,
                            ["sizeBytes"] = f.SizeBytes,
                        };
                        if (f.Content is not null) fo["content"] = f.Content;
                        files.Add((JsonNode?)fo);
                    }
                }
                o["files"] = files;
                if (p.Mcp is not null) o["mcp"] = McpToJson(p.Mcp);
                packs.Add((JsonNode?)o);
            }
        }
        root["packs"] = packs;
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            root.WriteTo(writer);
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>序列化安装清单为格式化 JSON（原生 AOT 安全，不依赖反射）。</summary>
    public static string SerializeManifest(IReadOnlyList<InstalledCapability>? installed)
    {
        var root = new JsonObject
        {
            ["version"] = ManifestVersion,
        };
        var arr = new JsonArray();
        if (installed is not null)
        {
            foreach (var item in installed)
            {
                if (item is null) continue;
                var o = new JsonObject
                {
                    ["id"] = item.Id ?? string.Empty,
                    ["version"] = item.Version ?? string.Empty,
                    ["name"] = item.Name ?? string.Empty,
                    ["kind"] = KindText(item.Kind),
                    ["installedAt"] = item.InstalledAt ?? string.Empty,
                    ["catalogVersion"] = item.CatalogVersion ?? string.Empty,
                };
                var files = new JsonArray();
                if (item.Files is not null)
                    foreach (string f in item.Files) files.Add((JsonNode?)JsonValue.Create(f ?? string.Empty));
                o["files"] = files;
                o["mcpName"] = item.McpName ?? string.Empty;
                o["pluginName"] = item.PluginName ?? string.Empty;
                if (item.Mcp is not null) o["mcp"] = McpToJson(item.Mcp);
                arr.Add((JsonNode?)o);
            }
        }
        root["installed"] = arr;
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            root.WriteTo(writer);
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>解析安装清单；空内容表示尚未安装任何能力，损坏 / 不安全路径会返回可展示错误。</summary>
    public static bool TryParseManifest(
        string? json,
        out IReadOnlyList<InstalledCapability> installed,
        out string error)
    {
        installed = Array.Empty<InstalledCapability>();
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(json)) return true;
        if (Encoding.UTF8.GetByteCount(json) > MaxManifestBytes)
        {
            error = "已安装能力清单超过 " + WorkspaceFiles.FormatSize(MaxManifestBytes) + " 大小上限";
            return false;
        }
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 24 });
        }
        catch (JsonException)
        {
            error = "已安装能力清单不是合法 JSON";
            return false;
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "已安装能力清单顶层必须是 JSON 对象";
                return false;
            }
            if (!root.TryGetProperty("installed", out var arrEl) || arrEl.ValueKind != JsonValueKind.Array)
            {
                error = "已安装能力清单缺少 installed 数组";
                return false;
            }
            if (arrEl.GetArrayLength() > MaxPacks)
            {
                error = "已安装能力清单条目过多";
                return false;
            }
            var list = new List<InstalledCapability>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int index = 0;
            foreach (var el in arrEl.EnumerateArray())
            {
                string ctx = "installed[" + index + "]";
                if (el.ValueKind != JsonValueKind.Object)
                {
                    error = "已安装能力清单 " + ctx + " 必须是对象";
                    return false;
                }
                if (!TryReadString(el, "id", true, ctx, out string idRaw, out error)) return false;
                string id = idRaw.Trim();
                string idError = ValidateId(id);
                if (idError.Length > 0)
                {
                    error = "已安装能力清单 " + ctx + "：" + idError;
                    return false;
                }
                if (!seen.Add(id))
                {
                    error = "已安装能力清单包含重复 ID：" + id;
                    return false;
                }
                if (!TryReadString(el, "version", true, ctx, out string version, out error)) return false;
                string versionError = ValidateVersion(version);
                if (versionError.Length > 0)
                {
                    error = "已安装能力清单 " + ctx + "：" + versionError;
                    return false;
                }
                if (!TryReadString(el, "name", false, ctx, out string name, out error)) return false;
                if (!TryReadString(el, "kind", true, ctx, out string kindRaw, out error)) return false;
                if (!TryParseKind(kindRaw, out var kind))
                {
                    error = "已安装能力清单 " + ctx + " 的 kind 不支持：" + SanitizeText(kindRaw, 16);
                    return false;
                }
                if (!TryReadString(el, "installedAt", false, ctx, out string installedAt, out error)) return false;
                if (!TryReadString(el, "mcpName", false, ctx, out string mcpName, out error)) return false;
                if (!TryReadString(el, "pluginName", false, ctx, out string pluginName, out error)) return false;
                mcpName = mcpName.Trim();
                pluginName = pluginName.Trim();
                if (mcpName.Length > 0)
                {
                    string mcpNameError = ExtensionsCatalog.ValidateMcpName(mcpName);
                    if (mcpNameError.Length > 0)
                    {
                        error = "已安装能力清单 " + ctx + " 的 mcpName 无效：" + mcpNameError;
                        return false;
                    }
                }
                if (pluginName.Length > 0)
                {
                    string pluginNameError = ExtensionsCatalog.ValidatePluginName(pluginName);
                    if (pluginNameError.Length > 0)
                    {
                        error = "已安装能力清单 " + ctx + " 的 pluginName 无效：" + pluginNameError;
                        return false;
                    }
                }
                var files = new List<string>();
                if (el.TryGetProperty("files", out var filesEl) && filesEl.ValueKind != JsonValueKind.Null)
                {
                    if (filesEl.ValueKind != JsonValueKind.Array)
                    {
                        error = "已安装能力清单 " + ctx + " 的 files 必须是字符串数组";
                        return false;
                    }
                    foreach (var fEl in filesEl.EnumerateArray())
                    {
                        if (fEl.ValueKind != JsonValueKind.String)
                        {
                            error = "已安装能力清单 " + ctx + " 的 files 必须是字符串数组";
                            return false;
                        }
                        if (!TryNormalizeTargetPath(fEl.GetString(), out string rel, out string pathError))
                        {
                            error = "已安装能力清单包含不安全文件路径：" + pathError;
                            return false;
                        }
                        if (!files.Contains(rel, StringComparer.OrdinalIgnoreCase)) files.Add(rel);
                    }
                }
                CapabilityMcp? mcp = null;
                if (el.TryGetProperty("mcp", out var mcpEl) && mcpEl.ValueKind != JsonValueKind.Null)
                {
                    if (!TryParseMcpElement(mcpEl, mcpName.Length > 0 ? mcpName : id, ctx, out mcp, out error)) return false;
                    if (mcp is not null)
                    {
                        string draftError = ExtensionsCatalog.ValidateDraft(mcp.ToDraft());
                        if (draftError.Length > 0)
                        {
                            error = "已安装能力清单 " + ctx + " 的 mcp 配置无效：" + draftError;
                            return false;
                        }
                    }
                }
                if (!TryReadString(el, "catalogVersion", false, ctx, out string catalogVersion, out error)) return false;
                list.Add(new InstalledCapability(
                    id,
                    version.Trim(),
                    SanitizeText(name, MaxNameLength),
                    kind,
                    SanitizeText(installedAt, 40),
                    files,
                    mcpName,
                    pluginName,
                    mcp)
                {
                    CatalogVersion = SanitizeText(catalogVersion, 16),
                });
                index++;
            }
            installed = list;
            return true;
        }
    }

    // ---------------------------------------------------------------- built-in catalogs

    static CapabilityPack BuiltInPack(CapabilityPack raw)
    {
        if (!TryNormalizePack(raw, null, out var normalized, out string error) || normalized is null)
            throw new InvalidOperationException("内置能力包无效：" + error);
        return normalized;
    }

    static CapabilityPack SkillBuiltIn(string id, string name, string description, string skillName, string content, params string[] tags)
    {
        string path = ".opencode/skills/" + skillName + "/SKILL.md";
        byte[] bytes = Utf8NoBom.GetBytes(content);
        string sha = UpdateLogic.ComputeSha256(bytes);
        return BuiltInPack(new CapabilityPack(
            id,
            name,
            description,
            CapabilityKind.Skill,
            "1.0.0",
            "AwaDock",
            string.Empty,
            tags,
            bytes.Length,
            sha,
            [new CapabilityFile(path, content, string.Empty, sha, bytes.Length)],
            null,
            string.Empty));
    }

    static CapabilityPack McpBuiltIn(string id, string name, string description, CapabilityMcp mcp, params string[] tags) =>
        BuiltInPack(new CapabilityPack(
            id,
            name,
            description,
            CapabilityKind.Mcp,
            "1.0.0",
            "AwaDock",
            string.Empty,
            tags,
            0,
            string.Empty,
            Array.Empty<CapabilityFile>(),
            mcp,
            string.Empty));

    static CapabilityPack PluginBuiltIn(string id, string name, string description, string plugin, params string[] tags) =>
        BuiltInPack(new CapabilityPack(
            id,
            name,
            description,
            CapabilityKind.Plugin,
            "1.0.0",
            "AwaDock",
            string.Empty,
            tags,
            0,
            string.Empty,
            Array.Empty<CapabilityFile>(),
            null,
            plugin));

    static CapabilityPack BundleBuiltIn(string id, string name, string description, string plugin, string skillName, string content, params string[] tags)
    {
        string path = ".opencode/skills/" + skillName + "/SKILL.md";
        byte[] bytes = Utf8NoBom.GetBytes(content);
        string sha = UpdateLogic.ComputeSha256(bytes);
        return BuiltInPack(new CapabilityPack(
            id,
            name,
            description,
            CapabilityKind.Bundle,
            "1.0.0",
            "AwaDock",
            string.Empty,
            tags,
            bytes.Length,
            string.Empty,
            [new CapabilityFile(path, content, string.Empty, sha, bytes.Length)],
            null,
            plugin));
    }

    static CapabilityCatalog CreateBuiltInCatalog()
    {
        const string codeReviewSkill = """
---
name: code-review
description: 审查当前改动，指出风险与可执行的修复建议
---
# Code Review

1. 先阅读 `git diff` 与相关测试，确认改动范围。
2. 重点标注正确性、并发、边界条件与性能风险。
3. 给出最小可执行的修复建议，并补充回归测试。
""";
        const string gitGuardSkill = """
---
name: git-guard
description: 提交前检查工作区状态，避免误提交敏感文件或无关改动
---
# Git Guard

1. 运行 `git status` 与 `git diff --stat` 检查工作区。
2. 确认没有把密钥、构建产物或临时文件加入提交。
3. 只在用户明确要求时执行提交或推送。
""";
        const string releaseNotesSkill = """
---
name: release-notes
description: 根据 Git 提交与改动生成结构化发布说明
---
# Release Notes

按「新增功能 / 修复 / 内部改进」分组整理提交记录，每条说明写清用户影响与升级注意事项。
""";
        const string gitlabWorkflowSkill = """
---
name: gitlab-workflow
description: 在 GitLab 项目里创建分支、提交与合并请求的标准流程
---
# GitLab Workflow

1. 从 `origin/feature/union_test` 切出需求分支。
2. 提交前运行相关测试并检查 `git diff`。
3. 推送分支并在合并请求里写清变更范围与验证结果。
""";

        var packs = new List<CapabilityPack>
        {
            McpBuiltIn(
                "filesystem-mcp",
                "Filesystem MCP",
                "本地文件系统 MCP 服务器（npx @modelcontextprotocol/server-filesystem），让 Agent 按需读取与检索工作区文件。",
                new CapabilityMcp(
                    "filesystem-mcp",
                    "local",
                    ["npx", "-y", "@modelcontextprotocol/server-filesystem", "."],
                    Array.Empty<KeyValuePair<string, string>>(),
                    string.Empty,
                    Array.Empty<KeyValuePair<string, string>>(),
                    true),
                "mcp", "files", "local"),
            McpBuiltIn(
                "context7-mcp",
                "Context7 文档 MCP",
                "远程 Context7 MCP 服务，按需查询开源库与框架的最新文档。",
                new CapabilityMcp(
                    "context7-mcp",
                    "remote",
                    Array.Empty<string>(),
                    Array.Empty<KeyValuePair<string, string>>(),
                    "https://mcp.context7.com/mcp",
                    Array.Empty<KeyValuePair<string, string>>(),
                    true),
                "mcp", "docs", "remote"),
            SkillBuiltIn(
                "code-review-skill",
                "Code Review 技能",
                "审查当前改动，标注性能、并发与边界风险，并给出可执行的修复建议。",
                "code-review",
                codeReviewSkill,
                "skill", "review"),
            SkillBuiltIn(
                "git-guard-skill",
                "Git Guard 技能",
                "提交前检查工作区，避免误提交敏感文件、构建产物或无关改动。",
                "git-guard",
                gitGuardSkill,
                "skill", "git"),
            SkillBuiltIn(
                "release-notes-skill",
                "Release Notes 技能",
                "按新增功能 / 修复 / 内部改进分组，根据提交记录生成发布说明。",
                "release-notes",
                releaseNotesSkill,
                "skill", "docs", "release"),
            PluginBuiltIn(
                "opencode-notify",
                "OpenCode Notify 插件",
                "在 opencode.json 的 plugin 数组中启用 opencode-notify 桌面通知插件。",
                "opencode-notify",
                "plugin", "notify"),
            BundleBuiltIn(
                "gitlab-workflow-bundle",
                "GitLab 工作流组合包",
                "组合安装 GitLab 工作流技能与 opencode-gitlab 插件，一步补齐分支、提交与合并请求能力。",
                "opencode-gitlab",
                "gitlab-workflow",
                gitlabWorkflowSkill,
                "bundle", "gitlab", "skill", "plugin"),
        };
        return new CapabilityCatalog("1", "AwaDock 内置能力目录", "2026-12-25", packs);
    }

    static CapabilityCatalog CreateDemoCatalog()
    {
        const string brokenSkill = """
---
name: broken-demo
description: 故障演练包：安装时会返回模拟错误，用于验证错误提示与界面可用性
---
# Broken Demo

这个能力包仅用于演示安装失败时的错误提示与回滚。
""";
        var packs = new List<CapabilityPack>(BuiltInCatalog.Packs)
        {
            SkillBuiltIn(
                "broken-demo-skill",
                "故障演练能力包",
                "故意在安装时失败的演示包，用来验证错误提示、进度与界面保持可用。",
                "broken-demo",
                brokenSkill,
                "demo", "failure"),
        };
        return new CapabilityCatalog("1", "AwaDock 演示能力目录", "2026-12-25", packs);
    }
}
