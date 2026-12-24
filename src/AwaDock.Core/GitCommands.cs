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
    public const string InvalidBranchNameError = "分支名称无效";
    public const string InvalidWorktreePathError = "工作树路径无效";

    /// <summary>PowerShell 单引号字符串转义：内部的 <c>'</c> 写成 <c>''</c>。</summary>
    public static string Quote(string? value) => "'" + (value ?? string.Empty).Replace("'", "''") + "'";

    /// <summary>文件路径合法性：非空，且不含 NUL / 换行 / 回车（会破坏命令行）。</summary>
    public static bool IsSafePath(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        path.IndexOf('\0') < 0 &&
        path.IndexOf('\n') < 0 &&
        path.IndexOf('\r') < 0;

    /// <summary>
    /// Git 分支名合法性：遵循 git check-ref-format 的核心约束，拒绝空值、空白/控制字符、
    /// 前导 '-'、'..'、'@{'、'//'、'~^:?*[\\'、以 '.' 开头或 '.'/'/'/'.lock' 结尾的组件等。
    /// </summary>
    public static bool IsValidBranchName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        if (name.Length > 255) return false;
        if (name != name.Trim()) return false;
        if (name == "@" || name.StartsWith("-", StringComparison.Ordinal)) return false;
        if (name.StartsWith("/", StringComparison.Ordinal) || name.EndsWith("/", StringComparison.Ordinal)) return false;
        if (name.StartsWith(".", StringComparison.Ordinal) || name.EndsWith(".", StringComparison.Ordinal)) return false;
        if (name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) return false;
        if (name.Contains("..", StringComparison.Ordinal)) return false;
        if (name.Contains("@{", StringComparison.Ordinal)) return false;
        if (name.Contains("//", StringComparison.Ordinal)) return false;
        foreach (char ch in name)
        {
            if (ch <= 0x20 || ch == 0x7f) return false;
            if (ch == '~' || ch == '^' || ch == ':' || ch == '?' || ch == '*' || ch == '[' || ch == '\\') return false;
        }
        foreach (string part in name.Split('/'))
        {
            if (part.Length == 0) return false;
            if (part.StartsWith(".", StringComparison.Ordinal)) return false;
            if (part.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    /// <summary>切换本地分支；分支名不合法返回 null。</summary>
    public static string? SwitchBranch(string? name) =>
        IsValidBranchName(name) ? "git switch " + Quote(name) : null;

    /// <summary>创建分支（默认创建并切换，使用 git switch -c；否则 git branch）。名称不合法返回 null。</summary>
    public static string? CreateBranch(string? name, bool checkout = true)
    {
        if (!IsValidBranchName(name)) return null;
        return checkout
            ? "git switch -c " + Quote(name)
            : "git branch " + Quote(name);
    }

    /// <summary>
    /// 在目标路径创建/检出工作树。createBranch=true 用 <c>-b</c> 新建分支，否则检出已有分支。
    /// 路径或分支不合法返回 null；参数均以单引号包裹并放在 <c>--</c> 之后。
    /// </summary>
    public static string? CreateWorktree(string? path, string? branch, bool createBranch = true)
    {
        if (!IsSafePath(path) || !IsValidBranchName(branch)) return null;
        return createBranch
            ? "git worktree add -b " + Quote(branch) + " -- " + Quote(path)
            : "git worktree add -- " + Quote(path) + " " + Quote(branch);
    }

    /// <summary>移除工作树（默认不强制）。路径不合法返回 null。</summary>
    public static string? RemoveWorktree(string? path, bool force = false)
    {
        if (!IsSafePath(path)) return null;
        return force
            ? "git worktree remove --force -- " + Quote(path)
            : "git worktree remove -- " + Quote(path);
    }

    public static string PruneWorktrees() => "git worktree prune";

    /// <summary>根据当前工作区与分支名推导默认工作树路径：<c>&lt;workspace&gt;-wt-&lt;sanitized-branch&gt;</c>。</summary>
    public static string? SuggestWorktreePath(string? workspace, string? branch)
    {
        if (!IsSafePath(workspace) || !IsValidBranchName(branch)) return null;
        var sb = new StringBuilder(branch!.Length);
        bool lastDash = false;
        foreach (char ch in branch)
        {
            bool keep = char.IsLetterOrDigit(ch) || ch == '_' || ch == '.';
            if (keep)
            {
                sb.Append(ch);
                lastDash = false;
            }
            else if (!lastDash)
            {
                sb.Append('-');
                lastDash = true;
            }
        }
        string sanitized = sb.ToString().Trim('-', '.');
        if (sanitized.Length == 0) sanitized = "worktree";
        string root = workspace!.TrimEnd('\\', '/');
        if (root.Length == 0) return null;
        return root + "-wt-" + sanitized;
    }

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
