using System;
using System.Collections.Generic;
using AwaDock.Core;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>
/// v2.7 设置中心：设置目录搜索状态与「重置界面偏好」安全动作。
/// 重置仅恢复界面相关偏好（主题 / 语言 / 面板 / 侧栏 / 布局 / 最近命令），
/// 不删除会话、项目、模型档案、账户与凭据，也不触碰凭据保险库。
/// </summary>
public sealed partial class AppStore
{
    public State<string> SettingsSearchQuery { get; } = new(string.Empty);

    public bool HasSettingsSearch => !string.IsNullOrWhiteSpace(SettingsSearchQuery.Value);

    public void SetSettingsSearchQuery(string? query)
    {
        string next = query ?? string.Empty;
        if (string.Equals(SettingsSearchQuery.Value, next, StringComparison.Ordinal)) return;
        SettingsSearchQuery.Value = next;
    }

    public void ClearSettingsSearch() => SetSettingsSearchQuery(string.Empty);

    /// <summary>按当前语言搜索设置目录（空查询返回空数组）。</summary>
    public IReadOnlyList<SettingsSearchEntry> FilteredSettingsEntries() =>
        SettingsCatalog.Search(SettingsSearchQuery.Value, key => T(key));

    /// <summary>当前搜索查询在指定设置分类 Tab 下的命中数（无命中 / 未知 Tab 为 0）。</summary>
    public int SettingsTabMatchCount(string tabKey)
    {
        if (string.IsNullOrEmpty(tabKey)) return 0;
        var counts = SettingsCatalog.CountByTab(SettingsSearchQuery.Value, key => T(key));
        return counts.TryGetValue(tabKey, out int count) ? count : 0;
    }

    /// <summary>
    /// 安全重置界面偏好：恢复默认主题 / 语言 / 面板 / 侧栏筛选与置顶 / 项目折叠 /
    /// 命令面板最近使用 / 当前项目布局，并持久化全部受影响键。
    /// 保留首次引导与自动更新偏好、Agent 后端选择、工作区、所有会话 / 项目 / 文件标签 / 草稿 /
    /// 模型档案 / 账户 / 凭据 / 时间线 / 扩展。
    /// </summary>
    public void ResetInterfacePreferences()
    {
        ClearSettingsSearch();
        SetLanguage(Localization.ZhCn);

        Dark.Value = false;
        SidebarOpen.Value = true;
        ShowArchived.Value = false;
        RightOpen.Value = true;
        RightTool.Value = "changes";
        BottomOpen.Value = false;
        ResetLayoutFreedomForInterfaceReset();
        ResetWindowShellForInterfaceReset();

        ClearSidebarFilter();
        _pinnedSessionIds.Clear();
        _collapsedProjectGroups.Clear();
        SidebarPinsVersion.Value++;
        SidebarCollapsedVersion.Value++;
        PersistSidebarPrefs();

        ClearRecentPaletteCommands();
        CloseAllDetachedSessions();

        // 复用既有默认布局流程：恢复默认工作台布局并持久化当前项目布局，
        // 同时把右侧工具与底部面板复位（内部会 SavePrefs）。
        ResetLayout();
        SavePrefs();
        NotifyWindowShellChanged();
        try { _prefs?.Flush(); } catch { }

        ShowToast(T("settings.reset.toast"), "ok");
        LogDiagnostic(LogLevel.Success, "settings", T("settings.reset.diag.title"), T("settings.reset.diag.detail"));
    }
}
