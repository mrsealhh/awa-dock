using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class TextEditHistoryTests
{
    [Fact]
    public void PushUndoRedo_UpdatesCurrentAndAvailability()
    {
        var history = new TextEditHistory();
        Assert.Equal(string.Empty, history.Current);
        Assert.False(history.CanUndo);
        Assert.False(history.CanRedo);

        Assert.True(history.Push("a"));
        Assert.True(history.Push("ab"));
        Assert.Equal("ab", history.Current);
        Assert.True(history.CanUndo);
        Assert.True(history.Undo(out string undone));
        Assert.Equal("a", undone);
        Assert.Equal("a", history.Current);
        Assert.True(history.CanUndo);
        Assert.True(history.CanRedo);
        Assert.True(history.Undo(out undone));
        Assert.Equal(string.Empty, undone);
        Assert.False(history.CanUndo);
        Assert.False(history.Undo(out undone));
        Assert.Equal(string.Empty, undone);

        Assert.True(history.Redo(out string redone));
        Assert.Equal("a", redone);
        Assert.True(history.Redo(out redone));
        Assert.Equal("ab", redone);
        Assert.False(history.CanRedo);
        Assert.False(history.Redo(out redone));
        Assert.Equal("ab", redone);
    }

    [Fact]
    public void Push_DeduplicatesConsecutiveIdenticalSnapshots_WithoutClearingRedo()
    {
        var history = new TextEditHistory("a");
        Assert.True(history.Push("b"));
        Assert.True(history.Push("c"));
        Assert.True(history.Undo(out _)); // current b, redo c
        Assert.True(history.CanRedo);

        Assert.False(history.Push("b"));
        Assert.Equal("b", history.Current);
        Assert.Equal(1, history.UndoCount);
        Assert.Equal(1, history.RedoCount);
        Assert.True(history.CanRedo);

        Assert.False(history.Push("b"));
        Assert.True(history.Push("d"));
        Assert.False(history.CanRedo);
        Assert.Equal("d", history.Current);
    }

    [Fact]
    public void NewEditAfterUndo_TruncatesRedoBranch()
    {
        var history = new TextEditHistory();
        history.Push("a");
        history.Push("b");
        history.Push("c");
        Assert.True(history.Undo(out _)); // b
        Assert.True(history.Undo(out _)); // a
        Assert.True(history.CanRedo);

        Assert.True(history.Push("branch"));
        Assert.False(history.CanRedo);
        Assert.Equal("branch", history.Current);
        Assert.True(history.Undo(out string text));
        Assert.Equal("a", text);
    }

    [Fact]
    public void Reset_ClearsHistoryAndSetsCurrent()
    {
        var history = new TextEditHistory();
        history.Push("a");
        history.Push("b");
        history.Undo(out _);

        history.Reset("fresh");
        Assert.Equal("fresh", history.Current);
        Assert.False(history.CanUndo);
        Assert.False(history.CanRedo);
        Assert.Equal(0, history.UndoCount);
        Assert.Equal(0, history.RedoCount);
        Assert.Equal(0, history.TotalChars);
        Assert.False(history.Undo(out string text));
        Assert.Equal("fresh", text);
    }

    [Fact]
    public void StepLimit_EvictsOldestSnapshotsAndKeepsRecentSteps()
    {
        var history = new TextEditHistory(maxSteps: 3);
        for (int i = 0; i <= 6; i++) history.Push("v" + i);

        Assert.Equal(3, history.UndoCount);
        Assert.Equal("v6", history.Current);

        Assert.True(history.Undo(out string t1));
        Assert.Equal("v5", t1);
        Assert.True(history.Undo(out string t2));
        Assert.Equal("v4", t2);
        Assert.True(history.Undo(out string t3));
        Assert.Equal("v3", t3);
        Assert.False(history.Undo(out _));

        Assert.True(history.Redo(out _)); // v4
        Assert.True(history.Redo(out _)); // v5
        Assert.True(history.Redo(out _)); // v6
        Assert.False(history.Redo(out _));
    }

    [Fact]
    public void CharBudget_EvictsOldestSnapshotsButKeepsAtLeastOne()
    {
        var history = new TextEditHistory(maxSteps: 100, maxTotalChars: 10);
        history.Push("aaaa"); // undo: "" (0)
        history.Push("bbbb"); // undo: "", "aaaa" (4)
        history.Push("cccc"); // undo: "", "aaaa", "bbbb" (8)
        history.Push("dddd"); // 12 > 10 -> 淘汰最旧的 "" 与 "aaaa"，保留最近 2 步
        Assert.Equal("dddd", history.Current);
        Assert.Equal(2, history.UndoCount);
        Assert.True(history.TotalChars <= 10);

        Assert.True(history.Undo(out string t1));
        Assert.Equal("cccc", t1);
        Assert.True(history.Undo(out string t2));
        Assert.Equal("bbbb", t2);
        Assert.False(history.Undo(out _));

        var tiny = new TextEditHistory(maxSteps: 100, maxTotalChars: 2);
        tiny.Push("abcdef"); // undo snapshot "" (0)
        tiny.Push("ghijkl"); // undo: "", "abcdef" (6 > 2) but keep at least one undo
        Assert.True(tiny.CanUndo);
        Assert.Equal(1, tiny.UndoCount);
        Assert.True(tiny.Undo(out string back));
        Assert.Equal("abcdef", back);
    }

    [Fact]
    public void Defaults_AreTightMemoryBudget_AndTrimTo60Steps()
    {
        Assert.Equal(60, TextEditHistory.DefaultMaxSteps);
        Assert.Equal(2 * 1024 * 1024, TextEditHistory.DefaultMaxTotalChars);
        var history = new TextEditHistory();
        Assert.Equal(60, history.MaxSteps);
        Assert.Equal(2 * 1024 * 1024, history.MaxTotalChars);
        for (int i = 0; i < 80; i++) history.Push("draft-" + i);
        Assert.Equal(60, history.UndoCount);
        Assert.Contains("draft-79", history.Current);
        Assert.True(history.TotalChars < TextEditHistory.DefaultMaxTotalChars);
    }

    [Fact]
    public void DefaultCharBudget_EvictsOldestSnapshots()
    {
        var history = new TextEditHistory();
        string block = new string('x', 1024 * 1024);
        for (int i = 0; i < 5; i++) history.Push(block + i);
        Assert.True(history.TotalChars <= TextEditHistory.DefaultMaxTotalChars);
        Assert.True(history.UndoCount >= 1 && history.UndoCount <= 2);
        Assert.True(history.Undo(out string previous));
        Assert.StartsWith(block, previous);
    }

    [Fact]
    public void UndoRedo_KeepsSnapshotsUnderBudget()
    {
        var history = new TextEditHistory(maxSteps: 2, maxTotalChars: 100);
        history.Push("1");
        history.Push("12");
        history.Push("123");
        Assert.Equal(2, history.UndoCount);

        history.Undo(out _);
        history.Undo(out _);
        Assert.Equal(2, history.RedoCount);
        Assert.True(history.TotalChars <= 100);

        history.Redo(out _);
        Assert.Equal(1, history.UndoCount);
        Assert.Equal(1, history.RedoCount);
    }
}
