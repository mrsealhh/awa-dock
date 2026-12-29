using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>侧栏按注册项目分组的会话视图（未登记项目但有会话的工作区归入最后的扩展分组）。</summary>
public sealed record ProjectSessionGroup(
    ProjectEntry? Project,
    string Id,
    string Name,
    string Path,
    string Branch,
    bool IsCurrent,
    bool IsMissing,
    IReadOnlyList<ChatSession> Sessions,
    bool IsRegistered);

/// <summary>
/// 多项目注册表与项目切换：当前项目即当前 Workspace，项目列表持久化到 awadock.projects.v1，
/// 切换项目会刷新 Git / 文件 / 扩展 / 能力库缓存并恢复该项目最近的未归档会话。
/// </summary>
public sealed partial class AppStore
{
    public const string ProjectsPreferenceKey = "awadock.projects.v1";

    public State<IReadOnlyList<ProjectEntry>> Projects { get; } = new(Array.Empty<ProjectEntry>());
    public State<bool> ProjectSwitcherOpen { get; } = new(false);
    public State<string> ProjectRenameId { get; } = new(string.Empty);
    public State<string> ProjectRenameDraft { get; } = new(string.Empty);

    ProjectRegistry _projectRegistry = ProjectRegistry.Empty;

    // ---------------------------------------------------------------- initialization / persistence

    void InitializeProjects()
    {
        ProjectRegistry reg = ProjectRegistry.Empty;
        bool loaded = false;
        if (_prefs is not null)
        {
            try
            {
                string json = _prefs.GetString(ProjectsPreferenceKey, string.Empty) ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(json))
                {
                    reg = ProjectRegistry.Deserialize(json);
                    loaded = reg.Count > 0;
                }
            }
            catch
            {
                reg = ProjectRegistry.Empty;
                loaded = false;
            }
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (!loaded)
        {
            // 首次升级 / 首次启动：把当前工作区和已有会话的工作区登记为项目（当前工作区最后打开）。
            foreach (var s in Sessions.Value)
            {
                string ws = s.Workspace.Value;
                if (string.IsNullOrWhiteSpace(ws)) continue;
                reg = reg.Add(ws, now: now.AddMilliseconds(-1));
            }
            if (!string.IsNullOrWhiteSpace(Workspace.Value))
                reg = reg.Add(Workspace.Value, now: now);
        }
        else
        {
            // 已有注册表：只刷新当前工作区对应项目的最近打开时间，不重新登记用户已移除的项目。
            var current = reg.FindByPath(Workspace.Value);
            if (current is not null) reg = reg.Touch(current.Id, now);
        }

        _projectRegistry = reg;
        Projects.Value = reg.Projects;
        PersistProjects();
    }

    void PersistProjects()
    {
        if (_prefs is null) return;
        try
        {
            _prefs.SetString(ProjectsPreferenceKey, _projectRegistry.Serialize());
            _prefs.Flush();
        }
        catch
        {
            // 偏好写入失败不影响当前项目状态
        }
    }

    void ApplyProjectRegistry(ProjectRegistry next, bool persist = true)
    {
        _projectRegistry = next;
        Projects.Value = next.Projects;
        if (persist) PersistProjects();
    }

    // ---------------------------------------------------------------- lookup / view models

    public ProjectEntry? CurrentProject
    {
        get
        {
            _ = Projects.Value;
            _ = Workspace.Value;
            return _projectRegistry.FindByPath(Workspace.Value);
        }
    }

    public ProjectEntry? ProjectById(string? id) => _projectRegistry.FindById(id);

    public ProjectEntry? ProjectByPath(string? path) => _projectRegistry.FindByPath(path);

    public IReadOnlyList<ProjectEntry> SortedProjects()
    {
        _ = Projects.Value;
        return _projectRegistry.Sorted();
    }

    public IReadOnlyList<ProjectEntry> PinnedProjects()
    {
        _ = Projects.Value;
        return _projectRegistry.Pinned();
    }

    public IReadOnlyList<ProjectEntry> RecentProjects()
    {
        _ = Projects.Value;
        return _projectRegistry.Recent();
    }

