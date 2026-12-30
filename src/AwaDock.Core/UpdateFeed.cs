using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Xml.Linq;

namespace AwaDock.Core;

/// <summary>
/// 不依赖 GitHub API 的更新源解析：从 releases/latest 最终跳转的 tag 页面 URL 提取版本，
/// 并可选解析 releases.atom 获取标题、说明与发布时间。全部为纯函数，便于单元测试与 NativeAOT。
/// </summary>
public static class UpdateFeed
{
    public const string RepoOwner = "mrsealhh";
    public const string RepoName = "awa-dock";
    public const string ReleasesBaseUrl = "https://github.com/" + RepoOwner + "/" + RepoName + "/releases";
    public const string LatestReleaseUrl = ReleasesBaseUrl + "/latest";
    public const string AtomFeedUrl = ReleasesBaseUrl + ".atom";

    const int MaxUriLength = 2048;
    const int MaxTagLength = 100;
    const int MaxAtomLength = 2 * 1024 * 1024;
    const int MaxNotesLength = 4000;

    static bool IsAsciiAlnum(char ch) =>
        (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z');

    /// <summary>release tag 只允许 ASCII 字母、数字与 . - _ +，且必须能解析出含数字的版本号。</summary>
    public static bool IsSafeReleaseTag(string? tag)
    {
        string t = tag ?? string.Empty;
        if (t.Length != t.Trim().Length) return false;
        if (t.Length == 0 || t.Length > MaxTagLength) return false;
        if (t[0] == '.' || t.Contains("..", StringComparison.Ordinal)) return false;
        foreach (char ch in t)
        {
            if (IsAsciiAlnum(ch) || ch == '.' || ch == '-' || ch == '_' || ch == '+') continue;
            return false;
        }
        string version = UpdateLogic.NormalizeVersion(t);
        if (version.Length == 0) return false;
        bool hasDigit = false;
        foreach (char ch in version)
        {
            if (ch >= '0' && ch <= '9')
            {
                hasDigit = true;
                break;
            }
        }
        return hasDigit;
    }

    /// <summary>
    /// 从 GitHub Release tag 页面 URL（如 https://github.com/mrsealhh/awa-dock/releases/tag/v2.7.0）
    /// 提取 tag 与规范化版本号；允许末尾斜杠、查询参数与大小写域名，拒绝其它仓库或非 tag 链接。
    /// </summary>
    public static bool TryParseReleaseTagFromUri(string? uri, out string tag, out string version)
    {
        tag = string.Empty;
        version = string.Empty;
        if (string.IsNullOrWhiteSpace(uri)) return false;
        string trimmed = uri.Trim();
        if (trimmed.Length > MaxUriLength) return false;
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed)) return false;
        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrEmpty(parsed.UserInfo)) return false;
        bool githubHost = string.Equals(parsed.Host, "github.com", StringComparison.OrdinalIgnoreCase)
            || string.Equals(parsed.Host, "www.github.com", StringComparison.OrdinalIgnoreCase);
        if (!githubHost) return false;

        string[] segments = parsed.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length != 5) return false;
        if (!segments[0].Equals(RepoOwner, StringComparison.OrdinalIgnoreCase)) return false;
        if (!segments[1].Equals(RepoName, StringComparison.OrdinalIgnoreCase)) return false;
        if (!segments[2].Equals("releases", StringComparison.OrdinalIgnoreCase)) return false;
        if (!segments[3].Equals("tag", StringComparison.OrdinalIgnoreCase)) return false;

        // 只接受未编码的安全字符，避免 %2F / %2E%2E 之类的路径注入。
        string rawTag = segments[4];
        if (!IsSafeReleaseTag(rawTag)) return false;
        string parsedVersion = UpdateLogic.NormalizeVersion(rawTag);
        if (parsedVersion.Length == 0) return false;

        tag = rawTag;
        version = parsedVersion;
        return true;
    }

    /// <summary>
    /// 用固定仓库与 tag 构造更新元数据：无需 GitHub API 即可得到版本、页面与资产下载地址。
    /// tag 非法时返回 null，避免把任意文本注入下载或页面 URL。
    /// </summary>
    public static UpdateRelease? BuildReleaseFromTag(string? tag)
    {
        string t = tag ?? string.Empty;
        if (!IsSafeReleaseTag(t)) return null;
        string version = UpdateLogic.NormalizeVersion(t);
        if (version.Length == 0) return null;

        string escaped = Uri.EscapeDataString(t);
        string htmlUrl = ReleasesBaseUrl + "/tag/" + escaped;
        string downloadBase = ReleasesBaseUrl + "/download/" + escaped + "/";
        string exeUrl = downloadBase + UpdateLogic.ExeFileName;
        string checksumsUrl = downloadBase + UpdateLogic.CheckSumsFileName;
        return new UpdateRelease(
            version,
            t,
            "AwaDock " + t,
            string.Empty,
            htmlUrl,
            exeUrl,
            checksumsUrl,
            string.Empty,
            0);
    }

    /// <summary>
    /// 容错解析 GitHub releases.atom：每个 entry 的 release tag 链接构造 Release，并填充标题、说明与更新时间。
    /// 任何 XML 畸形或超长输入都返回 false 而不抛异常。
    /// </summary>
    public static bool TryParseAtomFeed(string? atom, out IReadOnlyList<UpdateRelease> releases)
    {
        var list = new List<UpdateRelease>();
        releases = list;
        if (string.IsNullOrWhiteSpace(atom) || atom.Length > MaxAtomLength) return false;
        XDocument doc;
        try
        {
            doc = XDocument.Parse(atom, LoadOptions.None);
        }
        catch
        {
            return false;
        }
        if (doc.Root is null) return false;

        foreach (var entry in doc.Root.Descendants())
        {
            if (!string.Equals(entry.Name.LocalName, "entry", StringComparison.OrdinalIgnoreCase)) continue;
            string href = string.Empty;
            string title = string.Empty;
            string updated = string.Empty;
            string content = string.Empty;
            foreach (var el in entry.Descendants())
            {
                switch (el.Name.LocalName.ToLowerInvariant())
                {
                    case "link":
                        string candidate = el.Attribute("href")?.Value ?? string.Empty;
                        if (candidate.Length > 0 && candidate.Contains("/releases/tag/", StringComparison.OrdinalIgnoreCase))
                            href = candidate;
                        break;
                    case "title":
                        title = el.Value.Trim();
                        break;
                    case "published":
                    case "updated":
                        if (updated.Length == 0) updated = el.Value.Trim();
                        break;
                    case "content":
                    case "summary":
                        if (content.Length == 0) content = el.Value;
                        break;
                }
            }
            if (!TryParseReleaseTagFromUri(href, out string tag, out _)) continue;
            var release = BuildReleaseFromTag(tag);
            if (release is null) continue;
            string cleanTitle = string.IsNullOrWhiteSpace(title) ? release.Title : title;
            string notes = HtmlToPlainText(content);
            if (notes.Length > MaxNotesLength)
                notes = notes[..MaxNotesLength].TrimEnd() + "…";
            list.Add(release with
            {
                Title = cleanTitle,
                Notes = notes,
                PublishedAt = updated,
            });
        }
        return list.Count > 0;
    }

    /// <summary>把 release notes 的简单 HTML 转为可读纯文本（容错，不抛异常）。</summary>
    public static string HtmlToPlainText(string? html)
    {
        string s = (html ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
        if (s.Length == 0) return string.Empty;
        var sb = new StringBuilder(s.Length);
        bool inTag = false;
        int tagStart = -1;
        bool skipUntilClose = false;
        int i = 0;
        while (i < s.Length)
        {
            char ch = s[i];
            if (!inTag)
            {
                if (ch == '<')
                {
                    inTag = true;
                    tagStart = i + 1;
                }
                else if (!skipUntilClose)
                {
                    sb.Append(ch);
                }
                i++;
                continue;
            }
            if (ch == '>')
            {
                string inner = s.Substring(tagStart, i - tagStart).Trim();
                bool closing = inner.StartsWith('/');
                string name = (closing ? inner[1..] : inner).TrimStart();
                int nameEnd = 0;
                while (nameEnd < name.Length && (char.IsLetterOrDigit(name[nameEnd]) || name[nameEnd] == '-' || name[nameEnd] == ':'))
                    nameEnd++;
                string tagName = name[..nameEnd].ToLowerInvariant();
                if (tagName == "script" || tagName == "style")
                {
                    if (closing) skipUntilClose = false;
                    else if (!inner.EndsWith("/>", StringComparison.Ordinal)) skipUntilClose = true;
                }
                else
                {
                    bool block = tagName is "br" or "p" or "div" or "li" or "tr" or "h1" or "h2" or "h3" or "h4" or "ul" or "ol" or "pre" or "blockquote";
                    if (block) sb.Append('\n');
                }
                inTag = false;
                tagStart = -1;
                i++;
                continue;
            }
            if (inTag && (ch == '"' || ch == '\''))
            {
                // 跳过属性值中可能出现的 '>'。
                char quote = ch;
                i++;
                while (i < s.Length && s[i] != quote) i++;
                if (i < s.Length) i++;
                continue;
            }
            i++;
        }

        string text = WebUtility.HtmlDecode(sb.ToString()).Replace('\u00A0', ' ');
        var lines = text.Split('\n');
        var result = new StringBuilder(text.Length);
        bool previousBlank = false;
        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
            {
                if (result.Length > 0 && !previousBlank)
                {
                    result.Append('\n');
                    previousBlank = true;
                }
                continue;
            }
            if (result.Length > 0 && !previousBlank && result[^1] != '\n') result.Append('\n');
            result.Append(line);
            previousBlank = false;
        }
        return result.ToString().Trim();
    }
}
