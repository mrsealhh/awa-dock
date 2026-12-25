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

public sealed class CapabilityLibraryTests
{
    sealed class FakeLibraryHost : IHostServices, IExtensionsHost, ICapabilityLibraryHost
    {
        readonly DemoHostServices _inner = new("FakeLibrary", @"C:\fake\workspace");

        public List<CapabilityPack> Packs { get; set; } = CapabilityLibrary.DemoCatalog.Packs.ToList();
        public List<InstalledCapability> Installed { get; } = new();
        public int LoadCatalogCalls;
        public int InstallCalls;
        public int UninstallCalls;
        public int LoadExtensionsCalls;
        public int SaveExtensionsCalls;
        public string LastCatalogUrl = string.Empty;
        public string LastInstallWorkspace = string.Empty;
        public CapabilityPack? LastInstalledPack;

        public Func<string?, CancellationToken, Task<CapabilityCatalogResult>>? LoadCatalogHandler;
        public Func<string, CapabilityPack, string?, IProgress<CapabilityDownloadProgress>?, CancellationToken, Task<CapabilityInstallResult>>? InstallHandler;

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

        public Task<ExtensionsSnapshot> LoadExtensionsAsync(string workspace, CancellationToken ct)
        {
            Interlocked.Increment(ref LoadExtensionsCalls);
            string ws = string.IsNullOrWhiteSpace(workspace) ? DefaultWorkspace : workspace;
            return Task.FromResult(new ExtensionsSnapshot(
                ExtensionsCatalog.ConfigPathFor(ws),
                true,
                Array.Empty<McpServer>(),
                Array.Empty<ExtensionSkill>(),
                Array.Empty<ExtensionPlugin>(),
                string.Empty));
        }

        public Task<ExtensionsMutationResult> SaveExtensionsAsync(string workspace, ExtensionsConfigMutation mutation, CancellationToken ct)
        {
            Interlocked.Increment(ref SaveExtensionsCalls);
            string ws = string.IsNullOrWhiteSpace(workspace) ? DefaultWorkspace : workspace;
            var snap = new ExtensionsSnapshot(ExtensionsCatalog.ConfigPathFor(ws), true, Array.Empty<McpServer>(), Array.Empty<ExtensionSkill>(), Array.Empty<ExtensionPlugin>(), string.Empty);
            return Task.FromResult(new ExtensionsMutationResult(true, snap, string.Empty, "ok"));
        }

        public Task<CapabilityCatalogResult> LoadCatalogAsync(string? catalogUrl, CancellationToken ct)
        {
            Interlocked.Increment(ref LoadCatalogCalls);
            string url = (catalogUrl ?? string.Empty).Trim();
            LastCatalogUrl = url;
            if (LoadCatalogHandler is not null) return LoadCatalogHandler(catalogUrl, ct);
            if (url.Length == 0)
                return Task.FromResult(new CapabilityCatalogResult(true, new CapabilityCatalog("1", "Fake", "2026-12-25", Packs.ToList()), string.Empty, string.Empty, true));
            return Task.FromResult(new CapabilityCatalogResult(true, new CapabilityCatalog("1", "Fake Remote", "2026-12-25", Packs.ToList()), string.Empty, url, false));
        }

        public CapabilityInstallResult SuccessInstall(string workspace, CapabilityPack pack, string message = "")
        {
            var files = pack.Files?.Select(f => f.RelativePath).ToArray() ?? Array.Empty<string>();
            var entry = new InstalledCapability(
                pack.Id,
                pack.Version,
                pack.Name,
                pack.Kind,
                DateTimeOffset.UtcNow.ToString("O"),
                files,
                pack.Mcp?.Name ?? string.Empty,
                pack.Plugin,
                pack.Mcp);
            Installed.RemoveAll(i => string.Equals(i.Id, pack.Id, StringComparison.OrdinalIgnoreCase));
            Installed.Add(entry);
            return new CapabilityInstallResult(true, entry, Installed.ToList(), string.Empty,
                string.IsNullOrWhiteSpace(message) ? "已安装能力：" + pack.Name + " v" + pack.Version : message);
        }

