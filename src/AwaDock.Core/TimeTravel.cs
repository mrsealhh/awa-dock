using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AwaDock.Core;

/// <summary>时间旅行快照的采集上限：超出的文件会被跳过，恢复时也不会触碰。</summary>
public static class TimeTravelPolicy
{
    /// <summary>单次快照最多采集的文件数。</summary>
    public const int MaxFiles = 300;

    /// <summary>单文件采集上限（256 KB），超出则跳过。</summary>
    public const int MaxFileBytes = 256 * 1024;

    /// <summary>单次快照采集内容总上限（8 MB），超出则跳过后续文件。</summary>
    public const int MaxTotalBytes = 8 * 1024 * 1024;

    /// <summary>单文件差异预览最大行数。</summary>
    public const int MaxPreviewLines = 80;

    /// <summary>单文件差异预览最大字符数。</summary>
    public const int MaxPreviewChars = 4000;

    /// <summary>每个会话保留的最大快照数量，超出时淘汰最旧的。</summary>
    public const int MaxSnapshotsPerSession = 30;

    /// <summary>逐行 LCS 计算的单元格上限，超过时退化为整段替换统计。</summary>
    public const int MaxLcsCells = 200_000;

    /// <summary>单个快照 / 索引 JSON 文件读取上限（32 MB），防止损坏或被篡改的文件耗尽内存。</summary>
    public const int MaxSnapshotFileBytes = 32 * 1024 * 1024;
}

/// <summary>时间旅行恢复目标：只恢复代码、只恢复对话，或两者一起。</summary>
public enum TimeTravelRestoreMode
{
    Code,
    Conversation,
    Both,
}

public enum ConversationRestoreKind
{
    Noop,
    Truncate,
    Invalid,
}

/// <summary>对话恢复计划：按快照记录的条目边界截断当前会话。</summary>
public readonly record struct ConversationRestorePlan(
    ConversationRestoreKind Kind,
    int KeepCount,
    int RemovedCount,
    string Message);

