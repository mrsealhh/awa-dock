using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>
/// 时间旅行：按回合采集工作区文件快照（含对话条目边界），预览与当前工作区的差异，
/// 支持恢复代码 / 对话 / 全部恢复；代码恢复由宿主在写回前强制备份受影响文件。
/// </summary>
public sealed partial class AppStore
{
    public State<IReadOnlyList<TimeTravelSnapshotMeta>> Snapshots { get; } = new(Array.Empty<TimeTravelSnapshotMeta>());
    public State<bool> TimeTravelOpen { get; } = new(false);
    public State<string> TimeTravelSessionId { get; } = new(string.Empty);
    public State<string> SelectedSnapshotId { get; } = new(string.Empty);
    public State<TimeTravelPreview?> SnapshotPreview { get; } = new((TimeTravelPreview?)null);
    public State<bool> SnapshotsLoading { get; } = new(false);
    public State<bool> TimeTravelBusy { get; } = new(false);
    public State<bool> TimeTravelRestoring { get; } = new(false);
    public State<string> TimeTravelError { get; } = new(string.Empty);
    public State<string> TimeTravelBackupNote { get; } = new(string.Empty);
    public State<string> TimeTravelNote { get; } = new(string.Empty);
    public State<int> SnapshotsRevision { get; } = new(0);

    readonly SemaphoreSlim _ttGate = new(1, 1);
    readonly Dictionary<string, List<TimeTravelSnapshotMeta>> _ttCache = new(StringComparer.Ordinal);
    readonly HashSet<string> _ttDeleting = new(StringComparer.Ordinal);
    int _ttListSeq;
    int _ttPreviewSeq;

    public bool SupportsTimeTravel => _host is ITimeTravelHost;

    static string TtWorkspaceFor(ChatSession s) =>
        string.IsNullOrWhiteSpace(s.Workspace.Value) ? string.Empty : s.Workspace.Value;

    string WorkspaceForSession(ChatSession s)
    {
        string ws = TtWorkspaceFor(s);
        return ws.Length > 0 ? ws : (Workspace.Value ?? string.Empty);
    }

    static string TtCacheKey(string sessionId, string workspace) =>
        (sessionId ?? string.Empty) + "\n" + (workspace ?? string.Empty);

    bool TtPanelVisibleFor(ChatSession s) =>
        TimeTravelOpen.Value && string.Equals(TimeTravelSessionId.Value, s.Id, StringComparison.Ordinal);

    bool TtCanUpdateVisibleFor(ChatSession s) =>
        !TimeTravelOpen.Value || string.Equals(TimeTravelSessionId.Value, s.Id, StringComparison.Ordinal);

