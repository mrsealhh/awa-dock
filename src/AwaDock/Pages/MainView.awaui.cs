using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AwaDock.Components;
using AwaDock.Core;
using AwaDock.Stores;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwaDock.Pages;

public partial class MainView
{
    public AppStore Store { get; set; } = null!;

    readonly Ref<Element> _stageRef = new();
    readonly State<SnapZone> _snapZone = new(SnapZone.None);
    readonly State<string> _settingsTab = new("appearance");

    static readonly (string Key, string LabelKey, string Icon)[] SettingsTabDefs =
    [
        ("appearance", "settings.tab.appearance", "sparkles"),
        ("workspace", "settings.tab.workspace", "folder-open"),
        ("profiles", "settings.tab.profiles", "dock"),
        ("update", "settings.tab.update", "refresh"),
        ("shortcuts", "settings.tab.shortcuts", "command"),
        ("about", "settings.tab.about", "info"),
    ];

    sealed record SettingsTabItem(string Key, string Label, string Icon);

    IReadOnlyList<SettingsTabItem> SettingsTabs() =>
        SettingsTabDefs.Select(t => new SettingsTabItem(t.Key, T(t.LabelKey), t.Icon)).ToList();

    string SettingsTabClass(string key) => "settings-tab" + (_settingsTab.Value == key ? " is-active" : string.Empty);

    string SettingsPaneClass(string key) => "settings-pane" + (_settingsTab.Value == key ? " is-active" : string.Empty);

    void SetSettingsTab(string key)
    {
        if (SettingsTabDefs.Any(t => t.Key == key)) _settingsTab.Value = key;
    }
    UIRoot? _keyboardRoot;

    protected override void OnMount()
    {
        base.OnMount();
        Store.EnsureLocalizationLoaded();
        AttachKeyboard();
        Root?.RequestAfterLayout(AttachKeyboard);
    }

    protected override void OnUnmount()
    {
        if (_keyboardRoot is not null)
        {
            try { _keyboardRoot.Input.PreviewKeyDown -= OnGlobalPreviewKeyDown; } catch { }
            _keyboardRoot = null;
        }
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
    }

    void OnGlobalPreviewKeyDown(KeyEvent e)
    {
        if (e.IsComposing) return;
        bool primary = (e.Modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        bool shift = (e.Modifiers & KeyModifiers.Shift) != 0;
        bool isK = e.PhysicalKey == PhysicalKey.KeyK || string.Equals(e.Key, "k", StringComparison.OrdinalIgnoreCase);
        bool isP = e.PhysicalKey == PhysicalKey.KeyP || string.Equals(e.Key, "p", StringComparison.OrdinalIgnoreCase);
        bool isS = e.PhysicalKey == PhysicalKey.KeyS || string.Equals(e.Key, "s", StringComparison.OrdinalIgnoreCase);
        bool isEsc = e.PhysicalKey == PhysicalKey.Escape || e.Key is "Escape" or "Esc";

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
        }
    }

    enum DragMode { None, MoveWindow, ResizeWindow, SplitColumn, SplitRow }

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
    RectF _tileRect;
    double _downAbsX, _downAbsY;

    // ---------------------------------------------------------------- root / chrome helpers

    string T(string key) => Store.T(key);

    string TFormat(string key, params object?[] args) => Store.FormatT(key, args);

    string RootClass() => "dock-root" + (Store.Dark.Value ? " dark" : "");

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

    static string Pct(double v) => (v * 100d).ToString("0.###", CultureInfo.InvariantCulture);

    static string TileStyle(RectF r) =>
        $"left:calc({Pct(r.X)}% + 5px);top:calc({Pct(r.Y)}% + 5px);width:calc({Pct(r.W)}% - 10px);height:calc({Pct(r.H)}% - 10px);";

    static string FloatStyle(DockWindow w) =>
        $"left:{Pct(w.X)}%;top:{Pct(w.Y)}%;width:{Pct(w.W)}%;height:{Pct(w.H)}%;";

