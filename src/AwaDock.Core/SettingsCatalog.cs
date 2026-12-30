using System;
using System.Collections.Generic;

namespace AwaDock.Core;

/// <summary>设置中心里的一条可搜索设置项目：文案通过本地化键解析，Keywords 同时收录中英文关键词。</summary>
public sealed record SettingsSearchEntry(
    string Key,
    string TabKey,
    string TitleKey,
    string SummaryKey,
    IReadOnlyList<string> Keywords);

/// <summary>
/// v2.7 设置中心搜索目录：覆盖外观、工作区、模型与账户、更新、快捷键、关于与重置界面偏好。
/// 纯数据、AOT 安全；搜索同时匹配 zh-CN / en-US 文案、Tab 名称与中英文关键词，多 token 为 AND 语义。
/// </summary>
public static class SettingsCatalog
{
    public static IReadOnlyList<string> TabKeys { get; } =
    [
        "appearance",
        "workspace",
        "profiles",
        "update",
        "shortcuts",
        "about",
    ];

    public static IReadOnlyList<SettingsSearchEntry> Entries { get; } = Build();

    static SettingsSearchEntry Entry(
        string key,
        string tabKey,
        string titleKey,
        string summaryKey,
        params string[] keywords) =>
        new(key, tabKey, titleKey, summaryKey, keywords);

