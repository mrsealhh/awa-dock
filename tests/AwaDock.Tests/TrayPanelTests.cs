using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AwaDock.Components;
using AwaDock.Core;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI;
using AwAUI.Platform;
using AwAUI.Text.Testing;
using AwAUI.Threading;
using AwAUI.UI;
using Xunit;

namespace AwaDock.Tests;

/// <summary>v3.0 第二阶段：托盘右键自绘卡片面板 + 托盘事件抽象协调器。</summary>
public sealed class TrayPanelTests
{
    sealed class FakeWindowShellHost : IWindowShellHost
    {
        public bool IsAvailable => true;
        public bool IsMaximized { get; private set; }
        public WindowShellRect Bounds { get; set; } = new(100, 100, 1400, 840);
        public IReadOnlyList<WindowShellRect> WorkAreas { get; set; } = new[] { new WindowShellRect(0, 0, 1920, 1040) };
        public WindowShellBackdrop? LastBackdrop;
        public bool? LastTopmost;
        public bool? LastTheme;
        public WindowShellRect? LastBoundsSet;
        public int ShowMainWindowCount;
        public int ActivateCount;

        public event Action<bool>? MaximizedChanged { add { } remove { } }

        public void Minimize() { }
        public void ToggleMaximize() { }
        public void Close() { }
        public void Activate() { ActivateCount++; }
        public void ShowMainWindow() { ShowMainWindowCount++; }
        public bool BeginDragMove() => false;
        public bool BeginDragResize(WindowShellResizeEdge edge) => false;
        public void SetTopmost(bool topmost) => LastTopmost = topmost;
        public bool SetBackdrop(WindowShellBackdrop backdrop) { LastBackdrop = backdrop; return backdrop != WindowShellBackdrop.None; }
        public bool SetCornerPreference(WindowShellCornerPreference corner) => true;
        public bool SetBackdropCornerRadius(double radius) => true;
        public bool SetTheme(bool dark) { LastTheme = dark; return true; }
        public void SetBounds(WindowShellRect bounds) { LastBoundsSet = bounds; Bounds = bounds; }
        public void InvokeWhenVisible(Action action) => action();
    }

    sealed class FakeTrayHost : ITrayHost
    {
        public bool IsSupported { get; set; } = true;
        public bool IsRunning { get; private set; }
        public int StartCount, StopCount, DisposeCount;
        public string Tooltip = string.Empty;
        public event Action<TrayInvokeEvent>? Invoked;

        public void Start() { StartCount++; IsRunning = true; }
        public void Stop() { StopCount++; IsRunning = false; }
        public void SetTooltip(string tooltip) => Tooltip = tooltip ?? string.Empty;
        public void Dispose() { DisposeCount++; Stop(); }
        public void Raise(TrayInvokeEvent ev) => Invoked?.Invoke(ev);
    }

    sealed class FakeTrayPanelHost : ITrayPanelHost
    {
        public bool IsSupported { get; set; } = true;
        public bool IsOpen { get; private set; }
        public int HideCount, CloseCount, DisposeCount;
        public readonly List<TrayInvokeEvent> Shows = new();
        public Action? LastExitRequested;
        public AppStore? LastStore;

        public void Show(AppStore store, Action exitRequested, TrayInvokeEvent anchor)
        {
            IsOpen = true;
            LastStore = store;
            LastExitRequested = exitRequested;
            Shows.Add(anchor);
        }
        public void Hide()
        {
            if (!IsOpen) return;
            IsOpen = false;
            HideCount++;
        }
        public void Close()
        {
            if (!IsOpen) return;
            IsOpen = false;
            CloseCount++;
        }
        public void Dispose() { IsOpen = false; DisposeCount++; }
        public void InvokeExit() => LastExitRequested?.Invoke();
    }

