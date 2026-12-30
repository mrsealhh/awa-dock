using System;
using System.Collections.Generic;
using System.Linq;
using AwaDock.Components;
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

/// <summary>v3.1 无边框 resize 命中逻辑与独立会话 OS 窗口（Store / 组件 / MainView 入口）。</summary>
public sealed class SessionWindowTests
{
    sealed class FakeSessionWindowHost : ISessionWindowHost
    {
        public bool IsSupported { get; set; } = true;
        public bool ShowResult { get; set; } = true;
        public readonly List<string> ShowCalls = new();
        public readonly List<string> ActivateCalls = new();
        public readonly List<string> CloseCalls = new();
        public readonly HashSet<string> OpenIds = new(StringComparer.Ordinal);
        public int CloseAllCalls;

        public bool IsOpen(string sessionId) => OpenIds.Contains(sessionId);

        public bool ShowSession(AppStore store, string sessionId)
        {
            ShowCalls.Add(sessionId);
            if (!ShowResult || !IsSupported) return false;
            OpenIds.Add(sessionId);
            return true;
        }

        public bool ActivateSession(string sessionId)
        {
            ActivateCalls.Add(sessionId);
            return OpenIds.Contains(sessionId);
        }

        public bool CloseSession(string sessionId)
        {
            CloseCalls.Add(sessionId);
            return OpenIds.Remove(sessionId);
        }

        public bool IsToolOpen(string tool) => false;

        public bool ShowTool(AppStore store, string tool) => false;

        public bool ActivateTool(string tool) => false;

        public bool CloseTool(string tool) => false;

        public void CloseAll()
        {
            CloseAllCalls++;
            OpenIds.Clear();
        }
    }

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

    static void Frames(UIRoot root, int count = 4)
    {
        for (int i = 0; i < count; i++) root.RunFrame();
    }

    static bool Click(UIRoot root, Element el)
    {
        bool ok = root.Input.DispatchClick(el);
        Frames(root, 4);
        return ok;
    }

    static RawPointerEvent Pointer(RawPointerEventType type, float x, float y, PointerButtons changed, PointerButtons buttons) =>
        new(type, PointerType.Mouse, 1, new Point(x, y), changed, buttons,
            KeyModifiers.None, TimeSpan.Zero);

    static (float X, float Y) Center(Element el)
    {
        var box = el.GetBoundingClientRect();
        return ((float)(box.Left + box.Width / 2), (float)(box.Top + box.Height / 2));
    }

