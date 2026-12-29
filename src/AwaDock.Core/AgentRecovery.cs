using System;

namespace AwaDock.Core;

/// <summary>Agent 回合失败 / 中断的归一化原因类别。</summary>
public enum AgentFailureKind
{
    Unknown,
    Cancelled,
    Connection,
    Timeout,
    Auth,
    Quota,
    MissingCli,
    Config,
}

/// <summary>
/// 失败分类对应的恢复建议（纯数据，不含提示词 / 凭据）。
/// <see cref="NoticeKey"/> 是 <see cref="Localization"/> 中的恢复横幅提示键。
/// </summary>
public sealed record AgentRecoveryAdvice(
    AgentFailureKind Kind,
    bool Retryable,
    bool ReconnectSuggested,
    string NoticeKey)
{
    /// <summary>是否属于连接 / 进程中断类失败（可标记为 Interrupted）。</summary>
    public bool IsInterruption => Kind is AgentFailureKind.Connection or AgentFailureKind.Timeout;

    /// <summary>建议动作的稳定标识：retry-or-reconnect / retry / reconnect / none。</summary>
    public string Action => (Retryable, ReconnectSuggested) switch
    {
        (true, true) => "retry-or-reconnect",
        (true, false) => "retry",
        (false, true) => "reconnect",
        _ => "none",
    };

    public bool CanRetry => Retryable;
    public bool ShouldReconnect => ReconnectSuggested;
    public string HintKey => NoticeKey;
}

/// <summary>
/// 把 Agent 异常 / 错误结果归类为可操作的中英文恢复提示。
/// 只应对异常或失败结果调用，避免把普通回答文本误判为失败；
/// 分类结果不包含原始提示词或凭据。
/// </summary>
public static class AgentRecovery
{
    static readonly string[] MissingCliNeedles =
    [
        "not recognized",
        "不是内部或外部命令",
        "无法将",
        "commandnotfound",
        "command not found",
        "enoent",
        "找不到本机",
        "未检测到本机",
        "cli not found",
        "is not installed",
        "未安装",
    ];

    static readonly string[] CancelledNeedles =
    [
        "operationcanceledexception",
        "operation was canceled",
        "operation was cancelled",
        "operation cancelled",
        "operation canceled",
        "task was canceled",
        "task was cancelled",
        "request cancelled",
        "request canceled",
        "aborted",
        "已取消",
        "取消",
        "已中止",
        "任务中止",
        "操作中止",
        "已停止本轮",
        "已停止生成",
    ];

    static readonly string[] AuthNeedles =
    [
        "authentication",
        "unauthorized",
        "not authenticated",
        "unauthenticated",
        "auth failed",
        "auth error",
        "invalid auth",
        "auth required",
        "login required",
        "please login",
        "please log in",
        "not logged in",
        "must be logged in",
        "invalid api key",
        "invalid_api_key",
        "api key is invalid",
        "invalid credentials",
        "login failed",
        "failed to login",
        "failed to log in",
        "unable to login",
        "unable to log in",
        "login error",
        "login expired",
        "login is required",
        "log in required",
        "not signed in",
        "sign in required",
        "signin required",
        "expired token",
        "auth token",
        "auth expired",
        "auth denied",
        "invalid token",
        "failed to authenticate",
        "could not authenticate",
        "api key missing",
        "missing api key",
        "401",
        "未登录",
        "未授权",
        "登录失败",
        "认证失败",
        "鉴权失败",
        "请先登录",
        "请先完成登录",
        "需要先完成登录",
        "登录已过期",
        "凭据无效",
    ];

    static readonly string[] QuotaNeedles =
    [
        "429",
        "rate_limit",
        "rate limit",
        "rate-limit",
        "too many requests",
        "quota",
        "insufficient",
        "balance",
        "403",
        "forbidden",
        "billing",
        "payment required",
        "402",
        "余额",
        "配额",
        "限流",
        "额度不足",
        "欠费",
    ];

    static readonly string[] TimeoutNeedles =
    [
        "timed out",
        "timeout",
        "time-out",
        "etimedout",
        "deadline exceeded",
        "超时",
    ];

