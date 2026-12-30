using System;
using System.Collections.Generic;
using AwaDock.Core;
using AwaDock.Stores;

namespace AwaDock.Services;

/// <summary>
/// v3.0 自定义窗口外壳控制器：把 AppStore 的窗口偏好（样式 / 停靠角落 / 置顶 / 主题）
/// 同步到 IWindowShellHost；同时在 MainView 的标题栏 / 边缘拖拽 / 窗口按钮与后续托盘之间解耦。
/// Headless / Browser 下无真实 UIHost 时使用 NullWindowShellHost，可安全降级。
/// </summary>
public sealed class WindowShellController : IDisposable
{
    const double GlassCornerRadius = 10d;

    readonly AppStore _store;
    readonly IWindowShellHost _host;
    string _lastStyle = string.Empty;
    string _lastCorner = WindowDockMath.CornerNone;
    bool _hasTheme;
    bool _lastDark;
    bool _hasTopmost;
    bool _lastTopmost;
    bool _attached;
    bool _disposed;

    public WindowShellController(AppStore store, IWindowShellHost? host = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _host = host ?? NullWindowShellHost.Instance;
    }

    public IWindowShellHost Host => _host;
    public bool IsMaximized => SafeIsMaximized();

    public void Attach()
    {
        if (_disposed || _attached) return;
        _attached = true;
        _store.WindowShellPreferencesChanged += OnPreferencesChanged;
        try { _host.MaximizedChanged += OnMaximizedChanged; } catch { }
        _store.AttachWindowShellController(this);
        SyncMaximized();
        // 启动恢复在窗口真正可见后应用，避免无边框窗口先闪烁再贴角。
        _host.InvokeWhenVisible(() => ApplyAll(initial: true));
    }

    void OnPreferencesChanged()
    {
        if (_disposed) return;
        _host.InvokeWhenVisible(() => ApplyAll(initial: false));
    }

    void OnMaximizedChanged(bool maximized)
    {
        if (_disposed) return;
        if (_store.WindowMaximized.Value != maximized)
            _store.WindowMaximized.Value = maximized;
    }

    void SyncMaximized()
    {
        bool max = SafeIsMaximized();
        if (_store.WindowMaximized.Value != max)
            _store.WindowMaximized.Value = max;
    }

    bool SafeIsMaximized()
    {
        try { return _host.IsMaximized; }
        catch { return false; }
    }

    void ApplyAll(bool initial)
    {
        if (_disposed) return;
        ApplyStyle(initial);
        ApplyTheme(initial);
        ApplyTopmost(initial);
        ApplyCorner(initial);
    }

    void ApplyStyle(bool initial)
    {
        string style = AppStore.NormalizeWindowStyle(_store.WindowStyle.Value);
        bool glass = false;
        bool applied = false;
        try
        {
            if (!initial && string.Equals(style, _lastStyle, StringComparison.Ordinal))
                applied = true;
            else
            {
                if (style == AppStore.WindowStyleSolid)
                {
                    _host.SetBackdrop(WindowShellBackdrop.None);
                    glass = false;
                }
                else
                {
                    var wanted = style == AppStore.WindowStyleAcrylic
                        ? WindowShellBackdrop.Acrylic
                        : WindowShellBackdrop.Mica;
                    glass = _host.SetBackdrop(wanted);
                    if (!glass)
                    {
                        // 平台不支持所选 backdrop：安全回退经典纯色，不抛出异常。
                        try { _host.SetBackdrop(WindowShellBackdrop.None); } catch { }
                    }
                }
                _lastStyle = style;
                applied = true;
            }
        }
        catch
        {
            glass = false;
            try { _host.SetBackdrop(WindowShellBackdrop.None); } catch { }
        }
        if (initial || applied)
        {
            try { _host.SetCornerPreference(WindowShellCornerPreference.Round); } catch { }
            try { _host.SetBackdropCornerRadius(glass ? GlassCornerRadius : 0d); } catch { }
        }
        if (_store.WindowGlassActive.Value != glass)
            _store.WindowGlassActive.Value = glass;
    }

    void ApplyTheme(bool initial)
    {
        bool dark = _store.Dark.Value;
        if (!initial && _hasTheme && dark == _lastDark) return;
        _hasTheme = true;
        _lastDark = dark;
        try { _host.SetTheme(dark); } catch { }
    }

    void ApplyTopmost(bool initial)
    {
        bool topmost = _store.WindowTopmost.Value;
        if (!initial && _hasTopmost && topmost == _lastTopmost) return;
        _hasTopmost = true;
        _lastTopmost = topmost;
        try { _host.SetTopmost(topmost); } catch { }
    }

    void ApplyCorner(bool initial)
    {
        string cornerKey = AppStore.NormalizeWindowCorner(_store.WindowCorner.Value);
        bool changed = !string.Equals(cornerKey, _lastCorner, StringComparison.Ordinal);
        _lastCorner = cornerKey;
        if (cornerKey == WindowDockMath.CornerNone) return;
        if (!initial && !changed) return;
        if (!WindowDockMath.TryParseCorner(cornerKey, out WindowDockCorner corner) || corner == WindowDockCorner.None)
            return;
        try
        {
            var current = _host.Bounds;
            var areas = _host.WorkAreas;
            if (areas is null || areas.Count == 0)
            {
                // 无法获取工作区（例如 Headless 空实现）时不移动窗口。
                if (!_host.IsAvailable) return;
            }
            var coreAreas = new List<WindowRect>(areas?.Count ?? 0);
            if (areas is not null)
            {
                for (int i = 0; i < areas.Count; i++)
                {
                    var a = areas[i];
                    coreAreas.Add(new WindowRect(a.X, a.Y, a.Width, a.Height));
                }
            }
            var currentRect = new WindowRect(current.X, current.Y, current.Width, current.Height);
            var work = WindowDockMath.ChooseWorkArea(coreAreas, currentRect);
            var docked = WindowDockMath.DockToCorner(work, currentRect.X, currentRect.Y, currentRect.Width, currentRect.Height, corner);
            _host.SetBounds(new WindowShellRect(docked.X, docked.Y, docked.Width, docked.Height));
        }
        catch { }
    }

    public void Minimize()
    {
        if (_disposed) return;
        try { _host.Minimize(); } catch { }
    }

    public void ToggleMaximize()
    {
        if (_disposed) return;
        try { _host.ToggleMaximize(); } catch { }
        SyncMaximized();
    }

    public void Close()
    {
        if (_disposed) return;
        try { _host.Close(); } catch { }
    }

    public void Activate()
    {
        if (_disposed) return;
        try { _host.Activate(); } catch { }
    }

    public void ShowMainWindow()
    {
        if (_disposed) return;
        try { _host.ShowMainWindow(); } catch { }
        SyncMaximized();
    }

    public bool BeginDragMove()
    {
        if (_disposed) return false;
        try { return _host.BeginDragMove(); }
        catch { return false; }
    }

    public bool BeginDragResize(WindowShellResizeEdge edge)
    {
        if (_disposed) return false;
        try { return _host.BeginDragResize(edge); }
        catch { return false; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_attached)
        {
            try { _store.WindowShellPreferencesChanged -= OnPreferencesChanged; } catch { }
            try { _host.MaximizedChanged -= OnMaximizedChanged; } catch { }
            _store.AttachWindowShellController(null, this);
            _attached = false;
        }
    }
}
