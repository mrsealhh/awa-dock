using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;

namespace AwaDock.Services;

public sealed partial class DemoHostServices : IWorkspaceDocumentHost
{
    public Task<WorkspaceDocumentReadResult> ReadWorkspaceDocumentAsync(string workspace, string relativePath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string display = WorkspaceFiles.ToDisplayPath(relativePath);
        if (!DocumentPreviewer.IsPreviewablePath(display))
            return Task.FromResult(new WorkspaceDocumentReadResult(false, display, Array.Empty<byte>(), 0, "该文件不是支持的文档或媒体类型"));
        if (WorkspaceFiles.NormalizeWorkspacePath(string.IsNullOrWhiteSpace(workspace) ? DefaultWorkspace : workspace, relativePath) is null)
            return Task.FromResult(new WorkspaceDocumentReadResult(false, display, Array.Empty<byte>(), 0, "无效的文件路径"));
        try
        {
            string? matched = DemoAllPaths().FirstOrDefault(p => string.Equals(p, display, StringComparison.OrdinalIgnoreCase));
            if (matched is null)
                return Task.FromResult(new WorkspaceDocumentReadResult(false, display, Array.Empty<byte>(), 0, "未找到文件：" + display));
            byte[] bytes = DemoBytesFor(matched);
            return Task.FromResult(new WorkspaceDocumentReadResult(true, matched, bytes, bytes.LongLength, string.Empty));
        }
        catch (Exception ex)
        {
            return Task.FromResult(new WorkspaceDocumentReadResult(false, display, Array.Empty<byte>(), 0, "读取文件失败：" + ex.Message));
        }
    }
}
