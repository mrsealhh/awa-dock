using System;
using System.Collections.Generic;

namespace AwaDock.Core;

/// <summary>主窗口可停靠的桌面工作区角落；None 表示不自动停靠。</summary>
public enum WindowDockCorner
{
    None,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
}

/// <summary>与平台无关的桌面矩形（逻辑 / 物理像素单位由调用方保持一致，支持负坐标与多显示器）。</summary>
public readonly record struct WindowRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
}

/// <summary>
/// v3.0 主窗口停靠纯几何计算：四角贴靠、工作区夹紧、多显示器（含负坐标）与极小工作区安全降级。
/// 不做任何平台调用，便于 Core 确定性单测。
/// </summary>
public static class WindowDockMath
{
    public const string CornerNone = "none";
    public const string CornerTopLeft = "tl";
    public const string CornerTopRight = "tr";
    public const string CornerBottomLeft = "bl";
    public const string CornerBottomRight = "br";

    public static string NormalizeCorner(string? value) =>
        TryParseCorner(value, out WindowDockCorner corner) ? CornerKey(corner) : CornerNone;

    public static bool TryParseCorner(string? value, out WindowDockCorner corner)
    {
        string key = (value ?? string.Empty).Trim().ToLowerInvariant();
        switch (key)
        {
            case "":
            case "none":
            case "off":
            case "clear":
                corner = WindowDockCorner.None;
                return true;
            case "tl":
            case "top-left":
            case "top_left":
            case "topleft":
                corner = WindowDockCorner.TopLeft;
                return true;
            case "tr":
            case "top-right":
            case "top_right":
            case "topright":
                corner = WindowDockCorner.TopRight;
                return true;
            case "bl":
            case "bottom-left":
            case "bottom_left":
            case "bottomleft":
                corner = WindowDockCorner.BottomLeft;
                return true;
            case "br":
            case "bottom-right":
            case "bottom_right":
            case "bottomright":
                corner = WindowDockCorner.BottomRight;
                return true;
            default:
                corner = WindowDockCorner.None;
                return false;
        }
    }

    public static string CornerKey(WindowDockCorner corner) => corner switch
    {
        WindowDockCorner.TopLeft => CornerTopLeft,
        WindowDockCorner.TopRight => CornerTopRight,
        WindowDockCorner.BottomLeft => CornerBottomLeft,
        WindowDockCorner.BottomRight => CornerBottomRight,
        _ => CornerNone,
    };

    /// <summary>
    /// 在工作区列表里选择与当前窗口最相关的显示器：优先最大交叠面积，其次包含窗口中心点，
    /// 最后取中心点距离最近的工作区；空列表时回退到原窗口矩形。
    /// </summary>
    public static WindowRect ChooseWorkArea(IReadOnlyList<WindowRect>? workAreas, WindowRect window)
    {
        if (workAreas is null || workAreas.Count == 0) return window;
        WindowRect? best = null;
        double bestScore = double.NegativeInfinity;
        double centerX = window.X + Math.Max(0, window.Width) / 2d;
        double centerY = window.Y + Math.Max(0, window.Height) / 2d;
        for (int i = 0; i < workAreas.Count; i++)
        {
            var area = workAreas[i];
            if (!IsUsable(area)) continue;
            double overlap = OverlapLength(window.X, window.Width, area.X, area.Width) *
                             OverlapLength(window.Y, window.Height, area.Y, area.Height);
            bool containsCenter = centerX >= area.X && centerX <= area.X + area.Width &&
                                  centerY >= area.Y && centerY <= area.Y + area.Height;
            double nearestX = Math.Clamp(centerX, area.X, area.X + area.Width);
            double nearestY = Math.Clamp(centerY, area.Y, area.Y + area.Height);
            double dx = centerX - nearestX;
            double dy = centerY - nearestY;
            double distanceSq = dx * dx + dy * dy;
            // 交叠面积优先；无交叠时按是否包含中心点与距离打分，保证多屏负坐标同样稳定。
            double score = overlap > 0
                ? overlap * 2d + (containsCenter ? 1d : 0d)
                : (containsCenter ? -distanceSq : -distanceSq - 1e12);
            if (score > bestScore)
            {
                bestScore = score;
                best = area;
            }
        }
        return best ?? window;
    }

