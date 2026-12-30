using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class FileTreeWindowTests
{
    [Fact]
    public void Compute_SmallList_IsNotVirtualized()
    {
        var slice = FileTreeWindow.Compute(FileTreeWindow.VirtualizeThreshold, 0, FileTreeWindow.DefaultViewportHeight);
        Assert.False(slice.Virtualized);
        Assert.Equal(FileTreeWindow.VirtualizeThreshold, slice.Total);
        Assert.Equal(0, slice.Start);
        Assert.Equal(FileTreeWindow.VirtualizeThreshold, slice.Count);
        Assert.Equal(0, slice.TopSpacerRows);
        Assert.Equal(0, slice.BottomSpacerRows);
    }

    [Fact]
    public void Compute_EmptyList_IsSafe()
    {
        var slice = FileTreeWindow.Compute(0, 500, 232);
        Assert.False(slice.Virtualized);
        Assert.Equal(0, slice.Total);
        Assert.Equal(0, slice.Start);
        Assert.Equal(0, slice.Count);
        Assert.Equal(0, slice.TopSpacerRows);
        Assert.Equal(0, slice.BottomSpacerRows);
        Assert.Equal(0, slice.TopSpacerHeight);
        Assert.Equal(0, slice.BottomSpacerHeight);
    }

    [Fact]
    public void Compute_NegativeTotal_IsSafe()
    {
        var slice = FileTreeWindow.Compute(-10, 500, 232);
        Assert.False(slice.Virtualized);
        Assert.Equal(0, slice.Total);
        Assert.Equal(0, slice.Count);
    }

    [Fact]
    public void Compute_Top_StartsAtZero_WithOverscanBelow()
    {
        var slice = FileTreeWindow.Compute(1000, 0, FileTreeWindow.DefaultViewportHeight);
        Assert.True(slice.Virtualized);
        Assert.Equal(0, slice.Start);
        Assert.Equal(0, slice.TopSpacerRows);
        Assert.Equal(0, slice.TopSpacerHeight);
        int visible = (int)System.Math.Ceiling(FileTreeWindow.DefaultViewportHeight / FileTreeWindow.RowStride);
        Assert.Equal(visible + FileTreeWindow.OverscanRows, slice.Count);
        Assert.True(slice.Count <= FileTreeWindow.MaxWindowRows);
        Assert.Equal(1000 - slice.Count, slice.BottomSpacerRows);
        Assert.True(slice.BottomSpacerHeight > 0);
    }

    [Fact]
    public void Compute_Middle_CoversViewportRows_WithSymmetricOverscan()
    {
        int firstVisible = 500;
        double offset = firstVisible * FileTreeWindow.RowStride;
        var slice = FileTreeWindow.Compute(1000, offset, FileTreeWindow.DefaultViewportHeight);
        Assert.True(slice.Virtualized);
        Assert.Equal(firstVisible - FileTreeWindow.OverscanRows, slice.Start);
        Assert.True(slice.Start <= firstVisible);
        Assert.True(slice.End > firstVisible + 4);
        Assert.Equal(slice.Start, slice.TopSpacerRows);
        Assert.Equal(1000 - slice.End, slice.BottomSpacerRows);
        Assert.Equal(slice.TopSpacerRows * FileTreeWindow.RowStride, slice.TopSpacerHeight);
        Assert.Equal(slice.BottomSpacerRows * FileTreeWindow.RowStride, slice.BottomSpacerHeight);
        Assert.Equal(1000, slice.Start + slice.Count + slice.BottomSpacerRows);
    }

    [Fact]
    public void Compute_End_ClampsOffset_AndIncludesLastRow()
    {
        var slice = FileTreeWindow.Compute(1000, 9_999_999, 232);
        Assert.True(slice.Virtualized);
        Assert.Equal(1000, slice.End);
        Assert.Equal(0, slice.BottomSpacerRows);
        Assert.Equal(0, slice.BottomSpacerHeight);
        Assert.True(slice.Start < 1000);
        Assert.True(slice.Count > 0);
        Assert.True(slice.Start + slice.Count == 1000);
    }

    [Fact]
    public void Compute_NegativeOrInvalidOffset_ClampsToTop()
    {
        var negative = FileTreeWindow.Compute(1000, -400, 232);
        var nan = FileTreeWindow.Compute(1000, double.NaN, 232);
        var infinity = FileTreeWindow.Compute(1000, double.PositiveInfinity, 232);
        Assert.Equal(0, negative.Start);
        Assert.Equal(0, nan.Start);
        Assert.Equal(0, infinity.Start);
    }

    [Fact]
    public void Compute_InvalidViewport_FallsBackToDefaultHeight()
    {
        var fallback = FileTreeWindow.Compute(1000, 0, FileTreeWindow.DefaultViewportHeight);
        var zero = FileTreeWindow.Compute(1000, 0, 0);
        var negative = FileTreeWindow.Compute(1000, 0, -50);
        Assert.Equal(fallback, zero);
        Assert.Equal(fallback, negative);
    }

    [Fact]
    public void Compute_HugeViewport_IsCappedByMaxWindowRows()
    {
        var slice = FileTreeWindow.Compute(5000, 0, 100_000);
        Assert.True(slice.Virtualized);
        Assert.Equal(FileTreeWindow.MaxWindowRows, slice.Count);
        Assert.Equal(5000 - FileTreeWindow.MaxWindowRows, slice.BottomSpacerRows);
    }

    [Fact]
    public void Compute_TotalShrink_RecomputesSafely_AfterFilter()
    {
        var deep = FileTreeWindow.Compute(1000, 500 * FileTreeWindow.RowStride, 232);
        Assert.True(deep.Virtualized);

        var filtered = FileTreeWindow.Compute(3, 500 * FileTreeWindow.RowStride, 232);
        Assert.False(filtered.Virtualized);
        Assert.Equal(0, filtered.Start);
        Assert.Equal(3, filtered.Count);
        Assert.Equal(0, filtered.TopSpacerRows);
        Assert.Equal(0, filtered.BottomSpacerRows);

        var stillLarge = FileTreeWindow.Compute(500, 500 * FileTreeWindow.RowStride, 232);
        Assert.True(stillLarge.Virtualized);
        Assert.Equal(500, stillLarge.End);
        Assert.Equal(0, stillLarge.BottomSpacerRows);
    }

    [Fact]
    public void Compute_WindowMovesMonotonically_WhenScrollingDown()
    {
        int previousStart = -1;
        for (int row = 0; row < 1000; row += 25)
        {
            var slice = FileTreeWindow.Compute(1000, row * FileTreeWindow.RowStride + 1, 232);
            Assert.True(slice.Start >= previousStart);
            Assert.True(slice.Start <= row);
            Assert.True(slice.End > row);
            previousStart = slice.Start;
        }
    }
}
