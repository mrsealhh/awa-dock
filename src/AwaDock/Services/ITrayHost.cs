using System;
using AwaDock.Stores;

namespace AwaDock.Services;

/// <summary>托盘点击类型：左键恢复主窗口，右键打开自绘卡片快捷面板。</summary>
public enum TrayInvokeKind
{
    LeftClick,
    RightClick,
}

/// <summary>
/// 一次托盘点击事件。X / Y 为触发时鼠标的屏幕坐标（物理像素，来自 GetCursorPos / Shell_NotifyIcon）。
/// </summary>
public readonly record struct TrayInvokeEvent(TrayInvokeKind Kind, int X, int Y);

/// <summary>
/// 平台托盘图标生命周期抽象：Desktop 用独立 STA 线程 + 隐藏消息窗口 + Shell_NotifyIconW 实现；
/// Browser / Headless 使用 <see cref="NullTrayHost"/>，不创建任何原生资源。
/// </summary>
public interface ITrayHost : IDisposable
{
    bool IsSupported { get; }
    bool IsRunning { get; }

    event Action<TrayInvokeEvent>? Invoked;

    void Start();
    void Stop();
    void SetTooltip(string tooltip);
}

/// <summary>由具体宿主（DesktopHostServices）按需提供托盘实现；未实现该接口的宿主安全降级无托盘。</summary>
public interface ITrayHostProvider
{
    ITrayHost? TrayHost { get; }
}

/// <summary>无托盘环境（Browser / Headless / 非 Windows）的安全空实现。</summary>
public sealed class NullTrayHost : ITrayHost
{
    public static readonly NullTrayHost Instance = new();

    public bool IsSupported => false;
    public bool IsRunning => false;

    public event Action<TrayInvokeEvent>? Invoked { add { } remove { } }

    public void Start() { }
    public void Stop() { }
    public void SetTooltip(string tooltip) { }
    public void Dispose() { }
}

/// <summary>
/// 托盘右键快捷面板窗口宿主抽象：Desktop 用 AwAUI 无边框透明小弹窗实现（<see cref="AwAuiTrayPanelHost"/>），
/// Headless / 测试可注入 fake。Show 时由宿主负责定位、单例与失焦关闭。
/// </summary>
public interface ITrayPanelHost : IDisposable
{
    bool IsSupported { get; }
    bool IsOpen { get; }

    void Show(AppStore store, Action exitRequested, TrayInvokeEvent anchor);
    void Hide();
    void Close();
}

/// <summary>无真实窗口时的安全空面板宿主：不创建弹窗、不抛异常。</summary>
public sealed class NullTrayPanelHost : ITrayPanelHost
{
    public static readonly NullTrayPanelHost Instance = new();

    public bool IsSupported => false;
    public bool IsOpen => false;

    public void Show(AppStore store, Action exitRequested, TrayInvokeEvent anchor) { }
    public void Hide() { }
    public void Close() { }
    public void Dispose() { }
}
