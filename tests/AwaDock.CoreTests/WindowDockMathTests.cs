using System;
using System.Collections.Generic;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class WindowDockMathTests
{
    static readonly WindowRect Work = new(0, 0, 1920, 1040);

    [Theory]
    [InlineData(WindowDockCorner.TopLeft, 0, 0)]
    [InlineData(WindowDockCorner.TopRight, 520, 0)]
    [InlineData(WindowDockCorner.BottomLeft, 0, 200)]
    [InlineData(WindowDockCorner.BottomRight, 520, 200)]
    public void DockToCorner_PlacesWindowAtEachCorner_KeepingSize(WindowDockCorner corner, double x, double y)
    {
        var result = WindowDockMath.DockToCorner(Work, 180, 140, 1400, 840, corner);
        Assert.Equal(new WindowRect(x, y, 1400, 840), result);
    }

    [Fact]
    public void ClampToWorkArea_KeepsCurrentSizeWhenItFits_AndClampsPosition()
    {
        var result = WindowDockMath.ClampToWorkArea(new WindowRect(900, 500, 1400, 840), Work);
        Assert.Equal(new WindowRect(520, 200, 1400, 840), result);

        var negative = WindowDockMath.ClampToWorkArea(new WindowRect(-300, -200, 1200, 700), Work);
        Assert.Equal(new WindowRect(0, 0, 1200, 700), negative);
    }

    [Fact]
    public void ClampToWorkArea_ShrinksWindowLargerThanWorkArea()
    {
        var result = WindowDockMath.ClampToWorkArea(new WindowRect(100, 100, 2600, 1500), Work);
        Assert.Equal(new WindowRect(0, 0, 1920, 1040), result);
    }

    [Fact]
    public void DockToCorner_TinyAndDegenerateWorkAreas_AreSafe()
    {
        var tiny = new WindowRect(10, 20, 320, 200);
        var tl = WindowDockMath.DockToCorner(tiny, 500, 500, 1400, 840, WindowDockCorner.TopLeft);
        Assert.Equal(new WindowRect(10, 20, 320, 200), tl);
        var br = WindowDockMath.DockToCorner(tiny, 500, 500, 1400, 840, WindowDockCorner.BottomRight);
        Assert.Equal(new WindowRect(10, 20, 320, 200), br);

        var zero = new WindowRect(50, 60, 0, 0);
        var result = WindowDockMath.DockToCorner(zero, 0, 0, 1400, 840, WindowDockCorner.TopLeft);
        Assert.Equal(new WindowRect(50, 60, 0, 0), result);

        var nan = WindowDockMath.ClampToWorkArea(new WindowRect(double.NaN, double.PositiveInfinity, double.NaN, -5), Work);
        Assert.Equal(new WindowRect(0, 0, 0, 0), nan);
    }

    [Fact]
    public void DockToCorner_MultiMonitorNegativeCoordinates_ChoosesContainingScreen()
    {
        var areas = new List<WindowRect>
        {
            new(0, 0, 1920, 1040),
            new(-1920, 0, 1920, 1040),
        };
        var leftWindow = new WindowRect(-1800, 120, 1400, 840);
        Assert.Equal(areas[1], WindowDockMath.ChooseWorkArea(areas, leftWindow));

        var br = WindowDockMath.DockToCorner(areas, leftWindow, WindowDockCorner.BottomRight);
        Assert.Equal(new WindowRect(-1400, 200, 1400, 840), br);

        var tl = WindowDockMath.DockToCorner(areas, leftWindow, WindowDockCorner.TopLeft);
        Assert.Equal(new WindowRect(-1920, 0, 1400, 840), tl);

        var rightWindow = new WindowRect(300, 100, 1400, 840);
        var tr = WindowDockMath.DockToCorner(areas, rightWindow, WindowDockCorner.TopRight);
        Assert.Equal(new WindowRect(520, 0, 1400, 840), tr);
    }

    [Fact]
    public void ChooseWorkArea_PrefersLargestOverlap_ThenNearest()
    {
        var areas = new List<WindowRect>
        {
            new(0, 0, 1920, 1040),
            new(1920, 0, 1920, 1040),
        };
        // 跨越两屏但大部分在右屏。
        var overlapping = new WindowRect(1500, 100, 1200, 800);
        Assert.Equal(areas[1], WindowDockMath.ChooseWorkArea(areas, overlapping));

        // 完全远离所有屏时回退到最近工作区（右屏右侧）。
        var far = new WindowRect(5000, 5000, 800, 600);
        Assert.Equal(areas[1], WindowDockMath.ChooseWorkArea(areas, far));

        Assert.Equal(far, WindowDockMath.ChooseWorkArea(Array.Empty<WindowRect>(), far));
    }

    [Theory]
    [InlineData("none", "none")]
    [InlineData("", "none")]
    [InlineData("tl", "tl")]
    [InlineData("top-left", "tl")]
    [InlineData("TopLeft", "tl")]
    [InlineData("TR", "tr")]
    [InlineData("bottom right", "none")]
    [InlineData("bottom-right", "br")]
    [InlineData("bl", "bl")]
    [InlineData("unknown", "none")]
    public void NormalizeCorner_AcceptsAliases_AndFallsBackNone(string input, string expected)
    {
        Assert.Equal(expected, WindowDockMath.NormalizeCorner(input));
    }
}
