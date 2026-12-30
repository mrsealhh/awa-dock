using System;
using System.Collections.Generic;
using AwaDock.Components;
using AwaDock.Core;
using AwaDock.Stores;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwaDock.Services;

/// <summary>
/// Desktop 会话 / 工具独立 OS 窗口宿主：使用 AwAUI 多窗口 API 为每个 sessionId / tool 创建单例顶层 Window。
/// 窗口为无边框 / 可缩放 / 任务栏独立项，自绘标题栏通过 Window.BeginDragMove 拖拽，
/// 边缘缩放复用 <see cref="WindowResizeHitTest"/> + Window.NonClientHitTest。
/// 仅在存在多窗口 Application 时工作；Headless / Browser 由 NullSessionWindowHost 降级。
/// </summary>
public sealed class AwAuiSessionWindowHost : ISessionWindowHost, IDisposable
{
    public const double DefaultWidth = 760d;
    public const double DefaultHeight = 760d;
    public const double DefaultMinWidth = 520d;
    public const double DefaultMinHeight = 480d;
    public const double ToolDefaultWidth = 760d;
    public const double ToolDefaultHeight = 760d;
    public const double ToolTerminalWidth = 860d;
    public const double ToolTerminalHeight = 540d;
    public const double ToolMinWidth = 520d;
    public const double ToolMinHeight = 420d;
    const double CornerRadius = 10d;
    const double CascadeStep = 28d;
    const double GridOffset = 72d;

    sealed class Entry
    {
        public required string Key { get; init; }
        public required Window Window { get; init; }
        public required State<bool> Maximized { get; init; }
        public required AppStore Store { get; init; }
        public required Action<Window> ClosedHandler { get; init; }
        public required Action<Window> StateChangedHandler { get; init; }
        public required Action PreferencesHandler { get; init; }
        public IDisposable? TitleEffect { get; set; }
        public Bitmap? Icon { get; set; }
    }

    readonly PlatformServices? _platform;
    readonly Dictionary<string, Entry> _windows = new(StringComparer.Ordinal);
    int _cascadeIndex;
    bool _disposed;

    public AwAuiSessionWindowHost(PlatformServices? platform = null)
    {
        _platform = platform;
    }

    static string SessionKey(string sessionId) => "session:" + sessionId;

    static string ToolKey(string tool) => "tool:" + tool;

    public bool IsSupported
    {
        get
        {
            if (_disposed) return false;
            try
            {
                var app = Application.Current;
                return app is not null && app.WindowManager?.SupportsMultipleWindows == true;
            }
            catch
            {
                return false;
            }
        }
    }

    public bool IsOpen(string sessionId)
    {
        if (_disposed || string.IsNullOrEmpty(sessionId)) return false;
        return IsEntryOpen(SessionKey(sessionId));
    }

    public bool IsToolOpen(string tool)
    {
        if (_disposed || string.IsNullOrEmpty(tool)) return false;
        return IsEntryOpen(ToolKey(tool));
    }

    bool IsEntryOpen(string key)
    {
        if (!_windows.TryGetValue(key, out var entry)) return false;
        try { return !entry.Window.IsClosed; }
        catch { return false; }
    }

