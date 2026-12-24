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
        RunGitActionAsync("暂存", GitCommands.StageFile(path));

    public Task UnstageGitFileAsync(string path) =>
        RunGitActionAsync("取消暂存", GitCommands.UnstageFile(path));

    public Task StageAllGitAsync() =>
        RunGitActionAsync("全部暂存", GitCommands.StageAll());

    public Task UnstageAllGitAsync() =>
        RunGitActionAsync("全部取消暂存", GitCommands.UnstageAll());

    public Task CommitGitAsync(string? message)
    {
        string? command = GitCommands.Commit(message);
        if (command is null)
        {
            if (GitBusy.Value) return Task.CompletedTask;
            ShowToast(GitCommands.EmptyCommitMessageError, "warn");
            return Task.CompletedTask;
        }
        return RunGitActionAsync("提交", command, clearDraftOnSuccess: true);
    }

    public Task FetchGitAsync() => RunGitActionAsync("抓取", GitCommands.Fetch());

    public Task PullGitAsync() => RunGitActionAsync("拉取", GitCommands.Pull());

    public Task PushGitAsync() => RunGitActionAsync("推送", GitCommands.Push());

    // ---------------------------------------------------------------- partial staging / diff / commit detail

    /// <summary>读取单个文件的差异（staged=false 未暂存 / true 已暂存）并解析 Hunk 存入面板状态。</summary>
    public async Task OpenGitFileDiffAsync(string? path, bool staged = false)
    {
        if (_disposed) return;
        string? command = GitCommands.GetFileDiffCommand(path, staged);
        if (command is null)
        {
            ShowToast("无效的文件路径", "warn");
            return;
        }
        if (_host is null)
        {
            ShowToast("当前宿主未初始化，无法查看文件差异", "warn");
            return;
        }
        if (!_host.CanRunProcesses)
        {
            ShowToast("浏览器演示环境不支持查看文件差异", "info");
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
                GitDiffError.Value = err.Length > 0 ? err : "读取差异失败";
                GitFileDiff.Value = new GitFileDiffView(path, staged, raw, GitPatch.Empty);
                if (toastOnFailure) ShowToast("查看差异失败：" + FirstLine(err), "warn");
                return;
            }
            GitFileDiff.Value = new GitFileDiffView(path, staged, raw, GitPatch.Parse(raw));
        }
        catch (Exception ex)
        {
            if (seq != _gitDiffSeq) return;
            string message = string.IsNullOrWhiteSpace(ex.Message) ? "未知错误" : ex.Message.Trim();
            GitDiffError.Value = message;
            GitFileDiff.Value = new GitFileDiffView(path, staged, string.Empty, GitPatch.Empty);
            if (toastOnFailure) ShowToast("查看差异失败：" + message, "warn");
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
        string label = unstage ? "取消暂存此块" : "暂存此块";
        if (GitBusy.Value || GitPartialBusy.Value) return;
        if (_host is null)
        {
            ShowToast("当前宿主未初始化，无法执行 Git 操作", "warn");
            return;
        }
        if (!_host.CanRunProcesses)
        {
            ShowToast("浏览器演示环境不支持 Git 写入操作", "info");
            return;
        }
        if (!GitCommands.IsSafePath(path))
        {
            ShowToast("无效的 Git 操作", "warn");
            return;
        }
        string p = path!;
        var view = GitFileDiff.Value;
        if (view is null || !string.Equals(view.Path, p, StringComparison.OrdinalIgnoreCase) || view.Staged != unstage)
        {
            string msg = unstage ? "请先打开已暂存差异" : "请先打开文件差异";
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
            string msg = "未找到对应的文件差异，请刷新后重试";
            GitDiffError.Value = msg;
            ShowToast(msg, "warn");
            return;
        }
        string? patch = GitPatch.BuildHunkPatch(file, hunkIndex);
        if (patch is null)
        {
            string msg = "无法生成补丁：Hunk 无效或超过 1 MB 限制";
            GitDiffError.Value = msg;
            ShowToast(msg, "warn");
            return;
        }
        string? command = unstage ? GitCommands.UnstageHunkPatch(patch) : GitCommands.StageHunkPatch(patch);
        if (command is null)
        {
            GitDiffError.Value = GitCommands.EmptyPatchError;
            ShowToast(GitCommands.EmptyPatchError, "warn");
            return;
        }

        GitPartialBusy.Value = true;
        GitActionLabel.Value = "正在" + label + "…";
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
            string message = string.IsNullOrWhiteSpace(ex.Message) ? "未知错误" : ex.Message.Trim();
            GitActionOutput.Value = ClipGitOutput(message);
            GitDiffError.Value = label + "失败：" + message;
            ShowToast(label + "失败：" + message, "warn");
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
            ShowToast(GitCommands.InvalidCommitRevError, "warn");
            return;
        }
        if (_host is null)
        {
            ShowToast("当前宿主未初始化，无法查看提交详情", "warn");
            return;
        }
        if (!_host.CanRunProcesses)
        {
            ShowToast("浏览器演示环境不支持查看提交详情", "info");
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
                string err = raw.Trim().Length > 0 ? ClipGitOutput(raw) : "未获取到提交内容";
                GitCommitDetailError.Value = err;
                GitCommitDetail.Value = null;
                ShowToast("查看提交详情失败", "warn");
                return;
            }
            GitCommitDetail.Value = detail;
        }
        catch (Exception ex)
        {
            if (seq != _gitCommitSeq) return;
            string message = string.IsNullOrWhiteSpace(ex.Message) ? "未知错误" : ex.Message.Trim();
            GitCommitDetailError.Value = message;
            GitCommitDetail.Value = null;
            ShowToast("查看提交详情失败：" + message, "warn");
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
            GitBranchError.Value = GitCommands.InvalidBranchNameError;
            ShowToast(GitCommands.InvalidBranchNameError, "warn");
            return Task.CompletedTask;
        }
        GitBranchError.Value = string.Empty;
        return RunGitActionAsync("切换分支", command);
    }

    public Task CreateGitBranchAsync(string? name, bool checkout = true)
    {
        string? command = GitCommands.CreateBranch(name, checkout);
        if (command is null)
        {
            if (GitBusy.Value) return Task.CompletedTask;
            GitBranchError.Value = GitCommands.InvalidBranchNameError;
            ShowToast(GitCommands.InvalidBranchNameError, "warn");
            return Task.CompletedTask;
        }
        GitBranchError.Value = string.Empty;
        return RunGitActionAsync(checkout ? "创建并切换分支" : "创建分支", command, clearBranchDraftOnSuccess: true);
    }

    // ---------------------------------------------------------------- worktrees

    public Task CreateGitWorktreeAsync(string? path, string? branch, bool createBranch = true)
    {
        if (GitBusy.Value) return Task.CompletedTask;
        if (!GitCommands.IsValidBranchName(branch))
        {
            GitWorktreeError.Value = GitCommands.InvalidBranchNameError;
            ShowToast(GitCommands.InvalidBranchNameError, "warn");
            return Task.CompletedTask;
        }
        string? effectivePath = string.IsNullOrWhiteSpace(path)
            ? GitCommands.SuggestWorktreePath(Workspace.Value, branch)
            : path.Trim();
        string? command = GitCommands.CreateWorktree(effectivePath, branch, createBranch);
        if (command is null)
        {
            GitWorktreeError.Value = GitCommands.InvalidWorktreePathError;
            ShowToast(GitCommands.InvalidWorktreePathError, "warn");
            return Task.CompletedTask;
        }
        GitWorktreeError.Value = string.Empty;
        return RunGitActionAsync("创建工作树", command, clearWorktreeDraftsOnSuccess: true);
    }

    public Task RemoveGitWorktreeAsync(string? path)
    {
        string? command = GitCommands.RemoveWorktree(path);
        if (command is null)
        {
            if (GitBusy.Value) return Task.CompletedTask;
            GitWorktreeError.Value = GitCommands.InvalidWorktreePathError;
            ShowToast(GitCommands.InvalidWorktreePathError, "warn");
            return Task.CompletedTask;
        }
        GitWorktreeError.Value = string.Empty;
        return RunGitActionAsync("移除工作树", command);
    }

    /// <summary>把工作区切换到指定工作树路径，并刷新 Git / 文件面板。</summary>
    public async Task OpenGitWorktreeAsync(string? path)
    {
        if (_disposed || GitBusy.Value) return;
        if (!GitCommands.IsSafePath(path))
        {
            ShowToast(GitCommands.InvalidWorktreePathError, "warn");
            return;
        }
        if (_host is null)
        {
            ShowToast("当前宿主未初始化，无法切换工作树", "warn");
            return;
        }
        if (!_host.CanRunProcesses)
        {
            ShowToast("浏览器演示环境不支持切换工作树", "info");
            return;
        }
        string target = path!.Trim();
        Workspace.Value = target;
        SavePrefs();
        ResetWorkspaceFiles();
        ShowToast("已切换到工作树：" + target, "ok");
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
            ShowToast("当前宿主未初始化，无法执行 Git 操作", "warn");
            return;
        }
        if (string.IsNullOrEmpty(command))
        {
            ShowToast("无效的 Git 操作", "warn");
            return;
        }
        if (!_host.CanRunProcesses)
        {
            ShowToast("浏览器演示环境不支持 Git 写入操作", "info");
            return;
        }

        GitBusy.Value = true;
        GitActionLabel.Value = "正在" + label + "…";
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
            string message = string.IsNullOrWhiteSpace(ex.Message) ? "未知错误" : ex.Message.Trim();
            GitActionOutput.Value = ClipGitOutput(message);
            ShowToast(label + "失败：" + message, "warn");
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
