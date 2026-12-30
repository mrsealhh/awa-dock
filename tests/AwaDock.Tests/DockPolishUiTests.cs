using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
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

/// <summary>v2.8 dock polish: all tool popouts, dock-head drag, explicit sidebar collapse and layout toolbar no-wrap.</summary>
public sealed class DockPolishUiTests
{
    static IEnumerable<Element> All(Element root)
    {
        foreach (var child in root.ElementChildren)
        {
            yield return child;
            foreach (var d in All(child)) yield return d;
        }
    }

    static List<Element> ByClass(Element root, string cls) =>
        All(root).Where(e => e.Classes.Contains(cls)).ToList();

    static List<Element> ByClass(UIRoot root, string cls) => ByClass(root.RootElement, cls);

    static Element One(UIRoot root, string cls) => Assert.Single(ByClass(root, cls));

    static Element One(Element root, string cls) => Assert.Single(ByClass(root, cls));

    static (UIRoot Root, AppStore Store) Mount(PreferencesStore? prefs = null, int width = 1400, int height = 840)
    {
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 600_000 };
        store.AttachPreferences(prefs ?? new MemoryPreferencesStore(), new DemoHostServices("Headless"));
        var pipeline = new RenderPipeline(new TestTextEngine()) { IncludeAppStyleSheets = true };
        pipeline.SetViewport(new Size(width, height), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(new MainView { Store = store });
        Frames(root, 6);
        return (root, store);
    }

    static RawPointerEvent Pointer(RawPointerEventType type, float x, float y, PointerButtons changed, PointerButtons buttons) =>
        new(type, PointerType.Mouse, 1, new Point(x, y), changed, buttons,
            KeyModifiers.None, TimeSpan.Zero);

    static void Frames(UIRoot root, int count = 3)
    {
        for (int i = 0; i < count; i++) root.RunFrame();
    }

    static bool Click(UIRoot root, Element el)
    {
        bool ok = root.Input.DispatchClick(el);
        Frames(root, 3);
        return ok;
    }

    static (float X, float Y) Center(Element el)
    {
        var box = el.GetBoundingClientRect();
        return ((float)(box.Left + box.Width / 2), (float)(box.Top + box.Height / 2));
    }

    static void PressKey(UIRoot root, PhysicalKey key, KeyModifiers modifiers, string logical)
    {
        var ev = new RawKeyEvent(RawKeyEventType.Down, key, modifiers, false, 0, TimeSpan.Zero, logical);
        root.Input.DispatchKey(in ev, logical);
        Frames(root, 3);
    }

    static void WaitUntil(UIRoot root, Func<bool> condition, int timeoutMs = 3000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
        {
            Thread.Sleep(10);
            root.RunFrame();
        }
        Assert.True(condition(), "condition not met within timeout");
        Frames(root, 2);
    }

