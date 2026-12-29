using System;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class ProjectRegistryTests
{
    static readonly DateTimeOffset T0 = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(@"C:\Repo\", @"C:\Repo")]
    [InlineData("C:/Repo/", @"C:\Repo")]
    [InlineData("  \"C:\\Repo\\\\Sub//x\"  ", @"C:\Repo\Sub\x")]
    [InlineData(@"C:\", @"C:\")]
    [InlineData("C:", @"C:\")]
    [InlineData(@"\\server\share\", @"\\server\share")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void NormalizePath_CanonicalizesWindowsPaths(string? raw, string expected)
    {
        Assert.Equal(expected, ProjectRegistry.NormalizePath(raw));
    }

    [Fact]
    public void PathsEqual_IsCaseInsensitive_AfterNormalization()
    {
        Assert.True(ProjectRegistry.PathsEqual(@"C:\Work\Repo\", @"c:/work/repo"));
        Assert.False(ProjectRegistry.PathsEqual(@"C:\Work\Repo", @"C:\Work\Repo2"));
        Assert.True(ProjectRegistry.PathsEqual("", "   "));
    }

    [Fact]
    public void DeriveName_UsesLastSegment_AndHandlesRootAndEdges()
    {
        Assert.Equal("awa-dock", ProjectRegistry.DeriveName(@"F:\gitlab\awa-dock\"));
        Assert.Equal("repo", ProjectRegistry.DeriveName("repo"));
        Assert.Equal(@"D:\", ProjectRegistry.DeriveName(@"D:\"));
        Assert.Equal("x", ProjectRegistry.DeriveName(@"\\server\share\x"));
        Assert.Equal("Project", ProjectRegistry.DeriveName(""));
    }

    [Fact]
    public void NormalizeName_CollapsesWhitespaceAndClipsLength()
    {
        Assert.Equal("My Project", ProjectRegistry.NormalizeName("  My\n\tProject  "));
        Assert.Equal(string.Empty, ProjectRegistry.NormalizeName("   "));
        string longName = new string('a', 120);
        string clipped = ProjectRegistry.NormalizeName(longName);
        Assert.Equal(ProjectRegistry.MaxNameLength, clipped.Length);
        Assert.EndsWith("…", clipped);
    }

    [Fact]
    public void Add_DeduplicatesPathsCaseInsensitively_AndReusesIdentity()
    {
        var reg = ProjectRegistry.Empty
            .Add(@"C:\Work\Alpha\", name: "Alpha", now: T0)
            .Add(@"C:\Work\Beta", now: T0.AddMinutes(1));
        Assert.Equal(2, reg.Count);
        Assert.Equal("p1", reg.Projects[0].Id);
        Assert.Equal("p2", reg.Projects[1].Id);

        var merged = reg.Add(@"c:/work/alpha", now: T0.AddMinutes(5));
        Assert.Equal(2, merged.Count);
        var alpha = merged.FindByPath(@"C:\WORK\ALPHA");
        Assert.NotNull(alpha);
        Assert.Equal("p1", alpha!.Id);
        Assert.Equal("Alpha", alpha.Name);
        Assert.Equal(@"C:\Work\Alpha", alpha.Path);
        Assert.Equal(T0.AddMinutes(5), alpha.LastOpenedAt);
        Assert.Equal(T0, alpha.CreatedAt);

        // 原注册表保持不可变
        Assert.Equal(T0, reg.FindById("p1")!.LastOpenedAt);
    }

    [Fact]
    public void Sorting_PinsFirst_ThenMostRecentlyOpened()
    {
        var reg = ProjectRegistry.Empty
            .Add(@"C:\a", now: T0)
            .Add(@"C:\b", now: T0.AddMinutes(10))
            .Add(@"C:\c", now: T0.AddMinutes(20));
        reg = reg.SetPinned("p1", true);
        var sorted = reg.Sorted();
        Assert.Equal(new[] { "p1", "p3", "p2" }, new[] { sorted[0].Id, sorted[1].Id, sorted[2].Id });

        reg = reg.Touch("p2", T0.AddMinutes(30));
        var sorted2 = reg.Sorted();
        Assert.Equal(new[] { "p1", "p2", "p3" }, new[] { sorted2[0].Id, sorted2[1].Id, sorted2[2].Id });
        Assert.Single(reg.Pinned());
        Assert.Equal(2, reg.Recent().Count);
    }

    [Fact]
    public void Mutations_RenamePinRemoveBranchColor_ReturnUpdatedRegistries()
    {
        var reg = ProjectRegistry.Empty.Add(@"C:\Work\Repo", now: T0);
        string id = reg.Projects[0].Id;

        reg = reg.Rename(id, "  New   Name ");
        Assert.Equal("New Name", reg.FindById(id)!.Name);
        Assert.Equal("x", ProjectRegistry.Empty.Add(@"C:\x").Rename("missing", "y").Projects[0].Name);

        reg = reg.SetPinned(id, true);
        Assert.True(reg.FindById(id)!.Pinned);
        reg = reg.SetBranch(id, "feat/v22");
        Assert.Equal("feat/v22", reg.FindById(id)!.Branch);
        reg = reg.SetColor(id, "violet");
        Assert.Equal("violet", reg.FindById(id)!.Color);

        // 名称为空不生效
        Assert.Same(reg, reg.Rename(id, "   "));

        var removed = reg.Remove(id);
        Assert.Equal(0, removed.Count);
        Assert.NotNull(reg.FindById(id));

        // Add 可覆盖名称/分支/颜色，固定状态只增不减
        var updated = removed
            .Add(@"C:\Work\Repo", name: "Renamed", color: "violet", branch: "main", now: T0.AddHours(1))
            .Add(@"C:\Work\Repo", pinned: true, now: T0.AddHours(2));
        Assert.Equal("Renamed", updated.Projects[0].Name);
        Assert.Equal("violet", updated.Projects[0].Color);
        Assert.Equal("main", updated.Projects[0].Branch);
        Assert.True(updated.Projects[0].Pinned);
        Assert.Equal("p1", updated.Projects[0].Id);
    }

    [Fact]
    public void MissingDirectories_AreRetained_AndReportedByExists()
    {
        string missing = @"Z:\definitely-not-existing-" + Guid.NewGuid().ToString("N");
        var reg = ProjectRegistry.Empty.Add(missing, now: T0);
        Assert.Equal(1, reg.Count);
        Assert.False(ProjectRegistry.Exists(missing));
        Assert.NotNull(reg.FindByPath(missing));
    }

    [Fact]
    public void SerializeDeserialize_RoundTripsAllFields()
    {
        var now = new DateTimeOffset(2026, 12, 29, 10, 11, 12, TimeSpan.FromHours(8));
        var reg = ProjectRegistry.Empty
            .Add(@"C:\Work\Alpha", name: "Alpha", now: now, pinned: true, color: "emerald", branch: "feat/v22")
            .Add(@"C:\中文\项目", now: now.AddMinutes(1));
        string json = reg.Serialize();
        Assert.Contains("\"version\":1", json);
        Assert.Contains("\"projects\":", json);

        var restored = ProjectRegistry.Deserialize(json);
        Assert.Equal(2, restored.Count);
        var alpha = restored.FindById("p1");
        Assert.NotNull(alpha);
        Assert.Equal("Alpha", alpha!.Name);
        Assert.Equal(@"C:\Work\Alpha", alpha.Path);
        Assert.True(alpha.Pinned);
        Assert.Equal(now, alpha.CreatedAt);
        Assert.Equal(now, alpha.LastOpenedAt);
        Assert.Equal("emerald", alpha.Color);
        Assert.Equal("feat/v22", alpha.Branch);

        var chinese = restored.FindById("p2");
        Assert.NotNull(chinese);
        Assert.Equal("项目", chinese!.Name);
        Assert.Equal(@"C:\中文\项目", chinese.Path);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"projects\":null}")]
    [InlineData("{\"projects\":[{\"path\":\"\"},{\"id\":\"p1\"},\"bad\"]}")]
    public void Deserialize_CorruptOrEmptyInput_ReturnsEmpty(string? json)
    {
        Assert.Equal(0, ProjectRegistry.Deserialize(json).Count);
    }

    [Fact]
    public void Deserialize_SkipsDuplicatePaths_AndRepairsDuplicateIds()
    {
        string json = "{\"version\":1,\"projects\":[" +
            "{\"id\":\"p1\",\"name\":\"One\",\"path\":\"C:\\\\Work\\\\A\",\"pinned\":true,\"createdAt\":\"2026-01-01T00:00:00.0000000+00:00\",\"lastOpenedAt\":\"2026-01-02T00:00:00.0000000+00:00\"}," +
            "{\"id\":\"p1\",\"name\":\"DupPath\",\"path\":\"c:/work/a/\"}," +
            "{\"id\":\"p1\",\"name\":\"\",\"path\":\"C:\\\\Work\\\\B\"}]}";
        var reg = ProjectRegistry.Deserialize(json);
        Assert.Equal(2, reg.Count);
        var a = reg.FindByPath(@"C:\Work\A")!;
        Assert.Equal("One", a.Name);
        Assert.True(a.Pinned);
        var b = reg.FindByPath(@"C:\Work\B")!;
        Assert.NotEqual("p1", b.Id);
        Assert.Equal("B", b.Name);
        Assert.False(string.IsNullOrWhiteSpace(b.Color));
    }
}
