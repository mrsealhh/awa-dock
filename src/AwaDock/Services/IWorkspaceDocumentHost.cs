using System.Threading;
using System.Threading.Tasks;

namespace AwaDock.Services;

/// <summary>读取工作区文档 / 媒体原始字节的结果；用于 Office / PDF / 音视频容器信息预览。</summary>
public sealed record WorkspaceDocumentReadResult(
    bool Ok,
    string RelativePath,
    byte[] Bytes,
    long SizeBytes,
    string Error);

/// <summary>可选宿主能力：按工作区相对路径读取文档 / 媒体原始字节（受大小上限保护）。</summary>
public interface IWorkspaceDocumentHost
{
    Task<WorkspaceDocumentReadResult> ReadWorkspaceDocumentAsync(string workspace, string relativePath, CancellationToken ct);
}
