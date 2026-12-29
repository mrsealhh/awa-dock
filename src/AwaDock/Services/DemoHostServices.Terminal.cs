using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace AwaDock.Services;

/// <summary>演示 / 浏览器 / 无头测试宿主的离线交互式终端：不启动任何真实进程，模拟 cd / pwd / git status / echo / 退出等行为。</summary>
public sealed partial class DemoHostServices : IInteractiveTerminalHost
{
    public Task<IInteractiveTerminalSession> StartTerminalAsync(string cwd, InteractiveTerminalCallbacks callbacks, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string initial = string.IsNullOrWhiteSpace(cwd) ? DefaultWorkspace : cwd;
        return Task.FromResult<IInteractiveTerminalSession>(new DemoInteractiveTerminalSession(initial, callbacks));
    }

    sealed class DemoInteractiveTerminalSession : IInteractiveTerminalSession
    {
        readonly object _gate = new();
        readonly InteractiveTerminalCallbacks _callbacks;
        string _cwd;
        bool _disposed;

        public DemoInteractiveTerminalSession(string cwd, InteractiveTerminalCallbacks callbacks)
        {
            _cwd = cwd;
            _callbacks = callbacks;
        }

        public bool IsRunning
        {
            get { lock (_gate) return !_disposed; }
        }

        public string CurrentDirectory
        {
            get { lock (_gate) return _cwd; }
        }

        public Task WriteLineAsync(string line, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            string cmd = (line ?? string.Empty).Trim();
            if (cmd.Length == 0)
            {
                NotifyReady();
                return Task.CompletedTask;
            }

            if (TryChangeDirectory(cmd, out var cdError))
            {
                if (cdError.Length > 0) _callbacks.OnError(cdError);
                NotifyReady();
                return Task.CompletedTask;
            }

            if (string.Equals(cmd, "cls", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cmd, "clear", StringComparison.OrdinalIgnoreCase))
            {
                NotifyReady();
                return Task.CompletedTask;
            }

            if (string.Equals(cmd, "pwd", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cmd, "Get-Location", StringComparison.OrdinalIgnoreCase))
            {
                _callbacks.OnOutput(CurrentDirectory);
                NotifyReady();
                return Task.CompletedTask;
            }

            if (cmd.StartsWith("echo ", StringComparison.OrdinalIgnoreCase))
            {
                _callbacks.OnOutput(cmd[5..].Trim().Trim('"'));
                NotifyReady();
                return Task.CompletedTask;
            }

            if (cmd.StartsWith("exit", StringComparison.OrdinalIgnoreCase))
            {
                int code = 0;
                string[] parts = cmd.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 1 && int.TryParse(parts[1], out int parsed)) code = parsed;
                lock (_gate) _disposed = true;
                _callbacks.OnExit(code);
                return Task.CompletedTask;
            }

            if (cmd.StartsWith("git status", StringComparison.OrdinalIgnoreCase))
            {
                _callbacks.OnOutput("On branch feat/workbench");
                _callbacks.OnOutput("Changes not staged for commit:");
                _callbacks.OnOutput("  modified:   src/Auth/TokenGuard.cs");
                _callbacks.OnOutput("  modified:   src/Auth/TokenClient.cs");
                _callbacks.OnOutput("Untracked files:");
                _callbacks.OnOutput("  tests/Auth.Tests/TokenGuardConcurrencyTests.cs");
                NotifyReady();
                return Task.CompletedTask;
            }

            if (cmd.StartsWith("dotnet --version", StringComparison.OrdinalIgnoreCase))
            {
                _callbacks.OnOutput("10.0.402");
                NotifyReady();
                return Task.CompletedTask;
            }

            if (cmd.StartsWith("git log", StringComparison.OrdinalIgnoreCase))
            {
                _callbacks.OnOutput("ba00873 chore: sync v2.2.0 web assembly docs build");
                _callbacks.OnOutput("fb2eb99 chore: release v2.2.0 split-tree docking, multi-project hub, OMP-inspired polish");
                NotifyReady();
                return Task.CompletedTask;
            }

            _callbacks.OnOutput($"[AwaDock 演示终端] 已模拟执行：{cmd}");
            _callbacks.OnOutput("桌面端会启动持久 PowerShell 会话并实时回流输出；当前演示宿主不会运行真实命令。");
            NotifyReady();
            return Task.CompletedTask;
        }

        bool TryChangeDirectory(string cmd, out string error)
        {
            error = string.Empty;
            if (!cmd.StartsWith("cd", StringComparison.OrdinalIgnoreCase)) return false;
            bool boundary = cmd.Length == 2 || char.IsWhiteSpace(cmd[2]);
            if (!boundary) return false;
            string target = cmd.Length > 2 ? cmd[2..].Trim() : string.Empty;
            if (target.Length >= 2 && ((target[0] == '"' && target[^1] == '"') || (target[0] == '\'' && target[^1] == '\'')))
                target = target[1..^1];
            if (target.Length == 0)
            {
                error = "演示终端：缺少目标目录";
                return true;
            }
            try
            {
                string current = CurrentDirectory;
                string next = Path.IsPathRooted(target)
                    ? Path.GetFullPath(target)
                    : Path.GetFullPath(Path.Combine(current, target));
                if (next.Length == 0)
                {
                    error = "无效的目录：" + target;
                    return true;
                }
                lock (_gate) _cwd = next;
                _callbacks.OnDirectoryChanged?.Invoke(next);
            }
            catch (Exception ex)
            {
                error = "无法切换目录：" + ex.Message;
            }
            return true;
        }

        void NotifyReady() => _callbacks.OnReady?.Invoke();

        public Task InterruptAsync(CancellationToken ct)
        {
            // 离线模拟没有真实子进程；中断当前模拟命令后立即回到就绪状态。
            _callbacks.OnOutput("^C");
            NotifyReady();
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            bool wasRunning;
            lock (_gate)
            {
                wasRunning = !_disposed;
                _disposed = true;
            }
            if (wasRunning) _callbacks.OnExit(null);
        }
    }
}
