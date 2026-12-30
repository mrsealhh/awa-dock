using System;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class UpdateFeedTests
{
    [Theory]
    [InlineData("https://github.com/mrsealhh/awa-dock/releases/tag/v2.7.0", "v2.7.0", "2.7.0")]
    [InlineData("https://github.com/mrsealhh/awa-dock/releases/tag/v2.7.0/", "v2.7.0", "2.7.0")]
    [InlineData("https://github.com/mrsealhh/awa-dock/releases/tag/v2.7.0?utm=1#top", "v2.7.0", "2.7.0")]
    [InlineData("https://GITHUB.COM/mrsealhh/awa-dock/releases/tag/v2.7.0", "v2.7.0", "2.7.0")]
    [InlineData("https://www.github.com/MrSealHH/Awa-Dock/Releases/Tag/V2.7.0", "V2.7.0", "2.7.0")]
    [InlineData("https://github.com/mrsealhh/awa-dock/releases/tag/v2.7.0-rc.1+build.5", "v2.7.0-rc.1+build.5", "2.7.0-rc.1")]
    public void TryParseReleaseTagFromUri_ValidReleaseTagUrls(string uri, string expectedTag, string expectedVersion)
    {
        Assert.True(UpdateFeed.TryParseReleaseTagFromUri(uri, out string tag, out string version));
        Assert.Equal(expectedTag, tag);
        Assert.Equal(expectedVersion, version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("https://github.com/mrsealhh/awa-dock/releases")]
    [InlineData("https://github.com/mrsealhh/awa-dock/releases/latest")]
    [InlineData("https://github.com/mrsealhh/awa-dock/releases/tag/")]
    [InlineData("https://github.com/mrsealhh/awa-dock/releases/tag")]
    [InlineData("https://github.com/mrsealhh/awa-dock/releases/tag/v2.7.0/extra")]
    [InlineData("https://github.com/mrsealhh/other-repo/releases/tag/v2.7.0")]
    [InlineData("https://gitlab.com/mrsealhh/awa-dock/releases/tag/v2.7.0")]
    [InlineData("https://github.com.evil.test/mrsealhh/awa-dock/releases/tag/v2.7.0")]
    [InlineData("https://user@github.com/mrsealhh/awa-dock/releases/tag/v2.7.0")]
    [InlineData("http://github.com/mrsealhh/awa-dock/releases/tag/v2.7.0")]
    [InlineData("https://github.com/mrsealhh/awa-dock/releases/tag/v2.7.0%2F..%2Fevil")]
    [InlineData("https://github.com/mrsealhh/awa-dock/releases/tag/v2.7.0%2F")]
    [InlineData("https://github.com/mrsealhh/awa-dock/releases/tag/v1..2")]
    [InlineData("https://github.com/mrsealhh/awa-dock/releases/tag/.v1.2")]
    [InlineData("https://github.com/mrsealhh/awa-dock/releases/tag/v1.2 beta")]
    [InlineData("https://github.com/mrsealhh/awa-dock/releases/tag/<script>")]
    [InlineData("https://github.com/mrsealhh/awa-dock/releases/tag/latest")]
    [InlineData("https://github.com/mrsealhh/awa-dock/releases/tag/vvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvv1.0")]
    [InlineData("https://github.com/mrsealhh/awa-dock/releases/download/v2.7.0/AwaDock.exe")]
    public void TryParseReleaseTagFromUri_RejectsInvalidOrUnsafeUrls(string? uri)
    {
        Assert.False(UpdateFeed.TryParseReleaseTagFromUri(uri, out string tag, out string version));
        Assert.Equal(string.Empty, tag);
        Assert.Equal(string.Empty, version);
    }

    [Fact]
    public void BuildReleaseFromTag_UsesFixedRepoUrlsAndSafeFields()
    {
        var rel = UpdateFeed.BuildReleaseFromTag("v2.7.0");
        Assert.NotNull(rel);
        Assert.Equal("2.7.0", rel!.Version);
        Assert.Equal("v2.7.0", rel.TagName);
        Assert.Equal("AwaDock v2.7.0", rel.Title);
        Assert.Equal(string.Empty, rel.Notes);
        Assert.Equal("https://github.com/mrsealhh/awa-dock/releases/tag/v2.7.0", rel.HtmlUrl);
        Assert.Equal("https://github.com/mrsealhh/awa-dock/releases/download/v2.7.0/AwaDock.exe", rel.ExeUrl);
        Assert.Equal("https://github.com/mrsealhh/awa-dock/releases/download/v2.7.0/SHA256SUMS.txt", rel.ChecksumsUrl);
        Assert.Equal(string.Empty, rel.PublishedAt);
        Assert.Equal(0, rel.SizeBytes);
        Assert.Equal(string.Empty, rel.DigestSha256);
        Assert.True(UpdateLogic.IsHttpsUrl(rel.HtmlUrl));
        Assert.True(UpdateLogic.IsHttpsUrl(rel.ExeUrl));
        Assert.True(UpdateLogic.IsHttpsUrl(rel.ChecksumsUrl));
        // 下载器校验条件：无 Digest 时必须有可用的 HTTPS ChecksumsUrl。
        Assert.Equal(string.Empty, UpdateLogic.NormalizeAssetDigest(rel.DigestSha256));
        Assert.True(UpdateLogic.IsHttpsUrl(rel.ChecksumsUrl));
    }

    [Fact]
    public void BuildReleaseFromTag_EscapesTagAndRejectsInvalidTags()
    {
        var rel = UpdateFeed.BuildReleaseFromTag("v2.7.0+build.5");
        Assert.NotNull(rel);
        Assert.Equal("2.7.0", rel!.Version);
        Assert.Equal("https://github.com/mrsealhh/awa-dock/releases/tag/v2.7.0%2Bbuild.5", rel.HtmlUrl);
        Assert.Equal("https://github.com/mrsealhh/awa-dock/releases/download/v2.7.0%2Bbuild.5/AwaDock.exe", rel.ExeUrl);
        Assert.Equal("https://github.com/mrsealhh/awa-dock/releases/download/v2.7.0%2Bbuild.5/SHA256SUMS.txt", rel.ChecksumsUrl);
        Assert.True(UpdateLogic.IsHttpsUrl(rel.HtmlUrl));
        Assert.True(UpdateLogic.IsHttpsUrl(rel.ExeUrl));
        Assert.True(UpdateLogic.IsHttpsUrl(rel.ChecksumsUrl));

        Assert.Null(UpdateFeed.BuildReleaseFromTag(null));
        Assert.Null(UpdateFeed.BuildReleaseFromTag(""));
        Assert.Null(UpdateFeed.BuildReleaseFromTag("latest"));
        Assert.Null(UpdateFeed.BuildReleaseFromTag("v1.2/../../evil"));
        Assert.Null(UpdateFeed.BuildReleaseFromTag("v1.2?x=1"));
        Assert.Null(UpdateFeed.BuildReleaseFromTag("v1 ..2"));
        Assert.Null(UpdateFeed.BuildReleaseFromTag("v1.2\n"));
    }

    [Fact]
    public void ReleaseFromTag_ComparesWithCurrentVersion()
    {
        var rel = UpdateFeed.BuildReleaseFromTag("v2.7.0");
        Assert.NotNull(rel);
        Assert.True(UpdateLogic.IsNewer(rel!.Version, "2.6.0"));
        Assert.False(UpdateLogic.IsNewer(rel.Version, "2.7.0"));
        Assert.False(UpdateLogic.IsNewer(rel.Version, "2.7.1"));

        var pre = UpdateFeed.BuildReleaseFromTag("v2.7.0-rc.1");
        Assert.NotNull(pre);
        Assert.False(UpdateLogic.IsNewer(pre!.Version, "2.7.0"));
        Assert.True(UpdateLogic.IsNewer(pre.Version, "2.6.9"));
    }

    [Fact]
    public void AtomFeed_ParsesTitleNotesAndPublishedAt()
    {
        string atom = """
            <?xml version="1.0" encoding="UTF-8"?>
            <feed xmlns="http://www.w3.org/2005/Atom">
              <title>Release notes from awa-dock</title>
              <entry>
                <id>tag:github.com,2008:Repository/1/v2.7.0</id>
                <updated>2026-12-29T10:00:00Z</updated>
                <link rel="alternate" type="text/html" href="https://github.com/mrsealhh/awa-dock/releases/tag/v2.7.0"/>
                <title>AwaDock v2.7.0</title>
                <content type="html">&lt;h2&gt;Highlights&lt;/h2&gt;&lt;ul&gt;&lt;li&gt;Fix A &amp;amp; B&lt;/li&gt;&lt;li&gt;Stable update check&lt;/li&gt;&lt;/ul&gt;</content>
              </entry>
              <entry>
                <updated>2026-12-20T08:00:00Z</updated>
                <link rel="alternate" href="https://github.com/mrsealhh/awa-dock/releases/tag/v2.6.0"/>
                <title>AwaDock v2.6.0</title>
                <content type="html">&lt;p&gt;Older release&lt;/p&gt;</content>
              </entry>
              <entry>
                <link rel="alternate" href="https://github.com/mrsealhh/awa-dock/releases"/>
                <title>Not a tag</title>
              </entry>
            </feed>
            """;
        Assert.True(UpdateFeed.TryParseAtomFeed(atom, out var releases));
        Assert.Equal(2, releases.Count);
        var first = releases[0];
        Assert.Equal("v2.7.0", first.TagName);
        Assert.Equal("2.7.0", first.Version);
        Assert.Equal("AwaDock v2.7.0", first.Title);
        Assert.Equal("2026-12-29T10:00:00Z", first.PublishedAt);
        Assert.Contains("Highlights", first.Notes);
        Assert.Contains("Fix A & B", first.Notes);
        Assert.Contains("Stable update check", first.Notes);
        Assert.DoesNotContain("<", first.Notes);
        Assert.Equal("Older release", releases[1].Notes);
    }

    [Fact]
    public void AtomFeed_MalformedOrEmpty_ReturnsFalseWithoutThrowing()
    {
        Assert.False(UpdateFeed.TryParseAtomFeed(null, out var r0));
        Assert.Empty(r0);
        Assert.False(UpdateFeed.TryParseAtomFeed("", out var r1));
        Assert.Empty(r1);
        Assert.False(UpdateFeed.TryParseAtomFeed("<feed><entry>", out var r2));
        Assert.Empty(r2);
        Assert.False(UpdateFeed.TryParseAtomFeed("<feed></feed>", out var r3));
        Assert.Empty(r3);
    }

    [Fact]
    public void HtmlToPlainText_StripsMarkupAndScripts()
    {
        string text = UpdateFeed.HtmlToPlainText("<p>Hello&nbsp;<b>world</b></p><script>alert('x')</script><p>Line&nbsp;2 &amp; more</p>");
        Assert.Contains("Hello world", text);
        Assert.Contains("Line 2 & more", text);
        Assert.DoesNotContain("<", text);
        Assert.DoesNotContain("alert", text);
        Assert.Equal(string.Empty, UpdateFeed.HtmlToPlainText(null));
    }

    [Fact]
    public void UpdateCheckResult_TransientFailure_DefaultsFalseAndCanBeSet()
    {
        var normal = new UpdateCheckResult(true, false, null, "已是最新版本");
        Assert.False(normal.TransientFailure);
        var transient = new UpdateCheckResult(true, false, null, UpdateFeedTests.TransientMessage) { TransientFailure = true };
        Assert.True(transient.TransientFailure);
        Assert.True(transient.Supported);
        Assert.False(transient.HasUpdate);
        Assert.Null(transient.Release);
    }

    const string TransientMessage = "暂时无法检查更新，将自动重试；也可前往 Releases 页面查看";
}
