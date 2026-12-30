using System;
using System.Linq;
using AwaDock.Core;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>
/// v2.4 侧栏会话直接拖入工作台（以及菜单停靠）：所有布局变更仍经 DockEngine 纯函数，
/// 一次拖放 / 菜单动作只记录一步布局历史；拖拽中的视觉状态仅用于轻量渲染。
/// </summary>
public sealed partial class AppStore
{
    /// <summary>当前正在拖拽的会话 id（用于侧栏原行 .is-dragging 与指针拖拽标签）。</summary>
    public State<string?> SessionDraggingId { get; } = new((string?)null);

    string? _sessionDragCandidateId;
    long _sessionDragCandidatePointer = -1;
    double _sessionDragCandidateX;
    double _sessionDragCandidateY;

    public bool HasSessionDragCandidate => _sessionDragCandidateId is not null;
    public string? SessionDragCandidateId => _sessionDragCandidateId;
    public long SessionDragCandidatePointer => _sessionDragCandidatePointer;
    public double SessionDragCandidateX => _sessionDragCandidateX;
    public double SessionDragCandidateY => _sessionDragCandidateY;

    public bool IsSessionDragCandidate(string sessionId, long pointerId) =>
        _sessionDragCandidateId == sessionId && _sessionDragCandidatePointer == pointerId;

    public void BeginSessionDragCandidate(string sessionId, long pointerId, double x, double y)
    {
        if (string.IsNullOrEmpty(sessionId)) return;
        _sessionDragCandidateId = sessionId;
        _sessionDragCandidatePointer = pointerId;
        _sessionDragCandidateX = x;
        _sessionDragCandidateY = y;
    }

    public void ClearSessionDragCandidate()
    {
        _sessionDragCandidateId = null;
        _sessionDragCandidatePointer = -1;
    }

    public void ClearSessionDragCandidate(string sessionId, long pointerId)
    {
        if (_sessionDragCandidateId == sessionId && _sessionDragCandidatePointer == pointerId)
            ClearSessionDragCandidate();
    }

    public void BeginSessionDrag(string sessionId)
    {
        CloseSessionMenu();
        if (SessionDraggingId.Value != sessionId) SessionDraggingId.Value = sessionId;
    }

    public void EndSessionDrag()
    {
        ClearSessionDragCandidate();
        if (SessionDraggingId.Value is not null) SessionDraggingId.Value = null;
    }

    /// <summary>未打开会话直接按 5 向打开 / 已打开（含最小化、浮出）恢复并移动；失败返回 false。</summary>
    public bool OpenSessionAt(string sessionId, string? targetId, string? targetPath, DockDropZone zone)
    {
        var s = Session(sessionId);
        if (s is null) return false;
        if (IsSessionDetached(sessionId)) ReattachSession(sessionId);
        s = Session(sessionId);
        if (s is null) return false;
        var before = Dock.Value;
        var next = DockEngine.OpenOrMoveAtZone(
            before, s.WindowId, WindowKind.Chat, s.Title.Value, s.Accent, s.Id, targetId, targetPath, zone);
        bool changed = !SameDockState(before, next);
        if (changed) AfterDockChanged(next, true, true);
        ActiveChatId.Value = s.Id;
        if (!changed) SavePrefs();
        return changed;
    }

    /// <summary>菜单停靠默认目标：当前活动舞台窗口（非自身），否则第一个其它停靠窗口，否则整舞台。</summary>
    public string? PreferredSessionDropTarget(string sessionId)
    {
        string windowId = "chat:" + sessionId;
        var dock = Dock.Value;
        bool OnStage(string? id) =>
            !string.IsNullOrEmpty(id) && id != windowId &&
            dock.Find(id) is { Minimized: false, Floating: false } &&
            DockEngine.TreeLeaves(dock).Any(l => l.WindowId == id);

        if (OnStage(dock.ActiveId)) return dock.ActiveId;
        return DockEngine.TreeLeaves(dock)
            .Select(l => l.WindowId)
            .FirstOrDefault(OnStage);
    }

    /// <summary>会话菜单：在目标（活动窗口 / 整舞台）的指定方向分屏打开或移动会话。</summary>
    public bool DockSessionAt(string sessionId, DockDropZone zone)
    {
        if (Session(sessionId) is null) return false;
        if (zone == DockDropZone.None) return false;
        string? targetId = PreferredSessionDropTarget(sessionId);
        return OpenSessionAt(sessionId, targetId, null, zone);
    }

    /// <summary>会话菜单：作为浮窗打开 / 恢复 / 浮出。</summary>
    public bool OpenSessionAsFloating(string sessionId)
    {
        var s = Session(sessionId);
        if (s is null) return false;
        if (IsSessionDetached(sessionId) && _sessionWindowHost.IsSupported) ReattachSession(sessionId);
        s = Session(sessionId);
        if (s is null) return false;
        var before = Dock.Value;
        var next = DockEngine.OpenOrFloat(
            before, s.WindowId, WindowKind.Chat, s.Title.Value, s.Accent, s.Id);
        bool changed = !SameDockState(before, next);
        if (changed) AfterDockChanged(next, true, true);
        ActiveChatId.Value = s.Id;
        if (!changed) SavePrefs();
        return changed;
    }

    /// <summary>侧栏会话拖到舞台外围吸附区（左/右/上/角落）。</summary>
    public bool OpenSessionAtSnap(string sessionId, SnapZone zone)
    {
        var s = Session(sessionId);
        if (s is null || zone == SnapZone.None) return false;
        if (IsSessionDetached(sessionId)) ReattachSession(sessionId);
        s = Session(sessionId);
        if (s is null) return false;
        var before = Dock.Value;
        var next = DockEngine.OpenOrMoveAtSnap(
            before, s.WindowId, WindowKind.Chat, s.Title.Value, s.Accent, s.Id, zone);
        bool changed = !SameDockState(before, next);
        if (changed) AfterDockChanged(next, true, true);
        ActiveChatId.Value = s.Id;
        if (!changed) SavePrefs();
        return changed;
    }
}
