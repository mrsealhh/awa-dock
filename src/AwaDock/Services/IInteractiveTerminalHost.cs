using System;
using System.Threading;
using System.Threading.Tasks;

namespace AwaDock.Services;

/// <summary>交互式终端会话回调：输出 / 错误逐行回流、当前目录变化、每条命令执行完成（就绪）与进程退出。</summary>
public sealed record InteractiveTerminalCallbacks(
    Action<string> OnOutput,
    Action<string> OnError,
    Action<int?> OnExit,
    Action<string>? OnDirectoryChanged = null,
    Action? OnReady = null);

/// <summary>一次持久 Shell / PTY 会话：支持逐行写入、中断当前命令与释放进程树。</summary>
public interface IInteractiveTerminalSession : IDisposable
{
    bool IsRunning { get; }
    string CurrentDirectory { get; }
    Task WriteLineAsync(string line, CancellationToken ct);
    Task InterruptAsync(CancellationToken ct);
}

/// <summary>
/// 可选宿主能力：启动持久交互式 Shell 会话。既有宿主 / 测试 Fake 无需实现该接口；
/// 未实现时 AppStore 自动回退到一次性 RunShellAsync 兼容路径。
/// </summary>
public interface IInteractiveTerminalHost
{
    Task<IInteractiveTerminalSession> StartTerminalAsync(string cwd, InteractiveTerminalCallbacks callbacks, CancellationToken ct);
}
