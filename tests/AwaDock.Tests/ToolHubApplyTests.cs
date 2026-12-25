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

public sealed class ToolHubApplyTests
{
    // ---------------------------------------------------------------- hosts

    sealed class NoToolHubHost : IHostServices
    {
        readonly DemoHostServices _inner = new("NoToolHub", @"C:\fake\no-toolhub");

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

    sealed class FakeToolHubHost : IHostServices, IToolHubHost
    {
        readonly DemoHostServices _inner = new("Fake", @"C:\fake\toolhub");

        public int StatusCalls;
        public int ApplyCalls;
        public int RemoveCalls;
        public bool FailNextApply;
        public TaskCompletionSource<bool>? ApplyGate;
        public readonly List<ToolHubApplyPlan> ReceivedPlans = new();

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

        public Task<ToolHubApplyResult> GetToolHubStatusAsync(string workspace, ToolHubApplyPlan? expected, CancellationToken ct)
        {
            Interlocked.Increment(ref StatusCalls);
            var files = ToolHubApply.OwnedPaths.Select(p => new ToolHubAppliedFile(p, false, 0, string.Empty)).ToList();
            return Task.FromResult(new ToolHubApplyResult(true, ToolHubApplyStatus.NotApplied, string.Empty, files, string.Empty, string.Empty));
        }

        public async Task<ToolHubApplyResult> ApplyToolHubAsync(string workspace, ToolHubApplyPlan plan, CancellationToken ct)
        {
            Interlocked.Increment(ref ApplyCalls);
            ReceivedPlans.Add(plan);
            var gate = ApplyGate;
            if (gate is not null) await gate.Task.ConfigureAwait(true);
            if (FailNextApply)
            {
                FailNextApply = false;
                return new ToolHubApplyResult(false, ToolHubApplyStatus.Error, string.Empty, Array.Empty<ToolHubAppliedFile>(), "模拟写入失败：磁盘只读", string.Empty);
            }
            var files = plan.Files.Select(f => new ToolHubAppliedFile(f.RelativePath, true, f.SizeBytes, f.Hash)).ToList();
            return new ToolHubApplyResult(true, ToolHubApplyStatus.Applied, "2026-12-25T12:00:00.0000000Z", files, string.Empty, string.Empty);
        }

        public Task<ToolHubApplyResult> RemoveToolHubAsync(string workspace, CancellationToken ct)
        {
            Interlocked.Increment(ref RemoveCalls);
            return Task.FromResult(new ToolHubApplyResult(
                true, ToolHubApplyStatus.NotApplied, string.Empty, Array.Empty<ToolHubAppliedFile>(), string.Empty, "已移除工作区接入（3 个文件）"));
        }
    }

    // ---------------------------------------------------------------- harness

    static (UIRoot Root, AppStore Store, MainView View) Mount(IHostServices host, PreferencesStore? prefs = null, string[]? args = null)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(prefs ?? new MemoryPreferencesStore(), host);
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

    static void WaitUntil(UIRoot root, Func<bool> condition, int timeoutMs = 3000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
        {
            Frames(root, 1);
            Thread.Sleep(10);
        }
        Assert.True(condition(), "condition not met within timeout");
    }

    static Element RowWith(UIRoot root, string text)
    {
        var rows = ByClass(root, "toolhub-row");
        Assert.True(rows.Count > 0, "toolhub-row count=" + rows.Count + "\n" + TreeText(root));
        return rows.First(r => TreeText(r).Contains(text, StringComparison.Ordinal));
    }

    static void WaitLoaded(UIRoot root, AppStore store)
    {
        WaitUntil(root, () => store.ToolHubLoaded.Value && store.ToolHubEntries.Value.Count > 0);
    }

    static void Pin(UIRoot root, AppStore store, string rowText, string expectedId)
    {
        var row = RowWith(root, rowText);
        Assert.True(Click(root, ByClass(row, "toolhub-pin-btn").Single()));
        Assert.Contains(expectedId, store.ToolHubPinned.Value);
    }