    static IReadOnlyList<SettingsSearchEntry> Build() =>
    [
        // ------------------------------------------------ appearance
        Entry("appearance.theme.light", "appearance", "settings.theme.light.name", "settings.theme.light.sub",
            "light", "浅色", "亮色", "浅色主题", "主题", "theme", "appearance", "外观", "晴空"),
        Entry("appearance.theme.dark", "appearance", "settings.theme.dark.name", "settings.theme.dark.sub",
            "dark", "深色", "暗色", "深色主题", "主题", "theme", "appearance", "外观", "午夜", "dark-mode"),
        Entry("appearance.language.zh", "appearance", "settings.language.zh", "settings.language.hint",
            "language", "语言", "简体中文", "中文", "chinese", "zh-cn", "界面语言", "locale"),
        Entry("appearance.language.en", "appearance", "settings.language.en", "settings.language.hint",
            "language", "语言", "english", "英文", "en-us", "界面语言", "locale"),
        Entry("appearance.layout.single", "appearance", "layout.single", "settings.search.layout.summary",
            "layout", "布局", "模板", "template", "single", "单窗", "单窗口"),
        Entry("appearance.layout.cols2", "appearance", "layout.cols2", "settings.search.layout.summary",
            "layout", "布局", "模板", "template", "cols2", "columns", "左右分屏", "两列", "side by side"),
        Entry("appearance.layout.quad", "appearance", "layout.quad", "settings.search.layout.summary",
            "layout", "布局", "模板", "template", "quad", "四宫格", "网格", "grid"),
        Entry("appearance.layout.cols3", "appearance", "layout.cols3", "settings.search.layout.summary",
            "layout", "布局", "模板", "template", "cols3", "columns", "三列", "three columns"),
        Entry("appearance.layout.left-stack", "appearance", "layout.left-stack", "settings.search.layout.summary",
            "layout", "布局", "模板", "template", "left-stack", "左一右二", "分屏"),
        Entry("appearance.layout.left-right-stack", "appearance", "layout.left-right-stack", "settings.search.layout.summary",
            "layout", "布局", "模板", "template", "left-right-stack", "左二右一", "分屏"),
        Entry("appearance.layout.rows2", "appearance", "layout.rows2", "settings.search.layout.summary",
            "layout", "布局", "模板", "template", "rows2", "rows", "上下分屏", "上下", "top bottom"),
        Entry("appearance.layout.arrange", "appearance", "layout.arrange", "layout.arrange.title",
            "arrange", "整理", "布局", "layout", "模板", "auto", "自动"),
        Entry("appearance.layout.reset", "appearance", "layout.reset", "layout.reset.title",
            "reset", "重置", "恢复默认", "默认布局", "layout", "布局", "default", "restore"),
        Entry("appearance.density.standard", "appearance", "settings.density.standard", "settings.density.hint",
            "density", "密度", "standard", "标准", "comfortable", "宽松", "spacing", "间距", "font", "字号", "compact", "紧凑"),
        Entry("appearance.density.compact", "appearance", "settings.density.compact", "settings.density.hint",
            "compact", "紧凑", "紧凑模式", "density", "密度", "concise", "simple", "更多内容", "spacing", "间距", "font", "字号"),
        Entry("appearance.window.style.mica", "appearance", "settings.window.style.mica", "settings.window.style.mica.sub",
            "window", "窗口", "style", "外观", "mica", "云母", "玻璃", "backdrop", "材质", "background", "背景"),
        Entry("appearance.window.style.acrylic", "appearance", "settings.window.style.acrylic", "settings.window.style.acrylic.sub",
            "window", "窗口", "style", "外观", "acrylic", "亚克力", "磨砂", "backdrop", "材质", "background", "背景"),
        Entry("appearance.window.style.solid", "appearance", "settings.window.style.solid", "settings.window.style.solid.sub",
            "window", "窗口", "style", "外观", "solid", "纯色", "经典", "backdrop", "材质", "background", "背景"),

        // ------------------------------------------------ workspace
        Entry("workspace.pick", "workspace", "settings.search.workspace.pick.title", "settings.search.workspace.pick.summary",
            "workspace", "工作区", "folder", "文件夹", "project", "项目", "pick", "choose", "switch", "切换", "选择"),
        Entry("workspace.onboarding", "workspace", "onboarding.reopen", "onboarding.reopen.title",
            "onboarding", "guide", "首次引导", "上手引导", "引导", "新手", "getting started", "reopen", "重新打开"),
        Entry("workspace.backends", "workspace", "settings.search.backends.title", "settings.search.backends.summary",
            "agent", "后端", "backend", "opencode", "claude", "codex", "demo", "默认", "default", "检测", "installed", "可用", "状态", "state"),
        Entry("workspace.acp", "workspace", "settings.acp.section", "settings.search.acp.summary",
            "acp", "protocol", "协议", "connection", "连接", "json-rpc", "stdio", "agent client protocol", "能力"),

        // ------------------------------------------------ profiles
        Entry("profiles.models", "profiles", "settings.search.profiles.models.title", "settings.search.profiles.models.summary",
            "model", "模型", "profile", "档案", "配置", "role", "角色", "mode", "模式", "effort", "思考强度"),
        Entry("profiles.providers", "profiles", "settings.search.profiles.providers.title", "settings.search.profiles.providers.summary",
            "provider", "供应商", "endpoint", "端点", "openai", "anthropic", "deepseek", "opencode", "claude", "codex", "ollama"),
        Entry("profiles.accounts", "profiles", "settings.search.profiles.accounts.title", "settings.search.profiles.accounts.summary",
            "account", "账户", "credential", "凭据", "api key", "密钥", "oauth", "login", "登录", "vault"),

        // ------------------------------------------------ update
        Entry("update.auto", "update", "settings.update.auto", "settings.update.auto.sub",
            "update", "更新", "自动", "automatic", "auto", "startup", "启动", "check", "检查", "升级"),
        Entry("update.check", "update", "settings.update.check", "settings.update.check.title",
            "update", "更新", "check", "检查", "now", "立即", "github", "releases", "升级"),
        Entry("update.download", "update", "settings.update.download", "settings.update.download.title",
            "update", "更新", "download", "下载", "install", "安装", "restart", "重启", "升级"),
        Entry("update.install", "update", "settings.update.install", "settings.update.install.title",
            "update", "更新", "install", "安装", "restart", "重启", "ready", "升级"),
        Entry("update.skip", "update", "settings.update.skip", "settings.update.skip.title",
            "update", "更新", "skip", "跳过", "跳过版本", "跳过此版本", "version", "版本", "ignore", "忽略"),
        Entry("update.releases", "update", "settings.update.open", "settings.update.open.title",
            "update", "更新", "release", "releases", "github", "发布页", "打开发布页"),

        // ------------------------------------------------ shortcuts
        Entry("shortcuts.help", "shortcuts", "settings.shortcuts.section", "settings.search.shortcuts.summary",
            "shortcut", "快捷键", "hotkey", "按键", "keyboard", "键盘", "gesture", "手势", "help", "帮助",
            "enter", "shift", "ctrl", "esc", "f1"),

        // ------------------------------------------------ about
        Entry("about.version", "about", "settings.search.about.version.title", "settings.search.about.version.summary",
            "version", "版本", "about", "关于", "awadock", "info", "信息"),
        Entry("about.open-source", "about", "settings.search.about.license.title", "settings.search.about.license.summary",
            "license", "许可证", "许可", "开源", "open source", "github", "repository", "仓库", "链接"),
        Entry("about.reset", "about", "settings.reset.title", "settings.reset.summary",
            "reset", "重置", "restore", "恢复", "default", "默认", "preferences", "偏好",
            "interface", "界面", "ui", "settings", "设置", "清理", "clear"),
    ];

