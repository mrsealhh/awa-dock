using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;

namespace AwaDock.Stores;

/// <summary>
/// Agent 会话中断恢复、重试与重连：持久化状态由 AppStore.Persistence 负责，
/// 这里集中处理公开动作与诊断事件（不记录提示词正文与凭据）。
/// </summary>
public sealed partial class AppStore
{
    readonly ConcurrentDictionary<string, byte> _reconnectingSessions = new(StringComparer.Ordinal);
    int _turnSeq;

    string NextTurnRequestId() => "req-" + Interlocked.Increment(ref _turnSeq).ToString(CultureInfo.InvariantCulture);

    bool IsRealAgentSession(ChatSession s) =>
        s is not null && !s.IsSeed && !s.IsDemoBackend && CanRunProcesses;

    void ClearRecoveryState(ChatSession s)
    {
        if (s is null) return;
        s.Interrupted.Value = false;
        s.RecoveryNotice.Value = string.Empty;
    }

    void LogRecoveryEvent(LogLevel level, string action, ChatSession? s, string detail = "", string requestId = "")
    {
        string safeDetail = SanitizeReason(detail);
        string line = (requestId.Length > 0 ? "requestId=" + requestId + " · " : string.Empty) + safeDetail;
        LogDiagnostic(level, "recovery", FormatT("diag.record.recovery", action), line, s?.Id ?? string.Empty);
    }

    static string SanitizeReason(string? message)
    {
        string m = (message ?? string.Empty).Trim();
        if (m.Length == 0) return string.Empty;
        return DiagnosticLog.Clip(DiagnosticLog.RedactSecrets(m), 220);
    }

    /// <summary>当前会话是否具备可重试的上轮提示（非运行中、非空、非斜杠命令）。</summary>
    public bool CanRetryLastTurn(ChatSession s)
    {
        if (s is null) return false;
        if (s.Status.Value == SessionStatus.Running) return false;
        string prompt = (s.LastPrompt ?? string.Empty).Trim();
        if (prompt.Length == 0) return false;
        if (prompt.StartsWith("/", StringComparison.Ordinal)) return false;
        return true;
    }

    /// <summary>当前会话是否允许发起主动重连（真实后端、非运行中、非演示宿主）。</summary>
    public bool CanReconnectSession(ChatSession s)
    {
        if (s is null) return false;
        if (s.Status.Value == SessionStatus.Running) return false;
        if (s.IsSeed || s.IsDemoBackend) return false;
        if (!CanRunProcesses || _host is null || _host is DemoHostServices) return false;
        return true;
    }

    void StartTurn(ChatSession s, string text, bool appendUser)
    {
        if (appendUser) AppendUser(s, text);
        s.Cts?.Dispose();
        var cts = new CancellationTokenSource();
        s.Cts = cts;
        s.Status.Value = SessionStatus.Running;
        ScheduleSaveSessions();
        _ = RunTurnAsync(s, text, cts);
    }

    /// <summary>
    /// 使用当前会话的 <see cref="ChatSession.LastPrompt"/> 重新发起上轮请求。
    /// 不重复追加用户气泡、不清空 LastPrompt、不覆盖会话标题；正在运行或没有可重试内容时返回 false。
    /// </summary>
    public Task<bool> RetryLastTurnAsync(ChatSession s)
    {
        if (s is null) return Task.FromResult(false);
        if (s.Status.Value == SessionStatus.Running)
        {
            ShowToast(T("chat.recovery.retry.running"), "warn");
            LogRecoveryEvent(LogLevel.Warn, "retry.rejected", s, "reason=running");
            return Task.FromResult(false);
        }
        string prompt = (s.LastPrompt ?? string.Empty).Trim();
        if (prompt.Length == 0)
        {
            ShowToast(T("chat.recovery.retry.empty"), "info");
            LogRecoveryEvent(LogLevel.Info, "retry.rejected", s, "reason=empty");
            return Task.FromResult(false);
        }
        if (prompt.StartsWith("/", StringComparison.Ordinal))
        {
            ShowToast(T("chat.recovery.retry.slash"), "info");
            LogRecoveryEvent(LogLevel.Info, "retry.rejected", s, "reason=slash");
            return Task.FromResult(false);
        }

        ClearRecoveryState(s);
        if (IsRealAgentSession(s)) s.Connection.Value = SessionConnectionState.Connecting;
        LogRecoveryEvent(LogLevel.Info, "retry.started", s,
            "chars=" + prompt.Length.ToString(CultureInfo.InvariantCulture));
        StartTurn(s, prompt, appendUser: false);
        return Task.FromResult(true);
    }

    /// <summary>仅关闭恢复横幅 / 提示并确认中断状态，不删除历史错误消息，不清空 LastPrompt。</summary>
    public void DismissRecoveryNotice(ChatSession s)
    {
        if (s is null) return;
        bool hadNotice = !string.IsNullOrWhiteSpace(s.RecoveryNotice.Value) || s.Interrupted.Value;
        ClearRecoveryState(s);
        if (s.Status.Value == SessionStatus.Error) s.Status.Value = SessionStatus.Idle;
        ScheduleSaveSessions();
        if (hadNotice) LogRecoveryEvent(LogLevel.Info, "notice.dismissed", s);
    }

