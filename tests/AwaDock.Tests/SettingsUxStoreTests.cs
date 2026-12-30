using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.Platform;
using Xunit;

namespace AwaDock.Tests;

/// <summary>v2.7 设置中心：目录搜索状态与安全重置界面偏好。</summary>
public sealed class SettingsUxStoreTests
{
    const string PrefDark = "awadock.dark.v1";
    const string PrefRightOpen = "awadock.right.open.v1";
    const string PrefRightTool = "awadock.right.tool.v1";
    const string PrefBottomOpen = "awadock.bottom.open.v1";
    const string PrefSidebarOpen = "awadock.sidebar.open.v1";
    const string PrefShowArchived = "awadock.show.archived.v1";

    sealed class CountingVaultHost : IHostServices, ISecretVaultHost
    {
        readonly DemoHostServices _inner;
        public CountingVaultHost(string workspace) => _inner = new DemoHostServices("Headless", workspace);

        public Dictionary<string, string> Secrets { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int StoreCalls;
        public int GetCalls;
        public int DeleteCalls;
        public int ListCalls;

        public string HostName => _inner.HostName;
        public bool CanRunProcesses => _inner.CanRunProcesses;
        public string DefaultWorkspace => _inner.DefaultWorkspace;
        public bool SupportsAutoUpdate => _inner.SupportsAutoUpdate;

        public IReadOnlyList<BackendInfo> DetectBackends() => _inner.DetectBackends();
        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct) => _inner.RunAgentAsync(request, onEvent, ct);
        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) =>
            _inner.SetAcpConfigOptionAsync(backendId, workspace, sessionId, configId, value, ct);
        public Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct) => _inner.RunShellAsync(command, cwd, onLine, ct);
        public Task<string?> PickFolderAsync() => _inner.PickFolderAsync();
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void AttachPlatform(PlatformServices platform) { }
        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) => _inner.ListWorkspaceFilesAsync(workspace, ct);
        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) => _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);
        public Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct) => _inner.CheckForUpdatesAsync(currentVersion, ct);
        public Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct) => _inner.DownloadUpdateAsync(release, onProgress, ct);
        public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) => Task.FromResult(false);
        public void ExitForRestart() { }

        public string Kind => "test-vault";

        public Task<SecretVaultResult> StoreSecretAsync(string key, string secret, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            StoreCalls++;
            Secrets[key] = secret;
            return Task.FromResult(SecretVaultResult.Success());
        }

        public Task<SecretVaultSecretResult> GetSecretAsync(string key, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            GetCalls++;
            return Task.FromResult(Secrets.TryGetValue(key, out string? value)
                ? new SecretVaultSecretResult(true, value, string.Empty)
                : new SecretVaultSecretResult(false, null, "not found"));
        }

        public Task<SecretVaultResult> DeleteSecretAsync(string key, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            DeleteCalls++;
            Secrets.Remove(key);
            return Task.FromResult(SecretVaultResult.Success());
        }

        public Task<SecretVaultKeysResult> ListSecretKeysAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            ListCalls++;
            var keys = Secrets.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
            return Task.FromResult(SecretVaultKeysResult.Success(keys));
        }
    }

    static AppStore NewStore(PreferencesStore? prefs = null, IHostServices? host = null)
    {
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 600_000 };
        store.AttachPreferences(prefs, host ?? new DemoHostServices("Headless"));
        return store;
    }

    static void WaitUntil(Func<bool> condition, int timeoutMs = 3000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            Thread.Sleep(10);
        Assert.True(condition(), "condition not met within timeout");
    }

    static async Task OpenAndEdit(AppStore store, string path, string draft)
    {
        await store.OpenWorkspaceFileAsync(path);
        WaitUntil(() => string.Equals(store.SelectedFilePath.Value, path, StringComparison.OrdinalIgnoreCase)
            && store.SelectedFileContent.Value is not null
            && !store.FileContentLoading.Value);
        store.BeginEdit();
        Assert.True(store.IsEditing.Value);
        store.UpdateDraft(draft);
        Assert.True(store.IsDirty.Value);
    }

    // ---------------------------------------------------------------- search state

    [Fact]
    public void SettingsSearch_StateAndActions_FilterByCurrentLanguageAndTabCounts()
    {
        var prefs = new MemoryPreferencesStore();
        var store = NewStore(prefs);
        try
        {
            Assert.Equal(string.Empty, store.SettingsSearchQuery.Value);
            Assert.False(store.HasSettingsSearch);
            Assert.Empty(store.FilteredSettingsEntries());
            Assert.Equal(0, store.SettingsTabMatchCount("appearance"));

            store.SetSettingsSearchQuery("theme");
            Assert.True(store.HasSettingsSearch);
            var hits = store.FilteredSettingsEntries();
            Assert.NotEmpty(hits);
            Assert.Contains(hits, e => e.Key == "appearance.theme.light");
            Assert.Contains(hits, e => e.Key == "appearance.theme.dark");
            int appearanceCount = store.SettingsTabMatchCount("appearance");
            Assert.Equal(hits.Count(e => e.TabKey == "appearance"), appearanceCount);
            Assert.True(appearanceCount >= 2);
            Assert.Equal(0, store.SettingsTabMatchCount("update"));
            Assert.Equal(0, store.SettingsTabMatchCount("unknown-tab"));

            // 中文查询在英文界面也可命中，反之亦然（目录同时匹配 zh-CN / en-US 词条）。
            store.SetLanguage(Localization.EnUs);
            store.SetSettingsSearchQuery("深色");
            Assert.Contains(store.FilteredSettingsEntries(), e => e.Key == "appearance.theme.dark");
            store.SetLanguage(Localization.ZhCn);
            store.SetSettingsSearchQuery("reset preferences");
            Assert.Contains(store.FilteredSettingsEntries(), e => e.Key == "about.reset");
            Assert.True(store.SettingsTabMatchCount("about") >= 1);

            // 空白查询视为未搜索。
            store.SetSettingsSearchQuery("   \t ");
            Assert.False(store.HasSettingsSearch);
            Assert.Empty(store.FilteredSettingsEntries());
            Assert.Equal(0, store.SettingsTabMatchCount("appearance"));

            store.SetSettingsSearchQuery(null);
            Assert.Equal(string.Empty, store.SettingsSearchQuery.Value);

            // 打开 / 关闭设置弹窗会清理旧搜索。
            store.SetSettingsSearchQuery("dark");
            Assert.True(store.HasSettingsSearch);
            store.OpenDialog("settings");
            Assert.Equal(string.Empty, store.SettingsSearchQuery.Value);

            store.SetSettingsSearchQuery("dark");
            store.CloseDialog();
            Assert.Equal(string.Empty, store.SettingsSearchQuery.Value);

            store.SetSettingsSearchQuery("dark");
            store.ClearSettingsSearch();
            Assert.Equal(string.Empty, store.SettingsSearchQuery.Value);
            Assert.False(store.HasSettingsSearch);
        }
        finally { store.Dispose(); }
    }

    // ---------------------------------------------------------------- reset

    [Fact]
    public async Task ResetInterfacePreferences_RestoresDefaults_Persists_KeepsDataAndVault_AndIsIdempotent()
    {
        const string workspace = @"C:\work\settings-reset";
        const string secret = "sk-reset-secret-7777";
        var prefs = new MemoryPreferencesStore();
        var host = new CountingVaultHost(workspace);
        var store = NewStore(prefs, host);
        try
        {
            // 保留项：模型账户 + 凭据保险库、打开的文件标签 + 草稿、引导与更新偏好。
            var added = store.AddAccount("保留密钥", "openai", AccountAuthType.ApiKey, "", "安全保存", secret);
            Assert.True(added.Ok, added.Message);
            var account = store.Profiles.Value.Accounts.Single(a => a.Id == added.Id);
            Assert.Equal(1, host.StoreCalls);
            Assert.Equal(0, host.DeleteCalls);
            Assert.Equal(secret, host.Secrets[account.SecretKeyName]);
            Assert.DoesNotContain(secret, prefs.GetString(AppStore.ProfilesPreferenceKey, string.Empty) ?? string.Empty);

            await OpenAndEdit(store, "README.md", "# kept draft");
            store.FlushEditorDrafts();
            string tabId = Assert.Single(store.OpenFileTabs.Value).Id;
            Assert.Contains("# kept draft", prefs.GetString(AppStore.EditorDraftsPreferenceKey, string.Empty) ?? string.Empty);

            store.CompleteOnboarding();
            store.SetUpdateAutoCheck(false);
            Assert.True(prefs.GetBool(AppStore.OnboardingPreferenceKey, false));
            Assert.False(prefs.GetBool(AppStore.PrefUpdateAuto, true));

            string[] sessionIds = store.Sessions.Value.Select(s => s.Id).ToArray();
            string[] projectPaths = store.Projects.Value.Select(p => p.Path).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
            string backendId = store.ActiveBackendId.Value;
            int accountCount = store.Profiles.Value.Accounts.Count;
            int profileCount = store.Profiles.Value.Profiles.Count;
            StageLayout baselineLayout = store.Dock.Value.Layout;
            double baselineColSplit = store.Dock.Value.ColSplit;
            double baselineRowSplit = store.Dock.Value.RowSplit;

            // 设置一批非默认界面偏好并持久化。
            store.SetLanguage(Localization.EnUs);
            store.Dark.Value = true;
            store.SidebarOpen.Value = false;
            store.ShowArchived.Value = true;
            store.SetToolPanel("git");
            store.ToggleBottom();
            store.SetSidebarFilterQuery("token");
            store.ToggleSessionPin("demo-review");
            store.ToggleProjectGroupCollapsed(workspace);
            store.RecordRecentPaletteCommand("theme.toggle");
            store.ApplyLayout(StageLayout.Rows2);
            store.SetSplit(0.3, 0.7);
            store.PersistLayout();

            Assert.Equal("en-US", store.Language.Value);
            Assert.True(store.Dark.Value);
            Assert.False(store.SidebarOpen.Value);
            Assert.True(store.ShowArchived.Value);
            Assert.True(store.RightOpen.Value);
            Assert.Equal("git", store.RightTool.Value);
            Assert.True(store.BottomOpen.Value);
            Assert.True(store.HasSidebarFilter);
            Assert.Equal(1, store.PinnedSessionCount);
            Assert.True(store.IsProjectGroupCollapsed(workspace));
            Assert.Equal(["theme.toggle"], store.RecentPaletteCommands().Select(c => c.Id).ToArray());
            Assert.Equal(StageLayout.Rows2, store.Dock.Value.Layout);
            Assert.Contains("demo-review", prefs.GetString(AppStore.SidebarPinsPreferenceKey, string.Empty) ?? string.Empty);
            Assert.Contains("theme.toggle", prefs.GetString(AppStore.RecentPalettePreferenceKey, string.Empty) ?? string.Empty);
            Assert.Equal("en-US", prefs.GetString(AppStore.LanguagePreferenceKey, string.Empty));
            Assert.True(prefs.GetBool(PrefDark, false));

            store.ResetInterfacePreferences();

            // 界面偏好全部恢复默认。
            Assert.False(store.Dark.Value);
            Assert.Equal(Localization.ZhCn, store.Language.Value);
            Assert.False(store.IsEnglish);
            Assert.True(store.SidebarOpen.Value);
            Assert.True(store.RightOpen.Value);
            Assert.Equal("changes", store.RightTool.Value);
            Assert.False(store.BottomOpen.Value);
            Assert.False(store.ShowArchived.Value);
            Assert.False(store.HasSidebarFilter);
            Assert.Equal(string.Empty, store.SidebarFilterQuery.Value);
            Assert.Equal(0, store.PinnedSessionCount);
            Assert.False(store.IsSessionPinned("demo-review"));
            Assert.False(store.IsProjectGroupCollapsed(workspace));
            Assert.Empty(store.RecentPaletteCommands());
            Assert.Empty(store.RecentPaletteCommandIds.Value);
            Assert.Equal(baselineLayout, store.Dock.Value.Layout);
            Assert.Equal(baselineColSplit, store.Dock.Value.ColSplit, 6);
            Assert.Equal(baselineRowSplit, store.Dock.Value.RowSplit, 6);

            // 持久化键同步恢复默认。
            Assert.False(prefs.GetBool(PrefDark, true));
            Assert.Equal(Localization.ZhCn, prefs.GetString(AppStore.LanguagePreferenceKey, string.Empty));
            Assert.True(prefs.GetBool(PrefSidebarOpen, false));
            Assert.True(prefs.GetBool(PrefRightOpen, false));
            Assert.Equal("changes", prefs.GetString(PrefRightTool, string.Empty));
            Assert.False(prefs.GetBool(PrefBottomOpen, true));
            Assert.False(prefs.GetBool(PrefShowArchived, true));
            Assert.DoesNotContain("demo-review", prefs.GetString(AppStore.SidebarPinsPreferenceKey, string.Empty) ?? string.Empty);
            Assert.DoesNotContain("settings-reset", prefs.GetString(AppStore.SidebarCollapsedPreferenceKey, string.Empty) ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(string.Empty, prefs.GetString(AppStore.RecentPalettePreferenceKey, string.Empty));

            // 提示 / 诊断 / 脱敏。
            Assert.Equal("ok", store.ToastKind.Value);
            Assert.Equal("已重置界面偏好，会话、项目与凭据已保留", store.Toast.Value);
            Assert.Contains(store.DiagnosticEntries.Value, e => e.Source == "settings" && e.Title == "界面偏好已重置");
            Assert.All(store.DiagnosticEntries.Value, e =>
            {
                Assert.DoesNotContain(secret, e.Title);
                Assert.DoesNotContain(secret, e.Detail);
            });
            string profilesJson = prefs.GetString(AppStore.ProfilesPreferenceKey, string.Empty) ?? string.Empty;
            Assert.DoesNotContain(secret, profilesJson);
            Assert.DoesNotContain(secret, store.Toast.Value);

            // 保留数据：会话 / 项目 / 工作区 / 后端 / 模型档案与账户 / 凭据保险库 / 文件标签与草稿 / 引导与更新偏好。
            Assert.Equal(sessionIds, store.Sessions.Value.Select(s => s.Id).ToArray());
            Assert.Equal(projectPaths, store.Projects.Value.Select(p => p.Path).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray());
            Assert.Equal(workspace, store.Workspace.Value);
            Assert.Equal(backendId, store.ActiveBackendId.Value);
            Assert.Equal(accountCount, store.Profiles.Value.Accounts.Count);
            Assert.Equal(profileCount, store.Profiles.Value.Profiles.Count);
            Assert.Contains(store.Profiles.Value.Accounts, a => a.Id == added.Id && a.HasSavedSecret);
            Assert.Equal(1, host.StoreCalls);
            Assert.Equal(0, host.DeleteCalls);
            Assert.Equal(secret, host.Secrets[account.SecretKeyName]);

            var tab = Assert.Single(store.OpenFileTabs.Value);
            Assert.Equal(tabId, tab.Id);
            Assert.Equal("README.md", tab.RelativePath);
            Assert.True(tab.IsEditing);
            Assert.True(tab.IsDirty);
            Assert.Equal("# kept draft", tab.Draft);
            Assert.Contains("# kept draft", prefs.GetString(AppStore.EditorDraftsPreferenceKey, string.Empty) ?? string.Empty);

            Assert.True(prefs.GetBool(AppStore.OnboardingPreferenceKey, false));
            Assert.False(store.UpdateAutoCheck.Value);
            Assert.False(prefs.GetBool(AppStore.PrefUpdateAuto, true));

            // 多次调用幂等：不重复破坏数据、不触碰保险库。
            store.ResetInterfacePreferences();
            Assert.False(store.Dark.Value);
            Assert.Equal(Localization.ZhCn, store.Language.Value);
            Assert.True(store.SidebarOpen.Value);
            Assert.True(store.RightOpen.Value);
            Assert.Equal("changes", store.RightTool.Value);
            Assert.False(store.BottomOpen.Value);
            Assert.False(store.ShowArchived.Value);
            Assert.Equal(0, store.PinnedSessionCount);
            Assert.False(store.IsProjectGroupCollapsed(workspace));
            Assert.Empty(store.RecentPaletteCommands());
            Assert.Equal(baselineLayout, store.Dock.Value.Layout);
            Assert.Equal(sessionIds, store.Sessions.Value.Select(s => s.Id).ToArray());
            Assert.Equal(projectPaths, store.Projects.Value.Select(p => p.Path).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray());
            Assert.Contains(store.Profiles.Value.Accounts, a => a.Id == added.Id && a.HasSavedSecret);
            Assert.Equal(1, host.StoreCalls);
            Assert.Equal(0, host.DeleteCalls);
            Assert.Equal(secret, host.Secrets[account.SecretKeyName]);
            Assert.Single(store.OpenFileTabs.Value);
            Assert.Equal("# kept draft", store.OpenFileTabs.Value[0].Draft);
            Assert.Equal("ok", store.ToastKind.Value);
            Assert.Equal("已重置界面偏好，会话、项目与凭据已保留", store.Toast.Value);

            store.FlushSessions();
            store.FlushEditorDrafts();
        }
        finally { store.Dispose(); }

        // 重建 Store：同一偏好存储下界面默认值保持，数据与保留偏好仍在。
        var rebuilt = NewStore(prefs, new DemoHostServices("Headless", workspace));
        try
        {
            Assert.False(rebuilt.Dark.Value);
            Assert.Equal(Localization.ZhCn, rebuilt.Language.Value);
            Assert.True(rebuilt.SidebarOpen.Value);
            Assert.True(rebuilt.RightOpen.Value);
            Assert.Equal("changes", rebuilt.RightTool.Value);
            Assert.False(rebuilt.BottomOpen.Value);
            Assert.False(rebuilt.ShowArchived.Value);
            Assert.Equal(0, rebuilt.PinnedSessionCount);
            Assert.False(rebuilt.IsProjectGroupCollapsed(workspace));
            Assert.Empty(rebuilt.RecentPaletteCommands());
            Assert.Equal(workspace, rebuilt.Workspace.Value);
            Assert.Equal(3, rebuilt.Sessions.Value.Count);
            Assert.Contains(rebuilt.Projects.Value, p => string.Equals(p.Path, workspace, StringComparison.OrdinalIgnoreCase));
            Assert.NotEqual(StageLayout.Rows2, rebuilt.Dock.Value.Layout);
            Assert.True(prefs.GetBool(AppStore.OnboardingPreferenceKey, false));
            Assert.False(rebuilt.UpdateAutoCheck.Value);
            rebuilt.EnsureProfilesLoaded();
            Assert.Contains(rebuilt.Profiles.Value.Accounts, a => a.Label == "保留密钥" && a.HasSavedSecret);
        }
        finally { rebuilt.Dispose(); }
    }
}
