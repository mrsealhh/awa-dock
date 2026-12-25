using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;

namespace AwaDock.Desktop.Services;

/// <summary>
/// 桌面端工具索引工作区接入：只操作受管的 3 个接入文件路径，写入前校验工作区边界与重解析点，
/// 大小受限、UTF-8 无 BOM、临时文件 + 原子替换，失败时回滚；全部操作串行化且不向 UI 抛出异常。
/// </summary>
public sealed partial class DesktopHostServices : IToolHubHost
{
    static readonly System.Text.UTF8Encoding ToolHubUtf8NoBom = new(false);
    readonly SemaphoreSlim _toolHubGate = new(1, 1);

    // ---------------------------------------------------------------- status

    public async Task<ToolHubApplyResult> GetToolHubStatusAsync(string workspace, ToolHubApplyPlan? expected, CancellationToken ct)
    {
        try
        {
            await _toolHubGate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return ToolHubFail("已取消读取工作区接入状态");
        }
        catch (Exception ex)
        {
            return ToolHubFail("读取工作区接入状态失败：" + ex.Message);
        }
        try
        {
            return GetToolHubStatusCore(workspace, expected, ct);
        }
        catch (OperationCanceledException)
        {
            return ToolHubFail("已取消读取工作区接入状态");
        }
        catch (Exception ex)
        {
            return ToolHubFail("读取工作区接入状态失败：" + ex.Message);
        }
        finally
        {
            _toolHubGate.Release();
        }
    }

    ToolHubApplyResult GetToolHubStatusCore(string workspace, ToolHubApplyPlan? expected, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (expected is not null && expected.Ok)
        {
            string planError = ToolHubApply.ValidatePlan(expected);
            if (planError.Length > 0) return ToolHubFail("工作区接入计划无效：" + planError);
        }
        string? workspaceError = ToolHubResolveWorkspace(workspace, out string wsRoot);
        if (workspaceError is not null) return ToolHubFail(workspaceError);

        var files = new List<ToolHubAppliedFile>(ToolHubApply.OwnedPaths.Count);
        string manifestText = string.Empty;
        bool manifestReadable = false;
        for (int i = 0; i < ToolHubApply.OwnedPaths.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            string rel = ToolHubApply.OwnedPaths[i];
            if (!ToolHubApply.TryResolveOwnedFilePath(wsRoot, rel, out string full, out string pathError))
                return ToolHubFail(pathError);
            if (Directory.Exists(full))
                return ToolHubFail("目标路径被同名目录占用：" + rel);
            if (!File.Exists(full))
            {
                files.Add(new ToolHubAppliedFile(rel, false, 0, string.Empty));
                continue;
            }
            int limit = ToolHubApply.GetFileLimit(rel);
            try
            {
                long length = new FileInfo(full).Length;
                if (length > limit)
                {
                    files.Add(new ToolHubAppliedFile(rel, true, length, string.Empty));
                    continue;
                }
                byte[] bytes = File.ReadAllBytes(full);
                if (!TryDecodeUtf8Text(bytes, out string? text, out _) || text is null)
                {
                    files.Add(new ToolHubAppliedFile(rel, true, bytes.Length, string.Empty));
                    continue;
                }
                files.Add(new ToolHubAppliedFile(rel, true, bytes.Length, ToolHubApply.HashContent(rel, text)));
                if (string.Equals(rel, ToolHubApply.ManifestRelativePath, StringComparison.OrdinalIgnoreCase))
                {
                    manifestText = text;
                    manifestReadable = true;
                }
            }
            catch (Exception ex)
            {
                return ToolHubFail("读取 " + rel + " 失败：" + ex.Message);
            }
        }

        var status = ToolHubApply.CompareStatus(files, expected);
        string appliedAt = string.Empty;
        if (status != ToolHubApplyStatus.NotApplied)
        {
            if (manifestReadable)
                appliedAt = ToolHubApply.ExtractManifestGeneratedAt(manifestText);
            if (appliedAt.Length == 0)
            {
                string manifestFull = Path.Combine(wsRoot, ToolHubApply.ManifestRelativePath.Replace('/', Path.DirectorySeparatorChar));
                try
                {
                    if (File.Exists(manifestFull))
                        appliedAt = File.GetLastWriteTimeUtc(manifestFull).ToString("O", CultureInfo.InvariantCulture);
                }
                catch
                {
                    appliedAt = string.Empty;
                }
            }
        }
        return new ToolHubApplyResult(true, status, appliedAt, files, string.Empty, string.Empty);
    }

