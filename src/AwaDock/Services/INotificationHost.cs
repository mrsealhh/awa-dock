using System.Threading;
using System.Threading.Tasks;

namespace AwaDock.Services;

/// <summary>一次系统通知的发送结果。</summary>
public sealed record NotificationResult(bool Ok, string Message = "");

/// <summary>
/// 可选宿主能力：系统桌面通知。未实现该接口的宿主视为不支持通知，
/// 诊断日志中心仍会记录“通知已跳过”。
/// </summary>
public interface INotificationHost
{
    bool SupportsNotifications { get; }
    Task<NotificationResult> NotifyAsync(string title, string body, CancellationToken ct);
}
