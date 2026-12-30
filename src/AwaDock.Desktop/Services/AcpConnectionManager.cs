using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;

namespace AwaDock.Desktop.Services;

/// <summary>
/// 桌面端 ACP 持久连接缓存：按 backend/workspace/session 键复用进程，串行化同一会话上的
/// prompt / 配置切换 / 重连 / 断开，并按 LRU + 空闲超时回收非活跃连接。
/// </summary>
internal sealed class AcpConnectionManager : IDisposable
{
    internal sealed class Entry
    {
        public Entry(AcpConnectionKey key, AcpProcessClient client, AcpSessionSetup setup, string modelDisplay, bool active)
        {
            Key = key;
            Client = client;
            Setup = setup;
            ModelDisplay = modelDisplay;
            Active = active ? 1 : 0;
            LastUsedMs = Environment.TickCount64;
        }

        public AcpConnectionKey Key { get; }
        public AcpProcessClient Client { get; }
        public AcpSessionSetup Setup { get; set; }
        public string ModelDisplay { get; set; }
        public long LastUsedMs;
        public int Active;
        public int DisposeStarted;
    }

    internal sealed class KeyGate
    {
        public readonly SemaphoreSlim Semaphore = new(1, 1);
        public int RefCount;
    }

    internal sealed class GateLease : IDisposable
    {
        AcpConnectionManager? _owner;
        AcpConnectionKey _key;
        KeyGate? _gate;

