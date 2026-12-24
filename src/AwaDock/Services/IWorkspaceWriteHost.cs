using System.Threading;
using System.Threading.Tasks;

namespace AwaDock.Services;

/// <summary>写入工作区文本文件后的结果：成功时携带规范化路径、字节数与内容版本号。</summary>
public sealed record WorkspaceFileWriteResult(
    bool Ok,
    string RelativePath,
    long SizeBytes,
    string ContentVersion,
    string Error);

/// <summary>读取工作区图片字节后的结果，供图片 data URL 预览使用。</summary>
public sealed record WorkspaceImageResult(
    bool Ok,
    string RelativePath,
    byte[] Bytes,
    string ContentType,
    string Error);

/// <summary>
/// 可选宿主能力：把编辑后的文本写回当前工作区。
/// 不加入 <see cref="IHostServices"/> 以保持既有测试 Fake 宿主兼容；桌面端与演示宿主实现该接口。
/// </summary>
public interface IWorkspaceWriteHost
{
    Task<WorkspaceFileWriteResult> WriteWorkspaceFileAsync(string workspace, string relativePath, string content, CancellationToken ct);
}

/// <summary>可选宿主能力：按工作区相对路径读取图片原始字节（受大小上限保护）。</summary>
public interface IWorkspaceMediaHost
{
    Task<WorkspaceImageResult> ReadWorkspaceImageAsync(string workspace, string relativePath, CancellationToken ct);
}
