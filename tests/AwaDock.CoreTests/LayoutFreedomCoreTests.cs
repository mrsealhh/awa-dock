using System;
using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

/// <summary>v2.8 布局自由度：设置目录密度项与中英文词条覆盖。</summary>
public sealed class LayoutFreedomCoreTests
{
    [Fact]
    public void SettingsCatalog_IncludesDensityEntries_AndSearchHitsThem()
    {
        Assert.Contains(SettingsCatalog.Entries, e => e.Key == "appearance.density.standard" && e.TabKey == "appearance");
        Assert.Contains(SettingsCatalog.Entries, e => e.Key == "appearance.density.compact" && e.TabKey == "appearance");

        foreach (string query in new[] { "compact", "density", "紧凑", "紧凑模式" })
            Assert.Contains(SettingsCatalog.Search(query), e => e.Key == "appearance.density.compact");
        foreach (string query in new[] { "standard", "density", "标准" })
            Assert.Contains(SettingsCatalog.Search(query), e => e.Key == "appearance.density.standard");

        // 密度条目归入 appearance，且标题/说明双语言可用。
        var compact = SettingsCatalog.Entries.Single(e => e.Key == "appearance.density.compact");
        Assert.True(Localization.HasKey(compact.TitleKey, Localization.ZhCn));
        Assert.True(Localization.HasKey(compact.TitleKey, Localization.EnUs));
        Assert.True(Localization.HasKey(compact.SummaryKey, Localization.ZhCn));
        Assert.True(Localization.HasKey(compact.SummaryKey, Localization.EnUs));
        Assert.Contains(SettingsCatalog.Search("紧凑"), e => e.TabKey == "appearance");
    }

    [Fact]
    public void Localization_CoversLayoutFreedomKeys_InBothLanguages()
    {
        string[] keys =
        [
            "titlebar.focus.toggle",
            "titlebar.focus.title",
            "titlebar.focus.exit",
            "focus.exit",
            "focus.exit.title",
            "resizer.sidebar.aria",
            "resizer.sidebar.title",
            "resizer.right.aria",
            "resizer.right.title",
            "resizer.bottom.aria",
            "resizer.bottom.title",
            "settings.density.section",
            "settings.density.standard",
            "settings.density.standard.sub",
            "settings.density.compact",
            "settings.density.compact.sub",
            "settings.density.hint",
            "palette.cmd.view.focus.title",
            "palette.cmd.view.focus.hint",
            "palette.cmd.view.compact.title",
            "palette.cmd.view.compact.hint",
        ];
        foreach (string key in keys)
        {
            Assert.True(Localization.HasKey(key, Localization.ZhCn), $"missing zh key {key}");
            Assert.True(Localization.HasKey(key, Localization.EnUs), $"missing en key {key}");
            string zh = Localization.T(key, Localization.ZhCn);
            string en = Localization.T(key, Localization.EnUs);
            Assert.False(string.IsNullOrWhiteSpace(zh), $"empty zh value {key}");
            Assert.False(string.IsNullOrWhiteSpace(en), $"empty en value {key}");
            Assert.NotEqual(key, zh);
            Assert.NotEqual(key, en);
            Assert.NotEqual(zh, en);
        }
    }
}
