using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;

namespace AwaDock.Stores;

public sealed partial class AppStore
{
    readonly ConcurrentDictionary<string, long> _toolStarts = new();
    readonly ConcurrentDictionary<string, (ChatSession Session, PendingPermission Pending)> _pendingPermissions = new(StringComparer.Ordinal);
    int _permissionSeq;
    int _queueSeq;

    /// <summary>无头测试可跳过演示脚本的等待时间。</summary>
    public bool SkipDemoDelay { get; set; }

    string NewItemId() => "i" + Interlocked.Increment(ref _itemSeq).ToString(CultureInfo.InvariantCulture);

    static IReadOnlyList<ChatItem> AppendItem(IReadOnlyList<ChatItem> list, ChatItem item)
    {
        var next = new List<ChatItem>(list.Count + 1);
        next.AddRange(list);
        next.Add(item);
        return next;
    }

    IReadOnlyList<ChatItem> MergeText(IReadOnlyList<ChatItem> list, ItemKind kind, string text, bool delta = false)
    {
        if (string.IsNullOrEmpty(text)) return list;
        if (list.Count > 0 && list[^1].Kind == kind)
        {
            var last = list[^1];
            var next = new List<ChatItem>(list);
            string joined = last.Text.Length == 0 ? text : last.Text + (delta ? string.Empty : "\n\n") + text;
            next[^1] = last with { Text = joined };
            return next;
        }
        string start = delta ? text.TrimStart('\n') : text;
        if (start.Length == 0) return list;
        var item = kind == ItemKind.Thinking ? ChatItem.Thinking(NewItemId(), start) : ChatItem.Assistant(NewItemId(), start);
        return AppendItem(list, item);
    }

    public void AppendUser(ChatSession s, string text) =>
        s.Items.Update(list => AppendItem(list, ChatItem.User(NewItemId(), text)));

    public ChatSession NewSession()
    {
        string backendId = ActiveBackendId.Value;
        if (string.IsNullOrEmpty(backendId) || (!IsBackendInstalled(backendId) && backendId != AgentEventParser.BackendDemo))
        {
            var installed = Backends.Value.FirstOrDefault(b => b.Installed);
            if (installed is not null) backendId = installed.Id;
            else if (string.IsNullOrEmpty(backendId) && Backends.Value.Count > 0) backendId = Backends.Value[0].Id;
        }
        var info = Backend(backendId);
        int idx = Sessions.Value.Count;
        var s = new ChatSession
        {
            Id = "s" + Interlocked.Increment(ref _sessionSeq).ToString(CultureInfo.InvariantCulture),
            Accent = ChatAccents[idx % ChatAccents.Length],
            BackendId = backendId,
        };
        s.Title.Value = "新会话";
        s.BackendLabel.Value = info?.Name ?? (string.IsNullOrEmpty(backendId) ? "未配置 Agent" : backendId);
        s.Model.Value = info is { IsDemo: true } ? "离线脚本" : string.Empty;
        if (info is not null && !info.IsDemo) ApplyBackendToSession(s, info);
        s.Workspace.Value = Workspace.Value;
        s.Branch.Value = ProjectNameOf(Workspace.Value);
        s.CreatedLabel.Value = "刚刚";
        Sessions.Value = [.. Sessions.Value, s];
        OpenChat(s.Id);
        ScheduleSaveSessions();
        if (CanRunProcesses && info is { Installed: false })
            ShowToast("未检测到本机 " + s.BackendLabel.Value + " CLI，请安装并登录后再发送", "warn");
        else
            ShowToast("已新建会话：" + s.BackendLabel.Value, "ok");
        return s;
    }