    // ---------------------------------------------------------------- tests

    [Fact]
    public void WorkspaceApply_WithDemoHost_WritesUpdatesAndRemovesArtifacts()
    {
        var demo = new DemoHostServices("Headless", @"C:\fake\apply-ws");
        var (root, store, _) = Mount(demo, null, ["--tool", "tools"]);
        WaitLoaded(root, store);
        WaitUntil(root, () => store.ToolHubApplySupported.Value && !store.ToolHubApplyBusy.Value);

        Assert.Equal(ToolHubApplyStatus.NotApplied, store.ToolHubApplyState.Value);
        var badge = One(root, "toolhub-apply-badge");
        Assert.Contains("toolhub-apply-status", badge.Classes);
        Assert.Contains("is-notapplied", badge.Classes);
        Assert.Equal("未写入", TreeText(badge).Trim());
        var apply = One(root, "toolhub-apply-btn");
        Assert.Contains("toolhub-apply-btn", apply.Classes);
        Assert.Equal("写入工作区", TreeText(apply).Trim());
        Assert.Empty(ByClass(root, "toolhub-apply-files"));
        Assert.Empty(ByClass(root, "toolhub-apply-remove"));
        string panelText = TreeText(root);
        Assert.Contains("工作区接入", panelText);
        Assert.Contains(ToolHubApply.ManifestRelativePath, panelText);
        Assert.Contains(ToolHubApply.SkillRelativePath, panelText);
        Assert.Contains("尚未写入工作区", panelText);

        // 没有固定工具时拒绝写入并给出错误横幅
        Assert.True(Click(root, One(root, "toolhub-apply-btn")));
        WaitUntil(root, () => store.ToolHubApplyError.Value.Contains("请先固定至少一个工具", StringComparison.Ordinal));
        Assert.Equal(ToolHubApplyStatus.NotApplied, store.ToolHubApplyState.Value);
        Assert.Contains("请先固定至少一个工具", TreeText(One(root, "toolhub-apply-error")));
        Assert.Empty(demo.DemoToolHubSnapshot(store.Workspace.Value));

        // 固定一个工具后写入
        Pin(root, store, "读取工作区文件", "local:files.read");
        Assert.True(Click(root, One(root, "toolhub-apply-btn")));
        WaitUntil(root, () => !store.ToolHubApplyBusy.Value && store.ToolHubApplyState.Value == ToolHubApplyStatus.Applied);
        Assert.Equal(string.Empty, store.ToolHubApplyError.Value);
        Assert.Empty(ByClass(root, "toolhub-apply-error"));
        badge = One(root, "toolhub-apply-badge");
        Assert.Contains("is-applied", badge.Classes);
        Assert.Equal("已写入", TreeText(badge).Trim());
        Assert.Equal(3, store.ToolHubApplyFiles.Value.Count);
        Assert.Contains(ToolHubApply.ManifestRelativePath, store.ToolHubApplyFiles.Value);
        Assert.Contains(ToolHubApply.SkillRelativePath, store.ToolHubApplyFiles.Value);
        Assert.Contains(ToolHubApply.SearchSpecRelativePath, store.ToolHubApplyFiles.Value);
        string filesText = TreeText(One(root, "toolhub-apply-files"));
        Assert.Contains(ToolHubApply.ManifestRelativePath, filesText);
        Assert.Contains(ToolHubApply.SkillRelativePath, filesText);
        Assert.Single(ByClass(root, "toolhub-apply-remove"));
        Assert.Equal("更新清单", TreeText(One(root, "toolhub-apply-btn")).Trim());
        Assert.Contains("写入时间", TreeText(root));
        Assert.NotEmpty(store.ToolHubApplyAppliedAt.Value);

        var snapshot = demo.DemoToolHubSnapshot(store.Workspace.Value);
        Assert.Equal(3, snapshot.Count);
        Assert.True(snapshot.ContainsKey(ToolHubApply.ManifestRelativePath));
        Assert.True(snapshot.ContainsKey(ToolHubApply.SkillRelativePath));
        Assert.True(snapshot.ContainsKey(ToolHubApply.SearchSpecRelativePath));
        using (var manifestDoc = JsonDocument.Parse(snapshot[ToolHubApply.ManifestRelativePath]))
        {
            var rootEl = manifestDoc.RootElement;
            Assert.Equal(1, rootEl.GetProperty("version").GetInt32());
            Assert.False(string.IsNullOrEmpty(rootEl.GetProperty("generatedAt").GetString()));
            var tools = rootEl.GetProperty("tools");
            Assert.Equal(1, tools.GetArrayLength());
            Assert.Equal("local:files.read", tools[0].GetProperty("id").GetString());
            Assert.Equal("tool_search", rootEl.GetProperty("searchToolSpec").GetProperty("function").GetProperty("name").GetString());
        }
        string skill = snapshot[ToolHubApply.SkillRelativePath];
        Assert.StartsWith("---\nname: awa-tool-search\n", skill, StringComparison.Ordinal);
        Assert.Contains("读取工作区文件", skill);
        Assert.Contains(ToolHubApply.ManifestRelativePath, skill);
        Assert.Contains("tool_search", skill);
        using (var specDoc = JsonDocument.Parse(snapshot[ToolHubApply.SearchSpecRelativePath]))
        {
            Assert.Equal("tool_search", specDoc.RootElement.GetProperty("function").GetProperty("name").GetString());
        }

        // 固定项变化 → 状态立即变为需要更新，演示宿主文件仍是旧内容
        Pin(root, store, "code-review", "skill:code-review");
        Assert.Equal(ToolHubApplyStatus.Outdated, store.ToolHubApplyState.Value);
        badge = One(root, "toolhub-apply-badge");
        Assert.Contains("is-outdated", badge.Classes);
        Assert.Equal("需要更新", TreeText(badge).Trim());
        Assert.Equal("更新清单", TreeText(One(root, "toolhub-apply-btn")).Trim());
        Assert.Contains("更新", TreeText(root));
        using (var oldDoc = JsonDocument.Parse(snapshot[ToolHubApply.ManifestRelativePath]))
        {
            Assert.Equal(1, oldDoc.RootElement.GetProperty("tools").GetArrayLength());
        }

        // 更新清单：写入包含两个固定工具的新内容
        Assert.True(Click(root, One(root, "toolhub-apply-btn")));
        WaitUntil(root, () => !store.ToolHubApplyBusy.Value && store.ToolHubApplyState.Value == ToolHubApplyStatus.Applied);
        snapshot = demo.DemoToolHubSnapshot(store.Workspace.Value);
        using (var newDoc = JsonDocument.Parse(snapshot[ToolHubApply.ManifestRelativePath]))
        {
            var tools = newDoc.RootElement.GetProperty("tools");
            Assert.Equal(2, tools.GetArrayLength());
            var ids = tools.EnumerateArray().Select(t => t.GetProperty("id").GetString()).ToArray();
            Assert.Contains("local:files.read", ids);
            Assert.Contains("skill:code-review", ids);
        }
        Assert.Contains("code-review", snapshot[ToolHubApply.SkillRelativePath]);
        Assert.Contains("is-applied", One(root, "toolhub-apply-badge").Classes);

        // 移除接入：清空宿主文件与界面状态，固定项保持不变
        Assert.True(Click(root, One(root, "toolhub-apply-remove")));
        WaitUntil(root, () => !store.ToolHubApplyBusy.Value && store.ToolHubApplyState.Value == ToolHubApplyStatus.NotApplied);
        Assert.Empty(demo.DemoToolHubSnapshot(store.Workspace.Value));
        Assert.Empty(store.ToolHubApplyFiles.Value);
        Assert.Empty(ByClass(root, "toolhub-apply-files"));
        Assert.Empty(ByClass(root, "toolhub-apply-remove"));
        badge = One(root, "toolhub-apply-badge");
        Assert.Contains("is-notapplied", badge.Classes);
        Assert.Equal("未写入", TreeText(badge).Trim());
        Assert.Equal(2, store.ToolHubPinned.Value.Count);
        Assert.Contains("已移除", store.ToolHubApplyMessage.Value);
        Assert.Contains("已移除", TreeText(root));

        // 再次写入仍可用
        Assert.True(Click(root, One(root, "toolhub-apply-btn")));
        WaitUntil(root, () => !store.ToolHubApplyBusy.Value && store.ToolHubApplyState.Value == ToolHubApplyStatus.Applied);
        Assert.Equal(3, demo.DemoToolHubSnapshot(store.Workspace.Value).Count);
    }

