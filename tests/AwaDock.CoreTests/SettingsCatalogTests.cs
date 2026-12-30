using System;
using System.Collections.Generic;
using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class SettingsCatalogTests
{
    [Fact]
    public void Catalog_Entries_AreCompleteLocalizedAndOrdered()
    {
        Assert.NotEmpty(SettingsCatalog.Entries);
        Assert.Equal(6, SettingsCatalog.TabKeys.Count);
        Assert.Equal(6, SettingsCatalog.TabKeys.Distinct(StringComparer.Ordinal).Count());

        var keys = new HashSet<string>(StringComparer.Ordinal);
        int lastTabIndex = -1;
        foreach (var entry in SettingsCatalog.Entries)
        {
            Assert.True(keys.Add(entry.Key), $"duplicate settings entry key: {entry.Key}");
            Assert.False(string.IsNullOrWhiteSpace(entry.Key));
            Assert.Contains(entry.TabKey, SettingsCatalog.TabKeys);

            int tabIndex = SettingsCatalog.TabKeys.ToList().IndexOf(entry.TabKey);
            Assert.True(tabIndex >= lastTabIndex, $"entries should be grouped in tab order: {entry.Key}");
            lastTabIndex = tabIndex;

            foreach (string key in new[] { entry.TitleKey, entry.SummaryKey })
            {
                Assert.False(string.IsNullOrWhiteSpace(key));
                Assert.True(Localization.HasKey(key, Localization.ZhCn), $"missing zh-CN key {key} for {entry.Key}");
                Assert.True(Localization.HasKey(key, Localization.EnUs), $"missing en-US key {key} for {entry.Key}");
            }
            Assert.NotEmpty(entry.Keywords);
            Assert.All(entry.Keywords, kw => Assert.False(string.IsNullOrWhiteSpace(kw)));
        }

        foreach (string tab in SettingsCatalog.TabKeys)
            Assert.Contains(SettingsCatalog.Entries, e => e.TabKey == tab);

        foreach (string required in new[]
                 {
                     "appearance.theme.light", "appearance.theme.dark",
                     "appearance.language.zh", "appearance.language.en",
                     "appearance.layout.single", "appearance.layout.cols2", "appearance.layout.quad",
                     "appearance.layout.cols3", "appearance.layout.left-stack",
                     "appearance.layout.left-right-stack", "appearance.layout.rows2",
                     "appearance.layout.arrange", "appearance.layout.reset",
                     "workspace.pick", "workspace.onboarding", "workspace.backends", "workspace.acp",
                     "profiles.models", "profiles.providers", "profiles.accounts",
                     "update.auto", "update.check", "update.download", "update.install", "update.skip", "update.releases",
                     "shortcuts.help", "about.version", "about.open-source", "about.reset",
                 })
        {
            Assert.Contains(SettingsCatalog.Entries, e => e.Key == required);
        }
    }

    [Fact]
    public void Catalog_LocalizationHelpers_ResolveBothLanguages()
    {
        var dark = SettingsCatalog.Entries.Single(e => e.Key == "appearance.theme.dark");
        Assert.Equal(Localization.T(dark.TitleKey, Localization.ZhCn), SettingsCatalog.Title(dark, Localization.ZhCn));
        Assert.Equal(Localization.T(dark.SummaryKey, Localization.EnUs), SettingsCatalog.Summary(dark, Localization.EnUs));
        Assert.Equal("外观与界面", SettingsCatalog.TabTitle("appearance", Localization.ZhCn));
        Assert.Equal("Appearance", SettingsCatalog.TabTitle("appearance", Localization.EnUs));
    }

    [Theory]
    [InlineData("dark", "appearance.theme.dark")]
    [InlineData("DARK", "appearance.theme.dark")]
    [InlineData("深色", "appearance.theme.dark")]
    [InlineData("主题", "appearance.theme.dark")]
    [InlineData("theme", "appearance.theme.dark")]
    [InlineData("浅色", "appearance.theme.light")]
    [InlineData("light", "appearance.theme.light")]
    [InlineData("简体中文", "appearance.language.zh")]
    [InlineData("language", "appearance.language.en")]
    [InlineData("英文", "appearance.language.en")]
    [InlineData("reset", "about.reset")]
    [InlineData("重置", "about.reset")]
    [InlineData("preferences", "about.reset")]
    [InlineData("四宫格", "appearance.layout.quad")]
    [InlineData("layout", "appearance.layout.quad")]
    [InlineData("onboarding", "workspace.onboarding")]
    [InlineData("首次引导", "workspace.onboarding")]
    [InlineData("acp", "workspace.acp")]
    [InlineData("provider", "profiles.providers")]
    [InlineData("供应商", "profiles.providers")]
    [InlineData("更新", "update.auto")]
    [InlineData("update", "update.auto")]
    [InlineData("跳过版本", "update.skip")]
    [InlineData("快捷键", "shortcuts.help")]
    [InlineData("version", "about.version")]
    public void Search_HitsChineseAndEnglishQueries_CaseInsensitive(string query, string expectedKey)
    {
        var hits = SettingsCatalog.Search(query);
        Assert.NotEmpty(hits);
        Assert.Contains(hits, e => e.Key == expectedKey);
        Assert.Equal(hits.Count, hits.Select(e => e.Key).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Search_IsCaseInsensitive_AndStable()
    {
        var lower = SettingsCatalog.Search("dark").Select(e => e.Key).ToArray();
        var upper = SettingsCatalog.Search("DARK").Select(e => e.Key).ToArray();
        var mixed = SettingsCatalog.Search("DaRk").Select(e => e.Key).ToArray();
        Assert.Equal(lower, upper);
        Assert.Equal(lower, mixed);
        Assert.Contains("appearance.theme.dark", lower);
        Assert.Equal(SettingsCatalog.Search("更新").Select(e => e.Key), SettingsCatalog.Search("更新").Select(e => e.Key));
    }

    [Fact]
    public void Search_MultipleTokens_UseAndSemantics()
    {
        var hits = SettingsCatalog.Search("深色 主题").Select(e => e.Key).ToArray();
        Assert.Contains("appearance.theme.dark", hits);
        Assert.DoesNotContain("appearance.theme.light", hits);

        var en = SettingsCatalog.Search("layout quad").Select(e => e.Key).ToArray();
        Assert.Equal(new[] { "appearance.layout.quad" }, en);

        var reset = SettingsCatalog.Search("reset interface").Select(e => e.Key).ToArray();
        Assert.Contains("about.reset", reset);

        Assert.Empty(SettingsCatalog.Search("dark 不存在的关键词"));
        Assert.Empty(SettingsCatalog.Search("reset zzzz-nope"));
    }

    [Fact]
    public void Search_EmptyQueryAndNoMatch_ReturnEmpty()
    {
        Assert.Empty(SettingsCatalog.Search(null));
        Assert.Empty(SettingsCatalog.Search(string.Empty));
        Assert.Empty(SettingsCatalog.Search("   \t  "));
        Assert.Empty(SettingsCatalog.Search("zzzz-nope-nothing"));
        Assert.Empty(SettingsCatalog.Search("theme zzzz-nope-nothing"));
    }

    [Fact]
    public void Search_MatchesTabNameAndCustomLocalizer()
    {
        var tabHits = SettingsCatalog.Search("模型与账户").Select(e => e.Key).ToArray();
        Assert.Contains("profiles.models", tabHits);
        Assert.Contains("profiles.accounts", tabHits);
        Assert.All(SettingsCatalog.Search("模型与账户"), e => Assert.Equal("profiles", e.TabKey));

        string[] keys = SettingsCatalog.Search("special-localized-token", key => key == "settings.tab.about" ? "special-localized-token" : Localization.T(key, Localization.EnUs))
            .Select(e => e.Key).ToArray();
        Assert.All(keys, key => Assert.StartsWith("about.", key));
        Assert.Contains("about.reset", keys);
    }

    [Fact]
    public void CountByTab_ReportsEveryTab_AndMatchesSearch()
    {
        foreach (var empty in new[] { null, string.Empty, "   " })
        {
            var zero = SettingsCatalog.CountByTab(empty);
            Assert.Equal(SettingsCatalog.TabKeys.Count, zero.Count);
            Assert.All(SettingsCatalog.TabKeys, tab => Assert.Equal(0, zero[tab]));
        }

        var theme = SettingsCatalog.CountByTab("主题");
        Assert.Equal(2, theme["appearance"]);
        Assert.True(theme["about"] >= 1);
        var themeResults = SettingsCatalog.Search("主题");
        Assert.Equal(themeResults.Count, theme.Values.Sum());
        Assert.Equal(themeResults.Count(e => e.TabKey == "appearance"), theme["appearance"]);

        var reset = SettingsCatalog.CountByTab("重置");
        Assert.True(reset["about"] >= 1);
        Assert.True(reset["appearance"] >= 1);

        var none = SettingsCatalog.CountByTab("zzzz-nope-nothing");
        Assert.All(SettingsCatalog.TabKeys, tab => Assert.Equal(0, none[tab]));
    }
}
