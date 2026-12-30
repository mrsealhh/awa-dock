using System;
using System.IO;
using System.Reflection;
using AwAUI.Graphics;
using AwAUI.Imaging;

namespace AwaDock.Services;

/// <summary>
/// 应用图标运行时资源：从嵌入的 assets/icon-256.png 解码成 AwAUI.Graphics.Bitmap。
/// 供主窗口 WindowOptions.Icon / 任务栏 / 第二阶段托盘（TrayIcon.Icon 需要 Bitmap）复用。
/// </summary>
public static class AppIconAssets
{
    public const string IconPngResourceName = "AwaDock.Assets.icon-256.png";

    static byte[]? _cachedPng;

    public static byte[]? TryLoadPngBytes()
    {
        if (_cachedPng is not null) return _cachedPng;
        try
        {
            using Stream? stream = typeof(AppIconAssets).Assembly.GetManifestResourceStream(IconPngResourceName);
            if (stream is null) return null;
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            _cachedPng = memory.ToArray();
            return _cachedPng;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>创建一份新的 256×256 RGBA 图标位图；调用方负责 Dispose（TrayIcon / WindowOptions 各自持有）。</summary>
    public static Bitmap? TryCreateBitmap()
    {
        byte[]? png = TryLoadPngBytes();
        if (png is null || png.Length == 0) return null;
        try { return PngCodec.Decode(png); }
        catch { return null; }
    }
}