    public bool ShowSession(AppStore store, string sessionId)
    {
        if (_disposed || store is null || string.IsNullOrEmpty(sessionId)) return false;
        if (!IsSupported) return false;
        var session = store.Session(sessionId);
        if (session is null) return false;

        string key = SessionKey(sessionId);
        if (_windows.TryGetValue(key, out var existing))
        {
            if (IsOpen(sessionId))
            {
                BringToFront(existing.Window);
                return true;
            }
            FinalizeEntry(existing);
        }

        var placement = ComputePlacement(store, DefaultWidth, DefaultHeight);
        float width = (float)placement.Width;
        float height = (float)placement.Height;
        float x = (float)placement.X;
        float y = (float)placement.Y;

        var options = new WindowOptions
        {
            Title = session.Title.Value,
            Size = new Size(width, height),
            Resizable = true,
            MinWidth = DefaultMinWidth,
            MinHeight = DefaultMinHeight,
            Position = new Point(x, y),
            StartupLocation = WindowStartupLocation.Manual,
            ShowInTaskbar = true,
            ShowActivated = true,
            CanActivate = true,
            Topmost = false,
            Decorations = WindowDecorations.None,
            Backdrop = ResolveBackdrop(store),
            BackdropCornerRadius = ResolveCornerRadius(store),
            CornerPreference = WindowCornerPreference.Round,
            Theme = store.Dark.Value ? WindowTheme.Dark : WindowTheme.Light,
            TextAntialiasing = TextAntialiasingMode.Auto,
        };
        try { options.Icon = AppIconAssets.TryCreateBitmap(); } catch { }

        var content = new DetachedSessionWindow
        {
            Store = store,
            SessionId = sessionId,
        };
        var window = new Window(options)
        {
            Key = "awadock.session." + sessionId,
            Content = content,
        };

        Entry? entry = null;
        Action<Window>? closedHandler = null;
        Action<Window>? stateHandler = null;
        Action? prefsHandler = null;
        closedHandler = w =>
        {
            if (entry is null) return;
            if (_windows.TryGetValue(key, out var current) && ReferenceEquals(current, entry))
                _windows.Remove(key);
            Unsubscribe(entry);
            try { entry.Store.DetachedWindowClosed(sessionId); } catch { }
            try { entry.Icon?.Dispose(); } catch { }
            entry.Icon = null;
        };
        stateHandler = w =>
        {
            if (entry is null) return;
            try { content.Maximized.Value = w.WindowState == WindowState.Maximized; } catch { }
        };
        prefsHandler = () =>
        {
            if (entry is null) return;
            ApplyAppearance(entry.Window, entry.Store);
        };

        entry = new Entry
        {
            Key = key,
            Window = window,
            Maximized = content.Maximized,
            Store = store,
            ClosedHandler = closedHandler,
            StateChangedHandler = stateHandler,
            PreferencesHandler = prefsHandler,
            Icon = options.Icon,
        };

        content.DragMoveRequested = () =>
        {
            try { window.BeginDragMove(); } catch { }
        };
        content.MinimizeRequested = () =>
        {
            try { window.Minimize(); } catch { }
        };
        content.ToggleMaximizeRequested = () =>
        {
            try { window.ToggleMaximize(); } catch { }
        };
        content.CloseRequested = () =>
        {
            try { store.CloseDetachedSession(sessionId); } catch { }
        };
        content.ReattachRequested = () =>
        {
            try { store.ReattachSession(sessionId); } catch { }
        };

        window.NonClientHitTest = point =>
        {
            if (_disposed) return WindowHitTestKind.Client;
            bool maximized = false;
            try { maximized = window.WindowState == WindowState.Maximized || window.IsMaximized; } catch { }
            double w = 0, h = 0;
            try
            {
                var size = window.ClientSize;
                w = size.Width;
                h = size.Height;
            }
            catch { }
            return WindowResizeHitTest.Resolve(point.X, point.Y, w, h, maximized);
        };

        window.Closed += closedHandler;
        window.StateChanged += stateHandler;
        try { store.WindowShellPreferencesChanged += prefsHandler; } catch { }

        try
        {
            var sessionState = store.Session(sessionId);
            if (sessionState is not null)
            {
                entry.TitleEffect = Reactive.Effect(() =>
                {
                    string title = sessionState.Title.Value;
                    try { window.Title = string.IsNullOrWhiteSpace(title) ? "AwaDock" : title; } catch { }
                });
            }
        }
        catch { }

        _windows[key] = entry;
        try
        {
            ApplyAppearance(window, store);
            window.Show();
            try { window.Activate(); } catch { }
            _cascadeIndex++;
            return true;
        }
        catch
        {
            try { if (!window.IsClosed) window.Close(); } catch { }
            if (_windows.TryGetValue(key, out var current) && ReferenceEquals(current, entry))
                _windows.Remove(key);
            Unsubscribe(entry);
            try { entry.Icon?.Dispose(); } catch { }
            entry.Icon = null;
            return false;
        }
    }