    static string TabTitleKey(string tabKey) => "settings.tab." + tabKey;

    /// <summary>解析条目当前语言标题。</summary>
    public static string Title(SettingsSearchEntry entry, string? language = null) =>
        Localization.T(entry.TitleKey, language);

    /// <summary>解析条目当前语言说明。</summary>
    public static string Summary(SettingsSearchEntry entry, string? language = null) =>
        Localization.T(entry.SummaryKey, language);

    /// <summary>解析分类 Tab 当前语言名称。</summary>
    public static string TabTitle(string tabKey, string? language = null) =>
        Localization.T(TabTitleKey(tabKey), language);

    /// <summary>
    /// 搜索设置目录：按空白拆分 token，AND 且大小写不敏感；同时匹配 zh-CN / en-US 标题、说明、
    /// Tab 名称、关键词与 key。空查询返回空结果；结果按 Tab 顺序 + 目录顺序稳定排序并去重。
    /// </summary>
    public static IReadOnlyList<SettingsSearchEntry> Search(string? query, Func<string, string>? localize = null)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<SettingsSearchEntry>();
        string[] tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0) return Array.Empty<SettingsSearchEntry>();

        var results = new List<SettingsSearchEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in Entries)
        {
            if (!seen.Add(entry.Key)) continue;
            string haystack = BuildHaystack(entry, localize);
            bool matched = true;
            foreach (string token in tokens)
            {
                if (haystack.IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    matched = false;
                    break;
                }
            }
            if (matched) results.Add(entry);
        }
        return results;
    }

    /// <summary>按 Tab 统计命中数量；始终包含全部合法 Tab（无命中为 0）。</summary>
    public static IReadOnlyDictionary<string, int> CountByTab(string? query, Func<string, string>? localize = null)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string tab in TabKeys) counts[tab] = 0;
        foreach (var entry in Search(query, localize))
        {
            if (counts.TryGetValue(entry.TabKey, out int count)) counts[entry.TabKey] = count + 1;
        }
        return counts;
    }

    static string BuildHaystack(SettingsSearchEntry entry, Func<string, string>? localize)
    {
        string tabKey = TabTitleKey(entry.TabKey);
        var parts = new List<string>(12)
        {
            entry.Key,
            entry.TabKey,
            Localization.T(entry.TitleKey, Localization.ZhCn),
            Localization.T(entry.TitleKey, Localization.EnUs),
            Localization.T(entry.SummaryKey, Localization.ZhCn),
            Localization.T(entry.SummaryKey, Localization.EnUs),
            Localization.T(tabKey, Localization.ZhCn),
            Localization.T(tabKey, Localization.EnUs),
        };
        foreach (string keyword in entry.Keywords)
        {
            if (!string.IsNullOrWhiteSpace(keyword)) parts.Add(keyword);
        }
        if (localize is not null)
        {
            parts.Add(localize(entry.TitleKey) ?? string.Empty);
            parts.Add(localize(entry.SummaryKey) ?? string.Empty);
            parts.Add(localize(tabKey) ?? string.Empty);
        }
        return string.Join('\n', parts);
    }
}