    static void Drag(UIRoot root, Element handle, float dx, float dy)
    {
        var (x, y) = Center(handle);
        root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, x, y, PointerButtons.Left, PointerButtons.Left));
        Frames(root, 2);
        root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, x + dx, y + dy, PointerButtons.None, PointerButtons.Left));
        Frames(root, 2);
        root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, x + dx, y + dy, PointerButtons.Left, PointerButtons.None));
        Frames(root, 3);
    }

    static void WaitToolLoaded(UIRoot root, AppStore store, string tool)
    {
        if (tool == "files")
            WaitUntil(root, () => !store.FilesLoading.Value && store.WorkspaceFiles.Value.Count > 0);
        else if (tool == "extensions")
            WaitUntil(root, () => !store.ExtensionsLoading.Value && store.Extensions.Value is not null);
        else if (tool == "tools")
            WaitUntil(root, () => store.ToolHubLoaded.Value && store.ToolHubEntries.Value.Count > 0);
    }

    [Fact]
    public void RightDockHead_ShowsPopoutAndCollapseButtons_ForEveryTool()
    {
        var (root, store) = Mount();
        try
        {
            string[] tools = ["changes", "git", "files", "extensions", "tools", "agents", "usage", "terminal"];
            foreach (string tool in tools)
            {
                store.SetToolPanel(tool);
                Frames(root);
                var popout = One(root, "dock-popout");
                var collapse = One(root, "dock-collapse");
                Assert.Contains("dock-btn", popout.Classes);
                Assert.Contains("dock-btn", collapse.Classes);
                Assert.False(string.IsNullOrWhiteSpace(popout.GetAttribute("title")));
                Assert.False(string.IsNullOrWhiteSpace(collapse.GetAttribute("title")));
                Assert.False(string.IsNullOrWhiteSpace(popout.AriaLabel));
                Assert.False(string.IsNullOrWhiteSpace(collapse.AriaLabel));
            }
        }
        finally { store.Dispose(); }
    }

    [Theory]
    [InlineData("files", WindowKind.Files, "files-panel")]
    [InlineData("extensions", WindowKind.Extensions, "extensions-panel")]
    [InlineData("tools", WindowKind.Tools, "toolhub-panel")]
    public void PopoutButton_OpensFloatingToolWindow_AndRendersMatchingPanel_WithoutDuplicate(
        string tool, WindowKind kind, string panelClass)
    {
        var (root, store) = Mount();
        try
        {
            store.SetToolPanel(tool);
            Frames(root);
            Assert.Equal(tool, store.RightTool.Value);
            Assert.Single(ByClass(root, "dock-popout"));

            Assert.True(Click(root, One(root, "dock-popout")));
            WaitToolLoaded(root, store, tool);
            Frames(root, 3);

            string id = DockEngine.ToolId(kind);
            var win = store.Dock.Value.Find(id);
            Assert.NotNull(win);
            Assert.Equal(kind, win!.Kind);
            Assert.True(win.Floating);
            Assert.Equal(id, store.Dock.Value.ActiveId);
            Assert.Single(ByClass(root, "win-float"));
            var floatEl = One(root, "win-float");
            Assert.Single(ByClass(floatEl, panelClass));
            Assert.True(store.RightOpen.Value);
            Assert.Equal(tool, store.RightTool.Value);

            // Repeated popout focuses the existing window rather than creating a duplicate.
            Assert.True(Click(root, One(root, "dock-popout")));
            Frames(root, 2);
            Assert.Single(store.Dock.Value.Windows.Where(w => w.Id == id));
            Assert.Equal(id, store.Dock.Value.ActiveId);
            Assert.Single(ByClass(root, "win-float"));

            // Layout history covers opening and undoing the new tool window.
            Assert.True(store.UndoLayout());
            Frames(root, 3);
            Assert.Null(store.Dock.Value.Find(id));
            Assert.True(store.RedoLayout());
            Frames(root, 3);
            Assert.NotNull(store.Dock.Value.Find(id));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void PoppedOutFilesWindow_CanMove_Snap_Minimize_Maximize_Close_AndUndoRedo()
    {
        var (root, store) = Mount();
        try
        {
            store.SetToolPanel("files");
            Frames(root);
            Assert.True(Click(root, One(root, "dock-popout")));
            Frames(root, 4);
            string id = DockEngine.ToolId(WindowKind.Files);
            var start = store.Dock.Value.Find(id)!;
            Assert.True(start.Floating);

            // Drag the title bar to move the floating tool window (release outside stage avoids docking).
            var stageBox = One(root, "stage").GetBoundingClientRect();
            var floatEl = One(root, "win-float");
            var title = One(floatEl, "win-drag");
            var (tx, ty) = Center(title);
            float outsideX = (float)(stageBox.Right + 80);
            float outsideY = (float)(stageBox.Top + stageBox.Height * 0.5);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, tx, ty, PointerButtons.Left, PointerButtons.Left));
            Frames(root, 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, outsideX, outsideY, PointerButtons.None, PointerButtons.Left));
            Frames(root, 3);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, outsideX, outsideY, PointerButtons.Left, PointerButtons.None));
            Frames(root, 3);
            var moved = store.Dock.Value.Find(id)!;
            Assert.True(moved.Floating);
            Assert.True(moved.X > start.X);

            // Drag the title bar to the stage left edge to snap-dock it into the layout tree.
            stageBox = One(root, "stage").GetBoundingClientRect();
            var floatEl2 = One(root, "win-float");
            var title2 = One(floatEl2, "win-drag");
            var (sx, sy) = Center(title2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, sx, sy, PointerButtons.Left, PointerButtons.Left));
            Frames(root, 2);
            float edgeX = (float)(stageBox.Left + 2);
            float midY = (float)(stageBox.Top + stageBox.Height * 0.5);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, edgeX, midY, PointerButtons.None, PointerButtons.Left));
            Frames(root, 3);
            Assert.NotEmpty(ByClass(root, "dock-guide"));
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, edgeX, midY, PointerButtons.Left, PointerButtons.None));
            Frames(root, 4);
            var snapped = store.Dock.Value.Find(id)!;
            Assert.False(snapped.Floating);
            Assert.Contains(id, DockEngine.TreeLeaves(store.Dock.Value).Select(l => l.WindowId));

            // Maximize, minimize, restore and close behave like every other dockable window.
            store.MaximizeWindow(id);
            Frames(root, 3);
            Assert.True(DockEngine.IsMaximized(store.Dock.Value, id));

            store.MinimizeWindow(id);
            Frames(root, 3);
            Assert.True(store.Dock.Value.Find(id)!.Minimized);
            Assert.DoesNotContain(id, store.Dock.Value.VisibleWindows().Select(w => w.Id));

            store.FocusWindow(id);
            Frames(root, 3);
            Assert.False(store.Dock.Value.Find(id)!.Minimized);

            store.CloseWindow(id);
            Frames(root, 3);
            Assert.Null(store.Dock.Value.Find(id));

            Assert.True(store.UndoLayout());
            Frames(root, 3);
            Assert.NotNull(store.Dock.Value.Find(id));
            Assert.True(store.RedoLayout());
            Frames(root, 3);
            Assert.Null(store.Dock.Value.Find(id));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void SidebarCollapseButton_HidesSidebar_AndCollapsedToggleRestores_WithWorkingResizer()
    {
        var (root, store) = Mount();
        try
        {
            Assert.Single(ByClass(root, "sidebar"));
            var collapse = One(root, "side-collapse-btn");
            Assert.Equal("收起侧栏", collapse.GetAttribute("title"));
            Assert.Equal("收起侧栏", collapse.AriaLabel);
            Assert.False(string.IsNullOrWhiteSpace(collapse.GetAttribute("role")));
            Assert.NotNull(collapse.GetAttribute("tabindex"));

            Assert.True(Click(root, collapse));
            Assert.False(store.SidebarOpen.Value);
            Assert.Empty(ByClass(root, "sidebar"));
            Assert.Empty(ByClass(root, "sidebar-resizer"));

            var toggle = One(root, "sidebar-toggle");
            Assert.Contains("is-collapsed", toggle.Classes);
            Assert.Equal("展开侧栏", toggle.GetAttribute("title"));
            Assert.Equal("展开侧栏", toggle.AriaLabel);
            Assert.Equal("false", toggle.GetAttribute("aria-expanded"));

            Assert.True(Click(root, toggle));
            Frames(root, 4);
            Assert.True(store.SidebarOpen.Value);
            Assert.Single(ByClass(root, "sidebar"));
            Assert.Single(ByClass(root, "sidebar-resizer"));
            Assert.Single(ByClass(root, "side-collapse-btn"));
            Assert.DoesNotContain("is-collapsed", One(root, "sidebar-toggle").Classes);

            double before = store.SidebarWidth.Value;
            Drag(root, One(root, "sidebar-resizer"), 50, 0);
            Assert.Equal(before + 50, store.SidebarWidth.Value, 0);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void DockHeadDrag_PopsOutNearPointer_AndSmallDragOrEscapeDoesNotPopOut()
    {
        var (root, store) = Mount();
        try
        {
            store.SetToolPanel("tools");
            Frames(root);
            string id = DockEngine.ToolId(WindowKind.Tools);

            var drag = One(root, "dock-drag");
            Assert.False(string.IsNullOrWhiteSpace(drag.GetAttribute("title")));
            var (x, y) = Center(drag);

            // Short press/move below threshold: no popout, no stuck drag.
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, x, y, PointerButtons.Left, PointerButtons.Left));
            Frames(root, 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, x + 10, y, PointerButtons.None, PointerButtons.Left));
            Frames(root, 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, x + 10, y, PointerButtons.Left, PointerButtons.None));
            Frames(root, 2);
            Assert.Null(store.Dock.Value.Find(id));

            // Dragging beyond threshold then Esc cancels before creating a window.
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, x, y, PointerButtons.Left, PointerButtons.Left));
            Frames(root, 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, x - 40, y, PointerButtons.None, PointerButtons.Left));
            Frames(root, 2);
            PressKey(root, PhysicalKey.Escape, KeyModifiers.None, "Escape");
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, x - 40, y, PointerButtons.Left, PointerButtons.None));
            Frames(root, 2);
            Assert.Null(store.Dock.Value.Find(id));

            // Real drag pops out the tool window on release near the pointer and keeps the right dock open.
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, x, y, PointerButtons.Left, PointerButtons.Left));
            Frames(root, 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, x - 60, y + 20, PointerButtons.None, PointerButtons.Left));
            Frames(root, 3);
            Assert.Null(store.Dock.Value.Find(id));
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, x - 60, y + 20, PointerButtons.Left, PointerButtons.None));
            Frames(root, 4);
            var win = store.Dock.Value.Find(id);
            Assert.NotNull(win);
            Assert.True(win!.Floating);
            Assert.Equal(id, store.Dock.Value.ActiveId);
            Assert.True(win.X > 0.3, "popout should land near the pointer / right side instead of default cascade");
            Assert.True(store.RightOpen.Value);
            WaitUntil(root, () => store.ToolHubLoaded.Value && store.ToolHubEntries.Value.Count > 0);
            Assert.Single(store.Dock.Value.Windows, w => w.Id == id);
            var floatEl = One(root, "win-float");
            Assert.Single(ByClass(floatEl, "toolhub-panel"));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void RightDockCollapse_AndRailToggle_StillWork()
    {
        var (root, store) = Mount();
        try
        {
            Assert.True(store.RightOpen.Value);
            Assert.Equal("changes", store.RightTool.Value);
            Assert.True(Click(root, One(root, "dock-collapse")));
            Assert.False(store.RightOpen.Value);
            Assert.Empty(ByClass(root, "right-dock"));

            var rails = ByClass(root, "rail-btn");
            Assert.Equal(8, rails.Count);
            Assert.True(Click(root, rails[2]));
            Assert.True(store.RightOpen.Value);
            Assert.Equal("files", store.RightTool.Value);
            Assert.Single(ByClass(root, "right-dock"));
            Assert.Single(ByClass(root, "dock-popout"));
            Assert.Single(ByClass(root, "dock-collapse"));

            Assert.True(Click(root, ByClass(root, "rail-btn")[2]));
            Assert.False(store.RightOpen.Value);
            Assert.Empty(ByClass(root, "right-dock"));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void ArrangeButton_CssPreventsVerticalWrap_AndStillArrangesWindows()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AwaDock.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string css = File.ReadAllText(Path.Combine(dir!.FullName, "src", "AwaDock", "Styles", "app.css"));
        Assert.Contains("v2.8 dock polish", css);
        Assert.Contains(".layout-btn-arrange", css);
        Assert.Contains("white-space: nowrap", css);
        Assert.Contains("word-break: keep-all", css);
        Assert.Contains("min-width: max-content", css);

        var (root, store) = Mount();
        try
        {
            var arrange = One(root, "layout-btn-arrange");
            Assert.Equal("整理", arrange.TextContent.Trim());
            store.OpenChat("demo-review");
            Frames(root);
            Assert.True(Click(root, arrange));
            Assert.Equal(StageLayout.Columns3, store.Dock.Value.Layout);
            Assert.Equal(3, store.Dock.Value.DockedWindows().Count());
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void EnglishLocalization_CoversNewToolWindowTitles_AndDockTitles()
    {
        var (root, store) = Mount();
        try
        {
            store.SetLanguage("en-US");
            Frames(root);

            (string Tool, WindowKind Kind, string Title)[] cases =
            [
                ("files", WindowKind.Files, "Workspace Files"),
                ("extensions", WindowKind.Extensions, "Extensions"),
                ("tools", WindowKind.Tools, "Tool Hub"),
            ];
            foreach (var c in cases)
            {
                store.PopOutTool(c.Tool);
                Frames(root, 3);
                var win = store.Dock.Value.Find(DockEngine.ToolId(c.Kind));
                Assert.NotNull(win);
                Assert.Equal(c.Title, store.LocalizeToolWindowTitle(win!.Title));
                Assert.Contains(ByClass(root, "win-title"), e => e.TextContent.Trim() == c.Title);
            }

            store.SetToolPanel("tools");
            Frames(root);
            Assert.Equal("Tool Hub", One(root, "dock-title").TextContent.Trim());
        }
        finally { store.Dispose(); }
    }
}
