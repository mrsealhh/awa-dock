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

public sealed class ExtensionsPanelTests
{
    sealed class FakeExtensionsHost : IHostServices, IExtensionsHost
    {
        readonly DemoHostServices _inner = new("FakeExtensions", @"C:\fake\workspace");

        public List<McpServer> McpServers { get; } = new()
        {
            new McpServer("local-one", "local", ["npx", "-y", "local-mcp"], Array.Empty<KeyValuePair<string, string>>(), string.Empty, Array.Empty<KeyValuePair<string, string>>(), true, "opencode.json"),
            new McpServer("remote-one", "remote", Array.Empty<string>(), Array.Empty<KeyValuePair<string, string>>(), "https://example.com/mcp", Array.Empty<KeyValuePair<string, string>>(), false, "opencode.json"),
        };

        public List<ExtensionSkill> Skills { get; } = new()
        {
            new ExtensionSkill("code-review", "审查当前改动", ".opencode/skills/code-review/SKILL.md", "workspace", "# Code Review\n\nCheck **diff** carefully."),
            new ExtensionSkill("release-notes", "生成发布说明", ".opencode/commands/release-notes.md", "workspace", "# Release Notes\n\nGroup commits by type."),
            new ExtensionSkill("global-style", "全局代码风格指南", "~/.config/opencode/skills/global-style/SKILL.md", "global", "# Global Style\n\nPrefer small functions."),
        };

        public List<ExtensionPlugin> Plugins { get; } = new()
        {
            new ExtensionPlugin("opencode-gitlab", "opencode.json", true),
            new ExtensionPlugin("opencode-legacy", "opencode.json", false),
        };

        public string SnapshotError { get; set; } = string.Empty;
        public string SaveError { get; set; } = string.Empty;
        public int LoadCalls;
        public int SaveCalls;
        public string LastWorkspace { get; private set; } = string.Empty;
        public Func<string, CancellationToken, Task<ExtensionsSnapshot>>? LoadHandler;
        public Func<string, ExtensionsConfigMutation, CancellationToken, Task<ExtensionsMutationResult>>? SaveHandler;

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

        ExtensionsSnapshot Snapshot(string workspace, string error = "")
        {
            string ws = string.IsNullOrWhiteSpace(workspace) ? DefaultWorkspace : workspace;
            return new ExtensionsSnapshot(
                ExtensionsCatalog.ConfigPathFor(ws),
                true,
                McpServers.Select(s => s with { Command = s.Command.ToList(), Environment = s.Environment.ToList(), Headers = s.Headers.ToList() }).ToList(),
                Skills.ToList(),
                Plugins.Select(p => p with { }).ToList(),
                error);
        }

        public Task<ExtensionsSnapshot> LoadExtensionsAsync(string workspace, CancellationToken ct)
        {
            Interlocked.Increment(ref LoadCalls);
            LastWorkspace = workspace;
            if (LoadHandler is not null) return LoadHandler(workspace, ct);
            return Task.FromResult(Snapshot(workspace, SnapshotError));
        }

        public Task<ExtensionsMutationResult> SaveExtensionsAsync(string workspace, ExtensionsConfigMutation mutation, CancellationToken ct)
        {
            Interlocked.Increment(ref SaveCalls);
            LastWorkspace = workspace;
            if (SaveHandler is not null) return SaveHandler(workspace, mutation, ct);
            if (SaveError.Length > 0)
            {
                var errSnap = Snapshot(workspace, SaveError);
                return Task.FromResult(new ExtensionsMutationResult(false, errSnap, SaveError, string.Empty));
            }
            string error = Apply(mutation, out string message);
            var snap = Snapshot(workspace, error);
            return Task.FromResult(error.Length == 0
                ? new ExtensionsMutationResult(true, snap, string.Empty, message)
                : new ExtensionsMutationResult(false, snap, error, string.Empty));
        }

