using System;
using System.Collections.Generic;
using System.Linq;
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

public sealed class AcpConfigTests
{
    sealed class FakeAcpHost : IHostServices
    {
        readonly DemoHostServices _inner = new("FakeDesktop");

        public Func<string, string, string, string, string, AcpConfigChangeResult>? ConfigHandler { get; set; }
        public int ConfigCalls;
        public string? LastBackendId;
        public string? LastWorkspace;
        public string? LastSessionId;
        public string? LastConfigId;
        public string? LastValue;

        public string HostName => "FakeDesktop";
        public bool CanRunProcesses => true;
        public string DefaultWorkspace => @"F:\fake\ws";

        public IReadOnlyList<BackendInfo> DetectBackends() =>
        [
            new(AgentEventParser.BackendDemo, "Demo 离线脚本", "内置", "demo", "演示", true, "内置 v1", true),
            new(AgentEventParser.BackendOpenCode, "OpenCode", "ACP Agent", "opencode", "opencode acp", true, "opencode 2.6.6"),
        ];

        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct) =>
            throw new InvalidOperationException("not used");

        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct)
        {
            ConfigCalls++;
            LastBackendId = backendId;
            LastWorkspace = workspace;
            LastSessionId = sessionId;
            LastConfigId = configId;
            LastValue = value;
            if (ConfigHandler is not null)
                return Task.FromResult(ConfigHandler(backendId, workspace, sessionId, configId, value));
            return Task.FromResult(new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "未配置结果"));
        }

        public Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct) => _inner.RunShellAsync(command, cwd, onLine, ct);
        public Task<string?> PickFolderAsync() => _inner.PickFolderAsync();
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void AttachPlatform(PlatformServices platform) { }
        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) => _inner.ListWorkspaceFilesAsync(workspace, ct);
        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) => _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);

        public bool SupportsAutoUpdate => false;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct) => Task.FromResult(new UpdateCheckResult(false, false, null, "unsupported"));
        public Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct) => Task.FromResult(new UpdateDownloadResult(false, string.Empty, string.Empty, "unsupported"));
        public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) => Task.FromResult(false);
        public void ExitForRestart() { }
    }

    static IReadOnlyList<AcpConfigOption> SampleOptions(string mode = "build", string effort = "default")
    {
        return
        [
            new AcpConfigOption("model", "Model", "model", "select", "deepseek/deepseek-v4-pro",
            [
                new AcpConfigOptionValue("deepseek/deepseek-v4-pro", "DeepSeek / DeepSeek V4 Pro"),
                new AcpConfigOptionValue("deepseek/deepseek-flash", "DeepSeek / DeepSeek V4.1 Flash"),
            ]),
            new AcpConfigOption("effort", "Effort", "thought_level", "select", effort,
            [
                new AcpConfigOptionValue("low", "Low"),
                new AcpConfigOptionValue("high", "High"),
                new AcpConfigOptionValue("default", "Default"),
            ]),
            new AcpConfigOption("mode", "Session Mode", "mode", "select", mode,
            [
                new AcpConfigOptionValue("build", "Build", "The default agent."),
                new AcpConfigOptionValue("plan", "Plan", "Read-only planning."),
            ]),
        ];
    }

    static IReadOnlyList<AcpAvailableCommand> SampleCommands(int count = 3)
    {
        var list = new List<AcpAvailableCommand>();
        for (int i = 0; i < count; i++)
            list.Add(new AcpAvailableCommand(i == 0 ? "init" : "cmd" + i, "description " + i));
        return list;
    }

    static (AppStore Store, ChatSession Session, FakeAcpHost Host) MakeOpencodeSession()
    {
        var host = new FakeAcpHost();
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, host);
        var s = store.NewSession();
        Assert.Equal(AgentEventParser.BackendOpenCode, s.BackendId);
        store.ApplyEvent(s, new AgentEvent(AgentEventKind.SessionInit, ExternalSessionId: "ses_1", Model: "deepseek/deepseek-v4-pro", ConfigOptions: SampleOptions()));
        return (store, s, host);
    }

    static void WaitUntil(Func<bool> condition, int timeoutMs = 2000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            Thread.Sleep(10);
        Assert.True(condition(), "condition not met within timeout");
    }

    static IEnumerable<Element> All(Element root)
    {
        foreach (var child in root.ElementChildren)
        {
            yield return child;
            foreach (var d in All(child)) yield return d;
        }
    }

    static List<Element> ByClass(Element root, string cls) => All(root).Where(e => e.Classes.Contains(cls)).ToList();

    [Fact]
    public void ApplyEvent_StoresConfigOptionsModelAndCommands()
    {
        var (store, s, _) = MakeOpencodeSession();
        Assert.Equal(3, s.ConfigOptions.Value.Count);
        Assert.Equal("deepseek-v4-pro", s.Model.Value);

        store.ApplyEvent(s, new AgentEvent(AgentEventKind.ConfigOptions, ConfigOptions: SampleOptions(mode: "plan", effort: "high")));
        Assert.Equal("plan", s.ConfigOptions.Value.Single(o => o.Id == "mode").CurrentValue);
        Assert.Equal("high", s.ConfigOptions.Value.Single(o => o.Id == "effort").CurrentValue);

        store.ApplyEvent(s, new AgentEvent(AgentEventKind.AvailableCommands, Commands: SampleCommands()));
        Assert.Equal(3, s.Commands.Value.Count);
        Assert.Equal("init", s.Commands.Value[0].Name);
        Assert.Equal("description 0", s.Commands.Value[0].Description);

        store.ApplyEvent(s, new AgentEvent(AgentEventKind.AvailableCommands, Commands: SampleCommands(250)));
        Assert.Equal(AppStore.MaxSessionCommands, s.Commands.Value.Count);
    }

    [Fact]
    public async Task SetAcpConfigOption_Success_UpdatesStateModelAndToast()
    {
        var (store, s, host) = MakeOpencodeSession();
        host.ConfigHandler = (backend, ws, sid, cid, value) =>
            new AcpConfigChangeResult(true, SampleOptions(mode: value), string.Empty);

        await store.SetAcpConfigOptionAsync(s, "mode", "plan");

        Assert.Equal(1, host.ConfigCalls);
        Assert.Equal(AgentEventParser.BackendOpenCode, host.LastBackendId);
        Assert.Equal(s.Workspace.Value, host.LastWorkspace);
        Assert.Equal("ses_1", host.LastSessionId);
        Assert.Equal("mode", host.LastConfigId);
        Assert.Equal("plan", host.LastValue);
        Assert.Equal("plan", s.ConfigOptions.Value.Single(o => o.Id == "mode").CurrentValue);
        Assert.Equal("deepseek-v4-pro", s.Model.Value);
        Assert.Contains("Plan", store.Toast.Value);
        Assert.Equal("ok", store.ToastKind.Value);
    }

    [Fact]
    public async Task SetAcpConfigOption_Failure_KeepsStateAndShowsErrorToast()
    {
        var (store, s, host) = MakeOpencodeSession();
        host.ConfigHandler = (_, _, _, _, _) => new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "无法恢复会话");

        await store.SetAcpConfigOptionAsync(s, "mode", "plan");

        Assert.Equal("build", s.ConfigOptions.Value.Single(o => o.Id == "mode").CurrentValue);
        Assert.Equal("无法恢复会话", store.Toast.Value);
        Assert.Equal("warn", store.ToastKind.Value);
    }

    [Fact]
    public async Task SetAcpConfigOption_Running_DoesNotCallHost()
    {
        var (store, s, host) = MakeOpencodeSession();
        s.Status.Value = SessionStatus.Running;

        await store.SetAcpConfigOptionAsync(s, "mode", "plan");

        Assert.Equal(0, host.ConfigCalls);
        Assert.Contains("等待本轮完成", store.Toast.Value);
    }

    [Fact]
    public async Task SetAcpConfigOption_BeforeExternalSession_ShowsGuidance()
    {
        var (store, s, host) = MakeOpencodeSession();
        s.ExternalSessionId = string.Empty;

        await store.SetAcpConfigOptionAsync(s, "mode", "plan");

        Assert.Equal(0, host.ConfigCalls);
        Assert.Contains("先发送一条消息", store.Toast.Value);
    }

    [Fact]
    public async Task SetAcpConfigOption_DemoBackend_IsUnsupported()
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, new DemoHostServices("Headless"));
        var s = store.NewSession();

        await store.SetAcpConfigOptionAsync(s, "mode", "plan");

        Assert.Contains("不支持", store.Toast.Value);
    }

    [Fact]
    public void Persistence_RoundTripsConfigOptions_AndRemainsBackwardCompatible()
    {
        var (store1, s, _) = MakeOpencodeSession();
        store1.ApplyEvent(s, new AgentEvent(AgentEventKind.ConfigOptions, ConfigOptions: SampleOptions(mode: "plan")));
        string json = store1.SerializeSessionsForTest()!;

        var store2 = new AppStore { SkipDemoDelay = true };
        store2.AttachPreferences(null, new DemoHostServices("Headless"));
        Assert.True(store2.RestoreSessionsFromJson(json));
        var restored = Assert.Single(store2.Sessions.Value, x => x.Id == s.Id);
        Assert.Equal(3, restored.ConfigOptions.Value.Count);
        var mode = restored.ConfigOptions.Value.Single(o => o.Id == "mode");
        Assert.Equal("plan", mode.CurrentValue);
        var plan = mode.Options.Single(v => v.Value == "plan");
        Assert.Equal("Plan", plan.Name);
        Assert.Equal("Read-only planning.", plan.Description);

        // 旧版本 JSON 不含 configOptions：仍可正常恢复为空列表。
        var store3 = new AppStore { SkipDemoDelay = true };
        store3.AttachPreferences(null, new DemoHostServices("Headless"));
        Assert.True(store3.RestoreSessionsFromJson("""{"version":1,"sessions":[{"id":"s_old","backendId":"opencode","title":"旧会话"}]}"""));
        Assert.Empty(Assert.Single(store3.Sessions.Value, x => x.Id == "s_old").ConfigOptions.Value);
    }

    [Fact]
    public void HeadlessUi_RendersConfigChips_PopoverSelection_AndSlashCommandSuggestions()
    {
        var (store, s, host) = MakeOpencodeSession();
        host.ConfigHandler = (_, _, _, _, value) =>
            new AcpConfigChangeResult(true, SampleOptions(mode: value), string.Empty);
        store.ApplyEvent(s, new AgentEvent(AgentEventKind.AvailableCommands, Commands: SampleCommands()));

        var root = new UIRoot();
        var view = new MainView { Store = store };
        root.Mount(view);
        for (int i = 0; i < 3; i++) root.RunFrame();

        var chips = ByClass(root.RootElement, "cfg-chip");
        Assert.Equal(3, chips.Count);
        var chipText = string.Join(" | ", chips.Select(c => c.TextContent));
        Assert.Contains("模型", chipText);
        Assert.Contains("思考", chipText);
        Assert.Contains("模式", chipText);
        Assert.Contains("Build", chipText);

        // 点「模式」chip 打开弹层，展示选项并选中 Plan。
        var modeChip = chips[2];
        Assert.True(root.Input.DispatchClick(modeChip));
        for (int i = 0; i < 3; i++) root.RunFrame();
        var opts = ByClass(root.RootElement, "cfg-opt");
        Assert.Equal(2, opts.Count);
        Assert.Contains("Read-only planning.", opts[1].TextContent);
        Assert.True(root.Input.DispatchClick(opts[1]));
        for (int i = 0; i < 3; i++) root.RunFrame();
        WaitUntil(() => s.ConfigOptions.Value.Single(o => o.Id == "mode").CurrentValue == "plan");
        Assert.Equal("plan", s.ConfigOptions.Value.Single(o => o.Id == "mode").CurrentValue);
        Assert.Empty(ByClass(root.RootElement, "cfg-opt"));
        for (int i = 0; i < 2; i++) root.RunFrame();
        Assert.Contains("Plan", string.Join(" | ", ByClass(root.RootElement, "cfg-chip").Select(c => c.TextContent)));

        // 点 composer 的「/」按钮 → 出现内置 + Agent 合并命令建议；点 Agent 的 /init → 建议收起（草稿变成 "/init "）。
        var pane = ByClass(root.RootElement, "chat-pane").First(p => ByClass(p, "cfg-chip").Count > 0);
        var slashBtn = Assert.Single(ByClass(pane, "composer-slash-btn"));
        Assert.True(root.Input.DispatchClick(slashBtn));
        for (int i = 0; i < 3; i++) root.RunFrame();
        var items = ByClass(root.RootElement, "cmd-suggest-item");
        Assert.True(items.Count >= 10);
        Assert.Contains("内置", items[0].TextContent);
        Assert.Contains("/model", string.Join(" | ", items.Select(c => c.TextContent)));
        var initItem = items.First(c => c.TextContent.Contains("/init"));
        Assert.Contains("Agent", initItem.TextContent);
        Assert.True(root.Input.DispatchClick(initItem));
        for (int i = 0; i < 3; i++) root.RunFrame();
        Assert.Empty(ByClass(root.RootElement, "cmd-suggest-item"));
    }
}
