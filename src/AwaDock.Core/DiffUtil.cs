using System;
using System.Collections.Generic;
using System.Text;

namespace AwaDock.Core;

public enum DiffLineKind
{
    File,
    Hunk,
    Add,
    Remove,
    Context,
    Meta,
}

/// <summary>一行统一 Diff（带旧 / 新行号，便于渲染行号栏）。</summary>
public readonly record struct DiffLine(DiffLineKind Kind, string Text, int? OldNo, int? NewNo);

/// <summary>Unified diff 解析与统计：用于工具卡片、Changes 面板与会话增删行数汇总。</summary>
public static class DiffUtil
{
    public static (int Added, int Removed) Stat(string? diff)
    {
        if (string.IsNullOrEmpty(diff)) return (0, 0);
        int added = 0, removed = 0;
        string[] lines = diff.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string raw = lines[i];
            // 文件头只在 `--- ` 紧跟 `+++ ` 时成立；hunk 中删除以 `--` 开头的行会产出 `---...`，
            // 新增以 `++` 开头的行会产出 `+++...`，不能误当成文件头吞掉。
            if (raw.StartsWith("--- ", StringComparison.Ordinal) && i + 1 < lines.Length &&
                lines[i + 1].StartsWith("+++ ", StringComparison.Ordinal))
            {
                i++;
                continue;
            }
            if (raw.StartsWith("+++ ", StringComparison.Ordinal) && i > 0 &&
                lines[i - 1].StartsWith("--- ", StringComparison.Ordinal))
                continue;
            if (raw.StartsWith('+')) added++;
            else if (raw.StartsWith('-')) removed++;
        }
        return (added, removed);
    }

    public static bool LooksLikeDiff(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        return text.Contains("@@ -", StringComparison.Ordinal) && (text.Contains("\n+++ ", StringComparison.Ordinal) || text.StartsWith("+++ ", StringComparison.Ordinal));
    }

    /// <summary>解析 unified diff 为带行号的展示行。对只含 +/- 的片段也尽力给出上下文行号。</summary>
    public static IReadOnlyList<DiffLine> Parse(string? diff)
    {
        var list = new List<DiffLine>();
        if (string.IsNullOrEmpty(diff)) return list;
        int oldNo = 0, newNo = 0;
        bool inHunk = false;
        string[] lines = diff.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        for (int li = 0; li < lines.Length; li++)
        {
            string raw = lines[li];
            string line = raw.TrimEnd('\r');
            if (IsFileHeaderPair(lines, li, line))
            {
                list.Add(new DiffLine(DiffLineKind.File, line, null, null));
                continue;
            }
            if (line.StartsWith("+++ ", StringComparison.Ordinal) && li > 0 &&
                lines[li - 1].TrimEnd('\r').StartsWith("--- ", StringComparison.Ordinal))
            {
                list.Add(new DiffLine(DiffLineKind.File, line, null, null));
                continue;
            }
            if (line.StartsWith("@@", StringComparison.Ordinal))
            {
                list.Add(new DiffLine(DiffLineKind.Hunk, line, null, null));
                (oldNo, newNo) = ParseHunkHeader(line);
                inHunk = true;
                continue;
            }
            if (line.StartsWith("diff --git", StringComparison.Ordinal) || line.StartsWith("index ", StringComparison.Ordinal) ||
                line.StartsWith("new file", StringComparison.Ordinal) || line.StartsWith("deleted file", StringComparison.Ordinal))
            {
                list.Add(new DiffLine(DiffLineKind.Meta, line, null, null));
                continue;
            }
            if (line.StartsWith('+'))
            {
                list.Add(new DiffLine(DiffLineKind.Add, line.Length > 1 ? line[1..] : string.Empty, null, inHunk ? newNo : null));
                newNo++;
                continue;
            }
            if (line.StartsWith('-'))
            {
                list.Add(new DiffLine(DiffLineKind.Remove, line.Length > 1 ? line[1..] : string.Empty, inHunk ? oldNo : null, null));
                oldNo++;
                continue;
            }
            if (line.StartsWith(' '))
            {
                list.Add(new DiffLine(DiffLineKind.Context, line.Length > 1 ? line[1..] : string.Empty, inHunk ? oldNo : null, inHunk ? newNo : null));
                oldNo++;
                newNo++;
                continue;
            }
            if (line.Length == 0)
            {
                // 末尾空行忽略；hunk 中间的空白上下文行视作上下文
                if (!inHunk) continue;
                list.Add(new DiffLine(DiffLineKind.Context, string.Empty, oldNo, newNo));
                oldNo++;
                newNo++;
                continue;
            }
            list.Add(new DiffLine(DiffLineKind.Meta, line, null, null));
        }
        return list;
    }

    static bool IsFileHeaderPair(string[] lines, int index, string line)
    {
        if (line.StartsWith("--- ", StringComparison.Ordinal) &&
            index + 1 < lines.Length &&
            lines[index + 1].TrimEnd('\r').StartsWith("+++ ", StringComparison.Ordinal))
            return true;
        return false;
    }

    static (int Old, int New) ParseHunkHeader(string line)
    {
        // @@ -a,b +c,d @@
        int minus = line.IndexOf('-');
        int plus = line.IndexOf('+', Math.Max(0, minus));
        if (minus < 0 || plus < 0) return (1, 1);
        int oldNo = ReadInt(line, minus + 1, out _);
        int newNo = ReadInt(line, plus + 1, out _);
        return (oldNo <= 0 ? 1 : oldNo, newNo <= 0 ? 1 : newNo);
    }

    static int ReadInt(string s, int start, out int end)
    {
        int i = start;
        while (i < s.Length && char.IsDigit(s[i])) i++;
        end = i;
        if (i == start) return 1;
        return int.TryParse(s.AsSpan(start, i - start), out int v) ? v : 1;
    }

    /// <summary>从 diff 中收集涉及的文件路径（去重）。</summary>
    public static IReadOnlyList<string> Files(string? diff)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(diff)) return result;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in diff.Replace("\r\n", "\n").Split('\n'))
        {
            string? path = null;
            if (raw.StartsWith("+++ b/", StringComparison.Ordinal)) path = raw[6..];
            else if (raw.StartsWith("+++ ", StringComparison.Ordinal)) path = raw[4..];
            else if (raw.StartsWith("*** Update File:", StringComparison.Ordinal) || raw.StartsWith("*** Add File:", StringComparison.Ordinal) || raw.StartsWith("*** Delete File:", StringComparison.Ordinal))
                path = raw[(raw.IndexOf(':') + 1)..].Trim();
            if (string.IsNullOrWhiteSpace(path) || path == "/dev/null") continue;
            path = path.Trim();
            if (seen.Add(path)) result.Add(path);
        }
        return result;
    }

    /// <summary>把一段统一 diff 拼成 Markdown 代码块（用于复制 / 导出）。</summary>
    public static string ToPlainText(string? diff) => (diff ?? string.Empty).Replace("\r\n", "\n").TrimEnd();
}
