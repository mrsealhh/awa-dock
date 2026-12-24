using System;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class GitCommandsTests
{
    [Fact]
    public void StageFile_QuotesPathWithSpacesAndSingleQuotes()
    {
        Assert.Equal("git add -- 'src/My File.cs'", GitCommands.StageFile("src/My File.cs"));
        Assert.Equal("git add -- 'it''s here.cs'", GitCommands.StageFile("it's here.cs"));
        Assert.Equal("git add -- '-dash.cs'", GitCommands.StageFile("-dash.cs"));
    }

    [Fact]
    public void UnstageFile_QuotesPathWithSpacesAndSingleQuotes()
    {
        Assert.Equal("git restore --staged -- 'docs/a b.md'", GitCommands.UnstageFile("docs/a b.md"));
        Assert.Equal("git restore --staged -- 'o''brien.cs'", GitCommands.UnstageFile("o'brien.cs"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a\nb")]
    [InlineData("a\rb")]
    [InlineData("a\0b")]
    public void FileCommands_RejectUnsafePaths(string? path)
    {
        Assert.Null(GitCommands.StageFile(path));
        Assert.Null(GitCommands.UnstageFile(path));
        Assert.False(GitCommands.IsSafePath(path));
    }

    [Fact]
    public void BulkAndRemoteCommands_AreFixedSafeStrings()
    {
        Assert.Equal("git add -A", GitCommands.StageAll());
        Assert.Equal("git restore --staged .", GitCommands.UnstageAll());
        Assert.Equal("git fetch --prune", GitCommands.Fetch());
        Assert.Equal("git pull --ff-only", GitCommands.Pull());
        Assert.Equal("git push", GitCommands.Push());
        Assert.Equal(GitCatalog.BuildProbeCommand(), GitCommands.Refresh());
    }

    [Fact]
    public void Quote_EscapesSingleQuotesAndNulls()
    {
        Assert.Equal("''", GitCommands.Quote(null));
        Assert.Equal("'plain'", GitCommands.Quote("plain"));
        Assert.Equal("'it''s ''quoted'''", GitCommands.Quote("it's 'quoted'"));
    }

    [Fact]
    public void Commit_EscapesQuotesAndNormalizesWhitespace()
    {
        Assert.Equal("git commit -m 'feat: add ''git'' panel'", GitCommands.Commit("feat: add 'git' panel"));
        Assert.Equal("git commit -m 'feat: x body line'", GitCommands.Commit("feat: x\n\nbody   line"));
        Assert.Equal("git commit -m 'fix: crlf cr'", GitCommands.Commit("  fix: crlf\r\ncr\r "));
        Assert.Equal("git commit -m 'tab separated'", GitCommands.Commit("tab\tseparated"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\n\t\r\n")]
    public void Commit_RejectsEmptyMessage(string? message)
    {
        Assert.Null(GitCommands.Commit(message));
        Assert.Equal(string.Empty, GitCommands.NormalizeCommitMessage(message));
        Assert.Contains("提交信息", GitCommands.EmptyCommitMessageError);
    }

    [Fact]
    public void EvaluateResult_EmptyOutput_IsSuccess()
    {
        var r = GitCommands.EvaluateResult("", "暂存");
        Assert.True(r.Success);
        Assert.Equal("暂存完成", r.Summary);
        var r2 = GitCommands.EvaluateResult(null, "");
        Assert.True(r2.Success);
        Assert.Equal("操作完成", r2.Summary);
    }

    [Theory]
    [InlineData("fatal: pathspec 'x' did not match any files", "暂存", "暂存失败", "pathspec")]
    [InlineData("error: failed to push some refs to 'origin'", "推送", "推送失败", "failed to push")]
    [InlineData("To github.com:x\n ! [rejected] main -> main (fetch first)", "推送", "推送失败", "rejected")]
    [InlineData("fatal: Not possible to fast-forward, aborting.", "拉取", "拉取失败", "fast-forward")]
    [InlineData("CONFLICT (content): Merge conflict in a.cs", "暂存", "暂存失败", "CONFLICT")]
    [InlineData("fatal: Authentication failed for 'https://example.com/repo'", "抓取", "抓取失败", "Authentication failed")]
    [InlineData("remote: Permission denied\nfatal: unable to access", "拉取", "拉取失败", "Permission denied")]
    public void EvaluateResult_FailureMarkers_ReturnFailureWithConciseSummary(string output, string action, string prefix, string expected)
    {
        var r = GitCommands.EvaluateResult(output, action);
        Assert.False(r.Success);
        Assert.StartsWith(prefix, r.Summary);
        Assert.Contains(expected, r.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EvaluateResult_NothingToCommit_IsNotAnError()
    {
        var r = GitCommands.EvaluateResult("On branch main\nnothing to commit, working tree clean", "提交");
        Assert.False(r.Success);
        Assert.Equal("没有可提交的改动", r.Summary);

        var r2 = GitCommands.EvaluateResult("On branch main\nChanges not staged for commit:\n  modified: a.cs\nno changes added to commit (use \"git add\")", "提交");
        Assert.False(r2.Success);
        Assert.Equal("没有已暂存的改动，请先暂存文件", r2.Summary);
    }

    [Fact]
    public void EvaluateResult_RecognizesSuccessPhrases()
    {
        var upToDate = GitCommands.EvaluateResult("Everything up-to-date", "推送");
        Assert.True(upToDate.Success);
        Assert.Contains("已是最新", upToDate.Summary);

        var push = GitCommands.EvaluateResult("To github.com:me/repo.git\n   abc1234..def5678  main -> main", "推送");
        Assert.True(push.Success);
        Assert.Contains("推送成功", push.Summary);
        Assert.Contains("main -> main", push.Summary);

        var fetch = GitCommands.EvaluateResult("From github.com:me/repo\n * [new branch]      feat -> origin/feat", "抓取");
        Assert.True(fetch.Success);
        Assert.Contains("抓取成功", fetch.Summary);
        Assert.Contains("origin/feat", fetch.Summary);

        var already = GitCommands.EvaluateResult("Already up to date.", "拉取");
        Assert.True(already.Success);
        Assert.Contains("已是最新", already.Summary);

        var ff = GitCommands.EvaluateResult("Updating abc..def\nFast-forward\n a.cs | 2 +-\n 1 file changed", "拉取");
        Assert.True(ff.Success);
        Assert.Contains("快进", ff.Summary);

        var commit = GitCommands.EvaluateResult("[main abc1234] feat: git actions\n 1 file changed, 2 insertions(+)", "提交");
        Assert.True(commit.Success);
        Assert.Contains("提交成功", commit.Summary);
        Assert.Contains("[main abc1234]", commit.Summary);

        var created = GitCommands.EvaluateResult(" create mode 100644 new.cs\n 1 file changed, 1 insertion(+)", "提交");
        Assert.True(created.Success);
        Assert.Contains("提交成功", created.Summary);

        var generic = GitCommands.EvaluateResult("some unexpected but harmless output", "抓取");
        Assert.True(generic.Success);
        Assert.Equal("抓取完成", generic.Summary);
    }

    [Fact]
    public void EvaluateResult_ClipsLongFailureLines()
    {
        string longLine = "error: " + new string('x', 400);
        var r = GitCommands.EvaluateResult(longLine, "提交");
        Assert.False(r.Success);
        Assert.True(r.Summary.Length < 160);
        Assert.EndsWith("…", r.Summary);
        Assert.DoesNotContain("error:", r.Summary);
    }
}
