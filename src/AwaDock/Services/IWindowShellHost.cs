using System;
using System.Collections.Generic;

namespace AwaDock.Services;

/// <summary>与平台无关的窗口矩形，坐标为平台原生工作区坐标（支持多显示器负坐标）。</summary>
public readonly record struct WindowShellRect(double X, double Y, double Width, double Height);

/// <summary>自定义无边框标题栏可拖拽的 8 向缩放边缘。</summary>
public enum WindowShellResizeEdge
{
    North,
    South,
    West,
    NorthWest,
    SouthWest,
    East,
    NorthEast,
    SouthEast,
}

/// <summary>窗口背景材质样式（不支持时由 host 返回 false，由 controller 回退 Solid）。</summary>
public enum WindowShellBackdrop
{
    None,
    Mica,
    Acrylic,
}

public enum WindowShellCornerPreference
{
    Default,
    None,
    Round,
    RoundSmall,
}

/// <summary>
/// 主窗口外壳操作抽象：Desktop 用 AwAUI.Platform.WindowImpl 实现；Headless / 测试可注入 fake。
/// 第二阶段托盘面板只需要调用 AppStore 的窗口动作方法，不依赖具体宿主或 Desktop 工程。
/// </summary>
public interface IWindowShellHost
{
    bool IsAvailable { get; }
    bool IsMaximized { get; }
    WindowShellRect Bounds { get; }
    IReadOnlyList<WindowShellRect> WorkAreas { get; }

    event Action<bool>? MaximizedChanged;

    void Minimize();
    void ToggleMaximize();
    void Close();
    void Activate();
    /// <summary>显示 / 还原（最小化或隐藏时）并激活主窗口。</summary>
    void ShowMainWindow();
    bool BeginDragMove();
    bool BeginDragResize(WindowShellResizeEdge edge);

    void SetTopmost(bool topmost);
    bool SetBackdrop(WindowShellBackdrop backdrop);
    bool SetCornerPreference(WindowShellCornerPreference corner);
    bool SetBackdropCornerRadius(double radius);
    bool SetTheme(bool dark);
    void SetBounds(WindowShellRect bounds);

    /// <summary>窗口真正可见后再执行（启动恢复偏好时避免闪烁）；已可见时立即执行。</summary>
    void InvokeWhenVisible(Action action);
}

/// <summary>无真实窗口（Browser / Headless）时的安全空实现。</summary>
public sealed class NullWindowShellHost : IWindowShellHost
{
    public static readonly NullWindowShellHost Instance = new();

    public bool IsAvailable => false;
    public bool IsMaximized => false;
    public WindowShellRect Bounds => default;
    public IReadOnlyList<WindowShellRect> WorkAreas => Array.Empty<WindowShellRect>();
    public event Action<bool>? MaximizedChanged { add { } remove { } }

    public void Minimize() { }
    public void ToggleMaximize() { }
    public void Close() { }
    public void Activate() { }
    public void ShowMainWindow() { }
    public bool BeginDragMove() => false;
    public bool BeginDragResize(WindowShellResizeEdge edge) => false;
    public void SetTopmost(bool topmost) { }
    public bool SetBackdrop(WindowShellBackdrop backdrop) => false;
    public bool SetCornerPreference(WindowShellCornerPreference corner) => false;
    public bool SetBackdropCornerRadius(double radius) => false;
    public bool SetTheme(bool dark) => false;
    public void SetBounds(WindowShellRect bounds) { }
    public void InvokeWhenVisible(Action action) { }
}
