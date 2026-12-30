using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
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

/// <summary>v3.0 自定义窗口外壳：偏好、controller、Headless UI 标题栏 / 样式卡片 / 停靠置顶。</summary>
public sealed class WindowShellTests
{
    sealed class FakeWindowShellHost : IWindowShellHost
    {
        public bool IsAvailable { get; set; } = true;
        public bool IsMaximized { get; private set; }
        public WindowShellRect Bounds { get; set; } = new(100, 100, 1400, 840);
        public IReadOnlyList<WindowShellRect> WorkAreas { get; set; } =
            new[] { new WindowShellRect(0, 0, 1920, 1040) };
        public bool SupportsBackdrop { get; set; } = true;

        public readonly List<string> Calls = new();
        public WindowShellBackdrop? LastBackdrop;
        public bool? LastTopmost;
        public bool? LastTheme;
        public WindowShellRect? LastBoundsSet;
        public readonly List<WindowShellResizeEdge> ResizeEdges = new();
        public int MinimizeCount, ToggleMaximizeCount, CloseCount, ActivateCount, DragMoveCount, ShowMainWindowCount;
        public int InvokeWhenVisibleCount;

        public event Action<bool>? MaximizedChanged;

        public void Minimize() { MinimizeCount++; Calls.Add("minimize"); }
        public void ToggleMaximize()
        {
            ToggleMaximizeCount++;
            Calls.Add("toggleMaximize");
            IsMaximized = !IsMaximized;
            MaximizedChanged?.Invoke(IsMaximized);
        }
        public void SetMaximizedForTest(bool value)
        {
            IsMaximized = value;
            MaximizedChanged?.Invoke(value);
        }
        public void Close() { CloseCount++; Calls.Add("close"); }
        public void Activate() { ActivateCount++; Calls.Add("activate"); }
        public void ShowMainWindow() { ShowMainWindowCount++; Calls.Add("showMainWindow"); }
        public bool BeginDragMove() { DragMoveCount++; Calls.Add("dragMove"); return true; }
        public bool BeginDragResize(WindowShellResizeEdge edge) { ResizeEdges.Add(edge); Calls.Add("resize:" + edge); return true; }
        public void SetTopmost(bool topmost) { LastTopmost = topmost; Calls.Add("topmost:" + topmost); }
        public bool SetBackdrop(WindowShellBackdrop backdrop)
        {
            LastBackdrop = backdrop;
            Calls.Add("backdrop:" + backdrop);
            return backdrop == WindowShellBackdrop.None || SupportsBackdrop;
        }
        public bool SetCornerPreference(WindowShellCornerPreference corner) { Calls.Add("corner:" + corner); return true; }
        public bool SetBackdropCornerRadius(double radius) { Calls.Add("radius:" + radius); return true; }
        public bool SetTheme(bool dark) { LastTheme = dark; Calls.Add("theme:" + dark); return true; }
        public void SetBounds(WindowShellRect bounds)
        {
            LastBoundsSet = bounds;
            Bounds = bounds;
            Calls.Add("setBounds");
        }
        public void InvokeWhenVisible(Action action)
        {
            InvokeWhenVisibleCount++;
            action();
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

    static RawPointerEvent Pointer(RawPointerEventType type, float x, float y, PointerButtons changed, PointerButtons buttons) =>
        new(type, PointerType.Mouse, 1, new Point(x, y), changed, buttons,
            KeyModifiers.None, TimeSpan.Zero);

    static (float X, float Y) Center(Element el)
    {
        var box = el.GetBoundingClientRect();
        return ((float)(box.Left + box.Width / 2), (float)(box.Top + box.Height / 2));
    }

    static (UIRoot Root, AppStore Store, FakeWindowShellHost Host) Mount(PreferencesStore? prefs = null, Action<FakeWindowShellHost>? configureHost = null)
    {
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 600_000 };
        store.AttachPreferences(prefs, new DemoHostServices("Headless"));
        var host = new FakeWindowShellHost();
        configureHost?.Invoke(host);
        var pipeline = new RenderPipeline(new TestTextEngine()) { IncludeAppStyleSheets = true };
        pipeline.SetViewport(new Size(1400, 840), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(new MainView { Store = store, WindowShellHost = host });
        Frames(root, 6);
        return (root, store, host);
    }

    // ---------------------------------------------------------------- store / controller

    [Fact]
    public void WindowPreferences_PersistRoundTrip_AndResetInterfacePreferencesRestoresDefaults()
    {
        var prefs = new MemoryPreferencesStore();
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 600_000 };
        try
        {
            store.AttachPreferences(prefs, new DemoHostServices("Headless"));
            Assert.Equal(AppStore.WindowStyleMica, store.WindowStyle.Value);
            Assert.Equal(AppStore.WindowCornerNone, store.WindowCorner.Value);
            Assert.False(store.WindowTopmost.Value);

            store.SetWindowStyle("acrylic");
            store.SetWindowCorner("top-right");
            store.SetWindowTopmost(true);
            Assert.Equal(AppStore.WindowStyleAcrylic, store.WindowStyle.Value);
            Assert.Equal(AppStore.WindowCornerTopRight, store.WindowCorner.Value);
            Assert.True(store.WindowTopmost.Value);
            Assert.Equal("acrylic", prefs.GetString("awadock.window.style.v1", string.Empty));
            Assert.Equal("tr", prefs.GetString("awadock.window.corner.v1", string.Empty));
            Assert.True(prefs.GetBool("awadock.window.topmost.v1", false));

            var rebuilt = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 600_000 };
            try
            {
                rebuilt.AttachPreferences(prefs, new DemoHostServices("Headless"));
                Assert.Equal(AppStore.WindowStyleAcrylic, rebuilt.WindowStyle.Value);
                Assert.Equal(AppStore.WindowCornerTopRight, rebuilt.WindowCorner.Value);
                Assert.True(rebuilt.WindowTopmost.Value);

                // 非法偏好值归一化到默认。
                prefs.SetString("awadock.window.style.v1", "bogus");
                prefs.SetString("awadock.window.corner.v1", "nope");
                var normalized = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 600_000 };
                try
                {
                    normalized.AttachPreferences(prefs, new DemoHostServices("Headless"));
                    Assert.Equal(AppStore.WindowStyleMica, normalized.WindowStyle.Value);
                    Assert.Equal(AppStore.WindowCornerNone, normalized.WindowCorner.Value);
                }
                finally { normalized.Dispose(); }

                rebuilt.ResetInterfacePreferences();
                Assert.Equal(AppStore.WindowStyleMica, rebuilt.WindowStyle.Value);
                Assert.Equal(AppStore.WindowCornerNone, rebuilt.WindowCorner.Value);
                Assert.False(rebuilt.WindowTopmost.Value);
                Assert.Equal("mica", prefs.GetString("awadock.window.style.v1", string.Empty));
                Assert.Equal("none", prefs.GetString("awadock.window.corner.v1", string.Empty));
                Assert.False(prefs.GetBool("awadock.window.topmost.v1", true));
            }
            finally { rebuilt.Dispose(); }
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void Controller_AppliesStyleThemeTopmostCorner_AndFallsBackToSolid()
    {
        var host = new FakeWindowShellHost();
        host.WorkAreas = new[] { new WindowShellRect(-1920, 0, 1920, 1040) };
        host.Bounds = new WindowShellRect(-1800, 100, 1400, 840);
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 600_000 };
        store.AttachPreferences(null, new DemoHostServices("Headless"));
        using var controller = new WindowShellController(store, host);
        controller.Attach();
        try
        {
            Assert.Equal(WindowShellBackdrop.Mica, host.LastBackdrop);
            Assert.True(store.WindowGlassActive.Value);
            Assert.Equal(false, host.LastTheme);
            Assert.Equal(false, host.LastTopmost);

            store.SetWindowStyle("acrylic");
            Assert.Equal(WindowShellBackdrop.Acrylic, host.LastBackdrop);
            Assert.True(store.WindowGlassActive.Value);

            store.SetWindowStyle("solid");
            Assert.Equal(WindowShellBackdrop.None, host.LastBackdrop);
            Assert.False(store.WindowGlassActive.Value);

            host.SupportsBackdrop = false;
            store.SetWindowStyle("mica");
            Assert.False(store.WindowGlassActive.Value);
            Assert.Equal(WindowShellBackdrop.None, host.LastBackdrop);

            // 负坐标多显示器：右下角 = (-1400, 200)，尺寸保持。
            store.SetWindowCorner("br");
            Assert.Equal(new WindowShellRect(-1400, 200, 1400, 840), host.LastBoundsSet);

            store.SetWindowTopmost(true);
            Assert.True(host.LastTopmost);

            store.ToggleTheme();
            Assert.True(store.Dark.Value);
            Assert.True(host.LastTheme);

            store.SetDark(false);
            Assert.False(store.Dark.Value);
            Assert.False(host.LastTheme);

            store.SetWindowCorner("none");
            Assert.Equal(AppStore.WindowCornerNone, store.WindowCorner.Value);

            // 托盘复用入口：Store 窗口动作转发到 controller -> host。
            store.MinimizeMainWindow();
            store.ToggleMaximizeMainWindow();
            store.CloseMainWindow();
            store.ActivateMainWindow();
            store.ShowMainWindow();
            Assert.Equal(1, host.MinimizeCount);
            Assert.Equal(1, host.ToggleMaximizeCount);
            Assert.Equal(1, host.CloseCount);
            Assert.Equal(1, host.ActivateCount);
            Assert.Equal(1, host.ShowMainWindowCount);
        }
        finally
        {
            controller.Dispose();
            store.Dispose();
        }
    }

