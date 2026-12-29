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

/// <summary>v2.3 停靠交互质感：布局撤销重做、拖拽取消/回滚、边缘命中与分隔线精修。</summary>
public sealed class DockUxUiTests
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
        new(type, PointerType.Mouse, 1, new Point(x, y), changed,
            type == RawPointerEventType.Up ? PointerButtons.None : PointerButtons.Left,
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

    static (float X, float Y) TitlePoint(Element window)
    {
        var title = ByClass(window, "win-title").Single();
        var box = title.GetBoundingClientRect();
        return ((float)(box.Left + Math.Min(20, box.Width / 2)), (float)(box.Top + box.Height / 2));
    }

    static string[] LeafIds(DockState s) =>
        DockEngine.TreeLeaves(s).Where(l => l.WindowId is not null).Select(l => l.WindowId!).ToArray();

    static string SnapshotGeometry(DockState s) =>
        DockJson.Serialize(s with
        {
            ActiveId = null,
            Windows = s.Windows.OrderBy(w => w.Id, StringComparer.Ordinal).Select(w => w with { Z = 0 }).ToArray(),
        });

    static DockState NestedThreeWindows(AppStore store)
    {
        store.OpenChat("demo-review");
        store.DockWindowTo("chat:demo-review", "chat:demo-worktree", DockDropZone.Bottom);
        return store.Dock.Value;
    }

    [Fact]
    public void LayoutHistory_UndoRedo_ShortcutsToolbarAndPaletteAvailability()
    {
        var (root, store) = Mount();
        try
        {
            var undoBtn = One(root.RootElement, "layout-hist-undo");
            var redoBtn = One(root.RootElement, "layout-hist-redo");
            var resetBtn = One(root.RootElement, "layout-hist-reset");
            Assert.True(undoBtn.Classes.Contains("is-disabled"));
            Assert.True(redoBtn.Classes.Contains("is-disabled"));
            Assert.False(string.IsNullOrWhiteSpace(resetBtn.AriaLabel));
            Assert.False(store.CanUndoLayout.Value);
            Assert.False(store.CanRedoLayout.Value);
            Assert.False(store.ExecutePaletteCommand("layout.undo"));
            Assert.False(store.ExecutePaletteCommand("layout.redo"));

            // 命令面板初始状态：撤销/重做命令可见且标注不可用。
            store.OpenPalette(PaletteMode.Commands);
            Frames(root);
            Assert.Contains("is-disabled", One(root.RootElement, "cmd-layout-undo").Classes);
            Assert.Contains("is-disabled", One(root.RootElement, "cmd-layout-redo").Classes);
            store.ClosePalette();
            Frames(root);
            root.FocusManager.ClearFocus();
            store.SetPaletteQuery(string.Empty);

            var baseline = SnapshotGeometry(store.Dock.Value);
            store.ApplyLayout(StageLayout.Quad);
            Frames(root);
            string quad = SnapshotGeometry(store.Dock.Value);
            Assert.True(store.CanUndoLayout.Value);
            Assert.False(One(root.RootElement, "layout-hist-undo").Classes.Contains("is-disabled"));
            Assert.True(One(root.RootElement, "layout-hist-redo").Classes.Contains("is-disabled"));

            store.ApplyLayout(StageLayout.Rows2);
            Frames(root);
            string rows2 = SnapshotGeometry(store.Dock.Value);

            PressKey(root, PhysicalKey.KeyZ, KeyModifiers.Control, "z");
            Assert.Equal(quad, SnapshotGeometry(store.Dock.Value));
            PressKey(root, PhysicalKey.KeyZ, KeyModifiers.Control, "z");
            Assert.Equal(baseline, SnapshotGeometry(store.Dock.Value));
            Assert.False(store.CanUndoLayout.Value);
            Assert.True(store.CanRedoLayout.Value);
            Assert.False(One(root.RootElement, "layout-hist-redo").Classes.Contains("is-disabled"));

            PressKey(root, PhysicalKey.KeyZ, KeyModifiers.Control | KeyModifiers.Shift, "Z");
            Assert.Equal(quad, SnapshotGeometry(store.Dock.Value));
            PressKey(root, PhysicalKey.KeyY, KeyModifiers.Control, "y");
            Assert.Equal(rows2, SnapshotGeometry(store.Dock.Value));

            // 工具栏撤销 + 重做按钮。
            Assert.True(Click(root, One(root.RootElement, "layout-hist-undo")));
            Assert.Equal(quad, SnapshotGeometry(store.Dock.Value));
            Assert.True(Click(root, One(root.RootElement, "layout-hist-redo")));
            Assert.Equal(rows2, SnapshotGeometry(store.Dock.Value));

            // 新操作清空重做栈；不可用命令不关闭面板。
            store.UndoLayout();
            Frames(root);
            store.ApplyLayout(StageLayout.Columns3);
            Frames(root);
            Assert.False(store.CanRedoLayout.Value);
            Assert.True(One(root.RootElement, "layout-hist-redo").Classes.Contains("is-disabled"));
            store.OpenPalette(PaletteMode.Commands);
            Frames(root);
            Assert.True(store.ExecutePaletteCommand("layout.undo"));
            Assert.NotNull(store.Dock.Value);
            Assert.True(store.RedoLayout());
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void CtrlZ_DoesNotInterceptWhenTextInputFocused()
    {
        var (root, store) = Mount();
        try
        {
            store.ApplyLayout(StageLayout.Quad);
            Frames(root);
            string before = SnapshotGeometry(store.Dock.Value);
            Assert.True(store.CanUndoLayout.Value);

            store.OpenPalette(PaletteMode.Search);
            Frames(root, 4);
            var input = Assert.IsType<InputElement>(One(root.RootElement, "palette-input"));
            Assert.True(input.Focus());
            Frames(root, 2);
            PressKey(root, PhysicalKey.KeyZ, KeyModifiers.Control, "z");
            PressKey(root, PhysicalKey.KeyZ, KeyModifiers.Control | KeyModifiers.Shift, "Z");
            PressKey(root, PhysicalKey.KeyY, KeyModifiers.Control, "y");

            Assert.Equal(before, SnapshotGeometry(store.Dock.Value));
            Assert.True(store.PaletteOpen.Value);
            Assert.True(store.CanUndoLayout.Value);
            Assert.False(store.CanRedoLayout.Value);

            store.ClosePalette();
            Frames(root);
            root.FocusManager.ClearFocus();
            PressKey(root, PhysicalKey.KeyZ, KeyModifiers.Control, "z");
            Assert.NotEqual(before, SnapshotGeometry(store.Dock.Value));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void MinimizeAndFocusRestore_AreTrackedInLayoutHistory()
    {
        var (root, store) = Mount();
        try
        {
            var baseline = SnapshotGeometry(store.Dock.Value);
            store.MinimizeWindow("chat:demo-auth");
            Frames(root, 2);
            Assert.True(store.Dock.Value.Find("chat:demo-auth")!.Minimized);
            Assert.True(store.CanUndoLayout.Value);
            var minimized = SnapshotGeometry(store.Dock.Value);

            store.FocusWindow("chat:demo-auth");
            Frames(root, 2);
            Assert.False(store.Dock.Value.Find("chat:demo-auth")!.Minimized);
            var restored = SnapshotGeometry(store.Dock.Value);
            Assert.Equal(baseline, restored);

            Assert.True(store.UndoLayout());
            Assert.Equal(minimized, SnapshotGeometry(store.Dock.Value));
            Assert.True(store.UndoLayout());
            Assert.Equal(baseline, SnapshotGeometry(store.Dock.Value));
            Assert.True(store.RedoLayout());
            Assert.Equal(minimized, SnapshotGeometry(store.Dock.Value));
            Assert.True(store.RedoLayout());
            Assert.Equal(restored, SnapshotGeometry(store.Dock.Value));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void DragFloatingWindow_EscCancelsAndRestoresLayoutWithoutHistory()
    {
        var (root, store) = Mount();
        try
        {
            var initial = SnapshotGeometry(store.Dock.Value);
            store.OpenChat("demo-review");
            Frames(root, 4);
            var before = SnapshotGeometry(store.Dock.Value);
            var stageBox = One(root.RootElement, "stage").GetBoundingClientRect();
            var floating = Assert.Single(ByClass(root.RootElement, "win-float"));
            var (sx, sy) = TitlePoint(floating);

            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, sx, sy, PointerButtons.Left));
            Frames(root, 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, sx + 70, sy + 40, PointerButtons.None));
            Frames(root, 3);
            float leftX = (float)(stageBox.Left + stageBox.Width * 0.06);
            float midY = (float)(stageBox.Top + stageBox.Height * 0.5);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, leftX, midY, PointerButtons.None));
            Frames(root, 3);
            Assert.NotEmpty(ByClass(root.RootElement, "dock-guide"));
            Assert.NotEqual(before, SnapshotGeometry(store.Dock.Value));

            PressKey(root, PhysicalKey.Escape, KeyModifiers.None, "Escape");
            Assert.Empty(ByClass(root.RootElement, "dock-guide"));
            Assert.Equal(before, SnapshotGeometry(store.Dock.Value));
            Assert.Equal(string.Empty, store.Toast.Value);
            // Esc 取消只回滚拖动，不额外写入历史：一次撤销回到打开窗口前的布局。
            Assert.True(store.UndoLayout());
            Assert.Equal(initial, SnapshotGeometry(store.Dock.Value));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void DragDockedWindow_EscCancelsFloatAndRestoresOriginalTree()
    {
        var (root, store) = Mount();
        try
        {
            string[] expectedLeaves = LeafIds(store.Dock.Value);
            double expectedRatio = store.Dock.Value.Root!.Ratio;
            var before = SnapshotGeometry(store.Dock.Value);
            var tiles = ByClass(root.RootElement, "win-tile").Where(t => !t.Classes.Contains("win-empty")).ToList();
            Assert.Equal(2, tiles.Count);
            var (sx, sy) = TitlePoint(tiles[0]);

            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, sx, sy, PointerButtons.Left));
            Frames(root, 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, sx + 40, sy + 20, PointerButtons.None));
            Frames(root, 3);
            Assert.True(store.Dock.Value.Find("chat:demo-auth")!.Floating);
            Assert.Single(LeafIds(store.Dock.Value));

            PressKey(root, PhysicalKey.Escape, KeyModifiers.None, "Escape");
            Assert.Empty(ByClass(root.RootElement, "dock-guide"));
            Assert.Equal(expectedLeaves, LeafIds(store.Dock.Value));
            Assert.False(store.Dock.Value.Find("chat:demo-auth")!.Floating);
            Assert.False(store.Dock.Value.Find("chat:demo-worktree")!.Floating);
            Assert.Equal(expectedRatio, store.Dock.Value.Root!.Ratio, 3);
            Assert.Equal(before, SnapshotGeometry(store.Dock.Value));
            Assert.False(store.CanUndoLayout.Value);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void DragFloatingWindow_EdgeSnapAndTargetGuide_DistinctAndHideOutsideStage()
    {
        var (root, store) = Mount();
        try
        {
            store.OpenChat("demo-review");
            Frames(root, 4);
            var stageBox = One(root.RootElement, "stage").GetBoundingClientRect();
            var floating = Assert.Single(ByClass(root.RootElement, "win-float"));
            var (sx, sy) = TitlePoint(floating);
            float midY = (float)(stageBox.Top + stageBox.Height * 0.5);

            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, sx, sy, PointerButtons.Left));
            Frames(root, 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, sx + 60, sy + 30, PointerButtons.None));
            Frames(root, 3);

            // 离开舞台：隐藏引导。
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, (float)(stageBox.Left - 40), midY, PointerButtons.None));
            Frames(root, 3);
            Assert.Empty(ByClass(root.RootElement, "dock-guide"));

            // 舞台外围边缘：整舞台吸附引导（与窗口目标引导区分）。
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, (float)(stageBox.Left + 3), midY, PointerButtons.None));
            Frames(root, 3);
            var edgeGuide = Assert.Single(ByClass(root.RootElement, "dock-guide"));
            Assert.Contains("dock-guide-snap", edgeGuide.Classes);
            Assert.Contains("dock-guide-edge", edgeGuide.Classes);
            Assert.Empty(ByClass(root.RootElement, "dock-guide-target"));

            // 窗口内部左侧安全区：窗口目标引导。
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, (float)(stageBox.Left + stageBox.Width * 0.06), midY, PointerButtons.None));
            Frames(root, 3);
            var targetGuide = Assert.Single(ByClass(root.RootElement, "dock-guide"));
            Assert.Contains("dock-guide-target", targetGuide.Classes);
            Assert.Contains("zone-left", targetGuide.Classes);
            Assert.False(string.IsNullOrWhiteSpace(targetGuide.AriaLabel));

            // 两窗口分界处：只保留单层引导，不产生重复高亮。
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, (float)(stageBox.Left + stageBox.Width * 0.5), midY, PointerButtons.None));
            Frames(root, 3);
            Assert.Single(ByClass(root.RootElement, "dock-guide"));

            PressKey(root, PhysicalKey.Escape, KeyModifiers.None, "Escape");
            Assert.Empty(ByClass(root.RootElement, "dock-guide"));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void DragDockedNestedWindow_ToAnotherNestedTile_UpdatesTreeAndUndoesAsOneStep()
    {
        var (root, store) = Mount();
        try
        {
            var pre = NestedThreeWindows(store);
            Frames(root, 4);
            Assert.Equal(new[] { "chat:demo-auth", "chat:demo-worktree", "chat:demo-review" }, LeafIds(store.Dock.Value));
            string preSnapshot = SnapshotGeometry(store.Dock.Value);
            var stageBox = One(root.RootElement, "stage").GetBoundingClientRect();
            var tiles = ByClass(root.RootElement, "win-tile").Where(t => !t.Classes.Contains("win-empty")).ToList();
            Assert.Equal(3, tiles.Count);
            var (sx, sy) = TitlePoint(tiles[2]); // demo-review 位于右下嵌套叶

            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, sx, sy, PointerButtons.Left));
            Frames(root, 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, sx - 20, sy - 10, PointerButtons.None));
            Frames(root, 3);
            Assert.True(store.Dock.Value.Find("chat:demo-review")!.Floating);

            float targetX = (float)(stageBox.Left + stageBox.Width * 0.25);
            float targetY = (float)(stageBox.Top + stageBox.Height * 0.1);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, targetX, targetY, PointerButtons.None));
            Frames(root, 3);
            var guide = Assert.Single(ByClass(root.RootElement, "dock-guide"));
            Assert.Contains("zone-top", guide.Classes);
            Assert.Contains("dock-guide-target", guide.Classes);

            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, targetX, targetY, PointerButtons.Left));
            Frames(root, 3);
            Assert.Empty(ByClass(root.RootElement, "dock-guide"));

            var after = store.Dock.Value;
            Assert.Equal(new[] { "chat:demo-review", "chat:demo-auth", "chat:demo-worktree" }, LeafIds(after));
            Assert.Equal(3, DockEngine.TreeLeaves(after).Count);
            Assert.All(DockEngine.TreeLeaves(after), l => Assert.NotNull(l.WindowId));
            Assert.Equal(3, after.Windows.Length);
            Assert.Equal(0.5, after.Root!.Ratio, 3);
            Assert.Equal(DockSplitAxis.Columns, after.Root!.Axis);
            Assert.Equal(DockSplitAxis.Rows, after.Root!.First!.Axis);
            Assert.True(store.CanUndoLayout.Value);

            // 拖动停靠 + 中间浮起合并为一步：一次撤销回到拖动前完整布局。
            Assert.True(store.UndoLayout());
            Assert.Equal(preSnapshot, SnapshotGeometry(store.Dock.Value));
            Assert.Equal(new[] { "chat:demo-auth", "chat:demo-worktree", "chat:demo-review" }, LeafIds(store.Dock.Value));
            Assert.True(store.CanRedoLayout.Value);
            Assert.True(store.RedoLayout());
            Assert.Equal(new[] { "chat:demo-review", "chat:demo-auth", "chat:demo-worktree" }, LeafIds(store.Dock.Value));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void DragSplitter_HighlightsWhileDragging_RecordsOneStep_AndDoubleClickResetsRatio()
    {
        var (root, store) = Mount();
        try
        {
            NestedThreeWindows(store);
            Frames(root, 4);
            Assert.Equal(DockSplitAxis.Columns, store.Dock.Value.Root!.Axis);
            Assert.Equal(0.5, store.Dock.Value.Root!.Ratio, 3);
            var stageBox = One(root.RootElement, "stage").GetBoundingClientRect();
            var splitters = ByClass(root.RootElement, "splitter-col");
            Assert.NotEmpty(splitters);
            var box = splitters[0].GetBoundingClientRect();
            float sx = (float)(box.Left + box.Width / 2);
            float sy = (float)(box.Top + box.Height / 2);

            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, sx, sy, PointerButtons.Left));
            Frames(root, 2);
            Assert.Contains("is-dragging", One(root.RootElement, "splitter-col").Classes);
            Assert.Contains("is-split-dragging", One(root.RootElement, "stage").Classes);
            Assert.Contains("split-drag-col", One(root.RootElement, "stage").Classes);
            for (int i = 1; i <= 3; i++)
            {
                root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, sx + i * 30, sy, PointerButtons.None));
                Frames(root, 2);
            }
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, sx + 90, sy, PointerButtons.Left));
            Frames(root, 3);
            double moved = store.Dock.Value.Root!.Ratio;
            Assert.Equal(0.5 + 90 / stageBox.Width, moved, 2);
            Assert.DoesNotContain("is-dragging", One(root.RootElement, "splitter-col").Classes);
            Assert.DoesNotContain("is-split-dragging", One(root.RootElement, "stage").Classes);
            Assert.Equal(3, LeafIds(store.Dock.Value).Length);

            // 松开后只记录一步：一次撤销回到拖动前 0.5。
            Assert.True(store.CanUndoLayout.Value);
            Assert.True(store.UndoLayout());
            Assert.Equal(0.5, store.Dock.Value.Root!.Ratio, 3);
            Assert.True(store.RedoLayout());
            Assert.Equal(moved, store.Dock.Value.Root!.Ratio, 3);

            // 双击分隔线恢复默认 0.5。
            Frames(root, 3);
            var box2 = One(root.RootElement, "splitter-col").GetBoundingClientRect();
            float cx = (float)(box2.Left + box2.Width / 2);
            float cy = (float)(box2.Top + box2.Height / 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, cx, cy, PointerButtons.Left));
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, cx, cy, PointerButtons.Left));
            Frames(root, 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, cx, cy, PointerButtons.Left));
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, cx, cy, PointerButtons.Left));
            Frames(root, 3);
            Assert.Equal(0.5, store.Dock.Value.Root!.Ratio, 3);
            Assert.True(store.UndoLayout());
            Assert.Equal(moved, store.Dock.Value.Root!.Ratio, 3);
        }
        finally
        {
            store.Dispose();
        }
    }
}
