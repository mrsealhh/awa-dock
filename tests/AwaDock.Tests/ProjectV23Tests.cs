using System;
using System.Collections.Generic;
using System.IO;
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

public sealed class ProjectV23Tests
{
    sealed class FakeDesktopHost : IHostServices
    {
        readonly DemoHostServices _inner;
        public FakeDesktopHost(string workspace)
        {
            _inner = new DemoHostServices("Desktop", workspace);
        }

        public string? PickFolderPath { get; set; }
        public string DefaultWorkspace => _inner.DefaultWorkspace;
        public string HostName => "Desktop";
        public bool CanRunProcesses => true;
        public bool SupportsAutoUpdate => false;
        public readonly List<string> ShellCommands = new();

        public IReadOnlyList<BackendInfo> DetectBackends() =>
        [
            new(AgentEventParser.BackendOpenCode, "OpenCode", "ACP Agent", "opencode", "opencode acp", true, "1.2.3"),
            new(AgentEventParser.BackendClaude, "Claude Code", "本地 CLI", "claude", "claude", false, string.Empty),
            new(AgentEventParser.BackendCodex, "Codex", "本地 CLI", "codex", "codex", false, string.Empty),
        ];

        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct) =>
            Task.FromException(new InvalidOperationException("not used"));
        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) =>
            Task.FromResult(new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), string.Empty));
        public Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct)
        {
            ShellCommands.Add(command);
            return Task.FromResult(string.Empty);
        }
        public Task<string?> PickFolderAsync() => Task.FromResult(PickFolderPath);
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void AttachPlatform(PlatformServices platform) { }
        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<WorkspaceFileEntry>>(Array.Empty<WorkspaceFileEntry>());
        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) =>
            Task.FromResult(new WorkspaceFileContent(relativePath, string.Empty, "Text", 0, false, false, "not found"));
        public Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct) =>
            Task.FromResult(new UpdateCheckResult(false, false, null, "unsupported"));
        public Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct) =>
            Task.FromResult(new UpdateDownloadResult(false, string.Empty, string.Empty, "unsupported"));
        public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) => Task.FromResult(false);
        public void ExitForRestart() { }
    }

    static AppStore NewStore(IHostServices host, PreferencesStore? prefs = null)
    {
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 600_000 };
        store.AttachPreferences(prefs, host);
        return store;
    }

    static string TempDir(string prefix)
    {
        string dir = Path.Combine(Path.GetTempPath(), "awadock-v23-" + prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static (UIRoot Root, AppStore Store) Mount(IHostServices host, PreferencesStore? prefs = null)
    {
        var store = NewStore(host, prefs);
        var root = new UIRoot();
        root.Mount(new MainView { Store = store });
        Frames(root);
        return (root, store);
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

    static bool Click(UIRoot root, Element el)
    {
        bool ok = root.Input.DispatchClick(el);
        Frames(root);
        return ok;
    }

    // ---------------------------------------------------------------- onboarding store

    [Fact]
    public void Onboarding_FirstLaunch_RealHost_AutoShows_AndSkipPersists_ResetShowsAgain()
    {
        var prefs = new MemoryPreferencesStore();
        var host = new FakeDesktopHost(@"C:\work\alpha");
        var store = NewStore(host, prefs);
        try
        {
            Assert.True(store.OnboardingOpen.Value);
            Assert.False(store.OnboardingOffline);
            var items = store.OnboardingCliItems();
            Assert.Equal(3, items.Count);
            Assert.True(items.Single(i => i.Id == AgentEventParser.BackendOpenCode).Installed);
            Assert.False(items.Single(i => i.Id == AgentEventParser.BackendClaude).Installed);
            Assert.All(items, i => Assert.False(string.IsNullOrWhiteSpace(store.T(i.HintKey))));

            store.SkipOnboarding();
            Assert.False(store.OnboardingOpen.Value);
            Assert.True(prefs.GetBool(AppStore.OnboardingPreferenceKey, false));
            Assert.Empty(store.Sessions.Value);
            Assert.NotNull(store.CurrentProject);
        }
        finally { store.Dispose(); }

        var store2 = NewStore(host, prefs);
        try
        {
            Assert.False(store2.OnboardingOpen.Value);
            store2.ResetOnboarding();
            Assert.True(store2.OnboardingOpen.Value);
            Assert.False(prefs.GetBool(AppStore.OnboardingPreferenceKey, true));
        }
        finally { store2.Dispose(); }
    }

    [Fact]
    public void Onboarding_ExistingPrefsUser_IsNotForced_AndDemoHostDoesNotAutoShow()
    {
        var prefs = new MemoryPreferencesStore();
        var host = new FakeDesktopHost(@"C:\work\alpha");
        var first = NewStore(host, prefs);
        first.SkipOnboarding();
        first.Dark.Value = true;
        first.PersistLayout();
        first.Dispose();

        // 清掉开关模拟旧版本升级用户（有其它偏好但没有引导状态）
        prefs.SetBool(AppStore.OnboardingPreferenceKey, false);
        var upgraded = NewStore(host, prefs);
        try
        {
            Assert.False(upgraded.OnboardingOpen.Value);
        }
        finally { upgraded.Dispose(); }

        var demo = NewStore(new DemoHostServices("Headless", @"C:\work\demo"));
        try
        {
            Assert.False(demo.OnboardingOpen.Value);
            Assert.True(demo.OnboardingOffline);
        }
        finally { demo.Dispose(); }
    }

    [Fact]
    public async Task Onboarding_Actions_UseCurrent_CancelsPickCleanly_AndPicksProject()
    {
        var temp = TempDir("pick");
        var host = new FakeDesktopHost(@"C:\work\alpha");
        var prefs = new MemoryPreferencesStore();
        var store = NewStore(host, prefs);
        try
        {
            // 取消选择：不产生项目/会话脏记录，引导保持打开
            host.PickFolderPath = null;
            Assert.False(await store.OnboardingPickProjectAsync());
            Assert.True(store.OnboardingOpen.Value);
            Assert.Single(store.Projects.Value);
            Assert.Empty(store.Sessions.Value);
            Assert.Equal(store.T("toast.project.pickCancelled"), store.Toast.Value);

            // 选择有效目录：登记项目并进入第一场会话，完成引导
            host.PickFolderPath = temp;
            Assert.True(await store.OnboardingPickProjectAsync());
            Assert.False(store.OnboardingOpen.Value);
            Assert.True(prefs.GetBool(AppStore.OnboardingPreferenceKey, false));
            Assert.Equal(ProjectRegistry.NormalizePath(temp), store.Workspace.Value);
            Assert.Contains(store.Projects.Value, p => ProjectRegistry.PathsEqual(p.Path, temp));
            Assert.NotNull(store.ActiveChat);
        }
        finally
        {
            store.Dispose();
            try { Directory.Delete(temp, true); } catch { }
        }

        // 使用当前目录：关闭引导并开始/恢复会话
        var host2 = new FakeDesktopHost(@"C:\work\alpha");
        var store2 = NewStore(host2);
        try
        {
            Assert.True(store2.OnboardingOpen.Value);
            Assert.True(store2.OnboardingUseCurrentWorkspace());
            Assert.False(store2.OnboardingOpen.Value);
            Assert.NotNull(store2.ActiveChat);
            Assert.True(ProjectRegistry.PathsEqual(@"C:\work\alpha", store2.ActiveChat!.Workspace.Value));
            Assert.NotNull(store2.Dock.Value.Find(store2.ActiveChat!.WindowId));
        }
        finally { store2.Dispose(); }

        // 浏览器 Demo 宿主：手动打开只显示离线说明，可直接进入
        var demo = NewStore(new DemoHostServices("Headless", @"C:\work\demo"));
        try
        {
            demo.OpenOnboarding();
            Assert.True(demo.OnboardingOpen.Value);
            Assert.True(demo.OnboardingOffline);
            Assert.False(await demo.OnboardingPickProjectAsync());
            Assert.Equal(demo.T("toast.onboarding.offline"), demo.Toast.Value);
            demo.CompleteOnboarding();
            Assert.False(demo.OnboardingOpen.Value);
        }
        finally { demo.Dispose(); }
    }

    // ---------------------------------------------------------------- project layouts / active sessions

    [Fact]
    public async Task ProjectLayouts_AreIsolatedPerProject_AcrossSwitchesAndRestart()
    {
        var prefs = new MemoryPreferencesStore();
        var host = new FakeDesktopHost(@"C:\work\alpha");
        var store = NewStore(host, prefs);
        string alphaSessionId;
        try
        {
            store.SkipOnboarding();
            var a = store.NewSession();
            alphaSessionId = a.Id;
            store.PopOutTool("git"); // alpha 布局：会话 + Git 工具窗
            store.PersistLayout();
            Assert.Contains(store.Dock.Value.Windows, w => w.Kind == WindowKind.Git);

            Assert.True(await store.OpenProjectAsync(@"C:\work\beta"));
            var b = store.ActiveChat!;
            Assert.Empty(store.Dock.Value.Windows.Where(w => w.Kind == WindowKind.Git));
            Assert.NotNull(store.Dock.Value.Find(b.WindowId));
            // beta 默认只打开自身会话，不包含 alpha 的会话窗口
            Assert.DoesNotContain(store.Dock.Value.Windows, w => w.RefId == alphaSessionId);

            // beta 用单窗 + 右侧终端打开，制造和 alpha 不同的布局
            store.PopOutTool("usage");
            store.PersistLayout();
            string? betaActiveWindow = store.Dock.Value.ActiveId;

            // 切回 alpha：恢复 alpha 布局（含 Git 工具窗）
            Assert.True(await store.OpenProjectAsync(@"C:\work\alpha"));
            Assert.Equal(alphaSessionId, store.ActiveChatId.Value);
            Assert.Contains(store.Dock.Value.Windows, w => w.Kind == WindowKind.Git);
            Assert.DoesNotContain(store.Dock.Value.Windows, w => w.RefId == b.Id);

            // 再切到 beta：恢复 beta 布局（含 Usage 工具窗，不含 Git）
            Assert.True(await store.OpenProjectAsync(@"C:\work\beta"));
            Assert.Contains(store.Dock.Value.Windows, w => w.Kind == WindowKind.Usage);
            Assert.DoesNotContain(store.Dock.Value.Windows, w => w.Kind == WindowKind.Git);
            Assert.NotNull(betaActiveWindow);
        }
        finally { store.Dispose(); }

        // 重启后当前项目（beta）恢复 beta 布局；切回 alpha 恢复 alpha 布局
        var store2 = NewStore(host, prefs);
        try
        {
            Assert.Equal(@"C:\work\beta", store2.Workspace.Value);
            Assert.Contains(store2.Dock.Value.Windows, w => w.Kind == WindowKind.Usage);
            Assert.DoesNotContain(store2.Dock.Value.Windows, w => w.Kind == WindowKind.Git);
            Assert.NotNull(store2.Session(alphaSessionId));

            Assert.True(store2.OpenProjectAsync(@"C:\work\alpha").GetAwaiter().GetResult());
            Assert.Contains(store2.Dock.Value.Windows, w => w.Kind == WindowKind.Git);
            Assert.NotNull(store2.Session(alphaSessionId));
        }
        finally { store2.Dispose(); }
    }

    [Fact]
    public void LegacyDockV1_MigratesToCurrentProject_AndDoesNotLeakToOtherProjects()
    {
        var prefs = new MemoryPreferencesStore();
        var host = new FakeDesktopHost(@"C:\work\alpha");
        var layout = DockEngine.OpenTool(DockState.Empty, WindowKind.Git, "Git", "orange");
        prefs.SetString("awadock.dock.v1", DockJson.Serialize(layout));

        var store = NewStore(host, prefs);
        try
        {
            Assert.NotNull(store.Dock.Value.Find(DockEngine.ToolId(WindowKind.Git)));
            string v2 = prefs.GetString(AppStore.DockLayoutsPreferenceKey, string.Empty) ?? string.Empty;
            Assert.Contains("alpha", v2);
            Assert.Equal(string.Empty, prefs.GetString("awadock.dock.v1", "sentinel"));
            Assert.True(prefs.GetBool(AppStore.OnboardingPreferenceKey, false));

            // 另一个项目没有布局，不应继承 alpha 的旧布局
            Assert.True(store.OpenProjectAsync(@"C:\work\beta").GetAwaiter().GetResult());
            Assert.DoesNotContain(store.Dock.Value.Windows, w => w.Kind == WindowKind.Git);

            // 切回 alpha 仍可恢复迁移后的布局
            Assert.True(store.OpenProjectAsync(@"C:\work\alpha").GetAwaiter().GetResult());
            Assert.NotNull(store.Dock.Value.Find(DockEngine.ToolId(WindowKind.Git)));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task ActiveSession_PerProject_IsRestored_AndArchiveDeleteFallsBack()
    {
        var prefs = new MemoryPreferencesStore();
        var host = new FakeDesktopHost(@"C:\work\alpha");
        var store = NewStore(host, prefs);
        string s1, s2;
        try
        {
            store.SkipOnboarding();
            s1 = store.NewSession().Id;
            s2 = store.NewSession().Id;
            store.OpenChat(s1); // 活动会话是较早创建的 s1，而不是最后一条 s2
            Assert.Equal(s1, store.ActiveChatId.Value);

            Assert.True(await store.OpenProjectAsync(@"C:\work\beta"));
            var beta = store.ActiveChat!;
            Assert.NotEqual(s1, beta.Id);

            Assert.True(await store.OpenProjectAsync(@"C:\work\alpha"));
            Assert.Equal(s1, store.ActiveChatId.Value);

            // 归档当前活动会话 -> fallback 到同项目剩余会话，而不是继续恢复已归档会话
            Assert.True(store.ArchiveSession(s1));
            Assert.NotEqual(s1, store.ActiveChatId.Value);
            Assert.Equal(s2, store.ActiveChatId.Value);

            Assert.True(await store.OpenProjectAsync(@"C:\work\beta"));
            Assert.True(await store.OpenProjectAsync(@"C:\work\alpha"));
            Assert.Equal(s2, store.ActiveChatId.Value);
            Assert.True(store.Session(s1)!.Archived.Value);
        }
        finally { store.Dispose(); }

        // 重启后仍恢复 alpha 的 s2；删除活动会话后再次切换不应恢复已删除 id
        var store2 = NewStore(host, prefs);
        try
        {
            Assert.Equal(s2, store2.ActiveChatId.Value);
            Assert.True(store2.DeleteSession(s2));
            Assert.Null(store2.Session(s2));
            Assert.NotNull(store2.ActiveChat);
            string fallback = store2.ActiveChatId.Value;
            Assert.NotEqual(s2, fallback);
            Assert.NotEqual(s1, fallback);
            Assert.True(store2.OpenProjectAsync(@"C:\work\beta").GetAwaiter().GetResult());
            Assert.True(store2.OpenProjectAsync(@"C:\work\alpha").GetAwaiter().GetResult());
            Assert.NotEqual(s2, store2.ActiveChatId.Value);
            Assert.NotNull(store2.ActiveChat);
        }
        finally { store2.Dispose(); }
    }

    // ---------------------------------------------------------------- project repair / relocate

    [Fact]
    public async Task RelocateProject_MovesPathSessionsLayout_AndDeduplicates()
    {
        string oldDir = TempDir("old");
        string newDir = TempDir("new");
        string otherDir = TempDir("other");
        var host = new FakeDesktopHost(oldDir);
        var prefs = new MemoryPreferencesStore();
        var store = NewStore(host, prefs);
        try
        {
            store.SkipOnboarding();
            var s = store.NewSession();
            store.PopOutTool("git");
            store.PersistLayout();
            string projectId = store.CurrentProject!.Id;

            // 取消 / 不存在的目标目录：保持当前项目与记录不变
            host.PickFolderPath = null;
            Assert.False(await store.RelocateProjectAsync(projectId));
            Assert.Equal(store.T("toast.project.pickCancelled"), store.Toast.Value);
            Assert.Equal(ProjectRegistry.NormalizePath(oldDir), store.Workspace.Value);

            host.PickFolderPath = Path.Combine(newDir, "does-not-exist");
            Assert.False(await store.RelocateProjectAsync(projectId));
            Assert.Contains(store.T("toast.project.folderMissing").Split('{')[0], store.Toast.Value);
            Assert.Equal(ProjectRegistry.NormalizePath(oldDir), store.Workspace.Value);

            // 重新定位到有效新目录：项目路径、会话工作区、布局与当前工作区一起迁移
            host.PickFolderPath = newDir;
            Assert.True(await store.RelocateProjectAsync(projectId));
            Assert.Equal(ProjectRegistry.NormalizePath(newDir), store.Workspace.Value);
            Assert.True(store.IsCurrentProject(store.ProjectById(projectId)!));
            Assert.Equal(ProjectRegistry.NormalizePath(newDir), store.Session(s.Id)!.Workspace.Value);
            Assert.NotNull(store.Dock.Value.Find(DockEngine.ToolId(WindowKind.Git)));
            Assert.Contains("重新定位", store.Toast.Value);

            // 新增另一项目，再把旧项目重新定位到同一目录 -> 去重合并
            Assert.True(await store.OpenProjectAsync(otherDir));
            string otherId = store.CurrentProject!.Id;
            host.PickFolderPath = newDir;
            Assert.True(await store.RelocateProjectAsync(otherId));
            var only = Assert.Single(store.Projects.Value);
            Assert.True(ProjectRegistry.PathsEqual(only.Path, newDir));
            Assert.Equal(ProjectRegistry.NormalizePath(newDir), store.Workspace.Value);
        }
        finally
        {
            store.Dispose();
            foreach (string d in new[] { oldDir, newDir, otherDir })
                try { Directory.Delete(d, true); } catch { }
        }
    }

    [Fact]
    public async Task AddProject_CancelPick_KeepsCurrentProjectWithoutDirtyRecord_AndMissingSwitchToasts()
    {
        var host = new FakeDesktopHost(@"C:\work\alpha") { PickFolderPath = null };
        var store = NewStore(host);
        try
        {
            store.SkipOnboarding();
            Assert.False(await store.AddProjectAsync());
            Assert.Equal(store.T("toast.project.pickCancelled"), store.Toast.Value);
            Assert.Equal(@"C:\work\alpha", store.Workspace.Value);
            Assert.Single(store.Projects.Value);

            // 空路径打开：失败提示且不丢当前项目
            Assert.False(await store.OpenProjectAsync("   "));
            Assert.Equal(store.T("toast.project.pathEmpty"), store.Toast.Value);
            Assert.Equal(@"C:\work\alpha", store.Workspace.Value);

            // 切换缺失目录：保留可修复记录并给出清晰警告
            Assert.True(await store.OpenProjectAsync(@"C:\work\missing-x"));
            Assert.True(store.IsPathMissing(store.Workspace.Value));
            Assert.Contains("missing-x", store.Toast.Value);
            Assert.Equal("warn", store.ToastKind.Value);
        }
        finally { store.Dispose(); }
    }

    // ---------------------------------------------------------------- UI

    [Fact]
    public void Ui_Onboarding_ShowsOnRealDesktop_ButtonsWork_AndDemoIsOfflineOnly()
    {
        var host = new FakeDesktopHost(@"C:\work\alpha");
        var (root, store) = Mount(host);
        try
        {
            Assert.True(store.OnboardingOpen.Value);
            Assert.NotEmpty(ByClass(root, "onboarding-layer"));
            Assert.Single(ByClass(root, "onboarding-card"));
            Assert.NotEmpty(ByClass(root, "onboarding-step-1"));
            Assert.NotEmpty(ByClass(root, "onboarding-step-2"));
            Assert.NotEmpty(ByClass(root, "onboarding-step-3"));
            Assert.Equal(3, ByClass(root, "onboarding-cli").Count);
            var badges = ByClass(root, "onboarding-cli-badge");
            Assert.Equal(3, badges.Count);
            Assert.Single(badges, b => b.Classes.Contains("is-on"));
            Assert.Equal(2, badges.Count(b => b.Classes.Contains("is-off")));
            Assert.NotEmpty(ByClass(root, "onboarding-pick-btn"));
            Assert.NotEmpty(ByClass(root, "onboarding-use-btn"));
            Assert.NotEmpty(ByClass(root, "onboarding-skip-btn"));
            Assert.NotEmpty(ByClass(root, "onboarding-start-btn"));

            var skip = ByClass(root, "onboarding-skip-btn")[0];
            Assert.True(Click(root, skip));
            Assert.False(store.OnboardingOpen.Value);
            Assert.Empty(ByClass(root, "onboarding-layer"));

            // 重新打开：设置页入口 / Store.OpenOnboarding
            store.OpenOnboarding();
            Frames(root);
            Assert.NotEmpty(ByClass(root, "onboarding-layer"));
            var use = ByClass(root, "onboarding-use-btn")[0];
            Assert.True(Click(root, use));
            Assert.False(store.OnboardingOpen.Value);
            Assert.NotNull(store.ActiveChat);
            Assert.Empty(ByClass(root, "onboarding-layer"));
        }
        finally { store.Dispose(); }

        var demo = new DemoHostServices("Headless", @"C:\work\demo");
        var (root2, store2) = Mount(demo);
        try
        {
            Assert.False(store2.OnboardingOpen.Value);
            Assert.Empty(ByClass(root2, "onboarding-layer"));
            store2.OpenOnboarding();
            Frames(root2);
            Assert.NotEmpty(ByClass(root2, "onboarding-offline"));
            Assert.NotEmpty(ByClass(root2, "onboarding-enter-btn"));
            Assert.Empty(ByClass(root2, "onboarding-cli-list"));
            Assert.True(Click(root2, ByClass(root2, "onboarding-enter-btn")[0]));
            Assert.False(store2.OnboardingOpen.Value);
        }
        finally { store2.Dispose(); }
    }

    [Fact]
    public void Ui_ProjectRepair_RelocateButtons_VisibleForMissingProjects()
    {
        string target = TempDir("ui-relocate");
        try
        {
            var host = new FakeDesktopHost(@"C:\work\alpha");
            var (root, store) = Mount(host);
            try
            {
                store.SkipOnboarding();
                store.OpenProjectFromStartArgs(@"C:\work\missing-dir");
                Frames(root);

                // 侧栏项目头：缺失目录项目展示重新定位按钮
                var heads = ByClass(root, "proj-head");
                var missingHead = heads.Single(h => h.Classes.Contains("is-missing") && h.Classes.Contains("is-current"));
                Assert.NotEmpty(ByClass(missingHead, "proj-relocate-btn"));

                // 项目切换器：缺失目录行展示重新定位按钮
                store.OpenProjectSwitcher();
                Frames(root);
                var allRows = ByClass(root, "proj-switch-row");
                Assert.NotEmpty(allRows);
                var missingRow = allRows.Single(r => r.Classes.Contains("is-current") && r.Classes.Contains("is-missing"));
                Assert.NotEmpty(ByClass(missingRow, "proj-switch-relocate-btn"));

                // 通过按钮重新定位（Fake 宿主 PickFolderAsync 同步完成）
                host.PickFolderPath = target;
                Assert.True(Click(root, ByClass(missingRow, "proj-switch-relocate-btn")[0]));
                for (int i = 0; i < 5; i++) Frames(root);
                Assert.Equal(ProjectRegistry.NormalizePath(target), store.Workspace.Value);
                Assert.False(store.IsPathMissing(store.Workspace.Value));
                Assert.NotNull(store.CurrentProject);
            }
            finally { store.Dispose(); }
        }
        finally
        {
            try { Directory.Delete(target, true); } catch { }
        }
    }
}
