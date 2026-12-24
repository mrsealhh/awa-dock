using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AwaDock.Services;

/// <summary>
/// 演示 / 浏览器宿主通知能力：不调用系统 API，只把通知记录在内存列表里，
/// 供无头测试断言与浏览器演示查看（真实通知仅在桌面端发送）。
/// </summary>
public sealed partial class DemoHostServices : INotificationHost
{
    readonly object _notificationGate = new();
    readonly List<(string Title, string Body)> _notifications = new();

    public bool SupportsNotifications => true;

    /// <summary>已记录的通知（按调用顺序）。</summary>
    public IReadOnlyList<(string Title, string Body)> Notifications
    {
        get
        {
            lock (_notificationGate) return _notifications.ToArray();
        }
    }

    public int NotificationCount
    {
        get
        {
            lock (_notificationGate) return _notifications.Count;
        }
    }

    public void ClearNotifications()
    {
        lock (_notificationGate) _notifications.Clear();
    }

    public Task<NotificationResult> NotifyAsync(string title, string body, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
            return Task.FromResult(new NotificationResult(false, "通知已取消"));
        lock (_notificationGate)
        {
            if (_notifications.Count >= 200) _notifications.RemoveAt(0);
            _notifications.Add((title ?? string.Empty, body ?? string.Empty));
        }
        return Task.FromResult(new NotificationResult(true, "演示通知已记录"));
    }
}
