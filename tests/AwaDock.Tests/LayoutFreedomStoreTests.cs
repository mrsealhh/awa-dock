using System;
using System.Collections.Generic;
using System.Linq;
using AwaDock.Core;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.Platform;
using Xunit;

namespace AwaDock.Tests;

/// <summary>v2.8 布局自由度：面板尺寸偏好、专注模式、紧凑密度与设置/命令整合（Store 层）。</summary>
public sealed class LayoutFreedomStoreTests
{
    static AppStore NewStore(PreferencesStore? prefs = null)
    {
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 600_000 };
        store.AttachPreferences(prefs ?? new MemoryPreferencesStore(), new DemoHostServices("Headless"));
        return store;
    }

    [Fact]
    public void PanelSizes_Defaults_Clamp_AndPersistRoundTrip()
    {
        var prefs = new MemoryPreferencesStore();
        var store = NewStore(prefs);
        try
        {
            Assert.Equal(272, store.SidebarWidth.Value);
            Assert.Equal(348, store.RightDockWidth.Value);
            Assert.Equal(236, store.BottomDockHeight.Value);
            Assert.False(store.CompactMode.Value);
            Assert.False(store.FocusMode.Value);

            // 越界 clamp。
            store.SetSidebarWidth(10);
            Assert.Equal(AppStore.MinSidebarWidth, store.SidebarWidth.Value);
            store.SetSidebarWidth(9999);
            Assert.Equal(AppStore.MaxSidebarWidth, store.SidebarWidth.Value);
            store.SetRightDockWidth(10);
            Assert.Equal(AppStore.MinRightDockWidth, store.RightDockWidth.Value);
            store.SetRightDockWidth(9999);
            Assert.Equal(AppStore.MaxRightDockWidth, store.RightDockWidth.Value);
            store.SetBottomDockHeight(10);
            Assert.Equal(AppStore.MinBottomDockHeight, store.BottomDockHeight.Value);
            store.SetBottomDockHeight(9999);
            Assert.Equal(AppStore.MaxBottomDockHeight, store.BottomDockHeight.Value);

            // 合法值写入偏好并可 roundtrip。
            store.SetSidebarWidth(320.5);
            store.SetRightDockWidth(430);
            store.SetBottomDockHeight(300);
            Assert.Equal(320.5, store.SidebarWidth.Value);
            Assert.Equal(430, store.RightDockWidth.Value);
            Assert.Equal(300, store.BottomDockHeight.Value);
            Assert.Equal("320.5", prefs.GetString(AppStore.PrefSidebarWidth, string.Empty));
            Assert.Equal("430", prefs.GetString(AppStore.PrefRightDockWidth, string.Empty));
            Assert.Equal("300", prefs.GetString(AppStore.PrefBottomDockHeight, string.Empty));
        }
        finally { store.Dispose(); }

        var rebuilt = NewStore(prefs);
        try
        {
            Assert.Equal(320.5, rebuilt.SidebarWidth.Value);
            Assert.Equal(430, rebuilt.RightDockWidth.Value);
            Assert.Equal(300, rebuilt.BottomDockHeight.Value);

            rebuilt.ResetPanelSizes();
            Assert.Equal(AppStore.DefaultSidebarWidth, rebuilt.SidebarWidth.Value);
            Assert.Equal(AppStore.DefaultRightDockWidth, rebuilt.RightDockWidth.Value);
            Assert.Equal(AppStore.DefaultBottomDockHeight, rebuilt.BottomDockHeight.Value);
            Assert.Equal("272", prefs.GetString(AppStore.PrefSidebarWidth, string.Empty));
            Assert.Equal("348", prefs.GetString(AppStore.PrefRightDockWidth, string.Empty));
            Assert.Equal("236", prefs.GetString(AppStore.PrefBottomDockHeight, string.Empty));
        }
        finally { rebuilt.Dispose(); }
    }

    [Fact]
    public void PanelSizes_PreferenceLoad_ClampsOutOfRange_AndIgnoresCorruption()
    {
        var prefs = new MemoryPreferencesStore();
        prefs.SetString(AppStore.PrefSidebarWidth, "9999");
        prefs.SetString(AppStore.PrefRightDockWidth, "1");
        prefs.SetString(AppStore.PrefBottomDockHeight, "not-a-number");
        var store = NewStore(prefs);
        try
        {
            Assert.Equal(AppStore.MaxSidebarWidth, store.SidebarWidth.Value);
            Assert.Equal(AppStore.MinRightDockWidth, store.RightDockWidth.Value);
            Assert.Equal(AppStore.DefaultBottomDockHeight, store.BottomDockHeight.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void FocusMode_TogglesWithoutTouchingUnderlyingPanelState_AndIsSessionOnly()
    {
        var prefs = new MemoryPreferencesStore();
        var store = NewStore(prefs);
        try
        {
            store.SetToolPanel("git");
            store.ToggleBottom();
            Assert.True(store.SidebarOpen.Value);
            Assert.True(store.RightOpen.Value);
            Assert.Equal("git", store.RightTool.Value);
            Assert.True(store.BottomOpen.Value);
            string dockBefore = DockJson.Serialize(store.Dock.Value);
            bool undoBefore = store.CanUndoLayout.Value;

            store.EnterFocusMode();
            Assert.True(store.FocusMode.Value);
            store.ToggleFocusMode();
            Assert.False(store.FocusMode.Value);
            store.ToggleFocusMode();
            Assert.True(store.FocusMode.Value);

            // 底层面板开合 / 右工具 / 底部面板 / 布局历史均保持不变。
            Assert.True(store.SidebarOpen.Value);
            Assert.True(store.RightOpen.Value);
            Assert.Equal("git", store.RightTool.Value);
            Assert.True(store.BottomOpen.Value);
            Assert.Equal(dockBefore, DockJson.Serialize(store.Dock.Value));
            Assert.Equal(undoBefore, store.CanUndoLayout.Value);
            Assert.DoesNotContain(AppStore.PrefCompact, prefs.GetString(AppStore.PrefCompact, string.Empty));
            Assert.Null(prefs.GetString("awadock.focus.v1", null));

            // 退出恢复（底层状态本就未变）。
            store.ExitFocusMode();
            Assert.False(store.FocusMode.Value);
            store.ExitFocusMode();
            Assert.False(store.FocusMode.Value);
        }
        finally { store.Dispose(); }

        // 重建 Store：专注模式不持久化，默认 false；面板开合仍按偏好恢复。
        var rebuilt = NewStore(prefs);
        try
        {
            Assert.False(rebuilt.FocusMode.Value);
            Assert.Equal("git", rebuilt.RightTool.Value);
            Assert.True(rebuilt.BottomOpen.Value);
        }
        finally { rebuilt.Dispose(); }
    }

    [Fact]
    public void CompactMode_Persists_Restores_AndResets()
    {
        var prefs = new MemoryPreferencesStore();
        var store = NewStore(prefs);
        try
        {
            store.ToggleCompactMode();
            Assert.True(store.CompactMode.Value);
            Assert.True(prefs.GetBool(AppStore.PrefCompact, false));
            store.SetCompactMode(true);
            Assert.True(store.CompactMode.Value);
            store.SetCompactMode(false);
            Assert.False(store.CompactMode.Value);
            Assert.False(prefs.GetBool(AppStore.PrefCompact, true));
            store.SetCompactMode(true);
        }
        finally { store.Dispose(); }

        var rebuilt = NewStore(prefs);
        try
        {
            Assert.True(rebuilt.CompactMode.Value);
            Assert.True(prefs.GetBool(AppStore.PrefCompact, false));
        }
        finally { rebuilt.Dispose(); }
    }

    [Fact]
    public void ResetInterfacePreferences_ResetsSizesFocusCompact_AndKeepsData()
    {
        var prefs = new MemoryPreferencesStore();
        var store = NewStore(prefs);
        try
        {
            store.SetSidebarWidth(380);
            store.SetRightDockWidth(500);
            store.SetBottomDockHeight(420);
            store.SetCompactMode(true);
            store.SetLanguage(Localization.EnUs);
            store.SetToolPanel("git");
            store.ToggleBottom();
            store.EnterFocusMode();
            store.PersistLayout();

            string[] sessionIds = store.Sessions.Value.Select(s => s.Id).ToArray();
            string workspace = store.Workspace.Value;
            string[] projectPaths = store.Projects.Value.Select(p => p.Path).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
            int profiles = store.Profiles.Value.Profiles.Count;

            store.ResetInterfacePreferences();

            Assert.False(store.FocusMode.Value);
            Assert.False(store.CompactMode.Value);
            Assert.Equal(AppStore.DefaultSidebarWidth, store.SidebarWidth.Value);
            Assert.Equal(AppStore.DefaultRightDockWidth, store.RightDockWidth.Value);
            Assert.Equal(AppStore.DefaultBottomDockHeight, store.BottomDockHeight.Value);
            Assert.False(prefs.GetBool(AppStore.PrefCompact, true));
            Assert.Equal("272", prefs.GetString(AppStore.PrefSidebarWidth, string.Empty));
            Assert.Equal("348", prefs.GetString(AppStore.PrefRightDockWidth, string.Empty));
            Assert.Equal("236", prefs.GetString(AppStore.PrefBottomDockHeight, string.Empty));

            // 保留数据。
            Assert.Equal(sessionIds, store.Sessions.Value.Select(s => s.Id).ToArray());
            Assert.Equal(workspace, store.Workspace.Value);
            Assert.Equal(projectPaths, store.Projects.Value.Select(p => p.Path).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray());
            Assert.Equal(profiles, store.Profiles.Value.Profiles.Count);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void PaletteCommands_ViewFocusAndCompact_AreSearchableExecutableAndLocalized()
    {
        var prefs = new MemoryPreferencesStore();
        var store = NewStore(prefs);
        try
        {
            var all = store.PaletteCommands();
            Assert.Contains(all, c => c.Id == "view.focus" && c.Title == "切换专注模式");
            Assert.Contains(all, c => c.Id == "view.compact" && c.Title == "切换紧凑界面");
            Assert.True(store.IsPaletteCommandEnabled("view.focus"));
            Assert.True(store.IsPaletteCommandEnabled("view.compact"));

            foreach (string query in new[] { "focus", "zen", "smoke", "simple", "clean", "simplify", "zhuanshu", "jianjie", "专注" })
            {
                store.SetPaletteQuery(query);
                Assert.Contains(store.FilteredPaletteCommands(), c => c.Id == "view.focus");
            }
            foreach (string query in new[] { "compact", "density", "simple", "concise", "jin cou", "jincou", "紧凑" })
            {
                store.SetPaletteQuery(query);
                Assert.Contains(store.FilteredPaletteCommands(), c => c.Id == "view.compact");
            }
            store.SetPaletteQuery(string.Empty);

            Assert.True(store.ExecutePaletteCommand("view.focus"));
            Assert.True(store.FocusMode.Value);
            Assert.True(store.ExecutePaletteCommand("view.focus"));
            Assert.False(store.FocusMode.Value);

            Assert.True(store.ExecutePaletteCommand("view.compact"));
            Assert.True(store.CompactMode.Value);
            Assert.True(store.ExecutePaletteCommand("view.compact"));
            Assert.False(store.CompactMode.Value);

            Assert.Equal(["view.compact", "view.focus"], store.RecentPaletteCommands().Select(c => c.Id).ToArray());

            // 英文界面：标题 / 提示 / 分组本地化，不残留中文占位。
            store.SetLanguage(Localization.EnUs);
            var focus = store.PaletteCommands().Single(c => c.Id == "view.focus");
            var compact = store.PaletteCommands().Single(c => c.Id == "view.compact");
            Assert.Equal("Toggle Focus Mode", store.LocalizeCommandTitle(focus));
            Assert.Equal("Toggle Compact Interface", store.LocalizeCommandTitle(compact));
            Assert.False(store.LocalizeCommandHint(focus).StartsWith("palette.", StringComparison.Ordinal));
            Assert.False(store.LocalizeCommandHint(compact).StartsWith("palette.", StringComparison.Ordinal));
            Assert.NotEqual(focus.Title, store.LocalizeCommandHint(focus));
            Assert.NotEqual(compact.Title, store.LocalizeCommandHint(compact));
            Assert.Equal("Layout", store.LocalizeCommandGroup(focus));
            Assert.Equal("Layout", store.LocalizeCommandGroup(compact));
        }
        finally { store.Dispose(); }
    }
}
