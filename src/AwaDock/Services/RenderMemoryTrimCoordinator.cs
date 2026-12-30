using System;
using System.Threading;
using AwaDock.Core;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwaDock.Services;

/// <summary>
/// 把 AwAUI.UIHost 的窗口激活 / 最小化事件映射为延迟渲染缓存释放。
/// 定时器回调只做线程切换，真正的 TrimMemory 始终投递到 UIHost Dispatcher 在 UI 线程执行；
/// 卸载或 Dispose 时取消定时器并解除事件订阅，后台 Timer 不会阻止进程退出。
/// </summary>
public sealed class RenderMemoryTrimCoordinator : IDisposable
{
    readonly UIHost _host;
    readonly IRenderMemoryTrimHost _trimHost;
    readonly RenderMemoryTrimPolicy _policy = new();
    readonly object _gate = new();
    Timer? _timer;
    bool _disposed;
    bool _subscribed;

    public RenderMemoryTrimCoordinator(UIHost host, IRenderMemoryTrimHost trimHost)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _trimHost = trimHost ?? throw new ArgumentNullException(nameof(trimHost));
    }

    public RenderMemoryTrimPolicy Policy => _policy;

    public void Attach()
    {
        lock (_gate)
        {
            if (_disposed || _subscribed) return;
            _subscribed = true;
        }
        try { _host.WindowActivated += OnWindowActivated; } catch { }
        try { _host.WindowStateChanged += OnWindowStateChanged; } catch { }
    }

    void OnWindowActivated(bool active)
    {
        if (_disposed) return;
        Apply(_policy.OnActivatedChanged(active));
    }

    void OnWindowStateChanged(WindowState state)
    {
        if (_disposed) return;
        Apply(_policy.OnMinimizedChanged(state == WindowState.Minimized));
    }

    void Apply(RenderMemoryTrimPlan plan)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _timer?.Dispose();
            _timer = null;
            if (!plan.Schedule) return;
            long generation = plan.Generation;
            _timer = new Timer(_ => OnTimer(generation), null, plan.DelayMs, Timeout.Infinite);
        }
    }

    void OnTimer(long generation)
    {
        try
        {
            if (_disposed) return;
            var dispatcher = _host.Dispatcher;
            if (dispatcher is null || dispatcher.CheckAccess()) FireOnUiThread(generation);
            else dispatcher.Post(() => FireOnUiThread(generation));
        }
        catch
        {
        }
    }

    void FireOnUiThread(long generation)
    {
        RenderMemoryTrimPlan next;
        lock (_gate)
        {
            if (_disposed) return;
            if (!_policy.TryBeginTrim(generation, out bool aggressive)) return;
            try { _trimHost.TrimRenderMemory(aggressive); } catch { }
            next = _policy.OnTrimCompleted(generation, aggressive);
            _timer?.Dispose();
            _timer = null;
        }
        if (next.Schedule) Apply(next);
    }

    public void Dispose()
    {
        bool detach;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
            _policy.Cancel();
            detach = _subscribed;
            _subscribed = false;
        }
        if (!detach) return;
        try { _host.WindowActivated -= OnWindowActivated; } catch { }
        try { _host.WindowStateChanged -= OnWindowStateChanged; } catch { }
    }
}
