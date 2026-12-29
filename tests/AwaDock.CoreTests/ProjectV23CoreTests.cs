using System;
using System.Collections.Generic;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class ProjectV23CoreTests
{
    [Fact]
    public void ProjectPreferenceMap_RoundTrips_NormalizesPaths_AndSkipsEmpty()
    {
        var input = new Dictionary<string, string>
        {
            [@"C:/Work/Alpha/"] = "layout-a",
            [@"\\server\share\proj\"] = "layout-b",
            ["   "] = "ignored",
            [@"C:\empty"] = "",
        };
        string json = ProjectPreferenceMap.Serialize(input);
        var back = ProjectPreferenceMap.Deserialize(json);
        Assert.Equal(2, back.Count);
        Assert.Equal("layout-a", back[@"C:\Work\Alpha"]);
        Assert.Equal("layout-b", back[@"\\server\share\proj"]);
        Assert.True(back.ContainsKey(@"c:\work\alpha"));
        Assert.False(back.ContainsKey(@"C:\empty"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"entries\":null}")]
    [InlineData("{\"entries\":[]}")]
    [InlineData("{\"entries\":{\"\":\"x\",\"C:\\\\p\":123}}")]
    public void ProjectPreferenceMap_InvalidOrEmpty_ReturnsEmpty(string? json)
    {
        Assert.Empty(ProjectPreferenceMap.Deserialize(json));
    }

    [Fact]
    public void ProjectRegistry_Relocate_UpdatesPath_KeepsIdentity_AndDeduplicatesExistingTarget()
    {
        var reg = ProjectRegistry.Empty
            .Add(@"C:\work\alpha", name: "Alpha", color: "rose")
            .Add(@"C:\work\beta", name: "Beta");
        var alpha = reg.FindByPath(@"C:\work\alpha")!;
        string id = alpha.Id;

        var moved = reg.Relocate(id, @"C:/work/gamma/");
        var updated = moved.FindById(id)!;
        Assert.Equal(@"C:\work\gamma", updated.Path);
        Assert.Equal("Alpha", updated.Name);
        Assert.Equal("rose", updated.Color);
        Assert.Equal(string.Empty, updated.Branch);
        Assert.Equal(2, moved.Count);
        Assert.Null(moved.FindByPath(@"C:\work\alpha"));

        // 目标路径已被另一个项目占用：移除来源记录，保留目标项目。
        var merged = moved.Relocate(id, @"c:\work\BETA");
        Assert.Equal(1, merged.Count);
        Assert.Null(merged.FindById(id));
        Assert.Equal("Beta", merged.FindByPath(@"C:\work\beta")!.Name);

        // 空白路径 / 未知 id 保持原注册表。
        Assert.Same(moved, moved.Relocate(id, "   "));
        Assert.Same(moved, moved.Relocate("p999", @"C:\work\delta"));
    }

    [Theory]
    [InlineData("onboarding.title")]
    [InlineData("onboarding.offline")]
    [InlineData("onboarding.offline.enter")]
    [InlineData("onboarding.step1.title")]
    [InlineData("onboarding.step2.title")]
    [InlineData("onboarding.step2.installed")]
    [InlineData("onboarding.step2.notFound")]
    [InlineData("onboarding.cli.opencode.hint")]
    [InlineData("onboarding.cli.claude.hint")]
    [InlineData("onboarding.cli.codex.hint")]
    [InlineData("onboarding.step3.title")]
    [InlineData("onboarding.pick")]
    [InlineData("onboarding.useCurrent")]
    [InlineData("onboarding.start")]
    [InlineData("onboarding.skip")]
    [InlineData("onboarding.reopen")]
    [InlineData("toast.onboarding.offline")]
    [InlineData("toast.project.pickCancelled")]
    [InlineData("toast.project.pathEmpty")]
    [InlineData("toast.project.folderMissingWarning")]
    [InlineData("toast.project.relocated")]
    [InlineData("project.switcher.relocate")]
    [InlineData("project.switcher.relocate.title")]
    [InlineData("sidebar.project.relocate.title")]
    public void V23OnboardingAndProjectKeys_ExistInBothLanguages(string key)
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
    public void V23Keys_TablesStillHaveParity()
    {
        var zh = Localization.ZhCnTable;
        var en = Localization.EnUsTable;
        Assert.Equal(zh.Count, en.Count);
        foreach (var kv in zh)
        {
            Assert.True(en.ContainsKey(kv.Key), "missing en key: " + kv.Key);
        }
    }
}