        string Apply(ExtensionsConfigMutation mutation, out string message)
        {
            message = string.Empty;
            switch (mutation.Kind)
            {
                case ExtensionsMutationKind.AddMcp:
                {
                    string validation = ExtensionsCatalog.ValidateDraft(mutation.Draft);
                    if (validation.Length > 0) return validation;
                    var d = mutation.Draft!;
                    string transport = d.Transport.Trim().ToLowerInvariant();
                    string name = d.Name.Trim();
                    var server = new McpServer(
                        name,
                        transport,
                        transport == "local" ? d.Command.ToList() : new List<string>(),
                        new List<KeyValuePair<string, string>>(),
                        transport == "remote" ? d.Url.Trim() : string.Empty,
                        new List<KeyValuePair<string, string>>(),
                        d.Enabled,
                        "opencode.json");
                    int idx = McpServers.FindIndex(s => string.Equals(s.Name, name, StringComparison.Ordinal));
                    if (idx >= 0) McpServers[idx] = server;
                    else McpServers.Add(server);
                    message = "已保存 MCP 服务器：" + name;
                    return string.Empty;
                }
                case ExtensionsMutationKind.ToggleMcp:
                {
                    int idx = McpServers.FindIndex(s => string.Equals(s.Name, mutation.Name, StringComparison.Ordinal));
                    if (idx < 0) return "未找到 MCP 服务器：" + mutation.Name;
                    McpServers[idx] = McpServers[idx] with { Enabled = mutation.Enabled };
                    message = (mutation.Enabled ? "已启用" : "已禁用") + " MCP：" + mutation.Name;
                    return string.Empty;
                }
                case ExtensionsMutationKind.RemoveMcp:
                {
                    int idx = McpServers.FindIndex(s => string.Equals(s.Name, mutation.Name, StringComparison.Ordinal));
                    if (idx < 0) return "未找到 MCP 服务器：" + mutation.Name;
                    McpServers.RemoveAt(idx);
                    message = "已移除 MCP：" + mutation.Name;
                    return string.Empty;
                }
                case ExtensionsMutationKind.AddPlugin:
                {
                    string validation = ExtensionsCatalog.ValidatePluginName(mutation.Name);
                    if (validation.Length > 0) return validation;
                    string name = mutation.Name.Trim();
                    int idx = Plugins.FindIndex(p => string.Equals(p.Name, name, StringComparison.Ordinal));
                    if (idx >= 0) Plugins[idx] = Plugins[idx] with { Enabled = true };
                    else Plugins.Add(new ExtensionPlugin(name, "opencode.json", true));
                    message = "已添加插件：" + name;
                    return string.Empty;
                }
                case ExtensionsMutationKind.TogglePlugin:
                {
                    int idx = Plugins.FindIndex(p => string.Equals(p.Name, mutation.Name, StringComparison.Ordinal));
                    if (idx < 0) return "未找到插件：" + mutation.Name;
                    Plugins[idx] = Plugins[idx] with { Enabled = mutation.Enabled };
                    message = (mutation.Enabled ? "已启用" : "已禁用") + " 插件：" + mutation.Name;
                    return string.Empty;
                }
                case ExtensionsMutationKind.RemovePlugin:
                {
                    int idx = Plugins.FindIndex(p => string.Equals(p.Name, mutation.Name, StringComparison.Ordinal));
                    if (idx < 0) return "未找到插件：" + mutation.Name;
                    Plugins.RemoveAt(idx);
                    message = "已移除插件：" + mutation.Name;
                    return string.Empty;
                }
                default:
                    return "未知的配置变更";
            }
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

    static (UIRoot Root, AppStore Store, MainView View) MountRaw(IHostServices host, string[]? args = null)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, host);
        if (args is not null) store.ApplyStartArgs(args);
        var root = new UIRoot();
        var view = new MainView { Store = store };
        root.Mount(view);
        Frames(root, 3);
        return (root, store, view);
    }

    static (UIRoot Root, AppStore Store, MainView View) MountReady(IHostServices host, string[]? args = null)
    {
        var mounted = MountRaw(host, args);
        WaitUntil(mounted.Root, () => !mounted.Store.ExtensionsLoading.Value);
        return mounted;
    }

    static void Frames(UIRoot root, int count = 3)
    {
        for (int i = 0; i < count; i++) root.RunFrame();
    }

    static void WaitUntil(UIRoot root, Func<bool> condition, int timeoutMs = 2500)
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

    static List<Element> ByClass(UIRoot root, string cls) =>
        All(root.RootElement).Where(e => e.Classes.Contains(cls)).ToList();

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

    static void OpenExtensionsTab(UIRoot root, string tabClass)
    {
        var tab = Assert.Single(ByClass(root, tabClass));
        Assert.True(Click(root, tab));
    }

