using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.Json;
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

public sealed class MemoryPressureTests
{
    // ---------------------------------------------------------------- test hosts

    sealed class FakeMemoryHost : IHostServices, IAcpConnectionControlHost
    {
        readonly DemoHostServices _inner = new("FakeMemory", @"C:\fake\workspace");
        public int TrimResult { get; set; } = 2;
        public int TrimCalls { get; private set; }

        public string HostName => "FakeMemory";
        public bool CanRunProcesses => false;
        public string DefaultWorkspace => @"C:\fake\workspace";
        public IReadOnlyList<BackendInfo> DetectBackends() => _inner.DetectBackends();
        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct) => _inner.RunAgentAsync(request, onEvent, ct);
        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) => _inner.SetAcpConfigOptionAsync(backendId, workspace, sessionId, configId, value, ct);
        public Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct) => _inner.RunShellAsync(command, cwd, onLine, ct);
        public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void AttachPlatform(PlatformServices platform) { }
        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) => _inner.ListWorkspaceFilesAsync(workspace, ct);
        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) => _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);
        public bool SupportsAutoUpdate => false;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct) => Task.FromResult(new UpdateCheckResult(false, false, null, "unsupported"));
        public Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct) => Task.FromResult(new UpdateDownloadResult(false, string.Empty, string.Empty, "unsupported"));
        public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) => Task.FromResult(false);
        public void ExitForRestart() { }

        public Task<AcpConnectionReconnectResult> ReconnectAcpSessionAsync(string backendId, string workspace, string? externalSessionId, CancellationToken ct) =>
            Task.FromResult(AcpConnectionReconnectResult.Fail("unsupported"));

        public Task<bool> IsAcpSessionConnectedAsync(string backendId, string workspace, string? externalSessionId) =>
            Task.FromResult(false);

        public Task DisconnectAcpSessionAsync(string backendId, string workspace, string? externalSessionId, CancellationToken ct) =>
            Task.CompletedTask;

        public int TrimAcpConnections()
        {
            TrimCalls++;
            return TrimResult;
        }
    }

    sealed class TestTerminalSession : IInteractiveTerminalSession
    {
        readonly InteractiveTerminalCallbacks _callbacks;
        public bool IsRunning { get; private set; } = true;
        public string CurrentDirectory { get; }

        public TestTerminalSession(string cwd, InteractiveTerminalCallbacks callbacks)
        {
            CurrentDirectory = cwd;
            _callbacks = callbacks;
        }

        public Task WriteLineAsync(string line, CancellationToken ct)
        {
            _callbacks.OnReady?.Invoke();
            return Task.CompletedTask;
        }

        public Task InterruptAsync(CancellationToken ct) => Task.CompletedTask;

        public void Emit(string text) => _callbacks.OnOutput(text);

        public void Dispose()
        {
            if (!IsRunning) return;
            IsRunning = false;
            _callbacks.OnExit?.Invoke(null);
        }
    }

    sealed class FakeTerminalHost : IHostServices, IInteractiveTerminalHost
    {
        readonly DemoHostServices _inner = new("FakeTerminal", @"C:\fake\workspace");
        public TestTerminalSession? LastSession { get; private set; }
        public TestTerminalSession? Session => LastSession;

        public string HostName => "FakeTerminal";
        public bool CanRunProcesses => false;
        public string DefaultWorkspace => @"C:\fake\workspace";
        public IReadOnlyList<BackendInfo> DetectBackends() => _inner.DetectBackends();
        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct) => _inner.RunAgentAsync(request, onEvent, ct);
        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) => _inner.SetAcpConfigOptionAsync(backendId, workspace, sessionId, configId, value, ct);
        public Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct) => _inner.RunShellAsync(command, cwd, onLine, ct);
        public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void AttachPlatform(PlatformServices platform) { }
        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) => _inner.ListWorkspaceFilesAsync(workspace, ct);
        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) => _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);
        public bool SupportsAutoUpdate => false;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct) => Task.FromResult(new UpdateCheckResult(false, false, null, "unsupported"));
        public Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct) => Task.FromResult(new UpdateDownloadResult(false, string.Empty, string.Empty, "unsupported"));
        public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) => Task.FromResult(false);
        public void ExitForRestart() { }

        public Task<IInteractiveTerminalSession> StartTerminalAsync(string cwd, InteractiveTerminalCallbacks callbacks, CancellationToken ct)
        {
            LastSession = new TestTerminalSession(cwd, callbacks);
            return Task.FromResult<IInteractiveTerminalSession>(LastSession);
        }
    }

    // ---------------------------------------------------------------- helpers

    static AppStore NewStore(IHostServices host, PreferencesStore? prefs = null, bool clearSeeds = false)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(prefs, host);
        if (clearSeeds)
        {
            store.Sessions.Value = Array.Empty<ChatSession>();
            store.ActiveChatId.Value = string.Empty;
            store.Dock.Value = DockState.Empty;
        }
        return store;
    }

    static AppStore PlainStore(PreferencesStore? prefs = null)
    {
        var host = new DemoHostServices("Headless", @"C:\fake\workspace") { SeedDemoData = false };
        return NewStore(host, prefs);
    }

    static void FillItems(ChatSession session, int count, string prefix = "msg")
    {
        var list = new List<ChatItem>(count);
        for (int i = 0; i < count; i++)
            list.Add(ChatItem.Notice("n" + i, prefix + " " + i));
        session.Items.Value = list;
    }

    static void WaitUntil(Func<bool> condition, int timeoutMs = 3000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            Thread.Sleep(15);
        Assert.True(condition(), "condition not met within timeout");
    }

    static JsonElement SessionJson(string json, string sessionId)
    {
        using var doc = JsonDocument.Parse(json);
        foreach (var session in doc.RootElement.GetProperty("sessions").EnumerateArray())
        {
            if (string.Equals(session.GetProperty("id").GetString(), sessionId, StringComparison.Ordinal))
                return session.Clone();
        }
        throw new Xunit.Sdk.XunitException("session not found in persisted json: " + sessionId);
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

    static void Frames(UIRoot root, int count = 3)
    {
        for (int i = 0; i < count; i++) root.RunFrame();
    }

    // ---------------------------------------------------------------- dormant session memory trim

    [Fact]
    public void TrimDormantSessionMemory_TrimsOnlyDormant_AndKeepsHiddenCountsConsistent()
    {
        using var store = PlainStore();
        var active = store.NewSession();
        var dockOpen = store.NewSession();
        var dormant = store.NewSession();
        store.CloseWindow(dormant.WindowId);
        var archived = store.NewSession();
        Assert.True(store.ArchiveSession(archived.Id));
        var running = store.NewSession();
        store.CloseWindow(running.WindowId);
        store.OpenChat(active.Id);

        FillItems(active, 210, "active");
        FillItems(dockOpen, 210, "dock");
        FillItems(dormant, 210, "msg");
        FillItems(archived, 210, "archived");
        FillItems(running, 210, "running");
        running.Status.Value = SessionStatus.Running;

        int removed = store.TrimDormantSessionMemory();

        Assert.Equal(300, removed);
        Assert.Equal(210, active.Items.Value.Count);
        Assert.Equal(210, dockOpen.Items.Value.Count);
        Assert.Equal(210, running.Items.Value.Count);
        Assert.Equal(60, dormant.Items.Value.Count);
        Assert.Equal(60, archived.Items.Value.Count);
        Assert.Equal("msg 150", dormant.Items.Value[0].Text);
        Assert.Equal("msg 209", dormant.Items.Value[^1].Text);
        Assert.Equal("archived 150", archived.Items.Value[0].Text);
        Assert.Equal("archived 209", archived.Items.Value[^1].Text);
        Assert.Equal(0, store.HiddenItemsBefore(active));
        Assert.Equal(150, store.HiddenItemsBefore(dormant));
        Assert.Equal(150, store.HiddenItemsBefore(archived));
        Assert.Equal(0, store.HiddenItemsBefore(running));

        // 持久化 HiddenItemCount 与内存 HiddenItemsBefore 对齐，不丢最近历史。
        string json = store.SerializeSessionsForTest()!;
        var dormantDto = SessionJson(json, dormant.Id);
        Assert.Equal(150, dormantDto.GetProperty("hiddenItemCount").GetInt32());
        Assert.Equal(60, dormantDto.GetProperty("items").GetArrayLength());
        var archivedDto = SessionJson(json, archived.Id);
        Assert.Equal(150, archivedDto.GetProperty("hiddenItemCount").GetInt32());
        Assert.Equal(60, archivedDto.GetProperty("items").GetArrayLength());
        var activeDto = SessionJson(json, active.Id);
        Assert.Equal(150, activeDto.GetProperty("hiddenItemCount").GetInt32());
        Assert.Equal(60, activeDto.GetProperty("items").GetArrayLength());

        // 幂等：再次清理不重复裁剪，也不改变隐藏计数。
        Assert.Equal(0, store.TrimDormantSessionMemory());
        Assert.Equal(150, store.HiddenItemsBefore(dormant));
        Assert.Equal(60, dormant.Items.Value.Count);
        Assert.Equal(60, archived.Items.Value.Count);

        // 重启恢复后仍得到完全一致的最近 60 条。
        using var restored = PlainStore();
        Assert.True(restored.RestoreSessionsFromJson(json));
        var restoredDormant = restored.Session(dormant.Id)!;
        Assert.Equal(60, restoredDormant.Items.Value.Count);
        Assert.Equal("msg 150", restoredDormant.Items.Value[0].Text);
        Assert.Equal("msg 209", restoredDormant.Items.Value[^1].Text);
        Assert.Equal(150, restored.HiddenItemsBefore(restoredDormant));
    }

    [Fact]
    public void FlushSessions_AndScheduledSave_AutoTrimDormantSessions()
    {
        var prefs = new MemoryPreferencesStore();
        using var store = PlainStore(prefs);
        var active = store.NewSession();
        var dormant = store.NewSession();
        store.CloseWindow(dormant.WindowId);
        store.OpenChat(active.Id);
        FillItems(active, 200, "active");
        FillItems(dormant, 200, "msg");

        store.FlushSessions();

        Assert.Equal(200, active.Items.Value.Count);
        Assert.Equal(60, dormant.Items.Value.Count);
        Assert.Equal(140, store.HiddenItemsBefore(dormant));
        string saved = prefs.GetString(AppStore.SessionsPreferenceKey, string.Empty) ?? string.Empty;
        Assert.Contains(dormant.Id, saved);
        var dto = SessionJson(saved, dormant.Id);
        Assert.Equal(140, dto.GetProperty("hiddenItemCount").GetInt32());
        Assert.Equal(60, dto.GetProperty("items").GetArrayLength());
        Assert.Equal("msg 140", dto.GetProperty("items")[0].GetProperty("text").GetString());

        // 再次保存不重复累加 HiddenItemCount。
        store.FlushSessions();
        saved = prefs.GetString(AppStore.SessionsPreferenceKey, string.Empty) ?? string.Empty;
        Assert.Equal(140, SessionJson(saved, dormant.Id).GetProperty("hiddenItemCount").GetInt32());

        // 定时防抖保存完成后也触发休眠裁剪。
        var dormant2 = store.NewSession();
        store.CloseWindow(dormant2.WindowId);
        FillItems(dormant2, 130, "timer");
        store.ScheduleSaveSessions();
        WaitUntil(() => dormant2.Items.Value.Count == 60 && store.HiddenItemsBefore(dormant2) == 70);
        Assert.Equal("timer 70", dormant2.Items.Value[0].Text);
    }

    [Fact]
    public void TrimmedDormantSession_CanContinueSendingAndRestoreCleanly()
    {
        var prefs = new MemoryPreferencesStore();
        using var store = PlainStore(prefs);
        var active = store.NewSession();
        var dormant = store.NewSession();
        store.CloseWindow(dormant.WindowId);
        store.OpenChat(active.Id);
        FillItems(active, 10, "active");
        FillItems(dormant, 200, "msg");

        Assert.Equal(140, store.TrimDormantSessionMemory());
        Assert.Equal(60, dormant.Items.Value.Count);
        Assert.Equal(140, store.HiddenItemsBefore(dormant));

        store.OpenChat(dormant.Id);
        store.Send(dormant, "继续对话");
        WaitUntil(() => dormant.Status.Value != SessionStatus.Running);
        Assert.True(dormant.Items.Value.Count > 60);
        Assert.Equal(140, store.HiddenItemsBefore(dormant));
        Assert.Equal(SessionStatus.Done, dormant.Status.Value);

        store.FlushSessions();
        string json = prefs.GetString(AppStore.SessionsPreferenceKey, string.Empty) ?? string.Empty;
        var dto = SessionJson(json, dormant.Id);
        int expectedHidden = 140 + Math.Max(0, dormant.Items.Value.Count - 60);
        Assert.Equal(expectedHidden, dto.GetProperty("hiddenItemCount").GetInt32());
        Assert.Equal(60, dto.GetProperty("items").GetArrayLength());

        using var store2 = PlainStore();
        Assert.True(store2.RestoreSessionsFromJson(json));
        var restored = store2.Session(dormant.Id)!;
        Assert.Equal(60, restored.Items.Value.Count);
        Assert.Equal(expectedHidden, store2.HiddenItemsBefore(restored));
    }

    [Fact]
    public void CloseWindow_AndOpenChat_AutoTrimDormantSessions()
    {
        using var store = PlainStore();
        var first = store.NewSession();
        var second = store.NewSession();
        FillItems(first, 90, "first");
        FillItems(second, 90, "second");

        // 当前活动会话 second 在 Dock 中打开，不裁；关闭 first 窗口后 first 变为休眠并在关闭时自动裁剪。
        store.CloseWindow(first.WindowId);
        Assert.Equal(60, first.Items.Value.Count);
        Assert.Equal(30, store.HiddenItemsBefore(first));
        Assert.Equal(90, second.Items.Value.Count);

        // 重新打开 first 作为活动会话不会改变既有裁剪结果；second 仍在 Dock 窗口中保持 90 条。
        store.OpenChat(first.Id);
        Assert.Equal(60, first.Items.Value.Count);
        Assert.Equal(90, second.Items.Value.Count);
        store.CloseWindow(second.WindowId);
        Assert.Equal(60, second.Items.Value.Count);
        Assert.Equal(30, store.HiddenItemsBefore(second));
    }

    // ---------------------------------------------------------------- manual memory trim

    [Fact]
    public void TrimMemoryCaches_TrimsSessionsEditorPreviewsTerminalAndConnections_WithoutDeletingData()
    {
        var prefs = new MemoryPreferencesStore();
        var host = new FakeMemoryHost();
        using var store = NewStore(host, prefs, clearSeeds: true);
        var active = store.NewSession();
        var dormant = store.NewSession();
        store.CloseWindow(dormant.WindowId);
        var running = store.NewSession();
        running.Status.Value = SessionStatus.Running;
        store.FlushSessions();

        FindAndBeginEditWithHistory(store);
        var draftBefore = store.EditDraft.Value;
        Assert.Equal("memory-draft-2", draftBefore);
        store.FlushEditorDrafts();
        Assert.Contains("memory-draft-2", prefs.GetString(AppStore.EditorDraftsPreferenceKey, string.Empty) ?? string.Empty);

        FillItems(active, 200, "active");
        FillItems(dormant, 300, "dormant");
        FillItems(running, 200, "running");
        string image = "data:image/png;base64," + new string('A', 1200);
        store.PreviewImageDataUrl.Value = image;
        store.PreviewDocument.Value = new DocumentPreview(
            DocumentPreviewKind.Pdf,
            "manual.pdf",
            new[] { "Pages: 1" },
            new string('T', 500),
            false,
            false,
            string.Empty,
            string.Empty,
            "PDF",
            "manual.pdf");
        store.InteractiveTerminal.Value = Enumerable.Range(1, 250).Select(i => new TermLine(i, "out", "interactive " + i)).ToArray();
        store.Terminal.Value = Enumerable.Range(1, 350).Select(i => new TermLine(i, "out", "one-shot " + i)).ToArray();

        var before = store.BuildMemoryStats();
        Assert.Equal(700, before.SessionItemCount);
        Assert.True(before.EditorHistoryChars > 0);
        Assert.True(before.PreviewBytes >= image.Length);
        Assert.Equal(600, before.TerminalLineCount);

        var summary = store.TrimMemoryCaches();

        Assert.Equal(2, summary.SessionsTrimmed);
        Assert.Equal(180, summary.ItemsRemoved);
        Assert.True(summary.EditorCachesCleared >= 1);
        Assert.True(summary.EditorCharsReleased > 0);
        Assert.Equal(2, summary.PreviewsCleared);
        Assert.True(summary.PreviewBytesReleased >= image.Length);
        Assert.True(summary.ConnectionsTrimmed);
        Assert.Equal(2, summary.ConnectionsClosed);
        Assert.Equal(1, host.TrimCalls);
        Assert.Equal(200, summary.TerminalLinesTrimmed);

        Assert.Equal(160, active.Items.Value.Count);
        Assert.Equal(160, dormant.Items.Value.Count);
        Assert.Equal(200, running.Items.Value.Count);
        Assert.Equal(40, store.HiddenItemsBefore(active));
        Assert.Equal(140, store.HiddenItemsBefore(dormant));
        Assert.Equal(0, store.HiddenItemsBefore(running));
        Assert.Equal(active, store.Session(active.Id));
        Assert.Equal(3, store.Sessions.Value.Count);

        // 编辑器草稿与标签保持完好，仅释放撤销快照与搜索匹配；当前草稿未变。
        var tab = Assert.Single(store.OpenFileTabs.Value);
        Assert.Equal("README.md", tab.RelativePath);
        Assert.Equal(draftBefore, tab.Draft);
        Assert.Equal(draftBefore, store.EditDraft.Value);
        Assert.True(tab.IsDirty);
        Assert.False(store.EditorCanUndo.Value);
        Assert.False(store.EditorCanRedo.Value);

        Assert.Equal(string.Empty, store.PreviewImageDataUrl.Value);
        Assert.Null(store.PreviewDocument.Value);
        Assert.Equal(200, store.InteractiveTerminal.Value.Count);
        Assert.Equal(200, store.Terminal.Value.Count);
        Assert.Equal("interactive 51", store.InteractiveTerminal.Value[0].Text);
        Assert.Equal("one-shot 151", store.Terminal.Value[0].Text);

        var after = store.BuildMemoryStats();
        Assert.Equal(520, after.SessionItemCount);
        Assert.Equal(0, after.EditorHistoryChars);
        Assert.Equal(0, after.PreviewBytes);
        Assert.Equal(400, after.TerminalLineCount);
        Assert.Equal(1, after.OpenTabCount);
        Assert.Contains("释放", store.Toast.Value);
        Assert.Contains(store.DiagnosticEntries.Value, e => e.Source == "memory" && e.Detail.Contains("180"));

        // 持久化草稿与会话没有被删除。
        Assert.Contains("memory-draft-2", prefs.GetString(AppStore.EditorDraftsPreferenceKey, string.Empty) ?? string.Empty);
        store.FlushSessions();
        Assert.Equal(3, store.Sessions.Value.Count);
        // FlushSessions 之后自动休眠裁剪把无窗口的 dormant 进一步裁到 60，隐藏计数同步累加。
        Assert.Equal(60, dormant.Items.Value.Count);
        Assert.Equal(240, store.HiddenItemsBefore(dormant));

        // 重复调用安全幂等。
        host.TrimResult = 0;
        var second = store.TrimMemoryCaches();
        Assert.Equal(0, second.SessionsTrimmed);
        Assert.Equal(0, second.ItemsRemoved);
        Assert.Equal(0, second.EditorCachesCleared);
        Assert.Equal(0, second.PreviewsCleared);
        Assert.Equal(0, second.TerminalLinesTrimmed);
        Assert.False(second.ConnectionsTrimmed);
        Assert.Equal(3, store.Sessions.Value.Count);
        Assert.Equal(draftBefore, store.EditDraft.Value);
        Assert.Equal(160, active.Items.Value.Count);
        Assert.Equal(200, running.Items.Value.Count);
        Assert.Equal(40, store.HiddenItemsBefore(active));
        Assert.Equal(60, dormant.Items.Value.Count);
        Assert.Equal(240, store.HiddenItemsBefore(dormant));
    }

    static void FindAndBeginEditWithHistory(AppStore store)
    {
        store.OpenWorkspaceFileAsync("README.md").GetAwaiter().GetResult();
        store.BeginEdit();
        store.UpdateDraft("memory-draft-1");
        store.UpdateDraft("memory-draft-2");
    }

    [Fact]
    public void TrimSessionMemory_Uses160Default_AndSkipsRunning()
    {
        using var store = PlainStore();
        var idle = store.NewSession();
        var running = store.NewSession();
        running.Status.Value = SessionStatus.Running;
        FillItems(idle, 300, "idle");
        FillItems(running, 300, "running");

        Assert.Equal(140, store.TrimSessionMemory());
        Assert.Equal(160, idle.Items.Value.Count);
        Assert.Equal(300, running.Items.Value.Count);
        Assert.Equal(140, store.HiddenItemsBefore(idle));
        Assert.Equal(0, store.HiddenItemsBefore(running));
    }

    // ---------------------------------------------------------------- memory stats & editor bounds

    [Fact]
    public void FormatMemorySize_ReturnsFriendlyUnits()
    {
        Assert.Equal("0 B", AppStore.FormatMemorySize(-10));
        Assert.Equal("512 B", AppStore.FormatMemorySize(512));
        Assert.Equal("1.5 KB", AppStore.FormatMemorySize(1536));
        Assert.Equal("12.4 MB", AppStore.FormatMemorySize((long)(12.4 * 1024 * 1024)));
        Assert.Equal("2.00 GB", AppStore.FormatMemorySize(2L * 1024 * 1024 * 1024));
    }

    [Fact]
    public async Task BuildMemoryStats_ReportsSessionsTabsHistoryPreviewAndTerminal()
    {
        using var store = PlainStore();
        var s1 = store.NewSession();
        var s2 = store.NewSession();
        s1.Items.Value = new[] { ChatItem.Notice("a1", "a"), ChatItem.Notice("a2", "b"), ChatItem.Notice("a3", "c") };
        s2.Items.Value = new[] { ChatItem.Notice("b1", "a"), ChatItem.Notice("b2", "b") };

        await store.OpenWorkspaceFileAsync("README.md");
        await store.OpenWorkspaceFileAsync("docs/design.md");
        store.BeginEdit();
        store.UpdateDraft("changed");
        string image = "data:image/png;base64," + new string('Z', 100);
        store.PreviewImageDataUrl.Value = image;
        store.Terminal.Value = Enumerable.Range(1, 7).Select(i => new TermLine(i, "out", "line")).ToArray();

        var stats = store.BuildMemoryStats();
        Assert.True(stats.ManagedMemoryBytes >= 0);
        Assert.False(string.IsNullOrWhiteSpace(stats.ManagedMemoryText));
        Assert.Equal(2, stats.SessionCount);
        Assert.Equal(5, stats.SessionItemCount);
        Assert.Equal(2, stats.OpenTabCount);
        Assert.Equal(1, stats.EditorHistoryCount);
        Assert.True(stats.EditorHistoryChars > 0);
        Assert.Equal(image.Length, stats.PreviewBytes);
        Assert.Equal(AppStore.FormatMemorySize(image.Length), stats.PreviewText);
        Assert.Equal(7, stats.TerminalLineCount);
    }

    [Fact]
    public void PreviewImageBytes_AreCountedAndClearedByTrim()
    {
        using var store = PlainStore();
        string dataUrl = "data:image/png;base64,AAAA";
        store.PreviewImageDataUrl.Value = dataUrl;
        store.PreviewImageBytes.Value = new byte[256];
        Assert.Equal(dataUrl.Length + 256, store.BuildMemoryStats().PreviewBytes);

        var summary = store.TrimMemoryCaches();
        Assert.True(summary.PreviewBytesReleased >= dataUrl.Length + 256);
        Assert.Equal(string.Empty, store.PreviewImageDataUrl.Value);
        Assert.Empty(store.PreviewImageBytes.Value);
        Assert.Equal(0, store.BuildMemoryStats().PreviewBytes);
    }

    [Fact]
    public async Task EditorTabs_CloseReleasesHistoryAndPreviews_AndUndoRedoStillWorks()
    {
        using var store = PlainStore();
        await store.OpenWorkspaceFileAsync("README.md");
        await store.OpenWorkspaceFileAsync("docs/design.md");
        var tabs = store.OpenFileTabs.Value;
        Assert.Equal(2, tabs.Count);
        string readmeTabId = tabs[0].Id;
        string designTabId = tabs[1].Id;

        store.BeginEdit();
        store.UpdateDraft("design-1");
        store.UpdateDraft("design-2");
        store.ActivateFileTab(readmeTabId);
        store.BeginEdit();
        store.UpdateDraft("readme-1");
        store.UpdateDraft("readme-2");
        Assert.Equal(2, store.BuildMemoryStats().EditorHistoryCount);
        Assert.True(store.EditorCanUndo.Value);

        // 撤销 / 重做仍然工作。
        Assert.True(store.UndoEditDraft());
        Assert.Equal("readme-1", store.EditDraft.Value);
        Assert.True(store.RedoEditDraft());
        Assert.Equal("readme-2", store.EditDraft.Value);

        // 关闭一个标签释放该标签历史。
        store.RequestCloseFileTab(readmeTabId, force: true);
        Assert.Single(store.OpenFileTabs.Value);
        Assert.Equal(1, store.BuildMemoryStats().EditorHistoryCount);

        // 关闭最后一个标签时同时释放图片 / 文档预览缓存。
        store.PreviewImageDataUrl.Value = "data:image/png;base64,AAAA";
        store.PreviewDocument.Value = new DocumentPreview(
            DocumentPreviewKind.Pdf, "x.pdf", Array.Empty<string>(), "text", false, false, string.Empty, string.Empty, "PDF", "x.pdf");
        Assert.True(store.BuildMemoryStats().PreviewBytes > 0);
        store.RequestCloseFileTab(designTabId, force: true);
        Assert.Empty(store.OpenFileTabs.Value);
        Assert.Equal(0, store.BuildMemoryStats().EditorHistoryCount);
        Assert.Equal(0, store.BuildMemoryStats().PreviewBytes);
        Assert.Equal(string.Empty, store.PreviewImageDataUrl.Value);
        Assert.Null(store.PreviewDocument.Value);
    }

    [Fact]
    public async Task EditorHistory_Uses60StepDefaultBudget_AndReleaseOnCancelEdit()
    {
        using var store = PlainStore();
        await store.OpenWorkspaceFileAsync("README.md");
        store.BeginEdit();
        for (int i = 0; i < 80; i++) store.UpdateDraft("draft-" + i);
        for (int i = 0; i < 60; i++) Assert.True(store.UndoEditDraft());
        Assert.Equal("draft-19", store.EditDraft.Value);
        Assert.False(store.EditorCanUndo.Value);
        Assert.False(store.UndoEditDraft());

        store.CancelEdit();
        Assert.Equal(0, store.BuildMemoryStats().EditorHistoryCount);
    }

    [Fact]
    public async Task InteractiveTerminal_CapsAt1500Lines_AndWorkspaceSwitchClearsBuffers()
    {
        Assert.Equal(1500, AppStore.MaxInteractiveTerminalLines);
        var host = new FakeTerminalHost();
        using var store = NewStore(host);
        Assert.True(await store.SendTerminalInputAsync("echo start"));
        var session = host.Session;
        Assert.NotNull(session);
        var sb = new StringBuilder();
        for (int i = 0; i < 1600; i++) sb.Append("line ").Append(i).Append('\n');
        session!.Emit(sb.ToString());
        Assert.Equal(1500, store.InteractiveTerminal.Value.Count);
        Assert.Equal("line 100", store.InteractiveTerminal.Value.FirstOrDefault(l => l.Text.StartsWith("line ", StringComparison.Ordinal))?.Text);
        Assert.Equal("line 1599", store.InteractiveTerminal.Value[^1].Text);

        store.Terminal.Value = Enumerable.Range(1, 5).Select(i => new TermLine(i, "out", "one-shot " + i)).ToArray();
        store.OpenProjectFromStartArgs(@"C:\fake\other");
        Assert.Empty(store.InteractiveTerminal.Value);
        Assert.Empty(store.Terminal.Value);
    }

    // ---------------------------------------------------------------- Diagnostics memory card UI

    [Fact]
    public void DiagnosticsPanel_ShowsMemoryCard_AndTrimButtonUpdatesSummaryAndToast()
    {
        var prefs = new MemoryPreferencesStore();
        var host = new DemoHostServices("Headless", @"C:\fake\workspace") { SeedDemoData = false };
        var store = NewStore(host, prefs);
        var s = store.NewSession();
        FillItems(s, 180, "note");
        store.OpenDiagnosticsPanel();

        var root = new UIRoot();
        var view = new MainView { Store = store };
        root.Mount(view);
        Frames(root, 4);

        var card = One(root, "diag-memory-card");
        Assert.Equal("region", card.GetAttribute("role"));
        Assert.False(string.IsNullOrWhiteSpace(card.GetAttribute("aria-label")));
        Assert.False(string.IsNullOrWhiteSpace(card.GetAttribute("title")));
        string cardText = TreeText(card);
        Assert.Contains("内存与缓存", cardText);
        Assert.Contains("托管内存", cardText);
        Assert.Contains("消息 180", cardText);

        var button = One(root, "diag-memory-trim");
        Assert.Equal("button", button.GetAttribute("role"));
        Assert.False(string.IsNullOrWhiteSpace(button.GetAttribute("title")));
        Assert.False(string.IsNullOrWhiteSpace(button.GetAttribute("aria-label")));
        Assert.Contains("立即释放缓存", TreeText(button));

        Assert.True(root.Input.DispatchClick(button));
        Frames(root, 4);

        Assert.Equal(160, s.Items.Value.Count);
        Assert.Equal(160, store.BuildMemoryStats().SessionItemCount);
        Assert.Contains("释放", store.Toast.Value);
        Assert.Contains(store.DiagnosticEntries.Value, e => e.Source == "memory");
        string updated = TreeText(One(root, "diag-memory-card"));
        Assert.Contains("消息 160", updated);
        store.Dispose();
    }
}
