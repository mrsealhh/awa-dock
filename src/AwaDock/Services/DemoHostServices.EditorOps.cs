using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;

namespace AwaDock.Services;

public sealed partial class DemoHostServices : IWorkspaceOpsHost, IWorkspaceFolderOpsHost
{
    // 被重命名 / 删除的内置演示文件路径：列表与读取时跳过，之后重新创建时按额外文件处理。
    readonly HashSet<string> _demoRemovedBasePaths = new(StringComparer.OrdinalIgnoreCase);

    // 演示宿主没有真实目录：显式记录新建 / 重命名的空目录，文件所在目录由路径前缀推导。
    readonly HashSet<string> _demoFolders = new(StringComparer.OrdinalIgnoreCase);

    bool DemoPathExistsLocked(string display) =>
        DemoAllPaths().Any(p => string.Equals(p, display, StringComparison.OrdinalIgnoreCase));

    string ResolveDemoKeyLocked(string display, out bool exists)
    {
        string baseKey = DemoBytesPathMatch(display);
        if (baseKey.Length > 0 && !_demoRemovedBasePaths.Contains(baseKey))
        {
            exists = true;
            return baseKey;
        }
        string extraKey = CanonicalDemoExtraPath(display);
        if (_demoExtraPaths.Contains(extraKey, StringComparer.OrdinalIgnoreCase))
        {
            exists = true;
            return extraKey;
        }
        exists = false;
        return extraKey;
    }

    byte[] ReadDemoBytesForOpLocked(string display, out string key, out bool exists)
    {
        key = ResolveDemoKeyLocked(display, out exists);
        if (!exists) return Array.Empty<byte>();
        if (_demoOverrides.TryGetValue(key, out byte[]? overridden)) return overridden;
        string baseKey = DemoBytesPathMatch(key);
        return baseKey.Length > 0 ? DemoBytes(baseKey) : Array.Empty<byte>();
    }

    public Task<WorkspaceFileWriteResult> CreateWorkspaceFileAsync(string workspace, string relativePath, string content, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string root = string.IsNullOrWhiteSpace(workspace) ? DefaultWorkspace : workspace;
        string pathError = WorkspaceOperations.ValidateNewFilePath(root, relativePath, out string display, out _);
        if (pathError.Length > 0)
            return Task.FromResult(new WorkspaceFileWriteResult(false, display, 0, string.Empty, pathError));
        string textError = WorkspaceFiles.ValidateWriteText(content);
        if (textError.Length > 0)
            return Task.FromResult(new WorkspaceFileWriteResult(false, display, 0, string.Empty, textError));
        content ??= string.Empty;

        lock (_demoFileGate)
        {
            if (DemoPathExistsLocked(display))
                return Task.FromResult(new WorkspaceFileWriteResult(false, display, 0, string.Empty, "文件已存在：" + display));
            byte[] bytes = Utf8NoBom.GetBytes(content);
            _demoOverrides[display] = bytes;
            if (!_demoExtraPaths.Contains(display, StringComparer.OrdinalIgnoreCase))
                _demoExtraPaths.Add(display);
            return Task.FromResult(new WorkspaceFileWriteResult(true, display, bytes.Length, WorkspaceFiles.ComputeContentVersion(content), string.Empty));
        }
    }

