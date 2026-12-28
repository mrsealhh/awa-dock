using System.Threading;
using System.Threading.Tasks;

namespace AwaDock.Services;

/// <summary>保存诊断包的结果：成功时 FilePath 为实际写入（或演示宿主模拟）的文件路径。</summary>
public sealed record SupportBundleSaveResult(bool Ok, string FilePath, string Error);

/// <summary>可选宿主能力：把生成的诊断包（.md / .json / .zip）保存到本机用户目录。</summary>
public interface ISupportBundleHost
{
    Task<SupportBundleSaveResult> SaveSupportBundleAsync(string fileName, byte[] content, CancellationToken ct);
}
