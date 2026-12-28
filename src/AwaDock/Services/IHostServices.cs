using System;
using System.Collections.Generic;
using System.Text;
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

    // ---------------------------------------------------------------- 工作区文件
    Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct);
    Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct);

    // ---------------------------------------------------------------- 应用内更新
    bool SupportsAutoUpdate { get; }
    Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct);
    Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct);
    Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct);
    void ExitForRestart();
}

/// <summary>演示 / 浏览器宿主：不启动本地进程，离线演示数据开箱即用。</summary>
public sealed partial class DemoHostServices : IHostServices
{
    public DemoHostServices(string hostName = "Browser", string? defaultWorkspace = null)
    {
        HostName = hostName;
        DefaultWorkspace = defaultWorkspace ?? @"F:\gitlab\awa-dock";
    }

    /// <summary>是否注入离线演示会话与演示文件树；浏览器预览与无头测试默认启用，真实桌面宿主不会使用此类型。</summary>
    public bool SeedDemoData { get; set; } = true;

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

    // ---------------------------------------------------------------- 工作区文件（演示树）

    static readonly string[] DemoFilePaths =
    [
        "assets/demo.bin",
        "docs/design.md",
        "README.md",
        "src/Auth/TokenClient.cs",
        "src/Auth/TokenGuard.cs",
        "tests/Auth.Tests/TokenGuardConcurrencyTests.cs",
    ];

