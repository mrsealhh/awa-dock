using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;

namespace AwaDock.Desktop.Services;

public sealed partial class DesktopHostServices : IWorkspaceOpsHost
{
    // 桌面端工作区写操作串行化：把「版本比对 + 临时文件 + 原子替换」放在同一临界区内，避免并发保存互相穿插。
    static readonly object WorkspaceIoGate = new();

    public Task<WorkspaceFileWriteResult> CreateWorkspaceFileAsync(string workspace, string relativePath, string content, CancellationToken ct) =>
        Task.Run(() => CreateWorkspaceFileCore(workspace, relativePath, content, ct), ct);

    public Task<WorkspaceFileOpResult> RenameWorkspaceFileAsync(string workspace, string oldPath, string newPath, CancellationToken ct) =>
        Task.Run(() => RenameWorkspaceFileCore(workspace, oldPath, newPath, ct), ct);

    public Task<WorkspaceFileOpResult> DeleteWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) =>
        Task.Run(() => DeleteWorkspaceFileCore(workspace, relativePath, ct), ct);

    public Task<WorkspaceCheckedWriteResult> WriteWorkspaceFileWithVersionAsync(
        string workspace,
        string relativePath,
        string content,
        string expectedVersion,
        bool force,
        CancellationToken ct) =>
        Task.Run(() => WriteWorkspaceFileWithVersionCore(workspace, relativePath, content, expectedVersion, force, ct), ct);

    static WorkspaceFileWriteResult CreateWorkspaceFileCore(string workspace, string relativePath, string content, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string pathError = WorkspaceOperations.ValidateNewFilePath(workspace, relativePath, out string display, out string full);
        if (pathError.Length > 0)
            return new WorkspaceFileWriteResult(false, display, 0, string.Empty, pathError);
        if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace))
            return new WorkspaceFileWriteResult(false, display, 0, string.Empty, "工作区目录不存在");
        string textError = WorkspaceFiles.ValidateWriteText(content);
        if (textError.Length > 0)
            return new WorkspaceFileWriteResult(false, display, 0, string.Empty, textError);
        content ??= string.Empty;

        lock (WorkspaceIoGate)
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(full) || Directory.Exists(full))
                return new WorkspaceFileWriteResult(false, display, 0, string.Empty, "文件已存在：" + display);
            string linkError = WorkspaceOperations.ValidateNoReparsePoints(workspace, full);
            if (linkError.Length > 0)
                return new WorkspaceFileWriteResult(false, display, 0, string.Empty, linkError);

            byte[] bytes = Utf8NoBom.GetBytes(content);
            string? parent = Path.GetDirectoryName(full);
            if (parent is null)
                return new WorkspaceFileWriteResult(false, display, 0, string.Empty, "无效的文件路径");
            string temp = Path.Combine(parent, "." + Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                Directory.CreateDirectory(parent);
                // 创建目录后再校验一次，避免父级目录被替换为链接。
                linkError = WorkspaceOperations.ValidateNoReparsePoints(workspace, full);
                if (linkError.Length > 0)
                    return new WorkspaceFileWriteResult(false, display, 0, string.Empty, linkError);
                using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.SequentialScan))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(flushToDisk: true);
                }
                ct.ThrowIfCancellationRequested();
                File.Move(temp, full, overwrite: false);
                return new WorkspaceFileWriteResult(true, display, bytes.Length, WorkspaceFiles.ComputeContentVersion(content), string.Empty);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (UnauthorizedAccessException ex)
            {
                return new WorkspaceFileWriteResult(false, display, 0, string.Empty, "没有权限创建文件：" + ex.Message);
            }
            catch (IOException ex)
            {
                string message = File.Exists(full) || Directory.Exists(full)
                    ? "文件已存在：" + display
                    : "新建文件失败：" + ex.Message;
                return new WorkspaceFileWriteResult(false, display, 0, string.Empty, message);
            }
            catch (Exception ex)
            {
                return new WorkspaceFileWriteResult(false, display, 0, string.Empty, "新建文件失败：" + ex.Message);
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
    }

    static WorkspaceFileOpResult RenameWorkspaceFileCore(string workspace, string oldPath, string newPath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string pathError = WorkspaceOperations.ValidateRenamePath(workspace, oldPath, newPath, out string oldDisplay, out string newDisplay, out string oldFull, out string newFull);
        if (pathError.Length > 0)
            return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, pathError);
        if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace))
            return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, "工作区目录不存在");

        lock (WorkspaceIoGate)
        {
            ct.ThrowIfCancellationRequested();
            if (Directory.Exists(oldFull))
                return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, "只能重命名工作区内的文件，不支持文件夹");
            if (!File.Exists(oldFull))
                return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, "文件不存在或已被移除：" + oldDisplay);
            string oldLinkError = WorkspaceOperations.ValidateNoReparsePoints(workspace, oldFull);
            if (oldLinkError.Length > 0)
                return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, oldLinkError);
            if (File.Exists(newFull) || Directory.Exists(newFull))
                return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, "目标文件已存在：" + newDisplay);
            string newLinkError = WorkspaceOperations.ValidateNoReparsePoints(workspace, newFull);
            if (newLinkError.Length > 0)
                return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, newLinkError);
            try
            {
                string? parent = Path.GetDirectoryName(newFull);
                if (parent is null)
                    return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, "无效的文件路径");
                Directory.CreateDirectory(parent);
                ct.ThrowIfCancellationRequested();
                File.Move(oldFull, newFull, overwrite: false);
                return new WorkspaceFileOpResult(true, newDisplay, oldDisplay, string.Empty);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (UnauthorizedAccessException ex)
            {
                return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, "没有权限重命名文件：" + ex.Message);
            }
            catch (IOException ex)
            {
                string message = File.Exists(newFull) || Directory.Exists(newFull)
                    ? "目标文件已存在：" + newDisplay
                    : "重命名失败：" + ex.Message;
                return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, message);
            }
            catch (Exception ex)
            {
                return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, "重命名失败：" + ex.Message);
            }
        }
    }

    static WorkspaceFileOpResult DeleteWorkspaceFileCore(string workspace, string relativePath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string pathError = WorkspaceOperations.ValidateDeletePath(workspace, relativePath, out string display, out string full);
        if (pathError.Length > 0)
            return new WorkspaceFileOpResult(false, display, display, pathError);
        if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace))
            return new WorkspaceFileOpResult(false, display, display, "工作区目录不存在");

        lock (WorkspaceIoGate)
        {
            ct.ThrowIfCancellationRequested();
            if (Directory.Exists(full))
                return new WorkspaceFileOpResult(false, display, display, "只能删除工作区内的文件，不支持删除文件夹");
            if (!File.Exists(full))
                return new WorkspaceFileOpResult(false, display, display, "文件不存在或已被移除：" + display);
            string linkError = WorkspaceOperations.ValidateNoReparsePoints(workspace, full);
            if (linkError.Length > 0)
                return new WorkspaceFileOpResult(false, display, display, linkError);
            try
            {
                File.Delete(full);
                return new WorkspaceFileOpResult(true, display, display, string.Empty);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (UnauthorizedAccessException ex)
            {
                return new WorkspaceFileOpResult(false, display, display, "没有权限删除文件：" + ex.Message);
            }
            catch (IOException ex)
            {
                return new WorkspaceFileOpResult(false, display, display, "删除失败：" + ex.Message);
            }
            catch (Exception ex)
            {
                return new WorkspaceFileOpResult(false, display, display, "删除失败：" + ex.Message);
            }
        }
    }

    static WorkspaceCheckedWriteResult WriteWorkspaceFileWithVersionCore(
        string workspace,
        string relativePath,
        string content,
        string expectedVersion,
        bool force,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string pathError = WorkspaceFiles.ValidateEditablePath(workspace, relativePath, out string display, out string full);
        if (pathError.Length > 0)
            return WorkspaceCheckedWriteResult.Failure(display, pathError);
        if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace))
            return WorkspaceCheckedWriteResult.Failure(display, "工作区目录不存在");
        if (Directory.Exists(full))
            return WorkspaceCheckedWriteResult.Failure(display, "目标是一个文件夹，无法保存");
        string textError = WorkspaceFiles.ValidateWriteText(content);
        if (textError.Length > 0)
            return WorkspaceCheckedWriteResult.Failure(display, textError);
        content ??= string.Empty;

        lock (WorkspaceIoGate)
        {
            ct.ThrowIfCancellationRequested();
            string? parent = Path.GetDirectoryName(full);
            if (parent is null || !Directory.Exists(parent))
                return WorkspaceCheckedWriteResult.Failure(display, "目标目录不存在");
            string linkError = WorkspaceOperations.ValidateNoReparsePoints(workspace, full);
            if (linkError.Length > 0)
                return WorkspaceCheckedWriteResult.Failure(display, linkError);

            bool exists = File.Exists(full);
            string diskText = string.Empty;
            string diskVersion = string.Empty;
            if (exists)
            {
                try
                {
                    if (!force)
                    {
                        long length = new FileInfo(full).Length;
                        if (length > WorkspaceFiles.MaxEditableBytes)
                        {
                            string tooLargeMessage = "磁盘文件已更新且超过 " + WorkspaceFiles.FormatSize(WorkspaceFiles.MaxEditableBytes) + "，无法自动比对版本";
                            return WorkspaceCheckedWriteResult.ConflictResult(display, string.Empty, string.Empty, true, tooLargeMessage);
                        }
                        byte[] all = ReadAllBytesShared(full);
                        if (all.Length > 0 && WorkspaceFiles.IsBinary(all.AsSpan(0, Math.Min(all.Length, 8192))))
                            return WorkspaceCheckedWriteResult.Failure(display, "二进制文件不支持文本编辑");
                        diskText = WorkspaceFiles.DecodeText(all);
                        diskVersion = WorkspaceFiles.ComputeContentVersion(diskText);
                    }
                    else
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
                            return WorkspaceCheckedWriteResult.Failure(display, "二进制文件不支持文本编辑");
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    return WorkspaceCheckedWriteResult.Failure(display, "无法读取目标文件：" + ex.Message);
                }
            }

            if (!force && WorkspaceOperations.HasConflict(expectedVersion, diskVersion, exists))
            {
                string conflictMessage = exists
                    ? "文件已在磁盘上被修改，请选择重新加载磁盘版本或覆盖保存"
                    : "文件已在磁盘上被移除，请选择重新加载或覆盖保存";
                return WorkspaceCheckedWriteResult.ConflictResult(display, diskText, diskVersion, exists, conflictMessage);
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
                return WorkspaceCheckedWriteResult.Success(display, bytes.Length, WorkspaceFiles.ComputeContentVersion(content));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (UnauthorizedAccessException ex)
            {
                return WorkspaceCheckedWriteResult.Failure(display, "没有权限保存该文件：" + ex.Message);
            }
            catch (IOException ex)
            {
                return WorkspaceCheckedWriteResult.Failure(display, "保存失败：" + ex.Message);
            }
            catch (Exception ex)
            {
                return WorkspaceCheckedWriteResult.Failure(display, "保存失败：" + ex.Message);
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
    }

    static byte[] ReadAllBytesShared(string full)
    {
        using var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);
        using var buffer = new MemoryStream();
        fs.CopyTo(buffer);
        return buffer.ToArray();
    }
}