    [Fact]
    public void Controller_RestoresSavedCornerAndTopmost_OnStartup()
    {
        var prefs = new MemoryPreferencesStore();
        prefs.SetString("awadock.window.style.v1", "solid");
        prefs.SetString("awadock.window.corner.v1", "tl");
        prefs.SetBool("awadock.window.topmost.v1", true);
        var host = new FakeWindowShellHost();
        host.WorkAreas = new[] { new WindowShellRect(0, 0, 1920, 1040) };
        host.Bounds = new WindowShellRect(80, 90, 1400, 840);
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 600_000 };
        store.AttachPreferences(prefs, new DemoHostServices("Headless"));
        using var controller = new WindowShellController(store, host);
        controller.Attach();
        try
        {
            Assert.Equal(WindowShellBackdrop.None, host.LastBackdrop);
            Assert.True(host.LastTopmost);
            Assert.Equal(new WindowShellRect(0, 0, 1400, 840), host.LastBoundsSet);
        }
        finally
        {
            controller.Dispose();
            store.Dispose();
        }
    }

    // ---------------------------------------------------------------- UI

    [Fact]
    public void TitlebarWindowButtons_CallFakeShell_ForMinimizeMaximizeClose()
    {
        var (root, store, host) = Mount();
        try
        {
            var caption = One(root, "window-controls");
            Assert.Single(ByClass(caption, "win-btn-min"));
            Assert.Single(ByClass(caption, "win-btn-max"));
            Assert.Single(ByClass(caption, "win-btn-close"));

            Assert.True(Click(root, ByClass(caption, "win-btn-min")[0]));
            Assert.Equal(1, host.MinimizeCount);
            Assert.True(Click(root, ByClass(caption, "win-btn-max")[0]));
            Assert.Equal(1, host.ToggleMaximizeCount);
            Assert.True(store.WindowMaximized.Value);
            Assert.True(Click(root, ByClass(caption, "win-btn-close")[0]));
            Assert.Equal(1, host.CloseCount);

            // 置顶 / 停靠 / 样式偏好变化不需要真实窗口即可更新 state。
            store.SetWindowTopmost(true);
            Assert.True(store.WindowTopmost.Value);
            Assert.True(host.LastTopmost);
            store.SetWindowCorner("bl");
            Assert.Equal(AppStore.WindowCornerBottomLeft, store.WindowCorner.Value);
            Assert.NotNull(host.LastBoundsSet);
            store.SetWindowStyle("solid");
            Assert.Equal(WindowShellBackdrop.None, host.LastBackdrop);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void TitlebarDrag_OnlyOnBlankArea_DoubleClickTogglesMaximize_AndResizeEdgesWork()
    {
        var (root, store, host) = Mount();
        try
        {
            var grow = One(root, "titlebar-grow");
            var (gx, gy) = Center(grow);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, gx, gy, PointerButtons.Left, PointerButtons.Left));
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, gx, gy, PointerButtons.Left, PointerButtons.None));
            Frames(root, 3);
            Assert.Equal(1, host.DragMoveCount);

            // 双击标题栏空白：最大化 / 还原切换。
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, gx, gy, PointerButtons.Left, PointerButtons.Left));
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, gx, gy, PointerButtons.Left, PointerButtons.None));
            Frames(root, 3);
            Assert.Equal(1, host.ToggleMaximizeCount);

            // 点击标题栏内的可交互按钮不会触发拖拽。
            int dragBefore = host.DragMoveCount;
            var dockBtn = One(root, "window-dock-btn");
            var (bx, by) = Center(dockBtn);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, bx, by, PointerButtons.Left, PointerButtons.Left));
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, bx, by, PointerButtons.Left, PointerButtons.None));
            Frames(root, 3);
            Assert.Equal(dragBefore, host.DragMoveCount);

            // 还原后（最大化状态不缩放），右下角命中区域触发 SouthEast（坐标命中，不依赖 DOM 绝对定位）。
            store.ToggleMaximizeMainWindow();
            Frames(root, 3);
            Assert.False(store.WindowMaximized.Value);
            var rootBox = One(root, "dock-root").GetBoundingClientRect();
            float ex = (float)(rootBox.Left + rootBox.Width - 2);
            float ey = (float)(rootBox.Top + rootBox.Height - 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, ex, ey, PointerButtons.Left, PointerButtons.Left));
            Frames(root, 2);
            Assert.Contains(WindowShellResizeEdge.SouthEast, host.ResizeEdges);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void DockPopover_SelectsCorner_TogglesTopmost_AndUndocks()
    {
        var (root, store, host) = Mount();
        try
        {
            Assert.Empty(ByClass(root, "window-dock-pop"));
            Assert.True(Click(root, One(root, "window-dock-btn")));
            Assert.Single(ByClass(root, "window-dock-pop"));
            Assert.Equal(4, ByClass(root, "window-corner-btn").Count);

            var tl = ByClass(root, "window-corner-btn").Single(e => e.Classes.Contains("corner-tl"));
            Assert.True(Click(root, tl));
            Assert.Equal(AppStore.WindowCornerTopLeft, store.WindowCorner.Value);
            Assert.Equal(new WindowShellRect(0, 0, 1400, 840), host.LastBoundsSet);
            Assert.Empty(ByClass(root, "window-dock-pop"));

            Assert.True(Click(root, One(root, "window-dock-btn")));
            var topmost = One(root, "window-topmost-row");
            Assert.True(Click(root, topmost));
            Assert.True(store.WindowTopmost.Value);
            Assert.True(host.LastTopmost);

            Assert.True(Click(root, One(root, "window-undock-btn")));
            Assert.Equal(AppStore.WindowCornerNone, store.WindowCorner.Value);
            Assert.Empty(ByClass(root, "window-dock-pop"));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void SettingsWindowStyleCards_SelectApplyPersist_AndSearchFindsThem()
    {
        var prefs = new MemoryPreferencesStore();
        var (root, store, host) = Mount(prefs);
        try
        {
            store.OpenDialog("settings");
            Frames(root, 4);
            var cards = ByClass(root, "window-style-card");
            Assert.Equal(3, cards.Count);
            Assert.Contains(cards, c => c.Classes.Contains("is-on") && TreeText(c).Contains("云母玻璃"));

            var acrylic = cards[1];
            Assert.True(Click(root, acrylic));
            Assert.Equal(AppStore.WindowStyleAcrylic, store.WindowStyle.Value);
            Assert.Equal("acrylic", prefs.GetString(AppStore.PrefWindowStyle, string.Empty));
            Assert.Equal(WindowShellBackdrop.Acrylic, host.LastBackdrop);
            Assert.Contains("window-glass", ByClass(root, "dock-root").Single().Classes);
            Assert.Contains("win-style-acrylic", ByClass(root, "dock-root").Single().Classes);
            Assert.Contains(ByClass(root, "window-style-card"), c => c.Classes.Contains("is-on") && TreeText(c).Contains("亚克力"));

            var solid = ByClass(root, "window-style-card")[2];
            Assert.True(Click(root, solid));
            Assert.Equal(AppStore.WindowStyleSolid, store.WindowStyle.Value);
            Assert.Equal(WindowShellBackdrop.None, host.LastBackdrop);
            Assert.DoesNotContain("window-glass", ByClass(root, "dock-root").Single().Classes);

            // 设置搜索：mica / 窗口 命中三张窗口样式卡片；主题关键词仍只命中两个主题条目。
            store.SetSettingsSearchQuery("mica");
            var hits = store.FilteredSettingsEntries();
            Assert.Contains(hits, h => h.Key == "appearance.window.style.mica");
            Assert.True(store.SettingsTabMatchCount("appearance") >= 1);
            store.SetSettingsSearchQuery("窗口");
            Assert.True(store.SettingsTabMatchCount("appearance") >= 3);
            store.SetSettingsSearchQuery("主题");
            var themeHits = store.FilteredSettingsEntries();
            Assert.Contains(themeHits, h => h.Key == "appearance.theme.light");
            Assert.Contains(themeHits, h => h.Key == "appearance.theme.dark");
            Assert.DoesNotContain(themeHits, h => h.Key.StartsWith("appearance.window.style", StringComparison.Ordinal));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void WindowStyleCard_UnsupportedBackdrop_FallsBackToSolidWithoutCrash()
    {
        var (root, store, host) = Mount(configureHost: h => h.SupportsBackdrop = false);
        try
        {
            // 默认 mica 不支持 -> 回退 solid，不显示 glass class。
            Assert.False(store.WindowGlassActive.Value);
            Assert.Equal(WindowShellBackdrop.None, host.LastBackdrop);

            store.OpenDialog("settings");
            Frames(root, 4);
            var mica = ByClass(root, "window-style-card").Single(c => TreeText(c).Contains("云母玻璃"));
            Assert.True(Click(root, mica));
            Assert.Equal(AppStore.WindowStyleMica, store.WindowStyle.Value);
            Assert.False(store.WindowGlassActive.Value);
            Assert.Equal(WindowShellBackdrop.None, host.LastBackdrop);
            Assert.DoesNotContain("window-glass", ByClass(root, "dock-root").Single().Classes);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void PaletteCommands_DockTopmostAndStyle_AreRegisteredLocalizedAndExecutable()
    {
        var (root, store, host) = Mount();
        try
        {
            string[] ids =
            {
                "window.corner.tl", "window.corner.tr", "window.corner.bl", "window.corner.br",
                "window.corner.clear", "window.topmost",
                "window.style.mica", "window.style.acrylic", "window.style.solid",
            };
            var all = store.PaletteCommands().Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
            foreach (string id in ids)
            {
                Assert.Contains(id, all);
                Assert.True(Localization.HasKey("palette.cmd." + id + ".title", Localization.ZhCn), id);
                Assert.True(Localization.HasKey("palette.cmd." + id + ".title", Localization.EnUs), id);
                Assert.True(Localization.HasKey("palette.cmd." + id + ".hint", Localization.ZhCn), id);
                Assert.True(Localization.HasKey("palette.cmd." + id + ".hint", Localization.EnUs), id);
            }

            Assert.True(store.ExecutePaletteCommand("window.corner.br"));
            Assert.Equal(AppStore.WindowCornerBottomRight, store.WindowCorner.Value);
            Assert.NotNull(host.LastBoundsSet);

            Assert.True(store.ExecutePaletteCommand("window.topmost"));
            Assert.True(store.WindowTopmost.Value);
            Assert.True(host.LastTopmost);

            Assert.True(store.ExecutePaletteCommand("window.style.acrylic"));
            Assert.Equal(AppStore.WindowStyleAcrylic, store.WindowStyle.Value);
            Assert.Equal(WindowShellBackdrop.Acrylic, host.LastBackdrop);

            Assert.True(store.ExecutePaletteCommand("window.style.solid"));
            Assert.Equal(AppStore.WindowStyleSolid, store.WindowStyle.Value);
            Assert.True(store.ExecutePaletteCommand("window.corner.clear"));
            Assert.Equal(AppStore.WindowCornerNone, store.WindowCorner.Value);

            store.SetLanguage(Localization.EnUs);
            var cmd = store.PaletteCommands().Single(c => c.Id == "window.topmost");
            Assert.Contains("Always on top", store.LocalizeCommandTitle(cmd));
            Assert.Equal("Window", store.LocalizeCommandGroup(cmd));
        }
        finally { store.Dispose(); }
    }
}