/// <summary>快照中的一个文件：采集成功时保存原始字节的 Base64，文本可解码用于差异预览。</summary>
public sealed record TimeTravelFileSnapshot
{
    public string RelativePath { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public bool IsBinary { get; init; }
    public bool Captured { get; init; } = true;
    public string Base64 { get; init; } = string.Empty;

    [JsonIgnore]
    public bool IsText => Captured && !IsBinary;

    [JsonIgnore]
    public string Text => IsText ? WorkspaceFiles.DecodeText(ReadBytes()) : string.Empty;

    public byte[] ReadBytes()
    {
        if (string.IsNullOrEmpty(Base64)) return Array.Empty<byte>();
        try
        {
            return Convert.FromBase64String(Base64);
        }
        catch (FormatException)
        {
            return Array.Empty<byte>();
        }
    }

    /// <summary>按原始字节比较两个文件内容（大小相同且逐字节一致）。</summary>
    public bool SameContent(TimeTravelFileSnapshot? other)
    {
        if (other is null) return false;
        if (Captured != other.Captured) return false;
        if (!Captured) return true;
        if (SizeBytes != other.SizeBytes) return false;
        return ReadBytes().AsSpan().SequenceEqual(other.ReadBytes());
    }
}

/// <summary>快照元信息（列表展示、对话边界与恢复定位都只依赖它）。</summary>
public sealed record TimeTravelSnapshotMeta
{
    public string SnapshotId { get; init; } = string.Empty;
    public string SessionId { get; init; } = string.Empty;
    public int TurnNumber { get; init; }
    public string Label { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public DateTimeOffset CreatedAt { get; init; }
    public int FileCount { get; init; }
    public long TotalBytes { get; init; }
    public int ItemCount { get; init; }
    public string Workspace { get; init; } = string.Empty;
    public int SkippedCount { get; init; }

    [JsonIgnore]
    public string TimeLabel => CreatedAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

    [JsonIgnore]
    public string TurnLabel => string.IsNullOrWhiteSpace(Label)
        ? "回合 " + TurnNumber.ToString(CultureInfo.InvariantCulture)
        : Label;

    [JsonIgnore]
    public string DisplayLabel => TurnLabel + " · " + TimeLabel;

    [JsonIgnore]
    public string SizeLabel => WorkspaceFiles.FormatSize(TotalBytes);

    [JsonIgnore]
    public string FileSummary => FileCount.ToString(CultureInfo.InvariantCulture) + " 个文件 · " + SizeLabel
        + (SkippedCount > 0 ? " · 跳过 " + SkippedCount.ToString(CultureInfo.InvariantCulture) : string.Empty);
}

/// <summary>一次完整的快照：元信息 + 已采集文件内容。</summary>
public sealed record TimeTravelSnapshot
{
    public int Version { get; init; } = 1;
    public TimeTravelSnapshotMeta Meta { get; init; } = new();
    public TimeTravelFileSnapshot[] Files { get; init; } = Array.Empty<TimeTravelFileSnapshot>();
}

/// <summary>恢复前自动备份：保存受影响文件在恢复前的内容，可据此手工还原。</summary>
public sealed record TimeTravelBackup
{
    public int Version { get; init; } = 1;
    public string BackupId { get; init; } = string.Empty;
    public string SnapshotId { get; init; } = string.Empty;
    public string SessionId { get; init; } = string.Empty;
    public string Workspace { get; init; } = string.Empty;
    public DateTimeOffset CreatedAt { get; init; }
    public string Reason { get; init; } = string.Empty;
    public TimeTravelFileSnapshot[] Files { get; init; } = Array.Empty<TimeTravelFileSnapshot>();
}

/// <summary>会话级快照索引（宿主持久化用）。</summary>
public sealed record TimeTravelIndex
{
    public int Version { get; init; } = 1;
    public TimeTravelSnapshotMeta[] Snapshots { get; init; } = Array.Empty<TimeTravelSnapshotMeta>();
}

/// <summary>快照与当前工作区之间的差异类型（以快照为基准，当前工作区为对照）。</summary>
public enum TimeTravelChangeKind
{
    Unchanged,
    Added,
    Modified,
    Deleted,
}

/// <summary>单个文件的时间旅行差异：类型、行数统计与裁剪后的文本预览。</summary>
public sealed record TimeTravelFileDiff
{
    public string RelativePath { get; init; } = string.Empty;
    public TimeTravelChangeKind Kind { get; init; }
    public long SnapshotSize { get; init; }
    public long CurrentSize { get; init; }
    public int AddedLines { get; init; }
    public int RemovedLines { get; init; }
    public bool IsBinary { get; init; }
    public bool PreviewClipped { get; init; }
    public string Preview { get; init; } = string.Empty;
}

/// <summary>整次快照差异及汇总。</summary>
public sealed record TimeTravelDiff
{
    public string SnapshotId { get; init; } = string.Empty;
    public TimeTravelFileDiff[] Files { get; init; } = Array.Empty<TimeTravelFileDiff>();
    public int AddedCount { get; init; }
    public int ModifiedCount { get; init; }
    public int DeletedCount { get; init; }
    public int UnchangedCount { get; init; }
    public int AddedLines { get; init; }
    public int RemovedLines { get; init; }
    public bool Truncated { get; init; }

    [JsonIgnore]
    public int ChangedCount => AddedCount + ModifiedCount + DeletedCount;

