using System;
using System.Collections.Generic;
using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class WorkspaceSearchTests
{
    [Fact]
    public void SearchText_ReturnsPathLineColumnSnippet_AndCapsResults()
    {
        string text = "alpha\n  Needle here and needle again\nomega Needle";
        var hits = new List<WorkspaceSearchHit>();
        WorkspaceSearch.SearchText("docs/guide.md", text, "needle", hits);

        Assert.Equal(2, hits.Count);
        Assert.Equal("docs/guide.md", hits[0].Path);
        Assert.Equal(2, hits[0].Line);
        Assert.Equal(3, hits[0].Column);
        Assert.Contains("Needle here", hits[0].Snippet);
        Assert.Equal(3, hits[1].Line);
        Assert.Equal(7, hits[1].Column);

        var single = new List<WorkspaceSearchHit>();
        WorkspaceSearch.SearchText("docs/guide.md", text, "needle", single, new WorkspaceSearchOptions { MaxResults = 1 });
        Assert.Single(single);

        var caseSensitive = new List<WorkspaceSearchHit>();
        WorkspaceSearch.SearchText("docs/guide.md", text, "needle", caseSensitive, new WorkspaceSearchOptions { CaseSensitive = true });
        Assert.Single(caseSensitive);
        Assert.Equal(2, caseSensitive[0].Line);
        Assert.Equal(19, caseSensitive[0].Column);
    }

    [Fact]
    public void SearchText_LongLine_IsClippedIntoBoundedSnippet()
    {
        string line = new string('x', 400) + "NEEDLE" + new string('y', 400);
        var hits = new List<WorkspaceSearchHit>();
        WorkspaceSearch.SearchText("a.txt", line, "needle", hits, new WorkspaceSearchOptions { MaxSnippetLength = 80 });

        var hit = Assert.Single(hits);
        Assert.Equal(1, hit.Line);
        Assert.Equal(401, hit.Column);
        Assert.Contains("NEEDLE", hit.Snippet);
        Assert.True(hit.Snippet.Length <= 84, "snippet should be bounded: " + hit.Snippet.Length);
        Assert.Contains("…", hit.Snippet);
    }

    [Fact]
    public void FilterSearchableEntries_SkipsIgnoredBinaryLargeAndRespectsLimits()
    {
        var entries = new List<WorkspaceFileEntry>
        {
            new("README.md", "README.md", false, 120, "Markdown"),
            new("src/A.cs", "A.cs", false, 200, "C#"),
            new("assets/logo.png", "logo.png", false, 100, "Image"),
            new("bin/out.txt", "out.txt", false, 100, "Text"),
            new("node_modules/pkg/index.js", "index.js", false, 100, "JavaScript"),
            new("huge.txt", "huge.txt", false, WorkspaceSearch.DefaultMaxFileBytes + 1, "Text"),
            new("docs", "docs", true, 0, "Text"),
        };

        var filtered = WorkspaceSearch.FilterSearchableEntries(entries, maxFiles: 10);
        Assert.Equal(new[] { "README.md", "src/A.cs" }, filtered.Select(f => f.RelativePath).ToArray());

        var capped = WorkspaceSearch.FilterSearchableEntries(entries, maxFiles: 1);
        Assert.Single(capped);
        Assert.Equal("README.md", capped[0].RelativePath);
    }

    [Fact]
    public void SearchDocuments_SkipsNulDocuments_AndStopsAtResultCap()
    {
        var docs = new List<WorkspaceSearchDocument>
        {
            new("binary.dat", "needle\0hidden needle"),
            new("a.txt", "needle one\nneedle two\nneedle three"),
            new("b.txt", "needle four"),
        };
        var hits = WorkspaceSearch.SearchDocuments(docs, "needle", new WorkspaceSearchOptions { MaxResults = 3 });
        Assert.Equal(3, hits.Count);
        Assert.All(hits, h => Assert.NotEqual("binary.dat", h.Path));
        Assert.Equal(new[] { "a.txt" }, hits.Select(h => h.Path).Distinct().ToArray());

        var filesCapped = WorkspaceSearch.SearchDocuments(docs, "needle", new WorkspaceSearchOptions { MaxFiles = 1 });
        Assert.Empty(filesCapped);
    }

    [Fact]
    public void FuzzyScore_MatchesSubsequences_AndRankFilesPrefersRecentAndBasename()
    {
        Assert.True(WorkspaceSearch.FuzzyScore("tokgua", "src/Auth/TokenGuard.cs") > 0);
        Assert.True(WorkspaceSearch.FuzzyScore("token guard", "src/Auth/TokenGuard.cs") > 0);
        Assert.True(WorkspaceSearch.FuzzyScore("src/auth", "src/Auth/TokenGuard.cs") > 0);
        Assert.Equal(-1, WorkspaceSearch.FuzzyScore("zzzz", "src/Auth/TokenGuard.cs"));
        Assert.Equal(0, WorkspaceSearch.FuzzyScore("", "src/Auth/TokenGuard.cs"));

        string[] paths = ["docs/token.md", "src/Auth/TokenGuard.cs", "README.md", "src/Auth/TokenClient.cs"];
        var ranked = WorkspaceSearch.RankFiles(paths, "token guard", limit: 10);
        Assert.NotEmpty(ranked);
        Assert.Equal("src/Auth/TokenGuard.cs", ranked[0].Path);

        var withRecent = WorkspaceSearch.RankFiles(paths, "token", recent: ["docs/token.md", "src/Auth/TokenGuard.cs"], limit: 10);
        Assert.Equal("docs/token.md", withRecent[0].Path);
        Assert.True(withRecent[0].Recent);
        Assert.Contains(withRecent, m => m.Path == "src/Auth/TokenGuard.cs" && m.Recent);

        var recentOnly = WorkspaceSearch.RankFiles(paths, "", recent: ["src/Auth/TokenClient.cs", "docs/token.md"], limit: 10);
        Assert.Equal(new[] { "src/Auth/TokenClient.cs", "docs/token.md" }, recentOnly.Select(r => r.Path).ToArray());
        Assert.All(recentOnly, r => Assert.True(r.Recent));
    }

    [Theory]
    [InlineData("palette.tab.files.title")]
    [InlineData("palette.tab.files")]
    [InlineData("palette.placeholder.files")]
    [InlineData("palette.section.recentFiles")]
    [InlineData("palette.section.files")]
    [InlineData("palette.section.content")]
    [InlineData("palette.empty.files.title")]
    [InlineData("palette.empty.files.sub")]
    [InlineData("palette.empty.fileHits.title")]
    [InlineData("palette.empty.fileHits.sub")]
    [InlineData("palette.files.loading")]
    [InlineData("palette.files.searchError")]
    [InlineData("palette.files.searchEmpty")]
    [InlineData("palette.foot.filesNote")]
    [InlineData("palette.openFile.title")]
    [InlineData("palette.openHit.title")]
    [InlineData("palette.files.recentBadge")]
    [InlineData("palette.files.openBadge")]
    [InlineData("terminal.state.disconnected")]
    [InlineData("terminal.state.starting")]
    [InlineData("terminal.state.ready")]
    [InlineData("terminal.state.busy")]
    [InlineData("terminal.state.exited")]
    [InlineData("terminal.state.unsupported")]
    [InlineData("terminal.stop.title")]
    [InlineData("terminal.stop")]
    [InlineData("terminal.connected")]
    [InlineData("terminal.restarting")]
    [InlineData("terminal.exited")]
    [InlineData("terminal.interruptSent")]
    [InlineData("terminal.err.start")]
    [InlineData("terminal.err.unknown")]
    [InlineData("terminal.focus.title")]
    [InlineData("files.locate.banner")]
    [InlineData("files.locate.clear")]
    public void IdeWorkflowLocalizationKeys_ExistInBothLanguages(string key)
    {
        Assert.True(Localization.HasKey(key, Localization.ZhCn), "missing zh key: " + key);
        Assert.True(Localization.HasKey(key, Localization.EnUs), "missing en key: " + key);
        Assert.NotEqual(Localization.T(key, Localization.ZhCn), Localization.T(key, Localization.EnUs));
    }

    [Fact]
    public void TerminalText_SanitizesAnsiControlSequences_AndClipsLongLines()
    {
        string raw = "\u001b[31mred\u001b[0m\u0007\tX\u007f \u001b]0;window title\u0007done";
        string clean = TerminalText.SanitizeLine(raw);
        Assert.Equal("red    X done", clean);
        Assert.DoesNotContain('\u001b', clean);
        Assert.DoesNotContain('\u0007', clean);

        string longLine = new string('a', 50);
        string clipped = TerminalText.SanitizeLine(longLine, maxLength: 10);
        Assert.True(clipped.Length <= 10);
        Assert.Equal("aaaaaaaaa…", clipped);
    }
}
