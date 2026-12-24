using System;
using System.Collections.Generic;
using System.Text;

namespace AwaDock.Core;

/// <summary>统一 Diff 中的单个 Hunk（包含 @@ 头与其后所有行，保留 +/-/空格/无换行标记前缀）。</summary>
public sealed record PatchHunk(string Header, IReadOnlyList<string> Lines)
{
    public int Added
    {
        get
        {
            int n = 0;
            foreach (string line in Lines)
                if (line.StartsWith('+')) n++;
            return n;
        }
    }

    public int Removed
    {
        get
        {
            int n = 0;
            foreach (string line in Lines)
                if (line.StartsWith('-')) n++;
            return n;
        }
    }

    /// <summary>Hunk 的完整文本（末尾带换行）。</summary>
    public string ToText()
    {
        var sb = new StringBuilder(Header.Length + 16);
        sb.Append(Header).Append('\n');
        foreach (string line in Lines) sb.Append(line).Append('\n');
        return sb.ToString();
    }

    /// <summary>带行号的展示行（第一行为 Hunk 头）。</summary>
    public IReadOnlyList<DiffLine> ToDiffLines() => DiffUtil.Parse(ToText());
}

/// <summary>统一 Diff 中单个文件区段：文件元数据头 + 若干 Hunk。</summary>
public sealed record PatchFile(
    string OldPath,
    string NewPath,
    IReadOnlyList<string> Header,
    IReadOnlyList<PatchHunk> Hunks)
{
    /// <summary>展示 / 操作使用的路径：优先新路径（删除文件回退旧路径）。</summary>
    public string Path => NewPath.Length > 0 ? NewPath : OldPath;

    public bool IsNew => OldPath.Length == 0 && NewPath.Length > 0;
    public bool IsDeleted => NewPath.Length == 0 && OldPath.Length > 0;
    public bool IsRename => OldPath.Length > 0 && NewPath.Length > 0 &&
        !string.Equals(OldPath, NewPath, StringComparison.Ordinal);

    public int Added
    {
        get
        {
            int n = 0;
            foreach (var h in Hunks) n += h.Added;
            return n;
        }
    }

    public int Removed
    {
        get
        {
            int n = 0;
            foreach (var h in Hunks) n += h.Removed;
            return n;
        }
    }
}

/// <summary>提交详情中的单个文件变更摘要。</summary>
public sealed record CommitFileChange(string Path, int Added, int Removed, string Status)
{
    public int Total => Added + Removed;
}

/// <summary>提交详情视图数据（作者、日期、主题/正文、文件摘要与裁剪后的 Stat / Patch 文本）。</summary>
public sealed record CommitDetail(
    string Sha,
    string Author,
    string Email,
    string Date,
    string RelativeDate,
    string Subject,
    string Body,
    IReadOnlyList<CommitFileChange> Files,
    string Stat,
    string Patch)
{
    public bool PatchTruncated { get; init; }
    public bool StatTruncated { get; init; }
    public bool HasTextPatch => Patch.Length > 0;
}

/// <summary>多文件 Hunk 选择项（用于一次构造跨文件补丁）。</summary>
public readonly record struct PatchSelection(PatchFile File, int HunkIndex);

/// <summary>
/// 统一 Diff 解析与 Hunk 级补丁构造：
/// 把 <c>git diff</c> 输出拆成文件区段（保留全部元数据头）与 Hunk 列表，并能只取指定 Hunk
/// 重新拼出可被 <c>git apply --cached</c> 应用的合法 unified diff。
/// 纯文本处理、AOT 安全、无正则回溯。
/// </summary>
public sealed class GitPatch
{
    /// <summary>单个补丁允许的最大 UTF-8 字节数（1 MB），防止误构造超大命令行 / 临时文件。</summary>
    public const int MaxPatchBytes = 1024 * 1024;

    public static readonly GitPatch Empty = new(Array.Empty<PatchFile>());

    public IReadOnlyList<PatchFile> Files { get; }

    public bool IsEmpty => Files.Count == 0;

    public GitPatch(IReadOnlyList<PatchFile> files)
    {
        Files = files ?? Array.Empty<PatchFile>();
    }

    // ---------------------------------------------------------------- parse