    [Fact]
    public void WorkspaceApply_BusyGuardAndFailureKeepPanelUsable()
    {
        var host = new FakeToolHubHost();
        var (root, store, _) = Mount(host, null, ["--tool", "tools"]);
        WaitLoaded(root, store);
        WaitUntil(root, () => store.ToolHubApplySupported.Value && !store.ToolHubApplyBusy.Value);
        Pin(root, store, "读取工作区文件", "local:files.read");

        // 让写入挂起，验证忙碌态禁用与重复点击防护
        host.ApplyGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(Click(root, One(root, "toolhub-apply-btn")));
        WaitUntil(root, () => store.ToolHubApplyBusy.Value);
        var busyBtn = One(root, "toolhub-apply-btn");
        Assert.Contains("is-disabled", busyBtn.Classes);
        Assert.Contains("写入中", TreeText(busyBtn));
        Assert.Contains("is-disabled", One(root, "toolhub-apply-refresh").Classes);
        Assert.True(Click(root, One(root, "toolhub-apply-btn")));
        Assert.True(Click(root, One(root, "toolhub-apply-refresh")));
        Assert.Equal(1, host.ApplyCalls);
        Assert.False(store.ToolHubApplyState.Value == ToolHubApplyStatus.Applied);

        host.ApplyGate.SetResult(true);
        host.ApplyGate = null;
        WaitUntil(root, () => !store.ToolHubApplyBusy.Value && store.ToolHubApplyState.Value == ToolHubApplyStatus.Applied);
        Assert.Equal(1, host.ApplyCalls);
        Assert.Single(host.ReceivedPlans);
        var sent = host.ReceivedPlans[0];
        Assert.True(sent.Ok);
        Assert.Equal(3, sent.Files.Count);
        Assert.Contains("local:files.read", sent.Files[0].Content);
        Assert.StartsWith("---\nname: awa-tool-search\n", sent.Files[1].Content, StringComparison.Ordinal);
        Assert.Contains("tool_search", sent.Files[2].Content);
        Assert.Equal(3, store.ToolHubApplyFiles.Value.Count);
        Assert.Equal(string.Empty, store.ToolHubApplyError.Value);

        // 固定项变化 → 需要更新；模拟写入失败：显示错误横幅，状态错误但面板仍可重试
        Pin(root, store, "查看 Git 改动", "local:git.status");
        Assert.Equal(ToolHubApplyStatus.Outdated, store.ToolHubApplyState.Value);
        host.FailNextApply = true;
        Assert.True(Click(root, One(root, "toolhub-apply-btn")));
        WaitUntil(root, () => !store.ToolHubApplyBusy.Value && store.ToolHubApplyError.Value.Contains("模拟写入失败", StringComparison.Ordinal));
        Assert.Equal(ToolHubApplyStatus.Error, store.ToolHubApplyState.Value);
        Assert.Contains("is-error", One(root, "toolhub-apply-badge").Classes);
        Assert.Equal("错误", TreeText(One(root, "toolhub-apply-badge")).Trim());
        Assert.Contains("模拟写入失败：磁盘只读", TreeText(One(root, "toolhub-apply-error")));
        Assert.Equal(2, host.ApplyCalls);
        Assert.Empty(store.ToolHubApplyMessage.Value);
        // 失败后按钮仍可点击并重试成功
        Assert.DoesNotContain("is-disabled", One(root, "toolhub-apply-btn").Classes);
        Assert.True(Click(root, One(root, "toolhub-apply-btn")));
        WaitUntil(root, () => !store.ToolHubApplyBusy.Value && store.ToolHubApplyState.Value == ToolHubApplyStatus.Applied);
        Assert.Equal(3, host.ApplyCalls);
        Assert.Equal(string.Empty, store.ToolHubApplyError.Value);
        Assert.Empty(ByClass(root, "toolhub-apply-error"));
        Assert.Contains("is-applied", One(root, "toolhub-apply-badge").Classes);
        Assert.Equal(3, store.ToolHubApplyFiles.Value.Count);

        // 移除调用宿主并回到未写入
        Assert.True(Click(root, One(root, "toolhub-apply-remove")));
        WaitUntil(root, () => !store.ToolHubApplyBusy.Value && store.ToolHubApplyState.Value == ToolHubApplyStatus.NotApplied);
        Assert.Equal(1, host.RemoveCalls);
        Assert.Empty(store.ToolHubApplyFiles.Value);
        Assert.Equal("未写入", TreeText(One(root, "toolhub-apply-badge")).Trim());
    }