    [Fact]
    public void RailClick_OpensExtensionsPanel_AndLoadsDemoSnapshot()
    {
        var host = new DemoHostServices("Browser");
        var (root, store, _) = MountReady(host);
        Assert.Equal("changes", store.RightTool.Value);
        var rails = ByClass(root, "rail-btn");
        Assert.Equal(8, rails.Count);
        // 顺序：changes / git / files / extensions / tools / agents / usage / terminal
        Assert.True(Click(root, rails[3]));
        Assert.True(store.RightOpen.Value);
        Assert.Equal("extensions", store.RightTool.Value);
        Assert.NotNull(store.Extensions.Value);
        Assert.False(store.ExtensionsLoading.Value);
        Assert.False(store.ExtensionsUnsupported.Value);
        Assert.Equal(string.Empty, store.ExtensionsError.Value);

        Assert.Single(ByClass(root, "extensions-panel"));
        var text = TreeText(root);
        Assert.Contains("扩展中心", text);
        Assert.Contains("MCP / Skills / Plugins", text);
        Assert.Contains("context7", text);
        Assert.Contains("filesystem", text);
        Assert.Contains("https://mcp.context7.com/mcp", text);
        Assert.Contains("opencode.json", text);
        Assert.Equal(2, ByClass(root, "extensions-mcp-row").Count);
        Assert.Equal(4, ByClass(root, "extensions-tab").Count);
        Assert.Equal("2", ByClass(root, "extensions-tab-mcp").Single().ElementChildren.First(c => c.Classes.Contains("extensions-tab-count")).TextContent.Trim());
        // extensions 面板同样提供「弹出为浮窗」「独立窗口」与收起按钮
        Assert.Equal(3, ByClass(root, "dock-btn").Count);
        Assert.Single(ByClass(root, "dock-popout"));
        Assert.Single(ByClass(root, "dock-detach"));
        Assert.Single(ByClass(root, "dock-collapse"));

        // 再次点击 rail 收起，再点重新展开
        Assert.True(Click(root, ByClass(root, "rail-btn")[3]));
        Assert.False(store.RightOpen.Value);
        Assert.True(Click(root, ByClass(root, "rail-btn")[3]));
        Assert.True(store.RightOpen.Value);
        Assert.Equal("extensions", store.RightTool.Value);
        Assert.Equal(2, ByClass(root, "extensions-mcp-row").Count);
    }

    [Fact]
    public void Tabs_SwitchBetweenMcpSkillsPlugins_WithCounts()
    {
        var host = new FakeExtensionsHost();
        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        Assert.Equal("mcp", store.ExtensionsTab.Value);
        Assert.Contains("is-on", ByClass(root, "extensions-tab-mcp").Single().Classes);
        Assert.Equal(2, ByClass(root, "extensions-mcp-row").Count);

        OpenExtensionsTab(root, "extensions-tab-skills");
        Assert.Equal("skills", store.ExtensionsTab.Value);
        Assert.Contains("is-on", ByClass(root, "extensions-tab-skills").Single().Classes);
        Assert.Equal(3, ByClass(root, "extensions-skill-row").Count);
        Assert.Contains("code-review", TreeText(root));
        Assert.Contains("release-notes", TreeText(root));
        Assert.Contains("工作区", TreeText(root));
        Assert.Contains("全局", TreeText(root));

        OpenExtensionsTab(root, "extensions-tab-plugins");
        Assert.Equal("plugins", store.ExtensionsTab.Value);
        Assert.Equal(2, ByClass(root, "extensions-plugin-row").Count);
        Assert.Contains("opencode-gitlab", TreeText(root));
        Assert.Contains("opencode-legacy", TreeText(root));

        OpenExtensionsTab(root, "extensions-tab-mcp");
        Assert.Equal("mcp", store.ExtensionsTab.Value);
        Assert.Equal(2, ByClass(root, "extensions-mcp-row").Count);
    }

