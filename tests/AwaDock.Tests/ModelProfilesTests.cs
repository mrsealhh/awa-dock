using System;
using System.Collections.Generic;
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

public sealed class ModelProfilesTests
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
        public List<(string ConfigId, string Value)> Calls { get; } = new();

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
            Calls.Add((configId, value));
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

    static IReadOnlyList<AcpConfigOption> SampleOptions()
    {
        return
        [
            new AcpConfigOption("model", "Model", "model", "select", "deepseek/deepseek-v4-pro",
            [
                new AcpConfigOptionValue("deepseek/deepseek-v4-pro", "DeepSeek / DeepSeek V4 Pro"),
                new AcpConfigOptionValue("deepseek/deepseek-flash", "DeepSeek / DeepSeek V4.1 Flash"),
            ]),
            new AcpConfigOption("effort", "Effort", "thought_level", "select", "default",
            [
                new AcpConfigOptionValue("low", "Low"),
                new AcpConfigOptionValue("high", "High"),
                new AcpConfigOptionValue("default", "Default"),
            ]),
            new AcpConfigOption("mode", "Session Mode", "mode", "select", "build",
            [
                new AcpConfigOptionValue("build", "Build", "The default agent."),
                new AcpConfigOptionValue("plan", "Plan", "Read-only planning."),
            ]),
        ];
    }

    static AppStore NewStore(PreferencesStore? prefs, IHostServices host)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(prefs, host);
        return store;
    }

    static UIRoot MountStore(AppStore store, string[]? args = null)
    {
        if (args is not null) store.ApplyStartArgs(args);
        var root = new UIRoot();
        root.Mount(new MainView { Store = store });
        Frames(root, 3);
        return root;
    }

    static void Frames(UIRoot root, int count = 3)
    {
        for (int i = 0; i < count; i++) root.RunFrame();
    }

    static IEnumerable<Element> All(Element root)
    {
        foreach (var child in root.ElementChildren)
        {
            yield return child;
            foreach (var d in All(child)) yield return d;
        }
    }

    static List<Element> ByClass(Element root, string cls) =>
        All(root).Where(e => e.Classes.Contains(cls)).ToList();

    static List<Element> ByClass(UIRoot root, string cls) => ByClass(root.RootElement, cls);

    static Element RowWith(UIRoot root, string cls, string text) =>
        ByClass(root, cls).First(r => TreeText(r).Contains(text, StringComparison.Ordinal));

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

    static void TypeInto(UIRoot root, string cls, string text)
    {
        var el = Assert.Single(ByClass(root, cls));
        var inputEl = Assert.IsType<InputElement>(el);
        Assert.True(inputEl.Focus());
        Frames(root, 2);
        inputEl.SelectAll();
        root.Input.DispatchTextInput(text);
        Frames(root, 3);
    }

    static void WaitUntil(Func<bool> condition, int timeoutMs = 2000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            Thread.Sleep(10);
        Assert.True(condition(), "condition not met within timeout");
    }

    [Fact]
    public void SettingsUi_WithSettingsArg_RendersProfilesPanelAndDefaults()
    {
        var prefs = new MemoryPreferencesStore();
        var store = NewStore(prefs, new FakeAcpHost());
        var root = MountStore(store, ["--settings"]);

        Assert.Equal("settings", store.Dialog.Value);
        Assert.Single(ByClass(root, "profiles-panel"));
        string text = TreeText(root);
        Assert.Contains("模型与账户", text);
        Assert.Contains("统一模型与账户中心", text);
        Assert.Contains("不保存密钥", text);
        Assert.Contains("OpenCode CLI", text);
        Assert.Contains("Claude Code CLI", text);
        Assert.Contains("Codex CLI", text);
        Assert.Contains("角色默认配置", text);
        Assert.Contains("OpenCode 默认", text);
        Assert.Contains("deepseek/deepseek-v4-pro", text);
        Assert.Equal(3, ByClass(root, "account-row").Count);
        Assert.Equal(4, ByClass(root, "profile-row").Count);
        Assert.Equal(4, ByClass(root, "profiles-default-row").Count);
        Assert.Equal(4, ByClass(root, "profile-default-chip").Count);
        Assert.Equal(4, ByClass(root, "profile-default-chip").Count(e => e.Classes.Contains("is-on")));
        Assert.Equal(4, ByClass(root, "profile-apply").Count);
        Assert.Equal(3, store.Profiles.Value.Accounts.Count);
        Assert.Equal(4, store.Profiles.Value.Profiles.Count);
        // 原设置内容保持完整
        Assert.Contains("ACP 协议连接", text);
        Assert.Contains("软件更新", text);
    }

    [Fact]
    public void AddAndEditAccount_ViaUi_ValidatesPersistsAndNeverStoresSecrets()
    {
        var prefs = new MemoryPreferencesStore();
        var store = NewStore(prefs, new FakeAcpHost());
        var root = MountStore(store, ["--settings"]);

        Click(root, Assert.Single(ByClass(root, "account-add")));
        Assert.Single(ByClass(root, "account-form"));

        // 空名称校验
        Assert.True(Click(root, Assert.Single(ByClass(root, "account-save"))), "click save failed");
        Assert.Contains("请填写账户名称", store.Toast.Value);
        Assert.Contains("请填写账户名称", TreeText(Assert.Single(ByClass(root, "account-form-error"))));
        Assert.Equal(3, store.Profiles.Value.Accounts.Count);

        TypeInto(root, "account-label-input", "团队 DeepSeek");
        Click(root, Assert.Single(ByClass(root, "account-provider-deepseek")));
        Click(root, Assert.Single(ByClass(root, "account-auth-envkey")));
        TypeInto(root, "account-env-input", "sk-abc123");
        Click(root, Assert.Single(ByClass(root, "account-save")));
        Assert.Contains("环境变量名", TreeText(Assert.Single(ByClass(root, "account-form-error"))));
        Assert.Equal(3, store.Profiles.Value.Accounts.Count);

        TypeInto(root, "account-env-input", "DEEPSEEK_API_KEY");
        TypeInto(root, "account-note-input", "共享额度");
        Click(root, Assert.Single(ByClass(root, "account-save")));

        Assert.Empty(ByClass(root, "account-form"));
        Assert.Equal(4, store.Profiles.Value.Accounts.Count);
        var added = store.Profiles.Value.Accounts.Single(a => a.Label == "团队 DeepSeek");
        Assert.Equal("deepseek", added.ProviderId);
        Assert.Equal(AccountAuthType.EnvKey, added.AuthType);
        Assert.Equal("DEEPSEEK_API_KEY", added.EnvVar);
        Assert.Equal("共享额度", added.Note);
        string text = TreeText(root);
        Assert.Contains("团队 DeepSeek", text);
        Assert.Contains("环境变量：DEEPSEEK_API_KEY", text);
        Assert.Equal("ok", store.ToastKind.Value);
        Assert.Contains("已保存账户", store.Toast.Value);
        string saved = prefs.GetString(AppStore.ProfilesPreferenceKey, string.Empty) ?? string.Empty;
        Assert.Contains("DEEPSEEK_API_KEY", saved);
        Assert.DoesNotContain("sk-abc123", saved);

        // 编辑账户名称
        var row = RowWith(root, "account-row", "团队 DeepSeek");
        Click(root, Assert.Single(ByClass(row, "account-edit")));
        Assert.Single(ByClass(root, "account-form"));
        TypeInto(root, "account-label-input", "团队 DeepSeek 2");
        Click(root, Assert.Single(ByClass(root, "account-save")));
        Assert.Equal(4, store.Profiles.Value.Accounts.Count);
        Assert.Contains(store.Profiles.Value.Accounts, a => a.Label == "团队 DeepSeek 2" && a.Id == added.Id);
        Assert.Contains("团队 DeepSeek 2", TreeText(RowWith(root, "account-row", "团队 DeepSeek 2")));
    }

    [Fact]
    public void AddEditProfile_ValidateSelectDefault_ViaUi()
    {
        var prefs = new MemoryPreferencesStore();
        var store = NewStore(prefs, new FakeAcpHost());
        var root = MountStore(store, ["--settings"]);

        Click(root, Assert.Single(ByClass(root, "profile-add")));
        Assert.Single(ByClass(root, "profile-form"));

        // 空名称校验
        Click(root, Assert.Single(ByClass(root, "profile-save")));
        Assert.Contains("请填写配置名称", TreeText(Assert.Single(ByClass(root, "profile-form-error"))));
        Assert.Equal(4, store.Profiles.Value.Profiles.Count);

        TypeInto(root, "profile-name-input", "审阅配置");
        Click(root, Assert.Single(ByClass(root, "profile-role-plan")));
        // 名称有了但模型为空
        Click(root, Assert.Single(ByClass(root, "profile-save")));
        Assert.Contains("请填写模型名称", TreeText(Assert.Single(ByClass(root, "profile-form-error"))));

        TypeInto(root, "profile-model-input", "deepseek/deepseek-flash");
        Click(root, Assert.Single(ByClass(root, "profile-effort-max")));
        Click(root, Assert.Single(ByClass(root, "profile-mode-plan")));
        Click(root, Assert.Single(ByClass(root, "profile-account-acc-opencode")));
        Click(root, Assert.Single(ByClass(root, "profile-save")));

        Assert.Empty(ByClass(root, "profile-form"));
        Assert.Equal(5, store.Profiles.Value.Profiles.Count);
        var added = store.Profiles.Value.Profiles.Single(p => p.Name == "审阅配置");
        Assert.Equal(ModelRole.Plan, added.Role);
        Assert.Equal("opencode", added.ProviderId);
        Assert.Equal("acc-opencode", added.AccountId);
        Assert.Equal("deepseek/deepseek-flash", added.Model);
        Assert.Equal("max", added.Effort);
        Assert.Equal("plan", added.Mode);
        var addedRow = RowWith(root, "profile-row", "审阅配置");
        string rowText = TreeText(addedRow);
        Assert.Contains("规划", rowText);
        Assert.Contains("deepseek/deepseek-flash", rowText);
        Assert.Contains("思考 Max", rowText);
        Assert.Contains("模式 Plan", rowText);
        Assert.Contains("已保存模型配置", store.Toast.Value);

        // 编辑刚新增的配置
        Click(root, Assert.Single(ByClass(addedRow, "profile-edit")));
        Assert.Single(ByClass(root, "profile-form"));
        TypeInto(root, "profile-model-input", "deepseek/deepseek-reasoner");
        Click(root, Assert.Single(ByClass(root, "profile-save")));
        Assert.Equal("deepseek/deepseek-reasoner", store.Profiles.Value.Profiles.Single(p => p.Id == added.Id).Model);
        Assert.Contains("deepseek/deepseek-reasoner", TreeText(RowWith(root, "profile-row", "审阅配置")));

        // 在「规划」角色默认行选择新配置并设为默认
        var planDefaultRow = RowWith(root, "profiles-default-row", "规划");
        var chip = ByClass(planDefaultRow, "profile-default-chip").Single(c => c.TextContent.Contains("审阅配置"));
        Assert.True(Click(root, chip));
        Assert.Equal(added.Id, store.Profiles.Value.DefaultProfiles["plan"]);
        Assert.Contains("已设置", store.Toast.Value);
        planDefaultRow = RowWith(root, "profiles-default-row", "规划");
        var onChip = ByClass(planDefaultRow, "profile-default-chip").Single(c => c.Classes.Contains("is-on"));
        Assert.Contains("审阅配置", onChip.TextContent);
        Assert.True(store.Profiles.Value.DefaultProfiles["plan"] == added.Id);
        Assert.Equal(5, store.Profiles.Value.Profiles.Count);
        string savedProfile = prefs.GetString(AppStore.ProfilesPreferenceKey, string.Empty) ?? string.Empty;
        Assert.Contains("deepseek/deepseek-reasoner", savedProfile);
        var reloaded = NewStore(prefs, new FakeAcpHost());
        reloaded.EnsureProfilesLoaded();
        Assert.Equal(5, reloaded.Profiles.Value.Profiles.Count);
        Assert.Equal(added.Id, reloaded.Profiles.Value.DefaultProfiles["plan"]);
        Assert.Equal("deepseek/deepseek-reasoner", reloaded.ProfileById(added.Id)!.Model);
    }

    [Fact]
    public void DeleteGuards_AccountReferencedIsBlocked_ProfileDeletionReassignsDefaults()
    {
        var prefs = new MemoryPreferencesStore();
        var store = NewStore(prefs, new FakeAcpHost());
        var root = MountStore(store, ["--settings"]);

        var opencodeRow = RowWith(root, "account-row", "OpenCode CLI");
        Click(root, Assert.Single(ByClass(opencodeRow, "account-delete")));
        Assert.Equal(3, store.Profiles.Value.Accounts.Count);
        Assert.Contains("引用", TreeText(Assert.Single(ByClass(root, "profiles-alert"))));
        Assert.Equal("warn", store.ToastKind.Value);
        Assert.Contains("引用", store.Toast.Value);

        // 删除非默认属性仍被其它配置引用的账户同样被拦截；先删配置再删未被引用账户。
        var subRow = RowWith(root, "profile-row", "OpenCode 子代理");
        Click(root, Assert.Single(ByClass(subRow, "profile-delete")));
        Assert.Equal(3, store.Profiles.Value.Profiles.Count);
        Assert.DoesNotContain(store.Profiles.Value.Profiles, p => p.Name == "OpenCode 子代理");
        Assert.False(store.Profiles.Value.DefaultProfiles.ContainsKey("subagent"));
        Assert.Empty(ByClass(root, "profile-row").Where(r => TreeText(r).Contains("OpenCode 子代理")));

        var temp = store.AddAccount("临时账户", "ollama", AccountAuthType.None, "");
        Assert.True(temp.Ok);
        Assert.NotNull(temp.Id);
        Frames(root, 3);
        Assert.Equal(4, ByClass(root, "account-row").Count);
        var tempRow = RowWith(root, "account-row", "临时账户");
        Click(root, Assert.Single(ByClass(tempRow, "account-delete")));
        Assert.Equal(3, store.Profiles.Value.Accounts.Count);
        Assert.Contains("已删除账户", store.Toast.Value);
        Assert.Empty(ByClass(root, "account-row").Where(r => TreeText(r).Contains("临时账户")));
    }

    [Fact]
    public async Task ApplyProfile_RealAcpSession_CallsHostSequentiallyForTargetChanges()
    {
        var host = new FakeAcpHost();
        IReadOnlyList<AcpConfigOption> current = SampleOptions();
        host.ConfigHandler = (_, _, _, cid, val) =>
        {
            current = current.Select(o => string.Equals(o.Id, cid, StringComparison.Ordinal) ? o with { CurrentValue = val } : o).ToList();
            return new AcpConfigChangeResult(true, current, string.Empty);
        };
        var prefs = new MemoryPreferencesStore();
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(prefs, host);
        store.ActiveBackendId.Value = AgentEventParser.BackendOpenCode;
        var session = store.NewSession();
        Assert.Equal(AgentEventParser.BackendOpenCode, session.BackendId);
        store.ApplyEvent(session, new AgentEvent(AgentEventKind.SessionInit, ExternalSessionId: "ses_prof_1",
            Model: "deepseek/deepseek-v4-pro", ConfigOptions: SampleOptions()));
        var root = MountStore(store, ["--settings"]);

        var row = RowWith(root, "profile-row", "OpenCode 默认");
        Assert.True(Click(root, Assert.Single(ByClass(row, "profile-apply"))));
        WaitUntil(() => host.ConfigCalls == 3 && !store.ApplyBusy.Value && store.LastApplyNote.Value.Length > 0);
        Frames(root, 3);

        Assert.Equal(3, host.ConfigCalls);
        Assert.Equal(["model", "effort", "mode"], host.Calls.Select(c => c.ConfigId).ToArray());
        Assert.Equal(["deepseek/deepseek-v4-pro", "high", "build"], host.Calls.Select(c => c.Value).ToArray());
        Assert.Equal(AgentEventParser.BackendOpenCode, host.LastBackendId);
        Assert.Equal("ses_prof_1", host.LastSessionId);
        Assert.Equal("build", session.ConfigOptions.Value.Single(o => o.Id == "mode").CurrentValue);
        Assert.Equal("high", session.ConfigOptions.Value.Single(o => o.Id == "effort").CurrentValue);
        Assert.Equal("deepseek-v4-pro", session.Model.Value);
        Assert.Contains("已应用模型配置", store.Toast.Value);
        Assert.Equal("ok", store.ToastKind.Value);
        Assert.Contains("3 项 ACP 配置", store.LastApplyNote.Value);
        Assert.Contains("3 项 ACP 配置", TreeText(root));
        Assert.False(store.ApplyBusy.Value);

        // 直接调用返回值同样可用，且默认角色配置可解析。
        host.ConfigHandler = (_, _, _, cid, val) =>
        {
            current = current.Select(o => string.Equals(o.Id, cid, StringComparison.Ordinal) ? o with { CurrentValue = val } : o).ToList();
            return new AcpConfigChangeResult(true, current, string.Empty);
        };
        var direct = await store.ApplyProfileToSessionAsync(session, null, ModelRole.Plan);
        Assert.True(direct.Ok);
        Assert.True(direct.AppliedToAcp);
        Assert.Equal(3, direct.ChangeCount);
        Assert.Equal("plan", session.ConfigOptions.Value.Single(o => o.Id == "mode").CurrentValue);
    }

    [Fact]
    public async Task ApplyProfile_DemoSession_UpdatesDisplayAndShowsToast()
    {
        var host = new FakeAcpHost();
        var prefs = new MemoryPreferencesStore();
        var store = NewStore(prefs, host);
        var root = MountStore(store, ["--settings"]);
        var session = store.ActiveChat!;
        Assert.True(session.IsSeed);

        // 通过角色默认行的「应用」直接应用 Commit 默认（Codex 提交）
        var commitRow = RowWith(root, "profiles-default-row", "提交");
        Assert.True(Click(root, Assert.Single(ByClass(commitRow, "profile-default-apply"))));
        WaitUntil(() => store.LastApplyNote.Value.Length > 0);
        Frames(root, 3);
        Assert.Equal("gpt-5-codex", session.Model.Value);
        Assert.Equal(0, host.ConfigCalls);
        Assert.Contains("仅更新会话显示", store.LastApplyNote.Value);
        Assert.Contains("已应用模型配置", store.Toast.Value);
        Assert.Equal("ok", store.ToastKind.Value);

        // 通过配置行的「应用」应用 OpenCode 默认
        var row = RowWith(root, "profile-row", "OpenCode 默认");
        Assert.True(Click(root, Assert.Single(ByClass(row, "profile-apply"))));
        WaitUntil(() => session.Model.Value == "deepseek/deepseek-v4-pro");
        Frames(root, 3);
        Assert.Equal("deepseek/deepseek-v4-pro", session.Model.Value);
        Assert.Equal(0, host.ConfigCalls);
        Assert.Contains("OpenCode 默认", store.LastApplyNote.Value);
        Assert.Contains("仅更新会话显示", store.LastApplyNote.Value);
        Assert.Contains("已应用模型配置", store.Toast.Value);

        var result = await store.ApplyProfileToSessionAsync(session, "prof-plan");
        Assert.True(result.Ok);
        Assert.False(result.AppliedToAcp);
        Assert.Equal(0, result.ChangeCount);
        Assert.Contains("OpenCode 预案", result.Message);
        Assert.False(store.ApplyBusy.Value);
    }

    [Fact]
    public async Task ApplyProfile_RejectsRunningSessionAndPropagatesHostFailure()
    {
        var host = new FakeAcpHost();
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(new MemoryPreferencesStore(), host);
        store.ActiveBackendId.Value = AgentEventParser.BackendOpenCode;
        var session = store.NewSession();
        store.ApplyEvent(session, new AgentEvent(AgentEventKind.SessionInit, ExternalSessionId: "ses_prof_2",
            Model: "deepseek/deepseek-v4-pro", ConfigOptions: SampleOptions()));

        // 运行中拒绝
        session.Status.Value = SessionStatus.Running;
        var running = await store.ApplyProfileToSessionAsync(session, "prof-main");
        Assert.False(running.Ok);
        Assert.False(running.AppliedToAcp);
        Assert.Equal(0, host.ConfigCalls);
        Assert.Contains("运行", running.Message);
        Assert.Equal("warn", store.ToastKind.Value);
        Assert.Equal(running.Message, store.LastApplyNote.Value);
        Assert.False(store.ApplyBusy.Value);

        // 宿主返回失败：停止后续变更并保留错误提示
        session.Status.Value = SessionStatus.Done;
        host.ConfigHandler = (_, _, _, _, _) => new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "无法恢复会话");
        var failed = await store.ApplyProfileToSessionAsync(session, "prof-main");
        Assert.False(failed.Ok);
        Assert.False(failed.AppliedToAcp);
        Assert.Equal(0, failed.ChangeCount);
        Assert.Equal(1, host.ConfigCalls);
        Assert.Equal("model", host.Calls[0].ConfigId);
        Assert.Contains("无法恢复会话", failed.Message);
        Assert.Contains("无法恢复会话", store.Toast.Value);
        Assert.Equal("warn", store.ToastKind.Value);
        Assert.False(store.ApplyBusy.Value);

        // 不存在的配置
        var missing = await store.ApplyProfileToSessionAsync(session, "nope");
        Assert.False(missing.Ok);
        Assert.Contains("未找到", missing.Message);

        // 空会话
        var noSession = await store.ApplyProfileToSessionAsync(null, "prof-main");
        Assert.False(noSession.Ok);
        Assert.Contains("请先选择", noSession.Message);
    }

    [Fact]
    public void Persistence_RoundTripsThroughPreferencesAndHandlesCorruptData()
    {
        var prefs = new MemoryPreferencesStore();
        var store1 = NewStore(prefs, new FakeAcpHost());
        store1.EnsureProfilesLoaded();

        var acc = store1.AddAccount("团队 Key", "deepseek", AccountAuthType.EnvKey, "DEEPSEEK_API_KEY", "备注");
        Assert.True(acc.Ok);
        Assert.NotNull(acc.Id);
        Assert.StartsWith("acc-", acc.Id);
        var prof = store1.AddProfile("DeepSeek 编码", ModelRole.Main, "deepseek", acc.Id!, "deepseek-chat", "medium", "build");
        Assert.True(prof.Ok);
        Assert.NotNull(prof.Id);
        Assert.StartsWith("prof-", prof.Id);
        Assert.True(store1.SetDefaultProfile(ModelRole.Main, prof.Id!).Ok);
        var wrongRole = store1.SetDefaultProfile(ModelRole.Plan, prof.Id!);
        Assert.False(wrongRole.Ok);
        Assert.Contains("不适用", wrongRole.Message);
        Assert.Equal("prof-plan", store1.Profiles.Value.DefaultProfiles["plan"]);
        Assert.Equal(prof.Id, store1.Profiles.Value.DefaultProfiles["main"]);

        string json = prefs.GetString(AppStore.ProfilesPreferenceKey, string.Empty) ?? string.Empty;
        Assert.Contains("deepseek-chat", json);
        Assert.Contains("DEEPSEEK_API_KEY", json);
        Assert.Contains("defaultProfiles", json);

        var store2 = NewStore(prefs, new FakeAcpHost());
        store2.EnsureProfilesLoaded();
        Assert.Equal(4, store2.Profiles.Value.Accounts.Count);
        Assert.Equal(5, store2.Profiles.Value.Profiles.Count);
        var restoredAcc = store2.Profiles.Value.Accounts.Single(a => a.Id == acc.Id);
        Assert.Equal(AccountAuthType.EnvKey, restoredAcc.AuthType);
        Assert.Equal("DEEPSEEK_API_KEY", restoredAcc.EnvVar);
        Assert.Equal(prof.Id, store2.Profiles.Value.DefaultProfiles["main"]);
        Assert.Equal("deepseek-chat", store2.Profiles.Value.Profiles.Single(p => p.Id == prof.Id).Model);

        // 账户被引用：禁止删除；配置被删后默认项回落到同角色其它配置。
        var guard = store2.RemoveAccount(acc.Id!);
        Assert.False(guard.Ok);
        Assert.Contains("引用", guard.Message);
        Assert.Equal(4, store2.Profiles.Value.Accounts.Count);

        Assert.True(store2.RemoveProfile(prof.Id!).Ok);
        Assert.Equal(4, store2.Profiles.Value.Profiles.Count);
        Assert.Equal("prof-main", store2.Profiles.Value.DefaultProfiles["main"]);
        Assert.True(store2.RemoveAccount(acc.Id!).Ok);
        Assert.Equal(3, store2.Profiles.Value.Accounts.Count);

        // 损坏 JSON 回退到默认值
        prefs.SetString(AppStore.ProfilesPreferenceKey, "{ not valid json");
        var store3 = NewStore(prefs, new FakeAcpHost());
        store3.EnsureProfilesLoaded();
        Assert.Equal(3, store3.Profiles.Value.Accounts.Count);
        Assert.Equal(4, store3.Profiles.Value.Profiles.Count);
        Assert.Equal("prof-main", store3.Profiles.Value.DefaultProfiles["main"]);

        // 缺失 key 同样使用默认值
        var emptyPrefs = new MemoryPreferencesStore();
        var store4 = NewStore(emptyPrefs, new FakeAcpHost());
        store4.EnsureProfilesLoaded();
        Assert.Equal(3, store4.Profiles.Value.Accounts.Count);
        Assert.Equal(4, store4.Profiles.Value.Profiles.Count);
    }

    [Fact]
    public void ResetProfiles_ViaUi_RestoresDefaultsAndClosesForms()
    {
        var prefs = new MemoryPreferencesStore();
        var store = NewStore(prefs, new FakeAcpHost());
        store.EnsureProfilesLoaded();
        var acc = store.AddAccount("临时重置测试", "openai", AccountAuthType.None, "");
        Assert.True(acc.Ok);
        var prof = store.AddProfile("临时配置", ModelRole.Main, "openai", acc.Id!, "temp-model-xyz");
        Assert.True(prof.Ok);
        var root = MountStore(store, ["--settings"]);
        Assert.Equal(4, ByClass(root, "account-row").Count);
        Assert.Equal(5, ByClass(root, "profile-row").Count);
        Assert.Contains("临时配置", TreeText(root));

        Click(root, Assert.Single(ByClass(root, "account-add")));
        Click(root, Assert.Single(ByClass(root, "profile-add")));
        Assert.Single(ByClass(root, "account-form"));
        Assert.Single(ByClass(root, "profile-form"));

        Click(root, Assert.Single(ByClass(root, "profiles-reset")));
        Assert.Empty(ByClass(root, "account-form"));
        Assert.Empty(ByClass(root, "profile-form"));
        Assert.Equal(3, store.Profiles.Value.Accounts.Count);
        Assert.Equal(4, store.Profiles.Value.Profiles.Count);
        Assert.Equal("prof-main", store.Profiles.Value.DefaultProfiles["main"]);
        Assert.Equal(3, ByClass(root, "account-row").Count);
        Assert.Equal(4, ByClass(root, "profile-row").Count);
        Assert.DoesNotContain("临时配置", TreeText(root));
        Assert.Contains("已恢复默认", store.Toast.Value);
        Assert.Equal("ok", store.ToastKind.Value);
        string saved = prefs.GetString(AppStore.ProfilesPreferenceKey, string.Empty) ?? string.Empty;
        Assert.DoesNotContain("temp-model-xyz", saved);
        Assert.Contains("prof-main", saved);
    }

    [Fact]
    public void Store_LoadsLazilyFromPreferencesAndResetClearsApplyNote()
    {
        var prefs = new MemoryPreferencesStore();
        var store = NewStore(prefs, new FakeAcpHost());
        Assert.Equal(3, store.Profiles.Value.Accounts.Count);
        store.LastApplyNote.Value = "old note";
        var reset = store.ResetProfilesToDefaults();
        Assert.True(reset.Ok);
        Assert.Equal(string.Empty, store.LastApplyNote.Value);
        Assert.Equal(3, store.Profiles.Value.Accounts.Count);
        string loadedKey = prefs.GetString(AppStore.ProfilesPreferenceKey, string.Empty) ?? string.Empty;
        Assert.False(string.IsNullOrWhiteSpace(loadedKey));
        Assert.Contains("prof-main", loadedKey);
    }
}