    [Fact]
    public void WorkspaceApply_UnsupportedHostShowsUnsupportedState()
    {
        var (root, store, _) = Mount(new NoToolHubHost(), null, ["--tool", "tools"]);
        WaitLoaded(root, store);
        WaitUntil(root, () => store.ToolHubApplyState.Value == ToolHubApplyStatus.Unsupported);

        var badge = One(root, "toolhub-apply-badge");
        Assert.Contains("is-unsupported", badge.Classes);
        Assert.Equal("不支持", TreeText(badge).Trim());
        Assert.False(store.ToolHubApplySupported.Value);
        Assert.Contains("不支持", TreeText(root));
        Assert.Contains("仅桌面端", TreeText(root));
        Assert.Contains("is-disabled", One(root, "toolhub-apply-btn").Classes);
        Assert.Empty(ByClass(root, "toolhub-apply-remove"));

        // 点击仍给出提示而不崩溃、不改变状态
        Assert.True(Click(root, One(root, "toolhub-apply-btn")));
        WaitUntil(root, () => store.ToolHubApplyError.Value.Contains("当前宿主不支持工作区接入", StringComparison.Ordinal));
        Assert.Equal(ToolHubApplyStatus.Unsupported, store.ToolHubApplyState.Value);
        Assert.Contains("当前宿主不支持工作区接入", TreeText(One(root, "toolhub-apply-error")));
        Assert.Empty(ByClass(root, "toolhub-apply-files"));
    }

