using System.Threading.Tasks;

namespace AwaDock.Services;

/// <summary>
/// 可选宿主能力：把纯文本写入系统剪贴板。不加入 <see cref="IHostServices"/> 以保持既有测试 Fake 宿主兼容；
/// 桌面端实现真实剪贴板写入，Headless / 未实现宿主安全失败并提示。
/// </summary>
public interface ITextClipboardHost
{
    Task<bool> SetTextAsync(string text);
}
