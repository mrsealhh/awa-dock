using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Components;
using AwaDock.Core;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.Platform;
using AwAUI.UI;
using Xunit;

namespace AwaDock.Tests;

public sealed class GitActionsTests
{
    sealed class FakeGitHost : IHostServices
    {
        readonly DemoHostServices _inner = new("FakeDesktop", @"F:\work\repo");

        public bool Processes { get; set; } = true;
        public List<string> Commands { get; } = new();
        public List<string> Workspaces { get; } = new();
        public string ProbeOutput { get; set; } = ProbeRaw();
        public Func<string, string>? Responder { get; set; }
        public Func<string, Task<string>>? AsyncResponder { get; set; }

        public string HostName => _inner.HostName;
        public bool CanRunProcesses => Processes;
        public string DefaultWorkspace => _inner.DefaultWorkspace;
        public IReadOnlyList<BackendInfo> DetectBackends() => _inner.DetectBackends();
        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct) => _inner.RunAgentAsync(request, onEvent, ct);
        public Task<string?> PickFolderAsync() => _inner.PickFolderAsync();
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void AttachPlatform(PlatformServices platform) { }
        public bool SupportsAutoUpdate => false;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct) =>
            Task.FromResult(new UpdateCheckResult(false, false, null, "unsupported"));
        public Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct) =>
            Task.FromResult(new UpdateDownloadResult(false, string.Empty, string.Empty, "unsupported"));
        public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) => Task.FromResult(false);
        public void ExitForRestart() { }
        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) =>
            Task.FromResult(new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "unsupported"));
        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) =>
            _inner.ListWorkspaceFilesAsync(workspace, ct);
        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) =>
            _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);

        public async Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct)
        {
            Commands.Add(command);
            Workspaces.Add(cwd);
            string output;
            if (command.Contains(GitCatalog.BranchMarker, StringComparison.Ordinal))
                output = ProbeOutput;
            else if (AsyncResponder is not null)
                output = await AsyncResponder(command);
            else
                output = Responder?.Invoke(command) ?? string.Empty;
            foreach (string line in output.Split('\n'))
                onLine?.Invoke(line.TrimEnd('\r'));
            return output;
        }
    }

    static string ProbeRaw(string file1 = "src/a.cs", string file2 = "new file.cs")
    {
        return GitCatalog.BranchMarker + "\n" + "main" + "\n" +
            GitCatalog.StatusMarker + "\n" +
            "# branch.oid 1111111\n" +
            "# branch.head main\n" +
            "# branch.upstream origin/main\n" +
            "# branch.ab +1 -0\n" +
            "1 .M N... 100644 100644 100644 aaa bbb " + file1 + "\n" +
            "1 A. N... 000000 100644 100644 aaa bbb " + file2 + "\n" +
            GitCatalog.DiffMarker + "\n" +
            "diff --git a/src/a.cs b/src/a.cs\n--- a/src/a.cs\n+++ b/src/a.cs\n@@ -1 +1 @@\n-old\n+new\n" +
            GitCatalog.LogMarker + "\n" +
            "abc1234\x1ffeat: base\x1f2 hours ago\n";
    }

    static AppStore NewStore(FakeGitHost host)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(new MemoryPreferencesStore(), host);
        return store;
    }

    static async Task WaitUntil(Func<bool> condition, int timeoutMs = 3000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            await Task.Delay(10);
        Assert.True(condition(), "condition not met within timeout");
    }

    static List<string> Actions(FakeGitHost host) =>
        host.Commands.Where(c => !c.Contains(GitCatalog.BranchMarker, StringComparison.Ordinal)).ToList();

    static int Probes(FakeGitHost host, string probe) =>
        host.Commands.Count(c => c == probe);

    [Fact]
    public async Task StageFile_RunsExpectedCommand_AndRefreshes()
    {
        var host = new FakeGitHost();
        var store = NewStore(host);
        try
        {
            string probe = GitCommands.Refresh();
            Assert.True(Probes(host, probe) >= 1);
            int before = Probes(host, probe);

            await store.StageGitFileAsync("src/My File.cs");

            Assert.Contains("git add -- 'src/My File.cs'", Actions(host));
            Assert.Equal(@"F:\work\repo", host.Workspaces[^1]);
            Assert.True(Probes(host, probe) > before);
            Assert.False(store.GitBusy.Value);
            Assert.Equal(string.Empty, store.GitActionLabel.Value);
            Assert.Equal("ok", store.ToastKind.Value);
            Assert.Equal("暂存完成", store.Toast.Value);
            Assert.True(store.Git.Value.IsRepo);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task Unstage_StageAll_UnstageAll_Fetch_Pull_Push_RunExpectedCommands()
    {
        var host = new FakeGitHost
        {
            Responder = cmd => cmd == GitCommands.Pull() ? "Already up to date." : cmd == GitCommands.Push() ? "Everything up-to-date" : string.Empty,
        };
        var store = NewStore(host);
        try
        {
            await store.UnstageGitFileAsync("docs/o'brien.md");
            await store.StageAllGitAsync();
            await store.UnstageAllGitAsync();
            await store.FetchGitAsync();
            await store.PullGitAsync();
            await store.PushGitAsync();

            Assert.Equal(
            [
                "git restore --staged -- 'docs/o''brien.md'",
                "git add -A",
                "git restore --staged .",
                "git fetch --prune",
                "git pull --ff-only",
                "git push",
            ], Actions(host));
            Assert.False(store.GitBusy.Value);
            Assert.Equal("ok", store.ToastKind.Value);
            Assert.Contains("已是最新", store.Toast.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task StageAll_ShowsProgressToastText()
    {
        var host = new FakeGitHost();
        var store = NewStore(host);
        try
        {
            await store.StageAllGitAsync();
            Assert.Equal("ok", store.ToastKind.Value);
            Assert.Equal("全部暂存完成", store.Toast.Value);
            Assert.Contains("git add -A", Actions(host));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task StageFile_InvalidPath_DoesNotRunCommand()
    {
        var host = new FakeGitHost();
        var store = NewStore(host);
        try
        {
            await store.StageGitFileAsync("bad\npath");
            Assert.Empty(Actions(host));
            Assert.Equal("warn", store.ToastKind.Value);
            Assert.Contains("无效的 Git 操作", store.Toast.Value);
            Assert.False(store.GitBusy.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task Commit_Success_RunsCommandClearsDraftAndStoresOutput()
    {
        var host = new FakeGitHost
        {
            Responder = cmd => cmd.StartsWith("git commit", StringComparison.Ordinal)
                ? "[main abc1234] feat: git actions\n 1 file changed, 2 insertions(+)"
                : string.Empty,
        };
        var store = NewStore(host);
        try
        {
            store.SetGitCommitDraft("feat: git actions");
            await store.CommitGitAsync(store.GitCommitDraft.Value);

            Assert.Contains("git commit -m 'feat: git actions'", Actions(host));
            Assert.Equal(string.Empty, store.GitCommitDraft.Value);
            Assert.Equal("ok", store.ToastKind.Value);
            Assert.Contains("提交成功", store.Toast.Value);
            Assert.Contains("[main abc1234]", store.GitActionOutput.Value);
            Assert.False(store.GitBusy.Value);
            Assert.Equal(string.Empty, store.GitActionLabel.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task Commit_Failure_PreservesDraftAndShowsWarning()
    {
        var host = new FakeGitHost
        {
            Responder = cmd => cmd.StartsWith("git commit", StringComparison.Ordinal)
                ? "fatal: unable to auto-detect email address"
                : string.Empty,
        };
        var store = NewStore(host);
        try
        {
            store.SetGitCommitDraft("feat: keep me");
            await store.CommitGitAsync(store.GitCommitDraft.Value);

            Assert.Equal("feat: keep me", store.GitCommitDraft.Value);
            Assert.Equal("warn", store.ToastKind.Value);
            Assert.Contains("提交失败", store.Toast.Value);
            Assert.Contains("fatal:", store.GitActionOutput.Value);
            Assert.False(store.GitBusy.Value);
        }
        finally { store.Dispose(); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n\t ")]
    public async Task Commit_EmptyMessage_ShowsValidationToast_AndRunsNothing(string? message)
    {
        var host = new FakeGitHost();
        var store = NewStore(host);
        try
        {
            store.SetGitCommitDraft("draft stays");
            await store.CommitGitAsync(message);

            Assert.Empty(Actions(host));
            Assert.Equal("warn", store.ToastKind.Value);
            Assert.Equal(GitCommands.EmptyCommitMessageError, store.Toast.Value);
            Assert.Equal("draft stays", store.GitCommitDraft.Value);
            Assert.False(store.GitBusy.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task Commit_MessageWithQuotes_IsEscapedInCommand()
    {
        var host = new FakeGitHost
        {
            Responder = cmd => cmd.StartsWith("git commit", StringComparison.Ordinal) ? "[main abc1234] fix: it's fine" : string.Empty,
        };
        var store = NewStore(host);
        try
        {
            store.SetGitCommitDraft("fix: it's fine");
            await store.CommitGitAsync(store.GitCommitDraft.Value);
            Assert.Contains("git commit -m 'fix: it''s fine'", Actions(host));
            Assert.Equal(string.Empty, store.GitCommitDraft.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task BrowserDemo_IsReadOnly_BlocksAllWriteActions()
    {
        var host = new FakeGitHost { Processes = false };
        var store = NewStore(host);
        try
        {
            Assert.False(store.CanRunProcesses);
            store.SetGitCommitDraft("feat: draft");
            await store.StageGitFileAsync("src/a.cs");
            Assert.Equal("浏览器演示环境不支持 Git 写入操作", store.Toast.Value);
            Assert.Equal("info", store.ToastKind.Value);

            await store.StageAllGitAsync();
            Assert.Equal("浏览器演示环境不支持 Git 写入操作", store.Toast.Value);

            await store.CommitGitAsync("feat: draft");
            Assert.Equal("浏览器演示环境不支持 Git 写入操作", store.Toast.Value);
            Assert.Equal("feat: draft", store.GitCommitDraft.Value);

            await store.PullGitAsync();
            await store.PushGitAsync();
            await store.FetchGitAsync();
            Assert.Equal("浏览器演示环境不支持 Git 写入操作", store.Toast.Value);

            Assert.Empty(host.Commands);
            Assert.False(store.GitBusy.Value);
            Assert.Equal(string.Empty, store.GitActionLabel.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task BusyState_IsSetWhileRunning_BlocksConcurrentAction_AndResets()
    {
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = new FakeGitHost();
        host.AsyncResponder = cmd => cmd == "git add -A" ? gate.Task : Task.FromResult(string.Empty);
        var store = NewStore(host);
        try
        {
            var first = store.StageAllGitAsync();
            Assert.True(store.GitBusy.Value);
            Assert.Equal("正在全部暂存…", store.GitActionLabel.Value);

            await store.StageAllGitAsync();
            Assert.Equal(1, Actions(host).Count(c => c == "git add -A"));

            gate.SetResult(string.Empty);
            await first;

            Assert.False(store.GitBusy.Value);
            Assert.Equal(string.Empty, store.GitActionLabel.Value);
            Assert.Equal("ok", store.ToastKind.Value);
            Assert.Equal("全部暂存完成", store.Toast.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task HostException_IsCaught_ResetsBusyAndShowsWarning()
    {
        var host = new FakeGitHost
        {
            Responder = cmd => throw new InvalidOperationException("boom"),
        };
        var store = NewStore(host);
        try
        {
            await store.StageGitFileAsync("src/a.cs");
            Assert.False(store.GitBusy.Value);
            Assert.Equal(string.Empty, store.GitActionLabel.Value);
            Assert.Equal("warn", store.ToastKind.Value);
            Assert.Contains("暂存失败", store.Toast.Value);
            Assert.Contains("boom", store.GitActionOutput.Value);
        }
        finally { store.Dispose(); }
    }

    // ---------------------------------------------------------------- headless UI

    static UIRoot MountPanel(AppStore store)
    {
        var root = new UIRoot();
        root.Mount(new GitPanel { Store = store });
        Frames(root, 3);
        return root;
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
        var sb = new System.Text.StringBuilder();
        void Walk(Element e)
        {
            if (e.IsTextNode || e.ElementChildren.Count == 0) sb.AppendLine(e.TextContent);
            foreach (var c in e.ElementChildren) Walk(c);
        }
        Walk(root);
        return sb.ToString();
    }

    static bool Click(UIRoot root, Element el)
    {
        bool ok = root.Input.DispatchClick(el);
        Frames(root, 3);
        return ok;
    }

    [Fact]
    public async Task GitPanel_RendersControls_AndClickStageAndCommit_RunCommands()
    {
        var host = new FakeGitHost
        {
            Responder = cmd => cmd.StartsWith("git commit", StringComparison.Ordinal)
                ? "[main abc1234] feat: from ui"
                : string.Empty,
        };
        var store = NewStore(host);
        try
        {
            var root = MountPanel(store);
            var text = TreeText(root.RootElement);
            Assert.Contains("main", text);
            Assert.Contains("工作区改动", text);
            Assert.Contains("全部暂存", text);
            Assert.Contains("全部取消暂存", text);
            Assert.Contains("提交", text);

            Assert.Single(ByClass(root, "git-action-pull"));
            Assert.Single(ByClass(root, "git-action-push"));
            Assert.Single(ByClass(root, "git-action-fetch"));
            Assert.Single(ByClass(root, "git-action-refresh"));
            Assert.Single(ByClass(root, "git-commit-input"));
            Assert.Single(ByClass(root, "git-commit-send"));
            Assert.Single(ByClass(root, "git-stage-all"));
            Assert.Single(ByClass(root, "git-unstage-all"));
            // ProbeRaw 中 src/a.cs 未暂存（.M），new file.cs 已暂存（A.）
            Assert.Single(ByClass(root, "git-file-stage"));
            Assert.Single(ByClass(root, "git-file-unstage"));
            Assert.Empty(ByClass(root, "git-readonly-note"));

            Assert.True(Click(root, One(root, "git-file-stage")));
            await WaitUntil(() => Actions(host).Contains("git add -- 'src/a.cs'"));
            Assert.False(store.GitBusy.Value);

            store.SetGitCommitDraft("feat: from ui");
            Frames(root);
            Assert.True(Click(root, One(root, "git-commit-send")));
            await WaitUntil(() => Actions(host).Contains("git commit -m 'feat: from ui'"));
            Assert.Equal(string.Empty, store.GitCommitDraft.Value);
            Assert.Equal("ok", store.ToastKind.Value);
            Assert.Contains("提交成功", store.Toast.Value);

            Frames(root);
            Assert.Single(ByClass(root, "git-output"));
            Assert.Contains("[main abc1234]", TreeText(root.RootElement));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task GitPanel_BrowserDemo_IsReadOnly_ControlsDisabledAndNoCommandsSent()
    {
        var host = new FakeGitHost { Processes = false };
        var store = NewStore(host);
        try
        {
            var root = MountPanel(store);
            var text = TreeText(root.RootElement);
            Assert.Contains("浏览器演示只读", text);
            Assert.Single(ByClass(root, "git-readonly-note"));
            Assert.Empty(ByClass(root, "git-file-stage"));
            Assert.Empty(ByClass(root, "git-file-unstage"));

            var pull = One(root, "git-action-pull");
            Assert.Contains("is-disabled", pull.Classes);
            Assert.Contains("is-disabled", One(root, "git-commit-send").Classes);
            Assert.Contains("is-disabled", One(root, "git-stage-all").Classes);
            Assert.DoesNotContain("is-disabled", One(root, "git-action-refresh").Classes);

            Assert.True(Click(root, pull));
            Assert.Equal("浏览器演示环境不支持 Git 写入操作", store.Toast.Value);
            Assert.Empty(host.Commands);
            Assert.False(store.GitBusy.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task GitPanel_BusyState_DisablesActionsAndShowsLabel()
    {
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = new FakeGitHost();
        host.AsyncResponder = cmd => cmd == GitCommands.Pull() ? gate.Task : Task.FromResult(string.Empty);
        var store = NewStore(host);
        try
        {
            var root = MountPanel(store);
            var pull = One(root, "git-action-pull");
            Assert.True(Click(root, pull));

            Frames(root);
            Assert.True(store.GitBusy.Value);
            var busy = One(root, "git-busy");
            Assert.Contains("正在拉取…", TreeText(busy));
            Assert.Contains("is-disabled", One(root, "git-action-pull").Classes);
            Assert.Contains("is-disabled", One(root, "git-commit-send").Classes);
            Assert.Contains("is-disabled", One(root, "git-stage-all").Classes);

            // 忙时再次点击不应重复发命令
            Assert.True(Click(root, One(root, "git-action-pull")));
            Assert.Equal(1, Actions(host).Count(c => c == GitCommands.Pull()));

            gate.SetResult("Already up to date.");
            await WaitUntil(() => !store.GitBusy.Value);
            Frames(root);
            Assert.Empty(ByClass(root, "git-busy"));
            Assert.DoesNotContain("is-disabled", One(root, "git-action-pull").Classes);
            Assert.Equal("ok", store.ToastKind.Value);
            Assert.Contains("已是最新", store.Toast.Value);
        }
        finally { store.Dispose(); }
    }
}