    public Task<WorkspaceFileOpResult> RenameWorkspaceFileAsync(string workspace, string oldPath, string newPath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string root = string.IsNullOrWhiteSpace(workspace) ? DefaultWorkspace : workspace;
        string pathError = WorkspaceOperations.ValidateRenamePath(root, oldPath, newPath, out string oldDisplay, out string newDisplay, out _, out _);
        if (pathError.Length > 0)
            return Task.FromResult(new WorkspaceFileOpResult(false, newDisplay, oldDisplay, pathError));

        lock (_demoFileGate)
        {
            string? existing = DemoAllPaths().FirstOrDefault(p => string.Equals(p, oldDisplay, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
                return Task.FromResult(new WorkspaceFileOpResult(false, newDisplay, oldDisplay, "文件不存在或已被移除：" + oldDisplay));
            if (DemoPathExistsLocked(newDisplay))
                return Task.FromResult(new WorkspaceFileOpResult(false, newDisplay, oldDisplay, "目标文件已存在：" + newDisplay));

            byte[] bytes = ReadDemoBytesForOpLocked(existing, out _, out bool exists);
            if (!exists)
                return Task.FromResult(new WorkspaceFileOpResult(false, newDisplay, oldDisplay, "文件不存在或已被移除：" + oldDisplay));

            string oldBase = DemoBytesPathMatch(existing);
            if (oldBase.Length > 0)
            {
                _demoRemovedBasePaths.Add(oldBase);
                _demoOverrides.Remove(oldBase);
            }
            string oldCanonical = CanonicalDemoExtraPath(existing);
            _demoOverrides.Remove(oldCanonical);
            _demoOverrides.Remove(existing);
            _demoExtraPaths.RemoveAll(p => string.Equals(p, existing, StringComparison.OrdinalIgnoreCase));

            string newKey = newDisplay;
            _demoOverrides[newKey] = bytes;
            if (!_demoExtraPaths.Contains(newKey, StringComparer.OrdinalIgnoreCase))
                _demoExtraPaths.Add(newKey);
            return Task.FromResult(new WorkspaceFileOpResult(true, newKey, existing, string.Empty));
        }
    }

    public Task<WorkspaceFileOpResult> DeleteWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string root = string.IsNullOrWhiteSpace(workspace) ? DefaultWorkspace : workspace;
        string pathError = WorkspaceOperations.ValidateDeletePath(root, relativePath, out string display, out _);
        if (pathError.Length > 0)
            return Task.FromResult(new WorkspaceFileOpResult(false, display, display, pathError));

        lock (_demoFileGate)
        {
            string? existing = DemoAllPaths().FirstOrDefault(p => string.Equals(p, display, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
                return Task.FromResult(new WorkspaceFileOpResult(false, display, display, "文件不存在或已被移除：" + display));

            string baseKey = DemoBytesPathMatch(existing);
            if (baseKey.Length > 0)
            {
                _demoRemovedBasePaths.Add(baseKey);
                _demoOverrides.Remove(baseKey);
            }
            string canonical = CanonicalDemoExtraPath(existing);
            _demoOverrides.Remove(canonical);
            _demoOverrides.Remove(existing);
            _demoExtraPaths.RemoveAll(p => string.Equals(p, existing, StringComparison.OrdinalIgnoreCase));
            return Task.FromResult(new WorkspaceFileOpResult(true, existing, existing, string.Empty));
        }
    }

    public Task<WorkspaceCheckedWriteResult> WriteWorkspaceFileWithVersionAsync(
        string workspace,
        string relativePath,
        string content,
        string expectedVersion,
        bool force,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string root = string.IsNullOrWhiteSpace(workspace) ? DefaultWorkspace : workspace;
        string pathError = WorkspaceFiles.ValidateEditablePath(root, relativePath, out string display, out _);
        if (pathError.Length > 0)
            return Task.FromResult(WorkspaceCheckedWriteResult.Failure(display, pathError));
        string textError = WorkspaceFiles.ValidateWriteText(content);
        if (textError.Length > 0)
            return Task.FromResult(WorkspaceCheckedWriteResult.Failure(display, textError));
        content ??= string.Empty;

        lock (_demoFileGate)
        {
            byte[] existingBytes = ReadDemoBytesForOpLocked(display, out string key, out bool exists);
            if (exists && existingBytes.Length > 0 && WorkspaceFiles.IsBinary(existingBytes))
                return Task.FromResult(WorkspaceCheckedWriteResult.Failure(display, "二进制文件不支持文本编辑"));

            string diskText = exists ? WorkspaceFiles.DecodeText(existingBytes) : string.Empty;
            string diskVersion = exists ? WorkspaceFiles.ComputeContentVersion(diskText) : string.Empty;
            string resultPath = exists ? key : display;
            if (!force && WorkspaceOperations.HasConflict(expectedVersion, diskVersion, exists))
            {
                string message = exists
                    ? "文件已在磁盘上被修改，请选择重新加载磁盘版本或覆盖保存"
                    : "文件已在磁盘上被移除，请选择重新加载或覆盖保存";
                return Task.FromResult(WorkspaceCheckedWriteResult.ConflictResult(resultPath, diskText, diskVersion, exists, message));
            }

            byte[] bytes = Utf8NoBom.GetBytes(content);
            _demoOverrides[key] = bytes;
            if (!exists)
            {
                string baseKey = DemoBytesPathMatch(resultPath);
                bool isActiveBase = baseKey.Length > 0 && !_demoRemovedBasePaths.Contains(baseKey);
                if (!isActiveBase && !_demoExtraPaths.Contains(key, StringComparer.OrdinalIgnoreCase))
                    _demoExtraPaths.Add(key);
            }
            return Task.FromResult(WorkspaceCheckedWriteResult.Success(resultPath, bytes.Length, WorkspaceFiles.ComputeContentVersion(content)));
        }
    }

    // ---------------------------------------------------------------- 文件夹操作（演示内存实现）

    bool DemoFolderExistsLocked(string display)
    {
        string folder = WorkspaceFiles.ToDisplayPath(display);
        if (folder.Length == 0) return true; // 工作区根目录始终存在
        if (_demoFolders.Contains(folder)) return true;
        string prefix = folder + "/";
        foreach (string path in DemoAllPaths())
        {
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    void RemoveDemoFileLocked(string existing)
    {
        string baseKey = DemoBytesPathMatch(existing);
        if (baseKey.Length > 0 && !_demoRemovedBasePaths.Contains(baseKey))
        {
            _demoRemovedBasePaths.Add(baseKey);
            _demoOverrides.Remove(baseKey);
        }
        string canonical = CanonicalDemoExtraPath(existing);
        _demoOverrides.Remove(canonical);
        _demoOverrides.Remove(existing);
        _demoExtraPaths.RemoveAll(p => string.Equals(p, existing, StringComparison.OrdinalIgnoreCase));
    }

    void AddDemoFileLocked(string display, byte[] bytes)
    {
        _demoOverrides[display] = bytes;
        if (!_demoExtraPaths.Contains(display, StringComparer.OrdinalIgnoreCase))
            _demoExtraPaths.Add(display);
    }

    public Task<WorkspaceFileOpResult> CreateWorkspaceFolderAsync(string workspace, string relativePath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string root = string.IsNullOrWhiteSpace(workspace) ? DefaultWorkspace : workspace;
        string pathError = WorkspaceOperations.ValidateNewFolderPath(root, relativePath, out string display, out _);
        if (pathError.Length > 0)
            return Task.FromResult(new WorkspaceFileOpResult(false, display, display, pathError));

        lock (_demoFileGate)
        {
            if (DemoPathExistsLocked(display))
                return Task.FromResult(new WorkspaceFileOpResult(false, display, display, "目标已存在：" + display));
            if (DemoFolderExistsLocked(display))
                return Task.FromResult(new WorkspaceFileOpResult(false, display, display, "目标已存在：" + display));
            _demoFolders.Add(display);
            return Task.FromResult(new WorkspaceFileOpResult(true, display, string.Empty, string.Empty));
        }
    }

    public Task<WorkspaceFileOpResult> RenameWorkspaceFolderAsync(string workspace, string oldPath, string newPath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string root = string.IsNullOrWhiteSpace(workspace) ? DefaultWorkspace : workspace;
        string pathError = WorkspaceOperations.ValidateFolderRenamePath(
            root, oldPath, newPath, out string oldDisplay, out string newDisplay, out _, out _);
        if (pathError.Length > 0)
            return Task.FromResult(new WorkspaceFileOpResult(false, newDisplay, oldDisplay, pathError));

        lock (_demoFileGate)
        {
            if (DemoPathExistsLocked(oldDisplay))
                return Task.FromResult(new WorkspaceFileOpResult(false, newDisplay, oldDisplay, "只能重命名文件夹，不支持文件"));
            if (!DemoFolderExistsLocked(oldDisplay))
                return Task.FromResult(new WorkspaceFileOpResult(false, newDisplay, oldDisplay, "文件夹不存在或已被移除：" + oldDisplay));
            if (DemoPathExistsLocked(newDisplay) || DemoFolderExistsLocked(newDisplay))
                return Task.FromResult(new WorkspaceFileOpResult(false, newDisplay, oldDisplay, "目标已存在：" + newDisplay));

            var movedFiles = new List<(string NewPath, byte[] Bytes)>();
            foreach (string path in DemoAllPaths())
            {
                if (!WorkspaceOperations.IsPathWithinOrEqual(path, oldDisplay)) continue;
                byte[] bytes = ReadDemoBytesForOpLocked(path, out _, out bool exists);
                if (!exists) continue;
                movedFiles.Add((WorkspaceOperations.ReplacePathPrefix(path, oldDisplay, newDisplay), bytes));
            }
            foreach (string path in DemoAllPaths())
            {
                if (!WorkspaceOperations.IsPathWithinOrEqual(path, oldDisplay)) continue;
                RemoveDemoFileLocked(path);
            }
            foreach (var moved in movedFiles)
                AddDemoFileLocked(moved.NewPath, moved.Bytes);

            var movedFolders = new List<string>();
            foreach (string folder in _demoFolders)
            {
                if (WorkspaceOperations.IsPathWithinOrEqual(folder, oldDisplay))
                    movedFolders.Add(WorkspaceOperations.ReplacePathPrefix(folder, oldDisplay, newDisplay));
            }
            _demoFolders.RemoveWhere(f => WorkspaceOperations.IsPathWithinOrEqual(f, oldDisplay));
            foreach (string folder in movedFolders) _demoFolders.Add(folder);
            if (movedFolders.Count == 0 && movedFiles.Count == 0) _demoFolders.Add(newDisplay);
            return Task.FromResult(new WorkspaceFileOpResult(true, newDisplay, oldDisplay, string.Empty));
        }
    }

    public Task<WorkspaceFileOpResult> DeleteWorkspaceFolderAsync(string workspace, string relativePath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string root = string.IsNullOrWhiteSpace(workspace) ? DefaultWorkspace : workspace;
        string pathError = WorkspaceOperations.ValidateDeleteFolderPath(root, relativePath, out string display, out _);
        if (pathError.Length > 0)
            return Task.FromResult(new WorkspaceFileOpResult(false, display, display, pathError));

        lock (_demoFileGate)
        {
            if (DemoPathExistsLocked(display))
                return Task.FromResult(new WorkspaceFileOpResult(false, display, display, "只能删除文件夹，不支持文件"));
            if (!DemoFolderExistsLocked(display))
                return Task.FromResult(new WorkspaceFileOpResult(false, display, display, "文件夹不存在或已被移除：" + display));
            var targets = new List<string>();
            foreach (string path in DemoAllPaths())
            {
                if (WorkspaceOperations.IsPathWithinOrEqual(path, display)) targets.Add(path);
            }
            foreach (string path in targets) RemoveDemoFileLocked(path);
            _demoFolders.RemoveWhere(f => WorkspaceOperations.IsPathWithinOrEqual(f, display));
            return Task.FromResult(new WorkspaceFileOpResult(true, display, display, string.Empty));
        }
    }

    public Task<WorkspaceFileOpResult> MoveWorkspaceFolderAsync(string workspace, string relativePath, string targetFolder, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string root = string.IsNullOrWhiteSpace(workspace) ? DefaultWorkspace : workspace;
        string pathError = WorkspaceOperations.ValidateMoveFolderPath(
            root,
            relativePath,
            targetFolder,
            out string folderDisplay,
            out string targetDisplay,
            out _,
            out string destinationDisplay,
            out _);
        if (pathError.Length > 0)
            return Task.FromResult(new WorkspaceFileOpResult(false, destinationDisplay.Length > 0 ? destinationDisplay : folderDisplay, folderDisplay, pathError));

        lock (_demoFileGate)
        {
            if (DemoPathExistsLocked(folderDisplay))
                return Task.FromResult(new WorkspaceFileOpResult(false, destinationDisplay, folderDisplay, "只能移动文件夹，不支持文件"));
            if (!DemoFolderExistsLocked(folderDisplay))
                return Task.FromResult(new WorkspaceFileOpResult(false, destinationDisplay, folderDisplay, "文件夹不存在或已被移除：" + folderDisplay));
            if (targetDisplay.Length > 0 && (!DemoFolderExistsLocked(targetDisplay) || DemoPathExistsLocked(targetDisplay)))
                return Task.FromResult(new WorkspaceFileOpResult(false, destinationDisplay, folderDisplay, "目标文件夹不存在：" + targetDisplay));
            if (DemoPathExistsLocked(destinationDisplay) || DemoFolderExistsLocked(destinationDisplay))
                return Task.FromResult(new WorkspaceFileOpResult(false, destinationDisplay, folderDisplay, "目标已存在：" + destinationDisplay));

            var movedFiles = new List<(string NewPath, byte[] Bytes)>();
            foreach (string path in DemoAllPaths())
            {
                if (!WorkspaceOperations.IsPathWithinOrEqual(path, folderDisplay)) continue;
                byte[] bytes = ReadDemoBytesForOpLocked(path, out _, out bool exists);
                if (!exists) continue;
                movedFiles.Add((WorkspaceOperations.ReplacePathPrefix(path, folderDisplay, destinationDisplay), bytes));
            }
            foreach (string path in DemoAllPaths())
            {
                if (!WorkspaceOperations.IsPathWithinOrEqual(path, folderDisplay)) continue;
                RemoveDemoFileLocked(path);
            }
            foreach (var moved in movedFiles)
                AddDemoFileLocked(moved.NewPath, moved.Bytes);

            var movedFolders = new List<string>();
            foreach (string folder in _demoFolders)
            {
                if (WorkspaceOperations.IsPathWithinOrEqual(folder, folderDisplay))
                    movedFolders.Add(WorkspaceOperations.ReplacePathPrefix(folder, folderDisplay, destinationDisplay));
            }
            _demoFolders.RemoveWhere(f => WorkspaceOperations.IsPathWithinOrEqual(f, folderDisplay));
            foreach (string folder in movedFolders) _demoFolders.Add(folder);
            if (movedFolders.Count == 0 && movedFiles.Count == 0) _demoFolders.Add(destinationDisplay);
            return Task.FromResult(new WorkspaceFileOpResult(true, destinationDisplay, folderDisplay, string.Empty));
        }
    }

    public Task<WorkspaceFileOpResult> MoveWorkspaceFileAsync(string workspace, string relativePath, string targetFolder, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string root = string.IsNullOrWhiteSpace(workspace) ? DefaultWorkspace : workspace;
        string pathError = WorkspaceOperations.ValidateMoveFilePath(
            root, relativePath, targetFolder, out string fileDisplay, out string folderDisplay, out _, out _);
        if (pathError.Length > 0)
            return Task.FromResult(new WorkspaceFileOpResult(false, fileDisplay, fileDisplay, pathError));

        lock (_demoFileGate)
        {
            string? existing = DemoAllPaths().FirstOrDefault(p => string.Equals(p, fileDisplay, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
                return Task.FromResult(new WorkspaceFileOpResult(false, fileDisplay, fileDisplay, "文件不存在或已被移除：" + fileDisplay));
            if (folderDisplay.Length > 0 && !DemoFolderExistsLocked(folderDisplay))
                return Task.FromResult(new WorkspaceFileOpResult(false, fileDisplay, fileDisplay, "目标文件夹不存在：" + folderDisplay));
            string fileName = existing.Contains('/') ? existing[(existing.LastIndexOf('/') + 1)..] : existing;
            string destination = folderDisplay.Length == 0 ? fileName : folderDisplay + "/" + fileName;
            if (string.Equals(existing, destination, StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(new WorkspaceFileOpResult(false, destination, existing, "文件已经在目标目录中"));
            if (DemoPathExistsLocked(destination) || DemoFolderExistsLocked(destination))
                return Task.FromResult(new WorkspaceFileOpResult(false, destination, existing, "目标文件已存在：" + destination));
            byte[] bytes = ReadDemoBytesForOpLocked(existing, out _, out bool exists);
            if (!exists)
                return Task.FromResult(new WorkspaceFileOpResult(false, destination, existing, "文件不存在或已被移除：" + existing));
            RemoveDemoFileLocked(existing);
            AddDemoFileLocked(destination, bytes);
            return Task.FromResult(new WorkspaceFileOpResult(true, destination, existing, string.Empty));
        }
    }
}
