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

public sealed class FilesEditorTests
{
    sealed class FakeEditorHost : IHostServices, IWorkspaceWriteHost, IWorkspaceMediaHost, IWorkspaceClipboardHost
    {
        readonly DemoHostServices _inner = new("FakeDesktop", @"C:\fake\workspace");

        public List<WorkspaceFileEntry> Entries { get; } = new();
        public Dictionary<string, WorkspaceFileContent> Contents { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<(string Path, string Content)> Writes { get; } = new();
        public int ListCalls;
        public int ReadCalls;
        public int WriteCalls;
        public int ImageCalls;
        public int CopyImageCalls;
        public int CopyFileCalls;
        public string LastCopiedImagePath = string.Empty;
        public byte[]? LastCopiedImageBytes;
        public string LastCopiedFilePath = string.Empty;
        public string LastCopiedWorkspace = string.Empty;
        public Func<string, byte[], WorkspaceClipboardResult>? CopyImageHandler;
        public Func<string, string, WorkspaceClipboardResult>? CopyFileHandler;
        public Func<string, string, CancellationToken, Task<WorkspaceFileWriteResult>>? WriteHandler;
        public Func<string, CancellationToken, Task<WorkspaceImageResult>>? ImageHandler;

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

        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct)
        {
            Interlocked.Increment(ref ListCalls);
            return Task.FromResult<IReadOnlyList<WorkspaceFileEntry>>(Entries.ToList());
        }

        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct)
        {
            Interlocked.Increment(ref ReadCalls);
            if (Contents.TryGetValue(relativePath, out var content))
                return Task.FromResult(content);
            return Task.FromResult(new WorkspaceFileContent(relativePath, string.Empty, WorkspaceFiles.LanguageFor(relativePath), 0, false, false, "未找到文件：" + relativePath));
        }

        public Task<WorkspaceFileWriteResult> WriteWorkspaceFileAsync(string workspace, string relativePath, string content, CancellationToken ct)
        {
            Interlocked.Increment(ref WriteCalls);
            Writes.Add((relativePath, content));
            if (WriteHandler is not null) return WriteHandler(relativePath, content, ct);
            byte[] bytes = Encoding.UTF8.GetBytes(content);
            for (int i = 0; i < Entries.Count; i++)
            {
                if (string.Equals(Entries[i].RelativePath, relativePath, StringComparison.OrdinalIgnoreCase))
                {
                    Entries[i] = Entries[i] with { SizeBytes = bytes.Length };
                    break;
                }
            }
            Contents[relativePath] = WorkspaceFiles.CreateContent(relativePath, bytes);
            return Task.FromResult(new WorkspaceFileWriteResult(true, relativePath, bytes.Length, WorkspaceFiles.ComputeContentVersion(content), string.Empty));
        }

        public Task<WorkspaceImageResult> ReadWorkspaceImageAsync(string workspace, string relativePath, CancellationToken ct)
        {
            Interlocked.Increment(ref ImageCalls);
            if (ImageHandler is not null) return ImageHandler(relativePath, ct);
            return Task.FromResult(new WorkspaceImageResult(false, relativePath, Array.Empty<byte>(), WorkspaceFiles.ImageContentTypeFor(relativePath), "未配置图片"));
        }

        public Task<WorkspaceClipboardResult> CopyWorkspaceImageAsync(string workspace, string relativePath, byte[] imageBytes, string contentType, CancellationToken ct)
        {
            Interlocked.Increment(ref CopyImageCalls);
            LastCopiedWorkspace = workspace;
            LastCopiedImagePath = relativePath;
            LastCopiedImageBytes = imageBytes;
            WorkspaceClipboardResult result = CopyImageHandler is not null
                ? CopyImageHandler(relativePath, imageBytes)
                : WorkspaceClipboardResult.Success();
            return Task.FromResult(result);
        }