    [JsonIgnore]
    public bool HasChanges => ChangedCount > 0;
}

/// <summary>选中快照后的预览数据：快照元信息 + 与当前工作区的差异。</summary>
public sealed record TimeTravelPreview(
    TimeTravelSnapshotMeta Meta,
    TimeTravelDiff Diff,
    int CurrentFileCount,
    long CurrentTotalBytes);

/// <summary>代码恢复结果（备份失败时 Ok=false 且不会修改任何文件）。</summary>
public sealed record TimeTravelRestoreResult(
    bool Ok,
    int FilesWritten,
    int FilesDeleted,
    string[] DeletedFiles,
    string BackupId,
    string BackupPath,
    string Message)
{
    public static TimeTravelRestoreResult Fail(
        string message,
        string backupId = "",
        string backupPath = "",
        int filesWritten = 0,
        int filesDeleted = 0,
        string[]? deletedFiles = null) =>
        new(false, filesWritten, filesDeleted, deletedFiles ?? Array.Empty<string>(), backupId, backupPath, message);

    public static TimeTravelRestoreResult Succeeded(
        int filesWritten,
        int filesDeleted,
        string[]? deletedFiles,
        string backupId,
        string backupPath,
        string message) =>
        new(true, filesWritten, filesDeleted, deletedFiles ?? Array.Empty<string>(), backupId, backupPath, message);
}

/// <summary>构造快照 / 备份数据的纯函数，宿主与测试共用。</summary>
public static class TimeTravelCapture
{
    public static TimeTravelFileSnapshot FromBytes(string relativePath, byte[]? bytes, bool? isBinary = null)
    {
        byte[] data = bytes ?? Array.Empty<byte>();
        string path = WorkspaceFiles.ToDisplayPath(relativePath);
        bool binary = isBinary ?? WorkspaceFiles.IsBinary(data);
        return new TimeTravelFileSnapshot
        {
            RelativePath = path,
            SizeBytes = data.Length,
            IsBinary = binary,
            Captured = true,
            Base64 = data.Length == 0 ? string.Empty : Convert.ToBase64String(data),
        };
    }

    public static TimeTravelFileSnapshot FromText(string relativePath, string? text) =>
        FromBytes(relativePath, Encoding.UTF8.GetBytes(text ?? string.Empty), isBinary: false);

    public static TimeTravelFileSnapshot Skipped(string relativePath, long sizeBytes, bool isBinary = false) =>
        new()
        {
            RelativePath = WorkspaceFiles.ToDisplayPath(relativePath),
            SizeBytes = sizeBytes,
            IsBinary = isBinary,
            Captured = false,
            Base64 = string.Empty,
        };

    public static TimeTravelSnapshotMeta CreateMeta(
        string snapshotId,
        string sessionId,
        string workspace,
        int turnNumber,
        string label,
        string title,
        int itemCount,
        DateTimeOffset createdAt,
        IReadOnlyList<TimeTravelFileSnapshot> files,
        int skippedCount = 0)
    {
        int captured = 0;
        long total = 0;
        foreach (var f in files)
        {
            if (f is null || !f.Captured) continue;
            captured++;
            total += Math.Max(0, f.SizeBytes);
        }
        return new TimeTravelSnapshotMeta
        {
            SnapshotId = snapshotId,
            SessionId = sessionId ?? string.Empty,
            Workspace = workspace ?? string.Empty,
            TurnNumber = Math.Max(0, turnNumber),
            Label = label ?? string.Empty,
            Title = title ?? string.Empty,
            ItemCount = Math.Max(0, itemCount),
            CreatedAt = createdAt,
            FileCount = captured,
            TotalBytes = total,
            SkippedCount = Math.Max(0, skippedCount),
        };
    }

    public static TimeTravelSnapshot CreateSnapshot(
        string snapshotId,
        string sessionId,
        string workspace,
        int turnNumber,
        string label,
        string title,
        int itemCount,
        DateTimeOffset createdAt,
        IReadOnlyList<TimeTravelFileSnapshot> files,
        int skippedCount = 0)
    {
        var meta = CreateMeta(snapshotId, sessionId, workspace, turnNumber, label, title, itemCount, createdAt, files, skippedCount);
        var array = files as TimeTravelFileSnapshot[] ?? new List<TimeTravelFileSnapshot>(files).ToArray();
        return new TimeTravelSnapshot { Meta = meta, Files = array };
    }
}

/// <summary>恢复规则纯逻辑：模式能力、运行中拦截、对话边界截断计划。</summary>
public static class TimeTravelRules
{
    public const string RunningSessionMessage = "会话正在运行，请先停止本轮生成后再恢复";

