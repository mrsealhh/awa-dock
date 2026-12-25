using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AwaDock.Core;
using AwaDock.Pages;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.Platform;
using AwAUI.UI;
using Xunit;

namespace AwaDock.Tests;

public sealed class LocalizationTests
{
    static (UIRoot Root, AppStore Store, MainView View) Mount(PreferencesStore? prefs = null, Action<AppStore>? before = null, string[]? args = null)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(prefs, new DemoHostServices("Headless"));
        if (args is not null) store.ApplyStartArgs(args);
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

    [Fact]
    public void DefaultLanguage_IsZhCn_ShellRendersChinese()
    {
        var (root, store, _) = Mount(new MemoryPreferencesStore());
        Assert.Equal("zh-CN", store.Language.Value);
        Assert.False(store.IsEnglish);
        Assert.Equal("设置与关于", store.T("settings.title"));
        var text = TreeText(root);
        Assert.Contains("新建会话", text);
        Assert.Contains("整理", text);
        Assert.Equal(8, ByClass(root, "layout-btn").Count);
        Assert.DoesNotContain("New Session", text);
        Assert.Equal("新建会话", One(root, "tb-btn-primary").TextContent.Trim());
        Assert.Equal("整理", One(root, "layout-btn-arrange").TextContent.Trim());
    }

    [Fact]
    public void Settings_ShowsLanguageSwitch_ClickEnglish_LiveUpdatesUiAndPersists()
    {
        var prefs = new MemoryPreferencesStore();
        var (root, store, _) = Mount(prefs, args: ["--settings"]);

        Assert.Equal("settings", store.Dialog.Value);
        Assert.Single(ByClass(root, "lang-switch"));
        var zhBtn = One(root, "lang-option-zh");
        var enBtn = One(root, "lang-option-en");
        Assert.Contains("is-on", zhBtn.Classes);
        Assert.DoesNotContain("is-on", enBtn.Classes);
        Assert.Contains("界面语言", TreeText(root));
        Assert.Contains("English", TreeText(enBtn));

        Assert.True(Click(root, enBtn));
        Assert.Equal("en-US", store.Language.Value);
        Assert.Equal("en-US", prefs.GetString(AppStore.LanguagePreferenceKey, string.Empty));
        Assert.True(store.IsEnglish);
        Assert.Contains("Interface language switched to", store.Toast.Value);

        // State 驱动的实时更新（无需重新挂载）
        var text = TreeText(root);
        Assert.Contains("Settings & About", text);
        Assert.Contains("Language", text);
        Assert.Contains("Appearance", text);
        Assert.Contains("Workbench Layout", text);
        Assert.Contains("Done", text);
        Assert.DoesNotContain("设置与关于", text);
        Assert.DoesNotContain("界面语言", text);
        Assert.Equal("New Session", One(root, "tb-btn-primary").TextContent.Trim());
        Assert.Equal("New Session", One(root, "side-new-text").TextContent.Trim());
        Assert.Equal("Arrange", One(root, "layout-btn-arrange").TextContent.Trim());
        Assert.Equal("Side by Side", One(root, "tab-layout-chip").TextContent.Trim());
        Assert.Equal("File Changes", One(root, "dock-title").TextContent.Trim());
        Assert.Contains("is-on", One(root, "lang-option-en").Classes);
        Assert.DoesNotContain("is-on", One(root, "lang-option-zh").Classes);
        // 标题栏提示与侧栏后端标签
        var newBtn = One(root, "tb-btn-primary");
        Assert.Equal("New Session", newBtn.TextContent.Trim());
    }

