using System;
using System.Collections.Generic;

namespace AwaDock.Core;

/// <summary>
/// ACP 持久连接的缓存键：后端 + 规范化工区路径 + 外部会话 id。
/// 工区路径在 Windows 上忽略大小写并统一分隔符；空的外部会话 id 保留为空串。
/// </summary>
public readonly record struct AcpConnectionKey(string BackendId, string Workspace, string ExternalSessionId)
{
    public static AcpConnectionKey Create(string? backendId, string? workspace, string? externalSessionId, bool? windows = null)
    {
        bool isWindows = windows ?? OperatingSystem.IsWindows();
        return new AcpConnectionKey(
            NormalizeBackend(backendId),
            NormalizeWorkspace(workspace, isWindows),
            NormalizeExternalSessionId(externalSessionId));
    }

    public static string NormalizeBackend(string? backendId) =>
        (backendId ?? string.Empty).Trim().ToLowerInvariant();

    public static string NormalizeWorkspace(string? workspace, bool windows)
    {
        string value = (workspace ?? string.Empty).Trim();
        if (value.Length == 0) return string.Empty;
        char sep = windows ? '\\' : '/';
        char other = windows ? '/' : '\\';
        if (value.IndexOf(other) >= 0) value = value.Replace(other, sep);
        int rootLength = 0;
        if (windows)
        {
            if (value.Length >= 2 && value[1] == ':') rootLength = value.Length >= 3 && value[2] == sep ? 3 : 2;
            else if (value.StartsWith(@"\\", StringComparison.Ordinal)) rootLength = 2;
        }
        else if (value[0] == sep)
        {
            rootLength = 1;
        }
        while (value.Length > rootLength && value[^1] == sep) value = value[..^1];
        return windows ? value.ToLowerInvariant() : value;
    }

    public static string NormalizeExternalSessionId(string? externalSessionId) =>
        (externalSessionId ?? string.Empty).Trim();
}

/// <summary>连接缓存中用于淘汰决策的单条快照；IsActive 表示该连接正在执行 prompt / 配置 / 重连。</summary>
public readonly record struct AcpConnectionSnapshot(AcpConnectionKey Key, long LastUsedMs, bool IsActive);

/// <summary>
/// ACP 连接缓存的纯逻辑策略：容量、空闲过期、取消宽限以及 LRU 淘汰选择。
/// 活跃连接永远不会被策略选中淘汰；若活跃连接超出上限，等待其结束后再由下一次修剪回收。
/// </summary>
public static class AcpConnectionPolicy
{
    public const int DefaultMaxConnections = 3;
    public static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromSeconds(90);
    /// <summary>后台空闲清理扫描间隔（秒级，确保空闲连接在超时后很快释放）。</summary>
    public static readonly TimeSpan DefaultIdleSweepInterval = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan CancelGracePeriod = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan GracefulShutdownTimeout = TimeSpan.FromMilliseconds(600);

    public static bool IsIdleExpired(AcpConnectionSnapshot snapshot, long nowMs, TimeSpan idleTimeout)
    {
        if (snapshot.IsActive || idleTimeout <= TimeSpan.Zero) return false;
        long idleMs = (long)idleTimeout.TotalMilliseconds;
        return nowMs - snapshot.LastUsedMs >= idleMs;
    }

    /// <summary>返回空闲超时的连接键（跳过活跃连接），按最久未使用排序。</summary>
    public static IReadOnlyList<AcpConnectionKey> SelectIdleExpired(
        IReadOnlyList<AcpConnectionSnapshot> entries,
        long nowMs,
        TimeSpan idleTimeout)
    {
        if (entries.Count == 0 || idleTimeout <= TimeSpan.Zero) return Array.Empty<AcpConnectionKey>();
        var selected = new List<AcpConnectionSnapshot>();
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (IsIdleExpired(entry, nowMs, idleTimeout)) selected.Add(entry);
        }
        SortLeastRecentlyUsed(selected);
        var keys = new List<AcpConnectionKey>(selected.Count);
        for (int i = 0; i < selected.Count; i++) keys.Add(selected[i].Key);
        return keys;
    }

    /// <summary>
    /// 计算使 entries.Count + incoming 不超过 maxConnections 需要淘汰的最久未使用连接键。
    /// 活跃连接与 protect 指定的连接不参与淘汰；候选不足时允许暂时超出上限。
    /// </summary>
    public static IReadOnlyList<AcpConnectionKey> SelectCapacityEvictions(
        IReadOnlyList<AcpConnectionSnapshot> entries,
        int maxConnections,
        int incoming = 0,
        AcpConnectionKey? protect = null)
    {
        if (entries.Count == 0 || maxConnections <= 0) return Array.Empty<AcpConnectionKey>();
        int excess = entries.Count + Math.Max(0, incoming) - maxConnections;
        if (excess <= 0) return Array.Empty<AcpConnectionKey>();
        var candidates = new List<AcpConnectionSnapshot>();
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.IsActive) continue;
            if (protect is { } keep && entry.Key == keep) continue;
            candidates.Add(entry);
        }
        if (candidates.Count == 0) return Array.Empty<AcpConnectionKey>();
        SortLeastRecentlyUsed(candidates);
        int take = Math.Min(excess, candidates.Count);
        var keys = new List<AcpConnectionKey>(take);
        for (int i = 0; i < take; i++) keys.Add(candidates[i].Key);
        return keys;
    }

    static void SortLeastRecentlyUsed(List<AcpConnectionSnapshot> list)
    {
        list.Sort(static (a, b) =>
        {
            int c = a.LastUsedMs.CompareTo(b.LastUsedMs);
            if (c != 0) return c;
            c = string.CompareOrdinal(a.Key.BackendId, b.Key.BackendId);
            if (c != 0) return c;
            c = string.CompareOrdinal(a.Key.Workspace, b.Key.Workspace);
            if (c != 0) return c;
            return string.CompareOrdinal(a.Key.ExternalSessionId, b.Key.ExternalSessionId);
        });
    }
}
