using System;
using System.Collections.Generic;
using System.Text;

namespace AwaDock.Core;

/// <summary>
/// Git 面板交互动作对应的 PowerShell 命令构造与结果判定（纯函数，便于单测）。
/// 所有路径参数都以单引号包裹并转义，且放在 <c>--</c> 之后，避免注入与选项歧义。
/// </summary>
public static class GitCommands
{
    public const string EmptyCommitMessageError = "请输入提交信息";

    /// <summary>PowerShell 单引号字符串转义：内部的 <c>'</c> 写成 <c>''</c>。</summary>
    public static string Quote(string? value) => "'" + (value ?? string.Empty).Replace("'", "''") + "'";

    /// <summary>文件路径合法性：非空，且不含 NUL / 换行 / 回车（会破坏命令行）。</summary>
    public static bool IsSafePath(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        path.IndexOf('\0') < 0 &&
        path.IndexOf('\n') < 0 &&
        path.IndexOf('\r') < 0;

    public static string? StageFile(string? path) =>
        IsSafePath(path) ? "git add -- " + Quote(path) : null;

    public static string? UnstageFile(string? path) =>
        IsSafePath(path) ? "git restore --staged -- " + Quote(path) : null;

    public static string StageAll() => "git add -A";

    public static string UnstageAll() => "git restore --staged .";

    /// <summary>把提交信息整理成单行：CR/LF/制表符与连续空白折叠为单个空格并去除首尾空白。</summary>
    public static string NormalizeCommitMessage(string? message)
    {
        if (string.IsNullOrEmpty(message)) return string.Empty;
        var sb = new StringBuilder(message.Length);
        bool pendingSpace = false;
        foreach (char ch in message)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (sb.Length > 0) pendingSpace = true;
                continue;
            }
            if (pendingSpace)
            {
                sb.Append(' ');
                pendingSpace = false;
            }
            sb.Append(ch);
        }
        return sb.ToString();
    }

    /// <summary>提交命令；提交信息为空（或仅空白）时返回 null，并可用 <see cref="EmptyCommitMessageError"/> 提示。</summary>
    public static string? Commit(string? message)
    {
        string normalized = NormalizeCommitMessage(message);
        if (normalized.Length == 0) return null;
        return "git commit -m " + Quote(normalized);
    }

    public static string Fetch() => "git fetch --prune";

    /// <summary>仅允许快进，避免在面板里触发合并提交或冲突。</summary>
    public static string Pull() => "git pull --ff-only";

    public static string Push() => "git push";

    public static string Refresh() => GitCatalog.BuildProbeCommand();

    static readonly string[] FailureMarkers =
    [
        "fatal:",
        "fatal ",
        "error:",
        " failed",
        "failed:",
        "conflict",
        "rejected",
        "not possible to fast-forward",
        "permission denied",
        "authentication failed",
        "could not",
        "cannot ",
        "can't ",
        "no tracking information",
        "no upstream branch",
        "not a git repository",
        "diverging branches",
    ];

    static readonly string[] NothingToCommitMarkers =
    [
        "nothing to commit",
        "nothing added to commit",
    ];

    /// <summary>
    /// 根据 git 输出判断成功 / 失败并生成简短提示。空输出（如 git add 成功）视为成功。
    /// 「nothing to commit」不属于错误，但也没有产生提交，返回 false 以便 UI 用温和提示。
    /// </summary>
    public static (bool Success, string Summary) EvaluateResult(string? output, string action)
    {
        string act = string.IsNullOrWhiteSpace(action) ? "操作" : action.Trim();
        string text = (output ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (text.Length == 0) return (true, act + "完成");

        string lower = text.ToLowerInvariant();

        foreach (string marker in NothingToCommitMarkers)
        {
            if (lower.Contains(marker, StringComparison.Ordinal))
                return (false, "没有可提交的改动");
        }
        if (lower.Contains("no changes added to commit", StringComparison.Ordinal))
            return (false, "没有已暂存的改动，请先暂存文件");

        string? failure = FirstFailureLine(text);
        if (failure is not null)
            return (false, act + "失败：" + failure);

        if (lower.Contains("everything up-to-date", StringComparison.Ordinal))
            return (true, act + "完成：已是最新，无需传输");
        if (lower.Contains("already up to date", StringComparison.Ordinal) ||
            lower.Contains("already up-to-date", StringComparison.Ordinal))
            return (true, act + "完成：已是最新");
        if (lower.Contains("fast-forward", StringComparison.Ordinal))
            return (true, act + "完成：已快进更新");

        var lines = SplitLines(text);
        foreach (string line in lines)
        {
            if (line.StartsWith("[", StringComparison.Ordinal) && line.Contains(']'))
                return (true, act + "成功：" + Clip(line, 88));
        }
        foreach (string line in lines)
        {
            if (line.Contains("->", StringComparison.Ordinal))
                return (true, act + "成功：" + Clip(line, 88));
        }
        if (lower.Contains("files changed", StringComparison.Ordinal) ||
            lower.Contains("file changed", StringComparison.Ordinal) ||
            lower.Contains("create mode", StringComparison.Ordinal) ||
            lower.Contains("delete mode", StringComparison.Ordinal) ||
            lower.Contains("switched to", StringComparison.Ordinal) ||
            lower.Contains("insertion", StringComparison.Ordinal) ||
            lower.Contains("deletion", StringComparison.Ordinal))
            return (true, act + "成功");

        return (true, act + "完成");
    }

    static string? FirstFailureLine(string text)
    {
        foreach (string line in SplitLines(text))
        {
            string lower = line.ToLowerInvariant();
            bool bad = false;
            foreach (string marker in FailureMarkers)
            {
                if (lower.Contains(marker, StringComparison.Ordinal))
                {
                    bad = true;
                    break;
                }
            }
            if (!bad) continue;
            string cleaned = line;
            if (cleaned.StartsWith("fatal:", StringComparison.OrdinalIgnoreCase)) cleaned = cleaned[6..].Trim();
            else if (cleaned.StartsWith("error:", StringComparison.OrdinalIgnoreCase)) cleaned = cleaned[6..].Trim();
            if (cleaned.Length == 0) cleaned = line;
            return Clip(cleaned, 120);
        }
        return null;
    }

    static List<string> SplitLines(string text)
    {
        var lines = new List<string>();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length > 0) lines.Add(line);
        }
        return lines;
    }

    static string Clip(string text, int max)
    {
        string one = text.Replace('\n', ' ').Replace('\r', ' ').Trim();
        return one.Length <= max ? one : one[..(max - 1)] + "…";
    }
}