    public bool ShowTool(AppStore store, string tool)
    {
        if (_disposed || store is null || string.IsNullOrEmpty(tool)) return false;
        if (!IsSupported) return false;
        if (!AppStore.TryGetToolWindow(tool, out _, out _, out _)) return false;

        string key = ToolKey(tool);
        if (_windows.TryGetValue(key, out var existing))
        {
            if (IsToolOpen(tool))
            {
                BringToFront(existing.Window);
                return true;
            }
            FinalizeEntry(existing);
        }

        double defaultWidth = tool == "terminal" ? ToolTerminalWidth : ToolDefaultWidth;
        double defaultHeight = tool == "terminal" ? ToolTerminalHeight : ToolDefaultHeight;
        var placement = ComputePlacement(store, defaultWidth, defaultHeight);
        float width = (float)placement.Width;
        float height = (float)placement.Height;
        float x = (float)placement.X;
        float y = (float)placement.Y;

        var options = new WindowOptions
        {
            Title = store.ToolWindowTitle(tool),
            Size = new Size(width, height),
            Resizable = true,
            MinWidth = ToolMinWidth,
            MinHeight = ToolMinHeight,
            Position = new Point(x, y),
            StartupLocation = WindowStartupLocation.Manual,
            ShowInTaskbar = true,
            ShowActivated = true,
            CanActivate = true,
            Topmost = false,
            Decorations = WindowDecorations.None,
            Backdrop = ResolveBackdrop(store),
            BackdropCornerRadius = ResolveCornerRadius(store),
            CornerPreference = WindowCornerPreference.Round,
            Theme = store.Dark.Value ? WindowTheme.Dark : WindowTheme.Light,
            TextAntialiasing = TextAntialiasingMode.Auto,
        };
        try { options.Icon = AppIconAssets.TryCreateBitmap(); } catch { }

        var content = new DetachedToolWindow
        {
            Store = store,
            Tool = tool,
        };
        var window = new Window(options)
        {
            Key = "awadock.tool." + tool,
            Content = content,
        };

        Entry? entry = null;
        Action<Window>? closedHandler = null;
        Action<Window>? stateHandler = null;
        Action? prefsHandler = null;
        closedHandler = w =>
        {
            if (entry is null) return;
            if (_windows.TryGetValue(key, out var current) && ReferenceEquals(current, entry))
                _windows.Remove(key);
            Unsubscribe(entry);
            try { entry.Store.DetachedToolWindowClosed(tool); } catch { }
            try { entry.Icon?.Dispose(); } catch { }
            entry.Icon = null;
        };
        stateHandler = w =>
        {
            if (entry is null) return;
            try { content.Maximized.Value = w.WindowState == WindowState.Maximized; } catch { }
        };
        prefsHandler = () =>
        {
            if (entry is null) return;
            ApplyAppearance(entry.Window, entry.Store);
        };

        entry = new Entry
        {
            Key = key,
            Window = window,
            Maximized = content.Maximized,
            Store = store,
            ClosedHandler = closedHandler,
            StateChangedHandler = stateHandler,
            PreferencesHandler = prefsHandler,
            Icon = options.Icon,
        };

        content.DragMoveRequested = () =>
        {
            try { window.BeginDragMove(); } catch { }
        };
        content.MinimizeRequested = () =>
        {
            try { window.Minimize(); } catch { }
        };
        content.ToggleMaximizeRequested = () =>
        {
            try { window.ToggleMaximize(); } catch { }
        };
        content.CloseRequested = () =>
        {
            try { store.CloseDetachedTool(tool); } catch { }
        };
        content.ReattachRequested = () =>
        {
            try { store.ReattachTool(tool); } catch { }
        };

        window.NonClientHitTest = point =>
        {
            if (_disposed) return WindowHitTestKind.Client;
            bool maximized = false;
            try { maximized = window.WindowState == WindowState.Maximized || window.IsMaximized; } catch { }
            double w = 0, h = 0;
            try
            {
                var size = window.ClientSize;
                w = size.Width;
                h = size.Height;
            }
            catch { }
            return WindowResizeHitTest.Resolve(point.X, point.Y, w, h, maximized);
        };

        window.Closed += closedHandler;
        window.StateChanged += stateHandler;
        try { store.WindowShellPreferencesChanged += prefsHandler; } catch { }

        try
        {
            entry.TitleEffect = Reactive.Effect(() =>
            {
                string title = store.ToolWindowTitle(tool);
                try { window.Title = string.IsNullOrWhiteSpace(title) ? "AwaDock" : title; } catch { }
            });
        }
        catch { }

        _windows[key] = entry;
        try
        {
            ApplyAppearance(window, store);
            window.Show();
            try { window.Activate(); } catch { }
            _cascadeIndex++;
            return true;
        }
        catch
        {
            try { if (!window.IsClosed) window.Close(); } catch { }
            if (_windows.TryGetValue(key, out var current) && ReferenceEquals(current, entry))
                _windows.Remove(key);
            Unsubscribe(entry);
            try { entry.Icon?.Dispose(); } catch { }
            entry.Icon = null;
            return false;
        }
    }

