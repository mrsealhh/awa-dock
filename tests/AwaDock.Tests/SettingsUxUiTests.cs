using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AwaDock.Core;
using AwaDock.Pages;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI;
using AwAUI.Platform;
using AwAUI.Text.Testing;
using AwAUI.UI;
using Xunit;

namespace AwaDock.Tests;

/// <summary>v2.7 设置中心 UI：可搜索设置、Tab 命中计数与安全重置确认流。</summary>
public sealed class SettingsUxUiTests
{
    static (UIRoot Root, AppStore Store) Mount(PreferencesStore? prefs = null, Action<AppStore>? before = null)
    {
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 600_000 };
        store.AttachPreferences(prefs, new DemoHostServices("Headless"));
        before?.Invoke(store);
        var pipeline = new RenderPipeline(new TestTextEngine()) { IncludeAppStyleSheets = true };
        pipeline.SetViewport(new Size(1400, 840), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(new MainView { Store = store });
        Frames(root, 6);
        return (root, store);
    }

    static IEnumerable<Element> All(Element root)
    {
        foreach (var child in root.ElementChildren)
        {
            yield return child;
            foreach (var d in All(child)) yield return d;
        }
    }

    static List<Element> ByClass(Element root, string cls) =>
        All(root).Where(e => e.Classes.Contains(cls)).ToList();

    static List<Element> ByClass(UIRoot root, string cls) => ByClass(root.RootElement, cls);

    static Element One(UIRoot root, string cls) => Assert.Single(ByClass(root, cls));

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

    static string TreeText(UIRoot root) => TreeText(root.RootElement);

    static void Frames(UIRoot root, int count = 3)
    {
        for (int i = 0; i < count; i++) root.RunFrame();
    }

    static bool Click(UIRoot root, Element el)
    {
        bool ok = root.Input.DispatchClick(el);
        Frames(root, 3);
        return ok;
    }

    static void PressKey(UIRoot root, PhysicalKey key, KeyModifiers modifiers, string logical)
    {
        var ev = new RawKeyEvent(RawKeyEventType.Down, key, modifiers, false, 0, TimeSpan.Zero, logical);
        root.Input.DispatchKey(in ev, logical);
        Frames(root, 3);
    }

    static void TypeInto(UIRoot root, string cls, string text)
    {
        var input = Assert.IsType<InputElement>(One(root, cls));
        Assert.True(input.Focus());
        Frames(root, 2);
        input.SelectAll();
        root.Input.DispatchTextInput(text);
        Frames(root, 3);
    }

    static Element ActivePane(UIRoot root) =>
        Assert.Single(ByClass(root, "settings-pane").Where(p => p.Classes.Contains("is-active")));

