using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>当前打开的文件差异视图（路径、暂存侧、原始输出与解析结果）。</summary>
public sealed record GitFileDiffView(string Path, bool Staged, string Raw, GitPatch Patch);

/// <summary>
/// Git 面板交互动作：暂存 / 取消暂存 / 提交 / 抓取 / 拉取 / 推送，
/// 以及 Hunk 级暂存、文件差异读取与提交详情查看。
/// 仅在真实桌面宿主（CanRunProcesses）执行；浏览器演示宿主保持只读。
/// </summary>
public sealed partial class AppStore
{
    public State<bool> GitBusy { get; } = new(false);
    public State<string> GitActionLabel { get; } = new(string.Empty);
    public State<string> GitActionOutput { get; } = new(string.Empty);
    public State<string> GitCommitDraft { get; } = new(string.Empty);
    public State<string> GitBranchDraft { get; } = new(string.Empty);
    public State<bool> GitBranchCheckout { get; } = new(true);
    public State<string> GitBranchError { get; } = new(string.Empty);
    public State<string> GitWorktreeBranchDraft { get; } = new(string.Empty);
    public State<string> GitWorktreePathDraft { get; } = new(string.Empty);
    public State<bool> GitWorktreeCreateBranch { get; } = new(true);
    public State<string> GitWorktreeError { get; } = new(string.Empty);

    // Hunk 级暂存与文件差异 / 提交详情状态
    public State<string> GitDiffPath { get; } = new(string.Empty);
    public State<bool> GitDiffStaged { get; } = new(false);
    public State<GitFileDiffView?> GitFileDiff { get; } = new((GitFileDiffView?)null);
    public State<bool> GitDiffLoading { get; } = new(false);
    public State<string> GitDiffError { get; } = new(string.Empty);
    public State<bool> GitPartialBusy { get; } = new(false);
    public State<string> GitCommitDetailSha { get; } = new(string.Empty);
    public State<CommitDetail?> GitCommitDetail { get; } = new((CommitDetail?)null);
    public State<bool> GitCommitDetailLoading { get; } = new(false);
    public State<string> GitCommitDetailError { get; } = new(string.Empty);

    int _gitDiffSeq;
    int _gitCommitSeq;

    public void SetGitCommitDraft(string? text) => GitCommitDraft.Value = text ?? string.Empty;

    public void SetGitBranchDraft(string? text)
    {
        GitBranchDraft.Value = text ?? string.Empty;
        GitBranchError.Value = string.Empty;
    }

    public void SetGitBranchCheckout(bool checkout) => GitBranchCheckout.Value = checkout;

    public void SetGitWorktreeBranchDraft(string? text)
    {
        GitWorktreeBranchDraft.Value = text ?? string.Empty;
        GitWorktreeError.Value = string.Empty;
    }

    public void SetGitWorktreePathDraft(string? text)
    {
        GitWorktreePathDraft.Value = text ?? string.Empty;
        GitWorktreeError.Value = string.Empty;
    }

    public void SetGitWorktreeCreateBranch(bool createBranch) => GitWorktreeCreateBranch.Value = createBranch;

    public Task StageGitFileAsync(string path) =>
        RunGitActionAsync(T("git.action.stage"), GitCommands.StageFile(path));

    public Task UnstageGitFileAsync(string path) =>
        RunGitActionAsync(T("git.action.unstage"), GitCommands.UnstageFile(path));

    public Task StageAllGitAsync() =>
        RunGitActionAsync(T("git.action.stageAll"), GitCommands.StageAll());

    public Task UnstageAllGitAsync() =>
        RunGitActionAsync(T("git.action.unstageAll"), GitCommands.UnstageAll());

    public Task CommitGitAsync(string? message)
    {
        string? command = GitCommands.Commit(message);
        if (command is null)
        {
            if (GitBusy.Value) return Task.CompletedTask;
            ShowToast(T("git.err.commitEmpty"), "warn");
            return Task.CompletedTask;
        }
        return RunGitActionAsync(T("git.action.commit"), command, clearDraftOnSuccess: true);
    }

    public Task FetchGitAsync() => RunGitActionAsync(T("git.action.fetch"), GitCommands.Fetch());

    public Task PullGitAsync() => RunGitActionAsync(T("git.action.pull"), GitCommands.Pull());

    public Task PushGitAsync() => RunGitActionAsync(T("git.action.push"), GitCommands.Push());