    [Fact]
    public void McpTab_ToggleAddRemove_AndInlineValidation()
    {
        var host = new FakeExtensionsHost();
        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        Assert.Equal(1, host.LoadCalls);

        // 切换已有 local 服务器
        var localRow = RowWith(root, "extensions-mcp-row", "local-one");
        Assert.True(Click(root, ByClass(localRow, "extensions-toggle").Single()));
        WaitUntil(root, () => host.SaveCalls == 1 && !store.ExtensionsBusy.Value);
        Assert.False(host.McpServers.Single(s => s.Name == "local-one").Enabled);
        Assert.False(store.Extensions.Value!.McpServers.Single(s => s.Name == "local-one").Enabled);
        Assert.Contains("is-disabled", RowWith(root, "extensions-mcp-row", "local-one").Classes);
        Assert.Contains("已禁用", TreeText(RowWith(root, "extensions-mcp-row", "local-one")));

        // 空名称校验：不调用宿主，表单内联报错
        Assert.True(Click(root, One(root, "extensions-mcp-add")));
        Assert.Equal(1, host.SaveCalls);
        Assert.Contains("不能为空", store.ExtensionsMcpFormError.Value);
        Assert.Single(ByClass(root, "extensions-form-error"));
        Assert.Contains("不能为空", TreeText(root));
        Assert.NotEqual(string.Empty, store.Toast.Value);

        // 填写名称与命令并添加 local 服务器
        TypeInto(root, One(root, "extensions-mcp-name-input"), "new-local");
        Assert.Equal("new-local", store.ExtensionsMcpName.Value);
        TypeInto(root, One(root, "extensions-mcp-command-input"), "npx -y \"server with space\"");
        Assert.Equal("npx -y \"server with space\"", store.ExtensionsMcpCommand.Value);
        Assert.True(Click(root, One(root, "extensions-mcp-add")));
        WaitUntil(root, () => host.SaveCalls == 2 && !store.ExtensionsBusy.Value);
        var added = host.McpServers.Single(s => s.Name == "new-local");
        Assert.Equal("local", added.Transport);
        Assert.Equal(["npx", "-y", "server with space"], added.Command);
        Assert.True(added.Enabled);
        Assert.Equal(3, ByClass(root, "extensions-mcp-row").Count);
        Assert.Equal(string.Empty, store.ExtensionsMcpName.Value);
        Assert.Equal(string.Empty, store.ExtensionsMcpFormError.Value);

        // 切换 remote 类型并校验非法 URL
        TypeInto(root, One(root, "extensions-mcp-name-input"), "new-remote");
        Assert.True(Click(root, One(root, "extensions-seg-remote")));
        Assert.Equal("remote", store.ExtensionsMcpTransport.Value);
        Assert.Empty(ByClass(root, "extensions-mcp-command-input"));
        TypeInto(root, One(root, "extensions-mcp-url-input"), "ftp://example.com/mcp");
        Assert.True(Click(root, One(root, "extensions-mcp-add")));
        Assert.Equal(2, host.SaveCalls);
        Assert.Contains("http", store.ExtensionsMcpFormError.Value);
        Assert.Contains("http", TreeText(root));

        // 修正为 https 后添加 remote 服务器
        TypeInto(root, One(root, "extensions-mcp-url-input"), "https://example.com/mcp");
        Assert.True(Click(root, One(root, "extensions-mcp-add")));
        WaitUntil(root, () => host.SaveCalls == 3 && !store.ExtensionsBusy.Value);
        var remote = host.McpServers.Single(s => s.Name == "new-remote");
        Assert.Equal("remote", remote.Transport);
        Assert.Equal("https://example.com/mcp", remote.Url);
        Assert.Equal(4, ByClass(root, "extensions-mcp-row").Count);
        Assert.Contains("remote", TreeText(RowWith(root, "extensions-mcp-row", "new-remote")));

        // 删除刚添加的 MCP
        var newRow = RowWith(root, "extensions-mcp-row", "new-local");
        Assert.True(Click(root, ByClass(newRow, "extensions-delete").Single()));
        WaitUntil(root, () => host.SaveCalls == 4 && !store.ExtensionsBusy.Value);
        Assert.DoesNotContain(host.McpServers, s => s.Name == "new-local");
        Assert.Equal(3, ByClass(root, "extensions-mcp-row").Count);
        Assert.DoesNotContain(ByClass(root, "extensions-mcp-row"), r => TreeText(r).Contains("new-local", StringComparison.Ordinal));
    }

