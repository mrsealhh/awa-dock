using System;
using System.Collections.Generic;
using System.Diagnostics;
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

public sealed class ToolHubTests
{
    sealed class PlainHeadlessHost : IHostServices
    {
        readonly DemoHostServices _inner = new("PlainHeadless", @"C:\fake\plain");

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

    // ---------------------------------------------------------------- harness

    static (UIRoot Root, AppStore Store, MainView View) Mount(IHostServices? host = null, PreferencesStore? prefs = null, string[]? args = null)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(prefs ?? new MemoryPreferencesStore(), host ?? new DemoHostServices("Headless"));
        if (args is not null) store.ApplyStartArgs(args);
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

    static List<Element> ByClass(Element root, string cls) =>
        All(root).Where(e => e.Classes.Contains(cls)).ToList();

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

    static void TypeInto(UIRoot root, Element el, string text)
    {
        var input = Assert.IsType<InputElement>(el);
        Assert.True(input.Focus());
        Frames(root, 2);
        input.SelectAll();
        root.Input.DispatchTextInput(text);
        Frames(root, 3);
    }

    static void WaitUntil(UIRoot root, Func<bool> condition, int timeoutMs = 2500)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
        {
            Frames(root, 1);
            Thread.Sleep(10);
        }
        Assert.True(condition(), "condition not met within timeout");
    }

    static Element RowWith(UIRoot root, string text) =>
        ByClass(root, "toolhub-row").First(r => TreeText(r).Contains(text, StringComparison.Ordinal));

    static void WaitLoaded(UIRoot root, AppStore store)
    {
        WaitUntil(root, () => store.ToolHubLoaded.Value && store.ToolHubEntries.Value.Count > 0);
    }

    // ---------------------------------------------------------------- mount / rail

    [Fact]
    public void RailClick_OpensToolHubPanel_LoadsIndexAndHidesPopout()
    {
        var (root, store, _) = Mount();
        Assert.Equal("changes", store.RightTool.Value);
        var rails = ByClass(root, "rail-btn");
        Assert.Equal(8, rails.Count);
        // 顺序：changes / git / files / extensions / tools / agents / usage / terminal
        Assert.True(Click(root, rails[4]));
        Assert.True(store.RightOpen.Value);
        Assert.Equal("tools", store.RightTool.Value);
        WaitLoaded(root, store);

        Assert.Single(ByClass(root, "toolhub-panel"));
        Assert.Equal(ToolHub.BuiltInTools.Count + 2 + 3, store.ToolHubEntries.Value.Count);
        Assert.Equal(0, store.ToolHubEntries.Value.Count(e => e.Kind == ToolKind.Mcp));
        Assert.Equal(2, store.ToolHubEntries.Value.Count(e => e.Kind == ToolKind.Skill));
        Assert.Equal(3, store.ToolHubEntries.Value.Count(e => e.Kind == ToolKind.Plugin));
        Assert.Equal(15, store.ToolHubResults.Value.Count);

        var text = TreeText(root);
        Assert.Contains("工具索引", text);
        Assert.Contains("按需加载", text);
        Assert.Contains("索引 15 个工具", text);
        Assert.Contains("固定 0 / 12", text);
        Assert.Contains("尚未固定工具", text);
        Assert.Contains("读取工作区文件", text);
        Assert.Contains("code-review", text);
        Assert.Contains("opencode-gitlab", text);
        Assert.Contains("工具列表（15 / 索引 15）", text);
        Assert.Equal(5, ByClass(root, "toolhub-kind").Count);
        Assert.Equal(15, ByClass(root, "toolhub-row").Count);
        Assert.Single(ByClass(root, "toolhub-manifest"));
        Assert.Contains("tool_search", text);
        Assert.Contains("尚未固定任何工具", text);
        // 与 files / extensions 相同：同样提供「弹出为浮窗」「独立窗口」与收起按钮
        Assert.Equal(3, ByClass(root, "dock-btn").Count);
        Assert.Single(ByClass(root, "dock-popout"));
        Assert.Single(ByClass(root, "dock-detach"));
        Assert.Single(ByClass(root, "dock-collapse"));

        // 再次点击 rail 收起，再点重新展开
        Assert.True(Click(root, ByClass(root, "rail-btn")[4]));
        Assert.False(store.RightOpen.Value);
        Assert.True(Click(root, ByClass(root, "rail-btn")[4]));
        Assert.True(store.RightOpen.Value);
        Assert.Equal("tools", store.RightTool.Value);
        Assert.Equal(15, ByClass(root, "toolhub-row").Count);

        // 刷新按钮：重建索引并提示
        Assert.True(Click(root, One(root, "toolhub-refresh")));
        WaitUntil(root, () => store.ToolHubMessage.Value.Contains("已刷新工具索引", StringComparison.Ordinal));
        Assert.Contains("已刷新工具索引（共 15 个工具）", store.ToolHubMessage.Value);
        Assert.Contains("已刷新工具索引", TreeText(root));
        Assert.Equal(15, store.ToolHubEntries.Value.Count);
    }

