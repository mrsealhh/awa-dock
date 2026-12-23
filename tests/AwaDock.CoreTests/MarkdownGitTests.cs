using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class MarkdownGitTests
{
    [Fact]
    public void Markdown_ParsesHeadingsParagraphBulletsOrderedAndDivider()
    {
        string src = "# 标题\n\n第一段含 **粗体** 与 `code`。\n\n- 项目一\n- 项目二\n\n1. 第一步\n2. 第二步\n\n---";
        var blocks = MarkdownLite.Parse(src);
        Assert.Contains(blocks, b => b.Kind == MdBlockKind.Heading && b.Level == 1 && b.Text == "标题");
        Assert.Contains(blocks, b => b.Kind == MdBlockKind.Paragraph && b.Inline!.Any(s => s.Bold && s.Text == "粗体") && b.Inline!.Any(s => s.Code && s.Text == "code"));
        Assert.Equal(2, blocks.Count(b => b.Kind == MdBlockKind.Bullet));
        Assert.Equal(2, blocks.Count(b => b.Kind == MdBlockKind.Ordered));
        Assert.Contains(blocks, b => b.Kind == MdBlockKind.Ordered && b.Marker == "2.");
        Assert.Contains(blocks, b => b.Kind == MdBlockKind.Divider);
    }

    [Fact]
    public void Markdown_ParsesFencedCodeAndQuote()
    {
        string src = "```csharp\nvar x = 1;\nvar y = 2;\n```\n\n> 引用一行\n> 引用二行";
        var blocks = MarkdownLite.Parse(src);
        var code = blocks.Single(b => b.Kind == MdBlockKind.Code);
        Assert.Equal("csharp", code.Language);
        Assert.Equal("var x = 1;\nvar y = 2;", code.Text);
        var quote = blocks.Single(b => b.Kind == MdBlockKind.Quote);
        Assert.Contains("引用一行", quote.Text);
        Assert.Contains("引用二行", quote.Text);
    }

    [Fact]
    public void Markdown_ParsesTableWithInlineSpans()
    {
        string src = "| 文件 | 变更 |\n| --- | --- |\n| `src/A.cs` | **新增** 3 行 |\n| src/B.cs | 修改 |";
        var blocks = MarkdownLite.Parse(src);
        var table = blocks.Single(b => b.Kind == MdBlockKind.Table);
        Assert.Equal(2, table.Headers!.Count);
        Assert.Equal("文件", table.Headers![0][0].Text);
        Assert.Equal(2, table.Rows!.Count);
        var cell = table.Rows![0][0];
        Assert.True(cell[0].Code);
        Assert.Equal("src/A.cs", cell[0].Text);
        Assert.Contains(table.Rows![0][1], s => s.Bold && s.Text == "新增");
    }

    [Fact]
    public void Markdown_EmptyAndPlainText()
    {
        Assert.Empty(MarkdownLite.Parse(""));
        Assert.Empty(MarkdownLite.Parse(null));
        var blocks = MarkdownLite.Parse("just plain text");
        Assert.Single(blocks);
        Assert.Equal(MdBlockKind.Paragraph, blocks[0].Kind);
    }

    [Fact]
    public void Markdown_InlineLinkRendersLabelAsBold()
    {
        var spans = MarkdownLite.ParseInline("见 [文档](https://example.com) 与 **重点**");
        Assert.Contains(spans, s => s.Bold && s.Text == "文档");
        Assert.Contains(spans, s => s.Bold && s.Text == "重点");
        Assert.DoesNotContain(spans, s => s.Text.Contains("https://example.com"));
    }

    [Fact]
    public void GitCatalog_ParsesPorcelainV2DiffAndLog()
    {
        string raw =
            GitCatalog.BranchMarker + "\n" +
            "main\n" +
            GitCatalog.StatusMarker + "\n" +
            "# branch.oid 1234567\n" +
            "# branch.head main\n" +
            "# branch.upstream origin/main\n" +
            "# branch.ab +2 -1\n" +
            "1 .M N... 100644 100644 100644 1111111 2222222 src/a.cs\n" +
            "2 R. N... 100644 100644 100644 1111111 2222222 R100 new.cs\told.cs\n" +
            "? tests/new.cs\n" +
            GitCatalog.DiffMarker + "\n" +
            "diff --git a/src/a.cs b/src/a.cs\n" +
            "--- a/src/a.cs\n" +
            "+++ b/src/a.cs\n" +
            "@@ -1 +1,2 @@\n" +
            "-old\n" +
            "+new\n" +
            "+more\n" +
            GitCatalog.LogMarker + "\n" +
            "abc1234\u001ffeat: 新功能\u001f2 小时前\n" +
            "def5678\u001fchore: 初始化\u001f昨天\n";
        var snap = GitCatalog.Parse(raw, "demo", @"F:\repo");
        Assert.True(snap.IsRepo);
        Assert.Equal("main", snap.Branch);
        Assert.Equal("origin/main", snap.Upstream);
        Assert.Equal(2, snap.Ahead);
        Assert.Equal(1, snap.Behind);
        Assert.Equal(3, snap.Files.Count);
        Assert.Equal("修改", snap.Files[0].Label);
        Assert.Equal("src/a.cs", snap.Files[0].Path);
        Assert.Equal("重命名", snap.Files[1].Label);
        Assert.Equal("old.cs", snap.Files[1].OldPath);
        Assert.Equal("未跟踪", snap.Files[2].Label);
        Assert.Equal(2, snap.Added);
        Assert.Equal(1, snap.Removed);
        Assert.Equal(2, snap.Commits.Count);
        Assert.Equal("abc1234", snap.Commits[0].Sha);
        Assert.Equal("feat: 新功能", snap.Commits[0].Subject);
        Assert.Equal("2 小时前", snap.Commits[0].When);
    }

    [Fact]
    public void GitCatalog_EmptyOutput_IsNotRepo()
    {
        var snap = GitCatalog.Parse("", "x", @"C:\empty");
        Assert.False(snap.IsRepo);
        Assert.Contains("Git 仓库", snap.Error);
        Assert.Empty(snap.Files);
        Assert.Empty(snap.Commits);
    }

    [Fact]
    public void GitCatalog_DemoSnapshotAndLabels()
    {
        var demo = GitCatalog.Demo();
        Assert.True(demo.IsDemo);
        Assert.True(demo.IsRepo);
        Assert.Equal("feat/workbench", demo.Branch);
        Assert.Equal(3, demo.Files.Count);
        Assert.True(demo.Added > 0 && demo.Removed > 0);
        Assert.True(demo.Commits.Count >= 4);
        Assert.Equal("新增", GitCatalog.LabelFor("A."));
        Assert.Equal("删除", GitCatalog.LabelFor(".D"));
        Assert.Equal("冲突", GitCatalog.LabelFor("UU"));
        Assert.Equal("修改", GitCatalog.LabelFor(".M"));
    }
}
