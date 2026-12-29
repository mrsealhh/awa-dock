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

public sealed class AgentRecoveryTests
{
    class FakeHostBase : IHostServices
    {
        readonly DemoHostServices _inner = new("FakeDesktop");

        public bool Processes { get; set; } = true;
        public bool OpenCodeInstalled { get; set; } = true;
        public Func<AgentRunRequest, Action<AgentEvent>, CancellationToken, Task>? AgentHandler { get; set; }
        public int RunCalls;
        public AgentRunRequest? LastRequest;
        public List<string> Prompts { get; } = new();

        public string HostName => "FakeDesktop";
        public bool CanRunProcesses => Processes;
        public string DefaultWorkspace => @"F:\fake\ws";

        public virtual IReadOnlyList<BackendInfo> DetectBackends() =>
        [
            new(AgentEventParser.BackendOpenCode, "OpenCode", "ACP Agent", "opencode", "opencode acp",
                OpenCodeInstalled, OpenCodeInstalled ? "opencode 2.6.6" : "未安装"),
        ];

        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct)
        {
            RunCalls++;
            LastRequest = request;
            Prompts.Add(request.Prompt);
            if (AgentHandler is not null) return AgentHandler(request, onEvent, ct);
            onEvent(new AgentEvent(AgentEventKind.Text, Text: "ok", Delta: false));
            onEvent(new AgentEvent(AgentEventKind.Done, Text: "ok"));
            return Task.CompletedTask;
        }

        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) =>
            Task.FromResult(new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "unsupported"));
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

    sealed class FakeControlHost : FakeHostBase, IAcpConnectionControlHost
    {
        public Func<string, string, string?, AcpConnectionReconnectResult>? ReconnectHandler { get; set; }
        public int ReconnectCalls;
        public int ConnectedCheckCalls;
        public int DisconnectCalls;
        public string? LastReconnectBackend;
        public string? LastReconnectWorkspace;
        public string? LastReconnectExternalSessionId;

        public Task<AcpConnectionReconnectResult> ReconnectAcpSessionAsync(string backendId, string workspace, string? externalSessionId, CancellationToken ct)
        {
            ReconnectCalls++;
            LastReconnectBackend = backendId;
            LastReconnectWorkspace = workspace;
            LastReconnectExternalSessionId = externalSessionId;
            if (ReconnectHandler is not null)
                return Task.FromResult(ReconnectHandler(backendId, workspace, externalSessionId));
            return Task.FromResult(AcpConnectionReconnectResult.Success(resumedExistingSession: true));
        }

        public Task<bool> IsAcpSessionConnectedAsync(string backendId, string workspace, string? externalSessionId)
        {
            ConnectedCheckCalls++;
            return Task.FromResult(false);
        }

        public Task DisconnectAcpSessionAsync(string backendId, string workspace, string? externalSessionId, CancellationToken ct)
        {
            DisconnectCalls++;
            return Task.CompletedTask;
        }
    }

    static IReadOnlyList<AcpConfigOption> SampleOptions(string model = "vendor/deepseek-v4-pro", string mode = "build") =>
    [
        new AcpConfigOption("model", "Model", "model", "select", model,
        [
            new AcpConfigOptionValue("vendor/deepseek-v4-pro", "DeepSeek V4 Pro"),
            new AcpConfigOptionValue("vendor/deepseek-v4-flash", "DeepSeek V4 Flash"),
        ]),
        new AcpConfigOption("mode", "Session Mode", "mode", "select", mode,
        [
            new AcpConfigOptionValue("build", "Build"),
            new AcpConfigOptionValue("plan", "Plan"),
        ]),
    ];

    static (AppStore Store, ChatSession Session) Make(FakeHostBase host, bool withSession = true)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, host);
        var s = withSession ? store.NewSession() : null!;
        if (withSession) Assert.Equal(AgentEventParser.BackendOpenCode, s.BackendId);
        return (store, s);
    }

    static void WaitUntil(Func<bool> condition, int timeoutMs = 3000)
    {
        var sw = Stopwatch.StartNew();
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

    static void Frames(UIRoot root, int count = 3)
    {
        for (int i = 0; i < count; i++) root.RunFrame();
    }

    // ---------------------------------------------------------------- store: send / cancel / failure / retry

    [Fact]
    public void Send_RecordsTrimmedLastPrompt_AndSuccessSetsConnectedAndClearsRecovery()
    {
        var host = new FakeHostBase();
        var (store, s) = Make(host);

        store.Send(s, "  修复登录闪退  ");
        WaitUntil(() => s.Status.Value == SessionStatus.Done);

        Assert.Equal("修复登录闪退", s.LastPrompt);
        Assert.Single(host.Prompts);
        Assert.Equal("修复登录闪退", host.Prompts[0]);
        Assert.Equal(SessionStatus.Done, s.Status.Value);
        Assert.Equal(SessionConnectionState.Connected, s.Connection.Value);
        Assert.False(s.Interrupted.Value);
        Assert.Equal(string.Empty, s.RecoveryNotice.Value);
    }

    [Fact]
    public async Task Cancel_SetsIdleAndRecoveryNotice_ThenRetrySucceedsWithoutDuplicateBubbleOrTitleOverwrite()
    {
        var host = new FakeHostBase();
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.AgentHandler = async (_, _, ct) =>
        {
            started.TrySetResult(true);
            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
        };
        var (store, s) = Make(host);
        s.Title.Value = "自定义标题";

        store.Send(s, "运行一个长任务");
        WaitUntil(() => started.Task.IsCompleted);
        store.Stop(s);
        WaitUntil(() => s.Status.Value == SessionStatus.Idle);

        Assert.True(s.Interrupted.Value);
        Assert.Equal(store.T("chat.recovery.cancelled"), s.RecoveryNotice.Value);
        Assert.Equal(SessionStatus.Idle, s.Status.Value);
        Assert.Empty(s.PendingPermissions.Value);
        Assert.Single(s.Items.Value, i => i.Kind == ItemKind.User);
        Assert.Contains(s.Items.Value, i => i.Kind == ItemKind.Notice && i.Text == store.T("chat.recovery.cancelled.notice"));
        Assert.DoesNotContain(s.Items.Value, i => i.Kind == ItemKind.Error);
        Assert.True(store.CanRetryLastTurn(s));

        host.AgentHandler = null;
        Assert.True(await store.RetryLastTurnAsync(s));
        WaitUntil(() => s.Status.Value == SessionStatus.Done);

        Assert.Equal(2, host.RunCalls);
        Assert.All(host.Prompts, p => Assert.Equal("运行一个长任务", p));
        Assert.Equal("运行一个长任务", s.LastPrompt);
        Assert.Equal("自定义标题", s.Title.Value);
        Assert.Single(s.Items.Value, i => i.Kind == ItemKind.User);
        Assert.False(s.Interrupted.Value);
        Assert.Equal(string.Empty, s.RecoveryNotice.Value);
        Assert.Equal(SessionConnectionState.Connected, s.Connection.Value);
        Assert.Equal(SessionStatus.Done, s.Status.Value);
    }

    [Fact]
    public async Task Exception_ClassifiedErrorSetsRecoveryState_AndDiagnosticsRedactPromptAndSecrets()
    {
        const string prompt = "PRIVATE_PROMPT_XYZ_123";
        const string secret = "sk-testsecret1234567890";
        var host = new FakeHostBase
        {
            AgentHandler = (_, _, _) => Task.FromException(new InvalidOperationException($"broken pipe while writing; Authorization: Bearer {secret}")),
        };
        var (store, s) = Make(host);

        store.Send(s, " " + prompt + " ");
        WaitUntil(() => s.Status.Value == SessionStatus.Error);

        Assert.Equal(prompt, s.LastPrompt);
        Assert.True(s.Interrupted.Value);
        Assert.Equal(store.T("chat.recovery.connection"), s.RecoveryNotice.Value);
        Assert.Equal(SessionConnectionState.Error, s.Connection.Value);
        var errorItem = Assert.Single(s.Items.Value, i => i.Kind == ItemKind.Error);
        Assert.Contains("连接已中断", errorItem.Text);
        Assert.DoesNotContain(secret, errorItem.Text);

        var entries = store.DiagnosticEntries.Value;
        var recoveryEntry = Assert.Single(entries, e => e.Source == "recovery" && e.Detail.Contains("kind=Connection", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Error, recoveryEntry.Level);
        Assert.Equal(s.Id, recoveryEntry.SessionId);
        Assert.Contains("requestId=req-", recoveryEntry.Detail);
        Assert.Contains("turn.failed", recoveryEntry.Title);
        string allDiagnostics = string.Join("\n", entries.Select(e => e.Title + "\n" + e.Detail));
        Assert.DoesNotContain(prompt, allDiagnostics);
        Assert.DoesNotContain(secret, allDiagnostics);
        Assert.DoesNotContain("Bearer", allDiagnostics);
        Assert.Contains(entries, e => e.Source == "agent" && e.Title.Contains("回合失败", StringComparison.Ordinal));

        host.AgentHandler = null;
        Assert.True(await store.RetryLastTurnAsync(s));
        WaitUntil(() => s.Status.Value == SessionStatus.Done);
        Assert.Equal(2, host.RunCalls);
        Assert.Equal(prompt, host.Prompts[1]);
        Assert.Equal(string.Empty, s.RecoveryNotice.Value);
        Assert.False(s.Interrupted.Value);
        Assert.Equal(SessionConnectionState.Connected, s.Connection.Value);
    }

    [Fact]
    public void HostThrownCanceledException_WithoutOurToken_IsTreatedAsTimeoutError()
    {
        var host = new FakeHostBase
        {
            AgentHandler = (_, _, _) => Task.FromException(new TaskCanceledException("A task was canceled.")),
        };
        var (store, s) = Make(host);

        store.Send(s, "外部超时请求");
        WaitUntil(() => s.Status.Value == SessionStatus.Error);

        Assert.Equal(store.T("chat.recovery.timeout"), s.RecoveryNotice.Value);
        Assert.True(s.Interrupted.Value);
        Assert.Equal(SessionConnectionState.Error, s.Connection.Value);
        Assert.Contains(s.Items.Value, i => i.Kind == ItemKind.Error && i.Text.Contains("超时"));
        Assert.Contains(store.DiagnosticEntries.Value, e => e.Source == "recovery" && e.Detail.Contains("kind=Timeout", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RetryLastTurn_RejectsRunningEmptyAndSlashPrompt()
    {
        var host = new FakeHostBase();
        var (store, s) = Make(host);

        Assert.False(await store.RetryLastTurnAsync(s));
        Assert.Contains("没有可重试", store.Toast.Value);

        s.LastPrompt = "   /help";
        Assert.False(await store.RetryLastTurnAsync(s));
        Assert.Contains("斜杠命令", store.Toast.Value);

        s.LastPrompt = "正常提示";
        s.Status.Value = SessionStatus.Running;
        Assert.False(await store.RetryLastTurnAsync(s));
        Assert.Contains("仍在运行", store.Toast.Value);
        Assert.Equal(0, host.RunCalls);
    }

    // ---------------------------------------------------------------- store: reconnect

    [Fact]
    public async Task Reconnect_ControlHostSuccess_ResumesSessionUpdatesConfigAndRecoveryState()
    {
        var host = new FakeControlHost
        {
            ReconnectHandler = (_, _, _) => AcpConnectionReconnectResult.Success(true, SampleOptions(model: "vendor/deepseek-v4-flash")),
        };
        var (store, s) = Make(host);
        s.ExternalSessionId = "ses_abc";
        s.Status.Value = SessionStatus.Error;
        s.Connection.Value = SessionConnectionState.Error;
        s.Interrupted.Value = true;
        s.RecoveryNotice.Value = "连接错误";

        bool ok = await store.ReconnectSessionAsync(s);

        Assert.True(ok);
        Assert.Equal(1, host.ReconnectCalls);
        Assert.Equal(AgentEventParser.BackendOpenCode, host.LastReconnectBackend);
        Assert.Equal(s.Workspace.Value, host.LastReconnectWorkspace);
        Assert.Equal("ses_abc", host.LastReconnectExternalSessionId);
        Assert.Equal(SessionConnectionState.Connected, s.Connection.Value);
        Assert.Equal(SessionStatus.Idle, s.Status.Value);
        Assert.False(s.Interrupted.Value);
        Assert.Equal(string.Empty, s.RecoveryNotice.Value);
        Assert.Equal("deepseek-v4-flash", s.Model.Value);
        Assert.Equal("vendor/deepseek-v4-flash", s.ConfigOptions.Value.Single(o => o.Id == "model").CurrentValue);
        Assert.Equal(2, s.ConfigOptions.Value.Count);
        Assert.Contains(s.Items.Value, i => i.Kind == ItemKind.Notice && i.Text == store.T("chat.recovery.reconnect.resumed"));
        Assert.Equal("ok", store.ToastKind.Value);
        Assert.Contains("已重新连接并恢复会话", store.Toast.Value);
        var entry = Assert.Single(store.DiagnosticEntries.Value, e => e.Source == "recovery" && e.Detail.Contains("reconnect.ok", StringComparison.Ordinal) == false && e.Title.Contains("reconnect.ok", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Success, entry.Level);
    }

    [Fact]
    public async Task Reconnect_ControlHostSuccess_WithoutResumedSession_SaysConnectionReset()
    {
        var host = new FakeControlHost
        {
            ReconnectHandler = (_, _, _) => AcpConnectionReconnectResult.Success(false),
        };
        var (store, s) = Make(host);

        bool ok = await store.ReconnectSessionAsync(s);

        Assert.True(ok);
        Assert.Null(host.LastReconnectExternalSessionId);
        Assert.Equal(SessionConnectionState.Connected, s.Connection.Value);
        Assert.Contains(s.Items.Value, i => i.Kind == ItemKind.Notice && i.Text == store.T("chat.recovery.reconnect.reset"));
        Assert.Contains("下一条消息将创建新会话", store.Toast.Value);
    }

    [Fact]
    public async Task Reconnect_ControlHostFailure_KeepsErrorAndReportsSanitizedReason()
    {
        const string secret = "sk-reconnectsecret987654321";
        var host = new FakeControlHost
        {
            ReconnectHandler = (_, _, _) => AcpConnectionReconnectResult.Fail($"session resume failed token={secret}"),
        };
        var (store, s) = Make(host);
        s.Status.Value = SessionStatus.Error;
        s.Connection.Value = SessionConnectionState.Error;

        bool ok = await store.ReconnectSessionAsync(s);

        Assert.False(ok);
        Assert.Equal(SessionConnectionState.Error, s.Connection.Value);
        Assert.Equal(SessionStatus.Error, s.Status.Value);
        Assert.True(s.Interrupted.Value);
        Assert.Contains("重新连接失败", s.RecoveryNotice.Value);
        Assert.DoesNotContain(secret, s.RecoveryNotice.Value);
        Assert.Equal("warn", store.ToastKind.Value);
        string diagnostics = string.Join("\n", store.DiagnosticEntries.Value.Select(e => e.Title + e.Detail));
        Assert.DoesNotContain(secret, diagnostics);
        Assert.Contains("reconnect.failed", diagnostics);
    }

    [Fact]
    public async Task Reconnect_LegacyHost_ResetsStateAndExplainsNextSendAutoReconnect_WithoutMarkingConnected()
    {
        var host = new FakeHostBase();
        var (store, s) = Make(host);
        s.ExternalSessionId = "ses_legacy";
        s.Status.Value = SessionStatus.Error;
        s.Connection.Value = SessionConnectionState.Error;
        s.Interrupted.Value = true;
        s.RecoveryNotice.Value = "连接错误";

        bool ok = await store.ReconnectSessionAsync(s);

        Assert.True(ok);
        Assert.Equal(SessionConnectionState.Disconnected, s.Connection.Value);
        Assert.Equal(SessionStatus.Idle, s.Status.Value);
        Assert.False(s.Interrupted.Value);
        Assert.Equal(string.Empty, s.RecoveryNotice.Value);
        var notice = s.Items.Value[^1];
        Assert.Equal(ItemKind.Notice, notice.Kind);
        Assert.Contains("当前宿主不支持主动连接检查", notice.Text);
        Assert.Contains("下一次发送时将自动重连", notice.Text);
        Assert.Equal("info", store.ToastKind.Value);
        Assert.Contains(store.DiagnosticEntries.Value, e => e.Source == "recovery" && e.Title.Contains("reconnect.fallback", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reconnect_RejectsRunningDemoAndMissingCli()
    {
        var host = new FakeControlHost();
        var (store, s) = Make(host);
        s.Status.Value = SessionStatus.Running;
        Assert.False(await store.ReconnectSessionAsync(s));
        Assert.Contains("仍在运行", store.Toast.Value);
        Assert.Equal(0, host.ReconnectCalls);
        s.Status.Value = SessionStatus.Done;

        var demoStore = new AppStore { SkipDemoDelay = true };
        demoStore.AttachPreferences(null, new DemoHostServices("Headless"));
        var demoSession = demoStore.NewSession();
        Assert.False(await demoStore.ReconnectSessionAsync(demoSession));
        Assert.Contains("演示会话不支持重新连接真实 Agent", demoStore.Toast.Value);

        var missingHost = new FakeControlHost { OpenCodeInstalled = false };
        var (missingStore, missingSession) = Make(missingHost);
        Assert.False(await missingStore.ReconnectSessionAsync(missingSession));
        Assert.Contains("未检测到本机", missingStore.Toast.Value);
        Assert.Contains("CLI", missingStore.Toast.Value);
        Assert.Equal(0, missingHost.ReconnectCalls);
        Assert.NotEqual(SessionConnectionState.Connected, missingSession.Connection.Value);
    }

    [Fact]
    public async Task Dismiss_ClearsBannerAndInterrupted_ButKeepsErrorItemAndLastPrompt()
    {
        var host = new FakeHostBase
        {
            AgentHandler = (_, _, _) => Task.FromException(new InvalidOperationException("broken pipe")),
        };
        var (store, s) = Make(host);
        store.Send(s, "保留的提示词");
        WaitUntil(() => s.Status.Value == SessionStatus.Error);
        Assert.Equal(1, host.RunCalls);

        store.DismissRecoveryNotice(s);

        Assert.Equal(string.Empty, s.RecoveryNotice.Value);
        Assert.False(s.Interrupted.Value);
        Assert.Equal(SessionStatus.Idle, s.Status.Value);
        Assert.Equal("保留的提示词", s.LastPrompt);
        Assert.Contains(s.Items.Value, i => i.Kind == ItemKind.Error);
        Assert.Equal(1, host.RunCalls);
        string json = store.SerializeSessionsForTest()!;
        var restoredStore = new AppStore { SkipDemoDelay = true };
        restoredStore.AttachPreferences(null, new FakeHostBase());
        Assert.True(restoredStore.RestoreSessionsFromJson(json));
        var restored = Assert.Single(restoredStore.Sessions.Value, x => x.Id == s.Id);
        Assert.Equal("保留的提示词", restored.LastPrompt);
    }

    // ---------------------------------------------------------------- persistence / privacy

    [Fact]
    public void Persistence_RoundTripsRecoveryFields_TrimsPrompt_AndDoesNotDuplicateNotice()
    {
        var host = new FakeHostBase();
        var (store1, s) = Make(host);
        s.LastPrompt = new string('a', 20_000);
        s.Status.Value = SessionStatus.Error;
        s.Interrupted.Value = true;
        s.RecoveryNotice.Value = "恢复提示";
        s.Connection.Value = SessionConnectionState.Error;
        store1.ApplyEvent(s, new AgentEvent(AgentEventKind.Error, Text: "boom"));

        string json = store1.SerializeSessionsForTest()!;
        var store2 = new AppStore { SkipDemoDelay = true };
        store2.AttachPreferences(null, new FakeHostBase());
        Assert.True(store2.RestoreSessionsFromJson(json));
        var r = Assert.Single(store2.Sessions.Value, x => x.Id == s.Id);
        Assert.Equal(16_001, r.LastPrompt.Length);
        Assert.EndsWith("…", r.LastPrompt);
        Assert.True(r.Interrupted.Value);
        Assert.Equal("恢复提示", r.RecoveryNotice.Value);
        Assert.Equal(SessionConnectionState.Error, r.Connection.Value);
        Assert.Equal(SessionStatus.Error, r.Status.Value);
        Assert.Equal(s.Items.Value.Count, r.Items.Value.Count);
        Assert.DoesNotContain(r.Items.Value, i => i.Kind == ItemKind.Notice);

        string json2 = store2.SerializeSessionsForTest()!;
        var store3 = new AppStore { SkipDemoDelay = true };
        store3.AttachPreferences(null, new FakeHostBase());
        Assert.True(store3.RestoreSessionsFromJson(json2));
        var r3 = Assert.Single(store3.Sessions.Value, x => x.Id == s.Id);
        Assert.Equal(s.Items.Value.Count, r3.Items.Value.Count);
        Assert.DoesNotContain(r3.Items.Value, i => i.Kind == ItemKind.Notice);
    }

    [Fact]
    public void Persistence_OldJsonWithoutNewFields_RestoresSafely_AndRunningBecomesInterruptedIdleOnce()
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, new FakeHostBase());
        Assert.True(store.RestoreSessionsFromJson("""
        {"version":1,"sessions":[
          {"id":"s_old_done","backendId":"opencode","title":"旧会话","status":2,"items":[{"id":"i1","kind":1,"text":"你好"}]},
          {"id":"s_old_run","backendId":"opencode","title":"旧运行中","status":1,"items":[{"id":"i1","kind":0,"text":"任务"},{"id":"i2","kind":1,"text":"部分回复"}]}
        ]}
        """));

        var done = Assert.Single(store.Sessions.Value, x => x.Id == "s_old_done");
        Assert.Equal(SessionStatus.Done, done.Status.Value);
        Assert.Equal(string.Empty, done.LastPrompt);
        Assert.False(done.Interrupted.Value);
        Assert.Equal(string.Empty, done.RecoveryNotice.Value);
        Assert.Equal(SessionConnectionState.Disconnected, done.Connection.Value);
        Assert.Single(done.Items.Value);

        var run = Assert.Single(store.Sessions.Value, x => x.Id == "s_old_run");
        Assert.Equal(SessionStatus.Idle, run.Status.Value);
        Assert.True(run.Interrupted.Value);
        Assert.False(string.IsNullOrWhiteSpace(run.RecoveryNotice.Value));
        Assert.Equal(3, run.Items.Value.Count);
        Assert.Equal(ItemKind.Notice, run.Items.Value[^1].Kind);
        Assert.Contains("中断", run.Items.Value[^1].Text);

        string json = store.SerializeSessionsForTest()!;
        var store2 = new AppStore { SkipDemoDelay = true };
        store2.AttachPreferences(null, new FakeHostBase());
        Assert.True(store2.RestoreSessionsFromJson(json));
        var run2 = Assert.Single(store2.Sessions.Value, x => x.Id == "s_old_run");
        Assert.Equal(SessionStatus.Idle, run2.Status.Value);
        Assert.True(run2.Interrupted.Value);
        Assert.Equal(3, run2.Items.Value.Count);
        Assert.Single(run2.Items.Value, i => i.Kind == ItemKind.Notice);
    }

    [Fact]
    public void SupportBundle_DoesNotContainLastPromptText()
    {
        const string prompt = "SUPER_SECRET_PROMPT_DO_NOT_LEAK_98765";
        var host = new FakeHostBase
        {
            AgentHandler = (_, _, _) => Task.FromException(new InvalidOperationException("broken pipe")),
        };
        var (store, s) = Make(host);
        store.Send(s, prompt);
        WaitUntil(() => s.Status.Value == SessionStatus.Error);

        string md = store.BuildSupportBundleText(AppStore.SupportBundleModeMarkdown);
        string json = store.BuildSupportBundleText(AppStore.SupportBundleModeJson);
        Assert.DoesNotContain(prompt, md);
        Assert.DoesNotContain(prompt, json);
        var input = store.BuildSupportBundleInput();
        Assert.DoesNotContain(input.Summary!, kv => kv.Value.Contains(prompt, StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- palette

    [Fact]
    public async Task Palette_RetryAndReconnectCommands_AreRegisteredEnabledAndExecutable()
    {
        var host = new FakeControlHost
        {
            ReconnectHandler = (_, _, _) => AcpConnectionReconnectResult.Success(true),
        };
        var (store, s) = Make(host);
        var commands = store.PaletteCommands();
        Assert.Contains(commands, c => c.Id == "session.retry");
        Assert.Contains(commands, c => c.Id == "session.reconnect");
        Assert.True(Localization.HasKey("palette.cmd.session.retry.title", Localization.ZhCn));
        Assert.True(Localization.HasKey("palette.cmd.session.reconnect.hint", Localization.EnUs));

        // 没有 LastPrompt 时 retry 不可用。
        Assert.False(store.IsPaletteCommandEnabled("session.retry"));

        s.LastPrompt = "通过命令面板重试";
        Assert.True(store.IsPaletteCommandEnabled("session.retry"));
        Assert.True(store.IsPaletteCommandEnabled("session.reconnect"));
        store.OpenPalette(PaletteMode.Commands);
        Assert.True(store.ExecutePaletteCommand("session.retry"));
        Assert.False(store.PaletteOpen.Value);
        WaitUntil(() => s.Status.Value == SessionStatus.Done && host.RunCalls == 1);
        Assert.Equal("通过命令面板重试", host.Prompts[0]);

        s.Status.Value = SessionStatus.Error;
        s.RecoveryNotice.Value = "错误";
        Assert.True(store.ExecutePaletteCommand("session.reconnect"));
        WaitUntil(() => host.ReconnectCalls == 1 && s.Connection.Value == SessionConnectionState.Connected);
        Assert.Equal(SessionStatus.Idle, s.Status.Value);
        Assert.Equal(string.Empty, s.RecoveryNotice.Value);

        // 运行中禁用；新建空会话禁用 retry。
        s.Status.Value = SessionStatus.Running;
        Assert.False(store.IsPaletteCommandEnabled("session.retry"));
        Assert.False(store.IsPaletteCommandEnabled("session.reconnect"));
        s.Status.Value = SessionStatus.Done;
        var empty = store.NewSession();
        Assert.True(ReferenceEquals(empty, store.ActiveChat));
        Assert.False(store.IsPaletteCommandEnabled("session.retry"));
    }

    // ---------------------------------------------------------------- headless UI

    [Fact]
    public void Ui_ErrorBanner_ShowsActions_ClickRetryStartsNewTurnAndBannerDisappears()
    {
        var host = new FakeHostBase
        {
            AgentHandler = (_, _, _) => Task.FromException(new InvalidOperationException("broken pipe")),
        };
        var (store, s) = Make(host);
        store.Send(s, "修复会话恢复");
        WaitUntil(() => s.Status.Value == SessionStatus.Error);

        var root = new UIRoot();
        var view = new MainView { Store = store };
        root.Mount(view);
        Frames(root);

        var banner = Assert.Single(ByClass(root.RootElement, "session-recovery-banner"));
        Assert.Contains("连接中断", banner.TextContent);
        Assert.Contains("重试上轮", banner.TextContent);
        Assert.Contains("重新连接", banner.TextContent);
        Assert.Contains("忽略", banner.TextContent);
        var retry = Assert.Single(ByClass(banner, "recovery-retry"));
        Assert.DoesNotContain("is-disabled", retry.Classes);
        Assert.Equal("0", retry.GetAttribute("tabindex"));
        Assert.Equal("false", retry.GetAttribute("aria-disabled"));
        var dismiss = Assert.Single(ByClass(banner, "recovery-dismiss"));
        Assert.NotNull(dismiss);
        var conn = Assert.Single(ByClass(root.RootElement, "chat-conn"));
        Assert.Contains("连接中断", conn.TextContent);

        host.AgentHandler = null;
        Assert.True(root.Input.DispatchClick(retry));
        Frames(root);
        WaitUntil(() => host.RunCalls == 2 && s.Status.Value == SessionStatus.Done);
        Frames(root);

        Assert.Empty(ByClass(root.RootElement, "session-recovery-banner"));
        Assert.Equal(string.Empty, s.RecoveryNotice.Value);
        Assert.False(s.Interrupted.Value);
        Assert.Equal(SessionConnectionState.Connected, s.Connection.Value);
        Assert.Single(s.Items.Value, i => i.Kind == ItemKind.User);
        Assert.Contains(ByClass(root.RootElement, "chat-conn"), e => e.TextContent.Contains("已连接"));
    }

    [Fact]
    public void Ui_DismissButton_HidesBannerButKeepsErrorItemAndPrompt()
    {
        var host = new FakeHostBase
        {
            AgentHandler = (_, _, _) => Task.FromException(new InvalidOperationException("timed out")),
        };
        var (store, s) = Make(host);
        store.Send(s, "超时测试");
        WaitUntil(() => s.Status.Value == SessionStatus.Error);

        var root = new UIRoot();
        root.Mount(new MainView { Store = store });
        Frames(root);
        var banner = Assert.Single(ByClass(root.RootElement, "session-recovery-banner"));
        Assert.Contains("超时", banner.TextContent);
        var dismiss = Assert.Single(ByClass(banner, "recovery-dismiss"));
        Assert.True(root.Input.DispatchClick(dismiss));
        Frames(root);

        Assert.Empty(ByClass(root.RootElement, "session-recovery-banner"));
        Assert.Equal(SessionStatus.Idle, s.Status.Value);
        Assert.Equal("超时测试", s.LastPrompt);
        Assert.Contains(s.Items.Value, i => i.Kind == ItemKind.Error);
    }

    [Fact]
    public void Ui_ReconnectButton_CallsControlHostAndShowsSuccessNotice()
    {
        var host = new FakeControlHost
        {
            AgentHandler = (_, _, _) => Task.FromException(new InvalidOperationException("ACP 连接断开")),
        };
        var (store, s) = Make(host);
        s.ExternalSessionId = "ses_ui";
        store.Send(s, "重连测试");
        WaitUntil(() => s.Status.Value == SessionStatus.Error);
        host.ReconnectHandler = (_, _, _) => AcpConnectionReconnectResult.Success(true, SampleOptions(model: "vendor/deepseek-v4-pro"));

        var root = new UIRoot();
        root.Mount(new MainView { Store = store });
        Frames(root);
        var banner = Assert.Single(ByClass(root.RootElement, "session-recovery-banner"));
        var reconnect = Assert.Single(ByClass(banner, "recovery-reconnect"));
        Assert.DoesNotContain("is-disabled", reconnect.Classes);

        Assert.True(root.Input.DispatchClick(reconnect));
        Frames(root);
        WaitUntil(() => host.ReconnectCalls == 1 && s.Connection.Value == SessionConnectionState.Connected);
        Frames(root);

        Assert.Equal("ses_ui", host.LastReconnectExternalSessionId);
        Assert.Empty(ByClass(root.RootElement, "session-recovery-banner"));
        Assert.Equal(SessionStatus.Idle, s.Status.Value);
        Assert.Equal(string.Empty, s.RecoveryNotice.Value);
        Assert.Equal("deepseek-v4-pro", s.Model.Value);
        Assert.Contains(s.Items.Value, i => i.Kind == ItemKind.Notice && i.Text == store.T("chat.recovery.reconnect.resumed"));
        Assert.Contains(store.Toast.Value, "已重新连接并恢复会话");
    }

    [Fact]
    public void Ui_CancelShowsRetryableBanner_AndDemoSessionHidesReconnect()
    {
        var host = new FakeHostBase();
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.AgentHandler = async (_, _, ct) =>
        {
            started.TrySetResult(true);
            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
        };
        var (store, s) = Make(host);
        store.Send(s, "取消后显示横幅");
        WaitUntil(() => started.Task.IsCompleted);
        store.Stop(s);
        WaitUntil(() => s.Status.Value == SessionStatus.Idle);

        var root = new UIRoot();
        root.Mount(new MainView { Store = store });
        Frames(root);
        var banner = Assert.Single(ByClass(root.RootElement, "session-recovery-banner"));
        Assert.Contains("本轮已取消", banner.TextContent);
        var retry = Assert.Single(ByClass(banner, "recovery-retry"));
        Assert.DoesNotContain("is-disabled", retry.Classes);
        Assert.Single(ByClass(banner, "recovery-reconnect"));

        // Demo 会话不渲染真实重连按钮。
        var demoStore = new AppStore { SkipDemoDelay = true };
        demoStore.AttachPreferences(null, new DemoHostServices("Headless"));
        demoStore.NewSession();
        var demoSession = demoStore.ActiveChat!;
        demoSession.RecoveryNotice.Value = "错误";
        var demoRoot = new UIRoot();
        demoRoot.Mount(new MainView { Store = demoStore });
        Frames(demoRoot);
        Assert.Empty(ByClass(demoRoot.RootElement, "chat-conn"));
        Assert.Single(ByClass(demoRoot.RootElement, "session-recovery-banner"));
        Assert.Empty(ByClass(demoRoot.RootElement, "recovery-reconnect"));
    }
}
