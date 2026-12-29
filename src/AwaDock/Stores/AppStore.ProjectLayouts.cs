using System;
using System.Collections.Generic;
using AwaDock.Core;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>
/// 项目级窗口布局与活动会话持久化：
/// Dock 布局按规范化 workspace 路径存入 awadock.dock.v2（map），兼容迁移旧 awadock.dock.v1；
/// 每个项目上次打开的活动会话存入 awadock.projects.active-sessions.v1。
/// </summary>
public sealed partial class AppStore
{
    public const string DockLayoutsPreferenceKey = "awadock.dock.v2";
    public const string ActiveSessionsPreferenceKey = "awadock.projects.active-sessions.v1";
    const string LegacyDockPreferenceKey = "awadock.dock.v1";

    readonly Dictionary<string, string> _projectDockLayouts = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> _projectActiveSessions = new(StringComparer.OrdinalIgnoreCase);
    string _dockLayoutWorkspace = string.Empty;

    // ---------------------------------------------------------------- storage helpers

    void LoadProjectDockLayouts(PreferencesStore? prefs, string currentWorkspaceKey)
    {
        _projectDockLayouts.Clear();
        if (prefs is null) return;

        string mapJson = string.Empty;
        string legacyJson = string.Empty;
        try
        {
            mapJson = prefs.GetString(DockLayoutsPreferenceKey, string.Empty) ?? string.Empty;
            legacyJson = prefs.GetString(LegacyDockPreferenceKey, string.Empty) ?? string.Empty;
        }
        catch
        {
            mapJson = string.Empty;
            legacyJson = string.Empty;
        }

        foreach (var kv in ProjectPreferenceMap.Deserialize(mapJson))
            _projectDockLayouts[kv.Key] = kv.Value;

        if (legacyJson.Length == 0) return;

        // 旧版全局单份布局：只在当前项目还没有布局时迁移，随后清空旧键避免串到其它项目。
        bool migrated = false;
        if (currentWorkspaceKey.Length > 0 &&
            !_projectDockLayouts.ContainsKey(currentWorkspaceKey) &&
            DockJson.Deserialize(legacyJson) is not null)
        {
            _projectDockLayouts[currentWorkspaceKey] = legacyJson;
            migrated = true;
        }
        if (migrated) PersistDockLayoutsOnly();
        try
        {
            prefs.SetString(LegacyDockPreferenceKey, string.Empty);
            prefs.Flush();
        }
        catch
        {
            // 清理旧键失败不影响布局迁移结果
        }
    }

    void LoadProjectActiveSessions(PreferencesStore? prefs)
    {
        _projectActiveSessions.Clear();
        if (prefs is null) return;
        try
        {
            string raw = prefs.GetString(ActiveSessionsPreferenceKey, string.Empty) ?? string.Empty;
            foreach (var kv in ProjectPreferenceMap.Deserialize(raw))
                _projectActiveSessions[kv.Key] = kv.Value;
        }
        catch
        {
            _projectActiveSessions.Clear();
        }
    }

    void PersistDockLayoutsOnly()
    {
        if (_prefs is null) return;
        try
        {
            _prefs.SetString(DockLayoutsPreferenceKey, ProjectPreferenceMap.Serialize(_projectDockLayouts));
        }
        catch
        {
            // 偏好写入失败不影响当前布局
        }
    }

    void PersistActiveSessionsOnly()
    {
        if (_prefs is null) return;
        try
        {
            _prefs.SetString(ActiveSessionsPreferenceKey, ProjectPreferenceMap.Serialize(_projectActiveSessions));
        }
        catch
        {
            // 偏好写入失败不影响当前会话
        }
    }

    // ---------------------------------------------------------------- current layout / active session capture

    void RememberCurrentDockLayout()
    {
        string key = ProjectRegistry.NormalizePath(
            string.IsNullOrEmpty(_dockLayoutWorkspace) ? Workspace.Value : _dockLayoutWorkspace);
        if (key.Length == 0) return;
        _projectDockLayouts[key] = DockJson.Serialize(Dock.Value);
    }