    // ---------------------------------------------------------------- probe + search

    [Fact]
    public async Task ProbeResults_EnterIndex_AndSearchFilterRankingWorksInUi()
    {
        var host = new DemoHostServices("Headless");
        var (root, store, _) = Mount(host);
        await store.EnsureExtensionsLoadedAsync();
        var probe = await store.ProbeMcpServerAsync("context7");
        Assert.NotNull(probe);
        Assert.True(probe!.IsOk);
        Frames(root);

        Assert.True(Click(root, ByClass(root, "rail-btn")[4]));
        WaitLoaded(root, store);
        Assert.Equal(ToolHub.BuiltInTools.Count + 4 + 2 + 3, store.ToolHubEntries.Value.Count);
        Assert.Equal(4, store.ToolHubEntries.Value.Count(e => e.Kind == ToolKind.Mcp));
        Assert.Equal(19, store.ToolHubResults.Value.Count);
        Assert.Equal(19, ByClass(root, "toolhub-row").Count);
        var text = TreeText(root);
        Assert.Contains("resolve-library-id", text);
        Assert.Contains("get-library-docs", text);
        Assert.Contains("MCP 服务器：context7", text);
        Assert.Contains("索引 19 个工具", text);

        var allChip = One(root, "toolhub-kind-all");
        Assert.Contains("is-on", allChip.Classes);
        Assert.Contains("19", TreeText(allChip));
        Assert.Contains("4", TreeText(One(root, "toolhub-kind-mcp")));
        Assert.Contains("2", TreeText(One(root, "toolhub-kind-skill")));
        Assert.Contains("3", TreeText(One(root, "toolhub-kind-plugin")));
        Assert.Contains("10", TreeText(One(root, "toolhub-kind-local")));

        // 输入搜索 library：命中 get-library-docs 与 resolve-library-id（名称/描述）
        var search = One(root, "toolhub-search-input");
        TypeInto(root, search, "library");
        Assert.Equal("library", store.ToolHubQuery.Value);
        Assert.Equal(2, store.ToolHubResults.Value.Count);
        Assert.Equal(2, ByClass(root, "toolhub-row").Count);
        Assert.Equal("get-library-docs", store.ToolHubResults.Value[0].Entry.Name);
        Assert.Equal("resolve-library-id", store.ToolHubResults.Value[1].Entry.Name);
        Assert.All(store.ToolHubResults.Value, r =>
        {
            Assert.True(r.Score > 0);
            Assert.Contains("name", r.MatchedFields);
        });
        var rows = ByClass(root, "toolhub-row");
        Assert.Contains("命中 名称", TreeText(rows[0]));
        Assert.Contains("MCP 服务器：context7", TreeText(rows[0]));
        Assert.Contains("找到 2 个匹配工具", TreeText(root));
        Assert.NotEmpty(ByClass(root, "toolhub-row-score"));

        // 搜索来源服务器 context7：4 个 MCP 工具全部按来源命中
        TypeInto(root, One(root, "toolhub-search-input"), "context7");
        Assert.Equal("context7", store.ToolHubQuery.Value);
        Assert.Equal(4, store.ToolHubResults.Value.Count);
        Assert.All(store.ToolHubResults.Value, r => Assert.Contains("source", r.MatchedFields));
        Assert.Equal(4, ByClass(root, "toolhub-row").Count);
        Assert.Contains("命中 来源", TreeText(ByClass(root, "toolhub-row")[0]));

        // 中文按子串搜索标签 / 标题
        TypeInto(root, One(root, "toolhub-search-input"), "技能");
        Assert.Equal(2, store.ToolHubResults.Value.Count);
        Assert.All(store.ToolHubResults.Value, r => Assert.Equal(ToolKind.Skill, r.Entry.Kind));
        Assert.Contains(store.ToolHubResults.Value, r => r.Entry.Name == "code-review");
        Assert.Contains(store.ToolHubResults.Value, r => r.Entry.Name == "release-notes");
        Assert.Contains("code-review", TreeText(root));
        Assert.Contains("release-notes", TreeText(root));

        // 清空搜索按钮恢复完整列表
        Assert.True(Click(root, One(root, "toolhub-search-clear")));
        Assert.Equal(string.Empty, store.ToolHubQuery.Value);
        Assert.Equal(19, store.ToolHubResults.Value.Count);
        Assert.Equal(19, ByClass(root, "toolhub-row").Count);
        Assert.Empty(ByClass(root, "toolhub-search-clear"));

        // 类别筛选：MCP / 技能 / 插件 / 内置 / 全部
        Assert.True(Click(root, One(root, "toolhub-kind-mcp")));
        Assert.Equal("mcp", store.ToolHubKindFilter.Value);
        Assert.Equal(4, store.ToolHubResults.Value.Count);
        Assert.Equal(4, ByClass(root, "toolhub-row").Count);
        Assert.Contains("is-on", One(root, "toolhub-kind-mcp").Classes);
        Assert.All(ByClass(root, "toolhub-row"), r => Assert.Contains("MCP 服务器：context7", TreeText(r)));

        Assert.True(Click(root, One(root, "toolhub-kind-skill")));
        Assert.Equal(2, ByClass(root, "toolhub-row").Count);

        Assert.True(Click(root, One(root, "toolhub-kind-plugin")));
        Assert.Equal(3, ByClass(root, "toolhub-row").Count);

        Assert.True(Click(root, One(root, "toolhub-kind-local")));
        Assert.Equal(ToolHub.BuiltInTools.Count, ByClass(root, "toolhub-row").Count);

        // 类别 + 搜索组合无结果 → 空状态 → 重置
        TypeInto(root, One(root, "toolhub-search-input"), "library");
        Assert.Empty(store.ToolHubResults.Value);
        Assert.Empty(ByClass(root, "toolhub-row"));
        Assert.Single(ByClass(root, "toolhub-empty"));
        Assert.Contains("没有匹配的工具", TreeText(root));
        Assert.True(Click(root, One(root, "toolhub-reset")));
        Assert.Equal(string.Empty, store.ToolHubQuery.Value);
        Assert.Equal("all", store.ToolHubKindFilter.Value);
        Assert.Equal(19, store.ToolHubResults.Value.Count);
        Assert.Equal(19, ByClass(root, "toolhub-row").Count);
    }