    // ---------------------------------------------------------------- apply

    public async Task<ToolHubApplyResult> ApplyToolHubAsync(string workspace, ToolHubApplyPlan plan, CancellationToken ct)
    {
        try
        {
            await _toolHubGate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return ToolHubFail("已取消写入工作区接入");
        }
        catch (Exception ex)
        {
            return ToolHubFail("写入工作区接入失败：" + ex.Message);
        }
        try
        {
            return ApplyToolHubCore(workspace, plan, ct);
        }
        catch (OperationCanceledException)
        {
            return ToolHubFail("已取消写入工作区接入");
        }
        catch (Exception ex)
        {
            return ToolHubFail("写入工作区接入失败：" + ex.Message);
        }
        finally
        {
            _toolHubGate.Release();
        }
    }

    ToolHubApplyResult ApplyToolHubCore(string workspace, ToolHubApplyPlan plan, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string planError = ToolHubApply.ValidatePlan(plan);
        if (planError.Length > 0) return ToolHubFail("工作区接入计划无效：" + planError);
        string? workspaceError = ToolHubResolveWorkspace(workspace, out string wsRoot);
        if (workspaceError is not null) return ToolHubFail(workspaceError);

        var prepared = new List<(string Rel, string Full, byte[] Bytes, bool Existed, byte[]? Backup)>(plan.Files.Count);
        for (int i = 0; i < plan.Files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var file = plan.Files[i];
            if (!ToolHubApply.TryResolveOwnedFilePath(wsRoot, file.RelativePath, out string full, out string pathError))
                return ToolHubFail(pathError);
            if (Directory.Exists(full))
                return ToolHubFail("目标路径被同名目录占用：" + file.RelativePath);
            string desiredPathError = ValidateToolHubDirectoryChain(wsRoot, file.RelativePath);
            if (desiredPathError.Length > 0) return ToolHubFail(desiredPathError);
            byte[] bytes = ToolHubUtf8NoBom.GetBytes(file.Content ?? string.Empty);
            int limit = ToolHubApply.GetFileLimit(file.RelativePath);
            if (bytes.Length == 0) return ToolHubFail("接入文件内容为空：" + file.RelativePath);
            if (bytes.Length > limit)
                return ToolHubFail("接入文件超过大小上限：" + file.RelativePath + "（" + WorkspaceFiles.FormatSize(limit) + "）");
            bool existed = File.Exists(full);
            byte[]? backup = null;
            if (existed)
            {
                try
                {
                    long length = new FileInfo(full).Length;
                    if (length > limit)
                        return ToolHubFail("目标文件超过大小上限，无法安全更新：" + file.RelativePath);
                    backup = File.ReadAllBytes(full);
                }
                catch (Exception ex)
                {
                    return ToolHubFail("读取原有接入文件失败：" + file.RelativePath + "：" + ex.Message);
                }
            }
            prepared.Add((file.RelativePath, full, bytes, existed, backup));
        }

        ct.ThrowIfCancellationRequested();
        var written = new List<(string Full, byte[]? Backup, bool Existed)>(prepared.Count);
        var createdDirs = new List<string>();

        void Rollback()
        {
            for (int i = written.Count - 1; i >= 0; i--)
            {
                var entry = written[i];
                try
                {
                    if (entry.Existed && entry.Backup is not null)
                        WriteBytesAtomicNoCancel(entry.Full, entry.Backup);
                    else if (File.Exists(entry.Full))
                        File.Delete(entry.Full);
                }
                catch
                {
                    // 回滚尽力而为
                }
            }
            for (int i = createdDirs.Count - 1; i >= 0; i--)
            {
                try
                {
                    string dir = createdDirs[i];
                    if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                        Directory.Delete(dir);
                }
                catch
                {
                }
            }
        }

        try
        {
            for (int i = 0; i < prepared.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var item = prepared[i];
                if (!EnsureDirectoryFor(wsRoot, item.Rel, createdDirs, out string dirError))
                    throw new IOException(dirError);
                if (FindReparsePoint(wsRoot, item.Rel, includeLeaf: true, out _))
                    throw new IOException("路径包含符号链接或重解析点，已拒绝写入：" + item.Rel);
                string? writeError = WriteBytesAtomic(item.Full, item.Bytes, ct);
                if (!string.IsNullOrEmpty(writeError))
                    throw new IOException(writeError);
                written.Add((item.Full, item.Backup, item.Existed));
            }
        }
        catch (OperationCanceledException)
        {
            Rollback();
            return ToolHubFail("已取消写入工作区接入");
        }
        catch (Exception ex)
        {
            Rollback();
            return ToolHubFail("写入工作区接入失败：" + ex.Message);
        }

        var files = new List<ToolHubAppliedFile>(prepared.Count);
        for (int i = 0; i < prepared.Count; i++)
        {
            var item = prepared[i];
            string rel = item.Rel;
            string text = ToolHubUtf8NoBom.GetString(item.Bytes);
            files.Add(new ToolHubAppliedFile(rel, true, item.Bytes.Length, ToolHubApply.HashContent(rel, text)));
        }
        string appliedAt = string.Empty;
        for (int i = 0; i < prepared.Count; i++)
        {
            if (!string.Equals(prepared[i].Rel, ToolHubApply.ManifestRelativePath, StringComparison.OrdinalIgnoreCase)) continue;
            appliedAt = ToolHubApply.ExtractManifestGeneratedAt(ToolHubUtf8NoBom.GetString(prepared[i].Bytes));
            break;
        }
        if (appliedAt.Length == 0) appliedAt = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        return new ToolHubApplyResult(true, ToolHubApplyStatus.Applied, appliedAt, files, string.Empty, string.Empty);
    }

