using System;
using System.Collections.Generic;
using System.Linq;
using AwaDock.Core;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.Platform;
using Xunit;

namespace AwaDock.Tests;

/// <summary>v2.5 键盘 UX Store 规则：命令最近使用、快捷键帮助数据过滤、舞台窗口键盘切换。</summary>
public sealed class KeyboardUxStoreTests
{
    static AppStore NewStore(PreferencesStore? prefs = null)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(prefs, new DemoHostServices("Headless"));
        return store;
    }

    // ---------------------------------------------------------------- palette recent

    [Fact]
    public void RecentPaletteCommands_RecordDedupeCapFilterAndPersist()
    {
        var prefs = new MemoryPreferencesStore();
        var store = NewStore(prefs);
        try
        {
            Assert.Empty(store.RecentPaletteCommands());
            Assert.False(store.ExecutePaletteCommand(string.Empty));
            Assert.False(store.ExecutePaletteCommand("unknown.command"));
            Assert.False(store.ExecutePaletteCommand("layout.undo")); // disabled
            Assert.Empty(store.RecentPaletteCommands());

            store.RecordRecentPaletteCommand(string.Empty);
            store.RecordRecentPaletteCommand("unknown.command");
            store.RecordRecentPaletteCommand("layout.redo"); // disabled
            Assert.Empty(store.RecentPaletteCommands());

            Assert.True(store.ExecutePaletteCommand("theme.toggle"));
            Assert.Equal(["theme.toggle"], store.RecentPaletteCommands().Select(c => c.Id).ToArray());
            Assert.True(store.ExecutePaletteCommand("terminal.toggle"));
            Assert.Equal(["terminal.toggle", "theme.toggle"], store.RecentPaletteCommands().Select(c => c.Id).ToArray());
            Assert.True(store.ExecutePaletteCommand("theme.toggle"));
            Assert.Equal(["theme.toggle", "terminal.toggle"], store.RecentPaletteCommands().Select(c => c.Id).ToArray());

            foreach (string id in new[] { "layout.single", "layout.rows2", "layout.quad", "tool.git", "tool.files" })
                Assert.True(store.ExecutePaletteCommand(id), id);
            Assert.Equal(
                ["tool.files", "tool.git", "layout.quad", "layout.rows2", "layout.single", "theme.toggle"],
                store.RecentPaletteCommands().Select(c => c.Id).ToArray());

            Assert.True(store.ExecutePaletteCommand("help.open"));
            store.CloseDialog();
            Assert.Equal(
                ["help.open", "tool.files", "tool.git", "layout.quad", "layout.rows2", "layout.single"],
                store.RecentPaletteCommands().Select(c => c.Id).ToArray());
            Assert.Equal(AppStore.MaxRecentPaletteCommands, store.RecentPaletteCommands().Count);
            Assert.Equal(AppStore.MaxRecentPaletteCommands, store.RecentPaletteCommandIds.Value.Count);
            Assert.Contains("help.open", prefs.GetString(AppStore.RecentPalettePreferenceKey, string.Empty));

            // 持久化 roundtrip：新 Store 读取同一偏好恢复顺序。
            var restored = NewStore(prefs);
            try
            {
                Assert.Equal(
                    ["help.open", "tool.files", "tool.git", "layout.quad", "layout.rows2", "layout.single"],
                    restored.RecentPaletteCommands().Select(c => c.Id).ToArray());
            }
            finally
            {
                restored.Dispose();
            }

            store.ClearRecentPaletteCommands();
            Assert.Empty(store.RecentPaletteCommands());
            Assert.Equal(string.Empty, prefs.GetString(AppStore.RecentPalettePreferenceKey, string.Empty));
            var cleared = NewStore(prefs);
            try
            {
                Assert.Empty(cleared.RecentPaletteCommands());
            }
            finally
            {
                cleared.Dispose();
            }
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void RecentPaletteCommands_LoadsFilteredDedupedCappedAndToleratesCorruptOrFreshPrefs()
    {
        var prefs = new MemoryPreferencesStore();
        prefs.SetString(
            AppStore.RecentPalettePreferenceKey,
            "bogus.id\nlayout.quad\nlayout.quad\n\nwindow.next\ntheme.toggle\nterminal.toggle\ntool.git\nsettings.open\nlayout.rows2\n");
        var store = NewStore(prefs);
        try
        {
            Assert.Equal(
                ["layout.quad", "window.next", "theme.toggle", "terminal.toggle", "tool.git", "settings.open"],
                store.RecentPaletteCommands().Select(c => c.Id).ToArray());
            // 未知 Id 不进入内部列表，后续写入也不会保留。
            store.RecordRecentPaletteCommand("theme.toggle");
            Assert.DoesNotContain("bogus.id", prefs.GetString(AppStore.RecentPalettePreferenceKey, string.Empty));
        }
        finally
        {
            store.Dispose();
        }

        var corruptPrefs = new MemoryPreferencesStore();
        corruptPrefs.SetString(AppStore.RecentPalettePreferenceKey, "only-garbage\nmore-garbage");
        var corrupt = NewStore(corruptPrefs);
        try
        {
            Assert.Empty(corrupt.RecentPaletteCommands());
        }
        finally
        {
            corrupt.Dispose();
        }

        // 兼容 JSON 字符串数组格式，且同样过滤未知 / 重复 Id。
        var jsonPrefs = new MemoryPreferencesStore();
        jsonPrefs.SetString(AppStore.RecentPalettePreferenceKey, "[\"theme.toggle\",\"unknown.id\",\"layout.quad\",\"theme.toggle\"]");
        var jsonStore = NewStore(jsonPrefs);
        try
        {
            Assert.Equal(["theme.toggle", "layout.quad"], jsonStore.RecentPaletteCommands().Select(c => c.Id).ToArray());
        }
        finally
        {
            jsonStore.Dispose();
        }

        // 与 --fresh 一致：不传入偏好（null）时不读取旧记录。
        var fresh = NewStore(null);
        try
        {
            Assert.Empty(fresh.RecentPaletteCommands());
        }
        finally
        {
            fresh.Dispose();
        }
    }

    [Fact]
    public void VisiblePaletteCommands_PrioritizeRecentAndQueryMatchesWithoutDuplicates()
    {
        var store = NewStore();
        try
        {
            var all = store.PaletteCommands();
            Assert.Equal(all.Select(c => c.Id), store.VisiblePaletteCommands().Select(c => c.Id));

            Assert.True(store.ExecutePaletteCommand("terminal.toggle"));
            Assert.True(store.ExecutePaletteCommand("theme.toggle"));
            Assert.Equal(["theme.toggle", "terminal.toggle"], store.RecentPaletteCommands().Select(c => c.Id).ToArray());

            var visible = store.VisiblePaletteCommands();
            Assert.Equal(all.Count, visible.Count);
            Assert.Equal(all.Count, visible.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count());
            Assert.Equal("theme.toggle", visible[0].Id);
            Assert.Equal("terminal.toggle", visible[1].Id);
            Assert.Equal(
                all.Where(c => c.Id is not ("theme.toggle" or "terminal.toggle")).Select(c => c.Id),
                visible.Skip(2).Select(c => c.Id));

            store.OpenPalette(PaletteMode.Commands);
            store.SetPaletteQuery("切换");
            var filtered = store.FilteredPaletteCommands();
            var matched = store.VisiblePaletteCommands();
            Assert.Equal(filtered.Select(c => c.Id), matched.Select(c => c.Id));
            Assert.Equal(filtered.Count, matched.Count);
            Assert.Equal(filtered.Count, matched.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count());
            Assert.Equal("theme.toggle", matched[0].Id);
            Assert.Equal("terminal.toggle", matched[1].Id);
            var allOrder = all.Select(c => c.Id).ToList();
            var restIds = matched.Skip(2).Select(c => c.Id).ToList();
            Assert.Equal(restIds.OrderBy(id => allOrder.IndexOf(id)).ToList(), restIds);
            Assert.Equal(0, store.VisiblePaletteCommandIndex("theme.toggle"));
            Assert.Equal(1, store.VisiblePaletteCommandIndex("terminal.toggle"));
            Assert.Equal(-1, store.VisiblePaletteCommandIndex("zzz-unknown"));

            // 上下键选择使用同一份可见列表长度。
            store.MovePaletteSelection(1);
            Assert.Equal(1, store.PaletteMove.Value);
            store.MovePaletteSelection(9999);
            Assert.Equal(matched.Count - 1, store.PaletteMove.Value);
            store.MovePaletteSelection(-9999);
            Assert.Equal(0, store.PaletteMove.Value);

            store.SetPaletteQuery("zzzz-nope");
            Assert.Empty(store.VisiblePaletteCommands());
            Assert.Empty(store.FilteredPaletteCommands());
            Assert.Empty(store.VisiblePaletteCommands());
            store.ClosePalette();
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void PaletteCommandKeysAndShortcuts_AreLocalizedAndComplete()
    {
        var store = NewStore();
        try
        {
            foreach (var cmd in store.PaletteCommands())
            {
                string titleKey = "palette.cmd." + cmd.Id + ".title";
                string hintKey = "palette.cmd." + cmd.Id + ".hint";
                Assert.True(Localization.HasKey(titleKey, Localization.ZhCn), titleKey);
                Assert.True(Localization.HasKey(hintKey, Localization.ZhCn), hintKey);
                Assert.True(Localization.HasKey(titleKey, Localization.EnUs), titleKey);
                Assert.True(Localization.HasKey(hintKey, Localization.EnUs), hintKey);
                Assert.False(string.IsNullOrWhiteSpace(store.LocalizeCommandTitle(cmd)));
                Assert.False(string.IsNullOrWhiteSpace(store.LocalizeCommandHint(cmd)));
            }

            string[] shortcutIds = ["layout.undo", "layout.redo", "window.next", "window.prev", "terminal.focus", "help.open", "editor.save", "editor.saveAll"];
            foreach (string id in shortcutIds)
            {
                var cmd = store.PaletteCommands().Single(c => c.Id == id);
                Assert.False(string.IsNullOrWhiteSpace(cmd.Shortcut), "missing shortcut badge for " + id);
            }
            Assert.Equal("Ctrl Z", store.PaletteCommands().Single(c => c.Id == "layout.undo").Shortcut);
            Assert.Equal("Ctrl Shift Z", store.PaletteCommands().Single(c => c.Id == "layout.redo").Shortcut);
            Assert.Equal("Ctrl Tab", store.PaletteCommands().Single(c => c.Id == "window.next").Shortcut);
            Assert.Equal("Ctrl Shift Tab", store.PaletteCommands().Single(c => c.Id == "window.prev").Shortcut);
            Assert.Equal("Ctrl `", store.PaletteCommands().Single(c => c.Id == "terminal.focus").Shortcut);
            Assert.Equal("F1", store.PaletteCommands().Single(c => c.Id == "help.open").Shortcut);
            Assert.Equal("Ctrl S", store.PaletteCommands().Single(c => c.Id == "editor.save").Shortcut);
            Assert.Equal("Ctrl Shift S", store.PaletteCommands().Single(c => c.Id == "editor.saveAll").Shortcut);

            store.SetLanguage("en-US");
            Assert.Equal("Window", store.LocalizeCommandGroup(store.PaletteCommands().Single(c => c.Id == "window.next")));
            Assert.Contains(" shortcuts", " " + store.PaletteCommands().Single(c => c.Id == "help.open").Keywords);
            store.SetLanguage("zh-CN");
        }
        finally
        {
            store.Dispose();
        }
    }

    // ---------------------------------------------------------------- stage window switching

    [Fact]
    public void StageWindowCycling_UsesStableOrder_SkipsMinimized_IncludesFloating_AndSingleNoOp()
    {
        var store = NewStore();
        try
        {
            var order = store.StageSwitchableWindows();
            Assert.Equal(2, order.Count);
            var leaves = DockEngine.TreeLeaves(store.Dock.Value).Where(l => l.WindowId is not null).Select(l => l.WindowId!).ToArray();
            Assert.Equal(leaves, order.ToArray());
            string first = order[0];
            string second = order[1];
            Assert.Equal(first, store.Dock.Value.ActiveId);
            Assert.True(store.IsPaletteCommandEnabled("window.next"));
            Assert.True(store.IsPaletteCommandEnabled("window.prev"));

            Assert.True(store.CycleStageWindow(1));
            Assert.Equal(second, store.Dock.Value.ActiveId);
            Assert.True(store.CycleStageWindow(1));
            Assert.Equal(first, store.Dock.Value.ActiveId);
            Assert.True(store.CycleStageWindow(-1));
            Assert.Equal(second, store.Dock.Value.ActiveId);
            Assert.False(store.CycleStageWindow(0));

            // 最小化窗口不参与切换；仅剩一个可见窗口时 no-op。
            store.MinimizeWindow(second);
            Assert.Equal([first], store.StageSwitchableWindows());
            Assert.False(store.CycleStageWindow(1));
            Assert.False(store.CycleStageWindow(-1));
            store.FocusWindow(second);
            Assert.Equal(2, store.StageSwitchableWindowCount());

            // 可见浮窗纳入切换，位于停靠窗口之后并按 Id 稳定排序。
            store.PopOutTool("git");
            var orderWithFloat = store.StageSwitchableWindows();
            Assert.Equal(3, orderWithFloat.Count);
            Assert.Equal(orderWithFloat.Count, orderWithFloat.Distinct(StringComparer.Ordinal).Count());
            Assert.Equal(first, orderWithFloat[0]);
            Assert.Equal(second, orderWithFloat[1]);
            Assert.Equal("tool:git", orderWithFloat[2]);

            string start = store.Dock.Value.ActiveId!;
            var visited = new List<string>();
            for (int i = 0; i < orderWithFloat.Count; i++)
            {
                Assert.True(store.CycleStageWindow(1));
                visited.Add(store.Dock.Value.ActiveId!);
                Assert.Equal(orderWithFloat, store.StageSwitchableWindows()); // 聚焦不会改变切换顺序
            }
            Assert.Equal(start, store.Dock.Value.ActiveId);
            Assert.Equal(orderWithFloat.Count, visited.Distinct(StringComparer.Ordinal).Count());

            // 浮窗最小化后同样被排除。
            store.MinimizeWindow("tool:git");
            Assert.DoesNotContain("tool:git", store.StageSwitchableWindows());
            Assert.Equal(2, store.StageSwitchableWindowCount());

            // 只留一个窗口：命令禁用且执行不记录最近使用。
            var remaining = store.StageSwitchableWindows();
            foreach (string id in remaining.Skip(1)) store.CloseWindow(id);
            Assert.Single(store.StageSwitchableWindows());
            Assert.False(store.CycleStageWindow(1));
            Assert.False(store.IsPaletteCommandEnabled("window.next"));
            Assert.False(store.IsPaletteCommandEnabled("window.prev"));
            Assert.False(store.ExecutePaletteCommand("window.next"));
            Assert.Empty(store.RecentPaletteCommands());
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void FocusStageWindowAt_ActivatesNth_HandlesOutOfRange_AndCycleDoesNotPolluteHistory()
    {
        var store = NewStore();
        try
        {
            store.OpenChat("demo-review");
            var order = store.StageSwitchableWindows();
            Assert.True(order.Count >= 3);
            Assert.Contains("chat:demo-review", order);

            Assert.True(store.FocusStageWindowAt(1));
            Assert.Equal(order[0], store.Dock.Value.ActiveId);
            Assert.True(store.FocusStageWindowAt(2));
            Assert.Equal(order[1], store.Dock.Value.ActiveId);
            Assert.True(store.FocusStageWindowAt(3));
            Assert.Equal(order[2], store.Dock.Value.ActiveId);

            string active = store.Dock.Value.ActiveId!;
            Assert.False(store.FocusStageWindowAt(0));
            Assert.False(store.FocusStageWindowAt(-1));
            Assert.False(store.FocusStageWindowAt(order.Count + 1));
            Assert.False(store.FocusStageWindowAt(99));
            Assert.Equal(active, store.Dock.Value.ActiveId);
            Assert.False(store.FocusStageWindowAt(3)); // 已激活窗口 no-op

            // 切换可见窗口不应写入布局历史：撤销仍回到布局变更之前。
            StageLayout before = store.Dock.Value.Layout;
            store.ApplyLayout(before == StageLayout.Rows2 ? StageLayout.Columns2 : StageLayout.Rows2);
            var orderNow = store.StageSwitchableWindows();
            for (int i = 0; i < orderNow.Count; i++) store.CycleStageWindow(1);
            Assert.True(store.CanUndoLayout.Value);
            Assert.True(store.UndoLayout());
            Assert.Equal(before, store.Dock.Value.Layout);

            // 命令窗口切换同样使用最近记录。
            store.OpenPalette(PaletteMode.Commands);
            Assert.True(store.ExecutePaletteCommand("window.prev"));
            Assert.Equal("window.prev", store.RecentPaletteCommands()[0].Id);
        }
        finally
        {
            store.Dispose();
        }
    }

    // ---------------------------------------------------------------- help center data / filter

    [Fact]
    public void HelpShortcuts_FilterByTitleHintAndKeys_AreCaseInsensitiveMultiToken_AndEmptyOnMiss()
    {
        var store = NewStore();
        try
        {
            var allGroups = store.FilteredHelpShortcuts();
            Assert.Equal(ShortcutCatalog.Groups.Count, allGroups.Count);
            Assert.Equal(ShortcutCatalog.Groups.Sum(g => g.Items.Count), store.HelpShortcutCount());
            Assert.Equal(store.HelpShortcutCount(), allGroups.Sum(g => g.Items.Count));
            var allItems = allGroups.SelectMany(g => g.Items).ToList();
            Assert.Equal(allItems.Count, allItems.Select(i => i.Id).Distinct(StringComparer.Ordinal).Count());
            Assert.All(allItems, i =>
            {
                Assert.False(string.IsNullOrWhiteSpace(i.Title));
                Assert.False(string.IsNullOrWhiteSpace(i.Hint));
                Assert.NotEmpty(i.Keys);
                Assert.False(string.IsNullOrWhiteSpace(i.KeysText));
            });
            Assert.All(allGroups, g => Assert.False(string.IsNullOrWhiteSpace(g.Title)));

            // 按键字符串（带空格 / 紧凑 / 大小写不敏感 / 多 token 顺序无关）
            store.SetHelpQuery("ctrl+shift+p");
            var hits = store.FilteredHelpShortcuts().SelectMany(g => g.Items).ToList();
            Assert.Contains(hits, i => i.Id == "commands.palette");
            Assert.DoesNotContain(hits, i => i.Id == "editor.saveAll");
            store.SetHelpQuery("P SHIFT CTRL");
            Assert.Contains(store.FilteredHelpShortcuts().SelectMany(g => g.Items), i => i.Id == "commands.palette");
            store.SetHelpQuery("Ctrl+Shift+S");
            Assert.Contains(store.FilteredHelpShortcuts().SelectMany(g => g.Items), i => i.Id == "editor.saveAll");
            store.SetHelpQuery("Ctrl+S");
            var saveHits = store.FilteredHelpShortcuts().SelectMany(g => g.Items).Select(i => i.Id).ToList();
            Assert.Contains("editor.save", saveHits);
            Assert.DoesNotContain("editor.saveAll", saveHits);

            // 标题 / 说明 / 关键词
            store.SetHelpQuery("保存");
            var zhSave = store.FilteredHelpShortcuts().SelectMany(g => g.Items).Select(i => i.Id).ToList();
            Assert.Contains("editor.save", zhSave);
            Assert.Contains("editor.saveAll", zhSave);
            store.SetHelpQuery("窗口 alt");
            Assert.Contains(store.FilteredHelpShortcuts().SelectMany(g => g.Items), i => i.Id == "window.nth");

            store.SetLanguage("en-US");
            store.SetHelpQuery("save");
            Assert.Contains(store.FilteredHelpShortcuts().SelectMany(g => g.Items), i => i.Id == "editor.save");
            store.SetHelpQuery("floating window");
            var gestureHits = store.FilteredHelpShortcuts().SelectMany(g => g.Items).Select(i => i.Id).ToList();
            Assert.Contains("gesture.sessionDrag", gestureHits);
            Assert.All(store.FilteredHelpShortcuts(), g => Assert.DoesNotContain("Ctrl", g.Title));

            store.SetHelpQuery("zzzz-nope");
            Assert.Empty(store.FilteredHelpShortcuts());
            Assert.Empty(store.SearchHelpShortcuts("zzzz-nope"));
            store.ClearHelpQuery();
            Assert.Equal(string.Empty, store.HelpQuery.Value);
            Assert.Equal(ShortcutCatalog.Groups.Count, store.FilteredHelpShortcuts().Count);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void HelpDialog_OpenCloseAndPaletteCommandUseExistingDialogMechanism()
    {
        var store = NewStore();
        try
        {
            store.OpenPalette(PaletteMode.Search);
            store.SetHelpQuery("save");
            store.OpenHelpDialog();
            Assert.Equal("help", store.Dialog.Value);
            Assert.False(store.PaletteOpen.Value);
            Assert.Equal(string.Empty, store.HelpQuery.Value);
            store.SetHelpQuery("ctrl");
            store.CloseDialog();
            Assert.Null(store.Dialog.Value);
            Assert.Equal(string.Empty, store.HelpQuery.Value);

            Assert.True(store.ExecutePaletteCommand("help.open"));
            Assert.Equal("help", store.Dialog.Value);
            Assert.Equal("help.open", store.RecentPaletteCommands()[0].Id);
            store.OpenDialog("help");
            Assert.Equal("help", store.Dialog.Value);
            store.CloseDialog();
            Assert.Null(store.Dialog.Value);
        }
        finally
        {
            store.Dispose();
        }
    }
}
