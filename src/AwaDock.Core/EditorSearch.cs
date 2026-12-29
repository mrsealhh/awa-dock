using System;
using System.Collections.Generic;
using System.Text;

namespace AwaDock.Core;

/// <summary>文件内字面量查找选项。</summary>
public readonly record struct EditorSearchOptions(bool MatchCase = false, bool WholeWord = false);

/// <summary>单次字面量匹配：<see cref="Start"/> / <see cref="Length"/> 为 0-based UTF-16 偏移，行列从 1 开始。</summary>
public sealed record EditorTextMatch(
    int Start,
    int Length,
    int Line,
    int Column,
    int EndLine,
    int EndColumn)
{
    public int End => Start + Length;
}

/// <summary>一次查找的不可变结果。匹配数或扫描文本超过上限时 <see cref="Truncated"/> 为 true。</summary>
public sealed class EditorSearchResult
{
    public static readonly EditorSearchResult Empty = new(string.Empty, Array.Empty<EditorTextMatch>(), false);

    readonly EditorTextMatch[] _matches;

    public EditorSearchResult(string? query, IReadOnlyList<EditorTextMatch>? matches, bool truncated)
    {
        Query = query ?? string.Empty;
        _matches = matches is null || matches.Count == 0
            ? Array.Empty<EditorTextMatch>()
            : CopyMatches(matches);
        Truncated = truncated;
    }

    static EditorTextMatch[] CopyMatches(IReadOnlyList<EditorTextMatch> matches)
    {
        var copy = new EditorTextMatch[matches.Count];
        for (int i = 0; i < copy.Length; i++) copy[i] = matches[i];
        return copy;
    }

    public string Query { get; }
    public IReadOnlyList<EditorTextMatch> Matches => _matches;
    public int Count => _matches.Length;
    public bool Truncated { get; }
}

/// <summary>替换动作结果；失败时 <see cref="Text"/> 始终保留原始文本，不会产生半截修改。</summary>
public sealed record EditorReplaceOutcome(
    bool Ok,
    string Text,
    int Replaced,
    bool TooManyMatches,
    string Error);

/// <summary>
/// 文件内纯逻辑查找 / 替换：字面量匹配、大小写与全词选项、循环 next/prev、保留原始行尾的替换。
/// 不依赖 UI 或正则引擎，可在 Core 中独立单元测试。
/// </summary>
public static class EditorSearch
{
    /// <summary>单次查找最多返回的匹配数；超过后标记 Truncated。</summary>
    public const int DefaultMaxMatches = 5000;

    /// <summary>单次扫描的最大字符数（编辑上限 1 MB，纯 API 额外提供保护）。</summary>
    public const int DefaultMaxTextLength = 2 * 1024 * 1024;

    public static EditorSearchResult Find(
        string? text,
        string? query,
        bool matchCase = false,
        bool wholeWord = false,
        int maxMatches = DefaultMaxMatches,
        int maxTextLength = DefaultMaxTextLength) =>
        Find(text, query, new EditorSearchOptions(matchCase, wholeWord), maxMatches, maxTextLength);

    public static EditorSearchResult Find(
        string? text,
        string? query,
        EditorSearchOptions options,
        int maxMatches = DefaultMaxMatches,
        int maxTextLength = DefaultMaxTextLength)
    {
        string source = text ?? string.Empty;
        string needle = query ?? string.Empty;
        if (needle.Length == 0 || source.Length == 0)
            return new EditorSearchResult(needle, Array.Empty<EditorTextMatch>(), false);

        if (maxMatches <= 0) maxMatches = DefaultMaxMatches;
        if (maxTextLength <= 0) maxTextLength = DefaultMaxTextLength;

        int scanLimit = source.Length;
        bool truncated = false;
        if (scanLimit > maxTextLength)
        {
            scanLimit = maxTextLength;
            truncated = true;
        }

        StringComparison comparison = options.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var raw = new List<(int Start, int Length)>();
        int pos = 0;
        int step = Math.Max(1, needle.Length);
        while (pos <= scanLimit - needle.Length)
        {
            int idx = source.IndexOf(needle, pos, scanLimit - pos, comparison);
            if (idx < 0) break;
            bool boundaryOk = !options.WholeWord
                || (!IsWordCharBefore(source, idx) && !IsWordCharAt(source, idx + needle.Length));
            if (boundaryOk)
            {
                if (raw.Count >= maxMatches)
                {
                    truncated = true;
                    break;
                }
                raw.Add((idx, needle.Length));
            }
            pos = idx + step;
        }

        if (raw.Count == 0)
            return new EditorSearchResult(needle, Array.Empty<EditorTextMatch>(), truncated);

        var matches = new EditorTextMatch[raw.Count];
        int line = 1;
        int column = 1;
        int cursorPos = 0;
        bool pendingLf = false;
        for (int i = 0; i < raw.Count; i++)
        {
            var (start, length) = raw[i];
            var startPos = MoveTo(source, start, ref cursorPos, ref line, ref column, ref pendingLf);
            var endPos = MoveTo(source, start + length, ref cursorPos, ref line, ref column, ref pendingLf);
            matches[i] = new EditorTextMatch(start, length, startPos.Line, startPos.Column, endPos.Line, endPos.Column);
        }
        return new EditorSearchResult(needle, matches, truncated);
    }

