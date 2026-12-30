using System;

namespace AwaDock.Core;

/// <summary>文件树虚拟化窗口切片：可见行子区间与上下占位行数。</summary>
public readonly record struct FileTreeWindowSlice(
    int Total,
    int Start,
    int Count,
    int TopSpacerRows,
    int BottomSpacerRows,
    bool Virtualized)
{
    public int End => Start + Count;

    public double TopSpacerHeight => TopSpacerRows * FileTreeWindow.RowStride;

    public double BottomSpacerHeight => BottomSpacerRows * FileTreeWindow.RowStride;
}

/// <summary>
/// v2.9 文件树大目录窗口化纯逻辑：小树保持全量渲染，大树仅挂载可视窗口 + overscan 行，
/// 用上下占位保持滚动高度；偏移按行高估算并夹紧到内容范围，保证首尾与空列表安全。
/// </summary>
public static class FileTreeWindow
{
    /// <summary>行数不超过该阈值时全量渲染，保持小树 DOM / 无障碍 / 测试稳定。</summary>
    public const int VirtualizeThreshold = 80;

    /// <summary>文件树滚动容器默认最大高度（与 app.css 的 .files-list max-height 一致）。</summary>
    public const double DefaultViewportHeight = 232d;

    /// <summary>固定行高估算（含 padding / 双行文本 / 边框保守值），仅用于窗口与占位，不约束真实布局。</summary>
    public const double RowHeight = 46d;

    /// <summary>行间距（与 .files-tree 的 gap: 1px 对应）。</summary>
    public const double RowGap = 1d;

    public const double RowStride = RowHeight + RowGap;

    /// <summary>可视区上下额外挂载的缓冲行数。</summary>
    public const int OverscanRows = 6;

    /// <summary>单次挂载窗口的硬上限，避免异常巨大视口或测量值导致一次挂载过多行。</summary>
    public const int MaxWindowRows = 64;

    public static bool ShouldVirtualize(int total) => total > VirtualizeThreshold;

    public static FileTreeWindowSlice Compute(int total, double scrollOffsetY, double viewportHeight = DefaultViewportHeight)
    {
        int totalSafe = Math.Max(0, total);
        if (totalSafe == 0)
            return new FileTreeWindowSlice(0, 0, 0, 0, 0, false);
        if (!ShouldVirtualize(totalSafe))
            return new FileTreeWindowSlice(totalSafe, 0, totalSafe, 0, 0, false);

        double viewport = viewportHeight > 0 ? viewportHeight : DefaultViewportHeight;
        double contentHeight = totalSafe * RowStride;
        double maxOffset = Math.Max(0, contentHeight - viewport);
        double offset = double.IsNaN(scrollOffsetY) || double.IsInfinity(scrollOffsetY)
            ? 0
            : Math.Clamp(scrollOffsetY, 0, maxOffset);

        int firstVisible = (int)Math.Floor(offset / RowStride);
        if (firstVisible < 0) firstVisible = 0;
        if (firstVisible >= totalSafe) firstVisible = totalSafe - 1;
        int visibleRows = Math.Max(1, (int)Math.Ceiling(viewport / RowStride));

        int start = Math.Max(0, firstVisible - OverscanRows);
        int desiredEnd = Math.Min(totalSafe, firstVisible + visibleRows + OverscanRows);
        int end = Math.Min(desiredEnd, start + MaxWindowRows);
        int count = Math.Max(0, end - start);
        return new FileTreeWindowSlice(
            totalSafe,
            start,
            count,
            start,
            totalSafe - end,
            true);
    }
}