    sealed class FakeDispatcher : IDispatcher
    {
        public bool AllowOnThread;
        public readonly Queue<Action> Pending = new();
        public bool CheckAccess() => AllowOnThread;
        public void Post(Action action) => Pending.Enqueue(action);
        public void Pump()
        {
            while (Pending.Count > 0) Pending.Dequeue().Invoke();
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

    static string TreeText(Element root)
    {
        var sb = new StringBuilder();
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

    static void PressEscape(UIRoot root)
    {
        var raw = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Escape, KeyModifiers.None, false, 0, TimeSpan.Zero, "Escape");
        root.Input.DispatchKey(in raw, "Escape");
        Frames(root, 2);
    }

    sealed class PanelHarness : IDisposable
    {
        public UIRoot Root = null!;
        public AppStore Store = null!;
        public FakeWindowShellHost Shell = null!;
        public WindowShellController Controller = null!;
        public int CloseCount;
        public int ExitCount;

        public void Dispose()
        {
            try { Controller.Dispose(); } catch { }
            try { Store.Dispose(); } catch { }
        }
    }

    static PanelHarness MountPanel(bool seedDemoSessions = true)
    {
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 600_000 };
        var host = new DemoHostServices("Headless") { SeedDemoData = seedDemoSessions };
        store.AttachPreferences(null, host);
        var shell = new FakeWindowShellHost();
        var controller = new WindowShellController(store, shell);
        controller.Attach();
        var harness = new PanelHarness { Store = store, Shell = shell, Controller = controller };
        var panel = new TrayQuickPanel
        {
            Store = store,
            CloseRequested = () => harness.CloseCount++,
            ExitRequested = () => harness.ExitCount++,
        };
        var pipeline = new RenderPipeline(new TestTextEngine()) { IncludeAppStyleSheets = true };
        pipeline.SetViewport(new Size(388, 612), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(panel);
        Frames(root, 6);
        harness.Root = root;
        return harness;
    }

    // ---------------------------------------------------------------- TrayQuickPanel UI

    [Fact]
    public void QuickPanel_RendersHeaderStyleCornerCards_AndAppliesWindowActions()
    {
        using var h = MountPanel();
        var root = h.Root;
        var store = h.Store;
        var shell = h.Shell;

        Assert.Single(ByClass(root, "tray-panel-root"));
        Assert.NotEmpty(ByClass(root, "tray-logo"));
        Assert.Contains("AwaDock", TreeText(root.RootElement));
        Assert.Contains("本地优先", TreeText(ByClass(root, "tray-badge")[0]));
        Assert.NotEmpty(ByClass(root, "tray-project-name")[0].TextContent);
        Assert.Contains("AwaDock", TreeText(ByClass(root, "tray-header")[0]));

        var cards = ByClass(root, "tray-style-card");
        Assert.Equal(3, cards.Count);
        Assert.Contains(ByClass(root, "tray-style-mica"), c => c.Classes.Contains("is-on"));
        Assert.Equal(3, ByClass(root, "tray-style-preview").Count);

        Assert.True(Click(root, ByClass(root, "tray-style-acrylic")[0]));
        Assert.Equal(AppStore.WindowStyleAcrylic, store.WindowStyle.Value);
        Assert.Equal(WindowShellBackdrop.Acrylic, shell.LastBackdrop);
        Assert.Contains(ByClass(root, "tray-style-acrylic"), c => c.Classes.Contains("is-on"));
        Assert.DoesNotContain(ByClass(root, "tray-style-mica"), c => c.Classes.Contains("is-on"));

        Assert.True(Click(root, ByClass(root, "tray-style-solid")[0]));
        Assert.Equal(AppStore.WindowStyleSolid, store.WindowStyle.Value);
        Assert.Equal(WindowShellBackdrop.None, shell.LastBackdrop);

        Assert.Equal(4, ByClass(root, "tray-corner-card").Count);
        Assert.True(Click(root, ByClass(root, "tray-corner-tl")[0]));
        Assert.Equal(AppStore.WindowCornerTopLeft, store.WindowCorner.Value);
        Assert.NotNull(shell.LastBoundsSet);
        Assert.Contains(ByClass(root, "tray-corner-tl"), c => c.Classes.Contains("is-on"));

        Assert.True(Click(root, ByClass(root, "tray-corner-br")[0]));
        Assert.Equal(AppStore.WindowCornerBottomRight, store.WindowCorner.Value);
        Assert.Contains(ByClass(root, "tray-corner-br"), c => c.Classes.Contains("is-on"));

        Assert.True(Click(root, ByClass(root, "tray-corner-undock")[0]));
        Assert.Equal(AppStore.WindowCornerNone, store.WindowCorner.Value);
        Assert.DoesNotContain(ByClass(root, "tray-corner-card"), c => c.Classes.Contains("is-on"));

        var topmost = ByClass(root, "tray-topmost-row")[0];
        Assert.False(topmost.Classes.Contains("is-on"));
        Assert.True(Click(root, ByClass(root, "tray-topmost-row")[0]));
        Assert.True(store.WindowTopmost.Value);
        Assert.True(shell.LastTopmost);
        Assert.Contains(ByClass(root, "tray-topmost-row"), c => c.Classes.Contains("is-on"));
        Assert.Contains(ByClass(root, "tray-switch"), c => c.Classes.Contains("is-on"));

        Assert.True(Click(root, ByClass(root, "tray-topmost-row")[0]));
        Assert.False(store.WindowTopmost.Value);
        Assert.False(shell.LastTopmost);
    }

    [Fact]
    public void QuickPanel_QuickActionsThemeFocusNewSessionRecentSettingsExitAndEscape()
    {
        using var h = MountPanel();
        var root = h.Root;
        var store = h.Store;

        // 主题即时切换，面板根节点跟随深/浅主题。
        Assert.True(Click(root, ByClass(root, "tray-action-theme")[0]));
        Assert.True(store.Dark.Value);
        Assert.Contains("dark", ByClass(root, "tray-panel-root")[0].Classes);
        Assert.True(Click(root, ByClass(root, "tray-action-theme")[0]));
        Assert.False(store.Dark.Value);
        Assert.DoesNotContain("dark", ByClass(root, "tray-panel-root")[0].Classes);

        // 专注模式：留在面板内即时更新选中态。
        Assert.True(Click(root, ByClass(root, "tray-action-focus")[0]));
        Assert.True(store.FocusMode.Value);
        Assert.Contains("is-on", ByClass(root, "tray-action-focus")[0].Classes);
        Assert.True(Click(root, ByClass(root, "tray-action-focus")[0]));
        Assert.False(store.FocusMode.Value);

        // 新建会话：打开主窗口并关闭面板。
        int sessionsBefore = store.Sessions.Value.Count;
        int closeBefore = h.CloseCount;
        int showBefore = h.Shell.ShowMainWindowCount;
        Assert.True(Click(root, ByClass(root, "tray-action-new")[0]));
        Assert.Equal(sessionsBefore + 1, store.Sessions.Value.Count);
        Assert.Equal(closeBefore + 1, h.CloseCount);
        Assert.Equal(showBefore + 1, h.Shell.ShowMainWindowCount);

        // 显示主窗口。
        Assert.True(Click(root, ByClass(root, "tray-action-show")[0]));
        Assert.Equal(closeBefore + 2, h.CloseCount);
        Assert.Equal(showBefore + 2, h.Shell.ShowMainWindowCount);

        // 最近会话：点击非当前会话激活并打开主窗口。
        var recentRows = ByClass(root, "tray-recent-row");
        Assert.True(recentRows.Count >= 2);
        string activeBefore = store.ActiveChatId.Value;
        closeBefore = h.CloseCount;
        showBefore = h.Shell.ShowMainWindowCount;
        Assert.True(Click(root, recentRows[1]));
        Assert.NotEqual(activeBefore, store.ActiveChatId.Value);
        Assert.Equal(closeBefore + 1, h.CloseCount);
        Assert.Equal(showBefore + 1, h.Shell.ShowMainWindowCount);

        // 设置：打开设置弹窗并显示主窗口 / 关闭面板。
        closeBefore = h.CloseCount;
        showBefore = h.Shell.ShowMainWindowCount;
        Assert.True(Click(root, ByClass(root, "tray-settings-btn")[0]));
        Assert.Equal("settings", store.Dialog.Value);
        Assert.Equal(closeBefore + 1, h.CloseCount);
        Assert.Equal(showBefore + 1, h.Shell.ShowMainWindowCount);

        // 退出回调。
        int exitBefore = h.ExitCount;
        Assert.True(Click(root, ByClass(root, "tray-exit-btn")[0]));
        Assert.Equal(exitBefore + 1, h.ExitCount);

        // Esc 关闭面板。
        closeBefore = h.CloseCount;
        PressEscape(root);
        Assert.Equal(closeBefore + 1, h.CloseCount);
    }

    [Fact]
    public void QuickPanel_WithoutSessions_ShowsEmptyRecentHintInsteadOfCrashing()
    {
        using var h = MountPanel(seedDemoSessions: false);
        var root = h.Root;
        Assert.Empty(ByClass(root, "tray-recent-row"));
        Assert.Single(ByClass(root, "tray-recent-empty"));
        Assert.Contains("暂无会话", ByClass(root, "tray-recent-empty")[0].TextContent);
    }

    // ---------------------------------------------------------------- tray event abstraction / coordinator

    [Fact]
    public void TrayController_LeftClickShowsMain_RightClickTogglesSinglePanel_DisposeStopsAll()
    {
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 600_000 };
        store.AttachPreferences(null, new DemoHostServices("Headless"));
        var shell = new FakeWindowShellHost();
        using var windowShell = new WindowShellController(store, shell);
        windowShell.Attach();
        var tray = new FakeTrayHost();
        var panel = new FakeTrayPanelHost();
        int shutdown = 0;
        try
        {
            store.AttachTrayHost(tray, panel, dispatcher: null, shutdown: () => shutdown++);
            Assert.True(store.HasTrayHost);
            Assert.Equal(1, tray.StartCount);
            Assert.Equal("AwaDock · 本地优先 AI 编程工作台", tray.Tooltip);

            // 左键恢复 / 激活主窗口。
            tray.Raise(new TrayInvokeEvent(TrayInvokeKind.LeftClick, 100, 100));
            Assert.Equal(1, shell.ShowMainWindowCount);

            // 右键打开面板（单例）；重复右键收起而不是创建第二个。
            tray.Raise(new TrayInvokeEvent(TrayInvokeKind.RightClick, 1890, 1050));
            Assert.True(panel.IsOpen);
            Assert.Single(panel.Shows);
            Assert.Equal(new TrayInvokeEvent(TrayInvokeKind.RightClick, 1890, 1050), panel.Shows[0]);
            Assert.Same(store, panel.LastStore);

            tray.Raise(new TrayInvokeEvent(TrayInvokeKind.RightClick, 1892, 1052));
            Assert.False(panel.IsOpen);
            Assert.Single(panel.Shows);
            Assert.Equal(1, panel.HideCount);

            // 再次右键可重新打开同一面板宿主。
            tray.Raise(new TrayInvokeEvent(TrayInvokeKind.RightClick, 1894, 1054));
            Assert.True(panel.IsOpen);
            Assert.Equal(2, panel.Shows.Count);

            // 左键同时收起面板并显示主窗口。
            tray.Raise(new TrayInvokeEvent(TrayInvokeKind.LeftClick, 100, 100));
            Assert.False(panel.IsOpen);
            Assert.Equal(2, shell.ShowMainWindowCount);

            // 面板退出动作走正常关闭回调并停止托盘图标。
            tray.Raise(new TrayInvokeEvent(TrayInvokeKind.RightClick, 1894, 1054));
            Assert.True(panel.IsOpen);
            panel.InvokeExit();
            Assert.Equal(1, shutdown);
            Assert.True(tray.StopCount >= 1);
            Assert.False(panel.IsOpen);

            // 语言切换刷新 tooltip。
            store.SetLanguage(Localization.EnUs);
            Assert.Equal("AwaDock · Local-first AI coding workbench", tray.Tooltip);

            // Dispose 后不再响应任何托盘事件。
            int showBefore = shell.ShowMainWindowCount;
            int showsBefore = panel.Shows.Count;
            store.Dispose();
            Assert.False(store.HasTrayHost);
            Assert.Equal(1, panel.DisposeCount);
            Assert.True(tray.StopCount >= 1);
            tray.Raise(new TrayInvokeEvent(TrayInvokeKind.LeftClick, 100, 100));
            tray.Raise(new TrayInvokeEvent(TrayInvokeKind.RightClick, 1890, 1050));
            Assert.Equal(showBefore, shell.ShowMainWindowCount);
            Assert.Equal(showsBefore, panel.Shows.Count);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void TrayController_MarshalsBackgroundEventsThroughDispatcher()
    {
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 600_000 };
        store.AttachPreferences(null, new DemoHostServices("Headless"));
        var shell = new FakeWindowShellHost();
        using var windowShell = new WindowShellController(store, shell);
        windowShell.Attach();
        var tray = new FakeTrayHost();
        var panel = new FakeTrayPanelHost();
        var dispatcher = new FakeDispatcher { AllowOnThread = false };
        try
        {
            store.AttachTrayHost(tray, panel, dispatcher, shutdown: null);
            tray.Raise(new TrayInvokeEvent(TrayInvokeKind.RightClick, 1800, 1000));
            Assert.Empty(panel.Shows);
            Assert.Equal(1, dispatcher.Pending.Count);

            dispatcher.AllowOnThread = true;
            dispatcher.Pump();
            Assert.Single(panel.Shows);
            Assert.True(panel.IsOpen);

            // 后台线程再次触发左键：排队，不直接触碰 UI。
            dispatcher.AllowOnThread = false;
            tray.Raise(new TrayInvokeEvent(TrayInvokeKind.LeftClick, 10, 10));
            Assert.Equal(0, shell.ShowMainWindowCount);
            Assert.Equal(1, dispatcher.Pending.Count);
            dispatcher.AllowOnThread = true;
            dispatcher.Pump();
            Assert.Equal(1, shell.ShowMainWindowCount);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void AttachTrayHost_NullOrUnsupportedTray_IsSafeNoOp()
    {
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 600_000 };
        store.AttachPreferences(null, new DemoHostServices("Headless"));
        try
        {
            store.AttachTray(null, new DemoHostServices("Headless"));
            Assert.False(store.HasTrayHost);
            store.AttachTrayHost(NullTrayHost.Instance);
            Assert.False(store.HasTrayHost);
            var unsupported = new FakeTrayHost { IsSupported = false };
            store.AttachTrayHost(unsupported, new FakeTrayPanelHost());
            Assert.False(store.HasTrayHost);
            Assert.Equal(0, unsupported.StartCount);
            Assert.Equal(0, unsupported.StopCount);
        }
        finally
        {
            store.Dispose();
        }
    }
}
