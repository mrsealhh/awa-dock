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

/// <summary>真实布局管线下的工作台窗口拖动与边缘吸附回归。</summary>
public sealed class SnapDragTests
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

    [Fact]
    public void DragFloatingWindowTitleTextToLeftEdge_SnapsToLeftHalf()
    {
        var (root, store) = Mount();
        try
        {
            store.OpenChat("demo-review"); // 打开为浮动窗口
            Frames(root, 4);

            var stage = ByClass(root.RootElement, "stage").Single();
            var stageBox = stage.GetBoundingClientRect();
            Assert.True(stageBox.Width > 200 && stageBox.Height > 200);

            var floating = Assert.Single(ByClass(root.RootElement, "win-float"));
            // 按在标题文字上：历史上文本选择会抢走舞台的指针捕获，导致吸附失效。
            var title = ByClass(floating, "win-title").Single();
            var titleBox = title.GetBoundingClientRect();
            float sx = (float)(titleBox.Left + Math.Min(24, titleBox.Width / 2));
            float sy = (float)(titleBox.Top + titleBox.Height / 2);

            // 从标题文字开始拖动到舞台左边缘：中间穿插多点移动与重渲染。
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, sx, sy, PointerButtons.Left));
            Frames(root, 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, sx + 60, sy + 30, PointerButtons.None));
            Frames(root, 3);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, (float)(stageBox.Left + 3), (float)(stageBox.Top + stageBox.Height / 2), PointerButtons.None));
            Frames(root, 3);
            Assert.NotNull(ByClass(root.RootElement, "snap-preview"));
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, (float)(stageBox.Left + 3), (float)(stageBox.Top + stageBox.Height / 2), PointerButtons.Left));
            Frames(root, 3);

            var window = store.Dock.Value.Find("chat:demo-review");
            Assert.NotNull(window);
            Assert.False(window!.Floating);
            Assert.Equal(0, window.Slot);
            Assert.Equal(StageLayout.Columns2, store.Dock.Value.Layout);
            Assert.Equal("chat:demo-review", store.Dock.Value.ActiveId);
            Assert.Empty(ByClass(root.RootElement, "snap-preview"));
            // 原舞台多出的窗口回落为浮窗，不丢失任何窗口。
            Assert.Equal(3, store.Dock.Value.Windows.Length);
            Assert.Equal("chat:demo-review", store.Dock.Value.Slots[0]);
        }
        finally
        {
            store.Dispose();
        }
    }
}
