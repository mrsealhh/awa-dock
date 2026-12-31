using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>
/// AwaDock 的共享状态仓库（Desktop / Browser 共用）：
/// 工作台布局与窗口、会话与 Agent 运行、Git / 终端 / 面板、偏好持久化。
/// 所有可变 UI 状态都通过 <see cref="State{T}"/> 发布；业务规则留在 <see cref="DockEngine"/> 与 Core 里。
/// </summary>
public sealed partial class AppStore : IDisposable
{
    public const string AppVersion = "3.0.4";
    public const string RepoUrl = "https://github.com/mrsealhh/awa-dock";
    public const string SiteUrl = "https://mrsealhh.github.io/awa-dock/";
    public const string PagesUrl = "https://mrsealhh.github.io/awa-dock/app/";
    public const string AwaUiUrl = "https://awaui.com";

    const string PrefDark = "awadock.dark.v1";
    const string PrefDock = "awadock.dock.v1";
    const string PrefRightOpen = "awadock.right.open.v1";
    const string PrefRightTool = "awadock.right.tool.v1";
    const string PrefBottomOpen = "awadock.bottom.open.v1";
    const string PrefSidebarOpen = "awadock.sidebar.open.v1";
    const string PrefBackend = "awadock.backend.v2";
    const string PrefWorkspace = "awadock.workspace.v1";
    const string PrefActiveChat = "awadock.active.chat.v1";
    const string PrefShowArchived = "awadock.show.archived.v1";

    static readonly string[] Accents = ["blue", "violet", "rose", "amber", "emerald", "cyan", "indigo", "teal"];
    static readonly string[] ChatAccents = ["blue", "violet", "rose", "emerald", "amber", "cyan", "indigo", "teal"];
    static readonly string[] ToolAccents = ["orange", "green", "cyan", "pink", "indigo"];

    public string PlatformLabel { get; set; } = "Desktop";
    public string HostName { get; private set; } = "Desktop";
    public bool CanRunProcesses { get; private set; }

    // ---------------------------------------------------------------- reactive state

    public const string LegacyDemoWorkspace = @"F:\gitlab\awa-dock";

    public State<bool> Dark { get; } = new(false);
    public State<DockState> Dock { get; } = new(DockState.Empty);
    public State<bool> CanUndoLayout { get; } = new(false);
    public State<bool> CanRedoLayout { get; } = new(false);
    public State<string> ActiveChatId { get; } = new(string.Empty);
    public State<IReadOnlyList<ChatSession>> Sessions { get; } = new(Array.Empty<ChatSession>());
    public State<IReadOnlyList<BackendInfo>> Backends { get; } = new(Array.Empty<BackendInfo>());
    public State<string> ActiveBackendId { get; } = new(string.Empty);
    public State<string> Workspace { get; } = new(string.Empty);
    public State<bool> RightOpen { get; } = new(true);
    public State<string> RightTool { get; } = new("changes");
    public State<bool> BottomOpen { get; } = new(false);
    public State<bool> SidebarOpen { get; } = new(true);
    public State<bool> ShowArchived { get; } = new(false);
    public State<string?> Dialog { get; } = new((string?)null);
    public State<string> Toast { get; } = new(string.Empty);
    public State<string> ToastKind { get; } = new("info");
    public State<GitSnapshot> Git { get; } = new(new GitSnapshot(string.Empty, string.Empty, false, false, string.Empty, string.Empty, string.Empty, 0, 0, Array.Empty<GitFile>(), 0, 0, string.Empty, Array.Empty<GitCommit>()));
    public State<bool> GitLoading { get; } = new(false);
    public State<IReadOnlyList<TermLine>> Terminal { get; } = new(Array.Empty<TermLine>());
    public State<bool> TerminalBusy { get; } = new(false);

    PreferencesStore? _prefs;
    IHostServices? _host;
    IRenderMemoryTrimHost? _renderTrimHost;
    int _sessionSeq;
    int _itemSeq;
    int _closedSeq;
    int _toastSeq;
    readonly DockHistory _layoutHistory = new(DockHistory.DefaultCapacity);
    DockState? _layoutInteractionBase;
    int _layoutInteractionDepth;
    bool _suppressLayoutHistory;
    readonly object _termLock = new();
    bool _disposed;
    bool _gitRefreshing;
    bool _gitRefreshPending;

    public AppStore()
    {
        // 真实产品不再在构造阶段注入演示会话；仅浏览器/无头演示宿主在挂载时按需注入。
    }

    // ---------------------------------------------------------------- lifecycle / preferences

