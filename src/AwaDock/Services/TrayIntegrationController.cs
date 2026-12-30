using System;
using System.Threading;
using AwaDock.Stores;
using AwAUI.Threading;

namespace AwaDock.Services;

/// <summary>
/// 托盘与主窗口 / 快捷面板之间的共享协调器：
/// - 左键：隐藏面板并恢复 / 激活主窗口；
/// - 右键：单例切换快捷面板（已打开则收起，否则打开并定位）；
/// - 托盘事件来自后台 STA 线程，统一经 UI Dispatcher 切回 UI 线程；
/// - Dispose 时解除事件监听、关闭面板并停止托盘图标（NIM_DELETE + 退出 STA 线程）。
/// </summary>
public sealed class TrayIntegrationController : IDisposable
{
    readonly AppStore _store;
    readonly ITrayHost _tray;
    readonly ITrayPanelHost _panel;
    readonly IDispatcher? _dispatcher;
    readonly Action? _shutdown;
    bool _disposed;

    public TrayIntegrationController(
        AppStore store,
        ITrayHost tray,
        ITrayPanelHost? panel = null,
        IDispatcher? dispatcher = null,
        Action? shutdown = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _tray = tray ?? throw new ArgumentNullException(nameof(tray));
        _panel = panel ?? NullTrayPanelHost.Instance;
        _dispatcher = dispatcher;
        _shutdown = shutdown;
        try { _tray.Invoked += OnTrayInvoked; } catch { }
        try { _tray.SetTooltip(store.T("tray.tooltip")); } catch { }
        try { _tray.Start(); } catch { }
    }

    public ITrayHost Tray => _tray;
    public ITrayPanelHost Panel => _panel;
    public bool IsDisposed => _disposed;

    public void RefreshTooltip()
    {
        if (_disposed) return;
        try { _tray.SetTooltip(_store.T("tray.tooltip")); } catch { }
    }

    void OnTrayInvoked(TrayInvokeEvent ev)
    {
        if (_disposed) return;
        var dispatcher = _dispatcher;
        if (dispatcher is not null)
        {
            bool onUiThread = false;
            try { onUiThread = dispatcher.CheckAccess(); } catch { onUiThread = false; }
            if (!onUiThread)
            {
                try
                {
                    dispatcher.Post(() =>
                    {
                        if (!_disposed) Dispatch(ev);
                    });
                    return;
                }
                catch
                {
                    // Dispatcher 不可用时退化为当前线程直接处理，尽量避免托盘无响应。
                }
            }
        }
        Dispatch(ev);
    }

    void Dispatch(TrayInvokeEvent ev)
    {
        if (_disposed) return;
        if (ev.Kind == TrayInvokeKind.RightClick)
        {
            if (_panel.IsOpen)
            {
                _panel.Hide();
                return;
            }
            try { _panel.Show(_store, RequestExit, ev); } catch { }
            return;
        }
        try { _panel.Hide(); } catch { }
        _store.ShowMainWindow();
    }

    void RequestExit()
    {
        if (_disposed) return;
        try { _panel.Hide(); } catch { }
        try { _tray.Stop(); } catch { }
        try
        {
            if (_shutdown is not null) _shutdown();
            else _store.ShowMainWindow();
        }
        catch
        {
            try { _store.CloseMainWindow(); } catch { }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _tray.Invoked -= OnTrayInvoked; } catch { }
        try { _panel.Dispose(); } catch { }
        try { _tray.Stop(); } catch { }
        Interlocked.MemoryBarrier();
    }
}