    public bool ActivateSession(string sessionId)
    {
        if (_disposed || string.IsNullOrEmpty(sessionId)) return false;
        return ActivateEntry(SessionKey(sessionId));
    }

    public bool ActivateTool(string tool)
    {
        if (_disposed || string.IsNullOrEmpty(tool)) return false;
        return ActivateEntry(ToolKey(tool));
    }

    bool ActivateEntry(string key)
    {
        if (!_windows.TryGetValue(key, out var entry)) return false;
        try
        {
            if (entry.Window.IsClosed) return false;
        }
        catch { return false; }
        BringToFront(entry.Window);
        return true;
    }

    public bool CloseSession(string sessionId)
    {
        if (string.IsNullOrEmpty(sessionId)) return false;
        return CloseEntry(SessionKey(sessionId));
    }

    public bool CloseTool(string tool)
    {
        if (string.IsNullOrEmpty(tool)) return false;
        return CloseEntry(ToolKey(tool));
    }

    bool CloseEntry(string key)
    {
        if (!_windows.TryGetValue(key, out var entry)) return false;
        try
        {
            if (!entry.Window.IsClosed) entry.Window.Close();
        }
        catch { }
        bool closed = false;
        try { closed = entry.Window.IsClosed; } catch { }
        if (!_windows.ContainsKey(key) || closed)
        {
            if (_windows.TryGetValue(key, out var still) && ReferenceEquals(still, entry))
                _windows.Remove(key);
            Unsubscribe(entry);
            try { entry.Icon?.Dispose(); } catch { }
            entry.Icon = null;
        }
        return closed;
    }