        public Task<WorkspaceClipboardResult> CopyWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct)
        {
            Interlocked.Increment(ref CopyFileCalls);
            LastCopiedWorkspace = workspace;
            LastCopiedFilePath = relativePath;
            WorkspaceClipboardResult result = CopyFileHandler is not null
                ? CopyFileHandler(workspace, relativePath)
                : WorkspaceClipboardResult.Success();
            return Task.FromResult(result);
        }
    }

    sealed class PlainHost : IHostServices
    {
        readonly DemoHostServices _inner = new("Plain", @"C:\plain\workspace");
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
        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) => _inner.ListWorkspaceFilesAsync(workspace, ct);
        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) => _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);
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

    static void WaitUntil(Func<bool> condition, int timeoutMs = 2000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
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

    static Element RowForPath(UIRoot root, string path)
    {
        var rows = ByClass(root, "files-row");
        var byTitle = rows.FirstOrDefault(r => string.Equals(r.GetAttribute("title"), path, StringComparison.OrdinalIgnoreCase));
        if (byTitle is not null) return byTitle;
        string name = path.Contains('/') ? path[(path.LastIndexOf('/') + 1)..] : path;
        return rows.First(r => TreeText(r).Contains(name, StringComparison.Ordinal));
    }

    static FakeEditorHost MakeHost()
    {
        var host = new FakeEditorHost();
        byte[] readme = Encoding.UTF8.GetBytes("# Hello\n\nworld");
        byte[] app = Encoding.UTF8.GetBytes("class App { }\n");
        host.Entries.Add(new WorkspaceFileEntry("README.md", "README.md", false, readme.Length, "Markdown"));
        host.Entries.Add(new WorkspaceFileEntry("src/App.cs", "App.cs", false, app.Length, "C#"));
        host.Contents["README.md"] = WorkspaceFiles.CreateContent("README.md", readme);
        host.Contents["src/App.cs"] = WorkspaceFiles.CreateContent("src/App.cs", app);
        return host;
    }

    sealed class NoMediaHost : IHostServices
    {
        readonly FakeEditorHost _inner;
        public NoMediaHost(FakeEditorHost inner) => _inner = inner;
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
        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) => _inner.SetAcpConfigOptionAsync(backendId, workspace, sessionId, configId, value, ct);
        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) => _inner.ListWorkspaceFilesAsync(workspace, ct);
        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) => _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);
    }

    sealed class NoClipboardHost : IHostServices, IWorkspaceMediaHost
    {
        readonly FakeEditorHost _inner;
        public NoClipboardHost(FakeEditorHost inner) => _inner = inner;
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
        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) => _inner.SetAcpConfigOptionAsync(backendId, workspace, sessionId, configId, value, ct);
        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) => _inner.ListWorkspaceFilesAsync(workspace, ct);
        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) => _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);
        public Task<WorkspaceImageResult> ReadWorkspaceImageAsync(string workspace, string relativePath, CancellationToken ct) => _inner.ReadWorkspaceImageAsync(workspace, relativePath, ct);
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

    [Fact]
    public void EditAndSave_Success_UpdatesContentListSizeAndClearsDirty()
    {
        var host = MakeHost();
        var (root, store, _) = Mount(host, ["--tool", "files"]);
        OpenFile(root, store, "README.md");

        BeginEditViaUi(root, store);
        Assert.Equal("# Hello\n\nworld", store.EditDraft.Value);
        Assert.False(store.IsDirty.Value);
        Assert.Equal("编辑中", TreeText(root).Contains("编辑中") ? "编辑中" : string.Empty);
        Assert.Single(ByClass(root, "files-editor-input"));
        Assert.NotEmpty(ByClass(root, "files-save-btn"));
        Assert.NotEmpty(ByClass(root, "files-cancel-btn"));

        string updated = "# Hello Updated\n\nnew body";
        TypeDraft(root, store, updated);
        Assert.Equal(updated, store.EditDraft.Value);
        Assert.True(store.IsDirty.Value);
        Assert.Contains("未保存修改", TreeText(root));

        Assert.True(Click(root, ByClass(root, "files-save-btn").Single()));
        WaitUntil(() => host.WriteCalls == 1 && !store.IsSaving.Value);
        Frames(root, 3);

        Assert.Equal(1, host.WriteCalls);
        Assert.Equal("README.md", host.Writes[0].Path);
        Assert.Equal(updated, host.Writes[0].Content);
        Assert.True(store.IsEditing.Value);
        Assert.False(store.IsDirty.Value);
        Assert.Equal(string.Empty, store.SaveError.Value);
        Assert.Equal(updated, store.SelectedFileContent.Value!.Text);
        Assert.Equal(Encoding.UTF8.GetByteCount(updated), store.SelectedFileContent.Value.SizeBytes);
        var entry = store.WorkspaceFiles.Value.Single(f => f.RelativePath == "README.md");
        Assert.Equal(Encoding.UTF8.GetByteCount(updated), entry.SizeBytes);
        Assert.Contains("已保存", store.Toast.Value);
        Assert.Equal("ok", store.ToastKind.Value);
        Assert.NotNull(store.OriginalContentVersion.Value);
        Assert.Equal(16, store.OriginalContentVersion.Value.Length);
        Assert.DoesNotContain("未保存修改", TreeText(root));
        Assert.Contains("已保存", TreeText(root));
    }

    [Fact]
    public void SaveError_ShowsBannerAndKeepsDirtyDraft()
    {
        var host = MakeHost();
        host.WriteHandler = (path, content, ct) =>
            Task.FromResult(new WorkspaceFileWriteResult(false, path, 0, string.Empty, "磁盘只读，无法保存"));
        var (root, store, _) = Mount(host, ["--tool", "files"]);
        OpenFile(root, store, "README.md");
        BeginEditViaUi(root, store);
        TypeDraft(root, store, "# Draft");
        Assert.True(Click(root, ByClass(root, "files-save-btn").Single()));
        WaitUntil(() => host.WriteCalls == 1 && store.SaveError.Value.Length > 0);
        Frames(root, 3);

        Assert.True(store.IsEditing.Value);
        Assert.True(store.IsDirty.Value);
        Assert.Equal("# Draft", store.EditDraft.Value);
        Assert.Equal("磁盘只读，无法保存", store.SaveError.Value);
        Assert.Contains("磁盘只读，无法保存", TreeText(root));
        Assert.Contains(ByClass(root, "files-banner-err"), e => e.TextContent.Contains("磁盘只读"));
        Assert.Equal("# Hello\n\nworld", store.SelectedFileContent.Value!.Text);
        Assert.Equal("warn", store.ToastKind.Value);
        Assert.Equal(Encoding.UTF8.GetByteCount("# Hello\n\nworld"), store.WorkspaceFiles.Value.Single(f => f.RelativePath == "README.md").SizeBytes);
    }

    [Fact]
    public void CancelDiscardsDraftAndRestoresPreview()
    {
        var host = MakeHost();
        var (root, store, _) = Mount(host, ["--tool", "files"]);
        OpenFile(root, store, "README.md");
        BeginEditViaUi(root, store);
        TypeDraft(root, store, "# discard me");
        Assert.True(store.IsDirty.Value);
        Assert.True(Click(root, ByClass(root, "files-cancel-btn").Single()));
        Frames(root, 2);

        Assert.False(store.IsEditing.Value);
        Assert.False(store.IsDirty.Value);
        Assert.Equal(string.Empty, store.EditDraft.Value);
        Assert.Equal(string.Empty, store.SaveError.Value);
        Assert.Equal("# Hello\n\nworld", store.SelectedFileContent.Value!.Text);
        Assert.Empty(ByClass(root, "files-editor-input"));
        Assert.Single(ByClass(root, "files-md"));
        Assert.Empty(host.Writes);
    }

    [Fact]
    public void SwitchingFileWhileDirty_ShowsInlineConfirmAndKeepsDraftUntilDiscard()
    {
        var host = MakeHost();
        var (root, store, _) = Mount(host, ["--tool", "files"]);
        OpenFile(root, store, "README.md");
        BeginEditViaUi(root, store);
        TypeDraft(root, store, "# unsaved draft");

        Assert.True(Click(root, RowWith(root, "App.cs")));
        Frames(root, 2);
        Assert.Equal("src/App.cs", store.PendingFilePath.Value);
        Assert.Equal("README.md", store.SelectedFilePath.Value);
        Assert.True(store.IsEditing.Value);
        Assert.True(store.IsDirty.Value);
        Assert.Equal("# unsaved draft", store.EditDraft.Value);
        Assert.Single(ByClass(root, "files-confirm"));
        Assert.Contains("继续编辑", TreeText(root));
        Assert.Contains("放弃修改", TreeText(root));

        Assert.True(Click(root, ByClass(root, "files-confirm-keep").Single()));
        Frames(root, 2);
        Assert.Equal(string.Empty, store.PendingFilePath.Value);
        Assert.True(store.IsEditing.Value);
        Assert.Equal("# unsaved draft", store.EditDraft.Value);
        Assert.Empty(ByClass(root, "files-confirm"));

        Assert.True(Click(root, RowWith(root, "App.cs")));
        Frames(root, 2);
        Assert.Equal("src/App.cs", store.PendingFilePath.Value);
        Assert.True(Click(root, ByClass(root, "files-confirm-discard").Single()));
        WaitUntil(() => store.SelectedFilePath.Value == "src/App.cs" && store.SelectedFileContent.Value is not null && !store.FileContentLoading.Value);
        Frames(root, 2);

        Assert.Equal("src/App.cs", store.SelectedFilePath.Value);
        Assert.Equal(string.Empty, store.PendingFilePath.Value);
        Assert.False(store.IsEditing.Value);
        Assert.False(store.IsDirty.Value);
        Assert.Equal(string.Empty, store.EditDraft.Value);
        Assert.Contains("class App", store.SelectedFileContent.Value!.Text);
        Assert.Single(ByClass(root, "files-code"));
    }

    [Fact]
    public void RefreshWhileDirty_RefreshesListOnlyAndPreservesDraft()
    {
        var host = MakeHost();
        var (root, store, _) = Mount(host, ["--tool", "files"]);
        OpenFile(root, store, "README.md");
        BeginEditViaUi(root, store);
        TypeDraft(root, store, "# keep draft");
        int readsBefore = host.ReadCalls;
        int listsBefore = host.ListCalls;

        host.Entries.Add(new WorkspaceFileEntry("notes.txt", "notes.txt", false, 2, "Text"));
        Assert.True(Click(root, ByClass(root, "files-refresh").Single()));
        WaitUntil(() => host.ListCalls == listsBefore + 1 && !store.FilesLoading.Value);
        Frames(root, 2);

        Assert.Equal(readsBefore, host.ReadCalls);
        Assert.Equal(3, store.WorkspaceFiles.Value.Count);
        Assert.True(store.IsEditing.Value);
        Assert.True(store.IsDirty.Value);
        Assert.Equal("# keep draft", store.EditDraft.Value);
        Assert.Equal("# Hello\n\nworld", store.SelectedFileContent.Value!.Text);
    }

    [Fact]
    public void NonEditableFiles_HaveNoEditActionAndBeginEditIsNoOp()
    {
        var host = MakeHost();
        host.Entries.Add(new WorkspaceFileEntry("big.txt", "big.txt", false, 2_000_000, "Text"));
        host.Entries.Add(new WorkspaceFileEntry("blob.bin", "blob.bin", false, 64, "Binary"));
        host.Entries.Add(new WorkspaceFileEntry("missing.txt", "missing.txt", false, 0, "Text"));
        host.Contents["big.txt"] = new WorkspaceFileContent("big.txt", "abc", "Text", 2_000_000, false, true, string.Empty);
        host.Contents["blob.bin"] = new WorkspaceFileContent("blob.bin", string.Empty, "Binary", 64, true, false, string.Empty);
        host.Contents["missing.txt"] = new WorkspaceFileContent("missing.txt", string.Empty, "Text", 0, false, false, "文件不存在或已被移除");
        var (root, store, _) = Mount(host, ["--tool", "files"]);

        foreach (string name in new[] { "big.txt", "blob.bin", "missing.txt" })
        {
            OpenFile(root, store, name);
            Assert.Empty(ByClass(root, "files-edit-btn"));
            store.BeginEdit();
            Assert.False(store.IsEditing.Value);
            Assert.Empty(ByClass(root, "files-editor-input"));
        }

        // 可编辑文本则显示编辑按钮
        OpenFile(root, store, "README.md");
        Assert.Single(ByClass(root, "files-edit-btn"));
    }

    [Fact]
    public async Task UnsupportedHost_SaveShowsClearErrorAndKeepsDraft()
    {
        var (root, store, _) = Mount(new PlainHost(), ["--tool", "files"]);
        OpenFile(root, store, "README.md");
        BeginEditViaUi(root, store);
        store.UpdateDraft("# changed");
        Frames(root, 2);
        Assert.True(store.IsDirty.Value);

        bool ok = await store.SaveEditAsync();
        Frames(root, 2);
        Assert.False(ok);
        Assert.Contains("不支持", store.SaveError.Value);
        Assert.Contains("不支持", TreeText(root));
        Assert.True(store.IsEditing.Value);
        Assert.True(store.IsDirty.Value);
        Assert.Equal("# changed", store.EditDraft.Value);
    }

    [Fact]
    public async Task DemoHost_EditSave_UpdatesInMemoryTreeAndPersistsAcrossReopen()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        var (root, store, _) = Mount(host, ["--tool", "files"]);
        OpenFile(root, store, "README.md");
        BeginEditViaUi(root, store);
        string updated = "# Demo Updated\n\nsaved in memory";
        store.UpdateDraft(updated);
        Frames(root, 2);
        Assert.True(Click(root, ByClass(root, "files-save-btn").Single()));
        WaitUntil(() => !store.IsSaving.Value && !store.IsDirty.Value);
        Frames(root, 3);

        Assert.True(store.IsEditing.Value);
        Assert.Equal(updated, store.SelectedFileContent.Value!.Text);
        Assert.Contains("已保存", store.Toast.Value);
        Assert.Equal("ok", store.ToastKind.Value);

        // 重新打开文件后读取到已保存内容，列表大小同步更新
        OpenFile(root, store, "src/Auth/TokenGuard.cs");
        Assert.False(store.IsEditing.Value);
        OpenFile(root, store, "README.md");
        Assert.Equal(updated, store.SelectedFileContent.Value!.Text);
        var savedSize = Encoding.UTF8.GetByteCount(updated);
        Assert.Equal(savedSize, store.WorkspaceFiles.Value.Single(f => f.RelativePath == "README.md").SizeBytes);
        Assert.Equal(savedSize, store.SelectedFileContent.Value!.SizeBytes);
    }

    [Fact]
    public async Task DemoHost_WriteValidation_RejectsBadPathsOversizeBinaryAndAllowsCreate()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        string ws = @"C:\demo-workspace";

        var traversal = await host.WriteWorkspaceFileAsync(ws, "../secret.txt", "x", CancellationToken.None);
        Assert.False(traversal.Ok);
        Assert.Contains("无效", traversal.Error);

        var ignored = await host.WriteWorkspaceFileAsync(ws, "bin/tool.cs", "x", CancellationToken.None);
        Assert.False(ignored.Ok);
        Assert.Contains("忽略", ignored.Error);

        var oversized = await host.WriteWorkspaceFileAsync(ws, "README.md", new string('a', WorkspaceFiles.MaxEditableBytes + 1), CancellationToken.None);
        Assert.False(oversized.Ok);
        Assert.Contains("1 MB", oversized.Error);

        var binary = await host.WriteWorkspaceFileAsync(ws, "assets/demo.bin", "text", CancellationToken.None);
        Assert.False(binary.Ok);
        Assert.Contains("二进制", binary.Error);

        var created = await host.WriteWorkspaceFileAsync(ws, "notes/new.txt", "hello", CancellationToken.None);
        Assert.True(created.Ok);
        Assert.Equal("notes/new.txt", created.RelativePath);
        Assert.Equal(5, created.SizeBytes);
        Assert.Equal(WorkspaceFiles.ComputeContentVersion("hello"), created.ContentVersion);

        var list = await host.ListWorkspaceFilesAsync(ws, CancellationToken.None);
        Assert.Contains(list, f => f.RelativePath == "notes/new.txt" && f.SizeBytes == 5);
        var read = await host.ReadWorkspaceFileAsync(ws, "notes/new.txt", CancellationToken.None);
        Assert.Equal("hello", read.Text);

        var missing = await host.ReadWorkspaceFileAsync(ws, "nope.txt", CancellationToken.None);
        Assert.Contains("未找到文件", missing.Error);
    }

    [Fact]
    public void ImagePreview_LoadsDataUrlAndRendersImageForRasterImage()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D];
        var host = MakeHost();
        host.Entries.Add(new WorkspaceFileEntry("assets/logo.png", "logo.png", false, png.Length, "Image"));
        host.Contents["assets/logo.png"] = WorkspaceFiles.CreateContent("assets/logo.png", png);
        host.ImageHandler = (path, ct) => Task.FromResult(new WorkspaceImageResult(true, path, png, "image/png", string.Empty));
        var (root, store, _) = Mount(host, ["--tool", "files"]);

        OpenFile(root, store, "assets/logo.png");
        WaitUntil(() => store.PreviewImageDataUrl.Value.Length > 0 && !store.ImagePreviewLoading.Value);
        Frames(root, 3);

        Assert.Equal(1, host.ImageCalls);
        Assert.Equal(string.Empty, store.ImagePreviewError.Value);
        Assert.Equal("data:image/png;base64," + Convert.ToBase64String(png), store.PreviewImageDataUrl.Value);
        Assert.Empty(ByClass(root, "files-edit-btn"));
        var img = Assert.Single(ByClass(root, "files-image"));
        Assert.Equal("img", img.Tag);
        Assert.Equal("assets/logo.png", img.GetAttribute("alt"));
        Assert.StartsWith("data:image/png;base64,", img.GetAttribute("src"), StringComparison.Ordinal);
        Assert.Contains("image/png", TreeText(ByClass(root, "files-image-caption").Single()));
        Assert.Empty(ByClass(root, "files-binary"));
    }

    [Fact]
    public void ImagePreview_ErrorAndOversizeProtected()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00];
        var host = MakeHost();
        host.Entries.Add(new WorkspaceFileEntry("assets/logo.png", "logo.png", false, png.Length, "Image"));
        host.Entries.Add(new WorkspaceFileEntry("assets/huge.png", "huge.png", false, 3_000_000, "Image"));
        host.Contents["assets/logo.png"] = WorkspaceFiles.CreateContent("assets/logo.png", png);
        host.Contents["assets/huge.png"] = WorkspaceFiles.CreateContent("assets/huge.png", png);
        host.ImageHandler = (path, ct) =>
        {
            if (path == "assets/huge.png")
                return Task.FromResult(new WorkspaceImageResult(true, path, new byte[WorkspaceFiles.MaxImageBytes + 1], "image/png", string.Empty));
            return Task.FromResult(new WorkspaceImageResult(false, path, Array.Empty<byte>(), "image/png", "图片已损坏"));
        };
        var (root, store, _) = Mount(host, ["--tool", "files"]);

        OpenFile(root, store, "assets/logo.png");
        WaitUntil(() => store.ImagePreviewError.Value.Length > 0 && !store.ImagePreviewLoading.Value);
        Frames(root, 2);
        Assert.Contains("图片已损坏", store.ImagePreviewError.Value);
        Assert.Contains("图片预览不可用", TreeText(root));
        Assert.Empty(ByClass(root, "files-image"));

        OpenFile(root, store, "assets/huge.png");
        WaitUntil(() => store.ImagePreviewError.Value.Contains("超过", StringComparison.Ordinal) && !store.ImagePreviewLoading.Value);
        Frames(root, 2);
        Assert.Contains("2 MB", store.ImagePreviewError.Value);
        Assert.Equal(string.Empty, store.PreviewImageDataUrl.Value);
        Assert.Empty(ByClass(root, "files-image"));
    }

    [Fact]
    public void ImagePreview_UnsupportedHostShowsClearMessage()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        var inner = MakeHost();
        inner.Entries.Add(new WorkspaceFileEntry("assets/logo.png", "logo.png", false, png.Length, "Image"));
        inner.Contents["assets/logo.png"] = WorkspaceFiles.CreateContent("assets/logo.png", png);
        var (root, store, _) = Mount(new NoMediaHost(inner), ["--tool", "files"]);
        OpenFile(root, store, "assets/logo.png");
        WaitUntil(() => store.ImagePreviewError.Value.Length > 0 && !store.ImagePreviewLoading.Value);
        Frames(root, 2);

        Assert.Contains("不支持图片预览", store.ImagePreviewError.Value);
        Assert.Contains("图片预览不可用", TreeText(root));
        Assert.Empty(ByClass(root, "files-image"));
        Assert.Equal(0, inner.ImageCalls);
    }

    [Fact]
    public void ImagePreview_CopyImageAndFile_InvokeClipboardHostAndShowToast()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D];
        var host = MakeHost();
        host.Entries.Add(new WorkspaceFileEntry("assets/logo.png", "logo.png", false, png.Length, "Image"));
        host.Contents["assets/logo.png"] = WorkspaceFiles.CreateContent("assets/logo.png", png);
        host.ImageHandler = (path, ct) => Task.FromResult(new WorkspaceImageResult(true, path, png, "image/png", string.Empty));
        var (root, store, _) = Mount(host, ["--tool", "files"]);

        OpenFile(root, store, "assets/logo.png");
        WaitUntil(() => store.PreviewImageDataUrl.Value.Length > 0 && store.PreviewImageBytes.Value.Length > 0 && !store.ImagePreviewLoading.Value);
        Frames(root, 3);

        Assert.Equal(png, store.PreviewImageBytes.Value);
        Assert.Equal(2, ByClass(root, "files-copy-btn").Count);
        var copyImage = Assert.Single(ByClass(root, "files-copy-image-btn"));
        Assert.Equal("button", copyImage.GetAttribute("role"));
        Assert.False(string.IsNullOrEmpty(copyImage.GetAttribute("title")));
        Assert.False(string.IsNullOrEmpty(copyImage.GetAttribute("aria-label")));
        Assert.True(Click(root, copyImage));
        WaitUntil(() => host.CopyImageCalls == 1);
        Frames(root, 2);
        Assert.Equal(@"C:\fake\workspace", host.LastCopiedWorkspace);
        Assert.Equal("assets/logo.png", host.LastCopiedImagePath);
        Assert.Equal(png, host.LastCopiedImageBytes);
        Assert.Contains("已复制图片", store.Toast.Value);
        Assert.Equal("ok", store.ToastKind.Value);

        var copyFile = Assert.Single(ByClass(root, "files-copy-file-btn"));
        Assert.Equal("button", copyFile.GetAttribute("role"));
        Assert.True(Click(root, copyFile));
        WaitUntil(() => host.CopyFileCalls == 1);
        Frames(root, 2);
        Assert.Equal("assets/logo.png", host.LastCopiedFilePath);
        Assert.Equal(@"C:\fake\workspace", host.LastCopiedWorkspace);
        Assert.Contains("已复制文件", store.Toast.Value);
        Assert.Contains("assets/logo.png", store.Toast.Value);
        Assert.Equal("ok", store.ToastKind.Value);
    }

    [Fact]
    public void ImagePreview_CopyFailures_ShowLocalizedToastWithoutCrash()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D];
        var host = MakeHost();
        host.Entries.Add(new WorkspaceFileEntry("assets/logo.png", "logo.png", false, png.Length, "Image"));
        host.Contents["assets/logo.png"] = WorkspaceFiles.CreateContent("assets/logo.png", png);
        host.ImageHandler = (path, ct) => Task.FromResult(new WorkspaceImageResult(true, path, png, "image/png", string.Empty));
        host.CopyImageHandler = (_, _) => WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.Unsupported, "no clipboard");
        host.CopyFileHandler = (_, _) => WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.Denied, "denied");
        var (root, store, _) = Mount(host, ["--tool", "files"]);

        OpenFile(root, store, "assets/logo.png");
        WaitUntil(() => store.PreviewImageDataUrl.Value.Length > 0 && store.PreviewImageBytes.Value.Length > 0 && !store.ImagePreviewLoading.Value);
        Frames(root, 3);

        Assert.True(Click(root, Assert.Single(ByClass(root, "files-copy-image-btn"))));
        WaitUntil(() => host.CopyImageCalls == 1);
        Frames(root, 2);
        Assert.Contains("当前环境不支持系统剪贴板", store.Toast.Value);
        Assert.Equal("warn", store.ToastKind.Value);
        Assert.NotEmpty(store.PreviewImageDataUrl.Value);

        Assert.True(Click(root, Assert.Single(ByClass(root, "files-copy-file-btn"))));
        WaitUntil(() => host.CopyFileCalls == 1);
        Frames(root, 2);
        Assert.Contains("没有权限访问该文件", store.Toast.Value);
        Assert.Equal("warn", store.ToastKind.Value);

        host.CopyImageHandler = (_, _) => WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.DecodeFailed, "bad image");
        Assert.True(Click(root, Assert.Single(ByClass(root, "files-copy-image-btn"))));
        WaitUntil(() => host.CopyImageCalls == 2);
        Frames(root, 2);
        Assert.Contains("图片解码失败", store.Toast.Value);

        host.CopyFileHandler = (_, _) => WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.NoFile, "missing");
        Assert.True(Click(root, Assert.Single(ByClass(root, "files-copy-file-btn"))));
        WaitUntil(() => host.CopyFileCalls == 2);
        Frames(root, 2);
        Assert.Contains("不存在", store.Toast.Value);

        // 宿主未实现剪贴板能力（Headless / 浏览器）：安全降级为不支持提示。
        var plainInner = MakeHost();
        plainInner.Entries.Add(new WorkspaceFileEntry("assets/logo.png", "logo.png", false, png.Length, "Image"));
        plainInner.Contents["assets/logo.png"] = WorkspaceFiles.CreateContent("assets/logo.png", png);
        plainInner.ImageHandler = (path, ct) => Task.FromResult(new WorkspaceImageResult(true, path, png, "image/png", string.Empty));
        var (plainRoot, plainStore, _) = Mount(new NoClipboardHost(plainInner), ["--tool", "files"]);
        OpenFile(plainRoot, plainStore, "assets/logo.png");
        WaitUntil(() => plainStore.PreviewImageDataUrl.Value.Length > 0 && !plainStore.ImagePreviewLoading.Value);
        Frames(plainRoot, 3);
        Assert.True(Click(plainRoot, Assert.Single(ByClass(plainRoot, "files-copy-image-btn"))));
        WaitUntil(() => plainStore.Toast.Value.Contains("当前环境不支持系统剪贴板", StringComparison.Ordinal));
        Frames(plainRoot, 2);
        Assert.Equal("warn", plainStore.ToastKind.Value);
        Assert.True(Click(plainRoot, Assert.Single(ByClass(plainRoot, "files-copy-file-btn"))));
        WaitUntil(() => plainStore.Toast.Value.Contains("当前环境不支持系统剪贴板", StringComparison.Ordinal));
    }

    [Fact]
    public void CtrlSShortcut_SavesCurrentDraft()
    {
        var host = MakeHost();
        var (root, store, _) = Mount(host, ["--tool", "files"]);
        OpenFile(root, store, "README.md");
        BeginEditViaUi(root, store);
        TypeDraft(root, store, "# Saved by shortcut");
        Assert.True(store.IsDirty.Value);

        var inputEl = Assert.IsType<InputElement>(Assert.Single(ByClass(root, "files-editor-input")));
        Assert.True(inputEl.Focus());
        Frames(root, 2);
        var raw = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyS, KeyModifiers.Control, false, 0, TimeSpan.Zero, "s");
        root.Input.DispatchKey(in raw, "s");
        WaitUntil(() => host.WriteCalls == 1 && !store.IsSaving.Value);
        Frames(root, 2);

        Assert.Equal("# Saved by shortcut", host.Writes[0].Content);
        Assert.False(store.IsDirty.Value);
        Assert.Equal("# Saved by shortcut", store.SelectedFileContent.Value!.Text);
    }

    [Fact]
    public async Task Store_SaveEdit_NoOpWhenNotEditing_AndDirtyTracksDraft()
    {
        var host = MakeHost();
        var (root, store, _) = Mount(host, ["--tool", "files"]);
        Assert.False(await store.SaveEditAsync());
        OpenFile(root, store, "README.md");
        store.BeginEdit();
        Assert.True(store.IsEditing.Value);
        Assert.Equal(string.Empty, store.SaveError.Value);
        store.UpdateDraft("changed");
        Assert.True(store.IsDirty.Value);
        // 改回原内容后脏状态恢复为 false
        store.UpdateDraft("# Hello\n\nworld");
        Assert.False(store.IsDirty.Value);
        store.CancelEdit();
        Assert.False(store.IsEditing.Value);
    }
}
