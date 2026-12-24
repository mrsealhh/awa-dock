using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>
/// Git 面板交互动作：暂存 / 取消暂存 / 提交 / 抓取 / 拉取 / 推送。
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
