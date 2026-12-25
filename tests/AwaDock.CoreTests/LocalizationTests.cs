using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class LocalizationTests
{
    static readonly Regex Placeholder = new(@"\{(\d+)(?:[^}]*)\}", RegexOptions.Compiled);

    static HashSet<string> Placeholders(string text) =>
        Placeholder.Matches(text).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

    [Theory]
    [InlineData("zh-CN", "zh-CN")]
    [InlineData("zh", "zh-CN")]
    [InlineData("zh-Hans", "zh-CN")]
    [InlineData("zh-Hans-CN", "zh-CN")]
    [InlineData("ZH_cn", "zh-CN")]
    [InlineData(" en-US ", "en-US")]
    [InlineData("en", "en-US")]
    [InlineData("en-GB", "en-US")]
    [InlineData("EN_us", "en-US")]
    [InlineData("fr-FR", "zh-CN")]
    [InlineData("de", "zh-CN")]
    [InlineData("", "zh-CN")]
    [InlineData(null, "zh-CN")]
    public void Normalize_AcceptsVariants_AndFallsBackToZhCn(string? input, string expected)
    {
        Assert.Equal(expected, Localization.Normalize(input));
    }

    [Fact]
    public void CodesAndNativeNames_AreStable()
    {
        Assert.Equal("zh-CN", Localization.ZhCn);
        Assert.Equal("en-US", Localization.EnUs);
        Assert.Equal(Localization.ZhCn, Localization.DefaultLanguage);
        Assert.Equal(new[] { "zh-CN", "en-US" }, Localization.SupportedLanguages);
        Assert.Equal("简体中文", Localization.NativeName("zh-CN"));
        Assert.Equal("English", Localization.NativeName("en"));
        Assert.Equal("简体中文", Localization.NativeName("fr"));
        Assert.Equal("zh-CN", Localization.Code(AppLanguage.ZhCn));
        Assert.Equal("en-US", Localization.Code(AppLanguage.EnUs));
        Assert.Equal(AppLanguage.EnUs, Localization.Parse("en-GB"));
        Assert.Equal(AppLanguage.ZhCn, Localization.Parse("unknown"));
        Assert.True(Localization.IsEnglish("en-US"));
        Assert.False(Localization.IsEnglish("zh-CN"));
        Assert.True(Localization.IsSupported("zh-CN"));
        Assert.True(Localization.IsSupported("en-US"));
        Assert.False(Localization.IsSupported("fr-FR"));
    }

    [Fact]
    public void Tables_HaveKeyParity_NoEmptyValues_AndMatchingPlaceholders()
    {
        var zh = Localization.ZhCnTable;
        var en = Localization.EnUsTable;

        Assert.Equal(zh.Count, en.Count);
        Assert.True(zh.Count >= 150, $"expected at least 150 keys, got {zh.Count}");
        Assert.Equal(Localization.KeyCount, zh.Count);
        Assert.Equal(zh.Keys.OrderBy(k => k, StringComparer.Ordinal), en.Keys.OrderBy(k => k, StringComparer.Ordinal));

        foreach (var (key, value) in zh)
        {
            Assert.False(string.IsNullOrWhiteSpace(key));
            Assert.False(string.IsNullOrWhiteSpace(value), $"empty zh-CN value for {key}");
            Assert.True(en.TryGetValue(key, out var enValue), $"missing en-US value for {key}");
            Assert.False(string.IsNullOrWhiteSpace(enValue), $"empty en-US value for {key}");
            Assert.Equal(Placeholders(value), Placeholders(enValue!));
        }
    }

    [Fact]
    public void Tables_CoverShellSettingsPaletteAndDialogKeyFamilies()
    {
        var keys = Localization.ZhCnTable.Keys.ToList();
        foreach (string prefix in new[]
                 {
                     "brand.", "titlebar.", "layout.", "snap.", "sidebar.", "tool.", "dock.",
                     "window.", "tab.", "stage.", "status.", "session.", "common.", "settings.",
                     "acp.", "shortcuts.", "palette.", "dialog.",
                 })
        {
            Assert.Contains(keys, k => k.StartsWith(prefix, StringComparison.Ordinal));
        }

        foreach (string required in new[]
                 {
                     "settings.title", "settings.language.section", "settings.language.zh", "settings.language.en",
                     "settings.language.hint", "settings.update.section", "settings.shortcuts.section",
                     "palette.placeholder.search", "palette.placeholder.commands", "palette.foot.enter",
                     "dialog.rename.title", "dialog.delete.title", "dialog.export.title", "dialog.help.title",
                     "sidebar.archived.badge", "sidebar.archived.toggle.title", "titlebar.new", "layout.arrange",
                     "toast.languageChanged",
                 })
        {
            Assert.True(Localization.HasKey(required, Localization.ZhCn), $"missing zh key {required}");
            Assert.True(Localization.HasKey(required, Localization.EnUs), $"missing en key {required}");
        }
    }

    [Fact]
    public void Tables_CoverEveryRegisteredPaletteCommand()
    {
        string[] commandIds =
        [
            "session.new", "session.rename", "session.export", "session.archive", "session.delete",
            "session.archived-toggle", "theme.toggle", "layout.reset", "layout.single", "layout.cols2",
            "layout.quad", "layout.cols3", "layout.left-stack", "layout.left-right-stack", "layout.rows2",
            "layout.arrange", "tool.changes", "tool.git", "tool.files", "tool.agents", "tool.usage",
            "terminal.toggle", "git.refresh", "files.refresh", "workspace.pick", "settings.open", "help.open",
        ];
        foreach (string id in commandIds)
        {
            string titleKey = "palette.cmd." + id + ".title";
            string hintKey = "palette.cmd." + id + ".hint";
            Assert.True(Localization.HasKey(titleKey, Localization.ZhCn), $"missing zh title key {titleKey}");
            Assert.True(Localization.HasKey(hintKey, Localization.ZhCn), $"missing zh hint key {hintKey}");
            Assert.True(Localization.HasKey(titleKey, Localization.EnUs), $"missing en title key {titleKey}");
            Assert.True(Localization.HasKey(hintKey, Localization.EnUs), $"missing en hint key {hintKey}");
        }
    }

    [Fact]
    public void Lookup_DefaultsToZhCn_ReturnsEnglishForEnVariants_AndFallsBackToKey()
    {
        Assert.Equal("设置与关于", Localization.T("settings.title"));
        Assert.Equal("设置与关于", Localization.T("settings.title", "zh-CN"));
        Assert.Equal("设置与关于", Localization.T("settings.title", "zh"));
        Assert.Equal("设置与关于", Localization.T("settings.title", "fr-FR"));
        Assert.Equal("Settings & About", Localization.T("settings.title", "en-US"));
        Assert.Equal("Settings & About", Localization.T("settings.title", "en"));
        Assert.Equal("Settings & About", Localization.T("settings.title", "en-GB"));
        Assert.Equal("missing.key.xyz", Localization.T("missing.key.xyz", "en-US"));
        Assert.Equal("missing.key.xyz", Localization.T("missing.key.xyz", "zh-CN"));
        Assert.Equal(string.Empty, Localization.T(""));
        Assert.False(Localization.HasKey("missing.key.xyz", Localization.ZhCn));
    }

    [Fact]
    public void Format_ReplacesPlaceholders_WithInvariantCulture_AndKeepsTemplateOnFailure()
    {
        Assert.Equal("已切换界面语言：English", Localization.Format("toast.languageChanged", "zh-CN", "English"));
        Assert.Equal("Interface language switched to English", Localization.Format("toast.languageChanged", "en-US", "English"));
        Assert.Equal("有新版本 v1.7.0", Localization.Format("sidebar.update", "zh-CN", "1.7.0"));
        Assert.Equal("New version v1.7.0", Localization.Format("sidebar.update", "en-US", "1.7.0"));
        Assert.Equal("3 个最小化", Localization.Format("tab.minimized", "zh-CN", 3));
        Assert.Equal("3 Minimized", Localization.Format("tab.minimized", "en-US", 3));
        Assert.Equal("1.5", Localization.Format("status.tokens", "en-US", 1.5d).Replace(" tokens", string.Empty));
        // 参数不足时保留原模板，不抛异常
        Assert.Equal("已切换界面语言：{0}", Localization.Format("toast.languageChanged", "zh-CN"));
        Assert.Equal("已切换界面语言：{0}", Localization.Format("toast.languageChanged", "zh-CN", Array.Empty<object?>()));
    }

    [Fact]
    public void DefaultZhStrings_MatchExistingVisibleCopy()
    {
        Assert.Equal("本地优先的多 Agent 编程工作台", Localization.T("brand.tagline"));
        Assert.Equal("Local-first multi-agent coding workbench", Localization.T("brand.tagline", "en-US"));
        Assert.Equal("本地优先 · 多 Agent 编程工作台", Localization.T("sidebar.footer.tagline"));
        Assert.Equal("新建会话", Localization.T("titlebar.new"));
        Assert.Equal("整理", Localization.T("layout.arrange"));
        Assert.Equal("单窗", Localization.T("layout.single"));
        Assert.Equal("左右分屏", Localization.T("layout.cols2"));
        Assert.Equal("四宫格", Localization.T("layout.quad"));
        Assert.Equal("三列", Localization.T("layout.cols3"));
        Assert.Equal("左一右二", Localization.T("layout.left-stack"));
        Assert.Equal("左二右一", Localization.T("layout.left-right-stack"));
        Assert.Equal("上下分屏", Localization.T("layout.rows2"));
        Assert.Equal("设置与关于", Localization.T("settings.title"));
        Assert.Equal("外观主题", Localization.T("settings.theme.section"));
        Assert.Equal("工作台布局", Localization.T("settings.layout.section"));
        Assert.Equal("工作区与 Agent 后端", Localization.T("settings.workspace.section"));
        Assert.Equal("模型与账户", Localization.T("settings.profiles.section"));
        Assert.Equal("软件更新", Localization.T("settings.update.section"));
        Assert.Equal("快捷键与手势", Localization.T("settings.shortcuts.section"));
        Assert.Equal("重命名会话", Localization.T("dialog.rename.title"));
        Assert.Equal("删除会话", Localization.T("dialog.delete.title"));
        Assert.Equal("导出会话", Localization.T("dialog.export.title"));
        Assert.Equal("帮助与快捷键", Localization.T("dialog.help.title"));
        Assert.Equal("已归档", Localization.T("sidebar.archived.badge"));
        Assert.Equal("运行中", Localization.T("session.status.running"));
        Assert.Equal("已完成", Localization.T("session.status.done"));

        Assert.Equal("New Session", Localization.T("titlebar.new", "en-US"));
        Assert.Equal("Arrange", Localization.T("layout.arrange", "en-US"));
        Assert.Equal("Settings & About", Localization.T("settings.title", "en-US"));
        Assert.Equal("Language", Localization.T("settings.language.section", "en-US"));
        Assert.Equal("Rename Session", Localization.T("dialog.rename.title", "en-US"));
    }
}
