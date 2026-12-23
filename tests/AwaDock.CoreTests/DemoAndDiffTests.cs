using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class DemoAndDiffTests
{
    [Fact]
    public void DemoCatalog_HasThreeRichSessions()
    {
        Assert.Equal(3, DemoCatalog.Sessions.Count);
        Assert.Equal(3, DemoCatalog.Sessions.Select(s => s.Id).Distinct().Count());
        foreach (var s in DemoCatalog.Sessions)
        {
            Assert.True(s.Items.Length >= 6);
            Assert.Contains(s.Items, i => i.Kind == ItemKind.User);
            Assert.Contains(s.Items, i => i.Kind == ItemKind.Assistant);
            Assert.Contains(s.Items, i => i.Kind == ItemKind.Tool);
            Assert.True(s.Usage.TotalTokens > 0);
        }
    }

    [Fact]
    public void DemoCatalog_AuthSession_ExercisesEveryCardType()
    {
        var auth = DemoCatalog.Sessions[0];
        Assert.Contains(auth.Items, i => i.Kind == ItemKind.Thinking);
        Assert.Contains(auth.Items, i => i.Kind == ItemKind.Tool && i.Tool == "edit" && !string.IsNullOrEmpty(i.Diff));
        Assert.Contains(auth.Items, i => i.Kind == ItemKind.Tool && i.Tool == "shell" && i.Status == ToolState.Failed);
        Assert.Contains(auth.Items, i => i.Kind == ItemKind.Tool && i.Tool == "shell" && i.Status == ToolState.Done);
        Assert.Contains(auth.Items, i => i.Kind == ItemKind.Subagent);
        Assert.Contains(auth.Items, i => i.Kind == ItemKind.Tool && i.Tool == "write");
    }

    [Fact]
    public void DemoSummary_CountsToolsFilesAndLines()
    {
        var summary = SessionSummary.From(DemoCatalog.Sessions[0].Items);
        Assert.True(summary.ToolCalls >= 9);
        Assert.Equal(1, summary.Subagents);
        Assert.True(summary.FilesChanged >= 2);
        Assert.True(summary.Added > summary.Removed);
        Assert.True(summary.Messages >= 3);
    }

    [Fact]
    public void ScriptTurn_IsMonotonicAndCompletesWithUsage()
    {
        var steps = DemoCatalog.ScriptTurn("给工作台加一个测试", 0);
        Assert.True(steps.Count >= 8);
        Assert.All(steps, s => Assert.True(s.DelayMs >= 0));
        Assert.Contains(steps, s => s.Event.Kind == AgentEventKind.Thinking);
        Assert.Contains(steps, s => s.Event.Kind == AgentEventKind.ToolStart && s.Event.ToolRaw == "edit");
        Assert.Contains(steps, s => s.Event.Kind == AgentEventKind.ToolEnd && s.Event.ToolRaw == "shell");
        var usage = steps.Last(s => s.Event.Kind == AgentEventKind.Usage).Event;
        Assert.True(usage.InputTokens > 0);
        Assert.True(usage.OutputTokens > 0);
        // 演示脚本的每个 ToolStart 都有配对的 ToolEnd
        var starts = steps.Where(s => s.Event.Kind == AgentEventKind.ToolStart).Select(s => s.Event.CallId).ToArray();
        foreach (var id in starts) Assert.Contains(steps, s => s.Event.Kind == AgentEventKind.ToolEnd && s.Event.CallId == id);
    }

    [Fact]
    public void ScriptTurn_SecondTurnHasDifferentFileAndLargerUsage()
    {
        var a = DemoCatalog.ScriptTurn("first", 0);
        var b = DemoCatalog.ScriptTurn("second", 1);
        var ua = a.Last(s => s.Event.Kind == AgentEventKind.Usage).Event;
        var ub = b.Last(s => s.Event.Kind == AgentEventKind.Usage).Event;
        Assert.True(ub.InputTokens > ua.InputTokens);
        Assert.NotEqual(
            a.First(s => s.Event.Kind == AgentEventKind.ToolEnd && s.Event.ToolRaw == "edit").Event.Input,
            b.First(s => s.Event.Kind == AgentEventKind.ToolEnd && s.Event.ToolRaw == "edit").Event.Input);
    }

    [Fact]
    public void DiffUtil_StatSkipsHeaders()
    {
        string diff = "--- a/x\n+++ b/x\n@@ -1,2 +1,2 @@\n-old\n+new\n context\n+more\n";
        var (added, removed) = DiffUtil.Stat(diff);
        Assert.Equal(2, added);
        Assert.Equal(1, removed);
        Assert.Equal((0, 0), DiffUtil.Stat(""));
        Assert.Equal((0, 0), DiffUtil.Stat(null));
    }

    [Fact]
    public void DiffUtil_ParseTracksLineNumbers()
    {
        string diff = "--- a/x.cs\n+++ b/x.cs\n@@ -10,3 +20,4 @@\n ctx\n-del\n+add1\n+add2\n tail\n";
        var lines = DiffUtil.Parse(diff);
        var ctx = lines.First(l => l.Kind == DiffLineKind.Context && l.Text == "ctx");
        Assert.Equal(10, ctx.OldNo);
        Assert.Equal(20, ctx.NewNo);
        var del = lines.First(l => l.Kind == DiffLineKind.Remove);
        Assert.Equal("del", del.Text);
        Assert.Equal(11, del.OldNo);
        var adds = lines.Where(l => l.Kind == DiffLineKind.Add).ToArray();
        Assert.Equal(2, adds.Length);
        Assert.Equal(21, adds[0].NewNo);
        Assert.Equal(22, adds[1].NewNo);
        var tail = lines.Last();
        Assert.Equal(12, tail.OldNo);
        Assert.Equal(23, tail.NewNo);
    }

    [Fact]
    public void DiffUtil_FilesFindsBothGitAndPatchPaths()
    {
        var files = DiffUtil.Files("--- a/one.cs\n+++ b/two.cs\n@@ -1 +1 @@\n-a\n+b\n");
        Assert.Contains("two.cs", files);
        var patchFiles = DiffUtil.Files("*** Update File: a.cs\n+x\n*** Add File: b.cs\n+y\n");
        Assert.Equal(["a.cs", "b.cs"], patchFiles);
    }

    [Fact]
    public void DiffUtil_LooksLikeDiffGuard()
    {
        Assert.True(DiffUtil.LooksLikeDiff("+++ b/x\n@@ -1 +1 @@\n-a\n+b"));
        Assert.False(DiffUtil.LooksLikeDiff("just some output"));
        Assert.False(DiffUtil.LooksLikeDiff(null));
    }

    [Fact]
    public void DemoCatalog_WorktreeAndReviewSeedsAreConsistent()
    {
        var worktree = DemoCatalog.Sessions[1];
        Assert.Equal(AgentEventParser.BackendClaude, worktree.BackendId);
        Assert.Equal("Claude Code", worktree.BackendLabel);
        Assert.Contains(worktree.Items, i => i.ToolTitle.Contains("WorktreeCatalog"));

        var review = DemoCatalog.Sessions[2];
        Assert.Equal(AgentEventParser.BackendCodex, review.BackendId);
        Assert.Contains(review.Items, i => i.Kind == ItemKind.Notice);
    }

    [Fact]
    public void SessionUsage_AccumulatesAndCountsTotal()
    {
        var a = new SessionUsage(10, 20, 30, 40, 50, 0.5m, 100, 1);
        var b = new SessionUsage(1, 2, 3, 4, 5, 0.25m, 300, 2);
        var sum = a.Add(b);
        Assert.Equal(11, sum.InputTokens);
        Assert.Equal(22, sum.OutputTokens);
        Assert.Equal(33, sum.CacheRead);
        Assert.Equal(44, sum.CacheWrite);
        Assert.Equal(55, sum.ReasoningTokens);
        Assert.Equal(0.75m, sum.CostUsd);
        Assert.Equal(300, sum.DurationMs);
        Assert.Equal(3, sum.Requests);
        Assert.Equal(165, sum.TotalTokens);
    }
}
