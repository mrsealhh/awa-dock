using System;
using System.Collections.Generic;
using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class SessionForkTests
{
    static List<ChatItem> SampleItems() =>
    [
        ChatItem.User("iu1", "第一条"),
        new ChatItem("it1", ItemKind.Tool, Tool: "shell", ToolTitle: "dotnet test", Input: "dotnet test",
            Output: "ok", Diff: "--- a\n+++ b\n", Status: ToolState.Running, Added: 2, Removed: 1,
            DurationMs: 42, CallId: "call1", Meta: "m", Language: "csharp", TokensIn: 11, TokensOut: 22),
        ChatItem.Assistant("ia1", "回答一"),
        ChatItem.User("iu2", "第二条"),
        ChatItem.Assistant("ia2", "回答二"),
    ];

    [Fact]
    public void SliceForFork_CopiesPrefixThroughIndex()
    {
        var items = SampleItems();
        var plan = SessionFork.SliceForFork(items, 2, "原标题");

        Assert.True(plan.HasValidIndex);
        Assert.Equal(2, plan.ThroughIndex);
        Assert.Equal(3, plan.Items.Count);
        Assert.Equal(new[] { "第一条", "", "回答一" }, plan.Items.Select(i => i.Text));
        Assert.Equal("dotnet test", plan.Items[1].ToolTitle);
        Assert.Equal(new[] { ItemKind.User, ItemKind.Tool, ItemKind.Assistant }, plan.Items.Select(i => i.Kind));
        Assert.Equal("原标题 · 分支", plan.Title);
    }

    [Fact]
    public void SliceForFork_AtLastIndex_CopiesEverything()
    {
        var items = SampleItems();
        var plan = SessionFork.SliceForFork(items, items.Count - 1);

        Assert.True(plan.HasValidIndex);
        Assert.Equal(items.Count, plan.Items.Count);
        Assert.Equal(items.Select(i => i.Text), plan.Items.Select(i => i.Text));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(-100)]
    [InlineData(5)]
    [InlineData(99)]
    public void SliceForFork_OutOfRange_ReturnsInvalidAndEmpty(int index)
    {
        var items = SampleItems();
        var plan = SessionFork.SliceForFork(items, index, "原标题");

        Assert.False(plan.HasValidIndex);
        Assert.Equal(index, plan.ThroughIndex);
        Assert.Empty(plan.Items);
        Assert.Equal("原标题 · 分支", plan.Title);
    }

    [Fact]
    public void SliceForFork_EmptyOrNull_ReturnsInvalid()
    {
        var empty = SessionFork.SliceForFork(Array.Empty<ChatItem>(), 0);
        Assert.False(empty.HasValidIndex);
        Assert.Empty(empty.Items);

        var nullPlan = SessionFork.SliceForFork(null, 0);
        Assert.False(nullPlan.HasValidIndex);
        Assert.Empty(nullPlan.Items);
    }

    [Fact]
    public void CopyAllForFork_CopiesAllItems_AndAllowsEmpty()
    {
        var items = SampleItems();
        var plan = SessionFork.CopyAllForFork(items, "会话");
        Assert.True(plan.HasValidIndex);
        Assert.Equal(items.Count, plan.Items.Count);
        Assert.Equal(4, plan.ThroughIndex);

        var empty = SessionFork.CopyAllForFork(Array.Empty<ChatItem>(), "空会话");
        Assert.True(empty.HasValidIndex);
        Assert.Empty(empty.Items);
        Assert.Equal(-1, empty.ThroughIndex);
        Assert.Equal("空会话 · 分支", empty.Title);
    }

    [Fact]
    public void Fork_CopiesAreIndependentFromSourceListAndItems()
    {
        var items = SampleItems();
        var plan = SessionFork.SliceForFork(items, 2);

        Assert.NotSame(items, plan.Items);
        Assert.NotSame(items[0], plan.Items[0]);
        Assert.NotSame(items[1], plan.Items[1]);
        Assert.NotSame(items[2], plan.Items[2]);

        items.Add(ChatItem.User("iu3", "后加"));
        items[0] = ChatItem.User("iu1", "被替换");
        Assert.Equal(3, plan.Items.Count);
        Assert.Equal("第一条", plan.Items[0].Text);
        Assert.Equal("回答一", plan.Items[2].Text);
    }

    [Fact]
    public void Fork_NormalizesRunningToolAndSubagentToDone_AndPreservesFields()
    {
        var tool = new ChatItem("it1", ItemKind.Tool, Tool: "edit", ToolTitle: "src/App.cs", Input: "in",
            Output: "out", Diff: "diff", Status: ToolState.Running, Added: 3, Removed: 2,
            DurationMs: 123, CallId: "call_9", Meta: "meta", Language: "csharp", TokensIn: 7, TokensOut: 8);
        var subagent = new ChatItem("is1", ItemKind.Subagent, Tool: "subagent", ToolTitle: "子任务",
            Input: "检查", Output: "结果", Status: ToolState.Running, CallId: "child_1", TokensIn: 5, TokensOut: 6);
        var failed = new ChatItem("it2", ItemKind.Tool, Tool: "shell", ToolTitle: "bad", Status: ToolState.Failed);
        var done = new ChatItem("it3", ItemKind.Tool, Tool: "read", ToolTitle: "ok", Status: ToolState.Done);
        var items = new List<ChatItem> { ChatItem.User("iu1", "hi"), tool, subagent, failed, done };

        var plan = SessionFork.CopyAllForFork(items);

        Assert.True(plan.HasValidIndex);
        Assert.Equal(5, plan.Items.Count);
        Assert.Equal(ToolState.Running, items[1].Status);
        Assert.Equal(ToolState.Running, items[2].Status);
        Assert.Equal(ToolState.Done, plan.Items[1].Status);
        Assert.Equal(ToolState.Done, plan.Items[2].Status);
        Assert.Equal(ToolState.Failed, plan.Items[3].Status);
        Assert.Equal(ToolState.Done, plan.Items[4].Status);

        var copied = plan.Items[1];
        Assert.Equal("it1", copied.Id);
        Assert.Equal("edit", copied.Tool);
        Assert.Equal("src/App.cs", copied.ToolTitle);
        Assert.Equal("in", copied.Input);
        Assert.Equal("out", copied.Output);
        Assert.Equal("diff", copied.Diff);
        Assert.Equal(3, copied.Added);
        Assert.Equal(2, copied.Removed);
        Assert.Equal(123, copied.DurationMs);
        Assert.Equal("call_9", copied.CallId);
        Assert.Equal("meta", copied.Meta);
        Assert.Equal("csharp", copied.Language);
        Assert.Equal(7, copied.TokensIn);
        Assert.Equal(8, copied.TokensOut);

        var copiedSub = plan.Items[2];
        Assert.Equal(ItemKind.Subagent, copiedSub.Kind);
        Assert.Equal(ToolState.Done, copiedSub.Status);
        Assert.Equal("child_1", copiedSub.CallId);
    }

    [Fact]
    public void ForkTitle_NormalEmptyLongAndSeparators()
    {
        Assert.Equal("原标题 · 分支", SessionFork.ForkTitle("原标题"));
        Assert.Equal("新会话 · 分支", SessionFork.ForkTitle(""));
        Assert.Equal("新会话 · 分支", SessionFork.ForkTitle("   "));
        Assert.Equal("新会话 · 分支", SessionFork.ForkTitle(null));
        Assert.Equal("多行 标题 · 分支", SessionFork.ForkTitle("  多行\n标题\t "));
        Assert.Equal("标题 · 分支", SessionFork.ForkTitle("标题 · "));
        Assert.Equal("标题 · 分支", SessionFork.ForkTitle("标题 · 分支"));
        Assert.Equal("标题 · 分支", SessionFork.ForkTitle("标题 · 分支 · "));

        string longTitle = new string('长', 120);
        string result = SessionFork.ForkTitle(longTitle);
        Assert.True(result.Length <= 80, $"length {result.Length}");
        Assert.EndsWith(" · 分支", result);
        Assert.Contains("…", result);

        string small = SessionFork.ForkTitle(longTitle, 20);
        Assert.True(small.Length <= 20, $"length {small.Length}");
        Assert.EndsWith(" · 分支", small);

        Assert.Equal("原标题 · 分支", SessionFork.ForkTitle("原标题", 80));
        Assert.Equal("分支", SessionFork.ForkTitle("原标题", 3));
    }

    [Fact]
    public void UniqueForkTitle_AppendsOrdinalWhenTaken_AndStaysWithinMaxLength()
    {
        var existing = new List<string> { "标题 · 分支" };
        Assert.Equal("标题 · 分支 2", SessionFork.UniqueForkTitle("标题", existing));

        existing.Add("标题 · 分支 2");
        Assert.Equal("标题 · 分支 3", SessionFork.UniqueForkTitle("标题", existing));

        Assert.Equal("原标题 · 分支", SessionFork.UniqueForkTitle("原标题", existing));
        Assert.Equal("原标题 · 分支", SessionFork.UniqueForkTitle("原标题", null));

        string longTitle = new string('长', 120);
        string first = SessionFork.ForkTitle(longTitle);
        string second = SessionFork.UniqueForkTitle(longTitle, new[] { first });
        Assert.NotEqual(first, second);
        Assert.True(second.Length <= 80, $"length {second.Length}");
        Assert.EndsWith(" 2", second);
    }
}
