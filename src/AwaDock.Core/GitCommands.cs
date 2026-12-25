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
    public const string InvalidCommitRevError = "提交标识无效";
    public const string EmptyPatchError = "补丁内容为空或超过 1 MB 限制";

    /// <summary>提交详情探针（git show --format）使用的头部起始标记。</summary>
    public const string CommitMarker = "§AWADOCK-COMMIT§";
    public const int MaxCommitPatchChars = 64 * 1024;
    public const int MaxCommitStatChars = 12 * 1024;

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

    // ---------------------------------------------------------------- partial staging / diffs / commit detail

    /// <summary>读取单个文件的统一 Diff；staged=true 读取已暂存差异（git diff --cached）。</summary>
    public static string? GetFileDiffCommand(string? path, bool staged = false)
    {
        if (!IsSafePath(path)) return null;
        string quoted = Quote(path);
        return staged
            ? "git diff --cached --no-color -- " + quoted
            : "git diff --no-color -- " + quoted;
    }

    /// <summary>提交标识严格校验：HEAD 或 7-40 位十六进制 SHA，拒绝空白、选项与任意 shell 元字符。</summary>
    public static bool IsValidCommitRev(string? rev)
    {
        if (string.IsNullOrEmpty(rev)) return false;
        if (string.Equals(rev, "HEAD", StringComparison.Ordinal)) return true;
        if (rev.Length < 7 || rev.Length > 40) return false;
        foreach (char ch in rev)
        {
            bool hex = (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F');
            if (!hex) return false;
        }
        return true;
    }

    /// <summary>读取单个提交详情（头部字段 + diffstat + patch）的命令；非法 rev 返回 null。</summary>
    public static string? GetCommitDetailCommand(string? rev)
    {
        if (!IsValidCommitRev(rev)) return null;
        string format = "'" + CommitMarker + "%H%x1f%an%x1f%ae%x1f%aI%x1f%ar%x1f%s%x1f%b%x1e'";
        return "git --no-pager show --no-color --stat --patch --format=" + format + " " + Quote(rev);
    }

    /// <summary>
    /// 暂存单个 Hunk 的补丁命令：把补丁 Base64 写入临时文件，执行 git apply --cached，
    /// 结束后删除临时文件并返回退出码。补丁为空 / 过大 / 非文本返回 null。
    /// </summary>
    public static string? StageHunkPatch(string? patch) => BuildApplyPatchCommand(patch, reverse: false);

    /// <summary>取消暂存单个 Hunk 的补丁命令（git apply --cached --reverse）。</summary>
    public static string? UnstageHunkPatch(string? patch) => BuildApplyPatchCommand(patch, reverse: true);

    static string? BuildApplyPatchCommand(string? patch, bool reverse)
    {
        if (string.IsNullOrWhiteSpace(patch)) return null;
        if (patch.IndexOf('\0') >= 0) return null;
        byte[] bytes;
        try { bytes = Encoding.UTF8.GetBytes(patch); }
        catch { return null; }
        if (bytes.Length == 0 || bytes.Length > GitPatch.MaxPatchBytes) return null;
        string b64 = Convert.ToBase64String(bytes);
        string apply = reverse
            ? "git apply --cached --whitespace=nowarn --reverse"
            : "git apply --cached --whitespace=nowarn";
        return "$p=[IO.Path]::GetTempFileName(); [IO.File]::WriteAllBytes($p,[Convert]::FromBase64String('" + b64 +
            "')); " + apply + " $p; $c=$LASTEXITCODE; Remove-Item -LiteralPath $p -Force -ErrorAction SilentlyContinue; " +
            "if ($c -ne 0) { Write-Output ('error: git apply exit code ' + $c) }; exit $c";
    }

    /// <summary>
    /// 解析 <see cref="GetCommitDetailCommand"/> 的输出：头部字段以 \x1f 分隔、\x1e 结束；
    /// 其余为 diffstat 与 patch，按文件统计构建详细文件列表并裁剪过长文本。
    /// 对合并提交 / 二进制 / 重命名 / 仅 stat 输出保持容错。
    /// </summary>
    public static CommitDetail ParseCommitDetail(string? raw)
    {
        string text = GitPatch.NormalizeNewlines(raw);
        string sha = string.Empty, author = string.Empty, email = string.Empty;
        string date = string.Empty, relative = string.Empty, subject = string.Empty, body = string.Empty;
        string rest;
        int marker = text.IndexOf(CommitMarker, StringComparison.Ordinal);
        if (marker >= 0)
        {
            int start = marker + CommitMarker.Length;
            int end = text.IndexOf('\x1e', start);
            string headerBlock = end >= 0 ? text[start..end] : text[start..];
            rest = end >= 0 ? text[(end + 1)..] : string.Empty;
            var parts = headerBlock.Split('\u001f');
            if (parts.Length > 0) sha = parts[0].Trim();
            if (parts.Length > 1) author = parts[1].Trim();
            if (parts.Length > 2) email = parts[2].Trim();
            if (parts.Length > 3) date = parts[3].Trim();
            if (parts.Length > 4) relative = parts[4].Trim();
            if (parts.Length > 5) subject = parts[5];
            if (parts.Length > 6)
            {
                var bodyParts = new string[parts.Length - 6];
                Array.Copy(parts, 6, bodyParts, 0, bodyParts.Length);
                body = string.Join("\u001f", bodyParts);
            }
        }
        else
        {
            rest = text;
        }

        rest = rest.TrimStart('\n');
        string statBlock, patchBlock;
        int patchStart = FindPatchStart(rest);
        if (patchStart >= 0)
        {
            statBlock = rest[..patchStart];
            patchBlock = rest[patchStart..];
        }
        else
        {
            statBlock = rest;
            patchBlock = string.Empty;
        }
        statBlock = CleanStatBlock(statBlock);
        patchBlock = patchBlock.TrimEnd('\n');

        var files = GitPatch.DescribeChanges(patchBlock);
        if (files.Count == 0 && statBlock.Length > 0) files = ParseStatChanges(statBlock);

        bool patchTruncated = patchBlock.Length > MaxCommitPatchChars;
        bool statTruncated = statBlock.Length > MaxCommitStatChars;
        string storedPatch = patchTruncated ? ClipWithNotice(patchBlock, MaxCommitPatchChars) : patchBlock;
        string storedStat = statTruncated ? ClipWithNotice(statBlock, MaxCommitStatChars) : statBlock;
        return new CommitDetail(sha, author, email, date, relative, subject.TrimEnd(), body.Trim(),
            files, storedStat, storedPatch)
        {
            PatchTruncated = patchTruncated,
            StatTruncated = statTruncated,
        };
    }

    static int FindPatchStart(string text)
    {
        if (text.StartsWith("diff --git ", StringComparison.Ordinal)) return 0;
        int idx = text.IndexOf("\ndiff --git ", StringComparison.Ordinal);
        return idx >= 0 ? idx + 1 : -1;
    }

    static string CleanStatBlock(string block)
    {
        if (string.IsNullOrEmpty(block)) return string.Empty;
        var lines = block.Split('\n');
        int start = 0;
        while (start < lines.Length && lines[start].Trim().Length == 0) start++;
        // Git 在 --stat --patch 组合下可能在 stat 前输出一行 "---" 分隔。
        if (start < lines.Length && lines[start].Trim() == "---") start++;
        int end = lines.Length - 1;
        while (end >= start && lines[end].Trim().Length == 0) end--;
        if (end < start) return string.Empty;
        var sb = new StringBuilder();
        for (int i = start; i <= end; i++)
        {
            if (i > start) sb.Append('\n');
            sb.Append(lines[i]);
        }
        return sb.ToString();
    }

    static IReadOnlyList<CommitFileChange> ParseStatChanges(string statBlock)
    {
        var result = new List<CommitFileChange>();
        foreach (string raw in statBlock.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            int bar = line.IndexOf(" | ", StringComparison.Ordinal);
            int skip = 3;
            if (bar < 0)
            {
                bar = line.IndexOf('|');
                skip = 1;
            }
            if (bar <= 0) continue;
            string pathPart = line[..bar].Trim();
            if (pathPart.Length == 0) continue;
            string statPart = line[(bar + skip)..].Trim();
            string path = CleanStatPath(pathPart);
            if (path.Length == 0) continue;

            bool binary = statPart.StartsWith("Bin ", StringComparison.OrdinalIgnoreCase) ||
                          statPart.StartsWith("Bin\t", StringComparison.OrdinalIgnoreCase) ||
                          statPart.Contains(" bytes", StringComparison.OrdinalIgnoreCase) && statPart.Contains("->", StringComparison.Ordinal);
            if (binary)
            {
                result.Add(new CommitFileChange(path, 0, 0, "二进制"));
                continue;
            }
            int added = 0, removed = 0;
            foreach (char ch in statPart)
            {
                if (ch == '+') added++;
                else if (ch == '-') removed++;
            }
            if (added == 0 && removed == 0)
            {
                int total = ReadLeadingInt(statPart);
                if (total > 0) added = total;
            }
            result.Add(new CommitFileChange(path, added, removed, "修改"));
        }
        return result;
    }

    static string CleanStatPath(string path)
    {
        string p = GitPatch.DecodeGitPathToken(path).Trim();
        int brace = p.IndexOf('{');
        if (brace >= 0)
        {
            int close = p.IndexOf('}', brace + 1);
            if (close > brace)
            {
                string inside = p[(brace + 1)..close];
                int arrow = inside.IndexOf(" => ", StringComparison.Ordinal);
                string replacement = arrow >= 0 ? inside[(arrow + 4)..] : inside;
                p = p[..brace] + replacement + p[(close + 1)..];
                while (p.Contains("//", StringComparison.Ordinal))
                    p = p.Replace("//", "/", StringComparison.Ordinal);
            }
        }
        else
        {
            int arrow = p.IndexOf(" => ", StringComparison.Ordinal);
            if (arrow >= 0) p = p[(arrow + 4)..];
        }
        return p.Trim();
    }

    static int ReadLeadingInt(string text)
    {
        int i = 0;
        while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
        int start = i;
        while (i < text.Length && char.IsAsciiDigit(text[i])) i++;
        if (i == start) return 0;
        return int.TryParse(text.AsSpan(start, i - start), out int v) ? v : 0;
    }

    static string ClipWithNotice(string text, int max)
    {
        if (text.Length <= max) return text;
        return text[..max] + "\n…（已截断）";
    }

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

        // git commit 成功时首行形如 `[main abc1234] 提交信息`；提交信息本身可能包含
        // "failed" / "conflict" / "nothing to commit" 等词，必须先按成功处理，避免误判。
        foreach (string line in SplitLines(text))
        {
            if (line.StartsWith("[", StringComparison.Ordinal) && line.Contains(']'))
                return (true, act + "成功：" + Clip(line, 88));
        }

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
