using System;
using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class ChatViewWindowTests
{
    [Fact]
    public void Slice_ShowsAllItems_WhenTotalWithinDefaultWindow()
    {
        var slice = ChatViewWindow.Slice(30, ChatViewWindow.DefaultVisibleItems);
        Assert.Equal(30, slice.Total);
        Assert.Equal(30, slice.Visible);
        Assert.Equal(0, slice.Hidden);
        Assert.Equal(0, slice.StartIndex);
    }

    [Fact]
    public void Slice_KeepsLatestWindow_AndCountsHidden()
    {
        var slice = ChatViewWindow.Slice(150, ChatViewWindow.DefaultVisibleItems);
        Assert.Equal(150, slice.Total);
        Assert.Equal(60, slice.Visible);
        Assert.Equal(90, slice.Hidden);
        Assert.Equal(90, slice.StartIndex);
    }

    [Fact]
    public void Slice_ZeroOrNegativeLimit_UsesDefault_AndExpandsToTotal()
    {
        Assert.Equal(60, ChatViewWindow.Slice(150, 0).Visible);
        Assert.Equal(60, ChatViewWindow.Slice(150, -10).Visible);
        Assert.Equal(150, ChatViewWindow.Slice(150, 999).Visible);
        Assert.Equal(0, ChatViewWindow.Slice(0, 60).Visible);
        Assert.Equal(5, ChatViewWindow.Slice(5, 60).Visible);
    }

    [Fact]
    public void NextVisibleLimit_AddsStep_ThenStopsAtTotal()
    {
        Assert.Equal(120, ChatViewWindow.NextVisibleLimit(150, 60));
        Assert.Equal(150, ChatViewWindow.NextVisibleLimit(150, 120));
        Assert.Equal(100, ChatViewWindow.NextVisibleLimit(100, 60));
        Assert.Equal(60, ChatViewWindow.NextVisibleLimit(40, 60));
        Assert.Equal(120, ChatViewWindow.NextVisibleLimit(500, 0));
    }

    [Fact]
    public void ShouldCollapseText_RespectsCharacterAndLineThresholds()
    {
        Assert.False(ChatViewWindow.ShouldCollapseText(null));
        Assert.False(ChatViewWindow.ShouldCollapseText(string.Empty));
        Assert.False(ChatViewWindow.ShouldCollapseText(new string('a', ChatViewWindow.CollapsedTextThreshold)));
        Assert.True(ChatViewWindow.ShouldCollapseText(new string('a', ChatViewWindow.CollapsedTextThreshold + 1)));
        string exactlyLines = string.Join("\n", Enumerable.Repeat("x", ChatViewWindow.CollapsedLineThreshold));
        Assert.False(ChatViewWindow.ShouldCollapseText(exactlyLines));
        string tooManyLines = exactlyLines + "\ny";
        Assert.True(ChatViewWindow.ShouldCollapseText(tooManyLines));
    }

    [Fact]
    public void PreviewText_CapsAtPreviewChars_AndOmittedCountMatchesTail()
    {
        string longLine = new string('a', 800) + new string('b', 5000);
        string preview = ChatViewWindow.PreviewText(longLine);
        Assert.Equal(ChatViewWindow.PreviewChars, preview.Length);
        Assert.Equal(new string('a', 800), preview);
        Assert.Equal(longLine.Length - preview.Length, ChatViewWindow.OmittedChars(longLine));
    }

    [Fact]
    public void PreviewText_CapsAtPreviewLines_ForManyShortLines()
    {
        string text = string.Join("\n", Enumerable.Range(1, 30).Select(i => "line" + i));
        string preview = ChatViewWindow.PreviewText(text);
        Assert.Equal(string.Join("\n", Enumerable.Range(1, ChatViewWindow.PreviewLines).Select(i => "line" + i)), preview);
        Assert.Equal(text.Length - preview.Length, ChatViewWindow.OmittedChars(text));
    }

    [Fact]
    public void PreviewText_ShortTextIsReturnedWhole()
    {
        const string shortText = "hello\nworld";
        Assert.Equal(shortText, ChatViewWindow.PreviewText(shortText));
        Assert.Equal(0, ChatViewWindow.OmittedChars(shortText));
    }

    [Fact]
    public void V31_DefaultCollapseRules_ToolBodyAndThinkingCollapsedUntilUserExpands()
    {
        Assert.False(ChatViewWindow.DefaultToolBodyExpanded);
        Assert.False(ChatViewWindow.DefaultThinkingExpanded);
        Assert.False(ChatViewWindow.IsToolBodyVisible(false));
        Assert.True(ChatViewWindow.IsToolBodyVisible(true));
        Assert.False(ChatViewWindow.IsThinkingVisible(false));
        Assert.True(ChatViewWindow.IsThinkingVisible(true));
    }
}