    [Fact]
    public void LanguagePreference_RestoresEnglishAfterRemount_AndCanSwitchBackToChinese()
    {
        var prefs = new MemoryPreferencesStore();
        var (root, store, _) = Mount(prefs);
        store.OpenDialog("settings");
        Frames(root);
        Assert.True(Click(root, One(root, "lang-option-en")));
        Assert.Equal("en-US", prefs.GetString(AppStore.LanguagePreferenceKey, string.Empty));

        // 同一个偏好存储 + 新的 Store / 新的 MainView（模拟重启 / 重新挂载）
        var (root2, store2, _) = Mount(prefs);
        Assert.Equal("en-US", store2.Language.Value);
        string text2 = TreeText(root2);
        Assert.Contains("New Session", text2);
        Assert.Contains("Arrange", text2);
        Assert.DoesNotContain("新建会话", text2);
        Assert.Equal("New Session", One(root2, "tb-btn-primary").TextContent.Trim());

        store2.OpenDialog("settings");
        Frames(root2);
        Assert.True(Click(root2, One(root2, "lang-option-zh")));
        Assert.Equal("zh-CN", store2.Language.Value);
        Assert.Equal("zh-CN", prefs.GetString(AppStore.LanguagePreferenceKey, string.Empty));
        string textZh = TreeText(root2);
        Assert.Contains("设置与关于", textZh);
        Assert.Contains("新建会话", textZh);
        Assert.DoesNotContain("Settings & About", textZh);
    }

    [Fact]
    public void SettingLanguageBeforeMount_ShowsEnglishShellAndToolWindowTitles()
    {
        var (root, store, _) = Mount(new MemoryPreferencesStore(), before: s => s.SetLanguage("en-US"));
        Assert.True(store.IsEnglish);
        var text = TreeText(root);
        Assert.Contains("New Session", text);
        Assert.DoesNotContain("新建会话", text);
        Assert.Equal("File Changes", One(root, "dock-title").TextContent.Trim());

        store.PopOutTool("agents");
        Frames(root);
        var floatWin = One(root, "win-float");
        Assert.Equal("Agent Collaboration", Assert.Single(ByClass(floatWin, "win-title")).TextContent.Trim());

        // zh 下仍返回原始中文窗口标题
        store.SetLanguage("zh-CN");
        Frames(root);
        Assert.Equal("代理协作", Assert.Single(ByClass(One(root, "win-float"), "win-title")).TextContent.Trim());
    }

    [Fact]
    public void CommandPalette_English_LocalizesTabsCommandsHintsAndEmptyStates()
    {
        var (root, store, _) = Mount(new MemoryPreferencesStore(), before: s => s.SetLanguage("en-US"));

        Assert.True(Click(root, One(root, "tb-btn-palette")));
        Assert.True(store.PaletteOpen.Value);
        Assert.Equal(PaletteMode.Commands, store.PaletteMode.Value);
        Assert.Equal(store.PaletteCommands().Count, ByClass(root, "palette-command-row").Count);

        Assert.Single(ByClass(root, "palette-card"));
        string text = TreeText(root);
        Assert.Contains("Commands", text);
        Assert.Contains("New Session", text);
        Assert.Contains("Show / Hide Archived Sessions", text);
        Assert.Contains("Appearance", text);
        Assert.Contains("Session", text);
        Assert.Contains("Run first result", text);
        Assert.Contains("Command palette filters by Chinese / English keywords", text);
        Assert.DoesNotContain("快捷命令", text);
        Assert.DoesNotContain("新建会话", text);

        var input = Assert.IsType<InputElement>(One(root, "palette-input"));
        Assert.Equal("Type a command name, e.g. new session / layout / theme / export…", input.Placeholder);

        // 所有注册命令都有英文标题/描述，且不会回退成 key 或保留中文
        foreach (var cmd in store.PaletteCommands())
        {
            string title = store.LocalizeCommandTitle(cmd);
            string hint = store.LocalizeCommandHint(cmd);
            Assert.False(title.StartsWith("palette.cmd.", StringComparison.Ordinal), cmd.Id);
            Assert.False(hint.StartsWith("palette.cmd.", StringComparison.Ordinal), cmd.Id);
            Assert.NotEqual(cmd.Title, title);
            Assert.NotEqual(cmd.Hint, hint);
        }

        // 命令无结果空状态
        store.SetPaletteQuery("zzzz-nope");
        Frames(root);
        string emptyCmd = TreeText(root);
        Assert.Contains("No commands match “zzzz-nope”", emptyCmd);
        Assert.Contains("Try “layout”, “theme”, “export”, “terminal” or “refresh”.", emptyCmd);

        // 搜索页签
        store.OpenPalette(PaletteMode.Search);
        Frames(root);
        string searchText = TreeText(root);
        Assert.Contains("Search Sessions", searchText);
        Assert.Contains("Recent Sessions", searchText);
        Assert.Contains("Quick Commands", searchText);
        Assert.Contains("Global search covers titles, messages, tool output and commands", searchText);
        Assert.NotEmpty(ByClass(root, "palette-recent-row"));
        input = Assert.IsType<InputElement>(One(root, "palette-input"));
        Assert.Equal("Search session titles, messages, tool output and commands…", input.Placeholder);

        store.SetPaletteQuery("zzzz-nope");
        Frames(root);
        string noHits = TreeText(root);
        Assert.Contains("No results for “zzzz-nope”", noHits);
        Assert.Contains("Searches session titles, message text, tool titles / output, diffs and session commands", noHits);
    }

