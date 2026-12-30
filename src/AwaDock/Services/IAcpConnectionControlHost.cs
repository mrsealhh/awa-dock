using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;

namespace AwaDock.Services;

/// <summary>显式重连 ACP 会话连接的结果；Message 用于展示原因，不包含凭据或提示词。</summary>
public sealed record AcpConnectionReconnectResult(
    bool Ok,
    bool ResumedExistingSession,
    IReadOnlyList<AcpConfigOption> ConfigOptions,
    string Message)
{
    public static AcpConnectionReconnectResult Success(
        bool resumedExistingSession,
        IReadOnlyList<AcpConfigOption>? configOptions = null,
        string message = "") =>
        new(true, resumedExistingSession, configOptions ?? Array.Empty<AcpConfigOption>(), message);

    public static AcpConnectionReconnectResult Fail(string message) =>
        new(false, false, Array.Empty<AcpConfigOption>(), message ?? string.Empty);
}

/// <summary>
/// 可选宿主能力：显式检查、重连与断开 ACP 会话连接。
/// 桌面端实现连接复用后可在不发送新提示词的情况下验证 session/resume；
/// 未实现该接口的宿主由 Store 降级为“下一次发送时自动恢复并重连”。
/// </summary>
public interface IAcpConnectionControlHost
{
    /// <summary>丢弃当前连接并重新 initialize / 恢复已有会话；externalSessionId 为空时仅重置本地连接状态。</summary>
    Task<AcpConnectionReconnectResult> ReconnectAcpSessionAsync(
        string backendId,
        string workspace,
        string? externalSessionId,
        CancellationToken ct);

    /// <summary>当前宿主是否持有该会话仍在运行的 ACP 连接；只读检查，不启动新进程。</summary>
    Task<bool> IsAcpSessionConnectedAsync(
        string backendId,
        string workspace,
        string? externalSessionId);

    /// <summary>主动关闭并清理该会话的连接（幂等，不删除外部会话）。</summary>
    Task DisconnectAcpSessionAsync(
        string backendId,
        string workspace,
        string? externalSessionId,
        CancellationToken ct);

    /// <summary>
    /// 立即释放当前空闲的连接缓存并返回关闭的连接数（活跃 / 运行中的连接保持不动）。
    /// 默认实现返回 0，兼容旧宿主与测试 Fake。
    /// </summary>
    int TrimAcpConnections() => 0;
}
