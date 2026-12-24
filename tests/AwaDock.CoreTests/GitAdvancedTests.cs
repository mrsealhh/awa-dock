using System;
using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class GitAdvancedTests
{
    [Fact]
    public void BuildProbeCommand_CollectsBranchesWorktreesAndGraph()
    {
        string cmd = GitCatalog.BuildProbeCommand();
        Assert.Contains(GitCatalog.BranchMarker, cmd);
        Assert.Contains(GitCatalog.LogMarker, cmd);
        Assert.Contains(GitCatalog.BranchListMarker, cmd);
        Assert.Contains(GitCatalog.WorktreeMarker, cmd);
        Assert.Contains("for-each-ref", cmd);
        Assert.Contains("refs/heads", cmd);
        Assert.Contains("worktree list --porcelain", cmd);
        Assert.Contains("--graph", cmd);
        Assert.Contains("%x1e", cmd);
    }

    [Theory]
    [InlineData("main", "git switch 'main'")]
    [InlineData("feat/git-advanced", "git switch 'feat/git-advanced'")]
    [InlineData("功能/修复", "git switch '功能/修复'")]
    [InlineData("fix/it's", "git switch 'fix/it''s'")]
    [InlineData("evil';calc", "git switch 'evil'';calc'")]
    public void SwitchBranch_BuildsQuotedCommand(string name, string expected)
    {
        Assert.True(GitCommands.IsValidBranchName(name));
        Assert.Equal(expected, GitCommands.SwitchBranch(name));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" main")]
    [InlineData("main ")]
    [InlineData("feat x")]
    [InlineData("-bad")]
    [InlineData("--help")]
    [InlineData("a..b")]
    [InlineData("a@{b")]
    [InlineData("a~b")]
    [InlineData("a^b")]
    [InlineData("a:b")]
    [InlineData("a?b")]
    [InlineData("a*b")]
    [InlineData("a[b")]
    [InlineData("a\\b")]
    [InlineData("/leading")]
    [InlineData("trailing/")]
    [InlineData(".hidden")]
    [InlineData("dir/.hidden")]
    [InlineData("trailing.")]
    [InlineData("branch.lock")]
    [InlineData("dir/foo.lock")]
    [InlineData("a//b")]
    [InlineData("@")]
    [InlineData("a\nb")]
    [InlineData("a\rb")]
    [InlineData("a\tb")]
    [InlineData("a\0b")]
    [InlineData("a\u007fb")]
    [InlineData("main; rm -rf /")]
    public void BranchValidation_RejectsInvalidNames(string? name)
    {
        Assert.False(GitCommands.IsValidBranchName(name));
        Assert.Null(GitCommands.SwitchBranch(name));
        Assert.Null(GitCommands.CreateBranch(name, true));
        Assert.Null(GitCommands.CreateBranch(name, false));
    }

    [Fact]
    public void CreateBranch_SupportsCheckoutAndBranchOnly()
    {
        Assert.Equal("git switch -c 'feat/new'", GitCommands.CreateBranch("feat/new"));
        Assert.Equal("git switch -c 'feat/new'", GitCommands.CreateBranch("feat/new", true));
        Assert.Equal("git branch 'feat/new'", GitCommands.CreateBranch("feat/new", false));
        Assert.Equal("git switch -c 'fix/it''s'", GitCommands.CreateBranch("fix/it's", true));
        Assert.Equal("git switch -c 'evil'';calc'", GitCommands.CreateBranch("evil';calc", true));
    }

    [Fact]
    public void CreateWorktree_BuildsQuotedCommandsForNewAndExistingBranches()
    {
        Assert.Equal("git worktree add -b 'feat/x' -- 'C:\\wt\\feat'",
            GitCommands.CreateWorktree(@"C:\wt\feat", "feat/x", true));
        Assert.Equal("git worktree add -- 'C:\\wt\\a b' 'feat/x'",
            GitCommands.CreateWorktree(@"C:\wt\a b", "feat/x", false));
        Assert.Equal("git worktree add -b 'fix/it''s' -- 'C:\\wt\\it''s'",
            GitCommands.CreateWorktree(@"C:\wt\it's", "fix/it's", true));
        Assert.Equal("git worktree add -b 'evil'';calc' -- 'C:\\wt\\x'",
            GitCommands.CreateWorktree(@"C:\wt\x", "evil';calc", true));
    }

    [Theory]
    [InlineData(null, "feat/x", true)]
    [InlineData("", "feat/x", true)]
    [InlineData("   ", "feat/x", true)]
    [InlineData("C:\\wt\nbad", "feat/x", true)]
    [InlineData("C:\\wt\rbad", "feat/x", true)]
    [InlineData("C:\\wt\0bad", "feat/x", true)]
    [InlineData(@"C:\wt\ok", null, true)]
    [InlineData(@"C:\wt\ok", "", true)]
    [InlineData(@"C:\wt\ok", "-bad", true)]
    [InlineData(@"C:\wt\ok", "a b", false)]
    [InlineData(@"C:\wt\ok", "a..b", false)]
    public void CreateWorktree_RejectsUnsafePathOrBranch(string? path, string? branch, bool createBranch)
    {
        Assert.Null(GitCommands.CreateWorktree(path, branch, createBranch));
    }

    [Fact]
    public void RemoveWorktree_AndPrune_BuildExpectedCommands()
    {
        Assert.Equal("git worktree remove -- 'F:\\wt\\a b'", GitCommands.RemoveWorktree(@"F:\wt\a b"));
        Assert.Equal("git worktree remove --force -- 'F:\\wt\\a b'", GitCommands.RemoveWorktree(@"F:\wt\a b", true));
        Assert.Equal("git worktree prune", GitCommands.PruneWorktrees());
        Assert.Null(GitCommands.RemoveWorktree(null));
        Assert.Null(GitCommands.RemoveWorktree(""));
        Assert.Null(GitCommands.RemoveWorktree("bad\npath"));
    }

    [Fact]
    public void SuggestWorktreePath_UsesWorkspaceSiblingAndSanitizesBranch()
    {
        Assert.Equal(@"F:\gitlab\awa-dock-wt-feat-git-advanced",
            GitCommands.SuggestWorktreePath(@"F:\gitlab\awa-dock", "feat/git-advanced"));
        Assert.Equal(@"F:/gitlab/awa-dock-wt-feat-git-advanced",
            GitCommands.SuggestWorktreePath("F:/gitlab/awa-dock/", "feat/git-advanced"));
        Assert.Equal(@"F:\repo-wt-feat-x", GitCommands.SuggestWorktreePath(@"F:\repo", "feat//x".Replace("//", "/")));
        Assert.Equal(@"F:\repo-wt-功能-修复", GitCommands.SuggestWorktreePath(@"F:\repo", "功能/修复"));
        Assert.Null(GitCommands.SuggestWorktreePath(null, "feat/x"));
        Assert.Null(GitCommands.SuggestWorktreePath("", "feat/x"));
        Assert.Null(GitCommands.SuggestWorktreePath(@"F:\repo", null));
        Assert.Null(GitCommands.SuggestWorktreePath(@"F:\repo", "-bad"));
    }

    static string FullProbe()
    {
        string sep = GitCatalog.FieldSeparator;
        return GitCatalog.BranchMarker + "\n" +
            "feat/git-advanced\n" +
            GitCatalog.StatusMarker + "\n" +
            "# branch.oid bc075c5\n" +
            "# branch.head feat/git-advanced\n" +
            "# branch.upstream origin/main\n" +
            "# branch.ab +1 -2\n" +
            "1 .M N... 100644 100644 100644 aaa bbb src/a.cs\n" +
            GitCatalog.DiffMarker + "\n" +
            "diff --git a/src/a.cs b/src/a.cs\n" +
            "--- a/src/a.cs\n" +
            "+++ b/src/a.cs\n" +
            "@@ -1 +1,2 @@\n" +
            "-old\n" +
            "+new\n" +
            "+more\n" +
            GitCatalog.LogMarker + "\n" +
            "* \u001e8cd913a\u001f8cd913a0001\u001f6158042000\u001fAlice\u001f2 hours ago\u001fHEAD -> feat/git-advanced, origin/feat/git-advanced, tag: v1.5\u001ffeat: graph\u001fextra\n" +
            "| * \u001eabc1234\u001fabc1234000\u001fcafe0000\u001f张三\u001f昨天\u001ffeat/功能\u001f中文提交\n" +
            "|/  \n" +
            "* \u001e0000001\u001f0000001full\u001f\u001fBob\u001f3 days ago\u001f\u001finit repo\n" +
            GitCatalog.BranchListMarker + "\n" +
            "*" + sep + "feat/git-advanced" + sep + "origin/main" + sep + "[ahead 1, behind 2]" + sep + "bc075c5" + sep + "refactor: probe\n" +
            " " + sep + "feat/功能" + sep + "" + sep + "" + sep + "abc1234" + sep + "中文提交\n" +
            " " + sep + "main" + sep + "origin/main" + sep + "[gone]" + sep + "def5678" + sep + "init\n" +
            GitCatalog.WorktreeMarker + "\n" +
            "worktree F:/repo\n" +
            "HEAD bc075c5ddd\n" +
            "branch refs/heads/main\n" +
            "\n" +
            "worktree F:/repo wt/feat\n" +
            "HEAD abc1234fff\n" +
            "branch refs/heads/feat/git-advanced\n" +
            "\n" +
            "worktree F:/repo-bare\n" +
            "HEAD 0000001\n" +
            "bare\n" +
            "\n" +
            "worktree F:/repo-detached\n" +
            "HEAD def5678\n" +
            "detached\n" +
            "\n" +
            "worktree F:/repo-prune\n" +
            "HEAD 1111111\n" +
            "branch refs/heads/old\n" +
            "prunable gitdir file points to non-existent location\n";
    }

    [Fact]
    public void Parse_ParsesBranchesWorktreesAndCommitGraph()
    {
        var snap = GitCatalog.Parse(FullProbe(), "repo", @"F:\repo");
        Assert.True(snap.IsRepo);
        Assert.Equal("feat/git-advanced", snap.Branch);
        Assert.Equal("origin/main", snap.Upstream);
        Assert.Equal(1, snap.Ahead);
        Assert.Equal(2, snap.Behind);
        Assert.Single(snap.Files);

        Assert.Equal(3, snap.Branches.Count);
        var cur = snap.Branches[0];
        Assert.Equal("feat/git-advanced", cur.Name);
        Assert.True(cur.IsCurrent);
        Assert.Equal("origin/main", cur.Upstream);
        Assert.Equal("[ahead 1, behind 2]", cur.Track);
        Assert.Equal(1, cur.Ahead);
        Assert.Equal(2, cur.Behind);
        Assert.Equal("bc075c5", cur.TipSha);
        Assert.Equal("refactor: probe", cur.Subject);

        var unicode = snap.Branches[1];
        Assert.Equal("feat/功能", unicode.Name);
        Assert.False(unicode.IsCurrent);
        Assert.Equal(string.Empty, unicode.Upstream);
        Assert.Equal("中文提交", unicode.Subject);

        var gone = snap.Branches[2];
        Assert.Equal("main", gone.Name);
        Assert.Equal("[gone]", gone.Track);
        Assert.Equal(0, gone.Ahead);
        Assert.Equal(0, gone.Behind);
        Assert.Equal("origin/main", gone.Upstream);

        Assert.Equal(5, snap.Worktrees.Count);
        var main = snap.Worktrees[0];
        Assert.Equal("F:/repo", main.Path);
        Assert.Equal("bc075c5ddd", main.Head);
        Assert.Equal("main", main.Branch);
        Assert.True(main.IsMain);
        Assert.False(main.IsBare);
        Assert.False(main.IsDetached);
        Assert.False(main.IsPrunable);

        var wt = snap.Worktrees[1];
        Assert.Equal("F:/repo wt/feat", wt.Path);
        Assert.Equal("feat/git-advanced", wt.Branch);
        Assert.False(wt.IsMain);

        Assert.True(snap.Worktrees[2].IsBare);
        Assert.Equal("F:/repo-bare", snap.Worktrees[2].Path);
        Assert.Equal(string.Empty, snap.Worktrees[2].Branch);

        Assert.True(snap.Worktrees[3].IsDetached);
        Assert.Equal("def5678", snap.Worktrees[3].Head);

        Assert.True(snap.Worktrees[4].IsPrunable);
        Assert.Equal("old", snap.Worktrees[4].Branch);

        Assert.Equal(3, snap.Commits.Count);
        var c0 = snap.Commits[0];
        Assert.Equal("8cd913a", c0.Sha);
        Assert.Equal("8cd913a0001", c0.FullSha);
        Assert.Equal("6158042000", c0.Parents);
        Assert.Equal("Alice", c0.Author);
        Assert.Equal("2 hours ago", c0.When);
        Assert.Equal("2 hours ago", c0.RelativeDate);
        Assert.Equal("HEAD -> feat/git-advanced, origin/feat/git-advanced, tag: v1.5", c0.Refs);
        Assert.Equal("feat: graph", c0.Subject);
        Assert.Equal("*", c0.Graph);

        var c1 = snap.Commits[1];
        Assert.Equal("abc1234", c1.Sha);
        Assert.Equal("| *", c1.Graph);
        Assert.Equal("张三", c1.Author);
        Assert.Equal("中文提交", c1.Subject);
        Assert.Equal("feat/功能", c1.Refs);

        var c2 = snap.Commits[2];
        Assert.Equal("*", c2.Graph);
        Assert.Equal(string.Empty, c2.Parents);
        Assert.Equal(string.Empty, c2.Refs);
    }

    [Fact]
    public void Parse_DetachedHead_And_EmptyRepo()
    {
        string knocked = GitCatalog.BranchMarker + "\n" +
            "\n" +
            GitCatalog.StatusMarker + "\n" +
            "# branch.head (detached)\n" +
            "# branch.upstream\n" +
            GitCatalog.DiffMarker + "\n" +
            GitCatalog.LogMarker + "\n" +
            GitCatalog.BranchListMarker + "\n" +
            " " + GitCatalog.FieldSeparator + "main" + GitCatalog.FieldSeparator + "" + GitCatalog.FieldSeparator + "" + GitCatalog.FieldSeparator + "abc" + GitCatalog.FieldSeparator + "init\n" +
            GitCatalog.WorktreeMarker + "\n" +
            "worktree F:/repo\nHEAD abc123\nbranch refs/heads/main\n\nworktree F:/repo-wt\nHEAD def456\ndetached\n";
        var detached = GitCatalog.Parse(knocked, "repo", @"F:\repo");
        Assert.True(detached.IsRepo);
        Assert.Equal("HEAD（分离）", detached.Branch);
        Assert.Single(detached.Branches);
        Assert.False(detached.Branches[0].IsCurrent);
        Assert.True(detached.Worktrees[1].IsDetached);
        Assert.Equal(string.Empty, detached.Worktrees[1].Branch);

        string emptyRepo = GitCatalog.BranchMarker + "\nmain\n" +
            GitCatalog.StatusMarker + "\n# branch.head main\n# branch.upstream\n" +
            GitCatalog.DiffMarker + "\n" +
            GitCatalog.LogMarker + "\n\n" +
            GitCatalog.BranchListMarker + "\n" +
            GitCatalog.WorktreeMarker + "\nworktree F:/empty\nHEAD 0000000000\nbranch refs/heads/main\n";
        var empty = GitCatalog.Parse(emptyRepo, "empty", @"F:\empty");
        Assert.True(empty.IsRepo);
        Assert.Equal("main", empty.Branch);
        Assert.Empty(empty.Branches);
        Assert.Empty(empty.Commits);
        Assert.Single(empty.Worktrees);

        var none = GitCatalog.Parse("", "x", @"C:\none");
        Assert.False(none.IsRepo);
        Assert.Empty(none.Branches);
        Assert.Empty(none.Worktrees);
    }

    [Fact]
    public void Parse_MalformedLines_AreIgnoredWithoutThrowing()
    {
        string sep = GitCatalog.FieldSeparator;
        string raw = GitCatalog.BranchMarker + "\nmain\n" +
            GitCatalog.StatusMarker + "\n# branch.head main\n" +
            GitCatalog.DiffMarker + "\n" +
            GitCatalog.LogMarker + "\n" +
            "not a commit line\n" +
            "* \u001e\n" +
            "* \u001eabc\u001fonly-few\n" +
            GitCatalog.BranchListMarker + "\n" +
            "garbage-without-separator\n" +
            "*" + sep + "\n" +
            "*" + sep + "valid-branch" + sep + "origin/main" + sep + "[ahead x, behind 3]" + sep + "abc" + sep + "ok subject\n" +
            GitCatalog.WorktreeMarker + "\n" +
            "HEAD orphan\n" +
            "branch refs/heads/orphan\n" +
            "\n" +
            "worktree\n" +
            "random key value\n" +
            "\n" +
            "worktree F:/real\n" +
            "HEAD 1234567\n" +
            "branch refs/heads/main\n" +
            "locked reason\n" +
            "prunable\n";

        var snap = GitCatalog.Parse(raw, "repo", @"F:\repo");
        Assert.True(snap.IsRepo);
        Assert.Single(snap.Branches);
        Assert.Equal("valid-branch", snap.Branches[0].Name);
        Assert.True(snap.Branches[0].IsCurrent);
        Assert.Equal(0, snap.Branches[0].Ahead);
        Assert.Equal(3, snap.Branches[0].Behind);

        Assert.Single(snap.Worktrees);
        Assert.Equal("F:/real", snap.Worktrees[0].Path);
        Assert.True(snap.Worktrees[0].IsMain);
        Assert.True(snap.Worktrees[0].IsPrunable);

        // 字段不足 7 个且含 \x1e 的行回退到旧 3 字段兼容逻辑；缺字段时不抛异常
        Assert.Contains(snap.Commits, c => c.Sha == "abc" && c.Subject == "only-few");
    }

    [Fact]
    public void Parse_LegacyFormat_StillWorksWithEmptyAdvancedSections()
    {
        string raw = GitCatalog.BranchMarker + "\nmain\n" +
            GitCatalog.StatusMarker + "\n# branch.head main\n" +
            GitCatalog.DiffMarker + "\n" +
            GitCatalog.LogMarker + "\n" +
            "abc1234\u001ffeat: legacy\u001f2 小时前\n" +
            "def5678\u001fchore: init\u001f昨天\n";
        var snap = GitCatalog.Parse(raw, "legacy", @"F:\legacy");
        Assert.True(snap.IsRepo);
        Assert.Equal(2, snap.Commits.Count);
        Assert.Equal("abc1234", snap.Commits[0].Sha);
        Assert.Equal("feat: legacy", snap.Commits[0].Subject);
        Assert.Equal("2 小时前", snap.Commits[0].When);
        Assert.Equal(string.Empty, snap.Commits[0].Graph);
        Assert.Equal(string.Empty, snap.Commits[0].Refs);
        Assert.Empty(snap.Branches);
        Assert.Empty(snap.Worktrees);

        var manual = new GitSnapshot("p", "root", false, false, "err", "", "", 0, 0, Array.Empty<GitFile>(), 0, 0, "", Array.Empty<GitCommit>());
        Assert.Empty(manual.Branches);
        Assert.Empty(manual.Worktrees);
    }

    [Fact]
    public void Parse_MarkerTextInsideDiff_DoesNotBreakSections()
    {
        string raw = GitCatalog.BranchMarker + "\n" +
            "feat/marker\n" +
            GitCatalog.StatusMarker + "\n" +
            "# branch.head feat/marker\n" +
            GitCatalog.DiffMarker + "\n" +
            "diff --git a/GitCatalog.cs b/GitCatalog.cs\n" +
            "--- a/GitCatalog.cs\n" +
            "+++ b/GitCatalog.cs\n" +
            "@@ -1,3 +1,4 @@\n" +
            " public const string LogMarker = \"" + GitCatalog.LogMarker + "\";\n" +
            "+public const string BranchListMarker = \"" + GitCatalog.BranchListMarker + "\";\n" +
            "+public const string WorktreeMarker = \"" + GitCatalog.WorktreeMarker + "\";\n" +
            " " + GitCatalog.WorktreeMarker + "\n" +
            GitCatalog.LogMarker + "\n" +
            "* \u001e8cd913a\u001f8cd913a0001\u001f\u001fAlice\u001fnow\u001fHEAD -> feat/marker\u001ffeat: marker\n" +
            GitCatalog.BranchListMarker + "\n" +
            "*" + GitCatalog.FieldSeparator + "feat/marker" + GitCatalog.FieldSeparator + "" + GitCatalog.FieldSeparator + "" + GitCatalog.FieldSeparator + "8cd913a" + GitCatalog.FieldSeparator + "marker\n" +
            GitCatalog.WorktreeMarker + "\n" +
            "worktree F:/repo\n" +
            "HEAD 8cd913a\n" +
            "branch refs/heads/feat/marker\n";

        var snap = GitCatalog.Parse(raw, "repo", @"F:\repo");
        Assert.True(snap.IsRepo);
        Assert.Equal("feat/marker", snap.Branch);
        Assert.Contains("BranchListMarker", snap.Diff);
        Assert.Contains("WorktreeMarker", snap.Diff);
        Assert.Single(snap.Commits);
        Assert.Equal("8cd913a", snap.Commits[0].Sha);
        Assert.Equal("feat: marker", snap.Commits[0].Subject);
        Assert.Equal("*", snap.Commits[0].Graph);
        Assert.Single(snap.Branches);
        Assert.Equal("feat/marker", snap.Branches[0].Name);
        Assert.True(snap.Branches[0].IsCurrent);
        Assert.Single(snap.Worktrees);
        Assert.Equal("F:/repo", snap.Worktrees[0].Path);
    }

    [Fact]
    public void DemoSnapshot_IncludesBranchesWorktreesAndGraphRefs()
    {
        var demo = GitCatalog.Demo();
        Assert.NotEmpty(demo.Branches);
        Assert.Contains(demo.Branches, b => b.IsCurrent && b.Name == "feat/workbench" && b.Ahead == 2);
        Assert.NotEmpty(demo.Worktrees);
        Assert.True(demo.Worktrees[0].IsMain);
        Assert.Contains(demo.Worktrees, w => !w.IsMain && w.Branch == "feat/workbench");
        Assert.All(demo.Commits, c => Assert.False(string.IsNullOrEmpty(c.Graph)));
        Assert.Contains(demo.Commits, c => c.Refs.Contains("HEAD -> feat/workbench", StringComparison.Ordinal));
        Assert.Contains(demo.Commits, c => c.Author.Length > 0);
    }
}
