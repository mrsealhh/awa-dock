using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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

public sealed class DiagnosticsTests
{
    sealed class FakeNotifyHost : IHostServices, INotificationHost
    {
        readonly DemoHostServices _inner = new("FakeHeadless", @"F:\fake\ws");
        readonly ConcurrentQueue<(string Title, string Body)> _notifications = new();

        public bool SupportsNotifications { get; set; } = true;
        public bool CanRunProcesses { get; set; }
        public bool ThrowOnNotify { get; set; }
        public Func<AgentRunRequest, Action<AgentEvent>, CancellationToken, Task>? AgentHandler { get; set; }

        public IReadOnlyList<(string Title, string Body)> Notifications => _notifications.ToArray();

        public string HostName => "FakeHeadless";
        public string DefaultWorkspace => @"F:\fake\ws";

        public IReadOnlyList<BackendInfo> DetectBackends() =>
        [
            new(AgentEventParser.BackendDemo, "Demo 离线脚本", "内置", "demo", "演示", true, "内置 v1", true),
            new(AgentEventParser.BackendOpenCode, "OpenCode", "ACP Agent", "opencode", "opencode acp", CanRunProcesses, CanRunProcesses ? "opencode 2.6.6" : "需桌面端"),
        ];

        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct)
        {
            if (AgentHandler is not null) return AgentHandler(request, onEvent, ct);
            return Task.FromException(new InvalidOperationException("agent failed for test"));
        }

        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) =>
            _inner.SetAcpConfigOptionAsync(backendId, workspace, sessionId, configId, value, ct);

        public Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct) =>
            _inner.RunShellAsync(command, cwd, onLine, ct);

        public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);

        public Task OpenUrlAsync(string url) => Task.CompletedTask;

        public void AttachPlatform(PlatformServices platform) { }

        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) =>
            _inner.ListWorkspaceFilesAsync(workspace, ct);

        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) =>
            _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);

        public bool SupportsAutoUpdate => false;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct) =>
            Task.FromResult(new UpdateCheckResult(false, false, null, "unsupported"));
        public Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct) =>
            Task.FromResult(new UpdateDownloadResult(false, string.Empty, string.Empty, "unsupported"));
        public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) => Task.FromResult(false);
        public void ExitForRestart() { }

        public Task<NotificationResult> NotifyAsync(string title, string body, CancellationToken ct)
        {
            if (ThrowOnNotify) throw new InvalidOperationException("notify boom");
            if (!SupportsNotifications) return Task.FromResult(new NotificationResult(false, "unsupported"));
            if (ct.IsCancellationRequested) return Task.FromResult(new NotificationResult(false, "cancelled"));
            _notifications.Enqueue((title, body));
            return Task.FromResult(new NotificationResult(true, "ok"));
        }
    }

    // ---------------------------------------------------------------- headless helpers

    static (UIRoot Root, AppStore Store, MainView View) Mount(IHostServices host, PreferencesStore? prefs = null, string[]? args = null)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(prefs, host);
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

    static void WaitUntil(Func<bool> condition, int timeoutMs = 2500)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            Thread.Sleep(10);
        Assert.True(condition(), "condition not met within timeout");
    }

    static void OpenDiagnosticsTab(UIRoot root)
    {
        Assert.True(Click(root, ByClass(root, "diag-tab").Single()));
    }

    // ---------------------------------------------------------------- diagnostics UI

    [Fact]
    public void TerminalTab_SwitchesToDiagnostics_CapturesToastsAndFilters()
    {
        var host = new FakeNotifyHost();
        var (root, store, _) = Mount(host);

        // 点击底部终端图标打开底部面板，默认仍是终端页签
        var rails = ByClass(root, "rail-btn");
        Assert.Equal(8, rails.Count);
        // 终端保持在最后（顺序：changes / git / files / extensions / tools / agents / usage / terminal）
        Assert.True(Click(root, rails[7]));
        Assert.True(store.BottomOpen.Value);
        Assert.Equal(AppStore.TerminalTabTerminal, store.TerminalTab.Value);
        Assert.Contains("命令面板", TreeText(root));
        Assert.Empty(ByClass(root, "diag-panel"));
        Assert.Single(ByClass(root, "diag-tab"));

        // 切到诊断日志页签：空状态
        OpenDiagnosticsTab(root);
        Assert.Equal(AppStore.TerminalTabDiagnostics, store.TerminalTab.Value);
        Assert.Single(ByClass(root, "diag-panel"));
        Assert.Contains("诊断日志中心", TreeText(root));
        Assert.Contains("暂无诊断日志", TreeText(root));
        Assert.Empty(ByClass(root, "diag-row"));

        // ShowToast 自动记入诊断日志；直接写入的日志也可见，最新在前
        store.ShowToast("提示保存成功", "ok");
        store.ShowToast("提示保存失败", "warn");
        store.ShowToast("后台收到新消息", "info");
        store.LogDiagnostic(LogLevel.Error, "agent", "测试错误", "错误详情内容", "demo-auth");
        Frames(root, 4);

        Assert.Equal(4, store.DiagnosticEntries.Value.Count);
        Assert.Equal(LogLevel.Success, store.DiagnosticEntries.Value[0].Level);
        Assert.Equal("toast", store.DiagnosticEntries.Value[0].Source);
        var rows = ByClass(root, "diag-row");
        Assert.Equal(4, rows.Count);
        Assert.Contains("测试错误", TreeText(rows[0]));
        Assert.Contains("diag-row-error", rows[0].Classes);
        Assert.Contains("后台收到新消息", TreeText(rows[1]));
        Assert.Contains("diag-row-info", rows[1].Classes);
        Assert.Contains("提示保存失败", TreeText(rows[2]));
        Assert.Contains("diag-row-warn", rows[2].Classes);
        Assert.Contains("提示保存成功", TreeText(rows[3]));
        Assert.Contains("diag-row-success", rows[3].Classes);
        Assert.Contains("demo-auth", TreeText(rows[0]));
        Assert.Contains("agent", TreeText(rows[0]));
        Assert.Equal("4", One(root, "terminal-tab-count").TextContent.Trim());
        Assert.Equal("1", One(root, "terminal-tab-err").TextContent.Trim());

        // 级别筛选
        Assert.True(Click(root, One(root, "diag-filter-warn")));
        Assert.Equal(LogLevel.Warn, store.DiagnosticsFilterLevel.Value);
        rows = ByClass(root, "diag-row");
        Assert.Single(rows);
        Assert.Contains("提示保存失败", TreeText(rows[0]));
        Assert.Contains("is-active", One(root, "diag-filter-warn").Classes);

        Assert.True(Click(root, One(root, "diag-filter-error")));
        rows = ByClass(root, "diag-row");
        Assert.Single(rows);
        Assert.Contains("测试错误", TreeText(rows[0]));
        Assert.Contains("错误详情内容", TreeText(rows[0]));

        Assert.True(Click(root, One(root, "diag-filter-all")));
        Assert.Null(store.DiagnosticsFilterLevel.Value);
        Assert.Equal(4, ByClass(root, "diag-row").Count);

        // 搜索（输入事件 -> store 状态，跨标题/详情/来源/会话）
        var inputEl = Assert.IsType<InputElement>(One(root, "diag-search-input"));
        Assert.True(inputEl.Focus());
        Frames(root, 2);
        root.Input.DispatchTextInput("错误详情");
        Frames(root, 3);
        Assert.Equal("错误详情", store.DiagnosticsSearch.Value);
        rows = ByClass(root, "diag-row");
        Assert.Single(rows);
        Assert.Contains("测试错误", TreeText(rows[0]));

        // 清空搜索按钮
        Assert.True(Click(root, One(root, "diag-search-clear")));
        Assert.Equal(string.Empty, store.DiagnosticsSearch.Value);
        Assert.Equal(4, ByClass(root, "diag-row").Count);

        // 无结果空状态
        inputEl = Assert.IsType<InputElement>(One(root, "diag-search-input"));
        Assert.True(inputEl.Focus());
        Frames(root, 2);
        root.Input.DispatchTextInput("zzz-no-such-log");
        Frames(root, 3);
        Assert.Empty(ByClass(root, "diag-row"));
        Assert.Contains("没有匹配的日志", TreeText(root));
        Assert.True(Click(root, One(root, "diag-search-clear")));
        Assert.Equal(4, ByClass(root, "diag-row").Count);

        // 切回终端页签仍保留终端行为
        Assert.True(Click(root, One(root, "terminal-tab-terminal")));
        Assert.Equal(AppStore.TerminalTabTerminal, store.TerminalTab.Value);
        Assert.Empty(ByClass(root, "diag-panel"));
        Assert.Contains("命令面板", TreeText(root));
    }

    [Fact]
    public void DiagnosticsPanel_PreviewMarkdownJson_CopyClearAndRefresh()
    {
        var host = new FakeNotifyHost();
        var (root, store, _) = Mount(host, null, ["--bottom"]);
        Assert.True(store.BottomOpen.Value);
        OpenDiagnosticsTab(root);

        store.LogDiagnostic(LogLevel.Info, "toast", "普通信息");
        store.LogDiagnostic(LogLevel.Success, "files", "文件已保存", "README.md");
        store.LogDiagnostic(LogLevel.Warn, "notify", "通知已跳过", "系统通知已关闭");
        store.LogDiagnostic(LogLevel.Error, "agent", "回合失败：登录", "401 Unauthorized", "demo-auth");
        Frames(root, 3);
        Assert.Equal(4, ByClass(root, "diag-row").Count);

        // 刷新不丢失条目、不产生额外日志
        Assert.True(Click(root, One(root, "diag-refresh")));
        Assert.Equal(4, store.DiagnosticEntries.Value.Count);
        Assert.Equal(4, ByClass(root, "diag-row").Count);

        // 导出 Markdown 预览
        Assert.True(Click(root, One(root, "diag-export-md")));
        Assert.Equal("markdown", store.DiagnosticsPreviewFormat.Value);
        Assert.Single(ByClass(root, "diag-preview"));
        var code = One(root, "diag-code-text");
        Assert.Contains("# AwaDock 诊断日志", code.TextContent);
        Assert.Contains("## 元数据", code.TextContent);
        Assert.Contains("## 错误（1）", code.TextContent);
        Assert.Contains("回合失败：登录", code.TextContent);
        Assert.Contains("README.md", code.TextContent);
        Assert.Contains("401 Unauthorized", code.TextContent);
        Assert.Contains("导出预览 · Markdown", TreeText(root));
        Assert.Single(ByClass(root, "diag-copy"));
        Assert.Single(ByClass(root, "diag-preview-close"));
        Assert.Empty(ByClass(root, "diag-row"));

        // 关闭预览回到列表
        Assert.True(Click(root, One(root, "diag-preview-close")));
        Assert.Equal(string.Empty, store.DiagnosticsPreviewText.Value);
        Assert.Empty(ByClass(root, "diag-preview"));
        Assert.Equal(4, ByClass(root, "diag-row").Count);

        // 导出 JSON 预览 + 复制结果提示（无头平台可能成功也可能不可用，两者都给出提示）
        Assert.True(Click(root, One(root, "diag-export-json")));
        Assert.Equal("json", store.DiagnosticsPreviewFormat.Value);
        Assert.Contains("导出预览 · JSON", TreeText(root));
        string json = One(root, "diag-code-text").TextContent;
        using (var doc = JsonDocument.Parse(json))
        {
            var r = doc.RootElement;
            Assert.Equal(1, r.GetProperty("version").GetInt32());
            Assert.Equal(4, r.GetProperty("counts").GetProperty("total").GetInt32());
            Assert.Equal(4, r.GetProperty("entries").GetArrayLength());
            Assert.Contains(r.GetProperty("entries").EnumerateArray(), e => e.GetProperty("title").GetString() == "回合失败：登录");
        }

        Assert.True(Click(root, One(root, "diag-copy")));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 2000 && !store.Toast.Value.Contains("复制", StringComparison.Ordinal))
        {
            Thread.Sleep(15);
            root.RunFrame();
        }
        Assert.Contains("复制", store.Toast.Value);
        Assert.True(Click(root, One(root, "diag-preview-close")));

        // 清空：日志/筛选/搜索/预览全部复位，且空状态不重新写入日志
        store.SetDiagnosticsFilter(LogLevel.Error);
        store.SetDiagnosticsSearch("登录");
        Frames(root, 2);
        Assert.True(Click(root, One(root, "diag-clear")));
        Assert.Empty(store.DiagnosticEntries.Value);
        Assert.Null(store.DiagnosticsFilterLevel.Value);
        Assert.Equal(string.Empty, store.DiagnosticsSearch.Value);
        Assert.Equal(string.Empty, store.DiagnosticsPreviewText.Value);
        Assert.Empty(ByClass(root, "diag-row"));
        Assert.Contains("暂无诊断日志", TreeText(root));
        // 先前的复制 Toast 可能还在，但清空后不再有新的日志条目
        Assert.Empty(store.DiagnosticEntries.Value);
    }

    // ---------------------------------------------------------------- notifications

    [Fact]
    public async Task NotificationsToggle_PersistsToPreferences_AndSuppressesHostCalls()
    {
        var prefs = new MemoryPreferencesStore();
        var host = new FakeNotifyHost { SupportsNotifications = true };
        var (root, store, _) = Mount(host, prefs, ["--bottom"]);
        OpenDiagnosticsTab(root);

        Assert.True(store.NotificationsEnabled.Value);
        Assert.True(store.SupportsNotifications);
        Assert.Contains("is-on", One(root, "diag-notify-toggle").Classes);
        Assert.Contains("当前宿主支持系统通知", One(root, "diag-notify-status").TextContent);

        var sent = await store.NotifyAsync("标题A", "正文A", "demo-auth");
        Assert.True(sent.Ok);
        var n = Assert.Single(host.Notifications);
        Assert.Equal("标题A", n.Title);
        Assert.Equal("正文A", n.Body);
        Assert.Contains(store.DiagnosticEntries.Value, e =>
            e.Level == LogLevel.Success && e.Source == "notify" && e.Title == "通知已发送" && e.SessionId == "demo-auth");
        Frames(root, 3);
        Assert.Contains("通知已发送", TreeText(root));

        // 点击开关关闭并持久化
        Assert.True(Click(root, One(root, "diag-notify-toggle")));
        Assert.False(store.NotificationsEnabled.Value);
        Assert.False(prefs.GetBool(AppStore.NotificationsPreferenceKey, true));
        Assert.DoesNotContain("is-on", One(root, "diag-notify-toggle").Classes);
        Assert.Contains("已关闭", One(root, "diag-notify-status").TextContent);

        var skipped = await store.NotifyAsync("标题B", "正文B");
        Assert.False(skipped.Ok);
        Assert.Single(host.Notifications);
        Assert.Contains(store.DiagnosticEntries.Value, e =>
            e.Level == LogLevel.Info && e.Source == "notify" && e.Title == "通知已跳过" && e.Detail.Contains("关闭", StringComparison.Ordinal));

        // 重新挂载偏好后保持关闭
        var restored = new AppStore { SkipDemoDelay = true };
        restored.AttachPreferences(prefs, host);
        Assert.False(restored.NotificationsEnabled.Value);
        restored.ToggleNotifications();
        Assert.True(restored.NotificationsEnabled.Value);
        Assert.True(prefs.GetBool(AppStore.NotificationsPreferenceKey, true));
        restored.Dispose();
    }

    [Fact]
    public async Task Notify_UnsupportedHostAndThrowingHost_AreSafeAndLogged()
    {
        // 宿主声明不支持通知：不调用，记录跳过
        var unsupportedHost = new FakeNotifyHost { SupportsNotifications = false };
        var prefs = new MemoryPreferencesStore();
        var (root, store, _) = Mount(unsupportedHost, prefs, ["--bottom"]);
        OpenDiagnosticsTab(root);
        Assert.False(store.SupportsNotifications);
        Assert.Contains("不支持系统通知", One(root, "diag-notify-status").TextContent);

        var res = await store.NotifyAsync("T1", "B1");
        Assert.False(res.Ok);
        Assert.Empty(unsupportedHost.Notifications);
        Assert.Contains(store.DiagnosticEntries.Value, e =>
            e.Source == "notify" && e.Title == "通知已跳过" && e.Detail.Contains("不支持", StringComparison.Ordinal));
        Frames(root, 3);
        Assert.Contains("通知已跳过", TreeText(root));

        // 宿主抛异常：Store 吞掉并返回失败结果、写入失败日志
        var throwHost = new FakeNotifyHost { SupportsNotifications = true, ThrowOnNotify = true };
        var store2 = new AppStore { SkipDemoDelay = true };
        store2.AttachPreferences(new MemoryPreferencesStore(), throwHost);
        var failed = await store2.NotifyAsync("T2", "B2");
        Assert.False(failed.Ok);
        Assert.Equal("notify boom", failed.Message);
        Assert.Empty(throwHost.Notifications);
        Assert.Contains(store2.DiagnosticEntries.Value, e =>
            e.Level == LogLevel.Warn && e.Source == "notify" && e.Title == "通知发送失败" && e.Detail.Contains("notify boom", StringComparison.Ordinal));
        store2.Dispose();
    }

    [Fact]
    public async Task DemoHostNotifications_AreRecordedInMemory_AndSupportToggle()
    {
        var demo = new DemoHostServices("Headless");
        Assert.True(demo.SupportsNotifications);
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, demo);
        Assert.True(store.SupportsNotifications);

        var res = await store.NotifyAsync("演示标题", "演示正文", "demo-auth");
        Assert.True(res.Ok);
        var n = Assert.Single(demo.Notifications);
        Assert.Equal("演示标题", n.Title);
        Assert.Equal("演示正文", n.Body);
        Assert.Equal(1, demo.NotificationCount);

        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            var canceled = await demo.NotifyAsync("取消", "不应记录", cts.Token);
            Assert.False(canceled.Ok);
        }
        Assert.Single(demo.Notifications);
        demo.ClearNotifications();
        Assert.Empty(demo.Notifications);
        Assert.Equal(0, demo.NotificationCount);
        store.Dispose();
    }

    // ---------------------------------------------------------------- agent hooks

    [Fact]
    public async Task AgentTurn_DemoSuccess_LogsAndNotifies_WithSessionTitleAndPreview()
    {
        var host = new FakeNotifyHost { SupportsNotifications = true, CanRunProcesses = false };
        var (root, store, _) = Mount(host, new MemoryPreferencesStore(), ["--bottom"]);
        OpenDiagnosticsTab(root);

        var s = store.NewSession();
        store.Send(s, "请检查 TokenGuard 并发");
        WaitUntil(() => s.Status.Value != SessionStatus.Running &&
            store.DiagnosticEntries.Value.Any(e => e.Source == "agent" && e.Title.Contains("回合完成", StringComparison.Ordinal)));
        WaitUntil(() => host.Notifications.Count == 1);
        Frames(root, 3);

        var entry = Assert.Single(store.DiagnosticEntries.Value, e => e.Source == "agent" && e.Title.Contains("回合完成", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Success, entry.Level);
        Assert.Equal(s.Id, entry.SessionId);
        Assert.Contains(s.Title.Value, entry.Title);
        Assert.Contains("耗时", entry.Detail);

        var n = Assert.Single(host.Notifications);
        Assert.Contains("回合完成", n.Title);
        Assert.Contains(s.Title.Value, n.Body);
        Assert.Contains(store.DiagnosticEntries.Value, e => e.Source == "notify" && e.Title == "通知已发送");

        Assert.Contains("回合完成", TreeText(root));
        Assert.Contains("通知已发送", TreeText(root));
    }

    [Fact]
    public async Task AgentTurn_Error_LogsFailureAndNotifies()
    {
        var host = new FakeNotifyHost { SupportsNotifications = true, CanRunProcesses = true };
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(new MemoryPreferencesStore(), host);

        var s = store.NewSession();
        Assert.Equal(AgentEventParser.BackendOpenCode, s.BackendId);
        store.Send(s, "触发一次错误回合");
        WaitUntil(() => s.Status.Value == SessionStatus.Error &&
            store.DiagnosticEntries.Value.Any(e => e.Source == "agent" && e.Title.Contains("回合失败", StringComparison.Ordinal)));
        WaitUntil(() => host.Notifications.Count == 1);

        var entry = Assert.Single(store.DiagnosticEntries.Value, e => e.Source == "agent" && e.Title.Contains("回合失败", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Equal(s.Id, entry.SessionId);
        Assert.Contains("agent failed for test", entry.Detail);

        var n = Assert.Single(host.Notifications);
        Assert.Contains("回合失败", n.Title);
        Assert.Contains(s.Title.Value, n.Body);
        Assert.Contains(store.DiagnosticEntries.Value, e => e.Source == "notify" && e.Title == "通知已发送");
        store.Dispose();
    }

    [Fact]
    public async Task AgentTurn_Cancel_LogsStopped_WithoutNotification_AndPermissionRequestIsLogged()
    {
        var host = new FakeNotifyHost { SupportsNotifications = true, CanRunProcesses = true };
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.AgentHandler = async (req, onEvent, ct) =>
        {
            started.TrySetResult(true);
            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
        };
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(new MemoryPreferencesStore(), host);
        var s = store.NewSession();

        // ACP 权限申请：只记录日志，不发送通知
        using (var permCts = new CancellationTokenSource())
        {
            var permTask = store.RequestPermissionAsync(s,
                new AgentPermissionRequest("执行命令", "execute", "git status", new[] { new AgentPermissionOption("allow", "允许", "allow") }),
                permCts.Token);
            var permEntry = Assert.Single(store.DiagnosticEntries.Value, e => e.Source == "agent" && e.Title.Contains("等待授权", StringComparison.Ordinal));
            Assert.Equal(LogLevel.Info, permEntry.Level);
            Assert.Contains("执行命令", permEntry.Title);
            Assert.Contains("execute", permEntry.Detail);
            Assert.Equal(s.Id, permEntry.SessionId);
            permCts.Cancel();
            var decision = await permTask;
            Assert.True(decision.Cancelled);
        }
        Assert.Empty(host.Notifications);

        store.Send(s, "启动后立刻取消");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        store.Stop(s);
        WaitUntil(() => s.Status.Value == SessionStatus.Idle &&
            store.DiagnosticEntries.Value.Any(e => e.Source == "agent" && e.Title.Contains("已停止", StringComparison.Ordinal)));

        var stopEntry = Assert.Single(store.DiagnosticEntries.Value, e => e.Source == "agent" && e.Title.Contains("已停止", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Info, stopEntry.Level);
        Assert.Equal(s.Id, stopEntry.SessionId);
        Assert.Empty(host.Notifications);
        store.Dispose();
    }
}