    /// <summary>
    /// 校验快照中的相对路径是否可安全用于恢复：拒绝绝对路径、穿越段、控制字符，
    /// Windows 下额外拒绝 ADS（冒号）、非法文件名字符、保留设备名与尾随点/空格。
    /// </summary>
    public static bool IsSafeRelativePath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return false;
        string raw = relativePath;
        if (raw.Length > 1024) return false;
        foreach (char ch in raw)
        {
            if (ch == '\0' || ch < 0x20 || ch == 0x7F) return false;
        }
        string rel = raw.Replace('\\', '/');
        if (rel.StartsWith('/') || System.IO.Path.IsPathRooted(rel)) return false;
        if (rel.Length >= 2 && rel[1] == ':') return false;
        bool windows = OperatingSystem.IsWindows();
        string[] parts = rel.Split('/');
        foreach (string part in parts)
        {
            if (part.Length == 0 || part == "." || part == "..") return false;
            if (windows)
            {
                if (part.IndexOf(':') >= 0) return false;
                foreach (char ch in part)
                {
                    if (ch is '<' or '>' or '"' or '|' or '?' or '*') return false;
                }
                if (part.EndsWith('.') || part.EndsWith(' ')) return false;
                string stem = part;
                int dot = stem.IndexOf('.');
                if (dot >= 0) stem = stem[..dot];
                string upper = stem.TrimEnd().ToUpperInvariant();
                if (upper is "CON" or "PRN" or "AUX" or "NUL") return false;
                if (upper.Length == 4 && (upper.StartsWith("COM", StringComparison.Ordinal) || upper.StartsWith("LPT", StringComparison.Ordinal)) &&
                    upper[3] >= '1' && upper[3] <= '9')
                    return false;
            }
        }
        return true;
    }

    public static bool RestoresCode(TimeTravelRestoreMode mode) =>
        mode is TimeTravelRestoreMode.Code or TimeTravelRestoreMode.Both;

    public static bool RestoresConversation(TimeTravelRestoreMode mode) =>
        mode is TimeTravelRestoreMode.Conversation or TimeTravelRestoreMode.Both;

    public static string ModeLabel(TimeTravelRestoreMode mode) => mode switch
    {
        TimeTravelRestoreMode.Code => "恢复代码",
        TimeTravelRestoreMode.Conversation => "恢复对话",
        _ => "全部恢复",
    };

    public static string ModeToastLabel(TimeTravelRestoreMode mode) => mode switch
    {
        TimeTravelRestoreMode.Code => "代码",
        TimeTravelRestoreMode.Conversation => "对话",
        _ => "代码与对话",
    };

    public static ConversationRestorePlan PlanConversationRestore(int currentItemCount, int snapshotItemCount)
    {
        if (currentItemCount < 0 || snapshotItemCount < 0)
            return new ConversationRestorePlan(ConversationRestoreKind.Invalid, 0, 0, "对话边界无效，无法恢复");
        if (snapshotItemCount > currentItemCount)
        {
            return new ConversationRestorePlan(
                ConversationRestoreKind.Invalid,
                0,
                0,
                $"当前对话只有 {currentItemCount} 条，少于快照记录的 {snapshotItemCount} 条，无法恢复对话");
        }
        if (snapshotItemCount == currentItemCount)
        {
            return new ConversationRestorePlan(
                ConversationRestoreKind.Noop,
                currentItemCount,
                0,
                "对话已位于该快照边界，无需回退");
        }
        return new ConversationRestorePlan(
            ConversationRestoreKind.Truncate,
            snapshotItemCount,
            currentItemCount - snapshotItemCount,
            $"已回退对话到 {snapshotItemCount} 条（移除之后的 {currentItemCount - snapshotItemCount} 条）");
    }
}

/// <summary>快照差异计算：纯逻辑，不依赖 IO / UI。</summary>
public static class TimeTravelDiffCalculator
{
    readonly record struct LineOp(char Sign, string Text);

