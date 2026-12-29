using System;
using System.Collections.Generic;
using System.Linq;
using AwaDock.Core;
using AwaDock.Pages;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI;
using AwAUI.Platform;
using AwAUI.Text.Testing;
using AwAUI.UI;
using Xunit;

namespace AwaDock.Tests;

/// <summary>v2.4 侧栏会话直接拖到舞台 5 向停靠 / 菜单停靠与取消回归。</summary>
public sealed class SessionDockUiTests
{
    static IEnumerable<Element> Descendants(Element root)
    {
        foreach (var child in root.ElementChildren)
        {
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }

    static List<Element> ByClass(Element root, string cls) =>
        Descendants(root).Where(e => e.Classes.Contains(cls)).ToList();

    static Element One(Element root, string cls) => Assert.Single(ByClass(root, cls));

    static (UIRoot Root, AppStore Store) Mount(int width = 1400, int height = 840)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, new DemoHostServices("Headless"));
        var pipeline = new RenderPipeline(new TestTextEngine()) { IncludeAppStyleSheets = true };
        pipeline.SetViewport(new Size(width, height), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(new MainView { Store = store });
        for (int i = 0; i < 6; i++) root.RunFrame();
        return (root, store);
    }

    static RawPointerEvent Pointer(RawPointerEventType type, float x, float y, PointerButtons changed) =>
        new(type, PointerType.Mouse, 1, new Point(x, y),
            type == RawPointerEventType.Move ? PointerButtons.None : PointerButtons.Left,
            type is RawPointerEventType.Up or RawPointerEventType.Cancel ? PointerButtons.None : PointerButtons.Left,
            KeyModifiers.None, TimeSpan.Zero);

    static void Frames(UIRoot root, int count = 3)
    {
        for (int i = 0; i < count; i++) root.RunFrame();
    }

    static void PressKey(UIRoot root, PhysicalKey key, KeyModifiers modifiers, string logical)
    {
        var ev = new RawKeyEvent(RawKeyEventType.Down, key, modifiers, false, 0, TimeSpan.Zero, logical);
        root.Input.DispatchKey(in ev, logical);
        Frames(root, 2);
    }

    static bool Click(UIRoot root, Element el)
    {
        bool ok = root.Input.DispatchClick(el);
        Frames(root, 3);
        return ok;
    }

    static Element RowFor(UIRoot root, AppStore store, string sessionId)
    {
        var title = store.Session(sessionId)!.Title.Value;
        return ByClass(root.RootElement, "sess-row")
            .First(e => Descendants(e).Any(d => d.Classes.Contains("sess-title") && (d.TextContent ?? string.Empty).Contains(title, StringComparison.Ordinal)));
    }

    static (float X, float Y) RowPoint(Element row)
    {
        var b = row.GetBoundingClientRect();
        return ((float)(b.Left + b.Width * 0.30), (float)(b.Top + b.Height * 0.5));
    }

    static (float X, float Y) TileZonePoint(Element tile, double fx, double fy)
    {
        var b = tile.GetBoundingClientRect();
        return ((float)(b.Left + b.Width * fx), (float)(b.Top + b.Height * fy));
    }

    static List<Element> Tiles(UIRoot root) =>
        ByClass(root.RootElement, "win-tile").Where(t => !t.Classes.Contains("win-empty")).ToList();

    static string[] LeafIds(DockState s) =>
        DockEngine.TreeLeaves(s).Where(l => l.WindowId is not null).Select(l => l.WindowId!).ToArray();

