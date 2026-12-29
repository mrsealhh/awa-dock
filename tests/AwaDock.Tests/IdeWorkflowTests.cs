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

public sealed class IdeWorkflowTests
{
    sealed class FakeTerminalSession : IInteractiveTerminalSession
    {
        readonly object _gate = new();
        readonly InteractiveTerminalCallbacks _callbacks;
        public List<string> Sent { get; } = new();
        public int InterruptCalls;
        public int DisposeCalls;
        public bool AutoReadyOnWrite;
        public bool AutoReadyOnInterrupt = true;
        public bool IsRunning { get; private set; } = true;
        public string CurrentDirectory { get; private set; }

        public FakeTerminalSession(string cwd, InteractiveTerminalCallbacks callbacks)
        {
            CurrentDirectory = cwd;
            _callbacks = callbacks;
        }

        public Task WriteLineAsync(string line, CancellationToken ct)
        {
            lock (_gate) Sent.Add(line);
            if (AutoReadyOnWrite) _callbacks.OnReady?.Invoke();
            return Task.CompletedTask;
        }

        public Task InterruptAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref InterruptCalls);
            if (AutoReadyOnInterrupt) _callbacks.OnReady?.Invoke();
            return Task.CompletedTask;
        }

        public void EmitOutput(string text) => _callbacks.OnOutput(text);
        public void EmitError(string text) => _callbacks.OnError(text);
        public void EmitReady() => _callbacks.OnReady?.Invoke();
        public void EmitDirectory(string dir)
        {
            CurrentDirectory = dir;
            _callbacks.OnDirectoryChanged?.Invoke(dir);
        }

        public void EmitExit(int? code)
        {
            IsRunning = false;
            _callbacks.OnExit(code);
        }

        public void Dispose()
        {
            Interlocked.Increment(ref DisposeCalls);
            bool was;
            lock (_gate)
            {
                was = IsRunning;
                IsRunning = false;
            }
            if (was) _callbacks.OnExit(null);
        }
    }

    sealed class FakeInteractiveHost : IHostServices, IInteractiveTerminalHost
    {
        readonly DemoHostServices _inner = new("FakeDesktop", @"C:\fake\workspace");
        public List<FakeTerminalSession> Sessions { get; } = new();
        public List<string> StartDirs { get; } = new();
        public int StartCalls;
        public bool AutoReadyOnWrite;
        public Exception? StartError;
        public Func<string, CancellationToken, Task<IReadOnlyList<WorkspaceFileEntry>>>? ListHandler;
        public Func<string, string, CancellationToken, Task<WorkspaceFileContent>>? ReadHandler;

        public string HostName => _inner.HostName;
        public bool CanRunProcesses => _inner.CanRunProcesses;
        public string DefaultWorkspace => _inner.DefaultWorkspace;
        public IReadOnlyList<BackendInfo> DetectBackends() => _inner.DetectBackends();
        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct) => _inner.RunAgentAsync(request, onEvent, ct);
        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) => _inner.SetAcpConfigOptionAsync(backendId, workspace, sessionId, configId, value, ct);
        public Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct) => _inner.RunShellAsync(command, cwd, onLine, ct);
        public Task<string?> PickFolderAsync() => _inner.PickFolderAsync();
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void AttachPlatform(PlatformServices platform) { }
        public bool SupportsAutoUpdate => false;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct) => _inner.CheckForUpdatesAsync(currentVersion, ct);
        public Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct) => _inner.DownloadUpdateAsync(release, onProgress, ct);
        public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) => Task.FromResult(false);
        public void ExitForRestart() { }

        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) =>
            ListHandler is not null ? ListHandler(workspace, ct) : _inner.ListWorkspaceFilesAsync(workspace, ct);

        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) =>
            ReadHandler is not null ? ReadHandler(workspace, relativePath, ct) : _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);

        public Task<IInteractiveTerminalSession> StartTerminalAsync(string cwd, InteractiveTerminalCallbacks callbacks, CancellationToken ct)
        {
            StartCalls++;
            StartDirs.Add(cwd);
            if (StartError is not null) throw StartError;
            var session = new FakeTerminalSession(cwd, callbacks) { AutoReadyOnWrite = AutoReadyOnWrite };
            Sessions.Add(session);
            return Task.FromResult<IInteractiveTerminalSession>(session);
        }
    }

    sealed class OneShotOnlyHost : IHostServices
    {
        readonly DemoHostServices _inner = new("OneShot", @"C:\fake\workspace");
        public string HostName => _inner.HostName;
        public bool CanRunProcesses => _inner.CanRunProcesses;
        public string DefaultWorkspace => _inner.DefaultWorkspace;
        public IReadOnlyList<BackendInfo> DetectBackends() => _inner.DetectBackends();
        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct) => _inner.RunAgentAsync(request, onEvent, ct);
        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) => _inner.SetAcpConfigOptionAsync(backendId, workspace, sessionId, configId, value, ct);
        public Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct) => _inner.RunShellAsync(command, cwd, onLine, ct);
        public Task<string?> PickFolderAsync() => _inner.PickFolderAsync();
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void AttachPlatform(PlatformServices platform) { }
        public bool SupportsAutoUpdate => false;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct) => _inner.CheckForUpdatesAsync(currentVersion, ct);
        public Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct) => _inner.DownloadUpdateAsync(release, onProgress, ct);
        public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) => Task.FromResult(false);
        public void ExitForRestart() { }
        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) => _inner.ListWorkspaceFilesAsync(workspace, ct);
        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) => _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);
    }

    static void WaitUntil(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail("Timed out waiting for condition");
            Thread.Sleep(15);
        }
    }

    static AppStore NewStore(IHostServices host)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, host);
        return store;
    }

    // ---------------------------------------------------------------- terminal state machine

    [Fact]
    public async Task InteractiveTerminal_SendOutputReadyHistoryInterruptClearAndDispose()
    {
        var host = new FakeInteractiveHost();
        using var store = NewStore(host);

        Assert.True(await store.SendTerminalInputAsync("git status"));
        Assert.Single(host.Sessions);
        var session = host.Sessions[0];
        Assert.Equal(new[] { "git status" }, session.Sent.ToArray());
        Assert.Equal(TerminalConnectionState.Busy, store.TerminalState.Value);
        Assert.True(store.TerminalSessionBusy.Value);
        Assert.Equal(@"C:\fake\workspace", store.TerminalCwd.Value);
        Assert.Contains(store.InteractiveTerminal.Value, l => l.Kind == "cmd" && l.Text == "git status");

        session.EmitOutput("\u001b[32mOn branch main\u001b[0m");
        session.EmitError("fatal: oops");
        session.EmitDirectory(@"C:\fake\workspace\sub");
        session.EmitReady();
        Assert.Equal(TerminalConnectionState.Ready, store.TerminalState.Value);
        Assert.False(store.TerminalSessionBusy.Value);
        Assert.Equal(@"C:\fake\workspace\sub", store.TerminalCwd.Value);
        Assert.Contains(store.InteractiveTerminal.Value, l => l.Kind == "out" && l.Text == "On branch main");
        Assert.DoesNotContain('\u001b', string.Join("\n", store.InteractiveTerminal.Value.Select(l => l.Text)));
        Assert.Contains(store.InteractiveTerminal.Value, l => l.Kind == "err" && l.Text == "fatal: oops");

        // 历史上下键
        store.SetTerminalInput(string.Empty);
        Assert.True(store.HistoryPrevious());
        Assert.Equal("git status", store.TerminalInput.Value);
        Assert.True(store.HistoryNext());
        Assert.Equal(string.Empty, store.TerminalInput.Value);
        Assert.Contains("git status", store.TerminalHistory.Value);

        // 第二次从 TerminalInput 发送，并中断
        store.SetTerminalInput("dir");
        var sendTask = store.SendTerminalInputAsync();
        Assert.True(await sendTask);
        Assert.Equal("dir", session.Sent[1]);
        await store.InterruptTerminalAsync();
        Assert.Equal(1, session.InterruptCalls);
        Assert.Equal(TerminalConnectionState.Ready, store.TerminalState.Value);

        store.ClearInteractiveTerminal();
        Assert.Empty(store.InteractiveTerminal.Value);

        store.Dispose();
        Assert.True(session.DisposeCalls >= 1);
        Assert.False(session.IsRunning);
    }

    [Fact]
    public async Task InteractiveTerminal_ExitDisplaysCodeAndAutoRestartsInLastCwd()
    {
        var host = new FakeInteractiveHost();
        using var store = NewStore(host);
        await store.SendTerminalInputAsync("cd sub");
        var first = host.Sessions[0];
        first.EmitDirectory(@"C:\fake\workspace\sub");
        first.EmitReady();
        first.EmitExit(7);

        Assert.Contains(store.InteractiveTerminal.Value, l => l.Kind == "sys" && l.Text.Contains("7", StringComparison.Ordinal));
        WaitUntil(() => host.Sessions.Count >= 2 && store.TerminalState.Value == TerminalConnectionState.Ready);
        Assert.Equal(@"C:\fake\workspace\sub", host.StartDirs[1]);
        Assert.False(host.Sessions[0].IsRunning);
        Assert.True(host.Sessions[1].IsRunning);
    }

    [Fact]
    public async Task InteractiveTerminal_StartErrorAndUnsupportedFallback()
    {
        var failing = new FakeInteractiveHost { StartError = new InvalidOperationException("boom") };
        using (var store = NewStore(failing))
        {
            Assert.False(await store.SendTerminalInputAsync("echo hi"));
            Assert.Equal(TerminalConnectionState.Exited, store.TerminalState.Value);
            Assert.Contains(store.InteractiveTerminal.Value, l => l.Kind == "err" && l.Text.Contains("boom"));
        }

        var oneShot = new OneShotOnlyHost();
        using (var store = NewStore(oneShot))
        {
            store.SetTerminalInput("git status");
            Assert.False(await store.SendTerminalInputAsync());
            Assert.Equal(TerminalConnectionState.Unsupported, store.TerminalState.Value);
            WaitUntil(() => !store.TerminalBusy.Value);
            Assert.Contains(store.Terminal.Value, l => l.Kind == "cmd" && l.Text == "git status");
            Assert.Contains(store.Terminal.Value, l => l.Kind == "out" && l.Text.Contains("On branch feat/workbench"));
        }
    }

    [Fact]
    public async Task InteractiveTerminal_WorkspaceSwitchDisposesSessionAndResetsCwd()
    {
        var host = new FakeInteractiveHost();
        using var store = NewStore(host);
        await store.SendTerminalInputAsync("echo hi");
        var session = host.Sessions[0];

        store.OpenProjectFromStartArgs(@"C:\fake\other");

        Assert.True(session.DisposeCalls >= 1);
        Assert.False(session.IsRunning);
        Assert.Equal(TerminalConnectionState.Disconnected, store.TerminalState.Value);
        Assert.Equal(@"C:\fake\other", store.TerminalCwd.Value);
        Assert.Empty(store.InteractiveTerminal.Value);
    }

    [Fact]
    public async Task DemoHost_InteractiveTerminal_SimulatesCdAndOutputWithoutRealProcess()
    {
        using var store = NewStore(new DemoHostServices("Headless"));
        Assert.False(store.CanRunProcesses);
        Assert.True(await store.SendTerminalInputAsync("cd docs"));
        Assert.Equal(TerminalConnectionState.Ready, store.TerminalState.Value);
        Assert.EndsWith("docs", store.TerminalCwd.Value, StringComparison.OrdinalIgnoreCase);
        Assert.True(await store.SendTerminalInputAsync("pwd"));
        Assert.Contains(store.InteractiveTerminal.Value, l => l.Kind == "out" && l.Text.EndsWith("docs", StringComparison.OrdinalIgnoreCase));
        Assert.True(await store.SendTerminalInputAsync("echo hello"));
        Assert.Contains(store.InteractiveTerminal.Value, l => l.Kind == "out" && l.Text == "hello");
    }

    // ---------------------------------------------------------------- quick open / workspace search

    [Fact]
    public async Task QuickOpen_FuzzyRanksFilesAndOpensThemIntoFilesPanel()
    {
        using var store = NewStore(new DemoHostServices("Headless"));
        store.OpenPalette(PaletteMode.Files);
        await store.EnsureWorkspaceFilesLoadedAsync();
        store.SetPaletteQuery("token");

        var items = store.QuickOpenFileItems();
        Assert.NotEmpty(items);
        Assert.Equal("src/Auth/TokenGuard.cs", items[0].Path);
        Assert.Equal("TokenGuard.cs", items[0].Name);
        Assert.Equal("src/Auth", items[0].Dir);
        Assert.Contains(items, i => i.Path == "src/Auth/TokenClient.cs");
        Assert.DoesNotContain(items, i => i.Path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(store.PaletteFileSelectableCount(), items.Count + store.WorkspaceSearchHits.Value.Count);

        Assert.True(await store.OpenQuickOpenAsync(items[0].Path));
        Assert.False(store.PaletteOpen.Value);
        Assert.True(store.RightOpen.Value);
        Assert.Equal("files", store.RightTool.Value);
        Assert.Equal("src/Auth/TokenGuard.cs", store.SelectedFilePath.Value);
        Assert.Contains("TokenGuard", store.SelectedFileContent.Value?.Text ?? string.Empty);
        Assert.Null(store.FileLocation.Value);
        Assert.Contains("src/Auth/TokenGuard.cs", store.RecentWorkspaceFiles());

        // 空查询显示最近 / 已打开文件优先，并带 Open 标记
        store.OpenPalette(PaletteMode.Files);
        var recentItems = store.QuickOpenFileItems();
        Assert.NotEmpty(recentItems);
        Assert.Equal("src/Auth/TokenGuard.cs", recentItems[0].Path);
        Assert.True(recentItems[0].Open);
        Assert.True(recentItems[0].Recent);
    }

    [Fact]
    public async Task QuickOpen_KeyboardSelectionOpensSelectedFile()
    {
        using var store = NewStore(new DemoHostServices("Headless"));
        store.OpenPalette(PaletteMode.Files);
        await store.EnsureWorkspaceFilesLoadedAsync();
        store.SetPaletteQuery("token");
        var items = store.QuickOpenFileItems();
        Assert.True(items.Count >= 2);
        Assert.Equal(0, store.PaletteMove.Value);

        store.MovePaletteSelection(1);
        Assert.Equal(1, store.PaletteMove.Value);
        Assert.Equal(items[1].Path, store.SelectedPaletteFilePath());
        store.MovePaletteSelection(-5);
        Assert.Equal(0, store.PaletteMove.Value);
        store.MovePaletteSelection(-1);
        Assert.Equal(0, store.PaletteMove.Value);

        Assert.True(store.ActivatePaletteSelection());
        WaitUntil(() => store.SelectedFilePath.Value == items[0].Path);
        Assert.Equal("files", store.RightTool.Value);
    }

    [Fact]
    public async Task WorkspaceSearch_FindsContentAcrossDemoFiles_AndLocatesLine()
    {
        using var store = NewStore(new DemoHostServices("Headless"));
        store.OpenPalette(PaletteMode.Files);
        await store.EnsureWorkspaceFilesLoadedAsync();
        store.SetPaletteQuery("TokenGuard");
        await store.SearchWorkspaceContentAsync("TokenGuard");

        var hits = store.WorkspaceSearchHits.Value;
        Assert.NotEmpty(hits);
        Assert.False(store.WorkspaceSearchLoading.Value);
        Assert.True(store.WorkspaceSearchRan.Value);
        Assert.Equal(string.Empty, store.WorkspaceSearchError.Value);
        Assert.Contains(hits, h => h.Path == "src/Auth/TokenGuard.cs" && h.Line > 0 && h.Column > 0 && h.Snippet.Contains("TokenGuard"));
        Assert.All(hits, h => Assert.False(h.Path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)));

        var hit = hits.First(h => h.Path == "src/Auth/TokenGuard.cs");
        await store.OpenQuickOpenAsync(hit.Path, hit.Line, hit.Column);
        Assert.Equal("src/Auth/TokenGuard.cs", store.SelectedFilePath.Value);
        Assert.NotNull(store.FileLocation.Value);
        Assert.Equal(hit.Line, store.FileLocation.Value!.Line);
        Assert.Equal(hit.Column, store.FileLocation.Value!.Column);
        Assert.Equal(hit.Path, store.FileLocation.Value!.Path);
    }

    [Fact]
    public async Task WorkspaceSearch_EmptyAndErrorStates_AreReported()
    {
        var host = new FakeInteractiveHost();
        using var store = NewStore(host);
        store.OpenPalette(PaletteMode.Files);
        await store.SearchWorkspaceContentAsync("zzzz-no-such-token");
        Assert.False(store.WorkspaceSearchLoading.Value);
        Assert.Empty(store.WorkspaceSearchHits.Value);
        Assert.Equal(string.Empty, store.WorkspaceSearchError.Value);
        Assert.True(store.WorkspaceSearchRan.Value);

        host.ReadHandler = (ws, path, ct) => throw new IOException("disk boom");
        await store.SearchWorkspaceContentAsync("TokenGuard");
        Assert.False(store.WorkspaceSearchLoading.Value);
        Assert.Contains("disk boom", store.WorkspaceSearchError.Value);
        Assert.Empty(store.WorkspaceSearchHits.Value);
    }

    [Fact]
    public async Task WorkspaceSearch_ShowsLoading_WhileHostReadIsPending()
    {
        var host = new FakeInteractiveHost();
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.ListHandler = (ws, ct) => Task.FromResult<IReadOnlyList<WorkspaceFileEntry>>(new[]
        {
            new WorkspaceFileEntry("src/App.cs", "App.cs", false, 20, "C#"),
        });
        host.ReadHandler = async (ws, path, ct) =>
        {
            await gate.Task.WaitAsync(ct);
            return new WorkspaceFileContent(path, "class App { string needle; }", "C#", 30, false, false, string.Empty);
        };
        using var store = NewStore(host);
        store.OpenPalette(PaletteMode.Files);
        var task = store.SearchWorkspaceContentAsync("needle");
        WaitUntil(() => store.WorkspaceSearchLoading.Value);
        gate.SetResult(true);
        await task;
        Assert.False(store.WorkspaceSearchLoading.Value);
        var hit = Assert.Single(store.WorkspaceSearchHits.Value);
        Assert.Equal("src/App.cs", hit.Path);
        Assert.Equal(1, hit.Line);
        Assert.Equal(20, hit.Column);
    }
}
