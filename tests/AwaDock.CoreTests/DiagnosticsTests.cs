using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class DiagnosticsTests
{
    static DiagnosticEntry E(long id, LogLevel level = LogLevel.Info, string source = "app", string title = "标题", string detail = "", string session = "", string ws = "") =>
        new(id, new DateTimeOffset(2026, 12, 24, 10, 0, (int)(id % 60), TimeSpan.FromHours(8)), level, source, title, detail, session, ws);

    // ---------------------------------------------------------------- ring buffer / helpers

    [Fact]
    public void Append_EvictsOldest_WhenCapacityExceeded()
    {
        IReadOnlyList<DiagnosticEntry> list = Array.Empty<DiagnosticEntry>();
        for (int i = 1; i <= 5; i++)
            list = DiagnosticLog.Append(list, E(i), capacity: 3);

        Assert.Equal(3, list.Count);
        Assert.Equal([3L, 4L, 5L], list.Select(e => e.Id).ToArray());
    }

    [Fact]
    public void Append_DefaultCapacity_KeepsLatest500()
    {
        IReadOnlyList<DiagnosticEntry> list = Array.Empty<DiagnosticEntry>();
        for (int i = 1; i <= 505; i++)
            list = DiagnosticLog.Append(list, E(i));

        Assert.Equal(DiagnosticLog.DefaultCapacity, list.Count);
        Assert.Equal(500, list.Count);
        Assert.Equal(6, list[0].Id);
        Assert.Equal(505, list[^1].Id);
    }

    [Fact]
    public void Append_DoesNotMutateInput_AndHandlesSingleSlotCapacity()
    {
        var original = new List<DiagnosticEntry> { E(1), E(2) };
        var next = DiagnosticLog.Append(original, E(3), capacity: 1);

        Assert.Equal(2, original.Count);
        Assert.Single(next);
        Assert.Equal(3, next[0].Id);

        IReadOnlyList<DiagnosticEntry> empty = DiagnosticLog.Append(null, E(9));
        Assert.Single(empty);

        // 容量至少为 1
        var clamped = DiagnosticLog.Append(original, E(4), capacity: 0);
        Assert.Single(clamped);
        Assert.Equal(4, clamped[0].Id);
    }

    [Fact]
    public void NextId_IsMonotonic_AndSkipsLastIssued()
    {
        Assert.Equal(1, DiagnosticLog.NextId(null));
        Assert.Equal(1, DiagnosticLog.NextId(Array.Empty<DiagnosticEntry>()));
        Assert.Equal(51, DiagnosticLog.NextId([E(1), E(50), E(3)]));
        Assert.Equal(11, DiagnosticLog.NextId([E(1), E(2)], lastIssued: 10));
        Assert.Equal(21, DiagnosticLog.NextId(null, lastIssued: 20));
    }

    [Fact]
    public void Create_NormalizesFieldsAndTrimsLengths()
    {
        var ts = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var e = DiagnosticLog.Create(7, LogLevel.Warn, "  ", "  标题\n换行  ", " 详情\r\n第二行 ", " s1 ", " F:\\ws ", ts);

        Assert.Equal(7, e.Id);
        Assert.Equal(ts, e.Timestamp);
        Assert.Equal(ts, e.TimestampUtc);
        Assert.Equal(LogLevel.Warn, e.Level);
        Assert.Equal("app", e.Source);
        Assert.Equal("标题 换行", e.Title);
        Assert.Equal("标题 换行", e.Message);
        Assert.Equal("详情\n第二行", e.Detail);
        Assert.Equal("s1", e.SessionId);
        Assert.Equal("F:\\ws", e.Workspace);

        var longTitle = new string('x', DiagnosticLog.MaxTitleLength + 20);
        var longDetail = new string('y', DiagnosticLog.MaxDetailLength + 20);
        var clipped = DiagnosticLog.Create(8, LogLevel.Error, "agent", longTitle, longDetail);
        Assert.Equal(DiagnosticLog.MaxTitleLength, clipped.Title.Length);
        Assert.EndsWith("…", clipped.Title);
        Assert.Equal(DiagnosticLog.MaxDetailLength, clipped.Detail.Length);
        Assert.EndsWith("…", clipped.Detail);
    }

    // ---------------------------------------------------------------- filtering / counts

    [Fact]
    public void Filter_ByLevelSourceQuery_ReturnsNewestFirst()
    {
        IReadOnlyList<DiagnosticEntry> list =
        [
            E(1, LogLevel.Info, "toast", "保存成功", "detail alpha", "s1", @"C:\ws"),
            E(2, LogLevel.Warn, "files", "文件保存失败", "permission denied", "s2", @"C:\ws"),
            E(3, LogLevel.Error, "agent", "回合失败：登录", "401 Unauthorized", "demo-auth", @"D:\proj"),
            E(4, LogLevel.Success, "agent", "回合完成", "耗时 1.2 s", "demo-auth", @"D:\proj"),
        ];

        Assert.Equal([4L, 3L, 2L, 1L], DiagnosticLog.Filter(list).Select(e => e.Id).ToArray());
        Assert.Equal([1L, 2L, 3L, 4L], DiagnosticLog.Filter(list, newestFirst: false).Select(e => e.Id).ToArray());

        Assert.Equal([3L], DiagnosticLog.Filter(list, level: LogLevel.Error).Select(e => e.Id).ToArray());
        Assert.Equal([4L, 3L], DiagnosticLog.Filter(list, source: "AGENT").Select(e => e.Id).ToArray());
        Assert.Empty(DiagnosticLog.Filter(list, source: "nope"));
        Assert.Equal(4, DiagnosticLog.Filter(list, source: "all").Count);

        // 关键词覆盖标题 / 详情 / 来源 / 会话 / 工作区，大小写不敏感
        Assert.Equal([3L], DiagnosticLog.Filter(list, query: "unauthorized").Select(e => e.Id).ToArray());
        Assert.Equal([2L], DiagnosticLog.Filter(list, query: "PERMISSION").Select(e => e.Id).ToArray());
        Assert.Equal([4L, 3L], DiagnosticLog.Filter(list, query: "demo-auth").Select(e => e.Id).ToArray());
        Assert.Equal([2L], DiagnosticLog.Filter(list, query: "files").Select(e => e.Id).ToArray());
        Assert.Equal([3L], DiagnosticLog.Filter(list, query: "D:\\proj", level: LogLevel.Error).Select(e => e.Id).ToArray());
        // 级别中文名也可搜索
        Assert.Equal([2L], DiagnosticLog.Filter(list, query: "警告").Select(e => e.Id).ToArray());
        Assert.Empty(DiagnosticLog.Filter(list, query: "missing", level: LogLevel.Info));
        Assert.Empty(DiagnosticLog.Filter(null, query: "x"));
    }

    [Fact]
    public void CountByLevel_CountsEachBucketAndTotal()
    {
        IReadOnlyList<DiagnosticEntry> list =
        [
            E(1, LogLevel.Info), E(2, LogLevel.Info), E(3, LogLevel.Success),
            E(4, LogLevel.Warn), E(5, LogLevel.Error), E(6, LogLevel.Error),
        ];
        var c = DiagnosticLog.CountByLevel(list);
        Assert.Equal(6, c.Total);
        Assert.Equal(2, c.Info);
        Assert.Equal(1, c.Success);
        Assert.Equal(1, c.Warn);
        Assert.Equal(2, c.Error);

        var empty = DiagnosticLog.CountByLevel(null);
        Assert.Equal(new DiagnosticCounts(0, 0, 0, 0, 0), empty);
    }

    [Fact]
    public void LevelHelpers_FormatAndParse()
    {
        Assert.Equal("info", DiagnosticLog.LevelKey(LogLevel.Info));
        Assert.Equal("success", DiagnosticLog.LevelKey(LogLevel.Success));
        Assert.Equal("warn", DiagnosticLog.LevelKey(LogLevel.Warn));
        Assert.Equal("error", DiagnosticLog.LevelKey(LogLevel.Error));

        Assert.Equal("信息", DiagnosticLog.FormatLevel(LogLevel.Info));
        Assert.Equal("成功", DiagnosticLog.FormatLevel(LogLevel.Success));
        Assert.Equal("警告", DiagnosticLog.FormatLevel(LogLevel.Warn));
        Assert.Equal("错误", DiagnosticLog.FormatLevel(LogLevel.Error));

        Assert.True(DiagnosticLog.TryParseLevel("error", out var err));
        Assert.Equal(LogLevel.Error, err);
        Assert.True(DiagnosticLog.TryParseLevel("WARN", out var warn));
        Assert.Equal(LogLevel.Warn, warn);
        Assert.False(DiagnosticLog.TryParseLevel("unknown", out var fallback));
        Assert.Equal(LogLevel.Info, fallback);

        var ts = new DateTimeOffset(2026, 12, 24, 10, 11, 12, TimeSpan.Zero);
        Assert.Equal(8, DiagnosticLog.FormatTime(ts).Length);
        Assert.Equal(19, DiagnosticLog.FormatFullTime(ts).Length);
        Assert.Contains(":", DiagnosticLog.FormatTime(ts));
    }

    // ---------------------------------------------------------------- clip

    [Fact]
    public void Clip_CollapsesWhitespaceAndTruncatesWithEllipsis()
    {
        Assert.Equal(string.Empty, DiagnosticLog.Clip(null));
        Assert.Equal(string.Empty, DiagnosticLog.Clip(""));
        Assert.Equal(string.Empty, DiagnosticLog.Clip("abc", 0));
        Assert.Equal("…", DiagnosticLog.Clip("abc", 1));
        Assert.Equal("hello world", DiagnosticLog.Clip("  hello \r\n\t  world  "));
        Assert.Equal("hello", DiagnosticLog.Clip("hello", 5));

        string clipped = DiagnosticLog.Clip("hello world", 8);
        Assert.Equal("hello w…", clipped);
        Assert.Equal(8, clipped.Length);

        string longText = DiagnosticLog.Clip(new string('a', 200), 120);
        Assert.Equal(120, longText.Length);
        Assert.EndsWith("…", longText);
    }

    // ---------------------------------------------------------------- markdown export

    [Fact]
    public void ExportMarkdown_Empty_ContainsMetadataAndEmptyHint()
    {
        var meta = new DiagnosticExportMeta("1.6.0", "Desktop", "Host", "Windows 11", @"F:\ws", "2026-12-24 12:00:00 +08:00");
        string md = DiagnosticLog.ExportMarkdown(Array.Empty<DiagnosticEntry>(), meta);

        Assert.Contains("# AwaDock 诊断日志", md);
        Assert.Contains("## 元数据", md);
        Assert.Contains("- **应用版本**: `1.6.0`", md);
        Assert.Contains("- **平台**: Desktop", md);
        Assert.Contains("- **宿主**: Host", md);
        Assert.Contains("- **系统**: Windows 11", md);
        Assert.Contains("- **工作区**: `F:\\ws`", md);
        Assert.Contains("- **导出时间**: 2026-12-24 12:00:00 +08:00", md);
        Assert.Contains("日志总数", md);
        Assert.Contains("暂无诊断日志", md);
        Assert.DoesNotContain("## 错误", md);
    }

    [Fact]
    public void ExportMarkdown_GroupsByLevel_NewestFirst_AndEscapesMarkdown()
    {
        IReadOnlyList<DiagnosticEntry> list =
        [
            E(1, LogLevel.Info, "toast", "普通提示"),
            E(2, LogLevel.Error, "files", "保存 *失败* [重要] #1", "第一行\n第二行 `code`", "s1", @"C:\ws"),
            E(3, LogLevel.Error, "agent", "回合失败", "detail"),
            E(4, LogLevel.Warn, "toast", "警告提示"),
            E(5, LogLevel.Success, "agent", "回合完成", ""),
            E(6, LogLevel.Info, "toast", "第二条信息"),
        ];
        var meta = new DiagnosticExportMeta("1.5.0", "Desktop", "Host", "OS", @"C:\ws", "time");
        string md = DiagnosticLog.ExportMarkdown(list, meta);

        // 分组顺序：错误 → 警告 → 成功 → 信息
        int errIdx = md.IndexOf("## 错误（2）", StringComparison.Ordinal);
        int warnIdx = md.IndexOf("## 警告（1）", StringComparison.Ordinal);
        int okIdx = md.IndexOf("## 成功（1）", StringComparison.Ordinal);
        int infoIdx = md.IndexOf("## 信息（2）", StringComparison.Ordinal);
        Assert.True(errIdx >= 0 && warnIdx > errIdx && okIdx > warnIdx && infoIdx > okIdx);

        // 组内最新在前：错误组 #3 在 #2 前，信息组 #6 在 #1 前
        Assert.True(md.IndexOf("### #3", StringComparison.Ordinal) < md.IndexOf("### #2", StringComparison.Ordinal));
        Assert.True(md.IndexOf("### #6", StringComparison.Ordinal) < md.IndexOf("### #1", StringComparison.Ordinal));
        Assert.True(md.IndexOf("### #4", StringComparison.Ordinal) < md.IndexOf("### #5", StringComparison.Ordinal));

        // 行内元数据转义
        Assert.Contains(@"保存 \*失败\* \[重要\] \#1", md);
        Assert.Contains("- 来源: `files`", md);
        Assert.Contains("- 会话: `s1`", md);
        Assert.Contains("- 工作区: `C:\\ws`", md);
        Assert.Contains("- 详情:", md);
        Assert.Contains("> 第一行\n> 第二行 `code`", md);
        Assert.Contains("日志总数", md);
        Assert.Contains("信息 2 / 成功 1 / 警告 1 / 错误 2", md);
        Assert.Contains("回合完成", md);
        Assert.Contains("警告提示", md);
    }

    // ---------------------------------------------------------------- json export

    [Fact]
    public void ExportJson_IsValidVersion1_WithCountsAndEntries()
    {
        IReadOnlyList<DiagnosticEntry> list =
        [
            E(1, LogLevel.Info, "toast", "提示 <tag> & \"quoted\"", "line1\nline2", "s1", @"C:\ws"),
            E(2, LogLevel.Error, "agent", "失败", "详情 \"x\"", "s2", @"D:\ws"),
            E(3, LogLevel.Success, "files", "已保存"),
            E(4, LogLevel.Warn, "notify", "通知已跳过"),
        ];
        var meta = new DiagnosticExportMeta("1.6.0", "Browser", "Headless", "WASM", @"C:\ws", "2026-12-24 12:00:00 +08:00");
        string json = DiagnosticLog.ExportJson(list, meta);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        Assert.Equal("1.6.0", root.GetProperty("appVersion").GetString());
        Assert.Equal("Browser", root.GetProperty("platform").GetString());
        Assert.Equal("Headless", root.GetProperty("hostName").GetString());
        Assert.Equal("WASM", root.GetProperty("osDescription").GetString());
        Assert.Equal(@"C:\ws", root.GetProperty("workspace").GetString());
        Assert.Equal("2026-12-24 12:00:00 +08:00", root.GetProperty("exportedAt").GetString());

        var counts = root.GetProperty("counts");
        Assert.Equal(4, counts.GetProperty("total").GetInt32());
        Assert.Equal(1, counts.GetProperty("info").GetInt32());
        Assert.Equal(1, counts.GetProperty("success").GetInt32());
        Assert.Equal(1, counts.GetProperty("warn").GetInt32());
        Assert.Equal(1, counts.GetProperty("error").GetInt32());

        var entries = root.GetProperty("entries");
        Assert.Equal(4, entries.GetArrayLength());
        // 与 Markdown 一致：最新在前
        var first = entries[0];
        Assert.Equal(4, first.GetProperty("id").GetInt32());
        Assert.Equal("warn", first.GetProperty("level").GetString());
        Assert.Equal("警告", first.GetProperty("levelLabel").GetString());
        Assert.Equal("notify", first.GetProperty("source").GetString());

        var info = entries.EnumerateArray().Single(e => e.GetProperty("id").GetInt32() == 1);
        Assert.Equal("info", info.GetProperty("level").GetString());
        Assert.Equal("提示 <tag> & \"quoted\"", info.GetProperty("title").GetString());
        Assert.Equal("line1\nline2", info.GetProperty("detail").GetString());
        Assert.Equal("s1", info.GetProperty("sessionId").GetString());
        Assert.Equal(@"C:\ws", info.GetProperty("workspace").GetString());
        Assert.True(DateTimeOffset.TryParse(info.GetProperty("timestamp").GetString(), out _));
    }

    [Fact]
    public void ExportJson_EmptyAndNullMeta_IsStillValid()
    {
        using var doc = JsonDocument.Parse(DiagnosticLog.ExportJson(Array.Empty<DiagnosticEntry>()));
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        Assert.Equal(0, root.GetProperty("counts").GetProperty("total").GetInt32());
        Assert.Equal(0, root.GetProperty("entries").GetArrayLength());
        Assert.Equal(string.Empty, root.GetProperty("appVersion").GetString());

        using var doc2 = JsonDocument.Parse(DiagnosticLog.ExportJson(null, null));
        Assert.Equal(0, doc2.RootElement.GetProperty("entries").GetArrayLength());
    }
}
