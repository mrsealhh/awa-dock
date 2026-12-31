using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using AwaDock.Core;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>
/// 会话管理增强：重命名 / 删除 / 归档 / 导出、全局搜索与命令面板状态。
/// 所有业务规则都落在可无头测试的 Store 方法上，UI 只负责渲染与转发点击。
/// </summary>
public sealed partial class AppStore
{
    // ---------------------------------------------------------------- session ops / overlay state

    public State<string?> SessionMenuId { get; } = new((string?)null);
    public State<string> SessionDialogId { get; } = new(string.Empty);
    public State<string> RenameDraft { get; } = new(string.Empty);

    public State<bool> PaletteOpen { get; } = new(false);
    public State<string> PaletteQuery { get; } = new(string.Empty);
    public State<PaletteMode> PaletteMode { get; } = new(AwaDock.Stores.PaletteMode.Commands);
    public State<int> PaletteMove { get; } = new(0);

    public State<string> ExportSessionId { get; } = new(string.Empty);
    public State<string> ExportFormat { get; } = new("markdown");
    public State<bool> ExportCopied { get; } = new(false);

    int SessionIndex(string id)
    {
        var list = Sessions.Value;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Id == id) return i;
        }
        return -1;
    }

    static string NormalizeSessionTitle(string? title)
    {
        string raw = (title ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
        while (raw.Contains("  ", StringComparison.Ordinal)) raw = raw.Replace("  ", " ", StringComparison.Ordinal);
        return raw.Length <= 80 ? raw : raw[..79] + "…";
    }

    // ---------------------------------------------------------------- rename

    /// <summary>重命名会话：更新会话标题、已打开窗口标题（DockEngine.SetTitle），并安排持久化与轻提示。</summary>
    public bool RenameSession(string id, string? title)
    {
        var s = Session(id);
        if (s is null) return false;
        string next = NormalizeSessionTitle(title);
        if (next.Length == 0)
        {
            ShowToast("会话标题不能为空", "warn");
            return false;
        }
        if (string.Equals(s.Title.Value, next, StringComparison.Ordinal))
        {
            ScheduleSaveSessions();
            return true;
        }
        s.Title.Value = next;
        if (Dock.Value.Find(s.WindowId) is not null)
        {
            Dock.Value = DockEngine.SetTitle(Dock.Value, s.WindowId, next);
            SavePrefs();
        }
        ScheduleSaveSessions();
        ShowToast("已重命名会话：" + next, "ok");
        return true;
    }

    public void OpenRenameDialog(string id)
    {
        var s = Session(id);
        if (s is null) return;
        SessionMenuId.Value = null;
        ClosePalette();
        SessionDialogId.Value = s.Id;
        RenameDraft.Value = s.Title.Value;
        Dialog.Value = "rename";
    }

    public void SetRenameDraft(string? value) => RenameDraft.Value = value ?? string.Empty;

    public bool ConfirmRenameDialog()
    {
        string id = SessionDialogId.Value;
        string draft = RenameDraft.Value;
        bool ok = RenameSession(id, draft);
        if (ok)
        {
            SessionDialogId.Value = string.Empty;
            RenameDraft.Value = string.Empty;
            if (Dialog.Value == "rename") Dialog.Value = null;
        }
        return ok;
    }

    // ---------------------------------------------------------------- delete

    /// <summary>删除会话：先停止运行中的回合并取消待处理权限，再移除会话、关闭窗口、切换下一个有效会话并持久化。</summary>
    public bool DeleteSession(string id)
    {
        var s = Session(id);
        if (s is null) return false;
        int idx = SessionIndex(id);
        string oldTitle = s.Title.Value;
        bool wasActive = ActiveChatId.Value == id || Dock.Value.ActiveId == s.WindowId;

        Stop(s);
        ClearQueuedMessages(s);
        CancelPendingPermissions(s);
        CloseDetachedSession(id);
        ForgetActiveSession(id);
        // 不在此处 Dispose CTS：运行中的回合仍持有其 Token，由 RunTurnAsync finally 发现
        // ReferenceEquals(s.Cts, cts) 后统一取消/释放，避免 ObjectDisposedException。
        if (s.Status.Value == SessionStatus.Running) s.Status.Value = SessionStatus.Idle;

        var remaining = Sessions.Value.Where(x => x.Id != id).ToList();
        Sessions.Value = remaining;
        RemoveSessionPin(id);

        if (Dock.Value.Find(s.WindowId) is not null)
        {
            Dock.Value = DockEngine.Close(Dock.Value, s.WindowId);
            SavePrefs();
        }

        if (SessionMenuId.Value == id) SessionMenuId.Value = null;
        if (SessionDialogId.Value == id && Dialog.Value is "rename" or "delete" or "export")
        {
            SessionDialogId.Value = string.Empty;
            Dialog.Value = null;
        }
        if (ExportSessionId.Value == id) ExportSessionId.Value = string.Empty;

        if (wasActive)
        {
            SwitchToNextAfterRemoval(id, idx);
        }
        else
        {
            if (Dock.Value.Active is { Kind: WindowKind.Chat } aw && Session(aw.RefId) is not null)
                ActiveChatId.Value = aw.RefId;
        }

        ScheduleSaveSessions();
        ShowToast("已删除会话：" + oldTitle, "ok");
        return true;
    }

    public void OpenDeleteDialog(string id)
    {
        var s = Session(id);
        if (s is null) return;
        SessionMenuId.Value = null;
        ClosePalette();
        SessionDialogId.Value = s.Id;
        Dialog.Value = "delete";
    }

    public bool ConfirmDeleteDialog()
    {
        string id = SessionDialogId.Value;
        bool ok = DeleteSession(id);
        SessionDialogId.Value = string.Empty;
        if (Dialog.Value == "delete") Dialog.Value = null;
        return ok;
    }

    void SwitchToNextAfterRemoval(string excludeId, int removedIndex)
    {
        var next = PickNextVisibleSession(excludeId, removedIndex);
        if (next is null)
        {
            ActiveChatId.Value = string.Empty;
            SavePrefs();
            return;
        }
        ActiveChatId.Value = next.Id;
        OpenChat(next.Id);
    }

    ChatSession? PickNextVisibleSession(string excludeId, int removedIndex)
    {
        var all = Sessions.Value;
        ChatSession? first = null;
        ChatSession? after = null;
        for (int i = 0; i < all.Count; i++)
        {
            var c = all[i];
            if (c.Id == excludeId || c.Archived.Value) continue;
            if (first is null) first = c;
            if (i >= removedIndex)
            {
                after = c;
                break;
            }
        }
        return after ?? first;
    }

    // ---------------------------------------------------------------- archive / unarchive

    public bool ArchiveSession(string id)
    {
        var s = Session(id);
        if (s is null) return false;
        if (s.Archived.Value) return false;
        int idx = SessionIndex(id);
        bool wasActive = ActiveChatId.Value == id || Dock.Value.ActiveId == s.WindowId;
        ClearQueuedMessages(s);
        s.Archived.Value = true;
        CloseDetachedSession(id);
        ForgetActiveSession(id);

        if (Dock.Value.Find(s.WindowId) is not null)
        {
            Dock.Value = DockEngine.Close(Dock.Value, s.WindowId);
            SavePrefs();
        }
        if (SessionMenuId.Value == id) SessionMenuId.Value = null;

        if (wasActive)
        {
            SwitchToNextAfterRemoval(id, idx);
        }
        else
        {
            if (Dock.Value.Active is { Kind: WindowKind.Chat } aw && Session(aw.RefId) is { Archived.Value: false })
                ActiveChatId.Value = aw.RefId;
        }

        ScheduleSaveSessions();
        ShowToast("已归档会话：" + s.Title.Value, "ok");
        return true;
    }

    public bool UnarchiveSession(string id)
    {
        var s = Session(id);
        if (s is null) return false;
        if (!s.Archived.Value) return false;
        s.Archived.Value = false;
        Sessions.Value = Sessions.Value.ToArray();
        if (SessionMenuId.Value == id) SessionMenuId.Value = null;
        ScheduleSaveSessions();
        ShowToast("已取消归档：" + s.Title.Value, "ok");
        return true;
    }

    public int ArchivedCount()
    {
        int n = 0;
        foreach (var s in Sessions.Value) if (s.Archived.Value) n++;
        return n;
    }

    public IReadOnlyList<ChatSession> ArchivedSessions() =>
        Sessions.Value.Where(s => s.Archived.Value).ToList();

    public void ToggleShowArchived()
    {
        ShowArchived.Value = !ShowArchived.Value;
        SavePrefs();
    }

    public void ToggleSessionMenu(string id)
    {
        SessionMenuId.Value = SessionMenuId.Value == id ? null : id;
    }

    public void CloseSessionMenu() => SessionMenuId.Value = null;

    // ---------------------------------------------------------------- export

    public SessionExportData BuildExportData(ChatSession s, string? exportedAt = null)
    {
        string status = s.Status.Value switch
        {
            SessionStatus.Running => "running",
            SessionStatus.Error => "error",
            SessionStatus.Idle => "idle",
            _ => "done",
        };
        string at = exportedAt ?? DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
        return new SessionExportData(
            s.Id,
            s.Title.Value,
            s.BackendLabel.Value,
            s.Model.Value,
            s.Workspace.Value,
            s.Branch.Value,
            s.CreatedLabel.Value,
            status,
            s.Usage.Value,
            s.Items.Value,
            at);
    }

    public void OpenExportDialog(string sessionId)
    {
        if (Session(sessionId) is null) return;
        SessionMenuId.Value = null;
        ClosePalette();
        ExportSessionId.Value = sessionId;
        ExportFormat.Value = "markdown";
        ExportCopied.Value = false;
        SessionDialogId.Value = sessionId;
        Dialog.Value = "export";
    }

    public void SetExportFormat(string? format)
    {
        string next = string.Equals(format, "json", StringComparison.OrdinalIgnoreCase) ? "json" : "markdown";
        if (ExportFormat.Value == next) return;
        ExportFormat.Value = next;
        ExportCopied.Value = false;
    }

    public string CurrentExportText()
    {
        var s = Session(ExportSessionId.Value);
        if (s is null) return string.Empty;
        var data = BuildExportData(s);
        return ExportFormat.Value == "json" ? SessionExport.ExportJson(data) : SessionExport.ExportMarkdown(data);
    }

    public void MarkExportCopied(bool ok)
    {
        ExportCopied.Value = ok;
        if (ok) ShowToast("已复制导出内容到剪贴板", "ok");
        else ShowToast("无法访问剪贴板，请手动选择文本复制", "warn");
    }

    // ---------------------------------------------------------------- global search

    public IReadOnlyList<SessionSearchDoc> SearchDocs() =>
        Sessions.Value.Select(s => new SessionSearchDoc(
            s.Id,
            s.Title.Value,
            s.Workspace.Value,
            s.Branch.Value,
            s.Items.Value,
            s.Commands.Value,
            s.Archived.Value)).ToList();

    public IReadOnlyList<SessionSearchHit> SearchSessions(string? query, int maxResults = 40) =>
        SessionSearch.Search(SearchDocs(), query, maxResults);

    public IReadOnlyList<SessionSearchHit> SearchResults() => SearchSessions(PaletteQuery.Value);

    public IReadOnlyList<ChatSession> RecentSessions()
    {
        var list = Sessions.Value.Where(s => !s.Archived.Value).ToList();
        string activeId = ActiveChatId.Value;
        var active = list.FirstOrDefault(s => s.Id == activeId);
        if (active is not null)
        {
            list.Remove(active);
            list.Insert(0, active);
        }
        return list.Take(6).ToList();
    }

    public bool OpenSessionFromPalette(string sessionId)
    {
        var s = Session(sessionId);
        if (s is null) return false;
        ClosePalette();
        if (s.Archived.Value) UnarchiveSession(s.Id);
        OpenChat(s.Id);
        return true;
    }

    public bool ActivateSearchHit(SessionSearchHit hit)
    {
        if (hit is null) return false;
        return OpenSessionFromPalette(hit.SessionId);
    }

    // ---------------------------------------------------------------- command palette

    public void OpenPalette(PaletteMode mode)
    {
        SessionMenuId.Value = null;
        CancelWorkspaceSearch();
        PaletteMode.Value = mode;
        PaletteQuery.Value = string.Empty;
        PaletteMove.Value = 0;
        PaletteOpen.Value = true;
        if (mode == AwaDock.Stores.PaletteMode.Files) _ = EnsureWorkspaceFilesLoadedAsync();
    }

    public void ClosePalette()
    {
        if (!PaletteOpen.Value && PaletteQuery.Value.Length == 0) return;
        if (PaletteMode.Value == AwaDock.Stores.PaletteMode.Files) CancelWorkspaceSearch();
        PaletteOpen.Value = false;
        PaletteQuery.Value = string.Empty;
        PaletteMove.Value = 0;
    }

    public void TogglePalette(PaletteMode mode)
    {
        if (PaletteOpen.Value && PaletteMode.Value == mode)
        {
            ClosePalette();
            return;
        }
        OpenPalette(mode);
    }

    public void SetPaletteQuery(string? query)
    {
        PaletteQuery.Value = query ?? string.Empty;
        PaletteMove.Value = 0;
        if (PaletteOpen.Value && PaletteMode.Value == AwaDock.Stores.PaletteMode.Files)
            _ = SearchWorkspaceContentAsync(PaletteQuery.Value);
    }

    static readonly PaletteCommand[] AllPaletteCommands =
    [
        new("session.new", "新建会话", "创建一个空白会话并打开窗口", "会话", "plus", "new session create xinjian huihua"),
        new("session.fork", "创建分支会话", "复制当前会话历史，用于尝试不同方案", "会话", "git-branch", "fork branch duplicate copy fenzhi fencha"),
        new("session.rename", "重命名当前会话", "修改当前会话标题", "会话", "pencil", "rename title chongmingming biaoti"),
        new("session.export", "导出当前会话", "导出为 Markdown 或 JSON 并复制", "会话", "arrow-up-right", "export markdown json daochu"),
        new("session.archive", "归档当前会话", "从侧栏隐藏，可随时取消归档", "会话", "layers", "archive gui dang guidang"),
        new("session.delete", "删除当前会话", "停止运行并删除会话（需确认）", "会话", "trash", "delete remove shanchu"),
        new("session.retry", "重试上轮请求", "重新发送上轮提示词并继续会话", "会话", "refresh", "retry last turn request chongshi shanglu qingqiu"),
        new("session.reconnect", "重新连接当前会话", "重新连接 ACP 会话并检查连接状态", "会话", "activity", "reconnect connection resume relink chonglian jieshu"),
        new("session.archived-toggle", "显示 / 隐藏已归档会话", "切换侧栏归档分组", "会话", "clock", "archived gui dang guidang"),

        new("theme.toggle", "切换主题（浅色 / 深色）", "在浅色晴空与深色午夜之间切换", "外观", "sun", "theme dark light zhuti shense qianse"),
        new("layout.reset", "恢复默认布局", "回到左右并排双会话 + 右侧改动面板", "外观", "refresh", "reset layout default huifu moren buju"),
        new("layout.undo", "撤销布局", "回到上一步布局（Ctrl+Z）", "布局", "undo", "undo layout history ctrl z chexiao buju", "Ctrl Z"),
        new("layout.redo", "重做布局", "恢复刚撤销的布局（Ctrl+Shift+Z / Ctrl+Y）", "布局", "redo", "redo layout history ctrl shift z y chongzuo buju", "Ctrl Shift Z"),

        new("layout.single", "切换布局：单窗", "把可见窗口放入单个分区", "布局", "layout-single", "layout single danchuang buju"),
        new("layout.cols2", "切换布局：左右分屏", "两列并排", "布局", "layout-cols2", "layout columns2 split zuoyou pingmu buju"),
        new("layout.quad", "切换布局：四宫格", "四象限网格", "布局", "layout-quad", "layout quad grid siquad sigongge buju"),
        new("layout.cols3", "切换布局：三列", "三列并排", "布局", "layout-cols3", "layout columns3 three sanlie buju"),
        new("layout.left-stack", "切换布局：左一右二", "左侧单窗，右侧上下两窗", "布局", "layout-left-stack", "layout left stack zuoyi youer buju"),
        new("layout.left-right-stack", "切换布局：左二右一", "左侧上下两窗，右侧单窗", "布局", "layout-left-right-stack", "layout right stack zuoer youyi buju"),
        new("layout.rows2", "切换布局：上下分屏", "两行上下排列", "布局", "layout-rows2", "layout rows2 split shangxia pingmu buju"),
        new("layout.arrange", "整理窗口（按可见数自动排布）", "自动选择最合适的布局模板", "布局", "arrange", "arrange tile zhengli buju"),
        new("view.focus", "切换专注模式", "隐藏外围面板，聚焦舞台（Esc 退出）", "布局", "maximize", "focus zen smoke simple clean simplify zhuanshu jianjie zhuanzhu pingmu"),
        new("view.compact", "切换紧凑界面", "压缩间距与字号以显示更多内容", "布局", "list-checks", "compact density simple concise jin cou jincou jiandian jingmi"),

        new("window.next", "切换到下一个舞台窗口", "在可见舞台窗口之间循环切换（Ctrl+Tab）", "窗口", "chevron-right", "window next switch cycle tab ctrl tab chuangkou qiehuan", "Ctrl Tab"),
        new("window.prev", "切换到上一个舞台窗口", "按相反方向循环切换舞台窗口（Ctrl+Shift+Tab）", "窗口", "panel-left", "window prev previous switch cycle tab ctrl shift tab chuangkou qiehuan", "Ctrl Shift Tab"),
        new("window.corner.tl", "窗口贴靠：左上角", "把主窗口移到当前屏幕工作区的左上角", "窗口", "corner-tl", "window dock corner pin top left tl chuangkou tingkao zuoshangjiao"),
        new("window.corner.tr", "窗口贴靠：右上角", "把主窗口移到当前屏幕工作区的右上角", "窗口", "corner-tr", "window dock corner pin top right tr chuangkou tingkao youshangjiao"),
        new("window.corner.bl", "窗口贴靠：左下角", "把主窗口移到当前屏幕工作区的左下角", "窗口", "corner-bl", "window dock corner pin bottom left bl chuangkou tingkao zuoxiajiao"),
        new("window.corner.br", "窗口贴靠：右下角", "把主窗口移到当前屏幕工作区的右下角", "窗口", "corner-br", "window dock corner pin bottom right br chuangkou tingkao youxiajiao"),
        new("window.corner.clear", "取消窗口停靠", "保留当前位置，不再自动贴靠屏幕角落", "窗口", "pin-off", "window undock clear corner none quxiao tingkao chuangkou"),
        new("window.topmost", "切换窗口置顶", "让 AwaDock 始终显示在其他窗口之前", "窗口", "pin", "window topmost pin always on top zhidin chuangkou zhi ding"),
        new("window.style.mica", "窗口外观：云母玻璃", "使用 Windows 11 云母材质，不支持时自动回退纯色", "窗口", "window-mica", "window style appearance mica glass backdrop yunmu boling chuangkou wai guan"),
        new("window.style.acrylic", "窗口外观：亚克力", "使用半透明亚克力材质，不支持时自动回退纯色", "窗口", "window-acrylic", "window style appearance acrylic frosted backdrop yake li chuangkou wai guan"),
        new("window.style.solid", "窗口外观：经典纯色", "使用不透明纯色背景，兼容所有系统", "窗口", "window-solid", "window style appearance solid opaque classic backdrop chunse chuangkou wai guan"),

        new("tool.changes", "打开右侧：文件改动", "查看当前会话涉及的文件改动与 Diff", "工具", "file-diff", "tool changes right panel gai dong"),
        new("tool.git", "打开右侧：Git 工作区", "分支、状态、暂存与提交", "工具", "git-branch", "tool git right panel gongzuo qu"),
        new("tool.files", "打开右侧：工作区文件", "浏览与预览工作区文件", "工具", "folder", "tool files right panel wenjian"),
        new("tool.agents", "打开右侧：Agent Hub", "主 Agent 与子 Agent 协作视图", "工具", "bot", "tool agents right panel daili"),
        new("tool.usage", "打开右侧：Token 用量", "当前会话与全部会话的用量统计", "工具", "bar-chart", "tool usage right panel token yongliang"),
        new("terminal.toggle", "切换底部终端面板", "展开或收起底部命令终端", "工具", "terminal", "terminal bottom panel zhongduan mingling"),
        new("terminal.focus", "聚焦底部终端", "展开底部终端并聚焦输入行（Ctrl+`）", "工具", "terminal", "terminal focus bottom panel ctrl backtick zhongduan", "Ctrl `"),
        new("git.refresh", "刷新 Git 状态", "重新读取当前工作区的 Git 快照", "工具", "git-branch", "refresh git status shuaxin"),
        new("files.refresh", "刷新工作区文件", "重新读取工作区文件列表", "工具", "refresh", "refresh files workspace shuaxin wenjian"),
        new("workspace.pick", "聚焦工作区选择器", "选择本机工作区文件夹", "工具", "folder-open", "workspace picker switch folder gongzuo qu xuanze"),

        new("editor.save", "保存当前编辑标签", "保存文件编辑器内当前打开的标签（Ctrl+S）", "文件", "file-text", "save file editor current tab ctrl s baocun bianji biaoqian", "Ctrl S"),
        new("editor.saveAll", "保存全部文件", "保存所有已修改的文件标签（Ctrl+Shift+S）", "文件", "files", "save all files editor ctrl shift s baocun quanbu", "Ctrl Shift S"),

        new("settings.open", "打开设置与关于", "主题、布局、后端与更新设置", "应用", "settings", "settings preferences shezhi guanyu"),
        new("help.open", "打开帮助与快捷键", "查看键盘快捷键中心与使用提示", "应用", "info", "help shortcuts f1 keyboard shortcuts bangzhu kuaijiejian kuaijie jian zhongxin 快捷键中心", "F1"),
    ];

    public IReadOnlyList<PaletteCommand> PaletteCommands() => AllPaletteCommands;

    public IReadOnlyList<PaletteCommand> FilteredPaletteCommands()
    {
        string query = (PaletteQuery.Value ?? string.Empty).Trim();
        if (query.Length == 0) return AllPaletteCommands;
        var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var list = new List<PaletteCommand>();
        foreach (var cmd in AllPaletteCommands)
        {
            string haystack = cmd.Title + " " + cmd.Hint + " " + cmd.Group + " " + cmd.Keywords + " " + cmd.Id + " " + cmd.Shortcut;
            bool ok = true;
            foreach (var token in tokens)
            {
                if (haystack.IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0) { ok = false; break; }
            }
            if (ok) list.Add(cmd);
        }
        if (list.Count == 0) return list;

        // 最近使用的匹配命令优先排序，其余保持命令表顺序；每个 Id 只出现一次。
        var recent = RecentPaletteCommands();
        if (recent.Count == 0) return list;
        var ordered = new List<PaletteCommand>(list.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var recentCmd in recent)
        {
            if (!seen.Add(recentCmd.Id)) continue;
            if (list.Any(m => string.Equals(m.Id, recentCmd.Id, StringComparison.Ordinal)))
                ordered.Add(recentCmd);
        }
        foreach (var cmd in list)
        {
            if (seen.Add(cmd.Id)) ordered.Add(cmd);
        }
        return ordered;
    }

    public IReadOnlyList<PaletteCommand> QuickPaletteCommands()
    {
        string[] ids = ["session.new", "theme.toggle", "session.export", "layout.reset", "settings.open"];
        var list = new List<PaletteCommand>();
        foreach (string id in ids)
        {
            foreach (var cmd in AllPaletteCommands)
            {
                if (cmd.Id == id) { list.Add(cmd); break; }
            }
        }
        return list;
    }

    public void OpenRightTool(string tool)
    {
        SetToolPanel(tool);
        if (tool == "files") _ = EnsureWorkspaceFilesLoadedAsync();
    }

    /// <summary>执行命令面板命令（按 Id 分发）；任何命令执行后都会关闭面板，成功执行的命令记入最近使用。</summary>
    public bool ExecutePaletteCommand(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        if (!IsPaletteCommandEnabled(id)) return false;
        ClosePalette();
        bool ok = ExecutePaletteCommandCore(id);
        if (ok) RecordRecentPaletteCommand(id);
        return ok;
    }

    bool ExecutePaletteCommandCore(string id)
    {
        switch (id)
        {
            case "session.new":
                NewSession();
                return true;
            case "session.fork":
                if (ActiveChat is { } forkSource)
                {
                    ForkSessionFromEnd(forkSource.Id);
                    return true;
                }
                ShowToast(T("toast.session.fork.empty"), "info");
                return false;
            case "session.rename":
                if (ActiveChat is { } rs) { OpenRenameDialog(rs.Id); return true; }
                ShowToast("当前没有可重命名的会话", "info");
                return false;
            case "session.export":
                if (ActiveChat is { } es) { OpenExportDialog(es.Id); return true; }
                ShowToast("当前没有可导出的会话", "info");
                return false;
            case "session.archive":
                if (ActiveChat is { } ars && !ars.Archived.Value) { ArchiveSession(ars.Id); return true; }
                ShowToast("当前没有可归档的会话", "info");
                return false;
            case "session.delete":
                if (ActiveChat is { } ds) { OpenDeleteDialog(ds.Id); return true; }
                ShowToast("当前没有可删除的会话", "info");
                return false;
            case "session.retry":
                if (ActiveChat is { } retrySession)
                {
                    _ = RetryLastTurnAsync(retrySession);
                    return true;
                }
                ShowToast(T("chat.recovery.retry.empty"), "info");
                return false;
            case "session.reconnect":
                if (ActiveChat is { } reconnectSession)
                {
                    _ = ReconnectSessionAsync(reconnectSession);
                    return true;
                }
                ShowToast(T("chat.recovery.reconnect.demo"), "info");
                return false;
            case "session.archived-toggle":
                ToggleShowArchived();
                return true;
            case "theme.toggle":
                ToggleTheme();
                return true;
            case "layout.reset":
                ResetLayout();
                return true;
            case "layout.undo":
                return UndoLayout();
            case "layout.redo":
                return RedoLayout();
            case "layout.single":
                ApplyLayout(StageLayout.Single);
                return true;
            case "layout.cols2":
                ApplyLayout(StageLayout.Columns2);
                return true;
            case "layout.quad":
                ApplyLayout(StageLayout.Quad);
                return true;
            case "layout.cols3":
                ApplyLayout(StageLayout.Columns3);
                return true;
            case "layout.left-stack":
                ApplyLayout(StageLayout.LeftStackRight);
                return true;
            case "layout.left-right-stack":
                ApplyLayout(StageLayout.LeftRightStack);
                return true;
            case "layout.rows2":
                ApplyLayout(StageLayout.Rows2);
                return true;
            case "layout.arrange":
                ArrangeAll();
                return true;
            case "view.focus":
                ToggleFocusMode();
                return true;
            case "view.compact":
                ToggleCompactMode();
                return true;
            case "window.next":
                return CycleStageWindow(1);
            case "window.prev":
                return CycleStageWindow(-1);
            case "window.corner.tl":
                SetWindowCorner(WindowCornerTopLeft);
                return true;
            case "window.corner.tr":
                SetWindowCorner(WindowCornerTopRight);
                return true;
            case "window.corner.bl":
                SetWindowCorner(WindowCornerBottomLeft);
                return true;
            case "window.corner.br":
                SetWindowCorner(WindowCornerBottomRight);
                return true;
            case "window.corner.clear":
                SetWindowCorner(WindowCornerNone);
                return true;
            case "window.topmost":
                ToggleWindowTopmost();
                return true;
            case "window.style.mica":
                SetWindowStyle(WindowStyleMica);
                return true;
            case "window.style.acrylic":
                SetWindowStyle(WindowStyleAcrylic);
                return true;
            case "window.style.solid":
                SetWindowStyle(WindowStyleSolid);
                return true;
            case "tool.changes":
                OpenRightTool("changes");
                return true;
            case "tool.git":
                OpenRightTool("git");
                return true;
            case "tool.files":
                OpenRightTool("files");
                return true;
            case "tool.agents":
                OpenRightTool("agents");
                return true;
            case "tool.usage":
                OpenRightTool("usage");
                return true;
            case "terminal.toggle":
                ToggleBottom();
                return true;
            case "terminal.focus":
                FocusTerminal();
                return true;
            case "git.refresh":
                RefreshGit();
                return true;
            case "files.refresh":
                _ = RefreshWorkspaceFilesAsync();
                return true;
            case "workspace.pick":
                _ = PickWorkspaceAsync();
                return true;
            case "editor.save":
                _ = SaveEditAsync();
                return true;
            case "editor.saveAll":
                _ = SaveAllFilesAsync();
                return true;
            case "settings.open":
                OpenDialog("settings");
                return true;
            case "help.open":
                OpenHelpDialog();
                return true;
            default:
                return false;
        }
    }
}
