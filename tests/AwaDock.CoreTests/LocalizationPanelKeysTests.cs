using System.Collections.Generic;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class LocalizationPanelKeysTests
{
    public static IEnumerable<object[]> PanelKeys() => new[]
    {
        new object[] { "files.kicker" },
        new object[] { "files.new" },
        new object[] { "files.rename" },
        new object[] { "files.delete" },
        new object[] { "files.saveAll" },
        new object[] { "files.toast.savedAll" },
        new object[] { "files.draft.restoreMissing" },
        new object[] { "files.preview.title" },
        new object[] { "git.section.branches" },
        new object[] { "git.section.worktrees" },
        new object[] { "git.refresh" },
        new object[] { "tt.title" },
        new object[] { "tt.capture" },
        new object[] { "profiles.title" },
        new object[] { "profiles.defaults.title" },
        new object[] { "profiles.accounts.title" },
        new object[] { "diag.center" },
        new object[] { "diag.exportMd" },
        new object[] { "diag.exportJson" },
        new object[] { "diag.memory.title" },
        new object[] { "diag.memory.summary" },
        new object[] { "diag.memory.trim" },
        new object[] { "diag.memory.trimToast" },
        new object[] { "terminal.tab.terminal" },
        new object[] { "terminal.tab.diag" },
    };

    [Theory]
    [MemberData(nameof(PanelKeys))]
    public void PanelKeys_ExistInBothLanguages_AndTranslate(string key)
    {
        Assert.True(Localization.HasKey(key, Localization.ZhCn), "missing zh key: " + key);
        Assert.True(Localization.HasKey(key, Localization.EnUs), "missing en key: " + key);
        string zh = Localization.T(key, Localization.ZhCn);
        string en = Localization.T(key, Localization.EnUs);
        Assert.False(string.IsNullOrWhiteSpace(zh));
        Assert.False(string.IsNullOrWhiteSpace(en));
        Assert.NotEqual(zh, en);
    }

    [Fact]
    public void PanelKeys_TablesStayInParity_AndExpandedBeyondShell()
    {
        Assert.True(Localization.KeyCount >= 900, "panel localization keys missing: " + Localization.KeyCount);
        var zh = Localization.ZhCnTable;
        var en = Localization.EnUsTable;
        Assert.Equal(zh.Count, en.Count);
        foreach (var kv in zh)
            Assert.True(en.ContainsKey(kv.Key), "missing en key: " + kv.Key);
        foreach (var kv in en)
            Assert.True(zh.ContainsKey(kv.Key), "missing zh key: " + kv.Key);
    }
}
