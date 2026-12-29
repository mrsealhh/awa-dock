using System;
using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class DockUxCoreTests
{
    static DockState OpenFloating(DockState s, string id) =>
        DockEngine.Open(s, id, WindowKind.Chat, id, "blue", id);

    static DockState ColumnsAB()
    {
        var s = DockEngine.Open(DockState.Empty, "chat:a", WindowKind.Chat, "A", "blue", "a");
        s = OpenFloating(s, "chat:b");
        return DockEngine.DockTo(s, "chat:b", "chat:a", DockDropZone.Right);
    }

    [Fact]
    public void DockHistory_UndoRedoSequence_BoundedByCapacity_AndNewRecordClearsRedo()
    {
        var history = new DockHistory(20);
        var states = Enumerable.Range(0, 25).Select(i => DockState.Empty with { Cascade = i }).ToArray();
        for (int i = 0; i < states.Length - 1; i++)
            history.Record(states[i]);

        Assert.True(history.CanUndo);
        Assert.False(history.CanRedo);
        Assert.Equal(20, history.UndoCount);

        // 只保留最近 20 步：最早 4 步已被丢弃。
        DockState current = states[24];
        var undone = new System.Collections.Generic.List<DockState>();
        while (history.TryUndo(current, out var prev))
        {
            undone.Add(prev);
            current = prev;
        }
        Assert.Equal(20, undone.Count);
        Assert.Equal(4, undone[^1].Cascade);
        Assert.False(history.TryUndo(current, out _));
        Assert.False(history.CanUndo);
        Assert.Equal(20, history.RedoCount);

        Assert.True(history.TryRedo(current, out var redone));
        Assert.Equal(5, redone.Cascade);
        current = redone;
        Assert.Equal(19, history.RedoCount);

        // 新操作会清空重做栈。
        history.Record(current);
        Assert.False(history.CanRedo);
        Assert.Equal(0, history.RedoCount);
        Assert.True(history.CanUndo);

        history.Clear();
        Assert.False(history.CanUndo);
        Assert.False(history.CanRedo);
        Assert.Equal(0, history.UndoCount);
    }

    [Fact]
    public void DockToPath_SelfTarget_IsNoOpForSplitZones_AndMaximizesForCenterWithoutLoss()
    {
        var s = ColumnsAB();
        Assert.NotNull(s.Root);
        string pathA = DockEngine.TreeLeaves(s).First(l => l.WindowId == "chat:a").Path;

        foreach (var zone in new[] { DockDropZone.Left, DockDropZone.Right, DockDropZone.Top, DockDropZone.Bottom })
        {
            var next = DockEngine.DockToPath(s, "chat:a", pathA, zone);
            Assert.Same(s, next);
            Assert.Equal(new[] { "chat:a", "chat:b" }, DockEngine.TreeLeaves(next).Select(l => l.WindowId).ToArray());
        }

        var centered = DockEngine.DockToPath(s, "chat:a", pathA, DockDropZone.Center);
        Assert.Equal(new[] { "chat:a" }, DockEngine.TreeLeaves(centered).Where(l => l.WindowId is not null).Select(l => l.WindowId).ToArray());
        Assert.False(centered.Find("chat:a")!.Floating);
        Assert.True(centered.Find("chat:b")!.Floating);
        Assert.Equal(2, centered.Windows.Length);
        Assert.Single(DockEngine.TreeLeaves(centered));
    }

    [Fact]
    public void DockTo_NestedDockedDrag_MovesToTargetTopAndPreservesOuterRatios()
    {
        var s = ColumnsAB(); // A | B, ratio 0.5
        s = DockEngine.SetTreeRatio(s, "r", 0.6);
        s = OpenFloating(s, "chat:c");
        s = DockEngine.DockTo(s, "chat:c", "chat:b", DockDropZone.Bottom);
        s = DockEngine.SetTreeRatio(s, "r1", 0.4);
        // 现在 C 嵌套在右下；把已停靠的 C 拖到左侧 A 的上方。
        var moved = DockEngine.DockTo(s, "chat:c", "chat:a", DockDropZone.Top);

        var leaves = DockEngine.TreeLeaves(moved);
        Assert.Equal(new[] { "chat:c", "chat:a", "chat:b" }, leaves.Select(l => l.WindowId).ToArray());
        Assert.Equal(0.6, moved.Root!.Ratio, 3);
        Assert.Equal(DockSplitAxis.Rows, moved.Root!.First!.Axis);
        Assert.Equal(0.5, moved.Root!.First!.Ratio, 3);
        Assert.Equal(new RectF(0, 0, 0.6, 0.5), leaves[0].Rect);
        Assert.Equal(new RectF(0, 0.5, 0.6, 0.5), leaves[1].Rect);
        Assert.Equal(new RectF(0.6, 0, 0.4, 1), leaves[2].Rect);
        Assert.All(new[] { "chat:a", "chat:b", "chat:c" }, id => Assert.False(moved.Find(id)!.Floating));
        var ids = leaves.Where(l => l.WindowId is not null).Select(l => l.WindowId!).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(3, moved.Windows.Length);
        Assert.Equal(new[] { "chat:a", "chat:b", "chat:c" }, moved.Windows.Select(w => w.Id).OrderBy(x => x, StringComparer.Ordinal).ToArray());
    }
}