    // ---------------------------------------------------------------- remove

    public async Task<ToolHubApplyResult> RemoveToolHubAsync(string workspace, CancellationToken ct)
    {
        try
        {
            await _toolHubGate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return ToolHubFail("已取消移除工作区接入");
        }
        catch (Exception ex)
        {
            return ToolHubFail("移除工作区接入失败：" + ex.Message);
        }
        try
        {
            return RemoveToolHubCore(workspace, ct);
        }
        catch (OperationCanceledException)
        {
            return ToolHubFail("已取消移除工作区接入");
        }
        catch (Exception ex)
        {
            return ToolHubFail("移除工作区接入失败：" + ex.Message);
        }
        finally
        {
            _toolHubGate.Release();
        }
    }

    ToolHubApplyResult RemoveToolHubCore(string workspace, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string? workspaceError = ToolHubResolveWorkspace(workspace, out string wsRoot);
        if (workspaceError is not null) return ToolHubFail(workspaceError);

        var deletions = new List<(string Rel, string Full, byte[] Backup)>();
        int skipped = 0;
        for (int i = 0; i < ToolHubApply.OwnedPaths.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            string rel = ToolHubApply.OwnedPaths[i];
            if (!ToolHubApply.TryResolveOwnedFilePath(wsRoot, rel, out string full, out string pathError))
                return ToolHubFail(pathError);
            if (Directory.Exists(full))
            {
                skipped++;
                continue;
            }
            if (!File.Exists(full)) continue;
            int limit = ToolHubApply.GetFileLimit(rel);
            try
            {
                long length = new FileInfo(full).Length;
                if (length > limit)
                {
                    skipped++;
                    continue;
                }
                byte[] bytes = File.ReadAllBytes(full);
                if (!TryDecodeUtf8Text(bytes, out string? text, out _) || text is null)
                {
                    skipped++;
                    continue;
                }
                if (!ToolHubApply.IsOwnedFileContent(rel, text))
                {
                    skipped++;
                    continue;
                }
                deletions.Add((rel, full, bytes));
            }
            catch
            {
                skipped++;
            }
        }

        var deleted = new List<(string Rel, string Full, byte[] Backup)>(deletions.Count);
        try
        {
            for (int i = 0; i < deletions.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var d = deletions[i];
                File.Delete(d.Full);
                deleted.Add(d);
            }
        }
        catch (OperationCanceledException)
        {
            RestoreDeletedToolHubFiles(deleted);
            return ToolHubFail("已取消移除工作区接入");
        }
        catch (Exception ex)
        {
            RestoreDeletedToolHubFiles(deleted);
            return ToolHubFail("移除工作区接入失败：" + ex.Message);
        }

        for (int i = 0; i < deleted.Count; i++)
            TryCleanupEmptyParents(wsRoot, deleted[i].Rel);

        var after = GetToolHubStatusCore(wsRoot, null, ct);
        if (!after.Ok) return after;
        string message;
        if (deleted.Count > 0)
        {
            message = "已移除工作区接入（" + deleted.Count.ToString(CultureInfo.InvariantCulture) + " 个文件）";
            if (skipped > 0) message += "，跳过 " + skipped.ToString(CultureInfo.InvariantCulture) + " 个非本功能文件";
        }
        else if (skipped > 0)
        {
            message = "未移除非本功能写入的文件（已跳过 " + skipped.ToString(CultureInfo.InvariantCulture) + " 个）";
        }
        else
        {
            message = "没有需要移除的工作区接入文件";
        }
        return new ToolHubApplyResult(true, after.Status, after.AppliedAt, after.Files, string.Empty, message);
    }

