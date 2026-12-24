using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;

namespace AwaDock.Desktop.Services;

public sealed partial class DesktopHostServices : IWorkspaceWriteHost, IWorkspaceMediaHost
{
    static readonly UTF8Encoding Utf8NoBom = new(false);

    public Task<WorkspaceFileWriteResult> WriteWorkspaceFileAsync(string workspace, string relativePath, string content, CancellationToken ct) =>
        Task.Run(() => WriteWorkspaceFileCore(workspace, relativePath, content, ct), ct);

    public Task<WorkspaceImageResult> ReadWorkspaceImageAsync(string workspace, string relativePath, CancellationToken ct) =>
        Task.Run(() => ReadWorkspaceImageCore(workspace, relativePath, ct), ct);

    static WorkspaceFileWriteResult WriteWorkspaceFileCore(string workspace, string relativePath, string content, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string pathError = WorkspaceFiles.ValidateEditablePath(workspace, relativePath, out string display, out string full);
        if (pathError.Length > 0)
            return new WorkspaceFileWriteResult(false, display, 0, string.Empty, pathError);
        if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace))
            return new WorkspaceFileWriteResult(false, display, 0, string.Empty, "工作区目录不存在");
        if (Directory.Exists(full))
            return new WorkspaceFileWriteResult(false, display, 0, string.Empty, "目标是一个文件夹，无法保存");
        string? parent = Path.GetDirectoryName(full);
        if (parent is null || !Directory.Exists(parent))
            return new WorkspaceFileWriteResult(false, display, 0, string.Empty, "目标目录不存在");

        string textError = WorkspaceFiles.ValidateWriteText(content);
        if (textError.Length > 0)
            return new WorkspaceFileWriteResult(false, display, 0, string.Empty, textError);
        content ??= string.Empty;

        if (File.Exists(full))
        {
            try
            {
                byte[] sample = new byte[8192];
                int read = 0;
                using (var probe = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    while (read < sample.Length)
                    {
                        int n = probe.Read(sample, read, sample.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                }
                if (read > 0 && WorkspaceFiles.IsBinary(sample.AsSpan(0, read)))
                    return new WorkspaceFileWriteResult(false, display, 0, string.Empty, "二进制文件不支持文本编辑");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return new WorkspaceFileWriteResult(false, display, 0, string.Empty, "无法读取目标文件：" + ex.Message);
            }
        }

        byte[] bytes = Utf8NoBom.GetBytes(content);
        string temp = Path.Combine(parent, "." + Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            ct.ThrowIfCancellationRequested();
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.SequentialScan))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp, full, overwrite: true);
            return new WorkspaceFileWriteResult(true, display, bytes.Length, WorkspaceFiles.ComputeContentVersion(content), string.Empty);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            return new WorkspaceFileWriteResult(false, display, 0, string.Empty, "没有权限保存该文件：" + ex.Message);
        }
        catch (IOException ex)
        {
            return new WorkspaceFileWriteResult(false, display, 0, string.Empty, "保存失败：" + ex.Message);
        }
        catch (Exception ex)
        {
            return new WorkspaceFileWriteResult(false, display, 0, string.Empty, "保存失败：" + ex.Message);
        }
        finally
        {
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            catch
            {
            }
        }
    }

    static WorkspaceImageResult ReadWorkspaceImageCore(string workspace, string relativePath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string display = WorkspaceFiles.ToDisplayPath(relativePath);
        string contentType = WorkspaceFiles.ImageContentTypeFor(display);
        if (!WorkspaceFiles.IsRasterImagePath(display))
            return new WorkspaceImageResult(false, display, Array.Empty<byte>(), contentType, "该文件不是支持的图片格式");
        string? full = WorkspaceFiles.NormalizeWorkspacePath(workspace, relativePath);
        if (full is null)
            return new WorkspaceImageResult(false, display, Array.Empty<byte>(), contentType, "无效的文件路径");
        try
        {
            if (!File.Exists(full))
            {
                string msg = Directory.Exists(full) ? "这是一个文件夹，无法预览图片" : "文件不存在或已被移除";
                return new WorkspaceImageResult(false, display, Array.Empty<byte>(), contentType, msg);
            }
            long size = new FileInfo(full).Length;
            if (size > WorkspaceFiles.MaxImageBytes)
                return new WorkspaceImageResult(false, display, Array.Empty<byte>(), contentType, "图片大小为 " + WorkspaceFiles.FormatSize(size) + "，超过 " + WorkspaceFiles.FormatSize(WorkspaceFiles.MaxImageBytes) + " 预览上限");
            if (size == 0)
                return new WorkspaceImageResult(false, display, Array.Empty<byte>(), contentType, "图片文件为空");
            int want = (int)Math.Min(size, WorkspaceFiles.MaxImageBytes);
            byte[] bytes = new byte[want];
            int total = 0;
            using (var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan))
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
            if (total == 0)
                return new WorkspaceImageResult(false, display, Array.Empty<byte>(), contentType, "图片文件为空");
            return new WorkspaceImageResult(true, display, bytes, contentType, string.Empty);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new WorkspaceImageResult(false, display, Array.Empty<byte>(), contentType, ex.Message);
        }
    }
}
