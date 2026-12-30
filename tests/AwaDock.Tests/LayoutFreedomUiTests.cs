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

/// <summary>v2.8 布局自由度 UI：面板手柄拖拽/键盘/取消/重置、专注模式与紧凑密度。</summary>
public sealed class LayoutFreedomUiTests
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

    static Element RootDock(UIRoot root)
    {
        if (root.RootElement.Classes.Contains("dock-root")) return root.RootElement;
        var matches = ByClass(root, "dock-root");
        return matches.Count == 1 ? matches[0] : root.RootElement;
    }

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

    static void PressKey(UIRoot root, PhysicalKey key, KeyModifiers modifiers, string logical)
    {
        var ev = new RawKeyEvent(RawKeyEventType.Down, key, modifiers, false, 0, TimeSpan.Zero, logical);
        root.Input.DispatchKey(in ev, logical);
        Frames(root, 3);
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

    static void Drag(UIRoot root, Element handle, float dx, float dy, bool release = true)
    {
        var (x, y) = Center(handle);
        root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, x, y, PointerButtons.Left, PointerButtons.Left));
        Frames(root, 2);
        root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, x + dx, y + dy, PointerButtons.None, PointerButtons.Left));
        Frames(root, 2);
        if (release)
        {
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, x + dx, y + dy, PointerButtons.Left, PointerButtons.None));
            Frames(root, 3);
        }
    }

    static void DoubleClick(UIRoot root, Element handle)
    {
        var (x, y) = Center(handle);
        root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, x, y, PointerButtons.Left, PointerButtons.Left));
        root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, x, y, PointerButtons.Left, PointerButtons.None));
        Frames(root, 2);
        root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, x, y, PointerButtons.Left, PointerButtons.Left));
        root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, x, y, PointerButtons.Left, PointerButtons.None));
        Frames(root, 3);
    }

    [Fact]
    public void Resizers_RenderOnlyWhenPanelVisible_WithAccessibilityAttributes()
    {
        var (root, store) = Mount();
        try
        {
            var sidebarResizer = One(root, "sidebar-resizer");
            var rightResizer = One(root, "right-resizer");
            Assert.Contains("panel-resizer", sidebarResizer.Classes);
            Assert.Equal("separator", sidebarResizer.GetAttribute("role"));
            Assert.Equal("vertical", sidebarResizer.GetAttribute("aria-orientation"));
            Assert.Equal("0", sidebarResizer.GetAttribute("tabindex"));
            Assert.False(string.IsNullOrWhiteSpace(sidebarResizer.AriaLabel));
            Assert.False(string.IsNullOrWhiteSpace(sidebarResizer.GetAttribute("title")));
            Assert.Equal("vertical", rightResizer.GetAttribute("aria-orientation"));
            Assert.Empty(ByClass(root, "bottom-resizer"));

            store.ToggleBottom();
            Frames(root);
            var bottomResizer = One(root, "bottom-resizer");
            Assert.Equal("horizontal", bottomResizer.GetAttribute("aria-orientation"));

            // 隐藏面板时不渲染手柄。
            store.ToggleSidebar();
            store.ToggleRight();
            store.ToggleBottom();
            Frames(root, 4);
            Assert.Empty(ByClass(root, "sidebar-resizer"));
            Assert.Empty(ByClass(root, "right-resizer"));
            Assert.Empty(ByClass(root, "bottom-resizer"));

            // 重新显示沿用之前的尺寸。
            store.SetSidebarWidth(330);
            store.ToggleSidebar();
            Frames(root, 4);
            Assert.Single(ByClass(root, "sidebar-resizer"));
            Assert.Equal(330, store.SidebarWidth.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void SidebarResizer_Drag_UpdatesLive_Clamps_Persists_AndDoubleClickResets()
    {
        var prefs = new MemoryPreferencesStore();
        var (root, store) = Mount(prefs);
        try
        {
            var handle = One(root, "sidebar-resizer");
            var (hx, hy) = Center(handle);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, hx, hy, PointerButtons.Left, PointerButtons.Left));
            Frames(root, 2);
            Assert.Contains("is-resizing", One(root, "sidebar-resizer").Classes);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, hx + 80, hy, PointerButtons.None, PointerButtons.Left));
            Frames(root, 2);

            // 拖动过程中不写偏好，只更新实时样式；松手后再保存。
            Assert.Equal(272, store.SidebarWidth.Value);
            Assert.NotEqual("352", prefs.GetString(AppStore.PrefSidebarWidth, string.Empty));
            var rootEl = RootDock(root);
            Assert.Contains("352px", rootEl.InlineStyle + " " + rootEl.GetStyleOverride("--sidebar-width"));
            Assert.Contains("352px", One(root, "sidebar").InlineStyle);

            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, hx + 80, hy, PointerButtons.Left, PointerButtons.None));
            Frames(root, 3);
            Assert.Equal(352, store.SidebarWidth.Value);
            Assert.Equal("352", prefs.GetString(AppStore.PrefSidebarWidth, string.Empty));
            Assert.DoesNotContain("is-resizing", One(root, "sidebar-resizer").Classes);
            Assert.Contains("--sidebar-width:352px", RootDock(root).InlineStyle);
            Assert.Equal(352, One(root, "sidebar").GetBoundingClientRect().Width, 1);

            // 越界 clamp（最左 220 / 最右 420）。
            Drag(root, One(root, "sidebar-resizer"), -1000, 0);
            Assert.Equal(AppStore.MinSidebarWidth, store.SidebarWidth.Value);
            Drag(root, One(root, "sidebar-resizer"), 1000, 0);
            Assert.Equal(AppStore.MaxSidebarWidth, store.SidebarWidth.Value);

            // 双击恢复默认 272。
            DoubleClick(root, One(root, "sidebar-resizer"));
            Assert.Equal(AppStore.DefaultSidebarWidth, store.SidebarWidth.Value);
            Assert.Equal("272", prefs.GetString(AppStore.PrefSidebarWidth, string.Empty));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void RightAndBottomResizers_Drag_Clamp_AndPersist()
    {
        var prefs = new MemoryPreferencesStore();
        var (root, store) = Mount(prefs);
        try
        {
            // 右侧工具面板：向左拖变宽，向右拖变窄。
            Drag(root, One(root, "right-resizer"), -90, 0);
            Assert.Equal(438, store.RightDockWidth.Value);
            Assert.Equal("438", prefs.GetString(AppStore.PrefRightDockWidth, string.Empty));
            Drag(root, One(root, "right-resizer"), -1000, 0);
            Assert.Equal(AppStore.MaxRightDockWidth, store.RightDockWidth.Value);
            Drag(root, One(root, "right-resizer"), 1000, 0);
            Assert.Equal(AppStore.MinRightDockWidth, store.RightDockWidth.Value);
            DoubleClick(root, One(root, "right-resizer"));
            Assert.Equal(AppStore.DefaultRightDockWidth, store.RightDockWidth.Value);

            // 底部终端：向上拖变高，向下拖变矮。
            store.ToggleBottom();
            Frames(root, 4);
            Drag(root, One(root, "bottom-resizer"), 0, -60);
            Assert.Equal(296, store.BottomDockHeight.Value);
            Assert.Equal("296", prefs.GetString(AppStore.PrefBottomDockHeight, string.Empty));
            Assert.Equal(296, One(root, "bottom-dock").GetBoundingClientRect().Height, 1);
            Drag(root, One(root, "bottom-resizer"), 0, -1000);
            Assert.Equal(AppStore.MaxBottomDockHeight, store.BottomDockHeight.Value);
            Drag(root, One(root, "bottom-resizer"), 0, 1000);
            Assert.Equal(AppStore.MinBottomDockHeight, store.BottomDockHeight.Value);
            DoubleClick(root, One(root, "bottom-resizer"));
            Assert.Equal(AppStore.DefaultBottomDockHeight, store.BottomDockHeight.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void Resizer_EscAndPointerCancel_RestorePreviousSize_WithoutPersisting()
    {
        var prefs = new MemoryPreferencesStore();
        var (root, store) = Mount(prefs);
        try
        {
            var handle = One(root, "sidebar-resizer");
            var (hx, hy) = Center(handle);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, hx, hy, PointerButtons.Left, PointerButtons.Left));
            Frames(root, 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, hx + 70, hy, PointerButtons.None, PointerButtons.Left));
            Frames(root, 2);
            Assert.Contains("342px", One(root, "sidebar").InlineStyle);

            PressKey(root, PhysicalKey.Escape, KeyModifiers.None, "Escape");
            Assert.Equal(272, store.SidebarWidth.Value);
            Assert.NotEqual("342", prefs.GetString(AppStore.PrefSidebarWidth, string.Empty));
            Assert.DoesNotContain("is-resizing", One(root, "sidebar-resizer").Classes);
            Assert.Equal(272, One(root, "sidebar").GetBoundingClientRect().Width, 1);

            // pointercancel 同样取消并还原。
            handle = One(root, "sidebar-resizer");
            (hx, hy) = Center(handle);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, hx, hy, PointerButtons.Left, PointerButtons.Left));
            Frames(root, 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, hx - 40, hy, PointerButtons.None, PointerButtons.Left));
            Frames(root, 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Cancel, hx - 40, hy, PointerButtons.None, PointerButtons.None));
            Frames(root, 3);
            Assert.Equal(272, store.SidebarWidth.Value);
            Assert.DoesNotContain("is-resizing", One(root, "sidebar-resizer").Classes);
            Assert.Equal(272, One(root, "sidebar").GetBoundingClientRect().Width, 1);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void Resizer_Keyboard_ArrowsShiftHome_UpdateAndPersist()
    {
        var prefs = new MemoryPreferencesStore();
        var (root, store) = Mount(prefs);
        try
        {
            var handle = One(root, "sidebar-resizer");
            Assert.True(handle.Focus());
            Frames(root, 2);
            PressKey(root, PhysicalKey.ArrowRight, KeyModifiers.None, "ArrowRight");
            Assert.Equal(284, store.SidebarWidth.Value);
            Assert.Equal("284", prefs.GetString(AppStore.PrefSidebarWidth, string.Empty));
            PressKey(root, PhysicalKey.ArrowLeft, KeyModifiers.Shift, "ArrowLeft");
            Assert.Equal(248, store.SidebarWidth.Value);
            PressKey(root, PhysicalKey.Home, KeyModifiers.None, "Home");
            Assert.Equal(AppStore.DefaultSidebarWidth, store.SidebarWidth.Value);

            var right = One(root, "right-resizer");
            Assert.True(right.Focus());
            Frames(root, 2);
            PressKey(root, PhysicalKey.ArrowLeft, KeyModifiers.None, "ArrowLeft");
            Assert.Equal(360, store.RightDockWidth.Value);
            PressKey(root, PhysicalKey.ArrowRight, KeyModifiers.None, "ArrowRight");
            Assert.Equal(348, store.RightDockWidth.Value);

            store.ToggleBottom();
            Frames(root, 4);
            Assert.True(One(root, "bottom-resizer").Focus());
            Frames(root, 2);
            PressKey(root, PhysicalKey.ArrowUp, KeyModifiers.None, "ArrowUp");
            Assert.Equal(248, store.BottomDockHeight.Value);
            PressKey(root, PhysicalKey.ArrowDown, KeyModifiers.Shift, "ArrowDown");
            Assert.Equal(212, store.BottomDockHeight.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void FocusMode_HidesPeripheralPanels_PreservesState_RestoresOnExit()
    {
        var (root, store) = Mount();
        try
        {
            store.SetToolPanel("git");
            store.ToggleBottom();
            Frames(root, 3);
            Assert.NotEmpty(ByClass(root, "sidebar"));
            Assert.NotEmpty(ByClass(root, "right-dock"));
            Assert.NotEmpty(ByClass(root, "right-rail"));
            Assert.NotEmpty(ByClass(root, "bottom-dock"));
            Assert.Equal("git", store.RightTool.Value);

            string dockBefore = DockJson.Serialize(store.Dock.Value);
            Assert.True(Click(root, One(root, "focus-toggle")));
            Assert.True(store.FocusMode.Value);
            Assert.Contains("is-on", One(root, "focus-toggle").Classes);
            Assert.Empty(ByClass(root, "sidebar"));
            Assert.Empty(ByClass(root, "right-dock"));
            Assert.Empty(ByClass(root, "right-rail"));
            Assert.Empty(ByClass(root, "bottom-dock"));
            Assert.Empty(ByClass(root, "sidebar-resizer"));
            Assert.Empty(ByClass(root, "right-resizer"));
            Assert.Empty(ByClass(root, "bottom-resizer"));
            Assert.NotEmpty(ByClass(root, "titlebar"));
            Assert.NotEmpty(ByClass(root, "statusbar"));
            Assert.NotEmpty(ByClass(root, "stage"));

            // 底层状态与布局不变。
            Assert.True(store.SidebarOpen.Value);
            Assert.True(store.RightOpen.Value);
            Assert.Equal("git", store.RightTool.Value);
            Assert.True(store.BottomOpen.Value);
            Assert.Equal(dockBefore, DockJson.Serialize(store.Dock.Value));

            var pill = One(root, "focus-exit-pill");
            Assert.Contains("退出专注模式", pill.TextContent);
            Assert.True(Click(root, pill));
            Assert.False(store.FocusMode.Value);
            Assert.NotEmpty(ByClass(root, "sidebar"));
            Assert.NotEmpty(ByClass(root, "right-dock"));
            Assert.NotEmpty(ByClass(root, "right-rail"));
            Assert.NotEmpty(ByClass(root, "bottom-dock"));
            Assert.Equal("git", store.RightTool.Value);
            Assert.DoesNotContain("is-on", One(root, "focus-toggle").Classes);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void FocusMode_PaletteCommand_EscPriority_AndTextInputGuard()
    {
        var (root, store) = Mount();
        try
        {
            // 通过命令面板进入专注模式。
            store.OpenPalette(PaletteMode.Commands);
            Frames(root, 3);
            store.SetPaletteQuery("专注");
            Frames(root, 2);
            Assert.True(Click(root, One(root, "cmd-view-focus")));
            Assert.False(store.PaletteOpen.Value);
            Assert.True(store.FocusMode.Value);
            Assert.Empty(ByClass(root, "sidebar"));
            root.FocusManager.ClearFocus();
            Frames(root, 2);

            // palette 打开时 Esc 优先关闭 palette，不退出专注。
            store.OpenPalette(PaletteMode.Commands);
            Frames(root, 3);
            PressKey(root, PhysicalKey.Escape, KeyModifiers.None, "Escape");
            Assert.False(store.PaletteOpen.Value);
            Assert.True(store.FocusMode.Value);

            // 设置弹窗打开时 Esc 不退出专注。
            root.FocusManager.ClearFocus();
            store.OpenDialog("settings");
            Frames(root, 3);
            PressKey(root, PhysicalKey.Escape, KeyModifiers.None, "Escape");
            Assert.Equal("settings", store.Dialog.Value);
            Assert.True(store.FocusMode.Value);
            store.CloseDialog();
            Frames(root, 3);

            // 输入框聚焦时 Esc 不抢（避免编辑文本时误退出）。
            root.FocusManager.ClearFocus();
            Frames(root, 2);
            var textarea = ByClass(root.RootElement, "composer-text").OfType<InputElement>().First();
            Assert.True(textarea.Focus());
            Frames(root, 2);
            PressKey(root, PhysicalKey.Escape, KeyModifiers.None, "Escape");
            Assert.True(store.FocusMode.Value);

            // 无弹窗 / 输入框未聚焦时 Esc 退出专注模式。
            root.FocusManager.ClearFocus();
            Frames(root, 2);
            PressKey(root, PhysicalKey.Escape, KeyModifiers.None, "Escape");
            Assert.False(store.FocusMode.Value);
            Assert.NotEmpty(ByClass(root, "sidebar"));
            Assert.NotEmpty(ByClass(root, "right-dock"));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void CompactMode_SettingsToggle_PersistsAcrossRebuild_AndPaletteCommandWorks()
    {
        var prefs = new MemoryPreferencesStore();
        var (root, store) = Mount(prefs);
        try
        {
            store.OpenDialog("settings");
            Frames(root, 4);
            Assert.Single(ByClass(root, "settings-density"));
            var rootEl = RootDock(root);
            Assert.DoesNotContain("is-compact", rootEl.Classes);
            double titleBefore = One(root, "titlebar").GetBoundingClientRect().Height;
            double statusBefore = One(root, "statusbar").GetBoundingClientRect().Height;

            Assert.True(Click(root, One(root, "density-option-compact")));
            Assert.True(store.CompactMode.Value);
            Assert.Contains("is-compact", RootDock(root).Classes);
            Assert.Contains("is-on", One(root, "density-option-compact").Classes);
            Assert.True(prefs.GetBool(AppStore.PrefCompact, false));
            Assert.True(One(root, "titlebar").GetBoundingClientRect().Height < titleBefore);
            Assert.True(One(root, "statusbar").GetBoundingClientRect().Height < statusBefore);

            // 切回标准密度移除紧凑类。
            Assert.True(Click(root, One(root, "density-option-standard")));
            Assert.False(store.CompactMode.Value);
            Assert.DoesNotContain("is-compact", RootDock(root).Classes);
            Assert.False(prefs.GetBool(AppStore.PrefCompact, true));
            Assert.True(Click(root, One(root, "density-option-compact")));
            Assert.True(store.CompactMode.Value);
            Assert.Contains("is-compact", RootDock(root).Classes);

            // 设置搜索命中密度项。
            store.SetSettingsSearchQuery("紧凑");
            Frames(root, 2);
            Assert.NotEmpty(ByClass(root, "settings-search-result"));
            Assert.Contains(store.FilteredSettingsEntries(), e => e.Key == "appearance.density.compact");
            store.ClearSettingsSearch();
            store.CloseDialog();
            Frames(root, 3);

            // 命令面板切换关闭。
            Assert.True(store.ExecutePaletteCommand("view.compact"));
            Frames(root, 3);
            Assert.False(store.CompactMode.Value);
            Assert.DoesNotContain("is-compact", RootDock(root).Classes);

            // 再次开启，验证重建 Store / 根节点保持紧凑类。
            store.SetCompactMode(true);
            Frames(root, 3);
            Assert.Contains("is-compact", RootDock(root).Classes);
        }
        finally { store.Dispose(); }

        var (root2, store2) = Mount(prefs);
        try
        {
            Assert.True(store2.CompactMode.Value);
            Assert.Contains("is-compact", RootDock(root2).Classes);
        }
        finally { store2.Dispose(); }
    }
}