    [Fact]
    public async Task WorkspaceApply_StatusReloadsFromHostIgnoringTimestamp_AndDetectsExternalChange()
    {
        var demo = new DemoHostServices("Headless", @"C:\fake\reload-ws");
        var prefs = new MemoryPreferencesStore();
        var (root1, store1, _) = Mount(demo, prefs, ["--tool", "tools"]);
        WaitLoaded(root1, store1);
        WaitUntil(root1, () => store1.ToolHubApplySupported.Value && !store1.ToolHubApplyBusy.Value);
        Pin(root1, store1, "读取工作区文件", "local:files.read");
        Assert.True(Click(root1, One(root1, "toolhub-apply-btn")));
        WaitUntil(root1, () => !store1.ToolHubApplyBusy.Value && store1.ToolHubApplyState.Value == ToolHubApplyStatus.Applied);

        // 重新挂载（新 store、相同偏好与同一宿主）→ 状态应自动识别为已写入（忽略生成时间差异）
        var (root2, store2, _) = Mount(demo, prefs, ["--tool", "tools"]);
        WaitLoaded(root2, store2);
        WaitUntil(root2, () => store2.ToolHubApplySupported.Value && store2.ToolHubApplyState.Value == ToolHubApplyStatus.Applied);
        Assert.NotEmpty(store2.ToolHubApplyFiles.Value);
        Assert.Equal("已写入", TreeText(One(root2, "toolhub-apply-badge")).Trim());
        Assert.Contains("更新清单", TreeText(One(root2, "toolhub-apply-btn")));
        Assert.Contains(ToolHubApply.ManifestRelativePath, TreeText(One(root2, "toolhub-apply-files")));

        // Reset 后重新读取状态仍为已写入
        store2.ResetToolHubApplyState();
        Frames(root2, 1);
        Assert.Equal(ToolHubApplyStatus.NotApplied, store2.ToolHubApplyState.Value);
        Assert.Empty(store2.ToolHubApplyFiles.Value);
        Assert.Equal("未写入", TreeText(One(root2, "toolhub-apply-badge")).Trim());
        await store2.EnsureToolHubApplyStatusAsync();
        Frames(root2, 2);
        Assert.Equal(ToolHubApplyStatus.Applied, store2.ToolHubApplyState.Value);
        Assert.Equal("已写入", TreeText(One(root2, "toolhub-apply-badge")).Trim());

        // 宿主磁盘内容被外部改成另一份（固定项不同）→ 刷新状态后变为需要更新
        string ts = DateTimeOffset.UtcNow.ToString("O");
        string manifest = ToolHubApply.BuildWorkspaceManifestJson(store2.ToolHubEntries.Value, new[] { "local:files.read", "local:git.status" }, new ToolHubBudget(store2.ToolHubBudget.Value), ts);
        string skill = ToolHubApply.BuildToolSearchSkillMarkdown(store2.ToolHubEntries.Value, new[] { "local:files.read", "local:git.status" }, new ToolHubBudget(store2.ToolHubBudget.Value), ts);
        string spec = ToolHubApply.BuildToolSearchSpecJson(new ToolHubBudget(store2.ToolHubBudget.Value));
        var externalPlan = ToolHubApply.BuildApplyPlan(manifest, skill, spec);
        Assert.True(externalPlan.Ok);
        var externalResult = await demo.ApplyToolHubAsync(store2.Workspace.Value, externalPlan, CancellationToken.None);
        Assert.True(externalResult.Ok);
        Assert.True(Click(root2, One(root2, "toolhub-apply-refresh")));
        WaitUntil(root2, () => !store2.ToolHubApplyBusy.Value && store2.ToolHubApplyState.Value == ToolHubApplyStatus.Outdated);
        Assert.Equal("需要更新", TreeText(One(root2, "toolhub-apply-badge")).Trim());
        Assert.Equal("更新清单", TreeText(One(root2, "toolhub-apply-btn")).Trim());

        // 更新后重新对齐，移除后再次刷新为未写入
        Assert.True(Click(root2, One(root2, "toolhub-apply-btn")));
        WaitUntil(root2, () => !store2.ToolHubApplyBusy.Value && store2.ToolHubApplyState.Value == ToolHubApplyStatus.Applied);
        Assert.True(Click(root2, One(root2, "toolhub-apply-remove")));
        WaitUntil(root2, () => !store2.ToolHubApplyBusy.Value && store2.ToolHubApplyState.Value == ToolHubApplyStatus.NotApplied);
        Assert.Empty(demo.DemoToolHubSnapshot(store2.Workspace.Value));
    }
}