    // ---------------------------------------------------------------- pin / budget

    [Fact]
    public void PinUnpinAndBudget_UpdateManifestEnforceLimitsAndPersist()
    {
        var host = new DemoHostServices("Headless");
        var prefs = new MemoryPreferencesStore();
        var (root, store, _) = Mount(host, prefs, ["--tool", "tools"]);
        WaitLoaded(root, store);
        Assert.Equal(ToolHub.DefaultMaxActive, store.ToolHubBudget.Value);
        Assert.Empty(store.ToolHubPinned.Value);
        Assert.Single(ByClass(root, "toolhub-panel"));
        Assert.Contains("固定 0 / 12", TreeText(root));

        // 固定「读取工作区文件」
        var readRow = RowWith(root, "读取工作区文件");
        Assert.Equal("固定", TreeText(ByClass(readRow, "toolhub-pin-btn").Single()).Trim());
        Assert.True(Click(root, ByClass(readRow, "toolhub-pin-btn").Single()));
        Assert.Equal(new[] { "local:files.read" }, store.ToolHubPinned.Value.ToArray());
        Assert.Contains("已固定：读取工作区文件（1/12）", store.ToolHubMessage.Value);
        Assert.Contains("固定 1 / 12", TreeText(root));
        Assert.Contains("已固定：读取工作区文件", TreeText(root));
        Assert.Single(ByClass(root, "toolhub-pinned-chip"));
        Assert.Contains("读取工作区文件", TreeText(One(root, "toolhub-pinned-chip")));
        Assert.Contains("is-pinned", RowWith(root, "读取工作区文件").Classes);
        Assert.Equal("取消固定", TreeText(ByClass(RowWith(root, "读取工作区文件"), "toolhub-pin-btn").Single()).Trim());

        var manifest = store.ToolHubManifest.Value;
        Assert.Contains("固定工具：1/12", manifest);
        Assert.Contains("读取工作区文件", manifest);
        Assert.Contains("local:files.read", manifest);
        Assert.Contains("tool_search", manifest);
        Assert.Contains("估算 Token：~", manifest);
        Assert.DoesNotContain("尚未固定任何工具", manifest);
        Assert.Contains("读取工作区文件", TreeText(One(root, "toolhub-manifest")));

        // 持久化写入 awadock.toolhub.v1
        string saved = prefs.GetString("awadock.toolhub.v1", string.Empty) ?? string.Empty;
        Assert.Contains("local:files.read", saved);
        Assert.Contains("\"maxActiveTools\":12", saved);

        // 点击已固定 chip 取消固定
        Assert.True(Click(root, One(root, "toolhub-pinned-chip")));
        Assert.Empty(store.ToolHubPinned.Value);
        Assert.Contains("已取消固定：读取工作区文件", store.ToolHubMessage.Value);
        Assert.Empty(ByClass(root, "toolhub-pinned-chip"));
        Assert.Contains("尚未固定任何工具", store.ToolHubManifest.Value);
        Assert.Equal("固定", TreeText(ByClass(RowWith(root, "读取工作区文件"), "toolhub-pin-btn").Single()).Trim());

        // 固定 code-review，然后以同一偏好重新挂载验证恢复
        Assert.True(Click(root, ByClass(RowWith(root, "code-review"), "toolhub-pin-btn").Single()));
        Assert.Equal(new[] { "skill:code-review" }, store.ToolHubPinned.Value.ToArray());

        var (root2, store2, _) = Mount(new DemoHostServices("Headless"), prefs, ["--tool", "tools"]);
        WaitLoaded(root2, store2);
        Assert.Equal(new[] { "skill:code-review" }, store2.ToolHubPinned.Value.ToArray());
        Assert.Equal(12, store2.ToolHubBudget.Value);
        Assert.Single(ByClass(root2, "toolhub-pinned-chip"));
        Assert.Contains("固定 1 / 12", TreeText(root2));
        Assert.Contains("skill:code-review", store2.ToolHubManifest.Value);
        Assert.Contains("code-review", TreeText(One(root2, "toolhub-manifest")));

        // 新环境（独立偏好）验证预算按钮与上限
        var prefs2 = new MemoryPreferencesStore();
        var (root3, store3, _) = Mount(new DemoHostServices("Headless"), prefs2, ["--tool", "tools"]);
        WaitLoaded(root3, store3);

        // 固定两个工具：内置 run_terminal + 技能 release-notes
        Assert.True(Click(root3, ByClass(RowWith(root3, "运行终端命令"), "toolhub-pin-btn").Single()));
        Assert.True(Click(root3, ByClass(RowWith(root3, "release-notes"), "toolhub-pin-btn").Single()));
        Assert.Equal(new[] { "local:terminal.run", "skill:release-notes" }, store3.ToolHubPinned.Value.ToArray());

        // 预算从 12 逐步减到 2（固定数量），再减无效
        for (int i = 0; i < 10; i++) Assert.True(Click(root3, One(root3, "toolhub-budget-minus")));
        Assert.Equal(2, store3.ToolHubBudget.Value);
        Assert.Contains("is-disabled", One(root3, "toolhub-budget-minus").Classes);
        Assert.True(Click(root3, One(root3, "toolhub-budget-minus")));
        Assert.Equal(2, store3.ToolHubBudget.Value);
        Assert.Contains("固定 2 / 2", TreeText(root3));
        Assert.Contains("\"maxActiveTools\":2", prefs2.GetString("awadock.toolhub.v1", string.Empty));

        // 预算已满：固定第三个被拒绝，不改固定列表
        var localRow = RowWith(root3, "读取工作区文件");
        Assert.Contains("is-disabled", ByClass(localRow, "toolhub-pin-btn").Single().Classes);
        Assert.True(Click(root3, ByClass(localRow, "toolhub-pin-btn").Single()));
        Assert.Equal(2, store3.ToolHubPinned.Value.Count);
        Assert.DoesNotContain("local:files.read", store3.ToolHubPinned.Value);
        Assert.Contains("预算上限", store3.ToolHubMessage.Value);
        Assert.Contains("预算上限", store3.Toast.Value);
        Assert.Contains("预算上限", TreeText(root3));

        // 取消一个固定后可固定另一个
        Assert.True(Click(root3, ByClass(RowWith(root3, "运行终端命令"), "toolhub-pin-btn").Single()));
        Assert.Equal(new[] { "skill:release-notes" }, store3.ToolHubPinned.Value.ToArray());
        Assert.True(Click(root3, ByClass(RowWith(root3, "读取工作区文件"), "toolhub-pin-btn").Single()));
        Assert.Equal(new[] { "skill:release-notes", "local:files.read" }, store3.ToolHubPinned.Value.ToArray());

        // 预算不能低于已固定数量
        store3.SetToolHubBudget(1);
        Assert.Equal(2, store3.ToolHubBudget.Value);
        Assert.Contains("不能低于", store3.ToolHubMessage.Value);
        Assert.Contains("不能低于", store3.Toast.Value);

        // 点击 + 提高预算并持久化
        Assert.True(Click(root3, One(root3, "toolhub-budget-plus")));
        Assert.Equal(3, store3.ToolHubBudget.Value);
        Assert.Contains("工具预算已调整为 3 个", store3.ToolHubMessage.Value);
        Assert.Contains("\"maxActiveTools\":3", prefs2.GetString("awadock.toolhub.v1", string.Empty));

        // 清空固定，再降低到最小预算 1，- 禁用
        Assert.True(Click(root3, One(root3, "toolhub-pinned-clear")));
        Assert.Empty(store3.ToolHubPinned.Value);
        Assert.Contains("已清空全部固定工具", store3.ToolHubMessage.Value);
        Assert.Contains("尚未固定任何工具", store3.ToolHubManifest.Value);
        Assert.True(Click(root3, One(root3, "toolhub-budget-minus")));
        Assert.True(Click(root3, One(root3, "toolhub-budget-minus")));
        Assert.Equal(1, store3.ToolHubBudget.Value);
        Assert.Contains("is-disabled", One(root3, "toolhub-budget-minus").Classes);
        Assert.True(Click(root3, One(root3, "toolhub-budget-minus")));
        Assert.Equal(1, store3.ToolHubBudget.Value);

        // 预算上限 50：+ 在最大处禁用
        store3.SetToolHubBudget(999);
        Frames(root3, 2);
        Assert.Equal(ToolHub.MaxActiveToolsLimit, store3.ToolHubBudget.Value);
        Assert.Contains("is-disabled", One(root3, "toolhub-budget-plus").Classes);
        Assert.True(Click(root3, One(root3, "toolhub-budget-plus")));
        Assert.Equal(ToolHub.MaxActiveToolsLimit, store3.ToolHubBudget.Value);
        Frames(root3);
    }