    public static TimeTravelDiff Compute(TimeTravelSnapshot snapshot, IReadOnlyList<TimeTravelFileSnapshot> currentFiles)
    {
        var oldMap = new Dictionary<string, TimeTravelFileSnapshot>(StringComparer.OrdinalIgnoreCase);
        var oldSkipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in snapshot.Files)
        {
            if (f is null) continue;
            string key = WorkspaceFiles.ToDisplayPath(f.RelativePath);
            if (key.Length == 0 || !TimeTravelRules.IsSafeRelativePath(key)) continue;
            if (!f.Captured)
            {
                oldSkipped.Add(key);
                continue;
            }
            oldMap[key] = f;
        }
        var curMap = new Dictionary<string, TimeTravelFileSnapshot>(StringComparer.OrdinalIgnoreCase);
        var curSkipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (currentFiles is not null)
        {
            foreach (var f in currentFiles)
            {
                if (f is null) continue;
                string key = WorkspaceFiles.ToDisplayPath(f.RelativePath);
                if (key.Length == 0 || !TimeTravelRules.IsSafeRelativePath(key)) continue;
                if (!f.Captured)
                {
                    curSkipped.Add(key);
                    continue;
                }
                curMap[key] = f;
            }
        }
        // 任一侧因大小 / 数量上限未采集内容的文件不参与差异与恢复，避免把"未捕获"误判成删除后覆盖。
        var skippedAnySide = new HashSet<string>(oldSkipped, StringComparer.OrdinalIgnoreCase);
        foreach (string key in curSkipped) skippedAnySide.Add(key);
        foreach (string key in skippedAnySide)
        {
            oldMap.Remove(key);
            curMap.Remove(key);
        }
        var paths = new List<string>(oldMap.Keys);
        foreach (string key in curMap.Keys)
        {
            if (!oldMap.ContainsKey(key)) paths.Add(key);
        }
        paths.Sort((a, b) =>
        {
            int c = string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : string.CompareOrdinal(a, b);
        });

        var diffs = new List<TimeTravelFileDiff>(paths.Count);
        int addedCount = 0, modifiedCount = 0, deletedCount = 0, unchangedCount = 0;
        int totalAdded = 0, totalRemoved = 0;
        bool anyClipped = false;

        foreach (string path in paths)
        {
            oldMap.TryGetValue(path, out var oldFile);
            curMap.TryGetValue(path, out var curFile);
            TimeTravelChangeKind kind;
            if (oldFile is null && curFile is not null) kind = TimeTravelChangeKind.Added;
            else if (oldFile is not null && curFile is null) kind = TimeTravelChangeKind.Deleted;
            else if (oldFile is not null && curFile is not null)
                kind = oldFile.SameContent(curFile) ? TimeTravelChangeKind.Unchanged : TimeTravelChangeKind.Modified;
            else continue;

            var diff = BuildFileDiff(path, oldFile, curFile, kind);
            diffs.Add(diff);
            if (diff.PreviewClipped) anyClipped = true;
            switch (kind)
            {
                case TimeTravelChangeKind.Added: addedCount++; break;
                case TimeTravelChangeKind.Modified: modifiedCount++; break;
                case TimeTravelChangeKind.Deleted: deletedCount++; break;
                default: unchangedCount++; break;
            }
            if (kind != TimeTravelChangeKind.Unchanged)
            {
                totalAdded += diff.AddedLines;
                totalRemoved += diff.RemovedLines;
            }
        }

        return new TimeTravelDiff
        {
            SnapshotId = snapshot.Meta.SnapshotId,
            Files = diffs.ToArray(),
            AddedCount = addedCount,
            ModifiedCount = modifiedCount,
            DeletedCount = deletedCount,
            UnchangedCount = unchangedCount,
            AddedLines = totalAdded,
            RemovedLines = totalRemoved,
            Truncated = anyClipped,
        };
    }

    static TimeTravelFileDiff BuildFileDiff(string path, TimeTravelFileSnapshot? oldFile, TimeTravelFileSnapshot? curFile, TimeTravelChangeKind kind)
    {
        long oldSize = oldFile?.SizeBytes ?? 0;
        long curSize = curFile?.SizeBytes ?? 0;
        string display = !string.IsNullOrEmpty(oldFile?.RelativePath) ? oldFile!.RelativePath : (curFile?.RelativePath ?? path);
        if (kind == TimeTravelChangeKind.Unchanged)
        {
            return new TimeTravelFileDiff
            {
                RelativePath = display,
                Kind = kind,
                SnapshotSize = oldSize,
                CurrentSize = curSize,
                IsBinary = (oldFile?.IsBinary ?? false) || (curFile?.IsBinary ?? false),
            };
        }

        bool binary = (oldFile?.IsBinary ?? false) || (curFile?.IsBinary ?? false);
        if (binary)
        {
            string note = kind switch
            {
                TimeTravelChangeKind.Added => "二进制文件（快照后新增，恢复时将移除）",
                TimeTravelChangeKind.Deleted => "二进制文件（快照中存在，当前已缺失，恢复时将写回）",
                _ => "二进制文件内容已变化（" + WorkspaceFiles.FormatSize(oldSize) + " → " + WorkspaceFiles.FormatSize(curSize) + "）",
            };
            return new TimeTravelFileDiff
            {
                RelativePath = display,
                Kind = kind,
                SnapshotSize = oldSize,
                CurrentSize = curSize,
                IsBinary = true,
                Preview = note,
            };
        }

        string oldText = oldFile?.Text ?? string.Empty;
        string newText = curFile?.Text ?? string.Empty;
        var (added, removed, preview, clipped) = BuildTextDiff(oldText, newText);
        return new TimeTravelFileDiff
        {
            RelativePath = display,
            Kind = kind,
            SnapshotSize = oldSize,
            CurrentSize = curSize,
            AddedLines = added,
            RemovedLines = removed,
            IsBinary = false,
            PreviewClipped = clipped,
            Preview = preview,
        };
    }

