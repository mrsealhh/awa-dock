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

/// <summary>v2.5 键盘优先工作流 UI：命令面板最近使用与快捷键徽章、可搜索快捷键帮助、舞台窗口键盘切换。</summary>
public sealed class KeyboardUxUiTests
{
    static IEnumerable<Element> All(Element root)
    {
        foreach (var child in root.ElementChildren)
        {
            yield return child;
            foreach (var d in All(child)) yield return d;
        }
    }

    static (UIRoot Root, AppStore Store) Mount(PreferencesStore? prefs = null, Action<AppStore>? before = null)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(prefs, new DemoHostServices("Headless"));
        before?.Invoke(store);
        var pipeline = new RenderPipeline(new TestTextEngine()) { IncludeAppStyleSheets = true };
        pipeline.SetViewport(new Size(1400, 840), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(new MainView { Store = store });
        Frames(root, 6);
        return (root, store);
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

    [Fact]
    public void Palette_ShowsRecentCommands_PrioritizesMatches_AndKeyboardSelectsVisibleList()
    {
        var prefs = new MemoryPreferencesStore();
        var (root, store) = Mount(prefs);
        try
        {
            // 初始：无最近使用分组，全部命令按原列表展示；底部补充 ↑↓ 操作提示。
            PressKey(root, PhysicalKey.KeyP, KeyModifiers.Control | KeyModifiers.Shift, "P");
            Assert.True(store.PaletteOpen.Value);
            Assert.Empty(ByClass(root, "palette-section-recent"));
            Assert.Equal(store.PaletteCommands().Count, ByClass(root, "palette-command-row").Count);
            string foot = TreeText(One(root, "palette-card"));
            Assert.Contains("↑↓", foot);
            Assert.Contains("Enter", foot);
            Assert.Contains("Esc", foot);

            // 点击执行「切换主题」。
            store.SetPaletteQuery("切换主题");
            Frames(root, 2);
            Assert.True(Click(root, One(root, "cmd-theme-toggle")));
            Assert.False(store.PaletteOpen.Value);
            Assert.True(store.Dark.Value);

            // 再次打开并通过键盘 Enter 执行选中项（终端切换）。
            PressKey(root, PhysicalKey.KeyP, KeyModifiers.Control | KeyModifiers.Shift, "P");
            store.SetPaletteQuery("切换底部终端");
            Frames(root, 2);
            var input = Assert.IsType<InputElement>(One(root, "palette-input"));
            Assert.True(input.Focus());
            Frames(root, 2);
            PressKey(root, PhysicalKey.Enter, KeyModifiers.None, "Enter");
            Assert.False(store.PaletteOpen.Value);
            Assert.True(store.BottomOpen.Value);

            // 重新打开：最近使用分组出现且顺序为最近优先；全部命令仍完整且去重。
            PressKey(root, PhysicalKey.KeyP, KeyModifiers.Control | KeyModifiers.Shift, "P");
            Assert.Equal(PaletteMode.Commands, store.PaletteMode.Value);
            Assert.Contains("最近使用", TreeText(One(root, "palette-section-recent")));
            Assert.Contains("全部命令", TreeText(One(root, "palette-card")));
            var rows = ByClass(root, "palette-command-row");
            Assert.Equal(store.PaletteCommands().Count, rows.Count);
            Assert.Contains("cmd-terminal-toggle", rows[0].Classes);
            Assert.Contains("cmd-theme-toggle", rows[1].Classes);
            Assert.Contains("is-selected", rows[0].Classes);
            Assert.DoesNotContain("is-selected", rows[1].Classes);
            Assert.Equal(1, rows.Count(r => r.Classes.Contains("cmd-theme-toggle")));

            // ↑↓ 高亮与 Enter 执行使用同一份可见列表。
            input = Assert.IsType<InputElement>(One(root, "palette-input"));
            Assert.True(input.Focus());
            Frames(root, 2);
            PressKey(root, PhysicalKey.ArrowDown, KeyModifiers.None, "ArrowDown");
            rows = ByClass(root, "palette-command-row");
            Assert.Contains("is-selected", rows[1].Classes);
            Assert.DoesNotContain("is-selected", rows[0].Classes);
            PressKey(root, PhysicalKey.Enter, KeyModifiers.None, "Enter");
            Assert.False(store.PaletteOpen.Value);
            Assert.False(store.Dark.Value);
            Assert.Equal(["theme.toggle", "terminal.toggle"], store.RecentPaletteCommands().Select(c => c.Id).ToArray());

            // 查询非空：在完整命令中搜索，最近匹配优先，不重复，且不再显示最近分组标题。
            PressKey(root, PhysicalKey.KeyP, KeyModifiers.Control | KeyModifiers.Shift, "P");
            store.SetPaletteQuery("切换");
            Frames(root, 2);
            rows = ByClass(root, "palette-command-row");
            Assert.NotEmpty(rows);
            Assert.Contains("cmd-theme-toggle", rows[0].Classes);
            Assert.Contains("cmd-terminal-toggle", rows[1].Classes);
            Assert.Equal(rows.Count, rows.Select(r => string.Join(" ", r.Classes)).Distinct().Count());
            Assert.Empty(ByClass(root, "palette-section-recent"));

            // 无匹配空态清晰提示。
            store.SetPaletteQuery("zzzz-nope");
            Frames(root, 2);
            Assert.Empty(ByClass(root, "palette-command-row"));
            Assert.Contains("没有匹配", TreeText(One(root, "palette-empty")));
            store.ClosePalette();
            Frames(root, 2);

            // 快捷键徽章：只给有真实快捷键的命令显示。
            store.ApplyLayout(StageLayout.Rows2);
            Frames(root, 2);
            PressKey(root, PhysicalKey.KeyP, KeyModifiers.Control | KeyModifiers.Shift, "P");
            store.SetPaletteQuery("撤销布局");
            Frames(root, 2);
            var undoRow = One(root, "cmd-layout-undo");
            Assert.Contains("Ctrl Z", TreeText(undoRow));
            Assert.NotEmpty(ByClass(undoRow, "kbd"));
            store.SetPaletteQuery("打开帮助与快捷键");
            Frames(root, 2);
            var helpRow = One(root, "cmd-help-open");
            Assert.Contains("F1", TreeText(helpRow));

            // 最近使用写入偏好。
            Assert.Contains("theme.toggle", prefs.GetString(AppStore.RecentPalettePreferenceKey, string.Empty));
            Assert.Contains("terminal.toggle", prefs.GetString(AppStore.RecentPalettePreferenceKey, string.Empty));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void HelpCenter_F1OpensFromFocusedInput_SearchFilters_EmptyStateClearAndEscCloses()
    {
        var prefs = new MemoryPreferencesStore();
        var (root, store) = Mount(prefs);
        try
        {
            // 输入框聚焦时 F1 仍可打开帮助（并让出命令面板）。
            PressKey(root, PhysicalKey.KeyP, KeyModifiers.Control | KeyModifiers.Shift, "P");
            var paletteInput = Assert.IsType<InputElement>(One(root, "palette-input"));
            Assert.True(paletteInput.Focus());
            Frames(root, 2);
            PressKey(root, PhysicalKey.F1, KeyModifiers.None, "F1");
            Assert.False(store.PaletteOpen.Value);
            Assert.Equal("help", store.Dialog.Value);
            Assert.Empty(ByClass(root, "palette-card"));

            var helpDialog = One(root, "help-dialog");
            string text = TreeText(helpDialog);
            Assert.Contains("帮助与快捷键", text);
            Assert.Contains("全局与导航", text);
            Assert.Contains("工作台与布局", text);
            Assert.Contains("终端与面板", text);
            Assert.Contains("文件与编辑器", text);
            Assert.Contains("鼠标手势", text);
            Assert.NotEmpty(ByClass(root, "help-group"));
            Assert.NotEmpty(ByClass(root, "help-shortcut-row"));
            Assert.Contains("Ctrl + Shift + P", text);
            Assert.Contains("Ctrl + Tab", text);
            Assert.Contains("F1", text);

            // 搜索框即时过滤。
            var helpInput = Assert.IsType<InputElement>(One(root, "help-search-input"));
            Assert.True(helpInput.Focus());
            Frames(root, 2);
            root.Input.DispatchTextInput("ctrl+shift+p");
            Frames(root, 3);
            Assert.Equal("ctrl+shift+p", store.HelpQuery.Value);
            Assert.NotEmpty(ByClass(root, "help-shortcut-row"));
            Assert.Contains("Ctrl + Shift + P", TreeText(One(root, "help-dialog")));
            Assert.DoesNotContain("保存当前编辑标签", TreeText(One(root, "help-dialog")));

            // 多 token 且大小写不敏感。
            store.SetHelpQuery("SHIFT ctrl p");
            Frames(root, 2);
            Assert.NotEmpty(ByClass(root, "help-shortcut-row"));

            // 无匹配空态。
            store.SetHelpQuery("zzzz-nope");
            Frames(root, 2);
            Assert.Empty(ByClass(root, "help-shortcut-row"));
            var empty = One(root, "help-empty");
            Assert.Contains("没有匹配", TreeText(empty));
            Assert.Contains("zzzz-nope", TreeText(empty));

            // 清空按钮恢复完整目录。
            Assert.True(Click(root, One(root, "help-search-clear")));
            Assert.Equal(string.Empty, store.HelpQuery.Value);
            Assert.NotEmpty(ByClass(root, "help-shortcut-row"));
            Assert.Empty(ByClass(root, "help-search-clear"));

            // Esc 关闭帮助（即使搜索框聚焦）。
            helpInput = Assert.IsType<InputElement>(One(root, "help-search-input"));
            Assert.True(helpInput.Focus());
            Frames(root, 2);
            PressKey(root, PhysicalKey.Escape, KeyModifiers.None, "Escape");
            Assert.Null(store.Dialog.Value);
            Assert.Empty(ByClass(root, "help-dialog"));

            // F1 再次打开 / 关闭切换。
            PressKey(root, PhysicalKey.F1, KeyModifiers.None, "F1");
            Assert.Equal("help", store.Dialog.Value);
            PressKey(root, PhysicalKey.F1, KeyModifiers.None, "F1");
            Assert.Null(store.Dialog.Value);

            // 其他对话框打开时 F1 不抢占；Esc 不误关其他对话框（沿用其既有行为）。
            store.OpenDialog("settings");
            Frames(root, 2);
            PressKey(root, PhysicalKey.F1, KeyModifiers.None, "F1");
            Assert.Equal("settings", store.Dialog.Value);
            Assert.Empty(ByClass(root, "help-dialog"));
            PressKey(root, PhysicalKey.Escape, KeyModifiers.None, "Escape");
            Assert.Equal("settings", store.Dialog.Value);
            store.CloseDialog();
            Frames(root, 2);
            Assert.Null(store.Dialog.Value);

            // 英文文案与空态本地化。
            store.SetLanguage("en-US");
            PressKey(root, PhysicalKey.F1, KeyModifiers.None, "F1");
            Assert.Equal("help", store.Dialog.Value);
            string en = TreeText(One(root, "help-dialog"));
            Assert.Contains("Help & Shortcuts", en);
            Assert.Contains("Global & Navigation", en);
            Assert.Contains("Save Current Editor Tab", en);
            Assert.Contains("Open global search", en);
            Assert.Contains("Got It", en);
            store.SetHelpQuery("zzzz-nope");
            Frames(root, 2);
            Assert.Contains("No shortcuts match", TreeText(One(root, "help-empty")));
            store.CloseDialog();
            Frames(root, 2);
            Assert.Null(store.Dialog.Value);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void StageShortcuts_CtrlTab_AltNumber_SwitchWindows_RespectOverlays_AndKeepInputTyping()
    {
        var (root, store) = Mount();
        try
        {
            var order = store.StageSwitchableWindows();
            Assert.True(order.Count >= 2);
            Assert.Equal(order[0], store.Dock.Value.ActiveId);

            PressKey(root, PhysicalKey.Tab, KeyModifiers.Control, "Tab");
            Assert.Equal(order[1], store.Dock.Value.ActiveId);
            PressKey(root, PhysicalKey.Tab, KeyModifiers.Control | KeyModifiers.Shift, "Tab");
            Assert.Equal(order[0], store.Dock.Value.ActiveId);

            PressKey(root, PhysicalKey.Digit2, KeyModifiers.Alt, "2");
            Assert.Equal(order[1], store.Dock.Value.ActiveId);
            PressKey(root, PhysicalKey.Digit1, KeyModifiers.Alt, "1");
            Assert.Equal(order[0], store.Dock.Value.ActiveId);
            PressKey(root, PhysicalKey.Digit9, KeyModifiers.Alt, "9");
            Assert.Equal(order[0], store.Dock.Value.ActiveId);

            // 打开第三个浮窗后，Alt+3 按顺序激活它。
            store.OpenChat("demo-review");
            Frames(root, 3);
            var order3 = store.StageSwitchableWindows();
            Assert.True(order3.Count >= 3);
            Assert.Equal("chat:demo-review", order3[2]);
            PressKey(root, PhysicalKey.Digit1, KeyModifiers.Alt, "1");
            Assert.Equal(order3[0], store.Dock.Value.ActiveId);
            PressKey(root, PhysicalKey.Digit3, KeyModifiers.Alt, "3");
            Assert.Equal("chat:demo-review", store.Dock.Value.ActiveId);

            // 命令面板打开时不抢键（Ctrl+Tab / Alt+数字不影响舞台窗口，面板保持打开）。
            PressKey(root, PhysicalKey.KeyP, KeyModifiers.Control | KeyModifiers.Shift, "P");
            Assert.True(store.PaletteOpen.Value);
            string active = store.Dock.Value.ActiveId!;
            PressKey(root, PhysicalKey.Tab, KeyModifiers.Control, "Tab");
            Assert.Equal(active, store.Dock.Value.ActiveId);
            PressKey(root, PhysicalKey.Digit2, KeyModifiers.Alt, "2");
            Assert.Equal(active, store.Dock.Value.ActiveId);
            Assert.True(store.PaletteOpen.Value);
            PressKey(root, PhysicalKey.Escape, KeyModifiers.None, "Escape");
            Assert.False(store.PaletteOpen.Value);

            // 帮助对话框打开时不抢键；Esc 关闭帮助。
            PressKey(root, PhysicalKey.F1, KeyModifiers.None, "F1");
            Assert.Equal("help", store.Dialog.Value);
            PressKey(root, PhysicalKey.Tab, KeyModifiers.Control, "Tab");
            Assert.Equal(active, store.Dock.Value.ActiveId);
            PressKey(root, PhysicalKey.Digit2, KeyModifiers.Alt, "2");
            Assert.Equal(active, store.Dock.Value.ActiveId);
            PressKey(root, PhysicalKey.Escape, KeyModifiers.None, "Escape");
            Assert.Null(store.Dialog.Value);

            // 输入框聚焦时普通字符不影响舞台切换，也不误触发面板 / 对话框。
            var composer = Assert.IsType<InputElement>(ByClass(root, "composer-text").First());
            Assert.True(composer.Focus());
            Frames(root, 2);
            active = store.Dock.Value.ActiveId!;
            root.Input.DispatchTextInput("1");
            Frames(root, 2);
            Assert.Equal(active, store.Dock.Value.ActiveId);
            Assert.False(store.PaletteOpen.Value);
            Assert.Null(store.Dialog.Value);

            // 输入框聚焦时 Ctrl+Tab 仍生效。
            PressKey(root, PhysicalKey.Tab, KeyModifiers.Control, "Tab");
            Assert.NotEqual(active, store.Dock.Value.ActiveId);

            // 命令面板命令与最近使用联动。
            var before = store.Dock.Value.ActiveId;
            Assert.True(store.ExecutePaletteCommand("window.next"));
            Assert.NotEqual(before, store.Dock.Value.ActiveId);
            Assert.Equal("window.next", store.RecentPaletteCommands()[0].Id);
        }
        finally
        {
            store.Dispose();
        }
    }
}
