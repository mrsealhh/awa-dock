using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using AwaDock.Components;
using AwaDock.Core;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwaDock.Pages;

public partial class MainView
{
    public AppStore Store { get; set; } = null!;

    readonly Ref<Element> _stageRef = new();
    readonly Ref<Element> _sessionDragGhostRef = new();
    readonly Ref<Element> _rootRef = new();
    readonly Ref<Element> _sidebarRef = new();
    readonly Ref<Element> _rightDockRef = new();
    readonly Ref<Element> _bottomDockRef = new();
    readonly State<DragGuide?> _dragGuide = new((DragGuide?)null);
    readonly State<string> _settingsTab = new("appearance");
    readonly State<bool> _settingsResetConfirm = new(false);
    readonly State<string> _activeSplitterKey = new(string.Empty);
    readonly State<string> _splitDragAxis = new(string.Empty);
    readonly State<string> _activePanelResize = new(string.Empty);
    readonly State<bool> _windowDockMenuOpen = new(false);

    // v3.0 自定义窗口外壳：可注入 fake（Headless 测试 / 第二阶段托盘），默认使用真实 UIHost.Window。
    public IWindowShellHost? WindowShellHost { get; set; }
    WindowShellController? _windowShell;
    IWindowShellHost? _windowShellHostRef;
    IDisposable? _ownedWindowShellHost;
    long _lastTitlebarClickTick;
    double _lastTitlebarClickX, _lastTitlebarClickY;
    static ImageSource? _brandLogoSource;
    static bool _brandLogoLoaded;

    static readonly (string Key, string LabelKey, string Icon)[] SettingsTabDefs =
    [
        ("appearance", "settings.tab.appearance", "sparkles"),
        ("workspace", "settings.tab.workspace", "folder-open"),
        ("profiles", "settings.tab.profiles", "dock"),
        ("update", "settings.tab.update", "refresh"),
        ("shortcuts", "settings.tab.shortcuts", "command"),
        ("about", "settings.tab.about", "info"),
    ];

    sealed record SettingsTabItem(string Key, string Label, string Icon, int Count);

    IReadOnlyList<SettingsTabItem> SettingsTabs()
    {
        bool searching = Store.HasSettingsSearch;
        return SettingsTabDefs
            .Select(t => new SettingsTabItem(t.Key, T(t.LabelKey), t.Icon, searching ? Store.SettingsTabMatchCount(t.Key) : 0))
            .ToList();
    }

    string SettingsTabClass(string key) => "settings-tab" + (_settingsTab.Value == key ? " is-active" : string.Empty);

    string SettingsPaneClass(string key) =>
        "settings-pane" + (!Store.HasSettingsSearch && _settingsTab.Value == key ? " is-active" : string.Empty);

    void SetSettingsTab(string key)
    {
        if (!SettingsTabDefs.Any(t => t.Key == key)) return;
        _settingsTab.Value = key;
        if (Store.HasSettingsSearch) Store.ClearSettingsSearch();
        if (key != "about") _settingsResetConfirm.Value = false;
    }

    // ---------------------------------------------------------------- v2.7 settings search / reset

    bool SettingsSearchActive() => Store.HasSettingsSearch;

    void OnSettingsSearchInput(InputEvent e) => Store.SetSettingsSearchQuery(e.Value);

    void ClearSettingsSearch() => Store.ClearSettingsSearch();

    string SettingsSearchQueryText() => (Store.SettingsSearchQuery.Value ?? string.Empty).Trim();

    string SettingsSearchMeta()
    {
        if (!Store.HasSettingsSearch) return T("settings.search.hint");
        return Store.FormatT("settings.search.count", Store.FilteredSettingsEntries().Count);
    }

    void OnSettingsSearchKey(KeyEvent e)
    {
        if (e.IsComposing) return;
        bool isEsc = e.PhysicalKey == PhysicalKey.Escape || e.Key is "Escape" or "Esc";
        bool isEnter = e.PhysicalKey == PhysicalKey.Enter || e.Key == "Enter";
        if (isEsc)
        {
            e.PreventDefault();
            e.StopPropagation();
            Store.ClearSettingsSearch();
            return;
        }
        if (isEnter)
        {
            e.PreventDefault();
            e.StopPropagation();
            ActivateFirstSettingsSearchResult();
        }
    }

    void ActivateFirstSettingsSearchResult()
    {
        if (!Store.HasSettingsSearch) return;
        var results = Store.FilteredSettingsEntries();
        if (results.Count > 0) OpenSettingsSearchEntry(results[0]);
    }

    void OpenSettingsSearchEntry(SettingsSearchEntry entry)
    {
        Store.ClearSettingsSearch();
        _settingsResetConfirm.Value = false;
        SetSettingsTab(entry.TabKey);
    }

    (string Key, string LabelKey, string Icon) SettingsTabDef(string key)
    {
        foreach (var def in SettingsTabDefs)
            if (def.Key == key) return def;
        return ("about", "settings.tab.about", "info");
    }

    string SettingsTabLabelText(string key) => T(SettingsTabDef(key).LabelKey);

    string SettingsTabIconName(string key) => SettingsTabDef(key).Icon;

    void OpenSettingsResetConfirm() => _settingsResetConfirm.Value = true;

    void CancelSettingsResetConfirm() => _settingsResetConfirm.Value = false;

    void ConfirmSettingsReset()
    {
        if (!_settingsResetConfirm.Value) return;
        _settingsResetConfirm.Value = false;
        Store.ResetInterfacePreferences();
    }
    UIRoot? _keyboardRoot;
    UIHost? _hostHook;
    RenderMemoryTrimCoordinator? _renderTrimCoordinator;
    UiHostRenderMemoryTrimHost? _renderTrimHost;

    protected override void OnMount()
    {
        base.OnMount();
        Store.EnsureLocalizationLoaded();
        AttachKeyboard();
        AttachWindowShell();
        Root?.RequestAfterLayout(() => { AttachKeyboard(); AttachWindowShell(); });
    }

    protected override void OnUnmount()
    {
        if (_keyboardRoot is not null)
        {
            try { _keyboardRoot.Input.PreviewKeyDown -= OnGlobalPreviewKeyDown; } catch { }
            _keyboardRoot = null;
        }
        DisposeWindowShell();
        DisposeRenderMemoryTrim();
        if (_hostHook is not null)
        {
            try { _hostHook.WindowActivated -= OnHostWindowActivated; } catch { }
            _hostHook = null;
        }
        if (_sessionDragActive || Store.HasSessionDragCandidate) CancelSessionDrag();
        if (_dockDragActive) CancelDockDrag();
        base.OnUnmount();
    }

    void AttachKeyboard()
    {
        var root = Root;
        if (root is null || ReferenceEquals(root, _keyboardRoot)) return;
        if (_keyboardRoot is not null)
        {
            try { _keyboardRoot.Input.PreviewKeyDown -= OnGlobalPreviewKeyDown; } catch { }
        }
        _keyboardRoot = root;
        root.Input.PreviewKeyDown += OnGlobalPreviewKeyDown;
        try
        {
            var host = root.Host;
            if (host is not null && !ReferenceEquals(host, _hostHook))
            {
                DisposeRenderMemoryTrim();
                if (_hostHook is not null) _hostHook.WindowActivated -= OnHostWindowActivated;
                _hostHook = host;
                _hostHook.WindowActivated += OnHostWindowActivated;
                AttachRenderMemoryTrim(host);
            }
        }
        catch
        {
        }
        AttachWindowShell();
    }

    void AttachWindowShell()
    {
        if (Store is null) return;
        IWindowShellHost? target = WindowShellHost;
        IDisposable? owned = null;
        if (target is null)
        {
            try
            {
                var host = Root?.Host;
                if (host is not null && host.Window is not null)
                {
                    var wrapper = new AwAuiWindowShellHost(host);
                    target = wrapper;
                    owned = wrapper;
                }
            }
            catch
            {
                target = null;
                owned = null;
            }
        }
        target ??= NullWindowShellHost.Instance;
        if (ReferenceEquals(target, _windowShellHostRef) && _windowShell is not null) return;
        DisposeWindowShell();
        _windowShellHostRef = target;
        _ownedWindowShellHost = owned;
        _windowShell = new WindowShellController(Store, target);
        _windowShell.Attach();
    }

    void DisposeWindowShell()
    {
        if (_windowShell is not null)
        {
            try { _windowShell.Dispose(); } catch { }
            _windowShell = null;
        }
        _windowShellHostRef = null;
        if (_ownedWindowShellHost is not null)
        {
            try { _ownedWindowShellHost.Dispose(); } catch { }
            _ownedWindowShellHost = null;
        }
    }

    static ImageSource? BrandLogoSource()
    {
        if (_brandLogoLoaded) return _brandLogoSource;
        _brandLogoLoaded = true;
        try
        {
            byte[]? bytes = AppIconAssets.TryLoadPngBytes();
            if (bytes is { Length: > 0 })
                _brandLogoSource = ImageSource.FromBytes(bytes, AppIconAssets.IconPngResourceName);
        }
        catch
        {
            _brandLogoSource = null;
        }
        return _brandLogoSource;
    }

    void AttachRenderMemoryTrim(UIHost host)
    {
        try
        {
            var trimHost = new UiHostRenderMemoryTrimHost(host);
            var coordinator = new RenderMemoryTrimCoordinator(host, trimHost);
            coordinator.Attach();
            _renderTrimHost = trimHost;
            _renderTrimCoordinator = coordinator;
            Store.AttachRenderMemoryTrimHost(trimHost);
        }
        catch
        {
            DisposeRenderMemoryTrim();
        }
    }

    void DisposeRenderMemoryTrim()
    {
        if (_renderTrimCoordinator is not null)
        {
            try { _renderTrimCoordinator.Dispose(); } catch { }
            _renderTrimCoordinator = null;
        }
        if (_renderTrimHost is not null)
        {
            if (Store is not null)
            {
                try { Store.DetachRenderMemoryTrimHost(_renderTrimHost); } catch { }
            }
            _renderTrimHost = null;
        }
    }

    void OnHostWindowActivated(bool active)
    {
        if (active) return;
        if (_sessionDragActive || Store.HasSessionDragCandidate || Store.SessionDraggingId.Value is not null)
            CancelSessionDrag();
        if (_dockDragActive) CancelDockDrag();
    }