    static AppStore NewDemoStore()
    {
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 600_000 };
        store.AttachPreferences(null, new DemoHostServices("Headless"));
        return store;
    }

    static (UIRoot Root, AppStore Store, FakeSessionWindowHost Host) MountMain()
    {
        var store = NewDemoStore();
        var host = new FakeSessionWindowHost();
        store.AttachSessionWindowHost(host);
        var pipeline = new RenderPipeline(new TestTextEngine()) { IncludeAppStyleSheets = true };
        pipeline.SetViewport(new Size(1400, 840), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(new MainView { Store = store });
        Frames(root, 6);
        return (root, store, host);
    }

    static (UIRoot Root, AppStore Store, DetachedSessionWindow Window) MountDetached(string sessionId)
    {
        var store = NewDemoStore();
        var component = new DetachedSessionWindow { Store = store, SessionId = sessionId };
        var pipeline = new RenderPipeline(new TestTextEngine()) { IncludeAppStyleSheets = true };
        pipeline.SetViewport(new Size(760, 760), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(component);
        Frames(root, 6);
        return (root, store, component);
    }

    static Element RowFor(UIRoot root, AppStore store, string sessionId)
    {
        var title = store.Session(sessionId)!.Title.Value;
        return ByClass(root.RootElement, "sess-row")
            .First(e => All(e).Any(d => d.Classes.Contains("sess-title") && (d.TextContent ?? string.Empty).Contains(title, StringComparison.Ordinal)));
    }

    // ---------------------------------------------------------------- resize hit testing

    [Theory]
    [InlineData(3, 400, WindowHitTestKind.ResizeWest)]
    [InlineData(997, 400, WindowHitTestKind.ResizeEast)]
    [InlineData(500, 3, WindowHitTestKind.ResizeNorth)]
    [InlineData(500, 797, WindowHitTestKind.ResizeSouth)]
    [InlineData(3, 3, WindowHitTestKind.ResizeNorthWest)]
    [InlineData(997, 3, WindowHitTestKind.ResizeNorthEast)]
    [InlineData(3, 797, WindowHitTestKind.ResizeSouthWest)]
    [InlineData(997, 797, WindowHitTestKind.ResizeSouthEast)]
    [InlineData(0, 0, WindowHitTestKind.ResizeNorthWest)]
    [InlineData(1000, 800, WindowHitTestKind.ResizeSouthEast)]
    [InlineData(7, 400, WindowHitTestKind.ResizeWest)]
    [InlineData(8, 400, WindowHitTestKind.Client)]
    [InlineData(500, 400, WindowHitTestKind.Client)]
    [InlineData(-1, 400, WindowHitTestKind.Client)]
    [InlineData(1001, 400, WindowHitTestKind.Client)]
    public void ResizeHitTest_ResolvesEdgesCornersAndInterior(double x, double y, WindowHitTestKind expected)
    {
        Assert.Equal(expected, WindowResizeHitTest.Resolve(x, y, 1000, 800, maximized: false));
    }

    [Fact]
    public void ResizeHitTest_MaximizedOrNonResizable_ReturnsClient()
    {
        Assert.Equal(WindowHitTestKind.Client, WindowResizeHitTest.Resolve(2, 2, 1000, 800, maximized: true));
        Assert.Equal(WindowHitTestKind.Client, WindowResizeHitTest.Resolve(998, 798, 1000, 800, maximized: true));
        Assert.Equal(WindowHitTestKind.Client, WindowResizeHitTest.Resolve(2, 2, 1000, 800, maximized: false, resizable: false));
        Assert.Equal(WindowHitTestKind.Client, WindowResizeHitTest.Resolve(2, 2, 0, 800, maximized: false));
        Assert.Equal(WindowHitTestKind.Client, WindowResizeHitTest.Resolve(double.NaN, 2, 1000, 800, maximized: false));
    }

    [Fact]
    public void ResizeHitTest_ToShellEdge_MapsAllEightDirections_AndIsResize()
    {
        Assert.Equal(WindowShellResizeEdge.West, WindowResizeHitTest.ToShellEdge(WindowHitTestKind.ResizeWest));
        Assert.Equal(WindowShellResizeEdge.East, WindowResizeHitTest.ToShellEdge(WindowHitTestKind.ResizeEast));
        Assert.Equal(WindowShellResizeEdge.North, WindowResizeHitTest.ToShellEdge(WindowHitTestKind.ResizeNorth));
        Assert.Equal(WindowShellResizeEdge.South, WindowResizeHitTest.ToShellEdge(WindowHitTestKind.ResizeSouth));
        Assert.Equal(WindowShellResizeEdge.NorthWest, WindowResizeHitTest.ToShellEdge(WindowHitTestKind.ResizeNorthWest));
        Assert.Equal(WindowShellResizeEdge.NorthEast, WindowResizeHitTest.ToShellEdge(WindowHitTestKind.ResizeNorthEast));
        Assert.Equal(WindowShellResizeEdge.SouthWest, WindowResizeHitTest.ToShellEdge(WindowHitTestKind.ResizeSouthWest));
        Assert.Equal(WindowShellResizeEdge.SouthEast, WindowResizeHitTest.ToShellEdge(WindowHitTestKind.ResizeSouthEast));
        Assert.True(WindowResizeHitTest.IsResize(WindowHitTestKind.ResizeEast));
        Assert.False(WindowResizeHitTest.IsResize(WindowHitTestKind.Client));
    }

    // ---------------------------------------------------------------- Store lifecycle

    [Fact]
    public void DetachSession_RemovesFromDock_KeepsSession_AndDuplicateDetachActivatesExistingWindow()
    {
        var store = NewDemoStore();
        var host = new FakeSessionWindowHost();
        store.AttachSessionWindowHost(host);
        try
        {
            var session = store.Session("demo-auth")!;
            Assert.True(store.DetachSession(session.Id));
            Assert.True(store.IsSessionDetached(session.Id));
            Assert.Equal(new[] { session.Id }, host.ShowCalls);
            Assert.Null(store.Dock.Value.Find(session.WindowId));
            Assert.NotNull(store.Session(session.Id));
            Assert.Equal(session.Id, store.ActiveChatId.Value);

            // 重复 detach：不重复建窗，只激活已有窗口。
            Assert.True(store.DetachSession(session.Id));
            Assert.Single(host.ShowCalls);
            Assert.Contains(session.Id, host.ActivateCalls);
            Assert.Null(store.Dock.Value.Find(session.WindowId));

            // 侧栏点击 / OpenChat：优先激活独立窗口，不在主窗口重复打开。
            int activatesBefore = host.ActivateCalls.Count;
            store.OpenChat(session.Id);
            Assert.Equal(activatesBefore + 1, host.ActivateCalls.Count);
            Assert.Null(store.Dock.Value.Find(session.WindowId));

            // 系统关闭独立窗口：清理 detached 状态，保留会话；再次打开回主窗口。
            store.DetachedWindowClosed(session.Id);
            Assert.False(store.IsSessionDetached(session.Id));
            Assert.NotNull(store.Session(session.Id));
            Assert.Null(store.Dock.Value.Find(session.WindowId));
            int activatesAfterClose = host.ActivateCalls.Count;
            store.OpenChat(session.Id);
            Assert.Equal(activatesAfterClose, host.ActivateCalls.Count);
            Assert.NotNull(store.Dock.Value.Find(session.WindowId));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void ReattachSession_ClosesDetachedWindow_AndReopensInsideMainDock()
    {
        var store = NewDemoStore();
        var host = new FakeSessionWindowHost();
        store.AttachSessionWindowHost(host);
        try
        {
            var session = store.Session("demo-auth")!;
            Assert.True(store.DetachSession(session.Id));
            Assert.Null(store.Dock.Value.Find(session.WindowId));

            Assert.True(store.ReattachSession(session.Id));
            Assert.False(store.IsSessionDetached(session.Id));
            Assert.Contains(session.Id, host.CloseCalls);
            Assert.NotNull(store.Dock.Value.Find(session.WindowId));
            Assert.Equal(session.Id, store.ActiveChatId.Value);
            Assert.Single(host.ShowCalls);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void CloseDetachedSession_CleansStateWithoutReopeningMainWindow()
    {
        var store = NewDemoStore();
        var host = new FakeSessionWindowHost();
        store.AttachSessionWindowHost(host);
        try
        {
            var session = store.Session("demo-auth")!;
            store.DetachSession(session.Id);
            store.CloseDetachedSession(session.Id);
            Assert.False(store.IsSessionDetached(session.Id));
            Assert.Contains(session.Id, host.CloseCalls);
            Assert.Null(store.Dock.Value.Find(session.WindowId));
            Assert.NotNull(store.Session(session.Id));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void DeleteAndArchiveDetachedSession_CloseWindowAndCleanState()
    {
        var store = NewDemoStore();
        var host = new FakeSessionWindowHost();
        store.AttachSessionWindowHost(host);
        try
        {
            store.DetachSession("demo-auth");
            Assert.True(store.DeleteSession("demo-auth"));
            Assert.False(store.IsSessionDetached("demo-auth"));
            Assert.Null(store.Session("demo-auth"));
            Assert.Contains("demo-auth", host.CloseCalls);

            store.DetachSession("demo-worktree");
            Assert.True(store.ArchiveSession("demo-worktree"));
            Assert.False(store.IsSessionDetached("demo-worktree"));
            Assert.Contains("demo-worktree", host.CloseCalls);
            Assert.True(store.Session("demo-worktree")!.Archived.Value);
            Assert.Null(store.Dock.Value.Find("chat:demo-worktree"));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void ResetInterfacePreferences_ClosesAllDetachedWindows()
    {
        var store = NewDemoStore();
        var host = new FakeSessionWindowHost();
        store.AttachSessionWindowHost(host);
        try
        {
            store.DetachSession("demo-auth");
            store.DetachSession("demo-worktree");
            Assert.Equal(2, store.DetachedSessionIds.Value.Count);
            store.ResetInterfacePreferences();
            Assert.Empty(store.DetachedSessionIds.Value);
            Assert.Equal(1, host.CloseAllCalls);
            Assert.NotNull(store.Session("demo-auth"));
            Assert.NotNull(store.Session("demo-worktree"));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void UnsupportedHost_FallsBackToInternalFloatingWindow()
    {
        var store = NewDemoStore();
        store.AttachSessionWindowHost(NullSessionWindowHost.Instance);
        try
        {
            Assert.True(store.DetachSession("demo-review"));
            Assert.False(store.IsSessionDetached("demo-review"));
            var w = store.Dock.Value.Find("chat:demo-review");
            Assert.NotNull(w);
            Assert.True(w!.Floating);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void DetachSession_ShowFailureRollsBackToMainDock()
    {
        var store = NewDemoStore();
        var host = new FakeSessionWindowHost { ShowResult = false };
        store.AttachSessionWindowHost(host);
        try
        {
            Assert.False(store.DetachSession("demo-auth"));
            Assert.False(store.IsSessionDetached("demo-auth"));
            Assert.Contains("demo-auth", host.ShowCalls);
            Assert.NotNull(store.Dock.Value.Find("chat:demo-auth"));
        }
        finally { store.Dispose(); }
    }

    // ---------------------------------------------------------------- DetachedSessionWindow component

    [Fact]
    public void DetachedWindow_RendersTitleChatComposer_AndInvokesButtonCallbacks()
    {
        var store = NewDemoStore();
        try
        {
            var session = store.Session("demo-auth")!;
            int reattach = 0, close = 0, min = 0, max = 0, drag = 0;
            var component = new DetachedSessionWindow
            {
                Store = store,
                SessionId = session.Id,
                ReattachRequested = () => reattach++,
                CloseRequested = () => close++,
                MinimizeRequested = () => min++,
                ToggleMaximizeRequested = () => max++,
                DragMoveRequested = () => drag++,
            };
            var pipeline = new RenderPipeline(new TestTextEngine()) { IncludeAppStyleSheets = true };
            pipeline.SetViewport(new Size(760, 760), 1);
            var root = new UIRoot { Pipeline = pipeline };
            root.Mount(component);
            Frames(root, 6);

            Assert.Single(ByClass(root, "detached-session-root"));
            var rootEl = One(root, "detached-session-root");
            Assert.Contains("dock-root", rootEl.Classes);
            Assert.Contains("win-style-mica", rootEl.Classes);
            Assert.Contains(session.Title.Value, One(root, "detached-title").TextContent ?? string.Empty);
            Assert.Single(ByClass(root, "chat-pane"));
            Assert.Single(ByClass(root, "composer-text"));
            Assert.NotEmpty(ByClass(root, "chat-transcript"));

            // 标题栏按钮回调；点击按钮不触发拖拽。
            Assert.True(Click(root, One(root, "detached-btn-reattach")));
            Assert.Equal(1, reattach);
            Assert.Equal(0, drag);
            Assert.True(Click(root, One(root, "detached-title-close")));
            Assert.Equal(1, close);
            Assert.True(Click(root, One(root, "detached-btn-min")));
            Assert.Equal(1, min);
            Assert.True(Click(root, One(root, "detached-btn-max")));
            Assert.Equal(1, max);

            // 标题栏空白区域拖拽 / 双击最大化。
            var grow = One(root, "titlebar-grow");
            var (gx, gy) = Center(grow);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, gx, gy, PointerButtons.Left, PointerButtons.Left));
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, gx, gy, PointerButtons.Left, PointerButtons.None));
            Frames(root, 2);
            Assert.Equal(1, drag);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, gx, gy, PointerButtons.Left, PointerButtons.Left));
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, gx, gy, PointerButtons.Left, PointerButtons.None));
            Frames(root, 2);
            Assert.Equal(2, max);

            // Esc 不关闭独立窗口。
            var esc = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Escape, KeyModifiers.None, false, 0, TimeSpan.Zero, "Escape");
            root.Input.DispatchKey(in esc, "Escape");
            Frames(root, 2);
            Assert.Equal(1, close);

            // 主题 / 窗口样式 / 最大化状态响应 Store。
            store.SetDark(true);
            store.SetWindowStyle(AppStore.WindowStyleSolid);
            component.Maximized.Value = true;
            Frames(root, 4);
            rootEl = One(root, "detached-session-root");
            Assert.Contains("dark", rootEl.Classes);
            Assert.Contains("win-style-solid", rootEl.Classes);
            Assert.Contains("is-maximized", rootEl.Classes);
            Assert.Equal(store.T("window.chrome.restore"), One(root, "detached-btn-max").GetAttribute("aria-label"));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void DetachedWindow_MissingSession_ShowsFallbackMessage()
    {
        var (root, store, _) = MountDetached("missing-session");
        try
        {
            Assert.Single(ByClass(root, "detached-session-missing"));
            Assert.Contains(store.T("detached.missing"), One(root, "detached-session-missing").TextContent ?? string.Empty);
            Assert.Empty(ByClass(root, "chat-pane"));
        }
        finally { store.Dispose(); }
    }

    // ---------------------------------------------------------------- MainView entry points

    [Fact]
    public void SessionRowMenu_DetachOpensDetachedWindow_AndSidebarClickActivatesIt()
    {
        var (root, store, host) = MountMain();
        try
        {
            var row = RowFor(root, store, "demo-auth");
            var more = All(row).First(e => e.Classes.Contains("sess-more-btn"));
            Assert.True(Click(root, more));
            var detach = All(row).First(e => e.Classes.Contains("menu-detach"));
            Assert.True(Click(root, detach));

            Assert.Equal(new[] { "demo-auth" }, host.ShowCalls);
            Assert.True(store.IsSessionDetached("demo-auth"));
            Assert.Null(store.Dock.Value.Find("chat:demo-auth"));
            Assert.NotNull(store.Session("demo-auth"));

            var detachedRow = RowFor(root, store, "demo-auth");
            Assert.Contains("is-detached", detachedRow.Classes);
            Assert.NotEmpty(All(detachedRow).Where(e => e.Classes.Contains("sess-open-dot")));

            // 点击 detached 会话行：激活独立窗口，不在主窗口重新内部打开。
            var box = detachedRow.GetBoundingClientRect();
            float px = (float)(box.Left + box.Width * 0.3);
            float py = (float)(box.Top + box.Height * 0.5);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, px, py, PointerButtons.Left, PointerButtons.Left));
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, px, py, PointerButtons.Left, PointerButtons.None));
            Frames(root, 4);
            Assert.Contains("demo-auth", host.ActivateCalls);
            Assert.Null(store.Dock.Value.Find("chat:demo-auth"));

            // 重新停靠后主窗口内部重新出现 chat 窗口。
            Assert.True(store.ReattachSession("demo-auth"));
            Frames(root, 4);
            Assert.Contains("demo-auth", host.CloseCalls);
            Assert.NotNull(store.Dock.Value.Find("chat:demo-auth"));
            Assert.False(store.IsSessionDetached("demo-auth"));
            Assert.DoesNotContain("is-detached", RowFor(root, store, "demo-auth").Classes);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void TileAndFloatingHeaderDetachButtons_OpenSeparateWindow()
    {
        var (root, store, host) = MountMain();
        try
        {
            // 主窗口 tile 头部的独立窗口按钮。
            var tile = ByClass(root, "win-tile")
                .First(t => All(t).Any(e => e.Classes.Contains("win-title") && (e.TextContent ?? string.Empty).Contains(store.Session("demo-auth")!.Title.Value, StringComparison.Ordinal)));
            var tileDetach = One(tile, "win-detach-btn");
            Assert.True(Click(root, tileDetach));
            Assert.Contains("demo-auth", host.ShowCalls);
            Assert.True(store.IsSessionDetached("demo-auth"));
            Assert.Null(store.Dock.Value.Find("chat:demo-auth"));

            // 内部浮窗头部的独立窗口按钮。
            Assert.True(store.OpenSessionAsFloating("demo-review"));
            Frames(root, 4);
            var floatWin = One(root, "win-float");
            var floatDetach = One(floatWin, "win-detach-btn");
            Assert.True(Click(root, floatDetach));
            Assert.Contains("demo-review", host.ShowCalls);
            Assert.True(store.IsSessionDetached("demo-review"));
            Assert.Null(store.Dock.Value.Find("chat:demo-review"));
            Assert.Empty(ByClass(root, "win-float"));
        }
        finally { store.Dispose(); }
    }
}