    static void BeginRowDrag(UIRoot root, Element row)
    {
        var (sx, sy) = RowPoint(row);
        root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, sx, sy, PointerButtons.Left));
        Frames(root, 2);
        root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, sx + 9, sy + 4, PointerButtons.None));
        Frames(root, 3);
    }

    [Fact]
    public void DragUnopenedSessionRow_ToTargetLeft_ShowsGuideDocksAndUndoesInOneStep()
    {
        var (root, store) = Mount();
        try
        {
            string[] initialLeaves = LeafIds(store.Dock.Value);
            Assert.False(store.CanUndoLayout.Value);
            var row = RowFor(root, store, "demo-review");
            BeginRowDrag(root, row);

            Assert.Single(ByClass(root.RootElement, "sess-drag-ghost"));
            Assert.Contains("is-dragging", RowFor(root, store, "demo-review").Classes);
            Assert.Contains("is-session-dragging", One(root.RootElement, "stage").Classes);

            var tile = Tiles(root)[0]; // chat:demo-auth 左侧目标窗口
            var (tx, ty) = TileZonePoint(tile, 0.12, 0.5);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, tx, ty, PointerButtons.None));
            Frames(root, 3);
            var guide = Assert.Single(ByClass(root.RootElement, "dock-guide"));
            Assert.Contains("zone-left", guide.Classes);
            Assert.Contains("dock-guide-target", guide.Classes);
            Assert.Single(ByClass(root.RootElement, "sess-drag-ghost"));

            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, tx, ty, PointerButtons.None));
            Frames(root, 4);

            Assert.Empty(ByClass(root.RootElement, "dock-guide"));
            Assert.Empty(ByClass(root.RootElement, "sess-drag-ghost"));
            Assert.DoesNotContain("is-dragging", RowFor(root, store, "demo-review").Classes);
            Assert.DoesNotContain("is-session-dragging", One(root.RootElement, "stage").Classes);
            Assert.False(store.HasSessionDragCandidate);
            Assert.Null(store.SessionDraggingId.Value);

            var dock = store.Dock.Value;
            var review = dock.Find("chat:demo-review");
            Assert.NotNull(review);
            Assert.False(review!.Floating);
            Assert.False(review.Minimized);
            Assert.Equal("chat:demo-review", dock.ActiveId);
            Assert.Equal(new[] { "chat:demo-review", "chat:demo-auth", "chat:demo-worktree" }, LeafIds(dock));
            Assert.Equal(3, dock.Windows.Length);
            Assert.Equal(3, dock.Windows.Select(w => w.Id).Distinct().Count());

            // 一次拖放只记一步历史：Ctrl+Z / UndoLayout 直接回到拖放前。
            Assert.True(store.CanUndoLayout.Value);
            Assert.True(store.UndoLayout());
            Assert.Equal(initialLeaves, LeafIds(store.Dock.Value));
            Assert.Null(store.Dock.Value.Find("chat:demo-review"));
            Assert.False(store.CanUndoLayout.Value);
            Assert.True(store.CanRedoLayout.Value);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void DragUnopenedSessionRow_ToTargetBottom_ShowsZoneGuideAndSplitsVertically()
    {
        var (root, store) = Mount();
        try
        {
            BeginRowDrag(root, RowFor(root, store, "demo-review"));
            var tile = Tiles(root)[0];
            var (tx, ty) = TileZonePoint(tile, 0.5, 0.9);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, tx, ty, PointerButtons.None));
            Frames(root, 3);

            var guide = Assert.Single(ByClass(root.RootElement, "dock-guide"));
            Assert.Contains("zone-bottom", guide.Classes);
            Assert.Contains("dock-guide-target", guide.Classes);

            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, tx, ty, PointerButtons.None));
            Frames(root, 4);

            var dock = store.Dock.Value;
            Assert.Empty(ByClass(root.RootElement, "dock-guide"));
            Assert.Empty(ByClass(root.RootElement, "sess-drag-ghost"));
            Assert.Equal(new[] { "chat:demo-auth", "chat:demo-review", "chat:demo-worktree" }, LeafIds(dock));
            Assert.All(DockEngine.TreeLeaves(dock), l => Assert.NotNull(l.WindowId));
            var leaves = DockEngine.TreeLeaves(dock);
            Assert.Equal(0, leaves[0].Rect.X, 3);
            Assert.Equal(0, leaves[0].Rect.Y, 3);
            Assert.Equal(0.5, leaves[1].Rect.Y, 3);
            Assert.Equal(0.5, leaves[1].Rect.H, 3);
            Assert.Equal(0.5, leaves[1].Rect.W, 3);
            Assert.True(store.Dock.Value.Find("chat:demo-review")!.Docked);
            Assert.Equal("chat:demo-review", dock.ActiveId);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void DragUnopenedSessionRow_ToTargetCenter_ShowsCenterGuideReplacesAndFloatsDisplaced()
    {
        var (root, store) = Mount();
        try
        {
            BeginRowDrag(root, RowFor(root, store, "demo-review"));
            var tile = Tiles(root)[0];
            var (tx, ty) = TileZonePoint(tile, 0.5, 0.5);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, tx, ty, PointerButtons.None));
            Frames(root, 3);

            var guide = Assert.Single(ByClass(root.RootElement, "dock-guide"));
            Assert.Contains("zone-center", guide.Classes);

            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, tx, ty, PointerButtons.None));
            Frames(root, 4);

            var dock = store.Dock.Value;
            Assert.Empty(ByClass(root.RootElement, "dock-guide"));
            Assert.Empty(ByClass(root.RootElement, "sess-drag-ghost"));
            Assert.Equal(new[] { "chat:demo-review", "chat:demo-worktree" }, LeafIds(dock));
            Assert.False(dock.Find("chat:demo-review")!.Floating);
            var displaced = dock.Find("chat:demo-auth")!;
            Assert.True(displaced.Floating);
            Assert.Equal(0, displaced.X, 3);
            Assert.Equal(0.5, displaced.W, 3);
            Assert.Equal(3, dock.Windows.Length);
            Assert.Equal(3, dock.Windows.Select(w => w.Id).Distinct().Count());
            Assert.Equal("chat:demo-review", dock.ActiveId);

            Assert.True(store.UndoLayout());
            Assert.Equal(new[] { "chat:demo-auth", "chat:demo-worktree" }, LeafIds(store.Dock.Value));
            Assert.Null(store.Dock.Value.Find("chat:demo-review"));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void DragExistingMinimizedFloatingSessionRow_RestoresAndDocks()
    {
        var (root, store) = Mount();
        try
        {
            store.OpenChat("demo-review");
            store.MinimizeWindow("chat:demo-review");
            Frames(root, 4);
            Assert.True(store.Dock.Value.Find("chat:demo-review")!.Minimized);
            Assert.True(store.Dock.Value.Find("chat:demo-review")!.Floating);

            BeginRowDrag(root, RowFor(root, store, "demo-review"));
            var tile = Tiles(root)[0];
            var (tx, ty) = TileZonePoint(tile, 0.88, 0.5);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, tx, ty, PointerButtons.None));
            Frames(root, 3);
            var guide = Assert.Single(ByClass(root.RootElement, "dock-guide"));
            Assert.Contains("zone-right", guide.Classes);

            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, tx, ty, PointerButtons.None));
            Frames(root, 4);

            var dock = store.Dock.Value;
            Assert.Empty(ByClass(root.RootElement, "dock-guide"));
            Assert.Empty(ByClass(root.RootElement, "sess-drag-ghost"));
            var review = dock.Find("chat:demo-review")!;
            Assert.False(review.Minimized);
            Assert.False(review.Floating);
            Assert.Equal(new[] { "chat:demo-auth", "chat:demo-review", "chat:demo-worktree" }, LeafIds(dock));
            Assert.Equal(3, dock.Windows.Select(w => w.Id).Distinct().Count());
            Assert.Equal("chat:demo-review", dock.ActiveId);

            // 撤销一步回到拖放前的“最小化浮窗”状态。
            Assert.True(store.UndoLayout());
            var undone = store.Dock.Value.Find("chat:demo-review")!;
            Assert.True(undone.Minimized);
            Assert.True(undone.Floating);
            Assert.Equal(new[] { "chat:demo-auth", "chat:demo-worktree" }, LeafIds(store.Dock.Value));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void DragExistingStageSessionRow_ToOtherTile_MovesNodeWithoutDuplicateLeaf()
    {
        var (root, store) = Mount();
        try
        {
            Assert.Equal(new[] { "chat:demo-auth", "chat:demo-worktree" }, LeafIds(store.Dock.Value));
            BeginRowDrag(root, RowFor(root, store, "demo-auth"));
            var tiles = Tiles(root);
            var target = tiles.First(t => ByClass(t, "win-title").Any(x => (x.TextContent ?? string.Empty).Contains(store.Session("demo-worktree")!.Title.Value, StringComparison.Ordinal)));
            var (tx, ty) = TileZonePoint(target, 0.88, 0.5);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, tx, ty, PointerButtons.None));
            Frames(root, 3);
            var guide = Assert.Single(ByClass(root.RootElement, "dock-guide"));
            Assert.Contains("zone-right", guide.Classes);

            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, tx, ty, PointerButtons.None));
            Frames(root, 4);

            var dock = store.Dock.Value;
            Assert.Empty(ByClass(root.RootElement, "dock-guide"));
            Assert.Equal(new[] { "chat:demo-worktree", "chat:demo-auth" }, LeafIds(dock));
            Assert.Equal(2, DockEngine.TreeLeaves(dock).Count);
            Assert.All(DockEngine.TreeLeaves(dock), l => Assert.NotNull(l.WindowId));
            Assert.Equal(2, dock.Windows.Length);
            Assert.False(dock.Find("chat:demo-auth")!.Floating);
            Assert.Equal("chat:demo-auth", dock.ActiveId);

            Assert.True(store.UndoLayout());
            Assert.Equal(new[] { "chat:demo-auth", "chat:demo-worktree" }, LeafIds(store.Dock.Value));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void DragSessionRow_EscAndPointerCancel_CancelCleanlyWithoutDockChangeOrToast()
    {
        var (root, store) = Mount();
        try
        {
            string before = DockJson.Serialize(store.Dock.Value with
            {
                ActiveId = null,
                Windows = store.Dock.Value.Windows.OrderBy(w => w.Id, StringComparer.Ordinal).Select(w => w with { Z = 0 }).ToArray(),
            });

            BeginRowDrag(root, RowFor(root, store, "demo-review"));
            var tile = Tiles(root)[0];
            var (tx, ty) = TileZonePoint(tile, 0.12, 0.5);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, tx, ty, PointerButtons.None));
            Frames(root, 3);
            Assert.NotEmpty(ByClass(root.RootElement, "dock-guide"));
            Assert.Single(ByClass(root.RootElement, "sess-drag-ghost"));

            PressKey(root, PhysicalKey.Escape, KeyModifiers.None, "Escape");

            Assert.Empty(ByClass(root.RootElement, "dock-guide"));
            Assert.Empty(ByClass(root.RootElement, "sess-drag-ghost"));
            Assert.DoesNotContain("is-dragging", RowFor(root, store, "demo-review").Classes);
            Assert.False(store.HasSessionDragCandidate);
            Assert.Null(store.SessionDraggingId.Value);
            Assert.Equal(string.Empty, store.Toast.Value);
            Assert.False(store.CanUndoLayout.Value);
            Assert.Equal(before, DockJson.Serialize(store.Dock.Value with
            {
                ActiveId = null,
                Windows = store.Dock.Value.Windows.OrderBy(w => w.Id, StringComparer.Ordinal).Select(w => w with { Z = 0 }).ToArray(),
            }));

            // 取消后松手不应落位或打开会话。
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, tx, ty, PointerButtons.None));
            Frames(root, 3);
            Assert.Null(store.Dock.Value.Find("chat:demo-review"));
            Assert.Equal(string.Empty, store.Toast.Value);

            // pointercancel 同样取消并清理。
            BeginRowDrag(root, RowFor(root, store, "demo-review"));
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, tx, ty, PointerButtons.None));
            Frames(root, 3);
            Assert.NotEmpty(ByClass(root.RootElement, "dock-guide"));
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Cancel, tx, ty, PointerButtons.None));
            Frames(root, 3);
            Assert.Empty(ByClass(root.RootElement, "dock-guide"));
            Assert.Empty(ByClass(root.RootElement, "sess-drag-ghost"));
            Assert.DoesNotContain("is-dragging", RowFor(root, store, "demo-review").Classes);
            Assert.False(store.HasSessionDragCandidate);
            Assert.Null(store.SessionDraggingId.Value);
            Assert.Null(store.Dock.Value.Find("chat:demo-review"));
            Assert.Equal(string.Empty, store.Toast.Value);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void DragSessionRow_ToInvalidArea_OnlyOpensSessionWithoutError()
    {
        var (root, store) = Mount();
        try
        {
            BeginRowDrag(root, RowFor(root, store, "demo-review"));
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, 12, 10, PointerButtons.None));
            Frames(root, 3);
            Assert.Empty(ByClass(root.RootElement, "dock-guide"));

            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, 12, 10, PointerButtons.None));
            Frames(root, 4);

            Assert.Empty(ByClass(root.RootElement, "dock-guide"));
            Assert.Empty(ByClass(root.RootElement, "sess-drag-ghost"));
            Assert.Equal(string.Empty, store.Toast.Value);
            var dock = store.Dock.Value;
            var review = dock.Find("chat:demo-review");
            Assert.NotNull(review);
            Assert.True(review!.Floating);
            Assert.Equal("chat:demo-review", dock.ActiveId);
            Assert.Equal("demo-review", store.ActiveChatId.Value);
            // 无效落点不改变原舞台树。
            Assert.Equal(new[] { "chat:demo-auth", "chat:demo-worktree" }, LeafIds(dock));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void DragUnopenedSessionRow_ToStageEdgeSnap_ShowsSnapGuideAndDocksLeftHalf()
    {
        var (root, store) = Mount();
        try
        {
            BeginRowDrag(root, RowFor(root, store, "demo-review"));
            var stageBox = One(root.RootElement, "stage").GetBoundingClientRect();
            float ex = (float)(stageBox.Left + 3);
            float ey = (float)(stageBox.Top + stageBox.Height * 0.5);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, ex, ey, PointerButtons.None));
            Frames(root, 3);

            var guide = Assert.Single(ByClass(root.RootElement, "dock-guide"));
            Assert.Contains("dock-guide-snap", guide.Classes);
            Assert.Contains("dock-guide-edge", guide.Classes);
            Assert.Contains("snap-zone-left", guide.Classes);
            Assert.Empty(ByClass(root.RootElement, "dock-guide-target"));

            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, ex, ey, PointerButtons.None));
            Frames(root, 4);

            Assert.Empty(ByClass(root.RootElement, "dock-guide"));
            Assert.Empty(ByClass(root.RootElement, "sess-drag-ghost"));
            Assert.DoesNotContain("is-dragging", RowFor(root, store, "demo-review").Classes);
            var dock = store.Dock.Value;
            var review = dock.Find("chat:demo-review")!;
            Assert.False(review.Floating);
            Assert.False(review.Minimized);
            Assert.Equal(StageLayout.Columns2, dock.Layout);
            Assert.Equal("chat:demo-review", dock.Slots[0]);
            Assert.Equal("chat:demo-auth", dock.Slots[1]);
            Assert.True(dock.Find("chat:demo-worktree")!.Floating);
            Assert.Equal(3, dock.Windows.Select(w => w.Id).Distinct().Count());
            Assert.Equal("chat:demo-review", dock.ActiveId);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void SessionRow_ClickStillOpens_AndMenuOffersDockAndFloatActions()
    {
        var (root, store) = Mount();
        try
        {
            // 原有点击打开行为保留（按下 / 抬起不移动）。
            var row = RowFor(root, store, "demo-review");
            var (sx, sy) = RowPoint(row);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, sx, sy, PointerButtons.Left));
            Frames(root, 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, sx, sy, PointerButtons.None));
            Frames(root, 4);
            Assert.Equal("demo-review", store.ActiveChatId.Value);
            Assert.NotNull(store.Dock.Value.Find("chat:demo-review"));
            Assert.Empty(ByClass(root.RootElement, "sess-drag-ghost"));

            store.CloseWindow("chat:demo-review");
            Frames(root, 3);

            // 更多按钮不触发拖拽。
            var more = Assert.Single(ByClass(RowFor(root, store, "demo-review"), "sess-more-btn"));
            var mb = more.GetBoundingClientRect();
            float mx = (float)(mb.Left + mb.Width / 2), my = (float)(mb.Top + mb.Height / 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, mx, my, PointerButtons.Left));
            Frames(root, 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, mx + 60, my + 20, PointerButtons.None));
            Frames(root, 3);
            Assert.Empty(ByClass(root.RootElement, "sess-drag-ghost"));
            Assert.False(store.HasSessionDragCandidate);
            Assert.DoesNotContain("is-dragging", RowFor(root, store, "demo-review").Classes);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, mx + 60, my + 20, PointerButtons.None));
            Frames(root, 2);

            // 菜单包含 4 向分屏 / 浮窗 / 聚焦项。
            var more2 = Assert.Single(ByClass(RowFor(root, store, "demo-review"), "sess-more-btn"));
            Assert.True(Click(root, more2));
            var menu = One(root.RootElement, "sess-menu");
            Assert.NotEmpty(ByClass(menu, "menu-focus"));
            Assert.NotEmpty(ByClass(menu, "menu-dock-right"));
            Assert.NotEmpty(ByClass(menu, "menu-dock-left"));
            Assert.NotEmpty(ByClass(menu, "menu-dock-top"));
            Assert.NotEmpty(ByClass(menu, "menu-dock-bottom"));
            Assert.NotEmpty(ByClass(menu, "menu-float"));

            // 菜单：在右侧分屏打开（相对当前活动窗口）。
            Assert.True(Click(root, One(menu, "menu-dock-right")));
            var dock = store.Dock.Value;
            Assert.Empty(ByClass(root.RootElement, "sess-menu"));
            var review = dock.Find("chat:demo-review");
            Assert.NotNull(review);
            Assert.False(review!.Floating);
            Assert.Equal(new[] { "chat:demo-auth", "chat:demo-review", "chat:demo-worktree" }, LeafIds(dock));
            Assert.Equal(3, dock.Windows.Select(w => w.Id).Distinct().Count());

            // 菜单：作为浮窗打开（已打开则浮出，不重复窗口）。
            Assert.True(Click(root, Assert.Single(ByClass(RowFor(root, store, "demo-review"), "sess-more-btn"))));
            var menu2 = One(root.RootElement, "sess-menu");
            Assert.True(Click(root, One(menu2, "menu-float")));
            dock = store.Dock.Value;
            Assert.True(dock.Find("chat:demo-review")!.Floating);
            Assert.Equal(3, dock.Windows.Select(w => w.Id).Distinct().Count());
            Assert.Equal(new[] { "chat:demo-auth", "chat:demo-worktree" }, LeafIds(dock));

            // 已打开会话菜单点击聚焦项不会新增窗口。
            Assert.True(Click(root, Assert.Single(ByClass(RowFor(root, store, "demo-review"), "sess-more-btn"))));
            var menu3 = One(root.RootElement, "sess-menu");
            Assert.True(Click(root, One(menu3, "menu-focus")));
            Assert.Equal("demo-review", store.ActiveChatId.Value);
            Assert.Equal(3, store.Dock.Value.Windows.Select(w => w.Id).Distinct().Count());
        }
        finally
        {
            store.Dispose();
        }
    }
}
