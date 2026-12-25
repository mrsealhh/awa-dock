using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.Platform;
using Xunit;

namespace AwaDock.Tests;

public sealed class AuditRegressionTests
{
    sealed class AuditHost : IHostServices, ITimeTravelHost
    {
        readonly DemoHostServices _inner = new("AuditDesktop", @"C:\audit\workspace");
        readonly object _gate = new();
        readonly Dictionary<string, List<TimeTravelSnapshotMeta>> _snapshots = new(StringComparer.Ordinal);
        int _snapSeq;

        public Func<string, string, string, string, string, AcpConfigChangeResult>? ConfigHandler { get; set; }
        public TaskCompletionSource<AcpConfigChangeResult>? PendingConfig { get; set; }
        public List<(string ConfigId, string Value)> Calls { get; } = new();

        public string HostName => "AuditDesktop";
        public bool CanRunProcesses => true;
        public string DefaultWorkspace => @"C:\audit\workspace";
        public string TimeTravelNote => string.Empty;

        public IReadOnlyList<BackendInfo> DetectBackends() =>
        [
            new(AgentEventParser.BackendDemo, "Demo 离线脚本", "内置", "demo", "演示", true, "内置 v1", true),
            new(AgentEventParser.BackendOpenCode, "OpenCode", "ACP Agent", "opencode", "opencode acp", true, "opencode 2.6.6"),
        ];

        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct) =>
            throw new InvalidOperationException("not used");

        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct)
        {
            Calls.Add((configId, value));
            if (PendingConfig is not null) return PendingConfig.Task;
            if (ConfigHandler is not null)
                return Task.FromResult(ConfigHandler(backendId, workspace, sessionId, configId, value));
            return Task.FromResult(new AcpConfigChangeResult(true, Array.Empty<AcpConfigOption>(), string.Empty));
        }

        public Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct) =>
            Task.FromResult(string.Empty);

        public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void AttachPlatform(PlatformServices platform) { }

        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) =>
            _inner.ListWorkspaceFilesAsync(workspace, ct);

        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) =>
            _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);

        public bool SupportsAutoUpdate => false;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct) =>
            Task.FromResult(new UpdateCheckResult(false, false, null, "unsupported"));
        public Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct) =>
            Task.FromResult(new UpdateDownloadResult(false, string.Empty, string.Empty, "unsupported"));
        public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) => Task.FromResult(false);
        public void ExitForRestart() { }

        static string Key(string workspace, string sessionId) => workspace + "|" + sessionId;

        public Task<TimeTravelSnapshotMeta?> CaptureTimeTravelSnapshotAsync(
            string workspace, string sessionId, int turnNumber, string label, string title, int itemCount, CancellationToken ct)
        {
            lock (_gate)
            {
                string id = "audit-snap-" + (++_snapSeq).ToString(CultureInfo.InvariantCulture);
                var snapshot = TimeTravelCapture.CreateSnapshot(
                    id, sessionId, workspace, turnNumber, label, title, itemCount, DateTimeOffset.Now,
                    Array.Empty<TimeTravelFileSnapshot>());
                string key = Key(workspace, sessionId);
                if (!_snapshots.TryGetValue(key, out var list))
                {
                    list = new List<TimeTravelSnapshotMeta>();
                    _snapshots[key] = list;
                }
                list.Insert(0, snapshot.Meta);
                return Task.FromResult<TimeTravelSnapshotMeta?>(snapshot.Meta);
            }
        }

        public Task<IReadOnlyList<TimeTravelSnapshotMeta>> ListTimeTravelSnapshotsAsync(string workspace, string sessionId, CancellationToken ct)
        {
            lock (_gate)
            {
                if (!_snapshots.TryGetValue(Key(workspace, sessionId), out var list) || list.Count == 0)
                    return Task.FromResult<IReadOnlyList<TimeTravelSnapshotMeta>>(Array.Empty<TimeTravelSnapshotMeta>());
                return Task.FromResult<IReadOnlyList<TimeTravelSnapshotMeta>>(list.ToArray());
            }
        }

        public Task<TimeTravelPreview?> PreviewTimeTravelSnapshotAsync(string workspace, string sessionId, string snapshotId, CancellationToken ct)
        {
            lock (_gate)
            {
                if (!_snapshots.TryGetValue(Key(workspace, sessionId), out var list)) return Task.FromResult<TimeTravelPreview?>(null);
                var meta = list.FirstOrDefault(m => m.SnapshotId == snapshotId);
                if (meta is null) return Task.FromResult<TimeTravelPreview?>(null);
                var diff = new TimeTravelDiff { SnapshotId = snapshotId };
                return Task.FromResult<TimeTravelPreview?>(new TimeTravelPreview(meta, diff, 0, 0));
            }
        }

        public Task<TimeTravelRestoreResult> RestoreTimeTravelSnapshotAsync(string workspace, string sessionId, string snapshotId, CancellationToken ct) =>
            Task.FromResult(TimeTravelRestoreResult.Succeeded(0, 0, Array.Empty<string>(), "bk", "mem://bk", "已恢复"));

        public Task<bool> DeleteTimeTravelSnapshotAsync(string workspace, string sessionId, string snapshotId, CancellationToken ct)
        {
            lock (_gate)
            {
                if (!_snapshots.TryGetValue(Key(workspace, sessionId), out var list)) return Task.FromResult(false);
                int idx = list.FindIndex(m => m.SnapshotId == snapshotId);
                if (idx < 0) return Task.FromResult(false);
                list.RemoveAt(idx);
                return Task.FromResult(true);
            }
        }
    }

    static IReadOnlyList<AcpConfigOption> SampleOptions() =>
    [
        new AcpConfigOption("model", "Model", "model", "select", "deepseek/deepseek-v4-pro",
        [
            new AcpConfigOptionValue("deepseek/deepseek-v4-pro", "DeepSeek / DeepSeek V4 Pro"),
            new AcpConfigOptionValue("deepseek/deepseek-flash", "DeepSeek / DeepSeek V4.1 Flash"),
        ]),
        new AcpConfigOption("effort", "Effort", "thought_level", "select", "high",
        [
            new AcpConfigOptionValue("low", "Low"),
            new AcpConfigOptionValue("high", "High"),
        ]),
        new AcpConfigOption("mode", "Session Mode", "mode", "select", "build",
        [
            new AcpConfigOptionValue("build", "Build"),
            new AcpConfigOptionValue("plan", "Plan"),
        ]),
    ];

    static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs)
    {
        var start = DateTime.UtcNow;
        while ((DateTime.UtcNow - start).TotalMilliseconds < timeoutMs)
        {
            try { if (condition()) return true; } catch { }
            await Task.Delay(25);
        }
        return condition();
    }

    [Fact]
    public async Task ApplyProfile_FallbackModel_SchedulesSessionPersistence()
    {
        var prefs = new MemoryPreferencesStore();
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(prefs, new AuditHost());
        var session = store.ActiveChat!;
        Assert.True(session.IsSeed);

        store.FlushSessions();
        string initial = prefs.GetString(AppStore.SessionsPreferenceKey, string.Empty) ?? string.Empty;
        Assert.DoesNotContain("gpt-5-codex", initial);

        var result = await store.ApplyProfileToSessionAsync(session, "prof-commit");
        Assert.True(result.Ok);
        Assert.False(result.AppliedToAcp);
        Assert.Equal("gpt-5-codex", session.Model.Value);

        bool persisted = await WaitUntilAsync(
            () => (prefs.GetString(AppStore.SessionsPreferenceKey, string.Empty) ?? string.Empty).Contains("gpt-5-codex"),
            2500);
        Assert.True(persisted, "fallback apply should schedule session persistence");
        store.Dispose();
    }

    [Fact]
    public async Task ApplyProfile_PartialAcpFailure_ReportsAppliedCountAndKeepsFirstChange()
    {
        var host = new AuditHost();
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(new MemoryPreferencesStore(), host);
        store.ActiveBackendId.Value = AgentEventParser.BackendOpenCode;
        var session = store.NewSession();
        var options = SampleOptions();
        store.ApplyEvent(session, new AgentEvent(AgentEventKind.SessionInit,
            ExternalSessionId: "ses_audit_1", Model: "deepseek/deepseek-v4-pro", ConfigOptions: options));

        host.ConfigHandler = (_, _, _, configId, value) =>
        {
            if (configId == "model")
            {
                var next = SampleOptions().Select(o => o.Id == "model" ? o with { CurrentValue = value } : o).ToList();
                return new AcpConfigChangeResult(true, next, string.Empty);
            }
            return new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "remote rejected");
        };

        var result = await store.ApplyProfileToSessionAsync(session, "prof-main");
        Assert.False(result.Ok);
        Assert.Contains("1/3", result.Message);
        Assert.Contains("effort", result.Message);
        Assert.Contains("remote rejected", result.Message);
        Assert.Equal(["model", "effort"], host.Calls.Select(c => c.ConfigId).ToArray());
        Assert.Equal("deepseek/deepseek-v4-pro", session.ConfigOptions.Value.Single(o => o.Id == "model").CurrentValue);
        Assert.False(store.ApplyBusy.Value);
    }

    [Fact]
    public async Task SetAcpConfigOption_ConcurrentSwitch_IsRejectedWhileInFlight()
    {
        var host = new AuditHost();
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(new MemoryPreferencesStore(), host);
        store.ActiveBackendId.Value = AgentEventParser.BackendOpenCode;
        var session = store.NewSession();
        store.ApplyEvent(session, new AgentEvent(AgentEventKind.SessionInit,
            ExternalSessionId: "ses_audit_cfg", Model: "deepseek/deepseek-v4-pro", ConfigOptions: SampleOptions()));

        var pending = new TaskCompletionSource<AcpConfigChangeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.PendingConfig = pending;
        var first = store.SetAcpConfigOptionAsync(session, "model", "deepseek/deepseek-flash");
        Assert.Single(host.Calls);

        await store.SetAcpConfigOptionAsync(session, "effort", "low");
        Assert.Contains("正在切换其它配置项", store.Toast.Value);
        Assert.Single(host.Calls);
        Assert.False(first.IsCompleted);

        pending.SetResult(new AcpConfigChangeResult(true, SampleOptions(), string.Empty));
        await first;
        host.PendingConfig = null;
        host.ConfigHandler = (_, _, _, id, val) =>
            new AcpConfigChangeResult(true, SampleOptions().Select(o => o.Id == id ? o with { CurrentValue = val } : o).ToList(), string.Empty);
        await store.SetAcpConfigOptionAsync(session, "effort", "low");
        Assert.Equal(2, host.Calls.Count);
        Assert.Equal("low", session.ConfigOptions.Value.Single(o => o.Id == "effort").CurrentValue);
    }

    [Fact]
    public async Task RestoreConversation_AfterPersistence_UsesHiddenItemWindowOffset()
    {
        var host = new AuditHost();
        var store1 = new AppStore { SkipDemoDelay = true };
        store1.AttachPreferences(new MemoryPreferencesStore(), host);
        var session = store1.NewSession();
        for (int i = 0; i < 5; i++)
            store1.ApplyEvent(session, new AgentEvent(AgentEventKind.Notice, Text: "notice " + i.ToString(CultureInfo.InvariantCulture)));
        await store1.CaptureSnapshotAsync(session);
        string earlyId = Assert.Single(store1.Snapshots.Value).SnapshotId;

        for (int i = 5; i < 65; i++)
            store1.ApplyEvent(session, new AgentEvent(AgentEventKind.Notice, Text: "notice " + i.ToString(CultureInfo.InvariantCulture)));
        await store1.CaptureSnapshotAsync(session);
        string lateId = store1.Snapshots.Value.First(m => m.SnapshotId != earlyId).SnapshotId;

        for (int i = 65; i < 70; i++)
            store1.ApplyEvent(session, new AgentEvent(AgentEventKind.Notice, Text: "notice " + i.ToString(CultureInfo.InvariantCulture)));
        Assert.Equal(70, session.Items.Value.Count);
        string saved = store1.SerializeSessionsForTest()!;

        var store2 = new AppStore { SkipDemoDelay = true };
        store2.AttachPreferences(new MemoryPreferencesStore(), host);
        Assert.True(store2.RestoreSessionsFromJson(saved));
        var restored = store2.Session(session.Id)!;
        Assert.Equal(60, restored.Items.Value.Count);
        Assert.Equal("notice 10", restored.Items.Value[0].Text);
        await store2.RefreshSnapshotsAsync(restored);

        // 边界 5 位于已省略的历史窗口（前 10 条）内：必须拒绝，不能按 5 条错误截断当前 60 条。
        await store2.RestoreConversationAsync(earlyId);
        Assert.Contains("早于当前保留的历史窗口", store2.TimeTravelError.Value);
        Assert.Equal(60, restored.Items.Value.Count);
        Assert.Equal("notice 10", restored.Items.Value[0].Text);

        // 边界 65 落在保留窗口内（隐藏 10 + 当前 60 = 70）：应保留当前窗口的前 55 条（原始 10..64）。
        await store2.RestoreConversationAsync(lateId);
        Assert.Equal(string.Empty, store2.TimeTravelError.Value);
        Assert.Equal(55, restored.Items.Value.Count);
        Assert.Equal("notice 10", restored.Items.Value[0].Text);
        Assert.Equal("notice 64", restored.Items.Value[^1].Text);

        // 再次持久化后边界 65 仍应识别为 Noop（隐藏偏移随会话一起持久化）。
        string saved2 = store2.SerializeSessionsForTest()!;
        var store3 = new AppStore { SkipDemoDelay = true };
        store3.AttachPreferences(new MemoryPreferencesStore(), host);
        Assert.True(store3.RestoreSessionsFromJson(saved2));
        var restored3 = store3.Session(session.Id)!;
        await store3.RefreshSnapshotsAsync(restored3);
        await store3.RestoreConversationAsync(lateId);
        Assert.Equal(string.Empty, store3.TimeTravelError.Value);
        Assert.Contains("无需回退", store3.Toast.Value);
        Assert.Equal(55, restored3.Items.Value.Count);
    }
}
