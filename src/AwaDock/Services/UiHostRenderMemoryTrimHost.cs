using System;
using AwAUI.UI;

namespace AwaDock.Services;

/// <summary>
/// 用 AwAUI 0.3.8 的 <see cref="UIHost.TrimMemory(bool)"/> 实现渲染内存释放。
/// UIHost.TrimMemory 会释放渲染后端缓存/纹理、文本引擎字形缓存，激进模式还会调用
/// UIRoot.Images.ClearRetained() 清空解码图片保留缓存；必须在 UI 线程调用，跨线程时投递到 Host 的 Dispatcher。
/// </summary>
public sealed class UiHostRenderMemoryTrimHost : IRenderMemoryTrimHost
{
    readonly UIHost _host;

    public UiHostRenderMemoryTrimHost(UIHost host)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
    }

    public bool TrimRenderMemory(bool aggressive)
    {
        try
        {
            var dispatcher = _host.Dispatcher;
            if (dispatcher is null || dispatcher.CheckAccess())
            {
                _host.TrimMemory(aggressive);
                return true;
            }
            var host = _host;
            dispatcher.Post(() =>
            {
                try { host.TrimMemory(aggressive); } catch { }
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public long RetainedImageBytes
    {
        get
        {
            try
            {
                var root = _host.Root;
                if (root is null) return 0;
                var images = root.Images;
                return images is null ? 0 : Math.Max(0, images.RetainedDecodedBytes);
            }
            catch
            {
                return 0;
            }
        }
    }

    public long RetainedImageBudgetBytes
    {
        get
        {
            try
            {
                var root = _host.Root;
                if (root is null) return 0;
                var images = root.Images;
                return images is null ? 0 : Math.Max(0, images.MaxRetainedDecodedBytes);
            }
            catch
            {
                return 0;
            }
        }
    }
}
