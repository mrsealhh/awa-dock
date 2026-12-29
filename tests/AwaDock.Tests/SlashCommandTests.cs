using System;
using System.Collections.Generic;
using System.Diagnostics;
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

public sealed class SlashCommandTests
{
    sealed class FakeSlashHost : IHostServices
    {
        readonly DemoHostServices _inner = new("FakeDesktop");

        public Func<string, string, string, string, string, AcpConfigChangeResult>? ConfigHandler { get; set; }
        public int ConfigCalls;
        public string LastBackendId = string.Empty;
        public string LastWorkspace = string.Empty;
        public string LastSessionId = string.Empty;
        public string LastConfigId = string.Empty;
        public string LastValue = string.Empty;
        public int RunCalls;
        public AgentRunRequest? LastRun;

        public string HostName => "FakeDesktop";
        public bool CanRunProcesses => true;
        public string DefaultWorkspace => @"F:\fake\ws";

        public IReadOnlyList<BackendInfo> DetectBackends() =>
        [
            new(AgentEventParser.BackendDemo, "Demo 离线脚本", "内置", "demo", "演示", true, "内置 v1", true),
            new(AgentEventParser.BackendOpenCode, "OpenCode", "ACP Agent", "opencode", "opencode acp", true, "opencode 2.6.6"),
        ];

        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct)
        {
            RunCalls++;
            LastRun = request;
            return Task.CompletedTask;
        }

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