    [Fact]
    public void ManifestPreview_TabsCopyAndLiveUpdates()
    {
        var prefs = new MemoryPreferencesStore();
        var (root, store, _) = Mount(new DemoHostServices("Headless"), prefs, ["--tool", "tools"]);
        WaitLoaded(root, store);

        // 固定两个工具
        Assert.True(Click(root, ByClass(RowWith(root, "运行终端命令"), "toolhub-pin-btn").Single()));
        Assert.True(Click(root, ByClass(RowWith(root, "code-review"), "toolhub-pin-btn").Single()));
        Assert.Contains("is-on", One(root, "toolhub-manifest-md").Classes);
        Assert.DoesNotContain("is-on", One(root, "toolhub-manifest-json").Classes);
        Assert.NotEmpty(ByClass(root, "toolhub-manifest-view-md"));
        string md = store.ToolHubManifest.Value;
        Assert.StartsWith("# AwaDock 工具索引清单", md, StringComparison.Ordinal);
        Assert.Contains("固定工具：2/12", md);
        Assert.Contains("运行终端命令", md);
        Assert.Contains("local:terminal.run", md);
        Assert.Contains("code-review", md);
        Assert.Contains("skill:code-review", md);
        Assert.Contains("估算 Token：~", md);
        Assert.Contains("Markdown ·", TreeText(One(root, "toolhub-manifest")));

        // 切到 JSON：合法 JSON、包含固定工具与 tool_search 指引
        Assert.True(Click(root, One(root, "toolhub-manifest-json")));
        Assert.Equal("json", store.ToolHubManifestMode.Value);
        Assert.Contains("is-on", One(root, "toolhub-manifest-json").Classes);
        Assert.DoesNotContain("is-on", One(root, "toolhub-manifest-md").Classes);
        Assert.NotEmpty(ByClass(root, "toolhub-manifest-view-json"));
        string json = store.ToolHubManifest.Value;
        using (var doc = JsonDocument.Parse(json))
        {
            Assert.Equal(1, doc.RootElement.GetProperty("version").GetInt32());
            Assert.Equal("awadock-tool-hub", doc.RootElement.GetProperty("name").GetString());
            Assert.Contains("tool_search", doc.RootElement.GetProperty("guidance").GetString());
            var tools = doc.RootElement.GetProperty("tools");
            Assert.Equal(2, tools.GetArrayLength());
            Assert.Equal(new[] { "local:terminal.run", "skill:code-review" }, tools.EnumerateArray().Select(t => t.GetProperty("id").GetString()).ToArray());
            Assert.Equal(2, doc.RootElement.GetProperty("budget").GetProperty("activeTools").GetInt32());
            Assert.Equal(15, doc.RootElement.GetProperty("budget").GetProperty("totalIndexed").GetInt32());
            Assert.True(doc.RootElement.GetProperty("budget").GetProperty("estimatedTokens").GetInt32() > 0);
        }
        Assert.Contains("JSON ·", TreeText(One(root, "toolhub-manifest")));
        Assert.Contains("\"awadock-tool-hub\"", TreeText(One(root, "toolhub-manifest")));
        Assert.Contains("tool_search", TreeText(One(root, "toolhub-manifest")));

        // 固定新工具后预览实时更新（保持 JSON 模式）
        Assert.True(Click(root, ByClass(RowWith(root, "opencode-gitlab"), "toolhub-pin-btn").Single()));
        Assert.Equal("json", store.ToolHubManifestMode.Value);
        using (var doc = JsonDocument.Parse(store.ToolHubManifest.Value))
        {
            Assert.Equal(3, doc.RootElement.GetProperty("tools").GetArrayLength());
            Assert.Contains(doc.RootElement.GetProperty("tools").EnumerateArray(), t => t.GetProperty("id").GetString() == "plugin:opencode-gitlab");
            Assert.Equal(3, doc.RootElement.GetProperty("budget").GetProperty("activeTools").GetInt32());
        }

        // 切回 Markdown：反映新增固定工具
        Assert.True(Click(root, One(root, "toolhub-manifest-md")));
        Assert.Equal("md", store.ToolHubManifestMode.Value);
        Assert.Contains("固定工具：3/12", store.ToolHubManifest.Value);
        Assert.Contains("opencode-gitlab", store.ToolHubManifest.Value);

        // 复制按钮：无头环境可能不支持剪贴板，但必须有反馈且不崩溃
        Assert.True(Click(root, One(root, "toolhub-manifest-copy")));
        WaitUntil(root, () => store.ToolHubMessage.Value.Contains("剪贴板", StringComparison.Ordinal));
        Assert.Contains("剪贴板", store.ToolHubMessage.Value);
        Assert.Contains("剪贴板", TreeText(root));
        if (store.ToolHubCopied.Value)
            Assert.Contains("已复制能力清单到剪贴板", store.ToolHubMessage.Value);
        else
            Assert.Contains("手动选择并复制", store.ToolHubMessage.Value);
    }

