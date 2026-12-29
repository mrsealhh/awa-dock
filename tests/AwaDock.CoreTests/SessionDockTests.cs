using System;
using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

/// <summary>v2.4 侧栏会话直接打开 / 拖入工作台 5 向停靠的核心纯函数与历史测试。</summary>
public sealed class SessionDockTests
{
    static DockState SingleA() =>
        DockEngine.Open(DockState.Empty, "chat:a", WindowKind.Chat, "A", "blue", "a");

    static DockState ColumnsAB()
    {
        var s = SingleA();
        s = DockEngine.Open(s, "chat:b", WindowKind.Chat, "B", "violet", "b");
        return DockEngine.DockTo(s, "chat:b", "chat:a", DockDropZone.Right);
    }

    static string[] LeafIds(DockState s) =>
        DockEngine.TreeLeaves(s).Where(l => l.WindowId is not null).Select(l => l.WindowId!).ToArray();

    static void AssertUniqueLeavesAndWindows(DockState s, params string[] expectedWindowIds)
    {
        var leaves = DockEngine.TreeLeaves(s).Where(l => l.WindowId is not null).Select(l => l.WindowId!).ToList();
        Assert.Equal(leaves.Count, leaves.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(expectedWindowIds.OrderBy(x => x, StringComparer.Ordinal), s.Windows.Select(w => w.Id).OrderBy(x => x, StringComparer.Ordinal));
        Assert.All(leaves, id => Assert.Contains(id, expectedWindowIds));
    }

    [Fact]
    public void OpenOrMoveAtZone_UnopenedSession_DocksAtEachFiveWayZone()
    {
        var baseState = SingleA();
        var zones = new[]
        {
            (DockDropZone.Left, new[] { "chat:b", "chat:a" }),
            (DockDropZone.Right, new[] { "chat:a", "chat:b" }),
            (DockDropZone.Top, new[] { "chat:b", "chat:a" }),
            (DockDropZone.Bottom, new[] { "chat:a", "chat:b" }),
        };
        foreach (var (zone, expectedLeaves) in zones)
        {
            var s = DockEngine.OpenOrMoveAtZone(
                baseState, "chat:b", WindowKind.Chat, "B", "violet", "b", "chat:a", zone);
            Assert.Equal(expectedLeaves, LeafIds(s));
            Assert.Equal("chat:b", s.ActiveId);
            Assert.False(s.Find("chat:b")!.Floating);
            Assert.False(s.Find("chat:b")!.Minimized);
            AssertUniqueLeavesAndWindows(s, "chat:a", "chat:b");
            var leaves = DockEngine.TreeLeaves(s);
            Assert.All(leaves, l => Assert.NotNull(l.WindowId));
            if (zone is DockDropZone.Left or DockDropZone.Right)
            {
                Assert.Equal(DockSplitAxis.Columns, s.Root!.Axis);
                Assert.Equal(0.5, leaves[0].Rect.W, 3);
                Assert.Equal(1, leaves[0].Rect.H, 3);
            }
            else
            {
                Assert.Equal(DockSplitAxis.Rows, s.Root!.Axis);
                Assert.Equal(0.5, leaves[0].Rect.H, 3);
                Assert.Equal(1, leaves[0].Rect.W, 3);
            }
        }

        // 目标窗口中心：替换目标并把被替换窗口浮出，窗口不丢失。
        var centered = DockEngine.OpenOrMoveAtZone(
            baseState, "chat:b", WindowKind.Chat, "B", "violet", "b", "chat:a", DockDropZone.Center);
        Assert.Equal(new[] { "chat:b" }, LeafIds(centered));
        Assert.False(centered.Find("chat:b")!.Floating);
        Assert.True(centered.Find("chat:a")!.Floating);
        Assert.Equal("chat:b", centered.ActiveId);
        AssertUniqueLeavesAndWindows(centered, "chat:a", "chat:b");
    }

    [Fact]
    public void OpenOrMoveAtZone_EmptyStage_PlacesFirstWindowNormally()
    {
        foreach (var zone in new[] { DockDropZone.Left, DockDropZone.Right, DockDropZone.Top, DockDropZone.Bottom, DockDropZone.Center })
        {
            var s = DockEngine.OpenOrMoveAtZone(
                DockState.Empty, "chat:b", WindowKind.Chat, "B", "violet", "b", null, zone);
            Assert.True(s.Root!.IsLeaf);
            Assert.Equal("chat:b", s.Root!.WindowId);
            var leaf = Assert.Single(DockEngine.TreeLeaves(s), l => l.WindowId is not null);
            Assert.Equal(new RectF(0, 0, 1, 1), leaf.Rect);
            Assert.False(s.Find("chat:b")!.Floating);
            Assert.False(s.Find("chat:b")!.Minimized);
            Assert.Equal(0, s.Find("chat:b")!.Slot);
            Assert.Equal("chat:b", s.ActiveId);
            Assert.Single(s.Windows);
        }
    }

    [Fact]
    public void OpenOrMoveAtZone_WholeStageEdge_WrapsExistingStage()
    {
        var baseState = ColumnsAB();
        // 新会话拖到整舞台右侧：整体分割舞台，而不是只并入左侧叶子。
        var right = DockEngine.OpenOrMoveAtZone(
            baseState, "chat:c", WindowKind.Chat, "C", "rose", "c", null, DockDropZone.Right);
        Assert.Equal(new[] { "chat:a", "chat:b", "chat:c" }, LeafIds(right));
        var rightLeaves = DockEngine.TreeLeaves(right);
        Assert.Equal(0.5, rightLeaves[2].Rect.W, 3);
        // 外层分割为 Columns(.5) -> 上半左边包含原 A|B，新的 C 占右半屏。
        Assert.Equal(DockSplitAxis.Columns, right.Root!.Axis);
        Assert.Equal(0.5, right.Root!.Ratio, 3);
        Assert.Equal(0.5, rightLeaves[2].Rect.X, 3);
        Assert.Equal(0.25, rightLeaves[0].Rect.W, 3);
        Assert.True(right.Find("chat:c")!.Docked);
        Assert.Equal("chat:c", right.ActiveId);
        AssertUniqueLeavesAndWindows(right, "chat:a", "chat:b", "chat:c");

        // 整舞台底部：外层 Rows(.5)，旧舞台在上半，新窗口占下半。
        var bottom = DockEngine.OpenOrMoveAtZone(
            baseState, "chat:c", WindowKind.Chat, "C", "rose", "c", null, DockDropZone.Bottom);
        Assert.Equal(DockSplitAxis.Rows, bottom.Root!.Axis);
        Assert.Equal(0.5, bottom.Root!.Ratio, 3);
        var bottomLeaves = DockEngine.TreeLeaves(bottom);
        Assert.Equal(new[] { "chat:a", "chat:b", "chat:c" }, LeafIds(bottom));
        Assert.Equal(0.5, bottomLeaves[2].Rect.Y, 3);
        Assert.Equal(1, bottomLeaves[2].Rect.W, 3);
        AssertUniqueLeavesAndWindows(bottom, "chat:a", "chat:b", "chat:c");
    }

    [Fact]
    public void OpenOrMoveAtZone_MinimizedAndFloating_RestoresAndDocks()
    {
        // 最小化的停靠窗口恢复并按目标区域重新分割。
        var baseState = ColumnsAB();
        var minimized = DockEngine.ToggleMinimize(baseState, "chat:b");
        Assert.True(minimized.Find("chat:b")!.Minimized);
        var restored = DockEngine.OpenOrMoveAtZone(
            minimized, "chat:b", WindowKind.Chat, "B", "violet", "b", "chat:a", DockDropZone.Bottom);
        Assert.False(restored.Find("chat:b")!.Minimized);
        Assert.False(restored.Find("chat:b")!.Floating);
        Assert.Equal(new[] { "chat:a", "chat:b" }, LeafIds(restored));
        var restoredLeaves = DockEngine.TreeLeaves(restored);
        Assert.Equal(0.5, restoredLeaves[0].Rect.H, 3);
        Assert.Equal(0.5, restoredLeaves[1].Rect.Y, 3);
        Assert.Equal("chat:b", restored.ActiveId);
        AssertUniqueLeavesAndWindows(restored, "chat:a", "chat:b");

        // 浮窗恢复并停靠到目标左侧。
        var floating = DockEngine.Open(ColumnsAB(), "chat:c", WindowKind.Chat, "C", "rose", "c");
        Assert.True(floating.Find("chat:c")!.Floating);
        var docked = DockEngine.OpenOrMoveAtZone(
            floating, "chat:c", WindowKind.Chat, "C", "rose", "c", "chat:a", DockDropZone.Left);
        Assert.False(docked.Find("chat:c")!.Floating);
        Assert.Equal(new[] { "chat:c", "chat:a", "chat:b" }, LeafIds(docked));
        Assert.All(DockEngine.TreeLeaves(docked), l => Assert.NotNull(l.WindowId));
        AssertUniqueLeavesAndWindows(docked, "chat:a", "chat:b", "chat:c");

        // 最小化浮窗恢复并停靠。
        var minFloating = DockEngine.ToggleMinimize(floating, "chat:c");
        Assert.True(minFloating.Find("chat:c")!.Minimized);
        Assert.True(minFloating.Find("chat:c")!.Floating);
        var restoredFloating = DockEngine.OpenOrMoveAtZone(
            minFloating, "chat:c", WindowKind.Chat, "C", "rose", "c", "chat:a", DockDropZone.Right);
        Assert.False(restoredFloating.Find("chat:c")!.Minimized);
        Assert.False(restoredFloating.Find("chat:c")!.Floating);
        Assert.Contains("chat:c", LeafIds(restoredFloating));
        Assert.Equal("chat:c", restoredFloating.ActiveId);
        AssertUniqueLeavesAndWindows(restoredFloating, "chat:a", "chat:b", "chat:c");
    }

    [Fact]
    public void OpenOrMoveAtZone_DockedNodeMovesWithoutDuplicateLeaf()
    {
        var baseState = ColumnsAB();
        // A 拖到 B 右侧：叶子顺序交换，A 仍只有一片叶。
        var moved = DockEngine.OpenOrMoveAtZone(
            baseState, "chat:a", WindowKind.Chat, "A", "blue", "a", "chat:b", DockDropZone.Right);
        Assert.Equal(new[] { "chat:b", "chat:a" }, LeafIds(moved));
        Assert.Equal(2, DockEngine.TreeLeaves(moved).Count);
        Assert.All(DockEngine.TreeLeaves(moved), l => Assert.NotNull(l.WindowId));
        AssertUniqueLeavesAndWindows(moved, "chat:a", "chat:b");

        // 目标是自己或不存在：退化为整舞台规则，不产生重复叶。
        var selfTarget = DockEngine.OpenOrMoveAtZone(
            baseState, "chat:a", WindowKind.Chat, "A", "blue", "a", "chat:a", DockDropZone.Right);
        Assert.Equal(2, DockEngine.TreeLeaves(selfTarget).Count(l => l.WindowId is not null));
        Assert.DoesNotContain(DockEngine.TreeLeaves(selfTarget), l => l.WindowId is null);
        AssertUniqueLeavesAndWindows(selfTarget, "chat:a", "chat:b");

        var singleSelf = DockEngine.OpenOrMoveAtZone(
            SingleA(), "chat:a", WindowKind.Chat, "A", "blue", "a", "chat:a", DockDropZone.Left);
        Assert.Equal(new[] { "chat:a" }, LeafIds(singleSelf));
        Assert.True(singleSelf.Root!.IsLeaf);
        Assert.DoesNotContain(DockEngine.TreeLeaves(singleSelf), l => l.WindowId is null);

        var missingTarget = DockEngine.OpenOrMoveAtZone(
            baseState, "chat:a", WindowKind.Chat, "A", "blue", "a", "chat:nope", DockDropZone.Left);
        Assert.Equal(new[] { "chat:a", "chat:b" }, LeafIds(missingTarget).OrderBy(x => x, StringComparer.Ordinal));
        AssertUniqueLeavesAndWindows(missingTarget, "chat:a", "chat:b");
    }

    [Fact]
    public void OpenOrMoveAtZone_TargetPath_CanDockRelativeToLeafPath()
    {
        var baseState = ColumnsAB();
        var s = DockEngine.OpenOrMoveAtZone(
            baseState, "chat:c", WindowKind.Chat, "C", "rose", "c", null, "r0", DockDropZone.Bottom);
        Assert.Equal(new[] { "chat:a", "chat:c", "chat:b" }, LeafIds(s));
        var leaves = DockEngine.TreeLeaves(s);
        Assert.Equal(0.5, leaves[0].Rect.H, 3);
        Assert.Equal(0.5, leaves[1].Rect.Y, 3);
        Assert.True(s.Find("chat:c")!.Docked);
        AssertUniqueLeavesAndWindows(s, "chat:a", "chat:b", "chat:c");
    }

    [Fact]
    public void OpenOrFloat_OpensFloatingAndFloatsExistingWithoutDuplicates()
    {
        var baseState = SingleA();
        var withFloating = DockEngine.OpenOrFloat(
            baseState, "chat:b", WindowKind.Chat, "B", "violet", "b");
        Assert.True(withFloating.Find("chat:b")!.Floating);
        Assert.False(withFloating.Find("chat:b")!.Minimized);
        Assert.Equal("chat:b", withFloating.ActiveId);
        Assert.Equal(new[] { "chat:a" }, LeafIds(withFloating));
        AssertUniqueLeavesAndWindows(withFloating, "chat:a", "chat:b");

        // 已停靠窗口作为浮窗打开：从树上移除，不丢窗口；再次调用不重复。
        var floatedA = DockEngine.OpenOrFloat(
            withFloating, "chat:a", WindowKind.Chat, "A", "blue", "a");
        Assert.True(floatedA.Find("chat:a")!.Floating);
        Assert.Equal(-1, floatedA.Find("chat:a")!.Slot);
        AssertUniqueLeavesAndWindows(floatedA, "chat:a", "chat:b");
        var again = DockEngine.OpenOrFloat(
            floatedA, "chat:a", WindowKind.Chat, "A", "blue", "a");
        Assert.Equal(2, again.Windows.Length);
        Assert.True(again.Find("chat:a")!.Floating);

        var minimized = DockEngine.ToggleMinimize(withFloating, "chat:b");
        Assert.True(minimized.Find("chat:b")!.Minimized);
        var restored = DockEngine.OpenOrFloat(
            minimized, "chat:b", WindowKind.Chat, "B", "violet", "b");
        Assert.False(restored.Find("chat:b")!.Minimized);
        Assert.True(restored.Find("chat:b")!.Floating);
        Assert.Equal(2, restored.Windows.Length);
    }

    [Fact]
    public void OpenOrMoveAtSnap_EmptyStageNormalPlacement_AndEdgeSnapDocks()
    {
        var empty = DockEngine.OpenOrMoveAtSnap(
            DockState.Empty, "chat:b", WindowKind.Chat, "B", "violet", "b", SnapZone.Left);
        Assert.True(empty.Root!.IsLeaf);
        Assert.Equal("chat:b", empty.Root!.WindowId);
        Assert.False(empty.Find("chat:b")!.Floating);
        Assert.Equal(new RectF(0, 0, 1, 1), DockEngine.TreeLeaves(empty).Single(l => l.WindowId == "chat:b").Rect);

        var snapped = DockEngine.OpenOrMoveAtSnap(
            SingleA(), "chat:b", WindowKind.Chat, "B", "violet", "b", SnapZone.Left);
        Assert.Equal(StageLayout.Columns2, snapped.Layout);
        Assert.Equal("chat:b", snapped.Slots[0]);
        Assert.Equal("chat:a", snapped.Slots[1]);
        Assert.True(snapped.Find("chat:b")!.Docked);
        Assert.False(snapped.Find("chat:a")!.Floating);
        Assert.Equal("chat:b", snapped.ActiveId);
        AssertUniqueLeavesAndWindows(snapped, "chat:a", "chat:b");
    }

    [Fact]
    public void DockHistory_OpenOrMoveAtZone_RecordsSingleUndoRedoStep()
    {
        var before = ColumnsAB();
        var history = new DockHistory();
        Assert.False(history.CanUndo);
        history.Record(before);
        var after = DockEngine.OpenOrMoveAtZone(
            before, "chat:c", WindowKind.Chat, "C", "rose", "c", "chat:a", DockDropZone.Bottom);
        Assert.Equal(1, history.UndoCount);
        Assert.Equal(new[] { "chat:a", "chat:c", "chat:b" }, LeafIds(after));

        Assert.True(history.TryUndo(after, out var undone));
        Assert.Equal(new[] { "chat:a", "chat:b" }, LeafIds(undone));
        Assert.Equal(before.Root, undone.Root);
        Assert.True(history.TryRedo(undone, out var redone));
        Assert.Equal(new[] { "chat:a", "chat:c", "chat:b" }, LeafIds(redone));
    }
}
