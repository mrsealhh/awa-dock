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

public sealed class IdeWorkflowUiTests
{
    sealed class UiFakeSession : IInteractiveTerminalSession
    {
        readonly InteractiveTerminalCallbacks _callbacks;
        readonly object _gate = new();
        public List<string> Sent { get; } = new();
        public int InterruptCalls;
        public int DisposeCalls;
        public bool IsRunning { get; private set; } = true;
        public string CurrentDirectory { get; }

        public UiFakeSession(string cwd, InteractiveTerminalCallbacks callbacks)
        {
            CurrentDirectory = cwd;
            _callbacks = callbacks;
        }

        public Task WriteLineAsync(string line, CancellationToken ct)
        {
            lock (_gate) Sent.Add(line);
            return Task.CompletedTask;
        }

        public Task InterruptAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref InterruptCalls);
            _callbacks.OnOutput("^C");
            _callbacks.OnReady?.Invoke();
            return Task.CompletedTask;
        }

        public void EmitOutput(string line) => _callbacks.OnOutput(line);
        public void EmitReady() => _callbacks.OnReady?.Invoke();
        public void EmitExit(int? code)
        {
            IsRunning = false;
            _callbacks.OnExit(code);
        }

        public void Dispose()
        {
            Interlocked.Increment(ref DisposeCalls);
            if (IsRunning)
            {
                IsRunning = false;
                _callbacks.OnExit(null);
            }
        }
    }

    sealed class UiInteractiveHost : IHostServices, IInteractiveTerminalHost
    {
        readonly DemoHostServices _inner = new("Headless", @"C:\fake\workspace");
        public List<UiFakeSession> Sessions { get; } = new();
        public string HostName => _inner.HostName;
        public bool CanRunProcesses => false;
        public string DefaultWorkspace => _inner.DefaultWorkspace;
        public IReadOnlyList<BackendInfo> DetectBackends() => _inner.DetectBackends();
        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct) => _inner.RunAgentAsync(request, onEvent, ct);
        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) => _inner.SetAcpConfigOptionAsync(backendId, workspace, sessionId, configId, value, ct);
        public Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct) => _inner.RunShellAsync(command, cwd, onLine, ct);
        public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void AttachPlatform(PlatformServices platform) { }
        public bool SupportsAutoUpdate => false;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct) => _inner.CheckForUpdatesAsync(currentVersion, ct);
        public Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct) => _inner.DownloadUpdateAsync(release, onProgress, ct);
        public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) => Task.FromResult(false);
        public void ExitForRestart() { }
        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) => _inner.ListWorkspaceFilesAsync(workspace, ct);
        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) => _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);

        public Task<IInteractiveTerminalSession> StartTerminalAsync(string cwd, InteractiveTerminalCallbacks callbacks, CancellationToken ct)
        {
            var session = new UiFakeSession(cwd, callbacks);
            Sessions.Add(session);
            return Task.FromResult<IInteractiveTerminalSession>(session);
        }
    }

    static (UIRoot Root, AppStore Store, MainView View) Mount(IHostServices host, string[]? args = null)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, host);
        if (args is not null) store.ApplyStartArgs(args);
        var root = new UIRoot();
        var view = new MainView { Store = store };
        root.Mount(view);
        Frames(root, 4);
        return (root, store, view);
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

    static List<Element> ByClass(UIRoot root, string cls) =>
        All(root.RootElement).Where(e => e.Classes.Contains(cls)).ToList();

    static Element One(UIRoot root, string cls) => Assert.Single(ByClass(root, cls));

    static string TreeText(UIRoot root) => TreeText(root.RootElement);

    static string TreeText(Element e)
    {
        var sb = new StringBuilder();
        void Walk(Element n)
        {
            if (n.IsTextNode || n.ElementChildren.Count == 0) sb.AppendLine(n.TextContent);
            foreach (var c in n.ElementChildren) Walk(c);
        }
        Walk(e);
        return sb.ToString();
    }

    static bool Click(UIRoot root, Element el)
    {
        bool ok = root.Input.DispatchClick(el);
        Frames(root, 3);
        return ok;
    }

    static void PressKey(UIRoot root, PhysicalKey key, KeyModifiers modifiers, string logical)
    {
        var ev = new RawKeyEvent(RawKeyEventType.Down, key, modifiers, false, 0, TimeSpan.Zero, logical);
        root.Input.DispatchKey(in ev, logical);
        Frames(root, 3);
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

    [Fact]
    public void InteractiveTerminal_InputEnter_OutputStopHistoryAndClear()
    {
        var host = new UiInteractiveHost();
        var (root, store, _) = Mount(host, ["--bottom"]);

        var input = Assert.IsType<InputElement>(One(root, "terminal-input"));
        Assert.True(input.Focus());
        Frames(root, 2);
        root.Input.DispatchTextInput("git status");
        Frames(root, 2);
        Assert.Equal("git status", store.TerminalInput.Value);

        var enter = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Enter, KeyModifiers.None, false, 0, TimeSpan.Zero, "Enter");
        root.Input.DispatchKey(in enter, "Enter");
        WaitUntil(() => host.Sessions.Count == 1 && host.Sessions[0].Sent.Contains("git status"));
        Frames(root, 3);
        Assert.Equal(TerminalConnectionState.Busy, store.TerminalState.Value);
        Assert.Contains("git status", TreeText(root));
        Assert.NotEmpty(ByClass(root, "terminal-stop-btn"));

        // 停止按钮中断当前命令
        Assert.True(Click(root, One(root, "terminal-stop-btn")));
        WaitUntil(() => host.Sessions[0].InterruptCalls == 1);
        Assert.Equal(TerminalConnectionState.Ready, store.TerminalState.Value);

        // 实时输出清洗 ANSI
        host.Sessions[0].EmitOutput("\u001b[32mOn branch feat/workbench\u001b[0m");
        Frames(root, 3);
        Assert.Contains(store.InteractiveTerminal.Value, l => l.Text == "On branch feat/workbench");
        Assert.All(store.InteractiveTerminal.Value, l => Assert.False(l.Text.Contains('\u001b')));
        string text = TreeText(One(root, "terminal-body"));
        Assert.Contains("On branch feat/workbench", text);
        Assert.False(text.Contains('\u001b'), "Unexpected ESC in terminal body: " + string.Join("|", text.Split('\n').Select(s => s.Replace("\u001b", "<ESC>"))));

        // ↑ 历史命令
        input = Assert.IsType<InputElement>(One(root, "terminal-input"));
        Assert.True(input.Focus());
        Frames(root, 2);
        var up = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.ArrowUp, KeyModifiers.None, false, 0, TimeSpan.Zero, "ArrowUp");
        root.Input.DispatchKey(in up, "ArrowUp");
        Frames(root, 2);
        Assert.Equal("git status", store.TerminalInput.Value);

        // Ctrl+L 清屏
        var ctrlL = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyL, KeyModifiers.Control, false, 0, TimeSpan.Zero, "l");
        root.Input.DispatchKey(in ctrlL, "l");
        Frames(root, 3);
        Assert.Empty(store.InteractiveTerminal.Value);
        Assert.DoesNotContain("On branch feat/workbench", TreeText(root));
    }

    [Fact]
    public void CtrlBacktick_OpensTerminalAndRequestsFocus()
    {
        var (root, store, _) = Mount(new UiInteractiveHost());
        Assert.False(store.BottomOpen.Value);
        int before = store.TerminalFocusRequest.Value;

        PressKey(root, PhysicalKey.Backquote, KeyModifiers.Control, "`");

        Assert.True(store.BottomOpen.Value);
        Assert.Equal(AppStore.TerminalTabTerminal, store.TerminalTab.Value);
        Assert.True(store.TerminalFocusRequest.Value > before);
        Assert.NotEmpty(ByClass(root, "terminal-input"));
        Assert.NotEmpty(ByClass(root, "terminal-stop-btn"));
    }

    [Fact]
    public void CtrlP_QuickOpen_FuzzySelectsAndOpensFile()
    {
        var (root, store, _) = Mount(new DemoHostServices("Headless"));
        PressKey(root, PhysicalKey.KeyP, KeyModifiers.Control, "p");
        Assert.True(store.PaletteOpen.Value);
        Assert.Equal(PaletteMode.Files, store.PaletteMode.Value);
        Assert.Contains("文件", TreeText(root));

        var input = Assert.IsType<InputElement>(One(root, "palette-input"));
        Assert.True(input.Focus());
        Frames(root, 2);
        root.Input.DispatchTextInput("token");
        Frames(root, 4);
        Assert.Equal("token", store.PaletteQuery.Value);
        var fileRows = ByClass(root, "palette-file-row");
        Assert.NotEmpty(fileRows);
        Assert.Contains("TokenGuard.cs", TreeText(root));

        var down = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.ArrowDown, KeyModifiers.None, false, 0, TimeSpan.Zero, "ArrowDown");
        root.Input.DispatchKey(in down, "ArrowDown");
        Frames(root, 3);
        Assert.Equal(1, store.PaletteMove.Value);
        Assert.Contains("is-selected", ByClass(root, "palette-file-row")[1].Classes);

        var up = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.ArrowUp, KeyModifiers.None, false, 0, TimeSpan.Zero, "ArrowUp");
        root.Input.DispatchKey(in up, "ArrowUp");
        Frames(root, 3);
        Assert.Equal(0, store.PaletteMove.Value);

        var enter = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Enter, KeyModifiers.None, false, 0, TimeSpan.Zero, "Enter");
        root.Input.DispatchKey(in enter, "Enter");
        WaitUntil(() => store.SelectedFilePath.Value.Length > 0);
        Frames(root, 4);
        Assert.False(store.PaletteOpen.Value);
        Assert.Equal("files", store.RightTool.Value);
        Assert.Equal("src/Auth/TokenGuard.cs", store.SelectedFilePath.Value);
    }

    [Fact]
    public void CtrlP_ContentSearch_ShowsHitsAndOpensTargetLine()
    {
        var (root, store, _) = Mount(new DemoHostServices("Headless"));
        PressKey(root, PhysicalKey.KeyP, KeyModifiers.Control, "p");

        var input = Assert.IsType<InputElement>(One(root, "palette-input"));
        Assert.True(input.Focus());
        Frames(root, 2);
        root.Input.DispatchTextInput("TokenGuard");
        Frames(root, 4);
        WaitUntil(() => !store.WorkspaceSearchLoading.Value && store.WorkspaceSearchHits.Value.Count > 0);
        Frames(root, 4);

        var contentRows = ByClass(root, "palette-content-row");
        Assert.NotEmpty(contentRows);
        string text = TreeText(root);
        Assert.Contains("src/Auth/TokenGuard.cs", text);
        Assert.Contains("内容匹配", text);

        var hit = store.WorkspaceSearchHits.Value.First(h => h.Path == "src/Auth/TokenGuard.cs");
        var row = contentRows.First(r => TreeTextContains(r, "src/Auth/TokenGuard.cs"));
        Assert.True(Click(root, row));
        WaitUntil(() => store.SelectedFilePath.Value == "src/Auth/TokenGuard.cs");
        Frames(root, 5);

        Assert.False(store.PaletteOpen.Value);
        Assert.Equal("files", store.RightTool.Value);
        Assert.NotNull(store.FileLocation.Value);
        Assert.Equal(hit.Line, store.FileLocation.Value!.Line);
        string filesText = TreeText(root);
        Assert.Contains("已定位到第 " + hit.Line + " 行", filesText);
        var targetLines = ByClass(root, "files-code-line").Where(l => l.Classes.Contains("is-target")).ToList();
        Assert.Single(targetLines);
        Assert.Contains("TokenGuard", TreeText(root));
    }

    static bool TreeTextContains(Element e, string text)
    {
        var sb = new StringBuilder();
        void Walk(Element n)
        {
            if (n.IsTextNode || n.ElementChildren.Count == 0) sb.AppendLine(n.TextContent);
            foreach (var c in n.ElementChildren) Walk(c);
        }
        Walk(e);
        return sb.ToString().Contains(text, StringComparison.Ordinal);
    }
}
