using System;
using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class EditorSearchTests
{
    [Fact]
    public void Find_Literal_ReturnsAllMatchesWithOffsetsAndOneBasedLineColumn()
    {
        string text = "foo bar\nfoo\r\nfoo";
        var result = EditorSearch.Find(text, "foo");

        Assert.False(result.Truncated);
        Assert.Equal(3, result.Count);
        Assert.Equal(0, result.Matches[0].Start);
        Assert.Equal(3, result.Matches[0].Length);
        Assert.Equal(1, result.Matches[0].Line);
        Assert.Equal(1, result.Matches[0].Column);
        Assert.Equal(8, result.Matches[1].Start);
        Assert.Equal(2, result.Matches[1].Line);
        Assert.Equal(1, result.Matches[1].Column);
        Assert.Equal(13, result.Matches[2].Start);
        Assert.Equal(3, result.Matches[2].Line);
        Assert.Equal(1, result.Matches[2].Column);
        Assert.Equal(16, result.Matches[2].End);
        Assert.Equal(3, result.Matches[2].EndLine);
        Assert.Equal(4, result.Matches[2].EndColumn);
    }

    [Fact]
    public void Find_MultiLineMatch_TracksStartAndEndLineColumn()
    {
        string text = "ab\r\ncd\r\nef";
        var result = EditorSearch.Find(text, "b\r\nc");
        var match = Assert.Single(result.Matches);
        Assert.Equal(1, match.Start);
        Assert.Equal(4, match.Length);
        Assert.Equal(1, match.Line);
        Assert.Equal(2, match.Column);
        Assert.Equal(2, match.EndLine);
        Assert.Equal(2, match.EndColumn);
    }

    [Fact]
    public void Find_MatchCase_ControlsCaseSensitivity()
    {
        string text = "Foo foo FOO";

        var insensitive = EditorSearch.Find(text, "foo");
        Assert.Equal(3, insensitive.Count);

        var sensitive = EditorSearch.Find(text, "foo", matchCase: true);
        var match = Assert.Single(sensitive.Matches);
        Assert.Equal(4, match.Start);
    }

    [Fact]
    public void Find_WholeWord_RespectsIdentifierBoundaries()
    {
        string text = "cat cat_ cat2 _cat cat-cat 中文cat猫 a猫catb (cat)";

        var plain = EditorSearch.Find(text, "cat");
        Assert.Equal(9, plain.Count);

        var whole = EditorSearch.Find(text, "cat", wholeWord: true);
        Assert.Equal(4, whole.Count);
        var starts = whole.Matches.Select(m => m.Start).ToArray();
        Assert.Contains(text.IndexOf("cat-cat", StringComparison.Ordinal), starts);
        Assert.Contains(text.IndexOf("cat-cat", StringComparison.Ordinal) + 4, starts);
        Assert.Contains(text.IndexOf("(cat)", StringComparison.Ordinal) + 1, starts);
    }

    [Fact]
    public void Find_WholeWord_TreatsUnicodeLettersAndDigitsAsWordCharacters()
    {
        Assert.Empty(EditorSearch.Find("中文abc", "abc", wholeWord: true).Matches);
        Assert.Empty(EditorSearch.Find("abc中文", "abc", wholeWord: true).Matches);
        Assert.Empty(EditorSearch.Find("中1abc2国", "abc", wholeWord: true).Matches);
        Assert.Single(EditorSearch.Find("中文 abc 中文", "abc", wholeWord: true).Matches);
        Assert.Single(EditorSearch.Find("词apple词 apple", "apple", wholeWord: true).Matches);
    }

    [Fact]
    public void Find_EmptyQueryOrNoMatch_ReturnsEmptyWithoutThrowing()
    {
        Assert.Empty(EditorSearch.Find("abc", "").Matches);
        Assert.Empty(EditorSearch.Find("", "abc").Matches);
        Assert.Empty(EditorSearch.Find(null, "abc").Matches);
        Assert.Empty(EditorSearch.Find("abc", "zzz").Matches);
        Assert.Equal(0, EditorSearch.Find("abc", "zzz").Count);
    }

    [Fact]
    public void Find_MaxMatches_TruncatesAndMarksResult()
    {
        string text = string.Join(",", Enumerable.Repeat("a", 12));
        var capped = EditorSearch.Find(text, "a", maxMatches: 5);

        Assert.True(capped.Truncated);
        Assert.Equal(5, capped.Count);
        Assert.Equal(0, capped.Matches[0].Start);
        Assert.Equal(2, capped.Matches[1].Start);

        var exact = EditorSearch.Find("a,a,a", "a", maxMatches: 3);
        Assert.False(exact.Truncated);
        Assert.Equal(3, exact.Count);
    }

    [Fact]
    public void Find_LongTextProtection_MarksTruncatedAndLimitsScan()
    {
        string text = new string('x', 40) + "needle" + new string('y', 100);
        var result = EditorSearch.Find(text, "needle", maxTextLength: 20);
        Assert.True(result.Truncated);
        Assert.Empty(result.Matches);

        var inside = EditorSearch.Find(text, "needle", maxTextLength: 200);
        Assert.False(inside.Truncated);
        Assert.Single(inside.Matches);

        var partial = EditorSearch.Find(text, "needle", maxTextLength: 100);
        Assert.True(partial.Truncated);
        Assert.Single(partial.Matches);
    }

    [Fact]
    public void StepIndex_CyclesForwardAndBackwardWithWrapAround()
    {
        Assert.Equal(-1, EditorSearch.StepIndex(0, -1, true));
        Assert.Equal(-1, EditorSearch.StepIndex(0, 2, false));

        Assert.Equal(0, EditorSearch.StepIndex(3, -1, true));
        Assert.Equal(1, EditorSearch.StepIndex(3, 0, true));
        Assert.Equal(2, EditorSearch.StepIndex(3, 1, true));
        Assert.Equal(0, EditorSearch.StepIndex(3, 2, true));

        Assert.Equal(2, EditorSearch.StepIndex(3, -1, false));
        Assert.Equal(1, EditorSearch.StepIndex(3, 2, false));
        Assert.Equal(0, EditorSearch.StepIndex(3, 1, false));
        Assert.Equal(2, EditorSearch.StepIndex(3, 0, false));
    }

    [Fact]
    public void FindIndexAtOrAfter_SelectsNextOrPreviousAroundCaret()
    {
        string text = "foo xx foo yy foo";
        var result = EditorSearch.Find(text, "foo");
        Assert.Equal(3, result.Count);

        Assert.Equal(0, EditorSearch.FindIndexAtOrAfter(result, 0, forward: true));
        Assert.Equal(1, EditorSearch.FindIndexAtOrAfter(result, 3, forward: true));
        Assert.Equal(2, EditorSearch.FindIndexAtOrAfter(result, 10, forward: true));
        Assert.Equal(0, EditorSearch.FindIndexAtOrAfter(result, 99, forward: true));

        Assert.Equal(0, EditorSearch.FindIndexAtOrAfter(result, 4, forward: false));
        Assert.Equal(1, EditorSearch.FindIndexAtOrAfter(result, 10, forward: false));
        Assert.Equal(2, EditorSearch.FindIndexAtOrAfter(result, 99, forward: false));
        Assert.Equal(2, EditorSearch.FindIndexAtOrAfter(result, 0, forward: false));
    }

    [Fact]
    public void ReplaceCurrent_PreservesCrLfLfCrLineEndings()
    {
        string crlf = "one\r\ntwo\r\none\r\n";
        var result = EditorSearch.Find(crlf, "one");
        var outcome = EditorSearch.ReplaceCurrent(crlf, result, 1, "ONE");
        Assert.True(outcome.Ok);
        Assert.Equal(1, outcome.Replaced);
        Assert.Equal("one\r\ntwo\r\nONE\r\n", outcome.Text);
        Assert.DoesNotContain("\n", outcome.Text.Replace("\r\n", string.Empty));

        string lf = "a\nfoo\nb\nfoo\n";
        Assert.Equal("a\nfoo\nb\nbar\n", EditorSearch.ReplaceCurrent(lf, EditorSearch.Find(lf, "foo"), 1, "bar").Text);

        string cr = "a\rfoo\rb\rfoo\r";
        Assert.Equal("a\rbar\rb\rfoo\r", EditorSearch.ReplaceCurrent(cr, EditorSearch.Find(cr, "foo"), 0, "bar").Text);
    }

    [Fact]
    public void ReplaceAll_PreservesOriginalLineEndingsAndReplacesEveryMatch()
    {
        string mixed = "foo\r\nfoo\nfoo\rfoo";
        var outcome = EditorSearch.ReplaceAll(mixed, "foo", "X", matchCase: false, wholeWord: false);

        Assert.True(outcome.Ok);
        Assert.Equal(4, outcome.Replaced);
        Assert.False(outcome.TooManyMatches);
        Assert.Equal("X\r\nX\nX\rX", outcome.Text);
    }

    [Fact]
    public void ReplaceAll_RespectsOptionsAndHandlesNoMatchOrEmptyQuery()
    {
        string text = "Foo foo food";
        var sensitive = EditorSearch.ReplaceAll(text, "foo", "bar", matchCase: true);
        Assert.True(sensitive.Ok);
        Assert.Equal(2, sensitive.Replaced);
        Assert.Equal("Foo bar bard", sensitive.Text);

        var whole = EditorSearch.ReplaceAll(text, "foo", "bar", wholeWord: true);
        Assert.True(whole.Ok);
        Assert.Equal(2, whole.Replaced);
        Assert.Equal("bar bar food", whole.Text);

        var noMatch = EditorSearch.ReplaceAll(text, "zzz", "bar");
        Assert.False(noMatch.Ok);
        Assert.Equal(text, noMatch.Text);

        var empty = EditorSearch.ReplaceAll(text, "", "bar");
        Assert.False(empty.Ok);
        Assert.Equal(text, empty.Text);
        Assert.Equal(0, empty.Replaced);
    }

    [Fact]
    public void ReplaceAll_WithTruncatedMatches_FailsWithoutPartialChanges()
    {
        string text = string.Join(" ", Enumerable.Repeat("foo", 8));
        var outcome = EditorSearch.ReplaceAll(text, "foo", "x", maxMatches: 3);

        Assert.False(outcome.Ok);
        Assert.True(outcome.TooManyMatches);
        Assert.Equal(0, outcome.Replaced);
        Assert.Equal(text, outcome.Text);
        Assert.DoesNotContain("x", outcome.Text);
    }

    [Fact]
    public void ReplaceCurrent_InvalidIndex_IsNoOp()
    {
        string text = "foo foo";
        var result = EditorSearch.Find(text, "foo");
        Assert.False(EditorSearch.ReplaceCurrent(text, result, -1, "x").Ok);
        Assert.False(EditorSearch.ReplaceCurrent(text, result, 2, "x").Ok);
        Assert.False(EditorSearch.ReplaceCurrent(text, null, 0, "x").Ok);
        Assert.Equal(text, EditorSearch.ReplaceCurrent(text, result, 9, "x").Text);
    }
}