    [Fact]
    public void StalePins_AreReportedBlockBudgetAndCanBeRemoved()
    {
        var prefs = new MemoryPreferencesStore();
        prefs.SetString("awadock.toolhub.v1",
            "{\"version\":1,\"maxActiveTools\":5,\"pinned\":[\"stale:ghost\",\"local:files.read\",\"stale:ghost\",\"  \"]}");
        var (root, store, _) = Mount(new DemoHostServices("Headless"), prefs, ["--tool", "tools"]);
        WaitLoaded(root, store);

        Assert.Equal(5, store.ToolHubBudget.Value);
        Assert.Equal(new[] { "stale:ghost", "local:files.read" }, store.ToolHubPinned.Value.ToArray());
        Assert.Equal(2, ByClass(root, "toolhub-pinned-chip").Count);
        Assert.Single(ByClass(root, "toolhub-pinned-chip"), e => e.Classes.Contains("is-stale"));
        Assert.Contains("固定 2 / 5", TreeText(root));
        Assert.Single(ByClass(root, "toolhub-banner-warn"));
        Assert.Contains("有 1 个固定项已不在索引中", TreeText(root));
        Assert.Contains("stale:ghost", TreeText(root));
        Assert.Contains("未在索引中的固定项", store.ToolHubManifest.Value);
        Assert.Contains("stale:ghost", store.ToolHubManifest.Value);
        Assert.Contains("固定工具：1/5", store.ToolHubManifest.Value);
        Assert.Equal(1, ToolHub.CountActive(store.ToolHubEntries.Value, store.ToolHubPinned.Value));

        // 过期固定项仍占用预算：5 个预算里已占 2 个
        Assert.Contains("固定 2 / 5", TreeText(root));

        // 点击过期 chip 取消固定
        var staleChip = ByClass(root, "toolhub-pinned-chip").Single(e => e.Classes.Contains("is-stale"));
        Assert.True(Click(root, staleChip));
        Assert.Equal(new[] { "local:files.read" }, store.ToolHubPinned.Value.ToArray());
        Assert.Empty(ByClass(root, "toolhub-banner-warn"));
        Assert.DoesNotContain("未在索引中的固定项", store.ToolHubManifest.Value);
        Assert.Contains("固定工具：1/5", store.ToolHubManifest.Value);
        Assert.Contains("固定 1 / 5", TreeText(root));

        // 损坏的偏好 JSON 回退默认值
        var corrupt = new MemoryPreferencesStore();
        corrupt.SetString("awadock.toolhub.v1", "{not-json");
        var (root2, store2, _) = Mount(new DemoHostServices("Headless"), corrupt, ["--tool", "tools"]);
        WaitLoaded(root2, store2);
        Assert.Equal(ToolHub.DefaultMaxActive, store2.ToolHubBudget.Value);
        Assert.Empty(store2.ToolHubPinned.Value);
        Assert.Contains("固定 0 / 12", TreeText(root2));
    }

