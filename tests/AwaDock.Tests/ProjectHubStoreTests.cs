using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.Platform;
using Xunit;

namespace AwaDock.Tests;

public sealed class ProjectHubStoreTests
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
            new(AgentEventParser.BackendOpenCode, "OpenCode", "ACP Agent", "opencode", "opencode acp", true, "1.0"),
            new(AgentEventParser.BackendClaude, "Claude Code", "本地 CLI", "claude", "claude", false, string.Empty),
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

    [Fact]
    public void Startup_RegistersCurrentWorkspace_AndExistingSessionWorkspaces_WhenNoRegistry()
    {
        var store = NewStore(new DemoHostServices("Headless", @"C:\work\current"));
        try
        {
            Assert.Equal(2, store.Projects.Value.Count);
            Assert.Contains(store.Projects.Value, p => ProjectRegistry.PathsEqual(p.Path, @"C:\work\current"));
            Assert.Contains(store.Projects.Value, p => ProjectRegistry.PathsEqual(p.Path, @"F:\gitlab\awa-dock"));
            Assert.NotNull(store.CurrentProject);
            Assert.True(ProjectRegistry.PathsEqual(@"C:\work\current", store.CurrentProject!.Path));
            // 当前工作区最后登记，最近打开排序应位于最前
            Assert.True(ProjectRegistry.PathsEqual(@"C:\work\current", store.SortedProjects()[0].Path));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void Startup_RealDesktopHost_RegistersCurrentWorkspaceOnly_AndPersists()
    {
        var prefs = new MemoryPreferencesStore();
        var host = new FakeDesktopHost(@"C:\work\alpha");
        var store = NewStore(host, prefs);
        try
        {
            Assert.Single(store.Projects.Value);
            Assert.Equal("alpha", store.Projects.Value[0].Name);
            Assert.True(store.Projects.Value[0].Pinned == false);
            string? raw = prefs.GetString(AppStore.ProjectsPreferenceKey, string.Empty);
            Assert.False(string.IsNullOrWhiteSpace(raw));
            Assert.Contains("\"projects\"", raw);
            Assert.Contains("alpha", raw);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task OpenProjectAsync_SwitchesWorkspace_RefreshesCaches_AndRestoresExistingSession()
    {
        var prefs = new MemoryPreferencesStore();
        var store = NewStore(new FakeDesktopHost(@"C:\work\alpha"), prefs);
        try
        {
            // 先污染缓存状态，切换后应被清空
            store.WorkspaceFiles.Value = [new WorkspaceFileEntry("stale.cs", "stale.cs", false, 10, "csharp")];
            store.ExtensionsError.Value = "stale-extension-error";
            store.CapabilityError.Value = "stale-capability-error";

            Assert.True(await store.OpenProjectAsync("C:/work/beta/"));
            Assert.Equal(@"C:\work\beta", store.Workspace.Value);
            Assert.Equal(2, store.Projects.Value.Count);
            Assert.Equal("beta", store.CurrentProject!.Name);
            Assert.Empty(store.WorkspaceFiles.Value);
            Assert.Equal(string.Empty, store.ExtensionsError.Value);
            Assert.Equal(string.Empty, store.CapabilityError.Value);

            var betaSession = Assert.Single(store.Sessions.Value);
            Assert.True(ProjectRegistry.PathsEqual(@"C:\work\beta", betaSession.Workspace.Value));
            Assert.Equal(betaSession.Id, store.ActiveChatId.Value);

            // 新会话归属当前项目
            var another = store.NewSession();
            Assert.True(ProjectRegistry.PathsEqual(@"C:\work\beta", another.Workspace.Value));

            // 切回 alpha：alpha 尚无会话，自动新建一条归属 alpha 的会话
            Assert.True(await store.OpenProjectAsync(@"c:/work/ALPHA"));
            var alphaSession = store.ActiveChat;
            Assert.NotNull(alphaSession);
            Assert.True(ProjectRegistry.PathsEqual(@"C:\work\alpha", alphaSession!.Workspace.Value));
            Assert.Equal(3, store.Sessions.Value.Count);

            // 再切到 beta：自动打开/聚焦已有最近会话，不重复创建
            int before = store.Sessions.Value.Count;
            Assert.True(await store.OpenProjectAsync(@"C:\work\beta"));
            Assert.Equal(before, store.Sessions.Value.Count);
            Assert.Equal(another.Id, store.ActiveChatId.Value);
            Assert.Equal(2, store.Projects.Value.Count);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task Projects_PersistAcrossRestart_IncludingRenamePinRemove_AndKeepSessions()
    {
        var prefs = new MemoryPreferencesStore();
        var host = new FakeDesktopHost(@"C:\work\alpha");
        var store1 = NewStore(host, prefs);
        string gammaSessionId;
        try
        {
            await store1.OpenProjectAsync(@"C:\work\beta");
            await store1.OpenProjectAsync(@"C:\work\gamma");
            gammaSessionId = store1.ActiveChatId.Value;
            Assert.True(store1.PinProject(@"C:\work\beta"));
            Assert.True(store1.RenameProject(@"C:\work\beta", "Beta 主力"));
            Assert.True(store1.RemoveProject(@"C:\work\gamma"));
            Assert.Equal(2, store1.Projects.Value.Count);
            // 移除只影响项目列表，不删会话，也不切换当前工作区
            Assert.NotNull(store1.Session(gammaSessionId));
            Assert.True(ProjectRegistry.PathsEqual(@"C:\work\gamma", store1.Workspace.Value));
            Assert.Null(store1.CurrentProject);
        }
        finally { store1.Dispose(); }

        string? persisted = prefs.GetString(AppStore.ProjectsPreferenceKey, string.Empty);
        Assert.Contains("Beta 主力", persisted);

        var store2 = NewStore(host, prefs);
        try
        {
            Assert.Equal(2, store2.Projects.Value.Count);
            var beta = store2.Projects.Value.Single(p => p.Name == "Beta 主力");
            Assert.True(beta.Pinned);
            Assert.DoesNotContain(store2.Projects.Value, p => ProjectRegistry.PathsEqual(p.Path, @"C:\work\gamma"));
            // 会话仍保持全局持久化
            Assert.NotNull(store2.Session(gammaSessionId));
            // 启动刷新了当前工作区（gamma 已移除，不重新登记）的最近项目排序
            Assert.Equal(new[] { "Beta 主力", "alpha" }, store2.SortedProjects().Select(p => p.Name).ToArray());
        }
        finally { store2.Dispose(); }
    }

    [Fact]
    public async Task AddProjectAsync_UsesPickFolder_RegistersAndSwitches()
    {
        var host = new FakeDesktopHost(@"C:\work\alpha") { PickFolderPath = @"C:\work\picked" };
        var store = NewStore(host);
        try
        {
            Assert.True(await store.AddProjectAsync());
            Assert.Equal(@"C:\work\picked", store.Workspace.Value);
            Assert.Contains(store.Projects.Value, p => ProjectRegistry.PathsEqual(p.Path, @"C:\work\picked"));
            Assert.NotNull(store.ActiveChat);
            Assert.True(ProjectRegistry.PathsEqual(@"C:\work\picked", store.ActiveChat!.Workspace.Value));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task AddProjectAsync_BrowserDemo_IsGraceful_AndOpenProjectStillWorks()
    {
        var store = NewStore(new DemoHostServices("Headless", @"C:\work\demo"));
        try
        {
            int before = store.Projects.Value.Count;
            Assert.False(await store.AddProjectAsync());
            Assert.Equal(before, store.Projects.Value.Count);
            Assert.Equal(store.T("toast.project.pickUnsupported"), store.Toast.Value);

            // 浏览器 DemoHost 也能切换/登记任意项目路径（不启动进程）
            Assert.True(await store.OpenProjectAsync(@"C:\work\demo-two"));
            Assert.Equal(@"C:\work\demo-two", store.Workspace.Value);
            Assert.Contains(store.Projects.Value, p => ProjectRegistry.PathsEqual(p.Path, @"C:\work\demo-two"));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task OpenProjectFromSession_SwitchesWorkspaceAndOpensSession()
    {
        var store = NewStore(new FakeDesktopHost(@"C:\work\alpha"));
        try
        {
            var alpha = store.NewSession();
            Assert.True(await store.OpenProjectAsync(@"C:\work\beta"));
            var beta = store.ActiveChat!;
            Assert.True(await store.OpenProjectAsync(@"C:\work\alpha"));
            Assert.Equal(alpha.Id, store.ActiveChatId.Value);

            Assert.True(store.OpenProjectFromSession(beta.Id));
            Assert.Equal(@"C:\work\beta", store.Workspace.Value);
            Assert.Equal(beta.Id, store.ActiveChatId.Value);
            Assert.NotNull(store.Session(alpha.Id));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task ProjectSessionGroups_IncludeEmptyProjects_UnregisteredSessions_AndMissingFlag()
    {
        var store = NewStore(new FakeDesktopHost(@"C:\work\alpha"));
        try
        {
            var alphaSession = store.NewSession();
            // 扩展分组：会话存在但工作区未登记
            var orphan = new ChatSession { Id = "s900", Accent = "blue", BackendId = AgentEventParser.BackendDemo };
            orphan.Title.Value = "Orphan";
            orphan.Workspace.Value = @"C:\work\orphan";
            orphan.Branch.Value = "main";
            store.Sessions.Value = [.. store.Sessions.Value, orphan];

            await store.OpenProjectAsync(@"C:\work\beta");
            store.OpenProjectFromStartArgs(@"C:\work\empty");
            store.PinProject(@"C:\work\empty");

            // 移除当前 alpha 之外再验证分组
            var groups = store.ProjectSessionGroups();
            var empty = groups.Single(g => g.Name == "empty");
            Assert.True(empty.IsRegistered);
            Assert.True(empty.Project!.Pinned);
            Assert.Empty(empty.Sessions);
            Assert.True(empty.IsMissing);

            var orphanGroup = groups.Single(g => ProjectRegistry.PathsEqual(g.Path, @"C:\work\orphan"));
            Assert.False(orphanGroup.IsRegistered);
            Assert.Null(orphanGroup.Project);
            Assert.Single(orphanGroup.Sessions);
            Assert.Equal("main", orphanGroup.Branch);

            var alphaGroup = groups.Single(g => ProjectRegistry.PathsEqual(g.Path, @"C:\work\alpha"));
            Assert.Single(alphaGroup.Sessions);
            Assert.Equal(alphaSession.Id, alphaGroup.Sessions[0].Id);

            // 固定项目排在最前
            Assert.Equal("empty", groups[0].Name);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void OpenProjectFolder_OpensExistingDirectory_AndWarnsOnMissing()
    {
        string dir = Path.Combine(Path.GetTempPath(), "awadock-proj-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var host = new FakeDesktopHost(dir);
        var store = NewStore(host);
        try
        {
            Assert.True(store.OpenProjectFolder(dir));
            Assert.Contains(host.ShellCommands, c => c.Contains("explorer", StringComparison.OrdinalIgnoreCase) || c.Contains("xdg-open", StringComparison.OrdinalIgnoreCase));

            string missing = Path.Combine(Path.GetTempPath(), "awadock-missing-" + Guid.NewGuid().ToString("N"));
            Assert.False(store.OpenProjectFolder(missing));
            Assert.Contains("不存在", store.Toast.Value);
        }
        finally
        {
            store.Dispose();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void RenameValidation_EmptyNameKeepsOldName()
    {
        var store = NewStore(new FakeDesktopHost(@"C:\work\alpha"));
        try
        {
            string id = store.CurrentProject!.Id;
            store.BeginRenameProject(id);
            Assert.True(store.ProjectSwitcherOpen.Value);
            Assert.Equal("alpha", store.ProjectRenameDraft.Value);
            store.SetProjectRenameDraft("   ");
            Assert.False(store.ConfirmRenameProject());
            Assert.Equal("alpha", store.ProjectById(id)!.Name);
            store.SetProjectRenameDraft("Alpha Pro");
            Assert.True(store.ConfirmRenameProject());
            Assert.Equal("Alpha Pro", store.ProjectById(id)!.Name);
            Assert.Equal(string.Empty, store.ProjectRenameId.Value);
        }
        finally { store.Dispose(); }
    }
}
