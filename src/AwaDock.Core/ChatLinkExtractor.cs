using System;
using System.Collections.Generic;

namespace AwaDock.Core;

/// <summary>对话正文中可识别并可复制的链接 / 地址类别。</summary>
public enum LinkAddressKind
{
    Http,
    Mailto,
    WindowsPath,
    UncPath,
    Path,
}

/// <summary>一条从文本中提取出的链接或地址。</summary>
public sealed record LinkAddress(string Value, LinkAddressKind Kind)
{
    /// <summary>可在外部浏览器中打开（仅 http/https）。</summary>
    public bool CanOpen => Kind == LinkAddressKind.Http;

    /// <summary>属于链接类（http / mailto）。</summary>
    public bool IsLink => Kind is LinkAddressKind.Http or LinkAddressKind.Mailto;
}

/// <summary>
/// 纯逻辑的链接与地址提取器：从对话消息文本中提取 http(s) URL、mailto、Windows 盘符路径、
/// UNC 共享路径和可识别的绝对路径；自动截去尾部标点并按首次出现顺序去重。
/// </summary>
public static class ChatLinkExtractor
{
    const string HttpPrefix = "http://";
    const string HttpsPrefix = "https://";
    const string MailtoPrefix = "mailto:";

    /// <summary>是否为可安全打开的外部 Web 链接（仅 http/https，且为绝对 URI）。</summary>
    public static bool IsWebLink(string? value)
    {
        string v = TrimTrailingPunctuation((value ?? string.Empty).Trim());
        if (v.Length == 0) return false;
        if (!StartsWithIgnoreCase(v, HttpPrefix) && !StartsWithIgnoreCase(v, HttpsPrefix)) return false;
        return Uri.TryCreate(v, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    /// <summary>规范化可打开的 Web 链接；不安全或非法时返回空字符串。</summary>
    public static string NormalizeWebLink(string? value)
    {
        string v = TrimTrailingPunctuation((value ?? string.Empty).Trim());
        return IsWebLink(v) ? v : string.Empty;
    }

    /// <summary>去掉地址尾部常见标点与未配对的右括号。</summary>
    public static string TrimTrailingPunctuation(string? value)
    {
        string s = (value ?? string.Empty).Trim();
        while (s.Length > 0 && ShouldTrimTail(s, 0, s.Length)) s = s[..^1];
        return s;
    }

    /// <summary>尝试在 <paramref name="start"/> 处匹配一个裸 http/https URL（供 Markdown 行内解析复用）。</summary>
    public static bool TryMatchHttpUrl(string? text, int start, out string url, out int endIndex)
    {
        url = string.Empty;
        endIndex = start;
        if (string.IsNullOrEmpty(text) || start < 0 || start >= text.Length) return false;
        if (start > 0 && !IsUrlBoundary(text[start - 1])) return false;
        int prefixLen = MatchesAt(text, start, HttpsPrefix) ? HttpsPrefix.Length
            : MatchesAt(text, start, HttpPrefix) ? HttpPrefix.Length
            : 0;
        if (prefixLen == 0) return false;

        int end = start;
        while (end < text.Length && !IsTokenStop(text[end])) end++;
        while (end > start + prefixLen && ShouldTrimTail(text, start, end)) end--;
        if (end <= start + prefixLen) return false;

        url = text[start..end];
        endIndex = end;
        return true;
    }

    /// <summary>尝试在 <paramref name="start"/> 处匹配一个裸 mailto 链接（供 Markdown 行内解析复用）。</summary>
    public static bool TryMatchMailto(string? text, int start, out string url, out int endIndex)
    {
        url = string.Empty;
        endIndex = start;
        if (string.IsNullOrEmpty(text) || start < 0 || start >= text.Length) return false;
        if (start > 0 && !IsUrlBoundary(text[start - 1])) return false;
        if (!MatchesAt(text, start, MailtoPrefix)) return false;
        int prefixLen = MailtoPrefix.Length;

        int end = start;
        while (end < text.Length && !IsTokenStop(text[end])) end++;
        while (end > start + prefixLen && ShouldTrimTail(text, start, end)) end--;
        if (end <= start + prefixLen) return false;

        url = text[start..end];
        endIndex = end;
        return true;
    }

    /// <summary>提取文本中的所有链接与地址（按出现顺序去重）。</summary>
    public static IReadOnlyList<LinkAddress> Extract(string? text)
    {
        var results = new List<LinkAddress>();
        if (string.IsNullOrEmpty(text)) return results;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string value, LinkAddressKind kind)
        {
            string v = TrimTrailingPunctuation(value);
            if (v.Length == 0) return;
            if (seen.Add(v)) results.Add(new LinkAddress(v, kind));
        }

        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }
            if (TryMatchHttpUrl(text, i, out var url, out var urlEnd))
            {
                Add(url, LinkAddressKind.Http);
                i = UrlAdvance(text, i, url, urlEnd);
                continue;
            }
            if (TryMatchMailto(text, i, out var mail, out var mailEnd))
            {
                Add(mail, LinkAddressKind.Mailto);
                i = UrlAdvance(text, i, mail, mailEnd);
                continue;
            }
            if (c == '\\' && i + 1 < text.Length && text[i + 1] == '\\' &&
                IsPathBoundary(text, i) && TryReadUnc(text, i, out var unc, out var uncEnd))
            {
                Add(unc, LinkAddressKind.UncPath);
                i = uncEnd;
                continue;
            }
            if (IsWindowsDriveStart(text, i) && TryReadWindowsPath(text, i, out var win, out var winEnd))
            {
                Add(win, LinkAddressKind.WindowsPath);
                i = winEnd;
                continue;
            }
            if (c == '/' && IsPathBoundary(text, i) && TryReadUnixPath(text, i, out var path, out var pathEnd))
            {
                Add(path, LinkAddressKind.Path);
                i = pathEnd;
                continue;
            }
            i++;
        }
        return results;
    }

    static int UrlAdvance(string text, int start, string matched, int endIndex)
    {
        // endIndex 已排除尾部标点；直接从匹配末尾继续，让尾部标点由主循环跳过。
        return Math.Max(start + 1, endIndex);
    }

    static bool TryReadUnc(string text, int start, out string value, out int endIndex)
    {
        value = string.Empty;
        endIndex = start;
        int end = start + 2;
        while (end < text.Length && !IsPathStop(text[end])) end++;
        while (end > start + 2 && ShouldTrimTail(text, start, end)) end--;
        if (end <= start + 2) return false;
        string raw = text[start..end];
        string[] parts = raw.TrimStart('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return false;
        value = raw;
        endIndex = end;
        return true;
    }

    static bool TryReadWindowsPath(string text, int start, out string value, out int endIndex)
    {
        value = string.Empty;
        endIndex = start;
        int end = start + 3;
        while (end < text.Length && !IsPathStop(text[end])) end++;
        while (end > start + 3 && ShouldTrimTail(text, start, end)) end--;
        if (end <= start + 2) return false;
        value = text[start..end];
        endIndex = end;
        return true;
    }

    static bool TryReadUnixPath(string text, int start, out string value, out int endIndex)
    {
        value = string.Empty;
        endIndex = start;
        if (start + 1 >= text.Length) return false;
        char next = text[start + 1];
        if (next == '/' || char.IsWhiteSpace(next) || IsTokenStop(next)) return false;
        int end = start + 1;
        while (end < text.Length && IsUnixPathChar(text[end])) end++;
        while (end > start + 1 && ShouldTrimTail(text, start, end)) end--;
        if (end <= start + 2) return false;
        string raw = text[start..end];
        int slashes = 0;
        for (int i = 0; i < raw.Length; i++) if (raw[i] == '/') slashes++;
        if (slashes < 2) return false;
        // 避免把 "//" 开头或包含连续斜杠的无意义片段当成路径。
        if (raw.Contains("//", StringComparison.Ordinal)) return false;
        value = raw;
        endIndex = end;
        return true;
    }

    static bool IsWindowsDriveStart(string text, int i)
    {
        if (i + 2 >= text.Length) return false;
        char drive = text[i];
        if (!IsAsciiLetter(drive)) return false;
        if (text[i + 1] != ':') return false;
        if (text[i + 2] != '\\' && text[i + 2] != '/') return false;
        if (i > 0 && (IsAsciiAlnum(text[i - 1]) || text[i - 1] is '/' or '\\')) return false;
        return true;
    }

    static bool IsUnixPathChar(char c) =>
        char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or '/' or '~' or '+' or '@' or '%' or '=';

    static bool IsTokenStop(char c) =>
        char.IsWhiteSpace(c) || c is '<' or '>' or '"' or '\'' or '`'
            or '，' or '。' or '；' or '：' or '！' or '？' or '、' or '）' or '】' or '》';

    static bool IsPathStop(char c) =>
        char.IsWhiteSpace(c) || c is '<' or '>' or '"' or '\'' or '`' or '|' or '?' or '*'
            or '，' or '。' or '；' or '：' or '！' or '？' or '、' or '）' or '】' or '》';

    static bool IsUrlBoundary(char prev) =>
        !(IsAsciiAlnum(prev) || prev is '_' or '@');

    static bool IsPathBoundary(string text, int i)
    {
        if (i == 0) return true;
        char prev = text[i - 1];
        if (IsAsciiAlnum(prev) || prev is '_' or '/' or '\\' or ':' or '.' or '-' or '+') return false;
        return true;
    }

    static bool IsAsciiLetter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';

    static bool IsAsciiAlnum(char c) => IsAsciiLetter(c) || c is >= '0' and <= '9';

    static bool MatchesAt(string text, int start, string token)
    {
        if (start < 0 || start + token.Length > text.Length) return false;
        return string.Compare(text, start, token, 0, token.Length, StringComparison.OrdinalIgnoreCase) == 0;
    }

    static bool StartsWithIgnoreCase(string text, string token) =>
        text.Length >= token.Length &&
        string.Compare(text, 0, token, 0, token.Length, StringComparison.OrdinalIgnoreCase) == 0;

    static bool ShouldTrimTail(string text, int start, int end)
    {
        if (end <= start) return false;
        char c = text[end - 1];
        if (c is '.' or ',' or ';' or ':' or '!' or '?' or '…'
            or '。' or '，' or '；' or '：' or '！' or '？' or '、') return true;
        if (c is '>' or '"' or '\'') return true;
        if (c == ')') return CountInRange(text, start, end, ')') > CountInRange(text, start, end, '(');
        if (c == ']') return CountInRange(text, start, end, ']') > CountInRange(text, start, end, '[');
        if (c == '}') return CountInRange(text, start, end, '}') > CountInRange(text, start, end, '{');
        return false;
    }

    static int CountInRange(string text, int start, int end, char value)
    {
        int count = 0;
        for (int i = start; i < end; i++) if (text[i] == value) count++;
        return count;
    }
}