        public Task<CapabilityInstallResult> InstallPackAsync(string workspace, CapabilityPack pack, string? catalogBaseUrl, IProgress<CapabilityDownloadProgress>? progress, CancellationToken ct)
        {
            Interlocked.Increment(ref InstallCalls);
            LastInstallWorkspace = workspace;
            LastInstalledPack = pack;
            if (InstallHandler is not null) return InstallHandler(workspace, pack, catalogBaseUrl, progress, ct);
            return Task.FromResult(SuccessInstall(workspace, pack));
        }

        public Task<CapabilityUninstallResult> UninstallPackAsync(string workspace, string packId, CancellationToken ct)
        {
            Interlocked.Increment(ref UninstallCalls);
            Installed.RemoveAll(i => string.Equals(i.Id, packId, StringComparison.OrdinalIgnoreCase));
            return Task.FromResult(new CapabilityUninstallResult(true, Installed.ToList(), string.Empty, "已卸载能力：" + packId));
        }

        public Task<IReadOnlyList<InstalledCapability>> ListInstalledAsync(string workspace, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<InstalledCapability>>(Installed.ToList());
    }

    sealed class NoLibraryHost : IHostServices, IExtensionsHost
    {
        readonly DemoHostServices _inner = new("NoLibrary", @"C:\fake\workspace");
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

        public Task<ExtensionsSnapshot> LoadExtensionsAsync(string workspace, CancellationToken ct)
        {
            string ws = string.IsNullOrWhiteSpace(workspace) ? DefaultWorkspace : workspace;
            return Task.FromResult(new ExtensionsSnapshot(ExtensionsCatalog.ConfigPathFor(ws), true, Array.Empty<McpServer>(), Array.Empty<ExtensionSkill>(), Array.Empty<ExtensionPlugin>(), string.Empty));
        }

        public Task<ExtensionsMutationResult> SaveExtensionsAsync(string workspace, ExtensionsConfigMutation mutation, CancellationToken ct) =>
            Task.FromResult(new ExtensionsMutationResult(false, ExtensionsSnapshot.Empty(ExtensionsCatalog.ConfigPathFor(workspace)), "unsupported", string.Empty));
    }