    public void AttachPreferences(PreferencesStore? prefs, IHostServices host)
    {
        _prefs = prefs;
        _host = host;
        HostName = host.HostName;
        CanRunProcesses = host.CanRunProcesses;
        bool hadExistingUserPrefs = prefs is not null && HasExistingUserPreferences(prefs);
        InitializeDiagnosticsDefaults(prefs);
        InitUpdatePreferences(prefs);
        Backends.Value = host.DetectBackends();
        if (Backends.Value.Count > 0)
            ActiveBackendId.Value = Backends.Value.Any(b => b.Id == AgentEventParser.BackendDemo && b.Installed) ? AgentEventParser.BackendDemo : Backends.Value[0].Id;

        // 仅提供内置离线演示后端的宿主（浏览器预览 / 无头测试）注入示例会话；
        // 真实桌面宿主的后端列表不含 Demo，因此保持干净的工作区与真实项目数据。
        bool demoCapable = host is not DemoHostServices { SeedDemoData: false } &&
            Backends.Value.Any(b => b.Id == AgentEventParser.BackendDemo && b.Installed);
        if (demoCapable)
            SeedDemoSessions();

        if (prefs is not null)
        {
            Dark.Value = prefs.GetBool(PrefDark, false);
            RightOpen.Value = prefs.GetBool(PrefRightOpen, true);
            RightTool.Value = prefs.GetString(PrefRightTool, "changes") is { Length: > 0 } rt ? rt : "changes";
            BottomOpen.Value = prefs.GetBool(PrefBottomOpen, false);
            SidebarOpen.Value = prefs.GetBool(PrefSidebarOpen, true);
            ShowArchived.Value = prefs.GetBool(PrefShowArchived, false);
            string ws = prefs.GetString(PrefWorkspace, string.Empty) ?? string.Empty;
            // 清理旧版本写入的演示工作区路径，真实宿主回落到当前目录 / 默认工作区。
            if (host is not DemoHostServices && string.Equals(ws, LegacyDemoWorkspace, StringComparison.OrdinalIgnoreCase))
                ws = string.Empty;
            Workspace.Value = ws.Length > 0 ? ws : host.DefaultWorkspace;
            string backend = prefs.GetString(PrefBackend, string.Empty) ?? string.Empty;
            if (backend.Length > 0 && Backends.Value.Any(b => b.Id == backend)) ActiveBackendId.Value = backend;
            else if (CanRunProcesses && Backends.Value.Any(b => b.Id == AgentEventParser.BackendOpenCode && b.Installed))
                ActiveBackendId.Value = AgentEventParser.BackendOpenCode;
            else
            {
                var installed = Backends.Value.FirstOrDefault(b => b.Installed);
                if (installed is not null) ActiveBackendId.Value = installed.Id;
            }
        }
        else
        {
            Workspace.Value = host.DefaultWorkspace;
            if (!CanRunProcesses) RightOpen.Value = true;
            var installed = Backends.Value.FirstOrDefault(b => b.Installed);
            if (CanRunProcesses && installed is not null &&
                (ActiveBackendId.Value == AgentEventParser.BackendDemo || ActiveBackendId.Value == AgentEventParser.BackendOpenCode && !IsBackendInstalled(AgentEventParser.BackendOpenCode)))
                ActiveBackendId.Value = installed.Id;
        }

        InitializeLayoutFreedom(prefs);
        InitializeWindowShellPreferences(prefs);
        TerminalCwd.Value = Workspace.Value;

        // 首次启动（无偏好）时，桌面端默认使用真实 ACP Agent；浏览器端仍默认离线演示。
        if (prefs is null && CanRunProcesses && ActiveBackendId.Value == AgentEventParser.BackendDemo &&
            Backends.Value.Any(b => b.Id == AgentEventParser.BackendOpenCode && b.Installed))
            ActiveBackendId.Value = AgentEventParser.BackendOpenCode;

        // 先恢复会话，再恢复 / 裁剪 Dock 布局，保证布局里的 chat 窗口能匹配到恢复后的会话。
        if (prefs is not null)
            RestoreSessionsFromJson(prefs.GetString(SessionsPreferenceKey, string.Empty) ?? string.Empty);

        // 加载项目注册表；首次启动（或旧版本升级）时自动登记当前工作区与已有会话的工作区。
        InitializeProjects();

        // 加载侧栏易用性偏好（筛选 / 置顶 / 项目折叠），在会话与项目恢复之后清理悬空置顶。
        InitializeSidebar();

        // 按项目恢复 Dock 布局（awadock.dock.v2），并把旧版全局布局迁移到当前项目。
        string dockWorkspaceKey = ProjectRegistry.NormalizePath(Workspace.Value);
        _dockLayoutWorkspace = dockWorkspaceKey;
        LoadProjectDockLayouts(prefs, dockWorkspaceKey);
        LoadProjectActiveSessions(prefs);

        // 恢复用户布局；演示宿主保留完整工作台首屏，真实宿主只在有会话时打开活动会话。
        DockState? restored = DeserializeStoredDockLayout(dockWorkspaceKey);
        if (restored is null)
        {
            if (Session("demo-auth") is not null && Session("demo-worktree") is not null)
                restored = DockEngine.CreateDemoLayout("demo-auth", "demo-worktree");
            else if (Session(ActiveChatId.Value) is { } activeSession)
                restored = DockEngine.Open(DockState.Empty, activeSession.WindowId, WindowKind.Chat, activeSession.Title.Value, activeSession.Accent, activeSession.Id);
        }
        Dock.Value = restored ?? DockState.Empty;
        string activeChat = prefs?.GetString(PrefActiveChat, string.Empty) ?? string.Empty;
        var prefActive = Session(activeChat);
        var savedActive = SavedActiveSessionForWorkspace(dockWorkspaceKey);
        if (prefActive is not null && !prefActive.Archived.Value &&
            (dockWorkspaceKey.Length == 0 || ProjectRegistry.PathsEqual(prefActive.Workspace.Value, dockWorkspaceKey)))
            ActiveChatId.Value = prefActive.Id;
        else if (savedActive is not null)
            ActiveChatId.Value = savedActive.Id;
        else if (prefActive is not null)
            ActiveChatId.Value = prefActive.Id;
        else if (Dock.Value.Active is { Kind: WindowKind.Chat } aw && Session(aw.RefId) is not null) ActiveChatId.Value = aw.RefId;
        else if (Sessions.Value.Count > 0) ActiveChatId.Value = Sessions.Value[0].Id;
        else ActiveChatId.Value = string.Empty;
        if (Session(ActiveChatId.Value) is { Archived.Value: true })
        {
            var visibleSession = Sessions.Value.FirstOrDefault(s => !s.Archived.Value);
            ActiveChatId.Value = visibleSession?.Id ?? Sessions.Value[0].Id;
        }

        // 最小化 / 关闭后首次打开：确保首屏工作台里至少有一个可见且有效的对话窗口。
        if (Dock.Value.VisibleWindows().All(w => w.Kind != WindowKind.Chat || Session(w.RefId) is null) && Session(ActiveChatId.Value) is not null)
            OpenChat(ActiveChatId.Value);

        CaptureCurrentProjectState();
        PersistDockLayoutsOnly();
        PersistActiveSessionsOnly();
        InitializeOnboardingState(prefs, hadExistingUserPrefs);
        _layoutHistory.Clear();
        RefreshLayoutHistoryState();
        InitializeEditorDrafts(prefs);
        InitializePalettePreferences(prefs);
        _ = RefreshGitAsync();
        ScheduleStartupUpdateCheck();
    }

