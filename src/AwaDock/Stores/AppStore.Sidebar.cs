using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using AwaDock.Core;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>
/// v2.5 侧栏易用性：会话快速筛选、会话置顶与项目分组折叠持久化。
/// 仅影响侧栏展示顺序 / 可见性，不改写 Sessions.Value 全局顺序、活动会话或工作区。
/// </summary>
public sealed partial class AppStore
{
    public const string SidebarPinsPreferenceKey = "awadock.sidebar.pins.v1";
    public const string SidebarCollapsedPreferenceKey = "awadock.sidebar.collapsed.v1";

    public State<string> SidebarFilterQuery { get; } = new(string.Empty);

    /// <summary>置顶 / 折叠变更计数，供渲染追踪与测试观察。</summary>
    public State<int> SidebarPinsVersion { get; } = new(0);
    public State<int> SidebarCollapsedVersion { get; } = new(0);

    readonly HashSet<string> _pinnedSessionIds = new(StringComparer.Ordinal);
    readonly HashSet<string> _collapsedProjectGroups = new(StringComparer.OrdinalIgnoreCase);

    // ---------------------------------------------------------------- initialization / persistence

    void InitializeSidebar()
    {
        _pinnedSessionIds.Clear();
        _collapsedProjectGroups.Clear();
        SidebarFilterQuery.Value = string.Empty;
        if (_prefs is not null)
        {
            try
            {
                foreach (string id in ReadSidebarPrefArray(_prefs.GetString(SidebarPinsPreferenceKey, string.Empty)))
                {
                    string clean = id.Trim();
                    if (clean.Length > 0) _pinnedSessionIds.Add(clean);
                }
                foreach (string raw in ReadSidebarPrefArray(_prefs.GetString(SidebarCollapsedPreferenceKey, string.Empty)))
                {
                    string key = ResolveSidebarGroupKey(raw);
                    if (key.Length > 0) _collapsedProjectGroups.Add(key);
                }
            }
            catch
            {
                _pinnedSessionIds.Clear();
                _collapsedProjectGroups.Clear();
            }
        }
        // 加载时清理已不存在的会话的悬空置顶 Id。
        _pinnedSessionIds.RemoveWhere(id => Session(id) is null);
        SidebarPinsVersion.Value++;
        SidebarCollapsedVersion.Value++;
        PersistSidebarPrefs();
    }

    void PersistSidebarPrefs()
    {
        if (_prefs is null) return;
        try
        {
            string[] pins = _pinnedSessionIds.OrderBy(id => id, StringComparer.Ordinal).ToArray();
            string[] collapsed = _collapsedProjectGroups.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
            _prefs.SetString(SidebarPinsPreferenceKey, JsonSerializer.Serialize(pins, SidebarPrefsJsonContext.Default.StringArray));
            _prefs.SetString(SidebarCollapsedPreferenceKey, JsonSerializer.Serialize(collapsed, SidebarPrefsJsonContext.Default.StringArray));
            _prefs.Flush();
        }
        catch
        {
            // 偏好写入失败不影响侧栏交互
        }
    }