    // ---------------------------------------------------------------- tiles / tiles list

    sealed record TileRow(string Key, int Slot, RectF Rect, DockWindow? Window);

    IReadOnlyList<TileRow> Tiles()
    {
        var dock = Store.Dock.Value;
        var rects = DockEngine.Slots(dock);
        var list = new List<TileRow>(rects.Length);
        for (int i = 0; i < rects.Length; i++)
        {
            string? id = i < dock.Slots.Length ? dock.Slots[i] : null;
            var w = id is null ? null : dock.Find(id);
            if (w is { Minimized: true }) w = null;
            list.Add(new TileRow("slot" + i, i, rects[i], w));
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

    sealed record SplitRow(string Key, bool IsColumn, double Fraction, double X, double Y, double W, double H)
    {
        public string Style => IsColumn
            ? $"left:calc({Pct(X)}% - 5px);top:calc({Pct(Y)}% + 4px);width:10px;height:calc({Pct(H)}% - 8px);"
            : $"left:calc({Pct(X)}% + 4px);top:calc({Pct(Y)}% - 5px);width:calc({Pct(W)}% - 8px);height:10px;";
    }

    IReadOnlyList<SplitRow> Splitters()
    {
        var d = Store.Dock.Value;
        if (d.VisibleWindows().Count() < 2) return Array.Empty<SplitRow>();
        double c = d.ColSplit, r = d.RowSplit;
        var list = new List<SplitRow>();
        switch (d.Layout)
        {
            case StageLayout.Columns2:
                list.Add(new SplitRow("col", true, c, c, 0, 0, 1));
                break;
            case StageLayout.Rows2:
                list.Add(new SplitRow("row", false, r, 0, r, 1, 0));
                break;
            case StageLayout.LeftStackRight:
                list.Add(new SplitRow("col", true, c, c, 0, 0, 1));
                list.Add(new SplitRow("row", false, r, c, r, 1 - c, 0));
                break;
            case StageLayout.LeftRightStack:
                list.Add(new SplitRow("col", true, c, c, 0, 0, 1));
                list.Add(new SplitRow("row", false, r, 0, r, c, 0));
                break;
            case StageLayout.Quad:
                list.Add(new SplitRow("col", true, c, c, 0, 0, 1));
                list.Add(new SplitRow("row", false, r, 0, r, 1, 0));
                break;
        }
        return list;
    }

    sealed record SnapPreview(int Kind, string Style, string Label);

    SnapPreview? Preview()
    {
        var zone = _snapZone.Value;
        if (zone == SnapZone.None || _dragMode != DragMode.MoveWindow) return null;
        var r = DockEngine.ZoneRect(zone, 0.5, 0.5);
        string style = TileStyle(r);
        return new SnapPreview(1, style, SnapZoneLabel(zone));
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
        if (w.Floating)
        {
            _dragFromTile = false;
            _dragMoved = true;
            _tileRect = new RectF(w.X, w.Y, w.W, w.H);
            _grabFx = fx - w.X;
            _grabFy = fy - w.Y;
        }
        else
        {
            _dragFromTile = true;
            var rects = DockEngine.Slots(Store.Dock.Value);
            _tileRect = w.Slot >= 0 && w.Slot < rects.Length ? rects[w.Slot] : new RectF(w.X, w.Y, w.W, w.H);
            _grabFx = fx - _tileRect.X;
            _grabFy = fy - _tileRect.Y;
        }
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
        if (w is null) return;
        _origX = w.X;
        _origY = w.Y;
        _origW = w.W;
        _origH = w.H;
    }

    void OnSplitPointerDown(PointerEvent e, bool column)
    {
        if ((e.Button & PointerButtons.Left) == 0) return;
        e.PreventDefault();
        if (!CaptureStage(e)) return;
        _dragId = null;
        _dragMode = column ? DragMode.SplitColumn : DragMode.SplitRow;
        _dragMoved = true;
        _startFx = (e.Position.X - _stageLeft) / _stageWidth;
        _startFy = (e.Position.Y - _stageTop) / _stageHeight;
        _startSplit = column ? Store.Dock.Value.ColSplit : Store.Dock.Value.RowSplit;
    }

    void OnStagePointerMove(PointerEvent e)
    {
        if (_dragMode == DragMode.None) return;
        if (_stageWidth <= 1 || _stageHeight <= 1) return;
        double fx = (e.Position.X - _stageLeft) / _stageWidth;
        double fy = (e.Position.Y - _stageTop) / _stageHeight;

        switch (_dragMode)
        {
            case DragMode.MoveWindow when _dragId is not null:
            {
                if (_dragFromTile && !_dragMoved)
                {
                    double dx = e.Position.X - _downAbsX, dy = e.Position.Y - _downAbsY;
                    if (dx * dx + dy * dy < 36) return;
                    _dragMoved = true;
                    Store.FloatWindow(_dragId, _tileRect);
                }
                Store.MoveWindow(_dragId, fx - _grabFx, fy - _grabFy);
                _snapZone.Value = DockEngine.DetectZone(e.Position.X, e.Position.Y, _stageLeft, _stageTop, _stageWidth, _stageHeight);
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
                Store.SetSplit(_startSplit + (fx - _startFx), null);
                break;
            case DragMode.SplitRow:
                Store.SetSplit(null, _startSplit + (fy - _startFy));
                break;
        }
    }

    void OnStagePointerUp(PointerEvent e)
    {
        if (_dragMode == DragMode.None) return;
        var mode = _dragMode;
        string? id = _dragId;
        var zone = _snapZone.Value;
        bool moved = _dragMoved;
        ReleaseStage();
        _dragMode = DragMode.None;
        _dragId = null;
        _snapZone.Value = SnapZone.None;

        if (mode == DragMode.MoveWindow && id is not null)
        {
            if (zone != SnapZone.None) Store.SnapWindow(id, zone);
            else if (moved) Store.PersistLayout();
        }
        else if (mode is DragMode.ResizeWindow or DragMode.SplitColumn or DragMode.SplitRow)
        {
            Store.PersistLayout();
        }
    }

    void OnStagePointerCancel()
    {
        if (_dragMode == DragMode.None) return;
        ReleaseStage();
        _dragMode = DragMode.None;
        _dragId = null;
        _snapZone.Value = SnapZone.None;
        Store.PersistLayout();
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
        var w = Store.Dock.Value.Find(s.WindowId);
        return w is not null && !w.Minimized;
    }

    string SessionRowClass(ChatSession s)
    {
        bool active = Store.ActiveChatId.Value == s.Id;
        var w = Store.Dock.Value.Find(s.WindowId);
        bool visible = w is not null && !w.Minimized;
        return "sess-row" + (active ? " is-active" : "") + (visible ? " is-open" : "") + (w is { Minimized: true } ? " is-min" : "");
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
            new("tools", "工具索引", "wrench", 0),
            new("agents", T("tool.agents"), "bot", agents),
            new("usage", T("tool.usage"), "bar-chart", 0),
            new("terminal", T("tool.terminal"), "terminal", 0),
        ];
    }

    string RailClass(RailItem r)
    {
        bool active = r.Tool == "terminal" ? Store.BottomOpen.Value : (Store.RightOpen.Value && Store.RightTool.Value == r.Tool);
        return "rail-btn" + (active ? " is-on" : "") + (r.Tool == "terminal" ? " rail-btn-bottom" : "");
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
        "tools" => "工具索引",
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

    void SetTheme(bool dark)
    {
        Store.Dark.Value = dark;
        Store.PersistLayout();
    }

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

    void OpenSettings() => Store.OpenDialog("settings");

    void OpenSettingsUpdate()
    {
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
        _ => "sparkles",
    };

    void StopDialogClick(PointerEvent e) => e.StopPropagation();
}