    void SavePrefs()
    {
        if (_prefs is null)
        {
            AutoTrimDormantSessionMemory();
            return;
        }
        try
        {
            CaptureCurrentProjectState();
            PersistDockLayoutsOnly();
            PersistActiveSessionsOnly();
            _prefs.SetBool(PrefDark, Dark.Value);
            _prefs.SetBool(PrefRightOpen, RightOpen.Value);
            _prefs.SetString(PrefRightTool, RightTool.Value);
            _prefs.SetBool(PrefBottomOpen, BottomOpen.Value);
            _prefs.SetBool(PrefSidebarOpen, SidebarOpen.Value);
            _prefs.SetBool(PrefShowArchived, ShowArchived.Value);
            _prefs.SetString(PrefBackend, ActiveBackendId.Value);
            _prefs.SetString(PrefWorkspace, Workspace.Value);
            _prefs.SetString(PrefActiveChat, ActiveChatId.Value);
            PersistProjects();
            PersistSidebarPrefs();
            PersistLayoutFreedom(_prefs);
            PersistWindowShellPreferences(_prefs);
            SaveUpdatePreferences(_prefs);
        }
        catch
        {
            // 偏好写入失败不影响当前会话
        }
        AutoTrimDormantSessionMemory();
    }

    public void PersistLayout() => SavePrefs();

    public void Dispose()
    {
        if (_disposed) return;
        DetachTray();
        DisposeSessionWindowHost();
        DisposeTerminalSession();
        CancelUpdateTasks();
        FlushEditorDrafts();
        CancelMcpDetailCts();
        FlushPersistenceAndMarkDisposed();
        SavePrefs();
        ReleaseTransientMemoryOnDispose();
        foreach (var s in Sessions.Value)
        {
            ClearQueuedMessages(s);
            try { s.Cts?.Cancel(); s.Cts?.Dispose(); } catch { }
            s.Cts = null;
        }
    }

    // ---------------------------------------------------------------- seed & formatting

    void SeedDemoSessions()
    {
        var list = new List<ChatSession>();
        foreach (var seed in DemoCatalog.Sessions)
        {
            var s = new ChatSession
            {
                Id = seed.Id,
                Accent = seed.Accent,
                BackendId = seed.BackendId,
                IsSeed = true,
            };
            s.Title.Value = seed.Title;
            s.BackendLabel.Value = seed.BackendLabel;
            s.Model.Value = seed.Model;
            s.Workspace.Value = seed.Workspace;
            s.Branch.Value = seed.Branch;
            s.CreatedLabel.Value = seed.CreatedLabel;
            s.Items.Value = seed.Items;
            s.Usage.Value = seed.Usage;
            s.Status.Value = SessionStatus.Done;
            list.Add(s);
        }
        Sessions.Value = list;
        ActiveChatId.Value = list[0].Id;
    }

    public ChatSession? Session(string? id) =>
        string.IsNullOrEmpty(id) ? null : Sessions.Value.FirstOrDefault(s => s.Id == id);

    public ChatSession? ActiveChat => Session(ActiveChatId.Value);

    public BackendInfo? Backend(string id) => Backends.Value.FirstOrDefault(b => b.Id == id);

    public string BackendName(string id) => Backend(id)?.Name ?? id;

    public bool IsBackendInstalled(string id) => Backend(id) is { Installed: true };

    public static string FmtTokens(long n)
    {
        if (n >= 1_000_000) return (n / 1_000_000d).ToString("0.00", CultureInfo.InvariantCulture) + "M";
        if (n >= 10_000) return (n / 1_000d).ToString("0.0", CultureInfo.InvariantCulture) + "k";
        if (n >= 1_000) return (n / 1_000d).ToString("0.00", CultureInfo.InvariantCulture) + "k";
        return n.ToString(CultureInfo.InvariantCulture);
    }

    public static string FmtCost(decimal usd) =>
        usd <= 0 ? "$0" : "$" + usd.ToString(usd < 0.1m ? "0.0000" : "0.00", CultureInfo.InvariantCulture);

    public static string FmtDuration(double ms)
    {
        if (ms <= 0) return "—";
        if (ms < 1000) return ms.ToString("0", CultureInfo.InvariantCulture) + " ms";
        if (ms < 60_000) return (ms / 1000d).ToString("0.0", CultureInfo.InvariantCulture) + " s";
        int totalSec = (int)Math.Round(ms / 1000d);
        return (totalSec / 60) + "m " + (totalSec % 60).ToString("00", CultureInfo.InvariantCulture) + "s";
    }

    public static string FmtCount(int n) => n.ToString("N0", CultureInfo.InvariantCulture);

    static string Shorten(string text, int max)
    {
        string one = text.Replace("\r", " ").Replace("\n", " ").Trim();
        while (one.Contains("  ")) one = one.Replace("  ", " ");
        return one.Length <= max ? one : one[..(max - 1)] + "…";
    }

