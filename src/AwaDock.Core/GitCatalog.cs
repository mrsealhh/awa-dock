using System;
using System.Collections.Generic;
using System.Linq;

namespace AwaDock.Core;

public sealed record GitFile(string Path, string Code, string Label, string OldPath = "");

public sealed record GitCommit(
    string Sha,
    string Subject,
    string When,
    string Graph = "",
    string Refs = "",
    string Parents = "",
    string Author = "",
    string RelativeDate = "",
    string FullSha = "");

/// <summary>本地分支（来自 git for-each-ref refs/heads）。</summary>
public sealed record GitBranch(
    string Name,
    bool IsCurrent,
    string Upstream,
    string Track,
    int Ahead,
    int Behind,
    string Subject,
    string TipSha = "");

/// <summary>工作树（来自 git worktree list --porcelain）。</summary>
public sealed record GitWorktree(
    string Path,
    string Head,
    string Branch,
    bool IsMain,
    bool IsBare,
    bool IsDetached,
    bool IsPrunable);

public sealed record GitSnapshot(
    string ProjectName,
    string Root,
    bool IsDemo,
    bool IsRepo,
    string Error,
    string Branch,
    string Upstream,
    int Ahead,
    int Behind,
    IReadOnlyList<GitFile> Files,
    int Added,
    int Removed,
    string Diff,
    IReadOnlyList<GitCommit> Commits)
{
    /// <summary>本地分支列表；旧快照或测试最小输出时为空。</summary>
    public IReadOnlyList<GitBranch> Branches { get; init; } = Array.Empty<GitBranch>();

    /// <summary>工作树列表；旧快照或测试最小输出时为空。</summary>
    public IReadOnlyList<GitWorktree> Worktrees { get; init; } = Array.Empty<GitWorktree>();

    public bool Clean => Files.Count == 0;
}

/// <summary>
/// Git 面板数据：解析 `git status --porcelain=v2 --branch` / `git diff` / `git log` 输出，
/// 以及浏览器端使用的演示快照。
/// </summary>
public static class GitCatalog
{
    public const string BranchMarker = "§AWADOCK-BRANCH§";
    public const string StatusMarker = "§AWADOCK-STATUS§";
    public const string DiffMarker = "§AWADOCK-DIFF§";
    public const string LogMarker = "§AWADOCK-LOG§";
    public const string BranchListMarker = "§AWADOCK-BRANCHES§";
    public const string WorktreeMarker = "§AWADOCK-WORKTREES§";

    /// <summary>分支与工作树探针中使用的字段分隔符（git branch/for-each-ref 不展开 %x1f）。</summary>
    public const string FieldSeparator = "§AWADOCK-FS§";

    /// <summary>桌面端一次性收集 Git 状态、diff、提交图、分支与工作树的 PowerShell 脚本。</summary>
    public static string BuildProbeCommand() =>
        $"Write-Output '{BranchMarker}'; git symbolic-ref --short -q HEAD 2>$null; " +
        $"Write-Output '{StatusMarker}'; git status --porcelain=v2 --branch 2>$null; " +
        $"Write-Output '{DiffMarker}'; git --no-pager diff --no-color 2>$null; " +
        $"Write-Output '{LogMarker}'; git --no-pager log --graph --decorate=short --no-color --all -n 40 --pretty=format:'%x1e%h%x1f%H%x1f%P%x1f%an%x1f%ar%x1f%D%x1f%s' 2>$null; " +
        $"Write-Output '{BranchListMarker}'; git for-each-ref --sort=-committerdate refs/heads --format='%(HEAD){FieldSeparator}%(refname:short){FieldSeparator}%(upstream:short){FieldSeparator}%(upstream:track){FieldSeparator}%(objectname:short){FieldSeparator}%(subject)' 2>$null; " +
        $"Write-Output '{WorktreeMarker}'; git worktree list --porcelain 2>$null";

