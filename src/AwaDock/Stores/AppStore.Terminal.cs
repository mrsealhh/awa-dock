using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>
/// 交互式持久终端会话状态机：独立于一次性 <see cref="RunCommand"/> 兼容路径；
/// 维护输出行缓冲 / 连接状态 / 当前目录 / 输入 / 历史 / busy，并在退出、工作区切换与 Dispose 时释放进程树。
/// 未实现 <see cref="IInteractiveTerminalHost"/> 的宿主自动回退到一次性命令执行。
/// </summary>
public sealed partial class AppStore
{
    public const int MaxInteractiveTerminalLines = 1500;
    public const int MaxTerminalHistory = 100;

    public State<IReadOnlyList<TermLine>> InteractiveTerminal { get; } = new(Array.Empty<TermLine>());
    public State<TerminalConnectionState> TerminalState { get; } = new(TerminalConnectionState.Disconnected);
    public State<string> TerminalCwd { get; } = new(string.Empty);
    public State<string> TerminalInput { get; } = new(string.Empty);
    public State<IReadOnlyList<string>> TerminalHistory { get; } = new(Array.Empty<string>());
    public State<bool> TerminalSessionBusy { get; } = new(false);
    public State<int> TerminalFocusRequest { get; } = new(0);

    IInteractiveTerminalSession? _terminalSession;
    Task<bool>? _terminalStartTask;
    int _terminalGeneration;
    int _interactiveLineSeq;
    int _historyCursor = -1;
    bool _terminalWanted;
    bool _terminalClosing;

    /// <summary>当前宿主是否支持持久交互式终端（桌面端与演示宿主均实现，旧 Fake 宿主可不实现）。</summary>
    public bool SupportsInteractiveTerminal => _host is IInteractiveTerminalHost;

    /// <summary>终端面板展示的行：优先交互式会话输出，否则回退到一次性 RunCommand 的兼容输出。</summary>
    public IReadOnlyList<TermLine> VisibleTerminalLines()
    {
        var interactive = InteractiveTerminal.Value;
        return interactive.Count > 0 ? interactive : Terminal.Value;
    }

    // ---------------------------------------------------------------- input / history

    public void SetTerminalInput(string? value)
    {
        TerminalInput.Value = value ?? string.Empty;
        _historyCursor = -1;
    }

    /// <summary>上翻历史命令（写入 TerminalInput，不重置历史游标）。</summary>
    public bool HistoryPrevious()
    {
        var history = TerminalHistory.Value;
        if (history.Count == 0) return false;
        if (_historyCursor < 0) _historyCursor = history.Count - 1;
        else if (_historyCursor > 0) _historyCursor--;
        TerminalInput.Value = history[_historyCursor];
        return true;
    }

    /// <summary>下翻历史命令；越过末尾后回到空输入。</summary>
    public bool HistoryNext()
    {
        var history = TerminalHistory.Value;
        if (history.Count == 0 || _historyCursor < 0) return false;
        _historyCursor++;
        if (_historyCursor >= history.Count)
        {
            _historyCursor = -1;
            TerminalInput.Value = string.Empty;
            return true;
        }
        TerminalInput.Value = history[_historyCursor];
        return true;
    }

    void AddTerminalHistory(string command)
    {
        _historyCursor = -1;
        TerminalHistory.Update(list =>
        {
            var next = new List<string>(list.Count + 1);
            next.AddRange(list);
            if (next.Count > 0 && string.Equals(next[^1], command, StringComparison.Ordinal))
                return next;
            next.Add(command);
            if (next.Count > MaxTerminalHistory) next.RemoveRange(0, next.Count - MaxTerminalHistory);
            return next;
        });
    }

    // ---------------------------------------------------------------- output buffer

    void AppendInteractiveLine(string kind, string text)
    {
        if (_disposed) return;
        int index = Interlocked.Increment(ref _interactiveLineSeq);
        InteractiveTerminal.Update(list =>
        {
            var next = new List<TermLine>(list.Count + 1);
            next.AddRange(list);
            next.Add(new TermLine(index, kind, text ?? string.Empty));
            if (next.Count > MaxInteractiveTerminalLines)
                next.RemoveRange(0, next.Count - MaxInteractiveTerminalLines);
            return next;
        });
    }

