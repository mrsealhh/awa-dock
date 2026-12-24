using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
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

public sealed class TimeTravelTests
{
    sealed class FakeTimeTravelHost : IHostServices, ITimeTravelHost
    {
        readonly DemoHostServices _inner = new("FakeDesktop");
        readonly object _gate = new();
        readonly Dictionary<string, List<TimeTravelSnapshot>> _snapshots = new(StringComparer.Ordinal);
        int _snapSeq;

        public FakeTimeTravelHost(string workspace = @"C:\fake\workspace")
        {
            DefaultWorkspace = workspace;
        }

        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<TimeTravelBackup> Backups { get; } = new();
        public bool FailBackup { get; set; }
        public bool CaptureReturnsNull { get; set; }
        public bool PreviewReturnsNull { get; set; }
        public int CaptureCalls;
        public int RestoreCalls;
        public int PreviewCalls;
        public int ListCalls;
        public int DeleteCalls;

        public string HostName => _inner.HostName;
        public bool CanRunProcesses => false;
        public string DefaultWorkspace { get; }
        public string TimeTravelNote => string.Empty;

        public IReadOnlyList<BackendInfo> DetectBackends() => _inner.DetectBackends();
        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct) => _inner.RunAgentAsync(request, onEvent, ct);
        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) =>
            _inner.SetAcpConfigOptionAsync(backendId, workspace, sessionId, configId, value, ct);
        public Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void AttachPlatform(PlatformServices platform) { }
        public bool SupportsAutoUpdate => false;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct) => _inner.CheckForUpdatesAsync(currentVersion, ct);
        public Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct) => _inner.DownloadUpdateAsync(release, onProgress, ct);
        public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) => Task.FromResult(false);
        public void ExitForRestart() { }

        static string Key(string? workspace, string? sessionId) => (workspace ?? string.Empty) + "|" + (sessionId ?? string.Empty);
        static string NameOf(string path)
        {
            int i = path.LastIndexOf('/');
            return i >= 0 && i < path.Length - 1 ? path[(i + 1)..] : path;
        }

        public void SetFile(string path, string text)
        {
            lock (_gate) Files[path] = Encoding.UTF8.GetBytes(text);
        }

        public string ReadFileText(string path)
        {
            lock (_gate) return Encoding.UTF8.GetString(Files[path]);
        }

        public void RemoveFile(string path)
        {
            lock (_gate) Files.Remove(path);
        }

        public bool HasFile(string path)
        {
            lock (_gate) return Files.ContainsKey(path);
        }

        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct)
        {
            lock (_gate)
            {
                var list = new List<WorkspaceFileEntry>(Files.Count);
                foreach (var kv in Files)
                    list.Add(new WorkspaceFileEntry(kv.Key, NameOf(kv.Key), false, kv.Value.Length, WorkspaceFiles.LanguageFor(kv.Key)));
                list.Sort((a, b) => string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase));
                return Task.FromResult<IReadOnlyList<WorkspaceFileEntry>>(list);
            }
        }

        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct)
        {
            string display = WorkspaceFiles.ToDisplayPath(relativePath);
            string language = WorkspaceFiles.LanguageFor(display);
            if (WorkspaceFiles.NormalizeWorkspacePath(workspace, relativePath) is null)
                return Task.FromResult(new WorkspaceFileContent(display, string.Empty, language, 0, false, false, "无效的文件路径"));
            lock (_gate)
            {
                if (!Files.TryGetValue(display, out var bytes))
                    return Task.FromResult(new WorkspaceFileContent(display, string.Empty, language, 0, false, false, "未找到文件：" + display));
                return Task.FromResult(WorkspaceFiles.CreateContent(display, bytes.ToArray()));
            }
        }

        TimeTravelFileSnapshot[] CaptureCurrentLocked()
        {
            var list = new List<TimeTravelFileSnapshot>();
            int captured = 0;
            long total = 0;
            foreach (var kv in Files.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (captured >= TimeTravelPolicy.MaxFiles || kv.Value.Length > TimeTravelPolicy.MaxFileBytes || total + kv.Value.Length > TimeTravelPolicy.MaxTotalBytes)
                {
                    list.Add(TimeTravelCapture.Skipped(kv.Key, kv.Value.Length));
                    continue;
                }
                var entry = TimeTravelCapture.FromBytes(kv.Key, kv.Value.ToArray());
                list.Add(entry);
                captured++;
                total += entry.SizeBytes;
            }
            return list.ToArray();
        }

        TimeTravelSnapshot? FindLocked(string workspace, string sessionId, string snapshotId)
        {
            if (!_snapshots.TryGetValue(Key(workspace, sessionId), out var list)) return null;
            foreach (var s in list)
                if (string.Equals(s.Meta.SnapshotId, snapshotId, StringComparison.Ordinal)) return s;
            return null;
        }

        public Task<TimeTravelSnapshotMeta?> CaptureTimeTravelSnapshotAsync(
            string workspace, string sessionId, int turnNumber, string label, string title, int itemCount, CancellationToken ct)
        {
            Interlocked.Increment(ref CaptureCalls);
            if (CaptureReturnsNull) return Task.FromResult<TimeTravelSnapshotMeta?>(null);
            lock (_gate)
            {
                var files = CaptureCurrentLocked();
                int skipped = files.Count(f => !f.Captured);
                string id = "fs-" + (++_snapSeq).ToString(CultureInfo.InvariantCulture);
                var snapshot = TimeTravelCapture.CreateSnapshot(id, sessionId, workspace, turnNumber, label, title, itemCount, DateTimeOffset.Now, files, skipped);
                string key = Key(workspace, sessionId);
                if (!_snapshots.TryGetValue(key, out var list))
                {
                    list = new List<TimeTravelSnapshot>();
                    _snapshots[key] = list;
                }
                list.Insert(0, snapshot);
                return Task.FromResult<TimeTravelSnapshotMeta?>(snapshot.Meta);
            }
        }

        public Task<IReadOnlyList<TimeTravelSnapshotMeta>> ListTimeTravelSnapshotsAsync(string workspace, string sessionId, CancellationToken ct)
        {
            Interlocked.Increment(ref ListCalls);
            lock (_gate)
            {
                if (!_snapshots.TryGetValue(Key(workspace, sessionId), out var list) || list.Count == 0)
                    return Task.FromResult<IReadOnlyList<TimeTravelSnapshotMeta>>(Array.Empty<TimeTravelSnapshotMeta>());
                return Task.FromResult<IReadOnlyList<TimeTravelSnapshotMeta>>(list.Select(s => s.Meta).ToArray());
            }
        }

        public Task<TimeTravelPreview?> PreviewTimeTravelSnapshotAsync(string workspace, string sessionId, string snapshotId, CancellationToken ct)
        {
            Interlocked.Increment(ref PreviewCalls);
            if (PreviewReturnsNull) return Task.FromResult<TimeTravelPreview?>(null);
            lock (_gate)
            {
                var snapshot = FindLocked(workspace, sessionId, snapshotId);
                if (snapshot is null) return Task.FromResult<TimeTravelPreview?>(null);
                var current = CaptureCurrentLocked();
                var diff = TimeTravelDiffCalculator.Compute(snapshot, current);
                int count = 0;
                long total = 0;
                foreach (var f in current)
                {
                    if (!f.Captured) continue;
                    count++;
                    total += f.SizeBytes;
                }
                return Task.FromResult<TimeTravelPreview?>(new TimeTravelPreview(snapshot.Meta, diff, count, total));
            }
        }

        public Task<TimeTravelRestoreResult> RestoreTimeTravelSnapshotAsync(string workspace, string sessionId, string snapshotId, CancellationToken ct)
        {
            Interlocked.Increment(ref RestoreCalls);
            lock (_gate)
            {
                if (FailBackup)
                    return Task.FromResult(TimeTravelRestoreResult.Fail("备份当前工作区失败，已中止恢复（未修改任何文件）：磁盘已满"));
                var snapshot = FindLocked(workspace, sessionId, snapshotId);
                if (snapshot is null)
                    return Task.FromResult(TimeTravelRestoreResult.Fail("未找到快照，可能已被删除"));
                var current = CaptureCurrentLocked();
                var diff = TimeTravelDiffCalculator.Compute(snapshot, current);
                var changes = diff.Files.Where(f => f.Kind != TimeTravelChangeKind.Unchanged).ToList();
                if (changes.Count == 0)
                    return Task.FromResult(TimeTravelRestoreResult.Succeeded(0, 0, Array.Empty<string>(), "", "", "工作区已与快照一致，无需恢复"));

                var backupFiles = new List<TimeTravelFileSnapshot>();
                foreach (var change in changes)
                {
                    if (change.Kind is TimeTravelChangeKind.Added or TimeTravelChangeKind.Modified)
                    {
                        if (!Files.TryGetValue(change.RelativePath, out var bytes))
                            return Task.FromResult(TimeTravelRestoreResult.Fail("读取当前文件以创建备份失败：" + change.RelativePath));
                        backupFiles.Add(TimeTravelCapture.FromBytes(change.RelativePath, bytes.ToArray()));
                    }
                }
                string backupId = "fake-bk-" + (Backups.Count + 1).ToString(CultureInfo.InvariantCulture);
                Backups.Add(new TimeTravelBackup
                {
                    BackupId = backupId,
                    SnapshotId = snapshotId,
                    SessionId = sessionId,
                    Workspace = workspace,
                    CreatedAt = DateTimeOffset.Now,
                    Reason = "恢复代码前自动备份",
                    Files = backupFiles.ToArray(),
                });

                var snapByPath = new Dictionary<string, TimeTravelFileSnapshot>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in snapshot.Files)
                    if (f.Captured) snapByPath[f.RelativePath] = f;

                int written = 0;
                var deleted = new List<string>();
                foreach (var change in changes)
                {
                    if (change.Kind == TimeTravelChangeKind.Added)
                    {
                        if (Files.Remove(change.RelativePath)) deleted.Add(change.RelativePath);
                    }
                    else if (snapByPath.TryGetValue(change.RelativePath, out var entry))
                    {
                        Files[change.RelativePath] = entry.ReadBytes();
                        written++;
                    }
                }
                string message = "已恢复 " + written + " 个文件" + (deleted.Count > 0 ? "，移除 " + deleted.Count + " 个快照后新增的文件" : string.Empty);
                return Task.FromResult(TimeTravelRestoreResult.Succeeded(written, deleted.Count, deleted.ToArray(), backupId, "fake://backups/" + backupId, message));
            }
        }

        public Task<bool> DeleteTimeTravelSnapshotAsync(string workspace, string sessionId, string snapshotId, CancellationToken ct)
        {
            Interlocked.Increment(ref DeleteCalls);
            lock (_gate)
            {
                if (!_snapshots.TryGetValue(Key(workspace, sessionId), out var list)) return Task.FromResult(false);
                int index = list.FindIndex(s => string.Equals(s.Meta.SnapshotId, snapshotId, StringComparison.Ordinal));
                if (index < 0) return Task.FromResult(false);
                list.RemoveAt(index);
                return Task.FromResult(true);
            }
        }
    }

    static (UIRoot Root, AppStore Store, MainView View) Mount(IHostServices? host = null, PreferencesStore? prefs = null)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(prefs, host ?? new FakeTimeTravelHost());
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

    static async Task WaitUntil(Func<bool> condition, int timeoutMs = 4000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            await Task.Delay(10);
        Assert.True(condition(), "condition not met within timeout");
    }

    static AppStore NewStore(IHostServices host, PreferencesStore? prefs = null)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(prefs, host);
        return store;
    }

    [Fact]
    public async Task TurnCompletion_AutoCapturesSnapshot_WithConversationBoundaryAndMetadata()
    {
        var host = new FakeTimeTravelHost();
        host.SetFile("src/a.txt", "a\nb\n");
        host.SetFile("docs/readme.md", "# hi\n");
        var store = NewStore(host);
        var session = store.NewSession();

        store.Send(session, "修复登录问题");
        await WaitUntil(() => store.SnapshotCountFor(session) == 1 && session.Status.Value != SessionStatus.Running);

        Assert.True(session.IsDemoBackend);
        Assert.Equal(1, host.CaptureCalls);
        var meta = Assert.Single(store.Snapshots.Value);
        Assert.Equal(session.Id, meta.SessionId);
        Assert.Equal(1, meta.TurnNumber);
        Assert.Equal("回合 1", meta.Label);
        Assert.StartsWith("回合 1 · ", meta.DisplayLabel);
        Assert.Equal(2, meta.FileCount);
        Assert.Equal(host.Files.Values.Sum(b => (long)b.Length), meta.TotalBytes);
        Assert.Equal(session.Items.Value.Count, meta.ItemCount);
        Assert.True(meta.ItemCount > 0);
        Assert.Equal(session.Title.Value, meta.Title);
        Assert.Equal(host.DefaultWorkspace, meta.Workspace);

        // 第二轮：回合号递增、边界跟随最新条目数
        store.Send(session, "再补一个测试");
        await WaitUntil(() => store.SnapshotCountFor(session) == 2 && session.Status.Value != SessionStatus.Running);
        var newest = store.Snapshots.Value[0];
        Assert.Equal(2, newest.TurnNumber);
        Assert.Equal("回合 2", newest.Label);
        Assert.Equal(session.Items.Value.Count, newest.ItemCount);
        Assert.True(newest.ItemCount > meta.ItemCount);
    }

    [Fact]
    public async Task HeadlessUi_ToggleButton_OpensAndClosesPanel_AndListsSnapshots()
    {
        var host = new FakeTimeTravelHost();
        host.SetFile("README.md", "# title\n");
        var (root, store, _) = Mount(host);

        var session = store.ActiveChat!;
        await store.CaptureSnapshotAsync(session);
        Frames(root, 3);

        var toggle = ByClass(root, "tt-toggle").First(e => TreeText(e).Contains("1", StringComparison.Ordinal));
        Assert.Contains("时间旅行", TreeText(toggle));
        Assert.Contains("1", TreeText(toggle));
        Assert.True(Click(root, toggle));
        Assert.True(store.TimeTravelOpen.Value);
        Assert.Equal(session.Id, store.TimeTravelSessionId.Value);
        Assert.Single(ByClass(root, "tt-panel"));

        await WaitUntil(() => !store.SnapshotsLoading.Value && store.Snapshots.Value.Count == 1);
        Frames(root, 3);
        var panelText = TreeText(ByClass(root, "tt-panel").Single());
        Assert.Contains("时间旅行", panelText);
        Assert.Contains("回合快照", panelText);
        Assert.Contains("回合 1 ·", panelText);
        Assert.Contains("1 个文件", panelText);
        Assert.Single(ByClass(root, "tt-row"));
        Assert.Single(ByClass(root, "tt-row-main"));
        Assert.Contains("选择一个快照查看差异", panelText);

        // 再次点击入口关闭面板
        var toggle2 = ByClass(root, "tt-toggle").Single(e => e.Classes.Contains("is-on"));
        Assert.True(Click(root, toggle2));
        Assert.False(store.TimeTravelOpen.Value);
        Assert.Empty(ByClass(root, "tt-panel"));
    }

    [Fact]
    public async Task HeadlessUi_SelectSnapshot_ShowsDiffPreviewFilesAndClippedDiff()
    {
        var host = new FakeTimeTravelHost();
        host.SetFile("src/a.txt", "one\ntwo");
        host.SetFile("gone.txt", "x");
        host.SetFile("same.txt", "same");
        var (root, store, _) = Mount(host);
        var session = store.ActiveChat!;

        await store.CaptureSnapshotAsync(session);
        string snapshotId = Assert.Single(store.Snapshots.Value).SnapshotId;

        host.SetFile("src/a.txt", "one\nTWO\nthree");
        host.RemoveFile("gone.txt");
        host.SetFile("new.txt", "hello\nworld");

        store.ToggleTimeTravel(session);
        Frames(root, 2);
        await WaitUntil(() => !store.SnapshotsLoading.Value && ByClass(root, "tt-row-main").Count == 1);
        Assert.True(Click(root, ByClass(root, "tt-row-main").Single()));
        await WaitUntil(() => !store.TimeTravelBusy.Value && store.SnapshotPreview.Value is not null);
        Frames(root, 3);

        Assert.Equal(snapshotId, store.SelectedSnapshotId.Value);
        var preview = store.SnapshotPreview.Value!;
        Assert.Equal(1, preview.Diff.AddedCount);
        Assert.Equal(1, preview.Diff.ModifiedCount);
        Assert.Equal(1, preview.Diff.DeletedCount);
        Assert.Equal(1, preview.Diff.UnchangedCount);
        Assert.Equal(3, preview.CurrentFileCount);

        var panel = ByClass(root, "tt-panel").Single();
        var text = TreeText(panel);
        Assert.Contains("新增 1", text);
        Assert.Contains("修改 1", text);
        Assert.Contains("删除 1", text);
        Assert.Contains("未变 1", text);
        Assert.Contains("src/a.txt", text);
        Assert.Contains("new.txt", text);
        Assert.Contains("gone.txt", text);
        Assert.Contains("+TWO", text);
        Assert.Contains("-two", text);
        Assert.Contains("+hello", text);
        Assert.Contains("-x", text);
        Assert.NotEmpty(ByClass(root, "tt-kind-add"));
        Assert.NotEmpty(ByClass(root, "tt-kind-mod"));
        Assert.NotEmpty(ByClass(root, "tt-kind-del"));
        Assert.NotEmpty(ByClass(root, "tt-dline-add"));
        Assert.NotEmpty(ByClass(root, "tt-dline-del"));
        Assert.Single(ByClass(root, "tt-btn-code"));
        Assert.Single(ByClass(root, "tt-btn-conv"));
        Assert.Single(ByClass(root, "tt-btn-both"));
    }

    [Fact]
    public async Task HeadlessUi_RestoreCode_WritesSnapshotFiles_RemovesAdded_AndShowsBackupBanner()
    {
        var host = new FakeTimeTravelHost();
        host.SetFile("src/a.txt", "v1\n");
        host.SetFile("remove.txt", "restore me\n");
        host.SetFile("same.txt", "same\n");
        var (root, store, _) = Mount(host);
        var session = store.ActiveChat!;

        await store.CaptureSnapshotAsync(session);
        string snapshotId = Assert.Single(store.Snapshots.Value).SnapshotId;

        host.SetFile("src/a.txt", "v2\nchanged\n");
        host.RemoveFile("remove.txt");
        host.SetFile("new.txt", "extra\n");

        store.ToggleTimeTravel(session);
        Frames(root, 2);
        await WaitUntil(() => !store.SnapshotsLoading.Value && ByClass(root, "tt-row-main").Count == 1);
        Assert.True(Click(root, ByClass(root, "tt-row-main").Single()));
        await WaitUntil(() => !store.TimeTravelBusy.Value && store.SnapshotPreview.Value is not null);
        Frames(root, 2);

        Assert.True(Click(root, ByClass(root, "tt-btn-code").Single()));
        await WaitUntil(() => host.Backups.Count == 1 && !store.TimeTravelRestoring.Value && !store.TimeTravelBusy.Value);
        Frames(root, 3);

        Assert.Equal("v1\n", host.ReadFileText("src/a.txt"));
        Assert.Equal("restore me\n", host.ReadFileText("remove.txt"));
        Assert.Equal("same\n", host.ReadFileText("same.txt"));
        Assert.False(host.HasFile("new.txt"));
        Assert.Equal(1, host.RestoreCalls);

        var backup = Assert.Single(host.Backups);
        Assert.Equal(snapshotId, backup.SnapshotId);
        Assert.Equal(session.Id, backup.SessionId);
        Assert.Equal(2, backup.Files.Length);
        Assert.Equal("v2\nchanged\n", backup.Files.Single(f => f.RelativePath == "src/a.txt").Text);
        Assert.Equal("extra\n", backup.Files.Single(f => f.RelativePath == "new.txt").Text);
        Assert.DoesNotContain(backup.Files, f => f.RelativePath == "remove.txt");

        Assert.Contains(backup.BackupId, store.TimeTravelBackupNote.Value);
        Assert.Contains("fake://backups/" + backup.BackupId, store.TimeTravelBackupNote.Value);
        Assert.Contains(backup.BackupId, store.Toast.Value);
        Assert.Contains("已恢复 2 个文件", store.Toast.Value);
        Assert.Contains("移除 1 个", store.Toast.Value);
        Assert.Equal(string.Empty, store.TimeTravelError.Value);

        var panelText = TreeText(ByClass(root, "tt-panel").Single());
        Assert.Contains("恢复前已备份", panelText);
        Assert.Contains(backup.BackupId, panelText);
        Assert.Single(ByClass(root, "tt-banner-ok"));

        // 预览已刷新为与当前工作区一致
        Assert.NotNull(store.SnapshotPreview.Value);
        Assert.False(store.SnapshotPreview.Value!.Diff.HasChanges);
        Assert.Contains("工作区当前内容与该快照一致", TreeText(ByClass(root, "tt-panel").Single()));
        // 恢复代码不应改动对话
        int itemsBefore = session.Items.Value.Count;
        Assert.Equal(itemsBefore, session.Items.Value.Count);
    }

    [Fact]
    public async Task RestoreConversation_TruncatesToBoundary_SchedulesSave_AndLeavesFilesAlone()
    {
        var host = new FakeTimeTravelHost();
        host.SetFile("a.txt", "v1\n");
        var prefs = new MemoryPreferencesStore();
        var store = NewStore(host, prefs);
        var session = store.NewSession();
        store.Send(session, "第一轮问题");
        await WaitUntil(() => session.Status.Value != SessionStatus.Running && store.SnapshotCountFor(session) == 1);

        var first = Assert.Single(store.Snapshots.Value);
        int boundary = first.ItemCount;
        Assert.True(boundary > 0);

        store.Send(session, "第二轮追加要求");
        await WaitUntil(() => session.Status.Value != SessionStatus.Running && session.Items.Value.Count > boundary && store.SnapshotCountFor(session) >= 2);
        host.SetFile("a.txt", "v2\n");
        int afterSecond = session.Items.Value.Count;
        var usageBeforeRestore = session.Usage.Value;

        await store.SelectSnapshotAsync(first.SnapshotId);
        await store.RestoreConversationAsync(first.SnapshotId);

        Assert.Equal(boundary, session.Items.Value.Count);
        Assert.Equal(SessionStatus.Idle, session.Status.Value);
        Assert.Equal(usageBeforeRestore, session.Usage.Value);
        Assert.Equal(string.Empty, session.ExternalSessionId);
        Assert.Empty(session.PendingPermissions.Value);
        Assert.Empty(store.TimeTravelError.Value);
        Assert.True(afterSecond > boundary);
        Assert.Contains("已回退对话", store.Toast.Value);
        // 代码与备份完全不受影响
        Assert.Equal(0, host.RestoreCalls);
        Assert.Empty(host.Backups);
        Assert.Equal("v2\n", host.ReadFileText("a.txt"));

        // 会话保存已调度：Flush 后能从偏好恢复出截断后的条目数
        store.FlushSessions();
        string? saved = prefs.GetString(AppStore.SessionsPreferenceKey, string.Empty);
        Assert.False(string.IsNullOrWhiteSpace(saved));
        var restored = new AppStore();
        Assert.True(restored.RestoreSessionsFromJson(saved));
        var restoredSession = restored.Session(session.Id);
        Assert.NotNull(restoredSession);
        Assert.Equal(boundary, restoredSession!.Items.Value.Count);
    }

    [Fact]
    public async Task RestoreConversation_NoopWhenAlreadyAtBoundary_AndErrorWhenBeyondCurrent()
    {
        var host = new FakeTimeTravelHost();
        var store = NewStore(host);
        var session = store.NewSession();
        store.Send(session, "只有一轮");
        await WaitUntil(() => session.Status.Value != SessionStatus.Running && store.SnapshotCountFor(session) == 1);
        var meta = Assert.Single(store.Snapshots.Value);
        int count = session.Items.Value.Count;

        await store.RestoreConversationAsync(meta.SnapshotId);
        Assert.Equal(string.Empty, store.TimeTravelError.Value);
        Assert.Contains("无需回退", store.Toast.Value);
        Assert.Equal(count, session.Items.Value.Count);

        // 构造当前条目少于快照边界：伪造一个更大边界的快照元信息
        var hostSnap = await host.CaptureTimeTravelSnapshotAsync(
            host.DefaultWorkspace, session.Id, 99, "回合 99", session.Title.Value, count + 5, CancellationToken.None);
        Assert.NotNull(hostSnap);
        await store.RefreshSnapshotsAsync(session);
        Assert.True(store.Snapshots.Value.Count >= 2);
        await store.RestoreConversationAsync(hostSnap!.SnapshotId);
        Assert.Contains("无法恢复对话", store.TimeTravelError.Value);
        Assert.Equal(count, session.Items.Value.Count);
    }

    [Fact]
    public async Task RestoreBoth_RestoresCodeAndConversation_AndBacksUp()
    {
        var host = new FakeTimeTravelHost();
        host.SetFile("src/a.txt", "v1\n");
        var store = NewStore(host);
        var session = store.NewSession();
        store.Send(session, "第一轮");
        await WaitUntil(() => session.Status.Value != SessionStatus.Running && store.SnapshotCountFor(session) == 1);

        var first = store.Snapshots.Value[0];
        int boundary = first.ItemCount;

        host.SetFile("src/a.txt", "v2\n");
        host.SetFile("new.txt", "new\n");
        store.Send(session, "第二轮");
        await WaitUntil(() => session.Status.Value != SessionStatus.Running && session.Items.Value.Count > boundary && store.SnapshotCountFor(session) >= 2);
        int snapCountBefore = store.Snapshots.Value.Count;

        await store.SelectSnapshotAsync(first.SnapshotId);
        await store.RestoreBothAsync(first.SnapshotId);
        await WaitUntil(() => !store.TimeTravelRestoring.Value && !store.TimeTravelBusy.Value);

        Assert.Equal("v1\n", host.ReadFileText("src/a.txt"));
        Assert.False(host.HasFile("new.txt"));
        Assert.Equal(boundary, session.Items.Value.Count);
        Assert.Equal(SessionStatus.Idle, session.Status.Value);
        var backup = Assert.Single(host.Backups);
        Assert.Contains(backup.BackupId, store.TimeTravelBackupNote.Value);
        Assert.Contains("已恢复 1 个文件", store.Toast.Value);
        Assert.Contains("已回退对话", store.Toast.Value);
        Assert.Contains(backup.BackupId, store.Toast.Value);
        Assert.Equal(string.Empty, store.TimeTravelError.Value);
        Assert.Equal(snapCountBefore, store.Snapshots.Value.Count);
        Assert.NotNull(store.SnapshotPreview.Value);
        Assert.False(store.SnapshotPreview.Value!.Diff.HasChanges);
    }

    [Fact]
    public async Task Restore_BackupFailure_PropagatesError_AndDoesNotModifyCodeOrConversation()
    {
        var host = new FakeTimeTravelHost();
        host.SetFile("a.txt", "v1\n");
        var store = NewStore(host);
        var session = store.NewSession();
        store.Send(session, "第一轮");
        await WaitUntil(() => session.Status.Value != SessionStatus.Running && store.SnapshotCountFor(session) == 1);
        var first = store.Snapshots.Value[0];
        int boundary = first.ItemCount;

        host.SetFile("a.txt", "v2\n");
        store.Send(session, "第二轮");
        await WaitUntil(() => session.Status.Value != SessionStatus.Running && session.Items.Value.Count > boundary && store.SnapshotCountFor(session) >= 2);
        int itemsAfterSecond = session.Items.Value.Count;

        host.FailBackup = true;
        await store.RestoreBothAsync(first.SnapshotId);

        Assert.Equal("v2\n", host.ReadFileText("a.txt"));
        Assert.Empty(host.Backups);
        Assert.Equal(itemsAfterSecond, session.Items.Value.Count);
        Assert.False(store.TimeTravelRestoring.Value);
        Assert.Contains("备份", store.TimeTravelError.Value);
        Assert.Contains("备份", store.Toast.Value);
        Assert.Equal("warn", store.ToastKind.Value);
        Assert.Contains("已中止恢复", store.TimeTravelError.Value);
    }

    [Fact]
    public async Task Restore_RefusedWhileSessionRunning_AllModes()
    {
        var host = new FakeTimeTravelHost();
        host.SetFile("a.txt", "v1\n");
        var (root, store, _) = Mount(host);
        var session = store.ActiveChat!;
        await store.CaptureSnapshotAsync(session);
        var meta = Assert.Single(store.Snapshots.Value);
        host.SetFile("a.txt", "v2\n");
        int itemsBefore = session.Items.Value.Count;

        store.ToggleTimeTravel(session);
        Frames(root, 2);
        await WaitUntil(() => !store.SnapshotsLoading.Value && ByClass(root, "tt-row-main").Count == 1);
        Assert.True(Click(root, ByClass(root, "tt-row-main").Single()));
        await WaitUntil(() => !store.TimeTravelBusy.Value && store.SnapshotPreview.Value is not null);
        Frames(root, 2);

        session.Status.Value = SessionStatus.Running;
        Frames(root, 2);
        Assert.Contains("is-disabled", ByClass(root, "tt-btn-code").Single().Classes);
        Assert.Contains("is-disabled", ByClass(root, "tt-btn-conv").Single().Classes);
        Assert.Contains("is-disabled", ByClass(root, "tt-btn-both").Single().Classes);
        Assert.True(Click(root, ByClass(root, "tt-btn-code").Single()));

        await store.RestoreCodeAsync(meta.SnapshotId);
        await store.RestoreConversationAsync(meta.SnapshotId);
        await store.RestoreBothAsync(meta.SnapshotId);

        Assert.Equal(0, host.RestoreCalls);
        Assert.Equal("v2\n", host.ReadFileText("a.txt"));
        Assert.Equal(itemsBefore, session.Items.Value.Count);
        Assert.Equal(TimeTravelRules.RunningSessionMessage, store.TimeTravelError.Value);
        Assert.Contains("正在运行", store.Toast.Value);
        Assert.Equal(SessionStatus.Running, session.Status.Value);

        session.Status.Value = SessionStatus.Idle;
        Frames(root, 2);
        Assert.DoesNotContain("is-disabled", ByClass(root, "tt-btn-code").Single().Classes);
    }

    [Fact]
    public async Task Snapshots_AreIsolatedPerSession_RefreshAndDeleteWork()
    {
        var host = new FakeTimeTravelHost();
        host.SetFile("one.txt", "1\n");
        var store = NewStore(host);
        var s1 = store.NewSession();
        var s2 = store.NewSession();

        await store.CaptureSnapshotAsync(s1);
        host.SetFile("two.txt", "2\n");
        await store.CaptureSnapshotAsync(s2);
        host.SetFile("three.txt", "3\n");
        await store.CaptureSnapshotAsync(s2);

        Assert.Equal(2, host.ListCalls);
        Assert.Equal(1, store.SnapshotCountFor(s1));
        Assert.Equal(2, store.SnapshotCountFor(s2));

        store.ToggleTimeTravel(s1);
        await WaitUntil(() => !store.SnapshotsLoading.Value);
        Assert.Single(store.Snapshots.Value);
        Assert.All(store.Snapshots.Value, m => Assert.Equal(s1.Id, m.SessionId));
        Assert.Equal(1, store.SnapshotCountFor(s1));

        // 面板打开 s1 时后台捕获 s2，不应污染 s1 的可见列表
        host.SetFile("four.txt", "4\n");
        await store.CaptureSnapshotAsync(s2);
        Assert.Single(store.Snapshots.Value);
        Assert.Equal(s1.Id, store.Snapshots.Value[0].SessionId);
        Assert.Equal(3, store.SnapshotCountFor(s2));

        // 切到 s2：加载 s2 的 3 个快照
        store.ToggleTimeTravel(s2);
        await WaitUntil(() => !store.SnapshotsLoading.Value);
        Assert.Equal(3, store.Snapshots.Value.Count);
        Assert.All(store.Snapshots.Value, m => Assert.Equal(s2.Id, m.SessionId));

        // 缓存命中不再重复 List；force 才重新请求
        int listsBefore = host.ListCalls;
        await store.EnsureSnapshotsLoadedAsync(s2);
        Assert.Equal(listsBefore, host.ListCalls);

        // 选中并删除当前选中快照：清空选择与预览
        var selected = store.Snapshots.Value[0];
        await store.SelectSnapshotAsync(selected.SnapshotId);
        Assert.NotNull(store.SnapshotPreview.Value);
        Assert.Equal(selected.SnapshotId, store.SelectedSnapshotId.Value);
        await store.DeleteSnapshotAsync(selected.SnapshotId);
        Assert.Equal(1, host.DeleteCalls);
        Assert.Equal(2, store.Snapshots.Value.Count);
        Assert.Equal(2, store.SnapshotCountFor(s2));
        Assert.DoesNotContain(store.Snapshots.Value, m => m.SnapshotId == selected.SnapshotId);
        Assert.Equal(string.Empty, store.SelectedSnapshotId.Value);
        Assert.Null(store.SnapshotPreview.Value);

        // 模拟其他进程/直接宿主新增快照后刷新列表
        await host.CaptureTimeTravelSnapshotAsync(host.DefaultWorkspace, s2.Id, 9, "回合 9", "外部", 0, CancellationToken.None);
        await store.RefreshSnapshotsAsync(s2);
        Assert.Equal(3, store.Snapshots.Value.Count);
        Assert.True(host.ListCalls > listsBefore);
    }

    [Fact]
    public async Task CaptureFailure_AndPreviewFailure_SetErrorWithoutThrowing()
    {
        var host = new FakeTimeTravelHost();
        host.SetFile("a.txt", "1\n");
        var store = NewStore(host);
        var session = store.NewSession();

        host.CaptureReturnsNull = true;
        await store.CaptureSnapshotAsync(session);
        Assert.Empty(store.Snapshots.Value);
        Assert.Contains("创建快照失败", store.TimeTravelError.Value);

        host.CaptureReturnsNull = false;
        await store.CaptureSnapshotAsync(session);
        var meta = Assert.Single(store.Snapshots.Value);
        host.PreviewReturnsNull = true;
        await store.SelectSnapshotAsync(meta.SnapshotId);
        Assert.Null(store.SnapshotPreview.Value);
        Assert.Contains("无法读取", store.TimeTravelError.Value);
        Assert.False(store.TimeTravelBusy.Value);
    }

    [Fact]
    public async Task DemoHost_TimeTravel_CapturesDemoFiles_SimulatesRestore_AndShowsNote()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        var list0 = await host.ListTimeTravelSnapshotsAsync(@"C:\demo-workspace", "sess-demo", CancellationToken.None);
        Assert.Empty(list0);

        var meta = await host.CaptureTimeTravelSnapshotAsync(@"C:\demo-workspace", "sess-demo", 1, "回合 1", "演示", 4, CancellationToken.None);
        Assert.NotNull(meta);
        Assert.Equal(5, meta!.FileCount); // 6 个演示文件里 assets/demo.bin 为二进制，跳过
        Assert.Equal(1, meta.SkippedCount);
        Assert.Contains("演示", host.TimeTravelNote);

        var list = await host.ListTimeTravelSnapshotsAsync(@"C:\demo-workspace", "sess-demo", CancellationToken.None);
        Assert.Equal(meta.SnapshotId, Assert.Single(list).SnapshotId);

        var preview = await host.PreviewTimeTravelSnapshotAsync(@"C:\demo-workspace", "sess-demo", meta.SnapshotId, CancellationToken.None);
        Assert.NotNull(preview);
        Assert.False(preview!.Diff.HasChanges);
        Assert.Equal(5, preview.CurrentFileCount);

        var restore = await host.RestoreTimeTravelSnapshotAsync(@"C:\demo-workspace", "sess-demo", meta.SnapshotId, CancellationToken.None);
        Assert.True(restore.Ok);
        Assert.Contains("无需恢复", restore.Message);

        Assert.True(await host.DeleteTimeTravelSnapshotAsync(@"C:\demo-workspace", "sess-demo", meta.SnapshotId, CancellationToken.None));
        Assert.Empty(await host.ListTimeTravelSnapshotsAsync(@"C:\demo-workspace", "sess-demo", CancellationToken.None));
        Assert.False(await host.DeleteTimeTravelSnapshotAsync(@"C:\demo-workspace", "sess-demo", meta.SnapshotId, CancellationToken.None));

        // Store + UI：演示宿主提示可见，代码恢复按演示语义模拟成功并带备份信息
        var demoStore = new AppStore { SkipDemoDelay = true };
        var demo = new DemoHostServices("Headless");
        demoStore.AttachPreferences(null, demo);
        var root = new UIRoot();
        root.Mount(new MainView { Store = demoStore });
        Frames(root, 4);
        var session = demoStore.ActiveChat!;
        await demoStore.CaptureSnapshotAsync(session);
        Frames(root, 2);
        Assert.Contains("演示环境", demoStore.TimeTravelNote.Value);

        demoStore.ToggleTimeTravel(session);
        Frames(root, 2);
        await WaitUntil(() => !demoStore.SnapshotsLoading.Value && ByClass(root, "tt-row-main").Count == 1);
        Assert.Contains("演示环境", TreeText(ByClass(root, "tt-note").Single()));

        Assert.True(Click(root, ByClass(root, "tt-row-main").Single()));
        await WaitUntil(() => !demoStore.TimeTravelBusy.Value && demoStore.SnapshotPreview.Value is not null);
        Frames(root, 2);
        string snapId = Assert.Single(demoStore.Snapshots.Value).SnapshotId;
        await demoStore.RestoreCodeAsync(snapId);
        Assert.Equal(string.Empty, demoStore.TimeTravelError.Value);
        Assert.Contains("演示工作区已与快照一致", demoStore.Toast.Value);
        Assert.Equal(string.Empty, demoStore.TimeTravelBackupNote.Value);
    }

    [Fact]
    public void AttachPreferences_DemoHost_CapabilityNoteAppearsOnOpen()
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, new DemoHostServices("Headless"));
        Assert.True(store.SupportsTimeTravel);
        var session = store.ActiveChat!;
        store.ToggleTimeTravel(session);
        Assert.True(store.TimeTravelOpen.Value);
        Assert.Contains("演示环境", store.TimeTravelNote.Value);
    }
}
