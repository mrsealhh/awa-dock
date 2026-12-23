using System;
using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class DockEngineTests
{
    static DockState WithThree()
    {
        var s = DockState.Empty;
        s = DockEngine.Open(s, "chat:a", WindowKind.Chat, "会话 A", "blue", "a");
        s = DockEngine.Open(s, "chat:b", WindowKind.Chat, "会话 B", "violet", "b");
        s = DockEngine.Open(s, "chat:c", WindowKind.Chat, "会话 C", "rose", "c");
        return s;
    }

    [Fact]
    public void FirstChatDocksIntoStage_SecondFloats()
    {
        var s = DockEngine.Open(DockState.Empty, "chat:a", WindowKind.Chat, "A", "blue", "a");
        Assert.Equal(StageLayout.Single, s.Layout);
        Assert.Equal("chat:a", s.Slots[0]);
        Assert.False(s.Find("chat:a")!.Floating);
        Assert.Equal("chat:a", s.ActiveId);

        var s2 = DockEngine.Open(s, "chat:b", WindowKind.Chat, "B", "violet", "b");
        Assert.True(s2.Find("chat:b")!.Floating);
        Assert.Equal(2, s2.Windows.Length);
        Assert.Equal("chat:b", s2.ActiveId);
        Assert.Equal("chat:a", s2.Slots[0]);
    }

    [Fact]
    public void OpenSameWindowFocusesWithoutDuplicate()
    {
        var s = WithThree();
        var again = DockEngine.Open(s, "chat:b", WindowKind.Chat, "B2", "violet", "b");
        Assert.Equal(3, again.Windows.Length);
        Assert.Equal("chat:b", again.ActiveId);
        Assert.Equal("会话 A", again.Find("chat:a")!.Title);
        Assert.Equal("会话 B", again.Find("chat:b")!.Title);
    }

    [Fact]
    public void SlotGeometry_CoversStageWithoutGaps()
    {
        foreach (var layout in DockEngine.Templates)
        {
            var rects = DockEngine.Slots(layout, 0.5, 0.5);
            Assert.Equal(DockEngine.SlotCount(layout), rects.Length);
            double area = rects.Sum(r => r.W * r.H);
            Assert.InRange(area, 0.999, 1.001);
            foreach (var r in rects)
            {
                Assert.True(r.W > 0.1 && r.H > 0.1);
                Assert.True(r.X >= 0 && r.Y >= 0);
            }
        }
    }

    [Fact]
    public void Columns3_IsThreeEqualColumns()
    {
        var rects = DockEngine.Slots(StageLayout.Columns3, 0.7, 0.7);
        Assert.Equal(3, rects.Length);
        Assert.Equal(0, rects[0].X, 3);
        Assert.Equal(1d / 3, rects[1].X, 3);
        Assert.Equal(2d / 3, rects[2].X, 3);
        Assert.All(rects, r => Assert.Equal(1, r.H));
    }

    [Fact]
    public void SnapRight_CreatesColumns2_AndKeepsOtherStageWindow()
    {
        var s = WithThree();
        var snapped = DockEngine.Snap(s, "chat:b", SnapZone.Right);
        Assert.Equal(StageLayout.Columns2, snapped.Layout);
        Assert.Equal("chat:a", snapped.Slots[0]);
        Assert.Equal("chat:b", snapped.Slots[1]);
        Assert.False(snapped.Find("chat:b")!.Floating);
        Assert.False(snapped.Find("chat:a")!.Floating);
        // C 原本就是浮窗，保持浮窗且位置不变
        var c = snapped.Find("chat:c")!;
        Assert.True(c.Floating);
        Assert.Equal(s.Find("chat:c")!.X, c.X);
        Assert.Equal("chat:b", snapped.ActiveId);
        Assert.Equal(3, snapped.Windows.Length);
    }

    [Fact]
    public void SnapLeft_KeepsTwoDockedAndSpillsExtrasToFloating()
    {
        var s = DockEngine.ApplyLayout(WithThree(), StageLayout.Columns3);
        Assert.Equal(3, s.DockedWindows().Count());
        var snapped = DockEngine.Snap(s, "chat:c", SnapZone.Left);
        Assert.Equal(StageLayout.Columns2, snapped.Layout);
        Assert.Equal("chat:c", snapped.Slots[0]);
        Assert.Equal("chat:a", snapped.Slots[1]);
        // B 被挤出舞台，但必须作为浮窗保留（不能丢窗口）
        var b = snapped.Find("chat:b")!;
        Assert.True(b.Floating);
        Assert.Equal(3, snapped.Windows.Length);
        Assert.Equal(2, snapped.DockedWindows().Count());
        var rects = DockEngine.Slots(s);
        var oldB = rects[s.Windows.First(w => w.Id == "chat:b").Slot];
        Assert.Equal(oldB.X, b.X, 3);
        Assert.Equal(oldB.Y, b.Y, 3);
    }

    [Fact]
    public void SnapCorner_CreatesQuadAndFillsRemainingQuadrantsInOrder()
    {
        var s = DockEngine.ApplyLayout(WithThree(), StageLayout.Columns3);
        var snapped = DockEngine.Snap(s, "chat:c", SnapZone.BottomRight);
        Assert.Equal(StageLayout.Quad, snapped.Layout);
        Assert.Equal("chat:a", snapped.Slots[0]);
        Assert.Equal("chat:b", snapped.Slots[1]);
        Assert.Null(snapped.Slots[2]);
        Assert.Equal("chat:c", snapped.Slots[3]);
        Assert.Equal(3, snapped.Windows.Length);
        var rects = DockEngine.Slots(snapped);
        Assert.Equal(0.5, rects[3].X, 3);
        Assert.Equal(0.5, rects[3].Y, 3);
        Assert.Equal(3, snapped.Find("chat:c")!.Slot);
    }

    [Fact]
    public void SnapTop_MaximizesAndSpillsPreviousStageWindowToItsOldRect()
    {
        var s = DockEngine.Snap(WithThree(), "chat:b", SnapZone.Right);
        var max = DockEngine.Snap(s, "chat:b", SnapZone.Top);
        Assert.Equal(StageLayout.Single, max.Layout);
        Assert.Equal("chat:b", max.Slots[0]);
        Assert.True(DockEngine.IsMaximized(max, "chat:b"));
        Assert.Equal(3, max.Windows.Length);
        var a = max.Find("chat:a")!;
        Assert.True(a.Floating);
        Assert.Equal(0, a.X, 3);
        Assert.Equal(0, a.Y, 3);
        Assert.Equal(0.5, a.W, 3);
        Assert.Equal(1, a.H, 3);
    }

    [Fact]
    public void SnapUnknownOrNone_IsNoOp()
    {
        var s = WithThree();
        Assert.Same(s, DockEngine.Snap(s, "missing", SnapZone.Left));
        Assert.Same(s, DockEngine.Snap(s, "chat:b", SnapZone.None));
    }

    [Fact]
    public void ToggleMinimize_FreesSlot_AndRestoreReturnsToSlot()
    {
        var s = DockEngine.Snap(WithThree(), "chat:b", SnapZone.Right);
        var min = DockEngine.ToggleMinimize(s, "chat:a");
        Assert.True(min.Find("chat:a")!.Minimized);
        Assert.Null(min.Slots[0]);
        Assert.Equal("chat:b", min.ActiveId);

        var restored = DockEngine.ToggleMinimize(min, "chat:a");
        Assert.False(restored.Find("chat:a")!.Minimized);
        Assert.Equal("chat:a", restored.Slots[0]);
        Assert.Equal("chat:a", restored.ActiveId);
    }

    [Fact]
    public void MinimizeFloating_RestoresToCascadeNotLost()
    {
        var s = DockEngine.Open(DockState.Empty, "tool:git", WindowKind.Git, "Git", "orange");
        var min = DockEngine.ToggleMinimize(s, "tool:git");
        Assert.True(min.Find("tool:git")!.Minimized);
        Assert.Null(min.ActiveId);
        var back = DockEngine.Focus(min, "tool:git");
        Assert.False(back.Find("tool:git")!.Minimized);
        Assert.True(back.Find("tool:git")!.Floating);
        Assert.InRange(back.Find("tool:git")!.W, 0.2, 1);
    }

    [Fact]
    public void Close_ClearsSlotAndMovesFocusToMostRecentVisible()
    {
        var s = DockEngine.Snap(WithThree(), "chat:b", SnapZone.Right);
        var closed = DockEngine.Close(s, "chat:b");
        Assert.Null(closed.Find("chat:b"));
        Assert.Equal(2, closed.Windows.Length);
        Assert.Null(closed.Slots[1]);
        Assert.Equal("chat:c", closed.ActiveId);
    }

    [Fact]
    public void Float_TearsOffDockedWindowKeepingTileRect()
    {
        var s = DockEngine.Snap(WithThree(), "chat:b", SnapZone.Right);
        var floated = DockEngine.Float(s, "chat:b");
        var b = floated.Find("chat:b")!;
        Assert.True(b.Floating);
        Assert.Equal(0.5, b.X, 3);
        Assert.Equal(0.5, b.W, 3);
        Assert.Null(floated.Slots[1]);
        Assert.Equal("chat:b", floated.ActiveId);
    }

    [Fact]
    public void MoveFloating_ClampsInsideStage()
    {
        var s = DockEngine.Open(DockState.Empty, "tool:git", WindowKind.Git, "Git", "orange");
        var moved = DockEngine.MoveFloating(s, "tool:git", 5, -3);
        var w = moved.Find("tool:git")!;
        Assert.Equal(1 - w.W, w.X, 3);
        Assert.Equal(0, w.Y, 3);
    }

    [Fact]
    public void ResizeFloating_EnforcesMinimums()
    {
        var s = DockEngine.Open(DockState.Empty, "tool:git", WindowKind.Git, "Git", "orange");
        var resized = DockEngine.ResizeFloating(s, "tool:git", 0.01, 0.01);
        var w = resized.Find("tool:git")!;
        Assert.Equal(DockEngine.MinFloatW, w.W, 3);
        Assert.Equal(DockEngine.MinFloatH, w.H, 3);
    }

    [Fact]
    public void ApplyLayout_ResetsSplits_AndSpillsExtras()
    {
        var s = WithThree();
        var quad = DockEngine.ApplyLayout(s, StageLayout.Quad);
        Assert.Equal(StageLayout.Quad, quad.Layout);
        Assert.Equal(0.5, quad.ColSplit);
        Assert.Equal(0.5, quad.RowSplit);
        Assert.Equal(3, quad.DockedWindows().Count());
        Assert.Equal(3, quad.Windows.Length);

        // 四个窗口 → Quad 全放下；第五个才溢出
        s = DockEngine.Open(quad, "chat:d", WindowKind.Chat, "D", "cyan", "d");
        var quad4 = DockEngine.ApplyLayout(s, StageLayout.Quad);
        Assert.Equal(4, quad4.DockedWindows().Count());
        var s5 = DockEngine.Open(quad4, "chat:e", WindowKind.Chat, "E", "amber", "e");
        var quad5 = DockEngine.ApplyLayout(s5, StageLayout.Quad);
        Assert.Equal(4, quad5.DockedWindows().Count());
        Assert.True(quad5.Find("chat:e")!.Floating);
        Assert.Equal(5, quad5.Windows.Length);
    }

    [Fact]
    public void ArrangeAll_PicksTemplateByVisibleCount()
    {
        var s = DockEngine.Open(DockState.Empty, "chat:a", WindowKind.Chat, "A", "blue", "a");
        s = DockEngine.Open(s, "chat:b", WindowKind.Chat, "B", "violet", "b");
        Assert.Equal(StageLayout.Columns2, DockEngine.ArrangeAll(s).Layout);
        var third = DockEngine.Open(s, "chat:c", WindowKind.Chat, "C", "rose", "c");
        Assert.Equal(StageLayout.Columns3, DockEngine.ArrangeAll(third).Layout);
        var fourth = DockEngine.Open(third, "chat:d", WindowKind.Chat, "D", "cyan", "d");
        Assert.Equal(StageLayout.Quad, DockEngine.ArrangeAll(fourth).Layout);
        Assert.Equal(4, DockEngine.ArrangeAll(fourth).DockedWindows().Count());
    }

    [Fact]
    public void ApplyLayout_SingleSpillsOthersAsFloating()
    {
        var s = DockEngine.ApplyLayout(WithThree(), StageLayout.Columns3);
        var single = DockEngine.ApplyLayout(s, StageLayout.Single);
        Assert.Equal("chat:a", single.Slots[0]);
        Assert.Equal(2, single.Windows.Count(w => w.Floating));
        Assert.Equal(3, single.Windows.Length);
    }

    [Fact]
    public void SetSplit_ClampsToReadableRange()
    {
        var s = DockEngine.Snap(WithThree(), "chat:b", SnapZone.Right);
        Assert.Equal(0.22, DockEngine.SetSplit(s, colSplit: 0.01).ColSplit, 3);
        Assert.Equal(0.78, DockEngine.SetSplit(s, colSplit: 0.99).ColSplit, 3);
        Assert.Equal(0.61, DockEngine.SetSplit(s, colSplit: 0.61).ColSplit, 3);
        Assert.Equal(s.RowSplit, DockEngine.SetSplit(s, colSplit: 0.6).RowSplit, 3);
    }

    [Fact]
    public void DetectZone_MatchesEdgesAndCorners()
    {
        // stage at (100,100) 1000x600
        Assert.Equal(SnapZone.TopLeft, DockEngine.DetectZone(110, 110, 100, 100, 1000, 600));
        Assert.Equal(SnapZone.TopRight, DockEngine.DetectZone(1080, 110, 100, 100, 1000, 600));
        Assert.Equal(SnapZone.BottomLeft, DockEngine.DetectZone(110, 680, 100, 100, 1000, 600));
        Assert.Equal(SnapZone.BottomRight, DockEngine.DetectZone(1080, 680, 100, 100, 1000, 600));
        Assert.Equal(SnapZone.Left, DockEngine.DetectZone(110, 400, 100, 100, 1000, 600));
        Assert.Equal(SnapZone.Right, DockEngine.DetectZone(1088, 400, 100, 100, 1000, 600));
        Assert.Equal(SnapZone.Top, DockEngine.DetectZone(600, 110, 100, 100, 1000, 600));
        Assert.Equal(SnapZone.None, DockEngine.DetectZone(600, 400, 100, 100, 1000, 600));
        Assert.Equal(SnapZone.None, DockEngine.DetectZone(600, 680, 100, 100, 1000, 600));
    }

    [Fact]
    public void ZoneRect_MatchesTargetTemplateGeometry()
    {
        Assert.Equal(DockEngine.Slots(StageLayout.Columns2, 0.5, 0.5)[0], DockEngine.ZoneRect(SnapZone.Left));
        Assert.Equal(DockEngine.Slots(StageLayout.Columns2, 0.5, 0.5)[1], DockEngine.ZoneRect(SnapZone.Right));
        Assert.Equal(new RectF(0, 0, 1, 1), DockEngine.ZoneRect(SnapZone.Top));
        var quad = DockEngine.Slots(StageLayout.Quad, 0.5, 0.5);
        Assert.Equal(quad[0], DockEngine.ZoneRect(SnapZone.TopLeft));
        Assert.Equal(quad[3], DockEngine.ZoneRect(SnapZone.BottomRight));
    }

    [Fact]
    public void ToggleMaximize_FromFloatingGoesSingle_AndIsIdempotent()
    {
        var s = WithThree();
        var max = DockEngine.ToggleMaximize(s, "chat:c");
        Assert.Equal(StageLayout.Single, max.Layout);
        Assert.Equal("chat:c", max.Slots[0]);
        Assert.True(DockEngine.IsMaximized(max, "chat:c"));
        Assert.Same(max, DockEngine.ToggleMaximize(max, "chat:c"));
    }

    [Fact]
    public void JsonRoundTrip_PreservesLayoutAndWindows()
    {
        var s = DockEngine.Snap(WithThree(), "chat:c", SnapZone.BottomRight);
        s = DockEngine.SetSplit(s, colSplit: 0.42, rowSplit: 0.6);
        s = DockEngine.ToggleMinimize(s, "chat:c");
        var back = DockJson.Deserialize(DockJson.Serialize(s));
        Assert.NotNull(back);
        Assert.Equal(s.Layout, back!.Layout);
        Assert.Equal(s.ColSplit, back.ColSplit, 3);
        Assert.Equal(s.RowSplit, back.RowSplit, 3);
        Assert.Equal(s.ActiveId, back.ActiveId);
        Assert.Equal(s.Windows.Length, back.Windows.Length);
        Assert.Equal(s.Slots, back.Slots);
        Assert.Contains(back.Windows, w => w.Id == "chat:c" && w.Minimized);
    }

    [Fact]
    public void Normalize_RepairsCorruptSlicesAndClampsFloats()
    {
        var broken = new DockState
        {
            Layout = StageLayout.Columns2,
            Slots = ["chat:zzz", "chat:a", "chat:b"],
            Windows =
            [
                new DockWindow("chat:a", WindowKind.Chat, "A", "blue", "a", false, 0, 0, 1, 1, false, 99, 1),
                new DockWindow("chat:b", WindowKind.Chat, "B", "violet", "b", true, 2.5, -1, 0.01, 0.01, false, 0, 2),
            ],
            ActiveId = "ghost",
        };
        var fixedState = DockJson.Normalize(broken);
        Assert.Equal(2, fixedState.Slots.Length);
        Assert.Null(fixedState.Slots[0]);
        Assert.Equal("chat:a", fixedState.Slots[1]);
        var b = fixedState.Find("chat:b")!;
        Assert.InRange(b.X, 0, 1);
        Assert.Equal(DockEngine.MinFloatW, b.W, 3);
        Assert.Equal("chat:b", fixedState.ActiveId);
    }

    [Fact]
    public void DockJson_RejectsGarbage()
    {
        Assert.Null(DockJson.Deserialize("not json"));
        Assert.Null(DockJson.Deserialize(""));
        Assert.Null(DockJson.Deserialize(null));
    }
}
