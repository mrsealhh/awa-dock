using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwaDock.Services;

/// <summary>
/// 真实桌面窗口外壳：包装 AwAUI.UIHost / WindowImpl，把窗口动作映射到 0.3.8 公开 API。
/// 仅持有 UIHost 引用，不解耦 MainView 与 Desktop 工程；卸载时由 controller 负责解绑。
/// </summary>
public sealed class AwAuiWindowShellHost : IWindowShellHost, IDisposable
{
    readonly UIHost _host;
    readonly WindowImpl _window;
    readonly List<Action> _pendingVisible = new();
    readonly Func<Point, WindowHitTestKind> _nonClientHitTest;
    bool _disposed;
    bool _frameHooked;

    public AwAuiWindowShellHost(UIHost host)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _window = host.Window ?? throw new ArgumentException("UIHost has no native window", nameof(host));
        _nonClientHitTest = ResolveNonClientHitTest;
        try { _host.NonClientHitTest = _nonClientHitTest; } catch { }
        try { _host.WindowStateChanged += OnHostWindowStateChanged; } catch { }
        try
        {
            _host.FrameCompleted += OnHostFrameCompleted;
            _frameHooked = true;
        }
        catch { }
    }

    public bool IsAvailable => !_disposed && _window is not null;
    public bool IsMaximized => WindowStateNow == WindowState.Maximized;

    WindowHitTestKind ResolveNonClientHitTest(Point point)
    {
        if (_disposed) return WindowHitTestKind.Client;
        if (WindowStateNow == WindowState.Maximized) return WindowHitTestKind.Client;
        Size size;
        try { size = _window.ClientSize; }
        catch { return WindowHitTestKind.Client; }
        return WindowResizeHitTest.Resolve(point.X, point.Y, size.Width, size.Height, maximized: false);
    }

    WindowState WindowStateNow
    {
        get
        {
            try { return _window.WindowState; }
            catch { return WindowState.Normal; }
        }
    }

    public WindowShellRect Bounds
    {
        get
        {
            try
            {
                var p = _window.Position;
                var s = _window.ClientSize;
                return new WindowShellRect(p.X, p.Y, s.Width, s.Height);
            }
            catch
            {
                return default;
            }
        }
    }

    public IReadOnlyList<WindowShellRect> WorkAreas
    {
        get
        {
            try
            {
                var screens = _window.Screens;
                if (screens is null || !screens.IsSupported) return Array.Empty<WindowShellRect>();
                var all = screens.All;
                if (all is null || all.Count == 0) return Array.Empty<WindowShellRect>();
                var list = new List<WindowShellRect>(all.Count);
                for (int i = 0; i < all.Count; i++)
                {
                    var wa = all[i].WorkingArea;
                    if (wa.Width > 0 && wa.Height > 0)
                        list.Add(new WindowShellRect(wa.X, wa.Y, wa.Width, wa.Height));
                }
                return list;
            }
            catch
            {
                return Array.Empty<WindowShellRect>();
            }
        }
    }

    public event Action<bool>? MaximizedChanged;

    void OnHostWindowStateChanged(WindowState state)
    {
        if (_disposed) return;
        try { MaximizedChanged?.Invoke(state == WindowState.Maximized); } catch { }
    }

    void OnHostFrameCompleted(UIHost host)
    {
        if (_disposed) return;
        if (_pendingVisible.Count == 0) return;
        bool visible = false;
        try { visible = _window.IsVisible; } catch { }
        if (!visible) return;
        FlushPendingVisible();
    }

    void FlushPendingVisible()
    {
        if (_pendingVisible.Count == 0) return;
        Action[] pending;
        lock (_pendingVisible) { pending = _pendingVisible.ToArray(); _pendingVisible.Clear(); }
        foreach (var action in pending)
        {
            try { action(); } catch { }
        }
    }

    public void InvokeWhenVisible(Action action)
    {
        if (action is null || _disposed) return;
        bool visible = false;
        try { visible = _window.IsVisible; } catch { }
        if (visible)
        {
            try { action(); } catch { }
            return;
        }
        lock (_pendingVisible) { _pendingVisible.Add(action); }
    }

    public void Minimize()
    {
        if (_disposed) return;
        try
        {
            var top = _host.TopLevel;
            if (top is not null) top.Minimize();
            else _window.SetWindowState(WindowState.Minimized);
        }
        catch
        {
            try { _window.SetWindowState(WindowState.Minimized); } catch { }
        }
    }

    public void ToggleMaximize()
    {
        if (_disposed) return;
        try
        {
            var top = _host.TopLevel;
            if (top is not null)
            {
                top.ToggleMaximize();
                return;
            }
        }
        catch { }
        try
        {
            _window.SetWindowState(IsMaximized ? WindowState.Normal : WindowState.Maximized);
        }
        catch { }
    }

    public void Close()
    {
        if (_disposed) return;
        try { _window.Close(); } catch { }
    }

    public void Activate()
    {
        if (_disposed) return;
        try { _window.Activate(); } catch { }
    }

    public void ShowMainWindow()
    {
        if (_disposed) return;
        try
        {
            var top = _host.TopLevel;
            if (top is not null)
            {
                // AwAUI Window.BringToFront：未展示先 Show、隐藏先 Show，最小化先还原，再 Activate。
                top.BringToFront();
                return;
            }
        }
        catch { }
        try
        {
            _window.Show();
            if (_window.WindowState == WindowState.Minimized)
                _window.SetWindowState(WindowState.Normal);
            _window.Activate();
        }
        catch { }
    }

    public bool BeginDragMove()
    {
        if (_disposed) return false;
        try
        {
            var top = _host.TopLevel;
            if (top is not null) return top.BeginDragMove();
        }
        catch { }
        return false;
    }

    public bool BeginDragResize(WindowShellResizeEdge edge)
    {
        if (_disposed) return false;
        WindowResizeEdge native = edge switch
        {
            WindowShellResizeEdge.North => WindowResizeEdge.North,
            WindowShellResizeEdge.South => WindowResizeEdge.South,
            WindowShellResizeEdge.West => WindowResizeEdge.West,
            WindowShellResizeEdge.East => WindowResizeEdge.East,
            WindowShellResizeEdge.NorthWest => WindowResizeEdge.NorthWest,
            WindowShellResizeEdge.NorthEast => WindowResizeEdge.NorthEast,
            WindowShellResizeEdge.SouthWest => WindowResizeEdge.SouthWest,
            WindowShellResizeEdge.SouthEast => WindowResizeEdge.SouthEast,
            _ => WindowResizeEdge.SouthEast,
        };
        try { return _window.BeginDragResize(native); }
        catch { return false; }
    }

    public void SetTopmost(bool topmost)
    {
        if (_disposed) return;
        try { _window.Topmost = topmost; } catch { }
    }

    public bool SetBackdrop(WindowShellBackdrop backdrop)
    {
        if (_disposed) return false;
        WindowBackdrop native = backdrop switch
        {
            WindowShellBackdrop.Mica => WindowBackdrop.Mica,
            WindowShellBackdrop.Acrylic => WindowBackdrop.Acrylic,
            _ => WindowBackdrop.None,
        };
        try { return _window.SetBackdrop(native); }
        catch { return false; }
    }

    public bool SetCornerPreference(WindowShellCornerPreference corner)
    {
        if (_disposed) return false;
        WindowCornerPreference native = corner switch
        {
            WindowShellCornerPreference.None => WindowCornerPreference.None,
            WindowShellCornerPreference.Round => WindowCornerPreference.Round,
            WindowShellCornerPreference.RoundSmall => WindowCornerPreference.RoundSmall,
            _ => WindowCornerPreference.Default,
        };
        try { return _window.SetCornerPreference(native); }
        catch { return false; }
    }

    public bool SetBackdropCornerRadius(double radius)
    {
        if (_disposed) return false;
        try { return _window.SetBackdropCornerRadius(radius); }
        catch { return false; }
    }

    public bool SetTheme(bool dark)
    {
        if (_disposed) return false;
        try { return _window.SetTheme(dark ? WindowTheme.Dark : WindowTheme.Light); }
        catch { return false; }
    }

    public void SetBounds(WindowShellRect bounds)
    {
        if (_disposed) return;
        try
        {
            if (_window.WindowState != WindowState.Normal)
                _window.SetWindowState(WindowState.Normal);
            _window.SetClientSize(new Size((float)Math.Max(0, bounds.Width), (float)Math.Max(0, bounds.Height)));
            _window.SetPosition(new Point((float)bounds.X, (float)bounds.Y));
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (ReferenceEquals(_host.NonClientHitTest, _nonClientHitTest))
                _host.NonClientHitTest = null;
        }
        catch { }
        try { _host.WindowStateChanged -= OnHostWindowStateChanged; } catch { }
        if (_frameHooked)
        {
            try { _host.FrameCompleted -= OnHostFrameCompleted; } catch { }
            _frameHooked = false;
        }
        lock (_pendingVisible) { _pendingVisible.Clear(); }
    }
}
