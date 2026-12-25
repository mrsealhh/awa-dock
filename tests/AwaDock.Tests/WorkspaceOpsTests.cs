using System;
using System.Collections.Generic;
using System.Diagnostics;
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

public sealed class WorkspaceOpsTests
{
    sealed class PlainOpsHost : IHostServices
    {
        readonly DemoHostServices _inner = new("Headless", @"C:\demo-workspace");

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
            _inner.SetAcpConfigOptionAsync(backendId, workspace, sessionId, configId, value, ct);
        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) => _inner.ListWorkspaceFilesAsync(workspace, ct);
        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) => _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);
    }

    sealed class GatedOpsHost : IHostServices, IWorkspaceOpsHost, IWorkspaceWriteHost
    {
        readonly DemoHostServices _inner = new("Headless", @"C:\demo-workspace");
        public readonly TaskCompletionSource<bool> Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int CheckedWrites;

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
            _inner.SetAcpConfigOptionAsync(backendId, workspace, sessionId, configId, value, ct);
        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) => _inner.ListWorkspaceFilesAsync(workspace, ct);
        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) => _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);

        public Task<WorkspaceFileWriteResult> WriteWorkspaceFileAsync(string workspace, string relativePath, string content, CancellationToken ct) =>
            _inner.WriteWorkspaceFileAsync(workspace, relativePath, content, ct);

        public Task<WorkspaceFileWriteResult> CreateWorkspaceFileAsync(string workspace, string relativePath, string content, CancellationToken ct) =>
            _inner.CreateWorkspaceFileAsync(workspace, relativePath, content, ct);

        public Task<WorkspaceFileOpResult> RenameWorkspaceFileAsync(string workspace, string oldPath, string newPath, CancellationToken ct) =>
            _inner.RenameWorkspaceFileAsync(workspace, oldPath, newPath, ct);

        public Task<WorkspaceFileOpResult> DeleteWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) =>
            _inner.DeleteWorkspaceFileAsync(workspace, relativePath, ct);

        public async Task<WorkspaceCheckedWriteResult> WriteWorkspaceFileWithVersionAsync(
            string workspace,
            string relativePath,
            string content,
            string expectedVersion,
            bool force,
            CancellationToken ct)
        {
            Interlocked.Increment(ref CheckedWrites);
            await Gate.Task.ConfigureAwait(false);
            return await _inner.WriteWorkspaceFileWithVersionAsync(workspace, relativePath, content, expectedVersion, force, ct).ConfigureAwait(false);
        }
    }

    // ---------------------------------------------------------------- helpers

    static (UIRoot Root, AppStore Store, MainView View) Mount(IHostServices? host = null, string[]? args = null)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, host ?? new DemoHostServices("Headless", @"C:\demo-workspace"));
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
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            Thread.Sleep(10);
        Assert.True(condition(), "condition not met within timeout");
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

    static Element TabWith(UIRoot root, string name)
    {
        var tab = ByClass(root, "files-tab").FirstOrDefault(t => TreeText(t).Contains(name, StringComparison.Ordinal));
        Assert.NotNull(tab);
        return tab!;
    }

    static Element TabCloseFor(UIRoot root, string name)
    {
        var tab = TabWith(root, name);
        return Assert.Single(All(tab), e => e.Classes.Contains("files-tab-close"));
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

    static void TypeInto(UIRoot root, Element el, string text)
    {
        var input = Assert.IsType<InputElement>(el);
        Assert.True(input.Focus());
        Frames(root, 2);
        input.SelectAll();
        root.Input.DispatchTextInput(text);
        Frames(root, 3);
    }

    static void TypeDraft(UIRoot root, AppStore store, string text)
    {
        var el = Assert.Single(ByClass(root, "files-editor-input"));
        TypeInto(root, el, text);
        Assert.Equal(text, store.EditDraft.Value);
    }

    static Task<WorkspaceFileWriteResult> PlainWrite(DemoHostServices host, string ws, string path, string content) =>
        host.WriteWorkspaceFileAsync(ws, path, content, CancellationToken.None);

    static async Task WaitErrorContains(AppStore store, UIRoot root, string part)
    {
        var sw = Stopwatch.StartNew();
        while (!store.FileOpError.Value.Contains(part, StringComparison.Ordinal) && sw.ElapsedMilliseconds < 3000)
        {
            Thread.Sleep(10);
            Frames(root, 2);
        }
        Assert.Contains(part, store.FileOpError.Value);
        Frames(root, 2);
    }

    // ---------------------------------------------------------------- host / core integration

    [Fact]
    public async Task DemoHost_Create_Rename_Delete_And_CheckedWrite_Conflicts()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        string ws = host.DefaultWorkspace;
        CancellationToken ct = CancellationToken.None;

        var created = await host.CreateWorkspaceFileAsync(ws, "notes/draft.md", "hello", ct);
        Assert.True(created.Ok);
        Assert.Equal("notes/draft.md", created.RelativePath);
        Assert.Equal(5, created.SizeBytes);
        Assert.Equal(WorkspaceFiles.ComputeContentVersion("hello"), created.ContentVersion);
        var list = await host.ListWorkspaceFilesAsync(ws, ct);
        Assert.Contains(list, f => f.RelativePath == "notes/draft.md" && f.Language == "Markdown" && f.SizeBytes == 5);
        Assert.Equal("hello", (await host.ReadWorkspaceFileAsync(ws, "notes/draft.md", ct)).Text);

        // 重复新建被拒绝
        var duplicate = await host.CreateWorkspaceFileAsync(ws, "notes/draft.md", "other", ct);
        Assert.False(duplicate.Ok);
        Assert.Contains("已存在", duplicate.Error);
        Assert.Equal("hello", (await host.ReadWorkspaceFileAsync(ws, "notes/draft.md", ct)).Text);

        // 非法路径 / 忽略目录 / 保留名 / 非法字符
        foreach (string bad in new[] { "../escape.md", "bin/tool.cs", "CON.txt", "bad:name.txt" })
        {
            var rejected = await host.CreateWorkspaceFileAsync(ws, bad, "x", ct);
            Assert.False(rejected.Ok);
            Assert.NotEqual(string.Empty, rejected.Error);
        }

        // 新建大小上限校验
        var oversize = await host.CreateWorkspaceFileAsync(ws, "big.txt", new string('a', WorkspaceFiles.MaxEditableBytes + 1), ct);
        Assert.False(oversize.Ok);
        Assert.Contains("1 MB", oversize.Error);

        // 二进制文件拒绝文本编辑
        var binary = await host.WriteWorkspaceFileWithVersionAsync(ws, "assets/demo.bin", "text", string.Empty, force: true, ct);
        Assert.False(binary.Ok);
        Assert.Contains("二进制", binary.Error);

        // 版本一致的保存成功
        var ok = await host.WriteWorkspaceFileWithVersionAsync(ws, "notes/draft.md", "hello v2", created.ContentVersion, force: false, ct);
        Assert.True(ok.Ok);
        Assert.Equal(WorkspaceFiles.ComputeContentVersion("hello v2"), ok.ContentVersion);
        Assert.Equal("hello v2", (await host.ReadWorkspaceFileAsync(ws, "notes/draft.md", ct)).Text);

        // 过期版本 -> 冲突，携带磁盘最新内容，磁盘不被修改
        var stale = await host.WriteWorkspaceFileWithVersionAsync(ws, "notes/draft.md", "local draft", created.ContentVersion, force: false, ct);
        Assert.True(stale.Conflict);
        Assert.False(stale.Ok);
        Assert.Equal("notes/draft.md", stale.RelativePath);
        Assert.Equal("hello v2", stale.DiskContent);
        Assert.Equal(WorkspaceFiles.ComputeContentVersion("hello v2"), stale.DiskContentVersion);
        Assert.True(stale.DiskExists);
        Assert.Contains("修改", stale.Error);
        Assert.Equal("hello v2", (await host.ReadWorkspaceFileAsync(ws, "notes/draft.md", ct)).Text);

        // 强制覆盖忽略版本
        var forced = await host.WriteWorkspaceFileWithVersionAsync(ws, "notes/draft.md", "forced", created.ContentVersion, force: true, ct);
        Assert.True(forced.Ok);
        Assert.Equal("forced", (await host.ReadWorkspaceFileAsync(ws, "notes/draft.md", ct)).Text);

        // 磁盘文件被删除 -> 冲突且 DiskExists=false；强制覆盖可重新创建
        var deleted = await host.DeleteWorkspaceFileAsync(ws, "notes/draft.md", ct);
        Assert.True(deleted.Ok);
        Assert.Equal("notes/draft.md", deleted.RelativePath);
        var missing = await host.WriteWorkspaceFileWithVersionAsync(ws, "notes/draft.md", "recreate", forced.ContentVersion, force: false, ct);
        Assert.True(missing.Conflict);
        Assert.False(missing.DiskExists);
        Assert.Equal(string.Empty, missing.DiskContent);
        Assert.Contains("移除", missing.Error);
        var recreated = await host.WriteWorkspaceFileWithVersionAsync(ws, "notes/draft.md", "recreate", forced.ContentVersion, force: true, ct);
        Assert.True(recreated.Ok);
        Assert.Equal("recreate", (await host.ReadWorkspaceFileAsync(ws, "notes/draft.md", ct)).Text);

        // 重命名：列表 / 内容跟随新路径，旧路径消失
        var renamed = await host.RenameWorkspaceFileAsync(ws, "notes/draft.md", "notes/renamed.md", ct);
        Assert.True(renamed.Ok);
        Assert.Equal("notes/renamed.md", renamed.RelativePath);
        Assert.Equal("notes/draft.md", renamed.OldRelativePath);
        list = await host.ListWorkspaceFilesAsync(ws, ct);
        Assert.DoesNotContain(list, f => f.RelativePath == "notes/draft.md");
        Assert.Contains(list, f => f.RelativePath == "notes/renamed.md");
        Assert.Equal("recreate", (await host.ReadWorkspaceFileAsync(ws, "notes/renamed.md", ct)).Text);
        Assert.Contains("未找到", (await host.ReadWorkspaceFileAsync(ws, "notes/draft.md", ct)).Error);

        // 目标已存在时拒绝覆盖
        var overwrite = await host.RenameWorkspaceFileAsync(ws, "notes/renamed.md", "README.md", ct);
        Assert.False(overwrite.Ok);
        Assert.Contains("已存在", overwrite.Error);
        Assert.Equal("recreate", (await host.ReadWorkspaceFileAsync(ws, "notes/renamed.md", ct)).Text);

        // 非法重命名不改变文件
        foreach (string bad in new[] { "../x.md", "bin/x.cs", "CON.txt", "notes/renamed.md" })
        {
            var rejected = await host.RenameWorkspaceFileAsync(ws, "notes/renamed.md", bad, ct);
            Assert.False(rejected.Ok);
        }
        Assert.Equal("recreate", (await host.ReadWorkspaceFileAsync(ws, "notes/renamed.md", ct)).Text);

        // 重命名内置演示文件：旧路径消失，新路径可读且保留原内容
        var baseRename = await host.RenameWorkspaceFileAsync(ws, "README.md", "docs/handbook.md", ct);
        Assert.True(baseRename.Ok);
        list = await host.ListWorkspaceFilesAsync(ws, ct);
        Assert.DoesNotContain(list, f => f.RelativePath == "README.md");
        Assert.Contains(list, f => f.RelativePath == "docs/handbook.md");
        Assert.Contains("AwaDock 演示工作区", (await host.ReadWorkspaceFileAsync(ws, "docs/handbook.md", ct)).Text);
        Assert.Contains("未找到", (await host.ReadWorkspaceFileAsync(ws, "README.md", ct)).Error);

        // 已移除的内置路径可重新新建
        var recreateBase = await host.CreateWorkspaceFileAsync(ws, "README.md", "fresh readme", ct);
        Assert.True(recreateBase.Ok);
        list = await host.ListWorkspaceFilesAsync(ws, ct);
        Assert.Contains(list, f => f.RelativePath == "README.md" && f.SizeBytes == 12);
        Assert.Equal("fresh readme", (await host.ReadWorkspaceFileAsync(ws, "README.md", ct)).Text);

        // 删除内置文件
        var delBase = await host.DeleteWorkspaceFileAsync(ws, "docs/design.md", ct);
        Assert.True(delBase.Ok);
        list = await host.ListWorkspaceFilesAsync(ws, ct);
        Assert.DoesNotContain(list, f => f.RelativePath == "docs/design.md");
        Assert.Contains("未找到", (await host.ReadWorkspaceFileAsync(ws, "docs/design.md", ct)).Error);
        var delAgain = await host.DeleteWorkspaceFileAsync(ws, "docs/design.md", ct);
        Assert.False(delAgain.Ok);
        Assert.Contains("不存在", delAgain.Error);

        // 删除新建文件
        var delExtra = await host.DeleteWorkspaceFileAsync(ws, "notes/renamed.md", ct);
        Assert.True(delExtra.Ok);
        list = await host.ListWorkspaceFilesAsync(ws, ct);
        Assert.DoesNotContain(list, f => f.RelativePath == "notes/renamed.md");

        // 删除非法路径
        Assert.False((await host.DeleteWorkspaceFileAsync(ws, "bin/x.cs", ct)).Ok);
        Assert.False((await host.DeleteWorkspaceFileAsync(ws, "../x.md", ct)).Ok);
        Assert.False((await host.DeleteWorkspaceFileAsync(ws, string.Empty, ct)).Ok);

        // 普通写入（旧接口）在已移除的内置路径上也能重新创建并出现在列表
        await host.RenameWorkspaceFileAsync(ws, "README.md", "README-2.md", ct);
        Assert.DoesNotContain(await host.ListWorkspaceFilesAsync(ws, ct), f => f.RelativePath == "README.md");
        var plain = await PlainWrite(host, ws, "README.md", "plain readme");
        Assert.True(plain.Ok);
        list = await host.ListWorkspaceFilesAsync(ws, ct);
        Assert.Contains(list, f => f.RelativePath == "README.md" && f.SizeBytes == 12);
        Assert.Equal("plain readme", (await host.ReadWorkspaceFileAsync(ws, "README.md", ct)).Text);
    }

    [Fact]
    public async Task DemoHost_ConcurrentCheckedWrites_OneWinsAndOtherConflicts()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        string ws = host.DefaultWorkspace;
        var readme = await host.ReadWorkspaceFileAsync(ws, "README.md", CancellationToken.None);
        string baseVersion = WorkspaceFiles.ComputeContentVersion(readme.Text);

        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(i => Task.Run(() =>
            host.WriteWorkspaceFileWithVersionAsync(ws, "README.md", "draft-" + i, baseVersion, force: false, CancellationToken.None))));

        Assert.Single(results, r => r.Ok);
        Assert.Single(results, r => r.Conflict);
        string winner = results.Single(r => r.Ok).ContentVersion == WorkspaceFiles.ComputeContentVersion("draft-0") ? "draft-0" : "draft-1";
        Assert.Equal(winner, results.Single(r => r.Conflict).DiskContent);
        Assert.Equal(winner, (await host.ReadWorkspaceFileAsync(ws, "README.md", CancellationToken.None)).Text);
    }

    // ---------------------------------------------------------------- UI: create / rename / delete

    [Fact]
    public async Task CreateFile_OpensEditableTab_AppearsInList_AndSavePersists()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        var (root, store, _) = Mount(host, ["--tool", "files"]);
        Assert.True(store.SupportsWorkspaceOps);
        Assert.NotEmpty(ByClass(root, "files-new-btn"));
        Assert.NotEmpty(ByClass(root, "files-rename-btn"));
        Assert.NotEmpty(ByClass(root, "files-delete-btn"));
        Assert.Empty(store.OpenFileTabs.Value);

        Assert.True(Click(root, One(root, "files-new-btn")));
        Frames(root, 2);
        Assert.Single(ByClass(root, "files-op-form"));
        Assert.Contains("新建文件", TreeText(One(root, "files-op-form")));
        TypeInto(root, One(root, "files-op-input"), "notes/idea.md");

        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitUntil(() => store.SelectedFilePath.Value == "notes/idea.md"
            && store.SelectedFileContent.Value is not null
            && !store.FileContentLoading.Value
            && store.IsEditing.Value
            && !store.FileOpBusy.Value);
        Frames(root, 3);

        Assert.Empty(ByClass(root, "files-op-form"));
        Assert.Contains(store.WorkspaceFiles.Value, f => f.RelativePath == "notes/idea.md" && f.Language == "Markdown" && f.SizeBytes == 0);
        Assert.Contains("已新建 notes/idea.md", store.Toast.Value);
        var tab = Assert.Single(store.OpenFileTabs.Value);
        Assert.Equal("notes/idea.md", tab.RelativePath);
        Assert.True(tab.IsEditing);
        Assert.False(tab.IsDirty);
        Assert.True(store.IsEditing.Value);
        Assert.Equal(string.Empty, store.EditDraft.Value);
        Assert.Single(ByClass(root, "files-editor-input"));
        var tabEl = Assert.Single(ByClass(root, "files-tab"));
        Assert.Contains("is-active", tabEl.Classes);
        Assert.Contains("idea.md", TreeText(tabEl));

        // 输入草稿后出现未保存脏点
        TypeDraft(root, store, "hello world");
        Assert.True(store.IsDirty.Value);
        Frames(root, 2);
        Assert.Single(ByClass(root, "files-tab-dot"));
        Assert.Contains("未保存修改", TreeText(root));
        Assert.Contains("is-dirty", One(root, "files-tab").Classes);

        // 保存（带版本校验）
        Assert.True(Click(root, ByClass(root, "files-save-btn").Single()));
        WaitUntil(() => !store.IsSaving.Value && !store.IsDirty.Value && store.SelectedFileContent.Value?.Text == "hello world");
        Frames(root, 3);
        Assert.True(store.IsEditing.Value);
        Assert.Equal("hello world", store.SelectedFileContent.Value!.Text);
        Assert.Equal(11, store.SelectedFileContent.Value.SizeBytes);
        Assert.Equal(11, store.WorkspaceFiles.Value.Single(f => f.RelativePath == "notes/idea.md").SizeBytes);
        Assert.Empty(ByClass(root, "files-tab-dot"));
        Assert.Contains("已保存", TreeText(root));
        Assert.Equal("hello world", (await host.ReadWorkspaceFileAsync(host.DefaultWorkspace, "notes/idea.md", CancellationToken.None)).Text);
    }

    [Fact]
    public void CreateFile_ValidationErrors_KeepFormOpen_ShowBanner_AndCancelClosesForm()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        var (root, store, _) = Mount(host, ["--tool", "files"]);

        Assert.True(Click(root, One(root, "files-new-btn")));
        Frames(root, 2);
        TypeInto(root, One(root, "files-op-input"), "README.md");
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitErrorContains(store, root, "已存在");
        Assert.Single(ByClass(root, "files-op-form"));
        Assert.NotEmpty(ByClass(root, "files-op-error"));
        Assert.Contains("已存在", TreeText(One(root, "files-op-error")));
        Assert.Equal("warn", store.ToastKind.Value);

        TypeInto(root, One(root, "files-op-input"), "notes/../escape.md");
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitErrorContains(store, root, "无效");

        TypeInto(root, One(root, "files-op-input"), "bin/tool.cs");
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitErrorContains(store, root, "忽略");

        TypeInto(root, One(root, "files-op-input"), "NUL.txt");
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitErrorContains(store, root, "保留名称");

        TypeInto(root, One(root, "files-op-input"), "bad:name.txt");
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitErrorContains(store, root, "非法字符");

        Assert.Empty(store.OpenFileTabs.Value);
        Assert.Equal(6, store.WorkspaceFiles.Value.Count);
        Assert.Single(ByClass(root, "files-op-form"));

        Assert.True(Click(root, One(root, "files-op-cancel")));
        Frames(root, 2);
        Assert.Empty(ByClass(root, "files-op-form"));
        Assert.Equal(string.Empty, store.FileOpError.Value);
        Assert.Empty(ByClass(root, "files-op-error"));
    }

    [Fact]
    public async Task Rename_UpdatesListAndTab_PreservesDraft_AndRefusesOverwrite()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        string ws = host.DefaultWorkspace;
        var (root, store, _) = Mount(host, ["--tool", "files"]);
        OpenFile(root, store, "README.md");
        BeginEditViaUi(root, store);
        TypeDraft(root, store, "# renamed draft");

        Assert.True(Click(root, One(root, "files-rename-btn")));
        Frames(root, 2);
        Assert.Single(ByClass(root, "files-op-form"));
        Assert.Contains("README.md", TreeText(One(root, "files-op-form")));
        TypeInto(root, One(root, "files-op-input"), "docs/guide.md");
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitUntil(() => store.SelectedFilePath.Value == "docs/guide.md" && !store.FileOpBusy.Value);
        Frames(root, 3);

        Assert.Empty(ByClass(root, "files-op-form"));
        Assert.Contains(store.WorkspaceFiles.Value, f => f.RelativePath == "docs/guide.md" && f.Language == "Markdown");
        Assert.DoesNotContain(store.WorkspaceFiles.Value, f => f.RelativePath == "README.md");
        Assert.Equal("docs/guide.md", Assert.Single(store.OpenFileTabs.Value).RelativePath);
        Assert.True(store.IsEditing.Value);
        Assert.True(store.IsDirty.Value);
        Assert.Equal("# renamed draft", store.EditDraft.Value);
        Assert.Contains("已重命名为 docs/guide.md", store.Toast.Value);
        Assert.Contains("未找到", (await host.ReadWorkspaceFileAsync(ws, "README.md", CancellationToken.None)).Error);
        Assert.Contains("AwaDock 演示工作区", (await host.ReadWorkspaceFileAsync(ws, "docs/guide.md", CancellationToken.None)).Text);

        // 新路径保存：版本校验基于重命名后的文件内容
        store.UpdateDraft("# renamed draft v2");
        Frames(root, 2);
        Assert.True(await store.SaveEditAsync());
        Frames(root, 2);
        Assert.False(store.IsDirty.Value);
        Assert.Equal("# renamed draft v2", (await host.ReadWorkspaceFileAsync(ws, "docs/guide.md", CancellationToken.None)).Text);
        Assert.Contains("已保存 docs/guide.md", store.Toast.Value);

        // 重命名到已存在目标：拒绝覆盖，表单保留并显示错误
        Assert.True(Click(root, One(root, "files-rename-btn")));
        Frames(root, 2);
        TypeInto(root, One(root, "files-op-input"), "src/Auth/TokenGuard.cs");
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitErrorContains(store, root, "已存在");
        Assert.Single(ByClass(root, "files-op-form"));
        Assert.NotEmpty(ByClass(root, "files-op-error"));
        Assert.Equal("docs/guide.md", store.SelectedFilePath.Value);
        Assert.Equal("docs/guide.md", Assert.Single(store.OpenFileTabs.Value).RelativePath);
        Assert.Contains(store.WorkspaceFiles.Value, f => f.RelativePath == "src/Auth/TokenGuard.cs");
        Assert.Contains(store.WorkspaceFiles.Value, f => f.RelativePath == "docs/guide.md");

        // 相同路径 / 穿越 / 忽略目录 / 保留名
        TypeInto(root, One(root, "files-op-input"), "docs/guide.md");
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitErrorContains(store, root, "相同");

        TypeInto(root, One(root, "files-op-input"), "../escape.md");
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitErrorContains(store, root, "无效");

        TypeInto(root, One(root, "files-op-input"), "bin/moved.md");
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitErrorContains(store, root, "忽略");

        TypeInto(root, One(root, "files-op-input"), "docs/COM1.txt");
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitErrorContains(store, root, "保留名称");

        Assert.True(Click(root, One(root, "files-op-cancel")));
        Frames(root, 2);
        Assert.Empty(ByClass(root, "files-op-form"));
        Assert.Equal(string.Empty, store.FileOpError.Value);
        Assert.Equal("# renamed draft v2", (await host.ReadWorkspaceFileAsync(ws, "docs/guide.md", CancellationToken.None)).Text);
    }

    [Fact]
    public async Task Delete_InlineConfirm_ClosesTabsAndClearsPreview()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        string ws = host.DefaultWorkspace;
        var (root, store, _) = Mount(host, ["--tool", "files"]);
        OpenFile(root, store, "README.md");
        OpenFile(root, store, "src/Auth/TokenGuard.cs");
        Assert.Equal(2, store.OpenFileTabs.Value.Count);

        // 选中 README 标签
        Assert.True(Click(root, TabWith(root, "README.md")));
        Frames(root, 2);
        Assert.Equal("README.md", store.SelectedFilePath.Value);

        // 打开删除确认，取消不删除
        Assert.True(Click(root, One(root, "files-delete-btn")));
        Frames(root, 2);
        Assert.Single(ByClass(root, "files-op-delete"));
        Assert.Contains("README.md", TreeText(One(root, "files-op-form")));
        Assert.True(Click(root, One(root, "files-op-cancel")));
        Frames(root, 2);
        Assert.Empty(ByClass(root, "files-op-delete"));
        Assert.Contains(store.WorkspaceFiles.Value, f => f.RelativePath == "README.md");

        // 确认删除：列表移除、标签关闭、相邻标签激活
        Assert.True(Click(root, One(root, "files-delete-btn")));
        Frames(root, 2);
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitUntil(() => !store.WorkspaceFiles.Value.Any(f => f.RelativePath == "README.md") && !store.FileOpBusy.Value);
        Frames(root, 3);
        Assert.DoesNotContain(store.WorkspaceFiles.Value, f => f.RelativePath == "README.md");
        Assert.Equal("src/Auth/TokenGuard.cs", store.SelectedFilePath.Value);
        var remaining = Assert.Single(store.OpenFileTabs.Value);
        Assert.Equal("src/Auth/TokenGuard.cs", remaining.RelativePath);
        Assert.False(store.IsEditing.Value);
        Assert.Contains("class TokenGuard", store.SelectedFileContent.Value!.Text);
        Assert.Contains("已删除 README.md", store.Toast.Value);
        Assert.DoesNotContain(await host.ListWorkspaceFilesAsync(ws, CancellationToken.None), f => f.RelativePath == "README.md");

        // 删除当前唯一标签：清空预览
        Assert.True(Click(root, One(root, "files-delete-btn")));
        Frames(root, 2);
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitUntil(() => store.OpenFileTabs.Value.Count == 0 && !store.FileOpBusy.Value);
        Frames(root, 3);
        Assert.Equal(string.Empty, store.SelectedFilePath.Value);
        Assert.Null(store.SelectedFileContent.Value);
        Assert.Empty(ByClass(root, "files-tab"));
        Assert.Contains("选择一个文件预览", TreeText(root));
        Assert.DoesNotContain(await host.ListWorkspaceFilesAsync(ws, CancellationToken.None), f => f.RelativePath == "src/Auth/TokenGuard.cs");
    }

    // ---------------------------------------------------------------- UI: multi-tab

    [Fact]
    public void MultiTab_SwitchingKeepsIndependentDrafts_AndDirtyClosePrompts()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        var (root, store, _) = Mount(host, ["--tool", "files"]);
        OpenFile(root, store, "README.md");
        OpenFile(root, store, "src/Auth/TokenGuard.cs");
        Assert.Equal(2, store.OpenFileTabs.Value.Count);
        Assert.Equal("src/Auth/TokenGuard.cs", store.SelectedFilePath.Value);
        Assert.Empty(ByClass(root, "files-tab-dot"));

        // 点击标签条切回 README 并进入编辑
        Assert.True(Click(root, TabWith(root, "README.md")));
        Frames(root, 2);
        Assert.Equal("README.md", store.SelectedFilePath.Value);
        BeginEditViaUi(root, store);
        TypeDraft(root, store, "# readme draft");
        Assert.True(store.IsDirty.Value);
        Frames(root, 2);
        Assert.Contains("is-dirty", TabWith(root, "README.md").Classes);
        Assert.Single(All(TabWith(root, "README.md")), e => e.Classes.Contains("files-tab-dot"));

        // 切到另一标签：不弹放弃确认，草稿保留在后台标签
        Assert.True(Click(root, TabWith(root, "TokenGuard.cs")));
        Frames(root, 3);
        Assert.Equal("src/Auth/TokenGuard.cs", store.SelectedFilePath.Value);
        Assert.False(store.IsEditing.Value);
        Assert.False(store.IsDirty.Value);
        Assert.Equal(string.Empty, store.EditDraft.Value);
        Assert.Equal(string.Empty, store.PendingFilePath.Value);
        Assert.Empty(ByClass(root, "files-confirm"));
        Assert.Contains("class TokenGuard", store.SelectedFileContent.Value!.Text);
        var readmeTab = TabWith(root, "README.md");
        Assert.Contains("is-dirty", readmeTab.Classes);
        Assert.Contains(All(readmeTab), e => e.Classes.Contains("files-tab-dot"));
        Assert.Single(ByClass(root, "files-tab-dot"));

        // 在第二个标签也编辑并保留独立草稿
        store.BeginEdit();
        Assert.True(store.IsEditing.Value);
        store.UpdateDraft("class TokenGuard { /* draft */ }");
        Frames(root, 2);
        Assert.True(store.IsDirty.Value);

        Assert.True(Click(root, TabWith(root, "README.md")));
        Frames(root, 2);
        Assert.True(store.IsEditing.Value);
        Assert.True(store.IsDirty.Value);
        Assert.Equal("# readme draft", store.EditDraft.Value);
        Assert.Contains("AwaDock 演示工作区", store.SelectedFileContent.Value!.Text);

        Assert.True(Click(root, TabWith(root, "TokenGuard.cs")));
        Frames(root, 2);
        Assert.True(store.IsEditing.Value);
        Assert.Equal("class TokenGuard { /* draft */ }", store.EditDraft.Value);
        Assert.True(store.OpenFileTabs.Value.Single(t => t.RelativePath == "README.md").IsDirty);
        Assert.True(store.OpenFileTabs.Value.Single(t => t.RelativePath == "src/Auth/TokenGuard.cs").IsDirty);
        Assert.Equal(2, ByClass(root, "files-tab-dot").Count);

        // 关闭非活动的脏标签：弹出内联确认，不切换活动标签，也不关闭标签
        Assert.True(Click(root, TabCloseFor(root, "README.md")));
        Frames(root, 2);
        Assert.Equal(store.OpenFileTabs.Value.Single(t => t.RelativePath == "README.md").Id, store.PendingCloseTabId.Value);
        Assert.Equal("src/Auth/TokenGuard.cs", store.SelectedFilePath.Value);
        Assert.Single(ByClass(root, "files-tab-close-confirm"));
        Assert.Contains("README.md", TreeText(One(root, "files-tab-close-confirm")));
        Assert.Equal(2, store.OpenFileTabs.Value.Count);

        // 继续编辑：标签与草稿保留
        Assert.True(Click(root, One(root, "files-close-keep")));
        Frames(root, 2);
        Assert.Equal(string.Empty, store.PendingCloseTabId.Value);
        Assert.Equal(2, store.OpenFileTabs.Value.Count);
        Assert.True(store.OpenFileTabs.Value.Single(t => t.RelativePath == "README.md").IsDirty);

        // 放弃并关闭：仅移除 README 标签，活动标签不变
        Assert.True(Click(root, TabCloseFor(root, "README.md")));
        Frames(root, 2);
        Assert.True(Click(root, One(root, "files-close-discard")));
        Frames(root, 2);
        Assert.Single(store.OpenFileTabs.Value);
        Assert.DoesNotContain(store.OpenFileTabs.Value, t => t.RelativePath == "README.md");
        Assert.Equal("src/Auth/TokenGuard.cs", store.SelectedFilePath.Value);
        Assert.Equal("class TokenGuard { /* draft */ }", store.EditDraft.Value);

        // 关闭活动脏标签：确认后清空活动标签与预览
        Assert.True(Click(root, TabCloseFor(root, "TokenGuard.cs")));
        Frames(root, 2);
        Assert.Equal(store.OpenFileTabs.Value.Single().Id, store.PendingCloseTabId.Value);
        Assert.Single(ByClass(root, "files-tab-close-confirm"));
        Assert.True(Click(root, One(root, "files-close-discard")));
        Frames(root, 2);
        Assert.Empty(store.OpenFileTabs.Value);
        Assert.Equal(string.Empty, store.SelectedFilePath.Value);
        Assert.Null(store.SelectedFileContent.Value);
        Assert.False(store.IsEditing.Value);
        Assert.Empty(ByClass(root, "files-tab"));
        Assert.Contains("选择一个文件预览", TreeText(root));

        // 重新打开 README：只看到磁盘内容，旧草稿已丢弃
        OpenFile(root, store, "README.md");
        Assert.Equal("README.md", store.SelectedFilePath.Value);
        Assert.Contains("AwaDock 演示工作区", store.SelectedFileContent.Value!.Text);
        Assert.False(store.IsEditing.Value);

        // 关闭干净的标签不弹确认
        Assert.True(Click(root, TabCloseFor(root, "README.md")));
        Frames(root, 2);
        Assert.Equal(string.Empty, store.PendingCloseTabId.Value);
        Assert.Empty(store.OpenFileTabs.Value);
        Assert.Equal(string.Empty, store.SelectedFilePath.Value);
    }

    // ---------------------------------------------------------------- UI: stale-write conflict

    [Fact]
    public async Task StaleWriteConflict_BannerActions_Reload_Overwrite_Cancel()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        string ws = host.DefaultWorkspace;
        var (root, store, _) = Mount(host, ["--tool", "files"]);
        OpenFile(root, store, "README.md");
        BeginEditViaUi(root, store);
        string original = store.SelectedFileContent.Value!.Text;
        string originalVersion = WorkspaceFiles.ComputeContentVersion(original);
        TypeDraft(root, store, "local v1");

        // 外部直接修改磁盘文件（绕过版本校验）
        Assert.True((await host.WriteWorkspaceFileAsync(ws, "README.md", "external v1", CancellationToken.None)).Ok);
        Frames(root, 2);

        // 保存 -> 冲突，不覆盖磁盘
        Assert.True(Click(root, ByClass(root, "files-save-btn").Single()));
        WaitUntil(() => store.FileConflict.Value is not null && !store.IsSaving.Value);
        Frames(root, 3);
        var conflict = store.FileConflict.Value!;
        Assert.Equal("README.md", conflict.RelativePath);
        Assert.Equal("external v1", conflict.DiskContent);
        Assert.Equal(WorkspaceFiles.ComputeContentVersion("external v1"), conflict.DiskContentVersion);
        Assert.True(conflict.DiskExists);
        Assert.Equal(originalVersion, conflict.ExpectedVersion);
        Assert.Contains("修改", conflict.Message);
        Assert.Single(ByClass(root, "files-conflict"));
        Assert.Single(ByClass(root, "files-conflict-reload"));
        Assert.Single(ByClass(root, "files-conflict-overwrite"));
        Assert.Single(ByClass(root, "files-conflict-cancel"));
        Assert.Contains("保存冲突", TreeText(root));
        Assert.True(store.IsEditing.Value);
        Assert.True(store.IsDirty.Value);
        Assert.Equal("local v1", store.EditDraft.Value);
        Assert.Equal(string.Empty, store.SaveError.Value);
        Assert.Equal("external v1", (await host.ReadWorkspaceFileAsync(ws, "README.md", CancellationToken.None)).Text);
        Assert.False(string.IsNullOrEmpty(store.OpenFileTabs.Value.Single().Conflict?.DiskContent));

        // 继续编辑：关闭冲突提示，保留草稿
        Assert.True(Click(root, One(root, "files-conflict-cancel")));
        Frames(root, 2);
        Assert.Null(store.FileConflict.Value);
        Assert.Empty(ByClass(root, "files-conflict"));
        Assert.True(store.IsEditing.Value);
        Assert.True(store.IsDirty.Value);
        Assert.Equal("local v1", store.EditDraft.Value);
        Assert.Null(store.OpenFileTabs.Value.Single().Conflict);

        // 再保存仍然冲突
        Assert.True(Click(root, ByClass(root, "files-save-btn").Single()));
        WaitUntil(() => store.FileConflict.Value is not null && !store.IsSaving.Value);
        Frames(root, 2);
        Assert.Single(ByClass(root, "files-conflict"));

        // 覆盖保存：强制写入本地草稿并清除冲突
        Assert.True(Click(root, One(root, "files-conflict-overwrite")));
        WaitUntil(() => store.FileConflict.Value is null && !store.IsSaving.Value && !store.IsDirty.Value);
        Frames(root, 3);
        Assert.True(store.IsEditing.Value);
        Assert.Equal("local v1", store.SelectedFileContent.Value!.Text);
        Assert.Equal("local v1", (await host.ReadWorkspaceFileAsync(ws, "README.md", CancellationToken.None)).Text);
        Assert.Empty(ByClass(root, "files-conflict"));
        Assert.Contains("已保存 README.md", store.Toast.Value);
        Assert.Equal("ok", store.ToastKind.Value);

        // 重新加载磁盘版本：外部修改 -> 冲突 -> 重新加载丢弃草稿
        TypeDraft(root, store, "local v2");
        Assert.True(store.IsDirty.Value);
        Assert.True(await host.WriteWorkspaceFileAsync(ws, "README.md", "external v2", CancellationToken.None) is { Ok: true });
        Assert.False(await store.SaveEditAsync());
        Frames(root, 2);
        Assert.Equal("external v2", store.FileConflict.Value!.DiskContent);
        Assert.True(Click(root, One(root, "files-conflict-reload")));
        WaitUntil(() => store.FileConflict.Value is null
            && store.SelectedFileContent.Value?.Text == "external v2"
            && !store.FileContentLoading.Value
            && !store.IsSaving.Value);
        Frames(root, 3);
        Assert.False(store.IsEditing.Value);
        Assert.False(store.IsDirty.Value);
        Assert.Equal(string.Empty, store.EditDraft.Value);
        Assert.Equal("external v2", store.SelectedFileContent.Value!.Text);
        Assert.Equal("external v2", (await host.ReadWorkspaceFileAsync(ws, "README.md", CancellationToken.None)).Text);
        Assert.Contains("已重新加载磁盘版本", store.Toast.Value);
        Assert.Empty(ByClass(root, "files-conflict"));
        Assert.False(store.OpenFileTabs.Value.Single().IsEditing);

        // 磁盘文件被删除：冲突提示 DiskExists=false，覆盖保存重新创建
        store.BeginEdit();
        Assert.True(store.IsEditing.Value);
        Frames(root, 2);
        TypeDraft(root, store, "recreated local");
        var del = await host.DeleteWorkspaceFileAsync(ws, "README.md", CancellationToken.None);
        Assert.True(del.Ok);
        Assert.False(await store.SaveEditAsync());
        Frames(root, 2);
        var missing = store.FileConflict.Value!;
        Assert.False(missing.DiskExists);
        Assert.Equal(string.Empty, missing.DiskContent);
        Assert.Contains("移除", missing.Message);
        Assert.Contains("移除", TreeText(One(root, "files-conflict")));
        Assert.True(Click(root, One(root, "files-conflict-overwrite")));
        WaitUntil(() => store.FileConflict.Value is null && !store.IsSaving.Value && !store.IsDirty.Value);
        Frames(root, 3);
        Assert.Equal("recreated local", (await host.ReadWorkspaceFileAsync(ws, "README.md", CancellationToken.None)).Text);
        Assert.Contains(store.WorkspaceFiles.Value, f => f.RelativePath == "README.md" && f.SizeBytes == 15);
    }

    // ---------------------------------------------------------------- unsupported / guards / concurrency

    [Fact]
    public async Task UnsupportedHost_FileOpsShowClearMessage_AndButtonsDisabled()
    {
        var (root, store, _) = Mount(new PlainOpsHost(), ["--tool", "files"]);
        Assert.False(store.SupportsWorkspaceOps);
        Assert.Contains("is-disabled", One(root, "files-new-btn").Classes);
        Assert.Contains("is-disabled", One(root, "files-rename-btn").Classes);
        Assert.Contains("is-disabled", One(root, "files-delete-btn").Classes);

        OpenFile(root, store, "README.md");
        Assert.Contains("is-disabled", One(root, "files-rename-btn").Classes);
        Assert.Contains("is-disabled", One(root, "files-delete-btn").Classes);

        // 点击新建：清晰提示且不打开表单
        Assert.True(Click(root, One(root, "files-new-btn")));
        Frames(root, 2);
        Assert.Contains("不支持", store.FileOpError.Value);
        Assert.Empty(ByClass(root, "files-op-form"));
        Assert.Contains("不支持", TreeText(One(root, "files-op-error")));
        Assert.Equal("warn", store.ToastKind.Value);

        // 点击重命名 / 删除同样提示
        Assert.True(Click(root, One(root, "files-rename-btn")));
        Frames(root, 2);
        Assert.Contains("不支持", store.FileOpError.Value);
        Assert.Empty(ByClass(root, "files-op-form"));
        Assert.True(Click(root, One(root, "files-delete-btn")));
        Frames(root, 2);
        Assert.Contains("不支持", store.FileOpError.Value);
        Assert.Empty(ByClass(root, "files-op-delete"));

        // 直接调用 Store 方法同样被拒绝且不影响当前文件
        Assert.False(await store.CreateWorkspaceFileAsync("notes.md"));
        Assert.Contains("不支持", store.FileOpError.Value);
        Assert.False(await store.RenameWorkspaceFileAsync("README.md", "x.md"));
        Assert.Contains("不支持", store.FileOpError.Value);
        Assert.False(await store.DeleteWorkspaceFileAsync("README.md"));
        Assert.Contains("不支持", store.FileOpError.Value);
        Assert.Equal("README.md", store.SelectedFilePath.Value);
        Assert.Contains("AwaDock 演示工作区", store.SelectedFileContent.Value!.Text);
        Assert.Single(store.OpenFileTabs.Value);
        Assert.Single(store.WorkspaceFiles.Value, f => f.RelativePath == "README.md");
    }

    [Fact]
    public async Task FileOpButtons_DisabledWithoutSelection_EnabledAfterOpen()
    {
        var (root, store, _) = Mount(new DemoHostServices("Headless", @"C:\demo-workspace"), ["--tool", "files"]);
        Assert.Contains("is-disabled", One(root, "files-rename-btn").Classes);
        Assert.Contains("is-disabled", One(root, "files-delete-btn").Classes);
        Assert.DoesNotContain("is-disabled", One(root, "files-new-btn").Classes);

        // 无选中时点击重命名 / 删除不会打开表单或报错
        Assert.True(Click(root, One(root, "files-rename-btn")));
        Frames(root, 2);
        Assert.Empty(ByClass(root, "files-op-form"));
        Assert.Equal(string.Empty, store.FileOpError.Value);

        OpenFile(root, store, "README.md");
        Frames(root, 2);
        Assert.DoesNotContain("is-disabled", One(root, "files-rename-btn").Classes);
        Assert.DoesNotContain("is-disabled", One(root, "files-delete-btn").Classes);

        // 二进制 / 截断 / 超限文件仍不可编辑
        await store.OpenWorkspaceFileAsync("assets/demo.bin");
        WaitUntil(() => store.SelectedFilePath.Value == "assets/demo.bin" && store.SelectedFileContent.Value is not null && !store.FileContentLoading.Value);
        Frames(root, 2);
        Assert.True(store.SelectedFileContent.Value!.IsBinary);
        Assert.Empty(ByClass(root, "files-edit-btn"));
        store.BeginEdit();
        Assert.False(store.IsEditing.Value);
        Assert.Empty(ByClass(root, "files-editor-input"));

        // 新建超限文件与二进制保存均被拒绝
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        var big = await host.CreateWorkspaceFileAsync(host.DefaultWorkspace, "big.txt", new string('a', WorkspaceFiles.MaxEditableBytes + 1), CancellationToken.None);
        Assert.False(big.Ok);
        Assert.Contains("1 MB", big.Error);
        bool ok = await store.CreateWorkspaceFileAsync("huge.txt", new string('a', WorkspaceFiles.MaxEditableBytes + 1));
        Assert.False(ok);
        Assert.Contains("1 MB", store.FileOpError.Value);
        Assert.DoesNotContain(store.WorkspaceFiles.Value, f => f.RelativePath == "huge.txt");
    }

    [Fact]
    public async Task ConcurrentSave_BlocksCloseRenameDelete_AndSecondSaveIsNoOp()
    {
        var host = new GatedOpsHost();
        var (root, store, _) = Mount(host, ["--tool", "files"]);
        OpenFile(root, store, "README.md");
        BeginEditViaUi(root, store);
        TypeDraft(root, store, "# gated");

        var saveTask = store.SaveEditAsync();
        WaitUntil(() => store.IsSaving.Value && Volatile.Read(ref host.CheckedWrites) == 1);
        Frames(root, 2);
        Assert.True(store.IsSaving.Value);
        Assert.Contains("保存中", TreeText(root));

        // 保存进行中：重复保存为 no-op，只发出一次写入
        Assert.False(await store.SaveEditAsync());
        Assert.Equal(1, Volatile.Read(ref host.CheckedWrites));

        // 保存进行中：重命名 / 删除被阻止
        Assert.False(await store.RenameWorkspaceFileAsync("README.md", "docs/moved.md"));
        Assert.Contains("正在保存", store.FileOpError.Value);
        Assert.Equal("README.md", store.SelectedFilePath.Value);
        Assert.False(await store.DeleteWorkspaceFileAsync("README.md"));
        Assert.Contains("正在保存", store.FileOpError.Value);
        Assert.Contains(store.WorkspaceFiles.Value, f => f.RelativePath == "README.md");

        // 保存进行中：强制关闭标签也被阻止，标签保留
        string tabId = Assert.Single(store.OpenFileTabs.Value).Id;
        store.RequestCloseFileTab(tabId, force: true);
        Frames(root, 2);
        Assert.Contains("正在保存", store.FileOpError.Value);
        Assert.Single(store.OpenFileTabs.Value);
        Assert.True(store.IsEditing.Value);
        Assert.Equal("# gated", store.EditDraft.Value);

        // 放行写入：保存成功，版本与内容同步
        host.Gate.SetResult(true);
        Assert.True(await saveTask);
        Frames(root, 4);
        Assert.False(store.IsSaving.Value);
        Assert.False(store.IsDirty.Value);
        Assert.True(store.IsEditing.Value);
        Assert.Equal("# gated", store.SelectedFileContent.Value!.Text);
        var read = await host.ReadWorkspaceFileAsync(store.Workspace.Value, "README.md", CancellationToken.None);
        Assert.Equal("# gated", read.Text);

        // 保存结束后允许重命名
        Assert.True(await store.RenameWorkspaceFileAsync("README.md", "docs/moved.md"));
        Frames(root, 2);
        Assert.Equal("docs/moved.md", store.SelectedFilePath.Value);
        Assert.Contains(store.OpenFileTabs.Value, t => t.RelativePath == "docs/moved.md" && t.IsDirty == false);
    }
}