    public static GitSnapshot Parse(string raw, string projectName, string root)
    {
        string text = (raw ?? string.Empty).Replace("\r\n", "\n");
        var segments = ExtractSegments(text);
        string Get(string marker) => segments.TryGetValue(marker, out string? value) ? value : string.Empty;
        string branchOut = Get(BranchMarker).Trim();
        string statusOut = Get(StatusMarker);
        string diffOut = Get(DiffMarker).Trim();
        string logOut = Get(LogMarker).Trim();
        string branchListOut = Get(BranchListMarker);
        string worktreeOut = Get(WorktreeMarker);

        string branch = branchOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? string.Empty;
        string upstream = string.Empty;
        int ahead = 0, behind = 0;
        var files = new List<GitFile>();
        foreach (var statusEntry in statusOut.Replace("\r\n", "\n").Split('\n'))
        {
            string line = statusEntry.TrimEnd('\r');
            if (line.Length == 0) continue;
            if (line.StartsWith("# branch.head ", StringComparison.Ordinal))
            {
                branch = line[14..].Trim();
                if (branch == "(detached)") branch = "HEAD（分离）";
                continue;
            }
            if (line.StartsWith("# branch.upstream ", StringComparison.Ordinal))
            {
                upstream = line[18..].Trim();
                continue;
            }
            if (line.StartsWith("# branch.ab ", StringComparison.Ordinal))
            {
                foreach (var tok in line[12..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (tok.StartsWith('+') && int.TryParse(tok.AsSpan(1), out int a)) ahead = a;
                    if (tok.StartsWith('-') && int.TryParse(tok.AsSpan(1), out int b)) behind = b;
                }
                continue;
            }
            if (line.StartsWith("# ", StringComparison.Ordinal)) continue;
            var f = ParseFileLine(line);
            if (f is not null) files.Add(f);
        }

        var branches = ParseBranches(branchListOut);
        var worktrees = ParseWorktrees(worktreeOut);
        bool anyGit = branch.Length > 0 || files.Count > 0 || diffOut.Length > 0 || logOut.Length > 0 || branches.Count > 0 || worktrees.Count > 0;
        var commits = ParseCommits(logOut);
        var (added, removed) = DiffUtil.Stat(diffOut);
        return new GitSnapshot(projectName, root, false, anyGit, anyGit ? string.Empty : "当前文件夹不是 Git 仓库，或 git 不在 PATH 中",
            branch, upstream, ahead, behind, files, added, removed, diffOut, commits)
        {
            Branches = branches,
            Worktrees = worktrees,
        };
    }

    /// <summary>解析 git log --graph 输出（兼容旧版 3 字段非图输出）。</summary>
    static List<GitCommit> ParseCommits(string logOut)
    {
        var commits = new List<GitCommit>();
        if (logOut.Length == 0) return commits;
        foreach (var rawEntry in logOut.Split('\n'))
        {
            string logLine = rawEntry.TrimEnd('\r');
            if (logLine.Trim().Length == 0) continue;
            int rs = logLine.IndexOf('\x1e');
            if (rs < 0)
            {
                // 旧版 3 字段格式没有 \x1e 前缀；纯图形连接线（|/、|\ 等）不含 \x1f，直接跳过。
                if (logLine.IndexOf('\x1f') < 0) continue;
                var legacyParts = logLine.Split('\x1f');
                if (legacyParts.Length >= 3)
                    commits.Add(new GitCommit(legacyParts[0].Trim(), legacyParts[1], legacyParts[2].Trim()));
                else if (legacyParts[0].Trim().Length > 0)
                    commits.Add(new GitCommit(legacyParts[0].Trim(), legacyParts[^1], string.Empty));
                continue;
            }
            string graph = logLine[..rs].TrimEnd();
            string payload = logLine[(rs + 1)..];
            var parts = payload.Split('\x1f');
            if (parts.Length >= 7)
            {
                string sha = parts[0].Trim();
                if (sha.Length == 0) continue;
                string fullSha = parts[1].Trim();
                string parents = parts[2].Trim();
                string author = parts[3].Trim();
                string relative = parts[4].Trim();
                string refs = parts[5].Trim();
                string subject = parts[6];
                commits.Add(new GitCommit(sha, subject, relative, graph, refs, parents, author, relative, fullSha));
                continue;
            }
            string legacyLine = payload.Trim();
            if (legacyLine.Length == 0) continue;
            if (parts.Length >= 3)
                commits.Add(new GitCommit(parts[0].Trim(), parts[1], parts[2].Trim(), graph));
            else if (parts.Length >= 1)
                commits.Add(new GitCommit(parts[0].Trim(), parts[^1], string.Empty, graph));
        }
        return commits;
    }

    static List<GitBranch> ParseBranches(string branchListOut)
    {
        var result = new List<GitBranch>();
        if (branchListOut.Length == 0) return result;
        string[] separators = [FieldSeparator];
        foreach (var raw in branchListOut.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.Trim().Length == 0) continue;
            var p = line.Split(separators, StringSplitOptions.None);
            if (p.Length < 2) continue;
            string name = p[1].Trim();
            if (name.Length == 0) continue;
            bool current = p[0].IndexOf('*') >= 0;
            string upstream = p.Length > 2 ? p[2].Trim() : string.Empty;
            string track = p.Length > 3 ? p[3].Trim() : string.Empty;
            string tipSha = p.Length > 4 ? p[4].Trim() : string.Empty;
            string subject = p.Length > 5 ? string.Join(FieldSeparator, p[5..]).Trim() : string.Empty;
            ParseTrack(track, out int ahead, out int behind);
            result.Add(new GitBranch(name, current, upstream, track, ahead, behind, subject, tipSha));
        }
        return result;
    }

