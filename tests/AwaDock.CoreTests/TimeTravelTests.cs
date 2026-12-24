using System;
using System.Linq;
using System.Text;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class TimeTravelTests
{
    static readonly DateTimeOffset FixedTime = new(2026, 12, 24, 9, 30, 0, TimeSpan.FromHours(8));

    static TimeTravelFileSnapshot Text(string path, string text) => TimeTravelCapture.FromText(path, text);

    static TimeTravelFileSnapshot Bytes(string path, params byte[] bytes) => TimeTravelCapture.FromBytes(path, bytes);

    [Fact]
    public void Policy_Limits_AreStableAndSensible()
    {
        Assert.Equal(300, TimeTravelPolicy.MaxFiles);
        Assert.Equal(256 * 1024, TimeTravelPolicy.MaxFileBytes);
        Assert.Equal(8 * 1024 * 1024, TimeTravelPolicy.MaxTotalBytes);
        Assert.True(TimeTravelPolicy.MaxPreviewLines > 0);
        Assert.True(TimeTravelPolicy.MaxPreviewChars > 0);
        Assert.True(TimeTravelPolicy.MaxSnapshotsPerSession > 0);
    }

    [Fact]
    public void Capture_CreatesMetaWithCountsAndSkippedEntriesExcluded()
    {
        var files = new[]
        {
            Text("a.txt", "hello"),
            Bytes("bin.dat", 0x01, 0x00, 0x02, 0x03),
            TimeTravelCapture.Skipped("huge.bin", 999_999, isBinary: true),
        };
        var snapshot = TimeTravelCapture.CreateSnapshot(
            "snap-1", "s1", @"C:\work", 2, "回合 2", "修复登录", 7, FixedTime, files, skippedCount: 1);

        Assert.Equal("snap-1", snapshot.Meta.SnapshotId);
        Assert.Equal("s1", snapshot.Meta.SessionId);
        Assert.Equal(2, snapshot.Meta.TurnNumber);
        Assert.Equal("回合 2", snapshot.Meta.Label);
        Assert.Equal(7, snapshot.Meta.ItemCount);
        Assert.Equal(2, snapshot.Meta.FileCount);
        Assert.Equal(5 + 4, snapshot.Meta.TotalBytes);
        Assert.Equal(1, snapshot.Meta.SkippedCount);
        Assert.Equal(3, snapshot.Files.Length);
        Assert.StartsWith("回合 2 · ", snapshot.Meta.DisplayLabel);
        Assert.Contains("2 个文件", snapshot.Meta.FileSummary);
        Assert.Contains("跳过 1", snapshot.Meta.FileSummary);

        var binary = snapshot.Files[1];
        Assert.True(binary.IsBinary);
        Assert.False(binary.IsText);
        Assert.Equal(string.Empty, binary.Text);
        Assert.Equal(new byte[] { 0x01, 0x00, 0x02, 0x03 }, binary.ReadBytes());

        var text = snapshot.Files[0];
        Assert.False(text.IsBinary);
        Assert.True(text.IsText);
        Assert.Equal("hello", text.Text);
        Assert.Equal("a.txt", text.RelativePath);
    }

    [Fact]
    public void Capture_NormalizesDisplayPathsAndDefaultLabel()
    {
        var file = TimeTravelCapture.FromText(@"src\Auth\TokenGuard.cs", "class TokenGuard {}");
        Assert.Equal("src/Auth/TokenGuard.cs", file.RelativePath);

        var meta = TimeTravelCapture.CreateMeta("id", "s", "ws", 3, "", "title", 0, FixedTime, new[] { file });
        Assert.Equal("回合 3", meta.TurnLabel);
        Assert.Equal("回合 3 · " + FixedTime.ToLocalTime().ToString("HH:mm"), meta.DisplayLabel);
    }

    [Fact]
    public void Json_RoundTrip_PreservesSnapshotBackupAndIndex()
    {
        var files = new[]
        {
            Text("src/App.cs", "line1\nline2\n"),
            Bytes("assets/logo.bin", 0x89, 0x50, 0x4E, 0x47, 0x00, 0x0D),
            TimeTravelCapture.Skipped("big.dat", 2_000_000, isBinary: true),
        };
        var snapshot = TimeTravelCapture.CreateSnapshot(
            "snap-rt", "session-1", @"C:\repo", 4, "回合 4", "重构", 12, FixedTime, files, skippedCount: 1);

        string json = TimeTravelJson.SerializeSnapshot(snapshot);
        Assert.Contains("\"snapshotId\":\"snap-rt\"", json);
        Assert.DoesNotContain("\"displayLabel\"", json);

        var restored = TimeTravelJson.DeserializeSnapshot(json);
        Assert.NotNull(restored);
        Assert.Equal(snapshot.Meta, restored!.Meta);
        Assert.Equal(3, restored.Files.Length);
        Assert.Equal("line1\nline2\n", restored.Files[0].Text);
        Assert.True(restored.Files[0].SameContent(snapshot.Files[0]));
        Assert.True(restored.Files[1].IsBinary);
        Assert.Equal(snapshot.Files[1].ReadBytes(), restored.Files[1].ReadBytes());
        Assert.False(restored.Files[2].Captured);
        Assert.Equal(2_000_000, restored.Files[2].SizeBytes);

        var backup = new TimeTravelBackup
        {
            BackupId = "bk-1",
            SnapshotId = "snap-rt",
            SessionId = "session-1",
            Workspace = @"C:\repo",
            CreatedAt = FixedTime,
            Reason = "恢复前备份",
            Files = new[] { files[0], files[1] },
        };
        var backupJson = TimeTravelJson.SerializeBackup(backup);
        var restoredBackup = TimeTravelJson.DeserializeBackup(backupJson);
        Assert.NotNull(restoredBackup);
        Assert.Equal("bk-1", restoredBackup!.BackupId);
        Assert.Equal(2, restoredBackup.Files.Length);
        Assert.Equal("恢复前备份", restoredBackup.Reason);

        var index = new TimeTravelIndex { Snapshots = new[] { snapshot.Meta } };
        var restoredIndex = TimeTravelJson.DeserializeIndex(TimeTravelJson.SerializeIndex(index));
        Assert.NotNull(restoredIndex);
        Assert.Single(restoredIndex!.Snapshots);
        Assert.Equal("snap-rt", restoredIndex.Snapshots[0].SnapshotId);

        Assert.Null(TimeTravelJson.DeserializeSnapshot("{ not json"));
        Assert.Null(TimeTravelJson.DeserializeSnapshot(""));
        Assert.Null(TimeTravelJson.DeserializeBackup("[]"));
        Assert.Null(TimeTravelJson.DeserializeIndex(null));
    }

    [Fact]
    public void Diff_DetectsAddedModifiedDeletedAndUnchanged_WithLineCountsAndPreview()
    {
        var snapshot = TimeTravelCapture.CreateSnapshot(
            "snap-1", "s1", "ws", 1, "回合 1", "t", 3, FixedTime,
            new[]
            {
                Text("src/a.txt", "a\nb\nc"),
                Text("old.txt", "x\ny"),
                Text("same.txt", "same\n"),
                Bytes("img.bin", 0x00, 0x01, 0x02),
            });

        var current = new[]
        {
            Text("src/a.txt", "a\nB\nc\nd"),
            Text("same.txt", "same\n"),
            Bytes("img.bin", 0x00, 0x01, 0x02, 0x03),
            Text("new.txt", "new\nline\n"),
        };

        var diff = TimeTravelDiffCalculator.Compute(snapshot, current);

        Assert.Equal("snap-1", diff.SnapshotId);
        Assert.Equal(1, diff.AddedCount);
        Assert.Equal(2, diff.ModifiedCount);
        Assert.Equal(1, diff.DeletedCount);
        Assert.Equal(1, diff.UnchangedCount);
        Assert.Equal(4, diff.ChangedCount);
        Assert.True(diff.HasChanges);

        var added = diff.Files.Single(f => f.RelativePath == "new.txt");
        Assert.Equal(TimeTravelChangeKind.Added, added.Kind);
        Assert.Equal(0, added.SnapshotSize);
        Assert.Equal(9, added.CurrentSize);
        Assert.Equal(2, added.AddedLines);
        Assert.Equal(0, added.RemovedLines);
        Assert.Contains("+new", added.Preview);
        Assert.Contains("+line", added.Preview);

        var deleted = diff.Files.Single(f => f.RelativePath == "old.txt");
        Assert.Equal(TimeTravelChangeKind.Deleted, deleted.Kind);
        Assert.Equal(2, deleted.RemovedLines);
        Assert.Equal(0, deleted.AddedLines);
        Assert.Contains("-x", deleted.Preview);
        Assert.Contains("-y", deleted.Preview);

        var modified = diff.Files.Single(f => f.RelativePath == "src/a.txt");
        Assert.Equal(TimeTravelChangeKind.Modified, modified.Kind);
        Assert.Equal(2, modified.AddedLines);
        Assert.Equal(1, modified.RemovedLines);
        Assert.Contains("-b", modified.Preview);
        Assert.Contains("+B", modified.Preview);
        Assert.Contains("+d", modified.Preview);
        Assert.False(modified.IsBinary);

        var binary = diff.Files.Single(f => f.RelativePath == "img.bin");
        Assert.Equal(TimeTravelChangeKind.Modified, binary.Kind);
        Assert.True(binary.IsBinary);
        Assert.Equal(0, binary.AddedLines);
        Assert.Equal(0, binary.RemovedLines);
        Assert.Contains("二进制文件", binary.Preview);

        var unchanged = diff.Files.Single(f => f.RelativePath == "same.txt");
        Assert.Equal(TimeTravelChangeKind.Unchanged, unchanged.Kind);
        Assert.Equal(string.Empty, unchanged.Preview);
        Assert.Equal(0, unchanged.AddedLines);

        // 汇总：new +2，a.txt +2/-1，old.txt -2
        Assert.Equal(4, diff.AddedLines);
        Assert.Equal(3, diff.RemovedLines);
        Assert.False(diff.Truncated);
    }

    [Fact]
    public void Diff_EmptyToTextAndTextToEmpty()
    {
        var snapshot = TimeTravelCapture.CreateSnapshot("s", "s1", "ws", 1, "", "", 0, FixedTime, new[] { Text("only.txt", "one\ntwo\n") });
        var deleted = TimeTravelDiffCalculator.Compute(snapshot, Array.Empty<TimeTravelFileSnapshot>());
        var del = Assert.Single(deleted.Files);
        Assert.Equal(TimeTravelChangeKind.Deleted, del.Kind);
        Assert.Equal(2, del.RemovedLines);
        Assert.Equal(0, del.AddedLines);

        var emptySnap = TimeTravelCapture.CreateSnapshot("s0", "s1", "ws", 0, "", "", 0, FixedTime, Array.Empty<TimeTravelFileSnapshot>());
        var added = TimeTravelDiffCalculator.Compute(emptySnap, new[] { Text("only.txt", "one\ntwo\n") });
        var add = Assert.Single(added.Files);
        Assert.Equal(TimeTravelChangeKind.Added, add.Kind);
        Assert.Equal(2, add.AddedLines);
        Assert.Equal(0, add.RemovedLines);
    }

    [Fact]
    public void Diff_PreviewIsClippedForLargeChanges()
    {
        var oldLines = Enumerable.Range(0, 200).Select(i => "old-" + i).ToArray();
        var newLines = Enumerable.Range(0, 200).Select(i => "new-" + i).ToArray();
        var snapshot = TimeTravelCapture.CreateSnapshot(
            "snap-big", "s1", "ws", 1, "", "", 0, FixedTime,
            new[] { Text("big.txt", string.Join("\n", oldLines)) });
        var current = new[] { Text("big.txt", string.Join("\n", newLines)) };

        var diff = TimeTravelDiffCalculator.Compute(snapshot, current);
        var file = Assert.Single(diff.Files);
        Assert.Equal(TimeTravelChangeKind.Modified, file.Kind);
        Assert.Equal(200, file.AddedLines);
        Assert.Equal(200, file.RemovedLines);
        Assert.True(file.PreviewClipped);
        Assert.True(diff.Truncated);
        Assert.Contains("预览已截断", file.Preview);
        Assert.True(file.Preview.Length <= TimeTravelPolicy.MaxPreviewChars + 32);
        var previewLineCount = file.Preview.Split('\n').Length;
        Assert.True(previewLineCount <= TimeTravelPolicy.MaxPreviewLines + 1, "preview lines should be clipped: " + previewLineCount);
        Assert.DoesNotContain("old-199", file.Preview);
    }

    [Fact]
    public void Diff_DoesNotTouchSkippedFilesOnEitherSide()
    {
        var snapshot = TimeTravelCapture.CreateSnapshot(
            "snap", "s1", "ws", 1, "", "", 0, FixedTime,
            new[]
            {
                Text("a.txt", "same"),
                TimeTravelCapture.Skipped("huge.bin", 900_000, isBinary: true),
                Text("grown.txt", "old"),
            });
        var current = new[]
        {
            Text("a.txt", "same"),
            TimeTravelCapture.Skipped("jumped.txt", 500_000),
            TimeTravelCapture.Skipped("grown.txt", 400_000),
            Text("fresh.txt", "fresh"),
        };

        var diff = TimeTravelDiffCalculator.Compute(snapshot, current);
        // a.txt 未变；fresh.txt 新增；huge.bin / jumped.txt / grown.txt 因任一侧未采集而完全跳过。
        Assert.Equal(1, diff.AddedCount);
        Assert.Equal(1, diff.UnchangedCount);
        Assert.Equal(0, diff.ModifiedCount);
        Assert.Equal(0, diff.DeletedCount);
        Assert.Equal(2, diff.Files.Length);
        Assert.DoesNotContain(diff.Files, f => f.RelativePath is "huge.bin" or "jumped.txt" or "grown.txt");
        Assert.Contains(diff.Files, f => f.RelativePath == "fresh.txt" && f.Kind == TimeTravelChangeKind.Added);
    }

    [Fact]
    public void Diff_LineEndingOnlyChange_HasZeroLineDiffWithNote()
    {
        var snapshot = TimeTravelCapture.CreateSnapshot(
            "s", "s1", "ws", 1, "", "", 0, FixedTime,
            new[] { Text("eol.txt", "a\nb\n") });
        var current = new[] { Text("eol.txt", "a\r\nb\r\n") };
        var diff = TimeTravelDiffCalculator.Compute(snapshot, current);
        var file = Assert.Single(diff.Files);
        Assert.Equal(TimeTravelChangeKind.Modified, file.Kind);
        Assert.Equal(0, file.AddedLines);
        Assert.Equal(0, file.RemovedLines);
        Assert.Contains("逐行文本一致", file.Preview);
    }

    [Fact]
    public void Rules_PlanConversationRestore_TruncateNoopInvalid()
    {
        var truncate = TimeTravelRules.PlanConversationRestore(currentItemCount: 10, snapshotItemCount: 6);
        Assert.Equal(ConversationRestoreKind.Truncate, truncate.Kind);
        Assert.Equal(6, truncate.KeepCount);
        Assert.Equal(4, truncate.RemovedCount);
        Assert.Contains("6", truncate.Message);
        Assert.Contains("4", truncate.Message);

        var noop = TimeTravelRules.PlanConversationRestore(6, 6);
        Assert.Equal(ConversationRestoreKind.Noop, noop.Kind);
        Assert.Equal(6, noop.KeepCount);
        Assert.Equal(0, noop.RemovedCount);

        var invalid = TimeTravelRules.PlanConversationRestore(3, 6);
        Assert.Equal(ConversationRestoreKind.Invalid, invalid.Kind);
        Assert.Equal(0, invalid.KeepCount);
        Assert.Contains("无法恢复对话", invalid.Message);

        Assert.Equal(ConversationRestoreKind.Invalid, TimeTravelRules.PlanConversationRestore(-1, 2).Kind);
        Assert.Equal(ConversationRestoreKind.Invalid, TimeTravelRules.PlanConversationRestore(2, -1).Kind);
        Assert.Equal(ConversationRestoreKind.Noop, TimeTravelRules.PlanConversationRestore(0, 0).Kind);
    }

    [Fact]
    public void Rules_RestoreModes_TargetCodeConversationOrBoth()
    {
        Assert.True(TimeTravelRules.RestoresCode(TimeTravelRestoreMode.Code));
        Assert.False(TimeTravelRules.RestoresConversation(TimeTravelRestoreMode.Code));
        Assert.False(TimeTravelRules.RestoresCode(TimeTravelRestoreMode.Conversation));
        Assert.True(TimeTravelRules.RestoresConversation(TimeTravelRestoreMode.Conversation));
        Assert.True(TimeTravelRules.RestoresCode(TimeTravelRestoreMode.Both));
        Assert.True(TimeTravelRules.RestoresConversation(TimeTravelRestoreMode.Both));

        Assert.Equal("恢复代码", TimeTravelRules.ModeLabel(TimeTravelRestoreMode.Code));
        Assert.Equal("恢复对话", TimeTravelRules.ModeLabel(TimeTravelRestoreMode.Conversation));
        Assert.Equal("全部恢复", TimeTravelRules.ModeLabel(TimeTravelRestoreMode.Both));
        Assert.Contains("运行", TimeTravelRules.RunningSessionMessage);
        Assert.NotEqual(TimeTravelRules.RunningSessionMessage, TimeTravelRules.ModeLabel(TimeTravelRestoreMode.Code));
    }

    [Fact]
    public void RestoreResult_Factories_SetOkAndFields()
    {
        var fail = TimeTravelRestoreResult.Fail("备份失败");
        Assert.False(fail.Ok);
        Assert.Equal("备份失败", fail.Message);
        Assert.Empty(fail.DeletedFiles);
        Assert.Equal(0, fail.FilesWritten);

        var ok = TimeTravelRestoreResult.Succeeded(2, 1, new[] { "new.txt" }, "bk-1", @"C:\backup\bk-1.json", "done");
        Assert.True(ok.Ok);
        Assert.Equal(2, ok.FilesWritten);
        Assert.Equal(1, ok.FilesDeleted);
        Assert.Equal("new.txt", Assert.Single(ok.DeletedFiles));
        Assert.Equal("bk-1", ok.BackupId);
        Assert.Contains("bk-1", ok.BackupPath);
    }
}