    void RememberCurrentActiveSession()
    {
        string key = ProjectRegistry.NormalizePath(Workspace.Value);
        if (key.Length == 0) return;
        var active = Session(ActiveChatId.Value);
        if (active is not null && !active.Archived.Value)
            _projectActiveSessions[key] = active.Id;
        else
            _projectActiveSessions.Remove(key);
    }

    /// <summary>在按项目保存布局/活动会话时写入当前项目对应的条目（由 SavePrefs 调用）。</summary>
    void CaptureCurrentProjectState()
    {
        string key = ProjectRegistry.NormalizePath(Workspace.Value);
        if (key.Length == 0) return;
        _dockLayoutWorkspace = key;
        RememberCurrentDockLayout();
        RememberCurrentActiveSession();
    }

    // ---------------------------------------------------------------- active session lookup

    /// <summary>仅读取持久化记录中某个项目上次打开且仍有效的会话（不回落）。</summary>
    ChatSession? SavedActiveSessionForWorkspace(string? workspace)
    {
        string key = ProjectRegistry.NormalizePath(workspace);
        if (key.Length == 0) return null;
        if (!_projectActiveSessions.TryGetValue(key, out string? id) || string.IsNullOrEmpty(id)) return null;
        var s = Session(id);
        if (s is null || s.Archived.Value) return null;
        return s;
    }

    /// <summary>
    /// 切换到某项目时要打开的会话：优先该项目持久化的活动会话，否则最近一条未归档会话，再否则 null。
    /// </summary>
    public ChatSession? PreferredSessionForWorkspace(string? workspace)
    {
        string norm = ProjectRegistry.NormalizePath(workspace);
        var saved = SavedActiveSessionForWorkspace(norm);
        if (saved is not null) return saved;
        var list = SessionsForPath(norm, includeArchived: false);
        return list.Count > 0 ? list[^1] : null;
    }

    void ForgetActiveSession(string sessionId)
    {
        if (string.IsNullOrEmpty(sessionId)) return;
        var keys = new List<string>();
        foreach (var kv in _projectActiveSessions)
            if (string.Equals(kv.Value, sessionId, StringComparison.Ordinal)) keys.Add(kv.Key);
        foreach (string k in keys) _projectActiveSessions.Remove(k);
    }

    // ---------------------------------------------------------------- dock restore / prune

    DockState PruneDockLayout(DockState restored) =>
        DockEngine.Prune(restored, w => w.Kind != WindowKind.Chat || Session(w.RefId) is { Archived.Value: false });

    DockState? DeserializeStoredDockLayout(string workspaceKey)
    {
        if (workspaceKey.Length == 0) return null;
        if (!_projectDockLayouts.TryGetValue(workspaceKey, out string? raw) || string.IsNullOrWhiteSpace(raw)) return null;
        var restored = DockJson.Deserialize(raw);
        if (restored is null) return null;
        restored = PruneDockLayout(restored);
        return restored.Windows.Length == 0 ? null : restored;
    }

    DockState BuildWorkspaceFallbackDock(string workspaceKey, ChatSession? preferred)
    {
        if (preferred is not null && !preferred.Archived.Value)
            return DockEngine.Open(DockState.Empty, preferred.WindowId, WindowKind.Chat, preferred.Title.Value, preferred.Accent, preferred.Id);
        return DockState.Empty;
    }

    void RestoreDockForWorkspace(string workspaceKey, ChatSession? preferred)
    {
        DockState? restored = DeserializeStoredDockLayout(workspaceKey);
        if (restored is null) restored = BuildWorkspaceFallbackDock(workspaceKey, preferred);
        Dock.Value = restored ?? DockState.Empty;
        if (Dock.Value.Active is { Kind: WindowKind.Chat } aw && Session(aw.RefId) is { } active && !active.Archived.Value)
            ActiveChatId.Value = active.Id;
        else if (preferred is not null && !preferred.Archived.Value)
            ActiveChatId.Value = preferred.Id;
        else
            ActiveChatId.Value = string.Empty;
    }
}
