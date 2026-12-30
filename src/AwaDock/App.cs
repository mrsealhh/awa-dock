using System;
using AwAUI;
using AwAUI.Platform;
using AwAUI.Shadcn;
using AwAUI.UI;
using AwaDock.Pages;
using AwaDock.Services;

namespace AwaDock;

/// <summary>应用入口：Desktop / Browser 共用同一个 Application 与 MainPage。</summary>
public sealed class App : Application
{
    public string PlatformLabel { get; }
    public IHostServices Host { get; }
    public string[] StartArgs { get; set; } = [];

    public App(string platformLabel, IHostServices host)
    {
        PlatformLabel = platformLabel;
        Host = host;
    }

    public override void Initialize()
    {
        ShadcnTheme.Register();
    }

    protected override Node CreateMainView() => new MainPage
    {
        PlatformLabel = PlatformLabel,
        Host = Host,
        StartArgs = StartArgs,
    };

    public override void OnExit(int exitCode)
    {
        // 退出前释放桌面宿主资源（含托盘图标移除与 STA 托盘线程退出）。
        try { (Host as IDisposable)?.Dispose(); } catch { }
        base.OnExit(exitCode);
    }

    protected override void ConfigureMainWindow(WindowOptions options)
    {
        options.Title = "AwaDock：AI Coding Agent 工作台";
        int width = 1400, height = 840;
        for (int i = 0; i < StartArgs.Length; i++)
        {
            if (StartArgs[i] == "--size" && i + 1 < StartArgs.Length)
            {
                var parts = StartArgs[i + 1].ToLowerInvariant().Split('x');
                if (parts.Length == 2 && int.TryParse(parts[0], out int w) && int.TryParse(parts[1], out int h) && w >= 1000 && h >= 640)
                {
                    width = w;
                    height = h;
                }
            }
        }
        options.Size = new Size(width, height);
        // v3.0：去掉系统标题栏，使用自绘单层窗口 chrome；材质 / 置顶 / 停靠偏好由 WindowShellController 恢复。
        options.Decorations = WindowDecorations.None;
        options.Resizable = true;
        options.MinWidth = 900;
        options.MinHeight = 560;
        options.Backdrop = WindowBackdrop.Mica;
        options.CornerPreference = WindowCornerPreference.Round;
        options.BackdropCornerRadius = 10;
        options.Theme = WindowTheme.System;
        try { options.Icon = AppIconAssets.TryCreateBitmap(); } catch { }
        // 小字号中文使用 ClearType / 平台最佳抗锯齿，避免默认灰度抗锯齿发虚。
        options.TextAntialiasing = TextAntialiasingMode.Auto;
    }
}