    public void Send(ChatSession s, string raw)
    {
        if (s is null) return;
        string text = (raw ?? string.Empty).Trim();
        if (text.Length == 0) return;
        // 本地斜杠命令必须在 Running 拦截与用户气泡/标题/回合逻辑之前处理，运行中是否允许由命令定义决定。
        var slash = SlashCommands.Parse(text);
        if (slash.IsLocal)
        {
            _ = ExecuteLocalSlashCommandAsync(s, slash);
            return;
        }
        if (s.Status.Value == SessionStatus.Running)
        {
            EnqueueMessage(s, text);
            // 若入队瞬间上一轮刚好结束，立即推进队列，避免消息滞留。
            if (s.Status.Value != SessionStatus.Running) TryStartNextQueued(s);
            ShowToast(T("chat.queue.added"), "ok");
            return;
        }
        if (s.QueuedMessages.Value.Count > 0)
        {
            // 极少数竞态：上一轮已结束但队列尚未推进；先入队再尝试推进，保证 FIFO。
            EnqueueMessage(s, text);
            TryStartNextQueued(s);
            ShowToast(T("chat.queue.added"), "ok");
            return;
        }
        StartUserTurn(s, text);
    }

    /// <summary>把文本追加到会话的待发送队列（真正开始该轮时才追加用户气泡）。</summary>
    public QueuedMessage EnqueueMessage(ChatSession s, string raw)
    {
        string text = (raw ?? string.Empty).Trim();
        string id = "q" + Interlocked.Increment(ref _queueSeq).ToString(CultureInfo.InvariantCulture);
        var msg = new QueuedMessage(id, text);
        if (s is null || text.Length == 0) return msg;
        lock (s.QueueLock)
        {
            s.QueuedMessages.Update(list =>
            {
                var next = new List<QueuedMessage>(list.Count + 1);
                next.AddRange(list);
                next.Add(msg);
                return next;
            });
        }
        return msg;
    }

    /// <summary>当前会话空闲时启动一轮新对话（追加用户气泡、更新标题 / LastPrompt 与恢复状态）。</summary>
    void StartUserTurn(ChatSession s, string text)
    {
        if (s.Title.Value is "新会话" or "")
        {
            string title = MakeTitle(text);
            s.Title.Value = title;
            if (Dock.Value.Find(s.WindowId) is not null)
            {
                Dock.Value = DockEngine.SetTitle(Dock.Value, s.WindowId, title);
                SavePrefs();
            }
        }
        s.LastPrompt = text;
        ClearRecoveryState(s);
        if (IsRealAgentSession(s)) s.Connection.Value = SessionConnectionState.Connecting;
        StartTurn(s, text, appendUser: true);
    }

