using System;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

/// <summary>v3.0 托盘快捷面板定位纯几何：屏幕边缘夹紧、多显示器负坐标、DPI 换算与极小工作区。</summary>
public sealed class TrayPanelMathTests
{
    const double PanelW = 388;
    const double PanelH = 612;
    const double Margin = TrayPanelMath.DefaultMargin;

    static WindowRect Rect(double x, double y, double w, double h) => new(x, y, w, h);

    [Fact]
    public void BottomRightTray_ClampsInsideWorkArea_AboveTaskbar()
    {
        var screens = new[]
        {
            new TrayScreenInfo(Rect(0, 0, 1920, 1080), Rect(0, 0, 1920, 1040), 1.0),
        };
        var p = TrayPanelMath.PlaceNearAnchor(screens, 1900, 1060, PanelW, PanelH);

        Assert.Equal(PanelW, p.Width, 3);
        Assert.Equal(PanelH, p.Height, 3);
        Assert.Equal(1920 - Margin - PanelW, p.X, 3);
        Assert.Equal(1040 - Margin - PanelH, p.Y, 3);
        Assert.True(p.X >= 0 + Margin);
        Assert.True(p.Y >= 0 + Margin);
        Assert.True(p.Right <= 1920 - Margin + 1e-6);
        Assert.True(p.Bottom <= 1040 - Margin + 1e-6);
    }

    [Fact]
    public void TopTaskbarAnchor_ClampsBelowWorkAreaTop()
    {
        var screens = new[]
        {
            new TrayScreenInfo(Rect(0, 0, 1920, 1080), Rect(0, 40, 1920, 1040), 1.0),
        };
        var p = TrayPanelMath.PlaceNearAnchor(screens, 1800, 18, PanelW, PanelH);

        Assert.True(p.X >= Margin - 1e-6);
        Assert.True(p.Y >= 40 + Margin - 1e-6);
        Assert.True(p.Right <= 1920 - Margin + 1e-6);
        Assert.True(p.Bottom <= 1080 - Margin + 1e-6);
    }

    [Fact]
    public void MultiMonitorNegativeCoordinates_UsesLeftMonitorWorkArea()
    {
        var screens = new[]
        {
            new TrayScreenInfo(Rect(0, 0, 1920, 1080), Rect(0, 0, 1920, 1040), 1.0),
            new TrayScreenInfo(Rect(-1920, 0, 1920, 1080), Rect(-1920, 0, 1920, 1040), 1.0),
        };
        var p = TrayPanelMath.PlaceNearAnchor(screens, -40, 1060, PanelW, PanelH);

        Assert.Equal(-412, p.X, 3);
        Assert.Equal(1040 - Margin - PanelH, p.Y, 3);
        Assert.True(p.X >= -1920 + Margin - 1e-6);
        Assert.True(p.Right <= 0 - Margin + 1e-6);
        Assert.True(p.Y >= Margin - 1e-6);
    }

    [Fact]
    public void HighDpiScreen_ConvertsPhysicalCursorToLogicalDips()
    {
        // 1920x1080 物理屏 @150% => 逻辑 Bounds 1280x720，工作区逻辑高 680。
        var screens = new[]
        {
            new TrayScreenInfo(Rect(0, 0, 1280, 720), Rect(0, 0, 1280, 680), 1.5),
        };
        var p = TrayPanelMath.PlaceNearAnchor(screens, 1900, 1050, PanelW, PanelH);

        // 逻辑锚点约 (1266.7, 700) -> 面板右缘夹紧到 1280 - margin，底缘夹紧到 680 - margin。
        Assert.Equal(1280 - Margin - PanelW, p.X, 3);
        Assert.Equal(680 - Margin - PanelH, p.Y, 3);
        Assert.True(p.Bottom <= 680 - Margin + 1e-6);
        Assert.True(p.Right <= 1280 - Margin + 1e-6);

        Assert.True(TrayPanelMath.TryResolveScreen(screens, 1900, 1050, out var screen, out double lx, out double ly));
        Assert.Equal(1.5, screen.Scaling);
        Assert.Equal(1900 / 1.5, lx, 3);
        Assert.Equal(1050 / 1.5, ly, 3);
    }

    [Fact]
    public void TinyWorkArea_ShrinksPanelAndStaysInside()
    {
        var screens = new[]
        {
            new TrayScreenInfo(Rect(0, 0, 320, 240), Rect(0, 0, 220, 160), 1.0),
        };
        var p = TrayPanelMath.PlaceNearAnchor(screens, 310, 230, PanelW, PanelH);

        Assert.Equal(220, p.Width, 3);
        Assert.Equal(160, p.Height, 3);
        Assert.Equal(0, p.X, 3);
        Assert.Equal(0, p.Y, 3);
        Assert.True(p.Right <= 220 + 1e-6);
        Assert.True(p.Bottom <= 160 + 1e-6);
    }

    [Fact]
    public void NoScreens_FallsBackNearAnchorWithoutThrowing()
    {
        var p = TrayPanelMath.PlaceNearAnchor(null, 500, 400, PanelW, PanelH);
        Assert.Equal(PanelW, p.Width, 3);
        Assert.Equal(PanelH, p.Height, 3);
        Assert.Equal(500 - PanelW + TrayPanelMath.AnchorRightBias, p.X, 3);
        Assert.Equal(400 - PanelH - TrayPanelMath.DefaultGap, p.Y, 3);
    }

    [Fact]
    public void PointOutsideAllScreens_SelectsNearestScreen()
    {
        var screens = new[]
        {
            new TrayScreenInfo(Rect(0, 0, 1920, 1080), Rect(0, 0, 1920, 1040), 1.0),
            new TrayScreenInfo(Rect(-1920, 0, 1920, 1080), Rect(-1920, 0, 1920, 1040), 1.0),
        };
        var p = TrayPanelMath.PlaceNearAnchor(screens, -1950, -30, PanelW, PanelH);
        Assert.True(p.X >= -1920 + Margin - 1e-6);
        Assert.True(p.Y >= Margin - 1e-6);
        Assert.True(p.Right <= 0);
    }
}
