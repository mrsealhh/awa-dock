using System;
using System.Collections.Generic;
using System.Linq;

namespace AwaDock.Core;

public sealed record GitFile(string Path, string Code, string Label, string OldPath = "");

public sealed record GitCommit(string Sha, string Subject, string When);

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

    /// <summary>桌面端一次性收集 Git 状态与 diff 的 PowerShell 脚本。</summary>
    public static string BuildProbeCommand() =>
        $"Write-Output '{BranchMarker}'; git symbolic-ref --short -q HEAD 2>$null; " +
        $"Write-Output '{StatusMarker}'; git status --porcelain=v2 --branch 2>$null; " +
        $"Write-Output '{DiffMarker}'; git --no-pager diff --no-color 2>$null; " +
        $"Write-Output '{LogMarker}'; git --no-pager log -8 --pretty=format:'%h%x1f%s%x1f%ar' 2>$null";

    public static GitSnapshot Parse(string raw, string projectName, string root)
    {
        string text = (raw ?? string.Empty).Replace("\r\n", "\n");
        string branchOut = Segment(text, BranchMarker, StatusMarker).Trim();
        string statusOut = Segment(text, StatusMarker, DiffMarker);
        string diffOut = Segment(text, DiffMarker, LogMarker).Trim();
        string logOut = SegmentAfter(text, LogMarker).Trim();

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

        bool anyGit = branch.Length > 0 || files.Count > 0 || diffOut.Length > 0 || logOut.Length > 0;
        var commits = new List<GitCommit>();
        foreach (var logEntry in logOut.Split('\n'))
        {
            string logLine = logEntry.Trim();
            if (logLine.Length == 0) continue;
            var parts = logLine.Split('\x1f');
            if (parts.Length >= 3) commits.Add(new GitCommit(parts[0], parts[1], parts[2]));
            else if (parts.Length >= 1) commits.Add(new GitCommit(parts[0], parts[^1], string.Empty));
        }
        var (added, removed) = DiffUtil.Stat(diffOut);
        return new GitSnapshot(projectName, root, false, anyGit, anyGit ? string.Empty : "当前文件夹不是 Git 仓库，或 git 不在 PATH 中",
            branch, upstream, ahead, behind, files, added, removed, diffOut, commits);
    }

    static string Segment(string text, string startMarker, string endMarker)
    {
        int a = text.IndexOf(startMarker, StringComparison.Ordinal);
        if (a < 0) return string.Empty;
        a += startMarker.Length;
        int b = text.IndexOf(endMarker, a, StringComparison.Ordinal);
        if (b < 0) b = text.Length;
        return text[a..b];
    }

    static string SegmentAfter(string text, string marker)
    {
        int a = text.IndexOf(marker, StringComparison.Ordinal);
        return a < 0 ? string.Empty : text[(a + marker.Length)..];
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
            new("8cd913a", "feat: AwaDock 工作台停靠引擎与模板", "25 分钟前"),
            new("6158042", "feat: 可拖拽分屏、浮窗吸附与标签胶囊", "1 小时前"),
            new("d8c5c2a", "feat: 会话流式渲染与 Agent Hub 面板", "2 小时前"),
            new("aa0edb9", "chore: 初始化仓库与测试基线", "3 小时前"),
        };
        return new GitSnapshot("awa-dock", root, true, true, string.Empty, "feat/workbench", "origin/feat/workbench", 2, 0,
            files, 20, 9, diff, commits);
    }
}
