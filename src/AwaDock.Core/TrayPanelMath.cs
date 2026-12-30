using System;
using System.Collections.Generic;

namespace AwaDock.Core;

/// <summary>
/// 一块显示器的逻辑坐标信息（与 AwAUI <c>Screen</c> 对齐：Bounds / WorkingArea 为 DIP，
/// Scaling 为该显示器的 DPI 缩放系数，物理像素坐标 = 逻辑坐标 × Scaling）。
/// </summary>
public readonly record struct TrayScreenInfo(WindowRect Bounds, WindowRect WorkingArea, double Scaling = 1.0);

/// <summary>托盘快捷面板的逻辑坐标矩形（DIP）。</summary>
public readonly record struct TrayPanelPlacement(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
}

/// <summary>
/// v3.0 托盘快捷面板定位纯几何：把物理光标坐标换算为主屏/多屏工作区逻辑坐标，
/// 贴近托盘/鼠标位置并对齐屏幕工作区边缘夹紧，兼容多显示器负坐标、DPI 缩放与极小工作区。
/// 不做任何平台调用，便于 Core 确定性单测。
/// </summary>
public static class TrayPanelMath
{
    public const double DefaultMargin = 8d;
    public const double DefaultGap = 10d;
    public const double AnchorRightBias = 16d;

    /// <summary>
    /// 按物理像素锚点（通常来自 GetCursorPos）计算面板位置：
    /// 1. 找到包含/离锚点最近的显示器，把物理坐标换算为该显示器的逻辑坐标；
    /// 2. 面板优先放在锚点上方、右缘贴近锚点；
    /// 3. 尺寸不超过工作区，位置在工作区内留出边距并夹紧。
    /// </summary>
    public static TrayPanelPlacement PlaceNearAnchor(
        IReadOnlyList<TrayScreenInfo>? screens,
        double physicalAnchorX,
        double physicalAnchorY,
        double panelWidth,
        double panelHeight,
        double margin = DefaultMargin,
        double gap = DefaultGap)
    {
        double width = double.IsFinite(panelWidth) ? Math.Max(0d, panelWidth) : 0d;
        double height = double.IsFinite(panelHeight) ? Math.Max(0d, panelHeight) : 0d;
        double safeMargin = double.IsFinite(margin) ? Math.Max(0d, margin) : 0d;
        double safeGap = double.IsFinite(gap) ? Math.Max(0d, gap) : 0d;
        double anchorX = double.IsFinite(physicalAnchorX) ? physicalAnchorX : 0d;
        double anchorY = double.IsFinite(physicalAnchorY) ? physicalAnchorY : 0d;

        if (!TryResolveScreen(screens, anchorX, anchorY, out var screen, out double logicalX, out double logicalY))
        {
            // 无法枚举显示器时按锚点左上方摆放，不做越界裁切之外的假设。
            double fallbackWidth = Math.Max(0d, width);
            double fallbackHeight = Math.Max(0d, height);
            return new TrayPanelPlacement(
                fallbackWidth > 0 ? anchorX - fallbackWidth + AnchorRightBias : anchorX,
                anchorY - fallbackHeight - safeGap,
                fallbackWidth,
                fallbackHeight);
        }

        var work = screen.WorkingArea;
        double areaX = IsFinite(work.X) ? work.X : 0d;
        double areaY = IsFinite(work.Y) ? work.Y : 0d;
        double areaW = IsFinite(work.Width) ? Math.Max(0d, work.Width) : 0d;
        double areaH = IsFinite(work.Height) ? Math.Max(0d, work.Height) : 0d;

        double fitWidth = Math.Min(width, areaW);
        double fitHeight = Math.Min(height, areaH);

        double maxX = areaX + Math.Max(0d, areaW - fitWidth);
        double maxY = areaY + Math.Max(0d, areaH - fitHeight);
        double marginX = Math.Min(safeMargin, Math.Max(0d, (areaW - fitWidth) / 2d));
        double marginY = Math.Min(safeMargin, Math.Max(0d, (areaH - fitHeight) / 2d));
        double minX = areaX + marginX;
        double maxClampedX = maxX - marginX;
        double minY = areaY + marginY;
        double maxClampedY = maxY - marginY;

        double desiredX = logicalX - fitWidth + AnchorRightBias;
        double desiredY = logicalY - fitHeight - safeGap;
        double x = maxClampedX >= minX ? Clamp(desiredX, minX, maxClampedX) : areaX;
        double y = maxClampedY >= minY ? Clamp(desiredY, minY, maxClampedY) : areaY;
        return new TrayPanelPlacement(x, y, fitWidth, fitHeight);
    }

    /// <summary>纯换算辅助：按物理点找到对应显示器并返回逻辑坐标；供测试与 host 复用。</summary>
    public static bool TryResolveScreen(
        IReadOnlyList<TrayScreenInfo>? screens,
        double physicalX,
        double physicalY,
        out TrayScreenInfo screen,
        out double logicalX,
        out double logicalY)
    {
        screen = default;
        logicalX = physicalX;
        logicalY = physicalY;
        if (screens is null || screens.Count == 0) return false;

        int bestIndex = -1;
        double bestScore = double.PositiveInfinity;
        for (int i = 0; i < screens.Count; i++)
        {
            var candidate = screens[i];
            double scale = ScaleOf(candidate);
            var b = candidate.Bounds;
            if (!IsUsable(b)) continue;
            double left = b.X * scale;
            double top = b.Y * scale;
            double right = (b.X + b.Width) * scale;
            double bottom = (b.Y + b.Height) * scale;
            bool inside = physicalX >= left && physicalX <= right && physicalY >= top && physicalY <= bottom;
            double nx = Clamp(physicalX, left, right);
            double ny = Clamp(physicalY, top, bottom);
            double dx = physicalX - nx;
            double dy = physicalY - ny;
            double score = inside ? -1d : dx * dx + dy * dy;
            if (score < bestScore)
            {
                bestScore = score;
                bestIndex = i;
            }
        }
        if (bestIndex < 0) return false;
        screen = screens[bestIndex];
        double chosenScale = ScaleOf(screen);
        logicalX = physicalX / chosenScale;
        logicalY = physicalY / chosenScale;
        return true;
    }

    static double ScaleOf(in TrayScreenInfo screen) =>
        IsFinite(screen.Scaling) && screen.Scaling > 0d ? screen.Scaling : 1d;

    static bool IsFinite(double value) => double.IsFinite(value);

    static bool IsUsable(WindowRect rect) =>
        IsFinite(rect.X) && IsFinite(rect.Y) && IsFinite(rect.Width) && IsFinite(rect.Height) &&
        rect.Width > 0d && rect.Height > 0d;

    static double Clamp(double value, double min, double max) =>
        value < min ? min : value > max ? max : value;
}
