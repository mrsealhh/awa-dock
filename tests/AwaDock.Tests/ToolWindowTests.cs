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

/// <summary>v3.1 所有区域工具独立 OS 窗口（Store 生命周期 / DetachedToolWindow / MainView 入口）。</summary>
public sealed class ToolWindowTests
{
    static readonly (string Tool, WindowKind Kind, string PanelClass)[] Tools =
    [
        ("changes", WindowKind.Changes, "changes-list"),
        ("git", WindowKind.Git, "panel-hero"),
        ("files", WindowKind.Files, "files-panel"),
        ("agents", WindowKind.Agents, "agents-list"),
        ("extensions", WindowKind.Extensions, "extensions-panel"),
        ("tools", WindowKind.Tools, "toolhub-panel"),
        ("usage", WindowKind.Usage, "usage-hero"),
        ("terminal", WindowKind.Terminal, "terminal-panel"),
    ];

    sealed class FakeToolWindowHost : ISessionWindowHost
    {
        public bool IsSupported { get; set; } = true;
        public bool ShowResult { get; set; } = true;
        public readonly List<string> ToolShowCalls = new();
        public readonly List<string> ToolActivateCalls = new();
        public readonly List<string> ToolCloseCalls = new();
        public readonly HashSet<string> OpenTools = new(StringComparer.Ordinal);
        public int CloseAllCalls;

        public bool IsOpen(string sessionId) => false;
        public bool ShowSession(AppStore store, string sessionId) => false;
        public bool ActivateSession(string sessionId) => false;
        public bool CloseSession(string sessionId) => false;

        public bool IsToolOpen(string tool) => OpenTools.Contains(tool);

        public bool ShowTool(AppStore store, string tool)
        {
            ToolShowCalls.Add(tool);
            if (!ShowResult || !IsSupported) return false;
            OpenTools.Add(tool);
            return true;
        }

        public bool ActivateTool(string tool)
        {
            ToolActivateCalls.Add(tool);
            return OpenTools.Contains(tool);
        }

        public bool CloseTool(string tool)
        {
            ToolCloseCalls.Add(tool);
            return OpenTools.Remove(tool);
        }

