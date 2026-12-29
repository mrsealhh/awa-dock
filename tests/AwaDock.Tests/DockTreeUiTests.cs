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

/// <summary>真实布局管线下的分割树拖拽提示、落点与分割线拖动交互。</summary>
public sealed class DockTreeUiTests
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

    static (float X, float Y) TitlePoint(Element window)
    {
        var title = ByClass(window, "win-title").Single();
        var box = title.GetBoundingClientRect();
        return ((float)(box.Left + Math.Min(20, box.Width / 2)), (float)(box.Top + box.Height / 2));
    }

    [Fact]
    public void DragFloatingWindow_ToTileLeftThenRight_ShowsZoneGuideAndSplitsTarget()
    {
        var (root, store) = Mount();
        try
        {
            store.OpenChat("demo-review"); // 浮动窗口
            Frames(root, 4);
            var stageBox = ByClass(root.RootElement, "stage").Single().GetBoundingClientRect();
            var floating = Assert.Single(ByClass(root.RootElement, "win-float"));
            var (sx, sy) = TitlePoint(floating);

            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, sx, sy, PointerButtons.Left));
            Frames(root, 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, sx + 60, sy + 30, PointerButtons.None));
            Frames(root, 3);

            // 左半区目标窗口（demo-auth）左侧 12% 区域：命中左侧停靠区。
            float leftX = (float)(stageBox.Left + stageBox.Width * 0.06);
            float midY = (float)(stageBox.Top + stageBox.Height * 0.5);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, leftX, midY, PointerButtons.None));
            Frames(root, 3);
            var guide = Assert.Single(ByClass(root.RootElement, "dock-guide"));
            Assert.Contains("zone-left", guide.Classes);
            Assert.True(ByClass(guide, "dock-guide-drop").Count == 1);

            // 同一目标窗口右侧区域：提示平滑切到右侧停靠区，不产生多个提示层。
            float rightX = (float)(stageBox.Left + stageBox.Width * 0.45);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, rightX, midY, PointerButtons.None));
            Frames(root, 3);
            var guideRight = Assert.Single(ByClass(root.RootElement, "dock-guide"));
            Assert.Contains("zone-right", guideRight.Classes);
            Assert.Single(ByClass(root.RootElement, "dock-guide-drop"));

            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, rightX, midY, PointerButtons.Left));
            Frames(root, 3);

            Assert.Empty(ByClass(root.RootElement, "dock-guide"));
            Assert.Empty(ByClass(root.RootElement, "snap-preview"));
            var dock = store.Dock.Value;
            Assert.NotNull(dock.Root);
            Assert.Equal(new[] { "chat:demo-auth", "chat:demo-review", "chat:demo-worktree" },
                DockEngine.TreeLeaves(dock).Select(l => l.WindowId).ToArray());
            var review = dock.Find("chat:demo-review")!;
            Assert.False(review.Floating);
            Assert.Equal("chat:demo-review", dock.ActiveId);
            // 插入到目标窗口右侧：review 占目标左半边的右半，原目标在左，第三个窗口保持右半。
            var leaves = DockEngine.TreeLeaves(dock);
            Assert.Equal(0.25, leaves[0].Rect.W, 3);
            Assert.Equal(0.25, leaves[1].Rect.X, 3);
            Assert.Equal(0.25, leaves[1].Rect.W, 3);
            Assert.Equal(0.5, leaves[2].Rect.X, 3);
            Assert.Equal(3, dock.Windows.Length);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void DragDockedWindow_ToOtherTileRight_DocksAndRemovesOldLeaf()
    {
        var (root, store) = Mount();
        try
        {
            var stageBox = ByClass(root.RootElement, "stage").Single().GetBoundingClientRect();
            var tiles = ByClass(root.RootElement, "win-tile").Where(t => !t.Classes.Contains("win-empty")).ToList();
            Assert.Equal(2, tiles.Count);
            var (sx, sy) = TitlePoint(tiles[0]);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, sx, sy, PointerButtons.Left));
            Frames(root, 2);
            // 越过 6px 阈值后原窗口浮起，舞台只剩右侧目标窗口（铺满舞台）。
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, sx + 30, sy + 12, PointerButtons.None));
            Frames(root, 3);

            float targetX = (float)(stageBox.Left + stageBox.Width * 0.8);
            float targetY = (float)(stageBox.Top + stageBox.Height * 0.5);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, targetX, targetY, PointerButtons.None));
            Frames(root, 3);
            var guide = Assert.Single(ByClass(root.RootElement, "dock-guide"));
            Assert.Contains("zone-right", guide.Classes);

            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, targetX, targetY, PointerButtons.Left));
            Frames(root, 3);

            var dock = store.Dock.Value;
            Assert.Equal(new[] { "chat:demo-worktree", "chat:demo-auth" },
                DockEngine.TreeLeaves(dock).Select(l => l.WindowId).ToArray());
            Assert.False(dock.Find("chat:demo-auth")!.Floating);
            Assert.False(dock.Find("chat:demo-worktree")!.Floating);
            Assert.Equal(0.5, dock.Root!.Ratio, 3);
            Assert.Equal(2, dock.Windows.Length);
            Assert.Empty(ByClass(root.RootElement, "dock-guide"));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void DragFloatingWindow_ToTileCenter_ShowsCenterGuideAndReplacesTargetWithoutLoss()
    {
        var (root, store) = Mount();
        try
        {
            store.OpenChat("demo-review");
            Frames(root, 4);
            var stageBox = ByClass(root.RootElement, "stage").Single().GetBoundingClientRect();
            var floating = Assert.Single(ByClass(root.RootElement, "win-float"));
            var (sx, sy) = TitlePoint(floating);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, sx, sy, PointerButtons.Left));
            Frames(root, 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, sx + 60, sy + 30, PointerButtons.None));
            Frames(root, 3);

            // 右侧目标窗口中心区域。
            float cx = (float)(stageBox.Left + stageBox.Width * 0.75);
            float cy = (float)(stageBox.Top + stageBox.Height * 0.5);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, cx, cy, PointerButtons.None));
            Frames(root, 3);
            var guide = Assert.Single(ByClass(root.RootElement, "dock-guide"));
            Assert.Contains("zone-center", guide.Classes);

            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, cx, cy, PointerButtons.Left));
            Frames(root, 3);

            var dock = store.Dock.Value;
            Assert.Equal(new[] { "chat:demo-auth", "chat:demo-review" },
                DockEngine.TreeLeaves(dock).Select(l => l.WindowId).ToArray());
            Assert.False(dock.Find("chat:demo-review")!.Floating);
            var displaced = dock.Find("chat:demo-worktree")!;
            Assert.True(displaced.Floating);
            Assert.Equal(0.5, displaced.X, 3);
            Assert.Equal(0.5, displaced.W, 3);
            Assert.Equal(3, dock.Windows.Length);
            Assert.Empty(ByClass(root.RootElement, "dock-guide"));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void DragSplitter_OnTreeLayout_AdjustsNodeRatioAndKeepsWindows()
    {
        var (root, store) = Mount();
        try
        {
            store.DockWindowTo("chat:demo-worktree", "chat:demo-auth", DockDropZone.Right);
            Frames(root, 3);
            Assert.True(store.Dock.Value.Root!.IsSplit);
            var splitters = ByClass(root.RootElement, "splitter");
            Assert.NotEmpty(splitters);
            var stageBox = ByClass(root.RootElement, "stage").Single().GetBoundingClientRect();
            var box = splitters[0].GetBoundingClientRect();
            float sx = (float)(box.Left + box.Width / 2);
            float sy = (float)(box.Top + box.Height / 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, sx, sy, PointerButtons.Left));
            Frames(root, 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, sx + 80, sy, PointerButtons.None));
            Frames(root, 3);
            double moved = store.Dock.Value.Root!.Ratio;
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, sx + 80, sy, PointerButtons.Left));
            Frames(root, 3);
            Assert.Equal(0.5 + 80 / stageBox.Width, moved, 2);
            Assert.Equal(2, store.Dock.Value.Windows.Length);
            Assert.Equal(2, DockEngine.TreeLeaves(store.Dock.Value).Count(l => l.WindowId is not null));
        }
        finally
        {
            store.Dispose();
        }
    }
}