    /// <summary>
    /// 主动检查 / 重连当前 ACP 会话。宿主未实现 <see cref="IAcpConnectionControlHost"/> 时降级为
    /// 本地状态重置并提示下一次发送时自动重连；不伪装已建立外部连接。
    /// </summary>
    public async Task<bool> ReconnectSessionAsync(ChatSession s)
    {
        if (s is null) return false;
        if (s.Status.Value == SessionStatus.Running)
        {
            ShowToast(T("chat.recovery.reconnect.running"), "warn");
            LogRecoveryEvent(LogLevel.Warn, "reconnect.rejected", s, "reason=running");
            return false;
        }
        if (s.IsSeed || s.IsDemoBackend || !CanRunProcesses || _host is null || _host is DemoHostServices)
        {
            ShowToast(T("chat.recovery.reconnect.demo"), "info");
            LogRecoveryEvent(LogLevel.Info, "reconnect.rejected", s, "reason=demo");
            return false;
        }
        if (!IsBackendInstalled(s.BackendId))
        {
            ShowToast(FormatT("chat.recovery.reconnect.missingCli", s.BackendLabel.Value), "warn");
            LogRecoveryEvent(LogLevel.Warn, "reconnect.rejected", s, "reason=missing-cli");
            return false;
        }
        if (!_reconnectingSessions.TryAdd(s.Id, 0))
        {
            ShowToast(T("chat.recovery.reconnect.busy"), "info");
            LogRecoveryEvent(LogLevel.Info, "reconnect.rejected", s, "reason=busy");
            return false;
        }

        try
        {
            s.Connection.Value = SessionConnectionState.Connecting;
            ScheduleSaveSessions();
            string ws = string.IsNullOrWhiteSpace(s.Workspace.Value) ? Workspace.Value : s.Workspace.Value;
            string? external = string.IsNullOrWhiteSpace(s.ExternalSessionId) ? null : s.ExternalSessionId;
            LogRecoveryEvent(LogLevel.Info, "reconnect.started", s, "backend=" + s.BackendId);

            if (_host is IAcpConnectionControlHost control)
            {
                AcpConnectionReconnectResult? result;
                try
                {
                    result = await control.ReconnectAcpSessionAsync(s.BackendId, ws, external, CancellationToken.None)
                        .ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    return FailReconnect(s, SanitizeReason(ex.Message));
                }
                if (result is null)
                    return FailReconnect(s, string.Empty);
                if (!result.Ok)
                    return FailReconnect(s, SanitizeReason(result.Message));

                if (result.ConfigOptions is { Count: > 0 } options)
                {
                    ApplyConfigOptions(s, options);
                }
                else
                {
                    string model = AcpProtocol.ModelValueOf(s.ConfigOptions.Value);
                    if (model.Length > 0) s.Model.Value = ShortModelName(model);
                }
                s.Connection.Value = SessionConnectionState.Connected;
                if (s.Status.Value == SessionStatus.Error) s.Status.Value = SessionStatus.Idle;
                ClearRecoveryState(s);

                string message = result.ResumedExistingSession
                    ? T("chat.recovery.reconnect.resumed")
                    : T("chat.recovery.reconnect.reset");
                s.Items.Update(list => AppendItem(list, ChatItem.Notice(NewItemId(), message)));
                ShowToast(message, "ok");
                LogRecoveryEvent(LogLevel.Success, "reconnect.ok", s,
                    "resumed=" + (result.ResumedExistingSession ? "true" : "false"));
                ScheduleSaveSessions();
                return true;
            }

            // 旧宿主：没有主动连接检查能力，重置本地错误状态并明确告知下一次发送时会自动恢复。
            if (s.Connection.Value is SessionConnectionState.Error or SessionConnectionState.Connecting)
                s.Connection.Value = SessionConnectionState.Disconnected;
            if (s.Status.Value == SessionStatus.Error) s.Status.Value = SessionStatus.Idle;
            ClearRecoveryState(s);
            string fallback = T("chat.recovery.reconnect.unsupported");
            s.Items.Update(list => AppendItem(list, ChatItem.Notice(NewItemId(), fallback)));
            ShowToast(fallback, "info");
            LogRecoveryEvent(LogLevel.Info, "reconnect.fallback", s, "host=legacy");
            ScheduleSaveSessions();
            return true;
        }
        finally
        {
            _reconnectingSessions.TryRemove(s.Id, out _);
        }
    }

    bool FailReconnect(ChatSession s, string reason)
    {
        string clean = SanitizeReason(reason);
        s.Connection.Value = SessionConnectionState.Error;
        if (s.Status.Value != SessionStatus.Running) s.Status.Value = SessionStatus.Error;
        s.Interrupted.Value = true;
        string banner = clean.Length == 0
            ? T("chat.recovery.reconnect.failed.unknown")
            : FormatT("chat.recovery.reconnect.failed", clean);
        s.RecoveryNotice.Value = banner;
        ShowToast(banner, "warn");
        ScheduleSaveSessions();
        LogRecoveryEvent(LogLevel.Warn, "reconnect.failed", s, "reason=" + clean);
        return false;
    }
}