    static List<TimeTravelSnapshotMeta> NormalizeMetaList(string sessionId, IReadOnlyList<TimeTravelSnapshotMeta>? source)
    {
        var list = new List<TimeTravelSnapshotMeta>();
        if (source is null) return list;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in source)
        {
            if (m is null || string.IsNullOrWhiteSpace(m.SnapshotId)) continue;
            if (!string.IsNullOrEmpty(m.SessionId) && !string.Equals(m.SessionId, sessionId, StringComparison.Ordinal)) continue;
            if (!seen.Add(m.SnapshotId)) continue;
            list.Add(m);
        }
        return list;
    }

    void ApplySnapshotsToVisible(ChatSession s, string workspace, List<TimeTravelSnapshotMeta> list)
    {
        Snapshots.Value = list.ToArray();
        string selected = SelectedSnapshotId.Value;
        if (selected.Length > 0 && !list.Exists(m => string.Equals(m.SnapshotId, selected, StringComparison.Ordinal)))
        {
            SelectedSnapshotId.Value = string.Empty;
            SnapshotPreview.Value = null;
        }
    }

    /// <summary>当前会话已加载到缓存中的快照数量（用于聊天栏入口角标）。</summary>
    public int SnapshotCountFor(ChatSession s)
    {
        if (s is null) return 0;
        _ = SnapshotsRevision.Value;
        string ws = WorkspaceForSession(s);
        return _ttCache.TryGetValue(TtCacheKey(s.Id, ws), out var cached) ? cached.Count : 0;
    }

    void BumpSnapshotsRevision() => SnapshotsRevision.Value = SnapshotsRevision.Value + 1;

    /// <summary>加载某会话的快照列表；同一会话 + 工作区已缓存且非 force 时直接复用缓存。</summary>
    public async Task EnsureSnapshotsLoadedAsync(ChatSession s, bool force = false)
    {
        if (_disposed || s is null) return;
        if (_host is not ITimeTravelHost tt)
        {
            TimeTravelNote.Value = T("tt.note.unsupported");
            return;
        }
        string ws = WorkspaceForSession(s);
        string key = TtCacheKey(s.Id, ws);
        TimeTravelNote.Value = tt.TimeTravelNote ?? string.Empty;
        if (!force && _ttCache.TryGetValue(key, out var cached))
        {
            if (TtCanUpdateVisibleFor(s))
            {
                ApplySnapshotsToVisible(s, ws, cached);
                TimeTravelError.Value = string.Empty;
            }
            return;
        }

        int seq = ++_ttListSeq;
        SnapshotsLoading.Value = true;
        if (TtCanUpdateVisibleFor(s)) TimeTravelError.Value = string.Empty;
        try
        {
            var raw = await tt.ListTimeTravelSnapshotsAsync(ws, s.Id, CancellationToken.None).ConfigureAwait(false);
            if (_disposed) return;
            var list = NormalizeMetaList(s.Id, raw);
            _ttCache[key] = list;
            BumpSnapshotsRevision();
            if (TtCanUpdateVisibleFor(s))
            {
                ApplySnapshotsToVisible(s, ws, list);
                TimeTravelError.Value = string.Empty;
            }
        }
        catch (Exception ex)
        {
            if (_disposed) return;
            if (TtCanUpdateVisibleFor(s))
                TimeTravelError.Value = string.IsNullOrWhiteSpace(ex.Message) ? T("tt.err.list") : ex.Message;
        }
        finally
        {
            if (seq == _ttListSeq) SnapshotsLoading.Value = false;
        }
    }

    /// <summary>打开 / 关闭某会话的时间旅行面板；打开时加载快照列表。</summary>
    public void ToggleTimeTravel(ChatSession s)
    {
        if (_disposed || s is null) return;
        if (TimeTravelOpen.Value && string.Equals(TimeTravelSessionId.Value, s.Id, StringComparison.Ordinal))
        {
            TimeTravelOpen.Value = false;
            return;
        }
        TimeTravelOpen.Value = true;
        TimeTravelSessionId.Value = s.Id;
        SelectedSnapshotId.Value = string.Empty;
        SnapshotPreview.Value = null;
        TimeTravelError.Value = string.Empty;
        TimeTravelBackupNote.Value = string.Empty;
        TimeTravelBusy.Value = false;
        string ws = WorkspaceForSession(s);
        if (_host is ITimeTravelHost tt)
        {
            TimeTravelNote.Value = tt.TimeTravelNote ?? string.Empty;
            if (_ttCache.TryGetValue(TtCacheKey(s.Id, ws), out var cached))
                ApplySnapshotsToVisible(s, ws, cached);
            else
                Snapshots.Value = Array.Empty<TimeTravelSnapshotMeta>();
            _ = EnsureSnapshotsLoadedAsync(s);
        }
        else
        {
            TimeTravelNote.Value = T("tt.note.unsupported");
            Snapshots.Value = Array.Empty<TimeTravelSnapshotMeta>();
        }
    }

    /// <summary>强制刷新快照列表；若之前选中了快照仍存在，同时刷新差异预览。</summary>
    public async Task RefreshSnapshotsAsync(ChatSession s)
    {
        if (_disposed || s is null) return;
        await EnsureSnapshotsLoadedAsync(s, force: true).ConfigureAwait(false);
        if (_disposed) return;
        string selected = SelectedSnapshotId.Value;
        if (selected.Length > 0 && string.Equals(TimeTravelSessionId.Value, s.Id, StringComparison.Ordinal))
        {
            if (Snapshots.Value.Any(m => string.Equals(m.SnapshotId, selected, StringComparison.Ordinal)))
            {
                TimeTravelBusy.Value = true;
                await LoadPreviewAsync(s, selected).ConfigureAwait(false);
            }
            else
            {
                SelectedSnapshotId.Value = string.Empty;
                SnapshotPreview.Value = null;
            }
        }
    }

    /// <summary>为会话当前工作区与对话边界创建快照；自动回合钩子与手动按钮共用。</summary>
    public async Task CaptureSnapshotAsync(ChatSession s, string? label = null)
    {
        if (_disposed || s is null) return;
        if (_host is not ITimeTravelHost tt) return;
        bool acquired = false;
        try
        {
            await _ttGate.WaitAsync().ConfigureAwait(false);
            acquired = true;
            if (_disposed) return;
            string ws = WorkspaceForSession(s);
            string key = TtCacheKey(s.Id, ws);
            if (!_ttCache.TryGetValue(key, out var cached))
            {
                var existing = await tt.ListTimeTravelSnapshotsAsync(ws, s.Id, CancellationToken.None).ConfigureAwait(false);
                cached = NormalizeMetaList(s.Id, existing);
                _ttCache[key] = cached;
            }
            int maxTurn = 0;
            foreach (var m in cached)
                if (m.TurnNumber > maxTurn) maxTurn = m.TurnNumber;
            int turn = maxTurn + 1;
            string snapLabel = string.IsNullOrWhiteSpace(label) ? FormatT("tt.row.turn", turn) : label.Trim();
            int itemCount = s.Items.Value.Count;
            string title = s.Title.Value;
            var meta = await tt.CaptureTimeTravelSnapshotAsync(ws, s.Id, turn, snapLabel, title, itemCount, CancellationToken.None).ConfigureAwait(false);
            if (_disposed) return;
            if (meta is null)
            {
                if (TtCanUpdateVisibleFor(s))
                {
                    TimeTravelError.Value = T("tt.err.captureNone");
                    if (TtPanelVisibleFor(s)) ShowToast(T("tt.toast.captureFailed"), "warn");
                }
                return;
            }
            var updated = new List<TimeTravelSnapshotMeta>(cached.Count + 1) { meta };
            foreach (var m in cached)
            {
                if (!string.Equals(m.SnapshotId, meta.SnapshotId, StringComparison.Ordinal)) updated.Add(m);
            }
            if (updated.Count > TimeTravelPolicy.MaxSnapshotsPerSession)
                updated.RemoveRange(TimeTravelPolicy.MaxSnapshotsPerSession, updated.Count - TimeTravelPolicy.MaxSnapshotsPerSession);
            _ttCache[key] = updated;
            BumpSnapshotsRevision();
            if (TtCanUpdateVisibleFor(s))
            {
                ApplySnapshotsToVisible(s, ws, updated);
                TimeTravelError.Value = string.Empty;
            }
        }
        catch (Exception ex)
        {
            if (!_disposed && TtCanUpdateVisibleFor(s))
            {
                TimeTravelError.Value = string.IsNullOrWhiteSpace(ex.Message) ? T("tt.err.capture") : FormatT("tt.err.captureDetail", ex.Message);
                if (TtPanelVisibleFor(s)) ShowToast(TimeTravelError.Value, "warn");
            }
        }
        finally
        {
            if (acquired) _ttGate.Release();
        }
    }

    /// <summary>回合结束后的自动快照钩子（fire-and-forget；异常已在内部处理）。</summary>
    public Task CaptureTurnSnapshotAsync(ChatSession s)
    {
        if (_disposed || s is null || _host is not ITimeTravelHost) return Task.CompletedTask;
        return CaptureSnapshotAsync(s);
    }

    /// <summary>选中快照并计算与当前工作区的差异预览。</summary>
    public async Task SelectSnapshotAsync(string snapshotId)
    {
        if (_disposed || string.IsNullOrWhiteSpace(snapshotId)) return;
        var meta = Snapshots.Value.FirstOrDefault(m => string.Equals(m.SnapshotId, snapshotId, StringComparison.Ordinal));
        if (meta is null)
        {
            TimeTravelError.Value = T("tt.err.notFound");
            return;
        }
        string sessionId = meta.SessionId.Length > 0 ? meta.SessionId : TimeTravelSessionId.Value;
        var s = Session(sessionId);
        if (s is null)
        {
            TimeTravelError.Value = T("tt.err.noSession");
            return;
        }
        SelectedSnapshotId.Value = snapshotId;
        SnapshotPreview.Value = null;
        TimeTravelError.Value = string.Empty;
        await LoadPreviewAsync(s, snapshotId).ConfigureAwait(false);
    }

    async Task LoadPreviewAsync(ChatSession s, string snapshotId)
    {
        if (_disposed) return;
        int seq = ++_ttPreviewSeq;
        TimeTravelBusy.Value = true;
        try
        {
            if (_host is not ITimeTravelHost tt)
            {
                TimeTravelError.Value = T("tt.note.unsupported");
                SnapshotPreview.Value = null;
                return;
            }
            string ws = WorkspaceForSession(s);
            var preview = await tt.PreviewTimeTravelSnapshotAsync(ws, s.Id, snapshotId, CancellationToken.None).ConfigureAwait(false);
            if (_disposed || seq != _ttPreviewSeq) return;
            if (!string.Equals(SelectedSnapshotId.Value, snapshotId, StringComparison.Ordinal)) return;
            if (preview is null)
            {
                SnapshotPreview.Value = null;
                TimeTravelError.Value = T("tt.err.preview");
                return;
            }
            SnapshotPreview.Value = preview;
            if (string.Equals(TimeTravelSessionId.Value, s.Id, StringComparison.Ordinal) || !TimeTravelOpen.Value)
                TimeTravelError.Value = string.Empty;
        }
        catch (Exception ex)
        {
            if (_disposed || seq != _ttPreviewSeq) return;
            SnapshotPreview.Value = null;
            TimeTravelError.Value = string.IsNullOrWhiteSpace(ex.Message) ? T("tt.err.previewCalc") : ex.Message;
        }
        finally
        {
            if (seq == _ttPreviewSeq) TimeTravelBusy.Value = false;
        }
    }

    public Task RestoreCodeAsync(string snapshotId) => RestoreAsync(snapshotId, TimeTravelRestoreMode.Code);

    public Task RestoreConversationAsync(string snapshotId) => RestoreAsync(snapshotId, TimeTravelRestoreMode.Conversation);

    public Task RestoreBothAsync(string snapshotId) => RestoreAsync(snapshotId, TimeTravelRestoreMode.Both);

    string BuildBackupNote(TimeTravelRestoreResult result)
    {
        string id = result.BackupId ?? string.Empty;
        string path = result.BackupPath ?? string.Empty;
        if (id.Length == 0 && path.Length == 0) return string.Empty;
        if (id.Length > 0 && path.Length > 0) return FormatT("tt.ok.backupDetailPath", id, path);
        return FormatT("tt.ok.backupDetail", id.Length > 0 ? id : path);
    }

    async Task RestoreAsync(string snapshotId, TimeTravelRestoreMode mode)
    {
        if (_disposed || TimeTravelRestoring.Value) return;
        if (string.IsNullOrWhiteSpace(snapshotId)) return;
        var meta = Snapshots.Value.FirstOrDefault(m => string.Equals(m.SnapshotId, snapshotId, StringComparison.Ordinal));
        if (meta is null)
        {
            TimeTravelError.Value = T("tt.err.notFound");
            ShowToast(TimeTravelError.Value, "warn");
            return;
        }
        string sessionId = meta.SessionId.Length > 0 ? meta.SessionId : TimeTravelSessionId.Value;
        var s = Session(sessionId);
        if (s is null)
        {
            TimeTravelError.Value = T("tt.err.noSessionRestore");
            ShowToast(TimeTravelError.Value, "warn");
            return;
        }
        if (s.Status.Value == SessionStatus.Running)
        {
            TimeTravelError.Value = T("tt.running");
            ShowToast(T("tt.running"), "warn");
            return;
        }
        if (TimeTravelRules.RestoresCode(mode) && _host is not ITimeTravelHost)
        {
            TimeTravelError.Value = T("tt.err.codeHost");
            ShowToast(TimeTravelError.Value, "warn");
            return;
        }

        TimeTravelRestoring.Value = true;
        TimeTravelError.Value = string.Empty;
        try
        {
            string ws = WorkspaceForSession(s);
            string codeMessage = string.Empty;
            string backupNote = string.Empty;
            if (TimeTravelRules.RestoresCode(mode))
            {
                var tt = (ITimeTravelHost)_host!;
                TimeTravelRestoreResult result;
                try
                {
                    result = await tt.RestoreTimeTravelSnapshotAsync(ws, s.Id, snapshotId, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    result = TimeTravelRestoreResult.Fail(string.IsNullOrWhiteSpace(ex.Message) ? T("tt.err.codeFailed") : ex.Message);
                }
                if (_disposed) return;
                if (!result.Ok)
                {
                    // 备份失败 / 写入失败：对话保持不动，直接反馈错误（若有备份信息一并展示）。
                    if (!string.IsNullOrWhiteSpace(result.BackupId) || !string.IsNullOrWhiteSpace(result.BackupPath))
                        TimeTravelBackupNote.Value = BuildBackupNote(result);
                    string err = string.IsNullOrWhiteSpace(result.Message) ? T("tt.err.codeFailed") : result.Message;
                    TimeTravelError.Value = err;
                    ShowToast(err, "warn");
                    return;
                }
                codeMessage = string.IsNullOrWhiteSpace(result.Message) ? T("tt.ok.code") : result.Message;
                if (!string.IsNullOrWhiteSpace(result.BackupId) || !string.IsNullOrWhiteSpace(result.BackupPath))
                {
                    backupNote = BuildBackupNote(result);
                    TimeTravelBackupNote.Value = backupNote;
                }
            }

            string convMessage = string.Empty;
            bool convFailed = false;
            if (TimeTravelRules.RestoresConversation(mode))
            {
                int hidden = HiddenItemsBefore(s);
                var itemsNow = s.Items.Value;
                int effectiveCount = itemsNow.Count + hidden;
                var plan = TimeTravelRules.PlanConversationRestore(effectiveCount, meta.ItemCount);
                if (plan.Kind == ConversationRestoreKind.Truncate && plan.KeepCount < hidden)
                {
                    plan = new ConversationRestorePlan(
                        ConversationRestoreKind.Invalid,
                        0,
                        0,
                        FormatT("tt.err.convWindow", meta.ItemCount, hidden));
                }
                switch (plan.Kind)
                {
                    case ConversationRestoreKind.Truncate:
                    {
                        int keepInMemory = Math.Max(0, plan.KeepCount - hidden);
                        var items = itemsNow;
                        var kept = new List<ChatItem>(Math.Min(keepInMemory, items.Count));
                        for (int i = 0; i < keepInMemory && i < items.Count; i++) kept.Add(items[i]);
                        s.Items.Value = kept;
                        s.Status.Value = SessionStatus.Idle;
                        s.Turn = meta.TurnNumber;
                        s.ExternalSessionId = string.Empty;
                        CancelPendingPermissions(s);
                        s.PendingPermissions.Update(_ => Array.Empty<PendingPermission>());
                        ScheduleSaveSessions();
                        convMessage = plan.Message;
                        break;
                    }
                    case ConversationRestoreKind.Noop:
                        convMessage = plan.Message;
                        break;
                    default:
                        if (mode == TimeTravelRestoreMode.Conversation)
                        {
                            TimeTravelError.Value = plan.Message;
                            ShowToast(plan.Message, "warn");
                            return;
                        }
                        convFailed = true;
                        convMessage = plan.Message;
                        break;
                }
            }

            if (SelectedSnapshotId.Value == snapshotId && Snapshots.Value.Any(m => string.Equals(m.SnapshotId, snapshotId, StringComparison.Ordinal)))
                await LoadPreviewAsync(s, snapshotId).ConfigureAwait(false);
            if (_disposed) return;

            var parts = new List<string>(3);
            if (mode != TimeTravelRestoreMode.Conversation && codeMessage.Length > 0) parts.Add(codeMessage);
            if (mode != TimeTravelRestoreMode.Code && convMessage.Length > 0) parts.Add(convMessage);

            if (convFailed)
            {
                string warn = string.Join("；", parts);
                if (backupNote.Length > 0) warn += "；" + backupNote;
                TimeTravelError.Value = warn;
                ShowToast(warn.Length > 0 ? warn : T("tt.err.convFailed"), "warn");
                return;
            }

            if (backupNote.Length > 0)
            {
                if (parts.Count == 0) parts.Add(T("tt.ok.backup"));
                string summary = string.Join("；", parts);
                summary += "；" + backupNote;
                ShowToast(summary, "ok");
            }
            else
            {
                string summary = string.Join("；", parts);
                if (summary.Length == 0) summary = FormatT("tt.ok.modeDone", T(mode switch { TimeTravelRestoreMode.Code => "tt.mode.code", TimeTravelRestoreMode.Conversation => "tt.mode.conv", _ => "tt.mode.both" }));
                ShowToast(summary, "ok");
            }
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                TimeTravelError.Value = string.IsNullOrWhiteSpace(ex.Message) ? T("tt.err.restoreFailed") : ex.Message;
                ShowToast(TimeTravelError.Value, "warn");
            }
        }
        finally
        {
            TimeTravelRestoring.Value = false;
        }
    }

    void RemoveSnapshotFromVisible(string snapshotId)
    {
        var current = Snapshots.Value;
        var next = new List<TimeTravelSnapshotMeta>(current.Count);
        foreach (var m in current)
            if (!string.Equals(m.SnapshotId, snapshotId, StringComparison.Ordinal)) next.Add(m);
        Snapshots.Value = next;
        if (string.Equals(SelectedSnapshotId.Value, snapshotId, StringComparison.Ordinal))
        {
            SelectedSnapshotId.Value = string.Empty;
            SnapshotPreview.Value = null;
        }
    }

    /// <summary>删除指定快照并更新列表；若删除的是当前选中项则清空预览。</summary>
    public async Task DeleteSnapshotAsync(string snapshotId)
    {
        if (_disposed || string.IsNullOrWhiteSpace(snapshotId) || TimeTravelRestoring.Value || TimeTravelBusy.Value) return;
        if (!_ttDeleting.Add(snapshotId)) return;
        try
        {
            var meta = Snapshots.Value.FirstOrDefault(m => string.Equals(m.SnapshotId, snapshotId, StringComparison.Ordinal));
            if (meta is null) return;
            if (_host is not ITimeTravelHost tt)
            {
                TimeTravelError.Value = T("tt.note.unsupported");
                return;
            }
            string sessionId = meta.SessionId.Length > 0 ? meta.SessionId : TimeTravelSessionId.Value;
            var s = Session(sessionId);
            if (s is null) return;
            string ws = WorkspaceForSession(s);
            try
            {
                bool ok = await tt.DeleteTimeTravelSnapshotAsync(ws, s.Id, snapshotId, CancellationToken.None).ConfigureAwait(false);
                if (_disposed) return;
                if (!ok)
                {
                    TimeTravelError.Value = T("tt.err.deleteFailed");
                    ShowToast(TimeTravelError.Value, "warn");
                    return;
                }
                string key = TtCacheKey(s.Id, ws);
                bool hadCache = _ttCache.TryGetValue(key, out var cached);
                List<TimeTravelSnapshotMeta>? updated = null;
                if (hadCache)
                {
                    updated = new List<TimeTravelSnapshotMeta>(cached!.Count);
                    foreach (var m in cached)
                        if (!string.Equals(m.SnapshotId, snapshotId, StringComparison.Ordinal)) updated.Add(m);
                    _ttCache[key] = updated;
                    BumpSnapshotsRevision();
                }
                if (TtCanUpdateVisibleFor(s))
                {
                    if (updated is not null) ApplySnapshotsToVisible(s, ws, updated);
                    else RemoveSnapshotFromVisible(snapshotId);
                }
                if (string.Equals(SelectedSnapshotId.Value, snapshotId, StringComparison.Ordinal))
                {
                    SelectedSnapshotId.Value = string.Empty;
                    SnapshotPreview.Value = null;
                }
                TimeTravelError.Value = string.Empty;
                ShowToast(T("tt.toast.deleted"), "ok");
            }
            catch (Exception ex)
            {
                if (!_disposed)
                {
                    TimeTravelError.Value = string.IsNullOrWhiteSpace(ex.Message) ? T("tt.err.deleteFailed") : ex.Message;
                    ShowToast(TimeTravelError.Value, "warn");
                }
            }
        }
        finally
        {
            _ttDeleting.Remove(snapshotId);
        }
    }
}
