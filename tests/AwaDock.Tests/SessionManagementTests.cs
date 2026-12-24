using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Pages;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.Platform;
using AwAUI.UI;
using Xunit;

namespace AwaDock.Tests;

public sealed class SessionManagementTests
{
    static (UIRoot Root, AppStore Store, MainView View) Mount(PreferencesStore? prefs = null, Action<AppStore>? before = null)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(prefs, new DemoHostServices("Headless"));
        before?.Invoke(store);
        var root = new UIRoot();
        var view = new MainView { Store = store };
        root.Mount(view);
        Frames(root, 3);
        return (root, store, view);
    }

    static void Frames(UIRoot root, int count = 3)
    {
        for (int i = 0; i < count; i++) root.RunFrame();
    }

    static IEnumerable<Element> All(Element root)
    {
        foreach (var child in root.ElementChildren)
        {
            yield return child;
            foreach (var d in All(child)) yield return d;
        }
    }

    static List<Element> ByClass(Element root, string cls) => All(root).Where(e => e.Classes.Contains(cls)).ToList();
    static List<Element> ByClass(UIRoot root, string cls) => ByClass(root.RootElement, cls);
    static Element One(UIRoot root, string cls) => Assert.Single(ByClass(root, cls));

    static string TreeText(UIRoot root) => TreeText(root.RootElement);
    static string TreeText(Element root)
    {
        var sb = new StringBuilder();
        void Walk(Element e)
        {
            if (e.IsTextNode || e.ElementChildren.Count == 0) sb.AppendLine(e.TextContent);
            foreach (var c in e.ElementChildren) Walk(c);
        }
        Walk(root);
        return sb.ToString();
    }

    static bool Click(UIRoot root, Element el)
    {
        bool ok = root.Input.DispatchClick(el);
        Frames(root, 3);
        return ok;
    }

    static Element SessionRowWith(UIRoot root, string text) =>
        ByClass(root, "sess-row").First(r => TreeText(r).Contains(text, StringComparison.Ordinal));

    static void PressKey(UIRoot root, PhysicalKey key, KeyModifiers modifiers, string logical)
    {
        var ev = new RawKeyEvent(RawKeyEventType.Down, key, modifiers, false, 0, TimeSpan.Zero, logical);
        root.Input.DispatchKey(in ev, logical);
        Frames(root, 3);
    }

    // ---------------------------------------------------------------- rename

    [Fact]
    public void Rename_FromSidebarMenu_UpdatesTitleDockWindowAndPersistence()
    {
        var prefs = new MemoryPreferencesStore();
        var (root, store, _) = Mount(prefs);
        var oldTitle = store.Session("demo-auth")!.Title.Value;

        var row = SessionRowWith(root, oldTitle);
        Assert.True(Click(root, Assert.Single(ByClass(row, "sess-more-btn"))));
        Assert.Equal("demo-auth", store.SessionMenuId.Value);
        Assert.True(Click(root, One(root, "menu-rename")));

        Assert.Equal("rename", store.Dialog.Value);
        Assert.Contains("重命名会话", TreeText(root));
        Assert.Single(ByClass(root, "rename-input"));
        Assert.Contains("重命名会话", TreeText(root));

        store.SetRenameDraft("登录 Token 修复流程");
        Frames(root);
        Assert.True(Click(root, One(root, "rename-confirm")));

        const string newTitle = "登录 Token 修复流程";
        var session = store.Session("demo-auth")!;
        Assert.Equal(newTitle, session.Title.Value);
        Assert.Equal(newTitle, store.Dock.Value.Find(session.WindowId)!.Title);
        Assert.Null(store.Dialog.Value);
        Assert.Contains("重命名", store.Toast.Value);
        Assert.Contains(newTitle, TreeText(root));

        store.FlushSessions();
        string saved = prefs.GetString(AppStore.SessionsPreferenceKey, string.Empty) ?? string.Empty;
        Assert.False(string.IsNullOrWhiteSpace(saved));
        var restored = new AppStore { SkipDemoDelay = true };
        restored.AttachPreferences(prefs, new DemoHostServices("Headless"));
        Assert.Equal(newTitle, restored.Session("demo-auth")!.Title.Value);
        Assert.NotEqual(oldTitle, restored.Session("demo-auth")!.Title.Value);
    }

    [Fact]
    public void Rename_RejectsEmptyTitle_AndCancelLeavesOriginal()
    {
        var (root, store, _) = Mount();
        var original = store.Session("demo-auth")!.Title.Value;
        store.OpenRenameDialog("demo-auth");
        Frames(root);
        store.SetRenameDraft("   ");
        Frames(root);
        Assert.False(store.ConfirmRenameDialog());
        Assert.Equal(original, store.Session("demo-auth")!.Title.Value);
        Assert.Equal("rename", store.Dialog.Value);
        Assert.Contains("不能为空", store.Toast.Value);

        Assert.True(Click(root, One(root, "rename-cancel")));
        Assert.Null(store.Dialog.Value);
    }

    // ---------------------------------------------------------------- delete

    [Fact]
    public async Task Delete_FromSidebarMenu_StopsTurnCancelsPermissionsClosesWindowAndPersists()
    {
        var prefs = new MemoryPreferencesStore();
        var (root, store, _) = Mount(prefs);
        var session = store.NewSession();
        store.SkipDemoDelay = false;
        session.BackendId = AgentEventParser.BackendDemo;
        store.Send(session, "运行一个长任务直到被删除");
        Assert.Equal(SessionStatus.Running, session.Status.Value);
        string title = session.Title.Value;

        var permissionTask = store.RequestPermissionAsync(session, new AgentPermissionRequest(
            "执行 shell", "execute", "dotnet test",
            [new AgentPermissionOption("allow_once", "Allow once", "allow_once")]), CancellationToken.None);
        Assert.Single(session.PendingPermissions.Value);
        Frames(root);

        Assert.True(store.Dock.Value.Find(session.WindowId) is not null);
        var row = SessionRowWith(root, title);
        Assert.True(Click(root, Assert.Single(ByClass(row, "sess-more-btn"))));
        Assert.True(Click(root, One(root, "menu-delete")));
        Assert.Equal("delete", store.Dialog.Value);
        Assert.Contains("删除会话", TreeText(root));
        Assert.Contains(title, TreeText(One(root, "delete-dialog")));

        Assert.True(Click(root, One(root, "delete-confirm")));

        Assert.Null(store.Session(session.Id));
        Assert.DoesNotContain(store.Sessions.Value, s => s.Id == session.Id);
        Assert.Null(store.Dock.Value.Find(session.WindowId));
        Assert.Null(store.Dialog.Value);
        Assert.Empty(session.PendingPermissions.Value);
        var decision = await permissionTask.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(decision.Cancelled);
        // 运行中的回合并未恢复为运行态，且不会重新出现在会话列表里。
        Assert.NotEqual(SessionStatus.Running, session.Status.Value);
        Assert.DoesNotContain(store.Sessions.Value, s => s.Id == session.Id);

        // 激活会话被删后切换到下一个有效会话，并确保有可见的对话窗口。
        Assert.NotEqual(session.Id, store.ActiveChatId.Value);
        Assert.NotNull(store.Session(store.ActiveChatId.Value));
        Assert.Contains(store.Dock.Value.VisibleWindows(),
            w => w.Kind == WindowKind.Chat && w.RefId == store.ActiveChatId.Value && store.Session(w.RefId) is not null);

        store.FlushSessions();
        string saved = prefs.GetString(AppStore.SessionsPreferenceKey, string.Empty) ?? string.Empty;
        Assert.DoesNotContain("\"id\":\"" + session.Id + "\"", saved);
        Assert.Contains("\"id\":\"demo-auth\"", saved);
    }

    [Fact]
    public void Delete_NonActiveSession_KeepsActiveAndRemovesOnlyTarget()
    {
        var (root, store, _) = Mount();
        Assert.Equal("demo-auth", store.ActiveChatId.Value);
        var title = store.Session("demo-review")!.Title.Value;
        Assert.True(store.DeleteSession("demo-review"));
        Frames(root);
        Assert.Null(store.Session("demo-review"));
        Assert.Equal("demo-auth", store.ActiveChatId.Value);
        Assert.Equal(2, store.Sessions.Value.Count);
        Assert.Equal(2, ByClass(root, "sess-row").Count);
        Assert.Null(store.Dock.Value.Find("chat:demo-review"));
        Assert.Contains("已删除会话", store.Toast.Value);
        Assert.False(store.DeleteSession("missing"));
        Assert.DoesNotContain(title, store.TreeTextForTests());
    }

    // ---------------------------------------------------------------- archive / unarchive

    [Fact]
    public void Archive_HidesFromProjectGroups_ClosesWindow_SwitchesActive_ThenUnarchiveRestores()
    {
        var (root, store, _) = Mount();
        var title = store.Session("demo-auth")!.Title.Value;
        Assert.Equal(3, ByClass(root, "sess-row").Count);

        var row = SessionRowWith(root, title);
        Assert.True(Click(root, Assert.Single(ByClass(row, "sess-more-btn"))));
        Assert.True(Click(root, One(root, "menu-archive")));

        var archived = store.Session("demo-auth")!;
        Assert.True(archived.Archived.Value);
        Assert.Equal(2, ByClass(root, "sess-row").Count);
        Assert.DoesNotContain(ByClass(root, "sess-row"), r => r.Classes.Contains("is-archived"));
        Assert.Null(store.Dock.Value.Find(archived.WindowId));
        Assert.NotEqual("demo-auth", store.ActiveChatId.Value);
        Assert.NotNull(store.Session(store.ActiveChatId.Value));
        Assert.Contains(store.Dock.Value.VisibleWindows(),
            w => w.Kind == WindowKind.Chat && w.RefId == store.ActiveChatId.Value);
        Assert.Contains("已归档", store.Toast.Value);

        // 归档分组默认折叠，但提供显示开关。
        var toggle = One(root, "archived-toggle");
        Assert.Contains("已归档会话", TreeText(toggle));
        Assert.Contains("1", TreeText(toggle));
        Assert.True(Click(root, toggle));
        Frames(root);
        Assert.True(store.ShowArchived.Value);
        var archivedRow = Assert.Single(ByClass(root, "sess-row"), r => r.Classes.Contains("is-archived"));
        Assert.Contains(title, TreeText(archivedRow));
        Assert.Equal(3, ByClass(root, "sess-row").Count);

        // 从归档分组里取消归档：回到项目分组，归档开关消失。
        Assert.True(Click(root, Assert.Single(ByClass(archivedRow, "sess-more-btn"))));
        Assert.True(Click(root, One(root, "menu-archive")));
        Assert.False(archived.Archived.Value);
        Assert.Equal(0, store.ArchivedCount());
        Assert.Empty(ByClass(root, "archived-toggle"));
        Assert.Equal(3, ByClass(root, "sess-row").Count);
        Assert.DoesNotContain(ByClass(root, "sess-row"), r => r.Classes.Contains("is-archived"));
        Assert.Contains("取消归档", store.Toast.Value);
    }

    [Fact]
    public void Archive_IsPersistedAndRestored_AndHiddenInSidebarByDefault()
    {
        var prefs = new MemoryPreferencesStore();
        var store1 = new AppStore { SkipDemoDelay = true };
        store1.AttachPreferences(prefs, new DemoHostServices("Headless"));
        Assert.True(store1.ArchiveSession("demo-review"));
        store1.FlushSessions();
        string saved = prefs.GetString(AppStore.SessionsPreferenceKey, string.Empty) ?? string.Empty;
        Assert.Contains("\"archived\":true", saved);

        Assert.True(RestoreStore(prefs, out var store2));
        var restored = store2.Session("demo-review")!;
        Assert.True(restored.Archived.Value);
        Assert.False(store2.Session("demo-auth")!.Archived.Value);

        var root = new UIRoot();
        var view = new MainView { Store = store2 };
        root.Mount(view);
        Frames(root, 3);
        Assert.Equal(2, ByClass(root, "sess-row").Count);
        Assert.DoesNotContain(ByClass(root, "sess-row"), r => r.Classes.Contains("is-archived"));
        Assert.Single(ByClass(root, "archived-toggle"));
        Assert.True(Click(root, One(root, "archived-toggle")));
        var archivedRow = Assert.Single(ByClass(root, "sess-row"), r => r.Classes.Contains("is-archived"));
        Assert.Contains(restored.Title.Value, TreeText(archivedRow));

        store2.UnarchiveSession("demo-review");
        store2.FlushSessions();
        Assert.True(RestoreStore(prefs, out var store3));
        Assert.False(store3.Session("demo-review")!.Archived.Value);
    }

    static bool RestoreStore(PreferencesStore prefs, out AppStore store)
    {
        store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(prefs, new DemoHostServices("Headless"));
        return store.Session("demo-review") is not null;
    }

    // ---------------------------------------------------------------- export

    [Fact]
    public void ExportDialog_ShowsMarkdownAndJsonTabs_WithContentAndCopyButton()
    {
        var (root, store, _) = Mount();
        var session = store.NewSession();
        store.AppendUser(session, "导出测试消息 Alpha");
        store.ApplyEvent(session, new AgentEvent(AgentEventKind.Text, Text: "回答内容 Beta", Delta: true));
        store.ApplyEvent(session, new AgentEvent(AgentEventKind.ToolStart, CallId: "call_export", ToolRaw: "edit", Input: "filePath: src/Demo.cs"));
        store.ApplyEvent(session, new AgentEvent(AgentEventKind.ToolEnd, CallId: "call_export", ToolRaw: "edit",
            Output: "已更新", Diff: "--- a/src/Demo.cs\n+++ b/src/Demo.cs\n@@ -1 +1 @@\n-old\n+new\n"));
        Frames(root, 3);

        var row = SessionRowWith(root, session.Title.Value);
        Assert.True(Click(root, Assert.Single(ByClass(row, "sess-more-btn"))));
        Assert.True(Click(root, One(root, "menu-export")));
        Assert.Equal("export", store.Dialog.Value);
        var dialog = One(root, "export-dialog");
        Assert.Contains("导出会话", TreeText(dialog));

        // Markdown tab: 包含标题、元数据、消息、Diff 代码块。
        var md = One(root, "export-code").TextContent;
        Assert.Contains("# " + session.Title.Value, md);
        Assert.Contains("- **Backend**:", md);
        Assert.Contains("- **Model**:", md);
        Assert.Contains("- **Workspace**:", md);
        Assert.Contains("导出测试消息 Alpha", md);
        Assert.Contains("回答内容 Beta", md);
        Assert.Contains("```diff", md);
        Assert.Contains("+new", md);
        Assert.Contains("Markdown", TreeText(One(root, "export-tab-md")));

        // JSON tab: 合法 JSON，包含 version、会话元数据与条目内容。
        Assert.True(Click(root, One(root, "export-tab-json")));
        Assert.Equal("json", store.ExportFormat.Value);
        var json = One(root, "export-code").TextContent;
        using (var doc = JsonDocument.Parse(json))
        {
            var r = doc.RootElement;
            Assert.Equal(1, r.GetProperty("version").GetInt32());
            Assert.Equal(session.Id, r.GetProperty("session").GetProperty("id").GetString());
            Assert.Equal(session.Title.Value, r.GetProperty("session").GetProperty("title").GetString());
            var items = r.GetProperty("items");
            Assert.Contains(items.EnumerateArray(), i =>
                i.GetProperty("kind").GetString() == "user" && i.GetProperty("text").GetString() == "导出测试消息 Alpha");
            Assert.Contains(items.EnumerateArray(), i =>
                i.GetProperty("kind").GetString() == "tool" && i.GetProperty("diff").GetString()!.Contains("+new"));
        }
        Assert.Contains("\"version\": 1", json);

        Assert.True(Click(root, One(root, "export-tab-md")));
        Assert.Equal("markdown", store.ExportFormat.Value);

        // 复制按钮存在；点击后给出复制结果提示（无头平台剪贴板可能不可用，两种提示都算完成）。
        var copy = One(root, "export-copy");
        Assert.Contains("复制", TreeText(copy));
        Assert.True(Click(root, copy));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 2000 && !store.Toast.Value.Contains("复制", StringComparison.Ordinal))
        {
            Thread.Sleep(15);
            root.RunFrame();
        }
        Assert.Contains("复制", store.Toast.Value);

        Assert.True(Click(root, One(root, "export-close")));
        Assert.Null(store.Dialog.Value);
        Assert.Empty(ByClass(root, "export-dialog"));
    }

    // ---------------------------------------------------------------- global search

    [Fact]
    public void GlobalSearch_FromTitlebar_FindsMessage_AndClickNavigatesToSession()
    {
        var (root, store, _) = Mount();
        var session = store.NewSession();
        store.AppendUser(session, "请检查 ZetaNeedle 的登录问题");
        Frames(root, 3);

        Assert.True(Click(root, One(root, "tb-btn-search")));
        Assert.True(store.PaletteOpen.Value);
        Assert.Equal(PaletteMode.Search, store.PaletteMode.Value);
        Assert.NotNull(One(root, "palette-card"));
        Assert.Contains("最近会话", TreeText(root));
        Assert.NotEmpty(ByClass(root, "palette-recent-row"));
        Assert.NotEmpty(ByClass(root, "palette-quick-row"));

        store.SetPaletteQuery("zetaneedle");
        Frames(root, 3);
        var hit = One(root, "palette-hit-row");
        Assert.Contains("ZetaNeedle", TreeText(hit));
        Assert.Contains("消息", TreeText(hit));
        Assert.Contains("hit-message", hit.Classes);

        Assert.True(Click(root, hit));
        Assert.False(store.PaletteOpen.Value);
        Assert.Equal(session.Id, store.ActiveChatId.Value);
        Assert.NotNull(store.Dock.Value.Find(session.WindowId));
        Assert.Contains("ZetaNeedle", TreeText(root));
    }

    [Fact]
    public void GlobalSearch_MatchesArchivedSessions_FlagsThem_AndActivationUnarchives()
    {
        var (root, store, _) = Mount();
        var title = store.Session("demo-review")!.Title.Value;
        Assert.True(store.ArchiveSession("demo-review"));
        store.OpenPalette(PaletteMode.Search);
        store.SetPaletteQuery(title);
        Frames(root, 3);

        var hit = ByClass(root, "palette-hit-row").First(h => h.Classes.Contains("is-archived"));
        Assert.Contains("已归档", TreeText(hit));
        Assert.Contains(title, TreeText(hit));

        Assert.True(Click(root, hit));
        Assert.False(store.PaletteOpen.Value);
        Assert.False(store.Session("demo-review")!.Archived.Value);
        Assert.Equal("demo-review", store.ActiveChatId.Value);
        Assert.NotNull(store.Dock.Value.Find("chat:demo-review"));
    }

    // ---------------------------------------------------------------- command palette

    [Fact]
    public void CommandPalette_FromTitlebar_FiltersAndExecutesLayoutAndThemeCommands()
    {
        var (root, store, _) = Mount();
        Assert.True(Click(root, One(root, "tb-btn-palette")));
        Assert.True(store.PaletteOpen.Value);
        Assert.Equal(PaletteMode.Commands, store.PaletteMode.Value);
        Assert.Equal(store.PaletteCommands().Count, ByClass(root, "palette-command-row").Count);
        Assert.Contains("新建会话", TreeText(root));
        Assert.Contains("切换主题", TreeText(root));

        // 关键词筛选并点击执行：四宫格布局。
        store.SetPaletteQuery("四宫格");
        Frames(root, 3);
        var quadRows = ByClass(root, "palette-command-row");
        var quad = Assert.Single(quadRows);
        Assert.Contains("cmd-layout-quad", quad.Classes);
        Assert.Contains("切换布局：四宫格", TreeText(quad));
        Assert.True(Click(root, quad));
        Assert.False(store.PaletteOpen.Value);
        Assert.Equal(StageLayout.Quad, store.Dock.Value.Layout);

        // 再次打开：执行切换主题。
        Assert.True(Click(root, One(root, "tb-btn-palette")));
        store.SetPaletteQuery("主题");
        Frames(root, 3);
        var themeRow = One(root, "cmd-theme-toggle");
        Assert.True(Click(root, themeRow));
        Assert.True(store.Dark.Value);
        Assert.False(store.PaletteOpen.Value);
    }

    [Fact]
    public void CommandPalette_ListsAllRequiredCommands_AndSessionCommandsOpenDialogs()
    {
        var (root, store, _) = Mount();
        var commands = store.PaletteCommands();
        var ids = commands.Select(c => c.Id).ToHashSet();
        foreach (string id in new[]
        {
            "session.new", "session.rename", "session.export", "session.archive", "session.delete",
            "theme.toggle", "layout.reset", "layout.arrange",
            "layout.single", "layout.cols2", "layout.rows2", "layout.cols3", "layout.left-stack", "layout.left-right-stack", "layout.quad",
            "tool.changes", "tool.git", "tool.files", "tool.agents", "tool.usage", "terminal.toggle",
            "settings.open", "help.open", "git.refresh", "files.refresh", "workspace.pick",
        })
        {
            Assert.Contains(id, ids);
        }
        Assert.Equal(7, commands.Count(c => c.Title.StartsWith("切换布局：", StringComparison.Ordinal)));

        // 删除当前会话命令：打开确认对话框而不是直接删除。
        store.OpenPalette(PaletteMode.Commands);
        store.SetPaletteQuery("删除当前会话");
        Frames(root, 3);
        var deleteCmd = One(root, "cmd-session-delete");
        Assert.True(Click(root, deleteCmd));
        Assert.False(store.PaletteOpen.Value);
        Assert.Equal("delete", store.Dialog.Value);
        Assert.Equal("demo-auth", store.SessionDialogId.Value);
        Assert.True(Click(root, One(root, "delete-cancel")));
        Assert.Null(store.Dialog.Value);

        // 重命名 / 导出命令打开对应对话框；归档命令直接归档。
        Assert.True(store.ExecutePaletteCommand("session.rename"));
        Assert.Equal("rename", store.Dialog.Value);
        store.CloseDialog();
        Assert.True(store.ExecutePaletteCommand("session.export"));
        Assert.Equal("export", store.Dialog.Value);
        store.CloseDialog();
        Assert.True(store.ExecutePaletteCommand("session.archive"));
        Assert.True(store.Session("demo-auth")!.Archived.Value);

        // 打开帮助对话框。
        Assert.True(store.ExecutePaletteCommand("help.open"));
        Assert.Equal("help", store.Dialog.Value);
        Frames(root, 3);
        Assert.Contains("帮助与快捷键", TreeText(One(root, "help-dialog")));
        Assert.True(Click(root, One(root, "help-close")));
        Assert.Null(store.Dialog.Value);
    }

    [Fact]
    public void CommandPalette_ExecutesAllLayoutsToolsAndAppCommands()
    {
        var (_, store, _) = Mount();
        var layouts = new (string Id, StageLayout Layout)[]
        {
            ("layout.single", StageLayout.Single),
            ("layout.cols2", StageLayout.Columns2),
            ("layout.rows2", StageLayout.Rows2),
            ("layout.cols3", StageLayout.Columns3),
            ("layout.left-stack", StageLayout.LeftStackRight),
            ("layout.left-right-stack", StageLayout.LeftRightStack),
            ("layout.quad", StageLayout.Quad),
        };
        foreach (var (id, layout) in layouts)
        {
            store.OpenPalette(PaletteMode.Commands);
            Assert.True(store.ExecutePaletteCommand(id));
            Assert.Equal(layout, store.Dock.Value.Layout);
            Assert.False(store.PaletteOpen.Value);
        }

        foreach (string tool in new[] { "changes", "git", "files", "agents", "usage" })
        {
            Assert.True(store.ExecutePaletteCommand("tool." + tool));
            Assert.True(store.RightOpen.Value);
            Assert.Equal(tool, store.RightTool.Value);
        }

        Assert.True(store.ExecutePaletteCommand("terminal.toggle"));
        Assert.True(store.BottomOpen.Value);
        Assert.True(store.ExecutePaletteCommand("layout.arrange"));
        Assert.True(store.ExecutePaletteCommand("layout.reset"));
        Assert.Equal(StageLayout.Columns2, store.Dock.Value.Layout);
        Assert.True(store.ExecutePaletteCommand("theme.toggle"));
        Assert.True(store.Dark.Value);
        Assert.True(store.ExecutePaletteCommand("settings.open"));
        Assert.Equal("settings", store.Dialog.Value);
        store.CloseDialog();
        Assert.True(store.ExecutePaletteCommand("git.refresh"));
        Assert.True(store.ExecutePaletteCommand("files.refresh"));
        Assert.True(store.ExecutePaletteCommand("workspace.pick"));
        Assert.True(store.ExecutePaletteCommand("session.new"));
        Assert.Equal(4, store.Sessions.Value.Count);
        Assert.False(store.ExecutePaletteCommand("unknown.command"));
    }

    [Fact]
    public void KeyboardShortcuts_CtrlK_CtrlShiftP_AndEscape_ControlOverlay()
    {
        var (root, store, _) = Mount();

        PressKey(root, PhysicalKey.KeyK, KeyModifiers.Control, "k");
        Assert.True(store.PaletteOpen.Value);
        Assert.Equal(PaletteMode.Search, store.PaletteMode.Value);
        Assert.NotNull(One(root, "palette-card"));

        PressKey(root, PhysicalKey.Escape, KeyModifiers.None, "Escape");
        Assert.False(store.PaletteOpen.Value);
        Assert.Empty(ByClass(root, "palette-card"));

        PressKey(root, PhysicalKey.KeyP, KeyModifiers.Control | KeyModifiers.Shift, "P");
        Assert.True(store.PaletteOpen.Value);
        Assert.Equal(PaletteMode.Commands, store.PaletteMode.Value);
        Assert.NotEmpty(ByClass(root, "palette-command-row"));

        // 再按一次相同快捷键关闭。
        PressKey(root, PhysicalKey.KeyP, KeyModifiers.Control | KeyModifiers.Shift, "P");
        Assert.False(store.PaletteOpen.Value);

        // 搜索快捷键再次打开后按 Escape 关闭。
        PressKey(root, PhysicalKey.KeyK, KeyModifiers.Control, "k");
        Assert.True(store.PaletteOpen.Value);
        PressKey(root, PhysicalKey.Escape, KeyModifiers.None, "Escape");
        Assert.False(store.PaletteOpen.Value);
    }
}

static class SessionManagementTestExtensions
{
    public static string TreeTextForTests(this AppStore store)
    {
        var sb = new StringBuilder();
        foreach (var s in store.Sessions.Value) sb.AppendLine(s.Title.Value);
        return sb.ToString();
    }
}
