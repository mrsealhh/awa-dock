using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Pages;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.Platform;
using AwAUI.UI;
using Xunit;

namespace AwaDock.Tests;

public sealed class McpProbeTests
{
    sealed class ProbeFakeHost : IHostServices, IExtensionsHost, IMcpProbeHost
    {
        readonly DemoHostServices _inner = new("FakeMcpProbe", @"C:\fake\workspace");
        readonly object _probeLock = new();

        public List<McpServer> McpServers { get; } = new();
        public List<ExtensionSkill> Skills { get; } = new();
        public List<ExtensionPlugin> Plugins { get; } = new();

        public int LoadCalls;
        public int SaveCalls;
        public int ProbeCalls;
        public int MaxConcurrentProbes;
        public List<string> ProbeOrder { get; } = new();
        public Func<McpServer, CancellationToken, Task<McpProbeResult>>? ProbeHandler;
        public int ResourceReadCalls;
        public int PromptGetCalls;
        public string? LastResourceUri;
        public string? LastPromptName;
        public Dictionary<string, string>? LastPromptArguments;
        public Func<McpServer, string, CancellationToken, Task<McpResourceReadResult>>? ReadResourceHandler;
        public Func<McpServer, string, IReadOnlyDictionary<string, string>?, CancellationToken, Task<McpPromptResult>>? GetPromptHandler;

        public void AddServer(McpServer server) => McpServers.Add(server);

        public void ObserveConcurrency(int current)
        {
            if (current > MaxConcurrentProbes) MaxConcurrentProbes = current;
        }