    static readonly byte[] DemoBinary =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x10, 0x00, 0x00, 0x00, 0x10,
        0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0xF3, 0xFF,
        0x61, 0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E,
        0x44, 0xAE, 0x42, 0x60, 0x82,
    ];

    const string DemoReadme = """
# AwaDock 演示工作区

AwaDock 是一个基于 **AwAUI** 的本地优先 AI Coding 工作台：多会话并排、浮窗吸附分屏，
并通过 ACP 直连本机 Agent CLI。

## 目录结构

- `src/Auth/`：登录态与 Token 刷新保护
- `tests/Auth.Tests/`：并发刷新回归测试
- `docs/design.md`：工作区文件面板设计说明

## 快速开始

```bash
dotnet build AwaDock.slnx
dotnet test AwaDock.slnx
```

## 当前状态

| 模块 | 状态 |
| --- | --- |
| 工作区文件浏览 | 演示可用 |
| Markdown 预览 | 演示可用 |
| 二进制 / 大文件保护 | 演示可用 |

> 浏览器端使用内置演示文件树；桌面端直接读取当前工作区的真实文件。
""";

    const string DemoDesign = """
# 工作区文件面板设计

## 目标

在不离开工作台的情况下浏览当前工作区的文件，并快速预览文本、Markdown 与代码。

## 交互

1. 右侧工具栏新增「文件」入口，打开工作区文件面板。
2. 顶部显示工作区名称与文件数量，支持按路径筛选与手动刷新。
3. 点击文件行后在下方预览：Markdown 渲染排版，其余文本以等宽字体展示。

## 安全与边界

- 仅允许工作区内相对路径，拒绝 `..` 穿越与绝对路径。
- 自动忽略 `.git`、`bin`、`obj`、`node_modules` 等目录。
- 单文件预览最多读取前 512 KB，超出时标记为截断。
- 包含 NUL 字节或不可打印控制字符的文件按二进制处理。
""";

    const string DemoTokenGuard = """
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Auth;

/// <summary>刷新令牌时的并发保护：同一时刻只允许一个刷新在途，其余调用复用结果。</summary>
public sealed class TokenGuard
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _token;

    public TokenGuard(string? initialToken = null) => _token = initialToken;

    public async Task<string> RefreshAsync(Func<CancellationToken, Task<string>> factory, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(_token)) return _token;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!string.IsNullOrEmpty(_token)) return _token;
            _token = await factory(ct).ConfigureAwait(false);
            return _token;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Invalidate() => _token = null;
}
""";

    const string DemoTokenClient = """
using System;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Auth;

public sealed class TokenClient
{
    private readonly HttpClient _http;
    private readonly TokenGuard _guard = new();

    public TokenClient(HttpClient http) => _http = http;

    public async Task<string> GetTokenAsync(string clientId, CancellationToken ct)
    {
        return await _guard.RefreshAsync(async token =>
        {
            var response = await _http.PostAsJsonAsync("/oauth/token", new { clientId, grantType = "refresh_token" }, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var payload = await response.Content.ReadFromJsonAsync<TokenPayload>(cancellationToken: token).ConfigureAwait(false);
            return payload?.AccessToken ?? throw new InvalidOperationException("token endpoint returned empty access_token");
        }, ct).ConfigureAwait(false);
    }

    private sealed record TokenPayload(string AccessToken, int ExpiresIn);
}
""";

    const string DemoConcurrencyTests = """
using System;
using System.Threading;
using System.Threading.Tasks;
using Auth;
using Xunit;

namespace Auth.Tests;

public sealed class TokenGuardConcurrencyTests
{
    [Fact]
    public async Task ConcurrentRefresh_CallsFactoryOnce()
    {
        var guard = new TokenGuard();
        int calls = 0;

        Task<string> Call(CancellationToken ct) => guard.RefreshAsync(async token =>
        {
            Interlocked.Increment(ref calls);
            await Task.Delay(40, token);
            return "token-abc";
        }, ct);

        var results = await Task.WhenAll(Enumerable.Range(0, 16).Select(i => Call(CancellationToken.None)));

        Assert.Equal(1, calls);
        Assert.All(results, r => Assert.Equal("token-abc", r));
    }
}
""";

    static string DemoBytesPathMatch(string path)
    {
        foreach (string p in DemoFilePaths)
            if (string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) return p;
        return string.Empty;
    }

    static byte[] DemoBytes(string path) => path switch
    {
        "README.md" => Encoding.UTF8.GetBytes(DemoReadme),
        "docs/design.md" => Encoding.UTF8.GetBytes(DemoDesign),
        "src/Auth/TokenGuard.cs" => Encoding.UTF8.GetBytes(DemoTokenGuard),
        "src/Auth/TokenClient.cs" => Encoding.UTF8.GetBytes(DemoTokenClient),
        "tests/Auth.Tests/TokenGuardConcurrencyTests.cs" => Encoding.UTF8.GetBytes(DemoConcurrencyTests),
        "assets/demo.bin" => DemoBinary,
        _ => Array.Empty<byte>(),
    };

    static string DemoName(string path)
    {
        int i = path.LastIndexOf('/');
        return i >= 0 && i < path.Length - 1 ? path[(i + 1)..] : path;
    }

    public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var paths = DemoAllPaths();
        var list = new List<WorkspaceFileEntry>(paths.Count);
        foreach (string path in paths)
        {
            long size = DemoBytesFor(path).Length;
            list.Add(new WorkspaceFileEntry(path, DemoName(path), false, size, WorkspaceFiles.LanguageFor(path)));
        }
        list.Sort((a, b) =>
        {
            int c = string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : string.CompareOrdinal(a.RelativePath, b.RelativePath);
        });
        return Task.FromResult<IReadOnlyList<WorkspaceFileEntry>>(list);
    }

    public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string root = string.IsNullOrWhiteSpace(workspace) ? DefaultWorkspace : workspace;
        string display = WorkspaceFiles.ToDisplayPath(relativePath);
        string language = WorkspaceFiles.LanguageFor(display);
        if (WorkspaceFiles.NormalizeWorkspacePath(root, relativePath) is null)
            return Task.FromResult(new WorkspaceFileContent(display, string.Empty, language, 0, false, false, "无效的文件路径"));
        string key = DemoBytesPathMatch(display);
        if (key.Length > 0 && _demoRemovedBasePaths.Contains(key)) key = string.Empty;
        if (key.Length == 0)
        {
            string extraKey = CanonicalDemoExtraPath(display);
            if (TryGetDemoOverride(extraKey, out byte[] overridden))
                return Task.FromResult(WorkspaceFiles.CreateContent(extraKey, overridden));
            return Task.FromResult(new WorkspaceFileContent(display, string.Empty, language, 0, false, false, "未找到文件：" + display));
        }
        return Task.FromResult(WorkspaceFiles.CreateContent(key, DemoBytesFor(key)));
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
