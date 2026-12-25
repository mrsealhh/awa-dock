using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class SupportBundleTests
{
    static readonly DateTimeOffset FixedTime = new(2026, 12, 24, 12, 0, 0, TimeSpan.FromHours(8));

    static DiagnosticEntry E(
        long id,
        LogLevel level = LogLevel.Info,
        string source = "app",
        string title = "标题",
        string detail = "",
        string session = "",
        string ws = "")
    {
        var ts = new DateTimeOffset(2026, 12, 24, 10, 0, (int)(id % 60), TimeSpan.FromHours(8));
        return new DiagnosticEntry(id, ts, level, source, title, detail, session, ws);
    }

    static SupportBundleInput SampleInput(IReadOnlyList<DiagnosticEntry>? entries = null) => new(
        AppVersion: "1.9.0",
        Platform: "Desktop",
        HostName: "TestHost",
        OsDescription: "Windows 11",
        Workspace: @"F:\ws\demo",
        Entries: entries,
        Summary:
        [
            new("sessions.total", "3"),
            new("sessions.archived", "1"),
            new("extensions.mcp", "2"),
        ],
        Language: "zh-CN",
        OsArchitecture: "X64",
        ProcessArchitecture: "Arm64");

    static SupportBundleOptions Opts(
        int maxEntries = SupportBundle.DefaultMaxEntries,
        int maxTotalChars = SupportBundle.DefaultMaxTotalChars,
        int maxPerEntryDetail = SupportBundle.DefaultMaxPerEntryDetail,
        int maxTitleLength = SupportBundle.DefaultMaxTitleLength,
        int maxRecentProblems = SupportBundle.DefaultMaxRecentProblems) =>
        new(FixedTime, maxEntries, maxTotalChars, maxPerEntryDetail, maxTitleLength, maxRecentProblems);

    // ---------------------------------------------------------------- markdown

    [Fact]
    public void BuildMarkdown_WithEntries_ContainsMetadataSummaryCountsProblemsAndEntries()
    {
        IReadOnlyList<DiagnosticEntry> entries =
        [
            E(1, LogLevel.Info, "toast", "普通提示", "info detail", "s1", @"F:\ws\demo"),
            E(2, LogLevel.Success, "files", "文件已保存", "README.md"),
            E(3, LogLevel.Warn, "notify", "通知已跳过", "系统通知已关闭"),
            E(4, LogLevel.Error, "agent", "回合失败：登录", "401 Unauthorized\n第二行"),
        ];

        string md = SupportBundle.BuildMarkdown(SampleInput(entries), Opts());

        Assert.Contains("# AwaDock 诊断包", md);
        Assert.Contains("已自动脱敏", md);
        Assert.Contains("## 元数据", md);
        Assert.Contains("- **诊断包版本**: `1`", md);
        Assert.Contains("2026-12-24 12:00:00 +08:00", md);
        Assert.Contains("2026-12-24T12:00:00.0000000+08:00", md);
        Assert.Contains("- **应用版本**: `1.9.0`", md);
        Assert.Contains("- **平台**: Desktop", md);
        Assert.Contains("- **宿主**: TestHost", md);
        Assert.Contains("- **系统**: Windows 11", md);
        Assert.Contains("- **系统架构**: X64", md);
        Assert.Contains("- **进程架构**: Arm64", md);
        Assert.Contains("- **语言**: zh-CN", md);
        Assert.Contains(@"- **工作区**: `F:\ws\demo`", md);

        Assert.Contains("## 摘要", md);
        Assert.Contains("- **sessions.total**: 3", md);
        Assert.Contains("- **sessions.archived**: 1", md);
        Assert.Contains("- **extensions.mcp**: 2", md);

        Assert.Contains("## 诊断统计", md);
        Assert.Contains("日志总数", md);
        Assert.Contains("信息 1 / 成功 1 / 警告 1 / 错误 1", md);

        int problemsIdx = md.IndexOf("## 最近问题", StringComparison.Ordinal);
        int logsIdx = md.IndexOf("## 最近日志", StringComparison.Ordinal);
        Assert.True(problemsIdx > 0 && logsIdx > problemsIdx);
        string problems = md[problemsIdx..logsIdx];
        Assert.Contains("回合失败：登录", problems);
        Assert.Contains("通知已跳过", problems);
        Assert.DoesNotContain("普通提示", problems);
        Assert.DoesNotContain("文件已保存", problems);
        Assert.Contains("[错误]", problems);
        Assert.Contains("[警告]", problems);

        string logs = md[logsIdx..];
        Assert.Contains("### #4 · [错误] 回合失败：登录", logs);
        Assert.Contains("- 时间: 2026-12-24 10:00:04", logs);
        Assert.Contains("- 级别: 错误", logs);
        Assert.Contains("- 来源: `agent`", logs);
        Assert.Contains("- 会话: `s1`", logs);
        Assert.Contains("- 工作区: `F:\\ws\\demo`", logs);
        Assert.Contains("```text\n401 Unauthorized\n第二行\n```", logs);
        Assert.Contains("普通提示", logs);
        Assert.Contains("文件已保存", logs);
        // 最新在前
        Assert.True(logs.IndexOf("### #4", StringComparison.Ordinal) < logs.IndexOf("### #3", StringComparison.Ordinal));
        Assert.True(logs.IndexOf("### #3", StringComparison.Ordinal) < logs.IndexOf("### #2", StringComparison.Ordinal));
        Assert.True(logs.IndexOf("### #2", StringComparison.Ordinal) < logs.IndexOf("### #1", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildMarkdown_EscapesInlineMarkdown_AndUsesLongerCodeFenceForBackticks()
    {
        string detail = "```\ncode line\n```\n```` four";
        var entries = new[]
        {
            E(1, LogLevel.Error, "agent", "保存 *失败* [重要] #1 <tag>", detail),
        };

        string md = SupportBundle.BuildMarkdown(SampleInput(entries), Opts());

        Assert.Contains(@"保存 \*失败\* \[重要\] \#1 \<tag\>", md);
        // detail 内最长反引号连续 4 个，围栏需至少 5 个
        Assert.Contains("`````text\n", md);
        Assert.Contains("\n`````\n", md);
        Assert.Contains("```` four", md);
    }

    [Fact]
    public void BuildMarkdown_EmptyEntries_ShowsEmptyHintsAndStillValid()
    {
        string md = SupportBundle.BuildMarkdown(SampleInput(Array.Empty<DiagnosticEntry>()), Opts());

        Assert.Contains("## 最近问题", md);
        Assert.Contains("暂无错误或警告日志", md);
        Assert.Contains("## 最近日志", md);
        Assert.Contains("暂无诊断日志", md);
        Assert.Contains("日志总数", md);

        string nullInput = SupportBundle.BuildMarkdown(null, Opts());
        Assert.Contains("# AwaDock 诊断包", nullInput);
        Assert.Contains("暂无诊断日志", nullInput);
    }

    // ---------------------------------------------------------------- json

    [Fact]
    public void BuildJson_IsValidVersion1_WithMetadataSummaryCountsProblemsAndEntries()
    {
        IReadOnlyList<DiagnosticEntry> entries =
        [
            E(1, LogLevel.Info, "toast", "普通提示", "line1\nline2", "s1", @"F:\ws\demo"),
            E(2, LogLevel.Success, "files", "文件已保存"),
            E(3, LogLevel.Warn, "notify", "通知已跳过"),
            E(4, LogLevel.Error, "agent", "回合失败：登录", "详情 \"x\""),
        ];

        string json = SupportBundle.BuildJson(SampleInput(entries), Opts());
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal(1, root.GetProperty("version").GetInt32());
        Assert.Equal("2026-12-24T12:00:00.0000000+08:00", root.GetProperty("generatedAt").GetString());

        var app = root.GetProperty("app");
        Assert.Equal("1.9.0", app.GetProperty("version").GetString());
        Assert.Equal("Desktop", app.GetProperty("platform").GetString());
        Assert.Equal("TestHost", app.GetProperty("hostName").GetString());
        Assert.Equal("Windows 11", app.GetProperty("osDescription").GetString());
        Assert.Equal("X64", app.GetProperty("osArchitecture").GetString());
        Assert.Equal("Arm64", app.GetProperty("processArchitecture").GetString());
        Assert.Equal(@"F:\ws\demo", app.GetProperty("workspace").GetString());
        Assert.Equal("zh-CN", app.GetProperty("language").GetString());

        var summary = root.GetProperty("summary");
        Assert.Equal("3", summary.GetProperty("sessions.total").GetString());
        Assert.Equal("1", summary.GetProperty("sessions.archived").GetString());
        Assert.Equal("2", summary.GetProperty("extensions.mcp").GetString());

        var counts = root.GetProperty("counts");
        Assert.Equal(4, counts.GetProperty("total").GetInt32());
        Assert.Equal(1, counts.GetProperty("info").GetInt32());
        Assert.Equal(1, counts.GetProperty("success").GetInt32());
        Assert.Equal(1, counts.GetProperty("warn").GetInt32());
        Assert.Equal(1, counts.GetProperty("error").GetInt32());
        Assert.Equal(4, counts.GetProperty("included").GetInt32());
        Assert.Equal(0, counts.GetProperty("omitted").GetInt32());

        var truncated = root.GetProperty("truncated");
        Assert.False(truncated.GetProperty("entries").GetBoolean());
        Assert.False(truncated.GetProperty("totalChars").GetBoolean());
        Assert.Equal(SupportBundle.DefaultMaxEntries, truncated.GetProperty("maxEntries").GetInt32());
        Assert.Equal(SupportBundle.DefaultMaxTotalChars, truncated.GetProperty("maxTotalChars").GetInt32());
        Assert.Equal(SupportBundle.DefaultMaxPerEntryDetail, truncated.GetProperty("maxPerEntryDetail").GetInt32());

        var problems = root.GetProperty("problems");
        Assert.Equal(2, problems.GetArrayLength());
        Assert.Equal(4, problems[0].GetProperty("id").GetInt32());
        Assert.Equal(3, problems[1].GetProperty("id").GetInt32());

        var arr = root.GetProperty("entries");
        Assert.Equal(4, arr.GetArrayLength());
        Assert.Equal(4, arr[0].GetProperty("id").GetInt32());
        Assert.Equal("error", arr[0].GetProperty("level").GetString());
        Assert.Equal("错误", arr[0].GetProperty("levelLabel").GetString());
        Assert.Equal("agent", arr[0].GetProperty("source").GetString());
        Assert.Equal("回合失败：登录", arr[0].GetProperty("title").GetString());
        Assert.False(arr[0].GetProperty("detailTruncated").GetBoolean());

        var info = arr.EnumerateArray().Single(e => e.GetProperty("id").GetInt32() == 1);
        Assert.Equal("line1\nline2", info.GetProperty("detail").GetString());
        Assert.Equal("s1", info.GetProperty("sessionId").GetString());
        Assert.Equal(@"F:\ws\demo", info.GetProperty("workspace").GetString());
        Assert.True(DateTimeOffset.TryParse(info.GetProperty("timestamp").GetString(), out _));
    }

    [Fact]
    public void BuildJson_EmptyAndNullInput_IsValid()
    {
        using var doc = JsonDocument.Parse(SupportBundle.BuildJson(SampleInput(Array.Empty<DiagnosticEntry>()), Opts()));
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        Assert.Equal(0, root.GetProperty("counts").GetProperty("total").GetInt32());
        Assert.Equal(0, root.GetProperty("entries").GetArrayLength());
        Assert.Equal(0, root.GetProperty("problems").GetArrayLength());

        using var doc2 = JsonDocument.Parse(SupportBundle.BuildJson(null, Opts()));
        var root2 = doc2.RootElement;
        Assert.Equal(0, root2.GetProperty("entries").GetArrayLength());
        Assert.Equal(string.Empty, root2.GetProperty("app").GetProperty("version").GetString());
    }

    [Fact]
    public void BuildJson_ProperlyEscapesSpecialCharacters_AndPreservesNewlinesInDetail()
    {
        var entries = new[]
        {
            E(1, LogLevel.Info, "src", "he said \"hi\"\nline2 <tag> & \\", "row1\nrow2 \"quoted\" \\ end"),
        };

        string json = SupportBundle.BuildJson(SampleInput(entries), Opts());
        using var doc = JsonDocument.Parse(json);
        var first = doc.RootElement.GetProperty("entries")[0];
        Assert.Equal("he said \"hi\" line2 <tag> & \\", first.GetProperty("title").GetString());
        Assert.Equal("row1\nrow2 \"quoted\" \\ end", first.GetProperty("detail").GetString());
    }

    // ---------------------------------------------------------------- redaction

    static string FakeBearer() => "Bearer " + "fakeBearerToken" + "123456";
    static string FakeSk() => "sk-" + "fakeSecretValue" + "1234567890";
    static string FakeGhp() => "ghp_" + "fakeGitHubToken" + "1234567890";
    static string FakePem() => "-----BEGIN " + "PRIVATE KEY-----\n" + "FAKEPRIVATEKEYDATA" + "123\n-----END " + "PRIVATE KEY-----";

    [Fact]
    public void RedactForBundle_RemovesCommonSecretsAndHomeUserName()
    {
        string raw = "Authorization: " + FakeBearer() + "\n" +
                     "token=" + FakeSk() + "\n" +
                     FakeGhp() + "\n" +
                     "password=fakePassword789 api_key=fakeApiKey789\n" +
                     @"path C:\Users\alice\project /home/bob/app /Users/carol/x" + "\n" +
                     FakePem();

        string redacted = SupportBundle.RedactForBundle(raw);

        Assert.DoesNotContain("fakeBearerToken123456", redacted);
        Assert.DoesNotContain("fakeSecretValue1234567890", redacted);
        Assert.DoesNotContain("fakeGitHubToken1234567890", redacted);
        Assert.DoesNotContain("fakePassword789", redacted);
        Assert.DoesNotContain("fakeApiKey789", redacted);
        Assert.DoesNotContain("FAKEPRIVATEKEYDATA123", redacted);
        Assert.DoesNotContain("alice", redacted);
        Assert.DoesNotContain("bob", redacted);
        Assert.DoesNotContain("carol", redacted);
        Assert.Contains("***", redacted);
        Assert.Contains(@"C:\Users\<user>\project", redacted);
        Assert.Contains("/home/<user>/app", redacted);
        Assert.Contains("/Users/<user>/x", redacted);
        Assert.Contains("[已脱敏私钥]", redacted);
    }

    [Fact]
    public void Builders_RedactSecretsInTitleDetailSummaryAndWorkspace_ForMarkdownAndJson()
    {
        const string secret = "fakeSummarySecret098765";
        var entries = new[]
        {
            new DiagnosticEntry(1, FixedTime, LogLevel.Error, "agent",
                "Authorization: " + FakeBearer() + " " + FakeSk(),
                "password=fakePassword789\napi_key=fakeApiKey789\ntoken: " + secret + "\n" + FakeGhp() + "\nBearer fakeBearerToken999999\nC:\\Users\\alice\\project\n" + FakePem()),
        };
        var input = new SupportBundleInput(
            AppVersion: "1.9.0",
            Platform: "Desktop",
            HostName: "Host",
            OsDescription: "OS",
            Workspace: @"C:\Users\alice\workspace",
            Entries: entries,
            Summary:
            [
                new("api_key", secret),
                new("note", "see token=" + FakeSk()),
            ],
            Language: "zh-CN");

        string md = SupportBundle.BuildMarkdown(input, Opts());
        string json = SupportBundle.BuildJson(input, Opts());

        foreach (string output in new[] { md, json })
        {
            Assert.DoesNotContain(secret, output);
            Assert.DoesNotContain("fakeBearerToken", output);
            Assert.DoesNotContain("fakeSecretValue", output);
            Assert.DoesNotContain("fakePassword789", output);
            Assert.DoesNotContain("fakeApiKey789", output);
            Assert.DoesNotContain("fakeGitHubToken", output);
            Assert.DoesNotContain("FAKEPRIVATEKEYDATA123", output);
            Assert.DoesNotContain("alice", output);
            Assert.Contains("***", output);
            Assert.Contains("[已脱敏私钥]", output);
            Assert.Contains("<user>", output);
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("***", root.GetProperty("summary").GetProperty("api_key").GetString());
        Assert.DoesNotContain("fakeSecretValue", root.GetProperty("summary").GetProperty("note").GetString());
        Assert.Equal(@"C:\Users\<user>\workspace", root.GetProperty("app").GetProperty("workspace").GetString());
        var entry = root.GetProperty("entries")[0];
        Assert.DoesNotContain("fakePassword789", entry.GetProperty("detail").GetString());
        Assert.DoesNotContain("alice", entry.GetProperty("detail").GetString());
        Assert.Contains("<user>", entry.GetProperty("detail").GetString());
        Assert.Contains("[已脱敏私钥]", entry.GetProperty("detail").GetString());
    }

    [Fact]
    public void Builders_KeepEntryRedactedByDiagnosticLogCreate_AndApplyExtraPass()
    {
        var created = DiagnosticLog.Create(1, LogLevel.Error, "agent",
            "失败 token=fakeTitleToken123456", "Authorization: " + FakeBearer() + " password=fakePassword789",
            timestamp: FixedTime);
        var entries = new[] { created };

        string md = SupportBundle.BuildMarkdown(SampleInput(entries), Opts());
        string json = SupportBundle.BuildJson(SampleInput(entries), Opts());

        foreach (string output in new[] { md, json })
        {
            Assert.DoesNotContain("fakeTitleToken123456", output);
            Assert.DoesNotContain("fakeBearerToken", output);
            Assert.DoesNotContain("fakePassword789", output);
            Assert.Contains("***", output);
            Assert.Contains("失败", output);
        }
    }

    // ---------------------------------------------------------------- limits

    [Fact]
    public void Builders_MaxEntriesCap_KeepsNewestAndReportsOmission()
    {
        var entries = Enumerable.Range(1, 10)
            .Select(i => E(i, i % 2 == 0 ? LogLevel.Error : LogLevel.Info, "app", "条目" + i))
            .ToArray();

        string md = SupportBundle.BuildMarkdown(SampleInput(entries), Opts(maxEntries: 3));
        using var mdDoc = JsonDocument.Parse(SupportBundle.BuildJson(SampleInput(entries), Opts(maxEntries: 3)));
        var root = mdDoc.RootElement;

        Assert.Contains("### #10", md);
        Assert.Contains("### #9", md);
        Assert.Contains("### #8", md);
        Assert.DoesNotContain("### #7", md);
        Assert.DoesNotContain("### #1 ·", md);
        Assert.Contains("**日志总数**: 10", md);
        Assert.Contains("省略较早的 7 条", md);

        var counts = root.GetProperty("counts");
        Assert.Equal(10, counts.GetProperty("total").GetInt32());
        Assert.Equal(3, counts.GetProperty("included").GetInt32());
        Assert.Equal(7, counts.GetProperty("omitted").GetInt32());
        Assert.True(root.GetProperty("truncated").GetProperty("entries").GetBoolean());
        Assert.Equal([10, 9, 8], root.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("id").GetInt32()).ToArray());
    }

    [Fact]
    public void Builders_ClipLongTitleAndDetail_AndMarkDetailTruncated()
    {
        var entries = new[]
        {
            E(1, LogLevel.Error, "agent", new string('T', 300), new string('x', 5000)),
        };

        string md = SupportBundle.BuildMarkdown(SampleInput(entries), Opts(maxPerEntryDetail: 100, maxTitleLength: 40));
        string json = SupportBundle.BuildJson(SampleInput(entries), Opts(maxPerEntryDetail: 100, maxTitleLength: 40));
        using var doc = JsonDocument.Parse(json);
        var e = doc.RootElement.GetProperty("entries")[0];

        string title = e.GetProperty("title").GetString()!;
        string detail = e.GetProperty("detail").GetString()!;
        Assert.Equal(40, title.Length);
        Assert.EndsWith("…", title);
        Assert.Equal(100, detail.Length);
        Assert.EndsWith("…", detail);
        Assert.True(e.GetProperty("detailTruncated").GetBoolean());
        Assert.DoesNotContain(new string('x', 200), md);
        Assert.Contains("详情（已截断）", md);
    }

    [Fact]
    public void Builders_MaxTotalChars_TruncatesAndKeepsJsonValid()
    {
        var entries = Enumerable.Range(1, 40)
            .Select(i => E(i, LogLevel.Error, "agent", "条目" + i, new string('d', 800)))
            .ToArray();
        var opts = Opts(maxTotalChars: 2500);

        string md = SupportBundle.BuildMarkdown(SampleInput(entries), opts);
        string json = SupportBundle.BuildJson(SampleInput(entries), opts);

        Assert.True(md.Length <= 2500, "markdown length " + md.Length);
        Assert.Contains("截断", md);
        Assert.True(json.Length <= 2500, "json length " + json.Length);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.True(root.GetProperty("truncated").GetProperty("totalChars").GetBoolean());
        var counts = root.GetProperty("counts");
        Assert.True(counts.GetProperty("omitted").GetInt32() > 0);
        Assert.True(counts.GetProperty("included").GetInt32() < 40);
        Assert.Equal(40, counts.GetProperty("total").GetInt32());
    }

    // ---------------------------------------------------------------- determinism

    [Fact]
    public void Builders_WithFixedTimestamp_AreDeterministic()
    {
        var entries = new[]
        {
            E(1, LogLevel.Info, "toast", "提示"),
            E(2, LogLevel.Error, "agent", "失败", "详情"),
        };
        var input = SampleInput(entries);
        var opts = Opts();

        Assert.Equal(SupportBundle.BuildMarkdown(input, opts), SupportBundle.BuildMarkdown(input, opts));
        Assert.Equal(SupportBundle.BuildJson(input, opts), SupportBundle.BuildJson(input, opts));
    }

    [Fact]
    public void Builders_HandleNullEntriesInsideList_AndDuplicateSummaryKeys()
    {
        var entries = new DiagnosticEntry?[] { E(1, LogLevel.Info, "a", "ok"), null, E(2, LogLevel.Warn, "b", "warn") };
        var input = new SupportBundleInput(
            AppVersion: "1.9.0",
            Entries: entries!,
            Summary: [new("dup", "1"), new("dup", "2"), new("", "blank")]);

        string json = SupportBundle.BuildJson(input, Opts());
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal(2, root.GetProperty("counts").GetProperty("total").GetInt32());
        Assert.Equal(2, root.GetProperty("entries").GetArrayLength());
        var summary = root.GetProperty("summary");
        Assert.Equal("1", summary.GetProperty("dup").GetString());
        Assert.Equal("2", summary.GetProperty("dup#2").GetString());
        Assert.Equal("blank", summary.GetProperty("item").GetString());
    }
}