    static readonly string[] ConnectionNeedles =
    [
        "broken pipe",
        "unexpected end of stream",
        "unexpected end of file",
        "end of stream",
        "end of file",
        "closed pipe",
        "pipe broken",
        "unexpected eof",
        "connection reset",
        "connection closed",
        "connection refused",
        "connection aborted",
        "connection lost",
        "connection dropped",
        "connection terminated",
        "disconnected",
        "socket closed",
        "socket hang up",
        "stream closed",
        "pipe closed",
        "econnreset",
        "econnrefused",
        "epipe",
        "acp connection",
        "transport closed",
        "channel closed",
        "session closed",
        "process exited",
        "exited with code",
        "exit code",
        "process terminated",
        "terminated unexpectedly",
        "spawn failed",
        "killed",
        "连接断开",
        "连接中断",
        "连接关闭",
        "连接失败",
        "连接被重置",
        "连接被关闭",
        "管道断开",
        "管道关闭",
        "进程退出",
        "进程已退出",
        "进程异常退出",
        "异常退出",
        "意外退出",
        "会话断开",
        "会话已关闭",
        "acp 连接",
        "后端进程",
    ];

    static readonly string[] ConfigNeedles =
    [
        "config error",
        "configuration error",
        "invalid config",
        "invalid configuration",
        "bad config",
        "missing config",
        "config missing",
        "unknown config",
        "config invalid",
        "配置缺失",
        "配置解析失败",
        "配置错误",
        "配置无效",
        "无效配置",
        "invalid model",
        "unknown model",
        "model not found",
        "unsupported model",
        "invalid option",
        "unknown option",
        "missing model",
        "model unavailable",
        "invalid session",
        "session not found",
        "unknown session",
        "无效的会话",
        "会话不存在",
        "模型不存在",
        "参数错误",
        "invalid argument",
    ];

    static readonly string[] ConnectionTokens = ["eof", "epipe", "econnreset", "econnrefused"];

    public static AgentRecoveryAdvice For(AgentFailureKind kind) => kind switch
    {
        AgentFailureKind.Cancelled => new(kind, true, false, "chat.recovery.cancelled"),
        AgentFailureKind.Connection => new(kind, true, true, "chat.recovery.connection"),
        AgentFailureKind.Timeout => new(kind, true, true, "chat.recovery.timeout"),
        AgentFailureKind.Auth => new(kind, false, false, "chat.recovery.auth"),
        AgentFailureKind.Quota => new(kind, false, false, "chat.recovery.quota"),
        AgentFailureKind.MissingCli => new(kind, false, false, "chat.recovery.missingCli"),
        AgentFailureKind.Config => new(kind, false, false, "chat.recovery.config"),
        _ => new(AgentFailureKind.Unknown, true, false, "chat.recovery.unknown"),
    };

    public static AgentRecoveryAdvice Classify(string? message, bool cancelled = false)
    {
        if (cancelled) return For(AgentFailureKind.Cancelled);
        string m = (message ?? string.Empty).Trim();
        if (m.Length == 0) return For(AgentFailureKind.Unknown);
        string lower = m.ToLowerInvariant();

        if (ContainsAny(lower, MissingCliNeedles)) return For(AgentFailureKind.MissingCli);
        if (lower is "auth" or "login" || ContainsAny(lower, AuthNeedles)) return For(AgentFailureKind.Auth);
        if (ContainsAny(lower, QuotaNeedles)) return For(AgentFailureKind.Quota);
        if (ContainsAny(lower, TimeoutNeedles)) return For(AgentFailureKind.Timeout);
        if (ContainsAny(lower, ConnectionNeedles) || ContainsAnyToken(lower, ConnectionTokens))
            return For(AgentFailureKind.Connection);
        if (ContainsAny(lower, CancelledNeedles)) return For(AgentFailureKind.Cancelled);
        if (ContainsAny(lower, ConfigNeedles)) return For(AgentFailureKind.Config);
        return For(AgentFailureKind.Unknown);
    }

    public static AgentRecoveryAdvice Classify(Exception? exception, bool cancelled = false) =>
        Classify(exception?.Message, cancelled);

    public static bool IsRetryable(string? message, bool cancelled = false) =>
        Classify(message, cancelled).Retryable;

    static bool ContainsAny(string text, string[] needles)
    {
        for (int i = 0; i < needles.Length; i++)
        {
            if (text.IndexOf(needles[i], StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
        }
        return false;
    }

    static bool ContainsAnyToken(string text, string[] tokens)
    {
        for (int i = 0; i < tokens.Length; i++)
        {
            if (ContainsToken(text, tokens[i])) return true;
        }
        return false;
    }

    static bool ContainsToken(string text, string token)
    {
        int index = 0;
        while (index < text.Length)
        {
            int found = text.IndexOf(token, index, StringComparison.Ordinal);
            if (found < 0) return false;
            int before = found - 1;
            int after = found + token.Length;
            bool beforeOk = before < 0 || !char.IsLetterOrDigit(text[before]);
            bool afterOk = after >= text.Length || !char.IsLetterOrDigit(text[after]);
            if (beforeOk && afterOk) return true;
            index = found + 1;
        }
        return false;
    }
}
