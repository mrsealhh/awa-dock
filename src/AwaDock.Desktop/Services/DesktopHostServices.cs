using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;
using AwAUI.Platform;

namespace AwaDock.Desktop.Services;

/// <summary>
/// 桌面端宿主：真正启动本机 Agent CLI（opencode / claude / codex）与 PowerShell 命令，
/// 逐行解析 JSONL / stream-json 事件，通过回调实时回流到共享 UI 核心。
/// </summary>
public sealed partial class DesktopHostServices : IHostServices
{
    public string HostName => "Desktop";
    public bool CanRunProcesses => true;
    public string DefaultWorkspace => Environment.CurrentDirectory;

    readonly UpdateService _updates = new();
    public bool SupportsAutoUpdate => true;

    public Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct) =>
        _updates.CheckForUpdatesAsync(currentVersion, ct);

    public Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct) =>
        _updates.DownloadUpdateAsync(release, onProgress, ct);

    public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) =>
        _updates.ApplyUpdateAndRestartAsync(downloadedExePath, ct);

    public void ExitForRestart()
    {
        // 优先让更新助手在旧进程退出后接管；先刷新偏好并正常退出。
        _updates.ExitForRestart();
    }

    public IReadOnlyList<BackendInfo> DetectBackends()
    {
        bool claudeAcp = HasClaudeAcpAdapter();
        bool codexAcp = IsOnPath("codex-acp");
        return
        [
            new(AgentEventParser.BackendDemo, "Demo 离线脚本", "内置", "demo", "流式演示完整工作流，无需配置模型", true, "内置 v1", true),
            new(AgentEventParser.BackendOpenCode, "OpenCode", "ACP Agent", "opencode", "opencode acp，ACP 协议直连：流式文本 / 工具调用 / 子 Agent", IsOnPath("opencode"), VersionNote("opencode")),
            new(AgentEventParser.BackendClaude, "Claude Code", claudeAcp ? "ACP Agent" : "本地 CLI", "claude", claudeAcp ? "claude-agent-acp，ACP 协议适配器" : "claude -p --output-format stream-json，--resume 续聊", IsOnPath("claude"), VersionNote("claude")),
            new(AgentEventParser.BackendCodex, "Codex", codexAcp ? "ACP Agent" : "本地 CLI", "codex", codexAcp ? "codex-acp，ACP 协议适配器" : "codex exec --json，子 Agent 与命令执行", IsOnPath("codex"), VersionNote("codex")),
        ];
    }

    internal static bool HasClaudeAcpAdapter() => IsOnPath("claude-agent-acp") || IsOnPath("claude-code-acp");

    static string VersionNote(string cmd) => "本机 CLI，" + cmd;

    static bool IsOnPath(string baseName)
    {
        string path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        string[] exts = OperatingSystem.IsWindows() ? [".exe", ".cmd", ".bat", ".ps1"] : [""];
        foreach (var raw in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string dir = raw.Trim().Trim('"');
            if (dir.Length == 0) continue;
            foreach (var ext in exts)
            {
                try
                {
                    if (File.Exists(Path.Combine(dir, baseName + ext))) return true;
                }
                catch
                {
                }
            }
        }
        return false;
    }

    static string PowerShellPath()
    {
        string candidate = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        return File.Exists(candidate) ? candidate : "powershell.exe";
    }

    static string PsPrelude =>
        "$ErrorActionPreference='Continue'; " +
        "[Console]::OutputEncoding=[System.Text.UTF8Encoding]::new($false); " +
        "$OutputEncoding=[System.Text.UTF8Encoding]::new($false); " +
        "try { [Console]::ErrorEncoding=[System.Text.UTF8Encoding]::new($false) } catch {} ; ";

    static string PsQuote(string s) => "'" + (s ?? string.Empty).Replace("'", "''") + "'";

    static ProcessStartInfo PsStart(string script, string cwd)
    {
        var psi = new ProcessStartInfo
        {
            FileName = PowerShellPath(),
            WorkingDirectory = Directory.Exists(cwd) ? cwd : Environment.CurrentDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        psi.ArgumentList.Add("-NoLogo");
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add(script);
        psi.Environment["NO_COLOR"] = "1";
        return psi;
    }

    static bool UseAcp(string backendId)
    {
        if (string.Equals(Environment.GetEnvironmentVariable("AWADOCK_LEGACY_CLI"), "1", StringComparison.Ordinal)) return false;
        return backendId switch
        {
            AgentEventParser.BackendOpenCode => true,
            AgentEventParser.BackendClaude => HasClaudeAcpAdapter(),
            AgentEventParser.BackendCodex => IsOnPath("codex-acp"),
            _ => false,
        };
    }

    async Task RunAcpTurnAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct)
    {
        string cwd = Directory.Exists(request.Workspace) ? Path.GetFullPath(request.Workspace) : Environment.CurrentDirectory;
        await using var client = AcpProcessClient.Start(request.BackendId, cwd, onEvent, request.PermissionHandler);
        var info = await client.InitializeAsync(ct).ConfigureAwait(false);
        var setup = await client.OpenSessionAsync(info, request.ExternalSessionId, ct).ConfigureAwait(false);
        client.AttachSession(setup.SessionId);
        string model = setup.ModelDisplay;
        if (model.Length == 0 && string.IsNullOrWhiteSpace(request.ExternalSessionId))
            model = info.DisplayName + (info.AgentVersion.Length > 0 ? " " + info.AgentVersion : string.Empty);
        onEvent(new AgentEvent(AgentEventKind.SessionInit, ExternalSessionId: setup.SessionId, Model: model, ConfigOptions: setup.ConfigOptions));
        var outcome = await client.PromptAsync(setup.SessionId, request.Prompt, ct).ConfigureAwait(false);
        // OpenCode 的子 Agent 可能在 prompt 响应之后继续输出并回流结果：等它们安静下来再结束本轮。
        await client.WaitForQuiescenceAsync(ct).ConfigureAwait(false);
        onEvent(new AgentEvent(AgentEventKind.Done,
            Text: outcome.IsError ? "Agent 拒绝继续（" + outcome.StopReason + "）" : string.Empty,
            IsError: outcome.IsError));
    }

    /// <summary>
    /// 切换已有 ACP 会话的配置项：短暂拉起同一后端进程并恢复会话，发送 session/set_config_option，
    /// 返回 Agent 下发的完整 configOptions 后立即关闭进程。
    /// </summary>
    public async Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            return new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "会话尚未建立，请先发送一条消息");
        if (!UseAcp(backendId))
            return new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "当前后端不支持 ACP 会话配置");
        string cwd = Directory.Exists(workspace) ? Path.GetFullPath(workspace) : Environment.CurrentDirectory;
        try
        {
            await using var client = AcpProcessClient.Start(backendId, cwd, _ => { });
            var info = await client.InitializeAsync(ct).ConfigureAwait(false);
            var setup = await client.ResumeSessionAsync(info, sessionId, ct).ConfigureAwait(false);
            if (setup is null)
                return new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "无法恢复会话，请重新发送一条消息后再试");
            var result = await client.SetConfigOptionAsync(setup.SessionId, configId, value, ct).ConfigureAwait(false);
            if (result.Ok && result.ConfigOptions.Count == 0 && setup.ConfigOptions.Count > 0)
            {
                // 某些 Agent 不在 set_config_option 结果里回传配置列表：本地按恢复时的列表补齐当前值。
                var patched = new List<AcpConfigOption>(setup.ConfigOptions.Count);
                foreach (var opt in setup.ConfigOptions)
                {
                    patched.Add(string.Equals(opt.Id, configId, StringComparison.Ordinal) ? opt with { CurrentValue = value } : opt);
                }
                return new AcpConfigChangeResult(true, patched, string.Empty);
            }
            return result;
        }
        catch (OperationCanceledException)
        {
            return new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "已取消切换配置");
        }
        catch (Exception ex)
        {
            return new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "切换配置失败：" + ex.Message);
        }
    }

    public async Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct)
    {
        if (UseAcp(request.BackendId))
        {
            await RunAcpTurnAsync(request, onEvent, ct).ConfigureAwait(false);
            return;
        }
        string cwd = Directory.Exists(request.Workspace) ? request.Workspace : Environment.CurrentDirectory;
        string? ext = string.IsNullOrWhiteSpace(request.ExternalSessionId) ? null : request.ExternalSessionId;
        ProcessStartInfo psi;

        if (OperatingSystem.IsWindows())
        {
            string call = request.BackendId switch
            {
                AgentEventParser.BackendOpenCode =>
                    "$a=@('run','--format','json','--auto'); if ($env:AWADOCK_SESSION) { $a+=@('--session',$env:AWADOCK_SESSION) }; $a += $env:AWADOCK_PROMPT; & opencode @a; exit $LASTEXITCODE",
                AgentEventParser.BackendClaude =>
                    "$a=@('-p','--output-format','stream-json','--verbose','--permission-mode','bypassPermissions'); if ($env:AWADOCK_SESSION) { $a+=@('--resume',$env:AWADOCK_SESSION) }; $a += $env:AWADOCK_PROMPT; & claude @a; exit $LASTEXITCODE",
                AgentEventParser.BackendCodex =>
                    "$a=@('exec','--json','--skip-git-repo-check'); $a += $env:AWADOCK_PROMPT; & codex @a; exit $LASTEXITCODE",
                _ => throw new InvalidOperationException("未知后端：" + request.BackendId),
            };
            psi = PsStart(PsPrelude + call, cwd);
            psi.Environment["AWADOCK_PROMPT"] = request.Prompt;
            if (ext is not null) psi.Environment["AWADOCK_SESSION"] = ext;
        }
        else
        {
            psi = new ProcessStartInfo
            {
                FileName = request.BackendId,
                WorkingDirectory = cwd,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
            };
            psi.Environment["NO_COLOR"] = "1";
            switch (request.BackendId)
            {
                case AgentEventParser.BackendOpenCode:
                    psi.ArgumentList.Add("run"); psi.ArgumentList.Add("--format"); psi.ArgumentList.Add("json"); psi.ArgumentList.Add("--auto");
                    if (ext is not null) { psi.ArgumentList.Add("--session"); psi.ArgumentList.Add(ext); }
                    psi.ArgumentList.Add(request.Prompt);
                    break;
                case AgentEventParser.BackendClaude:
                    psi.ArgumentList.Add("-p"); psi.ArgumentList.Add("--output-format"); psi.ArgumentList.Add("stream-json"); psi.ArgumentList.Add("--verbose"); psi.ArgumentList.Add("--permission-mode"); psi.ArgumentList.Add("bypassPermissions");
                    if (ext is not null) { psi.ArgumentList.Add("--resume"); psi.ArgumentList.Add(ext); }
                    psi.ArgumentList.Add(request.Prompt);
                    break;
                case AgentEventParser.BackendCodex:
                    psi.ArgumentList.Add("exec"); psi.ArgumentList.Add("--json"); psi.ArgumentList.Add("--skip-git-repo-check"); psi.ArgumentList.Add(request.Prompt);
                    break;
                default:
                    throw new InvalidOperationException("未知后端：" + request.BackendId);
            }
        }

        bool terminalError = false;
        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        if (!process.Start()) throw new InvalidOperationException("无法启动 " + request.BackendId);

        using var reg = ct.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        });

        var stderrTask = process.StandardError.ReadToEndAsync();
        try
        {
            while (true)
            {
                string? line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
                if (line is null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;
                foreach (var ev in AgentEventParser.ParseLine(request.BackendId, line))
                {
                    if (ev.Kind == AgentEventKind.Error || (ev.Kind == AgentEventKind.Done && ev.IsError)) terminalError = true;
                    onEvent(ev);
                }
            }
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            throw;
        }

        string stderr = string.Empty;
        try { stderr = (await stderrTask.ConfigureAwait(false)).Trim(); } catch { }
        ct.ThrowIfCancellationRequested();
        if (process.ExitCode != 0 && !terminalError)
        {
            string msg = stderr.Length > 0 ? stderr : $"{request.BackendId} 退出码 {process.ExitCode}";
            throw new InvalidOperationException(msg);
        }
    }

    public async Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct)
    {
        string workDir = Directory.Exists(cwd) ? cwd : Environment.CurrentDirectory;
        ProcessStartInfo psi;
        if (OperatingSystem.IsWindows())
        {
            string script = PsPrelude + "Invoke-Expression $env:AWADOCK_CMD; exit $LASTEXITCODE";
            psi = PsStart(script, workDir);
            psi.Environment["AWADOCK_CMD"] = command;
        }
        else
        {
            psi = new ProcessStartInfo
            {
                FileName = "/bin/bash",
                WorkingDirectory = workDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
            };
            psi.ArgumentList.Add("-lc");
            psi.ArgumentList.Add(command);
        }

        using var process = new Process { StartInfo = psi };
        if (!process.Start()) throw new InvalidOperationException("无法启动命令解释器");
        using var reg = ct.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        });

        var stderrTask = process.StandardError.ReadToEndAsync();
        var lines = new List<string>();
        object gate = new();
        while (true)
        {
            string? line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
            if (line is null) break;
            lock (gate) lines.Add(line);
            onLine?.Invoke(line);
        }
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        string err = string.Empty;
        try { err = await stderrTask.ConfigureAwait(false); } catch { }
        if (!string.IsNullOrWhiteSpace(err))
        {
            foreach (var line in err.Replace("\r\n", "\n").Split('\n'))
            {
                if (line.Trim().Length == 0) continue;
                lines.Add(line);
                onLine?.Invoke(line);
            }
        }
        return string.Join("\n", lines);
    }

    public Task OpenUrlAsync(string url)
    {
        try
        {
            // 仅允许 http/https，拒绝 file:、可执行文件路径或其它危险协议交给 ShellExecute。
            if (!Uri.TryCreate((url ?? string.Empty).Trim(), UriKind.Absolute, out var uri)) return Task.CompletedTask;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return Task.CompletedTask;
            Process.Start(new ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true });
        }
        catch { }
        return Task.CompletedTask;
    }

    PlatformServices? _platform;

    public void AttachPlatform(PlatformServices platform) => _platform = platform;

    // ---------------------------------------------------------------- 工作区文件

    public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) =>
        Task.Run<IReadOnlyList<WorkspaceFileEntry>>(() => ListWorkspaceFilesCore(workspace, ct), ct);

    public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) =>
        Task.Run(() => ReadWorkspaceFileCore(workspace, relativePath, ct), ct);

    static IReadOnlyList<WorkspaceFileEntry> ListWorkspaceFilesCore(string workspace, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(workspace)) return Array.Empty<WorkspaceFileEntry>();
        string root;
        try
        {
            root = Path.GetFullPath(workspace);
        }
        catch
        {
            return Array.Empty<WorkspaceFileEntry>();
        }
        if (!Directory.Exists(root)) return Array.Empty<WorkspaceFileEntry>();

        var files = new List<WorkspaceFileEntry>();
        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((root, 0));
        while (stack.Count > 0 && files.Count < WorkspaceFiles.MaxFiles)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, depth) = stack.Pop();
            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(dir);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or DirectoryNotFoundException or IOException or PathTooLongException or System.Security.SecurityException)
            {
                continue;
            }
            try
            {
                foreach (string path in entries)
                {
                    if (files.Count >= WorkspaceFiles.MaxFiles) break;
                    ct.ThrowIfCancellationRequested();
                    string name = Path.GetFileName(path);
                    if (name.Length == 0) continue;
                    FileAttributes attrs;
                    try
                    {
                        attrs = File.GetAttributes(path);
                    }
                    catch
                    {
                        continue;
                    }
                    if ((attrs & FileAttributes.Directory) != 0)
                    {
                        if (WorkspaceFiles.IsIgnoredDirectory(name)) continue;
                        if ((attrs & FileAttributes.ReparsePoint) != 0) continue;
                        if (depth >= WorkspaceFiles.MaxDepth) continue;
                        stack.Push((path, depth + 1));
                        continue;
                    }
                    // 符号链接可能指向工作区外部，直接跳过。
                    if ((attrs & FileAttributes.ReparsePoint) != 0) continue;
                    long size = 0;
                    try
                    {
                        size = new FileInfo(path).Length;
                    }
                    catch
                    {
                    }
                    string rel = Path.GetRelativePath(root, path).Replace('\\', '/');
                    files.Add(new WorkspaceFileEntry(rel, name, false, size, WorkspaceFiles.LanguageFor(rel)));
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or DirectoryNotFoundException or IOException or PathTooLongException or System.Security.SecurityException)
            {
            }
        }
        files.Sort((a, b) =>
        {
            int c = string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : string.CompareOrdinal(a.RelativePath, b.RelativePath);
        });
        return files;
    }

    static WorkspaceFileContent ReadWorkspaceFileCore(string workspace, string relativePath, CancellationToken ct)
    {
        string display = WorkspaceFiles.ToDisplayPath(relativePath);
        string language = WorkspaceFiles.LanguageFor(display);
        string? full = WorkspaceFiles.NormalizeWorkspacePath(workspace, relativePath);
        if (full is null)
            return new WorkspaceFileContent(display, string.Empty, language, 0, false, false, "无效的文件路径");
        try
        {
            if (!File.Exists(full))
            {
                string msg = Directory.Exists(full) ? "这是一个文件夹，无法预览" : "文件不存在或已被移除";
                return new WorkspaceFileContent(display, string.Empty, language, 0, false, false, msg);
            }
            var info = new FileInfo(full);
            long size = info.Length;
            bool truncated = size > WorkspaceFiles.MaxPreviewBytes;
            int want = (int)Math.Min(size, WorkspaceFiles.MaxPreviewBytes);
            byte[] buffer = new byte[want];
            int total = 0;
            using (var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan))
            {
                while (total < buffer.Length)
                {
                    ct.ThrowIfCancellationRequested();
                    int n = fs.Read(buffer, total, buffer.Length - total);
                    if (n <= 0) break;
                    total += n;
                }
            }
            if (total != buffer.Length) Array.Resize(ref buffer, total);
            return WorkspaceFiles.CreateContent(display, buffer, truncated, Math.Max(size, total));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new WorkspaceFileContent(display, string.Empty, language, 0, false, false, ex.Message);
        }
    }

    public async Task<string?> PickFolderAsync()
    {
        try
        {
            if (_platform is null) return null;
            var result = await _platform.Files.PickFolderAsync(new FilePickerOptions { Title = "选择 AwaDock 工作区文件夹" });
            if (result.IsOk && result.Value is { } folder && !string.IsNullOrWhiteSpace(folder.Path)) return folder.Path;
            return null;
        }
        catch
        {
            return null;
        }
    }
}