        public string HostName => _inner.HostName;
        public bool CanRunProcesses => _inner.CanRunProcesses;
        public string DefaultWorkspace => _inner.DefaultWorkspace;
        public IReadOnlyList<BackendInfo> DetectBackends() => _inner.DetectBackends();
        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct) => _inner.RunAgentAsync(request, onEvent, ct);
        public Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct) => _inner.RunShellAsync(command, cwd, onLine, ct);
        public Task<string?> PickFolderAsync() => _inner.PickFolderAsync();
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void AttachPlatform(PlatformServices platform) { }
        public bool SupportsAutoUpdate => false;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct) => _inner.CheckForUpdatesAsync(currentVersion, ct);
        public Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct) => _inner.DownloadUpdateAsync(release, onProgress, ct);
        public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) => _inner.ApplyUpdateAndRestartAsync(downloadedExePath, ct);
        public void ExitForRestart() { }
        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) =>
            Task.FromResult(new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "unsupported"));
        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) => _inner.ListWorkspaceFilesAsync(workspace, ct);
        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) => _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);

        ExtensionsSnapshot Snapshot(string workspace) =>
            new(
                ExtensionsCatalog.ConfigPathFor(string.IsNullOrWhiteSpace(workspace) ? DefaultWorkspace : workspace),
                true,
                McpServers.Select(s => s with { Command = s.Command.ToList(), Environment = s.Environment.ToList(), Headers = s.Headers.ToList() }).ToList(),
                Skills.ToList(),
                Plugins.ToList(),
                string.Empty);

        public Task<ExtensionsSnapshot> LoadExtensionsAsync(string workspace, CancellationToken ct)
        {
            Interlocked.Increment(ref LoadCalls);
            return Task.FromResult(Snapshot(workspace));
        }

        public Task<ExtensionsMutationResult> SaveExtensionsAsync(string workspace, ExtensionsConfigMutation mutation, CancellationToken ct)
        {
            Interlocked.Increment(ref SaveCalls);
            string error = Apply(mutation, out string message);
            var snap = Snapshot(workspace);
            return Task.FromResult(error.Length == 0
                ? new ExtensionsMutationResult(true, snap, string.Empty, message)
                : new ExtensionsMutationResult(false, snap, error, string.Empty));
        }

        string Apply(ExtensionsConfigMutation mutation, out string message)
        {
            message = string.Empty;
            switch (mutation.Kind)
            {
                case ExtensionsMutationKind.AddMcp:
                {
                    string validation = ExtensionsCatalog.ValidateDraft(mutation.Draft);
                    if (validation.Length > 0) return validation;
                    var d = mutation.Draft!;
                    string transport = d.Transport.Trim().ToLowerInvariant();
                    string name = d.Name.Trim();
                    var server = new McpServer(
                        name,
                        transport,
                        transport == "local" ? d.Command.ToList() : new List<string>(),
                        transport == "local" && d.Environment is not null ? d.Environment.ToList() : new List<KeyValuePair<string, string>>(),
                        transport == "remote" ? d.Url.Trim() : string.Empty,
                        transport == "remote" && d.Headers is not null ? d.Headers.ToList() : new List<KeyValuePair<string, string>>(),
                        d.Enabled,
                        "opencode.json");
                    int idx = McpServers.FindIndex(s => string.Equals(s.Name, name, StringComparison.Ordinal));
                    if (idx >= 0) McpServers[idx] = server;
                    else McpServers.Add(server);
                    message = "已保存 MCP 服务器：" + name;
                    return string.Empty;
                }
                case ExtensionsMutationKind.ToggleMcp:
                {
                    int idx = McpServers.FindIndex(s => string.Equals(s.Name, mutation.Name, StringComparison.Ordinal));
                    if (idx < 0) return "未找到 MCP 服务器：" + mutation.Name;
                    McpServers[idx] = McpServers[idx] with { Enabled = mutation.Enabled };
                    message = (mutation.Enabled ? "已启用" : "已禁用") + " MCP：" + mutation.Name;
                    return string.Empty;
                }
                case ExtensionsMutationKind.RemoveMcp:
                {
                    int idx = McpServers.FindIndex(s => string.Equals(s.Name, mutation.Name, StringComparison.Ordinal));
                    if (idx < 0) return "未找到 MCP 服务器：" + mutation.Name;
                    McpServers.RemoveAt(idx);
                    message = "已移除 MCP：" + mutation.Name;
                    return string.Empty;
                }
                case ExtensionsMutationKind.AddPlugin:
                {
                    string validation = ExtensionsCatalog.ValidatePluginName(mutation.Name);
                    if (validation.Length > 0) return validation;
                    string name = mutation.Name.Trim();
                    int idx = Plugins.FindIndex(p => string.Equals(p.Name, name, StringComparison.Ordinal));
                    if (idx >= 0) Plugins[idx] = Plugins[idx] with { Enabled = true };
                    else Plugins.Add(new ExtensionPlugin(name, "opencode.json", true));
                    message = "已添加插件：" + name;
                    return string.Empty;
                }
                case ExtensionsMutationKind.TogglePlugin:
                {
                    int idx = Plugins.FindIndex(p => string.Equals(p.Name, mutation.Name, StringComparison.Ordinal));
                    if (idx < 0) return "未找到插件：" + mutation.Name;
                    Plugins[idx] = Plugins[idx] with { Enabled = mutation.Enabled };
                    message = (mutation.Enabled ? "已启用" : "已禁用") + " 插件：" + mutation.Name;
                    return string.Empty;
                }
                case ExtensionsMutationKind.RemovePlugin:
                {
                    int idx = Plugins.FindIndex(p => string.Equals(p.Name, mutation.Name, StringComparison.Ordinal));
                    if (idx < 0) return "未找到插件：" + mutation.Name;
                    Plugins.RemoveAt(idx);
                    message = "已移除插件：" + mutation.Name;
                    return string.Empty;
                }
                default:
                    return "未知的配置变更";
            }
        }

        public async Task<McpProbeResult> ProbeMcpAsync(McpServer server, CancellationToken ct)
        {
            Interlocked.Increment(ref ProbeCalls);
            lock (_probeLock) ProbeOrder.Add(server.Name);
            if (ProbeHandler is not null) return await ProbeHandler(server, ct).ConfigureAwait(false);
            return McpProtocol.CreateSuccess(server.Name, server.Transport, McpProtocol.ProtocolVersion, server.Name, "fake-1.0",
                [new McpToolInfo("echo", "回显输入")], 1, 0, 10, DateTimeOffset.Now);
        }

        public async Task<McpResourceReadResult> ReadMcpResourceAsync(McpServer server, string uri, CancellationToken ct)
        {
            Interlocked.Increment(ref ResourceReadCalls);
            LastResourceUri = uri;
            if (ReadResourceHandler is not null) return await ReadResourceHandler(server, uri, ct).ConfigureAwait(false);
            string text = "fake content for " + uri;
            return new McpResourceReadResult(
                [new McpResourceContent(uri, "text/plain", text, false, false, Encoding.UTF8.GetByteCount(text))], string.Empty);
        }

        public async Task<McpPromptResult> GetMcpPromptAsync(McpServer server, string promptName, IReadOnlyDictionary<string, string>? arguments, CancellationToken ct)
        {
            Interlocked.Increment(ref PromptGetCalls);
            LastPromptName = promptName;
            LastPromptArguments = arguments is null ? null : new Dictionary<string, string>(arguments);
            if (GetPromptHandler is not null) return await GetPromptHandler(server, promptName, arguments, ct).ConfigureAwait(false);
            return new McpPromptResult("fake prompt", [new McpPromptMessage("user", "hello " + promptName)], false, string.Empty);
        }
    }

    sealed class ExtensionsOnlyHost : IHostServices, IExtensionsHost
    {
        readonly DemoHostServices _inner = new("FakeExtensionsOnly", @"C:\fake\workspace");

        public string HostName => _inner.HostName;
        public bool CanRunProcesses => _inner.CanRunProcesses;
        public string DefaultWorkspace => _inner.DefaultWorkspace;
        public IReadOnlyList<BackendInfo> DetectBackends() => _inner.DetectBackends();
        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct) => _inner.RunAgentAsync(request, onEvent, ct);
        public Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct) => _inner.RunShellAsync(command, cwd, onLine, ct);
        public Task<string?> PickFolderAsync() => _inner.PickFolderAsync();
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void AttachPlatform(PlatformServices platform) { }
        public bool SupportsAutoUpdate => false;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct) => _inner.CheckForUpdatesAsync(currentVersion, ct);
        public Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct) => _inner.DownloadUpdateAsync(release, onProgress, ct);
        public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) => _inner.ApplyUpdateAndRestartAsync(downloadedExePath, ct);
        public void ExitForRestart() { }
        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) =>
            Task.FromResult(new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "unsupported"));
        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) => _inner.ListWorkspaceFilesAsync(workspace, ct);
        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) => _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);

        public Task<ExtensionsSnapshot> LoadExtensionsAsync(string workspace, CancellationToken ct) =>
            Task.FromResult(new ExtensionsSnapshot(
                ExtensionsCatalog.ConfigPathFor(string.IsNullOrWhiteSpace(workspace) ? DefaultWorkspace : workspace),
                true,
                [new McpServer("local-only", "local", ["node", "only.js"], Array.Empty<KeyValuePair<string, string>>(), string.Empty, Array.Empty<KeyValuePair<string, string>>(), true, "opencode.json")],
                Array.Empty<ExtensionSkill>(),
                Array.Empty<ExtensionPlugin>(),
                string.Empty));

        public Task<ExtensionsMutationResult> SaveExtensionsAsync(string workspace, ExtensionsConfigMutation mutation, CancellationToken ct) =>
            Task.FromResult(new ExtensionsMutationResult(false, LoadExtensionsAsync(workspace, ct).Result, "fake save unsupported", string.Empty));
    }

    static (UIRoot Root, AppStore Store, MainView View) MountRaw(IHostServices host, string[]? args = null)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, host);
        if (args is not null) store.ApplyStartArgs(args);
        var root = new UIRoot();
        var view = new MainView { Store = store };
        root.Mount(view);
        Frames(root, 3);
        return (root, store, view);
    }

    static (UIRoot Root, AppStore Store, MainView View) MountReady(IHostServices host, string[]? args = null)
    {
        var mounted = MountRaw(host, args);
        WaitUntil(mounted.Root, () => !mounted.Store.ExtensionsLoading.Value);
        return mounted;
    }

    static void Frames(UIRoot root, int count = 3)
    {
        for (int i = 0; i < count; i++) root.RunFrame();
    }

    static void WaitUntil(UIRoot root, Func<bool> condition, int timeoutMs = 2500)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
        {
            Thread.Sleep(10);
            root.RunFrame();
        }
        Assert.True(condition(), "condition not met within timeout");
        Frames(root, 2);
    }

    static IEnumerable<Element> All(Element root)
    {
        foreach (var child in root.ElementChildren)
        {
            yield return child;
            foreach (var d in All(child)) yield return d;
        }
    }

    static List<Element> ByClass(UIRoot root, string cls) =>
        All(root.RootElement).Where(e => e.Classes.Contains(cls)).ToList();

    static List<Element> ByClass(Element root, string cls) =>
        All(root).Where(e => e.Classes.Contains(cls)).ToList();

    static Element One(UIRoot root, string cls) => Assert.Single(ByClass(root, cls));

    static Element RowWith(UIRoot root, string rowCls, string text) =>
        ByClass(root, rowCls).First(r => TreeText(r).Contains(text, StringComparison.Ordinal));

    static string TreeText(Element root)
    {
        var sb = new StringBuilder();
        void Walk(Element e)
        {
            if (e.IsTextNode || e.ElementChildren.Count == 0) sb.AppendLine(e.TextContent);
            foreach (var c in e.ElementChildren) Walk(c);
        }
        Walk(root);
        return sb.ToString();
    }

    static string TreeText(UIRoot root) => TreeText(root.RootElement);

    static bool Click(UIRoot root, Element el)
    {
        bool ok = root.Input.DispatchClick(el);
        Frames(root, 3);
        return ok;
    }

    static McpServer Server(string name, string transport = "local", bool enabled = true, string url = "https://example.com/mcp") =>
        transport == "remote"
            ? new McpServer(name, "remote", Array.Empty<string>(), Array.Empty<KeyValuePair<string, string>>(), url, Array.Empty<KeyValuePair<string, string>>(), enabled, "opencode.json")
            : new McpServer(name, "local", ["node", name + ".js"], Array.Empty<KeyValuePair<string, string>>(), string.Empty, Array.Empty<KeyValuePair<string, string>>(), enabled, "opencode.json");

    [Fact]
    public void ProbeButton_ProbesSingleServer_ShowsStatusToolsAndExpand()
    {
        var host = new ProbeFakeHost();
        host.AddServer(Server("local-one", "local"));
        host.AddServer(Server("remote-one", "remote"));
        host.AddServer(Server("disabled-one", "local", enabled: false));
        host.ProbeHandler = (server, ct) => Task.FromResult(server.Name == "local-one"
            ? McpProtocol.CreateSuccess(server.Name, server.Transport, McpProtocol.ProtocolVersion, "local-demo", "1.0",
                [new McpToolInfo("read_file", "读取文件内容"), new McpToolInfo("search_files", "按名称搜索文件")], 2, 0, 42, DateTimeOffset.Now)
            : McpProtocol.CreateSuccess(server.Name, server.Transport, McpProtocol.ProtocolVersion, "remote-demo", "2.0",
                [new McpToolInfo("remote_ping", "远程连通性检查")], 1, 0, 18, DateTimeOffset.Now));

        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        Assert.True(store.CanProbeMcp);
        var allBtn = One(root, "mcp-probe-all");
        Assert.Contains("探测全部", TreeText(allBtn));
        Assert.Equal(3, ByClass(root, "extensions-mcp-row").Count);
        Assert.Equal(3, ByClass(root, "mcp-probe-btn").Count);
        Assert.Empty(ByClass(root, "mcp-tools"));
        Assert.Empty(ByClass(root, "mcp-tools-toggle"));
        Assert.Empty(ByClass(root, "mcp-probe-error"));

        var localRow = RowWith(root, "extensions-mcp-row", "local-one");
        var idleStatus = ByClass(localRow, "mcp-probe-status").Single();
        Assert.Contains("is-idle", idleStatus.Classes);
        Assert.Contains("未探测", TreeText(idleStatus));

        Assert.True(Click(root, ByClass(localRow, "mcp-probe-btn").Single()));
        WaitUntil(root, () => host.ProbeCalls == 1 && store.CurrentMcpProbe("local-one") is not null && store.McpProbeBusy.Value.Length == 0);

        localRow = RowWith(root, "extensions-mcp-row", "local-one");
        var status = ByClass(localRow, "mcp-probe-status").Single();
        Assert.Contains("is-ok", status.Classes);
        Assert.Contains("正常", TreeText(status));
        Assert.Contains("2", TreeText(status));
        Assert.Contains("工具", TreeText(status));
        var meta = ByClass(localRow, "mcp-probe-meta").Single();
        Assert.Contains("耗时 42 ms", TreeText(meta));
        Assert.Contains("协议 2024-11-05", TreeText(meta));
        Assert.Contains("local-demo 1.0", TreeText(meta));
        Assert.Single(ByClass(localRow, "mcp-tools-toggle"));
        Assert.Empty(ByClass(localRow, "mcp-tools"));
        Assert.Empty(ByClass(localRow, "mcp-probe-error"));
        Assert.Contains("local-one", store.Toast.Value);
        Assert.Contains("探测正常", store.Toast.Value);
        Assert.Contains("2", store.Toast.Value);
        Assert.Contains("重新探测", TreeText(ByClass(localRow, "mcp-probe-btn").Single()));

        // 其他服务器保持未探测
        var remoteRow = RowWith(root, "extensions-mcp-row", "remote-one");
        Assert.Contains("is-idle", ByClass(remoteRow, "mcp-probe-status").Single().Classes);
        Assert.Contains("未探测", TreeText(ByClass(remoteRow, "mcp-probe-status").Single()));

        // 展开工具列表：名称 + 描述
        Assert.True(Click(root, ByClass(localRow, "mcp-tools-toggle").Single()));
        localRow = RowWith(root, "extensions-mcp-row", "local-one");
        Assert.Single(ByClass(localRow, "mcp-tools"));
        var toolRows = ByClass(localRow, "mcp-tool-row");
        Assert.Equal(2, toolRows.Count);
        Assert.Contains("read_file", TreeText(toolRows[0]));
        Assert.Contains("读取文件内容", TreeText(toolRows[0]));
        Assert.Contains("search_files", TreeText(toolRows[1]));
        Assert.Contains("按名称搜索文件", TreeText(toolRows[1]));
        Assert.Contains("收起工具", TreeText(ByClass(localRow, "mcp-tools-toggle").Single()));
        Assert.Contains("is-open", ByClass(localRow, "mcp-tools-toggle").Single().Classes);

        // 再次点击收起
        Assert.True(Click(root, ByClass(localRow, "mcp-tools-toggle").Single()));
        Assert.Empty(ByClass(root, "mcp-tools"));

        // 探测第二台远程服务器
        remoteRow = RowWith(root, "extensions-mcp-row", "remote-one");
        Assert.True(Click(root, ByClass(remoteRow, "mcp-probe-btn").Single()));
        WaitUntil(root, () => host.ProbeCalls == 2 && store.CurrentMcpProbe("remote-one") is not null && store.McpProbeBusy.Value.Length == 0);
        remoteRow = RowWith(root, "extensions-mcp-row", "remote-one");
        Assert.Contains("正常 · 1 工具", TreeText(ByClass(remoteRow, "mcp-probe-status").Single()));
        Assert.Contains("remote-demo 2.0", TreeText(ByClass(remoteRow, "mcp-probe-meta").Single()));

        // 已禁用服务器：显示已禁用 / is-disabled；点击探测不调用宿主
        var disabledRow = RowWith(root, "extensions-mcp-row", "disabled-one");
        Assert.Contains("is-disabled", disabledRow.Classes);
        var disabledStatus = ByClass(disabledRow, "mcp-probe-status").Single();
        Assert.Contains("is-disabled", disabledStatus.Classes);
        Assert.Contains("已禁用", TreeText(disabledStatus));
        Assert.True(Click(root, ByClass(disabledRow, "mcp-probe-btn").Single()));
        Frames(root, 3);
        Assert.Equal(2, host.ProbeCalls);
        disabledRow = RowWith(root, "extensions-mcp-row", "disabled-one");
        Assert.Contains("is-disabled", ByClass(disabledRow, "mcp-probe-status").Single().Classes);
        Assert.Contains("已禁用", TreeText(ByClass(disabledRow, "mcp-probe-status").Single()));
        Assert.Equal(McpProbeStatus.Disabled, store.CurrentMcpProbe("disabled-one")!.Status);
        Assert.Empty(ByClass(disabledRow, "mcp-probe-error"));
        Assert.Empty(ByClass(disabledRow, "mcp-probe-meta"));
    }

    [Fact]
    public void ProbeError_ShowsMessageAndRetry_ThenTimeoutRenders()
    {
        var host = new ProbeFakeHost();
        host.AddServer(Server("fail-one", "local"));
        host.AddServer(Server("timeout-one", "remote"));
        int failAttempts = 0;
        host.ProbeHandler = (server, ct) =>
        {
            if (server.Name == "timeout-one")
                return Task.FromResult(McpProtocol.TimeoutResult(server.Name, server.Transport, 6000, DateTimeOffset.Now));
            int attempt = Interlocked.Increment(ref failAttempts);
            if (attempt == 1)
                return Task.FromResult(McpProtocol.CreateFailure(server.Name, server.Transport, McpProbeStatus.Error, "连接被拒绝：ECONNREFUSED", 120, DateTimeOffset.Now));
            return Task.FromResult(McpProtocol.CreateSuccess(server.Name, server.Transport, McpProtocol.ProtocolVersion, "fail-demo", "1.0",
                [new McpToolInfo("recovered_tool", "重试成功后的工具")], 1, 0, 25, DateTimeOffset.Now));
        };

        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        var failRow = RowWith(root, "extensions-mcp-row", "fail-one");
        Assert.True(Click(root, ByClass(failRow, "mcp-probe-btn").Single()));
        WaitUntil(root, () => host.ProbeCalls == 1 && store.CurrentMcpProbe("fail-one") is not null && store.McpProbeBusy.Value.Length == 0);

        failRow = RowWith(root, "extensions-mcp-row", "fail-one");
        var status = ByClass(failRow, "mcp-probe-status").Single();
        Assert.Contains("is-error", status.Classes);
        Assert.Contains("失败", TreeText(status));
        var err = ByClass(failRow, "mcp-probe-error").Single();
        Assert.Contains("连接被拒绝：ECONNREFUSED", TreeText(err));
        Assert.Contains("耗时 120 ms", TreeText(ByClass(failRow, "mcp-probe-meta").Single()));
        var retryBtn = ByClass(failRow, "mcp-probe-btn").Single();
        Assert.Contains("mcp-probe-retry", retryBtn.Classes);
        Assert.Contains("重试", TreeText(retryBtn));
        Assert.Empty(ByClass(failRow, "mcp-tools-toggle"));
        Assert.Contains("fail-one", store.Toast.Value);
        Assert.Contains("探测失败", store.Toast.Value);
        Assert.Contains("连接被拒绝", TreeText(root));

        // 超时服务器：is-timeout 徽标 + 错误说明 + 重试按钮
        var timeoutRow = RowWith(root, "extensions-mcp-row", "timeout-one");
        Assert.True(Click(root, ByClass(timeoutRow, "mcp-probe-btn").Single()));
        WaitUntil(root, () => host.ProbeCalls == 2 && store.CurrentMcpProbe("timeout-one") is not null && store.McpProbeBusy.Value.Length == 0);
        timeoutRow = RowWith(root, "extensions-mcp-row", "timeout-one");
        var timeoutStatus = ByClass(timeoutRow, "mcp-probe-status").Single();
        Assert.Contains("is-timeout", timeoutStatus.Classes);
        Assert.Contains("超时", TreeText(timeoutStatus));
        Assert.Contains("超时", TreeText(ByClass(timeoutRow, "mcp-probe-error").Single()));
        Assert.Contains("耗时 6000 ms", TreeText(ByClass(timeoutRow, "mcp-probe-meta").Single()));
        Assert.Contains("mcp-probe-retry", ByClass(timeoutRow, "mcp-probe-btn").Single().Classes);

        // 重试失败服务器并成功
        Assert.True(Click(root, ByClass(failRow, "mcp-probe-btn").Single()));
        WaitUntil(root, () => host.ProbeCalls == 3 && store.CurrentMcpProbe("fail-one") is { Status: McpProbeStatus.Ok } && store.McpProbeBusy.Value.Length == 0);
        failRow = RowWith(root, "extensions-mcp-row", "fail-one");
        Assert.Contains("is-ok", ByClass(failRow, "mcp-probe-status").Single().Classes);
        Assert.Contains("正常 · 1 工具", TreeText(ByClass(failRow, "mcp-probe-status").Single()));
        Assert.Empty(ByClass(failRow, "mcp-probe-error"));
        Assert.DoesNotContain("mcp-probe-retry", ByClass(failRow, "mcp-probe-btn").Single().Classes);
        Assert.Contains("重新探测", TreeText(ByClass(failRow, "mcp-probe-btn").Single()));
        Assert.Contains("fail-demo 1.0", TreeText(ByClass(failRow, "mcp-probe-meta").Single()));
        Assert.Single(ByClass(failRow, "mcp-tools-toggle"));
    }

    [Fact]
    public void ProbeAll_RunsSequentially_CapsAtEight_AndUpdatesStatuses()
    {
        var host = new ProbeFakeHost();
        for (int i = 0; i < 10; i++) host.AddServer(Server("srv-" + i, "local"));
        int active = 0;
        host.ProbeHandler = async (server, ct) =>
        {
            int now = Interlocked.Increment(ref active);
            host.ObserveConcurrency(now);
            try
            {
                await Task.Delay(8, ct).ConfigureAwait(false);
                return McpProtocol.CreateSuccess(server.Name, server.Transport, McpProtocol.ProtocolVersion, "demo", "1.0",
                    [new McpToolInfo("tool_" + server.Name.Replace('-', '_'), "工具 " + server.Name)], 1, 0, 8, DateTimeOffset.Now);
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        };

        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        Assert.Equal(10, ByClass(root, "extensions-mcp-row").Count);
        var allBtn = One(root, "mcp-probe-all");
        Assert.Contains("探测全部", TreeText(allBtn));
        Assert.True(Click(root, allBtn));
        WaitUntil(root, () => host.ProbeCalls >= 1 && store.McpProbeBusy.Value.Length > 0);
        allBtn = One(root, "mcp-probe-all");
        Assert.Contains("is-busy", allBtn.Classes);
        Assert.Contains("探测中", TreeText(allBtn));

        WaitUntil(root, () => host.ProbeCalls == 8 && store.McpProbeBusy.Value.Length == 0 && store.McpProbeResults.Value.Count == 8, 4000);
        Assert.Equal(8, host.ProbeCalls);
        Assert.Equal(1, host.MaxConcurrentProbes);
        Assert.Equal(Enumerable.Range(0, 8).Select(i => "srv-" + i).ToArray(), host.ProbeOrder.ToArray());
        Assert.Equal(8, store.McpProbeResults.Value.Count);
        Frames(root, 2);

        for (int i = 0; i < 10; i++)
        {
            var row = RowWith(root, "extensions-mcp-row", "srv-" + i);
            var status = ByClass(row, "mcp-probe-status").Single();
            if (i < 8)
            {
                Assert.Contains("is-ok", status.Classes);
                Assert.Contains("正常 · 1 工具", TreeText(status));
                Assert.Contains("重新探测", TreeText(ByClass(row, "mcp-probe-btn").Single()));
            }
            else
            {
                Assert.Contains("is-idle", status.Classes);
                Assert.Contains("未探测", TreeText(status));
                Assert.Null(store.CurrentMcpProbe("srv-" + i));
            }
        }

        allBtn = One(root, "mcp-probe-all");
        Assert.DoesNotContain("is-busy", allBtn.Classes);
        Assert.Contains("探测全部", TreeText(allBtn));
        Assert.Equal(0, store.McpProbeBatchTotal.Value);
        Assert.Equal(0, store.McpProbeBatchDone.Value);
        Assert.Equal(AppStore.MaxProbeBatch, 8);
        Assert.Contains("探测完成", store.Toast.Value);
        Assert.Contains("8 正常", store.Toast.Value);
        Assert.Contains("仅探测前 8 个", store.Toast.Value);
    }

    [Fact]
    public async Task BusyGuard_BlocksConcurrentProbes_AndShowsProbingState()
    {
        var host = new ProbeFakeHost();
        host.AddServer(Server("slow-one", "local"));
        host.AddServer(Server("other-one", "remote"));
        var gate = new TaskCompletionSource<McpProbeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.ProbeHandler = (server, ct) => server.Name == "slow-one"
            ? gate.Task
            : Task.FromResult(McpProtocol.CreateSuccess(server.Name, server.Transport, McpProtocol.ProtocolVersion, "other", "1.0",
                [new McpToolInfo("t", "d")], 1, 0, 10, DateTimeOffset.Now));

        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        var slowRow = RowWith(root, "extensions-mcp-row", "slow-one");
        Assert.True(Click(root, ByClass(slowRow, "mcp-probe-btn").Single()));
        WaitUntil(root, () => host.ProbeCalls == 1 && store.McpProbeBusy.Value == "slow-one");

        slowRow = RowWith(root, "extensions-mcp-row", "slow-one");
        var busyStatus = ByClass(slowRow, "mcp-probe-status").Single();
        Assert.Contains("is-busy", busyStatus.Classes);
        Assert.Contains("探测中", TreeText(busyStatus));
        var busyBtn = ByClass(slowRow, "mcp-probe-btn").Single();
        Assert.Contains("is-busy", busyBtn.Classes);
        Assert.Contains("探测中", TreeText(busyBtn));
        Assert.True(store.IsMcpProbing("slow-one"));
        Assert.False(store.IsMcpProbing("other-one"));
        var allBtn = One(root, "mcp-probe-all");
        Assert.Contains("is-busy", allBtn.Classes);
        Assert.Contains("探测中", TreeText(allBtn));

        // 直接调用 store 也被守卫拦截，不触发第二次宿主调用
        Assert.Null(await store.ProbeMcpServerAsync("other-one"));
        Assert.Equal(0, await store.ProbeAllMcpAsync());
        Assert.Equal(1, host.ProbeCalls);
        Assert.Contains("正在进行", store.McpProbeError.Value);
        Frames(root, 2);
        Assert.Contains("正在进行", TreeText(One(root, "mcp-probe-notice")));

        // UI 点击另一行的探测 / 探测全部同样被忽略
        var otherRow = RowWith(root, "extensions-mcp-row", "other-one");
        Assert.True(Click(root, ByClass(otherRow, "mcp-probe-btn").Single()));
        Assert.True(Click(root, One(root, "mcp-probe-all")));
        Assert.Equal(1, host.ProbeCalls);

        gate.SetResult(McpProtocol.CreateSuccess("slow-one", "local", McpProtocol.ProtocolVersion, "slow-demo", "1.0",
            [new McpToolInfo("slow_tool", "慢工具")], 1, 0, 55, DateTimeOffset.Now));
        WaitUntil(root, () => store.McpProbeBusy.Value.Length == 0 && store.CurrentMcpProbe("slow-one") is not null);

        slowRow = RowWith(root, "extensions-mcp-row", "slow-one");
        Assert.Contains("is-ok", ByClass(slowRow, "mcp-probe-status").Single().Classes);
        Assert.Contains("正常 · 1 工具", TreeText(ByClass(slowRow, "mcp-probe-status").Single()));
        Assert.Contains("is-idle", ByClass(RowWith(root, "extensions-mcp-row", "other-one"), "mcp-probe-status").Single().Classes);
        Assert.DoesNotContain("is-busy", One(root, "mcp-probe-all").Classes);
        Assert.DoesNotContain("is-busy", ByClass(slowRow, "mcp-probe-btn").Single().Classes);
        Assert.Empty(store.McpProbeError.Value);
        Assert.Empty(ByClass(root, "mcp-probe-notice"));
    }

    [Fact]
    public async Task UnsupportedHost_HidesProbeAll_AndShowsNoticeOnProbe()
    {
        var host = new ExtensionsOnlyHost();
        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        Assert.False(store.CanProbeMcp);
        Assert.Empty(ByClass(root, "mcp-probe-all"));
        Assert.Single(ByClass(root, "extensions-mcp-row"));
        Assert.Single(ByClass(root, "mcp-probe-btn"));
        Assert.Empty(ByClass(root, "mcp-probe-notice"));

        var row = RowWith(root, "extensions-mcp-row", "local-only");
        Assert.True(Click(root, ByClass(row, "mcp-probe-btn").Single()));
        Frames(root, 3);
        Assert.Contains("不支持", store.McpProbeError.Value);
        Assert.Contains("不支持", TreeText(One(root, "mcp-probe-notice")));
        Assert.Contains("不支持", store.Toast.Value);
        Assert.Null(await store.ProbeMcpServerAsync("local-only"));
        Assert.Equal(0, await store.ProbeAllMcpAsync());
        Assert.Empty(store.McpProbeResults.Value);

        row = RowWith(root, "extensions-mcp-row", "local-only");
        Assert.Contains("is-idle", ByClass(row, "mcp-probe-status").Single().Classes);
        Assert.Contains("未探测", TreeText(ByClass(row, "mcp-probe-status").Single()));
        Assert.Empty(ByClass(root, "mcp-probe-error"));
    }

    [Fact]
    public async Task MutationsAndReload_ClearProbeState()
    {
        var host = new ProbeFakeHost();
        host.AddServer(Server("local-one", "local"));
        host.AddServer(Server("remote-one", "remote"));
        host.AddServer(Server("toggle-one", "local"));
        host.ProbeHandler = (server, ct) => Task.FromResult(McpProtocol.CreateSuccess(server.Name, server.Transport, McpProtocol.ProtocolVersion, server.Name, "1.0",
            [new McpToolInfo("tool_" + server.Name.Replace('-', '_'), "工具 " + server.Name)], 1, 0, 20, DateTimeOffset.Now));

        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        Assert.NotNull(await store.ProbeMcpServerAsync("local-one"));
        Assert.NotNull(await store.ProbeMcpServerAsync("remote-one"));
        Assert.NotNull(await store.ProbeMcpServerAsync("toggle-one"));
        store.ToggleMcpTools("local-one");
        Frames(root, 3);
        Assert.Equal(3, store.McpProbeResults.Value.Count);
        Assert.Single(ByClass(root, "mcp-tools"));
        Assert.Single(ByClass(root, "mcp-tool-row"));

        // 删除服务器 → 对应结果与展开态清理，其他结果保留
        var localRow = RowWith(root, "extensions-mcp-row", "local-one");
        Assert.True(Click(root, ByClass(localRow, "extensions-delete").Single()));
        WaitUntil(root, () => host.SaveCalls == 1 && !store.ExtensionsBusy.Value);
        Assert.Null(store.CurrentMcpProbe("local-one"));
        Assert.Equal(2, store.McpProbeResults.Value.Count);
        Assert.Equal(string.Empty, store.McpProbeExpanded.Value);
        Assert.DoesNotContain(ByClass(root, "extensions-mcp-row"), r => TreeText(r).Contains("local-one", StringComparison.Ordinal));
        Assert.Empty(ByClass(root, "mcp-tools"));
        Assert.NotNull(store.CurrentMcpProbe("remote-one"));
        Assert.NotNull(store.CurrentMcpProbe("toggle-one"));

        // 禁用服务器 → 对应结果清理并显示已禁用
        var remoteRow = RowWith(root, "extensions-mcp-row", "remote-one");
        Assert.True(Click(root, ByClass(remoteRow, "extensions-toggle").Single()));
        WaitUntil(root, () => host.SaveCalls == 2 && !store.ExtensionsBusy.Value);
        Assert.Null(store.CurrentMcpProbe("remote-one"));
        remoteRow = RowWith(root, "extensions-mcp-row", "remote-one");
        Assert.Contains("is-disabled", ByClass(remoteRow, "mcp-probe-status").Single().Classes);
        Assert.Contains("已禁用", TreeText(ByClass(remoteRow, "mcp-probe-status").Single()));
        Assert.Single(store.McpProbeResults.Value);
        Assert.NotNull(store.CurrentMcpProbe("toggle-one"));

        // 编辑（同名更新）toggle-one → 结果清理
        Assert.True(await store.AddMcpAsync(new McpServerDraft("toggle-one", "local", ["node", "b-edited.js"], string.Empty, true)));
        Assert.Null(store.CurrentMcpProbe("toggle-one"));
        Assert.Empty(store.McpProbeResults.Value);
        Frames(root, 2);
        var toggleRow = RowWith(root, "extensions-mcp-row", "toggle-one");
        Assert.Contains("is-idle", ByClass(toggleRow, "mcp-probe-status").Single().Classes);
        Assert.Contains("未探测", TreeText(ByClass(toggleRow, "mcp-probe-status").Single()));

        // 探测已启用 + 已禁用服务器后再重载配置 → 全部探测状态清理
        Assert.NotNull(await store.ProbeMcpServerAsync("toggle-one"));
        var disabledProbe = await store.ProbeMcpServerAsync("remote-one");
        Assert.Equal(McpProbeStatus.Disabled, disabledProbe!.Status);
        Assert.Equal(2, store.McpProbeResults.Value.Count);
        Frames(root, 2);
        Assert.True(Click(root, One(root, "extensions-reload")));
        WaitUntil(root, () => host.LoadCalls == 2 && !store.ExtensionsLoading.Value);
        Assert.Empty(store.McpProbeResults.Value);
        Assert.Equal(string.Empty, store.McpProbeExpanded.Value);
        Assert.Equal(string.Empty, store.McpProbeError.Value);
        Assert.Equal(string.Empty, store.McpProbeBusy.Value);
        Frames(root, 2);
        Assert.Contains("is-idle", ByClass(RowWith(root, "extensions-mcp-row", "toggle-one"), "mcp-probe-status").Single().Classes);
        Assert.Contains("未探测", TreeText(ByClass(RowWith(root, "extensions-mcp-row", "toggle-one"), "mcp-probe-status").Single()));
        Assert.Empty(ByClass(root, "mcp-tools"));

        // 工作区重置也会清空探测结果
        Assert.NotNull(await store.ProbeMcpServerAsync("toggle-one"));
        Assert.Single(store.McpProbeResults.Value);
        store.UseDemoWorkspace();
        WaitUntil(root, () => store.Extensions.Value is not null && !store.ExtensionsLoading.Value && host.LoadCalls >= 3, 4000);
        Assert.Empty(store.McpProbeResults.Value);
        Assert.Equal(string.Empty, store.McpProbeExpanded.Value);
    }

    [Fact]
    public async Task DemoHost_Probe_IsDeterministic_AndPanelShowsResults()
    {
        var host = new DemoHostServices("Browser");
        var snap = await host.LoadExtensionsAsync(@"C:\demo", CancellationToken.None);
        var ctx = snap.McpServers.Single(s => s.Name == "context7");
        var fs = snap.McpServers.Single(s => s.Name == "filesystem");

        var ctxResult = await host.ProbeMcpAsync(ctx, CancellationToken.None);
        Assert.Equal(McpProbeStatus.Ok, ctxResult.Status);
        Assert.Equal("remote", ctxResult.Transport);
        Assert.Equal(McpProtocol.ProtocolVersion, ctxResult.ProtocolVersion);
        Assert.Equal(4, ctxResult.ToolCount);
        Assert.Equal(4, ctxResult.Tools.Count);
        Assert.Contains(ctxResult.Tools, t => t.Name == "resolve-library-id");
        Assert.Contains("context7", ctxResult.ServerDisplayName);
        Assert.Equal(DemoHostServices.DemoProbeDelayMs, ctxResult.DurationMs);
        Assert.NotEqual(string.Empty, ctxResult.ProbedAtLabel);
        Assert.Equal(string.Empty, ctxResult.Error);

        var fsDisabled = await host.ProbeMcpAsync(fs, CancellationToken.None);
        Assert.Equal(McpProbeStatus.Disabled, fsDisabled.Status);
        Assert.Contains("已禁用", fsDisabled.Error);

        var fsResult = await host.ProbeMcpAsync(fs with { Enabled = true }, CancellationToken.None);
        Assert.Equal(McpProbeStatus.Ok, fsResult.Status);
        Assert.Equal(4, fsResult.Tools.Count);
        Assert.Contains(fsResult.Tools, t => t.Name == "read_file");
        Assert.Contains("filesystem", fsResult.ServerDisplayName);

        var genericLocal = await host.ProbeMcpAsync(Server("custom-local", "local"), CancellationToken.None);
        Assert.Equal(McpProbeStatus.Ok, genericLocal.Status);
        Assert.Equal(4, genericLocal.Tools.Count);
        Assert.Equal("local", genericLocal.Transport);

        var broken = await host.ProbeMcpAsync(Server("broken-server", "local"), CancellationToken.None);
        Assert.Equal(McpProbeStatus.Error, broken.Status);
        Assert.Contains("模拟探测失败", broken.Error);
        var brokenRemote = await host.ProbeMcpAsync(Server("fail-remote", "remote"), CancellationToken.None);
        Assert.Equal(McpProbeStatus.Error, brokenRemote.Status);
        Assert.Contains("模拟探测失败", brokenRemote.Error);

        var timeout = await host.ProbeMcpAsync(Server("timeout-server", "local"), CancellationToken.None);
        Assert.Equal(McpProbeStatus.Timeout, timeout.Status);
        Assert.Contains("超时", timeout.Error);
        Assert.Equal(McpProtocol.DefaultTimeoutMs, timeout.DurationMs);

        var invalidRemote = await host.ProbeMcpAsync(Server("bad-url", "remote", url: "ftp://example.com/mcp"), CancellationToken.None);
        Assert.Equal(McpProbeStatus.Error, invalidRemote.Status);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelled = await host.ProbeMcpAsync(ctx, cts.Token);
        Assert.Equal(McpProbeStatus.Error, cancelled.Status);
        Assert.Contains("取消", cancelled.Error);

        var again = await host.ProbeMcpAsync(ctx, CancellationToken.None);
        Assert.Equal(ctxResult.Status, again.Status);
        Assert.Equal(ctxResult.Tools.Select(t => t.Name).ToArray(), again.Tools.Select(t => t.Name).ToArray());
        Assert.Equal(ctxResult.ToolCount, again.ToolCount);

        // 端到端：演示宿主面板点击 context7 探测、展开工具；已禁用的 filesystem 保持禁用态
        var (root, store, _) = MountReady(new DemoHostServices("Browser"), ["--tool", "extensions"]);
        try
        {
            var row = RowWith(root, "extensions-mcp-row", "context7");
            Assert.True(Click(root, ByClass(row, "mcp-probe-btn").Single()));
            WaitUntil(root, () => store.CurrentMcpProbe("context7") is not null && store.McpProbeBusy.Value.Length == 0);
            row = RowWith(root, "extensions-mcp-row", "context7");
            Assert.Contains("is-ok", ByClass(row, "mcp-probe-status").Single().Classes);
            Assert.Contains("正常 · 4 工具", TreeText(ByClass(row, "mcp-probe-status").Single()));
            Assert.True(Click(root, ByClass(row, "mcp-tools-toggle").Single()));
            row = RowWith(root, "extensions-mcp-row", "context7");
            Assert.Equal(4, ByClass(row, "mcp-tool-row").Count);
            Assert.Contains("resolve-library-id", TreeText(row));
            Assert.Contains("文档", TreeText(row));

            var fsRow = RowWith(root, "extensions-mcp-row", "filesystem");
            Assert.Contains("is-disabled", fsRow.Classes);
            Assert.Contains("is-disabled", ByClass(fsRow, "mcp-probe-status").Single().Classes);
            Assert.Contains("已禁用", TreeText(ByClass(fsRow, "mcp-probe-status").Single()));
            Assert.True(Click(root, ByClass(fsRow, "mcp-probe-btn").Single()));
            WaitUntil(root, () => store.CurrentMcpProbe("filesystem") is not null && store.McpProbeBusy.Value.Length == 0);
            Assert.Equal(McpProbeStatus.Disabled, store.CurrentMcpProbe("filesystem")!.Status);
            fsRow = RowWith(root, "extensions-mcp-row", "filesystem");
            Assert.Contains("is-disabled", ByClass(fsRow, "mcp-probe-status").Single().Classes);
            Assert.Contains("已禁用", TreeText(ByClass(fsRow, "mcp-probe-status").Single()));
            Assert.Empty(ByClass(fsRow, "mcp-probe-error"));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public async Task DemoHost_ExposesResourcesPromptsCapabilitiesAndInstructions()
    {
        var host = new DemoHostServices("Browser");
        var snap = await host.LoadExtensionsAsync(@"C:\demo", CancellationToken.None);
        var ctx = snap.McpServers.Single(s => s.Name == "context7");
        var fs = snap.McpServers.Single(s => s.Name == "filesystem");

        var ctxResult = await host.ProbeMcpAsync(ctx, CancellationToken.None);
        Assert.Equal(McpProbeStatus.Ok, ctxResult.Status);
        Assert.Equal(new McpServerCapabilities(true, true, true), ctxResult.Capabilities);
        Assert.Equal(3, ctxResult.ResourcesCount);
        Assert.Equal(3, ctxResult.ResourceItems.Count);
        Assert.Equal(2, ctxResult.PromptsCount);
        Assert.Equal(2, ctxResult.PromptItems.Count);
        Assert.Equal(1, ctxResult.ResourcePages);
        Assert.Equal(1, ctxResult.PromptPages);
        Assert.Empty(ctxResult.NoteItems);
        Assert.Contains("Context7", ctxResult.ServerInstructions);
        Assert.Equal("context7://docs/react", ctxResult.ResourceItems[0].Uri);
        Assert.Equal("React 文档", ctxResult.ResourceItems[0].Name);
        Assert.Equal("text/markdown", ctxResult.ResourceItems[0].MimeType);
        Assert.Equal("explain-library", ctxResult.PromptItems[0].Name);
        Assert.Equal(2, ctxResult.PromptItems[0].ArgumentsCount);
        Assert.Equal("工具 4 · 资源 3 · 提示 2", McpProtocol.CapabilitySummary(ctxResult));

        var fsResult = await host.ProbeMcpAsync(fs with { Enabled = true }, CancellationToken.None);
        Assert.Equal(McpProbeStatus.Ok, fsResult.Status);
        Assert.Equal(4, fsResult.ToolCount);
        Assert.Equal(3, fsResult.ResourcesCount);
        Assert.Equal(2, fsResult.PromptsCount);
        Assert.Equal(3, fsResult.ResourceItems.Count);
        Assert.Equal(2, fsResult.PromptItems.Count);
        Assert.True(fsResult.Capabilities.Tools && fsResult.Capabilities.Resources && fsResult.Capabilities.Prompts);
        Assert.Contains("文件系统", fsResult.ServerInstructions);
        Assert.Equal("file:///workspace/README.md", fsResult.ResourceItems[0].Uri);
        Assert.Equal("summarize-file", fsResult.PromptItems[0].Name);
        Assert.Equal("工具 4 · 资源 3 · 提示 2", McpProtocol.CapabilitySummary(fsResult));

        // 通用服务器仅声明 tools 能力，不含资源 / 提示
        var genericLocal = await host.ProbeMcpAsync(Server("custom-local", "local"), CancellationToken.None);
        Assert.Equal(McpProbeStatus.Ok, genericLocal.Status);
        Assert.Equal(McpServerCapabilities.ToolsOnly, genericLocal.Capabilities);
        Assert.Equal(0, genericLocal.ResourcesCount);
        Assert.Equal(0, genericLocal.PromptsCount);
        Assert.Empty(genericLocal.ResourceItems);
        Assert.Empty(genericLocal.PromptItems);
        Assert.Equal(string.Empty, genericLocal.ServerInstructions);
        Assert.Equal("工具 4 · 资源 0 · 提示 0", McpProtocol.CapabilitySummary(genericLocal));

        var genericRemote = await host.ProbeMcpAsync(Server("custom-remote", "remote"), CancellationToken.None);
        Assert.Equal(McpProbeStatus.Ok, genericRemote.Status);
        Assert.Equal(McpServerCapabilities.ToolsOnly, genericRemote.Capabilities);
        Assert.Equal(0, genericRemote.ResourcesCount);
        Assert.Equal(0, genericRemote.PromptsCount);

        // 错误 / 超时保持原样：无能力摘要
        var broken = await host.ProbeMcpAsync(Server("broken-server", "local"), CancellationToken.None);
        Assert.Equal(McpProbeStatus.Error, broken.Status);
        Assert.Equal(string.Empty, McpProtocol.CapabilitySummary(broken));
        Assert.Empty(broken.ResourceItems);
        var timeout = await host.ProbeMcpAsync(Server("timeout-server", "local"), CancellationToken.None);
        Assert.Equal(McpProbeStatus.Timeout, timeout.Status);
        Assert.Equal(string.Empty, McpProtocol.CapabilitySummary(timeout));
    }

    [Fact]
    public void Panel_ShowsCapabilitySummaryTabsResourcesPromptsAndInstructions()
    {
        var (root, store, _) = MountReady(new DemoHostServices("Browser"), ["--tool", "extensions"]);
        try
        {
            var row = RowWith(root, "extensions-mcp-row", "context7");
            Assert.True(Click(root, ByClass(row, "mcp-probe-btn").Single()));
            WaitUntil(root, () => store.CurrentMcpProbe("context7") is not null && store.McpProbeBusy.Value.Length == 0);

            row = RowWith(root, "extensions-mcp-row", "context7");
            Assert.Contains("正常 · 4 工具", TreeText(ByClass(row, "mcp-probe-status").Single()));
            var summary = ByClass(row, "mcp-cap-summary").Single();
            Assert.Contains("工具 4", TreeText(summary));
            Assert.Contains("资源 3", TreeText(summary));
            Assert.Contains("提示 2", TreeText(summary));
            Assert.DoesNotContain(ByClass(row, "mcp-cap-note"), n => TreeText(n).Contains("未声明", StringComparison.Ordinal));
            var toggle = ByClass(row, "mcp-tools-toggle").Single();
            Assert.Contains("展开详情", TreeText(toggle));
            Assert.Empty(ByClass(root, "mcp-detail"));

            // 展开：默认工具页，含服务器说明与三个能力标签
            Assert.True(Click(root, toggle));
            row = RowWith(root, "extensions-mcp-row", "context7");
            Assert.Single(ByClass(row, "mcp-detail"));
            Assert.Equal(4, ByClass(row, "mcp-tool-row").Count);
            Assert.Empty(ByClass(row, "mcp-resource-row"));
            Assert.Empty(ByClass(row, "mcp-prompt-row"));
            var tabs = ByClass(row, "mcp-detail-tab");
            Assert.Equal(3, tabs.Count);
            Assert.Contains("工具 4", TreeText(tabs[0]));
            Assert.Contains("资源 3", TreeText(tabs[1]));
            Assert.Contains("提示 2", TreeText(tabs[2]));
            Assert.Contains("is-on", tabs[0].Classes);
            var instructions = ByClass(row, "mcp-instructions-text").Single();
            Assert.Contains("Context7", TreeText(instructions));
            Assert.Contains("收起详情", TreeText(ByClass(row, "mcp-tools-toggle").Single()));

            // 切换到资源页：名称、URI、MIME 徽标、描述
            Assert.True(Click(root, ByClass(row, "mcp-detail-tab-resources").Single()));
            row = RowWith(root, "extensions-mcp-row", "context7");
            var resourceRows = ByClass(row, "mcp-resource-row");
            Assert.Equal(3, resourceRows.Count);
            Assert.Empty(ByClass(row, "mcp-tool-row"));
            Assert.Empty(ByClass(row, "mcp-prompt-row"));
            Assert.Contains("React 文档", TreeText(resourceRows[0]));
            Assert.Contains("context7://docs/react", TreeText(resourceRows[0]));
            Assert.Contains("text/markdown", TreeText(resourceRows[0]));
            Assert.Contains("Hooks 参考", TreeText(resourceRows[0]));
            Assert.Contains("is-on", ByClass(row, "mcp-detail-tab-resources").Single().Classes);
            Assert.DoesNotContain("is-on", ByClass(row, "mcp-detail-tab-tools").Single().Classes);

            // 切换到提示页：名称、参数数量、描述
            Assert.True(Click(root, ByClass(row, "mcp-detail-tab-prompts").Single()));
            row = RowWith(root, "extensions-mcp-row", "context7");
            var promptRows = ByClass(row, "mcp-prompt-row");
            Assert.Equal(2, promptRows.Count);
            Assert.Empty(ByClass(row, "mcp-resource-row"));
            Assert.Contains("explain-library", TreeText(promptRows[0]));
            Assert.Contains("2 个参数", TreeText(promptRows[0]));
            Assert.Contains("概括指定文档库", TreeText(promptRows[0]));
            Assert.Contains("is-on", ByClass(row, "mcp-detail-tab-prompts").Single().Classes);

            // 收起后详情消失；重新展开回到默认工具页
            Assert.True(Click(root, ByClass(row, "mcp-tools-toggle").Single()));
            Assert.Empty(ByClass(root, "mcp-detail"));
            Assert.Empty(ByClass(root, "mcp-resource-row"));
            row = RowWith(root, "extensions-mcp-row", "context7");
            Assert.Contains("展开详情", TreeText(ByClass(row, "mcp-tools-toggle").Single()));
            Assert.True(Click(root, ByClass(row, "mcp-tools-toggle").Single()));
            row = RowWith(root, "extensions-mcp-row", "context7");
            Assert.Equal(4, ByClass(row, "mcp-tool-row").Count);
            Assert.Contains("is-on", ByClass(row, "mcp-detail-tab-tools").Single().Classes);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void Panel_ToolsOnlyServer_ShowsZeroCountsAndUnsupportedNote()
    {
        var host = new ProbeFakeHost();
        host.AddServer(Server("tools-only", "local"));
        host.ProbeHandler = (server, ct) => Task.FromResult(McpProtocol.CreateSuccess(
            server.Name, server.Transport, McpProtocol.ProtocolVersion, "tools-demo", "1.0",
            [new McpToolInfo("echo", "回显输入")], 1, 0, 12, DateTimeOffset.Now,
            capabilities: McpServerCapabilities.ToolsOnly));
        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        try
        {
            var row = RowWith(root, "extensions-mcp-row", "tools-only");
            Assert.True(Click(root, ByClass(row, "mcp-probe-btn").Single()));
            WaitUntil(root, () => store.CurrentMcpProbe("tools-only") is not null && store.McpProbeBusy.Value.Length == 0);

            row = RowWith(root, "extensions-mcp-row", "tools-only");
            Assert.Contains("is-ok", ByClass(row, "mcp-probe-status").Single().Classes);
            var summary = ByClass(row, "mcp-cap-summary").Single();
            Assert.Contains("工具 1", TreeText(summary));
            Assert.Contains("资源 0", TreeText(summary));
            Assert.Contains("提示 0", TreeText(summary));
            Assert.Contains("服务器未声明 resources / prompts 能力", TreeText(ByClass(row, "mcp-cap-note").Single()));
            var toggle = ByClass(row, "mcp-tools-toggle").Single();
            Assert.Contains("展开工具 (1)", TreeText(toggle));
            Assert.Empty(ByClass(row, "mcp-detail"));

            Assert.True(Click(root, toggle));
            row = RowWith(root, "extensions-mcp-row", "tools-only");
            Assert.Single(ByClass(row, "mcp-detail-tab"));
            var onlyTab = ByClass(row, "mcp-detail-tab").Single();
            Assert.Contains("工具 1", TreeText(onlyTab));
            Assert.Contains("is-on", onlyTab.Classes);
            Assert.Empty(ByClass(row, "mcp-detail-tab-resources"));
            Assert.Empty(ByClass(row, "mcp-detail-tab-prompts"));
            Assert.Single(ByClass(row, "mcp-tool-row"));
            Assert.Empty(ByClass(row, "mcp-resource-row"));
            Assert.Empty(ByClass(row, "mcp-prompt-row"));
            Assert.Contains("收起工具", TreeText(ByClass(row, "mcp-tools-toggle").Single()));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void Panel_PartialCapabilityErrors_AreNonFatalNotes()
    {
        var host = new ProbeFakeHost();
        host.AddServer(Server("partial-one", "remote"));
        host.AddServer(Server("declared-empty", "local"));
        host.AddServer(Server("resources-only", "remote"));
        host.ProbeHandler = (server, ct) => Task.FromResult(server.Name switch
        {
            "partial-one" => McpProtocol.CreateSuccess(
                server.Name, server.Transport, McpProtocol.ProtocolVersion, "partial-demo", "1.0",
                [new McpToolInfo("remote_ping", "远程连通性检查")], 1, 0, 18, DateTimeOffset.Now,
                capabilities: new McpServerCapabilities(true, true, true),
                promptsCount: 1,
                prompts: [new McpPromptInfo("summarize", "汇总", "汇总远程数据", 1)],
                resourcePages: 1,
                partialNotes: ["resources/list 不受支持：Method not found"]),
            "declared-empty" => McpProtocol.CreateSuccess(
                server.Name, server.Transport, McpProtocol.ProtocolVersion, "empty-demo", "1.0",
                [new McpToolInfo("echo", "回显")], 1, 0, 12, DateTimeOffset.Now,
                capabilities: new McpServerCapabilities(true, true, false)),
            _ => McpProtocol.CreateSuccess(
                server.Name, server.Transport, McpProtocol.ProtocolVersion, "res-demo", "1.0",
                Array.Empty<McpToolInfo>(), 0, 1, 14, DateTimeOffset.Now,
                capabilities: new McpServerCapabilities(false, true, false),
                instructions: "资源专用服务器",
                resources: [new McpResourceInfo("res://only-one", "唯一资源", "Only", "仅含资源的服务器", "text/plain")]),
        });
        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        try
        {
            // 局部列表错误：整体仍为正常，仅展示非致命说明
            var row = RowWith(root, "extensions-mcp-row", "partial-one");
            Assert.True(Click(root, ByClass(row, "mcp-probe-btn").Single()));
            WaitUntil(root, () => store.CurrentMcpProbe("partial-one") is not null && store.McpProbeBusy.Value.Length == 0);
            Assert.Equal(McpProbeStatus.Ok, store.CurrentMcpProbe("partial-one")!.Status);
            Assert.Contains("部分能力不可用", store.Toast.Value);
            row = RowWith(root, "extensions-mcp-row", "partial-one");
            Assert.Contains("is-ok", ByClass(row, "mcp-probe-status").Single().Classes);
            Assert.Contains("资源 0", TreeText(ByClass(row, "mcp-cap-summary").Single()));
            Assert.Contains("提示 1", TreeText(ByClass(row, "mcp-cap-summary").Single()));
            Assert.True(Click(root, ByClass(row, "mcp-tools-toggle").Single()));
            row = RowWith(root, "extensions-mcp-row", "partial-one");
            Assert.Contains("resources/list 不受支持：Method not found", TreeText(ByClass(row, "mcp-cap-notes").Single()));
            Assert.Single(ByClass(row, "mcp-tool-row"));

            Assert.True(Click(root, ByClass(row, "mcp-detail-tab-resources").Single()));
            row = RowWith(root, "extensions-mcp-row", "partial-one");
            Assert.Empty(ByClass(row, "mcp-resource-row"));
            Assert.Contains("resources/list 未返回可用资源", TreeText(ByClass(row, "mcp-resources").Single()));

            Assert.True(Click(root, ByClass(row, "mcp-detail-tab-prompts").Single()));
            row = RowWith(root, "extensions-mcp-row", "partial-one");
            var promptRow = ByClass(row, "mcp-prompt-row").Single();
            Assert.Contains("summarize", TreeText(promptRow));
            Assert.Contains("1 个参数", TreeText(promptRow));
            Assert.Contains("汇总远程数据", TreeText(promptRow));

            // 已声明但空列表：给出空状态说明
            var emptyRow = RowWith(root, "extensions-mcp-row", "declared-empty");
            Assert.True(Click(root, ByClass(emptyRow, "mcp-probe-btn").Single()));
            WaitUntil(root, () => store.CurrentMcpProbe("declared-empty") is not null && store.McpProbeBusy.Value.Length == 0);
            emptyRow = RowWith(root, "extensions-mcp-row", "declared-empty");
            Assert.True(Click(root, ByClass(emptyRow, "mcp-tools-toggle").Single()));
            emptyRow = RowWith(root, "extensions-mcp-row", "declared-empty");
            Assert.Equal(2, ByClass(emptyRow, "mcp-detail-tab").Count);
            Assert.Empty(ByClass(emptyRow, "mcp-detail-tab-prompts"));
            Assert.True(Click(root, ByClass(emptyRow, "mcp-detail-tab-resources").Single()));
            emptyRow = RowWith(root, "extensions-mcp-row", "declared-empty");
            Assert.Empty(ByClass(emptyRow, "mcp-resource-row"));
            Assert.Contains("已声明 resources 能力，但未返回资源", TreeText(ByClass(emptyRow, "mcp-resources").Single()));

            // 无工具的纯资源服务器：展开后自动回退到资源页
            var resRow = RowWith(root, "extensions-mcp-row", "resources-only");
            Assert.True(Click(root, ByClass(resRow, "mcp-probe-btn").Single()));
            WaitUntil(root, () => store.CurrentMcpProbe("resources-only") is not null && store.McpProbeBusy.Value.Length == 0);
            resRow = RowWith(root, "extensions-mcp-row", "resources-only");
            var resSummary = ByClass(resRow, "mcp-cap-summary").Single();
            Assert.Contains("工具 0", TreeText(resSummary));
            Assert.Contains("资源 1", TreeText(resSummary));
            Assert.Contains("提示 0", TreeText(resSummary));
            var resToggle = ByClass(resRow, "mcp-tools-toggle").Single();
            Assert.Contains("展开详情", TreeText(resToggle));
            Assert.True(Click(root, resToggle));
            resRow = RowWith(root, "extensions-mcp-row", "resources-only");
            Assert.Single(ByClass(resRow, "mcp-resource-row"));
            Assert.Contains("唯一资源", TreeText(ByClass(resRow, "mcp-resource-row").Single()));
            Assert.Contains("res://only-one", TreeText(ByClass(resRow, "mcp-resource-row").Single()));
            Assert.Single(ByClass(resRow, "mcp-detail-tab"));
            Assert.Contains("资源 1", TreeText(ByClass(resRow, "mcp-detail-tab").Single()));
            Assert.Contains("is-on", ByClass(resRow, "mcp-detail-tab-resources").Single().Classes);
            Assert.Contains("资源专用服务器", TreeText(ByClass(resRow, "mcp-instructions-text").Single()));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public async Task DemoHost_ReadResourceAndGetPrompt_ReturnsDeterministicContent()
    {
        var host = new DemoHostServices("Browser");
        var snap = await host.LoadExtensionsAsync(@"C:\demo", CancellationToken.None);
        var ctx = snap.McpServers.Single(s => s.Name == "context7");
        var res = await host.ReadMcpResourceAsync(ctx, "context7://libraries", CancellationToken.None);
        Assert.True(res.IsOk);
        var item = Assert.Single(res.Items);
        Assert.False(item.IsBinary);
        Assert.Contains("libraries", item.Text);
        Assert.Equal("application/json", item.MimeType);
        var prompt = await host.GetMcpPromptAsync(ctx, "explain-library", new Dictionary<string, string> { ["libraryId"] = "react" }, CancellationToken.None);
        Assert.True(prompt.IsOk);
        Assert.Contains("react", prompt.MessageItems[0].Text);
        Assert.Equal("user", prompt.MessageItems[0].Role);
        Assert.Equal("assistant", prompt.MessageItems[1].Role);
        var bad = await host.ReadMcpResourceAsync(ctx with { Enabled = false }, "context7://libraries", CancellationToken.None);
        Assert.False(bad.IsOk);
        Assert.Contains("禁用", bad.Error);
    }

    static McpProbeResult ReadTestProbe(McpServer server) =>
        McpProtocol.CreateSuccess(server.Name, server.Transport, McpProtocol.ProtocolVersion, "read-demo", "1.0",
            [new McpToolInfo("echo", "回显")], 1, 3, 12, DateTimeOffset.Now,
            capabilities: new McpServerCapabilities(true, true, true),
            promptsCount: 1,
            resources:
            [
                new McpResourceInfo("res://text", "文本资源", "Text", "文本说明", "text/markdown"),
                new McpResourceInfo("res://bin", "二进制资源", "Bin", "", "application/octet-stream"),
                new McpResourceInfo("res://err", "错误资源", "Err", "", "text/plain"),
            ],
            prompts:
            [
                new McpPromptInfo("explain", "解释", "解释文档库", 2,
                    [new McpPromptArgument("libraryId", "文档库 ID", true), new McpPromptArgument("version", "版本", false)]),
            ],
            resourcePages: 1,
            promptPages: 1);

    [Fact]
    public void Panel_ReadsResource_ShowsLoadingTextBinaryErrorAndClose()
    {
        var host = new ProbeFakeHost();
        host.AddServer(Server("ctx", "local"));
        host.ProbeHandler = (server, ct) => Task.FromResult(ReadTestProbe(server));
        var gate = new TaskCompletionSource<McpResourceReadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.ReadResourceHandler = async (server, uri, ct) =>
        {
            if (uri == "res://text")
            {
                var result = await gate.Task.ConfigureAwait(false);
                return result;
            }
            if (uri == "res://bin")
                return new McpResourceReadResult([new McpResourceContent(uri, "image/png", string.Empty, true, false, 1234)], string.Empty);
            return McpResourceReadResult.Failure("读取资源失败：连接超时");
        };

        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        try
        {
            var row = RowWith(root, "extensions-mcp-row", "ctx");
            Assert.True(Click(root, ByClass(row, "mcp-probe-btn").Single()));
            WaitUntil(root, () => store.CurrentMcpProbe("ctx") is not null && store.McpProbeBusy.Value.Length == 0);
            row = RowWith(root, "extensions-mcp-row", "ctx");
            Assert.True(Click(root, ByClass(row, "mcp-tools-toggle").Single()));
            row = RowWith(root, "extensions-mcp-row", "ctx");
            Assert.True(Click(root, ByClass(row, "mcp-detail-tab-resources").Single()));
            row = RowWith(root, "extensions-mcp-row", "ctx");
            Assert.Equal(3, ByClass(row, "mcp-resource-read").Count);

            // 读取文本资源：加载态 -> 文本预览 + MIME / 大小 / 截断提示
            var textRow = RowWith(root, "mcp-resource-row", "文本资源");
            Assert.Contains("读取内容", TreeText(ByClass(textRow, "mcp-resource-read").Single()));
            Assert.True(Click(root, ByClass(textRow, "mcp-resource-read").Single()));
            WaitUntil(root, () => host.ResourceReadCalls == 1 && store.McpResourceLoading.Value);
            Assert.Equal("res://text", host.LastResourceUri);
            textRow = RowWith(root, "mcp-resource-row", "文本资源");
            Assert.Contains("正在读取资源内容", TreeText(ByClass(textRow, "mcp-preview-status").Single()));
            Assert.Contains("读取中", TreeText(ByClass(textRow, "mcp-resource-read").Single()));

            string body = "# React 文档\n\nHooks 参考";
            gate.SetResult(new McpResourceReadResult(
                [new McpResourceContent("res://text", "text/markdown", body, false, true, Encoding.UTF8.GetByteCount(body))], string.Empty));
            WaitUntil(root, () => !store.McpResourceLoading.Value && store.McpResourcePreview.Value is not null);
            textRow = RowWith(root, "mcp-resource-row", "文本资源");
            Assert.Single(ByClass(textRow, "mcp-resource-preview"));
            Assert.Contains("text/markdown", TreeText(ByClass(textRow, "mcp-preview-mime").Single()));
            Assert.Contains("# React 文档", TreeText(ByClass(textRow, "mcp-preview-text").Single()));
            Assert.Contains("Hooks 参考", TreeText(ByClass(textRow, "mcp-preview-text").Single()));
            Assert.Contains("已截断", TreeText(ByClass(textRow, "mcp-preview-truncated").Single()));
            Assert.NotEmpty(ByClass(textRow, "mcp-preview-size"));

            Assert.True(Click(root, ByClass(textRow, "mcp-preview-close").Single()));
            Assert.Null(store.McpResourcePreview.Value);
            Assert.Equal(string.Empty, store.McpResourcePreviewUri.Value);
            Assert.False(store.McpResourceLoading.Value);
            textRow = RowWith(root, "mcp-resource-row", "文本资源");
            Assert.Empty(ByClass(textRow, "mcp-resource-preview"));

            // 二进制 blob 占位
            var binRow = RowWith(root, "mcp-resource-row", "二进制资源");
            Assert.True(Click(root, ByClass(binRow, "mcp-resource-read").Single()));
            WaitUntil(root, () => host.ResourceReadCalls == 2 && !store.McpResourceLoading.Value && store.McpResourcePreview.Value is not null);
            binRow = RowWith(root, "mcp-resource-row", "二进制资源");
            Assert.Contains("二进制内容，无法以文本预览", TreeText(ByClass(binRow, "mcp-preview-binary").Single()));
            Assert.Contains("二进制", TreeText(ByClass(binRow, "mcp-preview-badge").Single()));
            Assert.Contains("image/png", TreeText(ByClass(binRow, "mcp-preview-mime").Single()));
            Assert.Empty(ByClass(binRow, "mcp-preview-text"));

            // 错误展示并清空 loading / 预览
            var errRow = RowWith(root, "mcp-resource-row", "错误资源");
            Assert.True(Click(root, ByClass(errRow, "mcp-resource-read").Single()));
            WaitUntil(root, () => host.ResourceReadCalls == 3 && !store.McpResourceLoading.Value && store.McpResourceError.Value.Length > 0);
            errRow = RowWith(root, "mcp-resource-row", "错误资源");
            Assert.Contains("连接超时", TreeText(ByClass(errRow, "mcp-preview-error").Single()));
            Assert.Null(store.McpResourcePreview.Value);
            Assert.False(store.McpResourceLoading.Value);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void Panel_GetsPrompt_WithDeclaredArgumentsAndShowsMessages()
    {
        var host = new ProbeFakeHost();
        host.AddServer(Server("ctx", "local"));
        host.ProbeHandler = (server, ct) => Task.FromResult(ReadTestProbe(server));
        var gate = new TaskCompletionSource<McpPromptResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0;
        host.GetPromptHandler = async (server, name, args, ct) =>
        {
            int attempt = Interlocked.Increment(ref attempts);
            if (attempt == 1) return await gate.Task.ConfigureAwait(false);
            return McpPromptResult.Failure("获取提示失败：boom");
        };

        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        try
        {
            var row = RowWith(root, "extensions-mcp-row", "ctx");
            Assert.True(Click(root, ByClass(row, "mcp-probe-btn").Single()));
            WaitUntil(root, () => store.CurrentMcpProbe("ctx") is not null && store.McpProbeBusy.Value.Length == 0);
            row = RowWith(root, "extensions-mcp-row", "ctx");
            Assert.True(Click(root, ByClass(row, "mcp-tools-toggle").Single()));
            row = RowWith(root, "extensions-mcp-row", "ctx");
            Assert.True(Click(root, ByClass(row, "mcp-detail-tab-prompts").Single()));
            row = RowWith(root, "extensions-mcp-row", "ctx");
            var promptRow = RowWith(root, "mcp-prompt-row", "explain");
            Assert.Equal(2, ByClass(promptRow, "mcp-prompt-arg-input").Count);
            Assert.Contains("libraryId", TreeText(promptRow));
            Assert.Contains("版本", TreeText(promptRow));
            Assert.Contains("获取提示", TreeText(ByClass(promptRow, "mcp-prompt-get").Single()));

            void TypeInto(Element el, string text)
            {
                var input = Assert.IsType<InputElement>(el);
                Assert.True(input.Focus());
                Frames(root, 2);
                input.SelectAll();
                root.Input.DispatchTextInput(text);
                Frames(root, 3);
            }
            promptRow = RowWith(root, "mcp-prompt-row", "explain");
            TypeInto(ByClass(promptRow, "mcp-prompt-arg-input")[0], "react");
            promptRow = RowWith(root, "mcp-prompt-row", "explain");
            TypeInto(ByClass(promptRow, "mcp-prompt-arg-input")[1], "18");
            Assert.Equal("react", store.McpPromptArgumentValue("ctx", "explain", "libraryId"));
            Assert.Equal("18", store.McpPromptArgumentValue("ctx", "explain", "version"));

            promptRow = RowWith(root, "mcp-prompt-row", "explain");
            Assert.True(Click(root, ByClass(promptRow, "mcp-prompt-get").Single()));
            WaitUntil(root, () => host.PromptGetCalls == 1 && store.McpPromptLoading.Value);
            Assert.Equal("explain", host.LastPromptName);
            Assert.NotNull(host.LastPromptArguments);
            Assert.Equal("react", host.LastPromptArguments!["libraryId"]);
            Assert.Equal("18", host.LastPromptArguments!["version"]);
            promptRow = RowWith(root, "mcp-prompt-row", "explain");
            Assert.Contains("正在获取提示内容", TreeText(ByClass(promptRow, "mcp-preview-status").Single()));
            Assert.Contains("获取中", TreeText(ByClass(promptRow, "mcp-prompt-get").Single()));

            gate.SetResult(new McpPromptResult("解释文档库",
            [
                new McpPromptMessage("user", "请解释 react 18"),
                new McpPromptMessage("assistant", "这是文档库说明"),
                new McpPromptMessage("user", "[图片内容：image/png，无法以文本预览]", "image"),
            ], true, string.Empty));
            WaitUntil(root, () => !store.McpPromptLoading.Value && store.McpPromptPreview.Value is not null);
            promptRow = RowWith(root, "mcp-prompt-row", "explain");
            Assert.Contains("解释文档库", TreeText(ByClass(promptRow, "mcp-prompt-result-desc").Single()));
            var messages = ByClass(promptRow, "mcp-prompt-message");
            Assert.Equal(3, messages.Count);
            Assert.Contains("请解释 react 18", TreeText(messages[0]));
            Assert.Contains("用户", TreeText(ByClass(messages[0], "mcp-prompt-role").Single()));
            Assert.Contains("助手", TreeText(ByClass(messages[1], "mcp-prompt-role").Single()));
            Assert.Contains("这是文档库说明", TreeText(messages[1]));
            Assert.Contains("image", TreeText(messages[2]));
            Assert.Contains("已截断", TreeText(ByClass(promptRow, "mcp-preview-truncated").Single()));

            Assert.True(Click(root, ByClass(promptRow, "mcp-preview-close").Single()));
            Assert.Null(store.McpPromptPreview.Value);
            Assert.False(store.McpPromptLoading.Value);
            promptRow = RowWith(root, "mcp-prompt-row", "explain");
            Assert.Empty(ByClass(promptRow, "mcp-prompt-preview"));

            // 再次获取：错误展示
            Assert.True(Click(root, ByClass(promptRow, "mcp-prompt-get").Single()));
            WaitUntil(root, () => host.PromptGetCalls == 2 && !store.McpPromptLoading.Value && store.McpPromptError.Value.Length > 0);
            promptRow = RowWith(root, "mcp-prompt-row", "explain");
            Assert.Contains("boom", TreeText(ByClass(promptRow, "mcp-preview-error").Single()));
            Assert.Null(store.McpPromptPreview.Value);
            Assert.False(store.McpPromptLoading.Value);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public async Task Store_McpReadConcurrentGuard_AndCloseCancelsLateResult()
    {
        var host = new ProbeFakeHost();
        host.AddServer(Server("ctx", "local"));
        var slowGate = new TaskCompletionSource<McpResourceReadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.ReadResourceHandler = async (server, uri, ct) =>
        {
            if (uri == "res://slow") return await slowGate.Task.ConfigureAwait(false);
            return new McpResourceReadResult([new McpResourceContent(uri, "text/plain", "fast", false, false, 4)], string.Empty);
        };
        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        try
        {
            var first = store.ReadMcpResourceAsync("ctx", "res://slow");
            WaitUntil(root, () => host.ResourceReadCalls == 1 && store.McpResourceLoading.Value);
            Assert.True(store.McpResourceLoading.Value);

            // 并发守卫：资源读取进行中，另一次读取与提示获取都被拦截
            var blockedRead = await store.ReadMcpResourceAsync("ctx", "res://other");
            Assert.Null(blockedRead);
            Assert.Equal(AppStore.McpCallBusyMessage, store.McpResourceError.Value);
            var blockedPrompt = await store.GetMcpPromptAsync("ctx", "explain", new Dictionary<string, string>());
            Assert.Null(blockedPrompt);
            Assert.Equal(AppStore.McpCallBusyMessage, store.McpPromptError.Value);
            Assert.Equal(1, host.ResourceReadCalls);

            // 关闭预览：取消并清理状态，迟到结果被丢弃
            store.CloseMcpResourcePreview();
            Assert.False(store.McpResourceLoading.Value);
            Assert.Equal(string.Empty, store.McpResourcePreviewServer.Value);
            Assert.Equal(string.Empty, store.McpResourcePreviewUri.Value);
            Assert.Null(store.McpResourcePreview.Value);
            slowGate.SetResult(new McpResourceReadResult([new McpResourceContent("res://slow", "text/plain", "late", false, false, 4)], string.Empty));
            var late = await first;
            Assert.Null(late);
            Assert.Null(store.McpResourcePreview.Value);
            Assert.False(store.McpResourceLoading.Value);

            // 释放后可以再次读取
            var fast = await store.ReadMcpResourceAsync("ctx", "res://fast");
            Assert.NotNull(fast);
            Assert.True(fast!.IsOk);
            Assert.Equal("res://fast", store.McpResourcePreviewUri.Value);
            Assert.Equal("fast", store.McpResourcePreview.Value!.Primary!.Text);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public async Task Store_McpReadUnsupportedHost_ReportsErrorAndToast()
    {
        var host = new ExtensionsOnlyHost();
        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        try
        {
            Assert.False(store.CanProbeMcp);
            var result = await store.ReadMcpResourceAsync("local-only", "res://x");
            Assert.Null(result);
            Assert.Equal(AppStore.McpCallUnsupportedMessage, store.McpResourceError.Value);
            Assert.Contains("不支持", store.Toast.Value);
            var prompt = await store.GetMcpPromptAsync("local-only", "explain");
            Assert.Null(prompt);
            Assert.Equal(AppStore.McpCallUnsupportedMessage, store.McpPromptError.Value);
        }
        finally
        {
            store.Dispose();
        }
    }
}
