using System;
using System.Collections.Generic;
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

public sealed class EditorDraftPersistenceTests
{
    sealed class DraftTestHost : IHostServices, IWorkspaceOpsHost
    {
        readonly DemoHostServices _inner = new("FakeDesktop", @"C:\fake\workspace");

        public List<WorkspaceFileEntry> Entries { get; } = new();
        public Dictionary<string, WorkspaceFileContent> Contents { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<(string Path, string Content)> Writes { get; } = new();
        public HashSet<string> FailPaths { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int ListCalls;
        public int ReadCalls;
        public int WriteCalls;

        public string HostName => _inner.HostName;
        public bool CanRunProcesses => _inner.CanRunProcesses;
        public string DefaultWorkspace => _inner.DefaultWorkspace;
        public IReadOnlyList<BackendInfo> DetectBackends() => _inner.DetectBackends();
        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct) => _inner.RunAgentAsync(request, onEvent, ct);
        public Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct) => _inner.RunShellAsync(command, cwd, onLine, ct);
        public Task<string?> PickFolderAsync() => _inner.PickFolderAsync();
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void AttachPlatform(PlatformServices platform) { }
        public bool SupportsAutoUpdate => false;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct) => _inner.CheckForUpdatesAsync(currentVersion, ct);
        public Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct) => _inner.DownloadUpdateAsync(release, onProgress, ct);
        public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) => _inner.ApplyUpdateAndRestartAsync(downloadedExePath, ct);
        public void ExitForRestart() { }
        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) =>
            Task.FromResult(new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "unsupported"));

        public void AddFile(string relativePath, string text)
        {
            string path = WorkspaceFiles.ToDisplayPath(relativePath);
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            string name = path.Contains('/') ? path[(path.LastIndexOf('/') + 1)..] : path;
            Entries.RemoveAll(e => string.Equals(e.RelativePath, path, StringComparison.OrdinalIgnoreCase));
            Entries.Add(new WorkspaceFileEntry(path, name, false, bytes.Length, WorkspaceFiles.LanguageFor(path)));
            Contents[path] = WorkspaceFiles.CreateContent(path, bytes);
        }

        public void RemoveFile(string relativePath)
        {
            string path = WorkspaceFiles.ToDisplayPath(relativePath);
            Entries.RemoveAll(e => string.Equals(e.RelativePath, path, StringComparison.OrdinalIgnoreCase));
            Contents.Remove(path);
        }

        public void SetDiskContent(string relativePath, string text)
        {
            string path = WorkspaceFiles.ToDisplayPath(relativePath);
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            Contents[path] = WorkspaceFiles.CreateContent(path, bytes);
            for (int i = 0; i < Entries.Count; i++)
            {
                if (string.Equals(Entries[i].RelativePath, path, StringComparison.OrdinalIgnoreCase))
                    Entries[i] = Entries[i] with { SizeBytes = bytes.Length };
            }
        }

        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct)
        {
            Interlocked.Increment(ref ListCalls);
            return Task.FromResult<IReadOnlyList<WorkspaceFileEntry>>(Entries.ToList());
        }

        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct)
        {
            Interlocked.Increment(ref ReadCalls);
            string path = WorkspaceFiles.ToDisplayPath(relativePath);
            if (Contents.TryGetValue(path, out var content))
                return Task.FromResult(content);
            return Task.FromResult(new WorkspaceFileContent(path, string.Empty, WorkspaceFiles.LanguageFor(path), 0, false, false, "未找到文件：" + path));
        }

        public Task<WorkspaceFileWriteResult> CreateWorkspaceFileAsync(string workspace, string relativePath, string content, CancellationToken ct) =>
            Task.FromResult(new WorkspaceFileWriteResult(false, relativePath, 0, string.Empty, "unsupported"));

        public Task<WorkspaceFileOpResult> RenameWorkspaceFileAsync(string workspace, string oldPath, string newPath, CancellationToken ct) =>
            Task.FromResult(new WorkspaceFileOpResult(false, newPath, oldPath, "unsupported"));

        public Task<WorkspaceFileOpResult> DeleteWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct)
        {
            string path = WorkspaceFiles.ToDisplayPath(relativePath);
            if (!Contents.Remove(path))
                return Task.FromResult(new WorkspaceFileOpResult(false, path, path, "不存在"));
            Entries.RemoveAll(e => string.Equals(e.RelativePath, path, StringComparison.OrdinalIgnoreCase));
            return Task.FromResult(new WorkspaceFileOpResult(true, path, path, string.Empty));
        }

        public Task<WorkspaceCheckedWriteResult> WriteWorkspaceFileWithVersionAsync(
            string workspace,
            string relativePath,
            string content,
            string expectedVersion,
            bool force,
            CancellationToken ct)
        {
            Interlocked.Increment(ref WriteCalls);
            string path = WorkspaceFiles.ToDisplayPath(relativePath);
            Writes.Add((path, content));
            if (FailPaths.Contains(path))
                return Task.FromResult(WorkspaceCheckedWriteResult.Failure(path, "模拟保存失败"));
            string pathError = WorkspaceFiles.ValidateEditablePath(workspace, path, out string display, out _);
            if (pathError.Length > 0)
                return Task.FromResult(WorkspaceCheckedWriteResult.Failure(display, pathError));
            bool exists = Contents.TryGetValue(display, out var existing) && existing.Error.Length == 0;
            string diskText = exists ? existing!.Text ?? string.Empty : string.Empty;
            string diskVersion = exists ? WorkspaceFiles.ComputeContentVersion(diskText) : string.Empty;
            if (!force && WorkspaceOperations.HasConflict(expectedVersion, diskVersion, exists))
            {
                string message = exists ? "文件已在磁盘上被修改" : "文件已在磁盘上被移除";
                return Task.FromResult(WorkspaceCheckedWriteResult.ConflictResult(display, diskText, diskVersion, exists, message));
            }
            byte[] bytes = Encoding.UTF8.GetBytes(content);
            Contents[display] = WorkspaceFiles.CreateContent(display, bytes);
            int idx = Entries.FindIndex(e => !e.IsDirectory && string.Equals(e.RelativePath, display, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                Entries[idx] = Entries[idx] with { SizeBytes = bytes.Length };
            }
            else
            {
                string name = display.Contains('/') ? display[(display.LastIndexOf('/') + 1)..] : display;
                Entries.Add(new WorkspaceFileEntry(display, name, false, bytes.Length, WorkspaceFiles.LanguageFor(display)));
            }
            return Task.FromResult(WorkspaceCheckedWriteResult.Success(display, bytes.Length, WorkspaceFiles.ComputeContentVersion(content)));
        }
    }

    static DraftTestHost MakeHost(params string[] extraPaths)
    {
        var host = new DraftTestHost();
        host.AddFile("README.md", "# Hello\n\nworld");
        host.AddFile("src/App.cs", "class App { }\n");
        foreach (string path in extraPaths)
            host.AddFile(path, "base\n");
        return host;
    }

    static AppStore NewStore(PreferencesStore? prefs, IHostServices host)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(prefs, host);
        return store;
    }

    static (UIRoot Root, AppStore Store, MainView View) Mount(IHostServices host, PreferencesStore? prefs = null, string[]? args = null)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(prefs, host);
        if (args is not null) store.ApplyStartArgs(args);
        var root = new UIRoot();
        var view = new MainView { Store = store };
        root.Mount(view);
        Frames(root, 3);
        return (root, store, view);
    }

    static void Frames(UIRoot root, int count = 3)
    {
        for (int i = 0; i < count; i++) root.RunFrame();
    }

    static void WaitUntil(Func<bool> condition, int timeoutMs = 3000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            Thread.Sleep(10);
        Assert.True(condition(), "condition not met within timeout");
    }

    static void WaitUntilSafe(Func<bool> condition, int timeoutMs = 3000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        bool ok = false;
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            try { ok = condition(); } catch { ok = false; }
            if (ok) break;
            Thread.Sleep(20);
        }
        Assert.True(ok, "condition not met within timeout");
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

    static Element RowForPath(UIRoot root, string path)
    {
        var rows = ByClass(root, "files-row");
        var byTitle = rows.FirstOrDefault(r => string.Equals(r.GetAttribute("title"), path, StringComparison.OrdinalIgnoreCase));
        if (byTitle is not null) return byTitle;
        string name = path.Contains('/') ? path[(path.LastIndexOf('/') + 1)..] : path;
        return rows.First(r => TreeText(r).Contains(name, StringComparison.Ordinal));
    }

    static Element TabForPath(UIRoot root, string path)
    {
        var tabs = ByClass(root, "files-tab");
        foreach (var tab in tabs)
        {
            if (string.Equals(tab.GetAttribute("title"), path, StringComparison.OrdinalIgnoreCase))
                return tab;
        }
        string name = path.Contains('/') ? path[(path.LastIndexOf('/') + 1)..] : path;
        return tabs.First(t => TreeText(t).Contains(name, StringComparison.Ordinal));
    }

    static void OpenFile(UIRoot root, AppStore store, string path)
    {
        Assert.True(Click(root, RowForPath(root, path)));
        WaitUntil(() => string.Equals(store.SelectedFilePath.Value, path, StringComparison.OrdinalIgnoreCase)
            && store.SelectedFileContent.Value is not null
            && !store.FileContentLoading.Value);
        Frames(root, 2);
    }

    static void BeginEditViaUi(UIRoot root, AppStore store)
    {
        var editBtn = Assert.Single(ByClass(root, "files-edit-btn"));
        Assert.True(Click(root, editBtn));
        Assert.True(store.IsEditing.Value);
        Frames(root, 2);
    }

    static void TypeDraft(UIRoot root, AppStore store, string text)
    {
        var el = Assert.Single(ByClass(root, "files-editor-input"));
        var inputEl = Assert.IsType<InputElement>(el);
        Assert.True(inputEl.Focus());
        Frames(root, 2);
        inputEl.SelectAll();
        root.Input.DispatchTextInput(text);
        Frames(root, 3);
        Assert.Equal(text, store.EditDraft.Value);
    }

    static async Task OpenClean(AppStore store, string path)
    {
        await store.OpenWorkspaceFileAsync(path);
        WaitUntil(() => string.Equals(store.SelectedFilePath.Value, path, StringComparison.OrdinalIgnoreCase)
            && store.SelectedFileContent.Value is not null
            && !store.FileContentLoading.Value);
    }

    static async Task OpenAndEdit(AppStore store, string path, string draft)
    {
        await OpenClean(store, path);
        store.BeginEdit();
        Assert.True(store.IsEditing.Value);
        store.UpdateDraft(draft);
        Assert.True(store.IsDirty.Value);
    }

    static string DraftsJson(PreferencesStore prefs) =>
        prefs.GetString(AppStore.EditorDraftsPreferenceKey, string.Empty) ?? string.Empty;

    static List<string> DraftPaths(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new List<string>();
        using var doc = JsonDocument.Parse(json);
        var list = new List<string>();
        if (!doc.RootElement.TryGetProperty("drafts", out var drafts) || drafts.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var item in drafts.EnumerateArray())
        {
            if (item.TryGetProperty("relativePath", out var path) && path.ValueKind == JsonValueKind.String)
                list.Add(path.GetString() ?? string.Empty);
        }
        return list;
    }

    [Fact]
    public async Task EditorDraft_RoundTrip_RestoresDirtyTabAndDraft_WithoutWritingDisk()
    {
        var prefs = new MemoryPreferencesStore();
        var host = MakeHost();
        var store1 = NewStore(prefs, host);
        await OpenAndEdit(store1, "README.md", "# unsaved draft");
        store1.FlushEditorDrafts();
        string json = DraftsJson(prefs);
        Assert.Contains("# unsaved draft", json);
        Assert.Contains("README.md", json);
        store1.Dispose();
        Assert.Equal(0, host.WriteCalls);

        var store2 = NewStore(prefs, host);
        WaitUntil(() => store2.OpenFileTabs.Value.Count == 1);
        var tab = Assert.Single(store2.OpenFileTabs.Value);
        Assert.Equal("README.md", tab.RelativePath);
        Assert.True(tab.IsEditing);
        Assert.True(tab.IsDirty);
        Assert.Equal("# unsaved draft", tab.Draft);
        Assert.Equal("# Hello\n\nworld", tab.SavedText);
        Assert.Equal("# Hello\n\nworld", tab.Content!.Text);
        Assert.Equal(WorkspaceFiles.ComputeContentVersion("# Hello\n\nworld"), tab.ContentVersion);
        Assert.Equal(tab.Id, store2.ActiveTabId.Value);
        Assert.Equal("README.md", store2.SelectedFilePath.Value);
        Assert.True(store2.IsEditing.Value);
        Assert.True(store2.IsDirty.Value);
        Assert.Equal("# unsaved draft", store2.EditDraft.Value);
        Assert.Equal(0, host.WriteCalls);
        store2.Dispose();
    }

    [Fact]
    public async Task EditorDraft_RestoredBaseline_DetectsStaleConflictAndKeepsDraft()
    {
        var prefs = new MemoryPreferencesStore();
        var host = MakeHost();
        var store1 = NewStore(prefs, host);
        await OpenAndEdit(store1, "README.md", "# local draft");
        store1.Dispose();

        host.SetDiskContent("README.md", "# external change");
        var store2 = NewStore(prefs, host);
        WaitUntil(() => store2.OpenFileTabs.Value.Count == 1);
        Assert.True(store2.OpenFileTabs.Value[0].IsDirty);
        Assert.Equal(WorkspaceFiles.ComputeContentVersion("# Hello\n\nworld"), store2.OpenFileTabs.Value[0].ContentVersion);
        Assert.False(await store2.SaveEditAsync());
        Assert.NotNull(store2.FileConflict.Value);
        Assert.True(store2.FileConflict.Value!.DiskExists);
        Assert.Equal("# external change", store2.FileConflict.Value.DiskContent);
        Assert.True(store2.IsDirty.Value);
        Assert.Equal("# local draft", store2.EditDraft.Value);
        store2.Dispose();
    }

    [Fact]
    public async Task EditorDraft_DebouncedSave_WritesAfterDelay_AndDisposeFlushes()
    {
        var prefs = new MemoryPreferencesStore();
        var host = MakeHost();
        var store = NewStore(prefs, host);
        await OpenAndEdit(store, "README.md", "# delayed draft");
        Assert.DoesNotContain("# delayed draft", DraftsJson(prefs));
        WaitUntilSafe(() => DraftsJson(prefs).Contains("# delayed draft", StringComparison.Ordinal));

        store.UpdateDraft("# flushed on dispose");
        store.Dispose();
        string after = DraftsJson(prefs);
        Assert.Contains("# flushed on dispose", after);
        Assert.DoesNotContain("# delayed draft", after);
    }

    [Fact]
    public async Task EditorDraft_PerDraftSizeCap_SkipsOversizedDraft()
    {
        var prefs = new MemoryPreferencesStore();
        var host = MakeHost();
        var store = NewStore(prefs, host);
        await OpenAndEdit(store, "README.md", new string('a', 512 * 1024 + 16));
        store.FlushEditorDrafts();
        string json = DraftsJson(prefs);
        Assert.Empty(DraftPaths(json));
        Assert.DoesNotContain("README.md", json);
        store.Dispose();
    }

    [Fact]
    public async Task EditorDraft_PrunesToMaxCount_KeepingNewestDrafts()
    {
        var prefs = new MemoryPreferencesStore();
        var extras = Enumerable.Range(0, 14).Select(i => $"f{i:00}.txt").ToArray();
        var host = MakeHost(extras);
        var store = NewStore(prefs, host);
        foreach (string path in extras)
        {
            await store.OpenWorkspaceFileAsync(path);
            WaitUntil(() => store.SelectedFilePath.Value == path && store.SelectedFileContent.Value is not null && !store.FileContentLoading.Value);
        }
        var ids = store.OpenFileTabs.Value.ToDictionary(t => t.RelativePath, t => t.Id, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < extras.Length; i++)
        {
            store.ActivateFileTab(ids[extras[i]]);
            store.BeginEdit();
            store.UpdateDraft("draft-" + i);
            Assert.True(store.IsDirty.Value);
        }
        store.FlushEditorDrafts();
        var paths = DraftPaths(DraftsJson(prefs));
        Assert.Equal(12, paths.Count);
        Assert.DoesNotContain("f00.txt", paths);
        Assert.DoesNotContain("f01.txt", paths);
        Assert.Contains("f13.txt", paths);
        Assert.Contains("f02.txt", paths);
        store.Dispose();
    }

    [Fact]
    public async Task EditorDraft_PrunesToTotalByteCap_KeepingNewestDrafts()
    {
        var prefs = new MemoryPreferencesStore();
        var host = MakeHost("a.txt", "b.txt", "c.txt");
        var store = NewStore(prefs, host);
        foreach (string path in new[] { "a.txt", "b.txt", "c.txt" })
        {
            await store.OpenWorkspaceFileAsync(path);
            WaitUntil(() => store.SelectedFilePath.Value == path && store.SelectedFileContent.Value is not null && !store.FileContentLoading.Value);
        }
        var ids = store.OpenFileTabs.Value.ToDictionary(t => t.RelativePath, t => t.Id, StringComparer.OrdinalIgnoreCase);
        string big = new string('x', 400 * 1024);
        foreach (string path in new[] { "a.txt", "b.txt", "c.txt" })
        {
            store.ActivateFileTab(ids[path]);
            store.BeginEdit();
            store.UpdateDraft(big);
        }
        store.FlushEditorDrafts();
        string json = DraftsJson(prefs);
        var paths = DraftPaths(json);
        Assert.Equal(2, paths.Count);
        Assert.DoesNotContain("a.txt", paths);
        Assert.Contains("b.txt", paths);
        Assert.Contains("c.txt", paths);
        Assert.True(Encoding.UTF8.GetByteCount(json) < 1024 * 1024 + 64 * 1024, "persisted draft JSON should stay near the 1 MB cap");
        store.Dispose();
    }

    [Fact]
    public async Task EditorDraft_RemovedWhenSaved_CanceledOrDeleted()
    {
        var prefs = new MemoryPreferencesStore();
        var host = MakeHost();
        var store = NewStore(prefs, host);

        await OpenAndEdit(store, "README.md", "# to save");
        store.FlushEditorDrafts();
        Assert.Contains("README.md", DraftsJson(prefs));
        Assert.True(await store.SaveEditAsync());
        Assert.Empty(DraftPaths(DraftsJson(prefs)));

        store.UpdateDraft("# to cancel");
        store.FlushEditorDrafts();
        Assert.Contains("# to cancel", DraftsJson(prefs));
        store.CancelEdit();
        Assert.Empty(DraftPaths(DraftsJson(prefs)));

        store.BeginEdit();
        store.UpdateDraft("# to delete");
        store.FlushEditorDrafts();
        Assert.Contains("README.md", DraftsJson(prefs));
        Assert.True(await store.DeleteWorkspaceFileAsync("README.md"));
        Assert.Empty(DraftPaths(DraftsJson(prefs)));

        store.Dispose();
        var restored = NewStore(prefs, host);
        Assert.Empty(restored.OpenFileTabs.Value);
        restored.Dispose();
    }

    [Fact]
    public async Task EditorDraft_MissingFile_RestoresWithWarningAndOverwriteRecreates()
    {
        var prefs = new MemoryPreferencesStore();
        var host = MakeHost();
        var store1 = NewStore(prefs, host);
        await OpenAndEdit(store1, "README.md", "# recreated from draft");
        store1.Dispose();

        host.RemoveFile("README.md");
        var store2 = NewStore(prefs, host);
        WaitUntil(() => store2.OpenFileTabs.Value.Count == 1);
        var tab = store2.OpenFileTabs.Value[0];
        Assert.Equal("README.md", tab.RelativePath);
        Assert.True(tab.IsEditing);
        Assert.True(tab.IsDirty);
        Assert.True(tab.RestoredDraft);
        Assert.Contains("不存在", tab.SaveError);
        Assert.Equal("# recreated from draft", store2.EditDraft.Value);
        Assert.Equal(0, host.WriteCalls);

        Assert.False(await store2.SaveEditAsync());
        Assert.NotNull(store2.FileConflict.Value);
        Assert.False(store2.FileConflict.Value!.DiskExists);
        Assert.True(store2.IsDirty.Value);

        Assert.True(await store2.OverwriteConflictAsync());
        Assert.False(store2.IsDirty.Value);
        Assert.Equal("# recreated from draft", host.Contents["README.md"].Text);
        Assert.Empty(DraftPaths(DraftsJson(prefs)));
        store2.Dispose();
    }

    [Fact]
    public async Task EditorDraft_WorkspaceScoped_DoesNotLeakAndRestoresOnReturn()
    {
        var prefs = new MemoryPreferencesStore();
        var host = MakeHost();
        var store1 = NewStore(prefs, host);
        await OpenAndEdit(store1, "README.md", "# workspace A draft");
        store1.Workspace.Value = @"C:\fake\other";
        store1.ResetWorkspaceFiles();
        store1.PersistLayout();
        Assert.Empty(store1.OpenFileTabs.Value);
        store1.Dispose();
        Assert.Contains("# workspace A draft", DraftsJson(prefs));

        var store2 = NewStore(prefs, host);
        Assert.Equal(@"C:\fake\other", store2.Workspace.Value);
        Assert.Empty(store2.OpenFileTabs.Value);
        store2.Workspace.Value = @"C:\fake\workspace";
        store2.ResetWorkspaceFiles();
        WaitUntil(() => store2.OpenFileTabs.Value.Count == 1);
        Assert.Equal("README.md", store2.OpenFileTabs.Value[0].RelativePath);
        Assert.Equal("# workspace A draft", store2.OpenFileTabs.Value[0].Draft);
        Assert.True(store2.OpenFileTabs.Value[0].IsDirty);
        store2.Dispose();
    }

    [Fact]
    public async Task SaveAll_SavesEveryDirtyTab_AndPersistsCleanDrafts()
    {
        var prefs = new MemoryPreferencesStore();
        var host = MakeHost();
        var store = NewStore(prefs, host);
        await OpenClean(store, "README.md");
        await OpenClean(store, "src/App.cs");
        var readmeId = store.OpenFileTabs.Value.Single(t => t.RelativePath == "README.md").Id;
        var appId = store.OpenFileTabs.Value.Single(t => t.RelativePath == "src/App.cs").Id;
        store.ActivateFileTab(readmeId);
        store.BeginEdit();
        store.UpdateDraft("# one updated");
        store.ActivateFileTab(appId);
        store.BeginEdit();
        store.UpdateDraft("class App { int x; }");
        Assert.Equal(2, store.OpenFileTabs.Value.Count(t => t.IsDirty));
        store.FlushEditorDrafts();
        Assert.Equal(2, DraftPaths(DraftsJson(prefs)).Count);

        Assert.True(await store.SaveAllFilesAsync());
        Assert.Equal(2, host.WriteCalls);
        Assert.Contains(host.Writes, w => w.Path == "README.md" && w.Content == "# one updated");
        Assert.Contains(host.Writes, w => w.Path == "src/App.cs" && w.Content == "class App { int x; }");
        Assert.All(store.OpenFileTabs.Value, t => Assert.False(t.IsDirty));
        Assert.Equal("已保存 2 个文件", store.Toast.Value);
        Assert.Equal("ok", store.ToastKind.Value);
        Assert.Empty(DraftPaths(DraftsJson(prefs)));
        Assert.False(await store.SaveAllFilesAsync());
        store.Dispose();
    }

    [Fact]
    public async Task SaveAll_PartialFailure_ContinuesAndKeepsFailedTabDirty()
    {
        var prefs = new MemoryPreferencesStore();
        var host = MakeHost();
        host.FailPaths.Add("README.md");
        var store = NewStore(prefs, host);
        await OpenClean(store, "README.md");
        await OpenClean(store, "src/App.cs");
        var readmeId = store.OpenFileTabs.Value.Single(t => t.RelativePath == "README.md").Id;
        var appId = store.OpenFileTabs.Value.Single(t => t.RelativePath == "src/App.cs").Id;
        store.ActivateFileTab(readmeId);
        store.BeginEdit();
        store.UpdateDraft("# fail me");
        store.ActivateFileTab(appId);
        store.BeginEdit();
        store.UpdateDraft("class App { /* saved */ }");
        Assert.Equal(2, store.OpenFileTabs.Value.Count(t => t.IsDirty));

        Assert.False(await store.SaveAllFilesAsync());
        Assert.Equal(2, host.WriteCalls);
        var readme = store.OpenFileTabs.Value.Single(t => t.RelativePath == "README.md");
        var app = store.OpenFileTabs.Value.Single(t => t.RelativePath == "src/App.cs");
        Assert.True(readme.IsDirty);
        Assert.Contains("模拟保存失败", readme.SaveError);
        Assert.False(readme.IsSaving);
        Assert.False(app.IsDirty);
        Assert.Equal("class App { /* saved */ }", host.Contents["src/App.cs"].Text);
        Assert.Equal("# Hello\n\nworld", host.Contents["README.md"].Text);
        Assert.Equal("# fail me", readme.Draft);
        Assert.Contains("已保存 1 个文件", store.Toast.Value);
        Assert.Contains("1 个文件保存失败", store.Toast.Value);
        Assert.Equal("warn", store.ToastKind.Value);
        var draftPaths = DraftPaths(DraftsJson(prefs));
        Assert.Contains("README.md", draftPaths);
        Assert.DoesNotContain("src/App.cs", draftPaths);
        store.Dispose();
    }

    [Fact]
    public async Task SaveAll_ConflictGuard_KeepsConflictTabDirtyAndSavesOtherTabs()
    {
        var prefs = new MemoryPreferencesStore();
        var host = MakeHost();
        var store = NewStore(prefs, host);
        await OpenClean(store, "README.md");
        await OpenClean(store, "src/App.cs");
        var readmeId = store.OpenFileTabs.Value.Single(t => t.RelativePath == "README.md").Id;
        var appId = store.OpenFileTabs.Value.Single(t => t.RelativePath == "src/App.cs").Id;
        store.ActivateFileTab(readmeId);
        store.BeginEdit();
        store.UpdateDraft("# local");
        store.ActivateFileTab(appId);
        store.BeginEdit();
        store.UpdateDraft("class App { /* local */ }");
        host.SetDiskContent("README.md", "# changed externally");

        Assert.False(await store.SaveAllFilesAsync());
        var readme = store.OpenFileTabs.Value.Single(t => t.RelativePath == "README.md");
        var app = store.OpenFileTabs.Value.Single(t => t.RelativePath == "src/App.cs");
        Assert.True(readme.IsDirty);
        Assert.NotNull(readme.Conflict);
        Assert.Equal("# changed externally", readme.Conflict!.DiskContent);
        Assert.False(app.IsDirty);
        Assert.Equal("class App { /* local */ }", host.Contents["src/App.cs"].Text);
        Assert.Equal("# changed externally", host.Contents["README.md"].Text);
        Assert.Contains("1 个文件保存失败", store.Toast.Value);
        store.Dispose();
    }

    [Fact]
    public void HeadlessUi_EditDraft_PersistsAndRestoresDirtyIndicatorAcrossRemount()
    {
        var prefs = new MemoryPreferencesStore();
        var host = MakeHost();
        var (root1, store1, _) = Mount(host, prefs, ["--tool", "files"]);
        OpenFile(root1, store1, "README.md");
        BeginEditViaUi(root1, store1);
        TypeDraft(root1, store1, "# ui draft across restart");
        Assert.True(store1.IsDirty.Value);
        store1.FlushEditorDrafts();
        store1.Dispose();
        Assert.Equal(0, host.WriteCalls);

        var (root2, store2, _) = Mount(host, prefs, ["--tool", "files"]);
        WaitUntil(() => store2.OpenFileTabs.Value.Count == 1);
        Frames(root2, 3);
        Assert.Equal("README.md", store2.SelectedFilePath.Value);
        Assert.True(store2.IsEditing.Value);
        Assert.True(store2.IsDirty.Value);
        Assert.Equal("# ui draft across restart", store2.EditDraft.Value);
        var tabEl = Assert.Single(ByClass(root2, "files-tab"));
        Assert.Contains("is-dirty", tabEl.Classes);
        Assert.Single(ByClass(root2, "files-tab-dot"));
        Assert.Contains("未保存修改", TreeText(root2));
        Assert.Single(ByClass(root2, "files-editor-input"));
        Assert.Equal(0, host.WriteCalls);
        store2.Dispose();
    }

    [Fact]
    public void HeadlessUi_SaveAllButton_SavesDirtyTabsClearsDraftsAndDisablesAgain()
    {
        var prefs = new MemoryPreferencesStore();
        var host = MakeHost();
        var (root, store, _) = Mount(host, prefs, ["--tool", "files"]);
        var saveAll = Assert.Single(ByClass(root, "files-save-all-btn"));
        Assert.Contains("is-disabled", saveAll.Classes);

        OpenFile(root, store, "README.md");
        OpenFile(root, store, "src/App.cs");
        Assert.True(Click(root, TabForPath(root, "README.md")));
        Frames(root, 2);
        BeginEditViaUi(root, store);
        TypeDraft(root, store, "# ui save all");
        Assert.True(Click(root, TabForPath(root, "src/App.cs")));
        Frames(root, 2);
        store.BeginEdit();
        store.UpdateDraft("class App { /* ui bulk */ }");
        Frames(root, 3);
        Assert.Equal(2, store.OpenFileTabs.Value.Count(t => t.IsDirty));
        saveAll = Assert.Single(ByClass(root, "files-save-all-btn"));
        Assert.DoesNotContain("is-disabled", saveAll.Classes);

        Assert.True(Click(root, saveAll));
        WaitUntil(() => host.WriteCalls == 2 && !store.IsSavingAll.Value);
        Frames(root, 3);
        Assert.Contains(host.Writes, w => w.Path == "README.md" && w.Content == "# ui save all");
        Assert.Contains(host.Writes, w => w.Path == "src/App.cs" && w.Content == "class App { /* ui bulk */ }");
        Assert.All(store.OpenFileTabs.Value, t => Assert.False(t.IsDirty));
        Assert.Empty(ByClass(root, "files-tab-dot"));
        Assert.Contains("已保存 2 个文件", store.Toast.Value);
        Assert.Equal("ok", store.ToastKind.Value);
        Assert.Contains("is-disabled", Assert.Single(ByClass(root, "files-save-all-btn")).Classes);
        Assert.Empty(DraftPaths(DraftsJson(prefs)));
        store.Dispose();
    }

    [Fact]
    public void HeadlessUi_CtrlShiftS_SavesAllDirtyTabs()
    {
        var prefs = new MemoryPreferencesStore();
        var host = MakeHost();
        var (root, store, _) = Mount(host, prefs, ["--tool", "files"]);
        OpenFile(root, store, "README.md");
        OpenFile(root, store, "src/App.cs");
        Assert.True(Click(root, TabForPath(root, "README.md")));
        Frames(root, 2);
        BeginEditViaUi(root, store);
        TypeDraft(root, store, "# shortcut all");
        Assert.True(Click(root, TabForPath(root, "src/App.cs")));
        Frames(root, 2);
        store.BeginEdit();
        store.UpdateDraft("class App { /* shortcut */ }");
        store.ActivateFileTab(store.OpenFileTabs.Value.Single(t => t.RelativePath == "README.md").Id);
        Frames(root, 3);

        var inputEl = Assert.IsType<InputElement>(Assert.Single(ByClass(root, "files-editor-input")));
        Assert.True(inputEl.Focus());
        Frames(root, 2);
        var raw = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyS, KeyModifiers.Control | KeyModifiers.Shift, false, 0, TimeSpan.Zero, "s");
        root.Input.DispatchKey(in raw, "s");
        WaitUntil(() => host.WriteCalls == 2 && !store.IsSavingAll.Value);
        Frames(root, 3);
        Assert.Contains(host.Writes, w => w.Path == "README.md" && w.Content == "# shortcut all");
        Assert.Contains(host.Writes, w => w.Path == "src/App.cs" && w.Content == "class App { /* shortcut */ }");
        Assert.All(store.OpenFileTabs.Value, t => Assert.False(t.IsDirty));
        store.Dispose();
    }
}