    static (int Added, int Removed, string Preview, bool Clipped) BuildTextDiff(string oldText, string newText)
    {
        string[] oldLines = SplitLines(oldText);
        string[] newLines = SplitLines(newText);
        var ops = BuildLineOps(oldLines, newLines);
        int added = 0, removed = 0;
        int first = -1, last = -1;
        for (int i = 0; i < ops.Count; i++)
        {
            char sign = ops[i].Sign;
            if (sign == '+') added++;
            else if (sign == '-') removed++;
            if (sign != ' ')
            {
                if (first < 0) first = i;
                last = i;
            }
        }
        if (first < 0)
        {
            return (added, removed, oldText == newText ? string.Empty : "（内容字节不同，但逐行文本一致，可能仅换行符或编码不同）", false);
        }

        int start = Math.Max(0, first - 1);
        int end = Math.Min(ops.Count - 1, last + 1);
        var sb = new StringBuilder();
        int shown = 0;
        bool clipped = false;
        for (int i = start; i <= end; i++)
        {
            if (shown >= TimeTravelPolicy.MaxPreviewLines)
            {
                clipped = true;
                break;
            }
            if (shown > 0) sb.Append('\n');
            sb.Append(ops[i].Sign).Append(ops[i].Text);
            shown++;
        }
        if (clipped)
        {
            sb.Append('\n').Append("… 预览已截断（共 ")
              .Append((added + removed).ToString(CultureInfo.InvariantCulture))
              .Append(" 行差异）");
        }
        string preview = sb.ToString();
        if (preview.Length > TimeTravelPolicy.MaxPreviewChars)
        {
            preview = preview[..TimeTravelPolicy.MaxPreviewChars] + "\n… 预览已截断";
            clipped = true;
        }
        return (added, removed, preview, clipped);
    }

    static string[] SplitLines(string? text)
    {
        if (string.IsNullOrEmpty(text)) return Array.Empty<string>();
        string s = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (s.EndsWith('\n')) s = s[..^1];
        if (s.Length == 0) return Array.Empty<string>();
        return s.Split('\n');
    }

    static List<LineOp> BuildLineOps(string[] oldLines, string[] newLines)
    {
        var ops = new List<LineOp>(oldLines.Length + newLines.Length + 4);
        int prefix = 0;
        int minLen = Math.Min(oldLines.Length, newLines.Length);
        while (prefix < minLen && string.Equals(oldLines[prefix], newLines[prefix], StringComparison.Ordinal))
        {
            ops.Add(new LineOp(' ', oldLines[prefix]));
            prefix++;
        }
        int maxSuffix = minLen - prefix;
        int suffix = 0;
        while (suffix < maxSuffix &&
               string.Equals(oldLines[oldLines.Length - 1 - suffix], newLines[newLines.Length - 1 - suffix], StringComparison.Ordinal))
        {
            suffix++;
        }

        int oldMidLen = oldLines.Length - prefix - suffix;
        int newMidLen = newLines.Length - prefix - suffix;

        if (oldMidLen == 0)
        {
            for (int j = 0; j < newMidLen; j++) ops.Add(new LineOp('+', newLines[prefix + j]));
        }
        else if (newMidLen == 0)
        {
            for (int i = 0; i < oldMidLen; i++) ops.Add(new LineOp('-', oldLines[prefix + i]));
        }
        else if ((long)oldMidLen * newMidLen <= TimeTravelPolicy.MaxLcsCells)
        {
            AppendLcsOps(ops, oldLines, newLines, prefix, oldMidLen, newMidLen);
        }
        else
        {
            for (int i = 0; i < oldMidLen; i++) ops.Add(new LineOp('-', oldLines[prefix + i]));
            for (int j = 0; j < newMidLen; j++) ops.Add(new LineOp('+', newLines[prefix + j]));
        }

        for (int i = 0; i < suffix; i++)
            ops.Add(new LineOp(' ', oldLines[oldLines.Length - suffix + i]));
        return ops;
    }

