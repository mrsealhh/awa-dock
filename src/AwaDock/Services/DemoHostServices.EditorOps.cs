using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;

namespace AwaDock.Services;

public sealed partial class DemoHostServices : IWorkspaceOpsHost
{
    // 被重命名 / 删除的内置演示文件路径：列表与读取时跳过，之后重新创建时按额外文件处理。
    readonly HashSet<string> _demoRemovedBasePaths = new(StringComparer.OrdinalIgnoreCase);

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
}
