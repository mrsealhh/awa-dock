using System;
using AwAUI.Platform;

namespace AwaDock.Services;

/// <summary>
/// 无边框窗口的边缘 / 角落缩放命中测试（纯逻辑，供真实窗口 NonClientHitTest 与无头测试复用）。
/// 坐标为客户区逻辑坐标，左上角为原点；最大化 / 不可缩放时统一返回 Client。
/// </summary>
public static class WindowResizeHitTest
{
    public const double DefaultBorder = 7d;

    public static WindowHitTestKind Resolve(
        double x,
        double y,
        double width,
        double height,
        bool maximized,
        bool resizable = true,
        double border = DefaultBorder)
    {
        if (maximized || !resizable) return WindowHitTestKind.Client;
        if (!IsFinite(x) || !IsFinite(y) || !IsFinite(width) || !IsFinite(height)) return WindowHitTestKind.Client;
        if (width <= 0 || height <= 0) return WindowHitTestKind.Client;
        if (x < 0 || y < 0 || x > width || y > height) return WindowHitTestKind.Client;

        double b = IsFinite(border) && border > 0 ? Math.Min(border, Math.Min(width, height) / 2d) : 0;
        if (b <= 0) return WindowHitTestKind.Client;
        bool left = x <= b;
        bool right = x >= width - b;
        bool top = y <= b;
        bool bottom = y >= height - b;
        if (!left && !right && !top && !bottom) return WindowHitTestKind.Client;

        if (top && left) return WindowHitTestKind.ResizeNorthWest;
        if (top && right) return WindowHitTestKind.ResizeNorthEast;
        if (bottom && left) return WindowHitTestKind.ResizeSouthWest;
        if (bottom && right) return WindowHitTestKind.ResizeSouthEast;
        if (top) return WindowHitTestKind.ResizeNorth;
        if (bottom) return WindowHitTestKind.ResizeSouth;
        if (left) return WindowHitTestKind.ResizeWest;
        return WindowHitTestKind.ResizeEast;
    }

    public static bool IsResize(WindowHitTestKind kind) => kind is
        WindowHitTestKind.ResizeWest or
        WindowHitTestKind.ResizeEast or
        WindowHitTestKind.ResizeNorth or
        WindowHitTestKind.ResizeSouth or
        WindowHitTestKind.ResizeNorthWest or
        WindowHitTestKind.ResizeNorthEast or
        WindowHitTestKind.ResizeSouthWest or
        WindowHitTestKind.ResizeSouthEast;

    public static WindowShellResizeEdge ToShellEdge(WindowHitTestKind kind) => kind switch
    {
        WindowHitTestKind.ResizeNorth => WindowShellResizeEdge.North,
        WindowHitTestKind.ResizeSouth => WindowShellResizeEdge.South,
        WindowHitTestKind.ResizeWest => WindowShellResizeEdge.West,
        WindowHitTestKind.ResizeEast => WindowShellResizeEdge.East,
        WindowHitTestKind.ResizeNorthWest => WindowShellResizeEdge.NorthWest,
        WindowHitTestKind.ResizeNorthEast => WindowShellResizeEdge.NorthEast,
        WindowHitTestKind.ResizeSouthWest => WindowShellResizeEdge.SouthWest,
        WindowHitTestKind.ResizeSouthEast => WindowShellResizeEdge.SouthEast,
        _ => WindowShellResizeEdge.SouthEast,
    };

    static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
}
