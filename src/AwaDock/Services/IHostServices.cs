using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwAUI.Platform;

namespace AwaDock.Services;

/// <summary>ACP Agent 在 session/request_permission 中提供的单个授权选项。</summary>
public sealed record AgentPermissionOption(string OptionId, string Name, string Kind);

/// <summary>一次 Agent 权限申请：标题、工具类型、详情摘要与可选项。</summary>
public sealed record AgentPermissionRequest(string Title, string Kind, string Detail, IReadOnlyList<AgentPermissionOption> Options);

/// <summary>用户的授权决定；Cancelled 为 true 或 OptionId 为空表示拒绝 / 取消。</summary>
public sealed record AgentPermissionDecision(string? OptionId, bool Cancelled = false);

/// <summary>切换 ACP 会话配置项（模型 / 思考强度 / 模式）的结果：成功时携带 Agent 返回的最新配置列表。</summary>
public sealed record AcpConfigChangeResult(bool Ok, IReadOnlyList<AcpConfigOption> ConfigOptions, string Message);

/// <summary>一次 Agent 调用请求：后端、提示词、工作区，以及用于续聊的外部会话 id。</summary>
public sealed record AgentRunRequest(
    string BackendId,
    string Prompt,
    string Workspace,
    string? ExternalSessionId,
    Func<AgentPermissionRequest, CancellationToken, Task<AgentPermissionDecision>>? PermissionHandler = null);

/// <summary>
/// 宿主能力抽象：桌面端实现真实的 CLI 进程调用（OpenCode / Claude Code / Codex）、
/// PowerShell 命令与文件夹选择；浏览器端与无头测试使用 <see cref="DemoHostServices"/>。
/// </summary>
public interface IHostServices
{
    string HostName { get; }
    bool CanRunProcesses { get; }
    string DefaultWorkspace { get; }
    IReadOnlyList<BackendInfo> DetectBackends();
    Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct);
    Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct);
    Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct);
    Task<string?> PickFolderAsync();
    Task OpenUrlAsync(string url);
    void AttachPlatform(PlatformServices platform);

    // ---------------------------------------------------------------- 应用内更新
    bool SupportsAutoUpdate { get; }
    Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct);
    Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct);
    Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct);
    void ExitForRestart();
}

/// <summary>演示 / 浏览器宿主：不启动本地进程，离线演示数据开箱即用。</summary>
public sealed class DemoHostServices : IHostServices
{
    public DemoHostServices(string hostName = "Browser", string? defaultWorkspace = null)
    {
        HostName = hostName;
        DefaultWorkspace = defaultWorkspace ?? @"F:\gitlab\awa-dock";
    }

    public string HostName { get; }
    public bool CanRunProcesses => false;
    public string DefaultWorkspace { get; }

    public IReadOnlyList<BackendInfo> DetectBackends() =>
    [
        new(AgentEventParser.BackendDemo, "Demo 离线脚本", "内置", "demo", "流式演示完整工作流，无需配置模型", true, "内置 v1", true),
        new(AgentEventParser.BackendOpenCode, "OpenCode", "本地 CLI", "opencode", "桌面端可用，opencode run --format json", false, "需桌面端"),
        new(AgentEventParser.BackendClaude, "Claude Code", "本地 CLI", "claude", "桌面端可用，claude -p stream-json", false, "需桌面端"),
        new(AgentEventParser.BackendCodex, "Codex", "本地 CLI", "codex", "桌面端可用，codex exec --json", false, "需桌面端"),
    ];

    public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct) =>
        throw new InvalidOperationException("演示会话不需要启动本地进程");

    public const string AcpConfigUnsupportedMessage = "浏览器端不支持调整 ACP 会话配置，请使用桌面端";

    public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) =>
        Task.FromResult(new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), AcpConfigUnsupportedMessage));

    public Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct)
    {
        string cmd = (command ?? string.Empty).Trim();
        var lines = new List<string>();
        if (cmd.StartsWith("dotnet --version", StringComparison.OrdinalIgnoreCase)) lines.Add("10.0.402");
        else if (cmd.StartsWith("git status", StringComparison.OrdinalIgnoreCase))
        {
            lines.Add("On branch feat/workbench");
            lines.Add("Changes not staged for commit:");
            lines.Add("  modified:   src/Auth/TokenGuard.cs");
            lines.Add("  modified:   src/Auth/TokenClient.cs");
            lines.Add("Untracked files:");
            lines.Add("  tests/Auth.Tests/TokenGuardConcurrencyTests.cs");
        }
        else
        {
            lines.Add($"[AwaDock 演示环境] 当前是 {(HostName == "Browser" ? "浏览器（WASM）" : "演示")} 宿主，不会在真实机器上执行命令。");
            lines.Add($"$ {cmd}");
            lines.Add("桌面端（NativeAOT 单文件）会通过 PowerShell 在本机工作区执行，并把输出实时回流到这里。");
        }
        foreach (var l in lines) onLine?.Invoke(l);
        return Task.FromResult(string.Join("\n", lines));
    }

    public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);

    public Task OpenUrlAsync(string url) => Task.CompletedTask;

    public void AttachPlatform(PlatformServices platform)
    {
    }

    // 浏览器 / 演示宿主不支持进程内下载替换更新，统一提示前往 GitHub Releases。
    public const string AutoUpdateUnsupportedMessage = "浏览器端不支持应用内更新，请前往 GitHub Releases 下载";

    public bool SupportsAutoUpdate => false;

    public Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct) =>
        Task.FromResult(new UpdateCheckResult(false, false, null, AutoUpdateUnsupportedMessage));

    public Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct) =>
        Task.FromResult(new UpdateDownloadResult(false, string.Empty, string.Empty, AutoUpdateUnsupportedMessage));

    public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) =>
        Task.FromResult(false);

    public void ExitForRestart()
    {
    }
}