    public void CloseAll()
    {
        if (_windows.Count == 0) return;
        Entry[] entries;
        var list = new List<Entry>(_windows.Count);
        foreach (var kv in _windows) list.Add(kv.Value);
        entries = list.ToArray();
        _windows.Clear();
        foreach (var entry in entries)
        {
            Unsubscribe(entry);
            try
            {
                if (!entry.Window.IsClosed) entry.Window.Close();
            }
            catch { }
            try { entry.Icon?.Dispose(); } catch { }
            entry.Icon = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CloseAll();
    }

    void FinalizeEntry(Entry entry)
    {
        if (_windows.TryGetValue(entry.Key, out var current) && ReferenceEquals(current, entry))
            _windows.Remove(entry.Key);
        Unsubscribe(entry);
        try { entry.Icon?.Dispose(); } catch { }
        entry.Icon = null;
    }

    void Unsubscribe(Entry entry)
    {
        try { entry.Window.Closed -= entry.ClosedHandler; } catch { }
        try { entry.Window.StateChanged -= entry.StateChangedHandler; } catch { }
        try { entry.Store.WindowShellPreferencesChanged -= entry.PreferencesHandler; } catch { }
        try { entry.TitleEffect?.Dispose(); } catch { }
        entry.TitleEffect = null;
    }

    static void BringToFront(Window window)
    {
        try
        {
            if (window.IsClosed) return;
            window.BringToFront();
        }
        catch
        {
            try { window.Activate(); } catch { }
        }
    }

    static WindowBackdrop ResolveBackdrop(AppStore store)
    {
        string style = AppStore.NormalizeWindowStyle(store.WindowStyle.Value);
        return style switch
        {
            AppStore.WindowStyleAcrylic => WindowBackdrop.Acrylic,
            AppStore.WindowStyleSolid => WindowBackdrop.None,
            _ => WindowBackdrop.Mica,
        };
    }

    static double ResolveCornerRadius(AppStore store) =>
        AppStore.NormalizeWindowStyle(store.WindowStyle.Value) == AppStore.WindowStyleSolid ? 0d : CornerRadius;

    static void ApplyAppearance(Window window, AppStore store)
    {
        if (window is null || store is null) return;
        try
        {
            window.Theme = store.Dark.Value ? WindowTheme.Dark : WindowTheme.Light;
            window.Backdrop = ResolveBackdrop(store);
            window.BackdropCornerRadius = ResolveCornerRadius(store);
            window.CornerPreference = WindowCornerPreference.Round;
        }
        catch { }
    }

    WindowRect ComputePlacement(AppStore store, double width, double height)
    {
        var areas = ReadWorkAreas();
        var main = ReadMainWindowRect();
        double cascade = (_cascadeIndex % 8) * CascadeStep;
        double x, y;
        if (main is { } m)
        {
            x = m.X + GridOffset + cascade;
            y = m.Y + 56d + cascade;
        }
        else if (areas.Count > 0)
        {
            var area = areas[0];
            x = area.X + Math.Max(0, (area.Width - width) / 2d) + cascade;
            y = area.Y + Math.Max(0, (area.Height - height) / 2d) + cascade;
        }
        else
        {
            x = 120d + cascade;
            y = 90d + cascade;
        }
        var candidate = new WindowRect(x, y, width, height);
        if (areas.Count > 0)
        {
            var work = WindowDockMath.ChooseWorkArea(areas, candidate);
            candidate = WindowDockMath.ClampToWorkArea(candidate, work);
        }
        return candidate;
    }

    WindowRect? ReadMainWindowRect()
    {
        try
        {
            var main = Application.Current?.WindowManager?.MainWindow;
            if (main is null || main.IsClosed) return null;
            var p = main.Position;
            var s = main.ClientSize;
            if (!IsFinite(p.X) || !IsFinite(p.Y) || s.Width <= 0 || s.Height <= 0) return null;
            return new WindowRect(p.X, p.Y, s.Width, s.Height);
        }
        catch
        {
            return null;
        }
    }

    List<WindowRect> ReadWorkAreas()
    {
        var list = new List<WindowRect>();
        try
        {
            Screens? screens = null;
            try { screens = _platform?.Screens; } catch { }
            if (screens is null || !screens.IsSupported)
            {
                try { screens = Application.Current?.Platform?.Screens; } catch { }
            }
            if (screens is null || !screens.IsSupported) return list;
            var all = screens.All;
            if (all is null) return list;
            for (int i = 0; i < all.Count; i++)
            {
                var wa = all[i].WorkingArea;
                if (wa.Width > 0 && wa.Height > 0 && IsFinite(wa.X) && IsFinite(wa.Y) && IsFinite(wa.Width) && IsFinite(wa.Height))
                    list.Add(new WindowRect(wa.X, wa.Y, wa.Width, wa.Height));
            }
        }
        catch { }
        return list;
    }

    static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
}