    public static string MakeTitle(string prompt) => Shorten(string.IsNullOrWhiteSpace(prompt) ? "新会话" : prompt, 18);

    // ---------------------------------------------------------------- toast / dialogs / theme

    public void ShowToast(string text, string kind = "info")
    {
        RecordToastDiagnostic(text, kind);
        int seq = Interlocked.Increment(ref _toastSeq);
        ToastKind.Value = kind;
        Toast.Value = text;
        _ = DismissToastLater(seq);
    }

    async Task DismissToastLater(int seq)
    {
        await Task.Delay(2600);
        if (!_disposed && seq == Volatile.Read(ref _toastSeq)) Toast.Value = string.Empty;
    }

    public void OpenDialog(string name)
    {
        if (name == "settings") SettingsSearchQuery.Value = string.Empty;
        if (name == "help")
        {
            ClosePalette();
            HelpQuery.Value = string.Empty;
        }
        Dialog.Value = name;
    }

    public void CloseDialog()
    {
        SettingsSearchQuery.Value = string.Empty;
        HelpQuery.Value = string.Empty;
        Dialog.Value = null;
    }

    public void ToggleTheme() => SetDark(!Dark.Value);

    public void OpenLink(string url)
    {
        try { _ = _host?.OpenUrlAsync(url); }
        catch { ShowToast("无法打开链接：" + url, "warn"); }
    }

    // ---------------------------------------------------------------- workbench window ops

    static bool SameDockState(DockState a, DockState b)
    {
        if (ReferenceEquals(a, b)) return true;
        return string.Equals(DockJson.Serialize(a), DockJson.Serialize(b), StringComparison.Ordinal);
    }

    void RefreshLayoutHistoryState()
    {
        bool canUndo = _layoutHistory.CanUndo;
        bool canRedo = _layoutHistory.CanRedo;
        if (CanUndoLayout.Value != canUndo) CanUndoLayout.Value = canUndo;
        if (CanRedoLayout.Value != canRedo) CanRedoLayout.Value = canRedo;
    }

    void ApplyDockState(DockState next, bool persist)
    {
        var effective = SanitizeDetachedDock(next);
        Dock.Value = effective;
        if (effective.Active is { Kind: WindowKind.Chat } w && Session(w.RefId) is not null)
            ActiveChatId.Value = w.RefId;
        if (persist && _layoutInteractionDepth == 0) SavePrefs();
    }

    void RecordLayoutHistory(DockState before, DockState next)
    {
        if (_suppressLayoutHistory || _layoutInteractionDepth > 0) return;
        if (SameDockState(before, next)) return;
        _layoutHistory.Record(before);
        RefreshLayoutHistoryState();
    }

    void AfterDockChanged(DockState next, bool persist, bool recordHistory = true)
    {
        var before = Dock.Value;
        if (recordHistory) RecordLayoutHistory(before, next);
        ApplyDockState(next, persist);
    }

    /// <summary>开始一次连续拖动 / 调整交互：期间不逐步记录历史，结束时合并为一步。</summary>
    public void BeginLayoutInteraction()
    {
        if (_layoutInteractionDepth == 0) _layoutInteractionBase = Dock.Value;
        _layoutInteractionDepth++;
    }

    /// <summary>结束连续交互并提交一步布局历史；返回布局是否发生变化。</summary>
    public bool EndLayoutInteraction()
    {
        if (_layoutInteractionDepth == 0) return false;
        _layoutInteractionDepth--;
        if (_layoutInteractionDepth > 0) return false;
        var baseState = _layoutInteractionBase;
        _layoutInteractionBase = null;
        var current = Dock.Value;
        if (baseState is null || SameDockState(baseState, current)) return false;
        if (!_suppressLayoutHistory)
        {
            _layoutHistory.Record(baseState);
            RefreshLayoutHistoryState();
        }
        SavePrefs();
        return true;
    }

    /// <summary>取消连续交互并回滚到交互开始前的布局（Esc / 指针取消 / 非法落点）。</summary>
    public void CancelLayoutInteraction()
    {
        if (_layoutInteractionDepth == 0) return;
        _layoutInteractionDepth = 0;
        var baseState = _layoutInteractionBase;
        _layoutInteractionBase = null;
        if (baseState is not null) ApplyDockState(baseState, true);
        else SavePrefs();
    }

    DockState SanitizeLayoutSnapshot(DockState snapshot)
    {
        try
        {
            return DockEngine.Prune(snapshot, w => w.Kind != WindowKind.Chat || (Session(w.RefId) is { Archived.Value: false } && !IsSessionDetached(w.RefId)));
        }
        catch
        {
            return snapshot;
        }
    }

    public bool UndoLayout()
    {
        if (_layoutInteractionDepth > 0) return false;
        var current = Dock.Value;
        if (!_layoutHistory.TryUndo(current, out var previous)) return false;
        ApplyDockState(SanitizeLayoutSnapshot(previous), true);
        RefreshLayoutHistoryState();
        return true;
    }

    public bool RedoLayout()
    {
        if (_layoutInteractionDepth > 0) return false;
        var current = Dock.Value;
        if (!_layoutHistory.TryRedo(current, out var next)) return false;
        ApplyDockState(SanitizeLayoutSnapshot(next), true);
        RefreshLayoutHistoryState();
        return true;
    }