    // ---------------------------------------------------------------- refresh / fallback

    [Fact]
    public async Task RefreshButton_RebuildsFromNewProbeAndExtensionData_AndWorkspaceResetStaysValid()
    {
        var (root, store, _) = Mount(new DemoHostServices("Headless"), null, ["--tool", "tools"]);
        WaitLoaded(root, store);
        Assert.Equal(15, store.ToolHubEntries.Value.Count);
        Assert.Equal(15, ByClass(root, "toolhub-row").Count);

        // 扩展变更后：刷新按钮重建索引并包含新插件
        Assert.True(await store.AddPluginAsync("opencode-extra"));
        Assert.Equal(15, store.ToolHubEntries.Value.Count); // 需刷新才重建
        Assert.True(Click(root, One(root, "toolhub-refresh")));
        WaitUntil(root, () => store.ToolHubEntries.Value.Count == 16);
        Assert.Contains("已刷新工具索引（共 16 个工具）", store.ToolHubMessage.Value);
        Assert.Contains("opencode-extra", TreeText(root));

        // MCP 探测后：刷新按钮纳入 discovered tools
        var probe = await store.ProbeMcpServerAsync("context7");
        Assert.NotNull(probe);
        Assert.True(probe!.IsOk);
        Assert.True(Click(root, One(root, "toolhub-refresh")));
        WaitUntil(root, () => store.ToolHubEntries.Value.Count == 20);
        Assert.Equal(4, store.ToolHubEntries.Value.Count(e => e.Kind == ToolKind.Mcp));
        Assert.Contains("resolve-library-id", TreeText(root));
        Assert.Contains("索引 20 个工具", TreeText(root));
        Assert.Contains("已刷新工具索引（共 20 个工具）", store.ToolHubMessage.Value);

        // 固定一个 MCP 工具后切换演示工作区（扩展缓存和探测结果被清空）
        Assert.True(Click(root, ByClass(RowWith(root, "resolve-library-id"), "toolhub-pin-btn").Single()));
        Assert.Equal(new[] { "mcp:context7/resolve-library-id" }, store.ToolHubPinned.Value.ToArray());
        store.UseDemoWorkspace();
        Frames(root, 2);
        Assert.Null(store.Extensions.Value);
        Assert.Empty(store.McpProbeResults.Value);
        // 重新打开 / 刷新后索引仍有效：回退到内置 + Skills + Plugins，过期固定项被提示
        Assert.True(Click(root, One(root, "toolhub-refresh")));
        WaitUntil(root, () => store.ToolHubLoaded.Value && store.ToolHubEntries.Value.Count == 16 && store.Extensions.Value is not null);
        Assert.All(store.ToolHubEntries.Value, e => Assert.False(string.IsNullOrEmpty(e.Id)));
        Assert.Contains("未在索引中的固定项", store.ToolHubManifest.Value);
        Assert.Contains("mcp:context7/resolve-library-id", store.ToolHubManifest.Value);
        Assert.True(ByClass(root, "toolhub-row").Count > 0);
        Assert.Single(ByClass(root, "toolhub-banner-warn"));
    }