    static (UIRoot Root, AppStore Store, MainView View) MountReady(IHostServices host, string[]? args = null)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, host);
        if (args is not null) store.ApplyStartArgs(args);
        var root = new UIRoot();
        var view = new MainView { Store = store };
        root.Mount(view);
        Frames(root, 3);
        WaitUntil(root, () => !store.ExtensionsLoading.Value);
        return (root, store, view);
    }

    static void Frames(UIRoot root, int count = 3)
    {
        for (int i = 0; i < count; i++) root.RunFrame();
    }

    static void WaitUntil(UIRoot root, Func<bool> condition, int timeoutMs = 3000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
        {
            Thread.Sleep(10);
            root.RunFrame();
        }
        Assert.True(condition(), "condition not met within timeout");
        Frames(root, 2);
    }

    static IEnumerable<Element> All(Element root)
    {
        foreach (var child in root.ElementChildren)
        {
            yield return child;
            foreach (var d in All(child)) yield return d;
        }
    }

    static List<Element> ByClass(UIRoot root, string cls) => ByClass(root.RootElement, cls);

    static List<Element> ByClass(Element root, string cls) =>
        All(root).Where(e => e.Classes.Contains(cls)).ToList();

    static Element One(UIRoot root, string cls) => Assert.Single(ByClass(root, cls));

    static Element RowWith(UIRoot root, string rowCls, string text) =>
        ByClass(root, rowCls).First(r => TreeText(r).Contains(text, StringComparison.Ordinal));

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

    static void OpenLibrary(UIRoot root, AppStore store, FakeLibraryHost host)
    {
        var tab = Assert.Single(ByClass(root, "extensions-tab-library"));
        Assert.True(Click(root, tab));
        WaitUntil(root, () => store.CapabilityLibraryLoaded.Value && !store.CapabilityCatalogLoading.Value);
        Assert.Equal("library", store.ExtensionsTab.Value);
        Assert.True(host.LoadCatalogCalls >= 1);
    }

    // ---------------------------------------------------------------- UI tests

    [Fact]
    public void LibraryTab_RendersPacks_AndSupportsSearchAndKindFilters()
    {
        var host = new FakeLibraryHost();
        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        Assert.Equal(4, ByClass(root, "extensions-tab").Count);
        Assert.Equal("0", ByClass(root, "extensions-tab-library").Single().ElementChildren.First(c => c.Classes.Contains("extensions-tab-count")).TextContent.Trim());
        OpenLibrary(root, store, host);

        Assert.Contains("is-on", One(root, "extensions-tab-library").Classes);
        Assert.Contains("ext-tab-library", One(root, "extensions-tab-library").Classes);
        Assert.Equal(CapabilityLibrary.DemoCatalog.Packs.Count, ByClass(root, "lib-pack").Count);
        Assert.Equal(CapabilityLibrary.DemoCatalog.Packs.Count.ToString(), ByClass(root, "extensions-tab-library").Single().ElementChildren.First(c => c.Classes.Contains("extensions-tab-count")).TextContent.Trim());
        var text = TreeText(root);
        Assert.Contains("Filesystem MCP", text);
        Assert.Contains("Context7", text);
        Assert.Contains("能力库", text);
        Assert.Contains("SHA-256", text);
        Assert.Contains("不执行脚本", text);
        Assert.Single(ByClass(root, "lib-url-input"));
        Assert.Single(ByClass(root, "lib-search"));
        Assert.Empty(ByClass(root, "lib-installed-badge"));

        // 搜索：按名称 / 描述 / 标签过滤
        TypeInto(root, One(root, "lib-search"), "review");
        Assert.Equal("review", store.CapabilityLibraryQuery.Value);
        Assert.Single(ByClass(root, "lib-pack"));
        Assert.Contains("Code Review", TreeText(One(root, "lib-pack")));
        Assert.Empty(ByClass(root, "lib-empty-filter"));

        // 无匹配结果显示空状态
        TypeInto(root, One(root, "lib-search"), "zzz-not-exist");
        Assert.Empty(ByClass(root, "lib-pack"));
        Assert.Single(ByClass(root, "lib-empty-filter"));
        Assert.Contains("没有匹配的能力包", TreeText(One(root, "lib-empty-filter")));

        // 清空搜索并切换类型筛选
        store.SetCapabilityLibraryQuery(string.Empty);
        Frames(root, 2);
        Assert.Equal(CapabilityLibrary.DemoCatalog.Packs.Count, ByClass(root, "lib-pack").Count);

        Assert.True(Click(root, One(root, "lib-kind-mcp")));
        Assert.Contains("is-on", One(root, "lib-kind-mcp").Classes);
        Assert.Equal(2, ByClass(root, "lib-pack").Count);
        Assert.All(ByClass(root, "lib-pack"), row => Assert.Contains("MCP", TreeText(row)));

        Assert.True(Click(root, One(root, "lib-kind-skill")));
        Assert.Equal(4, ByClass(root, "lib-pack").Count);
        Assert.Contains("Code Review 技能", TreeText(root));
        Assert.Contains("故障演练能力包", TreeText(root));

        Assert.True(Click(root, One(root, "lib-kind-plugin")));
        Assert.Single(ByClass(root, "lib-pack"));
        Assert.Contains("OpenCode Notify", TreeText(root));

        Assert.True(Click(root, One(root, "lib-kind-all")));
        Assert.Equal(CapabilityLibrary.DemoCatalog.Packs.Count, ByClass(root, "lib-pack").Count);
        Assert.Contains("显示 " + CapabilityLibrary.DemoCatalog.Packs.Count + " / 共 " + CapabilityLibrary.DemoCatalog.Packs.Count + " 个能力包 · 已安装 0 个", TreeText(root));
    }

    [Fact]
    public async Task InstallAndUninstall_ShowsProgressBusyGuardBadgeAndRefreshesExtensions()
    {
        var gate = new TaskCompletionSource<CapabilityInstallResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = new FakeLibraryHost();
        var pack = host.Packs.Single(p => p.Id == "code-review-skill");
        host.InstallHandler = async (ws, p, baseUrl, progress, ct) =>
        {
            progress?.Report(new CapabilityDownloadProgress(p.Id, "下载中", ".opencode/skills/code-review/SKILL.md", 42, 420, 1000));
            return await gate.Task.ConfigureAwait(false);
        };
        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        OpenLibrary(root, store, host);
        int extensionsBefore = host.LoadExtensionsCalls;

        var row = RowWith(root, "lib-pack", "Code Review 技能");
        Assert.True(Click(root, ByClass(row, "lib-install-btn").Single()));
        WaitUntil(root, () => store.CapabilityBusyId.Value == "code-review-skill");
        Assert.Equal(1, host.InstallCalls);
        Assert.Equal(@"C:\fake\workspace", host.LastInstallWorkspace);
        Assert.Same(pack, host.LastInstalledPack);
        Assert.Single(ByClass(root, "lib-progress"));
        Assert.Contains("42%", TreeText(One(root, "lib-progress")));
        Assert.Contains("正在下载", TreeText(One(root, "lib-progress")));
        Assert.Contains("is-disabled", ByClass(RowWith(root, "lib-pack", "Code Review 技能"), "lib-install-btn").Single().Classes);

        // 忙时守卫：直接调用与点击都不会触发新的宿主调用
        Assert.False(await store.InstallCapabilityAsync("filesystem-mcp"));
        Assert.False(await store.UninstallCapabilityAsync("code-review-skill"));
        Assert.Equal(1, host.InstallCalls);
        Assert.Equal(0, host.UninstallCalls);
        Assert.Contains("已有能力操作正在进行", store.CapabilityError.Value);
        Assert.Equal(1, host.InstallCalls);

        gate.SetResult(host.SuccessInstall(@"C:\fake\workspace", pack, "已安装能力：Code Review 技能 v1.0.0"));
        WaitUntil(root, () => store.CapabilityBusyId.Value.Length == 0 && host.LoadExtensionsCalls > extensionsBefore);
        Assert.Single(store.InstalledCapabilities.Value);
        Assert.Equal("code-review-skill", store.InstalledCapabilities.Value[0].Id);
        Assert.Contains("已安装能力：Code Review 技能", store.CapabilityMessage.Value);
        var installedRow = RowWith(root, "lib-pack", "Code Review 技能");
        Assert.Contains("is-installed", installedRow.Classes);
        Assert.Single(ByClass(installedRow, "lib-installed-badge"));
        Assert.Empty(ByClass(installedRow, "lib-install-btn"));
        Assert.Single(ByClass(installedRow, "lib-uninstall-btn"));
        Assert.Empty(ByClass(root, "lib-progress"));
        Assert.Contains("已安装 1 个", TreeText(root));
        Assert.Contains("已安装能力：Code Review 技能", TreeText(root));

        // 重复安装被守卫
        Assert.False(await store.InstallCapabilityAsync("code-review-skill"));
        Assert.Equal(1, host.InstallCalls);

        // 卸载
        int beforeUninstallReload = host.LoadExtensionsCalls;
        Assert.True(Click(root, ByClass(RowWith(root, "lib-pack", "Code Review 技能"), "lib-uninstall-btn").Single()));
        WaitUntil(root, () => host.UninstallCalls == 1 && store.CapabilityBusyId.Value.Length == 0 && host.LoadExtensionsCalls > beforeUninstallReload);
        Assert.Empty(store.InstalledCapabilities.Value);
        var uninstalledRow = RowWith(root, "lib-pack", "Code Review 技能");
        Assert.Empty(ByClass(uninstalledRow, "lib-installed-badge"));
        Assert.Empty(ByClass(uninstalledRow, "lib-uninstall-btn"));
        Assert.Single(ByClass(uninstalledRow, "lib-install-btn"));
        Assert.Contains("已卸载能力：code-review-skill", store.CapabilityMessage.Value);
        Assert.Contains("已卸载能力：code-review-skill", TreeText(root));
    }

    [Fact]
    public void DemoHost_EndToEnd_InstallUninstallAndBrokenPackKeepsUiUsable()
    {
        var host = new DemoHostServices("Browser");
        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        var tab = Assert.Single(ByClass(root, "extensions-tab-library"));
        Assert.True(Click(root, tab));
        WaitUntil(root, () => store.CapabilityLibraryLoaded.Value && !store.CapabilityCatalogLoading.Value);
        Assert.Equal(CapabilityLibrary.DemoCatalog.Packs.Count, ByClass(root, "lib-pack").Count);

        // 安装 MCP 包：更新演示扩展快照
        var fsRow = RowWith(root, "lib-pack", "Filesystem MCP");
        Assert.True(Click(root, ByClass(fsRow, "lib-install-btn").Single()));
        WaitUntil(root, () => store.CapabilityBusyId.Value.Length == 0 && store.CapabilityMessage.Value.Contains("Filesystem MCP"));
        Assert.Contains(store.Extensions.Value!.McpServers, s => s.Name == "filesystem-mcp" && s.Transport == "local");
        Assert.Contains(store.InstalledCapabilities.Value, i => i.Id == "filesystem-mcp");
        Assert.Single(ByClass(RowWith(root, "lib-pack", "Filesystem MCP"), "lib-installed-badge"));

        // 故障演练包：显示错误但界面仍可用
        var brokenRow = RowWith(root, "lib-pack", "故障演练能力包");
        Assert.True(Click(root, ByClass(brokenRow, "lib-install-btn").Single()));
        WaitUntil(root, () => store.CapabilityError.Value.Contains("演示故障") && store.CapabilityBusyId.Value.Length == 0);
        Assert.Single(ByClass(root, "lib-error"));
        Assert.Contains("演示故障", TreeText(One(root, "lib-error")));
        Assert.DoesNotContain(store.InstalledCapabilities.Value, i => i.Id == "broken-demo-skill");
        Assert.Single(ByClass(RowWith(root, "lib-pack", "故障演练能力包"), "lib-install-btn"));
        Assert.Equal(CapabilityLibrary.DemoCatalog.Packs.Count, ByClass(root, "lib-pack").Count);

        // 安装 Skill 包与插件包
        var skillRow = RowWith(root, "lib-pack", "Code Review 技能");
        Assert.True(Click(root, ByClass(skillRow, "lib-install-btn").Single()));
        WaitUntil(root, () => store.CapabilityBusyId.Value.Length == 0 && store.InstalledCapabilities.Value.Any(i => i.Id == "code-review-skill"));
        Assert.Contains(store.Extensions.Value!.Skills, s => s.Path == ".opencode/skills/code-review/SKILL.md");

        var pluginRow = RowWith(root, "lib-pack", "OpenCode Notify 插件");
        Assert.True(Click(root, ByClass(pluginRow, "lib-install-btn").Single()));
        WaitUntil(root, () => store.CapabilityBusyId.Value.Length == 0 && store.InstalledCapabilities.Value.Any(i => i.Id == "opencode-notify"));
        Assert.Contains(store.Extensions.Value!.Plugins, p => p.Name == "opencode-notify" && p.Enabled);

        // 卸载 MCP 与 Skill
        Assert.True(Click(root, ByClass(RowWith(root, "lib-pack", "Filesystem MCP"), "lib-uninstall-btn").Single()));
        WaitUntil(root, () => store.CapabilityBusyId.Value.Length == 0 && !store.InstalledCapabilities.Value.Any(i => i.Id == "filesystem-mcp"));
        Assert.DoesNotContain(store.Extensions.Value!.McpServers, s => s.Name == "filesystem-mcp");

        Assert.True(Click(root, ByClass(RowWith(root, "lib-pack", "Code Review 技能"), "lib-uninstall-btn").Single()));
        WaitUntil(root, () => store.CapabilityBusyId.Value.Length == 0 && !store.InstalledCapabilities.Value.Any(i => i.Id == "code-review-skill"));
        Assert.DoesNotContain(store.Extensions.Value!.Skills, s => s.Path == ".opencode/skills/code-review/SKILL.md");
    }

    [Fact]
    public async Task DemoHost_LibraryApi_CoversCatalogInstallUninstallAndFailure()
    {
        var host = new DemoHostServices("Browser");
        var builtIn = await host.LoadCatalogAsync("", CancellationToken.None);
        Assert.True(builtIn.Ok);
        Assert.True(builtIn.BuiltIn);
        Assert.NotNull(builtIn.Catalog);
        Assert.Equal(CapabilityLibrary.DemoCatalog.Packs.Count, builtIn.Catalog!.Packs.Count);

        var badUrl = await host.LoadCatalogAsync("http://example.com/catalog.json", CancellationToken.None);
        Assert.False(badUrl.Ok);
        Assert.Contains("HTTPS", badUrl.Error);

        var remote = await host.LoadCatalogAsync("https://example.com/catalog.json", CancellationToken.None);
        Assert.False(remote.Ok);
        Assert.Contains("不访问网络", remote.Error);

        const string ws = @"C:\demo-library";
        Assert.Empty(await host.ListInstalledAsync(ws, CancellationToken.None));

        var broken = builtIn.Catalog.Packs.Single(p => p.Id == "broken-demo-skill");
        var progress = new List<CapabilityDownloadProgress>();
        var brokenResult = await host.InstallPackAsync(ws, broken, null, new SyncProgress(progress.Add), CancellationToken.None);
        Assert.False(brokenResult.Ok);
        Assert.Contains("演示故障", brokenResult.Error);
        Assert.NotEmpty(progress);
        Assert.Empty(await host.ListInstalledAsync(ws, CancellationToken.None));

        var fsPack = builtIn.Catalog.Packs.Single(p => p.Id == "filesystem-mcp");
        var fs = await host.InstallPackAsync(ws, fsPack, null, new SyncProgress(progress.Add), CancellationToken.None);
        Assert.True(fs.Ok);
        Assert.Equal("filesystem-mcp", fs.Installed!.Id);
        Assert.Contains("filesystem-mcp", (await host.ListInstalledAsync(ws, CancellationToken.None)).Select(i => i.Id));
        Assert.Contains((await host.LoadExtensionsAsync(ws, CancellationToken.None)).McpServers, s => s.Name == "filesystem-mcp");
        Assert.Contains(progress, p => p.Phase == "写入中" && p.Percent == 100);

        var uninstalled = await host.UninstallPackAsync(ws, "filesystem-mcp", CancellationToken.None);
        Assert.True(uninstalled.Ok);
        Assert.Empty(uninstalled.InstalledList);
        Assert.Empty(await host.ListInstalledAsync(ws, CancellationToken.None));
        Assert.DoesNotContain((await host.LoadExtensionsAsync(ws, CancellationToken.None)).McpServers, s => s.Name == "filesystem-mcp");

        var missing = await host.UninstallPackAsync(ws, "not-installed", CancellationToken.None);
        Assert.False(missing.Ok);
        Assert.Contains("未安装", missing.Error);

        var invalid = await host.InstallPackAsync(ws, fsPack with { Id = "Bad Id" }, null, null, CancellationToken.None);
        Assert.False(invalid.Ok);
        Assert.NotEqual(string.Empty, invalid.Error);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        bool canceled = false;
        try
        {
            _ = host.InstallPackAsync(ws, fsPack, null, null, cts.Token);
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }
        Assert.True(canceled);
    }

    sealed class SyncProgress : IProgress<CapabilityDownloadProgress>
    {
        readonly Action<CapabilityDownloadProgress> _handler;
        public SyncProgress(Action<CapabilityDownloadProgress> handler) => _handler = handler;
        public void Report(CapabilityDownloadProgress value) => _handler(value);
    }

    [Fact]
    public void CustomCatalogUrl_ValidatesShowsErrorsAndLoadsCustomCatalog()
    {
        var host = new FakeLibraryHost();
        var customPacks = new List<CapabilityPack>
        {
            new("custom-skill", "Custom Skill", "来自自定义目录的能力包", CapabilityKind.Skill, "1.0.0", "Tester", "", ["custom"], 42, new string('a', 64),
                [new CapabilityFile(".opencode/skills/custom/SKILL.md", "---\nname: custom\n---\n# Custom", "", new string('b', 64), 30)],
                null, ""),
        };
        host.LoadCatalogHandler = (url, ct) =>
        {
            string u = (url ?? string.Empty).Trim();
            if (u.Length == 0)
                return Task.FromResult(new CapabilityCatalogResult(true, CapabilityLibrary.DemoCatalog, string.Empty, string.Empty, true));
            if (u.Contains("fail", StringComparison.Ordinal))
                return Task.FromResult(new CapabilityCatalogResult(false, null, "加载能力目录失败：服务器返回 HTTP 500", u, false));
            return Task.FromResult(new CapabilityCatalogResult(true, new CapabilityCatalog("1", "Custom Catalog", "2026-12-25", customPacks), string.Empty, "https://example.com/catalog.json", false));
        };
        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        OpenLibrary(root, store, host);
        Assert.Equal(CapabilityLibrary.DemoCatalog.Packs.Count, ByClass(root, "lib-pack").Count);

        // 非法协议：内联报错、不调用宿主
        int callsBeforeInvalid = host.LoadCatalogCalls;
        TypeInto(root, One(root, "lib-url-input"), "http://insecure.example/catalog.json");
        Assert.True(Click(root, One(root, "lib-url-load")));
        WaitUntil(root, () => store.CapabilityCatalogError.Value.Length > 0);
        Assert.Contains("HTTPS", store.CapabilityCatalogError.Value);
        Assert.Single(ByClass(root, "lib-error"));
        Assert.Contains("HTTPS", TreeText(One(root, "lib-error")));
        Assert.Equal(callsBeforeInvalid, host.LoadCatalogCalls);
        Assert.Equal("all", store.CapabilityLibraryKindFilter.Value);

        // 远程目录失败：错误内联显示，目录置空但界面可用
        TypeInto(root, One(root, "lib-url-input"), "https://example.com/fail.json");
        Assert.True(Click(root, One(root, "lib-url-load")));
        WaitUntil(root, () => !store.CapabilityCatalogLoading.Value && store.CapabilityCatalogError.Value.Contains("HTTP 500"));
        Assert.Contains("HTTP 500", store.CapabilityCatalogError.Value);
        Assert.Contains("HTTP 500", TreeText(One(root, "lib-error")));
        Assert.Null(store.CapabilityCatalog.Value);
        Assert.Single(ByClass(root, "lib-empty"));
        Assert.Single(ByClass(root, "lib-url-reset"));

        // 远程目录成功：展示自定义能力包与加载成功消息
        TypeInto(root, One(root, "lib-url-input"), "https://example.com/catalog.json");
        Assert.True(Click(root, One(root, "lib-url-load")));
        WaitUntil(root, () => !store.CapabilityCatalogLoading.Value && store.CapabilityCatalog.Value?.Name == "Custom Catalog");
        Assert.Equal("https://example.com/catalog.json", store.CapabilityCatalogUrl.Value);
        Assert.Equal("https://example.com/catalog.json", host.LastCatalogUrl);
        Assert.Equal(string.Empty, store.CapabilityCatalogError.Value);
        Assert.Single(ByClass(root, "lib-pack"));
        Assert.Contains("Custom Skill", TreeText(root));
        Assert.Contains("已加载能力目录（1 个能力包）", store.CapabilityMessage.Value);
        Assert.Contains("已加载能力目录", TreeText(One(root, "lib-message")));

        // 恢复内置目录
        Assert.True(Click(root, One(root, "lib-url-reset")));
        WaitUntil(root, () => !store.CapabilityCatalogLoading.Value && store.CapabilityCatalog.Value?.Name == "AwaDock 演示能力目录");
        Assert.Equal(string.Empty, store.CapabilityCatalogUrl.Value);
        Assert.Equal(string.Empty, host.LastCatalogUrl);
        Assert.Equal(CapabilityLibrary.DemoCatalog.Packs.Count, ByClass(root, "lib-pack").Count);
        Assert.Empty(ByClass(root, "lib-url-reset"));
    }

    [Fact]
    public async Task BusyGuard_UnsupportedHost_AndWorkspaceReset_AreHandledCleanly()
    {
        // 不支持的宿主
        var (plainRoot, plainStore, _) = MountReady(new NoLibraryHost(), ["--tool", "extensions"]);
        Assert.False(plainStore.CanUseCapabilityLibrary);
        Assert.True(Click(plainRoot, Assert.Single(ByClass(plainRoot, "extensions-tab-library"))));
        WaitUntil(plainRoot, () => !plainStore.CapabilityCatalogLoading.Value);
        Assert.Contains("不支持能力库", plainStore.CapabilityCatalogError.Value);
        Assert.Single(ByClass(plainRoot, "lib-error"));
        Assert.Contains("当前宿主不支持能力库", TreeText(One(plainRoot, "lib-empty")));
        Assert.False(await plainStore.InstallCapabilityAsync("filesystem-mcp"));
        Assert.Contains("不支持能力库", plainStore.CapabilityError.Value);

        // 忙时守卫（扩展保存中 / 探测中）
        var host = new FakeLibraryHost();
        var gate = new TaskCompletionSource<CapabilityInstallResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.InstallHandler = async (ws, p, baseUrl, progress, ct) => await gate.Task.ConfigureAwait(false);
        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        OpenLibrary(root, store, host);
        var installTask = store.InstallCapabilityAsync("filesystem-mcp");
        WaitUntil(root, () => store.CapabilityBusyId.Value == "filesystem-mcp");
        Assert.False(await store.InstallCapabilityAsync("context7-mcp"));
        Assert.False(await store.UninstallCapabilityAsync("filesystem-mcp"));
        Assert.Equal(1, host.InstallCalls);
        Assert.Empty(host.Installed);
        gate.SetResult(host.SuccessInstall(@"C:\fake\workspace", host.Packs.Single(p => p.Id == "filesystem-mcp")));
        Assert.True(await installTask);
        WaitUntil(root, () => store.CapabilityBusyId.Value.Length == 0);
        Assert.Single(store.InstalledCapabilities.Value);

        // 工作区重置：清空目录 / 清单，重新打开时按新工作区重新加载
        store.SetExtensionsTab("mcp");
        store.Workspace.Value = @"C:\other-workspace";
        host.Installed.Clear();
        store.ResetWorkspaceExtensions();
        Assert.Null(store.CapabilityCatalog.Value);
        Assert.Empty(store.InstalledCapabilities.Value);
        Assert.False(store.CapabilityLibraryLoaded.Value);
        Assert.Equal(string.Empty, store.CapabilityBusyId.Value);
        int callsBefore = host.LoadCatalogCalls;
        store.SetExtensionsTab("library");
        await store.EnsureCapabilityLibraryLoadedAsync();
        WaitUntil(root, () => store.CapabilityLibraryLoaded.Value && !store.CapabilityCatalogLoading.Value);
        Assert.True(host.LoadCatalogCalls > callsBefore);
        Assert.NotNull(store.CapabilityCatalog.Value);
    }
}
