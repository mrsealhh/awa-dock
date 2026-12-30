using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Desktop.Services;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.Platform;
using Xunit;

namespace AwaDock.Tests;

public sealed class FilesMoveTests
{
    sealed class PlainHost : IHostServices
    {
        readonly DemoHostServices _inner = new("Headless", @"C:\demo-workspace");

        public string HostName => _inner.HostName;
        public bool CanRunProcesses => _inner.CanRunProcesses;
        public string DefaultWorkspace => _inner.DefaultWorkspace;
        public IReadOnlyList<BackendInfo> DetectBackends() => _inner.DetectBackends();
        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct) => _inner.RunAgentAsync(request, onEvent, ct);
        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) =>
            _inner.SetAcpConfigOptionAsync(backendId, workspace, sessionId, configId, value, ct);
        public Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct) => _inner.RunShellAsync(command, cwd, onLine, ct);
        public Task<string?> PickFolderAsync() => _inner.PickFolderAsync();
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void AttachPlatform(PlatformServices platform) { }
        public bool SupportsAutoUpdate => false;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct) => _inner.CheckForUpdatesAsync(currentVersion, ct);
        public Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct) => _inner.DownloadUpdateAsync(release, onProgress, ct);
        public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) => _inner.ApplyUpdateAndRestartAsync(downloadedExePath, ct);
        public void ExitForRestart() { }
        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) => _inner.ListWorkspaceFilesAsync(workspace, ct);
        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) => _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);
    }

    sealed class DelegatingFolderHost : IHostServices, IWorkspaceOpsHost, IWorkspaceFolderOpsHost
    {
        readonly DemoHostServices _inner = new("Headless", @"C:\demo-workspace");
        public bool FailMoveFile;
        public bool FailMoveFolder;
        public int MoveFileCalls;
        public int MoveFolderCalls;

        public string HostName => _inner.HostName;
        public bool CanRunProcesses => _inner.CanRunProcesses;
        public string DefaultWorkspace => _inner.DefaultWorkspace;
        public IReadOnlyList<BackendInfo> DetectBackends() => _inner.DetectBackends();
        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct) => _inner.RunAgentAsync(request, onEvent, ct);
        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) =>
            _inner.SetAcpConfigOptionAsync(backendId, workspace, sessionId, configId, value, ct);
        public Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct) => _inner.RunShellAsync(command, cwd, onLine, ct);
        public Task<string?> PickFolderAsync() => _inner.PickFolderAsync();
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void AttachPlatform(PlatformServices platform) { }
        public bool SupportsAutoUpdate => false;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct) => _inner.CheckForUpdatesAsync(currentVersion, ct);
        public Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct) => _inner.DownloadUpdateAsync(release, onProgress, ct);
        public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) => _inner.ApplyUpdateAndRestartAsync(downloadedExePath, ct);
        public void ExitForRestart() { }
        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) => _inner.ListWorkspaceFilesAsync(workspace, ct);
        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) => _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);
        public Task<WorkspaceFileWriteResult> CreateWorkspaceFileAsync(string workspace, string relativePath, string content, CancellationToken ct) =>
            _inner.CreateWorkspaceFileAsync(workspace, relativePath, content, ct);
        public Task<WorkspaceFileOpResult> RenameWorkspaceFileAsync(string workspace, string oldPath, string newPath, CancellationToken ct) =>
            _inner.RenameWorkspaceFileAsync(workspace, oldPath, newPath, ct);
        public Task<WorkspaceFileOpResult> DeleteWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) =>
            _inner.DeleteWorkspaceFileAsync(workspace, relativePath, ct);
        public Task<WorkspaceCheckedWriteResult> WriteWorkspaceFileWithVersionAsync(string workspace, string relativePath, string content, string expectedVersion, bool force, CancellationToken ct) =>
            _inner.WriteWorkspaceFileWithVersionAsync(workspace, relativePath, content, expectedVersion, force, ct);
        public Task<WorkspaceFileOpResult> CreateWorkspaceFolderAsync(string workspace, string relativePath, CancellationToken ct) =>
            _inner.CreateWorkspaceFolderAsync(workspace, relativePath, ct);
        public Task<WorkspaceFileOpResult> RenameWorkspaceFolderAsync(string workspace, string oldPath, string newPath, CancellationToken ct) =>
            _inner.RenameWorkspaceFolderAsync(workspace, oldPath, newPath, ct);
        public Task<WorkspaceFileOpResult> DeleteWorkspaceFolderAsync(string workspace, string relativePath, CancellationToken ct) =>
            _inner.DeleteWorkspaceFolderAsync(workspace, relativePath, ct);
        public Task<WorkspaceFileOpResult> MoveWorkspaceFileAsync(string workspace, string relativePath, string targetFolder, CancellationToken ct)
        {
            Interlocked.Increment(ref MoveFileCalls);
            if (FailMoveFile) return Task.FromResult(new WorkspaceFileOpResult(false, relativePath, relativePath, "模拟移动文件失败"));
            return _inner.MoveWorkspaceFileAsync(workspace, relativePath, targetFolder, ct);
        }
        public Task<WorkspaceFileOpResult> MoveWorkspaceFolderAsync(string workspace, string relativePath, string targetFolder, CancellationToken ct)
        {
            Interlocked.Increment(ref MoveFolderCalls);
            if (FailMoveFolder) return Task.FromResult(new WorkspaceFileOpResult(false, relativePath, relativePath, "模拟移动文件夹失败"));
            return _inner.MoveWorkspaceFolderAsync(workspace, relativePath, targetFolder, ct);
        }
    }

    static async Task<AppStore> NewLoadedStore(IHostServices host, PreferencesStore? prefs = null)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(prefs, host);
        await store.EnsureWorkspaceFilesLoadedAsync(force: true);
        return store;
    }

    static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 4000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            await Task.Delay(10);
        Assert.True(condition(), "condition not met within timeout");
    }

    static List<string> Paths(AppStore store) => store.WorkspaceFiles.Value.Select(f => f.RelativePath).ToList();

    [Fact]
    public async Task Store_MoveWorkspaceFile_PreservesDraftPreviewUndoAndUpdatesPathAndDrafts()
    {
        var prefs = new MemoryPreferencesStore();
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        using var store = await NewLoadedStore(host, prefs);
        await store.OpenWorkspaceFileAsync("docs/design.md");
        Assert.NotNull(store.SelectedFileContent.Value);
        string originalText = store.SelectedFileContent.Value!.Text;
        store.BeginEdit();
        store.UpdateDraft(originalText + "\nlocal draft");
        Assert.True(store.IsDirty.Value);
        string tabId = store.ActiveTabId.Value;

        store.CollapseAllFolders();
        store.SelectFolder("");

        Assert.True(await store.MoveWorkspaceFileAsync("docs/design.md", "src/Auth"));
        Assert.Equal(string.Empty, store.FileOpError.Value);
        Assert.Contains("已移动文件到 src/Auth/design.md", store.Toast.Value);
        Assert.DoesNotContain("docs/design.md", Paths(store));
        Assert.Contains("src/Auth/design.md", Paths(store));
        var tab = Assert.Single(store.OpenFileTabs.Value);
        Assert.Equal("src/Auth/design.md", tab.RelativePath);
        Assert.True(tab.IsDirty);
        Assert.Equal(originalText + "\nlocal draft", tab.Draft);
        Assert.Equal(tabId, tab.Id);
        Assert.Equal("src/Auth/design.md", store.SelectedFilePath.Value);
        Assert.Equal("src/Auth/design.md", store.SelectedFileContent.Value!.RelativePath);
        Assert.Equal(originalText + "\nlocal draft", store.EditDraft.Value);
        Assert.True(store.IsDirty.Value);
        Assert.True(store.IsFolderExpanded("src/Auth"));
        Assert.True(store.IsFolderExpanded("src"));
        Assert.Equal("src/Auth", store.SelectedFolderPath.Value);

        // 撤销 / 重做历史随标签保留
        Assert.True(store.UndoEditDraft());
        Assert.Equal(originalText, store.EditDraft.Value);
        Assert.True(store.RedoEditDraft());
        Assert.Equal(originalText + "\nlocal draft", store.EditDraft.Value);

        store.FlushEditorDrafts();
        string json = prefs.GetString(AppStore.EditorDraftsPreferenceKey, string.Empty) ?? string.Empty;
        Assert.Contains("src/Auth/design.md", json);
        Assert.DoesNotContain("docs/design.md", json);

        // 移动回根目录：预览路径、标签与选中目录同步
        Assert.True(await store.MoveWorkspaceFileAsync("src/Auth/design.md", ""));
        Assert.DoesNotContain("src/Auth/design.md", Paths(store));
        Assert.Contains("design.md", Paths(store));
        Assert.Equal("design.md", store.SelectedFilePath.Value);
        Assert.Equal("design.md", store.SelectedFileContent.Value!.RelativePath);
        Assert.Equal("design.md", Assert.Single(store.OpenFileTabs.Value).RelativePath);
        Assert.Equal(string.Empty, store.SelectedFolderPath.Value);
        Assert.Equal(string.Empty, (await host.ReadWorkspaceFileAsync(store.Workspace.Value, "design.md", CancellationToken.None)).Error);
        Assert.NotEqual(string.Empty, (await host.ReadWorkspaceFileAsync(store.Workspace.Value, "docs/design.md", CancellationToken.None)).Error);

        await store.DisposeAsyncSafe();
    }

    [Fact]
    public async Task Store_MoveWorkspaceFolder_UpdatesAllEntriesTabsDraftsExpansionAndMovesBackToRoot()
    {
        var prefs = new MemoryPreferencesStore();
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        using var store = await NewLoadedStore(host, prefs);
        await store.OpenWorkspaceFileAsync("src/Auth/TokenClient.cs");
        await store.OpenWorkspaceFileAsync("src/Auth/TokenGuard.cs");
        string guardText = store.SelectedFileContent.Value!.Text;
        store.BeginEdit();
        store.UpdateDraft(guardText + "\n// guard draft");
        string guardTabId = store.ActiveTabId.Value;
        Assert.Equal(2, store.OpenFileTabs.Value.Count);

        store.CollapseAllFolders();
        store.SelectFolder("");

        Assert.True(await store.MoveWorkspaceFolderAsync("src/Auth", "docs"));
        Assert.Equal(string.Empty, store.FileOpError.Value);
        Assert.Contains("已移动文件夹到 docs/Auth", store.Toast.Value);
        Assert.DoesNotContain(Paths(store), p => WorkspaceOperations.IsPathWithinOrEqual(p, "src/Auth"));
        Assert.Contains("docs/Auth/TokenGuard.cs", Paths(store));
        Assert.Contains("docs/Auth/TokenClient.cs", Paths(store));
        Assert.True(store.IsFolderExpanded("docs"));
        Assert.True(store.IsFolderExpanded("docs/Auth"));
        Assert.Equal("docs/Auth", store.SelectedFolderPath.Value);

        var tabs = store.OpenFileTabs.Value;
        Assert.Equal(2, tabs.Count);
        Assert.Contains(tabs, t => t.RelativePath == "docs/Auth/TokenGuard.cs" && t.IsDirty && t.Id == guardTabId && t.Draft == guardText + "\n// guard draft");
        Assert.Contains(tabs, t => t.RelativePath == "docs/Auth/TokenClient.cs" && t.Id != guardTabId);
        Assert.Equal("docs/Auth/TokenGuard.cs", store.SelectedFilePath.Value);
        Assert.Equal("docs/Auth/TokenGuard.cs", store.SelectedFileContent.Value!.RelativePath);
        string clientTabId = tabs.First(t => t.RelativePath == "docs/Auth/TokenClient.cs").Id;
        store.ActivateFileTab(clientTabId);
        Assert.Equal("docs/Auth/TokenClient.cs", store.SelectedFilePath.Value);
        Assert.Equal("docs/Auth/TokenClient.cs", store.SelectedFileContent.Value!.RelativePath);

        // 切回脏标签：草稿与撤销历史保留
        store.ActivateFileTab(guardTabId);
        Assert.Equal("docs/Auth/TokenGuard.cs", store.SelectedFilePath.Value);
        Assert.Equal(guardText + "\n// guard draft", store.EditDraft.Value);
        Assert.True(store.IsDirty.Value);
        Assert.True(store.UndoEditDraft());
        Assert.Equal(guardText, store.EditDraft.Value);
        Assert.True(store.RedoEditDraft());
        Assert.Equal(guardText + "\n// guard draft", store.EditDraft.Value);

        store.FlushEditorDrafts();
        string json = prefs.GetString(AppStore.EditorDraftsPreferenceKey, string.Empty) ?? string.Empty;
        Assert.Contains("docs/Auth/TokenGuard.cs", json);
        Assert.DoesNotContain("src/Auth/TokenGuard.cs", json);
        Assert.Equal(guardText, (await host.ReadWorkspaceFileAsync(store.Workspace.Value, "docs/Auth/TokenGuard.cs", CancellationToken.None)).Text);
        Assert.NotEqual(string.Empty, (await host.ReadWorkspaceFileAsync(store.Workspace.Value, "src/Auth/TokenGuard.cs", CancellationToken.None)).Error);

        // 新建的空目录 + 文件目录移动到根目录
        Assert.True(await store.CreateWorkspaceFolderAsync("empty"));
        Assert.Contains("empty", Paths(store));
        Assert.True(await store.MoveWorkspaceFolderAsync("empty", "docs"));
        Assert.DoesNotContain("empty", Paths(store));
        Assert.Contains("docs/empty", Paths(store));
        Assert.True(await store.MoveWorkspaceFolderAsync("docs/empty", ""));
        Assert.Contains("empty", Paths(store));
        Assert.DoesNotContain("docs/empty", Paths(store));
        Assert.Equal("empty", store.SelectedFolderPath.Value);

        Assert.True(await store.MoveWorkspaceFolderAsync("docs/Auth", ""));
        Assert.Contains("Auth/TokenGuard.cs", Paths(store));
        Assert.Equal("Auth/TokenGuard.cs", store.SelectedFilePath.Value);
        Assert.Contains(store.OpenFileTabs.Value, t => t.RelativePath == "Auth/TokenGuard.cs" && t.IsDirty);
        Assert.Equal("Auth", store.SelectedFolderPath.Value);
        await store.DisposeAsyncSafe();
    }

    [Fact]
    public async Task Store_MoveFolder_ConflictSelfSavingAndHostFailure_LeaveNoPartialState()
    {
        var host = new DelegatingFolderHost();
        using var store = await NewLoadedStore(host);
        await store.OpenWorkspaceFileAsync("docs/design.md");
        store.BeginEdit();
        store.UpdateDraft(store.EditDraft.Value + "!");
        string beforePaths = string.Join("|", Paths(store));
        string beforeTabs = string.Join("|", store.OpenFileTabs.Value.Select(t => t.RelativePath + ":" + t.Draft));
        string beforeSelected = store.SelectedFilePath.Value;

        // 目标冲突：docs/src 已存在
        Assert.True(await store.CreateWorkspaceFolderAsync("docs/src"));
        beforePaths = string.Join("|", Paths(store));
        beforeTabs = string.Join("|", store.OpenFileTabs.Value.Select(t => t.RelativePath + ":" + t.Draft));
        Assert.False(await store.MoveWorkspaceFolderAsync("src", "docs"));
        Assert.Contains("已存在", store.FileOpError.Value);
        Assert.Equal(beforePaths, string.Join("|", Paths(store)));
        Assert.Equal(beforeTabs, string.Join("|", store.OpenFileTabs.Value.Select(t => t.RelativePath + ":" + t.Draft)));
        Assert.Equal(0, host.MoveFolderCalls);

        // 移动到自身 / 后代 / 忽略目录 / 不存在目标
        Assert.False(await store.MoveWorkspaceFolderAsync("src", "src"));
        Assert.Contains("自身", store.FileOpError.Value);
        Assert.False(await store.MoveWorkspaceFolderAsync("src", "src/Auth"));
        Assert.Contains("自身", store.FileOpError.Value);
        Assert.False(await store.MoveWorkspaceFolderAsync("src", "bin"));
        Assert.Contains("忽略", store.FileOpError.Value);
        Assert.Equal(beforePaths, string.Join("|", Paths(store)));
        Assert.Equal(beforeTabs, string.Join("|", store.OpenFileTabs.Value.Select(t => t.RelativePath + ":" + t.Draft)));

        // 目标目录不存在：宿主失败，本地不更新
        Assert.False(await store.MoveWorkspaceFolderAsync("src", "missing-target"));
        Assert.Contains("不存在", store.FileOpError.Value);
        Assert.Equal(beforePaths, string.Join("|", Paths(store)));
        Assert.Equal(beforeTabs, string.Join("|", store.OpenFileTabs.Value.Select(t => t.RelativePath + ":" + t.Draft)));
        Assert.Equal(beforeSelected, store.SelectedFilePath.Value);

        // 宿主抛出失败
        host.FailMoveFolder = true;
        int callsBefore = host.MoveFolderCalls;
        Assert.False(await store.MoveWorkspaceFolderAsync("src/Auth", "docs"));
        Assert.True(host.MoveFolderCalls > callsBefore);
        Assert.Contains("模拟移动文件夹失败", store.FileOpError.Value);
        Assert.Equal(beforePaths, string.Join("|", Paths(store)));
        Assert.Equal(beforeTabs, string.Join("|", store.OpenFileTabs.Value.Select(t => t.RelativePath + ":" + t.Draft)));
        host.FailMoveFolder = false;

        // 文件夹内文件正在保存时阻止移动（不调用宿主）
        var originalTabs = store.OpenFileTabs.Value;
        store.OpenFileTabs.Value = originalTabs.Select(t => t with { IsSaving = true }).ToList();
        int callsSaving = host.MoveFolderCalls;
        Assert.False(await store.MoveWorkspaceFolderAsync("docs", "src"));
        Assert.Contains("正在保存", store.FileOpError.Value);
        Assert.Equal(callsSaving, host.MoveFolderCalls);
        store.OpenFileTabs.Value = originalTabs;
        Assert.Equal(beforePaths, string.Join("|", Paths(store)));

        // 文件移动宿主失败也不产生半状态
        host.FailMoveFile = true;
        string fileBefore = string.Join("|", Paths(store));
        Assert.False(await store.MoveWorkspaceFileAsync("docs/design.md", "src/Auth"));
        Assert.Contains("模拟移动文件失败", store.FileOpError.Value);
        Assert.Equal(fileBefore, string.Join("|", Paths(store)));
        Assert.Equal("docs/design.md", Assert.Single(store.OpenFileTabs.Value).RelativePath);
        await store.DisposeAsyncSafe();
    }

    [Fact]
    public async Task UnsupportedHost_MoveFileAndFolder_FallBackWithClearMessage()
    {
        using var store = await NewLoadedStore(new PlainHost());
        int count = store.WorkspaceFiles.Value.Count;
        Assert.False(await store.MoveWorkspaceFileAsync("README.md", "docs"));
        Assert.Contains("不支持", store.FileOpError.Value);
        Assert.False(await store.MoveWorkspaceFolderAsync("docs", "src"));
        Assert.Contains("不支持", store.FileOpError.Value);
        Assert.Equal(count, store.WorkspaceFiles.Value.Count);
    }

    [Fact]
    public async Task DemoHost_MoveFolder_MovesNestedFilesAndRejectsInvalidTargets()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        string ws = host.DefaultWorkspace;
        Assert.True((await host.CreateWorkspaceFolderAsync(ws, "notes/sub", CancellationToken.None)).Ok);
        Assert.True((await host.CreateWorkspaceFileAsync(ws, "notes/sub/a.txt", "alpha", CancellationToken.None)).Ok);
        Assert.True((await host.CreateWorkspaceFileAsync(ws, "notes/b.txt", "beta", CancellationToken.None)).Ok);

        var moved = await host.MoveWorkspaceFolderAsync(ws, "notes", "docs", CancellationToken.None);
        Assert.True(moved.Ok, moved.Error);
        Assert.Equal("docs/notes", moved.RelativePath);
        Assert.Equal("notes", moved.OldRelativePath);
        Assert.Equal("alpha", (await host.ReadWorkspaceFileAsync(ws, "docs/notes/sub/a.txt", CancellationToken.None)).Text);
        Assert.Equal("beta", (await host.ReadWorkspaceFileAsync(ws, "docs/notes/b.txt", CancellationToken.None)).Text);
        Assert.NotEqual(string.Empty, (await host.ReadWorkspaceFileAsync(ws, "notes/sub/a.txt", CancellationToken.None)).Error);

        // 目标冲突 / 自身后代 / 忽略目录 / 不存在 / 非目录
        Assert.True((await host.CreateWorkspaceFolderAsync(ws, "docs/src", CancellationToken.None)).Ok);
        Assert.Contains("已存在", (await host.MoveWorkspaceFolderAsync(ws, "src", "docs", CancellationToken.None)).Error);
        Assert.Contains("自身", (await host.MoveWorkspaceFolderAsync(ws, "docs", "docs", CancellationToken.None)).Error);
        Assert.Contains("自身", (await host.MoveWorkspaceFolderAsync(ws, "docs", "docs/notes", CancellationToken.None)).Error);
        Assert.Contains("忽略", (await host.MoveWorkspaceFolderAsync(ws, "src", "bin", CancellationToken.None)).Error);
        Assert.Contains("不存在", (await host.MoveWorkspaceFolderAsync(ws, "src", "missing", CancellationToken.None)).Error);
        Assert.Contains("只能移动文件夹", (await host.MoveWorkspaceFolderAsync(ws, "README.md", "docs", CancellationToken.None)).Error);
        Assert.Equal("beta", (await host.ReadWorkspaceFileAsync(ws, "docs/notes/b.txt", CancellationToken.None)).Text);

        var back = await host.MoveWorkspaceFolderAsync(ws, "docs/notes", "", CancellationToken.None);
        Assert.True(back.Ok, back.Error);
        Assert.Equal("notes", back.RelativePath);
        Assert.Equal("alpha", (await host.ReadWorkspaceFileAsync(ws, "notes/sub/a.txt", CancellationToken.None)).Text);
    }

    [Fact]
    public async Task DesktopHost_MoveFolderOnDisk_MovesNestedFilesAndRejectsUnsafeTargets()
    {
        string root = Path.Combine(Path.GetTempPath(), "awadock-move-" + Guid.NewGuid().ToString("N"));
        string docs = Path.Combine(root, "docs");
        string nested = Path.Combine(docs, "nested");
        string archive = Path.Combine(root, "archive");
        string src = Path.Combine(root, "src");
        try
        {
            Directory.CreateDirectory(nested);
            File.WriteAllText(Path.Combine(docs, "a.txt"), "alpha");
            File.WriteAllText(Path.Combine(nested, "b.txt"), "beta");
            Directory.CreateDirectory(archive);
            Directory.CreateDirectory(src);

            var host = new DesktopHostServices();
            var moved = await host.MoveWorkspaceFolderAsync(root, "docs", "archive", CancellationToken.None);
            Assert.True(moved.Ok, moved.Error);
            Assert.Equal("archive/docs", moved.RelativePath);
            Assert.Equal("docs", moved.OldRelativePath);
            Assert.False(Directory.Exists(docs));
            Assert.Equal("alpha", File.ReadAllText(Path.Combine(archive, "docs", "a.txt")));
            Assert.Equal("beta", File.ReadAllText(Path.Combine(archive, "docs", "nested", "b.txt")));

            // 目标冲突：源目录与源文件保持完整，不产生半移动
            Directory.CreateDirectory(docs);
            File.WriteAllText(Path.Combine(docs, "keep.txt"), "keep");
            var conflict = await host.MoveWorkspaceFolderAsync(root, "docs", "archive", CancellationToken.None);
            Assert.False(conflict.Ok);
            Assert.Contains("已存在", conflict.Error);
            Assert.True(File.Exists(Path.Combine(docs, "keep.txt")));
            Assert.Equal("keep", File.ReadAllText(Path.Combine(docs, "keep.txt")));
            Assert.True(Directory.Exists(Path.Combine(archive, "docs")));

            // 自身 / 后代 / 忽略目录 / 保留名 / 非法字符 / 越界 / 不存在源或目标
            Assert.Contains("自身", (await host.MoveWorkspaceFolderAsync(root, "archive", "archive", CancellationToken.None)).Error);
            Assert.Contains("自身", (await host.MoveWorkspaceFolderAsync(root, "archive", "archive/docs", CancellationToken.None)).Error);
            Assert.Contains("忽略", (await host.MoveWorkspaceFolderAsync(root, "docs", "bin", CancellationToken.None)).Error);
            Assert.Contains("保留名称", (await host.MoveWorkspaceFolderAsync(root, "docs", "CON", CancellationToken.None)).Error);
            Assert.Contains("非法字符", (await host.MoveWorkspaceFolderAsync(root, "docs", "bad:name", CancellationToken.None)).Error);
            Assert.NotEqual(string.Empty, (await host.MoveWorkspaceFolderAsync(root, "docs", "../outside", CancellationToken.None)).Error);
            Assert.NotEqual(string.Empty, (await host.MoveWorkspaceFolderAsync(root, "../outside", "archive", CancellationToken.None)).Error);
            Assert.Contains("只能移动文件夹", (await host.MoveWorkspaceFolderAsync(root, "archive/docs/a.txt", "src", CancellationToken.None)).Error);
            Assert.Contains("不存在", (await host.MoveWorkspaceFolderAsync(root, "missing", "src", CancellationToken.None)).Error);
            Assert.Contains("不存在", (await host.MoveWorkspaceFolderAsync(root, "docs", "missing-dir", CancellationToken.None)).Error);
            Assert.True(File.Exists(Path.Combine(docs, "keep.txt")));

            // 含只读文件的目录：移动成功，只读属性保留
            string ro = Path.Combine(root, "ro");
            Directory.CreateDirectory(ro);
            string roFile = Path.Combine(ro, "readonly.txt");
            File.WriteAllText(roFile, "ro");
            File.SetAttributes(roFile, File.GetAttributes(roFile) | FileAttributes.ReadOnly);
            var roMoved = await host.MoveWorkspaceFolderAsync(root, "ro", "src", CancellationToken.None);
            Assert.True(roMoved.Ok, roMoved.Error);
            Assert.Equal("src/ro", roMoved.RelativePath);
            Assert.True((File.GetAttributes(Path.Combine(src, "ro", "readonly.txt")) & FileAttributes.ReadOnly) != 0);
            File.SetAttributes(Path.Combine(src, "ro", "readonly.txt"), FileAttributes.Normal);

            // 重解析点 / 符号链接拒绝：包括源目录本身与源目录内部链接
            string target = Path.Combine(root, "target");
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(target, "secret.txt"), "secret");
            string link = Path.Combine(root, "link");
            bool linked = TryCreateJunction(link, target);
            if (linked)
            {
                var linkMove = await host.MoveWorkspaceFolderAsync(root, "link", "archive", CancellationToken.None);
                Assert.False(linkMove.Ok);
                Assert.Contains("重解析点", linkMove.Error);
                Assert.True(File.Exists(Path.Combine(target, "secret.txt")));
                Directory.Delete(link, false);

                string withLink = Path.Combine(root, "withlink");
                Directory.CreateDirectory(withLink);
                string inner = Path.Combine(withLink, "inner");
                Assert.True(TryCreateJunction(inner, target));
                var innerMove = await host.MoveWorkspaceFolderAsync(root, "withlink", "archive", CancellationToken.None);
                Assert.False(innerMove.Ok);
                Assert.Contains("重解析点", innerMove.Error);
                Assert.True(Directory.Exists(withLink));
                Assert.True(File.Exists(Path.Combine(target, "secret.txt")));
                Directory.Delete(inner, false);
            }

            // 移动回根目录
            Directory.Delete(docs, true);
            var back = await host.MoveWorkspaceFolderAsync(root, "archive/docs", "", CancellationToken.None);
            Assert.True(back.Ok, back.Error);
            Assert.Equal("docs", back.RelativePath);
            Assert.True(File.Exists(Path.Combine(root, "docs", "a.txt")));
            Assert.False(Directory.Exists(Path.Combine(archive, "docs")));
        }
        finally
        {
            TryDeleteTree(root);
        }
    }

    static bool TryCreateJunction(string link, string target)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var psi = new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                using var process = Process.Start(psi);
                if (process is null) return false;
                process.WaitForExit(5000);
                return process.ExitCode == 0 && Directory.Exists(link);
            }
            Directory.CreateSymbolicLink(link, target);
            return Directory.Exists(link);
        }
        catch
        {
            return false;
        }
    }

    static void TryDeleteTree(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            foreach (string dir in Directory.GetDirectories(root, "*", SearchOption.AllDirectories))
            {
                try
                {
                    if (WorkspaceOperations.IsReparsePoint(dir))
                    {
                        Directory.Delete(dir, false);
                        continue;
                    }
                    File.SetAttributes(dir, FileAttributes.Normal);
                }
                catch
                {
                }
            }
            foreach (string file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
            {
                try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
            }
            Directory.Delete(root, true);
        }
        catch
        {
        }
    }
}

static class AppStoreMoveTestExtensions
{
    public static Task DisposeAsyncSafe(this AppStore store)
    {
        store.Dispose();
        return Task.CompletedTask;
    }
}
