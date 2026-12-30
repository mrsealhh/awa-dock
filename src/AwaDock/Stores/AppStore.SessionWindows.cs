using System;
using System.Collections.Generic;
using System.Linq;
using AwaDock.Core;
using AwaDock.Services;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>
/// v3.1 会话独立 OS 窗口：记录已脱离主窗口的会话集合，协调 detach / activate / reattach / close。
/// 会话对象始终保留在 Sessions 与侧栏中；detach 只从主窗口 Dock 布局移除该 chat 窗口，
/// 由 <see cref="ISessionWindowHost"/> 创建独立顶层窗口共享同一个 AppStore。
/// </summary>
public sealed partial class AppStore
{
    public State<IReadOnlyList<string>> DetachedSessionIds { get; } = new(Array.Empty<string>());

    ISessionWindowHost _sessionWindowHost = NullSessionWindowHost.Instance;

    public ISessionWindowHost SessionWindowHost => _sessionWindowHost;

    /// <summary>测试 / 高级注入入口：直接替换独立窗口宿主。</summary>
    public void AttachSessionWindowHost(ISessionWindowHost? host)
    {
        _sessionWindowHost = host ?? NullSessionWindowHost.Instance;
    }

    /// <summary>桌面宿主接入入口：存在多窗口 Application 时创建 AwAUI 二级窗口宿主，否则保持 no-op。</summary>
    public void AttachSessionWindows(PlatformServices? platform)
    {
        if (_disposed) return;
        ISessionWindowHost host = NullSessionWindowHost.Instance;
        try
        {
            var app = Application.Current;
            if (app is not null && app.WindowManager?.SupportsMultipleWindows == true)
                host = new AwAuiSessionWindowHost(platform ?? app.Platform);
        }
        catch
        {
            host = NullSessionWindowHost.Instance;
        }
        _sessionWindowHost = host;
    }

