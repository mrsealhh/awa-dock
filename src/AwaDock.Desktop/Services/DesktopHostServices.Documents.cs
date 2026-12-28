using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;

namespace AwaDock.Desktop.Services;

public sealed partial class DesktopHostServices : IWorkspaceDocumentHost
{
    public const long MaxDocumentPreviewBytes = 24L * 1024 * 1024;

    public Task<WorkspaceDocumentReadResult> ReadWorkspaceDocumentAsync(string workspace, string relativePath, CancellationToken ct) =>
        Task.Run(() => ReadWorkspaceDocumentCore(workspace, relativePath, ct), ct);

    static WorkspaceDocumentReadResult ReadWorkspaceDocumentCore(string workspace, string relativePath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string display = WorkspaceFiles.ToDisplayPath(relativePath);
        if (!DocumentPreviewer.IsPreviewablePath(display))
            return new WorkspaceDocumentReadResult(false, display, Array.Empty<byte>(), 0, "该文件不是支持的文档或媒体类型");
        string? full = WorkspaceFiles.NormalizeWorkspacePath(workspace, relativePath);
        if (full is null)
            return new WorkspaceDocumentReadResult(false, display, Array.Empty<byte>(), 0, "无效的文件路径");
        try
        {
            if (!File.Exists(full))
                return new WorkspaceDocumentReadResult(false, display, Array.Empty<byte>(), 0, "文件不存在或已被移除");
            var info = new FileInfo(full);
            if (info.Length <= 0)
                return new WorkspaceDocumentReadResult(false, display, Array.Empty<byte>(), 0, "文件为空");
            if (info.Length > MaxDocumentPreviewBytes)
                return new WorkspaceDocumentReadResult(false, display, Array.Empty<byte>(), info.Length,
                    "文件大小为 " + WorkspaceFiles.FormatSize(info.Length) + "，超过文档/媒体预览上限 " + WorkspaceFiles.FormatSize(MaxDocumentPreviewBytes));
            byte[] bytes = new byte[(int)info.Length];
            int total = 0;
            using (var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 8192, FileOptions.SequentialScan))
            {
                while (total < bytes.Length)
                {
                    ct.ThrowIfCancellationRequested();
                    int n = fs.Read(bytes, total, bytes.Length - total);
                    if (n <= 0) break;
                    total += n;
                }
            }
            if (total != bytes.Length) Array.Resize(ref bytes, total);
            return new WorkspaceDocumentReadResult(true, display, bytes, total, string.Empty);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new WorkspaceDocumentReadResult(false, display, Array.Empty<byte>(), 0, "读取文件失败：" + ex.Message);
        }
    }
}
