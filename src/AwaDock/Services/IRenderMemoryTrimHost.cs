namespace AwaDock.Services;

/// <summary>
/// 渲染层内存释放能力抽象：桌面端由 AwAUI.UIHost 实现绑定；浏览器端与无头演示宿主安全降级为未接入。
/// </summary>
public interface IRenderMemoryTrimHost
{
    /// <summary>请求释放渲染缓存；激进模式会额外清空解码图片保留缓存与字形缓存。返回是否已提交释放。</summary>
    bool TrimRenderMemory(bool aggressive);

    /// <summary>当前解码图片保留缓存的字节数（不可用或异常时返回 0）。</summary>
    long RetainedImageBytes { get; }

    /// <summary>当前解码图片保留缓存的预算字节数（不可用或异常时返回 0）。</summary>
    long RetainedImageBudgetBytes { get; }
}