    public bool IsSessionDetached(string? sessionId)
    {
        if (string.IsNullOrEmpty(sessionId)) return false;
        var ids = DetachedSessionIds.Value;
        for (int i = 0; i < ids.Count; i++)
        {
            if (string.Equals(ids[i], sessionId, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    void AddDetachedSessionId(string sessionId)
    {
        if (IsSessionDetached(sessionId)) return;
        var ids = DetachedSessionIds.Value;
        var next = new string[ids.Count + 1];
        for (int i = 0; i < ids.Count; i++) next[i] = ids[i];
        next[ids.Count] = sessionId;
        DetachedSessionIds.Value = next;
    }

    void RemoveDetachedSessionId(string sessionId)
    {
        if (!IsSessionDetached(sessionId)) return;
        var ids = DetachedSessionIds.Value;
        if (ids.Count == 1)
        {
            DetachedSessionIds.Value = Array.Empty<string>();
            return;
        }
        var next = new List<string>(ids.Count - 1);
        for (int i = 0; i < ids.Count; i++)
        {
            if (!string.Equals(ids[i], sessionId, StringComparison.Ordinal)) next.Add(ids[i]);
        }
        DetachedSessionIds.Value = next.ToArray();
    }

    /// <summary>把会话从主窗口弹出为独立 OS 窗口；若宿主不支持多窗口则降级为内部浮窗。</summary>
    public bool DetachSession(string sessionId)
    {
        CloseSessionMenu();
        var s = Session(sessionId);
        if (s is null) return false;

        if (IsSessionDetached(sessionId))
        {
            ActiveChatId.Value = s.Id;
            bool activated = false;
            try { activated = _sessionWindowHost.ActivateSession(sessionId); } catch { }
            if (!activated && _sessionWindowHost.IsSupported)
            {
                try { _sessionWindowHost.ShowSession(this, sessionId); } catch { }
            }
            SavePrefs();
            return true;
        }

        if (_sessionWindowHost is null || !_sessionWindowHost.IsSupported)
        {
            // 无真实多窗口能力（浏览器 / 无头 / 非桌面）：降级为内部浮窗，保证会话仍可见。
            return OpenSessionAsFloating(sessionId);
        }

        if (Dock.Value.Find(s.WindowId) is not null)
        {
            var next = DockEngine.Close(Dock.Value, s.WindowId);
            AfterDockChanged(next, true, false);
        }
        AddDetachedSessionId(sessionId);
        ActiveChatId.Value = s.Id;

        bool shown = false;
        try { shown = _sessionWindowHost.ShowSession(this, sessionId); } catch { shown = false; }
        if (!shown)
        {
            // 独立窗口创建失败：回滚 detached 状态并回主窗口打开，避免会话消失。
            RemoveDetachedSessionId(sessionId);
            OpenChatInMain(sessionId);
            SavePrefs();
            return false;
        }
        SavePrefs();
        AutoTrimDormantSessionMemory();
        return true;
    }

    /// <summary>重新停靠回主窗口：关闭独立窗口并把会话重新打开到主窗口内部布局。</summary>
    public bool ReattachSession(string sessionId)
    {
        var s = Session(sessionId);
        if (s is null) return false;
        if (IsSessionDetached(sessionId))
        {
            RemoveDetachedSessionId(sessionId);
            try { _sessionWindowHost.CloseSession(sessionId); } catch { }
        }
        OpenChatInMain(sessionId);
        ActiveChatId.Value = s.Id;
        SavePrefs();
        return true;
    }

    /// <summary>激活已独立的会话窗口（侧栏点击 detached 会话时调用）。</summary>
    public bool ActivateDetachedSession(string sessionId)
    {
        var s = Session(sessionId);
        if (s is null || !IsSessionDetached(sessionId)) return false;
        ActiveChatId.Value = s.Id;
        bool ok = false;
        try { ok = _sessionWindowHost.ActivateSession(sessionId); } catch { }
        if (!ok && _sessionWindowHost.IsSupported)
        {
            try { ok = _sessionWindowHost.ShowSession(this, sessionId); } catch { }
        }
        SavePrefs();
        return ok;
    }

    /// <summary>关闭独立窗口（例如标题栏 X）：窗口消失但会话数据仍保留在 Store / 侧栏。</summary>
    public void CloseDetachedSession(string sessionId)
    {
        if (string.IsNullOrEmpty(sessionId)) return;
        bool wasDetached = IsSessionDetached(sessionId);
        if (wasDetached) RemoveDetachedSessionId(sessionId);
        try { _sessionWindowHost.CloseSession(sessionId); } catch { }
        if (wasDetached) SavePrefs();
    }

    /// <summary>独立窗口被系统 / 宿主关闭（例如 Alt+F4）时由宿主回调，只清理 detached 状态。</summary>
    public void DetachedWindowClosed(string sessionId)
    {
        if (string.IsNullOrEmpty(sessionId)) return;
        if (!IsSessionDetached(sessionId)) return;
        RemoveDetachedSessionId(sessionId);
        SavePrefs();
    }

    /// <summary>关闭并清理全部独立会话 / 工具窗口（退出 / 重置界面偏好）。</summary>
    public void CloseAllDetachedSessions()
    {
        bool had = DetachedSessionIds.Value.Count > 0 || DetachedToolIds.Value.Count > 0;
        if (DetachedSessionIds.Value.Count > 0) DetachedSessionIds.Value = Array.Empty<string>();
        if (DetachedToolIds.Value.Count > 0) DetachedToolIds.Value = Array.Empty<string>();
        try { _sessionWindowHost.CloseAll(); } catch { }
        if (had) SavePrefs();
    }

    void DisposeSessionWindowHost()
    {
        try { _sessionWindowHost.CloseAll(); } catch { }
        if (_sessionWindowHost is IDisposable disposable)
        {
            try { disposable.Dispose(); } catch { }
        }
        _sessionWindowHost = NullSessionWindowHost.Instance;
        if (DetachedSessionIds.Value.Count > 0) DetachedSessionIds.Value = Array.Empty<string>();
        if (DetachedToolIds.Value.Count > 0) DetachedToolIds.Value = Array.Empty<string>();
    }

    /// <summary>若某会话 / 工具当前处于独立窗口状态，阻止主窗口布局再次打开重复窗口。</summary>
    DockState SanitizeDetachedDock(DockState next)
    {
        bool anyDetached = DetachedSessionIds.Value.Count > 0 || DetachedToolIds.Value.Count > 0;
        if (!anyDetached) return next;
        if (!next.Windows.Any(IsDetachedWindow)) return next;
        try
        {
            return DockEngine.Prune(next, w => !IsDetachedWindow(w));
        }
        catch
        {
            return next;
        }
    }

    bool IsDetachedWindow(DockWindow w)
    {
        if (w.Kind == WindowKind.Chat) return IsSessionDetached(w.RefId);
        return TryGetToolId(w.Kind, out string tool) && IsToolDetached(tool);
    }
}