    /// <summary>把窗口矩形夹紧到工作区内：窗口尺寸尽量保持，超出工作区时缩小到工作区尺寸。</summary>
    public static WindowRect ClampToWorkArea(WindowRect window, WindowRect workArea)
    {
        double areaWidth = IsFinite(workArea.Width) ? Math.Max(0, workArea.Width) : 0;
        double areaHeight = IsFinite(workArea.Height) ? Math.Max(0, workArea.Height) : 0;
        double areaX = IsFinite(workArea.X) ? workArea.X : 0;
        double areaY = IsFinite(workArea.Y) ? workArea.Y : 0;

        double width = IsFinite(window.Width) ? Math.Max(0, Math.Min(window.Width, areaWidth)) : 0;
        double height = IsFinite(window.Height) ? Math.Max(0, Math.Min(window.Height, areaHeight)) : 0;
        double maxX = areaX + Math.Max(0, areaWidth - width);
        double maxY = areaY + Math.Max(0, areaHeight - height);
        double x = IsFinite(window.X) ? Math.Clamp(window.X, areaX, maxX) : areaX;
        double y = IsFinite(window.Y) ? Math.Clamp(window.Y, areaY, maxY) : areaY;
        return new WindowRect(x, y, width, height);
    }

    /// <summary>
    /// 计算停靠到指定角落后的窗口矩形：保持当前尺寸（若大于工作区则夹紧），
    /// 支持负坐标工作区、多显示器与极小工作区。
    /// </summary>
    public static WindowRect DockToCorner(WindowRect workArea, double currentX, double currentY, double width, double height, WindowDockCorner corner)
    {
        var clamped = ClampToWorkArea(new WindowRect(currentX, currentY, width, height), workArea);
        if (corner == WindowDockCorner.None) return clamped;

        double areaWidth = IsFinite(workArea.Width) ? Math.Max(0, workArea.Width) : 0;
        double areaHeight = IsFinite(workArea.Height) ? Math.Max(0, workArea.Height) : 0;
        double areaX = IsFinite(workArea.X) ? workArea.X : 0;
        double areaY = IsFinite(workArea.Y) ? workArea.Y : 0;
        double x = corner is WindowDockCorner.TopRight or WindowDockCorner.BottomRight
            ? areaX + Math.Max(0, areaWidth - clamped.Width)
            : areaX;
        double y = corner is WindowDockCorner.BottomLeft or WindowDockCorner.BottomRight
            ? areaY + Math.Max(0, areaHeight - clamped.Height)
            : areaY;
        return ClampToWorkArea(new WindowRect(x, y, clamped.Width, clamped.Height), workArea);
    }

    /// <summary>把当前窗口移动到其所在显示器工作区的指定角落。</summary>
    public static WindowRect DockToCorner(IReadOnlyList<WindowRect>? workAreas, WindowRect current, WindowDockCorner corner)
    {
        var workArea = ChooseWorkArea(workAreas, current);
        return DockToCorner(workArea, current.X, current.Y, current.Width, current.Height, corner);
    }

    static bool IsFinite(double value) => double.IsFinite(value);

    static bool IsUsable(WindowRect area) =>
        IsFinite(area.X) && IsFinite(area.Y) && IsFinite(area.Width) && IsFinite(area.Height) &&
        area.Width > 0 && area.Height > 0;

    static double OverlapLength(double startA, double lengthA, double startB, double lengthB)
    {
        double a0 = startA;
        double a1 = startA + Math.Max(0, lengthA);
        double b0 = startB;
        double b1 = startB + Math.Max(0, lengthB);
        return Math.Max(0, Math.Min(a1, b1) - Math.Max(a0, b0));
    }
}
