using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class SessionExportTests
{
    static SessionExportData SampleData()
    {
        var items = new List<ChatItem>
        {
            ChatItem.User("u1", "请检查 `TokenGuard` 并修复 \"401\" 问题\n第二行"),
            ChatItem.Thinking("t1", "先看代码\n再验证"),
            ChatItem.Assistant("a1", "已修复 **登录** 问题"),
            new ChatItem(
                "tool1", ItemKind.Tool,
                Tool: "edit",
                ToolTitle: "src/Auth/TokenGuard.cs",
                Input: "newString: ```csharp\nvar x = 1;\n```",
                Output: "Applied 1 hunk",
                Diff: "--- a/src/Auth/TokenGuard.cs\n+++ b/src/Auth/TokenGuard.cs\n@@ -1 +1 @@\n-old\n+new\n",
                Status: ToolState.Done,
                Added: 1, Removed: 1, DurationMs: 42,
                CallId: "call_1", Language: "csharp"),
            new ChatItem(
                "tool2", ItemKind.Tool,
                Tool: "shell",
                ToolTitle: "dotnet test",
                Input: "dotnet test",
                Output: "Passed! 24 tests",
                Status: ToolState.Failed,
                DurationMs: 1200,
                CallId: "call_2"),
            new ChatItem(
                "sub1", ItemKind.Subagent,
                Tool: "subagent",
                ToolTitle: "补写并发 401 回归测试",
                Input: "写一个回归测试",
                Output: "已新增 18 行测试",
                Status: ToolState.Done,
                Meta: "haiku",
                TokensIn: 100, TokensOut: 20),
            ChatItem.Notice("n1", "提示信息"),
            ChatItem.Error("e1", "执行失败"),
        };
        var usage = new SessionUsage(
            InputTokens: 1200, OutputTokens: 300, CacheRead: 400, CacheWrite: 50,
            ReasoningTokens: 10, CostUsd: 0.0123m, DurationMs: 500, Requests: 2);
        return new SessionExportData(
            Id: "s1",
            Title: "修复登录 #1",
            Backend: "OpenCode",
            Model: "claude-sonnet-4.5",
            Workspace: @"F:\gitlab\awa-dock",
            Branch: "feat/workbench",
            CreatedLabel: "今天 10:00",
            Status: "done",
            Usage: usage,
            Items: items,
            ExportedAt: "2026-12-24 10:00:00 +08:00");
    }

    [Fact]
    public void ExportMarkdown_IncludesMetadataItemsAndEscapedDiffCodeBlocks()
    {
        string md = SessionExport.ExportMarkdown(SampleData());

        Assert.DoesNotContain("\r", md);
        Assert.StartsWith("# 修复登录 \\#1\n", md, StringComparison.Ordinal);
        Assert.Contains("2026-12-24 10:00:00 +08:00", md);
        Assert.Contains("- **Title**: 修复登录 \\#1", md);
        Assert.Contains("- **Backend**: `OpenCode`", md);
        Assert.Contains("- **Model**: `claude-sonnet-4.5`", md);
        Assert.Contains("- **Workspace**: `F:\\gitlab\\awa-dock`", md);
        Assert.Contains("- **Branch**: `feat/workbench`", md);
        Assert.Contains("- **Created**: `今天 10:00`", md);
        Assert.Contains("- **Status**: done", md);
        Assert.Contains("1,960 tokens", md);
        Assert.Contains("2 requests", md);
        Assert.Contains("$0.0123", md);

        Assert.Contains("### User", md);
        Assert.Contains("请检查 `TokenGuard` 并修复 \"401\" 问题", md);
        Assert.Contains("### Assistant", md);
        Assert.Contains("已修复 **登录** 问题", md);
        Assert.Contains("### Thinking", md);
        Assert.Contains("> 先看代码\n> 再验证", md);

        Assert.Contains("### Tool · `edit` — src/Auth/TokenGuard.cs (+1 / -1)", md);
        Assert.Contains("**Diff**\n\n```diff\n--- a/src/Auth/TokenGuard.cs", md);
        Assert.Contains("+new\n```\n", md);
        // 输入里含三反引号：围栏自动升级为四反引号，避免提前闭合。
        Assert.Contains("**Input**\n\n````text\nnewString: ```csharp", md);
        Assert.Contains("\n````\n", md);
        Assert.Contains("Status: failed", md);
        Assert.Contains("**Output**\n\n```text\nPassed! 24 tests\n```", md);

        Assert.Contains("### Subagent · `subagent` — 补写并发 401 回归测试", md);
        Assert.Contains("已新增 18 行测试", md);
        Assert.Contains("### Notice", md);
        Assert.Contains("> 提示信息", md);
        Assert.Contains("### Error", md);
        Assert.Contains("> 执行失败", md);
    }

    [Fact]
    public void ExportMarkdown_EmptySession_FallsBackGracefully()
    {
        var data = new SessionExportData(
            "", "   ", "", "", "", "", "", "", default, Array.Empty<ChatItem>(), "");
        string md = SessionExport.ExportMarkdown(data);
        Assert.StartsWith("# 未命名会话\n", md, StringComparison.Ordinal);
        Assert.Contains("此会话暂无消息", md);
        Assert.Contains("- **Backend**: —", md);
        Assert.DoesNotContain("导出自 AwaDock", md);
    }

    [Fact]
    public void ExportJson_IsValidJsonWithVersionMetadataAndAllItemFields()
    {
        var data = SampleData();
        string json = SessionExport.ExportJson(data);

        // 中文与常见字符不转义成 \uXXXX，便于阅读；仍会被正确转义的引号/换行由解析结果验证。
        Assert.Contains("修复登录 #1", json);
        Assert.Contains("\"version\": 1", json);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        Assert.Equal("2026-12-24 10:00:00 +08:00", root.GetProperty("exportedAt").GetString());

        var session = root.GetProperty("session");
        Assert.Equal("s1", session.GetProperty("id").GetString());
        Assert.Equal("修复登录 #1", session.GetProperty("title").GetString());
        Assert.Equal("OpenCode", session.GetProperty("backend").GetString());
        Assert.Equal("claude-sonnet-4.5", session.GetProperty("model").GetString());
        Assert.Equal(@"F:\gitlab\awa-dock", session.GetProperty("workspace").GetString());
        Assert.Equal("feat/workbench", session.GetProperty("branch").GetString());
        Assert.Equal("今天 10:00", session.GetProperty("createdLabel").GetString());
        Assert.Equal("done", session.GetProperty("status").GetString());

        var usage = session.GetProperty("usage");
        Assert.Equal(1200, usage.GetProperty("inputTokens").GetInt64());
        Assert.Equal(300, usage.GetProperty("outputTokens").GetInt64());
        Assert.Equal(400, usage.GetProperty("cacheRead").GetInt64());
        Assert.Equal(50, usage.GetProperty("cacheWrite").GetInt64());
        Assert.Equal(10, usage.GetProperty("reasoningTokens").GetInt64());
        Assert.Equal(0.0123m, usage.GetProperty("costUsd").GetDecimal());
        Assert.Equal(500, usage.GetProperty("durationMs").GetDouble());
        Assert.Equal(2, usage.GetProperty("requests").GetInt32());
        Assert.Equal(1960, usage.GetProperty("totalTokens").GetInt64());

        var items = root.GetProperty("items");
        Assert.Equal(8, items.GetArrayLength());

        var user = items[0];
        Assert.Equal("u1", user.GetProperty("id").GetString());
        Assert.Equal("user", user.GetProperty("kind").GetString());
        Assert.Equal("请检查 `TokenGuard` 并修复 \"401\" 问题\n第二行", user.GetProperty("text").GetString());
        Assert.Equal("done", user.GetProperty("status").GetString());

        var tool = items[3];
        Assert.Equal("tool", tool.GetProperty("kind").GetString());
        Assert.Equal("edit", tool.GetProperty("tool").GetString());
        Assert.Equal("src/Auth/TokenGuard.cs", tool.GetProperty("toolTitle").GetString());
        Assert.Equal("Applied 1 hunk", tool.GetProperty("output").GetString());
        Assert.Contains("+new", tool.GetProperty("diff").GetString());
        Assert.Equal("done", tool.GetProperty("status").GetString());
        Assert.Equal(1, tool.GetProperty("added").GetInt32());
        Assert.Equal(1, tool.GetProperty("removed").GetInt32());
        Assert.Equal(42, tool.GetProperty("durationMs").GetInt64());
        Assert.Equal("call_1", tool.GetProperty("callId").GetString());
        Assert.Equal("csharp", tool.GetProperty("language").GetString());
        Assert.True(tool.TryGetProperty("tokensIn", out _));
        Assert.True(tool.TryGetProperty("tokensOut", out _));

        var shell = items[4];
        Assert.Equal("failed", shell.GetProperty("status").GetString());
        var sub = items[5];
        Assert.Equal("subagent", sub.GetProperty("kind").GetString());
        Assert.Equal(100, sub.GetProperty("tokensIn").GetInt64());
        Assert.Equal("haiku", sub.GetProperty("meta").GetString());
        Assert.Equal("error", items[7].GetProperty("kind").GetString());
    }

    [Fact]
    public void ExportJson_EscapesQuotesBackslashesAndControlCharacters()
    {
        var items = new List<ChatItem>
        {
            ChatItem.User("u1", "line1\nline2\t\"quoted\" \\ slash \u0001 end"),
        };
        var data = new SessionExportData("s\"1", "t\\itle", "b", "m", "w", "br", "c", "idle", default, items);
        string json = SessionExport.ExportJson(data);
        Assert.Contains("\\n", json);
        Assert.Contains("\\t", json);
        Assert.Contains("\\\"quoted\\\"", json);
        Assert.Contains("\\\\ slash", json);
        Assert.Contains("\\u0001", json);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("t\\itle", doc.RootElement.GetProperty("session").GetProperty("title").GetString());
        Assert.Equal("line1\nline2\t\"quoted\" \\ slash \u0001 end",
            doc.RootElement.GetProperty("items")[0].GetProperty("text").GetString());
    }

    // ---------------------------------------------------------------- search

    static IReadOnlyList<SessionSearchDoc> SearchDocs()
    {
        return
        [
            new SessionSearchDoc(
                "s-token", "Token 过期修复", @"F:\ws\a", "feat/token",
                [
                    ChatItem.User("i1", "登录页出现 Unhandled 401，需要定位 Token 刷新"),
                    ChatItem.Assistant("i2", "已修复 token 并发刷新问题"),
                    new ChatItem("i3", ItemKind.Tool, Tool: "edit", ToolTitle: "src/Auth/TokenGuard.cs",
                        Input: "filePath: TokenGuard.cs", Output: "Applied TokenGuard patch", Diff: "--- a/TokenGuard.cs\n+++ b/TokenGuard.cs"),
                ],
                [new AcpAvailableCommand("token-report", "Show token usage report")],
                Archived: false),
            new SessionSearchDoc(
                "s-other", "布局调整", @"F:\ws\b", "feat/layout",
                [
                    ChatItem.User("j1", "请把窗口改成四宫格布局"),
                    ChatItem.Assistant("j2", "已完成四宫格排布，token 展示保持原样"),
                ],
                null,
                Archived: true),
        ];
    }

    [Fact]
    public void Search_TitleMatchesRankFirst_AndCaseInsensitive()
    {
        var hits = SessionSearch.Search(SearchDocs(), "TOKEN");
        Assert.NotEmpty(hits);
        Assert.Equal(SessionSearchKind.Title, hits[0].Kind);
        Assert.Equal("s-token", hits[0].SessionId);
        Assert.Equal(1000, hits[0].Score);
        Assert.Contains("Token", hits[0].Snippet);

        // 完全等于标题时获得最高分。
        var exact = SessionSearch.Search(SearchDocs(), "布局调整");
        Assert.Equal(1100, exact[0].Score);

        // 所有结果中的标题命中都应排在任何正文 / 工具 / 命令命中之前。
        int lastTitle = hits.ToList().FindLastIndex(h => h.Kind == SessionSearchKind.Title);
        int firstNonTitle = hits.ToList().FindIndex(h => h.Kind != SessionSearchKind.Title);
        Assert.True(lastTitle < firstNonTitle);

        Assert.Contains(hits, h => h.Kind == SessionSearchKind.Message && h.SessionId == "s-token" && h.ItemId == "i1");
        Assert.Contains(hits, h => h.Kind == SessionSearchKind.Message && h.SessionId == "s-token" && h.ItemId == "i2");
        Assert.Contains(hits, h => h.Kind == SessionSearchKind.Tool && h.ItemId == "i3");
        Assert.Contains(hits, h => h.Kind == SessionSearchKind.Command && h.Snippet.StartsWith("/token-report", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.SessionId == "s-other" && h.Archived);
        Assert.All(hits, h => Assert.Contains("token", h.Snippet, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Search_MatchesToolOutputAndDiff_TitlePrefixBeatsBody()
    {
        var byOutput = SessionSearch.Search(SearchDocs(), "Applied TokenGuard");
        var hit = Assert.Single(byOutput);
        Assert.Equal(SessionSearchKind.Tool, hit.Kind);
        Assert.Equal("i3", hit.ItemId);
        Assert.Equal("s-token", hit.SessionId);
        Assert.Contains("Applied TokenGuard patch", hit.Snippet);

        var byDiff = SessionSearch.Search(SearchDocs(), "+++ b/TokenGuard.cs");
        Assert.Contains(byDiff, h => h.Kind == SessionSearchKind.Tool && h.ItemId == "i3");

        var byCommandDesc = SessionSearch.Search(SearchDocs(), "usage report");
        Assert.Contains(byCommandDesc, h => h.Kind == SessionSearchKind.Command && h.SessionId == "s-token");

        var titlePrefix = SessionSearch.Search(SearchDocs(), "布局");
        Assert.Equal(SessionSearchKind.Title, titlePrefix[0].Kind);
        Assert.Equal("s-other", titlePrefix[0].SessionId);
        Assert.True(titlePrefix[0].Archived);
    }

    [Fact]
    public void Search_EmptyOrWhitespaceOrNoMatch_ReturnsEmpty()
    {
        Assert.Empty(SessionSearch.Search(SearchDocs(), null));
        Assert.Empty(SessionSearch.Search(SearchDocs(), ""));
        Assert.Empty(SessionSearch.Search(SearchDocs(), "   "));
        Assert.Empty(SessionSearch.Search(SearchDocs(), "不存在的关键词zzz"));
        Assert.Empty(SessionSearch.Search(SearchDocs(), "token", 0));
    }

    [Fact]
    public void Search_LongText_SnippetIsClippedWithEllipsisAroundMatch()
    {
        string prefix = new string('a', 120);
        string suffix = new string('b', 120);
        var docs = new[]
        {
            new SessionSearchDoc("s1", "长文", "", "",
                [ChatItem.User("u1", prefix + "NeedleWord" + suffix)]),
        };
        var hits = SessionSearch.Search(docs, "needleword");
        var hit = Assert.Single(hits);
        Assert.Equal("u1", hit.ItemId);
        Assert.StartsWith("…", hit.Snippet, StringComparison.Ordinal);
        Assert.EndsWith("…", hit.Snippet, StringComparison.Ordinal);
        Assert.Contains("NeedleWord", hit.Snippet);
        Assert.True(hit.Snippet.Length < 120);
    }

    [Fact]
    public void Search_MaxResults_LimitsReturnedHits()
    {
        var docs = new[]
        {
            new SessionSearchDoc("s1", "标题 搜索词", "", "",
                [ChatItem.User("u1", "搜索词 一"), ChatItem.User("u2", "搜索词 二"), ChatItem.User("u3", "搜索词 三")]),
        };
        var hits = SessionSearch.Search(docs, "搜索词", 2);
        Assert.Equal(2, hits.Count);
        Assert.Equal(SessionSearchKind.Title, hits[0].Kind);
        Assert.Equal("u1", hits[1].ItemId);
    }
}