    [Fact]
    public void SettingsSearch_TypingFilters_ShowsTabBadges_AndClickNavigates()
    {
        var prefs = new MemoryPreferencesStore();
        var (root, store) = Mount(prefs);
        try
        {
            store.OpenDialog("settings");
            Frames(root);
            Assert.Equal("settings", store.Dialog.Value);
            Assert.Single(ByClass(root, "settings-search"));
            Assert.Equal(6, ByClass(root, "settings-tab").Count);
            Assert.Equal(6, ByClass(root, "settings-pane").Count);
            Assert.Empty(ByClass(root, "settings-tab-count"));

            TypeInto(root, "settings-search-input", "主题");
            Assert.Equal("主题", store.SettingsSearchQuery.Value);
            Assert.Single(ByClass(root, "settings-search-results"));
            var rows = ByClass(root, "settings-search-result");
            Assert.True(rows.Count >= 2);
            Assert.Contains(rows, r => TreeText(r).Contains("深色午夜"));
            Assert.Contains(rows, r => TreeText(r).Contains("浅色晴空"));

            var appearanceTab = ByClass(root, "settings-tab").Single(t => TreeText(t).Contains("外观与界面"));
            var badge = Assert.Single(ByClass(appearanceTab, "settings-tab-count"));
            Assert.Equal("2", badge.TextContent.Trim());
            Assert.NotEmpty(ByClass(root, "settings-tab-count"));
            Assert.DoesNotContain(ByClass(root, "settings-pane"), p => p.Classes.Contains("is-active"));
            Assert.Contains("找到", TreeText(root));
            Assert.Single(ByClass(root, "settings-search-clear"));

            // 清除后回到正常 Tab 面板。
            Assert.True(Click(root, Assert.Single(ByClass(root, "settings-search-clear"))));
            Assert.Equal(string.Empty, store.SettingsSearchQuery.Value);
            Assert.Empty(ByClass(root, "settings-search-results"));
            Assert.Empty(ByClass(root, "settings-tab-count"));
            Assert.Contains("外观主题", TreeText(ActivePane(root)));

            // 典型关键词「更新」命中更新页条目（含 Tab 名称与说明匹配）。
            TypeInto(root, "settings-search-input", "更新");
            Assert.True(store.SettingsTabMatchCount("update") >= 6);
            var updateTab = ByClass(root, "settings-tab").Single(t => TreeText(t).Contains("软件更新"));
            Assert.Single(ByClass(updateTab, "settings-tab-count"));
            Assert.Contains(ByClass(root, "settings-search-result"), r => TreeText(r).Contains("启动时自动检查更新"));

            // 点击结果跳转到对应 Tab 并清空搜索。
            TypeInto(root, "settings-search-input", "软件更新");
            var updateRows = ByClass(root, "settings-search-result");
            Assert.NotEmpty(updateRows);
            Assert.Contains("启动时自动检查更新", TreeText(updateRows[0]));
            Assert.True(Click(root, updateRows[0]));
            Assert.Equal(string.Empty, store.SettingsSearchQuery.Value);
            Assert.Empty(ByClass(root, "settings-search-results"));
            Assert.Empty(ByClass(root, "settings-tab-count"));
            Assert.Contains("软件更新", TreeText(ActivePane(root)));
            Assert.Contains("更新", TreeText(ActivePane(root)));

            // 「重置」命中重置界面偏好条目，点击跳到关于 Tab。
            TypeInto(root, "settings-search-input", "重置");
            var resetRow = ByClass(root, "settings-search-result").First(r => TreeText(r).Contains("重置界面偏好"));
            Assert.True(Click(root, resetRow));
            Assert.Equal(string.Empty, store.SettingsSearchQuery.Value);
            Assert.Contains("重置与恢复", TreeText(ActivePane(root)));
            Assert.Contains("重置界面偏好", TreeText(ActivePane(root)));
            Assert.Contains("将保留", TreeText(ActivePane(root)));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void SettingsSearch_MultiToken_EmptyState_Clear_EnterAndEsc()
    {
        var prefs = new MemoryPreferencesStore();
        var (root, store) = Mount(prefs);
        try
        {
            store.OpenDialog("settings");
            Frames(root);

            // 多 token AND + 大小写不敏感。
            TypeInto(root, "settings-search-input", "DARK 主题");
            Assert.Equal("DARK 主题", store.SettingsSearchQuery.Value);
            var rows = ByClass(root, "settings-search-result");
            Assert.Single(rows);
            Assert.Contains("深色午夜", TreeText(rows[0]));

            // 无匹配空态与清除按钮。
            TypeInto(root, "settings-search-input", "zzzz-nope");
            var empty = One(root, "settings-search-empty");
            Assert.Contains("没有匹配的设置", TreeText(empty));
            Assert.Contains("zzzz-nope", TreeText(empty));
            Assert.Empty(ByClass(root, "settings-search-results"));
            Assert.Single(ByClass(root, "settings-search-clear"));
            Assert.True(Click(root, One(root, "settings-search-empty-clear")));
            Assert.Equal(string.Empty, store.SettingsSearchQuery.Value);
            Assert.Empty(ByClass(root, "settings-search-empty"));
            Assert.Contains("外观主题", TreeText(ActivePane(root)));

            // Enter 采用第一条结果。
            TypeInto(root, "settings-search-input", "软件更新");
            Assert.Equal("软件更新", store.SettingsSearchQuery.Value);
            PressKey(root, PhysicalKey.Enter, KeyModifiers.None, "Enter");
            Assert.Equal(string.Empty, store.SettingsSearchQuery.Value);
            Assert.Contains("软件更新", TreeText(ActivePane(root)));
            Assert.Equal("settings", store.Dialog.Value);

            // Esc 清空搜索且不关闭设置弹窗。
            TypeInto(root, "settings-search-input", "主题");
            Assert.True(store.HasSettingsSearch);
            PressKey(root, PhysicalKey.Escape, KeyModifiers.None, "Escape");
            Assert.Equal(string.Empty, store.SettingsSearchQuery.Value);
            Assert.Equal("settings", store.Dialog.Value);
            Assert.Single(ByClass(root, "settings-search-input"));

            // 搜索态下全局 Esc 也优先清空搜索而不是关闭设置。
            store.SetSettingsSearchQuery("主题");
            Frames(root);
            PressKey(root, PhysicalKey.Escape, KeyModifiers.None, "Escape");
            Assert.Equal(string.Empty, store.SettingsSearchQuery.Value);
            Assert.Equal("settings", store.Dialog.Value);

            // 输入普通字符 / 全局快捷键不冲突。
            TypeInto(root, "settings-search-input", "theme");
            Assert.Equal("theme", store.SettingsSearchQuery.Value);
            Assert.False(store.PaletteOpen.Value);
            Assert.Equal("settings", store.Dialog.Value);
            PressKey(root, PhysicalKey.KeyK, KeyModifiers.Control, "k");
            Assert.False(store.PaletteOpen.Value);
            Assert.Equal("settings", store.Dialog.Value);
            Assert.Equal("theme", store.SettingsSearchQuery.Value);
            Assert.Empty(ByClass(root, "settings-search-empty"));
            Assert.NotEmpty(ByClass(root, "settings-search-result"));

            // 头部清除按钮恢复（当前仍在更新 Tab）。
            Assert.True(Click(root, One(root, "settings-search-clear")));
            Assert.Equal(string.Empty, store.SettingsSearchQuery.Value);
            Assert.Contains("软件更新", TreeText(ActivePane(root)));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void SettingsReset_RequiresConfirm_CanCancel_AndConfirmResetsWithToast()
    {
        var prefs = new MemoryPreferencesStore();
        var (root, store) = Mount(prefs, before: s =>
        {
            s.SetLanguage(Localization.EnUs);
            s.Dark.Value = true;
            s.SetToolPanel("git");
            s.ToggleBottom();
            s.ShowArchived.Value = true;
            s.SetSidebarFilterQuery("token");
            s.ToggleSessionPin("demo-review");
            s.ToggleProjectGroupCollapsed(s.Workspace.Value);
            s.RecordRecentPaletteCommand("theme.toggle");
            s.ApplyLayout(StageLayout.Rows2);
            s.PersistLayout();
        });
        try
        {
            store.OpenDialog("settings");
            Frames(root);

            // 搜索 reset 并点击重置界面偏好条目，跳转到关于 Tab 的重置区。
            TypeInto(root, "settings-search-input", "reset");
            var resetRow = ByClass(root, "settings-search-result").First(r => TreeText(r).Contains("Reset Interface Preferences"));
            Assert.True(Click(root, resetRow));
            Assert.Equal(string.Empty, store.SettingsSearchQuery.Value);
            var aboutPane = ActivePane(root);
            Assert.Contains("Reset & Restore", TreeText(aboutPane));
            Assert.Contains("Will be reset", TreeText(aboutPane));
            Assert.Contains("Will be kept", TreeText(aboutPane));
            Assert.Contains("sessions, projects", TreeText(aboutPane));
            Assert.Single(ByClass(aboutPane, "settings-reset-section"));
            Assert.Empty(ByClass(root, "settings-reset-confirm"));

            // 点击重置按钮先出现二次确认，不立即修改状态。
            Assert.True(Click(root, One(root, "settings-reset-open")));
            var confirm = One(root, "settings-reset-confirm");
            Assert.Contains("Reset interface preferences?", TreeText(confirm));
            Assert.Contains("Confirm Reset", TreeText(confirm));
            Assert.True(store.Dark.Value);
            Assert.Equal(Localization.EnUs, store.Language.Value);
            Assert.Equal(1, store.PinnedSessionCount);
            Assert.True(store.BottomOpen.Value);
            Assert.True(store.HasSidebarFilter);

            // 取消不改任何状态。
            Assert.True(Click(root, One(root, "settings-reset-cancel")));
            Assert.Empty(ByClass(root, "settings-reset-confirm"));
            Assert.True(store.Dark.Value);
            Assert.Equal(Localization.EnUs, store.Language.Value);
            Assert.Equal(1, store.PinnedSessionCount);
            Assert.True(store.BottomOpen.Value);
            Assert.Contains("token", store.SidebarFilterQuery.Value);
            Assert.Equal(StageLayout.Rows2, store.Dock.Value.Layout);

            // 再次打开并双击确认：防重复只执行一次。
            Assert.True(Click(root, One(root, "settings-reset-open")));
            int settingsDiagBefore = store.DiagnosticEntries.Value.Count(e => e.Source == "settings" && e.Title == "界面偏好已重置");
            var ok = One(root, "settings-reset-confirm-ok");
            Assert.True(root.Input.DispatchClick(ok));
            Assert.True(root.Input.DispatchClick(ok));
            Frames(root, 3);

            Assert.Empty(ByClass(root, "settings-reset-confirm"));
            Assert.False(store.Dark.Value);
            Assert.Equal(Localization.ZhCn, store.Language.Value);
            Assert.True(store.SidebarOpen.Value);
            Assert.True(store.RightOpen.Value);
            Assert.Equal("changes", store.RightTool.Value);
            Assert.False(store.BottomOpen.Value);
            Assert.False(store.ShowArchived.Value);
            Assert.False(store.HasSidebarFilter);
            Assert.Equal(0, store.PinnedSessionCount);
            Assert.False(store.IsProjectGroupCollapsed(store.Workspace.Value));
            Assert.Empty(store.RecentPaletteCommands());
            Assert.NotEqual(StageLayout.Rows2, store.Dock.Value.Layout);
            Assert.Equal("ok", store.ToastKind.Value);
            Assert.Contains("已重置界面偏好", store.Toast.Value);
            Assert.Equal(settingsDiagBefore + 1,
                store.DiagnosticEntries.Value.Count(e => e.Source == "settings" && e.Title == "界面偏好已重置"));

            // UI 实时切回中文、显示 Toast 与中文重置区。
            string text = TreeText(root);
            Assert.Contains("已重置界面偏好", text);
            Assert.Contains("重置与恢复", text);
            Assert.Contains("界面偏好", text);
            Assert.Equal("settings", store.Dialog.Value);
            Assert.Contains("重置界面偏好", TreeText(ActivePane(root)));
            Assert.Equal("zh-CN", prefs.GetString(AppStore.LanguagePreferenceKey, string.Empty));
            Assert.False(prefs.GetBool("awadock.dark.v1", true));
            Assert.Equal(string.Empty, prefs.GetString(AppStore.RecentPalettePreferenceKey, string.Empty));
        }
        finally { store.Dispose(); }
    }
}