    [Fact]
    public void UnsupportedExtensionsHost_StillBuildsBuiltInToolIndex()
    {
        var (root, store, _) = Mount(new PlainHeadlessHost(), null, ["--tool", "tools"]);
        WaitLoaded(root, store);
        Assert.Equal(ToolHub.BuiltInTools.Count, store.ToolHubEntries.Value.Count);
        Assert.All(store.ToolHubEntries.Value, e => Assert.Equal(ToolKind.Local, e.Kind));
        Assert.Equal(ToolHub.BuiltInTools.Count, store.ToolHubResults.Value.Count);
        Assert.Equal(ToolHub.BuiltInTools.Count, ByClass(root, "toolhub-row").Count);
        Assert.Contains("索引 10 个工具", TreeText(root));
        Assert.Contains("读取工作区文件", TreeText(root));
        Assert.Empty(ByClass(root, "toolhub-banner-warn"));
        // 没有 Skills / Plugins / MCP 类别计数
        Assert.Contains("MCP 0 · 技能 0 · 插件 0 · 内置 10", TreeText(root));

        // 搜索内置能力
        TypeInto(root, One(root, "toolhub-search-input"), "git stage");
        Assert.Contains("Git 部分暂存", TreeText(root));
        Assert.Contains("stage_partial_hunk", TreeText(root));
        Assert.True(store.ToolHubResults.Value.Count >= 1);
        Assert.All(store.ToolHubResults.Value, r => Assert.Equal(ToolKind.Local, r.Entry.Kind));

        // 固定 / 生成清单同样可用
        var row = RowWith(root, "Git 部分暂存");
        Assert.True(Click(root, ByClass(row, "toolhub-pin-btn").Single()));
        Assert.Contains("local:git.stage", store.ToolHubManifest.Value);
        Assert.Contains("Git 部分暂存", store.ToolHubManifest.Value);
    }
}