    static IReadOnlyList<AcpConfigOption> SampleOptions(
        string model = "deepseek/deepseek-v4-pro",
        string mode = "build",
        string effort = "default")
    {
        return
        [
            new AcpConfigOption("model", "Model", "model", "select", model,
            [
                new AcpConfigOptionValue("deepseek/deepseek-v4-pro", "DeepSeek / DeepSeek V4 Pro"),
                new AcpConfigOptionValue("deepseek/deepseek-flash", "DeepSeek / DeepSeek V4.1 Flash"),
                new AcpConfigOptionValue("anthropic/claude-sonnet-4", "Claude Sonnet 4"),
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

    static IReadOnlyList<AcpConfigOption> OptionsWith(string configId, string value) =>
        SampleOptions().Select(o => string.Equals(o.Id, configId, StringComparison.Ordinal)
            ? o with { CurrentValue = value }
            : o).ToList();

    static IReadOnlyList<AcpAvailableCommand> SampleCommands() =>
    [
        new AcpAvailableCommand("init", "Initialize repository"),
        new AcpAvailableCommand("cmd1", "Agent command 1"),
        new AcpAvailableCommand("cmd2", "Agent command 2"),
    ];

    static (AppStore Store, ChatSession Session, FakeSlashHost Host) MakeOpencodeSession(bool withConfig = true)
    {
        var host = new FakeSlashHost();
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, host);
        var s = store.NewSession();
        Assert.Equal(AgentEventParser.BackendOpenCode, s.BackendId);
        if (withConfig)
        {
            store.ApplyEvent(s, new AgentEvent(AgentEventKind.SessionInit,
                ExternalSessionId: "ses_1234567890abcdef",
                Model: "deepseek/deepseek-v4-pro",
                ConfigOptions: SampleOptions()));
        }
        return (store, s, host);
    }

    static void WaitUntil(Func<bool> condition, int timeoutMs = 3000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            Thread.Sleep(10);
        Assert.True(condition(), "condition not met within timeout");
    }

    static string LastNotice(ChatSession s)
    {
        for (int i = s.Items.Value.Count - 1; i >= 0; i--)
        {
            if (s.Items.Value[i].Kind == ItemKind.Notice) return s.Items.Value[i].Text;
        }
        return string.Empty;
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

    static Element ActivePane(Element root)
    {
        var panes = ByClass(root, "chat-pane");
        if (panes.Count == 0) return root;
        foreach (var pane in panes)
        {
            if (ByClass(pane, "cfg-chip").Count > 0) return pane;
        }
        return panes[^1];
    }

    static Element Pane(UIRoot root) => ActivePane(root.RootElement);

    static Element? CommandRow(Element root, string slashName) =>
        ByClass(root, "cmd-suggest-item").FirstOrDefault(r =>
            ByClass(r, "cmd-suggest-name").Any(n => string.Equals(n.TextContent.Trim(), slashName, StringComparison.Ordinal)));

    static Element? ParamRow(Element root, string label) =>
        ByClass(root, "cmd-suggest-param").FirstOrDefault(r =>
            ByClass(r, "cmd-suggest-name").Any(n => string.Equals(n.TextContent.Trim(), label, StringComparison.Ordinal)));

    static void Frames(UIRoot root, int count = 3)
    {
        for (int i = 0; i < count; i++) root.RunFrame();
    }

    static (UIRoot Root, MainView View) Mount(AppStore store)
    {
        var root = new UIRoot();
        var view = new MainView { Store = store };
        root.Mount(view);
        Frames(root);
        return (root, view);
    }

    static void PressKey(UIRoot root, PhysicalKey key, string logical)
    {
        var ev = new RawKeyEvent(RawKeyEventType.Down, key, KeyModifiers.None, false, 0, TimeSpan.Zero, logical);
        root.Input.DispatchKey(in ev, logical);
    }

    static void TypeComposer(UIRoot root, string text)
    {
        var composer = Assert.IsType<InputElement>(Assert.Single(ByClass(Pane(root), "composer-text")));
        Assert.True(composer.Focus());
        Frames(root, 1);
        composer.SelectAll();
        root.Input.DispatchTextInput(text);
        Frames(root, 2);
    }

    // ---------------------------------------------------------------- /model

    [Fact]
    public void Model_NoArgs_ListsOptionsWithCurrentMarker_AndNeverCallsAgent()
    {
        var (store, s, host) = MakeOpencodeSession();
        string title = s.Title.Value;

        store.Send(s, "/model");

        WaitUntil(() => LastNotice(s).Contains("可用模型"));
        string notice = LastNotice(s);
        Assert.Contains("1. DeepSeek / DeepSeek V4 Pro — deepseek/deepseek-v4-pro", notice);
        Assert.Contains("（当前）", notice);
        Assert.Contains("2. DeepSeek / DeepSeek V4.1 Flash — deepseek/deepseek-flash", notice);
        Assert.Contains("3. Claude Sonnet 4 — anthropic/claude-sonnet-4", notice);
        Assert.Contains("/model", notice);
        Assert.Equal(0, host.ConfigCalls);
        Assert.Equal(0, host.RunCalls);
        Assert.Equal(title, s.Title.Value);
        Assert.DoesNotContain(s.Items.Value, i => i.Kind == ItemKind.User);
    }

    [Fact]
    public void Model_SwitchByIndex_CallsHost_UpdatesStateModelToastAndChipData()
    {
        var (store, s, host) = MakeOpencodeSession();
        host.ConfigHandler = (_, _, _, cid, val) => new AcpConfigChangeResult(true, OptionsWith(cid, val), string.Empty);

        store.Send(s, "/model 2");

        WaitUntil(() => s.ConfigOptions.Value.Single(o => o.Id == "model").CurrentValue == "deepseek/deepseek-flash");
        Assert.Equal(1, host.ConfigCalls);
        Assert.Equal(AgentEventParser.BackendOpenCode, host.LastBackendId);
        Assert.Equal(s.Workspace.Value, host.LastWorkspace);
        Assert.Equal("ses_1234567890abcdef", host.LastSessionId);
        Assert.Equal("model", host.LastConfigId);
        Assert.Equal("deepseek/deepseek-flash", host.LastValue);
        Assert.Equal("deepseek-flash", s.Model.Value);
        Assert.Contains("已切换 模型", LastNotice(s));
        Assert.Contains("DeepSeek V4.1 Flash", LastNotice(s));
        Assert.Contains("已切换", store.Toast.Value);
        Assert.Equal("ok", store.ToastKind.Value);
        Assert.Equal("新会话", s.Title.Value);
        Assert.DoesNotContain(s.Items.Value, i => i.Kind == ItemKind.User);
        Assert.Equal(0, host.RunCalls);
    }

    [Fact]
    public void Model_SwitchByValue_AndByName_Work()
    {
        var (store1, s1, host1) = MakeOpencodeSession();
        host1.ConfigHandler = (_, _, _, cid, val) => new AcpConfigChangeResult(true, OptionsWith(cid, val), string.Empty);
        store1.Send(s1, "/model deepseek/deepseek-flash");
        WaitUntil(() => s1.ConfigOptions.Value.Single(o => o.Id == "model").CurrentValue == "deepseek/deepseek-flash");
        Assert.Equal("deepseek/deepseek-flash", host1.LastValue);

        var (store2, s2, host2) = MakeOpencodeSession();
        host2.ConfigHandler = (_, _, _, cid, val) => new AcpConfigChangeResult(true, OptionsWith(cid, val), string.Empty);
        store2.Send(s2, "/model DeepSeek / DeepSeek V4.1 Flash");
        WaitUntil(() => s2.ConfigOptions.Value.Single(o => o.Id == "model").CurrentValue == "deepseek/deepseek-flash");
        Assert.Equal("deepseek/deepseek-flash", host2.LastValue);
        Assert.Equal("deepseek-flash", s2.Model.Value);
    }

    [Fact]
    public void Model_AmbiguousAndNotFound_ShowCandidatesWithoutCallingHost()
    {
        var (store, s, host) = MakeOpencodeSession();

        store.Send(s, "/model deepseek");
        WaitUntil(() => LastNotice(s).Contains("匹配到多个选项"));
        string ambiguous = LastNotice(s);
        Assert.Contains("deepseek/deepseek-v4-pro", ambiguous);
        Assert.Contains("deepseek/deepseek-flash", ambiguous);
        Assert.Equal(0, host.ConfigCalls);

        int before = s.Items.Value.Count;
        store.Send(s, "/model zzz-no-such-model");
        WaitUntil(() => s.Items.Value.Count > before && LastNotice(s).Contains("未找到匹配"));
        string notFound = LastNotice(s);
        Assert.Contains("anthropic/claude-sonnet-4", notFound);
        Assert.Equal(0, host.ConfigCalls);
        Assert.DoesNotContain(s.Items.Value, i => i.Kind == ItemKind.User);
    }

    [Fact]
    public void Model_AlreadyCurrent_DoesNotCallHost()
    {
        var (store, s, host) = MakeOpencodeSession();
        store.Send(s, "/model 1");
        Assert.Contains("已是", LastNotice(s));
        Assert.Equal(0, host.ConfigCalls);
    }

    [Fact]
    public void ConfigFailure_KeepsOriginalState_AndShowsReason()
    {
        var (store, s, host) = MakeOpencodeSession();
        host.ConfigHandler = (_, _, _, _, _) => new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "会话不可用");

        store.Send(s, "/model 2");

        WaitUntil(() => LastNotice(s).Contains("会话不可用"));
        Assert.Equal("deepseek/deepseek-v4-pro", s.ConfigOptions.Value.Single(o => o.Id == "model").CurrentValue);
        Assert.Equal("deepseek-v4-pro", s.Model.Value);
        Assert.Equal("会话不可用", store.Toast.Value);
        Assert.Equal("warn", store.ToastKind.Value);
        Assert.Contains("会话不可用", LastNotice(s));
    }

    [Fact]
    public void Model_MissingConfigOptions_AndMissingModelOption_GiveGuidance()
    {
        var (store, s, host) = MakeOpencodeSession(withConfig: false);
        store.Send(s, "/model 2");
        Assert.Contains("先发送一条消息", LastNotice(s));
        Assert.Contains("模型与账户", LastNotice(s));
        Assert.Equal(0, host.ConfigCalls);

        var (store2, s2, host2) = MakeOpencodeSession();
        s2.ConfigOptions.Value = [SampleOptions().Single(o => o.Id == "mode")];
        store2.Send(s2, "/model");
        Assert.Contains("没有模型项", LastNotice(s2));
        Assert.Contains("模型与账户", LastNotice(s2));
        Assert.Equal(0, host2.ConfigCalls);
    }

    [Fact]
    public void Model_BeforeExternalSession_GuidesToSendMessageFirst()
    {
        var (store, s, host) = MakeOpencodeSession();
        s.ExternalSessionId = string.Empty;
        store.Send(s, "/model 2");
        Assert.Contains("先发送一条消息建立 ACP 会话", LastNotice(s));
        Assert.Equal(0, host.ConfigCalls);
    }

    [Fact]
    public void ConfigCommands_WhileRunning_ShowWaitHint_WithoutCallingHost()
    {
        var (store, s, host) = MakeOpencodeSession();
        s.Status.Value = SessionStatus.Running;

        store.Send(s, "/model 2");
        Assert.Contains("正在运行", LastNotice(s));
        Assert.Contains("/stop", LastNotice(s));
        Assert.Equal(0, host.ConfigCalls);

        int count = s.Items.Value.Count;
        store.Send(s, "/mode plan");
        WaitUntil(() => s.Items.Value.Count > count);
        Assert.Contains("正在运行", LastNotice(s));

        count = s.Items.Value.Count;
        store.Send(s, "/thinking high");
        WaitUntil(() => s.Items.Value.Count > count);
        Assert.Contains("正在运行", LastNotice(s));
        Assert.Equal(0, host.ConfigCalls);
        Assert.DoesNotContain(s.Items.Value, i => i.Kind == ItemKind.User);
        Assert.Equal(0, host.RunCalls);
    }

    // ---------------------------------------------------------------- /mode /thinking

    [Fact]
    public void Mode_AndThinking_UseSameConfigHelper()
    {
        var (store, s, host) = MakeOpencodeSession();
        host.ConfigHandler = (_, _, _, cid, val) => new AcpConfigChangeResult(true, OptionsWith(cid, val), string.Empty);

        store.Send(s, "/mode plan");
        WaitUntil(() => s.ConfigOptions.Value.Single(o => o.Id == "mode").CurrentValue == "plan");
        Assert.Equal("mode", host.LastConfigId);
        Assert.Equal("plan", host.LastValue);
        Assert.Contains("已切换 模式：Plan", LastNotice(s));
        Assert.Equal("ok", store.ToastKind.Value);

        store.Send(s, "/thinking 2");
        WaitUntil(() => s.ConfigOptions.Value.Single(o => o.Id == "effort").CurrentValue == "high");
        Assert.Equal("effort", host.LastConfigId);
        Assert.Equal("high", host.LastValue);
        Assert.Contains("已切换 思考强度：High", LastNotice(s));
        Assert.Equal(2, host.ConfigCalls);
        Assert.DoesNotContain(s.Items.Value, i => i.Kind == ItemKind.User);
    }

    [Fact]
    public void Mode_AndThinking_MissingOption_GiveClearHint()
    {
        var (store, s, _) = MakeOpencodeSession();
        s.ConfigOptions.Value = [SampleOptions().Single(o => o.Id == "model")];

        store.Send(s, "/mode");
        Assert.Contains("未暴露会话模式", LastNotice(s));

        int count = s.Items.Value.Count;
        store.Send(s, "/thinking high");
        WaitUntil(() => s.Items.Value.Count > count);
        Assert.Contains("未暴露思考强度", LastNotice(s));
    }

    // ---------------------------------------------------------------- /session

    [Fact]
    public void Session_Info_ShowsSummaryAndTruncatedExternalId()
    {
        var (store, s, host) = MakeOpencodeSession();
        store.Send(s, "/session info");

        WaitUntil(() => LastNotice(s).Contains("当前会话"));
        string notice = LastNotice(s);
        Assert.Contains("标题：新会话", notice);
        Assert.Contains("后端：OpenCode", notice);
        Assert.Contains("模型：deepseek-v4-pro", notice);
        Assert.Contains("状态：空闲", notice);
        Assert.Contains("外部会话：ses_1234…cdef", notice);
        Assert.DoesNotContain("ses_1234567890abcdef", notice);
        Assert.Contains("工作区：F:\\fake\\ws", notice);
        Assert.Equal(0, host.RunCalls);
        Assert.Equal(0, host.ConfigCalls);
        Assert.DoesNotContain(s.Items.Value, i => i.Kind == ItemKind.User);

        int count = s.Items.Value.Count;
        store.Send(s, "/session");
        WaitUntil(() => s.Items.Value.Count > count);
        Assert.Contains("当前会话", LastNotice(s));
    }

    [Fact]
    public void Session_Rename_UpdatesTitle_AndEmptyTitleShowsUsage()
    {
        var (store, s, host) = MakeOpencodeSession();
        store.Send(s, "/session rename 我的研究主题");
        Assert.Equal("我的研究主题", s.Title.Value);
        Assert.Contains("已将会话重命名为：我的研究主题", LastNotice(s));
        Assert.Contains("已重命名会话", store.Toast.Value);
        Assert.Equal(0, host.RunCalls);
        Assert.DoesNotContain(s.Items.Value, i => i.Kind == ItemKind.User);

        int count = s.Items.Value.Count;
        store.Send(s, "/session rename");
        Assert.True(s.Items.Value.Count > count);
        Assert.Contains("用法：/session rename", LastNotice(s));
    }

    [Fact]
    public void Session_Archive_Archives_AndRunningArchiveIsGuarded()
    {
        var (store, s, host) = MakeOpencodeSession();
        s.Status.Value = SessionStatus.Running;
        store.Send(s, "/session archive");
        Assert.Contains("请先执行 /stop", LastNotice(s));
        Assert.False(s.Archived.Value);

        s.Status.Value = SessionStatus.Idle;
        int count = s.Items.Value.Count;
        store.Send(s, "/session archive");
        Assert.True(s.Archived.Value);
        Assert.Contains("已归档", LastNotice(s));
        Assert.Equal(0, host.RunCalls);
        Assert.DoesNotContain(s.Items.Value, i => i.Kind == ItemKind.User);

        store.Send(s, "/session archive");
        WaitUntil(() => s.Items.Value.Count > count + 1);
        Assert.Contains("已经归档", LastNotice(s));
    }

    [Fact]
    public void Session_Export_OpensExportDialog_AndUnknownSubcommandShowsUsage()
    {
        var (store, s, host) = MakeOpencodeSession();
        store.Send(s, "/session export");
        Assert.Equal("export", store.Dialog.Value);
        Assert.Equal(s.Id, store.ExportSessionId.Value);
        Assert.Contains("导出对话框", LastNotice(s));

        store.Send(s, "/session nonsense extra");
        Assert.Contains("用法：/session [info|rename <标题>|archive|export]", LastNotice(s));
        Assert.Equal(0, host.RunCalls);
        Assert.DoesNotContain(s.Items.Value, i => i.Kind == ItemKind.User);
    }

    // ---------------------------------------------------------------- /new /stop /help

    [Fact]
    public void New_CreatesAndOpensNewSession_WhileOldSessionGetsNotice()
    {
        var (store, s, host) = MakeOpencodeSession();
        int before = store.Sessions.Value.Count;
        store.Send(s, "/new");
        Assert.Equal(before + 1, store.Sessions.Value.Count);
        Assert.NotEqual(s.Id, store.ActiveChatId.Value);
        Assert.Contains(s.Items.Value, i => i.Kind == ItemKind.Notice && i.Text.Contains("已新建会话"));
        Assert.Contains("已新建会话", store.Toast.Value);
        Assert.DoesNotContain(s.Items.Value, i => i.Kind == ItemKind.User);
        Assert.Equal(0, host.RunCalls);
    }

    [Fact]
    public void Stop_CancelsRunningTurn_AndIdleGivesHint()
    {
        var (store, s, host) = MakeOpencodeSession();
        store.Send(s, "/stop");
        Assert.Contains("没有进行中的回合", LastNotice(s));

        using var cts = new CancellationTokenSource();
        s.Cts = cts;
        s.Status.Value = SessionStatus.Running;
        store.Send(s, "/stop");
        Assert.True(cts.IsCancellationRequested);
        Assert.Contains("已请求停止", LastNotice(s));
        Assert.Equal(0, host.RunCalls);
        Assert.DoesNotContain(s.Items.Value, i => i.Kind == ItemKind.User);
    }

    [Fact]
    public void Help_ListsAllLocalCommands_AndWorksWhileRunning()
    {
        var (store, s, host) = MakeOpencodeSession();
        s.Status.Value = SessionStatus.Running;
        store.Send(s, "/help");

        WaitUntil(() => LastNotice(s).Contains("本地斜杠命令"));
        string help = LastNotice(s);
        foreach (var def in SlashCommands.All)
            Assert.Contains("/" + def.Name, help);
        Assert.Contains("F1", help);
        Assert.Contains("快捷键帮助中心", help);
        Assert.Equal(0, host.RunCalls);
        Assert.Equal(0, host.ConfigCalls);
        Assert.DoesNotContain(s.Items.Value, i => i.Kind == ItemKind.User);
    }

    [Fact]
    public void Retry_ReusesLastPromptWithoutAddingUserBubble_AndEmptyShowsNotice()
    {
        var (store, s, host) = MakeOpencodeSession();
        store.Send(s, "/retry");
        WaitUntil(() => LastNotice(s).Contains("无法重试"));
        Assert.Equal(0, host.RunCalls);
        Assert.DoesNotContain(s.Items.Value, i => i.Kind == ItemKind.User);

        s.LastPrompt = "fix the flaky test";
        s.Status.Value = SessionStatus.Error;
        store.Send(s, "/retry");
        WaitUntil(() => host.RunCalls == 1 && LastNotice(s).Contains("正在重试"));
        Assert.Equal("fix the flaky test", host.LastRun!.Prompt);
        Assert.DoesNotContain(s.Items.Value, i => i.Kind == ItemKind.User && i.Text == "fix the flaky test");
        WaitUntil(() => s.Status.Value != SessionStatus.Running);
    }

    [Fact]
    public void Reconnect_LegacyHostFallsBackWithNotice_AndRunningIsBlocked()
    {
        var (store, s, host) = MakeOpencodeSession();
        store.Send(s, "/reconnect");
        WaitUntil(() => LastNotice(s).Contains("下一次发送时将自动重连"));
        Assert.Equal(0, host.RunCalls);

        s.Status.Value = SessionStatus.Running;
        int before = s.Items.Value.Count;
        store.Send(s, "/reconnect");
        WaitUntil(() => s.Items.Value.Count > before);
        Assert.Contains("请等待本轮完成", LastNotice(s));
        Assert.Equal(0, host.RunCalls);
    }

    [Fact]
    public void UnknownSlashAndNormalText_StillGoToAgent()
    {
        var (store, s, host) = MakeOpencodeSession(withConfig: false);
        store.Send(s, "/foo bar");
        WaitUntil(() => host.RunCalls == 1);
        Assert.Equal("/foo bar", host.LastRun!.Prompt);
        Assert.Contains(s.Items.Value, i => i.Kind == ItemKind.User && i.Text == "/foo bar");
        Assert.DoesNotContain(s.Items.Value, i => i.Kind == ItemKind.Notice && i.Text.Contains("本地"));

        WaitUntil(() => s.Status.Value != SessionStatus.Running);
        store.Send(s, "normal prompt");
        WaitUntil(() => host.RunCalls == 2);
        Assert.Equal("normal prompt", host.LastRun!.Prompt);
    }

    // ---------------------------------------------------------------- ChatPane UI

    [Fact]
    public void SlashUi_BuiltInsAvailableWithoutAgentCommands_MergeAndDedupeWithBadges()
    {
        var (store, s, _) = MakeOpencodeSession();
        Assert.Empty(s.Commands.Value);
        var (root, _) = Mount(store);

        var slashBtn = Assert.Single(ByClass(Pane(root), "composer-slash-btn"));
        Assert.True(root.Input.DispatchClick(slashBtn));
        Frames(root);

        var items = ByClass(Pane(root), "cmd-suggest-item");
        Assert.Equal(SlashCommands.All.Count, items.Count);
        Assert.NotNull(CommandRow(Pane(root), "/model"));
        Assert.NotNull(CommandRow(Pane(root), "/help"));
        Assert.Contains("内置", CommandRow(Pane(root), "/model")!.TextContent);

        store.ApplyEvent(s, new AgentEvent(AgentEventKind.AvailableCommands, Commands:
        [
            new AcpAvailableCommand("init", "Initialize repository"),
            new AcpAvailableCommand("model", "duplicate local"),
            new AcpAvailableCommand("cmd1", "Agent command 1"),
        ]));
        Frames(root);

        items = ByClass(Pane(root), "cmd-suggest-item");
        Assert.Equal(SlashCommands.All.Count + 2, items.Count);
        Assert.Equal(1, items.Count(i => ByClass(i, "cmd-suggest-name").Any(n => n.TextContent.Trim() == "/model")));
        var modelRow = CommandRow(Pane(root), "/model")!;
        Assert.Contains("内置", modelRow.TextContent);
        Assert.DoesNotContain("duplicate local", modelRow.TextContent);
        var initRow = CommandRow(Pane(root), "/init")!;
        Assert.Contains("Agent", initRow.TextContent);
        Assert.Contains("Initialize repository", initRow.TextContent);
    }

    [Fact]
    public void SlashUi_PrefixFilter_EscapeCloses_AndReopenWorks()
    {
        var (store, _, _) = MakeOpencodeSession();
        var (root, _) = Mount(store);

        TypeComposer(root, "/mo");
        var items = ByClass(Pane(root), "cmd-suggest-item");
        Assert.Equal(2, items.Count);
        Assert.NotNull(CommandRow(Pane(root), "/model"));
        Assert.NotNull(CommandRow(Pane(root), "/mode"));

        var composer = Assert.IsType<InputElement>(Assert.Single(ByClass(Pane(root), "composer-text")));
        Assert.True(composer.Focus());
        Frames(root, 1);
        PressKey(root, PhysicalKey.Escape, "Escape");
        Frames(root);
        Assert.Empty(ByClass(Pane(root), "cmd-suggest-item"));

        var slashBtn = Assert.Single(ByClass(Pane(root), "composer-slash-btn"));
        Assert.True(root.Input.DispatchClick(slashBtn));
        Frames(root);
        Assert.NotEmpty(ByClass(Pane(root), "cmd-suggest-item"));
    }

    [Fact]
    public void SlashUi_ModelParamSuggestions_FilterAndClickExecutes()
    {
        var (store, s, host) = MakeOpencodeSession();
        host.ConfigHandler = (_, _, _, cid, val) => new AcpConfigChangeResult(true, OptionsWith(cid, val), string.Empty);
        var (root, _) = Mount(store);

        TypeComposer(root, "/model ");
        var params0 = ByClass(Pane(root), "cmd-suggest-param");
        Assert.Equal(3, params0.Count);
        Assert.Contains("1.", params0[0].TextContent);
        Assert.Contains("DeepSeek / DeepSeek V4 Pro", params0[0].TextContent);
        Assert.Contains("deepseek/deepseek-v4-pro", params0[0].TextContent);
        Assert.Contains("当前", params0[0].TextContent);

        TypeComposer(root, "/model flash");
        var filtered = ByClass(Pane(root), "cmd-suggest-param");
        Assert.Single(filtered);
        Assert.Contains("2.", filtered[0].TextContent);
        Assert.Contains("DeepSeek V4.1 Flash", filtered[0].TextContent);

        Assert.True(root.Input.DispatchClick(filtered[0]));
        Frames(root);
        WaitUntil(() => s.ConfigOptions.Value.Single(o => o.Id == "model").CurrentValue == "deepseek/deepseek-flash");
        Assert.Equal(1, host.ConfigCalls);
        Assert.Equal("deepseek/deepseek-flash", host.LastValue);
        Assert.Equal("deepseek-flash", s.Model.Value);
        Frames(root, 4);
        Assert.Empty(ByClass(Pane(root), "cmd-suggest-item"));
        var chipText = string.Join(" | ", ByClass(Pane(root), "cfg-chip").Select(c => c.TextContent));
        Assert.Contains("模型", chipText);
        Assert.Contains("V4.1", chipText);
        Assert.Contains(s.Items.Value, i => i.Kind == ItemKind.Notice && i.Text.Contains("已切换 模型"));
        Assert.DoesNotContain(s.Items.Value, i => i.Kind == ItemKind.User);
    }

    [Fact]
    public void SlashUi_CommandClickFillsArgs_AndSessionSubcommandsWork()
    {
        var (store, s, _) = MakeOpencodeSession();
        var (root, _) = Mount(store);

        TypeComposer(root, "/");
        Assert.NotNull(CommandRow(Pane(root), "/session"));
        Assert.True(root.Input.DispatchClick(CommandRow(Pane(root), "/session")!));
        Frames(root);

        var sessionParams = ByClass(Pane(root), "cmd-suggest-param");
        Assert.Equal(4, sessionParams.Count);
        Assert.NotNull(ParamRow(Pane(root), "info"));
        Assert.NotNull(ParamRow(Pane(root), "rename"));
        Assert.NotNull(ParamRow(Pane(root), "archive"));
        Assert.NotNull(ParamRow(Pane(root), "export"));

        Assert.True(root.Input.DispatchClick(ParamRow(Pane(root), "info")!));
        Frames(root);
        Assert.Contains(s.Items.Value, i => i.Kind == ItemKind.Notice && i.Text.Contains("当前会话"));
        Assert.Empty(ByClass(Pane(root), "cmd-suggest-item"));

        TypeComposer(root, "/session ");
        Assert.True(root.Input.DispatchClick(ParamRow(Pane(root), "rename")!));
        Frames(root);
        Assert.Empty(ByClass(Pane(root), "cmd-suggest-param"));

        TypeComposer(root, "/mode ");
        Assert.Equal(2, ByClass(Pane(root), "cmd-suggest-param").Count);
        Assert.NotNull(ParamRow(Pane(root), "Build"));
        Assert.NotNull(ParamRow(Pane(root), "Plan"));

        TypeComposer(root, "/thinking ");
        Assert.Equal(3, ByClass(Pane(root), "cmd-suggest-param").Count);
        Assert.NotNull(ParamRow(Pane(root), "High"));
    }

    [Fact]
    public void SlashUi_ArrowNavigationEnterSelects_AndEnterStillSendsWithoutNavigation()
    {
        var (store, s, _) = MakeOpencodeSession();
        var (root, _) = Mount(store);

        TypeComposer(root, "/");
        var composer = Assert.IsType<InputElement>(Assert.Single(ByClass(Pane(root), "composer-text")));
        Assert.True(composer.Focus());
        Frames(root, 1);

        PressKey(root, PhysicalKey.ArrowDown, "ArrowDown");
        Frames(root);
        var selected = ByClass(Pane(root), "cmd-suggest-item").Where(e => e.Classes.Contains("is-selected")).ToList();
        Assert.Single(selected);
        Assert.Contains("/model", selected[0].TextContent);

        PressKey(root, PhysicalKey.Enter, "Enter");
        Frames(root);
        Assert.NotEmpty(ByClass(Pane(root), "cmd-suggest-param"));
        Assert.DoesNotContain(s.Items.Value, i => i.Kind == ItemKind.Notice);

        TypeComposer(root, "/help");
        composer = Assert.IsType<InputElement>(Assert.Single(ByClass(Pane(root), "composer-text")));
        Assert.True(composer.Focus());
        Frames(root, 1);
        PressKey(root, PhysicalKey.Enter, "Enter");
        Frames(root);
        WaitUntil(() => s.Items.Value.Any(i => i.Kind == ItemKind.Notice && i.Text.Contains("本地斜杠命令")));
        Assert.DoesNotContain(s.Items.Value, i => i.Kind == ItemKind.User);
    }
}