    static void RestoreDeletedToolHubFiles(List<(string Rel, string Full, byte[] Backup)> deleted)
    {
        for (int i = deleted.Count - 1; i >= 0; i--)
        {
            try
            {
                WriteBytesAtomicNoCancel(deleted[i].Full, deleted[i].Backup);
            }
            catch
            {
                // 回滚尽力而为
            }
        }
    }

    // ---------------------------------------------------------------- helpers

    static ToolHubApplyResult ToolHubFail(string error) =>
        new(false, ToolHubApplyStatus.Error, string.Empty, Array.Empty<ToolHubAppliedFile>(),
            string.IsNullOrWhiteSpace(error) ? "工作区接入操作失败" : error, string.Empty);

    static string? ToolHubResolveWorkspace(string workspace, out string wsRoot)
    {
        wsRoot = string.Empty;
        string ws = (workspace ?? string.Empty).Trim();
        if (ws.Length == 0) return "工作区路径不能为空";
        try
        {
            wsRoot = Path.GetFullPath(ws);
        }
        catch
        {
            return "无效的工作区路径";
        }
        if (!Directory.Exists(wsRoot)) return "工作区目录不存在";
        return null;
    }

    static string ValidateToolHubDirectoryChain(string wsRoot, string relativePath)
    {
        string[] segs = relativePath.Replace('\\', '/').Split('/');
        string current = wsRoot;
        for (int i = 0; i < segs.Length - 1; i++)
        {
            current = Path.Combine(current, segs[i]);
            try
            {
                if (File.Exists(current))
                    return "路径中的目录被同名文件占用：" + relativePath;
                if (Directory.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    return "路径包含符号链接或重解析点，无法安全操作：" + relativePath;
            }
            catch (Exception ex)
            {
                return "检查工作区目录失败：" + ex.Message;
            }
        }
        return string.Empty;
    }
}