    public bool IsPaletteCommandEnabled(string id) => id switch
    {
        "layout.undo" => CanUndoLayout.Value,
        "layout.redo" => CanRedoLayout.Value,
        "window.next" or "window.prev" => StageSwitchableWindowCount() >= 2,
        "editor.save" => IsDirty.Value && !IsSaving.Value,
        "editor.saveAll" => HasDirtyFileTabs && !IsSavingAll.Value,
        "session.fork" => ActiveChat is not null,
        "session.retry" => ActiveChat is { } retrySession && CanRetryLastTurn(retrySession),
        "session.reconnect" => ActiveChat is { } reconnectSession && CanReconnectSession(reconnectSession),
        "view.focus" or "view.compact" => true,
        _ => true,
    };

    public void OpenChat(string sessionId)
    {
        var s = Session(sessionId);
        if (s is null) return;
        if (IsSessionDetached(sessionId))
        {
            ActivateDetachedSession(sessionId);
            return;
        }
        OpenChatInMain(sessionId);
    }

    /// <summary>在主窗口内打开会话（跳过 detached 激活守卫，供重新停靠 / 回滚使用）。</summary>
    internal void OpenChatInMain(string sessionId)
    {
        var s = Session(sessionId);
        if (s is null) return;
        var existing = Dock.Value.Find(s.WindowId);
        bool layoutChange = existing is null || existing.Minimized;
        var next = DockEngine.Open(Dock.Value, s.WindowId, WindowKind.Chat, s.Title.Value, s.Accent, s.Id);
        AfterDockChanged(next, false, layoutChange);
        ActiveChatId.Value = s.Id;
        SavePrefs();
        AutoTrimDormantSessionMemory();
    }

    public void FocusWindow(string id)
    {
        var current = Dock.Value;
        var win = current.Find(id);
        if (win is null) return;
        var next = DockEngine.Focus(current, id);
        bool layoutChange = win.Minimized && next.Find(id) is { Minimized: false };
        AfterDockChanged(next, true, layoutChange);
    }

    public void CloseWindow(string id)
    {
        var next = DockEngine.Close(Dock.Value, id);
        AfterDockChanged(next, true, true);
        AutoTrimDormantSessionMemory();
    }

    public void MinimizeWindow(string id)
    {
        var next = DockEngine.ToggleMinimize(Dock.Value, id);
        AfterDockChanged(next, true, true);
    }

    public void MaximizeWindow(string id)
    {
        if (DockEngine.IsMaximized(Dock.Value, id))
        {
            // 已经是单窗最大化：还原为左右并排不方便，保持不动。
            return;
        }
        AfterDockChanged(DockEngine.ToggleMaximize(Dock.Value, id), true, true);
    }

    public bool SnapWindow(string id, SnapZone zone)
    {
        if (zone == SnapZone.None) return false;
        var before = Dock.Value;
        var next = DockEngine.Snap(before, id, zone);
        if (SameDockState(before, next)) return false;
        AfterDockChanged(next, true, true);
        return true;
    }

    public bool DockWindowTo(string id, string targetId, DockDropZone zone)
    {
        if (zone == DockDropZone.None || string.IsNullOrEmpty(targetId)) return false;
        var before = Dock.Value;
        var next = DockEngine.DockTo(before, id, targetId, zone);
        if (SameDockState(before, next)) return false;
        AfterDockChanged(next, true, true);
        return true;
    }

    public bool DockWindowToLeaf(string id, string targetPath, DockDropZone zone)
    {
        if (zone == DockDropZone.None || string.IsNullOrEmpty(targetPath)) return false;
        var before = Dock.Value;
        var next = DockEngine.DockToPath(before, id, targetPath, zone);
        if (SameDockState(before, next)) return false;
        AfterDockChanged(next, true, true);
        return true;
    }

    public void SetTreeRatio(string path, double ratio)
    {
        var before = Dock.Value;
        var next = DockEngine.SetTreeRatio(before, path, ratio);
        if (ReferenceEquals(before, next)) return;
        if (_layoutInteractionDepth == 0 && SameDockState(before, next)) return;
        AfterDockChanged(next, true, true);
    }

    public void ApplyLayout(StageLayout layout)
    {
        var before = Dock.Value;
        var next = DockEngine.ApplyLayout(before, layout);
        if (SameDockState(before, next)) return;
        AfterDockChanged(next, true, true);
    }

    public void ArrangeAll()
    {
        var before = Dock.Value;
        var next = DockEngine.ArrangeAll(before);
        if (SameDockState(before, next)) return;
        AfterDockChanged(next, true, true);
        ShowToast("已整理为「" + DockEngine.LayoutLabel(Dock.Value.Layout) + "」", "ok");
    }

    public void SetSplit(double? col, double? row)
    {
        var before = Dock.Value;
        var next = DockEngine.SetSplit(before, col, row);
        if (ReferenceEquals(before, next)) return;
        if (_layoutInteractionDepth == 0 && SameDockState(before, next)) return;
        AfterDockChanged(next, true, true);
    }

    public void ResetSplitter(string? path, bool isColumn)
    {
        if (path is null)
        {
            if (isColumn) SetSplit(0.5, null);
            else SetSplit(null, 0.5);
        }
        else
        {
            SetTreeRatio(path, 0.5);
        }
    }

    public void FloatWindow(string id, RectF? rect = null)
    {
        var before = Dock.Value;
        var next = DockEngine.Float(before, id, rect);
        if (SameDockState(before, next)) return;
        AfterDockChanged(next, true, true);
    }

    public void MoveWindow(string id, double x, double y)
    {
        var before = Dock.Value;
        var next = DockEngine.MoveFloating(before, id, x, y);
        if (ReferenceEquals(before, next)) return;
        ApplyDockState(next, false);
    }

    public void ResizeWindow(string id, double w, double h)
    {
        var before = Dock.Value;
        var next = DockEngine.ResizeFloating(before, id, w, h);
        if (ReferenceEquals(before, next)) return;
        ApplyDockState(next, false);
    }

