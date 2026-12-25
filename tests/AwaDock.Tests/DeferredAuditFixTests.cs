using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.Platform;
using Xunit;

namespace AwaDock.Tests;

public sealed class DeferredAuditFixTests
{
    sealed class HangingHost : IHostServices
    {
        readonly DemoHostServices _inner = new("DeferredDesktop", @"C:\work\space");
        public TaskCompletionSource<bool> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string HostName => "DeferredDesktop";
        public bool CanRunProcesses => true;
        public string DefaultWorkspace => @"C:\work\space";

        public IReadOnlyList<BackendInfo> DetectBackends() =>
        [
            new(AgentEventParser.BackendDemo, "Demo 离线脚本", "内置", "demo", "演示", true, "内置 v1", true),
            new(AgentEventParser.BackendOpenCode, "OpenCode", "ACP Agent", "opencode", "opencode acp", true, "opencode 2.6.6"),
        ];

        public async Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct)
        {
            Started.TrySetResult(true);
            try
            {
                await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                Completed.TrySetResult(true);
            }
        }

        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) =>
            Task.FromResult(new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "unsupported"));

        public Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct) =>
            Task.FromResult(string.Empty);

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
    }

    [Fact]
    public async Task DeleteRunningSession_CancelsWithoutDisposingTokenOwner_AndSkipsOrphanOutcome()
    {
        var host = new HangingHost();
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, host);
        var session = store.NewSession();
        Assert.Equal(AgentEventParser.BackendOpenCode, session.BackendId);

        store.Send(session, "long running task");
        await Task.WhenAny(host.Started.Task, Task.Delay(3000));
        Assert.True(host.Started.Task.IsCompleted);

        // 删除运行中的会话：只取消，不提前 Dispose CTS，也不向已删会话追加错误/通知。
        Assert.True(store.DeleteSession(session.Id));
        await Task.WhenAny(host.Completed.Task, Task.Delay(3000));
        Assert.True(host.Completed.Task.IsCompleted);

        // 给 RunTurnAsync finally 一点时间收尾。
        for (int i = 0; i < 50 && session.Cts is not null; i++) await Task.Delay(20);

        Assert.DoesNotContain(store.Sessions.Value, s => s.Id == session.Id);
        Assert.DoesNotContain(session.Items.Value, i => i.Kind == ItemKind.Error);
        Assert.Null(session.Cts);
    }
}