    [Fact]
    public void PluginsTab_AddToggleRemove_AndInlineValidation()
    {
        var host = new FakeExtensionsHost();
        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        OpenExtensionsTab(root, "extensions-tab-plugins");

        // 切换已有插件
        var gitlabRow = RowWith(root, "extensions-plugin-row", "opencode-gitlab");
        Assert.True(Click(root, ByClass(gitlabRow, "extensions-toggle").Single()));
        WaitUntil(root, () => host.SaveCalls == 1 && !store.ExtensionsBusy.Value);
        Assert.False(host.Plugins.Single(p => p.Name == "opencode-gitlab").Enabled);
        Assert.False(store.Extensions.Value!.Plugins.Single(p => p.Name == "opencode-gitlab").Enabled);
        Assert.Contains("is-disabled", RowWith(root, "extensions-plugin-row", "opencode-gitlab").Classes);

        // 空插件名与含空格插件名校验
        Assert.True(Click(root, One(root, "extensions-plugin-add")));
        Assert.Equal(1, host.SaveCalls);
        Assert.Contains("不能为空", store.ExtensionsPluginError.Value);
        Assert.Contains("不能为空", TreeText(root));

        TypeInto(root, One(root, "extensions-plugin-input"), "bad plugin");
        Assert.True(Click(root, One(root, "extensions-plugin-add")));
        Assert.Equal(1, host.SaveCalls);
        Assert.Contains("空白", store.ExtensionsPluginError.Value);

        // 添加合法插件
        TypeInto(root, One(root, "extensions-plugin-input"), "opencode-new");
        Assert.Equal("opencode-new", store.ExtensionsPluginDraft.Value);
        Assert.True(Click(root, One(root, "extensions-plugin-add")));
        WaitUntil(root, () => host.SaveCalls == 2 && !store.ExtensionsBusy.Value);
        Assert.Contains(host.Plugins, p => p.Name == "opencode-new" && p.Enabled);
        Assert.Equal(3, ByClass(root, "extensions-plugin-row").Count);
        Assert.Equal(string.Empty, store.ExtensionsPluginDraft.Value);
        Assert.Equal(string.Empty, store.ExtensionsPluginError.Value);

        // 禁用刚添加的插件后删除
        var newRow = RowWith(root, "extensions-plugin-row", "opencode-new");
        Assert.True(Click(root, ByClass(newRow, "extensions-toggle").Single()));
        WaitUntil(root, () => host.SaveCalls == 3 && !store.ExtensionsBusy.Value);
        Assert.False(host.Plugins.Single(p => p.Name == "opencode-new").Enabled);

        newRow = RowWith(root, "extensions-plugin-row", "opencode-new");
        Assert.True(Click(root, ByClass(newRow, "extensions-delete").Single()));
        WaitUntil(root, () => host.SaveCalls == 4 && !store.ExtensionsBusy.Value);
        Assert.DoesNotContain(host.Plugins, p => p.Name == "opencode-new");
        Assert.Equal(2, ByClass(root, "extensions-plugin-row").Count);
        Assert.DoesNotContain(ByClass(root, "extensions-plugin-row"), r => TreeText(r).Contains("opencode-new", StringComparison.Ordinal));

        // 重新启用已停用的 legacy 插件
        var legacyRow = RowWith(root, "extensions-plugin-row", "opencode-legacy");
        Assert.True(Click(root, ByClass(legacyRow, "extensions-toggle").Single()));
        WaitUntil(root, () => host.SaveCalls == 5 && !store.ExtensionsBusy.Value);
        Assert.True(host.Plugins.Single(p => p.Name == "opencode-legacy").Enabled);
    }

    [Fact]
    public void SkillsTab_ListsSkillsShowsScopeAndPreviewsMarkdownBody()
    {
        var host = new FakeExtensionsHost();
        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        OpenExtensionsTab(root, "extensions-tab-skills");
        Assert.Equal(3, ByClass(root, "extensions-skill-row").Count);
        Assert.Contains("选择一个 Skill 预览正文", TreeText(root));

        var globalRow = RowWith(root, "extensions-skill-row", "global-style");
        Assert.Contains("全局", TreeText(globalRow));
        var reviewRow = RowWith(root, "extensions-skill-row", "code-review");
        Assert.Contains("工作区", TreeText(reviewRow));
        Assert.Contains("审查当前改动", TreeText(reviewRow));

        Assert.True(Click(root, reviewRow));
        Assert.Equal("code-review", store.ExtensionsSelectedSkill.Value);
        var preview = One(root, "extensions-skill-preview");
        Assert.Contains("code-review", TreeText(preview));
        Assert.Contains(".opencode/skills/code-review/SKILL.md", TreeText(preview));
        Assert.Contains("Code Review", TreeText(preview));
        Assert.Contains("Check", TreeText(preview));
        Assert.Contains("is-active", RowWith(root, "extensions-skill-row", "code-review").Classes);

        Assert.True(Click(root, RowWith(root, "extensions-skill-row", "release-notes")));
        Assert.Equal("release-notes", store.ExtensionsSelectedSkill.Value);
        var text = TreeText(One(root, "extensions-skill-preview"));
        Assert.Contains("Release Notes", text);
        Assert.Contains("Group commits by type.", text);
    }