    [Fact]
    public void SessionMenuAndDialogs_English_RenderLocalizedCopy()
    {
        var (root, store, _) = Mount(new MemoryPreferencesStore(), before: s => s.SetLanguage("en-US"));

        // 侧栏会话行菜单
        var row = ByClass(root, "sess-row").First();
        Assert.True(Click(root, Assert.Single(ByClass(row, "sess-more-btn"))));
        Assert.NotNull(store.SessionMenuId.Value);
        string menuText = TreeText(root);
        Assert.Contains("Session Actions", menuText);
        Assert.Contains("Rename", menuText);
        Assert.Contains("Export", menuText);
        Assert.Contains("Archive", menuText);
        Assert.Contains("Delete", menuText);
        Assert.Contains("Done", TreeText(row)); // 会话状态英文

        // 重命名对话框
        Assert.True(Click(root, One(root, "menu-rename")));
        Assert.Equal("rename", store.Dialog.Value);
        string rename = TreeText(One(root, "rename-dialog"));
        Assert.Contains("Rename Session", rename);
        Assert.Contains("Session Title", rename);
        Assert.Contains("Save Title", rename);
        Assert.Contains("Cancel", rename);
        var renameInput = Assert.IsType<InputElement>(One(root, "rename-input"));
        Assert.Equal("Enter a new session title…", renameInput.Placeholder);
        store.CloseDialog();
        Frames(root);

        // 删除确认
        store.OpenDeleteDialog("demo-auth");
        Frames(root);
        string del = TreeText(One(root, "delete-dialog"));
        Assert.Contains("Delete Session", del);
        Assert.Contains("Confirm Delete", del);
        Assert.Contains("Cancel", del);
        Assert.Contains("This cannot be undone", del);
        Assert.Contains("use Archive instead", del);
        store.CloseDialog();
        Frames(root);

        // 导出对话框
        store.OpenExportDialog("demo-auth");
        Frames(root);
        string export = TreeText(One(root, "export-dialog"));
        Assert.Contains("Export Session", export);
        Assert.Contains("Copy Content", export);
        Assert.Contains("Export contains only local records", export);
        Assert.Contains("Markdown · readable document", export);
        store.SetExportFormat("json");
        Frames(root);
        Assert.Contains("JSON · version " + SessionExport.FormatVersion, TreeText(One(root, "export-dialog")));
        store.CloseDialog();
        Frames(root);

        // 帮助对话框
        store.OpenDialog("help");
        Frames(root);
        string help = TreeText(One(root, "help-dialog"));
        Assert.Contains("Help & Shortcuts", help);
        Assert.Contains("Open global search", help);
        Assert.Contains("Got It", help);
        Assert.DoesNotContain("知道了", help);
    }