    /// <summary>删除队列中的一条消息；返回是否确实移除。</summary>
    public bool RemoveQueuedMessage(ChatSession s, string id)
    {
        if (s is null || string.IsNullOrEmpty(id)) return false;
        lock (s.QueueLock)
        {
            var list = s.QueuedMessages.Value;
            int idx = -1;
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].Id, id, StringComparison.Ordinal)) { idx = i; break; }
            }
            if (idx < 0) return false;
            var next = new List<QueuedMessage>(list.Count - 1);
            for (int i = 0; i < list.Count; i++)
            {
                if (i != idx) next.Add(list[i]);
            }
            s.QueuedMessages.Update(_ => next);
            return true;
        }
    }

    /// <summary>清空会话的待发送队列（停止 / 删除 / 归档 / Dispose 时调用）。</summary>
    public void ClearQueuedMessages(ChatSession s)
    {
        if (s is null) return;
        lock (s.QueueLock)
        {
            if (s.QueuedMessages.Value.Count == 0) return;
            s.QueuedMessages.Update(_ => Array.Empty<QueuedMessage>());
        }
    }

    /// <summary>若会话已空闲且队列非空，取队首启动下一轮；取消 / 删除 / 归档 / Dispose 后不会自动启动。</summary>
    bool TryStartNextQueued(ChatSession s)
    {
        if (_disposed || s is null || s.Archived.Value) return false;
        QueuedMessage? next;
        lock (s.QueueLock)
        {
            if (s.Status.Value == SessionStatus.Running) return false;
            if (Session(s.Id) is null) return false;
            var list = s.QueuedMessages.Value;
            if (list.Count == 0) return false;
            next = list[0];
            if (list.Count == 1)
            {
                s.QueuedMessages.Update(_ => Array.Empty<QueuedMessage>());
            }
            else
            {
                var rest = new List<QueuedMessage>(list.Count - 1);
                for (int i = 1; i < list.Count; i++) rest.Add(list[i]);
                s.QueuedMessages.Update(_ => rest);
            }
            // 在释放队列锁前标记为 Running，避免并发调用重复取同一条消息。
            s.Status.Value = SessionStatus.Running;
        }
        if (next is null) return false;
        StartUserTurn(s, next.Text);
        return true;
    }

    /// <summary>
    /// 跨会话发送：目标会话不存在 / 已归档时安全失败并提示；目标运行中则加入其队列，空闲则直接启动目标回合。
    /// 当前会话不追加该消息，也不改变当前 ActiveChat。
    /// </summary>
    public CrossSessionSendResult SendToSession(string sessionId, string raw)
    {
        string text = (raw ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            ShowToast(T("chat.mention.toast.empty"), "warn");
            return new CrossSessionSendResult(CrossSessionSendStatus.Empty, sessionId ?? string.Empty, string.Empty, string.Empty);
        }
        var target = Session(sessionId);
        if (target is null)
        {
            ShowToast(T("chat.mention.toast.missing"), "warn");
            return new CrossSessionSendResult(CrossSessionSendStatus.Missing, sessionId ?? string.Empty, string.Empty, text);
        }
        string title = string.IsNullOrWhiteSpace(target.Title.Value) ? "新会话" : target.Title.Value;
        if (target.Archived.Value)
        {
            ShowToast(FormatT("chat.mention.toast.archived", title), "warn");
            return new CrossSessionSendResult(CrossSessionSendStatus.Archived, target.Id, title, text);
        }
        if (target.Status.Value == SessionStatus.Running)
        {
            EnqueueMessage(target, text);
            ShowToast(FormatT("chat.mention.toast.queued", title), "ok");
            return new CrossSessionSendResult(CrossSessionSendStatus.Queued, target.Id, title, text);
        }
        if (target.QueuedMessages.Value.Count > 0)
        {
            EnqueueMessage(target, text);
            TryStartNextQueued(target);
            ShowToast(FormatT("chat.mention.toast.queued", title), "ok");
            return new CrossSessionSendResult(CrossSessionSendStatus.Queued, target.Id, title, text);
        }
        StartUserTurn(target, text);
        ShowToast(FormatT("chat.mention.toast.sent", title), "ok");
        return new CrossSessionSendResult(CrossSessionSendStatus.Sent, target.Id, title, text);
    }

    /// <summary>
    /// @ 提及候选：排除当前会话与已归档会话；支持按标题 / 项目（工作区）/ 后端 / id 过滤；
    /// 运行中的会话排在最前，其余保持会话列表顺序。
    /// </summary>
    public IReadOnlyList<SessionMentionCandidate> SessionMentionCandidates(string? excludeSessionId, string? query = null)
    {
        string rawQuery = (query ?? string.Empty).Trim().TrimStart('@');
        string[] tokens = rawQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var running = new List<SessionMentionCandidate>();
        var others = new List<SessionMentionCandidate>();
        foreach (var s in Sessions.Value)
        {
            if (s is null || s.Archived.Value) continue;
            if (!string.IsNullOrEmpty(excludeSessionId) && string.Equals(s.Id, excludeSessionId, StringComparison.Ordinal)) continue;
            string workspace = s.Workspace.Value ?? string.Empty;
            string project = workspace.Length > 0 ? ProjectNameOf(workspace) : string.Empty;
            string title = string.IsNullOrWhiteSpace(s.Title.Value) ? "新会话" : s.Title.Value;
            if (tokens.Length > 0)
            {
                string haystack = title + " " + project + " " + workspace + " " + s.BackendLabel.Value + " " +
                                  s.BackendId + " " + s.Id;
                bool match = true;
                foreach (string token in tokens)
                {
                    if (haystack.IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0) { match = false; break; }
                }
                if (!match) continue;
            }
            bool isRunning = s.Status.Value == SessionStatus.Running;
            var candidate = new SessionMentionCandidate(
                s.Id, title, project, workspace, s.BackendLabel.Value, s.Status.Value, isRunning, s.QueuedMessages.Value.Count);
            if (isRunning) running.Add(candidate);
            else others.Add(candidate);
        }
        if (running.Count == 0) return others;
        running.AddRange(others);
        return running;
    }

    public void Stop(ChatSession s)
    {
        if (s is null) return;
        // 停止当前回合时清空排队消息，避免取消后意外继续执行旧队列。
        ClearQueuedMessages(s);
        try { s.Cts?.Cancel(); } catch { }
        CancelPendingPermissions(s);
    }

    static IReadOnlyList<PendingPermission> AppendPending(IReadOnlyList<PendingPermission> list, PendingPermission pending)
    {
        var next = new List<PendingPermission>(list.Count + 1);
        next.AddRange(list);
        next.Add(pending);
        return next;
    }

    static IReadOnlyList<PendingPermission> RemovePending(IReadOnlyList<PendingPermission> list, string promptId)
    {
        int idx = -1;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Id == promptId) { idx = i; break; }
        }
        if (idx < 0) return list;
        var next = new List<PendingPermission>(list.Count - 1);
        for (int i = 0; i < list.Count; i++)
        {
            if (i != idx) next.Add(list[i]);
        }
        return next;
    }

    /// <summary>等待用户在聊天面板中处理 ACP 权限申请；取消时移除卡片并返回 Cancelled。</summary>
    public async Task<AgentPermissionDecision> RequestPermissionAsync(ChatSession s, AgentPermissionRequest req, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return new AgentPermissionDecision(null, Cancelled: true);
        string id = "perm" + Interlocked.Increment(ref _permissionSeq).ToString(CultureInfo.InvariantCulture);
        var tcs = new TaskCompletionSource<AgentPermissionDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new PendingPermission(
            id,
            req.Title ?? string.Empty,
            req.Kind ?? string.Empty,
            req.Detail ?? string.Empty,
            req.Options ?? Array.Empty<AgentPermissionOption>())
        {
            Completion = tcs,
        };
        _pendingPermissions[id] = (s, pending);
        s.PendingPermissions.Update(list => AppendPending(list, pending));
        RecordPermissionRequest(s, req);
        using var reg = ct.Register(() =>
        {
            if (_pendingPermissions.TryRemove(id, out var removed))
                removed.Session.PendingPermissions.Update(list => RemovePending(list, id));
            tcs.TrySetResult(new AgentPermissionDecision(null, Cancelled: true));
        });
        return await tcs.Task.ConfigureAwait(false);
    }

    /// <summary>用户点击某个权限选项：移除待处理卡片并把选择回传给 Agent。</summary>
    public void ResolvePermission(ChatSession s, string promptId, string optionId)
    {
        if (!_pendingPermissions.TryRemove(promptId, out var entry)) return;
        entry.Session.PendingPermissions.Update(list => RemovePending(list, promptId));
        bool cancelled = string.IsNullOrEmpty(optionId);
        entry.Pending.Completion.TrySetResult(new AgentPermissionDecision(cancelled ? null : optionId, cancelled));
    }

    /// <summary>取消会话上所有待处理的权限申请（停止 / 回合结束 / 进程退出时调用）。</summary>
    public void CancelPendingPermissions(ChatSession s)
    {
        var ids = new List<string>();
        foreach (var kv in _pendingPermissions)
        {
            if (ReferenceEquals(kv.Value.Session, s)) ids.Add(kv.Key);
        }
        if (ids.Count == 0)
        {
            if (s.PendingPermissions.Value.Count > 0)
                s.PendingPermissions.Update(_ => Array.Empty<PendingPermission>());
            return;
        }
        foreach (var id in ids)
        {
            if (_pendingPermissions.TryRemove(id, out var entry))
                entry.Pending.Completion.TrySetResult(new AgentPermissionDecision(null, Cancelled: true));
        }
        s.PendingPermissions.Update(_ => Array.Empty<PendingPermission>());
    }

    async Task RunTurnAsync(ChatSession s, string text, CancellationTokenSource cts)
    {
        var ct = cts.Token;
        var sw = Stopwatch.StartNew();
        string requestId = NextTurnRequestId();
        bool sawError = false;
        bool cancelled = false;
        string errorText = string.Empty;
        bool useDemo = s.IsSeed || s.IsDemoBackend || !CanRunProcesses;
        if (!useDemo) s.Connection.Value = SessionConnectionState.Connecting;
        try
        {
            if (!useDemo && !IsBackendInstalled(s.BackendId))
            {
                throw new InvalidOperationException($"未检测到本机 {s.BackendLabel.Value} CLI，请先安装并登录后再试");
            }
            if (!useDemo)
            {
                string ws = string.IsNullOrWhiteSpace(s.Workspace.Value) ? Workspace.Value : s.Workspace.Value;
                var request = new AgentRunRequest(s.BackendId, text, ws,
                    string.IsNullOrEmpty(s.ExternalSessionId) ? null : s.ExternalSessionId,
                    PermissionHandler: (req, token) => RequestPermissionAsync(s, req, token));
                // 本地 CLI 输出里可能带有上一轮完成的旧 id；每次从状态回读最新值。
                await _host!.RunAgentAsync(request, ev =>
                {
                    if (ev.Kind == AgentEventKind.Error || (ev.Kind == AgentEventKind.Done && ev.IsError)) sawError = true;
                    ApplyEvent(s, ev);
                }, ct);
            }
            else
            {
                if (!s.IsSeed && !s.IsDemoBackend && !IsBackendInstalled(s.BackendId))
                {
                    s.Items.Update(list => AppendItem(list, ChatItem.Notice(NewItemId(),
                        $"未检测到本机 {s.BackendLabel.Value} CLI，本轮由离线演示脚本代跑；桌面端安装并登录后即可真实执行。")));
                }
                foreach (var step in DemoCatalog.ScriptTurn(text, s.Turn))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!SkipDemoDelay && step.DelayMs > 0) await Task.Delay(step.DelayMs, ct);
                    if (step.Event.Kind == AgentEventKind.Error) sawError = true;
                    ApplyEvent(s, step.Event);
                }
                s.Turn++;
            }
            ct.ThrowIfCancellationRequested();
            if (sawError)
            {
                s.Status.Value = SessionStatus.Error;
                s.Interrupted.Value = false;
                if (string.IsNullOrWhiteSpace(s.RecoveryNotice.Value))
                    s.RecoveryNotice.Value = T("chat.recovery.failed");
                LogRecoveryEvent(LogLevel.Error, "turn.failed", s, "kind=EventError", requestId);
            }
            else
            {
                s.Status.Value = SessionStatus.Done;
                s.Interrupted.Value = false;
                s.RecoveryNotice.Value = string.Empty;
            }
            s.Connection.Value = SessionConnectionState.Connected;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            cancelled = true;
            s.Items.Update(list => AppendItem(list, ChatItem.Notice(NewItemId(), T("chat.recovery.cancelled.notice"))));
            s.Status.Value = SessionStatus.Idle;
            s.Interrupted.Value = true;
            s.RecoveryNotice.Value = T(AgentRecovery.For(AgentFailureKind.Cancelled).NoticeKey);
            if (s.Connection.Value == SessionConnectionState.Connecting)
                s.Connection.Value = SessionConnectionState.Disconnected;
            LogRecoveryEvent(LogLevel.Info, "turn.interrupted", s, "kind=Cancelled", requestId);
        }
        catch (Exception ex)
        {
            var advice = ex is OperationCanceledException
                ? AgentRecovery.For(AgentFailureKind.Timeout)
                : AgentRecovery.Classify(ex.Message);
            string msg = FriendlyError(s, ex.Message, advice);
            errorText = msg;
            s.Items.Update(list => AppendItem(list, ChatItem.Error(NewItemId(), msg)));
            s.Status.Value = SessionStatus.Error;
            s.Interrupted.Value = advice.IsInterruption;
            s.RecoveryNotice.Value = T(advice.NoticeKey);
            if (advice.ReconnectSuggested || s.Connection.Value == SessionConnectionState.Connecting)
                s.Connection.Value = SessionConnectionState.Error;
            LogRecoveryEvent(LogLevel.Error, "turn.failed", s,
                "kind=" + advice.Kind + " · " + SanitizeReason(ex.Message), requestId);
        }
        finally
        {
            CancelPendingPermissions(s);
            sw.Stop();
            double elapsed = sw.Elapsed.TotalMilliseconds;
            s.Usage.Update(u => u with { DurationMs = u.DurationMs + elapsed });
            if (ReferenceEquals(s.Cts, cts))
            {
                // 清理本轮未收到 ToolEnd 的工具起始计时，避免取消的调用在字典中永久残留。
                string prefix = s.Id + "|";
                foreach (var key in _toolStarts.Keys)
                {
                    if (key.StartsWith(prefix, StringComparison.Ordinal)) _toolStarts.TryRemove(key, out _);
                }
                try { cts.Dispose(); } catch { }
                s.Cts = null;
            }
            ScheduleSaveSessions();
            bool stillExists = Session(s.Id) is not null;
            if (stillExists) RecordTurnOutcome(s, sawError, cancelled, errorText, elapsed, text);
            // 会话在回合进行中被删除时不再为其创建孤儿快照。
            if (_host is ITimeTravelHost && stillExists) _ = CaptureTurnSnapshotAsync(s);
            // 本回合正常结束（或出错结束）后按 FIFO 自动启动下一条排队消息；停止取消会先清空队列，不会走到这里。
            if (!_disposed && !cancelled && stillExists && !s.Archived.Value)
                TryStartNextQueued(s);
        }
    }

    string FriendlyError(ChatSession s, string message, AgentRecoveryAdvice? advice = null)
    {
        string m = (message ?? string.Empty).Trim();
        if (m.Length == 0) m = T("chat.error.generic");
        if (m.Length > 800) m = m[..800] + "…";
        string safe = DiagnosticLog.RedactSecrets(m);
        var a = advice ?? AgentRecovery.Classify(message);
        string label = s.BackendLabel.Value;
        string loginHint = s.BackendId == AgentEventParser.BackendOpenCode
            ? "opencode auth login"
            : FormatT("chat.error.loginHint", label);
        return a.Kind switch
        {
            AgentFailureKind.MissingCli => FormatT("chat.error.missingCli", label, s.BackendId, safe),
            AgentFailureKind.Auth => FormatT("chat.error.auth", label, loginHint, safe),
            AgentFailureKind.Quota => FormatT("chat.error.quota", label, safe),
            AgentFailureKind.Timeout => FormatT("chat.error.timeout", label, safe),
            AgentFailureKind.Connection => FormatT("chat.error.connection", label, safe),
            AgentFailureKind.Config => FormatT("chat.error.config", label, safe),
            _ => FormatT("chat.error.unknown", label, safe),
        };
    }

    /// <summary>把归一化 Agent 事件应用到会话（可从后台线程调用：State.Update 会切回 UI 调度器）。</summary>
    public void ApplyEvent(ChatSession s, AgentEvent ev)
    {
        switch (ev.Kind)
        {
            case AgentEventKind.SessionInit:
                if (!string.IsNullOrEmpty(ev.ExternalSessionId)) s.ExternalSessionId = ev.ExternalSessionId;
                if (!string.IsNullOrWhiteSpace(ev.Model)) s.Model.Value = ShortModelName(ev.Model);
                if (ev.ConfigOptions is { Count: > 0 }) ApplyConfigOptions(s, ev.ConfigOptions);
                else ScheduleSaveSessions();
                break;

            case AgentEventKind.ConfigOptions:
            {
                if (ev.ConfigOptions is { Count: > 0 }) ApplyConfigOptions(s, ev.ConfigOptions);
                else if (ev.ConfigId.Length > 0)
                {
                    var patched = PatchConfigOptions(s.ConfigOptions.Value, ev.ConfigId, ev.ConfigValue);
                    ApplyConfigOptions(s, patched);
                }
                else if (!string.IsNullOrWhiteSpace(ev.Model)) s.Model.Value = ShortModelName(ev.Model);
                break;
            }

            case AgentEventKind.AvailableCommands:
                if (ev.Commands is not null)
                {
                    var commands = ev.Commands.Count > MaxSessionCommands ? ev.Commands.Take(MaxSessionCommands).ToList() : ev.Commands;
                    s.Commands.Value = commands;
                }
                break;

            case AgentEventKind.SessionTitle:
                if (!string.IsNullOrWhiteSpace(ev.Text))
                {
                    s.Title.Value = ev.Text;
                    if (Dock.Value.Find(s.WindowId) is not null)
                    {
                        Dock.Value = DockEngine.SetTitle(Dock.Value, s.WindowId, ev.Text);
                        SavePrefs();
                    }
                    ScheduleSaveSessions();
                }
                break;

            case AgentEventKind.Text:
                s.Items.Update(list => MergeText(list, ItemKind.Assistant, ev.Text, ev.Delta));
                break;

            case AgentEventKind.Thinking:
                s.Items.Update(list => MergeText(list, ItemKind.Thinking, ev.Text, ev.Delta));
                break;

            case AgentEventKind.Notice:
                if (!string.IsNullOrWhiteSpace(ev.Text))
                    s.Items.Update(list => AppendItem(list, ChatItem.Notice(NewItemId(), ev.Text)));
                break;

            case AgentEventKind.SubagentUpdate:
            {
                if (string.IsNullOrEmpty(ev.CallId)) break;
                var status = ev.State.ToLowerInvariant() switch
                {
                    "running" or "requires_action" => ToolState.Running,
                    "idle" => ev.IsError ? ToolState.Failed : ToolState.Done,
                    "" => ToolState.Running,
                    _ => ToolState.Done,
                };
                s.Items.Update(list =>
                {
                    int idx = FindCallIndex(list, ev.CallId);
                    if (idx >= 0)
                    {
                        var prev = list[idx];
                        var next = new List<ChatItem>(list);
                        var mergedStatus = ev.State.Length == 0 ? prev.Status : status;
                        next[idx] = prev with
                        {
                            Kind = ItemKind.Subagent,
                            Tool = "subagent",
                            ToolTitle = ev.Text.Length > 0 ? ev.Text : prev.ToolTitle,
                            Input = ev.Input.Length > 0 ? ev.Input : prev.Input,
                            Output = ev.Output.Length > 0 ? ev.Output : prev.Output,
                            Status = mergedStatus,
                            Meta = ev.Meta.Length > 0 ? ev.Meta : prev.Meta,
                            TokensIn = ev.InputTokens > 0 ? ev.InputTokens : prev.TokensIn,
                            TokensOut = ev.OutputTokens > 0 ? ev.OutputTokens : prev.TokensOut,
                        };
                        return next;
                    }
                    var item = new ChatItem(NewItemId(), ItemKind.Subagent,
                        Tool: "subagent",
                        ToolTitle: ev.Text.Length > 0 ? ev.Text : "子 Agent",
                        Input: ev.Input,
                        Output: ev.Output,
                        Status: status,
                        CallId: ev.CallId,
                        Meta: ev.Meta,
                        TokensIn: ev.InputTokens,
                        TokensOut: ev.OutputTokens);
                    return AppendItem(list, item);
                });
                break;
            }

            case AgentEventKind.ToolStart:
            {
                string key = s.Id + "|" + ev.CallId;
                if (!string.IsNullOrEmpty(ev.CallId)) _toolStarts[key] = Environment.TickCount64;
                var view = ToolPresenter.Present(ev.ToolRaw, ev.Input, "", false);
                var kind = view.Tool == "subagent" ? ItemKind.Subagent : ItemKind.Tool;
                s.Items.Update(list =>
                {
                    // 同一 callId 已有卡片（部分后端会重复发 start）时只刷新标题。
                    int idx = !string.IsNullOrEmpty(ev.CallId) ? FindCallIndex(list, ev.CallId) : -1;
                    if (idx >= 0)
                    {
                        var next = new List<ChatItem>(list);
                        next[idx] = next[idx] with { Tool = view.Tool, ToolTitle = view.Title, Input = view.Input, Status = ToolState.Running };
                        return next;
                    }
                    var item = new ChatItem(NewItemId(), kind,
                        Tool: view.Tool, ToolTitle: view.Title, Input: view.Input, Output: string.Empty,
                        Status: ToolState.Running, CallId: ev.CallId, Language: view.Language);
                    return AppendItem(list, item);
                });
                break;
            }

            case AgentEventKind.ToolEnd:
            {
                long started = 0;
                string key = s.Id + "|" + ev.CallId;
                if (!string.IsNullOrEmpty(ev.CallId)) _toolStarts.TryRemove(key, out started);
                long elapsed = started > 0 ? Math.Max(0, Environment.TickCount64 - started) : 0;
                s.Items.Update(list =>
                {
                    int idx = !string.IsNullOrEmpty(ev.CallId) ? FindCallIndex(list, ev.CallId) : -1;
                    string rawTool = ev.ToolRaw;
                    string input = ev.Input;
                    if (idx >= 0)
                    {
                        var prev = list[idx];
                        if (rawTool.Length == 0) rawTool = prev.Tool;
                        if (input.Length == 0) input = prev.Input;
                        var view = ToolPresenter.Present(rawTool, input, ev.Output, ev.IsError, ev.Diff);
                        var kind = view.Tool == "subagent" ? ItemKind.Subagent : ItemKind.Tool;
                        var next = new List<ChatItem>(list);
                        next[idx] = prev with
                        {
                            Kind = kind,
                            Tool = view.Tool,
                            ToolTitle = view.Title,
                            Input = view.Input,
                            Output = view.Output,
                            Diff = view.Diff.Length > 0 ? view.Diff : prev.Diff,
                            Added = view.Added > 0 ? view.Added : prev.Added,
                            Removed = view.Removed > 0 ? view.Removed : prev.Removed,
                            Status = ev.IsError ? ToolState.Failed : ToolState.Done,
                            Language = view.Language.Length > 0 ? view.Language : prev.Language,
                            DurationMs = elapsed > 0 ? elapsed : prev.DurationMs,
                        };
                        return next;
                    }
                    var fresh = ToolPresenter.Present(rawTool, input, ev.Output, ev.IsError, ev.Diff);
                    var fk = fresh.Tool == "subagent" ? ItemKind.Subagent : ItemKind.Tool;
                    var item = new ChatItem(NewItemId(), fk,
                        Tool: fresh.Tool, ToolTitle: fresh.Title, Input: fresh.Input, Output: fresh.Output,
                        Diff: fresh.Diff, Status: ev.IsError ? ToolState.Failed : ToolState.Done,
                        Added: fresh.Added, Removed: fresh.Removed, DurationMs: elapsed,
                        CallId: ev.CallId, Language: fresh.Language);
                    return AppendItem(list, item);
                });
                break;
            }

            case AgentEventKind.Usage:
            {
                var add = ev.ToUsage();
                if (add != default)
                    s.Usage.Update(u => u.Add(add));
                break;
            }

            case AgentEventKind.Error:
                if (!string.IsNullOrWhiteSpace(ev.Text))
                    s.Items.Update(list => AppendItem(list, ChatItem.Error(NewItemId(), ev.Text)));
                break;

            case AgentEventKind.Done:
                if (ev.IsError && !string.IsNullOrWhiteSpace(ev.Text))
                    s.Items.Update(list => AppendItem(list, ChatItem.Error(NewItemId(), ev.Text)));
                break;
        }
    }

    static string ShortModelName(string model)
    {
        string m = (model ?? string.Empty).Trim();
        if (m.Length == 0) return m;
        int slash = m.LastIndexOf('/');
        if (slash >= 0 && slash < m.Length - 1) m = m[(slash + 1)..];
        return m.Length <= 32 ? m : m[..31] + "…";
    }

    static int FindCallIndex(IReadOnlyList<ChatItem> list, string callId)
    {
        for (int i = list.Count - 1; i >= 0; i--)
        {
            if (list[i].CallId == callId && list[i].Kind is ItemKind.Tool or ItemKind.Subagent) return i;
        }
        return -1;
    }
}