    static void ParseTrack(string track, out int ahead, out int behind)
    {
        ahead = 0;
        behind = 0;
        if (string.IsNullOrWhiteSpace(track)) return;
        string inner = track.Trim();
        if (inner.StartsWith('[')) inner = inner[1..];
        if (inner.EndsWith(']')) inner = inner[..^1];
        foreach (string rawToken in inner.Split(','))
        {
            string token = rawToken.Trim();
            if (token.StartsWith("ahead ", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(token.AsSpan(6), out int a)) ahead = a;
            else if (token.StartsWith("behind ", StringComparison.OrdinalIgnoreCase) &&
                     int.TryParse(token.AsSpan(7), out int b)) behind = b;
        }
    }

    static List<GitWorktree> ParseWorktrees(string worktreeOut)
    {
        var result = new List<GitWorktree>();
        if (worktreeOut.Length == 0) return result;

        string path = string.Empty, head = string.Empty, branch = string.Empty;
        bool bare = false, detached = false, prunable = false, hasBlock = false;

        void Flush()
        {
            if (!hasBlock) return;
            if (path.Length > 0)
            {
                string b = branch.StartsWith("refs/heads/", StringComparison.Ordinal) ? branch[11..] : branch;
                result.Add(new GitWorktree(path, head, b, result.Count == 0, bare, detached, prunable));
            }
            path = string.Empty;
            head = string.Empty;
            branch = string.Empty;
            bare = detached = prunable = false;
            hasBlock = false;
        }

        foreach (var raw in worktreeOut.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.Trim().Length == 0)
            {
                Flush();
                continue;
            }
            int space = line.IndexOf(' ');
            string key = space < 0 ? line.Trim() : line[..space].Trim();
            string value = space < 0 ? string.Empty : line[(space + 1)..].Trim();
            if (key == "worktree")
            {
                Flush();
                path = value;
                hasBlock = true;
                continue;
            }
            if (!hasBlock) continue;
            if (key == "HEAD") head = value;
            else if (key == "branch") branch = value;
            else if (key == "bare") bare = true;
            else if (key == "detached") detached = true;
            else if (key == "prunable") prunable = true;
        }
        Flush();
        return result;
    }

