using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.Graphics;
using AwAUI.Platform;
using Xunit;

namespace AwaDock.Tests;

public sealed class RenderCacheBudgetTests
{
    sealed class FakeRenderTrimHost : IRenderMemoryTrimHost
    {
        public int Calls { get; private set; }
        public bool LastAggressive { get; private set; }
        public long RetainedImageBytes { get; set; } = 3L * 1024 * 1024;
        public long RetainedImageBudgetBytes { get; set; } = 16L * 1024 * 1024;

        public bool TrimRenderMemory(bool aggressive)
        {
            Calls++;
            LastAggressive = aggressive;
            RetainedImageBytes = aggressive ? 0 : RetainedImageBytes / 2;
            return true;
        }
    }

    sealed class PlainHost : IHostServices
    {
        readonly DemoHostServices _inner = new("Headless", @"C:\fake\workspace") { SeedDemoData = false };
        public string HostName => "Headless";
        public bool CanRunProcesses => false;
        public string DefaultWorkspace => @"C:\fake\workspace";
        public IReadOnlyList<BackendInfo> DetectBackends() => _inner.DetectBackends();
        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct) => _inner.RunAgentAsync(request, onEvent, ct);
        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) => _inner.SetAcpConfigOptionAsync(backendId, workspace, sessionId, configId, value, ct);
        public Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct) => _inner.RunShellAsync(command, cwd, onLine, ct);
        public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void AttachPlatform(PlatformServices platform) { }
        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) => _inner.ListWorkspaceFilesAsync(workspace, ct);
        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) => _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);
        public bool SupportsAutoUpdate => false;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct) => Task.FromResult(new UpdateCheckResult(false, false, null, "unsupported"));
        public Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct) => Task.FromResult(new UpdateDownloadResult(false, string.Empty, string.Empty, "unsupported"));
        public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) => Task.FromResult(false);
        public void ExitForRestart() { }
    }

    [Fact]
    public void RenderCacheBudget_AppliesConservativeHardLimitsUnderGpuTotal()
    {
        var options = RenderCacheBudget.CreateOptions();

        Assert.Equal(32L << 20, options.MaxGpuResourceBytes);
        Assert.Equal(16L << 20, options.MaxGpuImageCacheBytes);
        Assert.Equal(8L << 20, options.MaxGpuLayerCacheBytes);
        Assert.Equal(16L << 20, options.MaxRasterImageCacheBytes);
        Assert.Equal(4L << 20, options.MaxGlyphCacheBytes);
        Assert.True(options.MaxGpuImageCacheBytes + options.MaxGpuLayerCacheBytes <= options.MaxGpuResourceBytes);
    }

    [Fact]
    public void TrimMemoryCaches_TriggersAggressiveRenderTrim_AndReportsRenderCacheStats()
    {
        using var store = new AppStore();
        store.AttachPreferences(null, new PlainHost());
        var render = new FakeRenderTrimHost();
        store.AttachRenderMemoryTrimHost(render);

        var before = store.BuildMemoryStats();
        Assert.Equal(3L * 1024 * 1024, before.RenderRetainedImageBytes);
        Assert.Equal(16L * 1024 * 1024, before.RenderRetainedImageBudgetBytes);
        Assert.Contains("/", before.RenderCacheText);

        var summary = store.TrimMemoryCaches();

        Assert.Equal(1, summary.RenderCachesTrimmed);
        Assert.Equal(1, render.Calls);
        Assert.True(render.LastAggressive);
        Assert.Equal(0, store.BuildMemoryStats().RenderRetainedImageBytes);
        Assert.Contains(store.DiagnosticEntries.Value, e => e.Source == "memory" && e.Detail.Contains("渲染缓存 1"));

        store.DetachRenderMemoryTrimHost(render);
        var afterDetach = store.BuildMemoryStats();
        Assert.Equal("—", afterDetach.RenderCacheText);
        Assert.Equal(0, store.TrimMemoryCaches().RenderCachesTrimmed);
        Assert.Equal(1, render.Calls);
    }
}