    public bool IsCurrentProject(ProjectEntry p) =>
        p is not null && ProjectRegistry.PathsEqual(p.Path, Workspace.Value);

    public bool HasProjects
    {
        get
        {
            _ = Projects.Value;
            return _projectRegistry.Count > 0;
        }
    }

    public bool IsProjectMissing(ProjectEntry p) =>
        p is not null && !ProjectRegistry.Exists(p.Path);

    public bool IsPathMissing(string? path) =>
        !ProjectRegistry.Exists(path);

    public ProjectEntry? MostRecentOtherProject()
    {
        var list = Projects.Value;
        string ws = Workspace.Value;
        return list
            .Where(p => !ProjectRegistry.PathsEqual(p.Path, ws))
            .OrderByDescending(p => p.LastOpenedAt)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Id, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    public string BranchForProject(ProjectEntry? project, IReadOnlyList<ChatSession>? sessions = null)
    {
        _ = Git.Value;
        string ws = Workspace.Value;
        if (project is not null && ProjectRegistry.PathsEqual(project.Path, ws) &&
            Git.Value.IsRepo && !string.IsNullOrWhiteSpace(Git.Value.Branch))
            return Git.Value.Branch;
        if (project is not null && !string.IsNullOrWhiteSpace(project.Branch))
            return project.Branch;
        if (sessions is not null)
        {
            foreach (var s in sessions)
                if (!string.IsNullOrWhiteSpace(s.Branch.Value)) return s.Branch.Value;
        }
        return string.Empty;
    }

    IReadOnlyList<ChatSession> SessionsForPath(string? path, bool includeArchived)
    {
        var list = new List<ChatSession>();
        foreach (var s in Sessions.Value)
        {
            if (!includeArchived && s.Archived.Value) continue;
            if (ProjectRegistry.PathsEqual(s.Workspace.Value, path)) list.Add(s);
        }
        return list;
    }

    /// <summary>按项目分组的会话视图：注册项目按 固定优先 + 最近打开 排序，空项目也会出现。</summary>
    public IReadOnlyList<ProjectSessionGroup> ProjectSessionGroups()
    {
        var all = Sessions.Value;
        var projects = _projectRegistry.Sorted();
        _ = Workspace.Value;
        _ = Git.Value;
        string currentWs = Workspace.Value;
        var groups = new List<ProjectSessionGroup>(projects.Count);
        var registeredPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in projects)
        {
            registeredPaths.Add(ProjectRegistry.NormalizePath(p.Path));
            var list = new List<ChatSession>();
            foreach (var s in all)
            {
                if (s.Archived.Value) continue;
                if (ProjectRegistry.PathsEqual(s.Workspace.Value, p.Path)) list.Add(s);
            }
            bool current = ProjectRegistry.PathsEqual(currentWs, p.Path);
            groups.Add(new ProjectSessionGroup(
                p,
                p.Id,
                p.Name,
                p.Path,
                BranchForProject(p, list),
                current,
                !ProjectRegistry.Exists(p.Path),
                list,
                true));
        }

        // 未登记却有会话的工作区仍展示，避免升级前或移除后的会话从侧栏消失。
        var extras = new Dictionary<string, List<ChatSession>>(StringComparer.OrdinalIgnoreCase);
        var extraOrder = new List<string>();
        var extraPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in all)
        {
            if (s.Archived.Value) continue;
            string norm = ProjectRegistry.NormalizePath(s.Workspace.Value);
            if (norm.Length == 0) continue;
            if (registeredPaths.Contains(norm)) continue;
            if (!extras.TryGetValue(norm, out var list))
            {
                list = new List<ChatSession>();
                extras[norm] = list;
                extraOrder.Add(norm);
                extraPaths[norm] = norm;
            }
            list.Add(s);
        }
        foreach (string key in extraOrder)
        {
            var list = extras[key];
            string path = extraPaths[key];
            bool current = ProjectRegistry.PathsEqual(currentWs, path);
            string branch = current && Git.Value.IsRepo ? Git.Value.Branch : string.Empty;
            if (branch.Length == 0)
            {
                foreach (var s in list)
                    if (!string.IsNullOrWhiteSpace(s.Branch.Value)) { branch = s.Branch.Value; break; }
            }
            groups.Add(new ProjectSessionGroup(
                null,
                "ext:" + path,
                ProjectRegistry.DeriveName(path),
                path,
                branch,
                current,
                !ProjectRegistry.Exists(path),
                list,
                false));
        }
        return groups;
    }

    // ---------------------------------------------------------------- project actions

    /// <summary>
    /// 切换到指定项目目录：登记/刷新最近打开、切换 Workspace 并刷新 Git / 文件 / 扩展 / 能力库缓存；
    /// 若该项目有未归档会话则打开/聚焦最近一个，否则自动新建会话保证切换体验连贯。
    /// </summary>
    public Task<bool> OpenProjectAsync(string? path)
    {
        string norm = ProjectRegistry.NormalizePath(path);
        if (norm.Length == 0)
        {
            ShowToast(T("toast.project.pathEmpty"), "warn");
            return Task.FromResult(false);
        }
        if (_disposed) return Task.FromResult(false);

        bool same = ProjectRegistry.PathsEqual(Workspace.Value, norm);
        bool missing = !ProjectRegistry.Exists(norm);
        var next = _projectRegistry.Add(norm, now: DateTimeOffset.UtcNow);
        ApplyProjectRegistry(next);
        CloseProjectSwitcher();

        if (same)
        {
            _ = RefreshGitAsync();
            var existing = PreferredSessionForWorkspace(norm);
            if (existing is not null && !string.Equals(ActiveChatId.Value, existing.Id, StringComparison.Ordinal))
                OpenChat(existing.Id);
            else
                SavePrefs();
            var sameEntry = _projectRegistry.FindByPath(norm);
            if (missing)
                ShowToast(FormatT("toast.project.folderMissingWarning", sameEntry?.Name ?? ProjectRegistry.DeriveName(norm)), "warn");
            return Task.FromResult(true);
        }

        SwitchWorkspaceCore(norm);
        var toOpen = PreferredSessionForWorkspace(norm);
        if (toOpen is not null)
            OpenChat(toOpen.Id);
        else
            NewSession();
        var entry = _projectRegistry.FindByPath(norm);
        if (missing)
            ShowToast(FormatT("toast.project.folderMissingWarning", entry?.Name ?? ProjectRegistry.DeriveName(norm)), "warn");
        else
            ShowToast(FormatT("toast.project.switched", entry?.Name ?? ProjectRegistry.DeriveName(norm)), "ok");
        return Task.FromResult(true);
    }

    /// <summary>选择本地文件夹并登记为项目后切换过去（桌面端）；浏览器演示宿主给出提示。</summary>
    public async Task<bool> AddProjectAsync()
    {
        if (_host is null || !_host.CanRunProcesses)
        {
            ShowToast(T("toast.project.pickUnsupported"), "info");
            return false;
        }
        try
        {
            string? folder = await _host.PickFolderAsync();
            if (string.IsNullOrWhiteSpace(folder))
            {
                ShowToast(T("toast.project.pickCancelled"), "info");
                return false;
            }
            return await OpenProjectAsync(folder).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ShowToast(FormatT("toast.project.pickFailed", ex.Message), "warn");
            return false;
        }
    }

    /// <summary>
    /// 为缺失目录的项目重新定位文件夹：选择已存在的目录后更新项目路径（目标已登记则去重合并），
    /// 同时把该项目的会话、项目级布局与活动会话迁移到新路径；取消 / 无效目录保持现状。
    /// </summary>
    public async Task<bool> RelocateProjectAsync(string? idOrPath)
    {
        var p = _projectRegistry.Find(idOrPath);
        if (p is null) return false;
        if (_host is null || !_host.CanRunProcesses || _host is DemoHostServices)
        {
            ShowToast(T("toast.project.pickUnsupported"), "info");
            return false;
        }
        string? picked;
        try
        {
            picked = await _host.PickFolderAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ShowToast(FormatT("toast.project.pickFailed", ex.Message), "warn");
            return false;
        }
        if (string.IsNullOrWhiteSpace(picked))
        {
            ShowToast(T("toast.project.pickCancelled"), "info");
            return false;
        }
        string norm = ProjectRegistry.NormalizePath(picked);
        if (norm.Length == 0)
        {
            ShowToast(T("toast.project.pickCancelled"), "info");
            return false;
        }
        if (!ProjectRegistry.Exists(norm))
        {
            ShowToast(FormatT("toast.project.folderMissing", norm), "warn");
            return false;
        }

        string oldPath = p.Path;
        if (ProjectRegistry.PathsEqual(oldPath, norm))
        {
            ShowToast(FormatT("toast.project.relocated", p.Name), "ok");
            return true;
        }

        bool wasCurrent = ProjectRegistry.PathsEqual(Workspace.Value, oldPath);
        string oldKey = ProjectRegistry.NormalizePath(oldPath);
        string newKey = ProjectRegistry.NormalizePath(norm);
        if (wasCurrent) RememberCurrentDockLayout();

        var duplicate = _projectRegistry.FindByPath(norm);
        ProjectEntry? surviving;
        ProjectRegistry next;
        if (duplicate is not null && !string.Equals(duplicate.Id, p.Id, StringComparison.Ordinal))
        {
            // 目标路径已登记为另一个项目：去重合并，保留已存在的目标项目记录。
            next = _projectRegistry.Remove(p.Id).Touch(duplicate.Id, DateTimeOffset.UtcNow);
            surviving = next.FindById(duplicate.Id);
        }
        else
        {
            next = _projectRegistry.Relocate(p.Id, norm).Touch(p.Id, DateTimeOffset.UtcNow);
            surviving = next.FindById(p.Id);
        }

        bool sessionsChanged = false;
        foreach (var s in Sessions.Value)
        {
            if (ProjectRegistry.PathsEqual(s.Workspace.Value, oldPath))
            {
                s.Workspace.Value = norm;
                sessionsChanged = true;
            }
        }

        // 迁移项目级布局与活动会话（目标已有记录时优先保留目标记录）。
        if (oldKey.Length > 0 && newKey.Length > 0 && !string.Equals(oldKey, newKey, StringComparison.OrdinalIgnoreCase))
        {
            if (_projectDockLayouts.TryGetValue(oldKey, out string? oldLayout))
            {
                if (!_projectDockLayouts.ContainsKey(newKey)) _projectDockLayouts[newKey] = oldLayout;
                _projectDockLayouts.Remove(oldKey);
            }
            if (_projectActiveSessions.TryGetValue(oldKey, out string? oldActive))
            {
                if (!_projectActiveSessions.ContainsKey(newKey)) _projectActiveSessions[newKey] = oldActive;
                _projectActiveSessions.Remove(oldKey);
            }
        }

        ApplyProjectRegistry(next);
        if (ProjectRenameId.Value == p.Id) CancelRenameProject();
        if (sessionsChanged) ScheduleSaveSessions();

        if (wasCurrent)
        {
            Workspace.Value = norm;
            _dockLayoutWorkspace = newKey;
            var preferred = PreferredSessionForWorkspace(newKey);
            DockState? restored = DeserializeStoredDockLayout(newKey);
            if (restored is null) restored = BuildWorkspaceFallbackDock(newKey, preferred);
            Dock.Value = restored ?? DockState.Empty;
            if (Dock.Value.Active is { Kind: WindowKind.Chat } aw && Session(aw.RefId) is { } active && !active.Archived.Value)
                ActiveChatId.Value = aw.RefId;
            else if (preferred is not null)
                ActiveChatId.Value = preferred.Id;
            else
                ActiveChatId.Value = string.Empty;
            SavePrefs();
            if (!_disposed)
            {
                _ = RefreshGitAsync();
                ResetWorkspaceFiles();
                ResetWorkspaceExtensions();
            }
        }
        else
        {
            SavePrefs();
        }

        ShowToast(FormatT("toast.project.relocated", surviving?.Name ?? p.Name), "ok");
        return true;
    }

    public bool RemoveProject(string idOrPath)
    {
        var p = _projectRegistry.Find(idOrPath);
        if (p is null) return false;
        ApplyProjectRegistry(_projectRegistry.Remove(p.Id));
        if (ProjectRenameId.Value == p.Id) CancelRenameProject();
        ShowToast(FormatT("toast.project.removed", p.Name), "ok");
        return true;
    }

    public bool PinProject(string idOrPath, bool? pinned = null)
    {
        var p = _projectRegistry.Find(idOrPath);
        if (p is null) return false;
        bool next = pinned ?? !p.Pinned;
        ApplyProjectRegistry(_projectRegistry.SetPinned(p.Id, next));
        ShowToast(next ? FormatT("toast.project.pinned", p.Name) : FormatT("toast.project.unpinned", p.Name), "ok");
        return true;
    }

    public bool TogglePinProject(string idOrPath) => PinProject(idOrPath, null);

    public bool RenameProject(string idOrPath, string? name)
    {
        var p = _projectRegistry.Find(idOrPath);
        if (p is null) return false;
        string clean = ProjectRegistry.NormalizeName(name);
        if (clean.Length == 0)
        {
            ShowToast(T("toast.project.nameEmpty"), "warn");
            return false;
        }
        if (string.Equals(p.Name, clean, StringComparison.Ordinal))
        {
            CancelRenameProject();
            return true;
        }
        ApplyProjectRegistry(_projectRegistry.Rename(p.Id, clean));
        ShowToast(FormatT("toast.project.renamed", clean), "ok");
        return true;
    }

    public void BeginRenameProject(string idOrPath)
    {
        var p = _projectRegistry.Find(idOrPath);
        if (p is null) return;
        ProjectSwitcherOpen.Value = true;
        ProjectRenameId.Value = p.Id;
        ProjectRenameDraft.Value = p.Name;
    }

    public void SetProjectRenameDraft(string? value) =>
        ProjectRenameDraft.Value = value ?? string.Empty;

    public bool ConfirmRenameProject()
    {
        string id = ProjectRenameId.Value;
        if (id.Length == 0) return false;
        bool ok = RenameProject(id, ProjectRenameDraft.Value);
        if (ok) CancelRenameProject();
        return ok;
    }

    public void CancelRenameProject()
    {
        ProjectRenameId.Value = string.Empty;
        ProjectRenameDraft.Value = string.Empty;
    }

    public void OpenProjectSwitcher()
    {
        ProjectSwitcherOpen.Value = true;
    }

    public void CloseProjectSwitcher()
    {
        if (!ProjectSwitcherOpen.Value && ProjectRenameId.Value.Length == 0) return;
        ProjectSwitcherOpen.Value = false;
        CancelRenameProject();
    }

    public void ToggleProjectSwitcher()
    {
        if (ProjectSwitcherOpen.Value) CloseProjectSwitcher();
        else OpenProjectSwitcher();
    }

    /// <summary>从某条会话切到它所属的项目并打开该会话（会话本身保持全局持久化）。</summary>
    public bool OpenProjectFromSession(string? sessionId)
    {
        var s = Session(sessionId);
        if (s is null) return false;
        string norm = ProjectRegistry.NormalizePath(s.Workspace.Value);
        if (norm.Length > 0)
        {
            ApplyProjectRegistry(_projectRegistry.Add(norm, now: DateTimeOffset.UtcNow));
            if (!ProjectRegistry.PathsEqual(Workspace.Value, norm))
                SwitchWorkspaceCore(norm);
            else
                SavePrefs();
        }
        CloseProjectSwitcher();
        if (s.Archived.Value) UnarchiveSession(s.Id);
        OpenChat(s.Id);
        ShowToast(FormatT("toast.project.sessionOpened", s.Title.Value), "ok");
        return true;
    }

    public bool OpenProjectFromSession(ChatSession? session) => OpenProjectFromSession(session?.Id);

    /// <summary>为指定项目创建新会话：必要时先切到该项目，保证会话归属正确。</summary>
    public ChatSession? NewSessionForProject(string? projectIdOrPath)
    {
        if (string.IsNullOrWhiteSpace(projectIdOrPath)) return null;
        var p = _projectRegistry.Find(projectIdOrPath);
        string path = p?.Path ?? ProjectRegistry.NormalizePath(projectIdOrPath);
        if (path.Length == 0) return null;
        ApplyProjectRegistry(_projectRegistry.Add(path, now: DateTimeOffset.UtcNow));
        CloseProjectSwitcher();
        if (!ProjectRegistry.PathsEqual(Workspace.Value, path))
            SwitchWorkspaceCore(path);
        else
            SavePrefs();
        return NewSession();
    }

    /// <summary>在任意工作区（包括尚未登记的扩展分组）创建新会话。</summary>
    public ChatSession? NewSessionInWorkspace(string? workspace)
    {
        string path = ProjectRegistry.NormalizePath(workspace);
        if (path.Length == 0) return NewSession();
        return NewSessionForProject(path);
    }

    /// <summary>在系统文件管理器中打开项目目录（桌面端可用；浏览器演示宿主提示不支持）。</summary>
    public bool OpenProjectFolder(string idOrPath)
    {
        var p = _projectRegistry.Find(idOrPath);
        string path = p?.Path ?? ProjectRegistry.NormalizePath(idOrPath);
        if (path.Length == 0) return false;
        if (_host is null || !_host.CanRunProcesses)
        {
            ShowToast(T("toast.project.openFolderUnsupported"), "info");
            return false;
        }
        if (!ProjectRegistry.Exists(path))
        {
            ShowToast(FormatT("toast.project.folderMissing", path), "warn");
            return false;
        }
        try
        {
            string quoted = "\"" + path.Replace("\"", "\\\"") + "\"";
            string command = OperatingSystem.IsWindows() ? "explorer.exe " + quoted : "xdg-open " + quoted;
            _ = _host.RunShellAsync(command, path, null, CancellationToken.None);
            ShowToast(FormatT("toast.project.folderOpened", path), "ok");
            return true;
        }
        catch (Exception ex)
        {
            ShowToast(FormatT("toast.project.pickFailed", ex.Message), "warn");
            return false;
        }
    }

    /// <summary>切换工作区并刷新 Git / 文件 / 扩展（含能力库）缓存；不改变项目注册表。</summary>
    internal void SwitchWorkspaceCore(string path)
    {
        // 先保存当前项目的布局与活动会话，再切换工作区并加载目标项目的布局。
        RememberCurrentDockLayout();
        RememberCurrentActiveSession();
        Workspace.Value = path;
        string key = ProjectRegistry.NormalizePath(path);
        _dockLayoutWorkspace = key;
        RestoreDockForWorkspace(key, PreferredSessionForWorkspace(key));
        SavePrefs();
        if (_disposed) return;
        ResetTerminalForWorkspace(path);
        _ = RefreshGitAsync();
        ResetWorkspaceFiles();
        ResetWorkspaceExtensions();
    }

    /// <summary>启动参数 / 内部调用：登记并切换到指定工作区，刷新缓存但不自动创建会话。</summary>
    public void OpenProjectFromStartArgs(string? path)
    {
        string norm = ProjectRegistry.NormalizePath(path);
        if (norm.Length == 0) return;
        ApplyProjectRegistry(_projectRegistry.Add(norm, now: DateTimeOffset.UtcNow));
        if (!ProjectRegistry.PathsEqual(Workspace.Value, norm))
            SwitchWorkspaceCore(norm);
        else
        {
            SavePrefs();
            _ = RefreshGitAsync();
            ResetWorkspaceFiles();
            ResetWorkspaceExtensions();
        }
    }

    void SyncProjectBranch(string workspace, string branch)
    {
        if (_disposed || string.IsNullOrWhiteSpace(branch)) return;
        var cur = _projectRegistry.FindByPath(workspace);
        if (cur is null) return;
        string trimmed = branch.Trim();
        if (string.Equals(cur.Branch, trimmed, StringComparison.Ordinal)) return;
        _projectRegistry = _projectRegistry.SetBranch(cur.Id, trimmed);
        Projects.Value = _projectRegistry.Projects;
        PersistProjects();
    }
}
