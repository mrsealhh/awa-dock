using System;
using AwaDock.Core;
using AwaDock.Services;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>
/// v3.0 自定义窗口外观与停靠偏好：样式（mica / acrylic / solid）、停靠角落（none / tl / tr / bl / br）、
/// 置顶（topmost）。状态由 AppStore 统一持有，MainView 与第二阶段托盘面板都通过同一组方法驱动窗口。
/// </summary>
public sealed partial class AppStore
{
    public const string PrefWindowCorner = "awadock.window.corner.v1";
    public const string PrefWindowTopmost = "awadock.window.topmost.v1";
    public const string PrefWindowStyle = "awadock.window.style.v1";

    public const string WindowStyleMica = "mica";
    public const string WindowStyleAcrylic = "acrylic";
    public const string WindowStyleSolid = "solid";

    public const string WindowCornerNone = WindowDockMath.CornerNone;
    public const string WindowCornerTopLeft = WindowDockMath.CornerTopLeft;
    public const string WindowCornerTopRight = WindowDockMath.CornerTopRight;
    public const string WindowCornerBottomLeft = WindowDockMath.CornerBottomLeft;
    public const string WindowCornerBottomRight = WindowDockMath.CornerBottomRight;

    public State<string> WindowStyle { get; } = new(WindowStyleMica);
    public State<string> WindowCorner { get; } = new(WindowCornerNone);
    public State<bool> WindowTopmost { get; } = new(false);
    /// <summary>当前平台实际生效的玻璃材质（不支持时回退纯色，由 WindowShellController 维护）。</summary>
    public State<bool> WindowGlassActive { get; } = new(false);
    public State<bool> WindowMaximized { get; } = new(false);

    /// <summary>窗口外观 / 停靠 / 置顶 / 主题变化通知，供 WindowShellController 同步真实窗口；托盘可复用同一入口。</summary>
    public event Action? WindowShellPreferencesChanged;

    WindowShellController? _windowShellController;

    public static string NormalizeWindowStyle(string? style)
    {
        string key = (style ?? string.Empty).Trim().ToLowerInvariant();
        return key switch
        {
            WindowStyleAcrylic => WindowStyleAcrylic,
            WindowStyleSolid => WindowStyleSolid,
            WindowStyleMica => WindowStyleMica,
            "none" or "opaque" => WindowStyleSolid,
            "glass" or "backdrop" => WindowStyleMica,
            _ => WindowStyleMica,
        };
    }

    public static string NormalizeWindowCorner(string? corner) => WindowDockMath.NormalizeCorner(corner);

    void InitializeWindowShellPreferences(PreferencesStore? prefs)
    {
        string style = WindowStyleMica;
        string corner = WindowCornerNone;
        bool topmost = false;
        if (prefs is not null)
        {
            try { style = NormalizeWindowStyle(prefs.GetString(PrefWindowStyle, WindowStyleMica)); }
            catch { style = WindowStyleMica; }
            try { corner = NormalizeWindowCorner(prefs.GetString(PrefWindowCorner, WindowCornerNone)); }
            catch { corner = WindowCornerNone; }
            try { topmost = prefs.GetBool(PrefWindowTopmost, false); }
            catch { topmost = false; }
        }
        WindowStyle.Value = style;
        WindowCorner.Value = corner;
        WindowTopmost.Value = topmost;
        WindowGlassActive.Value = false;
        WindowMaximized.Value = false;
    }

    void PersistWindowShellPreferences(PreferencesStore? prefs)
    {
        if (prefs is null) return;
        try
        {
            prefs.SetString(PrefWindowStyle, NormalizeWindowStyle(WindowStyle.Value));
            prefs.SetString(PrefWindowCorner, NormalizeWindowCorner(WindowCorner.Value));
            prefs.SetBool(PrefWindowTopmost, WindowTopmost.Value);
        }
        catch
        {
            // 偏好写入失败不影响当前窗口状态
        }
    }

    void NotifyWindowShellChanged()
    {
        try { WindowShellPreferencesChanged?.Invoke(); } catch { }
    }

    public void SetWindowStyle(string? style)
    {
        string next = NormalizeWindowStyle(style);
        if (!string.Equals(WindowStyle.Value, next, StringComparison.Ordinal))
            WindowStyle.Value = next;
        SavePrefs();
        NotifyWindowShellChanged();
    }

    public void SetWindowCorner(string? corner)
    {
        string next = NormalizeWindowCorner(corner);
        if (!string.Equals(WindowCorner.Value, next, StringComparison.Ordinal))
            WindowCorner.Value = next;
        SavePrefs();
        NotifyWindowShellChanged();
    }

    public void SetWindowTopmost(bool topmost)
    {
        if (WindowTopmost.Value != topmost)
            WindowTopmost.Value = topmost;
        SavePrefs();
        NotifyWindowShellChanged();
    }

    public void ToggleWindowTopmost() => SetWindowTopmost(!WindowTopmost.Value);

    /// <summary>统一主题入口：切换深浅主题并同步窗口主题（Window.SetTheme）与持久化。</summary>
    public void SetDark(bool dark)
    {
        bool changed = Dark.Value != dark;
        if (changed) Dark.Value = dark;
        SavePrefs();
        if (changed) NotifyWindowShellChanged();
    }

    public void CycleTheme() => SetDark(!Dark.Value);

    /// <summary>WindowShellController 挂载/卸载时登记；MainView 与托盘不直接依赖具体窗口实现。</summary>
    public void AttachWindowShellController(WindowShellController? controller, WindowShellController? expected = null)
    {
        if (expected is null)
        {
            _windowShellController = controller;
            return;
        }
        if (ReferenceEquals(_windowShellController, expected))
            _windowShellController = null;
    }

    public bool BeginDragMainWindow() => _windowShellController?.BeginDragMove() ?? false;

    public void MinimizeMainWindow() => _windowShellController?.Minimize();

    public void ToggleMaximizeMainWindow() => _windowShellController?.ToggleMaximize();

    public void CloseMainWindow() => _windowShellController?.Close();

    public void ActivateMainWindow() => _windowShellController?.Activate();

    /// <summary>显示并恢复主窗口（最小化还原、隐藏显示并激活），供托盘左键与面板快捷操作复用。</summary>
    public void ShowMainWindow() => _windowShellController?.ShowMainWindow();

    void ResetWindowShellForInterfaceReset()
    {
        WindowStyle.Value = WindowStyleMica;
        WindowCorner.Value = WindowCornerNone;
        WindowTopmost.Value = false;
        WindowGlassActive.Value = false;
    }
}
