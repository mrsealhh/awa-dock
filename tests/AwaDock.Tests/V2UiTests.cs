using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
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

public sealed class V2UiTests
{
    sealed class DocPreviewHost : IHostServices, IWorkspaceDocumentHost
    {
        readonly DemoHostServices _inner = new("FakeDesktop", @"C:\fake\workspace");
        public byte[] Docx { get; } = MakeDocx();

        static byte[] MakeDocx()
        {
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                var entry = zip.CreateEntry("word/document.xml");
                using var s = entry.Open();
                byte[] data = Encoding.UTF8.GetBytes("""<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>Hello AwaDock</w:t></w:r></w:p></w:body></w:document>""");
                s.Write(data, 0, data.Length);
            }
            return ms.ToArray();
        }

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
        public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) => Task.FromResult(false);
        public void ExitForRestart() { }
        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) =>
            Task.FromResult(new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "unsupported"));
        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<WorkspaceFileEntry>>(new[] { new WorkspaceFileEntry("docs/report.docx", "report.docx", false, Docx.Length, "Binary") });
        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) =>
            Task.FromResult(WorkspaceFiles.CreateContent(relativePath, Docx));
        public Task<WorkspaceDocumentReadResult> ReadWorkspaceDocumentAsync(string workspace, string relativePath, CancellationToken ct) =>
            Task.FromResult(string.Equals(relativePath, "docs/report.docx", StringComparison.OrdinalIgnoreCase)
                ? new WorkspaceDocumentReadResult(true, relativePath, Docx, Docx.Length, string.Empty)
                : new WorkspaceDocumentReadResult(false, relativePath, Array.Empty<byte>(), 0, "not found"));
    }

    sealed class UnsignedLibraryHost : IHostServices, ICapabilityLibraryHost
    {
        readonly DemoHostServices _inner = new("Unsigned", @"C:\fake\workspace");
        public int InstallCalls;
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
        public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) => Task.FromResult(false);
        public void ExitForRestart() { }
        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) =>
            Task.FromResult(new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "unsupported"));
        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) => _inner.ListWorkspaceFilesAsync(workspace, ct);
        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) => _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);
        public Task<CapabilityCatalogResult> LoadCatalogAsync(string? catalogUrl, CancellationToken ct) =>
            Task.FromResult(new CapabilityCatalogResult(true, CapabilityLibrary.DemoCatalog, string.Empty, "https://example.test/catalog.json", false, CatalogTrustResult.Unsigned()));
        public Task<CapabilityInstallResult> InstallPackAsync(string workspace, CapabilityPack pack, string? catalogBaseUrl, IProgress<CapabilityDownloadProgress>? progress, CancellationToken ct)
        {
            InstallCalls++;
            var entry = new InstalledCapability(pack.Id, pack.Version, pack.Name, pack.Kind, "now", Array.Empty<string>(), pack.Mcp?.Name ?? string.Empty, pack.Plugin, pack.Mcp);
            return Task.FromResult(new CapabilityInstallResult(true, entry, new[] { entry }, string.Empty, "ok"));
        }
        public Task<CapabilityUninstallResult> UninstallPackAsync(string workspace, string packId, CancellationToken ct) =>
            Task.FromResult(new CapabilityUninstallResult(true, Array.Empty<InstalledCapability>(), string.Empty, "ok"));
        public Task<IReadOnlyList<InstalledCapability>> ListInstalledAsync(string workspace, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<InstalledCapability>>(Array.Empty<InstalledCapability>());
    }

    static (UIRoot Root, AppStore Store) Mount(IHostServices host, string[]? args = null)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, host);
        if (args is not null) store.ApplyStartArgs(args);
        var root = new UIRoot();
        root.Mount(new MainView { Store = store });
        for (int i = 0; i < 3; i++) root.RunFrame();
        return (root, store);
    }

    static IEnumerable<Element> All(Element root)
    {
        foreach (var child in root.ElementChildren)
        {
            yield return child;
            foreach (var d in All(child)) yield return d;
        }
    }

    static List<Element> ByClass(UIRoot root, string cls) => All(root.RootElement).Where(e => e.Classes.Contains(cls)).ToList();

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

    static void WaitUntil(UIRoot root, Func<bool> condition, int timeoutMs = 3000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs && !condition())
        {
            Thread.Sleep(15);
            root.RunFrame();
        }
        Assert.True(condition());
    }

    [Fact]
    public async Task SupportBundle_ZipTabSave_WritesArchiveToHost()
    {
        var host = new DemoHostServices("Headless");
        var (root, store) = Mount(host, ["--bottom"]);
        try
        {
            store.LogDiagnostic(LogLevel.Error, "agent", "失败", "token=abcdef123456 password=\"hunter2\"", "s1");
            Assert.True(root.Input.DispatchClick(Assert.Single(ByClass(root, "diag-tab"))));
            Frames(root);
            Assert.True(root.Input.DispatchClick(Assert.Single(ByClass(root, "diag-support-btn"))));
            Frames(root);
            var zipTab = Assert.Single(ByClass(root, "diag-support-tab-zip"));
            Assert.True(root.Input.DispatchClick(zipTab));
            Frames(root);
            Assert.Equal(AppStore.SupportBundleModeZip, store.SupportBundleMode.Value);
            Assert.Contains("manifest.json", store.SupportBundlePreview.Value);
            Assert.Contains("已脱敏", store.SupportBundleRedaction.Value);
            Assert.Contains("敏感字段", store.SupportBundleRedaction.Value);
            Assert.Contains("高熵", store.SupportBundleRedaction.Value);
            Assert.DoesNotContain("hunter2", store.SupportBundlePreview.Value + store.SupportBundleRedaction.Value);

            Assert.True(root.Input.DispatchClick(Assert.Single(ByClass(root, "diag-support-save"))));
            WaitUntil(root, () => store.SupportBundleSavedPath.Value.Length > 0);
            Assert.StartsWith("support/", store.SupportBundleSavedPath.Value);
            Assert.EndsWith(".zip", store.SupportBundleSavedPath.Value);
            var saved = Assert.Single(host.SavedSupportFiles);
            Assert.EndsWith(".zip", saved.Key);
            using var archive = new ZipArchive(new MemoryStream(saved.Value), ZipArchiveMode.Read);
            Assert.Equal(new[] { "bundle.md", "bundle.json", "manifest.json" }, archive.Entries.Select(e => e.FullName).ToArray());
            Frames(root, 3);
            Assert.Contains("已保存", TreeText(root.RootElement));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void ToolHubPanel_RendersGatewaySectionAndSnippet()
    {
        var (root, store) = Mount(new DemoHostServices("Headless"), ["--tool", "tools"]);
        try
        {
            WaitUntil(root, () => store.ToolHubLoaded.Value);
            WaitUntil(root, () => store.ToolHubGatewaySnippet.Value.Length > 0);
            Assert.Contains("本地工具网关（MCP stdio）", TreeText(root.RootElement));
            Assert.Contains("tool-gateway", store.ToolHubGatewayCommand.Value);
            Assert.Contains("awadock-tool-gateway", store.ToolHubGatewaySnippet.Value);
            Assert.Single(ByClass(root, "toolhub-gateway"));
            Assert.Single(ByClass(root, "toolhub-gateway-copy"));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void FilesPanel_DocumentPreview_RendersParsedDocxCard()
    {
        var host = new DocPreviewHost();
        var (root, store) = Mount(host, ["--fresh", "--tool", "files"]);
        try
        {
            WaitUntil(root, () => ByClass(root, "files-row").Count == 1);
            Assert.True(root.Input.DispatchClick(ByClass(root, "files-row")[0]));
            WaitUntil(root, () => store.PreviewDocument.Value is not null && !store.DocumentPreviewLoading.Value);
            Assert.Equal(DocumentPreviewKind.Docx, store.PreviewDocument.Value!.Kind);
            Assert.Contains("Hello AwaDock", store.PreviewDocument.Value.Text);
            Frames(root);
            Assert.Single(ByClass(root, "files-doc-preview"));
            Assert.Contains("Word 文档", TreeText(root.RootElement));
            Assert.Contains("Hello AwaDock", TreeText(root.RootElement));
            Assert.Contains("不执行任何宏", TreeText(root.RootElement));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task UnsignedCatalog_RequiresExplicitAcknowledgment_BeforeInstall()
    {
        var host = new UnsignedLibraryHost();
        var store = new AppStore { SkipDemoDelay = true };
        try
        {
            store.AttachPreferences(null, host);
            store.EnsureToolHubLoaded();
            await store.EnsureCapabilityLibraryLoadedAsync();
            Assert.Equal(CatalogTrustStatus.Unsigned, store.CapabilityCatalogTrust.Value!.Status);
            Assert.True(store.CatalogTrustNeedsAck);
            string packId = CapabilityLibrary.DemoCatalog.Packs[0].Id;
            Assert.False(await store.InstallCapabilityAsync(packId));
            Assert.Equal(0, host.InstallCalls);
            Assert.Contains("签名", store.CapabilityError.Value);

            store.AcknowledgeCatalogTrust();
            Assert.False(store.CatalogTrustNeedsAck);
            Assert.True(await store.InstallCapabilityAsync(packId));
            Assert.Equal(1, host.InstallCalls);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void SettingsDialog_UsesCategoryTabs_AndOnlyActivePaneVisible()
    {
        var (root, store) = Mount(new DemoHostServices("Headless"));
        try
        {
            store.OpenDialog("settings");
            Frames(root, 3);
            var tabs = ByClass(root, "settings-tab");
            Assert.Equal(6, tabs.Count);
            Assert.Contains("外观与界面", TreeText(root.RootElement));
            Assert.Contains("工作区与 Agent", TreeText(root.RootElement));
            Assert.Contains("模型与账户", TreeText(root.RootElement));
            Assert.Contains("软件更新", TreeText(root.RootElement));
            var panes = ByClass(root, "settings-pane");
            Assert.Equal(6, panes.Count);
            Assert.Single(panes.Where(p => p.Classes.Contains("is-active")));
            var updateTab = tabs.First(t => TreeText(t).Contains("软件更新"));
            Assert.True(root.Input.DispatchClick(updateTab));
            Frames(root, 3);
            Assert.Single(panes.Where(p => p.Classes.Contains("is-active")));
            var active = panes.Single(p => p.Classes.Contains("is-active"));
            Assert.True(active.Classes.Contains("is-active"));
            // 激活的更新面板包含更新卡片
            Assert.NotEmpty(TreeText(active).Trim());
            Assert.Contains("软件更新", TreeText(active));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void ExtensionsLibrary_ShowsVerifiedDemoCatalogTrust_AndTrustedKeys()
    {
        var host = new DemoHostServices("Headless");
        var (root, store) = Mount(host, ["--tool", "extensions"]);
        try
        {
            Assert.True(root.Input.DispatchClick(Assert.Single(ByClass(root, "extensions-tab-library"))));
            WaitUntil(root, () => store.CapabilityLibraryLoaded.Value && !store.CapabilityCatalogLoading.Value);
            Frames(root);
            Assert.NotNull(store.CapabilityCatalogTrust.Value);
            Assert.Equal(CatalogTrustStatus.Verified, store.CapabilityCatalogTrust.Value!.Status);
            Assert.NotEmpty(store.CatalogTrustKeys.Value);
            Assert.Contains("目录签名已验证", TreeText(root.RootElement));
            Assert.Single(ByClass(root, "lib-trust-banner"));
            Assert.Single(ByClass(root, "lib-trust-panel"));
        }
        finally { store.Dispose(); }
    }
}
