using System;
using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class DockTreeTests
{
    static DockState WithFloating(string second = "chat:b")
    {
        var s = DockEngine.Open(DockState.Empty, "chat:a", WindowKind.Chat, "A", "blue", "a");
        return DockEngine.Open(s, second, WindowKind.Chat, "B", "violet", "b");
    }

    static DockState ColumnsAB()
    {
        var s = WithFloating();
        return DockEngine.DockTo(s, "chat:b", "chat:a", DockDropZone.Right);
    }

    static DockState OpenFloating(DockState s, string id, string title = "X") =>
        DockEngine.Open(s, id, WindowKind.Chat, title, "rose", id);

    static bool RectNear(RectF a, RectF b) =>
        Math.Abs(a.X - b.X) < 1e-6 && Math.Abs(a.Y - b.Y) < 1e-6 &&
        Math.Abs(a.W - b.W) < 1e-6 && Math.Abs(a.H - b.H) < 1e-6;

    static string?[] LeafIds(DockState s) => DockEngine.TreeLeaves(s).Select(l => l.WindowId).ToArray();

    static void AssertNoDuplicateLeavesAndAllWindowsKept(DockState s, params string[] expectedIds)
    {
        var ids = DockEngine.TreeLeaves(s).Where(l => l.WindowId is not null).Select(l => l.WindowId!).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(expectedIds.OrderBy(x => x, StringComparer.Ordinal), s.Windows.Select(w => w.Id).OrderBy(x => x, StringComparer.Ordinal));
        Assert.All(ids, id => Assert.Contains(id, expectedIds));
        Assert.All(s.DockedWindows(), w => Assert.Contains(w.Id, ids));
    }

    [Fact]
    public void DockTo_LeftRightTopBottom_SplitsTargetHalf()
    {
        var baseState = WithFloating();

        var left = DockEngine.DockTo(baseState, "chat:b", "chat:a", DockDropZone.Left);
        var leftRoot = Assert.IsType<DockNode>(left.Root);
        Assert.True(leftRoot.IsSplit);
        Assert.Equal(DockSplitAxis.Columns, leftRoot.Axis);
        Assert.Equal(0.5, leftRoot.Ratio, 3);
        Assert.Equal(new[] { "chat:b", "chat:a" }, LeafIds(left));
        var leftLeaves = DockEngine.TreeLeaves(left);
        Assert.Equal(new RectF(0, 0, 0.5, 1), leftLeaves[0].Rect);
        Assert.Equal(new RectF(0.5, 0, 0.5, 1), leftLeaves[1].Rect);
        Assert.False(left.Find("chat:b")!.Floating);
        Assert.Equal(0, left.Find("chat:b")!.Slot);
        Assert.Equal("chat:b", left.ActiveId);
        AssertNoDuplicateLeavesAndAllWindowsKept(left, "chat:a", "chat:b");

        var right = DockEngine.DockTo(baseState, "chat:b", "chat:a", DockDropZone.Right);
        Assert.Equal(new[] { "chat:a", "chat:b" }, LeafIds(right));
        Assert.Equal(DockSplitAxis.Columns, right.Root!.Axis);
        AssertNoDuplicateLeavesAndAllWindowsKept(right, "chat:a", "chat:b");

        var top = DockEngine.DockTo(baseState, "chat:b", "chat:a", DockDropZone.Top);
        Assert.Equal(DockSplitAxis.Rows, top.Root!.Axis);
        Assert.Equal(new[] { "chat:b", "chat:a" }, LeafIds(top));
        var topLeaves = DockEngine.TreeLeaves(top);
        Assert.Equal(new RectF(0, 0, 1, 0.5), topLeaves[0].Rect);
        Assert.Equal(new RectF(0, 0.5, 1, 0.5), topLeaves[1].Rect);
        AssertNoDuplicateLeavesAndAllWindowsKept(top, "chat:a", "chat:b");

        var bottom = DockEngine.DockTo(baseState, "chat:b", "chat:a", DockDropZone.Bottom);
        Assert.Equal(DockSplitAxis.Rows, bottom.Root!.Axis);
        Assert.Equal(new[] { "chat:a", "chat:b" }, LeafIds(bottom));
        AssertNoDuplicateLeavesAndAllWindowsKept(bottom, "chat:a", "chat:b");
    }

    [Fact]
    public void DockTo_NestedSplit_PreservesOuterRatiosAndOrder()
    {
        var s = OpenFloating(ColumnsAB(), "chat:c");
        s = DockEngine.SetTreeRatio(s, "r", 0.6);
        s = DockEngine.DockTo(s, "chat:c", "chat:b", DockDropZone.Bottom);
        Assert.Equal(new[] { "chat:a", "chat:b", "chat:c" }, LeafIds(s));
        var leaves = DockEngine.TreeLeaves(s);
        Assert.Equal(0.6, s.Root!.Ratio, 3);
        Assert.Equal(new RectF(0, 0, 0.6, 1), leaves[0].Rect);
        Assert.Equal(new RectF(0.6, 0, 0.4, 0.5), leaves[1].Rect);
        Assert.Equal(new RectF(0.6, 0.5, 0.4, 0.5), leaves[2].Rect);

        // 再在左侧插入上下分割：外层 0.6 比例与右侧上下分割保持不变。
        s = OpenFloating(s, "chat:d", "D");
        var nested = DockEngine.DockTo(s, "chat:d", "chat:a", DockDropZone.Bottom);
        var nestedRoot = nested.Root!;
        Assert.Equal(DockSplitAxis.Columns, nestedRoot.Axis);
        Assert.Equal(0.6, nestedRoot.Ratio, 3);
        var right = nestedRoot.Second!;
        Assert.Equal(DockSplitAxis.Rows, right.Axis);
        Assert.Equal(0.5, right.Ratio, 3);
        var nLeaves = DockEngine.TreeLeaves(nested);
        Assert.Equal(new[] { "chat:a", "chat:d", "chat:b", "chat:c" }, nLeaves.Select(l => l.WindowId).ToArray());
        Assert.Equal(new RectF(0, 0, 0.6, 0.5), nLeaves[0].Rect);
        Assert.Equal(new RectF(0, 0.5, 0.6, 0.5), nLeaves[1].Rect);
        Assert.Equal(new RectF(0.6, 0, 0.4, 0.5), nLeaves[2].Rect);
        Assert.Equal(new RectF(0.6, 0.5, 0.4, 0.5), nLeaves[3].Rect);
    }

    [Fact]
    public void DockTo_DockedWindowOntoAnotherSide_MovesWithoutDuplicateOrLoss()
    {
        var s = ColumnsAB();
        var movedLeft = DockEngine.DockTo(s, "chat:a", "chat:b", DockDropZone.Left);
        Assert.Equal(new[] { "chat:a", "chat:b" }, LeafIds(movedLeft));
        Assert.True(movedLeft.Find("chat:a")!.Docked);
        Assert.Equal(0.5, movedLeft.Root!.Ratio, 3);
        AssertNoDuplicateLeavesAndAllWindowsKept(movedLeft, "chat:a", "chat:b");

        var movedRight = DockEngine.DockTo(s, "chat:a", "chat:b", DockDropZone.Right);
        Assert.Equal(new[] { "chat:b", "chat:a" }, LeafIds(movedRight));
        Assert.Equal(0, movedRight.Find("chat:b")!.Slot);
        Assert.Equal(1, movedRight.Find("chat:a")!.Slot);
        AssertNoDuplicateLeavesAndAllWindowsKept(movedRight, "chat:a", "chat:b");
    }

    [Fact]
    public void DockCenter_OnFloatingWindow_ReplacesTargetAndFloatsDisplacedWindow()
    {
        var s = OpenFloating(ColumnsAB(), "chat:c", "C"); // A | B, C floating
        var centered = DockEngine.DockTo(s, "chat:c", "chat:a", DockDropZone.Center);
        Assert.Equal(new[] { "chat:c", "chat:b" }, LeafIds(centered));
        Assert.True(centered.Find("chat:c")!.Docked);
        var a = centered.Find("chat:a")!;
        Assert.True(a.Floating);
        Assert.Equal(0, a.X, 3);
        Assert.Equal(0, a.Y, 3);
        Assert.Equal(0.5, a.W, 3);
        Assert.Equal(1, a.H, 3);
        AssertNoDuplicateLeavesAndAllWindowsKept(centered, "chat:a", "chat:b", "chat:c");
    }

    [Fact]
    public void DockCenter_OnDockedWindow_SwapsLeavesWithoutLoss()
    {
        var s = ColumnsAB();
        var centered = DockEngine.DockTo(s, "chat:a", "chat:b", DockDropZone.Center);
        Assert.Equal(new[] { "chat:b", "chat:a" }, LeafIds(centered));
        Assert.All(centered.Windows, w => Assert.False(w.Floating));
        AssertNoDuplicateLeavesAndAllWindowsKept(centered, "chat:a", "chat:b");
    }

    [Fact]
    public void DockToPath_CenterOnEmptyLeaf_FillsPlaceholder()
    {
        var s = DockEngine.Open(DockState.Empty, "chat:a", WindowKind.Chat, "A", "blue", "a");
        s = DockEngine.Open(s, "chat:b", WindowKind.Chat, "B", "violet", "b");
        s = DockEngine.ApplyLayout(s, StageLayout.Quad); // A、B 入格，其余空位为占位格
        s = DockEngine.Open(s, "chat:c", WindowKind.Chat, "C", "rose", "c"); // 浮窗
        var emptyLeaf = DockEngine.TreeLeaves(s).First(l => l.WindowId is null);
        var filled = DockEngine.DockToPath(s, "chat:c", emptyLeaf.Path, DockDropZone.Center);
        var target = DockEngine.TreeLeaves(filled).First(l => l.Path == emptyLeaf.Path);
        Assert.Equal("chat:c", target.WindowId);
        Assert.False(filled.Find("chat:c")!.Floating);
        AssertNoDuplicateLeavesAndAllWindowsKept(filled, "chat:a", "chat:b", "chat:c");
    }

    [Fact]
    public void Close_FloatAndMinimize_PromoteSiblingAndKeepTreeConsistent()
    {
        var s = OpenFloating(ColumnsAB(), "chat:c", "C");
        s = DockEngine.SetTreeRatio(s, "r", 0.6);
        s = DockEngine.DockTo(s, "chat:c", "chat:b", DockDropZone.Bottom);

        var closed = DockEngine.Close(s, "chat:b");
        Assert.Equal(new[] { "chat:a", "chat:c" }, LeafIds(closed));
        var closedLeaves = DockEngine.TreeLeaves(closed);
        Assert.Equal(new RectF(0, 0, 0.6, 1), closedLeaves[0].Rect);
        Assert.Equal(new RectF(0.6, 0, 0.4, 1), closedLeaves[1].Rect);

        var floated = DockEngine.Float(closed, "chat:c");
        Assert.Equal(new[] { "chat:a" }, LeafIds(floated));
        Assert.Equal(new RectF(0, 0, 1, 1), DockEngine.TreeLeaves(floated)[0].Rect);
        var c = floated.Find("chat:c")!;
        Assert.True(c.Floating);
        Assert.Equal(0.6, c.X, 3);
        Assert.Equal(0.4, c.W, 3);

        // 最小化保留树叶子与格子，恢复后回到原位置。
        var minimized = DockEngine.ToggleMinimize(s, "chat:b");
        Assert.True(minimized.Find("chat:b")!.Minimized);
        var minLeafB = DockEngine.TreeLeaves(minimized).First(l => l.WindowId == "chat:b");
        Assert.Equal(new RectF(0.6, 0, 0.4, 0.5), minLeafB.Rect);
        var restored = DockEngine.ToggleMinimize(minimized, "chat:b");
        Assert.False(restored.Find("chat:b")!.Minimized);
        Assert.Equal(new RectF(0.6, 0, 0.4, 0.5), DockEngine.TreeLeaves(restored).First(l => l.WindowId == "chat:b").Rect);
    }

    [Fact]
    public void SetTreeRatio_ClampsAndKeepsNestedRatios()
    {
        var s = OpenFloating(ColumnsAB(), "chat:c", "C");
        s = DockEngine.SetTreeRatio(s, "r", 0.6);
        s = DockEngine.DockTo(s, "chat:c", "chat:b", DockDropZone.Bottom);
        var wide = DockEngine.SetTreeRatio(s, "r", 0.95);
        Assert.Equal(DockEngine.MaxSplit, wide.Root!.Ratio, 3);
        var narrow = DockEngine.SetTreeRatio(s, "r", 0.01);
        Assert.Equal(DockEngine.MinSplit, narrow.Root!.Ratio, 3);
        var nested = DockEngine.SetTreeRatio(s, "r1", 0.3);
        Assert.Equal(0.6, nested.Root!.Ratio, 3);
        Assert.Equal(0.3, nested.Root!.Second!.Ratio, 3);
        var leaves = DockEngine.TreeLeaves(nested);
        Assert.Equal(new RectF(0.6, 0, 0.4, 0.3), leaves[1].Rect);
        Assert.Equal(new RectF(0.6, 0.3, 0.4, 0.7), leaves[2].Rect);
        var maxNested = DockEngine.SetTreeRatio(s, "r1", 1.0);
        Assert.Equal(DockEngine.MaxSplit, maxNested.Root!.Second!.Ratio, 3);
        Assert.Same(s, DockEngine.SetTreeRatio(s, "missing", 0.3));
    }

    [Fact]
    public void SerializeDeserialize_CustomTreeRoundTrip()
    {
        var s = ColumnsAB();
        s = DockEngine.SetTreeRatio(s, "r", 0.62);
        s = DockEngine.DockTo(s, "chat:c", "chat:b", DockDropZone.Bottom);
        s = DockEngine.SetTreeRatio(s, "r1", 0.34);
        s = DockEngine.ToggleMinimize(s, "chat:c");
        var json = DockJson.Serialize(s);
        var back = DockJson.Deserialize(json);
        Assert.NotNull(back);
        Assert.Equal(s.Root, back!.Root);
        Assert.Equal(s.ActiveId, back.ActiveId);
        Assert.Equal(s.Windows.Length, back.Windows.Length);
        Assert.Equal(s.Windows.Select(w => (w.Id, w.Floating, w.Minimized, w.Slot)), back.Windows.Select(w => (w.Id, w.Floating, w.Minimized, w.Slot)));
        Assert.Equal(DockEngine.TreeLeaves(s).Select(l => (l.Path, l.WindowId, l.Rect)), DockEngine.TreeLeaves(back).Select(l => (l.Path, l.WindowId, l.Rect)));
    }

    [Fact]
    public void Deserialize_OldJsonWithoutRoot_MigratesLegacyTemplate()
    {
        const string legacyJson = "{\"layout\":6,\"colSplit\":0.4,\"rowSplit\":0.6,\"slots\":[\"chat:a\",\"chat:b\",null,null],\"windows\":[{\"id\":\"chat:a\",\"kind\":0,\"title\":\"A\",\"accent\":\"blue\",\"refId\":\"a\",\"floating\":false,\"x\":0,\"y\":0,\"w\":1,\"h\":1,\"minimized\":false,\"slot\":0,\"z\":1},{\"id\":\"chat:b\",\"kind\":0,\"title\":\"B\",\"accent\":\"violet\",\"refId\":\"b\",\"floating\":false,\"x\":0,\"y\":0,\"w\":1,\"h\":1,\"minimized\":false,\"slot\":1,\"z\":2}],\"activeId\":\"chat:b\",\"cascade\":0}";
        var s = DockJson.Deserialize(legacyJson);
        Assert.NotNull(s);
        Assert.NotNull(s!.Root);
        Assert.Equal(StageLayout.Quad, s.Layout);
        Assert.Equal(4, DockEngine.TreeLeaves(s).Count);
        var legacyRects = DockEngine.Slots(StageLayout.Quad, 0.4, 0.6);
        var rects = DockEngine.TreeLeaves(s).Select(l => l.Rect).ToArray();
        for (int i = 0; i < legacyRects.Length; i++)
            Assert.True(RectNear(legacyRects[i], rects[i]));
        Assert.Equal("chat:b", s.ActiveId);
        Assert.All(s.Windows, w => Assert.False(w.Floating));
    }

    [Fact]
    public void Normalize_MigratesEveryLegacyTemplateToEquivalentTree()
    {
        foreach (var layout in DockEngine.Templates)
        {
            int count = DockEngine.SlotCount(layout);
            var slots = new string?[count];
            var windows = new System.Collections.Generic.List<DockWindow>();
            for (int i = 0; i < Math.Min(count, 2); i++)
            {
                string id = "chat:" + (char)('a' + i);
                slots[i] = id;
                windows.Add(new DockWindow(id, WindowKind.Chat, id, "blue", id, false, 0, 0, 1, 1, false, i, i + 1));
            }
            var raw = new DockState
            {
                Layout = layout,
                ColSplit = 0.45,
                RowSplit = 0.55,
                Slots = slots,
                Windows = windows.ToArray(),
                ActiveId = slots.First(x => x is not null),
            };
            var fixedState = DockJson.Normalize(raw);
            Assert.NotNull(fixedState.Root);
            var leaves = DockEngine.TreeLeaves(fixedState);
            var legacy = DockEngine.Slots(layout, 0.45, 0.55);
            Assert.Equal(legacy.Length, leaves.Count);
            for (int i = 0; i < legacy.Length; i++)
            {
                Assert.Equal(slots[i], leaves[i].WindowId);
                Assert.True(RectNear(legacy[i], leaves[i].Rect));
            }
        }
    }

    [Fact]
    public void DockToStage_EdgesSplitWholeStageAndPreserveInnerRatios()
    {
        var empty = DockState.Empty;
        var single = DockEngine.DockToStage(empty, "chat:a", DockDropZone.Right);
        // chat:a 尚未打开：无操作
        Assert.Same(empty, single);

        var s = DockEngine.Open(DockState.Empty, "chat:a", WindowKind.Chat, "A", "blue", "a");
        s = DockEngine.Open(s, "chat:b", WindowKind.Chat, "B", "violet", "b");
        s = DockEngine.Open(s, "chat:c", WindowKind.Chat, "C", "rose", "c");
        s = DockEngine.DockTo(s, "chat:b", "chat:a", DockDropZone.Right);
        s = DockEngine.SetTreeRatio(s, "r", 0.6);
        var staged = DockEngine.DockToStage(s, "chat:c", DockDropZone.Left);
        var root = staged.Root!;
        Assert.Equal(DockSplitAxis.Columns, root.Axis);
        Assert.Equal(0.5, root.Ratio, 3);
        Assert.Equal(DockSplitAxis.Columns, root.Second!.Axis);
        Assert.Equal(0.6, root.Second!.Ratio, 3);
        var leaves = DockEngine.TreeLeaves(staged);
        Assert.Equal(new[] { "chat:c", "chat:a", "chat:b" }, leaves.Select(l => l.WindowId).ToArray());
        Assert.Equal(new RectF(0, 0, 0.5, 1), leaves[0].Rect);
        Assert.Equal(new RectF(0.5, 0, 0.3, 1), leaves[1].Rect);
        Assert.Equal(new RectF(0.8, 0, 0.2, 1), leaves[2].Rect);

        var floatingOnly = DockEngine.Float(DockEngine.Open(DockState.Empty, "chat:a", WindowKind.Chat, "A", "blue", "a"), "chat:a");
        var emptyState = DockEngine.DockToStage(floatingOnly, "chat:a", DockDropZone.Bottom);
        Assert.Equal(new[] { "chat:a" }, LeafIds(emptyState));
        Assert.Equal(new RectF(0, 0, 1, 1), DockEngine.TreeLeaves(emptyState)[0].Rect);
        Assert.False(emptyState.Find("chat:a")!.Floating);
    }

    [Fact]
    public void DetectDropTarget_FindsAllFiveZonesAndPreviewRects()
    {
        var s = ColumnsAB();
        var leftLeaf = DockEngine.TreeLeaves(s)[0]; // (0,0,0.5,1)
        Assert.Equal(DockDropZone.Left, DockEngine.DropZoneInRect(0.05, 0.5, leftLeaf.Rect));
        Assert.Equal(DockDropZone.Right, DockEngine.DropZoneInRect(0.45, 0.5, leftLeaf.Rect));
        Assert.Equal(DockDropZone.Top, DockEngine.DropZoneInRect(0.25, 0.1, leftLeaf.Rect));
        Assert.Equal(DockDropZone.Bottom, DockEngine.DropZoneInRect(0.25, 0.9, leftLeaf.Rect));
        Assert.Equal(DockDropZone.Center, DockEngine.DropZoneInRect(0.25, 0.5, leftLeaf.Rect));
        Assert.Equal(DockDropZone.None, DockEngine.DropZoneInRect(0.8, 0.5, leftLeaf.Rect));

        var left = DockEngine.FindDropTarget(s, 0.05, 0.5);
        Assert.NotNull(left);
        Assert.Equal("chat:a", left!.WindowId);
        Assert.Equal(DockDropZone.Left, left.Zone);
        Assert.Equal(new RectF(0, 0, 0.25, 1), left.PreviewRect);

        var rightTarget = DockEngine.FindDropTarget(s, 0.95, 0.5);
        Assert.NotNull(rightTarget);
        Assert.Equal("chat:b", rightTarget!.WindowId);
        Assert.Equal(DockDropZone.Right, rightTarget.Zone);

        var center = DockEngine.FindDropTarget(s, 0.75, 0.5);
        Assert.Equal(DockDropZone.Center, center!.Zone);
    }

    [Fact]
    public void UnknownWindowOrTarget_IsNoOp()
    {
        var s = ColumnsAB();
        Assert.Same(s, DockEngine.DockTo(s, "missing", "chat:a", DockDropZone.Left));
        Assert.Same(s, DockEngine.DockTo(s, "chat:a", "chat:a", DockDropZone.Left));
        Assert.Same(s, DockEngine.DockTo(s, "chat:a", "missing", DockDropZone.Left));
        Assert.Same(s, DockEngine.DockTo(s, "chat:a", "chat:b", DockDropZone.None));
        Assert.Same(s, DockEngine.DockToStage(s, "chat:a", DockDropZone.None));
        Assert.Same(s, DockEngine.DockToPath(s, "chat:a", "r-missing", DockDropZone.Left));
    }

    [Fact]
    public void TidyTree_CollapsesStructuralEmptyChildren()
    {
        var s = DockEngine.Open(DockState.Empty, "chat:a", WindowKind.Chat, "A", "blue", "a");
        var withHole = s with
        {
            Root = new DockNode
            {
                Axis = DockSplitAxis.Columns,
                Ratio = 0.5,
                First = DockNode.Leaf("chat:a"),
                Second = null,
            },
        };
        var tidied = DockEngine.TidyTree(withHole);
        Assert.True(tidied.Root!.IsLeaf);
        Assert.Equal("chat:a", tidied.Root!.WindowId);
        Assert.Equal(new RectF(0, 0, 1, 1), DockEngine.TreeLeaves(tidied)[0].Rect);
    }

    [Fact]
    public void LegacyTemplateOperations_BuildEquivalentTree()
    {
        var s = DockEngine.Open(DockState.Empty, "chat:a", WindowKind.Chat, "A", "blue", "a");
        s = DockEngine.Open(s, "chat:b", WindowKind.Chat, "B", "violet", "b");
        s = DockEngine.Open(s, "chat:c", WindowKind.Chat, "C", "rose", "c");
        foreach (var layout in DockEngine.Templates)
        {
            var applied = DockEngine.ApplyLayout(s, layout);
            Assert.NotNull(applied.Root);
            var expectedRects = DockEngine.Slots(layout, 0.5, 0.5);
            var actualRects = DockEngine.TreeLeaves(applied).Select(l => l.Rect).ToArray();
            Assert.Equal(expectedRects.Length, actualRects.Length);
            for (int i = 0; i < expectedRects.Length; i++) Assert.True(RectNear(expectedRects[i], actualRects[i]));
            Assert.Equal(DockEngine.SlotCount(layout), DockEngine.TreeLeaves(applied).Count);
            Assert.True(DockEngine.UsesLegacyLayout(applied));
        }
        var snapped = DockEngine.Snap(s, "chat:c", SnapZone.BottomRight);
        Assert.Equal(StageLayout.Quad, snapped.Layout);
        var quadRects = DockEngine.TreeLeaves(snapped).Select(l => l.Rect).ToArray();
        var quadExpected = DockEngine.Slots(StageLayout.Quad, 0.5, 0.5);
        for (int i = 0; i < quadExpected.Length; i++) Assert.True(RectNear(quadExpected[i], quadRects[i]));
        Assert.True(DockEngine.UsesLegacyLayout(snapped));
    }

    [Fact]
    public void MixedOperations_NeverLoseOrDuplicateWindows()
    {
        var s = DockEngine.Open(DockState.Empty, "chat:a", WindowKind.Chat, "A", "blue", "a");
        s = DockEngine.Open(s, "chat:b", WindowKind.Chat, "B", "violet", "b");
        s = DockEngine.Open(s, "chat:c", WindowKind.Chat, "C", "rose", "c");
        s = DockEngine.Open(s, "tool:git", WindowKind.Git, "Git", "orange");
        s = DockEngine.DockTo(s, "chat:b", "chat:a", DockDropZone.Bottom);
        s = DockEngine.DockTo(s, "chat:c", "chat:a", DockDropZone.Right);
        s = DockEngine.DockTo(s, "tool:git", "chat:c", DockDropZone.Right);
        s = DockEngine.SetTreeRatio(s, "r", 0.4);
        s = DockEngine.DockTo(s, "chat:b", "tool:git", DockDropZone.Center);
        s = DockEngine.ToggleMinimize(s, "chat:c");
        s = DockEngine.Focus(s, "chat:c");
        s = DockEngine.DockTo(s, "chat:a", "chat:c", DockDropZone.Top);
        var expected = new[] { "chat:a", "chat:b", "chat:c", "tool:git" };
        AssertNoDuplicateLeavesAndAllWindowsKept(s, expected);
        Assert.Equal(4, s.Windows.Length);
        Assert.All(DockEngine.TreeLeaves(s), l =>
        {
            Assert.True(l.Rect.W > 0.01 && l.Rect.H > 0.01);
            Assert.True(l.Rect.X >= -1e-9 && l.Rect.Y >= -1e-9);
            Assert.True(l.Rect.Right <= 1 + 1e-9 && l.Rect.Bottom <= 1 + 1e-9);
        });
    }
}
