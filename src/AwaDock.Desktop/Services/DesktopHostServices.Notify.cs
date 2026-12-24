using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Services;

namespace AwaDock.Desktop.Services;

/// <summary>
/// 桌面端系统通知：Windows 下通过 PowerShell + WinForms NotifyIcon 显示气泡提示。
/// 标题/正文通过环境变量传入，避免命令行注入；任何异常都转为失败结果，不向调用方抛出。
/// </summary>
public sealed partial class DesktopHostServices : INotificationHost
{
    public const string UnsupportedPlatformMessage = "桌面通知仅支持 Windows";
    public const string TimeoutMessage = "桌面通知超时";
    public const string CancelledMessage = "桌面通知已取消";

    const int TimeoutMs = 4000;

    // 使用环境变量传递标题与正文；脚本自身不拼接任何用户输入。
    const string NotifyScript = """
        $ErrorActionPreference = 'Stop'
        Add-Type -AssemblyName System.Windows.Forms
        Add-Type -AssemblyName System.Drawing
        $title = [string]$env:AWADOCK_NOTIFY_TITLE
        $body = [string]$env:AWADOCK_NOTIFY_BODY
        $ni = New-Object System.Windows.Forms.NotifyIcon
        try {
            $ni.Icon = [System.Drawing.SystemIcons]::Information
            $ni.BalloonTipIcon = [System.Windows.Forms.ToolTipIcon]::Info
            $ni.BalloonTipTitle = $title
            $ni.BalloonTipText = $body
            $ni.Visible = $true
            $ni.ShowBalloonTip(2200)
            Start-Sleep -Milliseconds 2300
        } finally {
            try { $ni.Visible = $false } catch { }
            try { $ni.Dispose() } catch { }
        }
        """;

    public bool SupportsNotifications => OperatingSystem.IsWindows();

    public async Task<NotificationResult> NotifyAsync(string title, string body, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
            return new NotificationResult(false, UnsupportedPlatformMessage);
        if (ct.IsCancellationRequested)
            return new NotificationResult(false, CancelledMessage);

        string safeTitle = ClipNotify(string.IsNullOrWhiteSpace(title) ? "AwaDock" : title, 80);
        string safeBody = ClipNotify(body, 240);
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-STA");
            psi.ArgumentList.Add("-WindowStyle");
            psi.ArgumentList.Add("Hidden");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add(NotifyScript);
            psi.Environment["AWADOCK_NOTIFY_TITLE"] = safeTitle;
            psi.Environment["AWADOCK_NOTIFY_BODY"] = safeBody;

            using var process = new Process { StartInfo = psi };
            if (!process.Start())
                return new NotificationResult(false, "桌面通知失败：无法启动 PowerShell");
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeoutMs);
            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                TryKill(process);
                return new NotificationResult(false, ct.IsCancellationRequested ? CancelledMessage : TimeoutMessage);
            }
            if (process.ExitCode == 0)
                return new NotificationResult(true, string.Empty);
            string err = string.Empty;
            try { err = (await process.StandardError.ReadToEndAsync().ConfigureAwait(false)).Trim(); } catch { }
            if (err.Length > 200) err = err[..200];
            return new NotificationResult(false, err.Length > 0 ? "桌面通知失败：" + err : "桌面通知失败（退出码 " + process.ExitCode + "）");
        }
        catch (Exception ex)
        {
            string msg = string.IsNullOrWhiteSpace(ex.Message) ? "未知错误" : ex.Message;
            if (msg.Length > 160) msg = msg[..160];
            return new NotificationResult(false, "桌面通知失败：" + msg);
        }
    }

    static string ClipNotify(string? text, int max)
    {
        string s = (text ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Trim();
        while (s.Contains("  ")) s = s.Replace("  ", " ");
        if (s.Length <= max) return s;
        return s[..(max - 1)] + "…";
    }

    static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch
        {
            // 尽力终止，忽略退出竞态
        }
    }
}