    public void FocusTool(string tool)
    {
        if (IsToolDetached(tool))
        {
            ActivateDetachedTool(tool);
            return;
        }
        if (RightOpen.Value && RightTool.Value == tool) return;
        RightOpen.Value = true;
        RightTool.Value = tool;
        SavePrefs();
    }

    public void ToggleTool(string tool)
    {
        if (IsToolDetached(tool))
        {
            ActivateDetachedTool(tool);
            return;
        }
        if (RightOpen.Value && RightTool.Value == tool && !BottomOpen.Value)
        {
            RightOpen.Value = false;
        }
        else
        {
            RightOpen.Value = true;
            RightTool.Value = tool;
        }
        SavePrefs();
    }

    public void ToggleRight() { RightOpen.Value = !RightOpen.Value; SavePrefs(); }

    public void ToggleBottom()
    {
        if (IsToolDetached("terminal"))
        {
            ActivateDetachedTool("terminal");
            return;
        }
        BottomOpen.Value = !BottomOpen.Value;
        SavePrefs();
    }

    public void ToggleSidebar() { SidebarOpen.Value = !SidebarOpen.Value; SavePrefs(); }

    public void SetToolPanel(string tool)
    {
        if (IsToolDetached(tool))
        {
            ActivateDetachedTool(tool);
            return;
        }
        RightOpen.Value = true;
        RightTool.Value = tool;
        SavePrefs();
    }

    /// <summary>工具标识 → 可停靠窗口类型 / 标题 / 强调色（右侧弹出与拖出共用）。</summary>
    public static bool TryGetToolWindow(string? tool, out WindowKind kind, out string title, out string accent)
    {
        switch (tool)
        {
            case "git":
                kind = WindowKind.Git; title = "Git 分支与改动"; accent = "orange"; return true;
            case "changes":
                kind = WindowKind.Changes; title = "文件改动"; accent = "cyan"; return true;
            case "files":
                kind = WindowKind.Files; title = "工作区文件"; accent = "blue"; return true;
            case "agents":
                kind = WindowKind.Agents; title = "代理协作"; accent = "pink"; return true;
            case "extensions":
                kind = WindowKind.Extensions; title = "扩展中心"; accent = "violet"; return true;
            case "tools":
                kind = WindowKind.Tools; title = "工具索引"; accent = "teal"; return true;
            case "usage":
                kind = WindowKind.Usage; title = "Token 用量"; accent = "indigo"; return true;
            case "terminal":
                kind = WindowKind.Terminal; title = "命令面板"; accent = "green"; return true;
            default:
                kind = default; title = string.Empty; accent = string.Empty; return false;
        }
    }

    public void PopOutTool(string tool)
    {
        if (!TryGetToolWindow(tool, out var kind, out string title, out string accent)) return;
        if (IsToolDetached(tool))
        {
            ActivateDetachedTool(tool);
            return;
        }
        string id = DockEngine.ToolId(kind);
        if (Dock.Value.Find(id) is not null)
        {
            FocusWindow(id);
            return;
        }
        var next = DockEngine.OpenTool(Dock.Value, kind, title, accent);
        AfterDockChanged(next, false, true);
        SavePrefs();
    }

    public void ResetLayout()
    {
        DockState next;
        if (Session("demo-auth") is not null && Session("demo-worktree") is not null)
        {
            next = DockEngine.CreateDemoLayout("demo-auth", "demo-worktree");
            ActiveChatId.Value = "demo-auth";
        }
        else if (Session(ActiveChatId.Value) is { } active)
        {
            next = DockEngine.Open(DockState.Empty, active.WindowId, WindowKind.Chat, active.Title.Value, active.Accent, active.Id);
        }
        else if (Sessions.Value.FirstOrDefault(s => !s.Archived.Value) is { } first)
        {
            ActiveChatId.Value = first.Id;
            next = DockEngine.Open(DockState.Empty, first.WindowId, WindowKind.Chat, first.Title.Value, first.Accent, first.Id);
        }
        else
        {
            ActiveChatId.Value = string.Empty;
            next = DockState.Empty;
        }
        AfterDockChanged(next, false, true);
        RightOpen.Value = true;
        RightTool.Value = "changes";
        BottomOpen.Value = false;
        SavePrefs();
        ShowToast("已恢复默认工作台布局", "ok");
    }

    // ---------------------------------------------------------------- start args (screenshots / deep links)

