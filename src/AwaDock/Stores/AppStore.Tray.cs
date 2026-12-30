using System;
using AwaDock.Services;
using AwAUI.Platform;
using AwAUI.Threading;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>
/// v3.0 托盘接入：Store 持有托盘协调器生命周期，MainPage 在宿主平台就绪后挂接；
/// 测试可直接注入 fake ITrayHost / ITrayPanelHost。非 Windows / 无托盘服务时安全 no-op。
/// </summary>
public sealed partial class AppStore
{
    TrayIntegrationController? _trayController;

    public bool HasTrayHost => _trayController is not null && !_trayController.IsDisposed;

    /// <summary>桌面宿主接入入口：若宿主实现了 ITrayHostProvider 则启动系统托盘并挂接快捷面板。</summary>
    public void AttachTray(PlatformServices? platform, IHostServices host)
    {
        if (_disposed || host is not ITrayHostProvider provider) return;
        ITrayHost? tray = null;
        try { tray = provider.TrayHost; } catch { tray = null; }
        if (tray is null || !tray.IsSupported) return;
        var app = Application.Current;
        ITrayPanelHost panel = app is not null
            ? new AwAuiTrayPanelHost(platform ?? app.Platform)
            : NullTrayPanelHost.Instance;
        IDispatcher? dispatcher = null;
        try { dispatcher = platform?.Backend?.Dispatcher; } catch { }
        Action shutdown = () =>
        {
            try
            {
                var lifetime = Application.Current?.Lifetime;
                if (lifetime is not null) lifetime.Shutdown(0);
                else CloseMainWindow();
            }
            catch
            {
                try { CloseMainWindow(); } catch { }
            }
        };
        AttachTrayHost(tray, panel, dispatcher, shutdown);
    }

    /// <summary>测试 / 高级注入入口：直接挂接给定托盘与面板宿主（默认同步线程、无 Application 关闭回调）。</summary>
    public void AttachTrayHost(
        ITrayHost tray,
        ITrayPanelHost? panel = null,
        IDispatcher? dispatcher = null,
        Action? shutdown = null)
    {
        if (_disposed || tray is null || !tray.IsSupported) return;
        DetachTray();
        _trayController = new TrayIntegrationController(this, tray, panel, dispatcher, shutdown);
    }

    public void DetachTray()
    {
        var controller = _trayController;
        _trayController = null;
        if (controller is null) return;
        try { controller.Dispose(); } catch { }
    }

    public void RefreshTrayTooltip()
    {
        try { _trayController?.RefreshTooltip(); } catch { }
    }
}