    [Fact]
    public void ReloadButton_RereadsHostAndShowsToastMessage()
    {
        var host = new FakeExtensionsHost();
        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        Assert.Equal(1, host.LoadCalls);

        // 宿主侧外部新增配置，面板点击重载后能看到
        host.Plugins.Add(new ExtensionPlugin("external-plugin", "opencode.json", true));
        Assert.True(Click(root, One(root, "extensions-reload")));
        WaitUntil(root, () => host.LoadCalls == 2 && !store.ExtensionsLoading.Value);
        Assert.Equal(2, host.LoadCalls);
        Assert.Equal("配置已重载，新会话生效", store.ExtensionsMessage.Value);
        Assert.Contains("配置已重载，新会话生效", store.Toast.Value);
        Assert.Contains("配置已重载，新会话生效", TreeText(root));
        Assert.Single(ByClass(root, "extensions-banner-ok"));
        OpenExtensionsTab(root, "extensions-tab-plugins");
        Assert.Equal(3, ByClass(root, "extensions-plugin-row").Count);
        Assert.Contains("external-plugin", TreeText(root));

        // 列表保留在快照缓存中：切回 mcp 再切回不重复加载
        OpenExtensionsTab(root, "extensions-tab-mcp");
        Assert.Equal(2, host.LoadCalls);
    }

    [Fact]
    public void Store_AddAndReload_PersistsInHostAcrossReload()
    {
        var host = new FakeExtensionsHost();
        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        OpenExtensionsTab(root, "extensions-tab-plugins");
        TypeInto(root, One(root, "extensions-plugin-input"), "persisted-plugin");
        Assert.True(Click(root, One(root, "extensions-plugin-add")));
        WaitUntil(root, () => host.SaveCalls == 1 && !store.ExtensionsBusy.Value);

        // 重载后仍保留新增插件（宿主为状态源）
        Assert.True(Click(root, One(root, "extensions-reload")));
        WaitUntil(root, () => host.LoadCalls == 2 && !store.ExtensionsLoading.Value);
        Assert.Contains(store.Extensions.Value!.Plugins, p => p.Name == "persisted-plugin" && p.Enabled);
        Assert.Equal(3, ByClass(root, "extensions-plugin-row").Count);

        // 用同一个宿主重新挂载一个 Store，配置仍在
        var (root2, store2, _) = MountReady(host, ["--tool", "extensions"]);
        OpenExtensionsTab(root2, "extensions-tab-plugins");
        Assert.Contains(store2.Extensions.Value!.Plugins, p => p.Name == "persisted-plugin");
    }

