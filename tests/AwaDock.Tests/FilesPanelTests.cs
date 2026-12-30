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

public sealed class FilesPanelTests
{
    sealed class FakeFilesHost : IHostServices
    {
        readonly DemoHostServices _inner = new("FakeDesktop", @"C:\fake\workspace");

        public List<WorkspaceFileEntry> Entries { get; } = new();
        public Dictionary<string, WorkspaceFileContent> Contents { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int ListCalls;
        public int ReadCalls;
        public Func<string, CancellationToken, Task<IReadOnlyList<WorkspaceFileEntry>>>? ListHandler;
        public Func<string, CancellationToken, Task<WorkspaceFileContent>>? ReadHandler;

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

        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct)
        {
            Interlocked.Increment(ref ListCalls);
            if (ListHandler is not null) return ListHandler(workspace, ct);
            return Task.FromResult<IReadOnlyList<WorkspaceFileEntry>>(Entries.ToList());
        }

        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct)
        {
            Interlocked.Increment(ref ReadCalls);
            if (ReadHandler is not null) return ReadHandler(relativePath, ct);
            if (Contents.TryGetValue(relativePath, out var content))
                return Task.FromResult(content);
            return Task.FromResult(new WorkspaceFileContent(relativePath, string.Empty, WorkspaceFiles.LanguageFor(relativePath), 0, false, false, "未找到文件：" + relativePath));
        }

        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) =>
            Task.FromResult(new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "unsupported"));
    }

    static (UIRoot Root, AppStore Store, MainView View) Mount(IHostServices? host = null, string[]? args = null)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, host ?? new DemoHostServices("Headless"));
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

    static Element RowWith(UIRoot root, string text) =>
        ByClass(root, "files-row").First(r => TreeText(r).Contains(text, StringComparison.Ordinal));

    [Fact]
    public void FilesPanel_WithToolArg_LoadsDemoTreeAndPreviewsMarkdownCodeAndBinary()
    {
        var (root, store, _) = Mount(args: ["--fresh", "--tool", "files"]);

        Assert.True(store.RightOpen.Value);
        Assert.Equal("files", store.RightTool.Value);
        Assert.False(store.FilesLoading.Value);
        Assert.Equal(string.Empty, store.FilesError.Value);
        Assert.Equal(6, store.WorkspaceFiles.Value.Count);
        Assert.All(store.WorkspaceFiles.Value, f => Assert.False(f.IsDirectory));
        Assert.Equal("assets/demo.bin", store.WorkspaceFiles.Value[0].RelativePath);
        Assert.Contains(store.WorkspaceFiles.Value, f => f.RelativePath == "README.md" && f.Language == "Markdown");
        Assert.Contains(store.WorkspaceFiles.Value, f => f.RelativePath == "src/Auth/TokenGuard.cs" && f.Language == "C#");

        var text = TreeText(root);
        Assert.Contains("工作区文件", text);
        Assert.Contains("6 个文件", text);
        Assert.Contains("README.md", text);
        Assert.Contains("TokenGuard.cs", text);
        Assert.Equal(6, ByClass(root, "files-row").Count);
        Assert.Empty(ByClass(root, "files-code"));
        // files 面板同样提供「弹出为浮窗」「独立窗口」与收起按钮
        Assert.Equal(3, ByClass(root, "dock-btn").Count);
        Assert.Single(ByClass(root, "dock-popout"));
        Assert.Single(ByClass(root, "dock-detach"));
        Assert.Single(ByClass(root, "dock-collapse"));

        // Markdown 预览
        Assert.True(Click(root, RowWith(root, "README.md")));
        Assert.Equal("README.md", store.SelectedFilePath.Value);
        Assert.NotNull(store.SelectedFileContent.Value);
        Assert.Equal("Markdown", store.SelectedFileContent.Value!.Language);
        Assert.False(store.SelectedFileContent.Value.IsBinary);
        Assert.False(store.SelectedFileContent.Value.IsTruncated);
        Assert.Contains("AwaDock 演示工作区", store.SelectedFileContent.Value.Text);
        Assert.Single(ByClass(root, "files-md"));
        Assert.NotEmpty(ByClass(root, "md-h1"));
        Assert.Contains("工作区文件浏览", TreeText(root));

        // 代码预览
        Assert.True(Click(root, RowWith(root, "TokenGuard.cs")));
        Assert.Equal("src/Auth/TokenGuard.cs", store.SelectedFilePath.Value);
        Assert.Equal("C#", store.SelectedFileContent.Value!.Language);
        Assert.Contains("class TokenGuard", store.SelectedFileContent.Value.Text);
        Assert.Single(ByClass(root, "files-code"));
        Assert.Empty(ByClass(root, "files-md"));
        Assert.Contains("class TokenGuard", TreeText(root));
        Assert.Contains(ByClass(root, "files-chip"), e => e.TextContent == "C#");

        // 二进制提示
        Assert.True(Click(root, RowWith(root, "demo.bin")));
        Assert.Equal("assets/demo.bin", store.SelectedFilePath.Value);
        Assert.True(store.SelectedFileContent.Value!.IsBinary);
        Assert.Equal(string.Empty, store.SelectedFileContent.Value.Text);
        Assert.Equal("Binary", store.SelectedFileContent.Value.Language);
        Assert.Single(ByClass(root, "files-binary"));
        Assert.Empty(ByClass(root, "files-code"));
        Assert.Contains("二进制文件", TreeText(root));
    }

    [Fact]
    public void RailClick_OpensFilesPanel_AndTogglesDockClosed()
    {
        var (root, store, _) = Mount();
        Assert.Equal("changes", store.RightTool.Value);
        var rails = ByClass(root, "rail-btn");
        Assert.Equal(8, rails.Count);
        // 顺序：changes / git / files / extensions / tools / agents / usage / terminal
        Assert.True(Click(root, rails[2]));
        Assert.True(store.RightOpen.Value);
        Assert.Equal("files", store.RightTool.Value);
        Assert.False(store.FilesLoading.Value);
        Assert.Equal(6, store.WorkspaceFiles.Value.Count);
        Assert.Contains("工作区文件", TreeText(root));
        Assert.Equal(6, ByClass(root, "files-row").Count);

        Assert.True(Click(root, ByClass(root, "rail-btn").ToList()[2]));
        Assert.False(store.RightOpen.Value);
        Assert.True(Click(root, ByClass(root, "rail-btn").ToList()[2]));
        Assert.True(store.RightOpen.Value);
        Assert.Equal(6, ByClass(root, "files-row").Count);
    }

    [Fact]
    public void FilesPanel_ShowsTruncatedBinaryAndErrorStates_AndRefreshesSelection()
    {
        var host = new FakeFilesHost();
        host.Entries.Add(new WorkspaceFileEntry("big.txt", "big.txt", false, 2_000_000, "Text"));
        host.Entries.Add(new WorkspaceFileEntry("blob.bin", "blob.bin", false, 128, "Binary"));
        host.Entries.Add(new WorkspaceFileEntry("notes.md", "notes.md", false, 18, "Markdown"));
        host.Entries.Add(new WorkspaceFileEntry("missing.txt", "missing.txt", false, 0, "Text"));
        host.Contents["big.txt"] = new WorkspaceFileContent("big.txt", "const int x = 1;\n", "Text", 2_000_000, false, true, string.Empty);
        host.Contents["blob.bin"] = new WorkspaceFileContent("blob.bin", string.Empty, "Binary", 128, true, false, string.Empty);
        host.Contents["notes.md"] = WorkspaceFiles.CreateContent("notes.md", Encoding.UTF8.GetBytes("# Hello\n\nbody **bold**"));
        host.Contents["missing.txt"] = new WorkspaceFileContent("missing.txt", string.Empty, "Text", 0, false, false, "文件不存在或已被移除");

        var (root, store, _) = Mount(host, ["--tool", "files"]);
        Assert.Equal(4, ByClass(root, "files-row").Count);
        Assert.Equal(1, host.ListCalls);

        // 截断提示
        Assert.True(Click(root, RowWith(root, "big.txt")));
        Assert.True(store.SelectedFileContent.Value!.IsTruncated);
        Assert.Single(ByClass(root, "files-banner-warn"));
        Assert.Contains("仅显示前 512 KB", TreeText(root));
        Assert.Contains("已截断", TreeText(root));
        Assert.Contains("const int x = 1;", TreeText(root));

        // 二进制
        Assert.True(Click(root, RowWith(root, "blob.bin")));
        Assert.True(store.SelectedFileContent.Value!.IsBinary);
        Assert.Single(ByClass(root, "files-binary"));
        Assert.Empty(ByClass(root, "files-code"));
        Assert.Contains("128 B", TreeText(root));

        // 错误
        Assert.True(Click(root, RowWith(root, "missing.txt")));
        Assert.Equal("文件不存在或已被移除", store.SelectedFileContent.Value!.Error);
        Assert.Single(ByClass(root, "files-banner-err"));
        Assert.Contains("文件不存在或已被移除", TreeText(root));

        // Markdown 预览
        Assert.True(Click(root, RowWith(root, "notes.md")));
        Assert.Single(ByClass(root, "files-md"));
        Assert.Single(ByClass(root, "md-h1"));
        Assert.Contains("Hello", TreeText(root));
        Assert.StartsWith("# Hello", store.SelectedFileContent.Value!.Text, StringComparison.Ordinal);

        // 刷新：保留选中并重新读取内容
        host.Contents["notes.md"] = WorkspaceFiles.CreateContent("notes.md", Encoding.UTF8.GetBytes("# Hello v2\n\nupdated"));
        Assert.True(Click(root, ByClass(root, "files-refresh").Single()));
        Assert.Equal(2, host.ListCalls);
        Assert.Equal(5, host.ReadCalls);
        Assert.Equal("notes.md", store.SelectedFilePath.Value);
        Assert.Contains("Hello v2", store.SelectedFileContent.Value!.Text);
        Assert.Contains("Hello v2", TreeText(root));

        // 刷新后选中文件已不存在：清空选择并回到空预览
        host.Entries.RemoveAll(e => e.RelativePath == "notes.md");
        Assert.True(Click(root, ByClass(root, "files-refresh").Single()));
        Assert.Equal(3, host.ListCalls);
        Assert.Equal(string.Empty, store.SelectedFilePath.Value);
        Assert.Null(store.SelectedFileContent.Value);
        Assert.Equal(3, ByClass(root, "files-row").Count);
        Assert.Contains("选择一个文件预览", TreeText(root));
    }

    [Fact]
    public void FilesPanel_WorkspaceSwitch_ClearsSelectionAndReloads()
    {
        var host = new FakeFilesHost();
        host.Entries.Add(new WorkspaceFileEntry("a.txt", "a.txt", false, 5, "Text"));
        host.Contents["a.txt"] = WorkspaceFiles.CreateContent("a.txt", Encoding.UTF8.GetBytes("hello"));

        var (root, store, _) = Mount(host, ["--tool", "files"]);
        Assert.Equal(@"C:\fake\workspace", store.Workspace.Value);
        Assert.True(Click(root, RowWith(root, "a.txt")));
        Assert.Equal("a.txt", store.SelectedFilePath.Value);
        Assert.Equal(1, host.ListCalls);

        store.UseDefaultWorkspace();
        Frames(root, 4);

        Assert.Equal(@"C:\fake\workspace", store.Workspace.Value);
        Assert.Equal(2, host.ListCalls);
        Assert.Equal(string.Empty, store.SelectedFilePath.Value);
        Assert.Null(store.SelectedFileContent.Value);
        Assert.False(store.FilesLoading.Value);
        Assert.Contains("选择一个文件预览", TreeText(root));
    }

    [Fact]
    public async Task Store_EnsureFiles_CoalescesConcurrentLoads_AndIgnoresCallsAfterDispose()
    {
        var gate = new TaskCompletionSource<IReadOnlyList<WorkspaceFileEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var host = new FakeFilesHost
        {
            ListHandler = async (ws, ct) =>
            {
                Interlocked.Increment(ref calls);
                return await gate.Task.ConfigureAwait(false);
            },
        };
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, host);

        var t1 = store.EnsureWorkspaceFilesLoadedAsync();
        var t2 = store.EnsureWorkspaceFilesLoadedAsync();
        Assert.True(store.FilesLoading.Value);
        Assert.Equal(1, Volatile.Read(ref calls));

        gate.SetResult(new List<WorkspaceFileEntry> { new("a.txt", "a.txt", false, 3, "Text") });
        await Task.WhenAll(t1, t2);
        Assert.False(store.FilesLoading.Value);
        Assert.Single(store.WorkspaceFiles.Value);

        // 已加载且非 force：复用缓存
        await store.EnsureWorkspaceFilesLoadedAsync();
        Assert.Equal(1, Volatile.Read(ref calls));

        await store.EnsureWorkspaceFilesLoadedAsync(force: true);
        Assert.Equal(2, Volatile.Read(ref calls));

        store.Dispose();
        await store.EnsureWorkspaceFilesLoadedAsync(force: true);
        Assert.Equal(2, Volatile.Read(ref calls));
        Assert.Single(store.WorkspaceFiles.Value);
    }

    [Fact]
    public void FilesPanel_ClickFile_ShowsLoadingTabImmediately_ThenAppliesAsyncContent()
    {
        var gate = new TaskCompletionSource<WorkspaceFileContent>(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = new FakeFilesHost
        {
            ReadHandler = (path, ct) => path == "slow.txt" ? gate.Task : Task.FromResult(
                new WorkspaceFileContent(path, string.Empty, WorkspaceFiles.LanguageFor(path), 0, false, false, "未找到文件：" + path)),
        };
        host.Entries.Add(new WorkspaceFileEntry("slow.txt", "slow.txt", false, 14, "Text"));
        host.Entries.Add(new WorkspaceFileEntry("other.txt", "other.txt", false, 5, "Text"));

        var (root, store, _) = Mount(host, ["--tool", "files"]);
        Assert.Equal(2, ByClass(root, "files-row").Count);

        // 点击文件后不等读取完成：立即出现选中标签 / loading 占位状态。
        Assert.True(Click(root, RowWith(root, "slow.txt")));
        Assert.Equal("slow.txt", store.SelectedFilePath.Value);
        Assert.True(store.FileContentLoading.Value);
        Assert.Null(store.SelectedFileContent.Value);
        var loadingTab = Assert.Single(store.OpenFileTabs.Value);
        Assert.True(loadingTab.IsLoading);
        Assert.Equal("slow.txt", loadingTab.RelativePath);
        Assert.Equal(loadingTab.Id, store.ActiveTabId.Value);
        Assert.Contains("正在读取文件内容…", TreeText(root));
        Assert.Contains("is-active", RowWith(root, "slow.txt").Classes);

        // 延迟读取完成后再应用内容到该标签与当前预览。
        gate.SetResult(new WorkspaceFileContent("slow.txt", "loaded content", "Text", 14, false, false, string.Empty));
        WaitUntil(() => !store.FileContentLoading.Value && store.SelectedFileContent.Value is not null);
        Frames(root, 3);
        Assert.False(store.FileContentLoading.Value);
        Assert.Equal("loaded content", store.SelectedFileContent.Value!.Text);
        Assert.False(Assert.Single(store.OpenFileTabs.Value).IsLoading);
        Assert.DoesNotContain("正在读取文件内容…", TreeText(root));
        Assert.Contains("loaded content", TreeText(root));
        Assert.Equal(2, ByClass(root, "files-row").Count);
        Assert.Equal(1, host.ListCalls);
    }

    [Fact]
    public async Task DemoHost_ListAndReadFiles_InvalidPathIsRejected()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        var list = await host.ListWorkspaceFilesAsync(@"C:\demo-workspace", CancellationToken.None);
        Assert.Equal(6, list.Count);
        Assert.Contains(list, f => f.RelativePath == "docs/design.md" && f.Language == "Markdown");
        Assert.Contains(list, f => f.RelativePath == "tests/Auth.Tests/TokenGuardConcurrencyTests.cs" && f.Language == "C#");

        var md = await host.ReadWorkspaceFileAsync(@"C:\demo-workspace", "README.md", CancellationToken.None);
        Assert.Equal(string.Empty, md.Error);
        Assert.Equal("Markdown", md.Language);
        Assert.False(md.IsBinary);
        Assert.Contains("# AwaDock 演示工作区", md.Text);

        var bin = await host.ReadWorkspaceFileAsync(@"C:\demo-workspace", "assets/demo.bin", CancellationToken.None);
        Assert.True(bin.IsBinary);
        Assert.Equal(string.Empty, bin.Text);

        var traversal = await host.ReadWorkspaceFileAsync(@"C:\demo-workspace", "../secret.txt", CancellationToken.None);
        Assert.NotEqual(string.Empty, traversal.Error);
        Assert.Equal(string.Empty, traversal.Text);

        var missing = await host.ReadWorkspaceFileAsync(@"C:\demo-workspace", "nope.txt", CancellationToken.None);
        Assert.Contains("未找到文件", missing.Error);

        var backslash = await host.ReadWorkspaceFileAsync(@"C:\demo-workspace", @"docs\design.md", CancellationToken.None);
        Assert.Equal(string.Empty, backslash.Error);
        Assert.Equal("docs/design.md", backslash.RelativePath);
    }
}