    // ---------------------------------------------------------------- partial staging / diff / commit detail

    /// <summary>读取单个文件的差异（staged=false 未暂存 / true 已暂存）并解析 Hunk 存入面板状态。</summary>
    public async Task OpenGitFileDiffAsync(string? path, bool staged = false)
    {
        if (_disposed) return;
        string? command = GitCommands.GetFileDiffCommand(path, staged);
        if (command is null)
        {
            ShowToast(T("git.err.invalidPath"), "warn");
            return;
        }
        if (_host is null)
        {
            ShowToast(T("git.err.hostNotInitDiff"), "warn");
            return;
        }
        if (!_host.CanRunProcesses)
        {
            ShowToast(T("git.err.browserDiff"), "info");
            return;
        }
        string p = path!;
        GitDiffPath.Value = p;
        GitDiffStaged.Value = staged;
        GitFileDiff.Value = null;
        GitDiffError.Value = string.Empty;
        await LoadGitFileDiffAsync(p, staged, toastOnFailure: true, resetView: false);
    }

    public void CloseGitFileDiff()
    {
        _gitDiffSeq++;
        GitDiffPath.Value = string.Empty;
        GitDiffStaged.Value = false;
        GitFileDiff.Value = null;
        GitDiffError.Value = string.Empty;
        GitDiffLoading.Value = false;
    }

    async Task LoadGitFileDiffAsync(string path, bool staged, bool toastOnFailure, bool resetView = true)
    {
        string? command = GitCommands.GetFileDiffCommand(path, staged);
        if (command is null || _host is null || !_host.CanRunProcesses) return;
        int seq = ++_gitDiffSeq;
        GitDiffPath.Value = path;
        GitDiffStaged.Value = staged;
        GitDiffError.Value = string.Empty;
        GitDiffLoading.Value = true;
        if (resetView) GitFileDiff.Value = null;
        try
        {
            string raw = await _host.RunShellAsync(command, Workspace.Value, null, CancellationToken.None);
            if (seq != _gitDiffSeq) return;
            raw ??= string.Empty;
            if (LooksLikeGitFailure(raw))
            {
                string err = ClipGitOutput(raw);
                GitDiffError.Value = err.Length > 0 ? err : T("git.err.diffFailed");
                GitFileDiff.Value = new GitFileDiffView(path, staged, raw, GitPatch.Empty);
                if (toastOnFailure) ShowToast(FormatT("git.err.diffFailedToast", FirstLine(err)), "warn");
                return;
            }
            GitFileDiff.Value = new GitFileDiffView(path, staged, raw, GitPatch.Parse(raw));
        }
        catch (Exception ex)
        {
            if (seq != _gitDiffSeq) return;
            string message = string.IsNullOrWhiteSpace(ex.Message) ? T("files.err.unknown") : ex.Message.Trim();
            GitDiffError.Value = message;
            GitFileDiff.Value = new GitFileDiffView(path, staged, string.Empty, GitPatch.Empty);
            if (toastOnFailure) ShowToast(FormatT("git.err.diffFailedToast", message), "warn");
        }
        finally
        {
            if (seq == _gitDiffSeq) GitDiffLoading.Value = false;
        }
    }

    /// <summary>暂存当前未暂存差异中的第 hunkIndex 个 Hunk。</summary>
    public Task StageGitHunkAsync(string? path, int hunkIndex) =>
        ApplyGitHunkAsync(path, hunkIndex, unstage: false);

    /// <summary>取消暂存当前已暂存差异中的第 hunkIndex 个 Hunk（git apply --cached --reverse）。</summary>
    public Task UnstageGitHunkAsync(string? path, int hunkIndex) =>
        ApplyGitHunkAsync(path, hunkIndex, unstage: true);

