using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.Platform;
using Xunit;

namespace AwaDock.Tests;

/// <summary>真实桌面宿主（不提供 Demo 后端、不预置演示会话）的行为回归。</summary>
public sealed class RealProjectModeTests
{
    sealed class RealHost : IHostServices
    {
        readonly DemoHostServices _inner;
        public RealHost(string workspace, bool openCodeInstalled = false)
        {
            _inner = new DemoHostServices("Desktop", workspace);
            OpenCodeInstalled = openCodeInstalled;
        }

        public bool OpenCodeInstalled { get; }
        public string HostName => "Desktop";
        public bool CanRunProcesses => true;
        public string DefaultWorkspace => _inner.DefaultWorkspace;
        public bool SupportsAutoUpdate => false;

        public IReadOnlyList<BackendInfo> DetectBackends() =>
        [
            new(AgentEventParser.BackendOpenCode, "OpenCode", "ACP Agent", "opencode", "opencode acp", OpenCodeInstalled, OpenCodeInstalled ? "1.0" : string.Empty),
            new(AgentEventParser.BackendClaude, "Claude Code", "本地 CLI", "claude", "claude", false, string.Empty),
            new(AgentEventParser.BackendCodex, "Codex", "本地 CLI", "codex", "codex", false, string.Empty),
        ];

        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct) =>
            Task.FromException(new InvalidOperationException("not used in test"));
        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) =>
            Task.FromResult(new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), string.Empty));
        public Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct) =>
            Task.FromResult(string.Empty);
        public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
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

    static AppStore NewStore(MemoryPreferencesStore? prefs, IHostServices host)
    {
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 600_000 };
        store.AttachPreferences(prefs, host);
        return store;
    }

    [Fact]
    public void RealDesktopHost_StartsClean_WithRealWorkspaceAndNoDemoData()
    {
        var store = NewStore(null, new RealHost(@"C:\work\my-project"));
        try
        {
            Assert.Empty(store.Sessions.Value);
            Assert.Empty(store.Dock.Value.Windows);
            Assert.Equal(string.Empty, store.ActiveChatId.Value);
            Assert.Equal(@"C:\work\my-project", store.Workspace.Value);
            Assert.DoesNotContain(store.Backends.Value, b => b.Id == AgentEventParser.BackendDemo || b.IsDemo);
            Assert.False(store.Git.Value.IsDemo);
            Assert.Equal(AgentEventParser.BackendOpenCode, store.ActiveBackendId.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void RealDesktopHost_MigratesAwayLegacyDemoWorkspaceSessionsAndLayout()
    {
        var prefs = new MemoryPreferencesStore();
        var demoStore = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 600_000 };
        demoStore.AttachPreferences(prefs, new DemoHostServices("Browser"));
        demoStore.FlushSessions();
        demoStore.PersistLayout();
        demoStore.Dispose();

        var store = NewStore(prefs, new RealHost(@"C:\work\new-project"));
        try
        {
            Assert.Empty(store.Sessions.Value);
            Assert.Empty(store.Dock.Value.Windows);
            Assert.Equal(@"C:\work\new-project", store.Workspace.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void RealDesktopHost_NewSessionUsesRealBackend_AndNeverRunsDemoScript()
    {
        var store = NewStore(null, new RealHost(@"C:\work\my-project", openCodeInstalled: false));
        try
        {
            var session = store.NewSession();
            Assert.Equal(AgentEventParser.BackendOpenCode, session.BackendId);
            Assert.False(session.IsDemoBackend);

            store.Send(session, "hello");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (session.Status.Value == SessionStatus.Running && sw.ElapsedMilliseconds < 2000)
                Thread.Sleep(15);

            Assert.NotEqual(SessionStatus.Running, session.Status.Value);
            Assert.Contains(session.Items.Value, i => i.Kind == ItemKind.Error && i.Text.Contains("未检测到本机"));
            Assert.DoesNotContain(session.Items.Value, i => i.Kind == ItemKind.Assistant);
        }
        finally { store.Dispose(); }
    }
}