    void AppendInteractiveOutput(string kind, string? raw)
    {
        if (raw is null) return;
        if (raw.IndexOf('\n') < 0 && raw.IndexOf('\r') < 0)
        {
            AppendInteractiveLine(kind, TerminalText.SanitizeLine(raw));
            return;
        }
        string normalized = raw.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] parts = normalized.Split('\n');
        int count = parts.Length;
        if (count > 0 && parts[count - 1].Length == 0) count--;
        for (int i = 0; i < count; i++)
            AppendInteractiveLine(kind, TerminalText.SanitizeLine(parts[i]));
    }

    public void ClearInteractiveTerminal()
    {
        InteractiveTerminal.Value = Array.Empty<TermLine>();
    }

    public void ClearTerminalOutput()
    {
        Terminal.Value = Array.Empty<TermLine>();
        InteractiveTerminal.Value = Array.Empty<TermLine>();
    }

    // ---------------------------------------------------------------- session lifecycle

    /// <summary>确保交互式会话存在；宿主不支持时返回 false（调用方回退一次性命令），不启动真实进程的宿主为演示模拟。</summary>
    public async Task<bool> EnsureInteractiveTerminalAsync()
    {
        if (_disposed) return false;
        if (_terminalSession is { IsRunning: true }) return true;
        if (_host is not IInteractiveTerminalHost host)
        {
            TerminalState.Value = TerminalConnectionState.Unsupported;
            return false;
        }

        Task<bool>? pending = null;
        Task<bool>? start = null;
        lock (_termLock)
        {
            if (_terminalSession is { IsRunning: true }) return true;
            if (_terminalStartTask is { IsCompleted: false })
            {
                pending = _terminalStartTask;
            }
            else
            {
                start = StartInteractiveTerminalCoreAsync(host);
                _terminalStartTask = start;
            }
        }
        if (pending is not null) return await pending.ConfigureAwait(false);
        try
        {
            return await start!.ConfigureAwait(false);
        }
        finally
        {
            lock (_termLock)
            {
                if (ReferenceEquals(_terminalStartTask, start)) _terminalStartTask = null;
            }
        }
    }

    async Task<bool> StartInteractiveTerminalCoreAsync(IInteractiveTerminalHost host)
    {
        string workspace = Workspace.Value ?? string.Empty;
        string startDir = !string.IsNullOrWhiteSpace(TerminalCwd.Value) ? TerminalCwd.Value : workspace;
        int gen;
        lock (_termLock)
        {
            _terminalClosing = false;
            gen = ++_terminalGeneration;
        }
        TerminalState.Value = TerminalConnectionState.Starting;
        TerminalSessionBusy.Value = false;
        var callbacks = new InteractiveTerminalCallbacks(
            line => OnTerminalOutput(gen, "out", line),
            line => OnTerminalOutput(gen, "err", line),
            code => OnTerminalExit(gen, code),
            dir => OnTerminalDirectoryChanged(gen, dir),
            () => OnTerminalReady(gen));

        IInteractiveTerminalSession? session = null;
        try
        {
            session = await host.StartTerminalAsync(startDir, callbacks, CancellationToken.None).ConfigureAwait(false);
            bool stale;
            lock (_termLock)
            {
                stale = _disposed || _terminalClosing || gen != _terminalGeneration;
                if (!stale)
                {
                    _terminalSession = session;
                    _terminalWanted = true;
                }
            }
            if (stale)
            {
                try { session.Dispose(); } catch { }
                return false;
            }
            string dir = session.CurrentDirectory;
            if (!string.IsNullOrWhiteSpace(dir)) TerminalCwd.Value = dir;
            TerminalState.Value = TerminalConnectionState.Ready;
            TerminalSessionBusy.Value = false;
            AppendInteractiveLine("sys", FormatT("terminal.connected", TerminalCwd.Value));
            return true;
        }
        catch (Exception ex)
        {
            try { session?.Dispose(); } catch { }
            if (!_disposed && gen == _terminalGeneration)
            {
                TerminalState.Value = TerminalConnectionState.Exited;
                TerminalSessionBusy.Value = false;
                AppendInteractiveLine("err", FormatT("terminal.err.start",
                    string.IsNullOrWhiteSpace(ex.Message) ? T("terminal.err.unknown") : ex.Message));
            }
            return false;
        }
    }

    void OnTerminalOutput(int gen, string kind, string line)
    {
        if (_disposed || _terminalClosing) return;
        lock (_termLock)
        {
            if (gen != _terminalGeneration) return;
        }
        AppendInteractiveOutput(kind, line);
    }

    void OnTerminalDirectoryChanged(int gen, string directory)
    {
        if (_disposed || _terminalClosing || string.IsNullOrWhiteSpace(directory)) return;
        lock (_termLock)
        {
            if (gen != _terminalGeneration) return;
        }
        TerminalCwd.Value = directory;
    }

    void OnTerminalReady(int gen)
    {
        if (_disposed || _terminalClosing) return;
        IInteractiveTerminalSession? session;
        lock (_termLock)
        {
            if (gen != _terminalGeneration) return;
            session = _terminalSession;
        }
        if (session is not null && session.IsRunning && !string.IsNullOrWhiteSpace(session.CurrentDirectory))
            TerminalCwd.Value = session.CurrentDirectory;
        TerminalSessionBusy.Value = false;
        if (TerminalState.Value is TerminalConnectionState.Busy or TerminalConnectionState.Starting)
            TerminalState.Value = TerminalConnectionState.Ready;
    }

    void OnTerminalExit(int gen, int? exitCode)
    {
        IInteractiveTerminalSession? old;
        lock (_termLock)
        {
            if (_disposed || _terminalClosing || gen != _terminalGeneration) return;
            old = _terminalSession;
            _terminalSession = null;
            // 使旧会话后续回调（含 Dispose 触发的重复退出）失效。
            _terminalGeneration++;
        }
        if (old is not null)
        {
            try { old.Dispose(); } catch { }
        }
        TerminalSessionBusy.Value = false;
        TerminalState.Value = TerminalConnectionState.Exited;
        string codeText = exitCode?.ToString(CultureInfo.InvariantCulture) ?? "?";
        bool restart = _terminalWanted && !_disposed && !_terminalClosing;
        AppendInteractiveLine("sys", restart ? FormatT("terminal.restarting", codeText) : FormatT("terminal.exited", codeText));
        if (restart) _ = AutoRestartTerminalAsync();
    }

    async Task AutoRestartTerminalAsync()
    {
        await Task.Delay(150).ConfigureAwait(false);
        if (_disposed || _terminalClosing || !_terminalWanted) return;
        lock (_termLock)
        {
            if (_terminalSession is { IsRunning: true }) return;
            if (_terminalStartTask is { IsCompleted: false }) return;
        }
        await EnsureInteractiveTerminalAsync().ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- send / interrupt

    /// <summary>UI 回车 / 发送按钮入口：读取 TerminalInput 并异步发送，不阻塞 UI 线程。</summary>
    public void SubmitTerminalInput()
    {
        string cmd = (TerminalInput.Value ?? string.Empty).Trim();
        if (cmd.Length == 0) return;
        BottomOpen.Value = true;
        _ = SendTerminalInputAsync();
    }

    /// <summary>
    /// 发送一行命令到持久会话：自动确保会话已启动；宿主不支持交互式终端时回退到一次性 <see cref="RunCommand"/>。
    /// 成功写入返回 true（命令完成由会话 OnReady 回调标记就绪）。
    /// </summary>
    public async Task<bool> SendTerminalInputAsync(string? command = null)
    {
        if (_disposed) return false;
        string cmd = (command ?? TerminalInput.Value ?? string.Empty).Trim();
        if (cmd.Length == 0) return false;
        BottomOpen.Value = true;

        bool started = await EnsureInteractiveTerminalAsync().ConfigureAwait(false);
        if (!started)
        {
            if (_host is not IInteractiveTerminalHost)
            {
                if (command is null) TerminalInput.Value = string.Empty;
                RunCommand(cmd);
            }
            return false;
        }

        IInteractiveTerminalSession? session;
        lock (_termLock) session = _terminalSession;
        if (session is null || !session.IsRunning) return false;

        if (command is null) TerminalInput.Value = string.Empty;
        AddTerminalHistory(cmd);
        AppendInteractiveLine("cmd", cmd);
        TerminalSessionBusy.Value = true;
        TerminalState.Value = TerminalConnectionState.Busy;
        try
        {
            await session.WriteLineAsync(cmd, CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            AppendInteractiveLine("err", string.IsNullOrWhiteSpace(ex.Message) ? T("terminal.err.unknown") : ex.Message);
            TerminalSessionBusy.Value = false;
            if (TerminalState.Value == TerminalConnectionState.Busy)
                TerminalState.Value = TerminalConnectionState.Ready;
            return false;
        }
    }

    public void InterruptTerminal()
    {
        _ = InterruptTerminalAsync();
    }

    /// <summary>中断当前命令（Ctrl+C / 停止按钮）：向会话发送中断；桌面端终止进程树后由 Store 自动重启会话。</summary>
    public async Task InterruptTerminalAsync()
    {
        IInteractiveTerminalSession? session;
        lock (_termLock) session = _terminalSession;
        if (session is null || !session.IsRunning) return;
        AppendInteractiveLine("sys", T("terminal.interruptSent"));
        try
        {
            await session.InterruptAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppendInteractiveLine("err", string.IsNullOrWhiteSpace(ex.Message) ? T("terminal.err.unknown") : ex.Message);
        }
        lock (_termLock)
        {
            if (!ReferenceEquals(_terminalSession, session)) return;
        }
        if (session.IsRunning && TerminalSessionBusy.Value)
        {
            TerminalSessionBusy.Value = false;
            if (TerminalState.Value == TerminalConnectionState.Busy)
                TerminalState.Value = TerminalConnectionState.Ready;
        }
    }

    /// <summary>Ctrl+` 快捷键：展开底部终端、切到终端页并请求 UI 聚焦输入行。</summary>
    public void FocusTerminal()
    {
        BottomOpen.Value = true;
        TerminalTab.Value = TerminalTabTerminal;
        TerminalFocusRequest.Value++;
        _ = EnsureInteractiveTerminalAsync();
    }

    // ---------------------------------------------------------------- workspace switch / dispose

    /// <summary>工作区切换时终止旧会话进程树并重置终端状态；下一次输入在新工作区重新启动。</summary>
    public void ResetTerminalForWorkspace(string? workspace)
    {
        StopTerminalSessionInternal(clearOutput: true);
        Terminal.Value = Array.Empty<TermLine>();
        TerminalCwd.Value = workspace ?? string.Empty;
        TerminalInput.Value = string.Empty;
        _historyCursor = -1;
        TerminalState.Value = TerminalConnectionState.Disconnected;
    }

    /// <summary>释放终端会话（Dispose 时调用），确保进程树被终止且不再回调 Store。</summary>
    public void DisposeTerminalSession()
    {
        IInteractiveTerminalSession? old;
        lock (_termLock)
        {
            _terminalClosing = true;
            _terminalWanted = false;
            _terminalGeneration++;
            old = _terminalSession;
            _terminalSession = null;
            _terminalStartTask = null;
        }
        if (old is not null)
        {
            try { old.Dispose(); } catch { }
        }
        TerminalSessionBusy.Value = false;
        TerminalState.Value = TerminalConnectionState.Disconnected;
    }

    void StopTerminalSessionInternal(bool clearOutput)
    {
        IInteractiveTerminalSession? old;
        lock (_termLock)
        {
            _terminalWanted = false;
            _terminalClosing = true;
            _terminalGeneration++;
            old = _terminalSession;
            _terminalSession = null;
            _terminalStartTask = null;
        }
        if (old is not null)
        {
            try { old.Dispose(); } catch { }
        }
        lock (_termLock)
        {
            // 保留最终 Dispose 设置的永久关闭状态；此处仅屏蔽当前旧会话回调。
            if (!_disposed) _terminalClosing = false;
        }
        TerminalSessionBusy.Value = false;
        if (clearOutput) InteractiveTerminal.Value = Array.Empty<TermLine>();
    }
}
