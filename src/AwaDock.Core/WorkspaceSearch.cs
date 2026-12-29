using System;
using System.Collections.Generic;
using System.IO;

namespace AwaDock.Core;

/// <summary>工作区全文搜索命中的一行结果：相对路径、1 起始行号 / 列号与裁剪后的片段。</summary>
public sealed record WorkspaceSearchHit(string Path, int Line, int Column, string Snippet);

/// <summary>待搜索的单个文件内容文档（由宿主读取后交给纯逻辑搜索）。</summary>
public sealed record WorkspaceSearchDocument(string Path, string Text);

/// <summary>快速打开的文件匹配项（Score 越高越优先；Recent 表示最近打开 / 已打开）。</summary>
public sealed record QuickOpenMatch(string Path, int Score, bool Recent);

/// <summary>工作区全文搜索选项与上限保护。</summary>
public sealed class WorkspaceSearchOptions
{
    public int MaxFiles { get; init; } = WorkspaceSearch.DefaultMaxFiles;
    public long MaxFileBytes { get; init; } = WorkspaceSearch.DefaultMaxFileBytes;
    public int MaxResults { get; init; } = WorkspaceSearch.DefaultMaxResults;
    public int MaxLineLength { get; init; } = WorkspaceSearch.DefaultMaxLineLength;
    public int MaxSnippetLength { get; init; } = WorkspaceSearch.DefaultMaxSnippetLength;
    public bool CaseSensitive { get; init; }
}

/// <summary>
/// 工作区快速打开与全文搜索的纯逻辑：忽略二进制 / 大文件 / 忽略目录，限制文件数、单文件大小与结果条数，
/// 提供路径模糊匹配与文本行命中定位。不依赖 UI / 进程，Core 与各宿主共用。
/// </summary>
public static class WorkspaceSearch
{
    public const int DefaultMaxFiles = 160;
    public const long DefaultMaxFileBytes = 256 * 1024;
    public const int DefaultMaxResults = 80;
    public const int DefaultMaxLineLength = 4000;
    public const int DefaultMaxSnippetLength = 180;