        public GateLease(AcpConnectionManager owner, AcpConnectionKey key, KeyGate gate)
        {
            _owner = owner;
            _key = key;
            _gate = gate;
        }

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            if (owner is null) return;
            owner.ReleaseKeyGate(_key, _gate!);
            _gate = null;
        }
    }

    readonly object _lock = new();
    readonly Dictionary<AcpConnectionKey, Entry> _entries = new();
    readonly Dictionary<AcpConnectionKey, KeyGate> _gates = new();
    readonly int _maxConnections;
    readonly TimeSpan _idleTimeout;
    Timer? _trimTimer;
    bool _disposed;

    public AcpConnectionManager(int maxConnections = AcpConnectionPolicy.DefaultMaxConnections, TimeSpan? idleTimeout = null)
    {
        _maxConnections = maxConnections > 0 ? maxConnections : AcpConnectionPolicy.DefaultMaxConnections;
        _idleTimeout = idleTimeout ?? AcpConnectionPolicy.DefaultIdleTimeout;
        // 后台定期扫描空闲连接：默认 20 秒扫描一次，空闲超过 90 秒即释放并终止子进程树。
        var sweep = AcpConnectionPolicy.DefaultIdleSweepInterval;
        if (sweep > TimeSpan.Zero)
            _trimTimer = new Timer(_ => OnTrimTimer(), null, sweep, sweep);
    }

    void OnTrimTimer()
    {
        try { Trim(); } catch { }
    }

    public int Count
    {
        get
        {
            lock (_lock) return _entries.Count;
        }
    }

    public async Task<GateLease> AcquireKeyAsync(AcpConnectionKey key, CancellationToken ct)
    {
        KeyGate gate;
        lock (_lock)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(AcpConnectionManager));
            if (!_gates.TryGetValue(key, out gate!))
            {
                gate = new KeyGate();
                _gates[key] = gate;
            }
            gate.RefCount++;
        }
        try
        {
            await gate.Semaphore.WaitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            lock (_lock)
            {
                gate.RefCount--;
                if (gate.RefCount == 0 && _gates.TryGetValue(key, out var current) && ReferenceEquals(current, gate))
                {
                    _gates.Remove(key);
                    try { gate.Semaphore.Dispose(); } catch { }
                }
            }
            throw;
        }
        return new GateLease(this, key, gate);
    }

    void ReleaseKeyGate(AcpConnectionKey key, KeyGate gate)
    {
        try { gate.Semaphore.Release(); } catch (ObjectDisposedException) { }
        lock (_lock)
        {
            gate.RefCount--;
            if (gate.RefCount == 0 && _gates.TryGetValue(key, out var current) && ReferenceEquals(current, gate))
            {
                _gates.Remove(key);
                try { gate.Semaphore.Dispose(); } catch { }
            }
        }
    }

    /// <summary>获取并标记活跃的存活连接；已死亡的缓存连接会被移除并异步释放。</summary>
    public Entry? TryAcquireActive(AcpConnectionKey key)
    {
        Entry? result = null;
        Entry? dead = null;
        lock (_lock)
        {
            if (_entries.TryGetValue(key, out var entry))
            {
                if (entry.Client.IsAlive)
                {
                    Interlocked.Increment(ref entry.Active);
                    Interlocked.Exchange(ref entry.LastUsedMs, Environment.TickCount64);
                    result = entry;
                }
                else
                {
                    _entries.Remove(key);
                    dead = entry;
                }
            }
        }
        if (dead is not null) _ = DisposeEntryAsync(dead);
        return result;
    }

    /// <summary>登记新连接（active 为 true 时调用方必须在结束时 ReleaseActive）；同时执行空闲/容量修剪。</summary>
    public Entry Register(AcpConnectionKey key, AcpProcessClient client, AcpSessionSetup setup, string modelDisplay, bool active)
    {
        var entry = new Entry(key, client, setup, modelDisplay, active);
        var evicted = new List<Entry>();
        lock (_lock)
        {
            if (_entries.TryGetValue(key, out var old))
            {
                _entries.Remove(key);
                evicted.Add(old);
            }
            _entries[key] = entry;
            CollectTrimLocked(evicted, key);
        }
        DisposeEntries(evicted);
        return entry;
    }

    public void UpdateSetup(Entry entry, AcpSessionSetup setup, string modelDisplay)
    {
        lock (_lock)
        {
            entry.Setup = setup;
            entry.ModelDisplay = modelDisplay;
        }
    }

    public void Touch(Entry entry) => Interlocked.Exchange(ref entry.LastUsedMs, Environment.TickCount64);

    public void ReleaseActive(Entry entry)
    {
        Interlocked.Decrement(ref entry.Active);
        if (Volatile.Read(ref entry.Active) < 0) Interlocked.Exchange(ref entry.Active, 0);
        Touch(entry);
        Trim();
    }

    /// <summary>从缓存移除指定条目并优雅销毁其连接（幂等；不等待后台释放时使用）。</summary>
    public Task RemoveEntryAsync(Entry entry)
    {
        bool removed = false;
        lock (_lock)
        {
            if (_entries.TryGetValue(entry.Key, out var current) && ReferenceEquals(current, entry))
            {
                _entries.Remove(entry.Key);
                removed = true;
            }
        }
        return removed ? DisposeEntryAsync(entry) : Task.CompletedTask;
    }

    /// <summary>按 key 移除并等待连接优雅释放；不存在时直接返回。</summary>
    public async Task RemoveKeyAsync(AcpConnectionKey key)
    {
        Entry? entry = null;
        lock (_lock)
        {
            if (_entries.Remove(key, out var current)) entry = current;
        }
        if (entry is not null) await DisposeEntryAsync(entry).ConfigureAwait(false);
    }

    public bool HasLive(AcpConnectionKey key)
    {
        Entry? dead = null;
        bool live = false;
        lock (_lock)
        {
            if (_entries.TryGetValue(key, out var entry))
            {
                if (entry.Client.IsAlive) live = true;
                else
                {
                    _entries.Remove(key);
                    dead = entry;
                }
            }
        }
        if (dead is not null) _ = DisposeEntryAsync(dead);
        return live;
    }

    public IReadOnlyList<AcpConnectionKey> MatchingKeys(Func<AcpConnectionKey, bool> predicate)
    {
        var keys = new List<AcpConnectionKey>();
        lock (_lock)
        {
            foreach (var key in _entries.Keys)
            {
                if (predicate(key)) keys.Add(key);
            }
        }
        return keys;
    }

    public void Trim()
    {
        var evicted = new List<Entry>();
        lock (_lock)
        {
            if (_disposed) return;
            CollectTrimLocked(evicted);
        }
        DisposeEntries(evicted);
    }

    /// <summary>立即释放全部空闲（非活跃）连接并返回关闭数量；活跃 / 运行中的连接不会被动到。</summary>
    public int TrimIdleConnectionsNow()
    {
        var evicted = new List<Entry>();
        lock (_lock)
        {
            if (_disposed || _entries.Count == 0) return 0;
            var keys = new List<AcpConnectionKey>();
            foreach (var kv in _entries)
            {
                if (Volatile.Read(ref kv.Value.Active) <= 0) keys.Add(kv.Key);
            }
            for (int i = 0; i < keys.Count; i++)
            {
                if (_entries.Remove(keys[i], out var entry)) evicted.Add(entry);
            }
        }
        DisposeEntries(evicted);
        return evicted.Count;
    }

    void CollectTrimLocked(List<Entry> evicted, AcpConnectionKey? protect = null)
    {
        if (_entries.Count == 0) return;
        long now = Environment.TickCount64;
        var snapshots = SnapshotLocked();
        var idle = AcpConnectionPolicy.SelectIdleExpired(snapshots, now, _idleTimeout);
        for (int i = 0; i < idle.Count; i++)
        {
            if (_entries.TryGetValue(idle[i], out var entry))
            {
                _entries.Remove(idle[i]);
                evicted.Add(entry);
            }
        }
        if (_entries.Count <= _maxConnections) return;
        snapshots = SnapshotLocked();
        var capacity = AcpConnectionPolicy.SelectCapacityEvictions(snapshots, _maxConnections, incoming: 0, protect: protect);
        for (int i = 0; i < capacity.Count; i++)
        {
            if (_entries.TryGetValue(capacity[i], out var entry))
            {
                _entries.Remove(capacity[i]);
                evicted.Add(entry);
            }
        }
    }

    List<AcpConnectionSnapshot> SnapshotLocked()
    {
        var snapshots = new List<AcpConnectionSnapshot>(_entries.Count);
        foreach (var entry in _entries.Values)
        {
            snapshots.Add(new AcpConnectionSnapshot(
                entry.Key,
                Volatile.Read(ref entry.LastUsedMs),
                Volatile.Read(ref entry.Active) > 0));
        }
        return snapshots;
    }

    static void DisposeEntries(List<Entry> entries)
    {
        for (int i = 0; i < entries.Count; i++)
            _ = DisposeEntryAsync(entries[i]);
    }

    static async Task DisposeEntryAsync(Entry entry)
    {
        if (Interlocked.Exchange(ref entry.DisposeStarted, 1) != 0) return;
        try { await entry.Client.DisposeAsync().ConfigureAwait(false); } catch { }
    }

    /// <summary>宿主退出 / 重启时的同步尽力清理：清空缓存并立即终止所有 Agent 进程，不阻塞退出。</summary>
    public void DisposeAllBestEffort()
    {
        List<Entry> entries;
        Timer? timer;
        List<KeyGate> gates;
        lock (_lock)
        {
            entries = new List<Entry>(_entries.Values);
            _entries.Clear();
            timer = _trimTimer;
            _trimTimer = null;
            gates = new List<KeyGate>(_gates.Values);
            _gates.Clear();
            _disposed = true;
        }
        try { timer?.Dispose(); } catch { }
        for (int i = 0; i < gates.Count; i++)
        {
            try { gates[i].Semaphore.Dispose(); } catch { }
        }
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            Interlocked.Exchange(ref entry.DisposeStarted, 1);
            try { entry.Client.Terminate(); } catch { }
        }
    }

    public void Dispose() => DisposeAllBestEffort();
}