    async Task ApplyGitHunkAsync(string? path, int hunkIndex, bool unstage)
    {
        if (_disposed) return;
        string label = unstage ? T("git.action.unstageHunk") : T("git.action.stageHunk");
        if (GitBusy.Value || GitPartialBusy.Value) return;
        if (_host is null)
        {
            ShowToast(T("git.err.hostNotInit"), "warn");
            return;
        }
        if (!_host.CanRunProcesses)
        {
            ShowToast(T("git.err.browserReadonly"), "info");
            return;
        }
        if (!GitCommands.IsSafePath(path))
        {
            ShowToast(T("git.err.invalidOp"), "warn");
            return;
        }
        string p = path!;
        var view = GitFileDiff.Value;
        if (view is null || !string.Equals(view.Path, p, StringComparison.OrdinalIgnoreCase) || view.Staged != unstage)
        {
            string msg = unstage ? T("git.err.needStagedDiff") : T("git.err.needDiff");
            GitDiffError.Value = msg;
            ShowToast(msg, "warn");
            return;
        }
        PatchFile? file = null;
        foreach (var f in view.Patch.Files)
        {
            if (string.Equals(f.Path, p, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(f.OldPath, p, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(f.NewPath, p, StringComparison.OrdinalIgnoreCase))
            {
                file = f;
                break;
            }
        }
        if (file is null && view.Patch.Files.Count == 1) file = view.Patch.Files[0];
        if (file is null)
        {
            string msg = T("git.err.fileDiffMissing");
            GitDiffError.Value = msg;
            ShowToast(msg, "warn");
            return;
        }
        string? patch = GitPatch.BuildHunkPatch(file, hunkIndex);
        if (patch is null)
        {
            string msg = T("git.err.patchInvalid");
            GitDiffError.Value = msg;
            ShowToast(msg, "warn");
            return;
        }
        string? command = unstage ? GitCommands.UnstageHunkPatch(patch) : GitCommands.StageHunkPatch(patch);
        if (command is null)
        {
            GitDiffError.Value = T("git.err.emptyPatch");
            ShowToast(T("git.err.emptyPatch"), "warn");
            return;
        }

        GitPartialBusy.Value = true;
        GitActionLabel.Value = FormatT("git.action.running", label);
        GitDiffError.Value = string.Empty;
        try
        {
            string result = await _host.RunShellAsync(command, Workspace.Value, null, CancellationToken.None);
            string output = (result ?? string.Empty).Trim();
            var (ok, summary) = GitCommands.EvaluateResult(output, label);
            GitActionOutput.Value = ClipGitOutput(output);
            if (!ok)
            {
                GitDiffError.Value = summary;
                ShowToast(summary, "warn");
                return;
            }
            ShowToast(summary, "ok");
            try { await RefreshGitAfterActionAsync(); }
            catch { /* 刷新失败不覆盖本次结果 */ }
            bool stillOpen = string.Equals(GitDiffPath.Value, view.Path, StringComparison.Ordinal) &&
                             GitDiffStaged.Value == view.Staged;
            if (stillOpen)
                await LoadGitFileDiffAsync(view.Path, view.Staged, toastOnFailure: false);
        }
        catch (Exception ex)
        {
            string message = string.IsNullOrWhiteSpace(ex.Message) ? T("files.err.unknown") : ex.Message.Trim();
            GitActionOutput.Value = ClipGitOutput(message);
            GitDiffError.Value = FormatT("git.action.failed", label, message);
            ShowToast(FormatT("git.action.failed", label, message), "warn");
        }
        finally
        {
            GitActionLabel.Value = string.Empty;
            GitPartialBusy.Value = false;
        }
    }

    /// <summary>读取指定提交的详情（作者、时间、文件统计、Patch 预览）。</summary>
    public async Task OpenGitCommitDetailAsync(string? sha)
    {
        if (_disposed) return;
        string? command = GitCommands.GetCommitDetailCommand(sha);
        if (command is null)
        {
            ShowToast(T("git.err.invalidCommitRev"), "warn");
            return;
        }
        if (_host is null)
        {
            ShowToast(T("git.err.hostNotInitCommit"), "warn");
            return;
        }
        if (!_host.CanRunProcesses)
        {
            ShowToast(T("git.err.browserCommit"), "info");
            return;
        }
        string rev = sha!;
        int seq = ++_gitCommitSeq;
        GitCommitDetailSha.Value = rev;
        GitCommitDetail.Value = null;
        GitCommitDetailError.Value = string.Empty;
        GitCommitDetailLoading.Value = true;
        try
        {
            string raw = await _host.RunShellAsync(command, Workspace.Value, null, CancellationToken.None);
            if (seq != _gitCommitSeq) return;
            raw ??= string.Empty;
            var detail = GitCommands.ParseCommitDetail(raw);
            if (detail.Sha.Length == 0)
            {
                string err = raw.Trim().Length > 0 ? ClipGitOutput(raw) : T("git.err.commitEmptyDetail");
                GitCommitDetailError.Value = err;
                GitCommitDetail.Value = null;
                ShowToast(T("git.err.commitDetailFailed"), "warn");
                return;
            }
            GitCommitDetail.Value = detail;
        }
        catch (Exception ex)
        {
            if (seq != _gitCommitSeq) return;
            string message = string.IsNullOrWhiteSpace(ex.Message) ? T("files.err.unknown") : ex.Message.Trim();
            GitCommitDetailError.Value = message;
            GitCommitDetail.Value = null;
            ShowToast(FormatT("git.err.commitDetailFailedDetail", message), "warn");
        }
        finally
        {
            if (seq == _gitCommitSeq) GitCommitDetailLoading.Value = false;
        }
    }

    public void CloseGitCommitDetail()
    {
        _gitCommitSeq++;
        GitCommitDetailSha.Value = string.Empty;
        GitCommitDetail.Value = null;
        GitCommitDetailError.Value = string.Empty;
        GitCommitDetailLoading.Value = false;
    }

    static bool LooksLikeGitFailure(string? raw)
    {
        string text = (raw ?? string.Empty).TrimStart();
        if (text.Length == 0) return false;
        int nl = text.IndexOf('\n');
        string first = (nl >= 0 ? text[..nl] : text).Trim().ToLowerInvariant();
        return first.StartsWith("fatal:", StringComparison.Ordinal) ||
               first.StartsWith("error:", StringComparison.Ordinal) ||
               first.Contains("not a git repository", StringComparison.Ordinal);
    }

    static string FirstLine(string text)
    {
        string t = (text ?? string.Empty).Trim();
        int nl = t.IndexOf('\n');
        return nl >= 0 ? t[..nl].Trim() : t;
    }

    // ---------------------------------------------------------------- branches

    public Task SwitchGitBranchAsync(string? name)
    {
        string? command = GitCommands.SwitchBranch(name);
        if (command is null)
        {
            if (GitBusy.Value) return Task.CompletedTask;
            GitBranchError.Value = T("git.err.invalidBranchName");
            ShowToast(T("git.err.invalidBranchName"), "warn");
            return Task.CompletedTask;
        }
        GitBranchError.Value = string.Empty;
        return RunGitActionAsync(T("git.action.switchBranch"), command);
    }

    public Task CreateGitBranchAsync(string? name, bool checkout = true)
    {
        string? command = GitCommands.CreateBranch(name, checkout);
        if (command is null)
        {
            if (GitBusy.Value) return Task.CompletedTask;
            GitBranchError.Value = T("git.err.invalidBranchName");
            ShowToast(T("git.err.invalidBranchName"), "warn");
            return Task.CompletedTask;
        }
        GitBranchError.Value = string.Empty;
        return RunGitActionAsync(checkout ? T("git.action.createAndCheckout") : T("git.action.createBranch"), command, clearBranchDraftOnSuccess: true);
    }

    // ---------------------------------------------------------------- worktrees

    public Task CreateGitWorktreeAsync(string? path, string? branch, bool createBranch = true)
    {
        if (GitBusy.Value) return Task.CompletedTask;
        if (!GitCommands.IsValidBranchName(branch))
        {
            GitWorktreeError.Value = T("git.err.invalidBranchName");
            ShowToast(T("git.err.invalidBranchName"), "warn");
            return Task.CompletedTask;
        }
        string? effectivePath = string.IsNullOrWhiteSpace(path)
            ? GitCommands.SuggestWorktreePath(Workspace.Value, branch)
            : path.Trim();
        string? command = GitCommands.CreateWorktree(effectivePath, branch, createBranch);
        if (command is null)
        {
            GitWorktreeError.Value = T("git.err.invalidWorktreePath");
            ShowToast(T("git.err.invalidWorktreePath"), "warn");
            return Task.CompletedTask;
        }
        GitWorktreeError.Value = string.Empty;
        return RunGitActionAsync(T("git.action.createWorktree"), command, clearWorktreeDraftsOnSuccess: true);
    }

    public Task RemoveGitWorktreeAsync(string? path)
    {
        string? command = GitCommands.RemoveWorktree(path);
        if (command is null)
        {
            if (GitBusy.Value) return Task.CompletedTask;
            GitWorktreeError.Value = T("git.err.invalidWorktreePath");
            ShowToast(T("git.err.invalidWorktreePath"), "warn");
            return Task.CompletedTask;
        }
        GitWorktreeError.Value = string.Empty;
        return RunGitActionAsync(T("git.action.removeWorktree"), command);
    }

    /// <summary>把工作区切换到指定工作树路径，并刷新 Git / 文件面板。</summary>
    public async Task OpenGitWorktreeAsync(string? path)
    {
        if (_disposed || GitBusy.Value) return;
        if (!GitCommands.IsSafePath(path))
        {
            ShowToast(T("git.err.invalidWorktreePath"), "warn");
            return;
        }
        if (_host is null)
        {
            ShowToast(T("git.err.hostNotInitWorktree"), "warn");
            return;
        }
        if (!_host.CanRunProcesses)
        {
            ShowToast(T("git.err.browserWorktree"), "info");
            return;
        }
        string target = path!.Trim();
        Workspace.Value = target;
        SavePrefs();
        ResetWorkspaceFiles();
        ShowToast(FormatT("git.toast.switchedWorktree", target), "ok");
        await RefreshGitAfterActionAsync();
    }

    public Task OpenWorktreeAsWorkspaceAsync(string? path) => OpenGitWorktreeAsync(path);

    async Task RunGitActionAsync(
        string label,
        string? command,
        bool clearDraftOnSuccess = false,
        bool clearBranchDraftOnSuccess = false,
        bool clearWorktreeDraftsOnSuccess = false)
    {
        if (GitBusy.Value) return;
        if (_host is null)
        {
            ShowToast(T("git.err.hostNotInit"), "warn");
            return;
        }
        if (string.IsNullOrEmpty(command))
        {
            ShowToast(T("git.err.invalidOp"), "warn");
            return;
        }
        if (!_host.CanRunProcesses)
        {
            ShowToast(T("git.err.browserReadonly"), "info");
            return;
        }

        GitBusy.Value = true;
        GitActionLabel.Value = FormatT("git.action.running", label);
        GitActionOutput.Value = string.Empty;
        bool executed = false;
        try
        {
            var buffer = new StringBuilder();
            string result = await _host.RunShellAsync(command, Workspace.Value, line =>
            {
                if (line is null) return;
                lock (buffer)
                {
                    if (buffer.Length < 16000) buffer.AppendLine(line);
                }
            }, CancellationToken.None);
            executed = true;

            string output = (result ?? string.Empty).Trim();
            if (output.Length == 0)
            {
                lock (buffer) output = buffer.ToString().Trim();
            }

            var (ok, summary) = GitCommands.EvaluateResult(output, label);
            GitActionOutput.Value = ClipGitOutput(output);
            if (ok && clearDraftOnSuccess) GitCommitDraft.Value = string.Empty;
            if (ok && clearBranchDraftOnSuccess)
            {
                GitBranchDraft.Value = string.Empty;
                GitBranchError.Value = string.Empty;
            }
            if (ok && clearWorktreeDraftsOnSuccess)
            {
                GitWorktreeBranchDraft.Value = string.Empty;
                GitWorktreePathDraft.Value = string.Empty;
                GitWorktreeError.Value = string.Empty;
            }
            ShowToast(summary, ok ? "ok" : "warn");
        }
        catch (Exception ex)
        {
            executed = true;
            string message = string.IsNullOrWhiteSpace(ex.Message) ? T("files.err.unknown") : ex.Message.Trim();
            GitActionOutput.Value = ClipGitOutput(message);
            ShowToast(FormatT("git.action.failed", label, message), "warn");
        }
        finally
        {
            if (executed)
            {
                try { await RefreshGitAfterActionAsync(); }
                catch { /* 刷新失败不覆盖本次动作结果 */ }
            }
            GitActionLabel.Value = string.Empty;
            GitBusy.Value = false;
        }
    }

    /// <summary>动作完成后刷新面板；若已有刷新在途，先等它结束再拉一次，避免读到旧状态。</summary>
    async Task RefreshGitAfterActionAsync()
    {
        for (int i = 0; i < 40 && _gitRefreshing; i++)
            await Task.Delay(30);
        await RefreshGitAsync();
    }

    static string ClipGitOutput(string text)
    {
        const int max = 1200;
        string t = (text ?? string.Empty).Trim();
        if (t.Length <= max) return t;
        return "…" + t[^(max - 1)..];
    }
}
