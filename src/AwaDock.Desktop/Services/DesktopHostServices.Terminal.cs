using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Services;

namespace AwaDock.Desktop.Services;

/// <summary>
/// 桌面端持久交互式终端：启动一个长期运行的 PowerShell 进程，逐行写入 stdin、持续读取 stdout / stderr，
/// 每条命令完成后打印带当前目录与退出码的私有标记行，用于同步提示符与就绪状态。
/// 中断 / 释放时终止整个进程树，避免遗留孤儿进程；进程退出后由 Store 自动重启。
/// </summary>
public sealed partial class DesktopHostServices : IInteractiveTerminalHost
{
    const string ReadyMarker = "__AWADOCK_READY__|";

    public async Task<IInteractiveTerminalSession> StartTerminalAsync(string cwd, InteractiveTerminalCallbacks callbacks, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string workDir = Directory.Exists(cwd) ? Path.GetFullPath(cwd) : Environment.CurrentDirectory;
        ProcessStartInfo psi;
        if (OperatingSystem.IsWindows())
        {
            psi = new ProcessStartInfo
            {
                FileName = PowerShellPath(),
                WorkingDirectory = workDir,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
            };
            psi.ArgumentList.Add("-NoLogo");
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add(BuildInteractiveScript());
            psi.Environment["NO_COLOR"] = "1";
        }
        else
        {
            psi = new ProcessStartInfo
            {
                FileName = "/bin/bash",
                WorkingDirectory = workDir,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
            };
            psi.ArgumentList.Add("--noprofile");
            psi.ArgumentList.Add("--norc");
            psi.ArgumentList.Add("-i");
            psi.Environment["TERM"] = "dumb";
            psi.Environment["NO_COLOR"] = "1";
        }

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException("无法启动交互式终端进程");
        }
        var session = new DesktopInteractiveTerminalSession(process, workDir, callbacks);
        await session.StartPumpsAsync().ConfigureAwait(false);
        return session;
    }

    static string BuildInteractiveScript()
    {
        // 仅使用 ASCII 标记前缀，避免与本地化输出 / ANSI 转义混淆。
        return
            "$ErrorActionPreference='Continue';" +
            "[Console]::OutputEncoding=[System.Text.UTF8Encoding]::new($false);" +
            "$OutputEncoding=[Console]::OutputEncoding;" +
            "try{[Console]::InputEncoding=[System.Text.UTF8Encoding]::new($false)}catch{};" +
            "while($true){" +
            "$line=[Console]::In.ReadLine();" +
            "if($null -eq $line){break};" +
            "$global:LASTEXITCODE=0;" +
            "try{if($line.Trim().Length -gt 0){Invoke-Expression $line 2>&1 | Out-String -Stream | ForEach-Object { [Console]::Out.WriteLine($_) }}}catch{[Console]::Error.WriteLine($_.Exception.Message)};" +
            "$code=0;if($null -ne $global:LASTEXITCODE){$code=$global:LASTEXITCODE};" +
            "[Console]::Out.WriteLine('" + ReadyMarker + "' + (Get-Location).Path + '|' + $code);" +
            "[Console]::Out.Flush()" +
            "}";
    }

    sealed class DesktopInteractiveTerminalSession : IInteractiveTerminalSession
    {
        readonly Process _process;
        readonly InteractiveTerminalCallbacks _callbacks;
        readonly StreamWriter _stdin;
        string _cwd;
        volatile bool _disposed;
        int _exitRaised;

        public DesktopInteractiveTerminalSession(Process process, string cwd, InteractiveTerminalCallbacks callbacks)
        {
            _process = process;
            _cwd = cwd;
            _callbacks = callbacks;
            _stdin = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false))
            {
                AutoFlush = true,
            };
        }

        public bool IsRunning
        {
            get
            {
                if (_disposed) return false;
                try { return !_process.HasExited; }
                catch { return false; }
            }
        }

        public string CurrentDirectory => Volatile.Read(ref _cwd);

        public Task StartPumpsAsync()
        {
            var stdout = Task.Run(PumpStdoutAsync);
            var stderr = Task.Run(PumpStderrAsync);
            _ = Task.Run(() => WaitForExitAsync(stdout, stderr));
            return Task.CompletedTask;
        }

        public async Task WriteLineAsync(string line, CancellationToken ct)
        {
            if (_disposed || !IsRunning) throw new InvalidOperationException("交互式终端会话已结束");
            string text = (line ?? string.Empty).Replace("\r", " ").Replace("\n", " ");
            ct.ThrowIfCancellationRequested();
            try
            {
                await _stdin.WriteLineAsync(text.AsMemory(), ct).ConfigureAwait(false);
                await _stdin.FlushAsync(ct).ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                throw new InvalidOperationException("交互式终端会话已结束");
            }
        }

        public Task InterruptAsync(CancellationToken ct)
        {
            // 被重定向 stdin 的子进程无法可靠投递 Ctrl+C：直接终止进程树，由 Store 显示退出码并自动重启会话。
            KillTree();
            return Task.CompletedTask;
        }

        async Task PumpStdoutAsync()
        {
            try
            {
                while (true)
                {
                    string? line = await _process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
                    if (line is null) break;
                    if (_disposed) return;
                    if (line.StartsWith(ReadyMarker, StringComparison.Ordinal))
                    {
                        HandleReadyMarker(line);
                        continue;
                    }
                    SafeInvoke(() => _callbacks.OnOutput(line));
                }
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        async Task PumpStderrAsync()
        {
            try
            {
                while (true)
                {
                    string? line = await _process.StandardError.ReadLineAsync().ConfigureAwait(false);
                    if (line is null) break;
                    if (_disposed) return;
                    SafeInvoke(() => _callbacks.OnError(line));
                }
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        void HandleReadyMarker(string line)
        {
            // 格式：__AWADOCK_READY__|<cwd>|<exitCode>
            string body = line[ReadyMarker.Length..];
            int lastSep = body.LastIndexOf('|');
            string cwd = lastSep >= 0 ? body[..lastSep] : body;
            if (cwd.Length > 0)
            {
                Volatile.Write(ref _cwd, cwd);
                SafeInvoke(() => _callbacks.OnDirectoryChanged?.Invoke(cwd));
            }
            SafeInvoke(() => _callbacks.OnReady?.Invoke());
        }

        async Task WaitForExitAsync(Task stdout, Task stderr)
        {
            int? exitCode = null;
            try
            {
                await _process.WaitForExitAsync().ConfigureAwait(false);
                try { exitCode = _process.ExitCode; } catch { }
            }
            catch
            {
            }
            try { await Task.WhenAll(stdout, stderr).ConfigureAwait(false); } catch { }
            if (_disposed) return;
            if (Interlocked.Exchange(ref _exitRaised, 1) == 0)
                SafeInvoke(() => _callbacks.OnExit(exitCode));
        }

        static void SafeInvoke(Action action)
        {
            try { action(); } catch { }
        }

        void KillTree()
        {
            try
            {
                if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            }
            catch
            {
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            KillTree();
            try { _stdin.Dispose(); } catch { }
            try { _process.Dispose(); } catch { }
        }
    }
}
