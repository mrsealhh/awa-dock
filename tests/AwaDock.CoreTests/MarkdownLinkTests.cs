using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class MarkdownLinkTests
{
    [Fact]
    public void ParseInline_MarkdownLink_KeepsLabelBoldAndUrlInLink()
    {
        var spans = MarkdownLite.ParseInline("see [docs](https://example.com/a) now");
        var link = Assert.Single(spans, s => s.Link.Length > 0);
        Assert.Equal("docs", link.Text);
        Assert.True(link.Bold);
        Assert.Equal("https://example.com/a", link.Link);
    }

    [Fact]
    public void ParseInline_BareHttpAndMailtoUrls_BecomeLinkSpans()
    {
        var spans = MarkdownLite.ParseInline("go https://example.com/x). and mailto:dev@example.com.");
        var http = Assert.Single(spans, s => s.Link == "https://example.com/x");
        Assert.Equal("https://example.com/x", http.Text);
        Assert.False(http.Bold);
        Assert.Contains(spans, s => s.Link == "mailto:dev@example.com" && s.Text == "mailto:dev@example.com");
        Assert.DoesNotContain(spans, s => s.Link.EndsWith(").", System.StringComparison.Ordinal));
    }

    [Fact]
    public void ParseInline_CodeAndMarkdownLinkUrl_AreNotDoubleParsed()
    {
        var code = MarkdownLite.ParseInline("`https://example.com/in/code`");
        var span = Assert.Single(code);
        Assert.True(span.Code);
        Assert.Equal(string.Empty, span.Link);

        var link = Assert.Single(MarkdownLite.ParseInline("[a](https://example.com/a)"));
        Assert.Equal("https://example.com/a", link.Link);
        Assert.Equal("a", link.Text);
    }

    [Fact]
    public void Parse_HeadingParagraphAndTable_KeepInlineLinkMetadata()
    {
        string src = "# See https://example.com/h\n\nRead [docs](https://example.com/d)\n\n| Link |\n| --- |\n| https://example.com/t |";
        var blocks = MarkdownLite.Parse(src);
        var heading = blocks.Single(b => b.Kind == MdBlockKind.Heading);
        Assert.Contains(heading.Inline!, s => s.Link == "https://example.com/h");
        var para = blocks.Single(b => b.Kind == MdBlockKind.Paragraph);
        Assert.Contains(para.Inline!, s => s.Link == "https://example.com/d" && s.Text == "docs");
        var table = blocks.Single(b => b.Kind == MdBlockKind.Table);
        Assert.Contains(table.Rows![0][0], s => s.Link == "https://example.com/t");
    }
}
