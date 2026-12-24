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

public sealed class GitAdvancedTests
{
    sealed class FakeGitHost : IHostServices
    {
        readonly DemoHostServices _inner = new("FakeDesktop", @"F:\work\repo");

        public bool Processes { get; set; } = true;
        public List<string> Commands { get; } = new();
        public List<string> Workspaces { get; } = new();
        public string ProbeOutput { get; set; } = RichProbe();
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

    static string RichProbe()
    {
        string sep = GitCatalog.FieldSeparator;
        return GitCatalog.BranchMarker + "\n" +
            "feat/git-advanced\n" +
            GitCatalog.StatusMarker + "\n" +
            "# branch.oid 8cd913a\n" +
            "# branch.head feat/git-advanced\n" +
            "# branch.upstream origin/main\n" +
            "# branch.ab +1 -0\n" +
            "1 .M N... 100644 100644 100644 aaa bbb src/a.cs\n" +
            GitCatalog.DiffMarker + "\n" +
            "diff --git a/src/a.cs b/src/a.cs\n" +
            "--- a/src/a.cs\n" +
            "+++ b/src/a.cs\n" +
            "@@ -1 +1 @@\n" +
            "-old\n" +
            "+new\n" +
            GitCatalog.LogMarker + "\n" +
            "* \u001e8cd913a\u001f8cd913a0001\u001fparent0001\u001fmrsealhh\u001f25 minutes ago\u001fHEAD -> feat/git-advanced, origin/feat/git-advanced, tag: v1.5\u001ffeat: graph demo\n" +
            "| * \u001eabc1234\u001fabc1234001\u001fparent0002\u001f张三\u001f昨天\u001ffeat/功能\u001f中文提交\n" +
            "|/  \n" +
            "* \u001e0000001\u001f0000001001\u001f\u001fBob\u001f3 days ago\u001f\u001finit repo\n" +
            GitCatalog.BranchListMarker + "\n" +
            "*" + sep + "feat/git-advanced" + sep + "origin/main" + sep + "[ahead 1]" + sep + "8cd913a" + sep + "feat: graph demo\n" +
            " " + sep + "feat/功能" + sep + "origin/功能" + sep + "[behind 2]" + sep + "abc1234" + sep + "中文提交\n" +
            " " + sep + "main" + sep + "" + sep + "" + sep + "0000001" + sep + "init repo\n" +
            GitCatalog.WorktreeMarker + "\n" +
            "worktree F:/work/repo\n" +
            "HEAD 8cd913a0001\n" +
            "branch refs/heads/feat/git-advanced\n" +
            "\n" +
            "worktree F:/work/repo-wt-feat-demo\n" +
            "HEAD abc1234001\n" +
            "branch refs/heads/feat/demo\n" +
            "\n" +
            "worktree F:/work/other\n" +
            "HEAD def5678001\n" +
            "detached\n";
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

    static Element RowNamed(UIRoot root, string rowCls, string nameCls, string name) =>
        Assert.Single(ByClass(root, rowCls).Where(r =>
            All(r).Any(c => c.Classes.Contains(nameCls) && c.TextContent.Trim() == name)));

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

    static async Task<AppStore> NewReadyStore(FakeGitHost host)
    {
        var store = NewStore(host);
        await WaitUntil(() => store.Git.Value.Branches.Count > 0);
        return store;
    }

    [Fact]
    public async Task GitPanel_RendersBranchesWorktreesAndCommitGraph()
    {
        var host = new FakeGitHost();
        var store = await NewReadyStore(host);
        try
        {
            var root = MountPanel(store);
            string text = TreeText(root.RootElement);
            Assert.Contains("分支", text);
            Assert.Contains("工作树", text);
            Assert.Contains("提交图", text);
            Assert.Contains("feat/git-advanced", text);
            Assert.Contains("feat/功能", text);
            Assert.Contains("中文提交", text);
            Assert.Contains("张三", text);
            Assert.Contains("主工作树", text);
            Assert.Contains("当前", text);
            Assert.Contains("F:/work/repo-wt-feat-demo", text);

            Assert.Equal(3, ByClass(root, "git-branch-row").Count);
            Assert.Single(ByClass(root, "git-branch-row"), r => r.Classes.Contains("is-current") && r.TextContent.Contains("feat/git-advanced"));
            var unicodeRow = RowsContaining(root, "git-branch-row", "feat/功能");
            Assert.Single(unicodeRow);
            Assert.Contains("origin/功能", unicodeRow[0].TextContent);
            Assert.Contains("↓2", unicodeRow[0].TextContent);

            Assert.Equal(3, ByClass(root, "git-worktree-row").Count);
            Assert.Single(ByClass(root, "git-worktree-row"), r => r.Classes.Contains("is-current") && r.TextContent.Contains("F:/work/repo"));
            Assert.Equal(2, ByClass(root, "git-worktree-remove").Count);
            Assert.Equal(2, ByClass(root, "git-worktree-open").Count);

            Assert.Equal(3, ByClass(root, "git-graph-row").Count);
            Assert.Equal("*", ByClass(root, "git-graph-glyph")[0].TextContent.Trim());
            Assert.Contains(ByClass(root, "git-graph-glyph"), g => g.TextContent.Contains("| *"));
            Assert.Single(ByClass(root, "git-ref-chip"), c => c.Classes.Contains("git-ref-head"));
            Assert.Single(ByClass(root, "git-ref-tag"), c => c.TextContent.Contains("v1.5"));
            Assert.Single(ByClass(root, "git-ref-remote"), c => c.TextContent.Contains("origin/feat/git-advanced"));

            // 原有写入动作仍在
            Assert.Single(ByClass(root, "git-action-pull"));
            Assert.Single(ByClass(root, "git-action-push"));
            Assert.Single(ByClass(root, "git-action-fetch"));
            Assert.Single(ByClass(root, "git-commit-send"));
            Assert.Single(ByClass(root, "git-stage-all"));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task ClickBranchRow_SwitchesBranch_AndRefreshes()
    {
        var host = new FakeGitHost
        {
            Responder = cmd => cmd.StartsWith("git switch ", StringComparison.Ordinal) ? "Switched to branch 'feat/功能'" : string.Empty,
        };
        var store = await NewReadyStore(host);
        try
        {
            var root = MountPanel(store);
            int before = Probes(host);
            var row = Assert.Single(RowsContaining(root, "git-branch-row", "feat/功能"));
            Assert.True(Click(root, row));

            await WaitUntil(() => Actions(host).Contains("git switch 'feat/功能'"));
            await WaitUntil(() => Probes(host) > before && !store.GitBusy.Value);

            Assert.Equal(@"F:\work\repo", host.Workspaces[host.Commands.IndexOf("git switch 'feat/功能'")]);
            Assert.Equal("ok", store.ToastKind.Value);
            Assert.False(store.GitBusy.Value);
            Assert.Equal(string.Empty, store.GitActionLabel.Value);

            // 点击当前分支不重复发命令
            var current = Assert.Single(ByClass(root, "git-branch-row"), r => r.Classes.Contains("is-current"));
            Assert.True(Click(root, current));
            Assert.Equal(1, Actions(host).Count(c => c == "git switch 'feat/功能'"));
            Assert.Single(Actions(host));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task CreateBranch_ValidAndInvalid_UIValidationAndCommands()
    {
        var host = new FakeGitHost
        {
            Responder = cmd => cmd.StartsWith("git switch -c ", StringComparison.Ordinal)
                ? "Switched to a new branch 'feat/new'"
                : string.Empty,
        };
        var store = await NewReadyStore(host);
        try
        {
            var root = MountPanel(store);

            store.SetGitBranchDraft("feat/new");
            Frames(root);
            Assert.Empty(ByClass(root, "git-branch-error"));
            Assert.DoesNotContain("is-disabled", One(root, "git-branch-create").Classes);
            Assert.True(Click(root, One(root, "git-branch-create")));
            await WaitUntil(() => Actions(host).Contains("git switch -c 'feat/new'"));
            await WaitUntil(() => !store.GitBusy.Value);
            Assert.Equal(string.Empty, store.GitBranchDraft.Value);
            Assert.Equal("ok", store.ToastKind.Value);

            int afterValid = Actions(host).Count;

            store.SetGitBranchDraft("bad name");
            Frames(root);
            var err = One(root, "git-branch-error");
            Assert.Contains("分支名不合法", err.TextContent);
            Assert.Contains("is-disabled", One(root, "git-branch-create").Classes);
            Assert.True(Click(root, One(root, "git-branch-create")));
            Assert.Equal(afterValid, Actions(host).Count);
            Assert.Equal("warn", store.ToastKind.Value);
            Assert.Equal(GitCommands.InvalidBranchNameError, store.Toast.Value);
            Assert.Equal(GitCommands.InvalidBranchNameError, store.GitBranchError.Value);
            Assert.Equal("bad name", store.GitBranchDraft.Value);

            // 关闭「创建后切换」后只创建不切换
            store.SetGitBranchDraft("feat/branch-only");
            Frames(root);
            Assert.True(Click(root, One(root, "git-branch-checkout")));
            Assert.False(store.GitBranchCheckout.Value);
            Assert.DoesNotContain("is-on", One(root, "git-branch-checkout").Classes);
            Assert.True(Click(root, One(root, "git-branch-create")));
            await WaitUntil(() => Actions(host).Contains("git branch 'feat/branch-only'"));
            await WaitUntil(() => !store.GitBusy.Value);
            Assert.Equal("ok", store.ToastKind.Value);
            Assert.Equal(string.Empty, store.GitBranchDraft.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task CreateWorktree_AutoPath_ExistingBranch_AndValidation()
    {
        var host = new FakeGitHost();
        var store = await NewReadyStore(host);
        try
        {
            var root = MountPanel(store);

            store.SetGitWorktreeBranchDraft("feat/demo");
            Frames(root);
            Assert.Contains("repo-wt-feat-demo", One(root, "git-worktree-hint").TextContent);
            Assert.DoesNotContain("is-disabled", One(root, "git-worktree-create").Classes);

            Assert.True(Click(root, One(root, "git-worktree-create")));
            await WaitUntil(() => Actions(host).Contains("git worktree add -b 'feat/demo' -- 'F:\\work\\repo-wt-feat-demo'"));
            await WaitUntil(() => !store.GitBusy.Value);
            Assert.Equal("ok", store.ToastKind.Value);
            Assert.Equal(string.Empty, store.GitWorktreeBranchDraft.Value);
            Assert.Equal(string.Empty, store.GitWorktreePathDraft.Value);

            // 切换为检出已有分支，并指定路径
            Assert.True(Click(root, One(root, "git-worktree-mode")));
            Assert.False(store.GitWorktreeCreateBranch.Value);
            store.SetGitWorktreeBranchDraft("feat/demo");
            store.SetGitWorktreePathDraft(@"F:\work\repo-wt-existing");
            Frames(root);
            Assert.True(Click(root, One(root, "git-worktree-create")));
            await WaitUntil(() => Actions(host).Contains("git worktree add -- 'F:\\work\\repo-wt-existing' 'feat/demo'"));
            await WaitUntil(() => !store.GitBusy.Value);
            int afterValid = Actions(host).Count;

            // 非法分支
            store.SetGitWorktreeBranchDraft("bad name");
            Frames(root);
            Assert.Contains("分支名不合法", One(root, "git-worktree-error").TextContent);
            Assert.Contains("is-disabled", One(root, "git-worktree-create").Classes);
            Assert.True(Click(root, One(root, "git-worktree-create")));
            Assert.Equal(afterValid, Actions(host).Count);
            Assert.Equal("warn", store.ToastKind.Value);
            Assert.Equal(GitCommands.InvalidBranchNameError, store.Toast.Value);

            // 非法路径（换行）
            store.SetGitWorktreeBranchDraft("feat/demo");
            store.SetGitWorktreePathDraft("C:\\bad\npath");
            Frames(root);
            Assert.Contains(GitCommands.InvalidWorktreePathError, One(root, "git-worktree-error").TextContent);
            Assert.Contains("is-disabled", One(root, "git-worktree-create").Classes);
            Assert.True(Click(root, One(root, "git-worktree-create")));
            Assert.Equal(afterValid, Actions(host).Count);
            Assert.Equal("warn", store.ToastKind.Value);
            Assert.Equal(GitCommands.InvalidWorktreePathError, store.Toast.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task RemoveWorktree_RunsRemoveCommand_MainHasNoRemove()
    {
        var host = new FakeGitHost();
        var store = await NewReadyStore(host);
        try
        {
            var root = MountPanel(store);
            var mainRow = Assert.Single(ByClass(root, "git-worktree-row"), r => r.Classes.Contains("is-current"));
            Assert.DoesNotContain(All(mainRow), e => e.Classes.Contains("git-worktree-remove"));

            var removeBtn = Assert.Single(RowsContaining(root, "git-worktree-row", "repo-wt-feat-demo"))
                .ElementChildren.Concat(All(RowsContaining(root, "git-worktree-row", "repo-wt-feat-demo")[0]))
                .First(e => e.Classes.Contains("git-worktree-remove"));
            Assert.True(Click(root, removeBtn));
            await WaitUntil(() => Actions(host).Contains("git worktree remove -- 'F:/work/repo-wt-feat-demo'"));
            await WaitUntil(() => !store.GitBusy.Value);
            Assert.Equal("ok", store.ToastKind.Value);
            Assert.Contains("移除工作树", store.Toast.Value);
            Assert.Single(Actions(host));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task OpenWorktree_SwitchesWorkspaceAndRefreshes()
    {
        var host = new FakeGitHost();
        var store = await NewReadyStore(host);
        try
        {
            var root = MountPanel(store);
            int before = Probes(host);
            var row = Assert.Single(RowsContaining(root, "git-worktree-row", "repo-wt-feat-demo"));
            var openBtn = All(row).Concat([row]).First(e => e.Classes.Contains("git-worktree-open"));
            Assert.True(Click(root, openBtn));

            await WaitUntil(() => store.Workspace.Value == "F:/work/repo-wt-feat-demo");
            await WaitUntil(() => Probes(host) > before && !store.GitBusy.Value);
            await WaitUntil(() => host.Workspaces[^1] == "F:/work/repo-wt-feat-demo");

            Assert.Equal("F:/work/repo-wt-feat-demo", store.Workspace.Value);
            Assert.Equal("ok", store.ToastKind.Value);
            Assert.Contains("工作树", store.Toast.Value);

            Frames(root);
            Assert.Single(ByClass(root, "git-worktree-row"), r => r.Classes.Contains("is-current") && r.TextContent.Contains("repo-wt-feat-demo"));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task BusyGuard_BlocksConcurrentBranchSwitch()
    {
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = new FakeGitHost();
        host.AsyncResponder = cmd => cmd == "git switch 'feat/功能'"
            ? gate.Task
            : Task.FromResult(string.Empty);
        var store = await NewReadyStore(host);
        try
        {
            var root = MountPanel(store);
            Assert.True(Click(root, Assert.Single(RowsContaining(root, "git-branch-row", "feat/功能"))));
            Assert.True(store.GitBusy.Value);
            Assert.Equal("正在切换分支…", store.GitActionLabel.Value);
            Frames(root);
            Assert.Contains("is-disabled", One(root, "git-branch-create").Classes);
            Assert.Contains("is-disabled", One(root, "git-worktree-create").Classes);
            Assert.All(ByClass(root, "git-worktree-remove"), b => Assert.Contains("is-disabled", b.Classes));

            Assert.True(Click(root, RowNamed(root, "git-branch-row", "git-branch-name", "main")));
            Assert.True(Click(root, One(root, "git-branch-create")));
            await Task.Delay(30);
            Assert.Equal(1, Actions(host).Count(c => c.StartsWith("git switch ", StringComparison.Ordinal)));
            Assert.Equal(1, Actions(host).Count);

            gate.SetResult("Switched to branch 'feat/功能'");
            await WaitUntil(() => !store.GitBusy.Value);
            Assert.Equal("ok", store.ToastKind.Value);
            store.SetGitBranchDraft("feat/ok");
            Frames(root);
            Assert.DoesNotContain("is-disabled", One(root, "git-branch-create").Classes);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task BrowserDemo_IsReadOnly_RendersDemoAdvancedSectionsAndBlocksActions()
    {
        var host = new FakeGitHost { Processes = false };
        var store = NewStore(host);
        try
        {
            var root = MountPanel(store);
            string text = TreeText(root.RootElement);
            Assert.Contains("浏览器演示只读", text);
            Assert.Contains("feat/workbench", text);
            Assert.Contains("repo-wt-feat-workbench", text);
            Assert.Contains("主工作树", text);

            Assert.Equal(3, ByClass(root, "git-branch-row").Count);
            Assert.Equal(2, ByClass(root, "git-worktree-row").Count);
            Assert.NotEmpty(ByClass(root, "git-graph-row"));
            Assert.NotEmpty(ByClass(root, "git-ref-chip"));
            Assert.Contains("is-disabled", One(root, "git-branch-create").Classes);
            Assert.Contains("is-disabled", One(root, "git-worktree-create").Classes);
            Assert.All(ByClass(root, "git-worktree-remove"), b => Assert.Contains("is-disabled", b.Classes));
            Assert.All(ByClass(root, "git-worktree-open"), b => Assert.Contains("is-disabled", b.Classes));

            // 点击分支切换：浏览器只读
            Assert.True(Click(root, RowsContaining(root, "git-branch-row", "feat/ui")[0]));
            Assert.Equal("info", store.ToastKind.Value);
            Assert.Equal("浏览器演示环境不支持 Git 写入操作", store.Toast.Value);

            // 点击切换工作树：浏览器不切工作区
            string workspaceBefore = store.Workspace.Value;
            Assert.True(Click(root, ByClass(root, "git-worktree-open")[0]));
            Assert.Equal("info", store.ToastKind.Value);
            Assert.Equal("浏览器演示环境不支持切换工作树", store.Toast.Value);
            Assert.Equal(workspaceBefore, store.Workspace.Value);

            // 合法草稿的创建动作也只读
            store.SetGitBranchDraft("feat/new");
            Frames(root);
            Assert.True(Click(root, One(root, "git-branch-create")));
            Assert.Equal("info", store.ToastKind.Value);
            Assert.Equal("浏览器演示环境不支持 Git 写入操作", store.Toast.Value);
            Assert.Equal("feat/new", store.GitBranchDraft.Value);

            store.SetGitWorktreeBranchDraft("feat/wt");
            Frames(root);
            Assert.True(Click(root, One(root, "git-worktree-create")));
            Assert.Equal("info", store.ToastKind.Value);
            Assert.Equal("浏览器演示环境不支持 Git 写入操作", store.Toast.Value);

            Assert.Empty(Actions(host));
            Assert.False(store.GitBusy.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public async Task Store_ValidatesAdvancedInputs_WithoutRunningCommands()
    {
        var host = new FakeGitHost();
        var store = await NewReadyStore(host);
        try
        {
            await store.SwitchGitBranchAsync("-bad");
            Assert.Equal("warn", store.ToastKind.Value);
            Assert.Equal(GitCommands.InvalidBranchNameError, store.Toast.Value);
            Assert.Equal(GitCommands.InvalidBranchNameError, store.GitBranchError.Value);

            await store.CreateGitBranchAsync("has space");
            Assert.Equal(GitCommands.InvalidBranchNameError, store.Toast.Value);

            await store.CreateGitWorktreeAsync(null, "bad name", true);
            Assert.Equal(GitCommands.InvalidBranchNameError, store.Toast.Value);
            Assert.Equal(GitCommands.InvalidBranchNameError, store.GitWorktreeError.Value);

            await store.CreateGitWorktreeAsync("C:\\bad\npath", "feat/ok", true);
            Assert.Equal("warn", store.ToastKind.Value);
            Assert.Equal(GitCommands.InvalidWorktreePathError, store.Toast.Value);
            Assert.Equal(GitCommands.InvalidWorktreePathError, store.GitWorktreeError.Value);

            await store.RemoveGitWorktreeAsync("");
            Assert.Equal(GitCommands.InvalidWorktreePathError, store.Toast.Value);

            await store.OpenGitWorktreeAsync("bad\npath");
            Assert.Equal(GitCommands.InvalidWorktreePathError, store.Toast.Value);

            Assert.Empty(Actions(host));
            Assert.False(store.GitBusy.Value);
            Assert.Equal(@"F:\work\repo", store.Workspace.Value);
        }
        finally { store.Dispose(); }
    }
}
