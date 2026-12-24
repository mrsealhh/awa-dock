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

    public void SetGitCommitDraft(string? text) => GitCommitDraft.Value = text ?? string.Empty;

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

    async Task RunGitActionAsync(string label, string? command, bool clearDraftOnSuccess = false)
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
