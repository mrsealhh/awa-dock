using System;
using AwAUI.Graphics;

namespace AwaDock.Services;

/// <summary>
/// AwAUI 渲染缓存硬预算：默认 GPU 纹理 / 图片 / 图层 / 栅格图片 / 字形缓存偏大，
/// 在集成显卡上会抬高进程私有内存。这里统一收紧上限，在内存占用与少量重绘成本之间取平衡。
/// </summary>
public static class RenderCacheBudget
{
    /// <summary>GPU 资源总预算 32 MiB（覆盖图片与图层子预算之和，保留余量）。</summary>
    public const long MaxGpuResourceBytes = 32L << 20;

    /// <summary>GPU 图片纹理缓存 16 MiB。</summary>
    public const long MaxGpuImageCacheBytes = 16L << 20;

    /// <summary>GPU 图层缓存 8 MiB。</summary>
    public const long MaxGpuLayerCacheBytes = 8L << 20;

    /// <summary>CPU 栅格图片缓存 16 MiB。</summary>
    public const long MaxRasterImageCacheBytes = 16L << 20;

    /// <summary>字形图集缓存 4 MiB（中文字形较多，过小会增加重复光栅化）。</summary>
    public const long MaxGlyphCacheBytes = 4L << 20;

    /// <summary>把预算写入 AwAUI 渲染缓存选项。</summary>
    public static void Apply(RenderCacheOptions options)
    {
        if (options is null) return;
        options.MaxGpuResourceBytes = MaxGpuResourceBytes;
        options.MaxGpuImageCacheBytes = MaxGpuImageCacheBytes;
        options.MaxGpuLayerCacheBytes = MaxGpuLayerCacheBytes;
        options.MaxRasterImageCacheBytes = MaxRasterImageCacheBytes;
        options.MaxGlyphCacheBytes = MaxGlyphCacheBytes;
    }

    /// <summary>创建带预算的选项副本（测试与审计用）。</summary>
    public static RenderCacheOptions CreateOptions()
    {
        var options = new RenderCacheOptions();
        Apply(options);
        return options;
    }
}
