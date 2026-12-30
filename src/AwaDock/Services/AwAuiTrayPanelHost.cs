using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using AwaDock.Components;
using AwaDock.Core;
using AwaDock.Stores;
using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwaDock.Services;

/// <summary>
/// 桌面端托盘右键自绘卡片面板：用 AwAUI 多窗口创建一个无边框 / 透明 / 置顶 / 不占任务栏的小弹窗，
/// 内容为共享的 <see cref="TrayQuickPanel"/>。仅在真实桌面 Application 存在时构造；
/// Headless / 测试注入 fake <see cref="ITrayPanelHost"/>，不会真正创建弹窗。
/// </summary>
public sealed class AwAuiTrayPanelHost : ITrayPanelHost
{
    public const string PanelWindowKey = "awadock.tray.quickpanel";
    public const double PanelWidth = 388d;
    public const double PanelHeight = 612d;

    readonly PlatformServices? _platform;
    Window? _window;
    TrayQuickPanel? _panel;
    Action? _exitRequested;
    long _ignoreDeactivateUntil;
    bool _suppressDeactivate;
    bool _disposed;

    public AwAuiTrayPanelHost(PlatformServices? platform = null)
    {
        _platform = platform;
    }

    public bool IsSupported => !_disposed && Application.Current is not null;

    public bool IsOpen
    {
        get
        {
            if (_disposed) return false;
            try { return _window is { IsClosed: false, IsVisible: true }; }
            catch { return false; }
        }
    }

    public void Show(AppStore store, Action exitRequested, TrayInvokeEvent anchor)
    {
        if (_disposed || store is null) return;
        if (Application.Current is null) return;
        _exitRequested = exitRequested;

        EnsureWindow(store);
        var window = _window;
        if (window is null) return;

        try
        {
            window.Theme = store.Dark.Value ? WindowTheme.Dark : WindowTheme.Light;
            window.Backdrop = WindowBackdrop.Acrylic;
            window.CornerPreference = WindowCornerPreference.Round;
        }
        catch { }

        var placement = ComputePlacement(anchor);
        try
        {
            window.Resize(new Size((float)placement.Width, (float)placement.Height));
            window.Position = new Point((float)placement.X, (float)placement.Y);
        }
        catch { }

        // 刚弹出时自身激活切换可能触发一次 Deactivated，短暂忽略避免面板闪退。
        _ignoreDeactivateUntil = Environment.TickCount64 + 280;
        try
        {
            window.Show();
            window.Activate();
        }
        catch { }
    }

    public void Hide()
    {
        if (_disposed) return;
        _suppressDeactivate = true;
        try
        {
            if (_window is { IsClosed: false, IsVisible: true }) _window.Hide();
        }
        catch { }
        finally
        {
            _suppressDeactivate = false;
        }
    }

    public void Close()
    {
        var window = _window;
        DetachWindow();
        if (window is null) return;
        try
        {
            if (!window.IsClosed) window.Close();
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Close();
    }

    void EnsureWindow(AppStore store)
    {
        if (_window is not null && !_window.IsClosed) return;
        DetachWindow();

        var panel = new TrayQuickPanel
        {
            Store = store,
            CloseRequested = Hide,
            ExitRequested = () => _exitRequested?.Invoke(),
        };
        var options = new WindowOptions
        {
            Title = "AwaDock",
            Size = new Size((float)PanelWidth, (float)PanelHeight),
            Resizable = false,
            ShowInTaskbar = false,
            Topmost = true,
            StartupLocation = WindowStartupLocation.Manual,
            ShowActivated = true,
            CanActivate = true,
            Decorations = WindowDecorations.None,
            Backdrop = WindowBackdrop.Acrylic,
            BackdropCornerRadius = 16,
            CornerPreference = WindowCornerPreference.Round,
            Theme = store.Dark.Value ? WindowTheme.Dark : WindowTheme.Light,
            TextAntialiasing = TextAntialiasingMode.Auto,
        };
        var window = new Window(options)
        {
            Key = PanelWindowKey,
            Content = panel,
        };
        window.Deactivated += OnWindowDeactivated;
        window.Closed += OnWindowClosed;
        _window = window;
        _panel = panel;
    }

    void OnWindowDeactivated(Window window)
    {
        if (_disposed || _suppressDeactivate) return;
        if (!ReferenceEquals(window, _window)) return;
        if (Environment.TickCount64 < _ignoreDeactivateUntil) return;
        try
        {
            if (window.IsVisible && !window.IsActive) Hide();
        }
        catch { }
    }

    void OnWindowClosed(Window window)
    {
        if (ReferenceEquals(window, _window)) DetachWindow();
    }

    void DetachWindow()
    {
        var window = _window;
        _window = null;
        _panel = null;
        if (window is null) return;
        try { window.Deactivated -= OnWindowDeactivated; } catch { }
        try { window.Closed -= OnWindowClosed; } catch { }
    }

    TrayPanelPlacement ComputePlacement(TrayInvokeEvent anchor)
    {
        var screens = ReadScreens();
        return TrayPanelMath.PlaceNearAnchor(
            screens,
            anchor.X,
            anchor.Y,
            PanelWidth,
            PanelHeight);
    }

    List<TrayScreenInfo>? ReadScreens()
    {
        try
        {
            Screens? screens = null;
            try { screens = _platform?.Screens; } catch { }
            if (screens is null || !screens.IsSupported)
            {
                try { screens = Application.Current?.Platform?.Screens; } catch { }
            }
            if (screens is null || !screens.IsSupported)
            {
                try { screens = _window?.Screens; } catch { }
            }
            if (screens is null || !screens.IsSupported) return null;
            var all = screens.All;
            if (all is null || all.Count == 0) return null;
            var list = new List<TrayScreenInfo>(all.Count);
            for (int i = 0; i < all.Count; i++)
            {
                var s = all[i];
                var b = s.Bounds;
                var wa = s.WorkingArea;
                if (wa.Width <= 0 || wa.Height <= 0) continue;
                list.Add(new TrayScreenInfo(
                    new WindowRect(b.X, b.Y, b.Width, b.Height),
                    new WindowRect(wa.X, wa.Y, wa.Width, wa.Height),
                    s.Scaling));
            }
            return list.Count > 0 ? list : null;
        }
        catch
        {
            return null;
        }
    }
}