    static void AppendLcsOps(List<LineOp> ops, string[] oldLines, string[] newLines, int offset, int oldLen, int newLen)
    {
        // dp[i, j] = old[offset+i..] 与 new[offset+j..] 的最长公共子序列长度
        var dp = new int[oldLen + 1, newLen + 1];
        for (int i = oldLen - 1; i >= 0; i--)
        {
            string ol = oldLines[offset + i];
            for (int j = newLen - 1; j >= 0; j--)
            {
                if (string.Equals(ol, newLines[offset + j], StringComparison.Ordinal))
                    dp[i, j] = dp[i + 1, j + 1] + 1;
                else
                    dp[i, j] = Math.Max(dp[i + 1, j], dp[i, j + 1]);
            }
        }
        int x = 0, y = 0;
        while (x < oldLen && y < newLen)
        {
            string ol = oldLines[offset + x];
            string nl = newLines[offset + y];
            if (string.Equals(ol, nl, StringComparison.Ordinal))
            {
                ops.Add(new LineOp(' ', ol));
                x++;
                y++;
            }
            else if (dp[x + 1, y] >= dp[x, y + 1])
            {
                ops.Add(new LineOp('-', ol));
                x++;
            }
            else
            {
                ops.Add(new LineOp('+', nl));
                y++;
            }
        }
        while (x < oldLen) ops.Add(new LineOp('-', oldLines[offset + x++]));
        while (y < newLen) ops.Add(new LineOp('+', newLines[offset + y++]));
    }
}

/// <summary>时间旅行 JSON 序列化（System.Text.Json 源生成，NativeAOT 安全）。</summary>
public static class TimeTravelJson
{
    public static string SerializeSnapshot(TimeTravelSnapshot snapshot) =>
        JsonSerializer.Serialize(snapshot, TimeTravelJsonContext.Default.TimeTravelSnapshot);

    public static TimeTravelSnapshot? DeserializeSnapshot(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize(json, TimeTravelJsonContext.Default.TimeTravelSnapshot);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string SerializeBackup(TimeTravelBackup backup) =>
        JsonSerializer.Serialize(backup, TimeTravelJsonContext.Default.TimeTravelBackup);

    public static TimeTravelBackup? DeserializeBackup(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize(json, TimeTravelJsonContext.Default.TimeTravelBackup);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string SerializeIndex(TimeTravelIndex index) =>
        JsonSerializer.Serialize(index, TimeTravelJsonContext.Default.TimeTravelIndex);

    public static TimeTravelIndex? DeserializeIndex(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize(json, TimeTravelJsonContext.Default.TimeTravelIndex);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string SerializeMeta(TimeTravelSnapshotMeta meta) =>
        JsonSerializer.Serialize(meta, TimeTravelJsonContext.Default.TimeTravelSnapshotMeta);

    public static TimeTravelSnapshotMeta? DeserializeMeta(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize(json, TimeTravelJsonContext.Default.TimeTravelSnapshotMeta);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    WriteIndented = false,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(TimeTravelSnapshot))]
[JsonSerializable(typeof(TimeTravelSnapshotMeta))]
[JsonSerializable(typeof(TimeTravelFileSnapshot))]
[JsonSerializable(typeof(TimeTravelBackup))]
[JsonSerializable(typeof(TimeTravelIndex))]
internal sealed partial class TimeTravelJsonContext : JsonSerializerContext
{
}