    static IReadOnlyList<string> ReadSidebarPrefArray(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<string>();
        try
        {
            string[]? arr = JsonSerializer.Deserialize(raw, SidebarPrefsJsonContext.Default.StringArray);
            if (arr is not null) return arr.Where(v => !string.IsNullOrWhiteSpace(v)).ToArray();
        }
        catch
        {
            // 旧格式 / 损坏数据：退回到简单分隔列表容错解析
        }
        return raw.Split(['\r', '\n', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(v => v.Trim('"', '\''))
            .Where(v => v.Length > 0)
            .ToArray();
    }

    // ---------------------------------------------------------------- sidebar filter

    public bool HasSidebarFilter => !string.IsNullOrWhiteSpace(SidebarFilterQuery.Value);

    public void SetSidebarFilterQuery(string? query)
    {
        string next = query ?? string.Empty;
        if (string.Equals(SidebarFilterQuery.Value, next, StringComparison.Ordinal)) return;
        SidebarFilterQuery.Value = next;
    }

    public void ClearSidebarFilter() => SetSidebarFilterQuery(string.Empty);

    public IReadOnlyList<ProjectSessionGroup> SidebarProjectGroups()
    {
        _ = SidebarPinsVersion.Value;
        bool filtering = HasSidebarFilter;
        IReadOnlyList<string> tokens = filtering ? SidebarFilter.Tokenize(SidebarFilterQuery.Value) : Array.Empty<string>();
        IReadOnlyList<ProjectSessionGroup> groups = ProjectSessionGroups();
        if (!filtering && _pinnedSessionIds.Count == 0) return groups;

        var result = new List<ProjectSessionGroup>(groups.Count);
        foreach (var g in groups)
        {
            IReadOnlyList<ChatSession> sessions = g.Sessions;
            if (filtering)
            {
                var matched = new List<ChatSession>();
                foreach (var s in g.Sessions)
                {
                    if (MatchesSidebarSession(s, g, tokens)) matched.Add(s);
                }
                if (matched.Count == 0) continue;
                sessions = matched;
            }
            IReadOnlyList<ChatSession> ordered = OrderSessionsForSidebar(sessions);
            result.Add(ReferenceEquals(ordered, g.Sessions) ? g : g with { Sessions = ordered });
        }
        return result;
    }

    public IReadOnlyList<ChatSession> FilteredArchivedSessions()
    {
        _ = SidebarPinsVersion.Value;
        IReadOnlyList<ChatSession> archived = ArchivedSessions();
        if (!HasSidebarFilter) return archived;
        IReadOnlyList<string> tokens = SidebarFilter.Tokenize(SidebarFilterQuery.Value);
        var list = new List<ChatSession>();
        foreach (var s in archived)
        {
            if (MatchesSidebarSession(s, null, tokens)) list.Add(s);
        }
        return list;
    }

    public int FilteredArchivedCount() => FilteredArchivedSessions().Count;

    public int SidebarFilterMatchCount()
    {
        _ = SidebarFilterQuery.Value;
        _ = SidebarPinsVersion.Value;
        if (!HasSidebarFilter) return 0;
        int count = 0;
        foreach (var g in SidebarProjectGroups()) count += g.Sessions.Count;
        count += FilteredArchivedSessions().Count;
        return count;
    }

    bool MatchesSidebarSession(ChatSession s, ProjectSessionGroup? group, IReadOnlyList<string> tokens)
    {
        if (tokens.Count == 0) return true;
        string workspace = s.Workspace.Value ?? string.Empty;
        string projectName = group?.Name
            ?? ProjectByPath(workspace)?.Name
            ?? ProjectRegistry.DeriveName(workspace);
        string projectPath = group?.Path ?? ProjectRegistry.NormalizePath(workspace);
        string backendName = BackendName(s.BackendId);
        string statusKey = s.Status.Value switch
        {
            SessionStatus.Running => "session.status.running",
            SessionStatus.Error => "session.status.error",
            SessionStatus.Idle => "session.status.idle",
            _ => "session.status.done",
        };
        string statusText = Localization.T(statusKey, Localization.ZhCn) + " " + Localization.T(statusKey, Localization.EnUs);
        var parts = new List<string>(10)
        {
            s.Title.Value ?? string.Empty,
            projectName,
            projectPath,
            workspace,
            s.BackendLabel.Value ?? string.Empty,
            backendName,
            statusText,
        };
        if (s.Archived.Value)
        {
            parts.Add(Localization.T("sidebar.archived.badge", Localization.ZhCn));
            parts.Add(Localization.T("sidebar.archived.badge", Localization.EnUs));
            parts.Add("archived");
        }
        return SidebarFilter.Matches(tokens, string.Join('\n', parts));
    }

    IReadOnlyList<ChatSession> OrderSessionsForSidebar(IReadOnlyList<ChatSession> sessions)
    {
        if (_pinnedSessionIds.Count == 0 || sessions.Count == 0) return sessions;
        bool anyPinned = false;
        for (int i = 0; i < sessions.Count; i++)
        {
            if (_pinnedSessionIds.Contains(sessions[i].Id)) { anyPinned = true; break; }
        }
        if (!anyPinned) return sessions;
        var ordered = new List<ChatSession>(sessions.Count);
        for (int i = 0; i < sessions.Count; i++)
        {
            if (_pinnedSessionIds.Contains(sessions[i].Id)) ordered.Add(sessions[i]);
        }
        for (int i = 0; i < sessions.Count; i++)
        {
            if (!_pinnedSessionIds.Contains(sessions[i].Id)) ordered.Add(sessions[i]);
        }
        return ordered;
    }

    // ---------------------------------------------------------------- session pins

    public bool IsSessionPinned(string? id)
    {
        _ = SidebarPinsVersion.Value;
        return !string.IsNullOrEmpty(id) && _pinnedSessionIds.Contains(id);
    }

    public int PinnedSessionCount
    {
        get
        {
            _ = SidebarPinsVersion.Value;
            return _pinnedSessionIds.Count;
        }
    }

    public bool ToggleSessionPin(string id)
    {
        var s = Session(id);
        if (s is null) return false;
        bool pinned;
        if (_pinnedSessionIds.Remove(id))
        {
            pinned = false;
        }
        else
        {
            _pinnedSessionIds.Add(id);
            pinned = true;
        }
        SidebarPinsVersion.Value++;
        PersistSidebarPrefs();
        ShowToast(pinned ? FormatT("toast.session.pinned", s.Title.Value) : FormatT("toast.session.unpinned", s.Title.Value), "ok");
        return pinned;
    }

    public bool SetSessionPinned(string id, bool pinned)
    {
        if (Session(id) is null) return false;
        if (pinned == _pinnedSessionIds.Contains(id)) return pinned;
        return ToggleSessionPin(id);
    }

    void RemoveSessionPin(string? id)
    {
        if (string.IsNullOrEmpty(id)) return;
        if (!_pinnedSessionIds.Remove(id)) return;
        SidebarPinsVersion.Value++;
        PersistSidebarPrefs();
    }

    /// <summary>清理已不存在会话的悬空置顶 Id（加载时自动调用；也可用于测试 / 维护）。</summary>
    public int PruneDanglingSidebarPins()
    {
        int removed = _pinnedSessionIds.RemoveWhere(id => Session(id) is null);
        if (removed > 0)
        {
            SidebarPinsVersion.Value++;
            PersistSidebarPrefs();
        }
        return removed;
    }

    // ---------------------------------------------------------------- project group collapse

    string ResolveSidebarGroupKey(string? idOrPath)
    {
        string raw = (idOrPath ?? string.Empty).Trim();
        if (raw.Length == 0) return string.Empty;
        var project = _projectRegistry.Find(raw);
        if (project is not null) return ProjectRegistry.NormalizePath(project.Path);
        if (raw.StartsWith("ext:", StringComparison.OrdinalIgnoreCase)) raw = raw[4..];
        return ProjectRegistry.NormalizePath(raw);
    }

    public bool IsProjectGroupCollapsed(string? idOrPath)
    {
        _ = SidebarCollapsedVersion.Value;
        string key = ResolveSidebarGroupKey(idOrPath);
        return key.Length > 0 && _collapsedProjectGroups.Contains(key);
    }

    public bool ToggleProjectGroupCollapsed(string? idOrPath)
    {
        string key = ResolveSidebarGroupKey(idOrPath);
        if (key.Length == 0) return false;
        bool collapsed;
        if (_collapsedProjectGroups.Remove(key))
        {
            collapsed = false;
        }
        else
        {
            _collapsedProjectGroups.Add(key);
            collapsed = true;
        }
        SidebarCollapsedVersion.Value++;
        PersistSidebarPrefs();
        return collapsed;
    }

    /// <summary>侧栏里该分组当前是否展开：筛选激活时命中的分组自动展开，但保留用户持久化的折叠状态。</summary>
    public bool IsSidebarGroupExpanded(string? idOrPath)
    {
        _ = SidebarFilterQuery.Value;
        _ = SidebarCollapsedVersion.Value;
        return HasSidebarFilter || !IsProjectGroupCollapsed(idOrPath);
    }
}

[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(string[]))]
internal sealed partial class SidebarPrefsJsonContext : JsonSerializerContext
{
}