    static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".ico", ".bmp", ".tif", ".tiff",
        ".pdf", ".zip", ".gz", ".tar", ".7z", ".rar", ".dll", ".exe", ".pdb",
        ".so", ".dylib", ".wasm", ".bin", ".class", ".jar", ".woff", ".woff2",
        ".ttf", ".otf", ".eot", ".mp3", ".mp4", ".mov", ".avi", ".wav", ".ogg",
        ".docx", ".xlsx", ".pptx", ".lock",
    };

    /// <summary>判断文件条目是否适合参与全文搜索：非目录、非忽略目录路径、非二进制扩展名且不超过单文件大小上限。</summary>
    public static bool IsSearchableEntry(WorkspaceFileEntry? entry, long maxFileBytes = DefaultMaxFileBytes)
    {
        if (entry is null || entry.IsDirectory) return false;
        if (entry.SizeBytes > maxFileBytes) return false;
        string path = WorkspaceFiles.ToDisplayPath(entry.RelativePath);
        if (path.Length == 0) return false;
        string[] segments = path.Split('/');
        for (int i = 0; i < segments.Length - 1; i++)
        {
            if (WorkspaceFiles.IsIgnoredDirectory(segments[i])) return false;
        }
        string name = segments[^1];
        if (string.Equals(name, ".git", StringComparison.OrdinalIgnoreCase)) return false;
        string ext = Path.GetExtension(name);
        if (ext.Length > 0 && BinaryExtensions.Contains(ext)) return false;
        string lang = entry.Language ?? WorkspaceFiles.LanguageFor(path);
        if (string.Equals(lang, "Binary", StringComparison.OrdinalIgnoreCase)
            || string.Equals(lang, "Image", StringComparison.OrdinalIgnoreCase)
            || string.Equals(lang, "Archive", StringComparison.OrdinalIgnoreCase)
            || string.Equals(lang, "PDF", StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    /// <summary>按原顺序过滤可搜索文件并截断到最多 maxFiles 个候选，避免一次扫描过多文件。</summary>
    public static IReadOnlyList<WorkspaceFileEntry> FilterSearchableEntries(
        IEnumerable<WorkspaceFileEntry>? files,
        int maxFiles = DefaultMaxFiles,
        long maxFileBytes = DefaultMaxFileBytes)
    {
        var list = new List<WorkspaceFileEntry>();
        if (files is null || maxFiles <= 0) return list;
        foreach (var entry in files)
        {
            if (list.Count >= maxFiles) break;
            if (IsSearchableEntry(entry, maxFileBytes)) list.Add(entry);
        }
        return list;
    }

    /// <summary>
    /// 在单个文件文本中搜索关键字：按行返回 1 起始行号 / 列号与裁剪片段，达到结果上限即停止。
    /// 命中数量会计入调用方传入的 results 已有条数，便于跨文件限制总结果数。
    /// </summary>
    public static void SearchText(
        string path,
        string? text,
        string? query,
        List<WorkspaceSearchHit> results,
        WorkspaceSearchOptions? options = null)
    {
        if (results is null) return;
        string q = (query ?? string.Empty).Trim();
        if (q.Length == 0 || string.IsNullOrEmpty(text)) return;
        if (text.IndexOf('\0') >= 0) return;
        options ??= new WorkspaceSearchOptions();
        int maxResults = options.MaxResults > 0 ? options.MaxResults : DefaultMaxResults;
        if (results.Count >= maxResults) return;
        string displayPath = WorkspaceFiles.ToDisplayPath(path);
        var comparison = options.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        int lineStart = 0;
        int lineNumber = 1;
        int length = text.Length;
        while (lineStart <= length && results.Count < maxResults)
        {
            int lineEnd = text.IndexOfAny(['\r', '\n'], lineStart);
            int nextStart;
            if (lineEnd < 0)
            {
                lineEnd = length;
                nextStart = length + 1;
            }
            else
            {
                nextStart = lineEnd + 1;
                if (text[lineEnd] == '\r' && nextStart < length && text[nextStart] == '\n') nextStart++;
            }
            int lineLength = lineEnd - lineStart;
            if (lineLength > 0)
            {
                string line = text.Substring(lineStart, lineLength);
                int columnIndex = line.IndexOf(q, comparison);
                if (columnIndex >= 0)
                {
                    int maxLine = options.MaxLineLength > 0 ? options.MaxLineLength : DefaultMaxLineLength;
                    int maxSnippet = options.MaxSnippetLength > 0 ? options.MaxSnippetLength : DefaultMaxSnippetLength;
                    string snippet = BuildSnippet(line, columnIndex, q.Length, maxLine, maxSnippet);
                    results.Add(new WorkspaceSearchHit(displayPath, lineNumber, columnIndex + 1, snippet));
                }
            }
            if (nextStart <= lineStart) break;
            lineStart = nextStart;
            lineNumber++;
        }
    }

    /// <summary>在已加载的多个文档中搜索关键字，返回受上限保护的结果列表。</summary>
    public static IReadOnlyList<WorkspaceSearchHit> SearchDocuments(
        IEnumerable<WorkspaceSearchDocument>? documents,
        string? query,
        WorkspaceSearchOptions? options = null)
    {
        var results = new List<WorkspaceSearchHit>();
        if (documents is null) return results;
        options ??= new WorkspaceSearchOptions();
        int maxResults = options.MaxResults > 0 ? options.MaxResults : DefaultMaxResults;
        string q = (query ?? string.Empty).Trim();
        if (q.Length == 0) return results;
        int seen = 0;
        int maxFiles = options.MaxFiles > 0 ? options.MaxFiles : DefaultMaxFiles;
        foreach (var doc in documents)
        {
            if (results.Count >= maxResults || seen >= maxFiles) break;
            seen++;
            int before = results.Count;
            SearchText(doc.Path, doc.Text, q, results, options);
            // SearchText 保护已有条数；若 options.MaxResults 与 maxResults 一致则无需额外截断。
            if (results.Count - before > maxResults - before)
                results.RemoveRange(before + (maxResults - before), results.Count - (before + (maxResults - before)));
        }
        return results;
    }

    /// <summary>取关键字附近的一段单行片段，压缩空白并限制长度，便于命令面板展示。</summary>
    static string BuildSnippet(string line, int columnIndex, int queryLength, int maxLineLength, int maxSnippetLength)
    {
        string source = line;
        int matchStart = columnIndex;
        if (source.Length > maxLineLength)
        {
            int windowStart = Math.Max(0, columnIndex - maxLineLength / 3);
            int windowLength = Math.Min(maxLineLength, source.Length - windowStart);
            source = source.Substring(windowStart, Math.Min(windowLength, source.Length - windowStart));
            matchStart = columnIndex - windowStart;
        }
        source = source.Trim();
        matchStart = Math.Max(0, Math.Min(matchStart, source.Length));
        if (source.Length <= maxSnippetLength)
            return source;
        int span = Math.Max(queryLength, Math.Min(maxSnippetLength, Math.Max(queryLength + 24, maxSnippetLength)));
        int start = Math.Max(0, matchStart - Math.Max(0, (span - queryLength) / 2));
        if (start + span > source.Length) start = Math.Max(0, source.Length - span);
        int len = Math.Min(span, source.Length - start);
        string slice = source.Substring(start, len);
        string prefix = start > 0 ? "…" : string.Empty;
        string suffix = start + len < source.Length ? "…" : string.Empty;
        return prefix + slice + suffix;
    }

    /// <summary>判断单行文本是否包含关键字（不区分大小写；供外部辅助调用）。</summary>
    public static bool Contains(string? line, string? query)
    {
        string q = (query ?? string.Empty).Trim();
        if (q.Length == 0 || string.IsNullOrEmpty(line)) return false;
        return line.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    // ---------------------------------------------------------------- quick open fuzzy matching

    /// <summary>
    /// 路径 / 文件名模糊匹配打分：支持空格分隔多个关键字（每个关键字都需按顺序命中）；
    /// 文件名命中、连续命中、前缀命中与更短路径得分更高；不匹配返回 -1。
    /// </summary>
    public static int FuzzyScore(string? query, string? path)
    {
        string q = (query ?? string.Empty).Trim();
        string target = WorkspaceFiles.ToDisplayPath(path);
        if (q.Length == 0) return 0;
        if (target.Length == 0) return -1;
        string[] tokens = q.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0) return 0;
        int total = 0;
        foreach (string token in tokens)
        {
            int score = ScoreToken(token, target);
            if (score < 0) return -1;
            total += score;
        }
        // 路径越短越优先，避免深层同名文件压过短路径。
        total += Math.Max(0, 80 - target.Length);
        return total;
    }

    static int ScoreToken(string token, string target)
    {
        int nameStart = target.LastIndexOf('/');
        nameStart = nameStart >= 0 ? nameStart + 1 : 0;
        string name = target[nameStart..];

        int nameExact = name.IndexOf(token, StringComparison.OrdinalIgnoreCase);
        if (nameExact >= 0)
        {
            int score = 400;
            if (nameExact == 0) score += 120;
            if (string.Equals(name, token, StringComparison.OrdinalIgnoreCase)) score += 200;
            score += Math.Max(0, 60 - name.Length);
            return score;
        }

        int nameSub = SubsequenceScore(token, name);
        int pathSub = SubsequenceScore(token, target);
        if (nameSub < 0 && pathSub < 0) return -1;
        int best = nameSub >= 0 ? nameSub + 220 : pathSub;
        // 路径目录部分命中 / 文件名子序列命中仍有区分度。
        if (pathSub >= 0 && nameSub < 0) best = pathSub;
        return best;
    }

    static int SubsequenceScore(string token, string target)
    {
        if (token.Length == 0) return 0;
        if (token.Length > target.Length) return -1;
        int score = 100;
        int ti = 0;
        int lastMatch = -1;
        int consecutive = 0;
        for (int qi = 0; qi < token.Length; qi++)
        {
            char qc = char.ToLowerInvariant(token[qi]);
            bool found = false;
            while (ti < target.Length)
            {
                char tc = char.ToLowerInvariant(target[ti]);
                bool match = qc == tc;
                if (match)
                {
                    if (lastMatch == ti - 1)
                    {
                        consecutive++;
                        score += 14 + consecutive * 4;
                    }
                    else
                    {
                        consecutive = 0;
                        score += 8;
                    }
                    if (ti == 0 || target[ti - 1] is '/' or '\\' or '_' or '-' or '.' || char.IsUpper(target[ti]))
                        score += 10;
                    lastMatch = ti;
                    ti++;
                    found = true;
                    break;
                }
                ti++;
            }
            if (!found) return -1;
        }
        // 未匹配字符间隙扣分，越紧凑越高分。
        score -= Math.Max(0, target.Length - token.Length) / 6;
        return Math.Max(1, score);
    }

    /// <summary>
    /// 按模糊匹配得分排序候选文件；最近打开 / 已打开文件获得加分并标记 Recent。
    /// 空查询返回按最近优先的候选（由调用方提供的 recent 顺序决定），最多 limit 条。
    /// </summary>
    public static IReadOnlyList<QuickOpenMatch> RankFiles(
        IEnumerable<string>? paths,
        string? query,
        IReadOnlyCollection<string>? recent = null,
        int limit = 40)
    {
        var results = new List<QuickOpenMatch>();
        if (paths is null || limit <= 0) return results;
        string q = (query ?? string.Empty).Trim();
        var recentSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var recentRank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (recent is not null)
        {
            int rank = 0;
            foreach (string r in recent)
            {
                string display = WorkspaceFiles.ToDisplayPath(r);
                if (display.Length == 0) continue;
                if (recentSet.Add(display)) recentRank[display] = rank++;
            }
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var matches = new List<(QuickOpenMatch Match, int RecentRank)>();
        if (q.Length == 0)
        {
            foreach (string raw in paths)
            {
                string path = WorkspaceFiles.ToDisplayPath(raw);
                if (path.Length == 0 || !seen.Add(path)) continue;
                bool isRecent = recentSet.Contains(path);
                if (!isRecent) continue;
                matches.Add((new QuickOpenMatch(path, 1000 - recentRank[path], true), recentRank[path]));
            }
        }
        else
        {
            foreach (string raw in paths)
            {
                string path = WorkspaceFiles.ToDisplayPath(raw);
                if (path.Length == 0 || !seen.Add(path)) continue;
                int score = FuzzyScore(q, path);
                if (score < 0) continue;
                bool isRecent = recentSet.Contains(path);
                if (isRecent) score += 600 - Math.Min(200, recentRank[path] * 10);
                matches.Add((new QuickOpenMatch(path, score, isRecent), isRecent ? recentRank[path] : int.MaxValue));
            }
        }

        matches.Sort((a, b) =>
        {
            int c = b.Match.Score.CompareTo(a.Match.Score);
            if (c != 0) return c;
            c = a.RecentRank.CompareTo(b.RecentRank);
            if (c != 0) return c;
            c = string.Compare(a.Match.Path, b.Match.Path, StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : string.CompareOrdinal(a.Match.Path, b.Match.Path);
        });

        int count = Math.Min(limit, matches.Count);
        for (int i = 0; i < count; i++) results.Add(matches[i].Match);
        return results;
    }
}

/// <summary>终端输出文本清洗：去除 ANSI 转义序列与控制字符，并裁剪超长单行。</summary>
public static class TerminalText
{
    public const int MaxLineLength = 4000;

    public static string SanitizeLine(string? text, int maxLength = MaxLineLength)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        int limit = maxLength > 0 ? maxLength : MaxLineLength;
        var sb = new System.Text.StringBuilder(Math.Min(text.Length, limit + 1));
        int i = 0;
        bool truncated = false;
        while (i < text.Length)
        {
            if (sb.Length >= limit)
            {
                truncated = true;
                break;
            }
            char c = text[i];
            if (c == '\u001b')
            {
                i = SkipEscape(text, i);
                continue;
            }
            if (c == '\u009b')
            {
                // C1 CSI
                i = SkipCsi(text, i + 1);
                continue;
            }
            if (c == '\r')
            {
                // 保留行为：单独 \r 直接丢弃（调用方按行切分）。
                i++;
                continue;
            }
            if (c < 0x20)
            {
                if (c == '\t') sb.Append("    ");
                // 其余控制字符（含 NUL / BEL / BS）丢弃。
                i++;
                continue;
            }
            if (c == 0x7F)
            {
                i++;
                continue;
            }
            sb.Append(c);
            i++;
        }
        if (truncated || sb.Length > limit)
        {
            if (limit <= 0) return string.Empty;
            if (sb.Length >= limit) sb.Length = limit - 1;
            sb.Append('…');
        }
        return sb.ToString();
    }

    static int SkipEscape(string text, int escIndex)
    {
        int i = escIndex + 1;
        if (i >= text.Length) return text.Length;
        char next = text[i];
        if (next == '[')
            return SkipCsi(text, i + 1);
        if (next == ']')
        {
            // OSC: 直到 BEL 或 ST (ESC \)
            i++;
            while (i < text.Length)
            {
                char c = text[i];
                if (c == '\u0007') return i + 1;
                if (c == '\u001b' && i + 1 < text.Length && text[i + 1] == '\\') return i + 2;
                i++;
            }
            return text.Length;
        }
        if (next == 'P' || next == '^' || next == '_' || next == 'X')
        {
            // DCS / PM / APC / SOS: 直到 ST
            i++;
            while (i < text.Length)
            {
                if (text[i] == '\u001b' && i + 1 < text.Length && text[i + 1] == '\\') return i + 2;
                i++;
            }
            return text.Length;
        }
        // 两字节转义（如 ESC c, ESC ( B 等：括号类多跳一个字符）
        i++;
        if (next is '(' or ')' or '*' or '+' or '#' or '%' && i < text.Length) i++;
        return i;
    }

    static int SkipCsi(string text, int start)
    {
        int i = start;
        while (i < text.Length)
        {
            char c = text[i];
            if (c >= 0x40 && c <= 0x7E) return i + 1;
            i++;
        }
        return text.Length;
    }
}
