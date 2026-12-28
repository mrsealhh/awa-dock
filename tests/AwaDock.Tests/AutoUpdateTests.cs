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

public sealed class AutoUpdateTests
{
    sealed class FakeUpdateHost : IHostServices
    {
        readonly DemoHostServices _inner = new("FakeDesktop");

        public bool SupportsAutoUpdate { get; set; } = true;
        public UpdateCheckResult CheckResult { get; set; } = new(true, false, null, "已是最新版本");
        public Func<CancellationToken, Task<UpdateCheckResult>>? CheckHandler { get; set; }
        public UpdateDownloadResult DownloadResult { get; set; } =
            new(true, @"C:\fake\updates\AwaDock-1.3.0.exe", new string('a', 64), "已下载并校验 SHA-256");
        public Action<Action<UpdateProgress>>? DownloadBehavior { get; set; }
        public bool ApplyResult { get; set; } = true;

        public int CheckCalls;
        public int DownloadCalls;
        public int ApplyCalls;
        public bool ExitCalled;
        public string? AppliedPath;
        public string? LastOpenedUrl;

        public string HostName => _inner.HostName;
        public bool CanRunProcesses => _inner.CanRunProcesses;
        public string DefaultWorkspace => _inner.DefaultWorkspace;
        public IReadOnlyList<BackendInfo> DetectBackends() => _inner.DetectBackends();
        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct) => _inner.RunAgentAsync(request, onEvent, ct);
        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) =>
            _inner.SetAcpConfigOptionAsync(backendId, workspace, sessionId, configId, value, ct);
        public Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct) => _inner.RunShellAsync(command, cwd, onLine, ct);
        public Task<string?> PickFolderAsync() => _inner.PickFolderAsync();
        public Task OpenUrlAsync(string url) { LastOpenedUrl = url; return Task.CompletedTask; }
        public void AttachPlatform(PlatformServices platform) { }
        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) => _inner.ListWorkspaceFilesAsync(workspace, ct);
        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) => _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);

        public Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct)
        {
            Interlocked.Increment(ref CheckCalls);
            if (CheckHandler is not null) return CheckHandler(ct);
            return Task.FromResult(CheckResult);
        }

        public Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct)
        {
            Interlocked.Increment(ref DownloadCalls);
            if (DownloadBehavior is not null)
            {
                DownloadBehavior(p => onProgress?.Invoke(p));
                return Task.FromResult(DownloadResult);
            }
            onProgress?.Invoke(new UpdateProgress(0, 0, 1000, "下载中"));
            onProgress?.Invoke(new UpdateProgress(50, 500, 1000, "下载中"));
            onProgress?.Invoke(new UpdateProgress(100, 1000, 1000, "校验中"));
            return Task.FromResult(DownloadResult);
        }

        public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct)
        {
            Interlocked.Increment(ref ApplyCalls);
            AppliedPath = downloadedExePath;
            return Task.FromResult(ApplyResult);
        }

        public void ExitForRestart() => ExitCalled = true;
    }

    static UpdateRelease Release(string version = "1.3.0", string tag = "v1.3.0", string title = "AwaDock 1.3.0") =>
        new(version, tag, title, "## 更新内容\n- 应用内自动更新\n- 校验 SHA-256", "https://github.com/mrsealhh/awa-dock/releases/tag/v1.3.0",
            "https://github.com/mrsealhh/awa-dock/releases/download/v1.3.0/AwaDock.exe",
            "https://github.com/mrsealhh/awa-dock/releases/download/v1.3.0/SHA256SUMS.txt",
            "2026-12-20T08:00:00Z", 42_000_000);

    static AppStore NewStore(FakeUpdateHost host, PreferencesStore? prefs = null, int autoDelayMs = 600_000)
    {
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = autoDelayMs };
        store.AttachPreferences(prefs ?? new MemoryPreferencesStore(), host);
        return store;
    }

    static async Task WaitUntil(Func<bool> condition, int timeoutMs = 2000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            await Task.Delay(10);
        Assert.True(condition(), "condition not met within timeout");
    }

    [Fact]
    public async Task ManualCheck_FindsUpdate_SetsStateAndToast()
    {
        var host = new FakeUpdateHost { CheckResult = new(true, true, Release(), "发现新版本 v1.3.0") };
        var store = NewStore(host);
        try
        {
            Assert.True(store.SupportsAutoUpdate);
            await store.CheckForUpdatesAsync(true);

            Assert.Equal(1, host.CheckCalls);
            Assert.NotNull(store.UpdateAvailable.Value);
            Assert.Equal("1.3.0", store.UpdateAvailable.Value!.Version);
            Assert.Equal("发现新版本 v1.3.0", store.UpdateMessage.Value);
            Assert.Equal("发现新版本 v1.3.0", store.Toast.Value);
            Assert.False(store.UpdateChecking.Value);
            Assert.True(store.UpdateHasUpdate);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task ManualCheck_UpToDate_ShowsToast()
    {
        var host = new FakeUpdateHost { CheckResult = new(true, false, Release("1.2.0"), "已是最新版本") };
        var store = NewStore(host);
        try
        {
            await store.CheckForUpdatesAsync(true);
            Assert.Null(store.UpdateAvailable.Value);
            Assert.Equal("已是最新版本", store.UpdateMessage.Value);
            Assert.Equal("已是最新版本", store.Toast.Value);
            Assert.Equal("ok", store.ToastKind.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task AutoCheck_SuppressesSkippedVersion_ButManualStillShows()
    {
        var prefs = new MemoryPreferencesStore();
        var host = new FakeUpdateHost { CheckResult = new(true, true, Release(), "发现新版本 v1.3.0") };
        var store = NewStore(host, prefs);
        try
        {
            await store.CheckForUpdatesAsync(true);
            store.SkipUpdateVersion();

            Assert.Null(store.UpdateAvailable.Value);
            Assert.Equal("v1.3.0", store.UpdateSkippedTag.Value);
            Assert.Equal("v1.3.0", prefs.GetString(AppStore.PrefUpdateSkip, ""));
            string toastAfterSkip = store.Toast.Value;
            Assert.Contains("已跳过", toastAfterSkip);

            await store.CheckForUpdatesAsync(false);
            Assert.Null(store.UpdateAvailable.Value);
            Assert.Equal("已跳过 v1.3.0", store.UpdateMessage.Value);
            Assert.Equal(toastAfterSkip, store.Toast.Value);

            await store.CheckForUpdatesAsync(true);
            Assert.NotNull(store.UpdateAvailable.Value);
            Assert.Equal("发现新版本 v1.3.0", store.Toast.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task SkipPersistence_RestoresSkippedTagOnNextAttach()
    {
        var prefs = new MemoryPreferencesStore();
        var host = new FakeUpdateHost();
        var store = NewStore(host, prefs);
        try
        {
            store.UpdateAvailable.Value = Release();
            store.SkipUpdateVersion();
            store.Dispose();

            var store2 = NewStore(new FakeUpdateHost(), prefs);
            try
            {
                Assert.Equal("v1.3.0", store2.UpdateSkippedTag.Value);
                store2.ClearSkippedVersion();
                Assert.Equal(string.Empty, store2.UpdateSkippedTag.Value);
            }
            finally { store2.Dispose(); }
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task Download_Success_SetsReadyPathMessageAndProgress()
    {
        var host = new FakeUpdateHost();
        var store = NewStore(host);
        try
        {
            store.UpdateAvailable.Value = Release();
            var observed = new List<int>();
            host.DownloadBehavior = emit =>
            {
                emit(new UpdateProgress(0, 0, 1000, "下载中"));
                observed.Add(store.UpdateProgress.Value);
                emit(new UpdateProgress(40, 400, 1000, "下载中"));
                observed.Add(store.UpdateProgress.Value);
                emit(new UpdateProgress(100, 1000, 1000, "校验中"));
                observed.Add(store.UpdateProgress.Value);
            };

            await store.DownloadUpdateAsync();

            Assert.Equal(1, host.DownloadCalls);
            Assert.Equal(new[] { 0, 40, 100 }, observed);
            Assert.Equal(100, store.UpdateProgress.Value);
            Assert.Equal(host.DownloadResult.FilePath, store.UpdateReadyPath.Value);
            Assert.Equal("已下载并校验 SHA-256", store.UpdateMessage.Value);
            Assert.False(store.UpdateDownloading.Value);
            Assert.Contains("更新已下载", store.Toast.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task Download_Failure_ShowsErrorAndKeepsReadyPathEmpty()
    {
        var host = new FakeUpdateHost
        {
            DownloadResult = new UpdateDownloadResult(false, "", "", "SHA-256 校验失败，更新包可能已损坏"),
        };
        var store = NewStore(host);
        try
        {
            store.UpdateAvailable.Value = Release();
            await store.DownloadUpdateAsync();

            Assert.Equal(string.Empty, store.UpdateReadyPath.Value);
            Assert.Equal("SHA-256 校验失败，更新包可能已损坏", store.UpdateMessage.Value);
            Assert.False(store.UpdateDownloading.Value);
            Assert.Contains("SHA-256 校验失败", store.Toast.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task Download_GuardedWhenNoAvailableRelease()
    {
        var host = new FakeUpdateHost();
        var store = NewStore(host);
        try
        {
            await store.DownloadUpdateAsync();
            Assert.Equal(0, host.DownloadCalls);
            Assert.Equal(string.Empty, store.UpdateReadyPath.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task UpdateAndRestart_DownloadsThenInstallsAndExits_WithoutSecondClick()
    {
        var host = new FakeUpdateHost { ApplyResult = true };
        var store = NewStore(host);
        try
        {
            store.UpdateAvailable.Value = Release();
            await store.UpdateAndRestartAsync();

            Assert.Equal(1, host.DownloadCalls);
            Assert.Equal(1, host.ApplyCalls);
            Assert.Equal(host.DownloadResult.FilePath, host.AppliedPath);
            Assert.True(host.ExitCalled);
            Assert.False(store.UpdateInstalling.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task UpdateAndRestart_StopsWhenDownloadFails()
    {
        var host = new FakeUpdateHost
        {
            DownloadResult = new UpdateDownloadResult(false, "", "", "下载失败"),
        };
        var store = NewStore(host);
        try
        {
            store.UpdateAvailable.Value = Release();
            await store.UpdateAndRestartAsync();

            Assert.Equal(1, host.DownloadCalls);
            Assert.Equal(0, host.ApplyCalls);
            Assert.False(host.ExitCalled);
            Assert.Equal("下载失败", store.UpdateMessage.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task SettingsUi_OneClickPrimary_TriggersDownloadInstallExit()
    {
        var host = new FakeUpdateHost { CheckResult = new(true, true, Release(), "发现新版本 v1.3.0") };
        var (root, store) = MountSettings(host);
        try
        {
            await store.CheckForUpdatesAsync(true);
            Frames(root);
            var primary = Assert.Single(All(root.RootElement).Where(e => e.Classes.Contains("update-primary")));
            Assert.True(root.Input.DispatchClick(primary));
            await WaitUntil(() => host.ExitCalled);
            Assert.Equal(1, host.DownloadCalls);
            Assert.Equal(1, host.ApplyCalls);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task Install_AppliesHelperThenExits()
    {
        var host = new FakeUpdateHost { ApplyResult = true };
        var store = NewStore(host);
        try
        {
            store.UpdateAvailable.Value = Release();
            await store.DownloadUpdateAsync();
            await store.InstallUpdateAsync();

            Assert.Equal(1, host.ApplyCalls);
            Assert.Equal(host.DownloadResult.FilePath, host.AppliedPath);
            Assert.True(host.ExitCalled);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task Install_HelperFailure_DoesNotExitAndShowsError()
    {
        var host = new FakeUpdateHost { ApplyResult = false };
        var store = NewStore(host);
        try
        {
            store.UpdateAvailable.Value = Release();
            await store.DownloadUpdateAsync();
            await store.InstallUpdateAsync();

            Assert.False(host.ExitCalled);
            Assert.Contains("无法启动更新助手", store.UpdateMessage.Value);
            Assert.Contains("无法启动更新助手", store.Toast.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task Install_RequiresReadyPath()
    {
        var host = new FakeUpdateHost();
        var store = NewStore(host);
        try
        {
            await store.InstallUpdateAsync();
            Assert.Equal(0, host.ApplyCalls);
            Assert.False(host.ExitCalled);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task BrowserHost_Unsupported_ReturnsFriendlyMessageWithoutThrowing()
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(new MemoryPreferencesStore(), new DemoHostServices("Headless"));
        try
        {
            Assert.False(store.SupportsAutoUpdate);
            await store.CheckForUpdatesAsync(true);

            Assert.Equal("浏览器端不支持应用内更新，请前往 GitHub Releases 下载", store.UpdateMessage.Value);
            Assert.Null(store.UpdateAvailable.Value);
            Assert.Equal("浏览器端不支持应用内更新，请前往 GitHub Releases 下载", store.Toast.Value);

            await store.DownloadUpdateAsync();
            await store.InstallUpdateAsync();
            Assert.Equal(string.Empty, store.UpdateReadyPath.Value);
            Assert.False(store.UpdateChecking.Value);
            Assert.False(store.UpdateDownloading.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void ToggleAutoCheck_PersistsPreference()
    {
        var prefs = new MemoryPreferencesStore();
        var host = new FakeUpdateHost();
        var store = NewStore(host, prefs);
        try
        {
            Assert.True(store.UpdateAutoCheck.Value);
            Assert.True(prefs.GetBool(AppStore.PrefUpdateAuto, true));

            store.ToggleUpdateAutoCheck();
            Assert.False(store.UpdateAutoCheck.Value);
            Assert.False(prefs.GetBool(AppStore.PrefUpdateAuto, true));

            store.SetUpdateAutoCheck(true);
            Assert.True(store.UpdateAutoCheck.Value);
            Assert.True(prefs.GetBool(AppStore.PrefUpdateAuto, false));
        }
        finally { store.Dispose(); }

        var store2 = NewStore(new FakeUpdateHost(), prefs);
        try
        {
            Assert.True(store2.UpdateAutoCheck.Value);
        }
        finally { store2.Dispose(); }
    }

    [Fact]
    public async Task AutoCheck_DoesNotBlockAttach_AndRunsDelayedInBackground()
    {
        var gate = new TaskCompletionSource<UpdateCheckResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = new FakeUpdateHost { CheckHandler = _ => gate.Task };
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 20 };
        try
        {
            var sw = Stopwatch.StartNew();
            store.AttachPreferences(new MemoryPreferencesStore(), host);
            long attachMs = sw.ElapsedMilliseconds;
            Assert.True(attachMs < 500, $"AttachPreferences blocked for {attachMs}ms");

            await WaitUntil(() => Volatile.Read(ref host.CheckCalls) == 1);
            Assert.True(store.UpdateChecking.Value);
            gate.SetResult(new UpdateCheckResult(true, true, Release(), "发现新版本 v1.3.0"));
            await WaitUntil(() => store.UpdateAvailable.Value is not null);
            Assert.Equal("发现新版本 v1.3.0", store.Toast.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task AutoCheck_UpToDate_DoesNotToast()
    {
        var host = new FakeUpdateHost { CheckResult = new(true, false, null, "已是最新版本") };
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 15 };
        try
        {
            store.AttachPreferences(new MemoryPreferencesStore(), host);
            await WaitUntil(() => host.CheckCalls == 1 && store.UpdateMessage.Value == "已是最新版本");
            Assert.Equal(string.Empty, store.Toast.Value);
            Assert.Null(store.UpdateAvailable.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task AutoCheck_Disabled_DoesNotCallHost()
    {
        var prefs = new MemoryPreferencesStore();
        prefs.SetBool(AppStore.PrefUpdateAuto, false);
        var host = new FakeUpdateHost { CheckResult = new(true, true, Release(), "发现新版本 v1.3.0") };
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 10 };
        try
        {
            store.AttachPreferences(prefs, host);
            await Task.Delay(80);
            Assert.Equal(0, host.CheckCalls);
            Assert.False(store.UpdateAutoCheck.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task Dispose_CancelsPendingAutoCheck()
    {
        var host = new FakeUpdateHost { CheckResult = new(true, true, Release(), "发现新版本 v1.3.0") };
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 40 };
        store.AttachPreferences(new MemoryPreferencesStore(), host);
        store.Dispose();
        await Task.Delay(120);
        Assert.Equal(0, host.CheckCalls);
    }

    // ---------------------------------------------------------------- UI

    static IEnumerable<Element> All(Element root)
    {
        foreach (var child in root.ElementChildren)
        {
            yield return child;
            foreach (var d in All(child)) yield return d;
        }
    }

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

    static (UIRoot Root, AppStore Store) MountSettings(FakeUpdateHost host)
    {
        var store = NewStore(host);
        var root = new UIRoot();
        root.Mount(new MainView { Store = store });
        for (int i = 0; i < 3; i++) root.RunFrame();
        store.OpenDialog("settings");
        for (int i = 0; i < 3; i++) root.RunFrame();
        return (root, store);
    }

    static void Frames(UIRoot root, int count = 3)
    {
        for (int i = 0; i < count; i++) root.RunFrame();
    }

    [Fact]
    public async Task SettingsUi_Desktop_ShowsUpdateSectionAndReleaseCard()
    {
        var host = new FakeUpdateHost { CheckResult = new(true, true, Release(), "发现新版本 v1.3.0") };
        var (root, store) = MountSettings(host);
        try
        {
            string initial = TreeText(root.RootElement);
            Assert.Contains("软件更新", initial);
            Assert.Contains("AwaDock v" + AppStore.AppVersion, initial);
            Assert.Contains("启动时自动检查更新", initial);
            Assert.Contains("检查更新", initial);

            await store.CheckForUpdatesAsync(true);
            Frames(root);
            string text = TreeText(root.RootElement);
            Assert.Contains("v1.3.0", text);
            Assert.Contains("AwaDock 1.3.0", text);
            Assert.Contains("应用内自动更新", text);
            Assert.Contains("下载更新", text);
            Assert.Contains("打开发布页", text);
            Assert.Contains("跳过此版本", text);
            Assert.Contains("有新版本 v1.3.0", text); // 侧栏轻量提示
            var notes = All(root.RootElement).Where(e => e.Classes.Contains("update-notes-text")).ToList();
            Assert.Single(notes);
            Assert.Contains("应用内自动更新", notes[0].TextContent);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task SettingsUi_AfterDownload_ShowsPrimaryRestartButtonAndProgress()
    {
        var host = new FakeUpdateHost();
        var (root, store) = MountSettings(host);
        try
        {
            store.UpdateAvailable.Value = Release();
            store.UpdateDownloading.Value = true;
            store.UpdateProgress.Value = 42;
            Frames(root);
            string downloadingText = TreeText(root.RootElement);
            Assert.Contains("下载中…", downloadingText);
            Assert.Contains("42%", downloadingText);
            var fills = All(root.RootElement).Where(e => e.Classes.Contains("update-progress-fill")).ToList();
            Assert.Single(fills);

            store.UpdateDownloading.Value = false;
            await store.DownloadUpdateAsync();
            Frames(root);
            string text = TreeText(root.RootElement);
            Assert.Contains("立即重启并安装更新", text);
            Assert.Contains("应用将退出并自动替换重启", text);
            var primary = Assert.Single(All(root.RootElement).Where(e => e.Classes.Contains("update-primary")));
            Assert.True(root.Input.DispatchClick(primary));
            Frames(root);
            Assert.Equal(1, host.ApplyCalls);
            Assert.True(host.ExitCalled);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task SettingsUi_SkippedVersion_ShowsSkippedStateAndRecheck()
    {
        var host = new FakeUpdateHost { CheckResult = new(true, true, Release(), "发现新版本 v1.3.0") };
        var (root, store) = MountSettings(host);
        try
        {
            await store.CheckForUpdatesAsync(true);
            store.SkipUpdateVersion();
            Frames(root);
            string text = TreeText(root.RootElement);
            Assert.Contains("已跳过 v1.3.0", text);
            Assert.Contains("重新检查", text);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void SettingsUi_BrowserFallback_ShowsReleasesButton()
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(new MemoryPreferencesStore(), new DemoHostServices("Headless"));
        try
        {
            var root = new UIRoot();
            root.Mount(new MainView { Store = store });
            Frames(root);
            store.OpenDialog("settings");
            Frames(root);
            string text = TreeText(root.RootElement);
            Assert.Contains("软件更新", text);
            Assert.Contains("浏览器端不支持应用内更新", text);
            Assert.Contains("前往 Releases", text);
            Assert.DoesNotContain("启动时自动检查更新", text);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void SettingsUi_ToggleAutoCheckClick_Persists()
    {
        var prefs = new MemoryPreferencesStore();
        var host = new FakeUpdateHost();
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 600_000 };
        store.AttachPreferences(prefs, host);
        try
        {
            var root = new UIRoot();
            root.Mount(new MainView { Store = store });
            Frames(root);
            store.OpenDialog("settings");
            Frames(root);
            var row = Assert.Single(All(root.RootElement).Where(e => e.Classes.Contains("update-toggle-row")));
            Assert.True(root.Input.DispatchClick(row));
            Frames(root);
            Assert.False(store.UpdateAutoCheck.Value);
            Assert.False(prefs.GetBool(AppStore.PrefUpdateAuto, true));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task OpenReleasePage_UsesReleaseHtmlUrlOrFallback()
    {
        var host = new FakeUpdateHost();
        var store = NewStore(host);
        try
        {
            store.OpenReleasePage();
            Assert.Equal(AppStore.ReleasesPageUrl, host.LastOpenedUrl);

            store.UpdateAvailable.Value = Release();
            store.OpenReleasePage();
            Assert.Equal("https://github.com/mrsealhh/awa-dock/releases/tag/v1.3.0", host.LastOpenedUrl);
        }
        finally { store.Dispose(); }
    }
}