    [Fact]
    public void Settings_English_LocalizesSectionsBackendsAcpAndUpdatePanel()
    {
        var prefs = new MemoryPreferencesStore();
        var (root, store, _) = Mount(prefs, before: s => s.SetLanguage("en-US"), args: ["--settings"]);
        string text = TreeText(root);
        Assert.Contains("Settings & About", text);
        Assert.Contains("Appearance", text);
        Assert.Contains("Light Clear Sky", text);
        Assert.Contains("Dark Midnight", text);
        Assert.Contains("Language", text);
        Assert.Contains("Workbench Layout", text);
        Assert.Contains("Restore Default Layout", text);
        Assert.Contains("Workspace & Agent Backends", text);
        Assert.Contains("ACP Protocol Connection", text);
        Assert.Contains("Models & Accounts", text);
        Assert.Contains("Software Updates", text);
        Assert.Contains("Shortcuts & Gestures", text);
        Assert.Contains("Done", text);
        // 浏览器宿主（DemoHostServices）：更新区英文回退说明
        Assert.Contains("In-app updates are not supported in the browser", text);
        Assert.Contains("Open Releases", text);
        Assert.DoesNotContain("设置与关于", text);
        Assert.DoesNotContain("软件更新", text);

        // 切回中文后设置面板文案恢复中文
        Assert.True(Click(root, One(root, "lang-option-zh")));
        string zh = TreeText(root);
        Assert.Contains("设置与关于", zh);
        Assert.Contains("软件更新", zh);
        Assert.Contains("模型与账户", zh);
    }

    [Fact]
    public void LanguageState_NormalizesAndPersistsViaStoreActions()
    {
        var prefs = new MemoryPreferencesStore();
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(prefs, new DemoHostServices("Headless"));
        store.EnsureLocalizationLoaded();
        Assert.Equal("zh-CN", store.Language.Value);

        store.SetLanguage("en");
        Assert.Equal("en-US", store.Language.Value);
        Assert.Equal("en-US", prefs.GetString(AppStore.LanguagePreferenceKey, string.Empty));
        Assert.Equal("Settings & About", store.T("settings.title"));
        Assert.Equal("Interface language switched to English", store.Toast.Value);

        store.SetLanguage("fr-FR");
        Assert.Equal("zh-CN", store.Language.Value);
        Assert.Equal("zh-CN", prefs.GetString(AppStore.LanguagePreferenceKey, string.Empty));
        Assert.Equal("设置与关于", store.T("settings.title"));

        // 语言选项清单（原生名称）
        Assert.Equal(2, store.LanguageOptions.Count);
        Assert.Equal("zh-CN", store.LanguageOptions[0].Code);
        Assert.Equal("简体中文", store.LanguageOptions[0].NativeName);
        Assert.Equal("en-US", store.LanguageOptions[1].Code);
        Assert.Equal("English", store.LanguageOptions[1].NativeName);

        // 未挂载/Mount 前访问不抛异常，默认 zh-CN
        var bare = new AppStore { SkipDemoDelay = true };
        Assert.Equal("zh-CN", bare.Language.Value);
        Assert.Equal("设置与关于", bare.T("settings.title"));
        bare.SetLanguage("en-US");
        Assert.Equal("en-US", bare.Language.Value);
        store.Dispose();
        bare.Dispose();
    }

    [Fact]
    public void LanguagePreference_WithCorruptOrUnknownValue_FallsBackToZhCn()
    {
        var prefs = new MemoryPreferencesStore();
        prefs.SetString(AppStore.LanguagePreferenceKey, "klingon");
        var (root, store, _) = Mount(prefs);
        Assert.Equal("zh-CN", store.Language.Value);
        Assert.Contains("新建会话", TreeText(root));
        prefs.SetString(AppStore.LanguagePreferenceKey, "en-GB");
        var (_, store2, _) = Mount(prefs);
        Assert.Equal("en-US", store2.Language.Value);
    }
}
