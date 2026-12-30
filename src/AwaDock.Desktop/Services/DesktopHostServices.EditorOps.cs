using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;

namespace AwaDock.Desktop.Services;

public sealed partial class DesktopHostServices : IWorkspaceOpsHost, IWorkspaceFolderOpsHost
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

    // ---------------------------------------------------------------- 文件夹操作（v2.4 目录树）

    public Task<WorkspaceFileOpResult> CreateWorkspaceFolderAsync(string workspace, string relativePath, CancellationToken ct) =>
        Task.Run(() => CreateWorkspaceFolderCore(workspace, relativePath, ct), ct);

    public Task<WorkspaceFileOpResult> RenameWorkspaceFolderAsync(string workspace, string oldPath, string newPath, CancellationToken ct) =>
        Task.Run(() => RenameWorkspaceFolderCore(workspace, oldPath, newPath, ct), ct);

    public Task<WorkspaceFileOpResult> DeleteWorkspaceFolderAsync(string workspace, string relativePath, CancellationToken ct) =>
        Task.Run(() => DeleteWorkspaceFolderCore(workspace, relativePath, ct), ct);

    public Task<WorkspaceFileOpResult> MoveWorkspaceFileAsync(string workspace, string relativePath, string targetFolder, CancellationToken ct) =>
        Task.Run(() => MoveWorkspaceFileCore(workspace, relativePath, targetFolder, ct), ct);

    public Task<WorkspaceFileOpResult> MoveWorkspaceFolderAsync(string workspace, string relativePath, string targetFolder, CancellationToken ct) =>
        Task.Run(() => MoveWorkspaceFolderCore(workspace, relativePath, targetFolder, ct), ct);

    static WorkspaceFileOpResult CreateWorkspaceFolderCore(string workspace, string relativePath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string pathError = WorkspaceOperations.ValidateNewFolderPath(workspace, relativePath, out string display, out string full);
        if (pathError.Length > 0)
            return new WorkspaceFileOpResult(false, display, display, pathError);
        if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace))
            return new WorkspaceFileOpResult(false, display, display, "工作区目录不存在");

        lock (WorkspaceIoGate)
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(full) || Directory.Exists(full))
                return new WorkspaceFileOpResult(false, display, display, "目标已存在：" + display);
            string linkError = WorkspaceOperations.ValidateNoReparsePoints(workspace, full);
            if (linkError.Length > 0)
                return new WorkspaceFileOpResult(false, display, display, linkError);
            try
            {
                Directory.CreateDirectory(full);
                return new WorkspaceFileOpResult(true, display, string.Empty, string.Empty);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (UnauthorizedAccessException ex)
            {
                return new WorkspaceFileOpResult(false, display, display, "没有权限创建文件夹：" + ex.Message);
            }
            catch (IOException ex)
            {
                string message = File.Exists(full) || Directory.Exists(full)
                    ? "目标已存在：" + display
                    : "新建文件夹失败：" + ex.Message;
                return new WorkspaceFileOpResult(false, display, display, message);
            }
            catch (Exception ex)
            {
                return new WorkspaceFileOpResult(false, display, display, "新建文件夹失败：" + ex.Message);
            }
        }
    }

    static WorkspaceFileOpResult RenameWorkspaceFolderCore(string workspace, string oldPath, string newPath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string pathError = WorkspaceOperations.ValidateFolderRenamePath(
            workspace, oldPath, newPath, out string oldDisplay, out string newDisplay, out string oldFull, out string newFull);
        if (pathError.Length > 0)
            return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, pathError);
        if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace))
            return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, "工作区目录不存在");

        lock (WorkspaceIoGate)
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(oldFull))
                return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, "只能重命名文件夹，不支持文件");
            if (!Directory.Exists(oldFull))
                return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, "文件夹不存在或已被移除：" + oldDisplay);
            string oldLinkError = WorkspaceOperations.ValidateNoReparsePoints(workspace, oldFull);
            if (oldLinkError.Length > 0)
                return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, oldLinkError);
            if (WorkspaceOperations.IsReparsePoint(oldFull))
                return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, "路径包含符号链接或重解析点，无法安全操作");
            if (File.Exists(newFull) || Directory.Exists(newFull))
                return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, "目标已存在：" + newDisplay);
            string newLinkError = WorkspaceOperations.ValidateNoReparsePoints(workspace, newFull);
            if (newLinkError.Length > 0)
                return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, newLinkError);
            try
            {
                string? parent = Path.GetDirectoryName(newFull);
                if (parent is null)
                    return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, "无效的文件路径");
                Directory.CreateDirectory(parent);
                string afterCreateLink = WorkspaceOperations.ValidateNoReparsePoints(workspace, newFull);
                if (afterCreateLink.Length > 0)
                    return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, afterCreateLink);
                ct.ThrowIfCancellationRequested();
                // 同卷目录移动原子生效；跨卷场景 Directory.Move 会抛出 IOException 并保持源目录不变。
                Directory.Move(oldFull, newFull);
                return new WorkspaceFileOpResult(true, newDisplay, oldDisplay, string.Empty);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (UnauthorizedAccessException ex)
            {
                return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, "没有权限重命名文件夹：" + ex.Message);
            }
            catch (IOException ex)
            {
                string message = File.Exists(newFull) || Directory.Exists(newFull)
                    ? "目标已存在：" + newDisplay
                    : "重命名文件夹失败：" + ex.Message;
                return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, message);
            }
            catch (Exception ex)
            {
                return new WorkspaceFileOpResult(false, newDisplay, oldDisplay, "重命名文件夹失败：" + ex.Message);
            }
        }
    }

    static WorkspaceFileOpResult DeleteWorkspaceFolderCore(string workspace, string relativePath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string pathError = WorkspaceOperations.ValidateDeleteFolderPath(workspace, relativePath, out string display, out string full);
        if (pathError.Length > 0)
            return new WorkspaceFileOpResult(false, display, display, pathError);
        if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace))
            return new WorkspaceFileOpResult(false, display, display, "工作区目录不存在");

        lock (WorkspaceIoGate)
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(full))
                return new WorkspaceFileOpResult(false, display, display, "只能删除文件夹，不支持文件");
            if (!Directory.Exists(full))
                return new WorkspaceFileOpResult(false, display, display, "文件夹不存在或已被移除：" + display);
            string linkError = WorkspaceOperations.ValidateNoReparsePoints(workspace, full);
            if (linkError.Length > 0)
                return new WorkspaceFileOpResult(false, display, display, linkError);
            try
            {
                // 先完整扫描、拒绝任何符号链接 / 重解析点逃逸，再执行删除，避免半删除脏状态。
                string scanError = ScanDirectoryForDelete(full, display, ct);
                if (scanError.Length > 0)
                    return new WorkspaceFileOpResult(false, display, display, scanError);
                ct.ThrowIfCancellationRequested();
                string deleteError = DeleteDirectoryTree(full, ct);
                if (deleteError.Length > 0)
                    return new WorkspaceFileOpResult(false, display, display, deleteError);
                return new WorkspaceFileOpResult(true, display, display, string.Empty);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (UnauthorizedAccessException ex)
            {
                return new WorkspaceFileOpResult(false, display, display, "没有权限删除文件夹：" + ex.Message);
            }
            catch (IOException ex)
            {
                return new WorkspaceFileOpResult(false, display, display, "删除文件夹失败：" + ex.Message);
            }
            catch (Exception ex)
            {
                return new WorkspaceFileOpResult(false, display, display, "删除文件夹失败：" + ex.Message);
            }
        }
    }

    static string ScanDirectoryForDelete(string dir, string relative, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        FileAttributes attrs;
        try
        {
            attrs = File.GetAttributes(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "无法访问文件夹内容：" + ex.Message;
        }
        if ((attrs & FileAttributes.ReparsePoint) != 0)
            return "文件夹包含符号链接或重解析点，无法安全删除：" + relative;
        string[] entries;
        try
        {
            entries = Directory.GetFileSystemEntries(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "无法读取文件夹内容：" + ex.Message;
        }
        foreach (string entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            string name = Path.GetFileName(entry);
            string childRel = relative + "/" + name;
            FileAttributes childAttrs;
            try
            {
                childAttrs = File.GetAttributes(entry);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return "无法访问：" + childRel + "（" + ex.Message + "）";
            }
            if ((childAttrs & FileAttributes.ReparsePoint) != 0)
                return "文件夹包含符号链接或重解析点，无法安全删除：" + childRel;
            if ((childAttrs & FileAttributes.Directory) != 0)
            {
                string nested = ScanDirectoryForDelete(entry, childRel, ct);
                if (nested.Length > 0) return nested;
            }
        }
        return string.Empty;
    }

    static string DeleteDirectoryTree(string dir, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string[] entries;
        try
        {
            entries = Directory.GetFileSystemEntries(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "无法读取文件夹内容：" + ex.Message;
        }
        foreach (string entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            FileAttributes attrs = File.GetAttributes(entry);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
                return "文件夹包含符号链接或重解析点，无法安全删除";
            if ((attrs & FileAttributes.Directory) != 0)
            {
                string nested = DeleteDirectoryTree(entry, ct);
                if (nested.Length > 0) return nested;
            }
            else
            {
                if ((attrs & FileAttributes.ReadOnly) != 0)
                {
                    attrs &= ~FileAttributes.ReadOnly;
                    File.SetAttributes(entry, attrs);
                }
                File.Delete(entry);
            }
        }
        FileAttributes dirAttrs = File.GetAttributes(dir);
        if ((dirAttrs & FileAttributes.ReadOnly) != 0)
        {
            dirAttrs &= ~FileAttributes.ReadOnly;
            File.SetAttributes(dir, dirAttrs);
        }
        Directory.Delete(dir, recursive: false);
        return string.Empty;
    }

    static WorkspaceFileOpResult MoveWorkspaceFileCore(string workspace, string relativePath, string targetFolder, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string pathError = WorkspaceOperations.ValidateMoveFilePath(
            workspace, relativePath, targetFolder, out string fileDisplay, out string folderDisplay, out string fileFull, out string destinationFull);
        if (pathError.Length > 0)
            return new WorkspaceFileOpResult(false, fileDisplay, fileDisplay, pathError);
        if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace))
            return new WorkspaceFileOpResult(false, fileDisplay, fileDisplay, "工作区目录不存在");

        lock (WorkspaceIoGate)
        {
            ct.ThrowIfCancellationRequested();
            if (Directory.Exists(fileFull))
                return new WorkspaceFileOpResult(false, fileDisplay, fileDisplay, "只能移动工作区内的文件");
            if (!File.Exists(fileFull))
                return new WorkspaceFileOpResult(false, fileDisplay, fileDisplay, "文件不存在或已被移除：" + fileDisplay);
            string oldLinkError = WorkspaceOperations.ValidateNoReparsePoints(workspace, fileFull);
            if (oldLinkError.Length > 0)
                return new WorkspaceFileOpResult(false, fileDisplay, fileDisplay, oldLinkError);
            string? targetDir = Path.GetDirectoryName(destinationFull);
            if (targetDir is null || !Directory.Exists(targetDir))
                return new WorkspaceFileOpResult(false, fileDisplay, fileDisplay, "目标文件夹不存在：" + (folderDisplay.Length == 0 ? "工作区根目录" : folderDisplay));
            if (string.Equals(Path.GetFullPath(fileFull), Path.GetFullPath(destinationFull), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                return new WorkspaceFileOpResult(false, fileDisplay, fileDisplay, "文件已经在目标目录中");
            if (File.Exists(destinationFull) || Directory.Exists(destinationFull))
                return new WorkspaceFileOpResult(false, fileDisplay, fileDisplay, "目标文件已存在：" + destinationFull);
            string destLinkError = WorkspaceOperations.ValidateNoReparsePoints(workspace, destinationFull);
            if (destLinkError.Length > 0)
                return new WorkspaceFileOpResult(false, fileDisplay, fileDisplay, destLinkError);
            try
            {
                string destinationDisplay = CoreWorkspacePath(workspace, destinationFull);
                File.Move(fileFull, destinationFull, overwrite: false);
                return new WorkspaceFileOpResult(true, destinationDisplay, fileDisplay, string.Empty);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (UnauthorizedAccessException ex)
            {
                return new WorkspaceFileOpResult(false, fileDisplay, fileDisplay, "没有权限移动文件：" + ex.Message);
            }
            catch (IOException ex)
            {
                return new WorkspaceFileOpResult(false, fileDisplay, fileDisplay, "移动文件失败：" + ex.Message);
            }
            catch (Exception ex)
            {
                return new WorkspaceFileOpResult(false, fileDisplay, fileDisplay, "移动文件失败：" + ex.Message);
            }
        }
    }

    static WorkspaceFileOpResult MoveWorkspaceFolderCore(string workspace, string relativePath, string targetFolder, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string pathError = WorkspaceOperations.ValidateMoveFolderPath(
            workspace,
            relativePath,
            targetFolder,
            out string folderDisplay,
            out string targetDisplay,
            out string folderFull,
            out string destinationDisplay,
            out string destinationFull);
        if (pathError.Length > 0)
            return new WorkspaceFileOpResult(false, destinationDisplay.Length > 0 ? destinationDisplay : folderDisplay, folderDisplay, pathError);
        if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace))
            return new WorkspaceFileOpResult(false, destinationDisplay, folderDisplay, "工作区目录不存在");

        lock (WorkspaceIoGate)
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(folderFull))
                return new WorkspaceFileOpResult(false, destinationDisplay, folderDisplay, "只能移动文件夹，不支持文件");
            if (!Directory.Exists(folderFull))
                return new WorkspaceFileOpResult(false, destinationDisplay, folderDisplay, "文件夹不存在或已被移除：" + folderDisplay);
            string oldLinkError = WorkspaceOperations.ValidateNoReparsePoints(workspace, folderFull);
            if (oldLinkError.Length > 0)
                return new WorkspaceFileOpResult(false, destinationDisplay, folderDisplay, oldLinkError);
            if (WorkspaceOperations.IsReparsePoint(folderFull))
                return new WorkspaceFileOpResult(false, destinationDisplay, folderDisplay, "路径包含符号链接或重解析点，无法安全操作");

            string? targetDir = Path.GetDirectoryName(destinationFull);
            if (targetDir is null || !Directory.Exists(targetDir) || File.Exists(targetDir))
                return new WorkspaceFileOpResult(false, destinationDisplay, folderDisplay, "目标文件夹不存在：" + (targetDisplay.Length == 0 ? "工作区根目录" : targetDisplay));
            string destLinkError = WorkspaceOperations.ValidateNoReparsePoints(workspace, destinationFull);
            if (destLinkError.Length > 0)
                return new WorkspaceFileOpResult(false, destinationDisplay, folderDisplay, destLinkError);
            if (File.Exists(destinationFull) || Directory.Exists(destinationFull))
                return new WorkspaceFileOpResult(false, destinationDisplay, folderDisplay, "目标已存在：" + destinationDisplay);

            string oldNorm;
            string newNorm;
            try
            {
                oldNorm = Path.GetFullPath(folderFull);
                newNorm = Path.GetFullPath(destinationFull);
            }
            catch
            {
                return new WorkspaceFileOpResult(false, destinationDisplay, folderDisplay, "无效的文件路径");
            }
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            string oldPrefix = oldNorm.EndsWith(Path.DirectorySeparatorChar) ? oldNorm : oldNorm + Path.DirectorySeparatorChar;
            if (string.Equals(oldNorm, newNorm, comparison) || newNorm.StartsWith(oldPrefix, comparison))
                return new WorkspaceFileOpResult(false, destinationDisplay, folderDisplay, "不能把文件夹移动到自身内部");

            string scanError = ScanDirectoryForMove(folderFull, folderDisplay, ct);
            if (scanError.Length > 0)
                return new WorkspaceFileOpResult(false, destinationDisplay, folderDisplay, scanError);
            try
            {
                ct.ThrowIfCancellationRequested();
                // 同卷目录移动原子生效；跨卷场景 Directory.Move 会抛出 IOException 并保持源目录不变。
                Directory.Move(folderFull, destinationFull);
                return new WorkspaceFileOpResult(true, destinationDisplay, folderDisplay, string.Empty);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (UnauthorizedAccessException ex)
            {
                return new WorkspaceFileOpResult(false, destinationDisplay, folderDisplay, "没有权限移动文件夹：" + ex.Message);
            }
            catch (IOException ex)
            {
                string message = File.Exists(destinationFull) || Directory.Exists(destinationFull)
                    ? "目标已存在：" + destinationDisplay
                    : "移动文件夹失败：" + ex.Message;
                return new WorkspaceFileOpResult(false, destinationDisplay, folderDisplay, message);
            }
            catch (Exception ex)
            {
                return new WorkspaceFileOpResult(false, destinationDisplay, folderDisplay, "移动文件夹失败：" + ex.Message);
            }
        }
    }

    static string ScanDirectoryForMove(string dir, string relative, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        FileAttributes attrs;
        try
        {
            attrs = File.GetAttributes(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "无法访问文件夹内容：" + ex.Message;
        }
        if ((attrs & FileAttributes.ReparsePoint) != 0)
            return "文件夹包含符号链接或重解析点，无法安全移动：" + relative;
        string[] entries;
        try
        {
            entries = Directory.GetFileSystemEntries(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "无法读取文件夹内容：" + ex.Message;
        }
        foreach (string entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            string name = Path.GetFileName(entry);
            string childRel = relative + "/" + name;
            FileAttributes childAttrs;
            try
            {
                childAttrs = File.GetAttributes(entry);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return "无法访问：" + childRel + "（" + ex.Message + "）";
            }
            if ((childAttrs & FileAttributes.ReparsePoint) != 0)
                return "文件夹包含符号链接或重解析点，无法安全移动：" + childRel;
            if ((childAttrs & FileAttributes.Directory) != 0)
            {
                string nested = ScanDirectoryForMove(entry, childRel, ct);
                if (nested.Length > 0) return nested;
            }
        }
        return string.Empty;
    }

    static string CoreWorkspacePath(string workspace, string fullPath)
    {
        try
        {
            string root = Path.GetFullPath(workspace);
            string rel = Path.GetRelativePath(root, Path.GetFullPath(fullPath));
            return WorkspaceFiles.ToDisplayPath(rel);
        }
        catch
        {
            return WorkspaceFiles.ToDisplayPath(fullPath);
        }
    }
}