    /// <summary>
    /// 解析统一 Diff 文本（CRLF / CR 归一化为 LF）。支持多文件、带空格 / 引号路径、新增、删除、
    /// 重命名 / 复制元数据、无换行标记与纯 unified diff；二进制区段被忽略（不进入 Files）。
    /// </summary>
    public static GitPatch Parse(string? raw)
    {
        string text = NormalizeNewlines(raw);
        if (text.Length == 0) return Empty;
        var lines = SplitLines(text);
        var files = new List<PatchFile>();
        int i = 0;
        while (i < lines.Count)
        {
            string line = lines[i];
            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                int start = i;
                i++;
                while (i < lines.Count && !lines[i].StartsWith("diff --git ", StringComparison.Ordinal)) i++;
                var section = new List<string>(i - start);
                for (int k = start; k < i; k++) section.Add(lines[k]);
                var file = ParseSectionSlice(section);
                if (file is not null) files.Add(file);
                continue;
            }
            if (line.StartsWith("--- ", StringComparison.Ordinal) &&
                i + 1 < lines.Count && lines[i + 1].StartsWith("+++ ", StringComparison.Ordinal))
            {
                var header = new List<string> { line, lines[i + 1] };
                i += 2;
                var hunks = new List<PatchHunk>();
                while (i < lines.Count && lines[i].StartsWith("@@", StringComparison.Ordinal))
                    hunks.Add(ParseHunk(lines, ref i));
                var file = BuildPatchFile(header, hunks);
                if (file is not null) files.Add(file);
                continue;
            }
            i++;
        }
        return new GitPatch(files);
    }

    static PatchFile? ParseSectionSlice(IReadOnlyList<string> section)
    {
        if (section.Count == 0) return null;
        var header = new List<string>();
        int i = 0;
        bool binary = false;
        while (i < section.Count)
        {
            string line = section[i];
            if (line.StartsWith("@@", StringComparison.Ordinal)) break;
            if (IsBinaryMarker(line))
            {
                binary = true;
                break;
            }
            header.Add(line);
            i++;
        }
        if (binary) return null;
        var hunks = new List<PatchHunk>();
        while (i < section.Count && section[i].StartsWith("@@", StringComparison.Ordinal))
            hunks.Add(ParseHunk(section, ref i));
        return BuildPatchFile(header, hunks);
    }

    static bool IsBinaryMarker(string line) =>
        line.StartsWith("GIT binary patch", StringComparison.Ordinal) ||
        line.StartsWith("Binary files ", StringComparison.Ordinal) ||
        line == "Binary files differ";

    static PatchHunk ParseHunk(IReadOnlyList<string> lines, ref int i)
    {
        string header = lines[i];
        i++;
        var body = new List<string>();
        bool countsKnown = TryParseHunkCounts(header, out int oldRemaining, out int newRemaining);
        while (i < lines.Count)
        {
            string line = lines[i];
            if (line.StartsWith("diff --git ", StringComparison.Ordinal)) break;
            if (line.StartsWith("@@", StringComparison.Ordinal)) break;
            if (line.StartsWith('\\'))
            {
                // "\ No newline at end of file" 不计入 hunk 行数，紧跟内容行保留。
                body.Add(line);
                i++;
                continue;
            }
            if (countsKnown && oldRemaining <= 0 && newRemaining <= 0) break;
            if (line.Length > 0 && (line[0] == ' ' || line[0] == '+' || line[0] == '-'))
            {
                body.Add(line);
                if (countsKnown)
                {
                    if (line[0] == ' ') { oldRemaining--; newRemaining--; }
                    else if (line[0] == '-') oldRemaining--;
                    else newRemaining--;
                }
                i++;
                continue;
            }
            if (line.Length == 0)
            {
                // 某些工具会省略空白上下文行开头的空格；在未消费完行数时按上下文补回。
                if (!countsKnown || oldRemaining > 0 || newRemaining > 0)
                {
                    body.Add(" ");
                    if (countsKnown) { oldRemaining--; newRemaining--; }
                    i++;
                    continue;
                }
            }
            break;
        }
        return new PatchHunk(header, body);
    }

    static bool TryParseHunkCounts(string header, out int oldRemaining, out int newRemaining)
    {
        oldRemaining = 0;
        newRemaining = 0;
        if (!header.StartsWith("@@", StringComparison.Ordinal)) return false;
        int minus = header.IndexOf('-', 2);
        if (minus < 0) return false;
        int plus = header.IndexOf('+', minus + 1);
        if (plus < 0) return false;
        if (!TryReadRangeCount(header, minus + 1, out oldRemaining)) return false;
        if (!TryReadRangeCount(header, plus + 1, out newRemaining)) return false;
        return true;
    }

    static bool TryReadRangeCount(string header, int start, out int count)
    {
        count = 0;
        int i = start;
        while (i < header.Length && char.IsAsciiDigit(header[i])) i++;
        if (i == start) return false;
        if (i < header.Length && header[i] == ',')
        {
            i++;
            int cStart = i;
            while (i < header.Length && char.IsAsciiDigit(header[i])) i++;
            if (i == cStart) return false;
            if (!int.TryParse(header.AsSpan(cStart, i - cStart), out count)) return false;
            return true;
        }
        count = 1;
        return true;
    }

    static PatchFile? BuildPatchFile(IReadOnlyList<string> header, IReadOnlyList<PatchHunk> hunks)
    {
        ExtractPaths(header, out string oldPath, out string newPath);
        if (oldPath.Length == 0 && newPath.Length == 0) return null;
        return new PatchFile(oldPath, newPath, header, hunks);
    }

    static void ExtractPaths(IReadOnlyList<string> header, out string oldPath, out string newPath)
    {
        oldPath = string.Empty;
        newPath = string.Empty;
        string diffGitLine = string.Empty;
        string renameFrom = string.Empty, renameTo = string.Empty;
        string copyFrom = string.Empty, copyTo = string.Empty;
        bool sawMinusPlus = false;
        bool newFileMode = false, deletedFileMode = false;

        foreach (string line in header)
        {
            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                diffGitLine = line;
            }
            else if (line.StartsWith("--- ", StringComparison.Ordinal))
            {
                oldPath = ParseDiffHeaderPath(line.AsSpan(4), "a/");
                sawMinusPlus = true;
            }
            else if (line.StartsWith("+++ ", StringComparison.Ordinal))
            {
                newPath = ParseDiffHeaderPath(line.AsSpan(4), "b/");
                sawMinusPlus = true;
            }
            else if (line.StartsWith("rename from ", StringComparison.Ordinal))
            {
                renameFrom = DecodeGitPathToken(line[12..]);
            }
            else if (line.StartsWith("rename to ", StringComparison.Ordinal))
            {
                renameTo = DecodeGitPathToken(line[10..]);
            }
            else if (line.StartsWith("copy from ", StringComparison.Ordinal))
            {
                copyFrom = DecodeGitPathToken(line[10..]);
            }
            else if (line.StartsWith("copy to ", StringComparison.Ordinal))
            {
                copyTo = DecodeGitPathToken(line[8..]);
            }
            else if (line.StartsWith("new file mode ", StringComparison.Ordinal))
            {
                newFileMode = true;
            }
            else if (line.StartsWith("deleted file mode ", StringComparison.Ordinal))
            {
                deletedFileMode = true;
            }
        }

        if (renameFrom.Length > 0) oldPath = renameFrom;
        if (renameTo.Length > 0) newPath = renameTo;
        if (copyFrom.Length > 0) oldPath = copyFrom;
        if (copyTo.Length > 0) newPath = copyTo;

        if (!sawMinusPlus && oldPath.Length == 0 && newPath.Length == 0 && diffGitLine.Length > 0)
        {
            if (TryParseDiffGitPaths(diffGitLine, out string fallbackOld, out string fallbackNew))
            {
                oldPath = fallbackOld;
                newPath = fallbackNew;
                if (newFileMode && string.Equals(oldPath, newPath, StringComparison.Ordinal)) oldPath = string.Empty;
                if (deletedFileMode && string.Equals(oldPath, newPath, StringComparison.Ordinal)) newPath = string.Empty;
            }
        }
    }

    static bool TryParseDiffGitPaths(string line, out string oldPath, out string newPath)
    {
        oldPath = string.Empty;
        newPath = string.Empty;
        if (!line.StartsWith("diff --git ", StringComparison.Ordinal)) return false;
        string rest = line[11..];
        if (rest.Length == 0) return false;
        if (rest[0] == '"')
        {
            if (!TryReadQuotedToken(rest, 0, out string first, out int next)) return false;
            while (next < rest.Length && rest[next] == ' ') next++;
            if (next >= rest.Length) return false;
            string second;
            if (rest[next] == '"')
            {
                if (!TryReadQuotedToken(rest, next, out second, out _)) return false;
            }
            else
            {
                second = rest[next..];
                if (second.StartsWith('"') && second.EndsWith('"') && second.Length >= 2)
                    second = DecodeQuoted(second[1..^1]);
            }
            oldPath = StripPrefix(DecodeGitPathToken(first), "a/");
            newPath = StripPrefix(DecodeGitPathToken(second), "b/");
            return oldPath.Length > 0 || newPath.Length > 0;
        }

        int split = rest.IndexOf(" b/", 1, StringComparison.Ordinal);
        if (split < 0)
        {
            string single = StripPrefix(rest, "a/");
            oldPath = single;
            newPath = single;
            return single.Length > 0;
        }
        oldPath = StripPrefix(rest[..split], "a/");
        newPath = rest[(split + 3)..];
        return oldPath.Length > 0 || newPath.Length > 0;
    }

    static bool TryReadQuotedToken(string s, int start, out string token, out int next)
    {
        token = string.Empty;
        next = start;
        if (start >= s.Length || s[start] != '"') return false;
        int i = start + 1;
        while (i < s.Length)
        {
            if (s[i] == '\\') { i += 2; continue; }
            if (s[i] == '"') break;
            i++;
        }
        if (i >= s.Length) return false;
        token = s[start..(i + 1)];
        next = i + 1;
        return true;
    }

    static string ParseDiffHeaderPath(ReadOnlySpan<char> raw, string prefix)
    {
        string s = raw.ToString();
        if (s.Length == 0) return string.Empty;
        if (s[0] == '"')
        {
            if (TryReadQuotedToken(s, 0, out string token, out _))
            {
                string decoded = DecodeGitPathToken(token);
                if (decoded == "/dev/null") return string.Empty;
                return StripPrefix(decoded, prefix);
            }
        }
        int tab = s.IndexOf('\t');
        if (tab >= 0) s = s[..tab];
        if (s == "/dev/null") return string.Empty;
        return StripPrefix(s, prefix);
    }

    static string StripPrefix(string path, string prefix) =>
        path.StartsWith(prefix, StringComparison.Ordinal) ? path[prefix.Length..] : path;

    internal static string DecodeGitPathToken(string token)
    {
        string t = (token ?? string.Empty).TrimEnd('\r');
        if (t.Length >= 2 && t[0] == '"' && t[^1] == '"') return DecodeQuoted(t[1..^1]);
        return t;
    }

    static string DecodeQuoted(string inner)
    {
        var sb = new StringBuilder(inner.Length);
        var pending = new List<byte>();
        void Flush()
        {
            if (pending.Count == 0) return;
            sb.Append(Encoding.UTF8.GetString(pending.ToArray()));
            pending.Clear();
        }
        for (int i = 0; i < inner.Length; i++)
        {
            char c = inner[i];
            if (c != '\\')
            {
                Flush();
                sb.Append(c);
                continue;
            }
            i++;
            if (i >= inner.Length) break;
            char e = inner[i];
            switch (e)
            {
                case 'a': Flush(); sb.Append('\a'); break;
                case 'b': Flush(); sb.Append('\b'); break;
                case 'f': Flush(); sb.Append('\f'); break;
                case 'n': Flush(); sb.Append('\n'); break;
                case 'r': Flush(); sb.Append('\r'); break;
                case 't': Flush(); sb.Append('\t'); break;
                case 'v': Flush(); sb.Append('\v'); break;
                case '\\': Flush(); sb.Append('\\'); break;
                case '"': Flush(); sb.Append('"'); break;
                case >= '0' and <= '7':
                {
                    int value = e - '0';
                    int digits = 1;
                    while (digits < 3 && i + 1 < inner.Length && inner[i + 1] >= '0' && inner[i + 1] <= '7')
                    {
                        i++;
                        value = value * 8 + (inner[i] - '0');
                        digits++;
                    }
                    pending.Add((byte)(value & 0xFF));
                    break;
                }
                default:
                    Flush();
                    sb.Append(e);
                    break;
            }
        }
        Flush();
        return sb.ToString();
    }

    // ---------------------------------------------------------------- build patch

    /// <summary>仅取单个 Hunk 构造可应用的 unified diff；索引无效、缺少文件头或超过大小上限返回 null。</summary>
    public static string? BuildHunkPatch(PatchFile? file, int hunkIndex) =>
        BuildHunksPatch(file, [hunkIndex]);

    /// <summary>
    /// 取同一文件的一个或多个 Hunk（升序去重）构造 unified diff：保留文件元数据头，
    /// 仅输出选中 Hunk，末尾保证单个换行。无效或超过 <see cref="MaxPatchBytes"/> 返回 null。
    /// </summary>
    public static string? BuildHunksPatch(PatchFile? file, IEnumerable<int>? hunkIndexes)
    {
        if (file is null || hunkIndexes is null || file.Hunks.Count == 0 || file.Header.Count == 0) return null;
        var indexes = new List<int>();
        var seen = new HashSet<int>();
        foreach (int idx in hunkIndexes)
        {
            if (idx < 0 || idx >= file.Hunks.Count || !seen.Add(idx)) continue;
            indexes.Add(idx);
        }
        if (indexes.Count == 0) return null;
        indexes.Sort();
        var sb = new StringBuilder();
        foreach (string h in file.Header) sb.Append(h).Append('\n');
        foreach (int idx in indexes)
        {
            var hunk = file.Hunks[idx];
            sb.Append(hunk.Header).Append('\n');
            foreach (string line in hunk.Lines) sb.Append(line).Append('\n');
        }
        string patch = sb.ToString();
        if (patch.Length == 0 || Encoding.UTF8.GetByteCount(patch) > MaxPatchBytes) return null;
        return patch;
    }

    /// <summary>跨多个文件选择 Hunk 拼接为单个补丁；任一项无效或总大小超限返回 null。</summary>
    public static string? BuildSelectionPatch(IEnumerable<PatchSelection>? selections)
    {
        if (selections is null) return null;
        var grouped = new List<PatchFile>();
        var byFile = new Dictionary<PatchFile, List<int>>();
        foreach (var sel in selections)
        {
            if (sel.File is null) return null;
            if (!byFile.TryGetValue(sel.File, out var list))
            {
                list = new List<int>();
                byFile[sel.File] = list;
                grouped.Add(sel.File);
            }
            list.Add(sel.HunkIndex);
        }
        if (grouped.Count == 0) return null;
        var sb = new StringBuilder();
        foreach (var file in grouped)
        {
            string? part = BuildHunksPatch(file, byFile[file]);
            if (part is null) return null;
            sb.Append(part);
        }
        string patch = sb.ToString();
        if (Encoding.UTF8.GetByteCount(patch) > MaxPatchBytes) return null;
        return patch;
    }

    // ---------------------------------------------------------------- commit file summary

    /// <summary>从提交 Patch 文本统计每个文件的增删行数与状态；二进制、重命名、新增、删除均可识别。</summary>
    public static IReadOnlyList<CommitFileChange> DescribeChanges(string? patchText)
    {
        string text = NormalizeNewlines(patchText);
        var result = new List<CommitFileChange>();
        if (text.Length == 0) return result;
        var lines = SplitLines(text);
        int i = 0;
        while (i < lines.Count)
        {
            if (!lines[i].StartsWith("diff --git ", StringComparison.Ordinal))
            {
                i++;
                continue;
            }
            int start = i;
            i++;
            while (i < lines.Count && !lines[i].StartsWith("diff --git ", StringComparison.Ordinal)) i++;
            var section = new List<string>(i - start);
            for (int k = start; k < i; k++) section.Add(lines[k]);

            bool binary = false;
            foreach (string l in section)
            {
                if (IsBinaryMarker(l)) { binary = true; break; }
            }
            if (binary)
            {
                var header = new List<string>();
                foreach (string l in section)
                {
                    if (IsBinaryMarker(l) || l.StartsWith("@@", StringComparison.Ordinal)) break;
                    header.Add(l);
                }
                ExtractPaths(header, out string oldPath, out string newPath);
                string path = newPath.Length > 0 ? newPath : oldPath;
                if (path.Length == 0 && TryParseDiffGitPaths(section[0], out string fo, out string fn))
                    path = fn.Length > 0 ? fn : fo;
                if (path.Length > 0) result.Add(new CommitFileChange(path, 0, 0, "二进制"));
                continue;
            }

            var file = ParseSectionSlice(section);
            if (file is null) continue;
            string status = DetectFileStatus(file);
            result.Add(new CommitFileChange(file.Path, file.Added, file.Removed, status));
        }
        return result;
    }

    static string DetectFileStatus(PatchFile file)
    {
        bool added = file.IsNew;
        bool deleted = file.IsDeleted;
        bool renamed = false, copied = false;
        foreach (string line in file.Header)
        {
            if (line.StartsWith("new file mode ", StringComparison.Ordinal)) added = true;
            else if (line.StartsWith("deleted file mode ", StringComparison.Ordinal)) deleted = true;
            else if (line.StartsWith("rename from ", StringComparison.Ordinal) ||
                     line.StartsWith("rename to ", StringComparison.Ordinal)) renamed = true;
            else if (line.StartsWith("copy from ", StringComparison.Ordinal) ||
                     line.StartsWith("copy to ", StringComparison.Ordinal)) copied = true;
        }
        if (added) return "新增";
        if (deleted) return "删除";
        if (renamed) return "重命名";
        if (copied) return "复制";
        return "修改";
    }

    // ---------------------------------------------------------------- helpers

    internal static string NormalizeNewlines(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        return raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    }

    static List<string> SplitLines(string normalized)
    {
        var list = new List<string>();
        int start = 0;
        for (int i = 0; i < normalized.Length; i++)
        {
            if (normalized[i] != '\n') continue;
            list.Add(normalized[start..i]);
            start = i + 1;
        }
        if (start < normalized.Length) list.Add(normalized[start..]);
        return list;
    }
}
