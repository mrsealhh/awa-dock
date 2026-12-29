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

public sealed class FileTreeTests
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

    static void WaitUntil(Func<bool> condition, int timeoutMs = 4000)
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

    static Element Descendant(Element root, string cls) =>
        All(root).First(e => e.Classes.Contains(cls));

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

    static void TypeInto(UIRoot root, Element el, string text)
    {
        var input = Assert.IsType<InputElement>(el);
        Assert.True(input.Focus());
        Frames(root, 2);
        input.SelectAll();
        root.Input.DispatchTextInput(text);
        Frames(root, 3);
    }

    static Element DirRow(UIRoot root, string path)
    {
        var row = ByClass(root, "files-dir-row").FirstOrDefault(r => string.Equals(r.GetAttribute("title"), path, StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(row);
        return row!;
    }

    static Element FileRow(UIRoot root, string path)
    {
        var row = ByClass(root, "files-row").FirstOrDefault(r => string.Equals(r.GetAttribute("title"), path, StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(row);
        return row!;
    }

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

    [Fact]
    public void TreeView_CollapseExpandAndFilterAutoExpandsMatches()
    {
        var (root, store, _) = Mount(null, ["--tool", "files"]);

        Assert.True(store.SupportsWorkspaceFolderOps);
        Assert.Equal(6, ByClass(root, "files-row").Count);
        Assert.Contains(ByClass(root, "files-dir-row"), r => r.GetAttribute("title") == "docs");
        Assert.Contains(ByClass(root, "files-dir-row"), r => r.GetAttribute("title") == "src/Auth");
        Assert.Contains("1 项", TreeText(DirRow(root, "docs")));

        // 点击目录行折叠 / 展开，子文件随之隐藏 / 显示
        Assert.True(Click(root, DirRow(root, "docs")));
        Assert.False(store.IsFolderExpanded("docs"));
        Assert.Equal("false", DirRow(root, "docs").GetAttribute("aria-expanded"));
        Assert.Equal(5, ByClass(root, "files-row").Count);
        Assert.DoesNotContain(ByClass(root, "files-row"), r => r.GetAttribute("title") == "docs/design.md");

        Assert.True(Click(root, DirRow(root, "docs")));
        Assert.True(store.IsFolderExpanded("docs"));
        Assert.Equal(6, ByClass(root, "files-row").Count);

        // 全部折叠 / 全部展开
        Assert.True(Click(root, One(root, "files-collapse-all-btn")));
        Assert.Equal(1, ByClass(root, "files-row").Count); // 仅顶层 README.md
        Assert.Equal(4, ByClass(root, "files-dir-row").Count);
        Assert.True(Click(root, One(root, "files-expand-all-btn")));
        Assert.Equal(6, ByClass(root, "files-row").Count);

        // 筛选：折叠全部后仍自动展开命中路径的父目录
        Assert.True(Click(root, One(root, "files-collapse-all-btn")));
        var search = Assert.IsType<InputElement>(One(root, "files-search-input"));
        Assert.True(search.Focus());
        Frames(root, 2);
        search.SelectAll();
        root.Input.DispatchTextInput("TokenGuard");
        Frames(root, 3);
        Assert.Equal(2, ByClass(root, "files-row").Count);
        Assert.Contains(ByClass(root, "files-row"), r => r.GetAttribute("title") == "src/Auth/TokenGuard.cs");
        Assert.Contains(ByClass(root, "files-row"), r => r.GetAttribute("title") == "tests/Auth.Tests/TokenGuardConcurrencyTests.cs");
        Assert.Contains(ByClass(root, "files-dir-row"), r => r.GetAttribute("title") == "src/Auth" && r.GetAttribute("aria-expanded") == "true");
        Assert.DoesNotContain("README.md", TreeText(One(root, "files-tree")));

        // 清空筛选后恢复折叠状态，不会把自动展开写回展开集合
        Assert.True(Click(root, Assert.Single(ByClass(root, "files-search-clear"))));
        Assert.Equal(1, ByClass(root, "files-row").Count);
        Assert.Empty(store.ExpandedFolders.Value);
    }

    [Fact]
    public async Task FolderLifecycle_CreateRenameDelete_UpdatesTreeTabsAndHost()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        var (root, store, _) = Mount(host, ["--tool", "files"]);

        // 新建文件夹
        Assert.True(Click(root, One(root, "files-new-folder-btn")));
        var folderForm = Assert.Single(ByClass(root, "files-op-folder-create"));
        Assert.Contains("新建文件夹", TreeText(folderForm));
        TypeInto(root, One(root, "files-op-input"), "notes");
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitUntil(() => !store.FileOpBusy.Value && store.WorkspaceFiles.Value.Any(f => f.IsDirectory && f.RelativePath == "notes"));
        Frames(root, 3);
        Assert.Empty(ByClass(root, "files-op-form"));
        Assert.Equal("notes", store.SelectedFolderPath.Value);
        Assert.True(store.IsFolderExpanded("notes"));
        Assert.Equal("notes", DirRow(root, "notes").GetAttribute("title"));
        Assert.Contains("已新建文件夹 notes", store.Toast.Value);
        Assert.Equal(string.Empty, store.FileOpError.Value);

        // 目录行快捷新建文件（阻止冒泡，不折叠目录），自动进入编辑
        Assert.True(Click(root, Descendant(DirRow(root, "notes"), "files-dir-new-file")));
        Frames(root, 2);
        Assert.True(StoreIsExpanded(store, "notes"));
        Assert.Contains("新建文件", TreeText(One(root, "files-op-form")));
        var createInput = Assert.IsType<InputElement>(One(root, "files-op-input"));
        TypeInto(root, createInput, "notes/idea.md");
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitUntil(() => store.SelectedFilePath.Value == "notes/idea.md"
            && store.SelectedFileContent.Value is not null
            && !store.FileContentLoading.Value
            && store.IsEditing.Value
            && !store.FileOpBusy.Value);
        Frames(root, 3);
        Assert.Empty(ByClass(root, "files-op-form"));
        Assert.True(store.IsFolderExpanded("notes"));
        Assert.Equal(string.Empty, store.SelectedFolderPath.Value);
        Assert.Contains("已新建 notes/idea.md", store.Toast.Value);
        Assert.Equal(string.Empty, (await host.ReadWorkspaceFileAsync(host.DefaultWorkspace, "notes/idea.md", CancellationToken.None)).Error);

        // 重命名文件夹（跨目录移动）：文件项、打开标签路径、选中文件与展开状态同步更新
        Assert.True(Click(root, Descendant(DirRow(root, "notes"), "files-dir-rename")));
        var renameForm = One(root, "files-op-folder-rename");
        Assert.Contains("notes", TreeText(renameForm));
        TypeInto(root, One(root, "files-op-input"), "archive/notes");
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitUntil(() => !store.FileOpBusy.Value && store.WorkspaceFiles.Value.Any(f => f.RelativePath == "archive/notes/idea.md"));
        Frames(root, 3);
        Assert.Empty(ByClass(root, "files-op-form"));
        Assert.DoesNotContain(store.WorkspaceFiles.Value, f => f.RelativePath == "notes/idea.md");
        Assert.Equal("archive/notes/idea.md", store.SelectedFilePath.Value);
        var tab = Assert.Single(store.OpenFileTabs.Value);
        Assert.Equal("archive/notes/idea.md", tab.RelativePath);
        Assert.Contains("已重命名文件夹为 archive/notes", store.Toast.Value);
        Assert.True(store.IsFolderExpanded("archive"));
        Assert.True(store.IsFolderExpanded("archive/notes"));
        Assert.Contains(ByClass(root, "files-dir-row"), r => r.GetAttribute("title") == "archive");
        Assert.Contains(ByClass(root, "files-row"), r => r.GetAttribute("title") == "archive/notes/idea.md");
        Assert.Equal(string.Empty, (await host.ReadWorkspaceFileAsync(host.DefaultWorkspace, "archive/notes/idea.md", CancellationToken.None)).Error);

        // 删除文件夹：先确认内联表单，取消不产生变化
        Assert.True(Click(root, Descendant(DirRow(root, "archive/notes"), "files-dir-delete")));
        var deleteForm = One(root, "files-op-folder-delete");
        Assert.Contains("递归删除", TreeText(deleteForm));
        Assert.Contains("archive/notes", TreeText(deleteForm));
        Assert.True(Click(root, One(root, "files-op-cancel")));
        Assert.Empty(ByClass(root, "files-op-form"));
        Assert.Equal("archive/notes/idea.md", store.SelectedFilePath.Value);
        Assert.NotEmpty(store.OpenFileTabs.Value);
        Assert.Equal(string.Empty, store.FileOpError.Value);

        // 确认删除：递归移除文件项、关闭标签、清空预览并提示
        Assert.True(Click(root, Descendant(DirRow(root, "archive/notes"), "files-dir-delete")));
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitUntil(() => !store.FileOpBusy.Value && store.SelectedFilePath.Value.Length == 0 && store.OpenFileTabs.Value.Count == 0);
        Frames(root, 3);
        Assert.Empty(ByClass(root, "files-op-form"));
        Assert.Equal(string.Empty, store.FileOpError.Value);
        Assert.DoesNotContain(store.WorkspaceFiles.Value, f => WorkspaceOperations.IsPathWithinOrEqual(f.RelativePath, "archive/notes"));
        Assert.Null(store.SelectedFileContent.Value);
        Assert.Contains("已删除文件夹 archive/notes", store.Toast.Value);
        Assert.Contains("关闭 1 个相关标签", store.Toast.Value);
        Assert.DoesNotContain(ByClass(root, "files-dir-row"), r => r.GetAttribute("title") == "archive/notes");
        Assert.Contains("选择一个文件预览", TreeText(root));
        Assert.NotEqual(string.Empty, (await host.ReadWorkspaceFileAsync(host.DefaultWorkspace, "archive/notes/idea.md", CancellationToken.None)).Error);
    }

    static bool StoreIsExpanded(AppStore store, string path) => store.IsFolderExpanded(path);

    [Fact]
    public async Task FolderOps_ValidationErrorsKeepFormOpen_AndCancelClearsState()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        var (root, store, _) = Mount(host, ["--tool", "files"]);
        int initialCount = store.WorkspaceFiles.Value.Count;

        Assert.True(Click(root, One(root, "files-new-folder-btn")));
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitErrorContains(store, root, "不能为空");

        TypeInto(root, One(root, "files-op-input"), "../outside");
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitErrorContains(store, root, "无效");

        TypeInto(root, One(root, "files-op-input"), "bin");
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitErrorContains(store, root, "忽略");

        TypeInto(root, One(root, "files-op-input"), "CON");
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitErrorContains(store, root, "保留名称");

        TypeInto(root, One(root, "files-op-input"), "bad:name");
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitErrorContains(store, root, "非法字符");

        TypeInto(root, One(root, "files-op-input"), "docs");
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitErrorContains(store, root, "已存在");

        Assert.Single(ByClass(root, "files-op-form"));
        Assert.Equal(initialCount, store.WorkspaceFiles.Value.Count);
        Assert.Equal("warn", store.ToastKind.Value);
        Assert.True(Click(root, One(root, "files-op-cancel")));
        Assert.Empty(ByClass(root, "files-op-form"));
        Assert.Equal(string.Empty, store.FileOpError.Value);
        Assert.Empty(ByClass(root, "files-op-error"));

        // 重命名目录到自身子目录被拒绝
        Assert.True(Click(root, Descendant(DirRow(root, "docs"), "files-dir-rename")));
        TypeInto(root, One(root, "files-op-input"), "docs/child");
        Assert.True(Click(root, One(root, "files-op-confirm")));
        WaitErrorContains(store, root, "自身内部");
        Assert.Single(ByClass(root, "files-op-form"));
        Assert.Equal(initialCount, store.WorkspaceFiles.Value.Count);
        Assert.True(Click(root, One(root, "files-op-cancel")));
        Assert.Equal(string.Empty, store.FileOpError.Value);

        // 删除目录取消后不产生任何变化
        Assert.True(Click(root, Descendant(DirRow(root, "docs"), "files-dir-delete")));
        Assert.Single(ByClass(root, "files-op-folder-delete"));
        Assert.True(Click(root, One(root, "files-op-cancel")));
        Assert.Empty(ByClass(root, "files-op-form"));
        Assert.Contains(store.WorkspaceFiles.Value, f => f.RelativePath == "docs/design.md");
        Assert.Equal(string.Empty, store.SelectedFolderPath.Value);
        Assert.Equal(initialCount, store.WorkspaceFiles.Value.Count);
        Assert.Equal(string.Empty, (await host.ReadWorkspaceFileAsync(host.DefaultWorkspace, "docs/design.md", CancellationToken.None)).Error);
    }

    [Fact]
    public async Task UnsupportedHost_FolderOpsFallback_IsClearAndNonDestructive()
    {
        var (root, store, _) = Mount(new PlainHost(), ["--tool", "files"]);
        Assert.False(store.SupportsWorkspaceOps);
        Assert.False(store.SupportsWorkspaceFolderOps);
        Assert.Contains("is-disabled", One(root, "files-new-folder-btn").Classes);

        Assert.True(Click(root, One(root, "files-new-folder-btn")));
        Frames(root, 2);
        Assert.Contains("不支持", store.FileOpError.Value);
        Assert.Empty(ByClass(root, "files-op-form"));
        Assert.Contains("不支持", TreeText(One(root, "files-op-error")));
        Assert.Equal("warn", store.ToastKind.Value);

        Assert.False(await store.CreateWorkspaceFolderAsync("notes"));
        Assert.Contains("不支持", store.FileOpError.Value);
        Assert.False(await store.RenameWorkspaceFolderAsync("docs", "documents"));
        Assert.Contains("不支持", store.FileOpError.Value);
        Assert.False(await store.DeleteWorkspaceFolderAsync("docs"));
        Assert.Contains("不支持", store.FileOpError.Value);
        Assert.False(await store.MoveWorkspaceFileAsync("README.md", "docs"));
        Assert.Contains("不支持", store.FileOpError.Value);
        Assert.Equal(6, store.WorkspaceFiles.Value.Count);

        // 既有文件预览不受影响
        Assert.True(Click(root, FileRow(root, "README.md")));
        WaitUntil(() => store.SelectedFilePath.Value == "README.md" && store.SelectedFileContent.Value is not null && !store.FileContentLoading.Value);
        Frames(root, 2);
        Assert.Contains("AwaDock 演示工作区", store.SelectedFileContent.Value!.Text);
    }

    [Fact]
    public async Task Store_ExpansionAndSelection_SurviveRefreshAndResetOnWorkspaceReset()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        var (root, store, _) = Mount(host, ["--tool", "files"]);

        store.CollapseFolder("src");
        Assert.False(store.IsFolderExpanded("src"));
        store.CollapseAllFolders();
        Assert.Empty(store.ExpandedFolders.Value);

        await store.RefreshWorkspaceFilesAsync();
        WaitUntil(() => !store.FilesLoading.Value);
        Frames(root, 2);
        Assert.Empty(store.ExpandedFolders.Value);
        Assert.False(store.IsFolderExpanded("src"));
        Assert.Equal(1, ByClass(root, "files-row").Count);

        store.SelectFolder("docs");
        store.ExpandFolder("docs");
        Assert.True(store.IsFolderExpanded("docs"));
        Assert.Contains("docs", store.ExpandedFolders.Value);
        Assert.True(store.GetVisibleFileRows().Any(r => r.RelativePath == "docs/design.md"));

        store.ResetWorkspaceFiles();
        WaitUntil(() => !store.FilesLoading.Value && store.WorkspaceFiles.Value.Count == 6);
        Frames(root, 3);
        Assert.Equal(string.Empty, store.SelectedFolderPath.Value);
        Assert.True(store.IsFolderExpanded("src/Auth"));
        Assert.Equal(6, ByClass(root, "files-row").Count);
    }
}