    static (int Line, int Column) MoveTo(
        string text,
        int target,
        ref int pos,
        ref int line,
        ref int column,
        ref bool pendingLf)
    {
        while (pos < target)
        {
            char c = text[pos++];
            if (c == '\r')
            {
                line++;
                column = 1;
                pendingLf = true;
            }
            else if (c == '\n')
            {
                if (!pendingLf)
                {
                    line++;
                    column = 1;
                }
                pendingLf = false;
            }
            else
            {
                column++;
                pendingLf = false;
            }
        }
        return (line, column);
    }

    static bool IsWordCharAt(string text, int index)
    {
        if ((uint)index >= (uint)text.Length) return false;
        char c = text[index];
        if (char.IsLetterOrDigit(c) || c == '_') return true;
        if (char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            return Rune.IsLetterOrDigit(new Rune(c, text[index + 1]));
        return false;
    }

    static bool IsWordCharBefore(string text, int index)
    {
        if (index <= 0 || index > text.Length) return false;
        char c = text[index - 1];
        if (char.IsLetterOrDigit(c) || c == '_') return true;
        if (char.IsLowSurrogate(c) && index - 2 >= 0 && char.IsHighSurrogate(text[index - 2]))
            return Rune.IsLetterOrDigit(new Rune(text[index - 2], c));
        return false;
    }

    /// <summary>按匹配索引循环前进 / 后退（wrap-around）。无匹配返回 -1。</summary>
    public static int StepIndex(int count, int currentIndex, bool forward)
    {
        if (count <= 0) return -1;
        if (forward)
        {
            if (currentIndex < 0 || currentIndex >= count - 1) return 0;
            return currentIndex + 1;
        }
        if (currentIndex <= 0) return count - 1;
        if (currentIndex >= count) return count - 1;
        return currentIndex - 1;
    }

    /// <summary>从字符偏移定位：向前取第一个 Start >= offset 的匹配，没有则循环到 0；向后取最后一个 Start &lt; offset 的匹配。</summary>
    public static int FindIndexAtOrAfter(EditorSearchResult? result, int offset, bool forward = true)
    {
        if (result is null || result.Count == 0) return -1;
        var matches = result.Matches;
        if (forward)
        {
            for (int i = 0; i < matches.Count; i++)
                if (matches[i].Start >= offset) return i;
            return 0;
        }
        for (int i = matches.Count - 1; i >= 0; i--)
            if (matches[i].Start < offset) return i;
        return matches.Count - 1;
    }

    /// <summary>替换指定索引的当前匹配，保留文本其余部分（包括原有 CRLF / LF / CR 行尾）。</summary>
    public static EditorReplaceOutcome ReplaceCurrent(
        string? text,
        EditorSearchResult? result,
        int index,
        string? replacement)
    {
        string source = text ?? string.Empty;
        string rep = replacement ?? string.Empty;
        if (result is null || index < 0 || index >= result.Count)
            return new EditorReplaceOutcome(false, source, 0, false, string.Empty);
        var match = result.Matches[index];
        if (match.Start < 0 || match.Length < 0 || match.End > source.Length)
            return new EditorReplaceOutcome(false, source, 0, false, string.Empty);
        string next = source[..match.Start] + rep + source[match.End..];
        return new EditorReplaceOutcome(true, next, 1, false, string.Empty);
    }

    public static EditorReplaceOutcome ReplaceAll(
        string? text,
        string? query,
        string? replacement,
        bool matchCase = false,
        bool wholeWord = false,
        int maxMatches = DefaultMaxMatches) =>
        ReplaceAll(text, query, replacement, new EditorSearchOptions(matchCase, wholeWord), maxMatches);

    /// <summary>
    /// 替换全部匹配。若匹配被截断（匹配过多或文本超长）则直接失败并保留原文，绝不只替换一部分；
    /// 空查询或无匹配返回失败且不修改文本。
    /// </summary>
    public static EditorReplaceOutcome ReplaceAll(
        string? text,
        string? query,
        string? replacement,
        EditorSearchOptions options,
        int maxMatches = DefaultMaxMatches)
    {
        string source = text ?? string.Empty;
        string needle = query ?? string.Empty;
        string rep = replacement ?? string.Empty;
        if (needle.Length == 0)
            return new EditorReplaceOutcome(false, source, 0, false, string.Empty);

        var found = Find(source, needle, options, maxMatches);
        if (found.Truncated)
            return new EditorReplaceOutcome(false, source, 0, true, "too many matches");
        if (found.Count == 0)
            return new EditorReplaceOutcome(false, source, 0, false, string.Empty);

        long estimated = (long)source.Length - (long)needle.Length * found.Count + (long)rep.Length * found.Count;
        if (estimated < 0 || estimated > int.MaxValue)
            return new EditorReplaceOutcome(false, source, 0, false, "text too large");
        var sb = new StringBuilder((int)Math.Min(int.MaxValue, Math.Max(0, estimated)));
        int cursor = 0;
        var matches = found.Matches;
        for (int i = 0; i < matches.Count; i++)
        {
            var match = matches[i];
            if (match.Start < cursor || match.End > source.Length)
                return new EditorReplaceOutcome(false, source, 0, false, "invalid match range");
            sb.Append(source, cursor, match.Start - cursor);
            sb.Append(rep);
            cursor = match.End;
        }
        sb.Append(source, cursor, source.Length - cursor);
        return new EditorReplaceOutcome(true, sb.ToString(), matches.Count, false, string.Empty);
    }
}
