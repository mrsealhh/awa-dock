using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class ChatLinkExtractorTests
{
    [Fact]
    public void Extract_HttpAndMailto_TrimsTrailingPunctuation()
    {
        var items = ChatLinkExtractor.Extract(
            "Visit https://example.com/docs/page). Also http://localhost:8080/a?x=1, mailto:dev@example.com.");

        Assert.Equal(3, items.Count);
        Assert.Equal(new LinkAddress("https://example.com/docs/page", LinkAddressKind.Http), items[0]);
        Assert.Equal(new LinkAddress("http://localhost:8080/a?x=1", LinkAddressKind.Http), items[1]);
        Assert.Equal(new LinkAddress("mailto:dev@example.com", LinkAddressKind.Mailto), items[2]);
        Assert.True(items[0].CanOpen);
        Assert.False(items[2].CanOpen);
        Assert.True(items[2].IsLink);
    }

    [Fact]
    public void Extract_WindowsUncAndUnixPaths()
    {
        string text = """Open C:\work\repo\src\file.cs and \\server\share\folder, plus /usr/local/bin/dotnet and /tmp/file.log.""";
        var items = ChatLinkExtractor.Extract(text);

        Assert.Equal(4, items.Count);
        Assert.Equal(new LinkAddress(@"C:\work\repo\src\file.cs", LinkAddressKind.WindowsPath), items[0]);
        Assert.Equal(new LinkAddress(@"\\server\share\folder", LinkAddressKind.UncPath), items[1]);
        Assert.Equal(new LinkAddress("/usr/local/bin/dotnet", LinkAddressKind.Path), items[2]);
        Assert.Equal(new LinkAddress("/tmp/file.log", LinkAddressKind.Path), items[3]);
    }

    [Fact]
    public void Extract_DeduplicatesAndPreservesOrder()
    {
        string text = @"https://a.test/x https://a.test/x C:\work\a.txt C:\work\a.txt /opt/app/bin /opt/app/bin";
        var items = ChatLinkExtractor.Extract(text);

        Assert.Equal(3, items.Count);
        Assert.Equal("https://a.test/x", items[0].Value);
        Assert.Equal(@"C:\work\a.txt", items[1].Value);
        Assert.Equal("/opt/app/bin", items[2].Value);
    }

    [Fact]
    public void Extract_MultilineText_ExtractsEachLine()
    {
        string text = "line1 https://a.test/1\nline2 C:\\work\\file.txt\nline3 \\\\srv\\share";
        var items = ChatLinkExtractor.Extract(text);

        Assert.Equal(3, items.Count);
        Assert.Equal(LinkAddressKind.Http, items[0].Kind);
        Assert.Equal(LinkAddressKind.WindowsPath, items[1].Kind);
        Assert.Equal(LinkAddressKind.UncPath, items[2].Kind);
    }

    [Fact]
    public void Extract_IgnoresSlashCommandsRelativePathsAndEmails_WithoutOverreporting()
    {
        string text = "Type /help or /model 2; see src/Auth/TokenGuard.cs and user@example.com and //double/slash";
        Assert.Empty(ChatLinkExtractor.Extract(text));
        Assert.Empty(ChatLinkExtractor.Extract(""));
        Assert.Empty(ChatLinkExtractor.Extract(null));
    }

    [Fact]
    public void Extract_MarkdownLinkUrl_IsExtractedWithoutClosingParen()
    {
        var items = ChatLinkExtractor.Extract("Read [docs](https://example.com/docs) and [other](mailto:team@example.com).");
        Assert.Equal(2, items.Count);
        Assert.Equal("https://example.com/docs", items[0].Value);
        Assert.Equal("mailto:team@example.com", items[1].Value);
    }

    [Theory]
    [InlineData("https://example.com/a", true)]
    [InlineData("http://localhost:3000", true)]
    [InlineData("https://example.com/a).", true)]
    [InlineData("file:///C:/secret.txt", false)]
    [InlineData("mailto:dev@example.com", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("ftp://example.com/a", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsWebLink_AcceptsOnlyHttpHttps(string? value, bool expected)
    {
        Assert.Equal(expected, ChatLinkExtractor.IsWebLink(value));
    }

    [Fact]
    public void NormalizeWebLink_TrimsPunctuation_AndRejectsUnsafeSchemes()
    {
        Assert.Equal("https://example.com/a", ChatLinkExtractor.NormalizeWebLink(" https://example.com/a). "));
        Assert.Equal(string.Empty, ChatLinkExtractor.NormalizeWebLink("file:///C:/secret.txt"));
        Assert.Equal("https://example.com/a", ChatLinkExtractor.TrimTrailingPunctuation("https://example.com/a,;!:"));
    }
}
