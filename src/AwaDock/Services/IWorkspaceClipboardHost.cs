using System.Threading;
using System.Threading.Tasks;

namespace AwaDock.Services;

/// <summary>剪贴板写入结果状态，用于界面给出本地化失败原因。</summary>
public enum WorkspaceClipboardStatus
{
    Ok,
    Unsupported,
    DecodeFailed,
    NoFile,
    Denied,
    Failed,
}

/// <summary>一次剪贴板写入的结果：成功 / 失败原因分类 / 原始错误信息。</summary>
public sealed record WorkspaceClipboardResult(bool Ok, WorkspaceClipboardStatus Status, string Error)
{
    public static WorkspaceClipboardResult Success() => new(true, WorkspaceClipboardStatus.Ok, string.Empty);

    public static WorkspaceClipboardResult Failure(WorkspaceClipboardStatus status, string error) =>
        new(false, status, error ?? string.Empty);
}

/// <summary>
/// 可选宿主能力：把工作区图片像素或文件路径写入系统剪贴板。不加入 <see cref="IHostServices"/> 以保持既有测试 Fake 宿主兼容；
/// 桌面端实现真实剪贴板写入，Headless / 浏览器未实现时安全降级为不支持提示。
/// </summary>
public interface IWorkspaceClipboardHost
{
    /// <summary>把图片字节解码为位图后作为图片写入系统剪贴板。</summary>
    Task<WorkspaceClipboardResult> CopyWorkspaceImageAsync(string workspace, string relativePath, byte[] imageBytes, string contentType, CancellationToken ct);

    /// <summary>把工作区内的图片文件作为文件列表写入系统剪贴板。</summary>
    Task<WorkspaceClipboardResult> CopyWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct);
}
