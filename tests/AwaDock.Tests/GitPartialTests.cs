using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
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

public sealed class GitPartialTests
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

    const string UnstagedDiff =
        "diff --git a/src/a.cs b/src/a.cs\n" +
        "index 1111111..2222222 100644\n" +
        "--- a/src/a.cs\n" +
        "+++ b/src/a.cs\n" +
        "@@ -1,2 +1,2 @@\n" +
        "-old1\n" +
        "+new1\n" +
        " keep\n" +
        "@@ -10,2 +10,3 @@ class X\n" +
        "-a\n" +
        "+b\n" +
        "+c\n" +
        " d\n";

    const string UnstagedRemainingDiff =
        "diff --git a/src/a.cs b/src/a.cs\n" +
        "index 1111111..3333333 100644\n" +
        "--- a/src/a.cs\n" +
        "+++ b/src/a.cs\n" +
        "@@ -10,2 +10,3 @@ class X\n" +
        "-a\n" +
        "+b\n" +
        "+c\n" +
        " d\n";

    const string StagedDiff =
        "diff --git a/src/new file.cs b/src/new file.cs\n" +
        "new file mode 100644\n" +
        "index 0000000..1111111\n" +
        "--- /dev/null\n" +
        "+++ b/src/new file.cs\n" +
        "@@ -0,0 +1,2 @@\n" +
        "+first\n" +
        "+second\n" +
        "@@ -10,0 +11,1 @@\n" +
        "+third\n";

    const string StagedRemainingDiff =
        "diff --git a/src/new file.cs b/src/new file.cs\n" +
        "new file mode 100644\n" +
        "index 0000000..1111111\n" +
        "--- /dev/null\n" +
        "+++ b/src/new file.cs\n" +
        "@@ -0,0 +1,2 @@\n" +
        "+first\n" +
        "+second\n";

    static string ProbeRaw()
    {
        string sep = GitCatalog.FieldSeparator;
        return GitCatalog.BranchMarker + "\n" +
            "feat/git-partial\n" +
            GitCatalog.StatusMarker + "\n" +
            "# branch.oid abc1234\n" +
            "# branch.head feat/git-partial\n" +
            "# branch.upstream origin/feat/git-partial\n" +
            "# branch.ab +1 -0\n" +
            "1 .M N... 100644 100644 100644 aaa bbb src/a.cs\n" +
            "1 A. N... 000000 100644 100644 aaa bbb src/new file.cs\n" +
            GitCatalog.DiffMarker + "\n" +
            "diff --git a/src/a.cs b/src/a.cs\n" +
            "--- a/src/a.cs\n" +
            "+++ b/src/a.cs\n" +
            "@@ -1 +1 @@\n" +
            "-old\n" +
            "+new\n" +
            GitCatalog.LogMarker + "\n" +
            "* \u001eabc1234\u001fabc1234000000000000000000000000000000001\u001f\u001fAlice\u001f2 hours ago\u001fHEAD -> feat/git-partial\u001ffeat: graph demo\n" +
            "| * \u001edef5678\u001fdef5678000000000000000000000000000000002\u001f\u001fBob\u001fyesterday\u001f\u001finit repo\n" +
            GitCatalog.BranchListMarker + "\n" +
            "*" + sep + "feat/git-partial" + sep + "origin/feat/git-partial" + sep + "[ahead 1]" + sep + "abc1234" + sep + "feat: graph demo\n" +
            GitCatalog.WorktreeMarker + "\n" +
            "worktree F:/work/repo\n" +
            "HEAD abc1234\n" +
            "branch refs/heads/feat/git-partial\n";
    }

    static string CommitRaw()
    {
        return GitCommands.CommitMarker + "abc1234000000000000000000000000000000001" +
            "\u001fAlice\u001falice@example.com\u001f2026-12-24T09:00:00+08:00\u001f2 hours ago\u001ffeat: graph demo\u001fBody text line\u001e\n" +
            "---\n" +
            " src/a.cs       | 2 +-\n" +
            " src/new file.cs | 2 ++\n" +
            " 2 files changed, 3 insertions(+), 1 deletion(-)\n" +
            "\n" +
            "diff --git a/src/a.cs b/src/a.cs\n" +
            "index 1111111..2222222 100644\n" +
            "--- a/src/a.cs\n" +
            "+++ b/src/a.cs\n" +
            "@@ -1,2 +1,2 @@\n" +
            "-old\n" +
            "+new\n" +
            " keep\n" +
            "diff --git a/src/new file.cs b/src/new file.cs\n" +
            "new file mode 100644\n" +
            "index 0000000..1111111\n" +
            "--- /dev/null\n" +
            "+++ b/src/new file.cs\n" +
            "@@ -0,0 +1,2 @@\n" +
            "+first\n" +
            "+second\n";
    }

    static AppStore NewStore(FakeGitHost host)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(new MemoryPreferencesStore(), host);
        return store;
    }

    static async Task<AppStore> NewReadyStore(FakeGitHost host)
    {
        var store = NewStore(host);
        await WaitUntil(() => store.Git.Value.Branches.Count > 0);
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

    static int Probes(FakeGitHost host) =>
        host.Commands.Count(c => c.Contains(GitCatalog.BranchMarker, StringComparison.Ordinal));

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

    static List<Element> RowsContaining(UIRoot root, string cls, string text) =>
        ByClass(root, cls).Where(e => e.TextContent.Contains(text, StringComparison.Ordinal)).ToList();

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

    static bool Click(UIRoot root, Element el)
    {
        bool ok = root.Input.DispatchClick(el);
        Frames(root, 3);
        return ok;
    }

    static Element DiffButton(UIRoot root, string rowPath, bool staged)
    {
        var row = Assert.Single(RowsContaining(root, "git-file-row", rowPath));
        return Assert.Single(All(row), e =>
            e.Classes.Contains("git-diff-btn") &&
            e.Classes.Contains("git-diff-staged") == staged);
    }

    static string ApplyBase64Command(string command)
    {
        int start = command.IndexOf("FromBase64String('", StringComparison.Ordinal);
        Assert.True(start >= 0, "command does not contain base64 payload");
        start += "FromBase64String('".Length;
        int end = command.IndexOf('\'', start);
        Assert.True(end > start, "base64 payload not terminated");
        return command[start..end];
    }

    [Fact]
    public async Task ClickFileDiff_RendersHunks_StageHunk_RunsPatchAndReloadsRemainingDiff()
    {
        int diffCalls = 0;
        var host = new FakeGitHost
        {
            Responder = cmd =>
            {
                if (cmd == "git diff --no-color -- 'src/a.cs'")
                {
                    diffCalls++;
                    return diffCalls == 1 ? UnstagedDiff : UnstagedRemainingDiff;
                }
                if (cmd.Contains("git apply --cached", StringComparison.Ordinal))
                    return string.Empty;
                return string.Empty;
            },
        };
        var store = await NewReadyStore(host);
        try
        {
            var root = MountPanel(store);
            Assert.Equal(2, ByClass(root, "git-diff-btn").Count);
            Assert.Single(ByClass(root, "git-diff-staged"));
            Assert.Equal("差异", DiffButton(root, "src/a.cs", false).TextContent.Trim());
            Assert.Equal("已暂存差异", DiffButton(root, "src/new file.cs", true).TextContent.Trim());
            Assert.Empty(ByClass(root, "git-patch"));

            int probesBefore = Probes(host);
            Assert.True(Click(root, DiffButton(root, "src/a.cs", false)));
            await WaitUntil(() => store.GitFileDiff.Value is not null && !store.GitDiffLoading.Value);
            Frames(root);

            Assert.Equal("git diff --no-color -- 'src/a.cs'", Actions(host)[^1]);
            Assert.Equal(@"F:\work\repo", host.Workspaces[^1]);
            Assert.Single(ByClass(root, "git-patch"));
            Assert.Equal(2, ByClass(root, "git-hunk").Count);
            Assert.Equal(2, ByClass(root, "git-hunk-stage").Count);
            Assert.Empty(ByClass(root, "git-hunk-unstage"));
            string text = TreeText(root.RootElement);
            Assert.Contains("src/a.cs", text);
            Assert.Contains("未暂存差异", text);
            Assert.Contains("@@ -1,2 +1,2 @@", text);
            Assert.Contains("old1", text);
            Assert.Contains("new1", text);
            Assert.Equal(2, ByClass(root, "git-hunk-del").Count);
            Assert.Equal(3, ByClass(root, "git-hunk-add").Count);
            Assert.Contains("暂存此块", text);
            Assert.Contains("is-active", DiffButton(root, "src/a.cs", false).Classes);

            // 记录当前加载的解析结果，点击第二个 Hunk 的「暂存此块」
            var loaded = store.GitFileDiff.Value!.Patch;
            string expectedPatch = GitPatch.BuildHunkPatch(loaded.Files[0], 1)!;
            string expectedB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(expectedPatch));

            var stageButtons = ByClass(root, "git-hunk-stage");
            Assert.True(Click(root, stageButtons[1]));

            await WaitUntil(() => !store.GitPartialBusy.Value && !store.GitDiffLoading.Value);
            await WaitUntil(() => diffCalls >= 2);
            Frames(root);

            string applyCmd = Assert.Single(Actions(host), c => c.Contains("git apply --cached", StringComparison.Ordinal));
            Assert.Contains("git apply --cached --whitespace=nowarn $p", applyCmd);
            Assert.DoesNotContain("--reverse", applyCmd);
            Assert.Equal(expectedB64, ApplyBase64Command(applyCmd));
            Assert.Equal(@"F:\work\repo", host.Workspaces[host.Commands.IndexOf(applyCmd)]);
            Assert.True(Probes(host) > probesBefore);
            Assert.Equal("ok", store.ToastKind.Value);
            Assert.Contains("暂存此块完成", store.Toast.Value);
            Assert.False(store.GitPartialBusy.Value);
            Assert.Equal(string.Empty, store.GitActionLabel.Value);
            Assert.Empty(ByClass(root, "git-busy"));

            // 重新加载了剩余的未暂存差异（1 个 Hunk）
            Assert.Equal(2, diffCalls);
            Assert.Single(ByClass(root, "git-hunk"));
            Assert.Contains("c", TreeText(root.RootElement));
            Assert.Equal(2, ByClass(root, "git-hunk-add").Count);
            Assert.DoesNotContain(ByClass(root, "git-diff-staged"), b => b.Classes.Contains("is-active"));

            // 关闭差异抽屉
            Assert.True(Click(root, One(root, "git-diff-close")));
            Frames(root);
            Assert.Empty(ByClass(root, "git-patch"));
            Assert.Equal(string.Empty, store.GitDiffPath.Value);
            Assert.Null(store.GitFileDiff.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task ClickStagedDiff_UnstageHunk_RunsReversePatchAndRefreshes()
    {
        int stagedDiffCalls = 0;
        var host = new FakeGitHost
        {
            Responder = cmd =>
            {
                if (cmd == "git diff --cached --no-color -- 'src/new file.cs'")
                {
                    stagedDiffCalls++;
                    return stagedDiffCalls == 1 ? StagedDiff : StagedRemainingDiff;
                }
                return string.Empty;
            },
        };
        var store = await NewReadyStore(host);
        try
        {
            var root = MountPanel(store);
            Assert.True(Click(root, DiffButton(root, "src/new file.cs", true)));
            await WaitUntil(() => store.GitFileDiff.Value is not null && !store.GitDiffLoading.Value);
            Frames(root);

            Assert.Equal("git diff --cached --no-color -- 'src/new file.cs'", Actions(host)[^1]);
            Assert.True(store.GitFileDiff.Value!.Staged);
            Assert.Single(ByClass(root, "git-patch"));
            Assert.Contains("已暂存差异", TreeText(root.RootElement));
            Assert.Equal(2, ByClass(root, "git-hunk").Count);
            Assert.Equal(2, ByClass(root, "git-hunk-unstage").Count);
            Assert.Empty(ByClass(root, "git-hunk-stage"));

            var loaded = store.GitFileDiff.Value!.Patch;
            string expectedPatch = GitPatch.BuildHunkPatch(loaded.Files[0], 0)!;
            string expectedB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(expectedPatch));

            int probesBefore = Probes(host);
            Assert.True(Click(root, ByClass(root, "git-hunk-unstage")[0]));
            await WaitUntil(() => !store.GitPartialBusy.Value && !store.GitDiffLoading.Value);
            await WaitUntil(() => stagedDiffCalls >= 2);
            Frames(root);

            string applyCmd = Assert.Single(Actions(host), c => c.Contains("git apply --cached", StringComparison.Ordinal));
            Assert.Contains("git apply --cached --whitespace=nowarn --reverse $p", applyCmd);
            Assert.Equal(expectedB64, ApplyBase64Command(applyCmd));
            Assert.True(Probes(host) > probesBefore);
            Assert.Equal("ok", store.ToastKind.Value);
            Assert.Contains("取消暂存此块完成", store.Toast.Value);
            Assert.False(store.GitPartialBusy.Value);

            // 已暂存视图重新加载后只剩 1 个 Hunk，仍显示取消暂存按钮
            Assert.Equal(2, stagedDiffCalls);
            Assert.Single(ByClass(root, "git-hunk"));
            Assert.Equal(2, ByClass(root, "git-hunk-add").Count);
            Assert.Single(ByClass(root, "git-hunk-unstage"));
            Assert.Contains("first", TreeText(root.RootElement));
            Assert.DoesNotContain("third", TreeText(root.RootElement));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task StageHunk_Failure_ShowsInlineErrorAndKeepsPanelUsable()
    {
        bool failApply = true;
        int applyCalls = 0;
        var host = new FakeGitHost
        {
            Responder = cmd =>
            {
                if (cmd.StartsWith("git diff --no-color --", StringComparison.Ordinal))
                    return UnstagedDiff;
                if (cmd.Contains("git apply --cached", StringComparison.Ordinal))
                {
                    applyCalls++;
                    return failApply ? "error: patch failed: src/a.cs:1\nerror: src/a.cs: patch does not apply" : string.Empty;
                }
                return string.Empty;
            },
        };
        var store = await NewReadyStore(host);
        try
        {
            var root = MountPanel(store);
            Assert.True(Click(root, DiffButton(root, "src/a.cs", false)));
            await WaitUntil(() => store.GitFileDiff.Value is not null && !store.GitDiffLoading.Value);
            Frames(root);
            int probesBefore = Probes(host);

            Assert.True(Click(root, ByClass(root, "git-hunk-stage")[0]));
            await WaitUntil(() => applyCalls == 1 && !store.GitPartialBusy.Value);
            Frames(root);

            Assert.Equal("warn", store.ToastKind.Value);
            Assert.Contains("暂存此块失败", store.Toast.Value);
            Assert.Contains("patch failed", store.GitDiffError.Value);
            Assert.Equal(probesBefore, Probes(host));
            Assert.Single(ByClass(root, "git-patch-error"));
            Assert.Contains("patch failed", One(root, "git-patch-error").TextContent);
            // 面板仍可用：原有 Hunk 保留，可再次尝试
            Assert.Equal(2, ByClass(root, "git-hunk").Count);
            Assert.Equal(2, ByClass(root, "git-hunk-stage").Count);
            Assert.False(store.GitPartialBusy.Value);
            Assert.Equal(string.Empty, store.GitActionLabel.Value);

            failApply = false;
            var retry = ByClass(root, "git-hunk-stage")[0];
            Assert.True(Click(root, retry));
            await WaitUntil(() => applyCalls == 2 && !store.GitPartialBusy.Value && !store.GitDiffLoading.Value);
            Frames(root);
            Assert.Equal("ok", store.ToastKind.Value);
            Assert.Contains("暂存此块完成", store.Toast.Value);
            Assert.Empty(ByClass(root, "git-patch-error"));
            Assert.True(Probes(host) > probesBefore);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task OpenFileDiff_GitFailure_ShowsInlineErrorAndCloseWorks()
    {
        var host = new FakeGitHost
        {
            Responder = cmd => cmd.StartsWith("git diff --no-color --", StringComparison.Ordinal)
                ? "fatal: not a git repository (or any of the parent directories): .git"
                : string.Empty,
        };
        var store = await NewReadyStore(host);
        try
        {
            var root = MountPanel(store);
            Assert.True(Click(root, DiffButton(root, "src/a.cs", false)));
            await WaitUntil(() => store.GitDiffError.Value.Length > 0 && !store.GitDiffLoading.Value);
            Frames(root);

            Assert.Equal("warn", store.ToastKind.Value);
            Assert.Contains("查看差异失败", store.Toast.Value);
            Assert.Single(ByClass(root, "git-patch"));
            Assert.Single(ByClass(root, "git-patch-error"));
            Assert.Contains("fatal", One(root, "git-patch-error").TextContent);
            Assert.Empty(ByClass(root, "git-hunk"));

            Assert.True(Click(root, One(root, "git-diff-close")));
            Frames(root);
            Assert.Empty(ByClass(root, "git-patch"));
            Assert.Equal(string.Empty, store.GitDiffError.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task BrowserDemo_BlocksDiffCommitDetailAndPartialStagingWithToast()
    {
        var host = new FakeGitHost { Processes = false };
        var store = NewStore(host);
        try
        {
            var root = MountPanel(store);
            Assert.Empty(host.Commands);
            Assert.Contains("浏览器演示只读", TreeText(root.RootElement));
            Assert.NotEmpty(ByClass(root, "git-diff-btn"));

            // 点击差异 / 已暂存差异：浏览器只读提示，不打开抽屉、不发命令
            Assert.True(Click(root, ByClass(root, "git-diff-btn")[0]));
            Assert.Equal("info", store.ToastKind.Value);
            Assert.Equal("浏览器演示环境不支持查看文件差异", store.Toast.Value);
            Assert.Empty(ByClass(root, "git-patch"));
            Assert.Empty(host.Commands);

            // 直接调用 Hunk 暂存入口同样被浏览器宿主拦截
            await store.StageGitHunkAsync("src/Auth/TokenGuard.cs", 0);
            Assert.Equal("info", store.ToastKind.Value);
            Assert.Equal("浏览器演示环境不支持 Git 写入操作", store.Toast.Value);
            await store.UnstageGitHunkAsync("src/Auth/TokenGuard.cs", 0);
            Assert.Equal("浏览器演示环境不支持 Git 写入操作", store.Toast.Value);

            // 点击提交行查看详情：浏览器只读提示
            Assert.True(Click(root, ByClass(root, "git-graph-row")[0]));
            Assert.Equal("info", store.ToastKind.Value);
            Assert.Equal("浏览器演示环境不支持查看提交详情", store.Toast.Value);
            Assert.Empty(ByClass(root, "git-commit-detail"));

            Assert.Empty(host.Commands);
            Assert.False(store.GitBusy.Value);
            Assert.False(store.GitPartialBusy.Value);
            Assert.False(store.GitCommitDetailLoading.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task ClickCommitRow_LoadsDetail_RendersFilesAndPatch_AndCloseWorks()
    {
        var host = new FakeGitHost
        {
            Responder = cmd => cmd.StartsWith("git --no-pager show", StringComparison.Ordinal)
                ? CommitRaw()
                : string.Empty,
        };
        var store = await NewReadyStore(host);
        try
        {
            var root = MountPanel(store);
            var rows = ByClass(root, "git-graph-row");
            Assert.Equal(2, rows.Count);
            Assert.All(rows, r => Assert.DoesNotContain("is-disabled", r.Classes));
            var row = Assert.Single(RowsContaining(root, "git-graph-row", "abc1234"));

            Assert.True(Click(root, row));
            await WaitUntil(() => store.GitCommitDetail.Value is not null && !store.GitCommitDetailLoading.Value);
            Frames(root);

            string showCmd = Assert.Single(Actions(host), c => c.StartsWith("git --no-pager show", StringComparison.Ordinal));
            Assert.Equal(GitCommands.GetCommitDetailCommand("abc1234"), showCmd);
            Assert.Equal(@"F:\work\repo", host.Workspaces[host.Commands.IndexOf(showCmd)]);

            Assert.Single(ByClass(root, "git-commit-detail"));
            Assert.Single(ByClass(root, "git-commit-close"));
            string text = TreeText(root.RootElement);
            Assert.Contains("提交详情", text);
            Assert.Contains("Alice", text);
            Assert.Contains("2 hours ago", text);
            Assert.Contains("feat: graph demo", text);
            Assert.Contains("Body text line", text);
            Assert.Contains("src/a.cs", text);
            Assert.Contains("src/new file.cs", text);
            Assert.Contains("新增", text);
            Assert.Contains("+2", text);
            Assert.Contains("first", text);
            Assert.Contains("second", text);
            Assert.Equal(2, ByClass(root, "git-commit-file").Count);
            Assert.Contains("is-selected", RowsContaining(root, "git-graph-row", "abc1234")[0].Classes);
            Assert.DoesNotContain("is-selected", RowsContaining(root, "git-graph-row", "def5678")[0].Classes);

            Assert.True(Click(root, One(root, "git-commit-close")));
            Frames(root);
            Assert.Empty(ByClass(root, "git-commit-detail"));
            Assert.Equal(string.Empty, store.GitCommitDetailSha.Value);
            Assert.Null(store.GitCommitDetail.Value);
            Assert.All(ByClass(root, "git-graph-row"), r => Assert.DoesNotContain("is-selected", r.Classes));

            // 失败路径：错误内联显示，关闭后仍可继续操作
            host.Responder = cmd => cmd.StartsWith("git --no-pager show", StringComparison.Ordinal)
                ? "fatal: bad object abc1234"
                : string.Empty;
            Assert.True(Click(root, RowsContaining(root, "git-graph-row", "abc1234")[0]));
            await WaitUntil(() => store.GitCommitDetailError.Value.Length > 0 && !store.GitCommitDetailLoading.Value);
            Frames(root);
            Assert.Equal("warn", store.ToastKind.Value);
            Assert.Contains("查看提交详情失败", store.Toast.Value);
            Assert.Single(ByClass(root, "git-commit-detail"));
            Assert.Single(ByClass(root, "git-patch-error"));
            Assert.Contains("fatal", One(root, "git-patch-error").TextContent);
            Assert.Empty(ByClass(root, "git-commit-file"));

            Assert.True(Click(root, One(root, "git-commit-close")));
            Frames(root);
            Assert.Empty(ByClass(root, "git-commit-detail"));

            // 恢复成功响应后可再次打开
            host.Responder = cmd => cmd.StartsWith("git --no-pager show", StringComparison.Ordinal)
                ? CommitRaw()
                : string.Empty;
            Assert.True(Click(root, RowsContaining(root, "git-graph-row", "abc1234")[0]));
            await WaitUntil(() => store.GitCommitDetail.Value is not null && !store.GitCommitDetailLoading.Value);
            Frames(root);
            Assert.Single(ByClass(root, "git-commit-detail"));
            Assert.Contains("Body text line", TreeText(root.RootElement));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task CommitDetail_LoadingState_AndCloseWhilePendingIgnoresStaleResult()
    {
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = new FakeGitHost();
        host.AsyncResponder = cmd => cmd.StartsWith("git --no-pager show", StringComparison.Ordinal)
            ? gate.Task
            : Task.FromResult(string.Empty);
        var store = await NewReadyStore(host);
        try
        {
            var root = MountPanel(store);
            Assert.True(Click(root, RowsContaining(root, "git-graph-row", "abc1234")[0]));
            Assert.True(store.GitCommitDetailLoading.Value);
            Assert.Equal("abc1234", store.GitCommitDetailSha.Value);
            Frames(root);
            Assert.Single(ByClass(root, "git-commit-detail"));
            Assert.Contains("正在读取提交详情…", TreeText(root.RootElement));
            Assert.Contains("is-selected", RowsContaining(root, "git-graph-row", "abc1234")[0].Classes);

            // 加载中再次点击同一行不重复发命令
            Assert.True(Click(root, RowsContaining(root, "git-graph-row", "abc1234")[0]));
            Assert.Equal(1, Actions(host).Count(c => c.StartsWith("git --no-pager show", StringComparison.Ordinal)));

            Assert.True(Click(root, One(root, "git-commit-close")));
            Frames(root);
            Assert.Empty(ByClass(root, "git-commit-detail"));
            Assert.False(store.GitCommitDetailLoading.Value);

            gate.SetResult(CommitRaw());
            await Task.Delay(40);
            Assert.Null(store.GitCommitDetail.Value);
            Assert.Equal(string.Empty, store.GitCommitDetailSha.Value);
            Frames(root);
            Assert.Empty(ByClass(root, "git-commit-detail"));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task BusyGuard_BlocksConcurrentHunkStaging_DisablesButtonsAndShowsLabel()
    {
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = new FakeGitHost();
        host.AsyncResponder = cmd =>
        {
            if (cmd.Contains("git apply --cached", StringComparison.Ordinal)) return gate.Task;
            if (cmd.StartsWith("git diff --no-color --", StringComparison.Ordinal)) return Task.FromResult(UnstagedDiff);
            return Task.FromResult(string.Empty);
        };
        var store = await NewReadyStore(host);
        try
        {
            var root = MountPanel(store);
            Assert.True(Click(root, DiffButton(root, "src/a.cs", false)));
            await WaitUntil(() => store.GitFileDiff.Value is not null && !store.GitDiffLoading.Value);
            Frames(root);

            Assert.True(Click(root, ByClass(root, "git-hunk-stage")[0]));
            Assert.True(store.GitPartialBusy.Value);
            Assert.Equal("正在暂存此块…", store.GitActionLabel.Value);
            Frames(root);
            Assert.Single(ByClass(root, "git-busy"));
            Assert.Contains("正在暂存此块…", TreeText(One(root, "git-busy")));
            Assert.All(ByClass(root, "git-hunk-stage"), b => Assert.Contains("is-disabled", b.Classes));
            // 既有写入按钮 / 分支创建也处于禁用样式
            Assert.Contains("is-disabled", One(root, "git-commit-send").Classes);
            Assert.Contains("is-disabled", One(root, "git-stage-all").Classes);

            // 忙时再次点击另一 Hunk 不发第二条命令
            Assert.True(Click(root, ByClass(root, "git-hunk-stage")[1]));
            Assert.True(Click(root, ByClass(root, "git-hunk-stage")[0]));
            await Task.Delay(30);
            Assert.Equal(1, Actions(host).Count(c => c.Contains("git apply --cached", StringComparison.Ordinal)));
            // 直接调用 store 同样被忙碌守卫拦截
            await store.StageGitHunkAsync("src/a.cs", 1);
            Assert.Equal(1, Actions(host).Count(c => c.Contains("git apply --cached", StringComparison.Ordinal)));

            gate.SetResult(string.Empty);
            await WaitUntil(() => !store.GitPartialBusy.Value && !store.GitDiffLoading.Value);
            Frames(root);
            Assert.False(store.GitPartialBusy.Value);
            Assert.Equal(string.Empty, store.GitActionLabel.Value);
            Assert.Empty(ByClass(root, "git-busy"));
            Assert.All(ByClass(root, "git-hunk-stage"), b => Assert.DoesNotContain("is-disabled", b.Classes));
            Assert.Equal("ok", store.ToastKind.Value);
            Assert.Equal("暂存此块完成", store.Toast.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task Store_RejectsInvalidHunkAndCommitRequests_WithoutRunningCommands()
    {
        var host = new FakeGitHost();
        var store = await NewReadyStore(host);
        try
        {
            // 未打开文件差异时暂存 Hunk：提示且不发命令
            await store.StageGitHunkAsync("src/a.cs", 0);
            Assert.Equal("warn", store.ToastKind.Value);
            Assert.Contains("请先打开文件差异", store.Toast.Value);
            Assert.Empty(Actions(host));

            // 打开差异但 Hunk 越界 / 路径不匹配
            host.Responder = cmd => cmd.StartsWith("git diff", StringComparison.Ordinal) ? UnstagedDiff : string.Empty;
            await store.OpenGitFileDiffAsync("src/a.cs", false);
            Assert.NotNull(store.GitFileDiff.Value);
            int before = Actions(host).Count;
            await store.StageGitHunkAsync("src/a.cs", 9);
            Assert.Contains("无法生成补丁", store.Toast.Value);
            Assert.Equal(before, Actions(host).Count);
            await store.StageGitHunkAsync("src/other.cs", 0);
            Assert.Contains("请先打开文件差异", store.Toast.Value);
            Assert.Equal(before, Actions(host).Count);
            await store.UnstageGitHunkAsync("src/a.cs", 0);
            Assert.Contains("请先打开已暂存差异", store.Toast.Value);
            Assert.Equal(before, Actions(host).Count);
            Assert.False(store.GitPartialBusy.Value);

            // 非法提交标识 / 非法路径
            await store.OpenGitCommitDetailAsync("bad rev; rm -rf /");
            Assert.Equal("warn", store.ToastKind.Value);
            Assert.Equal(GitCommands.InvalidCommitRevError, store.Toast.Value);
            Assert.Equal(string.Empty, store.GitCommitDetailSha.Value);
            await store.OpenGitFileDiffAsync("bad\npath", false);
            Assert.Equal("warn", store.ToastKind.Value);
            Assert.Equal("无效的文件路径", store.Toast.Value);

            store.CloseGitFileDiff();
            Assert.Equal(string.Empty, store.GitDiffPath.Value);
            Assert.Null(store.GitFileDiff.Value);
            Assert.Equal(string.Empty, store.GitDiffError.Value);
        }
        finally { store.Dispose(); }
    }
}