        public void CloseAll()
        {
            CloseAllCalls++;
            OpenTools.Clear();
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

    static string TreeText(Element root)
    {
        var sb = new System.Text.StringBuilder();
        void Walk(Element e)
        {
            if (e.IsTextNode || e.ElementChildren.Count == 0) sb.AppendLine(e.TextContent);
            foreach (var c in e.ElementChildren) Walk(c);
        }
        Walk(root);
        return sb.ToString();
    }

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

    static (UIRoot Root, AppStore Store, FakeToolWindowHost Host) MountMain()
    {
        var store = NewDemoStore();
        var host = new FakeToolWindowHost();
        store.AttachSessionWindowHost(host);
        var pipeline = new RenderPipeline(new TestTextEngine()) { IncludeAppStyleSheets = true };
        pipeline.SetViewport(new Size(1400, 840), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(new MainView { Store = store });
        Frames(root, 6);
        return (root, store, host);
    }

    static UIRoot MountDetachedTool(AppStore store, string tool, DetachedToolWindow? component = null)
    {
        component ??= new DetachedToolWindow { Store = store, Tool = tool };
        var pipeline = new RenderPipeline(new TestTextEngine()) { IncludeAppStyleSheets = true };
        pipeline.SetViewport(new Size(760, 760), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(component);
        Frames(root, 6);
        return root;
    }

    // ---------------------------------------------------------------- Store lifecycle

    [Fact]
    public void DetachTool_AllEightTools_ShowOnce_RemoveMainDuplicate_AndReattachRestores()
    {
        var store = NewDemoStore();
        var host = new FakeToolWindowHost();
        store.AttachSessionWindowHost(host);
        try
        {
            foreach (var (tool, kind, _) in Tools)
            {
                Assert.True(AppStore.TryGetToolWindow(tool, out _, out _, out _));
                if (tool == "terminal") store.BottomOpen.Value = true;
                else store.SetToolPanel(tool);

                Assert.True(store.DetachTool(tool));
                Assert.True(store.IsToolDetached(tool));
                Assert.Contains(tool, host.ToolShowCalls);
                Assert.True(host.OpenTools.Contains(tool));

                if (tool == "terminal") Assert.False(store.BottomOpen.Value);
                else Assert.False(store.RightOpen.Value);
                Assert.Null(store.Dock.Value.Find(DockEngine.ToolId(kind)));

                // 重复 detach：不重复建窗，只激活已有窗口。
                int showsBefore = host.ToolShowCalls.Count(c => c == tool);
                Assert.True(store.DetachTool(tool));
                Assert.Equal(showsBefore, host.ToolShowCalls.Count(c => c == tool));
                Assert.Contains(tool, host.ToolActivateCalls);

                Assert.True(store.ReattachTool(tool));
                Assert.False(store.IsToolDetached(tool));
                Assert.Contains(tool, host.ToolCloseCalls);
                if (tool == "terminal")
                {
                    Assert.True(store.BottomOpen.Value);
                }
                else
                {
                    Assert.True(store.RightOpen.Value);
                    Assert.Equal(tool, store.RightTool.Value);
                }
                Assert.Null(store.Dock.Value.Find(DockEngine.ToolId(kind)));
            }
            Assert.Empty(store.DetachedToolIds.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void DetachTool_DetachesAllEightSimultaneously_AndCloseAllCleansEverything()
    {
        var store = NewDemoStore();
        var host = new FakeToolWindowHost();
        store.AttachSessionWindowHost(host);
        try
        {
            foreach (var (tool, _, _) in Tools)
                Assert.True(store.DetachTool(tool));

            Assert.Equal(8, store.DetachedToolIds.Value.Count);
            Assert.Equal(8, host.ToolShowCalls.Distinct().Count());
            Assert.Equal(8, host.OpenTools.Count);

            store.CloseAllDetachedSessions();
            Assert.Empty(store.DetachedToolIds.Value);
            Assert.Equal(1, host.CloseAllCalls);
            Assert.Empty(host.OpenTools);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void DetachTool_OtherRightTool_KeepsRightDockOpen()
    {
        var store = NewDemoStore();
        var host = new FakeToolWindowHost();
        store.AttachSessionWindowHost(host);
        try
        {
            store.SetToolPanel("changes");
            Assert.True(store.RightOpen.Value);
            Assert.Equal("changes", store.RightTool.Value);

            Assert.True(store.DetachTool("files"));
            Assert.True(store.IsToolDetached("files"));
            Assert.True(store.RightOpen.Value);
            Assert.Equal("changes", store.RightTool.Value);

            Assert.True(store.ReattachTool("files"));
            Assert.True(store.RightOpen.Value);
            Assert.Equal("files", store.RightTool.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void DetachTool_ClosesInternalToolDockWindow_AndDetachedWindowClosedOnlyClearsState()
    {
        var store = NewDemoStore();
        var host = new FakeToolWindowHost();
        store.AttachSessionWindowHost(host);
        try
        {
            store.PopOutTool("files");
            string id = DockEngine.ToolId(WindowKind.Files);
            Assert.NotNull(store.Dock.Value.Find(id));
            Assert.True(store.Dock.Value.Find(id)!.Floating);

            Assert.True(store.DetachTool("files"));
            Assert.Null(store.Dock.Value.Find(id));
            Assert.True(store.IsToolDetached("files"));
            Assert.Contains("files", host.ToolShowCalls);

            // PopOutTool while detached activates the existing OS window instead of duplicating.
            int activateBefore = host.ToolActivateCalls.Count;
            store.PopOutTool("files");
            Assert.Equal(activateBefore + 1, host.ToolActivateCalls.Count);
            Assert.Null(store.Dock.Value.Find(id));

            // 系统关闭独立窗口（Alt+F4）：只清理 detached 状态，工具仍可打开。
            store.DetachedToolWindowClosed("files");
            Assert.False(store.IsToolDetached("files"));
            Assert.Null(store.Dock.Value.Find(id));

            // 关闭独立窗口按钮：清理状态并可重新打开。
            Assert.True(store.DetachTool("files"));
            store.CloseDetachedTool("files");
            Assert.False(store.IsToolDetached("files"));
            Assert.Contains("files", host.ToolCloseCalls);
            store.SetToolPanel("files");
            Assert.True(store.RightOpen.Value);
            Assert.Equal("files", store.RightTool.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void DetachTerminal_ClosesBottomDockAndInternalWindow_ReattachRestoresBottom()
    {
        var store = NewDemoStore();
        var host = new FakeToolWindowHost();
        store.AttachSessionWindowHost(host);
        try
        {
            store.BottomOpen.Value = true;
            store.PopOutTool("terminal");
            string id = DockEngine.ToolId(WindowKind.Terminal);
            Assert.NotNull(store.Dock.Value.Find(id));

            Assert.True(store.DetachTool("terminal"));
            Assert.False(store.BottomOpen.Value);
            Assert.Null(store.Dock.Value.Find(id));
            Assert.True(store.IsToolDetached("terminal"));

            Assert.True(store.ReattachTool("terminal"));
            Assert.True(store.BottomOpen.Value);
            Assert.False(store.IsToolDetached("terminal"));
            Assert.Contains("terminal", host.ToolCloseCalls);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void DetachTool_UnsupportedHost_FallsBackToInternalFloatingWindow()
    {
        var store = NewDemoStore();
        store.AttachSessionWindowHost(NullSessionWindowHost.Instance);
        try
        {
            foreach (var (tool, kind, _) in Tools)
            {
                Assert.True(store.DetachTool(tool));
                Assert.False(store.IsToolDetached(tool));
                var w = store.Dock.Value.Find(DockEngine.ToolId(kind));
                Assert.NotNull(w);
                Assert.True(w!.Floating);
            }
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void DetachTool_ShowFailureRollsBackToMainPlacement()
    {
        var store = NewDemoStore();
        var host = new FakeToolWindowHost { ShowResult = false };
        store.AttachSessionWindowHost(host);
        try
        {
            store.SetToolPanel("files");
            Assert.False(store.DetachTool("files"));
            Assert.False(store.IsToolDetached("files"));
            Assert.Contains("files", host.ToolShowCalls);
            Assert.True(store.RightOpen.Value);
            Assert.Equal("files", store.RightTool.Value);

            store.BottomOpen.Value = true;
            Assert.False(store.DetachTool("terminal"));
            Assert.False(store.IsToolDetached("terminal"));
            Assert.True(store.BottomOpen.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void ResetInterfacePreferences_AndDispose_CloseAndClearDetachedTools()
    {
        var store = NewDemoStore();
        var host = new FakeToolWindowHost();
        store.AttachSessionWindowHost(host);
        try
        {
            Assert.True(store.DetachTool("files"));
            Assert.True(store.DetachTool("terminal"));
            Assert.Equal(2, store.DetachedToolIds.Value.Count);

            store.ResetInterfacePreferences();
            Assert.Empty(store.DetachedToolIds.Value);
            Assert.True(host.CloseAllCalls >= 1);

            Assert.True(store.DetachTool("git"));
            Assert.Single(store.DetachedToolIds.Value);
            store.Dispose();
            Assert.Empty(store.DetachedToolIds.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void SanitizeDetachedDock_PrunesDetachedToolWindow()
    {
        var store = NewDemoStore();
        var host = new FakeToolWindowHost();
        store.AttachSessionWindowHost(host);
        try
        {
            Assert.True(store.DetachTool("files"));
            string id = DockEngine.ToolId(WindowKind.Files);

            // 即使外部把 detached 工具窗口塞回 Dock，后续布局变更也会被裁剪。
            store.Dock.Value = DockEngine.OpenTool(store.Dock.Value, WindowKind.Files, "工作区文件", "blue");
            Assert.NotNull(store.Dock.Value.Find(id));
            store.ApplyLayout(StageLayout.Single);
            Assert.Null(store.Dock.Value.Find(id));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void ApplyStartArgs_DetachTool_OpensDetachedWindow()
    {
        var store = NewDemoStore();
        var host = new FakeToolWindowHost();
        store.AttachSessionWindowHost(host);
        try
        {
            store.ApplyStartArgs(["--fresh", "--detach-tool", "changes"]);
            Assert.True(store.IsToolDetached("changes"));
            Assert.Contains("changes", host.ToolShowCalls);
            Assert.False(store.RightOpen.Value);

            // Unknown tool is ignored safely.
            store.ApplyStartArgs(["--detach-tool", "not-a-tool"]);
            Assert.False(store.IsToolDetached("not-a-tool"));
        }
        finally { store.Dispose(); }
    }

    // ---------------------------------------------------------------- DetachedToolWindow component

    [Fact]
    public void DetachedToolWindow_RendersTitlePanelAndButtonCallbacks()
    {
        var store = NewDemoStore();
        try
        {
            int reattach = 0, close = 0, min = 0, max = 0, drag = 0;
            var component = new DetachedToolWindow
            {
                Store = store,
                Tool = "changes",
                ReattachRequested = () => reattach++,
                CloseRequested = () => close++,
                MinimizeRequested = () => min++,
                ToggleMaximizeRequested = () => max++,
                DragMoveRequested = () => drag++,
            };
            var root = MountDetachedTool(store, "changes", component);

            Assert.Single(ByClass(root, "detached-session-root"));
            var rootEl = One(root, "detached-session-root");
            Assert.Contains("detached-tool-root", rootEl.Classes);
            Assert.Contains("detached-tool-changes", rootEl.Classes);
            Assert.Contains("dock-root", rootEl.Classes);
            Assert.Contains("win-style-mica", rootEl.Classes);
            Assert.Contains(store.ToolWindowTitle("changes"), One(root, "detached-title").TextContent ?? string.Empty);
            Assert.NotEmpty(ByClass(root, "changes-list"));
            Assert.Empty(ByClass(root, "detached-tool-missing"));

            Assert.True(Click(root, One(root, "detached-btn-reattach")));
            Assert.Equal(1, reattach);
            Assert.Equal(0, drag);
            Assert.True(Click(root, One(root, "detached-title-close")));
            Assert.Equal(1, close);
            Assert.True(Click(root, One(root, "detached-btn-min")));
            Assert.Equal(1, min);
            Assert.True(Click(root, One(root, "detached-btn-max")));
            Assert.Equal(1, max);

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

            var esc = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Escape, KeyModifiers.None, false, 0, TimeSpan.Zero, "Escape");
            root.Input.DispatchKey(in esc, "Escape");
            Frames(root, 2);
            Assert.Equal(1, close);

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
    public void DetachedToolWindow_RendersEveryToolPanel()
    {
        foreach (var (tool, _, panelClass) in Tools)
        {
            var store = NewDemoStore();
            try
            {
                var root = MountDetachedTool(store, tool);
                Assert.Contains("detached-tool-root", One(root, "detached-session-root").Classes);
                Assert.Contains(store.ToolWindowTitle(tool), One(root, "detached-title").TextContent ?? string.Empty);
                Assert.NotEmpty(ByClass(root, panelClass));
                Assert.Empty(ByClass(root, "detached-tool-missing"));
                Assert.Single(ByClass(root, "detached-btn-reattach"));
                Assert.Single(ByClass(root, "detached-btn-min"));
                Assert.Single(ByClass(root, "detached-btn-max"));
                Assert.Single(ByClass(root, "detached-title-close"));
                // 独立工具窗口内部不再显示主窗口底部终端的「独立窗口」按钮。
                Assert.Empty(ByClass(root, "terminal-detach-btn"));
            }
            finally { store.Dispose(); }
        }
    }

    [Fact]
    public void DetachedToolWindow_UnknownTool_ShowsMissingPlaceholder()
    {
        var store = NewDemoStore();
        try
        {
            var root = MountDetachedTool(store, "unknown-tool");
            Assert.Single(ByClass(root, "detached-tool-missing"));
            Assert.Contains(store.T("detached.tool.missing"), One(root, "detached-tool-missing").TextContent ?? string.Empty);
            Assert.Empty(ByClass(root, "panel-body"));
            Assert.Equal(store.T("detached.tool.missing"), One(root, "detached-title").TextContent?.Trim());
        }
        finally { store.Dispose(); }
    }

    // ---------------------------------------------------------------- MainView entry points

    [Fact]
    public void RightDockDetachButton_DetachesTool_AndRailClickActivatesDetachedWindow()
    {
        var (root, store, host) = MountMain();
        try
        {
            Assert.True(store.RightOpen.Value);
            Assert.Equal("changes", store.RightTool.Value);
            Assert.Single(ByClass(root, "right-dock"));
            var detach = One(root, "dock-detach");
            Assert.Contains("dock-btn", detach.Classes);
            Assert.False(string.IsNullOrWhiteSpace(detach.GetAttribute("title")));
            Assert.False(string.IsNullOrWhiteSpace(detach.AriaLabel));

            Assert.True(Click(root, detach));
            Assert.True(store.IsToolDetached("changes"));
            Assert.Contains("changes", host.ToolShowCalls);
            Assert.False(store.RightOpen.Value);
            Assert.Empty(ByClass(root, "right-dock"));
            var rail = ByClass(root, "rail-btn")[0];
            Assert.Contains("is-detached", rail.Classes);
            Assert.DoesNotContain("is-on", rail.Classes);

            // 点击已 detached 工具的 rail：激活独立窗口，不在主窗口重复打开。
            int activatesBefore = host.ToolActivateCalls.Count;
            Assert.True(Click(root, rail));
            Assert.Equal(activatesBefore + 1, host.ToolActivateCalls.Count);
            Assert.Contains("changes", host.ToolActivateCalls);
            Assert.Empty(ByClass(root, "right-dock"));
            Assert.False(store.RightOpen.Value);

            // 重新停靠恢复主窗口右侧 dock。
            Assert.True(store.ReattachTool("changes"));
            Frames(root, 4);
            Assert.Single(ByClass(root, "right-dock"));
            Assert.True(store.RightOpen.Value);
            Assert.Equal("changes", store.RightTool.Value);
            Assert.DoesNotContain("is-detached", ByClass(root, "rail-btn")[0].Classes);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void RightDockDetachButton_WorksForGitAndDoesNotCloseWhenShowingOtherTool()
    {
        var (root, store, host) = MountMain();
        try
        {
            store.SetToolPanel("git");
            Frames(root, 4);
            Assert.True(Click(root, One(root, "dock-detach")));
            Assert.True(store.IsToolDetached("git"));
            Assert.Contains("git", host.ToolShowCalls);
            Assert.False(store.RightOpen.Value);

            // 切换到 changes 后 detach files：当前右 dock 仍保留 changes。
            store.SetToolPanel("changes");
            Frames(root, 4);
            Assert.Single(ByClass(root, "right-dock"));
            Assert.True(store.DetachTool("files"));
            Frames(root, 4);
            Assert.True(store.RightOpen.Value);
            Assert.Equal("changes", store.RightTool.Value);
            Assert.Single(ByClass(root, "right-dock"));
            Assert.Contains("files", host.ToolShowCalls);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void BottomTerminalDetachButton_DetachesTerminal_AndRailActivatesDetachedWindow()
    {
        var (root, store, host) = MountMain();
        try
        {
            var rails = ByClass(root, "rail-btn");
            Assert.Equal(8, rails.Count);
            Assert.True(Click(root, rails[7]));
            Assert.True(store.BottomOpen.Value);
            Assert.Single(ByClass(root, "bottom-dock"));
            var detach = One(root, "terminal-detach-btn");
            Assert.Single(ByClass(detach, "terminal-detach-label"));
            Assert.Contains(store.T("dock.detach"), TreeText(detach));

            Assert.True(Click(root, detach));
            Assert.True(store.IsToolDetached("terminal"));
            Assert.Contains("terminal", host.ToolShowCalls);
            Assert.False(store.BottomOpen.Value);
            Assert.Empty(ByClass(root, "bottom-dock"));
            var terminalRail = ByClass(root, "rail-btn")[7];
            Assert.Contains("is-detached", terminalRail.Classes);

            int activatesBefore = host.ToolActivateCalls.Count;
            Assert.True(Click(root, terminalRail));
            Assert.Equal(activatesBefore + 1, host.ToolActivateCalls.Count);
            Assert.Empty(ByClass(root, "bottom-dock"));
            Assert.False(store.BottomOpen.Value);

            Assert.True(store.ReattachTool("terminal"));
            Frames(root, 4);
            Assert.True(store.BottomOpen.Value);
            Assert.Single(ByClass(root, "bottom-dock"));
            Assert.Single(ByClass(root, "terminal-panel"));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void FloatingToolWindowHeaderDetachButton_DetachesTool()
    {
        var (root, store, host) = MountMain();
        try
        {
            store.PopOutTool("git");
            Frames(root, 4);
            var floatWin = One(root, "win-float");
            Assert.Single(ByClass(floatWin, "git-stats"));
            var detachBtn = One(floatWin, "win-detach-btn");
            Assert.Contains("win-detach-tool-btn", detachBtn.Classes);
            Assert.True(Click(root, detachBtn));

            Assert.True(store.IsToolDetached("git"));
            Assert.Contains("git", host.ToolShowCalls);
            Assert.Null(store.Dock.Value.Find(DockEngine.ToolId(WindowKind.Git)));
            Assert.Empty(ByClass(root, "win-float"));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void DockedToolTileHeaderDetachButton_DetachesTool()
    {
        var (root, store, host) = MountMain();
        try
        {
            store.PopOutTool("usage");
            store.ApplyLayout(StageLayout.Quad);
            Frames(root, 4);
            var toolTile = ByClass(root, "win-tile").First(t => t.Classes.Contains("win-tool"));
            var detachBtn = One(toolTile, "win-detach-btn");
            Assert.Contains("win-detach-tool-btn", detachBtn.Classes);
            Assert.True(Click(root, detachBtn));

            Assert.True(store.IsToolDetached("usage"));
            Assert.Contains("usage", host.ToolShowCalls);
            Assert.Null(store.Dock.Value.Find(DockEngine.ToolId(WindowKind.Usage)));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void RightDockDetach_ThenReattach_DoesNotLeaveDuplicateToolWindow()
    {
        var (root, store, _) = MountMain();
        try
        {
            store.SetToolPanel("files");
            Frames(root, 4);
            Assert.True(Click(root, One(root, "dock-detach")));
            Assert.True(store.IsToolDetached("files"));
            Assert.Empty(ByClass(root, "files-panel"));

            // Detached tool panel only exists in the detached window, not in main stage/dock.
            Assert.Null(store.Dock.Value.Find(DockEngine.ToolId(WindowKind.Files)));
            Assert.Empty(ByClass(root, "win-float"));

            Assert.True(store.ReattachTool("files"));
            Frames(root, 4);
            Assert.Single(ByClass(root, "right-dock"));
            Assert.Single(ByClass(root, "files-panel"));
            Assert.Null(store.Dock.Value.Find(DockEngine.ToolId(WindowKind.Files)));
        }
        finally { store.Dispose(); }
    }
}