    [Fact]
    public async Task DemoHost_Extensions_WorksInBrowserDemoAndMutatesInMemory()
    {
        var host = new DemoHostServices("Browser");
        var snap = await host.LoadExtensionsAsync(@"C:\demo", CancellationToken.None);
        Assert.True(snap.Exists);
        Assert.EndsWith("opencode.json", snap.ConfigPath);
        Assert.Contains(snap.McpServers, s => s.Name == "context7" && s.Transport == "remote" && s.Enabled);
        Assert.Contains(snap.McpServers, s => s.Name == "filesystem" && s.Transport == "local" && !s.Enabled);
        Assert.Contains(snap.Skills, s => s.Name == "code-review");
        Assert.Contains(snap.Skills, s => s.Name == "release-notes");
        Assert.Contains(snap.Plugins, p => p.Name == "opencode-gitlab" && p.Enabled);

        var toggled = await host.SaveExtensionsAsync(@"C:\demo", new ExtensionsConfigMutation(ExtensionsMutationKind.ToggleMcp, "context7", false), CancellationToken.None);
        Assert.True(toggled.Ok);
        Assert.False(toggled.Snapshot.McpServers.Single(s => s.Name == "context7").Enabled);

        var added = await host.SaveExtensionsAsync(@"C:\demo", new ExtensionsConfigMutation(ExtensionsMutationKind.AddMcp, Draft: new McpServerDraft("demo-mcp", "local", ["node", "server.js"], string.Empty, true)), CancellationToken.None);
        Assert.True(added.Ok);
        Assert.Contains(added.Snapshot.McpServers, s => s.Name == "demo-mcp" && s.Command.SequenceEqual(["node", "server.js"]));

        var plugin = await host.SaveExtensionsAsync(@"C:\demo", new ExtensionsConfigMutation(ExtensionsMutationKind.AddPlugin, "demo-plugin"), CancellationToken.None);
        Assert.True(plugin.Ok);
        var thirdState = await host.SaveExtensionsAsync(@"C:\demo", new ExtensionsConfigMutation(ExtensionsMutationKind.TogglePlugin, "opencode-legacy", true), CancellationToken.None);
        Assert.True(thirdState.Ok);
        Assert.True(thirdState.Snapshot.Plugins.Single(p => p.Name == "opencode-legacy").Enabled);

        var invalid = await host.SaveExtensionsAsync(@"C:\demo", new ExtensionsConfigMutation(ExtensionsMutationKind.AddMcp, Draft: new McpServerDraft("", "local", [], "", true)), CancellationToken.None);
        Assert.False(invalid.Ok);
        Assert.Contains("不能为空", invalid.Error);

        var reloaded = await host.LoadExtensionsAsync(@"C:\demo", CancellationToken.None);
        Assert.False(reloaded.McpServers.Single(s => s.Name == "context7").Enabled);
        Assert.Contains(reloaded.McpServers, s => s.Name == "demo-mcp");
        Assert.Contains(reloaded.Plugins, p => p.Name == "demo-plugin");
        Assert.True(reloaded.Plugins.Single(p => p.Name == "opencode-legacy").Enabled);

        // 浏览器演示端到端：面板渲染并操作内存宿主
        var (root, store, view) = MountReady(new DemoHostServices("Browser"), ["--tool", "extensions"]);
        try
        {
            Assert.Contains("context7", TreeText(root));
            var contextRow = RowWith(root, "extensions-mcp-row", "context7");
            Assert.True(Click(root, ByClass(contextRow, "extensions-toggle").Single()));
            WaitUntil(root, () => !store.ExtensionsBusy.Value && store.Extensions.Value!.McpServers.Single(s => s.Name == "context7").Enabled == false);
            Assert.Contains("已禁用", TreeText(RowWith(root, "extensions-mcp-row", "context7")));
            OpenExtensionsTab(root, "extensions-tab-skills");
            Assert.Contains("code-review", TreeText(root));
            Assert.Contains("release-notes", TreeText(root));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void Loading_Error_AndUnsupportedStates_AreRenderedClearly()
    {
        // 加载中
        var gate = new TaskCompletionSource<ExtensionsSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var loadingHost = new FakeExtensionsHost
        {
            LoadHandler = async (ws, ct) => await gate.Task.ConfigureAwait(false),
        };
        var (root, store, _) = MountRaw(loadingHost, ["--tool", "extensions"]);
        WaitUntil(root, () => loadingHost.LoadCalls == 1 && store.ExtensionsLoading.Value);
        Assert.Single(ByClass(root, "extensions-loading"));
        Assert.Contains("正在读取扩展配置", TreeText(root));
        Assert.Contains("读取中", TreeText(root));
        Assert.Empty(ByClass(root, "extensions-tab"));
        gate.SetResult(new ExtensionsSnapshot(@"C:\ws\opencode.json", true,
            [new McpServer("loaded-mcp", "local", ["echo"], Array.Empty<KeyValuePair<string, string>>(), string.Empty, Array.Empty<KeyValuePair<string, string>>(), true, "opencode.json")],
            Array.Empty<ExtensionSkill>(),
            Array.Empty<ExtensionPlugin>(),
            string.Empty));
        WaitUntil(root, () => !store.ExtensionsLoading.Value);
        Assert.Contains("loaded-mcp", TreeText(root));
        Assert.Single(ByClass(root, "extensions-mcp-row"));

        // 配置解析错误
        var errorHost = new FakeExtensionsHost { SnapshotError = "opencode.json 解析失败：缺少逗号" };
        var (errRoot, errStore, _) = MountReady(errorHost, ["--tool", "extensions"]);
        Assert.Contains("解析失败", errStore.ExtensionsError.Value);
        Assert.Single(ByClass(errRoot, "extensions-banner-err"));
        Assert.Contains("缺少逗号", TreeText(errRoot));
        // 配置错误时仍可看到 Skills 列表入口
        Assert.Equal(4, ByClass(errRoot, "extensions-tab").Count);

        // 不支持的宿主
        var (plainRoot, plainStore, _) = MountReady(new PlainHost(), ["--tool", "extensions"]);
        Assert.True(plainStore.ExtensionsUnsupported.Value);
        Assert.Contains("不支持", plainStore.ExtensionsError.Value);
        Assert.Single(ByClass(plainRoot, "extensions-unsupported"));
        Assert.Contains("当前宿主不支持扩展管理", TreeText(plainRoot));
        Assert.Empty(ByClass(plainRoot, "extensions-tabs"));
        Assert.True(plainStore.RightOpen.Value);
    }

    [Fact]
    public async Task BusyState_BlocksConcurrentMutations_AndRendersBusyIndicator()
    {
        var gate = new TaskCompletionSource<ExtensionsMutationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = new FakeExtensionsHost
        {
            SaveHandler = async (ws, mutation, ct) => await gate.Task.ConfigureAwait(false),
        };
        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        var first = store.ToggleMcpAsync("local-one");
        WaitUntil(root, () => store.ExtensionsBusy.Value && host.SaveCalls == 1);
        Assert.Single(ByClass(root, "extensions-busy"));
        Assert.Contains("正在写入 opencode.json", TreeText(root));

        // 忙时再次操作被 guard 拦截
        Assert.False(await store.ToggleMcpAsync("remote-one"));
        Assert.False(await store.AddPluginAsync("blocked-plugin"));
        Assert.False(await store.RemoveMcpAsync("local-one"));
        Assert.Equal(1, host.SaveCalls);
        // UI 点击同样不触发新宿主调用
        Assert.True(Click(root, ByClass(RowWith(root, "extensions-mcp-row", "local-one"), "extensions-toggle").Single()));
        Assert.Equal(1, host.SaveCalls);

        host.McpServers[0] = host.McpServers[0] with { Enabled = false };
        gate.SetResult(new ExtensionsMutationResult(true,
            new ExtensionsSnapshot(@"C:\fake\workspace\opencode.json", true, host.McpServers, host.Skills, host.Plugins, string.Empty),
            string.Empty,
            "已禁用 MCP：local-one"));
        Assert.True(await first);
        WaitUntil(root, () => !store.ExtensionsBusy.Value);
        Assert.False(store.Extensions.Value!.McpServers.Single(s => s.Name == "local-one").Enabled);
        Assert.Empty(ByClass(root, "extensions-busy"));
        Assert.Contains("已禁用 MCP：local-one", store.Toast.Value);
    }

    [Fact]
    public async Task WorkspaceSwitch_ResetsExtensionsAndReloadsForNewWorkspace()
    {
        var host = new FakeExtensionsHost();
        var (root, store, _) = MountReady(host, ["--tool", "extensions"]);
        Assert.Equal(1, host.LoadCalls);
        Assert.Equal(@"C:\fake\workspace", host.LastWorkspace);

        store.UseDefaultWorkspace();
        WaitUntil(root, () => host.LastWorkspace == @"C:\fake\workspace" && !store.ExtensionsLoading.Value && host.LoadCalls >= 2);
        Assert.Equal(2, host.LoadCalls);
        Assert.NotNull(store.Extensions.Value);
        Assert.Equal(ExtensionsCatalog.ConfigPathFor(@"C:\fake\workspace"), store.Extensions.Value!.ConfigPath);
        Assert.Contains("local-one", TreeText(root));

        // 面板关闭时切换工作区只清空缓存，不立即读取；再次打开时加载
        Assert.True(Click(root, ByClass(root, "rail-btn")[3]));
        Assert.False(store.RightOpen.Value);
        store.Workspace.Value = @"C:\another";
        store.ResetWorkspaceExtensions();
        Assert.Null(store.Extensions.Value);
        Assert.Equal(2, host.LoadCalls);
        store.FocusTool("extensions");
        _ = store.EnsureExtensionsLoadedAsync();
        WaitUntil(root, () => host.LoadCalls == 3 && !store.ExtensionsLoading.Value);
        Assert.Equal(@"C:\another", host.LastWorkspace);
    }
}
