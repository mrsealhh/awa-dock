using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;

namespace AwaDock.Services;

/// <summary>
/// 演示 / 浏览器宿主的时间旅行能力：快照保存在内存中；代码恢复按演示语义模拟成功，
/// 不会写回内置示例文件树；对话恢复由 AppStore 真实截断本地会话。
/// </summary>
public sealed partial class DemoHostServices : ITimeTravelHost
{
    public const string DemoTimeTravelNote =
        "演示环境：快照仅保存在本次会话内存中；代码恢复为模拟操作（不修改内置示例文件），对话恢复会真实回退本地对话。";

    public string TimeTravelNote => DemoTimeTravelNote;

    readonly object _ttLock = new();
    readonly Dictionary<string, List<TimeTravelSnapshot>> _ttSnapshots = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, TimeTravelBackup> _ttBackups = new(StringComparer.OrdinalIgnoreCase);

    static string TtKey(string? workspace, string? sessionId)
    {
        string ws = WorkspaceFiles.ToDisplayPath(workspace ?? string.Empty);
        return ws + "|" + (sessionId ?? string.Empty);
    }

    async Task<(TimeTravelFileSnapshot[] Files, int Skipped)> CaptureDemoFilesAsync(string workspace, CancellationToken ct)
    {
        string root = string.IsNullOrWhiteSpace(workspace) ? DefaultWorkspace : workspace;
        var entries = await ListWorkspaceFilesAsync(root, ct).ConfigureAwait(false);
        var files = new List<TimeTravelFileSnapshot>();
        int skipped = 0;
        int capturedCount = 0;
        long total = 0;
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.IsDirectory) continue;
            if (capturedCount >= TimeTravelPolicy.MaxFiles || entry.SizeBytes > TimeTravelPolicy.MaxFileBytes || total + entry.SizeBytes > TimeTravelPolicy.MaxTotalBytes)
            {
                files.Add(TimeTravelCapture.Skipped(entry.RelativePath, entry.SizeBytes, IsLikelyBinaryLanguage(entry.Language)));
                skipped++;
                continue;
            }
            var content = await ReadWorkspaceFileAsync(root, entry.RelativePath, ct).ConfigureAwait(false);
            // 演示文件读取接口只返回文本内容，二进制文件没有原始字节可存，直接跳过并保留元信息。
            if (content is null || content.Error.Length > 0 || content.IsBinary || content.IsTruncated)
            {
                files.Add(TimeTravelCapture.Skipped(entry.RelativePath, entry.SizeBytes, content?.IsBinary ?? IsLikelyBinaryLanguage(entry.Language)));
                skipped++;
                continue;
            }
            var captured = TimeTravelCapture.FromText(entry.RelativePath, content.Text);
            if (total + captured.SizeBytes > TimeTravelPolicy.MaxTotalBytes)
            {
                files.Add(TimeTravelCapture.Skipped(entry.RelativePath, entry.SizeBytes));
                skipped++;
                continue;
            }
            files.Add(captured);
            capturedCount++;
            total += captured.SizeBytes;
        }
        return (files.ToArray(), skipped);
    }

    static bool IsLikelyBinaryLanguage(string? language) =>
        language is "Binary" or "Image" or "Archive" or "PDF";

    public async Task<TimeTravelSnapshotMeta?> CaptureTimeTravelSnapshotAsync(
        string workspace,
        string sessionId,
        int turnNumber,
        string label,
        string title,
        int itemCount,
        CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var (files, skipped) = await CaptureDemoFilesAsync(workspace, ct).ConfigureAwait(false);
            string ws = string.IsNullOrWhiteSpace(workspace) ? DefaultWorkspace : workspace;
            string id = "demo-snap-" + Guid.NewGuid().ToString("N")[..10];
            var snapshot = TimeTravelCapture.CreateSnapshot(
                id, sessionId, ws, turnNumber, label, title, itemCount, DateTimeOffset.Now, files, skipped);
            lock (_ttLock)
            {
                string key = TtKey(workspace, sessionId);
                if (!_ttSnapshots.TryGetValue(key, out var list))
                {
                    list = new List<TimeTravelSnapshot>();
                    _ttSnapshots[key] = list;
                }
                list.Insert(0, snapshot);
                if (list.Count > TimeTravelPolicy.MaxSnapshotsPerSession)
                    list.RemoveRange(TimeTravelPolicy.MaxSnapshotsPerSession, list.Count - TimeTravelPolicy.MaxSnapshotsPerSession);
            }
            return snapshot.Meta;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }

    public Task<IReadOnlyList<TimeTravelSnapshotMeta>> ListTimeTravelSnapshotsAsync(string workspace, string sessionId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_ttLock)
        {
            if (!_ttSnapshots.TryGetValue(TtKey(workspace, sessionId), out var list) || list.Count == 0)
                return Task.FromResult<IReadOnlyList<TimeTravelSnapshotMeta>>(Array.Empty<TimeTravelSnapshotMeta>());
            var metas = new List<TimeTravelSnapshotMeta>(list.Count);
            foreach (var snapshot in list) metas.Add(snapshot.Meta);
            return Task.FromResult<IReadOnlyList<TimeTravelSnapshotMeta>>(metas);
        }
    }

    TimeTravelSnapshot? FindSnapshotLocked(string workspace, string sessionId, string snapshotId)
    {
        if (!_ttSnapshots.TryGetValue(TtKey(workspace, sessionId), out var list)) return null;
        foreach (var snapshot in list)
        {
            if (string.Equals(snapshot.Meta.SnapshotId, snapshotId, StringComparison.Ordinal)) return snapshot;
        }
        return null;
    }

    public async Task<TimeTravelPreview?> PreviewTimeTravelSnapshotAsync(string workspace, string sessionId, string snapshotId, CancellationToken ct)
    {
        TimeTravelSnapshot? snapshot;
        lock (_ttLock) { snapshot = FindSnapshotLocked(workspace, sessionId, snapshotId); }
        if (snapshot is null) return null;
        var (files, _) = await CaptureDemoFilesAsync(workspace, ct).ConfigureAwait(false);
        var diff = TimeTravelDiffCalculator.Compute(snapshot, files);
        int captured = 0;
        long total = 0;
        foreach (var file in files)
        {
            if (!file.Captured) continue;
            captured++;
            total += file.SizeBytes;
        }
        return new TimeTravelPreview(snapshot.Meta, diff, captured, total);
    }

    public async Task<TimeTravelRestoreResult> RestoreTimeTravelSnapshotAsync(string workspace, string sessionId, string snapshotId, CancellationToken ct)
    {
        TimeTravelSnapshot? snapshot;
        lock (_ttLock) { snapshot = FindSnapshotLocked(workspace, sessionId, snapshotId); }
        if (snapshot is null)
            return TimeTravelRestoreResult.Fail("未找到快照，可能已被删除");
        try
        {
            ct.ThrowIfCancellationRequested();
            var (current, _) = await CaptureDemoFilesAsync(workspace, ct).ConfigureAwait(false);
            var diff = TimeTravelDiffCalculator.Compute(snapshot, current);
            var changes = new List<TimeTravelFileDiff>();
            foreach (var file in diff.Files)
                if (file.Kind != TimeTravelChangeKind.Unchanged) changes.Add(file);
            if (changes.Count == 0)
                return TimeTravelRestoreResult.Succeeded(0, 0, Array.Empty<string>(), string.Empty, string.Empty, "演示工作区已与快照一致，无需恢复");

            string ws = string.IsNullOrWhiteSpace(workspace) ? DefaultWorkspace : workspace;
            string backupId = "demo-backup-" + Guid.NewGuid().ToString("N")[..10];
            var backup = new TimeTravelBackup
            {
                BackupId = backupId,
                SnapshotId = snapshotId,
                SessionId = sessionId,
                Workspace = ws,
                CreatedAt = DateTimeOffset.Now,
                Reason = "演示环境模拟恢复前备份",
                Files = current,
            };
            lock (_ttLock) { _ttBackups[backupId] = backup; }

            int written = 0, deleted = 0;
            foreach (var file in changes)
            {
                if (file.Kind == TimeTravelChangeKind.Added) deleted++;
                else written++;
            }
            string message = $"演示环境已模拟恢复 {written + deleted} 个文件（不修改内置示例文件）";
            return TimeTravelRestoreResult.Succeeded(written, deleted, Array.Empty<string>(), backupId, "demo-memory://" + backupId, message);
        }
        catch (OperationCanceledException)
        {
            return TimeTravelRestoreResult.Fail("已取消恢复");
        }
        catch (Exception ex)
        {
            return TimeTravelRestoreResult.Fail("演示环境模拟恢复失败：" + ex.Message);
        }
    }

    public Task<bool> DeleteTimeTravelSnapshotAsync(string workspace, string sessionId, string snapshotId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_ttLock)
        {
            if (!_ttSnapshots.TryGetValue(TtKey(workspace, sessionId), out var list)) return Task.FromResult(false);
            int index = list.FindIndex(s => string.Equals(s.Meta.SnapshotId, snapshotId, StringComparison.Ordinal));
            if (index < 0) return Task.FromResult(false);
            list.RemoveAt(index);
            return Task.FromResult(true);
        }
    }
}