    bool IsTextInputFocused()
    {
        var focused = _keyboardRoot?.FocusManager.FocusedElement ?? Root?.FocusManager.FocusedElement;
        if (focused is null) return false;
        if (focused is InputElement) return true;
        string tag = focused.Tag ?? string.Empty;
        if (string.Equals(tag, "input", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(tag, "textarea", StringComparison.OrdinalIgnoreCase))
            return true;
        string editable = focused.GetAttribute("contenteditable") ?? string.Empty;
        return editable.Length > 0 && !string.Equals(editable, "false", StringComparison.OrdinalIgnoreCase);
    }

    static int DigitFromKey(KeyEvent e)
    {
        int fromPhysical = e.PhysicalKey switch
        {
            PhysicalKey.Digit1 => 1,
            PhysicalKey.Digit2 => 2,
            PhysicalKey.Digit3 => 3,
            PhysicalKey.Digit4 => 4,
            PhysicalKey.Digit5 => 5,
            PhysicalKey.Digit6 => 6,
            PhysicalKey.Digit7 => 7,
            PhysicalKey.Digit8 => 8,
            PhysicalKey.Digit9 => 9,
            _ => 0,
        };
        if (fromPhysical > 0) return fromPhysical;
        string key = e.Key ?? string.Empty;
        if (key.Length == 1 && key[0] >= '1' && key[0] <= '9') return key[0] - '0';
        return 0;
    }

    void OnGlobalPreviewKeyDown(KeyEvent e)
    {
        if (e.IsComposing) return;
        bool primary = (e.Modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        bool shift = (e.Modifiers & KeyModifiers.Shift) != 0;
        bool alt = (e.Modifiers & KeyModifiers.Alt) != 0;
        bool isK = e.PhysicalKey == PhysicalKey.KeyK || string.Equals(e.Key, "k", StringComparison.OrdinalIgnoreCase);
        bool isP = e.PhysicalKey == PhysicalKey.KeyP || string.Equals(e.Key, "p", StringComparison.OrdinalIgnoreCase);
        bool isS = e.PhysicalKey == PhysicalKey.KeyS || string.Equals(e.Key, "s", StringComparison.OrdinalIgnoreCase);
        bool isZ = e.PhysicalKey == PhysicalKey.KeyZ || string.Equals(e.Key, "z", StringComparison.OrdinalIgnoreCase);
        bool isY = e.PhysicalKey == PhysicalKey.KeyY || string.Equals(e.Key, "y", StringComparison.OrdinalIgnoreCase);
        bool isEsc = e.PhysicalKey == PhysicalKey.Escape || e.Key is "Escape" or "Esc";
        bool isF1 = e.PhysicalKey == PhysicalKey.F1 || string.Equals(e.Key, "F1", StringComparison.OrdinalIgnoreCase);
        bool isTab = e.PhysicalKey == PhysicalKey.Tab || string.Equals(e.Key, "Tab", StringComparison.OrdinalIgnoreCase);

        // F1：打开 / 关闭快捷键帮助；其他模态对话框打开时不打断当前对话框。
        if (isF1 && !primary && !alt && !shift)
        {
            if (Store.Dialog.Value == "help")
            {
                e.PreventDefault();
                Store.CloseDialog();
                return;
            }
            if (Store.Dialog.Value is not null) return;
            e.PreventDefault();
            Store.OpenHelpDialog();
            return;
        }

        if (isEsc && _windowDockMenuOpen.Value && Store.Dialog.Value is null)
        {
            e.PreventDefault();
            e.StopPropagation();
            _windowDockMenuOpen.Value = false;
            return;
        }

        // 对话框打开时：Esc 仅关闭帮助中心；设置弹窗搜索激活时 Esc 优先清空搜索且不关闭弹窗
        // （其他对话框沿用各自输入框 / 按钮的既有行为），其余全局快捷键让位给对话框内容，
        // 避免误关其他对话框或叠加面板。
        if (Store.Dialog.Value is not null)
        {
            if (isEsc && Store.Dialog.Value == "help")
            {
                e.PreventDefault();
                Store.CloseDialog();
            }
            else if (isEsc && Store.Dialog.Value == "settings" && Store.HasSettingsSearch)
            {
                e.PreventDefault();
                Store.ClearSettingsSearch();
            }
            return;
        }

        // 舞台窗口键盘切换：Ctrl+Tab / Ctrl+Shift+Tab / Alt+1..9；
        // 命令面板打开或拖拽进行中不抢键，避免破坏面板操作与拖拽状态。
        bool paletteOpen = Store.PaletteOpen.Value;
        bool dragging = _sessionDragActive || Store.HasSessionDragCandidate || Store.SessionDraggingId.Value is not null || _dragMode != DragMode.None;
        if (!paletteOpen && !dragging)
        {
            if (primary && !alt && isTab)
            {
                e.PreventDefault();
                Store.CycleStageWindow(shift ? -1 : 1);
                return;
            }
            if (alt && !primary && !shift)
            {
                int number = DigitFromKey(e);
                if (number > 0)
                {
                    e.PreventDefault();
                    Store.FocusStageWindowAt(number);
                    return;
                }
            }
        }

        if (primary && !alt && !IsTextInputFocused())
        {
            if (isZ)
            {
                e.PreventDefault();
                if (shift) Store.RedoLayout();
                else Store.UndoLayout();
                return;
            }
            if (isY && !shift)
            {
                e.PreventDefault();
                Store.RedoLayout();
                return;
            }
        }

        if (primary && isK && !shift)
        {
            Store.TogglePalette(PaletteMode.Search);
            return;
        }
        if (primary && isP && shift)
        {
            Store.TogglePalette(PaletteMode.Commands);
            return;
        }
        if (primary && isP && !shift)
        {
            Store.TogglePalette(PaletteMode.Files);
            return;
        }
        bool isBacktick = e.PhysicalKey == PhysicalKey.Backquote || e.Key == "`" || e.Key == "~";
        if (primary && isBacktick && !shift)
        {
            e.PreventDefault();
            Store.FocusTerminal();
            return;
        }
        if (primary && isS && shift)
        {
            if (Store.HasDirtyFileTabs && !Store.IsSavingAll.Value && !Store.IsSaving.Value)
            {
                e.PreventDefault();
                _ = Store.SaveAllFilesAsync();
            }
            return;
        }
        if (isEsc)
        {
            if (_sessionDragActive || Store.HasSessionDragCandidate || Store.SessionDraggingId.Value is not null)
            {
                CancelSessionDrag();
                return;
            }
            if (_dragMode != DragMode.None)
            {
                CancelActiveDragByEscape();
                return;
            }
            if (_dockDragActive)
            {
                CancelDockDrag();
                return;
            }
            if (_panelResizeMode != PanelResizeKind.None)
            {
                CancelPanelResize();
                return;
            }
            if (Store.PaletteOpen.Value)
            {
                Store.ClosePalette();
                return;
            }
            if (Store.SessionMenuId.Value is not null)
            {
                Store.CloseSessionMenu();
                return;
            }
            if (Store.ProjectSwitcherOpen.Value)
            {
                Store.CloseProjectSwitcher();
                return;
            }
            if (Store.FocusMode.Value && !IsTextInputFocused())
            {
                e.PreventDefault();
                Store.ExitFocusMode();
                return;
            }
        }
    }

    enum DragMode { None, MoveWindow, ResizeWindow, SplitColumn, SplitRow }

    bool _sessionDragActive;
    string? _sessionDragId;
    long _sessionDragPointerId = -1;
    double _sessionDragX, _sessionDragY;

    DragMode _dragMode = DragMode.None;
    string? _dragId;
    long _dragPointer = -1;
    bool _dragMoved;
    bool _dragFromTile;
    bool _resizeGrip;
    double _stageLeft, _stageTop, _stageWidth, _stageHeight;
    double _startFx, _startFy;
    double _grabFx, _grabFy;
    double _origX, _origY, _origW, _origH;
    double _startSplit;
    string? _dragSplitPath;
    double _splitRectW = 1, _splitRectH = 1;
    RectF _tileRect;
    double _downAbsX, _downAbsY;
    long _lastSplitDownTick;
    string? _lastSplitDownKey;
    double _lastSplitDownAbsX, _lastSplitDownAbsY;
    const double SplitDoubleClickSeconds = 0.5;

    sealed record DragGuide(
        string Kind,
        SnapZone SnapZone,
        string? TargetId,
        string? TargetPath,
        DockDropZone Zone,
        string Style,
        string DropStyle,
        string Label,
        string Glyph,
        string CssClass);

    // ---------------------------------------------------------------- root / chrome helpers

    string T(string key) => Store.T(key);

    string TFormat(string key, params object?[] args) => Store.FormatT(key, args);

    string RootClass() =>
        "dock-root" +
        (Store.Dark.Value ? " dark" : string.Empty) +
        (Store.CompactMode.Value ? " is-compact" : string.Empty) +
        " win-style-" + AppStore.NormalizeWindowStyle(Store.WindowStyle.Value) +
        (Store.WindowGlassActive.Value ? " window-glass" : string.Empty) +
        (Store.WindowMaximized.Value ? " is-maximized" : string.Empty);

    string RootStyle() =>
        "--sidebar-width:" + Px(Store.SidebarWidth.Value) + ";" +
        "--right-dock-width:" + Px(Store.RightDockWidth.Value) + ";" +
        "--bottom-dock-height:" + Px(Store.BottomDockHeight.Value) + ";";

    string FocusToggleClass() => "focus-toggle" + (Store.FocusMode.Value ? " is-on" : string.Empty);

    string SidebarToggleClass() => "sidebar-toggle" + (Store.SidebarOpen.Value ? string.Empty : " is-collapsed");

    string FocusToggleTitle() =>
        Store.FocusMode.Value ? T("titlebar.focus.exit") : T("titlebar.focus.toggle");

    string DensityOptionClass(bool compact)
    {
        bool on = Store.CompactMode.Value == compact;
        return "settings-density-option density-card " +
            (compact ? "density-option-compact" : "density-option-standard") +
            (on ? " is-on" : string.Empty);
    }

    string WindowStyleCardClass(string style) =>
        "window-style-card" +
        (string.Equals(Store.WindowStyle.Value, style, StringComparison.Ordinal) ? " is-on" : string.Empty);

    string WindowDockMenuButtonClass() =>
        "tb-btn window-dock-btn" +
        (_windowDockMenuOpen.Value ? " is-open" : string.Empty) +
        (Store.WindowCorner.Value != AppStore.WindowCornerNone ? " is-docked" : string.Empty);

    string WindowCornerOptionClass(string corner) =>
        "window-corner-btn corner-" + corner +
        (string.Equals(Store.WindowCorner.Value, corner, StringComparison.Ordinal) ? " is-on" : string.Empty);

    string WindowTopmostRowClass() =>
        "window-topmost-row" + (Store.WindowTopmost.Value ? " is-on" : string.Empty);

    string WindowTopmostSwitchClass() =>
        "window-toggle-switch" + (Store.WindowTopmost.Value ? " is-on" : string.Empty);

    void OnTitlebarPointerDown(PointerEvent e)
    {
        if ((e.Button & PointerButtons.Left) == 0) return;
        if (IsTitlebarInteractiveTarget(e.Target)) return;
        if (TryWindowResizeHit(e, out var topEdge))
        {
            e.PreventDefault();
            e.StopPropagation();
            _windowShell?.BeginDragResize(topEdge);
            return;
        }
        long now = Environment.TickCount64;
        bool doubleClick = e.ClickCount >= 2 ||
            (now - _lastTitlebarClickTick <= 500 &&
             Math.Abs(e.Position.X - _lastTitlebarClickX) <= 6 &&
             Math.Abs(e.Position.Y - _lastTitlebarClickY) <= 6);
        if (doubleClick)
        {
            _lastTitlebarClickTick = 0;
            e.PreventDefault();
            Store.ToggleMaximizeMainWindow();
            return;
        }
        _lastTitlebarClickTick = now;
        _lastTitlebarClickX = e.Position.X;
        _lastTitlebarClickY = e.Position.Y;
        if (_windowDockMenuOpen.Value) _windowDockMenuOpen.Value = false;
        e.PreventDefault();
        Store.BeginDragMainWindow();
    }

    bool IsTitlebarInteractiveTarget(Element? target)
    {
        var cur = target;
        while (cur is not null)
        {
            if (cur.Classes.Contains("tb-btn") ||
                cur.Classes.Contains("titlebar-ws") ||
                cur.Classes.Contains("tb-project-recent") ||
                cur.Classes.Contains("layout-group") ||
                cur.Classes.Contains("layout-btn") ||
                cur.Classes.Contains("window-menu-wrap") ||
                cur.Classes.Contains("window-dock-pop") ||
                cur.Classes.Contains("window-controls") ||
                cur.Classes.Contains("win-btn"))
                return true;
            if (cur.Classes.Contains("titlebar")) break;
            cur = cur.Parent;
        }
        return false;
    }

    void OnRootPointerDown(PointerEvent e)
    {
        if ((e.Button & PointerButtons.Left) != 0 &&
            !IsTitlebarInteractiveTarget(e.Target) &&
            !IsWindowResizeExcludedTarget(e.Target) &&
            TryWindowResizeHit(e, out var edge))
        {
            e.PreventDefault();
            e.StopPropagation();
            if (_windowDockMenuOpen.Value) _windowDockMenuOpen.Value = false;
            _windowShell?.BeginDragResize(edge);
            return;
        }
        if (!_windowDockMenuOpen.Value) return;
        var cur = e.Target;
        while (cur is not null)
        {
            if (cur.Classes.Contains("window-menu-wrap")) return;
            if (cur.Classes.Contains("dock-root")) break;
            cur = cur.Parent;
        }
        _windowDockMenuOpen.Value = false;
    }

    bool IsWindowResizeExcludedTarget(Element? target)
    {
        for (var cur = target; cur is not null; cur = cur.Parent)
        {
            if (cur.Classes.Contains("panel-resizer") ||
                cur.Classes.Contains("splitter") ||
                cur.Classes.Contains("win-resize-grip"))
                return true;
            if (cur.Classes.Contains("dock-root")) break;
        }
        return false;
    }

    bool TryWindowResizeHit(PointerEvent e, out WindowShellResizeEdge edge)
    {
        edge = default;
        if (_windowShell is null || _windowShell.IsMaximized) return false;
        var root = _rootRef.Current;
        if (root is null) return false;
        var box = root.GetBoundingClientRect();
        if (box.Width <= 0 || box.Height <= 0) return false;
        double x = e.Position.X - box.Left;
        double y = e.Position.Y - box.Top;
        var kind = Services.WindowResizeHitTest.Resolve(
            x, y, box.Width, box.Height, maximized: false, resizable: true, Services.WindowResizeHitTest.DefaultBorder);
        if (!Services.WindowResizeHitTest.IsResize(kind)) return false;
        edge = Services.WindowResizeHitTest.ToShellEdge(kind);
        return true;
    }

    void ToggleWindowDockMenu() => _windowDockMenuOpen.Value = !_windowDockMenuOpen.Value;

    void ChooseWindowCorner(string corner)
    {
        Store.SetWindowCorner(corner);
        _windowDockMenuOpen.Value = false;
    }

    void ClearWindowCorner()
    {
        Store.SetWindowCorner(AppStore.WindowCornerNone);
        _windowDockMenuOpen.Value = false;
    }

    void OnWindowMinimize() => Store.MinimizeMainWindow();

    void OnWindowToggleMaximize() => Store.ToggleMaximizeMainWindow();

    void OnWindowClose() => Store.CloseMainWindow();

    void OnWindowResizePointerDown(PointerEvent e, WindowShellResizeEdge edge)
    {
        if ((e.Button & PointerButtons.Left) == 0) return;
        e.PreventDefault();
        e.StopPropagation();
        _windowShell?.BeginDragResize(edge);
    }

    string PanelResizerClass(string kind) =>
        "panel-resizer " + kind + "-resizer" + (_activePanelResize.Value == kind ? " is-resizing" : string.Empty);

    string SidebarResizerClass() => PanelResizerClass("sidebar");

    string RightResizerClass() => PanelResizerClass("right");

    string BottomResizerClass() => PanelResizerClass("bottom");

    string WorkspaceName()
    {
        string ws = Store.Workspace.Value.TrimEnd('\\', '/');
        int i = ws.LastIndexOfAny(['\\', '/']);
        return i >= 0 && i < ws.Length - 1 ? ws[(i + 1)..] : (ws.Length > 0 ? ws : "workspace");
    }

    string ProjectTitleName() => Store.CurrentProject?.Name ?? WorkspaceName();

    bool TitlebarProjectMissing() => Store.IsPathMissing(Store.Workspace.Value);

    string TitlebarProjectClass() =>
        "titlebar-ws titlebar-project" + (TitlebarProjectMissing() ? " is-missing" : "");

    string TitlebarProjectTitle() => TitlebarProjectMissing()
        ? Store.FormatT("toast.project.folderMissing", Store.Workspace.Value)
        : Store.T("titlebar.project.title");

    sealed record LayoutItem(StageLayout Layout, string Label, string Icon);

    static readonly (StageLayout Layout, string Key, string Icon)[] LayoutDefs =
    [
        (StageLayout.Single, "layout.single", "layout-single"),
        (StageLayout.Columns2, "layout.cols2", "layout-cols2"),
        (StageLayout.Quad, "layout.quad", "layout-quad"),
        (StageLayout.Columns3, "layout.cols3", "layout-cols3"),
        (StageLayout.LeftStackRight, "layout.left-stack", "layout-left-stack"),
        (StageLayout.LeftRightStack, "layout.left-right-stack", "layout-left-right-stack"),
        (StageLayout.Rows2, "layout.rows2", "layout-rows2"),
    ];

    IReadOnlyList<LayoutItem> LayoutTemplates() =>
        LayoutDefs.Select(d => new LayoutItem(d.Layout, T(d.Key), d.Icon)).ToList();

    string LayoutLabelFor(DockState dock) =>
        DockEngine.UsesLegacyLayout(dock) ? LayoutLabelFor(dock.Layout) : T("layout.custom");

    string LayoutLabelFor(StageLayout layout) => layout switch
    {
        StageLayout.Single => T("layout.single"),
        StageLayout.Columns2 => T("layout.cols2"),
        StageLayout.Rows2 => T("layout.rows2"),
        StageLayout.Columns3 => T("layout.cols3"),
        StageLayout.LeftStackRight => T("layout.left-stack"),
        StageLayout.LeftRightStack => T("layout.left-right-stack"),
        StageLayout.Quad => T("layout.quad"),
        _ => T("layout.default"),
    };

    string DockZoneLabel(DockDropZone zone) => zone switch
    {
        DockDropZone.Left => T("dock.left"),
        DockDropZone.Right => T("dock.right"),
        DockDropZone.Top => T("dock.top"),
        DockDropZone.Bottom => T("dock.bottom"),
        DockDropZone.Center => T("dock.center"),
        _ => string.Empty,
    };

    static string DockZoneKey(DockDropZone zone) => zone switch
    {
        DockDropZone.Left => "left",
        DockDropZone.Right => "right",
        DockDropZone.Top => "top",
        DockDropZone.Bottom => "bottom",
        DockDropZone.Center => "center",
        _ => "none",
    };

    static string DockZoneGlyph(DockDropZone zone) => zone switch
    {
        DockDropZone.Left => "←",
        DockDropZone.Right => "→",
        DockDropZone.Top => "↑",
        DockDropZone.Bottom => "↓",
        DockDropZone.Center => "◎",
        _ => string.Empty,
    };

    string SnapZoneLabel(SnapZone zone) => zone switch
    {
        SnapZone.Left => T("snap.left"),
        SnapZone.Right => T("snap.right"),
        SnapZone.Top => T("snap.top"),
        SnapZone.TopLeft => T("snap.topLeft"),
        SnapZone.TopRight => T("snap.topRight"),
        SnapZone.BottomLeft => T("snap.bottomLeft"),
        SnapZone.BottomRight => T("snap.bottomRight"),
        _ => string.Empty,
    };

    string LangOptionClass(string code)
    {
        string current = Localization.Normalize(Store.Language.Value);
        string option = Localization.Normalize(code) == Localization.EnUs ? "en" : "zh";
        return "lang-option lang-option-" + option + (current == Localization.Normalize(code) ? " is-on" : "");
    }

    string LayoutButtonClass(StageLayout layout)
    {
        var dock = Store.Dock.Value;
        bool on = dock.Layout == layout;
        int visible = dock.VisibleWindows().Count();
        bool enabled = visible <= DockEngine.SlotCount(layout);
        return "layout-btn" + (on ? " is-on" : "") + (enabled ? "" : " layout-btn-more");
    }

    string LayoutHistBtnClass(bool enabled, string action) =>
        "layout-hist-btn layout-hist-" + action + (enabled ? string.Empty : " is-disabled");

    void OnUndoLayout() => Store.UndoLayout();

    void OnRedoLayout() => Store.RedoLayout();

    void OnResetLayout() => Store.ResetLayout();

    static string Pct(double v) => (v * 100d).ToString("0.###", CultureInfo.InvariantCulture);

    static string TileStyle(RectF r) =>
        $"left:calc({Pct(r.X)}% + 5px);top:calc({Pct(r.Y)}% + 5px);width:calc({Pct(r.W)}% - 10px);height:calc({Pct(r.H)}% - 10px);";

    static string FloatStyle(DockWindow w) =>
        $"left:{Pct(w.X)}%;top:{Pct(w.Y)}%;width:{Pct(w.W)}%;height:{Pct(w.H)}%;";

    // ---------------------------------------------------------------- tiles / tiles list

    sealed record TileRow(string Key, string Path, RectF Rect, DockWindow? Window);

    IReadOnlyList<TileRow> Tiles()
    {
        var dock = Store.Dock.Value;
        var leaves = DockEngine.TreeLeaves(dock);
        var list = new List<TileRow>(leaves.Count);
        foreach (var leaf in leaves)
        {
            var w = leaf.WindowId is null ? null : dock.Find(leaf.WindowId);
            if (w is { Minimized: true }) w = null;
            string key = w is not null ? w.Id : "empty:" + leaf.Path;
            list.Add(new TileRow(key, leaf.Path, leaf.Rect, w));
        }
        return list;
    }

    IReadOnlyList<DockWindow> FloatingWindows() => Store.Dock.Value.FloatingWindows().ToList();

    int VisibleCount() => Store.Dock.Value.VisibleWindows().Count();

    string TileClass(TileRow tile)
    {
        var w = tile.Window;
        if (w is null) return "win-tile win-empty";
        string cls = "win-tile acc-" + w.Accent;
        if (w.Id == Store.Dock.Value.ActiveId) cls += " is-active";
        if (w.Kind != WindowKind.Chat) cls += " win-tool";
        return cls;
    }

    string FloatClass(DockWindow w)
    {
        string cls = "win-float acc-" + w.Accent;
        if (w.Id == Store.Dock.Value.ActiveId) cls += " is-active";
        if (w.Kind != WindowKind.Chat) cls += " win-tool";
        return cls;
    }

    string WinTitle(DockWindow w) => w.Kind == WindowKind.Chat
        ? (Store.Session(w.RefId)?.Title.Value ?? w.Title)
        : Store.LocalizeToolWindowTitle(w.Title);

    string WinSubtitle(DockWindow w)
    {
        if (w.Kind != WindowKind.Chat) return string.Empty;
        var s = Store.Session(w.RefId);
        if (s is null) return string.Empty;
        return s.BackendLabel.Value + T("session.winSubtitle.sep") + s.Model.Value;
    }

    string WinTone(DockWindow w)
    {
        if (w.Kind != WindowKind.Chat) return "tone-tool";
        var s = Store.Session(w.RefId);
        return s is null ? "tone-idle" : s.Status.Value switch
        {
            SessionStatus.Running => "tone-run",
            SessionStatus.Error => "tone-err",
            _ => "tone-ok",
        };
    }

    bool IsMaximizedWindow(DockWindow w) => DockEngine.IsMaximized(Store.Dock.Value, w.Id);

    // ---------------------------------------------------------------- splitters

    sealed record SplitRow(
        string Key,
        bool IsColumn,
        double Fraction,
        double X,
        double Y,
        double W,
        double H,
        string? Path,
        DockSplitAxis Axis,
        double BoundsW,
        double BoundsH)
    {
        public string Style => IsColumn
            ? $"left:calc({Pct(X)}% - 5px);top:calc({Pct(Y)}% + 4px);width:10px;height:calc({Pct(H)}% - 8px);"
            : $"left:calc({Pct(X)}% + 4px);top:calc({Pct(Y)}% - 5px);width:calc({Pct(W)}% - 8px);height:10px;";
    }

    IReadOnlyList<SplitRow> Splitters()
    {
        var d = Store.Dock.Value;
        if (DockEngine.TreeLeaves(d).Count < 2) return Array.Empty<SplitRow>();
        if (DockEngine.UsesLegacyLayout(d))
        {
            double c = d.ColSplit, r = d.RowSplit;
            var legacy = new List<SplitRow>();
            switch (d.Layout)
            {
                case StageLayout.Columns2:
                    legacy.Add(new SplitRow("col", true, c, c, 0, 0, 1, null, DockSplitAxis.Columns, 1, 1));
                    break;
                case StageLayout.Rows2:
                    legacy.Add(new SplitRow("row", false, r, 0, r, 1, 0, null, DockSplitAxis.Rows, 1, 1));
                    break;
                case StageLayout.LeftStackRight:
                    legacy.Add(new SplitRow("col", true, c, c, 0, 0, 1, null, DockSplitAxis.Columns, 1, 1));
                    legacy.Add(new SplitRow("row", false, r, c, r, 1 - c, 0, null, DockSplitAxis.Rows, 1 - c, 1));
                    break;
                case StageLayout.LeftRightStack:
                    legacy.Add(new SplitRow("col", true, c, c, 0, 0, 1, null, DockSplitAxis.Columns, 1, 1));
                    legacy.Add(new SplitRow("row", false, r, 0, r, c, 0, null, DockSplitAxis.Rows, c, 1));
                    break;
                case StageLayout.Quad:
                    legacy.Add(new SplitRow("col", true, c, c, 0, 0, 1, null, DockSplitAxis.Columns, 1, 1));
                    legacy.Add(new SplitRow("row", false, r, 0, r, 1, 0, null, DockSplitAxis.Rows, 1, 1));
                    break;
            }
            return legacy;
        }
        var list = new List<SplitRow>();
        foreach (var sp in DockEngine.TreeSplits(d))
        {
            if (sp.Axis == DockSplitAxis.Columns)
            {
                double x = sp.Rect.X + sp.Rect.W * sp.Ratio;
                list.Add(new SplitRow(sp.Path, true, sp.Ratio, x, sp.Rect.Y, 0, sp.Rect.H, sp.Path, sp.Axis, sp.Rect.W, sp.Rect.H));
            }
            else
            {
                double y = sp.Rect.Y + sp.Rect.H * sp.Ratio;
                list.Add(new SplitRow(sp.Path, false, sp.Ratio, sp.Rect.X, y, sp.Rect.W, 0, sp.Path, sp.Axis, sp.Rect.W, sp.Rect.H));
            }
        }
        return list;
    }

    DragGuide? Guide() => _dragGuide.Value;

    string GuideAriaLabel(DragGuide guide) =>
        guide.Label + (guide.Kind == "snap" ? " — " + T("snap.release") : string.Empty);

    string StageClass() =>
        "stage"
        + (_splitDragAxis.Value.Length > 0 ? " is-split-dragging split-drag-" + _splitDragAxis.Value : string.Empty)
        + (Store.SessionDraggingId.Value is not null ? " is-session-dragging" : string.Empty);

    string SplitterClass(SplitRow sp) =>
        "splitter " + (sp.IsColumn ? "splitter-col" : "splitter-row") +
        (_activeSplitterKey.Value == sp.Key ? " is-dragging" : string.Empty);

    void ClearSplitterDragState()
    {
        if (_activeSplitterKey.Value.Length > 0) _activeSplitterKey.Value = string.Empty;
        if (_splitDragAxis.Value.Length > 0) _splitDragAxis.Value = string.Empty;
    }

    DragGuide BuildSnapGuide(SnapZone zone)
    {
        var r = DockEngine.ZoneRect(zone, 0.5, 0.5);
        return new DragGuide(
            "snap",
            zone,
            null,
            null,
            DockDropZone.None,
            TileStyle(r),
            string.Empty,
            SnapZoneLabel(zone),
            string.Empty,
            "snap-preview dock-guide dock-guide-snap dock-guide-edge snap-zone-" + zone.ToString().ToLowerInvariant());
    }

    DragGuide BuildTargetGuide(DockTarget t)
    {
        var leaf = t.LeafRect;
        var drop = t.PreviewRect;
        double rx = leaf.W > 1e-6 ? (drop.X - leaf.X) / leaf.W : 0;
        double ry = leaf.H > 1e-6 ? (drop.Y - leaf.Y) / leaf.H : 0;
        double rw = leaf.W > 1e-6 ? drop.W / leaf.W : 1;
        double rh = leaf.H > 1e-6 ? drop.H / leaf.H : 1;
        string dropStyle = $"left:{Pct(rx)}%;top:{Pct(ry)}%;width:{Pct(rw)}%;height:{Pct(rh)}%;";
        return new DragGuide(
            "target",
            SnapZone.None,
            string.IsNullOrEmpty(t.WindowId) ? null : t.WindowId,
            t.LeafPath,
            t.Zone,
            TileStyle(leaf),
            dropStyle,
            DockZoneLabel(t.Zone),
            DockZoneGlyph(t.Zone),
            "snap-preview dock-guide dock-guide-target zone-" + DockZoneKey(t.Zone) +
                (t.Zone == DockDropZone.Center ? " is-center" : " is-edge"));
    }

    DragGuide? GuideForPointer(double x, double y, string? sourceWindowId)
    {
        if (_stageWidth <= 1 || _stageHeight <= 1) return null;
        double fx = (x - _stageLeft) / _stageWidth;
        double fy = (y - _stageTop) / _stageHeight;
        // 指针离开舞台：隐藏引导，不显示残留的目标预览。
        if (fx < 0 || fx > 1 || fy < 0 || fy > 1) return null;
        var zone = DockEngine.DetectZone(x, y, _stageLeft, _stageTop, _stageWidth, _stageHeight);
        if (zone != SnapZone.None) return BuildSnapGuide(zone);
        var target = DockEngine.FindDropTarget(Store.Dock.Value, fx, fy);
        // 同一窗口不显示自我分割引导；整舞台边缘吸附 / 最大化仍由上面的 DetectZone 处理。
        if (target is not null && target.WindowId != sourceWindowId)
            return BuildTargetGuide(target);
        return null;
    }

    void UpdateDragGuide(PointerEvent e)
    {
        if (_dragMode != DragMode.MoveWindow || _dragId is null)
        {
            ClearDragGuide();
            return;
        }
        var next = GuideForPointer(e.Position.X, e.Position.Y, _dragId);
        if (!Equals(_dragGuide.Value, next)) _dragGuide.Value = next;
    }

    void ClearDragGuide()
    {
        if (_dragGuide.Value is not null) _dragGuide.Value = null;
    }

    // ---------------------------------------------------------------- v2.4 sidebar session drag to stage

    sealed record SessionDragGhost(string Title, string Project, string Accent, string Tone, bool Open);

    SessionDragGhost? SessionDragGhostView()
    {
        string? id = Store.SessionDraggingId.Value;
        if (id is null) return null;
        var s = Store.Session(id);
        if (s is null) return null;
        var w = Store.Dock.Value.Find(s.WindowId);
        string tone = s.Status.Value switch
        {
            SessionStatus.Running => "run",
            SessionStatus.Error => "err",
            SessionStatus.Idle => "idle",
            _ => "ok",
        };
        string project = Store.ProjectByPath(s.Workspace.Value)?.Name ?? string.Empty;
        if (project.Length == 0)
        {
            string ws = (s.Workspace.Value ?? string.Empty).TrimEnd('\\', '/');
            int i = ws.LastIndexOfAny(['\\', '/']);
            project = i >= 0 && i < ws.Length - 1 ? ws[(i + 1)..] : (ws.Length > 0 ? ws : "—");
        }
        return new SessionDragGhost(s.Title.Value, project, s.Accent, tone, w is not null && !w.Minimized);
    }

    string SessionDragGhostClass(SessionDragGhost ghost) =>
        "sess-drag-ghost acc-" + ghost.Accent + (ghost.Open ? " is-open" : string.Empty);

    static string Px(double v) => v.ToString("0.##", CultureInfo.InvariantCulture) + "px";

    string SessionDragGhostStyle() =>
        $"left:{Px(_sessionDragX + 14)};top:{Px(_sessionDragY + 12)};";

    void UpdateSessionDragGhostPosition(double x, double y)
    {
        _sessionDragX = x;
        _sessionDragY = y;
        var el = _sessionDragGhostRef.Current;
        if (el is null) return;
        el.SetStyleOverride("left", Px(x + 14));
        el.SetStyleOverride("top", Px(y + 12));
    }

    void OnRootPointerMove(PointerEvent e)
    {
        if (_dockDragActive)
        {
            if (e.PointerId == _dockDragPointer) UpdateDockDrag(e);
            return;
        }
        if (_panelResizeMode != PanelResizeKind.None)
        {
            if (e.PointerId == _panelResizePointer) UpdatePanelResize(e);
            return;
        }
        if (_sessionDragActive)
        {
            // 舞台捕获指针时由 OnStagePointerMove 更新；捕获失败时由根节点兜底。
            if (_dragPointer == e.PointerId) return;
            UpdateSessionDrag(e);
            return;
        }
        string? candidateId = Store.SessionDragCandidateId;
        if (candidateId is null || !Store.IsSessionDragCandidate(candidateId, e.PointerId)) return;
        double dx = e.Position.X - Store.SessionDragCandidateX;
        double dy = e.Position.Y - Store.SessionDragCandidateY;
        if (dx * dx + dy * dy < 36d) return;
        StartSessionDrag(e, candidateId);
    }

    void OnRootPointerUp(PointerEvent e)
    {
        if (_dockDragActive)
        {
            if (e.PointerId == _dockDragPointer) FinishDockDrag(e);
            return;
        }
        if (_panelResizeMode != PanelResizeKind.None)
        {
            if (e.PointerId == _panelResizePointer) FinishPanelResize(e);
            return;
        }
        if (_sessionDragActive)
        {
            FinishSessionDrag(e);
            return;
        }
        if (Store.HasSessionDragCandidate && Store.SessionDragCandidatePointer == e.PointerId)
            Store.ClearSessionDragCandidate();
    }

    void OnRootPointerCancel(PointerEvent e)
    {
        if (_dockDragActive)
        {
            CancelDockDrag();
            return;
        }
        if (_panelResizeMode != PanelResizeKind.None)
        {
            if (e.PointerId == _panelResizePointer) CancelPanelResize();
            return;
        }
        if (_sessionDragActive)
        {
            CancelSessionDrag();
            return;
        }
        if (Store.HasSessionDragCandidate && Store.SessionDragCandidatePointer == e.PointerId)
            Store.ClearSessionDragCandidate();
    }

    // ---------------------------------------------------------------- v2.8 dock-head drag to pop out

    bool _dockDragActive;
    bool _dockDragArmed;
    string? _dockDragTool;
    long _dockDragPointer = -1;
    double _dockDragStartX, _dockDragStartY;
    const double DockDragThreshold = 24d;

    void OnDockHeadPointerDown(PointerEvent e)
    {
        if ((e.Button & PointerButtons.Left) == 0) return;
        if (!Store.RightOpen.Value) return;
        string tool = Store.RightTool.Value;
        if (!AppStore.TryGetToolWindow(tool, out _, out _, out _)) return;
        e.PreventDefault();
        _dockDragActive = true;
        _dockDragArmed = false;
        _dockDragTool = tool;
        _dockDragPointer = e.PointerId;
        _dockDragStartX = e.Position.X;
        _dockDragStartY = e.Position.Y;
        var capture = _rootRef.Current;
        if (capture is not null)
        {
            try { capture.SetPointerCapture(e.PointerId); } catch { }
        }
    }

    void UpdateDockDrag(PointerEvent e)
    {
        if (!_dockDragActive) return;
        double dx = e.Position.X - _dockDragStartX;
        double dy = e.Position.Y - _dockDragStartY;
        if (dx * dx + dy * dy >= DockDragThreshold * DockDragThreshold) _dockDragArmed = true;
    }

    void FinishDockDrag(PointerEvent e)
    {
        string? tool = _dockDragTool;
        bool armed = _dockDragArmed;
        double dx = e.Position.X - _dockDragStartX;
        double dy = e.Position.Y - _dockDragStartY;
        if (dx * dx + dy * dy >= DockDragThreshold * DockDragThreshold) armed = true;
        double px = e.Position.X, py = e.Position.Y;
        CancelDockDrag();
        if (!armed || tool is null) return;
        Store.PopOutTool(tool);
        if (!AppStore.TryGetToolWindow(tool, out var kind, out _, out _)) return;
        string id = DockEngine.ToolId(kind);
        var win = Store.Dock.Value.Find(id);
        if (win is null) return;
        if (!win.Floating)
        {
            Store.FloatWindow(id);
            win = Store.Dock.Value.Find(id);
            if (win is null) return;
        }
        var stage = _stageRef.Current;
        if (stage is null) return;
        var r = stage.GetBoundingClientRect();
        if (r.Width <= 1 || r.Height <= 1) return;
        double fx = Math.Clamp((px - r.Left) / r.Width, 0.05, 0.95);
        double fy = Math.Clamp((py - r.Top) / r.Height, 0.05, 0.95);
        double nx = Math.Clamp(fx - win.W * 0.35, 0, Math.Max(0, 1 - win.W));
        double ny = Math.Clamp(fy - 0.12, 0, Math.Max(0, 1 - win.H));
        Store.MoveWindow(id, nx, ny);
    }

    void CancelDockDrag()
    {
        if (_dockDragPointer >= 0)
        {
            try { _rootRef.Current?.ReleasePointerCapture(_dockDragPointer); } catch { }
        }
        _dockDragActive = false;
        _dockDragArmed = false;
        _dockDragTool = null;
        _dockDragPointer = -1;
        _dockDragStartX = 0;
        _dockDragStartY = 0;
    }

    void StartSessionDrag(PointerEvent e, string sessionId)
    {
        _sessionDragActive = true;
        _sessionDragId = sessionId;
        _sessionDragPointerId = e.PointerId;
        Store.BeginSessionDrag(sessionId);
        var el = _stageRef.Current;
        if (el is not null)
        {
            var r = el.GetBoundingClientRect();
            if (r.Width > 1 && r.Height > 1)
            {
                _stageLeft = r.Left;
                _stageTop = r.Top;
                _stageWidth = r.Width;
                _stageHeight = r.Height;
                try
                {
                    el.SetPointerCapture(e.PointerId);
                    _dragPointer = e.PointerId;
                }
                catch
                {
                    _dragPointer = -1;
                }
            }
        }
        UpdateSessionDrag(e);
    }

    void UpdateSessionDrag(PointerEvent e)
    {
        if (!_sessionDragActive || _sessionDragId is null) return;
        UpdateSessionDragGhostPosition(e.Position.X, e.Position.Y);
        var next = GuideForPointer(e.Position.X, e.Position.Y, "chat:" + _sessionDragId);
        if (!Equals(_dragGuide.Value, next)) _dragGuide.Value = next;
    }

    void FinishSessionDrag(PointerEvent e)
    {
        if (!_sessionDragActive) return;
        string? sessionId = _sessionDragId;
        ReleaseStage();
        _sessionDragActive = false;
        _sessionDragId = null;
        _sessionDragPointerId = -1;
        ClearDragGuide();
        Store.EndSessionDrag();
        if (sessionId is null) return;
        var guide = GuideForPointer(e.Position.X, e.Position.Y, "chat:" + sessionId);
        if (guide is { Kind: "snap", SnapZone: not SnapZone.None } snap)
        {
            Store.OpenSessionAtSnap(sessionId, snap.SnapZone);
        }
        else if (guide is { Kind: "target", Zone: not DockDropZone.None } target)
        {
            Store.OpenSessionAt(sessionId, target.TargetId, target.TargetPath, target.Zone);
        }
        else
        {
            // 无效落点：只聚焦 / 打开会话，不报错也不产生脏状态。
            Store.OpenChat(sessionId);
        }
    }

    void CancelSessionDrag()
    {
        if (_sessionDragActive) ReleaseStage();
        _sessionDragActive = false;
        _sessionDragId = null;
        _sessionDragPointerId = -1;
        ClearDragGuide();
        Store.EndSessionDrag();
        Store.ClearSessionDragCandidate();
    }

    // ---------------------------------------------------------------- v2.8 panel resize handles

    enum PanelResizeKind { None, Sidebar, Right, Bottom }

    PanelResizeKind _panelResizeMode = PanelResizeKind.None;
    long _panelResizePointer = -1;
    double _panelResizeStartAbs;
    double _panelResizeStartValue;
    double _panelResizeCurrent;
    string _lastResizeKey = string.Empty;
    long _lastResizeTick;
    double _lastResizeAbsX, _lastResizeAbsY;

    static PanelResizeKind ParsePanelResizeKind(string kind) => kind switch
    {
        "sidebar" => PanelResizeKind.Sidebar,
        "right" => PanelResizeKind.Right,
        "bottom" => PanelResizeKind.Bottom,
        _ => PanelResizeKind.None,
    };

    static string PanelResizeVarName(PanelResizeKind mode) => mode switch
    {
        PanelResizeKind.Sidebar => "--sidebar-width",
        PanelResizeKind.Right => "--right-dock-width",
        PanelResizeKind.Bottom => "--bottom-dock-height",
        _ => string.Empty,
    };

    static double ClampPanelResize(PanelResizeKind mode, double value) => mode switch
    {
        PanelResizeKind.Sidebar => AppStore.ClampSidebarWidth(value),
        PanelResizeKind.Right => AppStore.ClampRightDockWidth(value),
        PanelResizeKind.Bottom => AppStore.ClampBottomDockHeight(value),
        _ => value,
    };

    Element? PanelElement(PanelResizeKind mode) => mode switch
    {
        PanelResizeKind.Sidebar => _sidebarRef.Current,
        PanelResizeKind.Right => _rightDockRef.Current,
        PanelResizeKind.Bottom => _bottomDockRef.Current,
        _ => null,
    };

    double CurrentPanelSize(PanelResizeKind mode)
    {
        var el = PanelElement(mode);
        if (el is not null)
        {
            var rect = el.GetBoundingClientRect();
            double measured = mode == PanelResizeKind.Bottom ? rect.Height : rect.Width;
            if (measured > 1) return measured;
        }
        return mode switch
        {
            PanelResizeKind.Sidebar => Store.SidebarWidth.Value,
            PanelResizeKind.Right => Store.RightDockWidth.Value,
            PanelResizeKind.Bottom => Store.BottomDockHeight.Value,
            _ => 0,
        };
    }

    void ApplyPanelSize(PanelResizeKind mode, double value)
    {
        switch (mode)
        {
            case PanelResizeKind.Sidebar:
                Store.SetSidebarWidth(value);
                break;
            case PanelResizeKind.Right:
                Store.SetRightDockWidth(value);
                break;
            case PanelResizeKind.Bottom:
                Store.SetBottomDockHeight(value);
                break;
        }
    }

    void ResetPanelSize(PanelResizeKind mode)
    {
        switch (mode)
        {
            case PanelResizeKind.Sidebar:
                Store.SetSidebarWidth(AppStore.DefaultSidebarWidth);
                break;
            case PanelResizeKind.Right:
                Store.SetRightDockWidth(AppStore.DefaultRightDockWidth);
                break;
            case PanelResizeKind.Bottom:
                Store.SetBottomDockHeight(AppStore.DefaultBottomDockHeight);
                break;
        }
    }

    void ApplyPanelResizeVisual(PanelResizeKind mode, double value)
    {
        string px = Px(value);
        string varName = PanelResizeVarName(mode);
        var root = _rootRef.Current;
        if (root is not null && varName.Length > 0)
        {
            try { root.SetStyleOverride(varName, px); } catch { }
        }
        var panel = PanelElement(mode);
        if (panel is null) return;
        try
        {
            panel.SetStyleOverride("flex", "0 0 " + px);
            panel.SetStyleOverride("flex-basis", px);
            if (mode == PanelResizeKind.Bottom) panel.SetStyleOverride("height", px);
            else panel.SetStyleOverride("width", px);
        }
        catch
        {
        }
    }

    void ClearPanelResizeVisual(PanelResizeKind mode)
    {
        try { _rootRef.Current?.ClearStyleOverrides(); } catch { }
        var panel = PanelElement(mode);
        if (panel is not null)
        {
            try { panel.ClearStyleOverrides(); } catch { }
        }
    }

    void OnSidebarResizePointerDown(PointerEvent e) => OnPanelResizePointerDown(e, "sidebar");

    void OnRightResizePointerDown(PointerEvent e) => OnPanelResizePointerDown(e, "right");

    void OnBottomResizePointerDown(PointerEvent e) => OnPanelResizePointerDown(e, "bottom");

    void OnSidebarResizeKeyDown(KeyEvent e) => OnPanelResizeKeyDown(e, "sidebar");

    void OnRightResizeKeyDown(KeyEvent e) => OnPanelResizeKeyDown(e, "right");

    void OnBottomResizeKeyDown(KeyEvent e) => OnPanelResizeKeyDown(e, "bottom");

    void OnPanelResizePointerDown(PointerEvent e, string kind)
    {
        if ((e.Button & PointerButtons.Left) == 0) return;
        e.PreventDefault();
        var mode = ParsePanelResizeKind(kind);
        if (mode == PanelResizeKind.None) return;
        if (e.Target is Element target)
        {
            try { target.Focus(); } catch { }
        }
        double absX = e.Position.X, absY = e.Position.Y;
        double abs = mode == PanelResizeKind.Bottom ? absY : absX;
        long now = Stopwatch.GetTimestamp();
        bool manualDouble = _lastResizeKey == kind &&
            (now - _lastResizeTick) / (double)Stopwatch.Frequency <= SplitDoubleClickSeconds &&
            Math.Abs(absX - _lastResizeAbsX) <= 6 && Math.Abs(absY - _lastResizeAbsY) <= 6;
        if (e.ClickCount >= 2 || manualDouble)
        {
            _lastResizeTick = 0;
            _lastResizeKey = string.Empty;
            ResetPanelSize(mode);
            return;
        }
        _lastResizeTick = now;
        _lastResizeKey = kind;
        _lastResizeAbsX = absX;
        _lastResizeAbsY = absY;
        _panelResizeMode = mode;
        _panelResizePointer = e.PointerId;
        _panelResizeStartAbs = abs;
        _panelResizeStartValue = CurrentPanelSize(mode);
        _panelResizeCurrent = _panelResizeStartValue;
        _activePanelResize.Value = kind;
        var capture = _rootRef.Current;
        if (capture is not null)
        {
            try { capture.SetPointerCapture(e.PointerId); } catch { }
        }
    }

    void UpdatePanelResize(PointerEvent e)
    {
        if (_panelResizeMode == PanelResizeKind.None) return;
        double abs = _panelResizeMode == PanelResizeKind.Bottom ? e.Position.Y : e.Position.X;
        double delta = _panelResizeMode switch
        {
            PanelResizeKind.Sidebar => abs - _panelResizeStartAbs,
            PanelResizeKind.Right => _panelResizeStartAbs - abs,
            PanelResizeKind.Bottom => _panelResizeStartAbs - abs,
            _ => 0,
        };
        double next = ClampPanelResize(_panelResizeMode, _panelResizeStartValue + delta);
        _panelResizeCurrent = next;
        ApplyPanelResizeVisual(_panelResizeMode, next);
    }

    void ReleasePanelResizeCapture()
    {
        try
        {
            if (_panelResizePointer >= 0) _rootRef.Current?.ReleasePointerCapture(_panelResizePointer);
        }
        catch
        {
        }
    }

    void FinishPanelResize(PointerEvent e)
    {
        if (_panelResizeMode == PanelResizeKind.None) return;
        var mode = _panelResizeMode;
        double value = _panelResizeCurrent;
        ReleasePanelResizeCapture();
        ClearPanelResizeVisual(mode);
        _panelResizeMode = PanelResizeKind.None;
        _panelResizePointer = -1;
        _activePanelResize.Value = string.Empty;
        ApplyPanelSize(mode, ClampPanelResize(mode, value));
    }

    void CancelPanelResize()
    {
        if (_panelResizeMode == PanelResizeKind.None) return;
        var mode = _panelResizeMode;
        ReleasePanelResizeCapture();
        ClearPanelResizeVisual(mode);
        _panelResizeMode = PanelResizeKind.None;
        _panelResizePointer = -1;
        _activePanelResize.Value = string.Empty;
    }

    void OnPanelResizeKeyDown(KeyEvent e, string kind)
    {
        if (e.IsComposing) return;
        var mode = ParsePanelResizeKind(kind);
        if (mode == PanelResizeKind.None) return;
        bool shift = (e.Modifiers & KeyModifiers.Shift) != 0;
        double step = shift ? 36d : 12d;
        bool home = e.PhysicalKey == PhysicalKey.Home || string.Equals(e.Key, "Home", StringComparison.OrdinalIgnoreCase);
        bool left = e.PhysicalKey == PhysicalKey.ArrowLeft || e.Key == "ArrowLeft";
        bool right = e.PhysicalKey == PhysicalKey.ArrowRight || e.Key == "ArrowRight";
        bool up = e.PhysicalKey == PhysicalKey.ArrowUp || e.Key == "ArrowUp";
        bool down = e.PhysicalKey == PhysicalKey.ArrowDown || e.Key == "ArrowDown";
        if (home)
        {
            e.PreventDefault();
            e.StopPropagation();
            ResetPanelSize(mode);
            return;
        }
        double current = mode switch
        {
            PanelResizeKind.Sidebar => Store.SidebarWidth.Value,
            PanelResizeKind.Right => Store.RightDockWidth.Value,
            PanelResizeKind.Bottom => Store.BottomDockHeight.Value,
            _ => 0,
        };
        double? next = null;
        if (mode == PanelResizeKind.Sidebar)
        {
            if (right) next = current + step;
            else if (left) next = current - step;
        }
        else if (mode == PanelResizeKind.Right)
        {
            if (left) next = current + step;
            else if (right) next = current - step;
        }
        else if (mode == PanelResizeKind.Bottom)
        {
            if (up) next = current + step;
            else if (down) next = current - step;
        }
        if (next is null) return;
        e.PreventDefault();
        e.StopPropagation();
        switch (mode)
        {
            case PanelResizeKind.Sidebar:
                Store.SetSidebarWidth(next.Value);
                break;
            case PanelResizeKind.Right:
                Store.SetRightDockWidth(next.Value);
                break;
            case PanelResizeKind.Bottom:
                Store.SetBottomDockHeight(next.Value);
                break;
        }
    }

    // ---------------------------------------------------------------- window button handlers

    void OnNewSession()
    {
        var s = Store.NewSession();
        Root?.RequestAfterLayout(() => { });
    }

    void OnOpenSession(string id) => Store.OpenChat(id);

    void FocusIfNeeded(string id)
    {
        if (Store.Dock.Value.ActiveId != id) Store.FocusWindow(id);
    }

    void OnCloseWindow(string id) => Store.CloseWindow(id);

    void OnMinimizeWindow(string id) => Store.MinimizeWindow(id);

    void OnMaximizeWindow(string id) => Store.MaximizeWindow(id);

    void OnFloatWindow(string id) => Store.FloatWindow(id);

    void OnDetachWindow(string sessionId) => Store.DetachSession(sessionId);

    bool CanDetachToolWindow(DockWindow w) =>
        w.Kind != WindowKind.Chat && AppStore.TryGetToolId(w.Kind, out _);

    void OnDetachToolWindow(DockWindow w)
    {
        if (w.Kind == WindowKind.Chat)
        {
            OnDetachWindow(w.RefId);
            return;
        }
        if (AppStore.TryGetToolId(w.Kind, out string tool))
            Store.DetachTool(tool);
    }

    void OnTabClose(PointerEvent e, string id)
    {
        e.StopPropagation();
        Store.CloseWindow(id);
    }

    void OnTabClick(string id) => Store.FocusWindow(id);

    void RestoreAllMinimized()
    {
        foreach (var w in Store.Dock.Value.Windows.Where(w => w.Minimized).ToList())
            Store.FocusWindow(w.Id);
    }

    int MinimizedCount() => Store.Dock.Value.Windows.Count(w => w.Minimized);

    // ---------------------------------------------------------------- pointer drag & snap

    bool CaptureStage(PointerEvent e)
    {
        var el = _stageRef.Current;
        if (el is null) return false;
        var r = el.GetBoundingClientRect();
        if (r.Width <= 1 || r.Height <= 1) return false;
        _stageLeft = r.Left;
        _stageTop = r.Top;
        _stageWidth = r.Width;
        _stageHeight = r.Height;
        el.SetPointerCapture(e.PointerId);
        _dragPointer = e.PointerId;
        return true;
    }

    void ReleaseStage()
    {
        try
        {
            if (_dragPointer >= 0) _stageRef.Current?.ReleasePointerCapture(_dragPointer);
        }
        catch
        {
        }
        _dragPointer = -1;
    }

    void OnTitlePointerDown(PointerEvent e, string id)
    {
        if ((e.Button & PointerButtons.Left) == 0) return;
        // 阻止 AwAUI 文本选择的默认动作：否则按下标题文字后文本选择会把指针捕获从
        // 舞台改写到标题文本上，拖拽重渲染后舞台收不到 pointermove / pointerup，吸附随之失效。
        e.PreventDefault();
        var dock = Store.Dock.Value;
        var w = dock.Find(id);
        if (w is null) return;
        if (!CaptureStage(e)) return;
        if (dock.ActiveId != id) Store.FocusWindow(id);
        w = Store.Dock.Value.Find(id);
        if (w is null) return;
        double fx = (e.Position.X - _stageLeft) / _stageWidth;
        double fy = (e.Position.Y - _stageTop) / _stageHeight;
        _dragId = id;
        _dragMode = DragMode.MoveWindow;
        _dragMoved = false;
        _downAbsX = e.Position.X;
        _downAbsY = e.Position.Y;
        ClearDragGuide();
        if (w.Floating)
        {
            _dragFromTile = false;
            _dragMoved = false;
            _tileRect = new RectF(w.X, w.Y, w.W, w.H);
            _grabFx = fx - w.X;
            _grabFy = fy - w.Y;
        }
        else
        {
            _dragFromTile = true;
            _dragMoved = false;
            var leaf = DockEngine.TreeLeaves(Store.Dock.Value).FirstOrDefault(l => l.WindowId == id);
            _tileRect = leaf?.Rect ?? new RectF(w.X, w.Y, w.W, w.H);
            _grabFx = fx - _tileRect.X;
            _grabFy = fy - _tileRect.Y;
        }
        Store.BeginLayoutInteraction();
    }

    void OnResizePointerDown(PointerEvent e, string id)
    {
        if ((e.Button & PointerButtons.Left) == 0) return;
        e.PreventDefault();
        var w = Store.Dock.Value.Find(id);
        if (w is null || !w.Floating) return;
        if (!CaptureStage(e)) return;
        Store.FocusWindow(id);
        _dragId = id;
        _dragMode = DragMode.ResizeWindow;
        _dragMoved = true;
        _startFx = (e.Position.X - _stageLeft) / _stageWidth;
        _startFy = (e.Position.Y - _stageTop) / _stageHeight;
        w = Store.Dock.Value.Find(id);
        if (w is null)
        {
            ReleaseStage();
            _dragMode = DragMode.None;
            _dragId = null;
            return;
        }
        _origX = w.X;
        _origY = w.Y;
        _origW = w.W;
        _origH = w.H;
        Store.BeginLayoutInteraction();
    }

    void OnSplitPointerDown(PointerEvent e, SplitRow split)
    {
        if ((e.Button & PointerButtons.Left) == 0) return;
        e.PreventDefault();
        double absX = e.Position.X, absY = e.Position.Y;
        long now = Stopwatch.GetTimestamp();
        bool manualDouble = _lastSplitDownKey == split.Key &&
            (now - _lastSplitDownTick) / (double)Stopwatch.Frequency <= SplitDoubleClickSeconds &&
            Math.Abs(absX - _lastSplitDownAbsX) <= 6 && Math.Abs(absY - _lastSplitDownAbsY) <= 6;
        if (e.ClickCount >= 2 || manualDouble)
        {
            _lastSplitDownTick = 0;
            _lastSplitDownKey = null;
            Store.ResetSplitter(split.Path, split.IsColumn);
            return;
        }
        if (!CaptureStage(e)) return;
        _lastSplitDownTick = now;
        _lastSplitDownKey = split.Key;
        _lastSplitDownAbsX = absX;
        _lastSplitDownAbsY = absY;
        _dragId = null;
        _dragMode = split.IsColumn ? DragMode.SplitColumn : DragMode.SplitRow;
        _dragMoved = true;
        _dragSplitPath = split.Path;
        _splitRectW = split.BoundsW > 1e-6 ? split.BoundsW : 1;
        _splitRectH = split.BoundsH > 1e-6 ? split.BoundsH : 1;
        _startFx = (e.Position.X - _stageLeft) / _stageWidth;
        _startFy = (e.Position.Y - _stageTop) / _stageHeight;
        _startSplit = split.Fraction;
        _activeSplitterKey.Value = split.Key;
        _splitDragAxis.Value = split.IsColumn ? "col" : "row";
        Store.BeginLayoutInteraction();
    }

    void OnStagePointerMove(PointerEvent e)
    {
        if (_sessionDragActive)
        {
            if (_sessionDragPointerId == e.PointerId) UpdateSessionDrag(e);
            return;
        }
        if (_dragMode == DragMode.None) return;
        if (_stageWidth <= 1 || _stageHeight <= 1) return;
        double fx = (e.Position.X - _stageLeft) / _stageWidth;
        double fy = (e.Position.Y - _stageTop) / _stageHeight;

        switch (_dragMode)
        {
            case DragMode.MoveWindow when _dragId is not null:
            {
                if (!_dragMoved)
                {
                    double dx = e.Position.X - _downAbsX, dy = e.Position.Y - _downAbsY;
                    double threshold = _dragFromTile ? 6d : 4d;
                    if (dx * dx + dy * dy < threshold * threshold) return;
                    _dragMoved = true;
                    if (_dragFromTile) Store.FloatWindow(_dragId, _tileRect);
                }
                Store.MoveWindow(_dragId, fx - _grabFx, fy - _grabFy);
                UpdateDragGuide(e);
                break;
            }
            case DragMode.ResizeWindow when _dragId is not null:
            {
                double nw = _origW + (fx - _startFx);
                double nh = _origH + (fy - _startFy);
                Store.ResizeWindow(_dragId, nw, nh);
                break;
            }
            case DragMode.SplitColumn:
            {
                double delta = _dragSplitPath is null ? (fx - _startFx) : (fx - _startFx) / _splitRectW;
                double next = _startSplit + delta;
                if (_dragSplitPath is null) Store.SetSplit(next, null);
                else Store.SetTreeRatio(_dragSplitPath, next);
                break;
            }
            case DragMode.SplitRow:
            {
                double delta = _dragSplitPath is null ? (fy - _startFy) : (fy - _startFy) / _splitRectH;
                double next = _startSplit + delta;
                if (_dragSplitPath is null) Store.SetSplit(null, next);
                else Store.SetTreeRatio(_dragSplitPath, next);
                break;
            }
        }
    }

    void OnStagePointerUp(PointerEvent e)
    {
        if (_sessionDragActive)
        {
            if (_sessionDragPointerId == e.PointerId) FinishSessionDrag(e);
            return;
        }
        if (_dragMode == DragMode.None) return;
        var mode = _dragMode;
        string? id = _dragId;
        var guide = _dragGuide.Value;
        bool moved = _dragMoved;
        ReleaseStage();
        _dragMode = DragMode.None;
        _dragId = null;
        _dragSplitPath = null;
        _dragMoved = false;
        _dragFromTile = false;
        ClearDragGuide();
        ClearSplitterDragState();

        if (mode == DragMode.MoveWindow && id is not null)
        {
            if (!moved)
            {
                Store.EndLayoutInteraction();
                return;
            }
            bool rolledBack = false;
            if (guide is { Kind: "snap", SnapZone: not SnapZone.None } snap)
            {
                if (!Store.SnapWindow(id, snap.SnapZone))
                {
                    Store.CancelLayoutInteraction();
                    rolledBack = true;
                }
            }
            else if (guide is { Kind: "target", Zone: not DockDropZone.None } target)
            {
                bool applied;
                if (target.TargetId is not null)
                    applied = target.TargetId != id && Store.DockWindowTo(id, target.TargetId, target.Zone);
                else if (target.TargetPath is not null)
                    applied = Store.DockWindowToLeaf(id, target.TargetPath, target.Zone);
                else
                    applied = false;
                if (!applied)
                {
                    Store.CancelLayoutInteraction();
                    rolledBack = true;
                }
            }
            if (!rolledBack) Store.EndLayoutInteraction();
        }
        else if (mode is DragMode.ResizeWindow or DragMode.SplitColumn or DragMode.SplitRow)
        {
            Store.EndLayoutInteraction();
        }
    }

    void OnStagePointerCancel()
    {
        if (_sessionDragActive)
        {
            CancelSessionDrag();
            return;
        }
        if (_dragMode == DragMode.None) return;
        ReleaseStage();
        _dragMode = DragMode.None;
        _dragId = null;
        _dragSplitPath = null;
        _dragMoved = false;
        _dragFromTile = false;
        ClearDragGuide();
        ClearSplitterDragState();
        Store.CancelLayoutInteraction();
    }

    void CancelActiveDragByEscape()
    {
        if (_dragMode == DragMode.None) return;
        ReleaseStage();
        _dragMode = DragMode.None;
        _dragId = null;
        _dragSplitPath = null;
        _dragMoved = false;
        _dragFromTile = false;
        ClearDragGuide();
        ClearSplitterDragState();
        Store.CancelLayoutInteraction();
    }

    // ---------------------------------------------------------------- sidebar helpers

    string ProjectHeadClass(ProjectSessionGroup g)
    {
        string cls = "proj-head";
        if (g.IsCurrent) cls += " is-current";
        if (g.IsMissing) cls += " is-missing";
        if (!g.IsRegistered) cls += " is-unregistered";
        return cls;
    }

    string ProjectPinClass(ProjectEntry p) =>
        "proj-head-btn proj-pin-btn" + (p.Pinned ? " is-on" : "");

    void OnProjectPin(PointerEvent e, ProjectEntry p)
    {
        e.StopPropagation();
        Store.TogglePinProject(p.Id);
    }

    void OnProjectRelocate(PointerEvent e, ProjectEntry p)
    {
        e.StopPropagation();
        _ = Store.RelocateProjectAsync(p.Id);
    }

    void OnProjectNewSession(PointerEvent e, ProjectSessionGroup g)
    {
        e.StopPropagation();
        Store.NewSessionForProject(g.Project?.Id ?? g.Path);
    }

    sealed record SessionGroup(string Name, string Path, string Branch, IReadOnlyList<ChatSession> Sessions);

    IReadOnlyList<SessionGroup> ProjectGroups()
    {
        var groups = new List<SessionGroup>();
        foreach (var s in Store.Sessions.Value)
        {
            if (s.Archived.Value) continue;
            string ws = s.Workspace.Value;
            string name = ws.TrimEnd('\\', '/');
            int i = name.LastIndexOfAny(['\\', '/']);
            name = i >= 0 && i < name.Length - 1 ? name[(i + 1)..] : name;
            if (name.Length == 0) name = "workspace";
            int idx = groups.FindIndex(g => g.Path == ws);
            if (idx < 0)
            {
                groups.Add(new SessionGroup(name, ws, s.Branch.Value, [s]));
            }
            else
            {
                var g = groups[idx];
                var list = new List<ChatSession>(g.Sessions) { s };
                groups[idx] = g with { Sessions = list };
            }
        }
        return groups;
    }

    bool IsChatWindowOpen(ChatSession s)
    {
        if (Store.IsSessionDetached(s.Id)) return true;
        var w = Store.Dock.Value.Find(s.WindowId);
        return w is not null && !w.Minimized;
    }

    string SessionRowClass(ChatSession s)
    {
        bool active = Store.ActiveChatId.Value == s.Id;
        bool detached = Store.IsSessionDetached(s.Id);
        var w = Store.Dock.Value.Find(s.WindowId);
        bool visible = detached || (w is not null && !w.Minimized);
        return "sess-row" + (active ? " is-active" : "") + (visible ? " is-open" : "") + (w is { Minimized: true } ? " is-min" : "") + (detached ? " is-detached" : "");
    }

    string SessionStatusTone(ChatSession s) => s.Status.Value switch
    {
        SessionStatus.Running => "run",
        SessionStatus.Error => "err",
        SessionStatus.Idle => "idle",
        _ => "ok",
    };

    string SessionStatusText(ChatSession s) => s.Status.Value switch
    {
        SessionStatus.Running => T("session.status.running"),
        SessionStatus.Error => T("session.status.error"),
        SessionStatus.Idle => T("session.status.idle"),
        _ => T("session.status.done"),
    };

    string SideBackendClass(BackendInfo b)
    {
        string cls = "side-backend-chip";
        if (Store.ActiveBackendId.Value == b.Id) cls += " is-on";
        if (!b.Installed && !b.IsDemo) cls += " is-off";
        return cls;
    }

    // ---------------------------------------------------------------- rail / dock helpers

    sealed record RailItem(string Tool, string Label, string Icon, int Count);

    IReadOnlyList<RailItem> RailItems()
    {
        var s = Store.ActiveChat;
        int changes = Store.CurrentChanges().Count;
        int agents = s is null ? 0 : 1 + s.Items.Value.Count(i => i.Kind == ItemKind.Subagent);
        // 右侧工具栏顺序：changes / git / files / extensions / tools / agents / usage / terminal
        return
        [
            new("changes", T("tool.changes"), "file-diff", changes),
            new("git", T("tool.git"), "git-branch", Store.Git.Value.Files.Count),
            new("files", T("tool.files"), "folder", 0),
            new("extensions", T("tool.extensions"), "layers", 0),
            new("tools", T("tool.tools"), "wrench", 0),
            new("agents", T("tool.agents"), "bot", agents),
            new("usage", T("tool.usage"), "bar-chart", 0),
            new("terminal", T("tool.terminal"), "terminal", 0),
        ];
    }

    string RailClass(RailItem r)
    {
        bool detached = Store.IsToolDetached(r.Tool);
        bool active = !detached && (r.Tool == "terminal" ? Store.BottomOpen.Value : (Store.RightOpen.Value && Store.RightTool.Value == r.Tool));
        return "rail-btn" + (active ? " is-on" : "") + (detached ? " is-detached" : "") + (r.Tool == "terminal" ? " rail-btn-bottom" : "");
    }

    void OpenLink(string url)
    {
        // 仅允许 http/https 外部链接，避免 file:/自定义协议经系统 Shell 启动本地程序。
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return;
        try { if (Platform is not null) _ = Platform.Launcher.LaunchUriAsync(uri); }
        catch { }
    }

    void OnRailClick(RailItem r)
    {
        if (Store.IsToolDetached(r.Tool))
        {
            Store.ActivateDetachedTool(r.Tool);
            return;
        }
        if (r.Tool == "terminal") Store.ToggleBottom();
        else
        {
            Store.ToggleTool(r.Tool);
            if (r.Tool == "files") _ = Store.EnsureWorkspaceFilesLoadedAsync();
            else if (r.Tool == "extensions") _ = Store.EnsureExtensionsLoadedAsync();
            else if (r.Tool == "tools") _ = Store.EnsureToolHubLoadedAsync();
        }
    }

    string RightToolTitle() => Store.RightTool.Value switch
    {
        "git" => T("dock.git.title"),
        "changes" => T("dock.changes.title"),
        "files" => T("dock.files.title"),
        "extensions" => T("dock.extensions.title"),
        "tools" => T("dock.tools.title"),
        "agents" => T("dock.agents.title"),
        "usage" => T("dock.usage.title"),
        _ => T("dock.default.title"),
    };

    string RightToolIcon() => Store.RightTool.Value switch
    {
        "git" => "git-branch",
        "changes" => "file-diff",
        "files" => "folder",
        "extensions" => "layers",
        "tools" => "wrench",
        "agents" => "bot",
        "usage" => "bar-chart",
        _ => "wrench",
    };

    // ---------------------------------------------------------------- status / dialogs

    string HostStatusText() =>
        Store.CanRunProcesses ? T("status.ready.host") : T("status.ready.browser");

    string TotalTokensText() => AppStore.FmtTokens(Store.Sessions.Value.Sum(s => s.Usage.Value.TotalTokens));

    // ---------------------------------------------------------------- tabs / dialogs helpers

    string TabClass(DockWindow w)
    {
        string cls = "tab acc-tab-" + w.Accent;
        if (w.Id == Store.Dock.Value.ActiveId) cls += " is-active";
        if (w.Minimized) cls += " is-min";
        if (w.Floating) cls += " is-float";
        return cls;
    }

    void SetTheme(bool dark) => Store.SetDark(dark);

    string ThemeCardClass(bool dark) => "theme-card" + (Store.Dark.Value == dark ? " is-on" : "");

    string BackendFootNote() => Store.CanRunProcesses
        ? T("status.foot.local")
        : T("status.foot.demo");

    string UpdateStatusText()
    {
        if (!Store.SupportsAutoUpdate)
            return T("settings.update.status.browser");
        if (Store.UpdateChecking.Value) return T("settings.update.status.checking");
        if (Store.UpdateInstalling.Value) return T("settings.update.status.installing");
        if (Store.UpdateDownloading.Value) return TFormat("settings.update.status.downloading", Store.UpdateProgress.Value);
        if (Store.UpdateReadyPath.Value.Length > 0) return T("settings.update.status.ready");
        if (Store.UpdateMessage.Value.Length > 0) return Store.UpdateMessage.Value;
        return Store.UpdateAutoCheck.Value ? T("settings.update.status.autoOn") : T("settings.update.status.autoOff");
    }

    string UpdateReleaseMeta(UpdateRelease rel)
    {
        string date = string.Empty;
        if (DateTimeOffset.TryParse(rel.PublishedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var published))
            date = published.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string size = string.Empty;
        if (rel.SizeBytes > 0)
            size = (rel.SizeBytes / 1024d / 1024d).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
        if (date.Length > 0 && size.Length > 0) return TFormat("settings.update.meta.published", date, size);
        if (date.Length > 0) return TFormat("settings.update.meta.publishedOnly", date);
        if (size.Length > 0) return TFormat("settings.update.meta.size", size);
        return "GitHub Releases";
    }

    void CloseDialogBackdrop()
    {
        Store.CloseDialog();
    }

    void OpenSettings()
    {
        _settingsResetConfirm.Value = false;
        Store.OpenDialog("settings");
    }

    void OpenSettingsUpdate()
    {
        _settingsResetConfirm.Value = false;
        SetSettingsTab("update");
        Store.OpenDialog("settings");
    }

    string ShortBackend(BackendInfo b) => b.Id switch
    {
        AgentEventParser.BackendOpenCode => "OpenCode",
        AgentEventParser.BackendClaude => "Claude",
        AgentEventParser.BackendCodex => "Codex",
        _ => "Demo",
    };

    string ToolIconFor(WindowKind kind) => kind switch
    {
        WindowKind.Git => "git-branch",
        WindowKind.Changes => "file-diff",
        WindowKind.Agents => "bot",
        WindowKind.Usage => "bar-chart",
        WindowKind.Terminal => "terminal",
        WindowKind.Files => "folder",
        WindowKind.Extensions => "layers",
        WindowKind.Tools => "wrench",
        _ => "sparkles",
    };

    void StopDialogClick(PointerEvent e) => e.StopPropagation();
}