    public void ApplyStartArgs(string[] args)
    {
        bool previousSuppress = _suppressLayoutHistory;
        _suppressLayoutHistory = true;
        try
        {
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string? val = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[i + 1] : null;
            switch (a)
            {
                case "--dark": Dark.Value = true; NotifyWindowShellChanged(); break;
                case "--light": Dark.Value = false; NotifyWindowShellChanged(); break;
                case "--no-right": RightOpen.Value = false; break;
                case "--right": RightOpen.Value = true; break;
                case "--bottom": BottomOpen.Value = true; break;
                case "--sidebar": SidebarOpen.Value = true; break;
                case "--no-sidebar": SidebarOpen.Value = false; break;
                case "--tool" when val is not null:
                    RightOpen.Value = true;
                    RightTool.Value = val;
                    break;
                case "--layout" when val is not null:
                    var layout = val.ToLowerInvariant() switch
                    {
                        "single" => StageLayout.Single,
                        "cols2" => StageLayout.Columns2,
                        "rows2" => StageLayout.Rows2,
                        "cols3" => StageLayout.Columns3,
                        "left-stack" => StageLayout.LeftStackRight,
                        "left-right-stack" => StageLayout.LeftRightStack,
                        "quad" => StageLayout.Quad,
                        _ => (StageLayout?)null,
                    };
                    if (layout is { } l) Dock.Value = DockEngine.ApplyLayout(Dock.Value, l);
                    break;
                case "--scene" when val is not null:
                    ApplyScene(val);
                    break;
                case "--fresh": ResetOnboarding(CanShowOnboardingGuide); FocusMode.Value = false; break;
                case "--skip-onboarding": SkipOnboarding(); break;
                case "--workspace" or "--project" when val is not null:
                    OpenProjectFromStartArgs(val);
                    break;
                case "--active" when val is not null && Session(val) is not null:
                    OpenChat(val);
                    break;
                case "--detach-session" when val is not null:
                    if (Session(val) is { } detachTarget) DetachSession(detachTarget.Id);
                    else if (string.Equals(val, "new", StringComparison.OrdinalIgnoreCase))
                    {
                        var created = NewSession();
                        DetachSession(created.Id);
                    }
                    break;
                case "--detach-tool" when val is not null:
                    if (TryGetToolWindow(val, out _, out _, out _)) DetachTool(val);
                    break;
                case "--demo": break;
                case "--settings": Dialog.Value = "settings"; break;
                case "--help": Dialog.Value = "help"; break;
            }
        }
        }
        finally
        {
            _suppressLayoutHistory = previousSuppress;
            _layoutHistory.Clear();
            RefreshLayoutHistoryState();
        }
    }

    /// <summary>截图 / 分享链接用的预设场景（参数 --scene quad|float|terminal）。</summary>
    void ApplyScene(string scene)
    {
        switch (scene.ToLowerInvariant())
        {
            case "quad":
                if (Session("demo-review") is { } review) OpenChat(review.Id);
                PopOutTool("git");
                ApplyLayout(StageLayout.Quad);
                break;
            case "float":
                PopOutTool("usage");
                MoveWindow(DockEngine.ToolId(WindowKind.Usage), 0.46, 0.34);
                ResizeWindow(DockEngine.ToolId(WindowKind.Usage), 0.46, 0.56);
                RightOpen.Value = false;
                break;
            case "terminal":
                if (Session("demo-review") is { } review2) OpenChat(review2.Id);
                RightOpen.Value = true;
                RightTool.Value = "git";
                BottomOpen.Value = true;
                break;
        }
    }

    // ---------------------------------------------------------------- backend / workspace

    public void SetBackend(string id)
    {
        if (Backend(id) is null) return;
        ActiveBackendId.Value = id;
        SavePrefs();
        ShowToast("新会话将使用 " + BackendName(id), "ok");
    }

    public void SwitchSessionBackend(ChatSession s)
    {
        if (s.Status.Value == SessionStatus.Running) return;
        if (s.Items.Value.Count > 0)
        {
            ShowToast("已有对话内容的会话不能切换后端；请新建会话", "warn");
            return;
        }
        var available = Backends.Value.Where(b => b.Installed).ToList();
        if (available.Count <= 1)
        {
            ShowToast(CanRunProcesses
                ? "未检测到其他可用的本机 Agent，请先安装 OpenCode / Claude Code / Codex"
                : "浏览器端仅内置离线演示后端，桌面端可使用真实 Agent", "info");
            return;
        }
        int idx = available.FindIndex(b => b.Id == s.BackendId);
        var next = available[(idx + 1) % available.Count];
        ApplyBackendToSession(s, next);
        ScheduleSaveSessions();
        ShowToast("本会话后端：" + next.Name, "ok");
    }

    void ApplyBackendToSession(ChatSession s, BackendInfo info)
    {
        s.BackendId = info.Id;
        s.BackendLabel.Value = info.Name;
        s.Model.Value = info.IsDemo ? "离线脚本"
            : info.Id == AgentEventParser.BackendOpenCode ? "ACP 连接中…"
            : "CLI 默认模型";
    }

    public Task PickWorkspaceAsync() => AddProjectAsync();

    public void UseDefaultWorkspace()
    {
        string ws = _host?.DefaultWorkspace ?? Environment.CurrentDirectory;
        if (string.IsNullOrWhiteSpace(ws)) ws = Environment.CurrentDirectory;
        OpenProjectFromStartArgs(ws);
        ShowToast("工作区已重置为 " + ws, "ok");
    }

    /// <summary>兼容旧测试 / 演示调用：切换到演示宿主默认工作区。</summary>
    public void UseDemoWorkspace() => UseDefaultWorkspace();

    // ---------------------------------------------------------------- git + terminal

    async Task RefreshGitAsync()
    {
        if (_gitRefreshing)
        {
            _gitRefreshPending = true;
            return;
        }
        _gitRefreshing = true;
        string ws = Workspace.Value;
        try
        {
            GitLoading.Value = true;
            if (_host is null || !_host.CanRunProcesses)
            {
                // 无进程能力宿主（浏览器离线预览 / 无头测试）展示只读演示仓库；真实桌面宿主始终走下面的 git 探测。
                Git.Value = GitCatalog.Demo(ws);
                SyncProjectBranch(ws, Git.Value.IsRepo ? Git.Value.Branch : string.Empty);
                return;
            }
            string raw = await _host.RunShellAsync(GitCatalog.BuildProbeCommand(), ws, null, CancellationToken.None);
            string name = System.IO.Path.GetFileName(ws.TrimEnd('\\', '/'));
            if (string.IsNullOrEmpty(name)) name = ws;
            Git.Value = GitCatalog.Parse(raw, name, ws);
            SyncProjectBranch(ws, Git.Value.IsRepo ? Git.Value.Branch : string.Empty);
        }
        catch (Exception ex)
        {
            Git.Value = new GitSnapshot(ProjectNameOf(ws), ws, false, false, ex.Message, "", "", 0, 0, Array.Empty<GitFile>(), 0, 0, "", Array.Empty<GitCommit>());
        }
        finally
        {
            GitLoading.Value = false;
            _gitRefreshing = false;
            if (_gitRefreshPending)
            {
                _gitRefreshPending = false;
                if (!_disposed) _ = RefreshGitAsync();
            }
        }
    }

    public void RefreshGit()
    {
        _ = RefreshGitAsync();
    }

    static string ProjectNameOf(string path)
    {
        string name = System.IO.Path.GetFileName(path.TrimEnd('\\', '/'));
        return string.IsNullOrEmpty(name) ? path : name;
    }

    public void ClearTerminal() => ClearTerminalOutput();

    void AppendTerm(string kind, string text)
    {
        Terminal.Update(list =>
        {
            var next = new List<TermLine>(list.Count + 1);
            next.AddRange(list);
            int index = list.Count > 0 ? list[^1].Index + 1 : 1;
            next.Add(new TermLine(index, kind, text ?? string.Empty));
            if (next.Count > 400) next.RemoveRange(0, next.Count - 400);
            return next;
        });
    }

    public void RunCommand(string command)
    {
        string cmd = (command ?? string.Empty).Trim();
        if (cmd.Length == 0 || TerminalBusy.Value) return;
        BottomOpen.Value = true;
        AppendTerm("cmd", cmd);
        TerminalBusy.Value = true;
        _ = RunCommandCore(cmd);
    }

    async Task RunCommandCore(string command)
    {
        try
        {
            if (_host is null)
            {
                AppendTerm("err", "当前宿主未初始化");
                return;
            }
            await _host.RunShellAsync(command, Workspace.Value, line => AppendTerm("out", line), CancellationToken.None);
        }
        catch (Exception ex)
        {
            AppendTerm("err", ex.Message);
        }
        finally
        {
            TerminalBusy.Value = false;
            if (command.StartsWith("git", StringComparison.OrdinalIgnoreCase)) _ = RefreshGitAsync();
        }
    }

    // ---------------------------------------------------------------- derived panel data

    /// <summary>当前会话的文件改动聚合：按文件合并同一工具卡片，取信息量最大的一次 Diff。</summary>
    public IReadOnlyList<FileChangeView> CurrentChanges()
    {
        var s = ActiveChat;
        if (s is null) return Array.Empty<FileChangeView>();
        var groups = new Dictionary<string, (int Added, int Removed, int Count, ChatItem Best)>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var it in s.Items.Value)
        {
            if (it.Kind != ItemKind.Tool || string.IsNullOrEmpty(it.Diff) || string.IsNullOrEmpty(it.ToolTitle)) continue;
            string key = it.ToolTitle;
            if (!groups.TryGetValue(key, out var g))
            {
                groups[key] = (it.Added, it.Removed, 1, it);
                order.Add(key);
            }
            else
            {
                var best = (it.Added + it.Removed) > (g.Best.Added + g.Best.Removed) ? it : g.Best;
                groups[key] = (best.Added, best.Removed, g.Count + 1, best);
            }
        }
        return order.Select(k =>
        {
            var g = groups[k];
            return new FileChangeView(k, g.Added, g.Removed, g.Count, g.Best.Diff, g.Best.Tool, g.Best.Language);
        }).ToList();
    }

    /// <summary>Agent Hub 卡片：主对话 Agent + 对话中的子 Agent。</summary>
    public IReadOnlyList<AgentCardView> CurrentAgents()
    {
        var s = ActiveChat;
        if (s is null) return Array.Empty<AgentCardView>();
        var usage = s.Usage.Value;
        var cards = new List<AgentCardView>();
        string status = s.Status.Value switch
        {
            SessionStatus.Running => "运行中",
            SessionStatus.Error => "出错",
            SessionStatus.Idle => "空闲",
            _ => "已完成",
        };
        string tone = s.Status.Value switch
        {
            SessionStatus.Running => "run",
            SessionStatus.Error => "err",
            _ => "ok",
        };
        cards.Add(new AgentCardView(
            "主对话 Agent",
            "主 Agent，" + s.BackendLabel.Value,
            s.Model.Value,
            status, tone,
            "工具 " + SessionSummary.From(s.Items.Value).ToolCalls + " 次，" + usage.Requests + " 次请求",
            usage.InputTokens + usage.CacheRead, usage.OutputTokens + usage.ReasoningTokens,
            usage.Requests, FmtDuration(usage.DurationMs), s.Accent, true));
        foreach (var it in s.Items.Value)
        {
            if (it.Kind != ItemKind.Subagent) continue;
            string st = it.Status switch
            {
                ToolState.Running => "运行中",
                ToolState.Failed => "失败",
                _ => "已完成",
            };
            string tn = it.Status switch
            {
                ToolState.Running => "run",
                ToolState.Failed => "err",
                _ => "ok",
            };
            cards.Add(new AgentCardView(
                it.ToolTitle.Length > 0 ? it.ToolTitle : "子 Agent",
                "子 Agent，并行委派",
                string.IsNullOrEmpty(it.Meta) ? "子任务代理" : it.Meta,
                st, tn,
                Shorten(it.Output.Length > 0 ? it.Output : it.Input, 64),
                it.TokensIn, it.TokensOut, it.TokensIn > 0 ? 1 : 0, FmtDuration(it.DurationMs), "pink", false));
        }
        return cards;
    }

    public SessionSummary SummaryOf(ChatSession s) => SessionSummary.From(s.Items.Value);
}
