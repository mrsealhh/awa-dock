using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;

namespace AwaDock.Desktop.Services;

/// <summary>
/// 桌面端时间旅行：快照以 JSON 保存在本机
/// %LOCALAPPDATA%\AwaDock\time-travel\&lt;workspaceHash&gt;\&lt;sessionDir&gt;\{index.json,snapshots,backups}。
/// 采集沿用工作区文件规则（忽略 bin/obj/node_modules 等目录，上限 300 文件 / 256 KB / 8 MB）；
/// 恢复前先把受影响文件的当前内容写入备份，再以临时文件 + 原子替换写回。
/// </summary>
public sealed partial class DesktopHostServices : ITimeTravelHost
{
    const int MaxBackupFileBytes = 32 * 1024 * 1024;
    readonly SemaphoreSlim _ttGate = new(1, 1);

    public string TimeTravelNote => string.Empty;

    static string TimeTravelRoot()
    {
        string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDir)) baseDir = AppContext.BaseDirectory;
        if (string.IsNullOrWhiteSpace(baseDir)) baseDir = Path.GetTempPath();
        return Path.Combine(baseDir, "AwaDock", "time-travel");
    }

    static string NormalizeWorkspaceForCompare(string? workspace)
    {
        string ws = (workspace ?? string.Empty).Trim();
        if (ws.Length == 0) return string.Empty;
        if (ws.IndexOf('\0') >= 0) return string.Empty;
        try
        {
            ws = Path.GetFullPath(ws);
        }
        catch
        {
            return string.Empty;
        }
        // 保留盘符根目录（如 C:\ 或 /），避免 TrimEnd 把 "C:\" 变成会按当前目录解析的 "C:"。
        ws = Path.TrimEndingDirectorySeparator(ws);
        return OperatingSystem.IsWindows() ? ws.ToLowerInvariant() : ws;
    }

    static string? ReadTextBoundedCore(string path, int maxBytes)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > maxBytes) return null;
            return File.ReadAllText(path);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>目标路径（或其已存在的任一父级组件）是符号链接 / 重解析点时返回 true，避免恢复写入逃逸工作区。</summary>
    static bool PathHasReparsePointUnderRoot(string workspaceRoot, string fullPath)
    {
        try
        {
            string root = Path.GetFullPath(workspaceRoot);
            string rel = Path.GetRelativePath(root, fullPath);
            if (rel.Length == 0 || rel == "." || rel == ".." ||
                rel.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                Path.IsPathRooted(rel))
                return true;
            string current = root;
            foreach (string seg in rel.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, seg);
                FileAttributes attrs;
                try
                {
                    attrs = File.GetAttributes(current);
                }
                catch (FileNotFoundException)
                {
                    break;
                }
                catch (DirectoryNotFoundException)
                {
                    break;
                }
                catch
                {
                    return true;
                }
                if ((attrs & FileAttributes.ReparsePoint) != 0) return true;
            }
            return false;
        }
        catch
        {
            return true;
        }
    }

    static bool SameWorkspace(string? a, string? b)
    {
        string na = NormalizeWorkspaceForCompare(a);
        string nb = NormalizeWorkspaceForCompare(b);
        return na.Length > 0 && string.Equals(na, nb, StringComparison.Ordinal);
    }

    static string HashHex(string text)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(text ?? string.Empty));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    static bool IsSafeId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 80) return false;
        foreach (char c in id)
        {
            if (!char.IsLetterOrDigit(c) && c != '-' && c != '_') return false;
        }
        return true;
    }

    static string SafeSessionDir(string? sessionId)
    {
        string raw = (sessionId ?? string.Empty).Trim();
        if (raw.Length == 0) return "_";
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
            sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
        string safe = sb.ToString();
        if (safe.Length > 48) safe = safe[..48];
        return safe + "-" + HashHex(raw)[..8];
    }

    static string WorkspaceDir(string workspace) =>
        Path.Combine(TimeTravelRoot(), HashHex(NormalizeWorkspaceForCompare(workspace))[..16]);

    static string SessionDirFor(string workspace, string? sessionId, bool create)
    {
        string ws = NormalizeWorkspaceForCompare(workspace);
        if (ws.Length == 0) return string.Empty;
        string dir = Path.Combine(WorkspaceDir(ws), SafeSessionDir(sessionId));
        if (create) Directory.CreateDirectory(Path.Combine(dir, "snapshots"));
        return dir;
    }

    static string SnapshotPath(string sessionDir, string snapshotId) =>
        Path.Combine(sessionDir, "snapshots", snapshotId + ".json");

    static string BackupPath(string sessionDir, string backupId) =>
        Path.Combine(sessionDir, "backups", backupId + ".json");

    /// <summary>每个会话仅保留最近 20 份自动备份，避免恢复备份无限增长占用磁盘。</summary>
    static void PruneBackupsCore(string sessionDir, int keep = 20)
    {
        try
        {
            string dir = Path.Combine(sessionDir, "backups");
            if (!Directory.Exists(dir)) return;
            var files = new DirectoryInfo(dir).GetFiles("backup-*.json");
            if (files.Length <= keep) return;
            Array.Sort(files, (a, b) => string.CompareOrdinal(b.Name, a.Name));
            for (int i = keep; i < files.Length; i++)
            {
                try { files[i].Delete(); } catch { }
            }
        }
        catch
        {
            // 清理失败不影响恢复结果
        }
    }

    static string NewSnapshotId() =>
        "snap-" + DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..6];

    static string NewBackupId() =>
        "backup-" + DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..6];

    static bool IsLikelyBinaryLanguage(string? language) =>
        language is "Binary" or "Image" or "Archive" or "PDF";

    static void SortNewestFirst(List<TimeTravelSnapshotMeta> list)
    {
        list.Sort((a, b) =>
        {
            int c = b.CreatedAt.CompareTo(a.CreatedAt);
            if (c != 0) return c;
            c = b.TurnNumber.CompareTo(a.TurnNumber);
            if (c != 0) return c;
            return string.CompareOrdinal(b.SnapshotId, a.SnapshotId);
        });
    }

    static void WriteAtomicCore(string path, string content, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string dir = Path.GetDirectoryName(path) ?? ".";
        Directory.CreateDirectory(dir);
        string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            File.WriteAllText(tmp, content, new UTF8Encoding(false));
            ct.ThrowIfCancellationRequested();
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    static byte[] ReadBoundedBytesCore(string fullPath, int maxBytes, CancellationToken ct, out bool tooLarge)
    {
        tooLarge = false;
        using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);
        if (fs.Length > maxBytes)
        {
            tooLarge = true;
            return Array.Empty<byte>();
        }
        int want = (int)Math.Min(fs.Length + 1, (long)maxBytes + 1);
        byte[] buffer = new byte[want];
        int total = 0;
        while (total < buffer.Length)
        {
            ct.ThrowIfCancellationRequested();
            int n = fs.Read(buffer, total, buffer.Length - total);
            if (n <= 0) break;
            total += n;
        }
        if (total > maxBytes)
        {
            tooLarge = true;
            return Array.Empty<byte>();
        }
        if (total != buffer.Length) Array.Resize(ref buffer, total);
        return buffer;
    }

    static byte[] ReadFileBytesForBackupCore(string fullPath, CancellationToken ct)
    {
        using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 8192, FileOptions.SequentialScan);
        if (fs.Length > MaxBackupFileBytes)
            throw new InvalidOperationException("待备份文件超过 32 MB 上限");
        using var ms = new MemoryStream((int)Math.Min(fs.Length, MaxBackupFileBytes));
        byte[] buffer = new byte[8192];
        int n;
        while ((n = fs.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            if (ms.Length + n > MaxBackupFileBytes)
                throw new InvalidOperationException("待备份文件超过 32 MB 上限");
            ms.Write(buffer, 0, n);
        }
        return ms.ToArray();
    }

    static TimeTravelFileSnapshot[] CaptureWorkspaceFilesCore(string workspace, CancellationToken ct, out int skipped)
    {
        skipped = 0;
        var result = new List<TimeTravelFileSnapshot>();
        string ws = NormalizeWorkspaceForCompare(workspace);
        if (ws.Length == 0 || !Directory.Exists(ws)) return Array.Empty<TimeTravelFileSnapshot>();
        IReadOnlyList<WorkspaceFileEntry> entries;
        try
        {
            entries = ListWorkspaceFilesCore(ws, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return Array.Empty<TimeTravelFileSnapshot>();
        }

        int capturedCount = 0;
        long total = 0;
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.IsDirectory) continue;
            bool likelyBinary = IsLikelyBinaryLanguage(entry.Language);
            if (capturedCount >= TimeTravelPolicy.MaxFiles
                || entry.SizeBytes > TimeTravelPolicy.MaxFileBytes
                || total + entry.SizeBytes > TimeTravelPolicy.MaxTotalBytes)
            {
                result.Add(TimeTravelCapture.Skipped(entry.RelativePath, entry.SizeBytes, likelyBinary));
                skipped++;
                continue;
            }
            string? full = WorkspaceFiles.NormalizeWorkspacePath(ws, entry.RelativePath);
            if (full is null)
            {
                result.Add(TimeTravelCapture.Skipped(entry.RelativePath, entry.SizeBytes, likelyBinary));
                skipped++;
                continue;
            }
            try
            {
                byte[] bytes = ReadBoundedBytesCore(full, TimeTravelPolicy.MaxFileBytes, ct, out bool tooLarge);
                if (tooLarge)
                {
                    result.Add(TimeTravelCapture.Skipped(entry.RelativePath, entry.SizeBytes, likelyBinary));
                    skipped++;
                    continue;
                }
                if (total + bytes.Length > TimeTravelPolicy.MaxTotalBytes)
                {
                    result.Add(TimeTravelCapture.Skipped(entry.RelativePath, entry.SizeBytes, likelyBinary));
                    skipped++;
                    continue;
                }
                var captured = TimeTravelCapture.FromBytes(entry.RelativePath, bytes);
                result.Add(captured);
                capturedCount++;
                total += bytes.Length;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                result.Add(TimeTravelCapture.Skipped(entry.RelativePath, entry.SizeBytes, likelyBinary));
                skipped++;
            }
        }
        return result.ToArray();
    }

    static List<TimeTravelSnapshotMeta> ReadIndexCore(string sessionDir, CancellationToken ct)
    {
        string indexPath = Path.Combine(sessionDir, "index.json");
        try
        {
            if (File.Exists(indexPath))
            {
                string? indexText = ReadTextBoundedCore(indexPath, 4 * 1024 * 1024);
                var index = TimeTravelJson.DeserializeIndex(indexText);
                if (index is not null)
                {
                    var list = new List<TimeTravelSnapshotMeta>(index.Snapshots.Length);
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var meta in index.Snapshots)
                    {
                        if (meta is null || !IsSafeId(meta.SnapshotId) || !seen.Add(meta.SnapshotId)) continue;
                        if (!File.Exists(SnapshotPath(sessionDir, meta.SnapshotId))) continue;
                        list.Add(meta);
                    }
                    SortNewestFirst(list);
                    return list;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // 索引损坏时回退到扫描快照文件
        }

        var scanned = new List<TimeTravelSnapshotMeta>();
        try
        {
            string snapDir = Path.Combine(sessionDir, "snapshots");
            if (Directory.Exists(snapDir))
            {
                foreach (string file in Directory.EnumerateFiles(snapDir, "*.json"))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        string? snapText = ReadTextBoundedCore(file, TimeTravelPolicy.MaxSnapshotFileBytes);
                        var snap = TimeTravelJson.DeserializeSnapshot(snapText);
                        if (snap?.Meta is not null && IsSafeId(snap.Meta.SnapshotId)) scanned.Add(snap.Meta);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch
                    {
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
        }
        SortNewestFirst(scanned);
        return scanned;
    }

    static TimeTravelSnapshotMeta? CaptureCore(
        string workspace,
        string sessionId,
        int turnNumber,
        string label,
        string title,
        int itemCount,
        CancellationToken ct)
    {
        string ws = NormalizeWorkspaceForCompare(workspace);
        if (ws.Length == 0) return null;
        var files = CaptureWorkspaceFilesCore(ws, ct, out int skipped);
        string dir = SessionDirFor(ws, sessionId, create: true);
        if (dir.Length == 0) return null;
        var existing = ReadIndexCore(dir, ct);
        string snapshotId = NewSnapshotId();
        var snapshot = TimeTravelCapture.CreateSnapshot(
            snapshotId, sessionId ?? string.Empty, ws, turnNumber, label, title, itemCount, DateTimeOffset.Now, files, skipped);
        WriteAtomicCore(SnapshotPath(dir, snapshotId), TimeTravelJson.SerializeSnapshot(snapshot), ct);

        var updated = new List<TimeTravelSnapshotMeta>(existing.Count + 1) { snapshot.Meta };
        foreach (var meta in existing)
        {
            if (!string.Equals(meta.SnapshotId, snapshotId, StringComparison.Ordinal)) updated.Add(meta);
        }
        while (updated.Count > TimeTravelPolicy.MaxSnapshotsPerSession)
        {
            var removed = updated[^1];
            updated.RemoveAt(updated.Count - 1);
            try
            {
                string oldPath = SnapshotPath(dir, removed.SnapshotId);
                if (File.Exists(oldPath)) File.Delete(oldPath);
            }
            catch
            {
            }
        }
        SortNewestFirst(updated);
        WriteAtomicCore(
            Path.Combine(dir, "index.json"),
            TimeTravelJson.SerializeIndex(new TimeTravelIndex { Snapshots = updated.ToArray() }),
            ct);
        return snapshot.Meta;
    }

    static IReadOnlyList<TimeTravelSnapshotMeta> ListCore(string workspace, string sessionId, CancellationToken ct)
    {
        string ws = NormalizeWorkspaceForCompare(workspace);
        if (ws.Length == 0) return Array.Empty<TimeTravelSnapshotMeta>();
        string dir = SessionDirFor(ws, sessionId, create: false);
        if (dir.Length == 0 || !Directory.Exists(dir)) return Array.Empty<TimeTravelSnapshotMeta>();
        return ReadIndexCore(dir, ct).ToArray();
    }

    static TimeTravelSnapshot? LoadSnapshotCore(string workspace, string sessionId, string snapshotId, out string error)
    {
        error = string.Empty;
        if (!IsSafeId(snapshotId))
        {
            error = "无效的快照标识";
            return null;
        }
        string ws = NormalizeWorkspaceForCompare(workspace);
        if (ws.Length == 0)
        {
            error = "工作区路径无效";
            return null;
        }
        string dir = SessionDirFor(ws, sessionId, create: false);
        if (dir.Length == 0) { error = "工作区路径无效"; return null; }
        string path = SnapshotPath(dir, snapshotId);
        if (!File.Exists(path))
        {
            error = "未找到快照，可能已被删除";
            return null;
        }
        TimeTravelSnapshot? snapshot;
        try
        {
            var fileInfo = new FileInfo(path);
            if (fileInfo.Length > TimeTravelPolicy.MaxSnapshotFileBytes)
            {
                error = "快照文件超过 32 MB 上限，已拒绝读取";
                return null;
            }
            snapshot = TimeTravelJson.DeserializeSnapshot(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = "读取快照失败：" + ex.Message;
            return null;
        }
        if (snapshot?.Meta is null)
        {
            error = "快照文件损坏，无法读取";
            return null;
        }
        if (!SameWorkspace(snapshot.Meta.Workspace, ws))
        {
            error = "快照属于另一个工作区，无法操作";
            return null;
        }
        if (!string.IsNullOrEmpty(snapshot.Meta.SessionId) && !string.Equals(snapshot.Meta.SessionId, sessionId, StringComparison.Ordinal))
        {
            error = "快照不属于当前会话";
            return null;
        }
        return snapshot;
    }

    static TimeTravelPreview? PreviewCore(string workspace, string sessionId, string snapshotId, CancellationToken ct)
    {
        var snapshot = LoadSnapshotCore(workspace, sessionId, snapshotId, out _);
        if (snapshot is null) return null;
        string ws = NormalizeWorkspaceForCompare(workspace);
        var current = CaptureWorkspaceFilesCore(ws, ct, out _);
        var diff = TimeTravelDiffCalculator.Compute(snapshot, current);
        long total = 0;
        int captured = 0;
        foreach (var f in current)
        {
            if (!f.Captured) continue;
            captured++;
            total += f.SizeBytes;
        }
        return new TimeTravelPreview(snapshot.Meta, diff, captured, total);
    }

    static TimeTravelRestoreResult RestoreCore(string workspace, string sessionId, string snapshotId, CancellationToken ct)
    {
        try
        {
            var snapshot = LoadSnapshotCore(workspace, sessionId, snapshotId, out string loadError);
            if (snapshot is null) return TimeTravelRestoreResult.Fail(loadError);
            string ws = NormalizeWorkspaceForCompare(workspace);
            if (ws.Length == 0) return TimeTravelRestoreResult.Fail("工作区路径无效");
            string sessionDir = SessionDirFor(ws, sessionId, create: false);
            if (sessionDir.Length == 0) return TimeTravelRestoreResult.Fail("工作区路径无效");

            var current = CaptureWorkspaceFilesCore(ws, ct, out _);
            var diff = TimeTravelDiffCalculator.Compute(snapshot, current);
            var changes = new List<TimeTravelFileDiff>();
            foreach (var f in diff.Files)
                if (f.Kind != TimeTravelChangeKind.Unchanged) changes.Add(f);
            if (changes.Count == 0)
                return TimeTravelRestoreResult.Succeeded(0, 0, Array.Empty<string>(), string.Empty, string.Empty, "工作区已与快照一致，无需恢复");

            var snapByPath = new Dictionary<string, TimeTravelFileSnapshot>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in snapshot.Files)
            {
                if (f is null || !f.Captured) continue;
                string key = WorkspaceFiles.ToDisplayPath(f.RelativePath);
                if (key.Length > 0 && TimeTravelRules.IsSafeRelativePath(key)) snapByPath[key] = f;
            }

            var writePlan = new List<(string Rel, TimeTravelFileSnapshot Entry, string Full)>();
            var deletePlan = new List<(string Rel, string Full)>();
            var backupEntries = new List<TimeTravelFileSnapshot>();

            foreach (var change in changes)
            {
                ct.ThrowIfCancellationRequested();
                string rel = WorkspaceFiles.ToDisplayPath(change.RelativePath);
                if (!TimeTravelRules.IsSafeRelativePath(rel))
                    return TimeTravelRestoreResult.Fail("快照包含非法文件路径，已中止恢复：" + change.RelativePath);
                string? full = WorkspaceFiles.NormalizeWorkspacePath(ws, rel);
                if (full is null)
                    return TimeTravelRestoreResult.Fail("快照包含非法文件路径，已中止恢复：" + change.RelativePath);
                if (PathHasReparsePointUnderRoot(ws, full))
                    return TimeTravelRestoreResult.Fail("目标路径包含符号链接或重解析点，已中止恢复：" + rel);
                if (change.Kind == TimeTravelChangeKind.Added)
                {
                    deletePlan.Add((rel, full));
                }
                else
                {
                    if (!snapByPath.TryGetValue(rel, out var entry))
                        return TimeTravelRestoreResult.Fail("快照缺少文件内容，无法恢复：" + rel);
                    writePlan.Add((rel, entry, full));
                }
                if (change.Kind is TimeTravelChangeKind.Added or TimeTravelChangeKind.Modified)
                {
                    try
                    {
                        byte[] existing = ReadFileBytesForBackupCore(full, ct);
                        backupEntries.Add(TimeTravelCapture.FromBytes(rel, existing));
                    }
                    catch (OperationCanceledException)
                    {
                        return TimeTravelRestoreResult.Fail("已取消恢复");
                    }
                    catch (Exception ex)
                    {
                        return TimeTravelRestoreResult.Fail("读取当前文件以创建备份失败，已中止恢复（未修改任何文件）：" + rel + "（" + ex.Message + "）");
                    }
                }
            }

            // 先落盘备份；备份失败则完全不触碰工作区。
            string backupId = NewBackupId();
            string backupFilePath = BackupPath(sessionDir, backupId);
            var backup = new TimeTravelBackup
            {
                BackupId = backupId,
                SnapshotId = snapshotId,
                SessionId = sessionId ?? string.Empty,
                Workspace = ws,
                CreatedAt = DateTimeOffset.Now,
                Reason = "恢复代码前自动备份",
                Files = backupEntries.ToArray(),
            };
            try
            {
                WriteAtomicCore(backupFilePath, TimeTravelJson.SerializeBackup(backup), ct);
                PruneBackupsCore(sessionDir);
            }
            catch (OperationCanceledException)
            {
                return TimeTravelRestoreResult.Fail("已取消恢复");
            }
            catch (Exception ex)
            {
                return TimeTravelRestoreResult.Fail("备份当前工作区失败，已中止恢复（未修改任何文件）：" + ex.Message);
            }

            int written = 0;
            var deleted = new List<string>();
            try
            {
                foreach (var (rel, entry, full) in writePlan)
                {
                    ct.ThrowIfCancellationRequested();
                    if (PathHasReparsePointUnderRoot(ws, full))
                        throw new InvalidOperationException("目标路径在恢复过程中变成符号链接或重解析点：" + rel);
                    string? parent = Path.GetDirectoryName(full);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    byte[] bytes = entry.ReadBytes();
                    string tmp = full + ".awadock-tmp-" + Guid.NewGuid().ToString("N")[..8];
                    try
                    {
                        File.WriteAllBytes(tmp, bytes);
                        ct.ThrowIfCancellationRequested();
                        File.Move(tmp, full, overwrite: true);
                    }
                    finally
                    {
                        try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                    }
                    written++;
                }
                foreach (var (rel, full) in deletePlan)
                {
                    ct.ThrowIfCancellationRequested();
                    if (PathHasReparsePointUnderRoot(ws, full))
                        throw new InvalidOperationException("目标路径包含符号链接或重解析点：" + rel);
                    if (File.Exists(full))
                    {
                        File.Delete(full);
                        deleted.Add(rel);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return TimeTravelRestoreResult.Fail(
                    "恢复被取消，已写入 " + written + " 个文件；可从备份恢复：" + backupFilePath,
                    backupId, backupFilePath, written, deleted.Count, deleted.ToArray());
            }
            catch (Exception ex)
            {
                return TimeTravelRestoreResult.Fail(
                    "恢复过程中出错，已写入 " + written + " 个文件：" + ex.Message + "；可从备份恢复：" + backupFilePath,
                    backupId, backupFilePath, written, deleted.Count, deleted.ToArray());
            }

            string message = written == 0 && deleted.Count == 0
                ? "工作区已与快照一致，无需恢复"
                : "已恢复 " + written + " 个文件" + (deleted.Count > 0 ? "，移除 " + deleted.Count + " 个快照后新增的文件" : string.Empty);
            return TimeTravelRestoreResult.Succeeded(written, deleted.Count, deleted.ToArray(), backupId, backupFilePath, message);
        }
        catch (OperationCanceledException)
        {
            return TimeTravelRestoreResult.Fail("已取消恢复");
        }
        catch (Exception ex)
        {
            return TimeTravelRestoreResult.Fail("恢复失败：" + ex.Message);
        }
    }

    static bool DeleteCore(string workspace, string sessionId, string snapshotId, CancellationToken ct)
    {
        if (!IsSafeId(snapshotId)) return false;
        string ws = NormalizeWorkspaceForCompare(workspace);
        if (ws.Length == 0) return false;
        string dir = SessionDirFor(ws, sessionId, create: false);
        if (dir.Length == 0 || !Directory.Exists(dir)) return false;
        var metas = ReadIndexCore(dir, ct);
        var updated = new List<TimeTravelSnapshotMeta>(metas.Count);
        bool removedMeta = false;
        foreach (var meta in metas)
        {
            if (string.Equals(meta.SnapshotId, snapshotId, StringComparison.Ordinal))
            {
                removedMeta = true;
                continue;
            }
            updated.Add(meta);
        }
        string path = SnapshotPath(dir, snapshotId);
        bool fileExisted = File.Exists(path);
        if (!removedMeta && !fileExisted) return false;
        if (fileExisted)
        {
            try { File.Delete(path); } catch { return false; }
        }
        WriteAtomicCore(
            Path.Combine(dir, "index.json"),
            TimeTravelJson.SerializeIndex(new TimeTravelIndex { Snapshots = updated.ToArray() }),
            ct);
        return true;
    }

    public async Task<TimeTravelSnapshotMeta?> CaptureTimeTravelSnapshotAsync(
        string workspace,
        string sessionId,
        int turnNumber,
        string label,
        string title,
        int itemCount,
        CancellationToken ct)
    {
        bool entered = false;
        try
        {
            await _ttGate.WaitAsync(ct).ConfigureAwait(false);
            entered = true;
            return await Task.Run(() => CaptureCore(workspace, sessionId, turnNumber, label, title, itemCount, ct), ct).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (entered) _ttGate.Release();
        }
    }

    public async Task<IReadOnlyList<TimeTravelSnapshotMeta>> ListTimeTravelSnapshotsAsync(string workspace, string sessionId, CancellationToken ct)
    {
        bool entered = false;
        try
        {
            await _ttGate.WaitAsync(ct).ConfigureAwait(false);
            entered = true;
            return await Task.Run<IReadOnlyList<TimeTravelSnapshotMeta>>(() => ListCore(workspace, sessionId, ct), ct).ConfigureAwait(false);
        }
        catch
        {
            return Array.Empty<TimeTravelSnapshotMeta>();
        }
        finally
        {
            if (entered) _ttGate.Release();
        }
    }

    public async Task<TimeTravelPreview?> PreviewTimeTravelSnapshotAsync(string workspace, string sessionId, string snapshotId, CancellationToken ct)
    {
        bool entered = false;
        try
        {
            await _ttGate.WaitAsync(ct).ConfigureAwait(false);
            entered = true;
            return await Task.Run(() => PreviewCore(workspace, sessionId, snapshotId, ct), ct).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (entered) _ttGate.Release();
        }
    }

    public async Task<TimeTravelRestoreResult> RestoreTimeTravelSnapshotAsync(string workspace, string sessionId, string snapshotId, CancellationToken ct)
    {
        bool entered = false;
        try
        {
            await _ttGate.WaitAsync(ct).ConfigureAwait(false);
            entered = true;
            return await Task.Run(() => RestoreCore(workspace, sessionId, snapshotId, ct), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return TimeTravelRestoreResult.Fail("已取消恢复");
        }
        catch (Exception ex)
        {
            return TimeTravelRestoreResult.Fail("恢复失败：" + ex.Message);
        }
        finally
        {
            if (entered) _ttGate.Release();
        }
    }

    public async Task<bool> DeleteTimeTravelSnapshotAsync(string workspace, string sessionId, string snapshotId, CancellationToken ct)
    {
        bool entered = false;
        try
        {
            await _ttGate.WaitAsync(ct).ConfigureAwait(false);
            entered = true;
            return await Task.Run(() => DeleteCore(workspace, sessionId, snapshotId, ct), ct).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
        finally
        {
            if (entered) _ttGate.Release();
        }
    }
}