    /// <summary>
    /// 按「独占一行」的探针标记切分输出；避免 diff 中出现标记字符串（如修改 GitCatalog 自身）时误切分。
    /// </summary>
    static Dictionary<string, string> ExtractSegments(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var markers = new HashSet<string>(StringComparer.Ordinal)
        {
            BranchMarker, StatusMarker, DiffMarker, LogMarker, BranchListMarker, WorktreeMarker,
        };
        string? current = null;
        var lines = new List<string>();
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            if (markers.Contains(line))
            {
                if (current is not null) result[current] = string.Join("\n", lines);
                current = line;
                lines.Clear();
                continue;
            }
            if (current is not null) lines.Add(line);
        }
        if (current is not null) result[current] = string.Join("\n", lines);
        return result;
    }

    static GitFile? ParseFileLine(string line)
    {
        if (line.StartsWith("? ", StringComparison.Ordinal))
            return new GitFile(line[2..].Trim(), "??", "未跟踪");
        if (line.StartsWith("! ", StringComparison.Ordinal)) return null;
        if (line.StartsWith("1 ", StringComparison.Ordinal))
        {
            var p = line.Split(' ', 9);
            if (p.Length >= 9) return new GitFile(p[8].Trim(), p[1], LabelFor(p[1]));
            return null;
        }
        if (line.StartsWith("2 ", StringComparison.Ordinal))
        {
            var p = line.Split(' ', 10);
            if (p.Length >= 10)
            {
                string path = p[9].Trim();
                string orig = string.Empty;
                int tab = path.IndexOf('\t');
                if (tab >= 0) { orig = path[(tab + 1)..]; path = path[..tab]; }
                return new GitFile(path, p[1], LabelFor(p[1]), orig);
            }
            return null;
        }
        if (line.StartsWith("u ", StringComparison.Ordinal))
        {
            var p = line.Split(' ', 11);
            if (p.Length >= 11) return new GitFile(p[10].Trim(), p[1], "冲突");
            return null;
        }
        return null;
    }

    public static string LabelFor(string xy)
    {
        if (xy.Length < 2) return "变更";
        char x = xy[0], y = xy[1];
        if (x == 'U' || y == 'U') return "冲突";
        if (xy == "??") return "未跟踪";
        if (x == 'R' || y == 'R') return "重命名";
        if (x == 'C' || y == 'C') return "复制";
        if (x == 'A' || y == 'A') return "新增";
        if (x == 'D' || y == 'D') return "删除";
        if (x == 'M' || y == 'M') return "修改";
        if (x == 'T' || y == 'T') return "类型变更";
        return "变更";
    }

    /// <summary>浏览器 / 无进程环境下的演示快照。</summary>
    public static GitSnapshot Demo(string root = @"F:\gitlab\awa-dock")
    {
        const string diff =
            "diff --git a/src/Auth/TokenGuard.cs b/src/Auth/TokenGuard.cs\n" +
            "--- a/src/Auth/TokenGuard.cs\n" +
            "+++ b/src/Auth/TokenGuard.cs\n" +
            "@@ -18,9 +18,15 @@ public sealed class TokenGuard\n" +
            "     private readonly SemaphoreSlim _refreshLock = new(1, 1);\n" +
            "-    public async Task<bool> EnsureAsync(CancellationToken ct)\n" +
            "-    {\n" +
            "-        if (DateTimeOffset.UtcNow < _expiresAt) return true;\n" +
            "-        return await _client.RefreshAsync(ct);\n" +
            "-    }\n" +
            "+    public async Task<bool> EnsureAsync(CancellationToken ct)\n" +
            "+    {\n" +
            "+        if (DateTimeOffset.UtcNow < _expiresAt) return true;\n" +
            "+        await _refreshLock.WaitAsync(ct);\n" +
            "+        try\n" +
            "+        {\n" +
            "+            if (DateTimeOffset.UtcNow < _expiresAt) return true;\n" +
            "+            return await _client.RefreshAsync(ct);\n" +
            "+        }\n" +
            "+        finally { _refreshLock.Release(); }\n" +
            "+    }\n" +
            "diff --git a/src/Auth/TokenClient.cs b/src/Auth/TokenClient.cs\n" +
            "--- a/src/Auth/TokenClient.cs\n" +
            "+++ b/src/Auth/TokenClient.cs\n" +
            "@@ -42,5 +42,9 @@ public sealed class TokenClient\n" +
            "     public async Task<bool> RefreshAsync(CancellationToken ct)\n" +
            "     {\n" +
            "-        return result.IsSuccessStatusCode;\n" +
            "+        if (result.StatusCode == HttpStatusCode.Unauthorized)\n" +
            "+        {\n" +
            "+            _events.Publish(new SessionExpired());\n" +
            "+            return false;\n" +
            "+        }\n" +
            "+        return result.IsSuccessStatusCode;\n" +
            "     }\n";
        var files = new List<GitFile>
        {
            new("src/Auth/TokenClient.cs", ".M", "修改"),
            new("src/Auth/TokenGuard.cs", ".M", "修改"),
            new("tests/Auth.Tests/TokenGuardConcurrencyTests.cs", "A.", "新增"),
        };
        var commits = new List<GitCommit>
        {
            new("8cd913a", "feat: AwaDock 工作台停靠引擎与模板", "25 分钟前", "*", "HEAD -> feat/workbench, origin/feat/workbench", "6158042", "mrsealhh", "25 分钟前", "8cd913a0000000000000000000000000000000001"),
            new("6158042", "feat: 可拖拽分屏、浮窗吸附与标签胶囊", "1 小时前", "*", "feat/ui", "d8c5c2a", "mrsealhh", "1 小时前", "6158042000000000000000000000000000000002"),
            new("d8c5c2a", "feat: 会话流式渲染与 Agent Hub 面板", "2 小时前", "*", "", "aa0edb9", "mrsealhh", "2 小时前", "d8c5c2a0000000000000000000000000000000003"),
            new("aa0edb9", "chore: 初始化仓库与测试基线", "3 小时前", "*", "main, origin/main", "", "mrsealhh", "3 小时前", "aa0edb9000000000000000000000000000000004"),
        };
        var branches = new List<GitBranch>
        {
            new("feat/workbench", true, "origin/feat/workbench", "[ahead 2]", 2, 0, "feat: AwaDock 工作台停靠引擎与模板", "8cd913a"),
            new("feat/ui", false, "origin/feat/ui", "[ahead 1, behind 3]", 1, 3, "feat: 可拖拽分屏、浮窗吸附与标签胶囊", "6158042"),
            new("main", false, "", "", 0, 0, "chore: 初始化仓库与测试基线", "aa0edb9"),
        };
        string rootTrim = root.TrimEnd('\\', '/');
        var worktrees = new List<GitWorktree>
        {
            new(rootTrim, "aa0edb9", "main", true, false, false, false),
            new(rootTrim + "-wt-feat-workbench", "8cd913a", "feat/workbench", false, false, false, false),
        };
        return new GitSnapshot("awa-dock", root, true, true, string.Empty, "feat/workbench", "origin/feat/workbench", 2, 0,
            files, 20, 9, diff, commits)
        {
            Branches = branches,
            Worktrees = worktrees,
        };
    }
}
