using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class McpProtocolTests
{
    static JsonElement ParseJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    static McpServer LocalServer(string name = "fs", IReadOnlyList<KeyValuePair<string, string>>? env = null, bool enabled = true) =>
        new(name, "local", ["node", "server.js"], env ?? Array.Empty<KeyValuePair<string, string>>(), string.Empty,
            Array.Empty<KeyValuePair<string, string>>(), enabled, "opencode.json");

    static McpServer RemoteServer(IReadOnlyList<KeyValuePair<string, string>>? headers = null, string url = "https://mcp.example.com/mcp", bool enabled = true) =>
        new("remote", "remote", Array.Empty<string>(), Array.Empty<KeyValuePair<string, string>>(), url,
            headers ?? Array.Empty<KeyValuePair<string, string>>(), enabled, "opencode.json");

    [Fact]
    public void Builders_EmitExactJsonRpcFieldsAndIds()
    {
        Assert.Equal(
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2024-11-05\",\"capabilities\":{},\"clientInfo\":{\"name\":\"awadock\",\"version\":\"1.7.0\"}}}",
            McpProtocol.InitializeRequest(1));
        Assert.Equal("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}", McpProtocol.InitializedNotification());
        Assert.Equal("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\",\"params\":{}}", McpProtocol.ToolsListRequest(2));
        Assert.Equal("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/list\",\"params\":{\"cursor\":\"abc-1\"}}", McpProtocol.ToolsListRequest(3, "abc-1"));
        Assert.Equal("{\"jsonrpc\":\"2.0\",\"id\":4,\"result\":{}}", McpProtocol.PingResponse(4));
        Assert.Equal("{\"jsonrpc\":\"2.0\",\"id\":5,\"result\":{\"ok\":true}}", McpProtocol.JsonRpcResult(5, "{\"ok\":true}"));
        Assert.Equal("{\"jsonrpc\":\"2.0\",\"id\":5,\"result\":{}}", McpProtocol.JsonRpcResult(5, "   "));

        // 游标中的控制字符 / 过长游标被忽略（不参与分页），引号正确转义
        Assert.Equal("{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"tools/list\",\"params\":{}}", McpProtocol.ToolsListRequest(6, "bad\ncursor"));
        Assert.Equal("{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"tools/list\",\"params\":{}}", McpProtocol.ToolsListRequest(6, new string('x', McpProtocol.MaxCursorChars + 1)));
        string escaped = McpProtocol.ToolsListRequest(7, "a\"b\\c");
        using (var doc = JsonDocument.Parse(escaped))
        {
            var root = doc.RootElement;
            Assert.Equal(7, root.GetProperty("id").GetInt32());
            Assert.Equal("a\"b\\c", root.GetProperty("params").GetProperty("cursor").GetString());
        }

        var init = ParseJson(McpProtocol.InitializeRequest(42));
        Assert.Equal("2.0", init.GetProperty("jsonrpc").GetString());
        Assert.Equal(42, init.GetProperty("id").GetInt32());
        Assert.Equal("initialize", init.GetProperty("method").GetString());
        var parameters = init.GetProperty("params");
        Assert.Equal("2024-11-05", parameters.GetProperty("protocolVersion").GetString());
        Assert.Equal(JsonValueKind.Object, parameters.GetProperty("capabilities").ValueKind);
        Assert.Empty(parameters.GetProperty("capabilities").EnumerateObject());
        Assert.Equal("awadock", parameters.GetProperty("clientInfo").GetProperty("name").GetString());
        Assert.Equal("1.7.0", parameters.GetProperty("clientInfo").GetProperty("version").GetString());

        var err = ParseJson(McpProtocol.JsonRpcError(9, -32601, "not found \"x\""));
        Assert.Equal(9, err.GetProperty("id").GetInt32());
        Assert.Equal(-32601, err.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal("not found \"x\"", err.GetProperty("error").GetProperty("message").GetString());

        // 协议常量与上限
        Assert.Equal(6000, McpProtocol.DefaultTimeoutMs);
        Assert.Equal(1_000_000, McpProtocol.MaxLineChars);
        Assert.Equal(2 * 1024 * 1024, McpProtocol.MaxResponseBytes);
        Assert.Equal(10, McpProtocol.MaxPages);
        Assert.Equal(50, McpProtocol.MaxTools);
        Assert.Equal(200, McpProtocol.MaxToolCount);
        Assert.Equal(64, McpProtocol.MaxSseEvents);
    }

    [Fact]
    public void ParseLine_HandlesResponseErrorNotificationServerRequestAndNoise()
    {
        var response = McpProtocol.ParseLine(
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"protocolVersion\":\"2024-11-05\",\"serverInfo\":{\"name\":\"ctx\",\"version\":\"1.2\"}}}", 1);
        Assert.Equal(McpRpcKind.Response, response.Kind);
        Assert.Equal(1, response.Id);
        Assert.True(response.HasId);
        Assert.Contains("\"serverInfo\"", response.ResultJson);
        Assert.Equal(string.Empty, response.Error);
        Assert.False(response.IsError);

        // 字符串形式的数字 id 也匹配
        var stringId = McpProtocol.ParseLine("{\"jsonrpc\":\"2.0\",\"id\":\"2\",\"result\":{}}", 2);
        Assert.Equal(McpRpcKind.Response, stringId.Kind);
        Assert.Equal(2, stringId.Id);

        var error = McpProtocol.ParseLine("{\"jsonrpc\":\"2.0\",\"id\":1,\"error\":{\"code\":-32601,\"message\":\"Method not found\"}}", 1);
        Assert.Equal(McpRpcKind.ErrorResponse, error.Kind);
        Assert.True(error.IsError);
        Assert.Equal(-32601, error.ErrorCode);
        Assert.Equal("Method not found", error.Error);

        // 错误消息中的控制字符被清洗，超长被裁剪，空消息有兜底
        var dirtyError = McpProtocol.ParseLine("{\"jsonrpc\":\"2.0\",\"id\":1,\"error\":{\"code\":-32000,\"message\":\"bad\\u0001\\nline " + new string('x', 600) + "\"}}", 1);
        Assert.Equal(McpRpcKind.ErrorResponse, dirtyError.Kind);
        Assert.DoesNotContain('\u0001', dirtyError.Error);
        Assert.DoesNotContain('\n', dirtyError.Error);
        Assert.True(dirtyError.Error.Length <= McpProtocol.MaxErrorChars);
        Assert.EndsWith("…", dirtyError.Error);
        var emptyError = McpProtocol.ParseLine("{\"jsonrpc\":\"2.0\",\"id\":1,\"error\":{\"code\":-1}}", 1);
        Assert.Equal("服务端返回错误", emptyError.Error);
        var stringError = McpProtocol.ParseLine("{\"jsonrpc\":\"2.0\",\"id\":1,\"error\":\"plain failure\"}", 1);
        Assert.Equal("plain failure", stringError.Error);

        var notification = McpProtocol.ParseLine("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/message\",\"params\":{\"level\":\"info\"}}", 1);
        Assert.Equal(McpRpcKind.Notification, notification.Kind);
        Assert.Equal("notifications/message", notification.Method);
        Assert.False(notification.HasId);

        var serverRequest = McpProtocol.ParseLine("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"ping\"}", 1);
        Assert.Equal(McpRpcKind.ServerRequest, serverRequest.Kind);
        Assert.Equal(7, serverRequest.Id);
        Assert.Equal("ping", serverRequest.Method);

        // 不匹配 id 的响应被分类为 OtherResponse，避免误用
        Assert.Equal(McpRpcKind.OtherResponse, McpProtocol.ParseLine("{\"jsonrpc\":\"2.0\",\"id\":99,\"result\":{}}", 1).Kind);
        Assert.Equal(McpRpcKind.OtherResponse, McpProtocol.ParseLine("{\"jsonrpc\":\"2.0\",\"id\":99,\"error\":{\"code\":-1,\"message\":\"x\"}}", 1).Kind);

        // 非 JSON 日志、空行、非对象、缺字段、缺 result/error
        var noise = McpProtocol.ParseLine("npm notice starting server...", 1);
        Assert.Equal(McpRpcKind.Invalid, noise.Kind);
        Assert.Equal("非 JSON 响应行", noise.Error);
        Assert.Equal(McpRpcKind.Invalid, McpProtocol.ParseLine("   ", 1).Kind);
        Assert.Equal(McpRpcKind.Invalid, McpProtocol.ParseLine("[1,2,3]", 1).Kind);
        Assert.Equal(McpRpcKind.Invalid, McpProtocol.ParseLine("{\"jsonrpc\":\"2.0\"}", 1).Kind);
        Assert.Equal(McpRpcKind.Invalid, McpProtocol.ParseLine("{\"jsonrpc\":\"2.0\",\"id\":1}", 1).Kind);

        // 超过 1MB 的行直接拒绝，不做 JsonDocument 解析
        var huge = "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":\"" + new string('a', McpProtocol.MaxLineChars) + "\"}";
        var hugeResult = McpProtocol.ParseLine(huge, 1);
        Assert.Equal(McpRpcKind.Invalid, hugeResult.Kind);
        Assert.Contains("1 MB", hugeResult.Error);

        // 字符串方法名中的控制字符被清洗
        var dirtyMethod = McpProtocol.ParseLine("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"ping\\u0007\"}", 1);
        Assert.Equal(McpRpcKind.ServerRequest, dirtyMethod.Kind);
        Assert.DoesNotContain('\u0007', dirtyMethod.Method);
    }

    [Fact]
    public void ParseInitializeResult_ReadsFieldsSanitizesAndClips()
    {
        Assert.True(McpProtocol.TryParseInitializeResult(
            "{\"protocolVersion\":\"2024-11-05\",\"capabilities\":{\"tools\":{},\"resources\":{}},\"serverInfo\":{\"name\":\"  ctx\\u0001 server \",\"version\":\"1.2.3\"},\"instructions\":\" line1\\n line2 \"}",
            out var info));
        Assert.Equal("2024-11-05", info.ProtocolVersion);
        Assert.Equal("ctx server", info.ServerName);
        Assert.Equal("1.2.3", info.ServerVersion);
        Assert.True(info.HasToolsCapability);
        Assert.Equal("line1 line2", info.InstructionsPreview);

        Assert.True(McpProtocol.TryParseInitializeResult("{\"protocolVersion\":\"2025-03-26\",\"capabilities\":{}}", out var minimal));
        Assert.Equal("2025-03-26", minimal.ProtocolVersion);
        Assert.Equal(string.Empty, minimal.ServerName);
        Assert.False(minimal.HasToolsCapability);

        longText();
        void longText()
        {
            string longInstructions = new('i', 500);
            string longName = new('n', 200);
            Assert.True(McpProtocol.TryParseInitializeResult(
                "{\"protocolVersion\":\"" + new string('v', 100) + "\",\"serverInfo\":{\"name\":\"" + longName + "\",\"version\":\"" + new string('9', 200) + "\"},\"capabilities\":{\"tools\":true},\"instructions\":\"" + longInstructions + "\"}",
                out var clipped));
            Assert.True(clipped.ProtocolVersion.Length <= 40);
            Assert.True(clipped.ServerName.Length <= McpProtocol.MaxServerFieldChars);
            Assert.True(clipped.ServerVersion.Length <= McpProtocol.MaxServerFieldChars);
            Assert.True(clipped.InstructionsPreview.Length <= McpProtocol.MaxInstructionsPreviewChars);
            Assert.True(clipped.HasToolsCapability);
        }

        Assert.False(McpProtocol.TryParseInitializeResult(null, out _));
        Assert.False(McpProtocol.TryParseInitializeResult("not json", out _));
        Assert.False(McpProtocol.TryParseInitializeResult("[1,2]", out _));
        Assert.False(McpProtocol.TryParseInitializeResult("", out _));
    }

    [Fact]
    public void ParseToolsListResult_CleansClipsAndRejectsInvalidShapes()
    {
        string longDesc = new string('d', 900);
        string json = "{\"tools\":[" +
                      "{\"name\":\"read_file\",\"description\":\" Read  a\\nfile\\u0001 \",\"inputSchema\":{\"type\":\"object\",\"properties\":{\"path\":{\"type\":\"string\"}}}}," +
                      "{\"name\":\"no_desc\",\"inputSchema\":\"not-object\"}," +
                      "{\"name\":\"\",\"description\":\"empty name skipped\"}," +
                      "{\"name\":\"read_file\",\"description\":\"duplicate name skipped\"}," +
                      "42," +
                      "{\"name\":\"long_" + new string('n', 120) + "\",\"description\":\"" + longDesc + "\"}," +
                      "{\"name\":\"  spaced\\u0002 name  \"}" +
                      "],\"nextCursor\":\"cursor-1\"}";
        Assert.True(McpProtocol.TryParseToolsListResult(json, out var page));
        Assert.Equal(4, page.Tools.Count);
        Assert.Equal("cursor-1", page.NextCursor);

        var first = page.Tools[0];
        Assert.Equal("read_file", first.Name);
        Assert.Equal("Read a file", first.Description);
        Assert.Contains("\"type\":\"object\"", first.InputSchemaPreview);
        Assert.True(first.InputSchemaPreview.Length <= McpProtocol.MaxSchemaPreviewChars);

        Assert.Equal("no_desc", page.Tools[1].Name);
        Assert.Equal(string.Empty, page.Tools[1].Description);
        Assert.Equal(string.Empty, page.Tools[1].InputSchemaPreview);

        Assert.True(page.Tools[2].Name.Length <= McpProtocol.MaxToolNameChars);
        Assert.True(page.Tools[2].Description.Length <= McpProtocol.MaxDescriptionChars);
        Assert.EndsWith("…", page.Tools[2].Description);
        Assert.Equal("spaced name", page.Tools[3].Name);

        // 空数组合法；nextCursor 非法（控制字符 / 过长）时丢弃以停止分页
        Assert.True(McpProtocol.TryParseToolsListResult("{\"tools\":[]}", out var emptyPage));
        Assert.Empty(emptyPage.Tools);
        Assert.Equal(string.Empty, emptyPage.NextCursor);

        Assert.True(McpProtocol.TryParseToolsListResult("{\"tools\":[],\"nextCursor\":\"bad\\ncursor\"}", out var badCursor));
        Assert.Equal(string.Empty, badCursor.NextCursor);
        Assert.True(McpProtocol.TryParseToolsListResult("{\"tools\":[],\"nextCursor\":\"" + new string('c', McpProtocol.MaxCursorChars + 1) + "\"}", out var longCursor));
        Assert.Equal(string.Empty, longCursor.NextCursor);
        Assert.True(McpProtocol.TryParseToolsListResult("{\"tools\":[],\"nextCursor\":42}", out var numericCursor));
        Assert.Equal(string.Empty, numericCursor.NextCursor);

        // 缺 tools / 类型错误 / 非 JSON 均无效
        Assert.False(McpProtocol.TryParseToolsListResult("{\"nextCursor\":\"x\"}", out _));
        Assert.False(McpProtocol.TryParseToolsListResult("{\"tools\":{}}", out _));
        Assert.False(McpProtocol.TryParseToolsListResult("[1]", out _));
        Assert.False(McpProtocol.TryParseToolsListResult("garbage", out _));
        Assert.False(McpProtocol.TryParseToolsListResult(null, out _));

        // 单页内工具数量也被 MaxToolCount 限制
        var many = new StringBuilder("{\"tools\":[");
        for (int i = 0; i < McpProtocol.MaxToolCount + 20; i++)
        {
            if (i > 0) many.Append(',');
            many.Append("{\"name\":\"t").Append(i).Append("\"}");
        }
        many.Append("]}");
        Assert.True(McpProtocol.TryParseToolsListResult(many.ToString(), out var capped));
        Assert.Equal(McpProtocol.MaxToolCount, capped.Tools.Count);
    }

    [Fact]
    public void Pagination_CapsCollectedToolsTotalCountAndPages()
    {
        // 模拟 10 页分页：每页 30 个工具，总工具数封顶 200，展示列表封顶 50
        var collected = new List<McpToolInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int total = 0;
        string cursor = string.Empty;
        var cursorsSeen = new HashSet<string>(StringComparer.Ordinal);
        int pages = 0;
        for (int page = 0; page < McpProtocol.MaxPages + 3; page++)
        {
            if (page >= McpProtocol.MaxPages) break;
            pages++;
            var pageTools = new List<McpToolInfo>();
            for (int i = 0; i < 30; i++) pageTools.Add(new McpToolInfo("tool-" + (page * 30 + i), "desc " + i));
            McpProtocol.AccumulateTools(pageTools, collected, seen, ref total, McpProtocol.MaxTools, McpProtocol.MaxToolCount);
            string next = "cursor-" + (page + 1);
            if (total >= McpProtocol.MaxToolCount || !cursorsSeen.Add(next)) break;
            cursor = next;
        }
        Assert.Equal(7, pages); // 7 页 × 30 = 210，达到 200 上限后提前停止
        Assert.Equal(McpProtocol.MaxToolCount, total);
        Assert.Equal(McpProtocol.MaxTools, collected.Count);
        Assert.NotEqual(string.Empty, cursor);
        Assert.Equal("tool-0", collected[0].Name);
        Assert.Equal("tool-49", collected[49].Name);

        // 跨页重复工具名不计数，也不会重复加入展示列表
        var dupCollected = new List<McpToolInfo>();
        var dupSeen = new HashSet<string>(StringComparer.Ordinal);
        int dupTotal = 0;
        var page1 = new[] { new McpToolInfo("read", "d1"), new McpToolInfo("write", "d2") };
        var page2 = new[] { new McpToolInfo("read", "again"), new McpToolInfo("list", "d3"), new McpToolInfo("", "ignored") };
        Assert.Equal(2, McpProtocol.AccumulateTools(page1, dupCollected, dupSeen, ref dupTotal));
        Assert.Equal(1, McpProtocol.AccumulateTools(page2, dupCollected, dupSeen, ref dupTotal));
        Assert.Equal(3, dupTotal);
        Assert.Equal(["read", "write", "list"], dupCollected.Select(t => t.Name).ToArray());
        Assert.Equal(0, McpProtocol.AccumulateTools(null, dupCollected, dupSeen, ref dupTotal));

        // 达到展示上限后仍继续统计总数（最多 200）
        var manyCollected = new List<McpToolInfo>();
        var manySeen = new HashSet<string>(StringComparer.Ordinal);
        int manyTotal = 0;
        for (int p = 0; p < 10; p++)
        {
            var pageTools = Enumerable.Range(0, 25).Select(i => new McpToolInfo("p" + p + "-t" + i, "x")).ToList();
            McpProtocol.AccumulateTools(pageTools, manyCollected, manySeen, ref manyTotal, McpProtocol.MaxTools, McpProtocol.MaxToolCount);
        }
        Assert.Equal(200, manyTotal);
        Assert.Equal(50, manyCollected.Count);
    }

    [Fact]
    public void ResultModels_SanitizeClampAndFormat()
    {
        var tools = Enumerable.Range(0, 70).Select(i => new McpToolInfo(" tool-" + i + " ", "desc " + i, "{}")).ToList();
        var ok = McpProtocol.CreateSuccess(" ctx7 ", "REMOTE", "2024-11-05", " ctx server\u0001 ", "1.0", tools, 70, -5, -10, new DateTimeOffset(2026, 12, 25, 9, 8, 7, TimeSpan.Zero));
        Assert.Equal("ctx7", ok.ServerName);
        Assert.Equal("remote", ok.Transport);
        Assert.Equal(McpProbeStatus.Ok, ok.Status);
        Assert.Equal(70, ok.ToolCount);
        Assert.Equal(McpProtocol.MaxTools, ok.Tools.Count);
        Assert.True(ok.ToolsTruncated);
        Assert.Equal(0, ok.DurationMs);
        Assert.Equal(0, ok.ResourcesCount);
        Assert.Equal("ctx server", ok.ServerDisplayName);
        Assert.Equal("09:08:07", ok.ProbedAtLabel);
        Assert.Equal(string.Empty, ok.Error);
        Assert.True(ok.IsOk);
        Assert.Equal("tool-0", ok.Tools[0].Name);

        // 总工具数少于展示列表时以列表数量为准，且被上限约束
        var under = McpProtocol.CreateSuccess("s", "local", null, null, null, tools.Take(3).ToList(), 0, 0, 12, DateTimeOffset.Now);
        Assert.Equal(3, under.ToolCount);
        Assert.False(under.ToolsTruncated);
        var over = McpProtocol.CreateSuccess("s", "local", null, null, null, tools, 999, 0, 12, DateTimeOffset.Now);
        Assert.Equal(McpProtocol.MaxToolCount, over.ToolCount);

        // 失败结果：Ok 归一为 Error；空错误按状态兜底；错误裁剪到 300
        var normalized = McpProtocol.CreateFailure("s", "local", McpProbeStatus.Ok, null, 5, DateTimeOffset.Now);
        Assert.Equal(McpProbeStatus.Error, normalized.Status);
        Assert.Equal("MCP 探测失败", normalized.Error);
        Assert.Equal(5, normalized.DurationMs);

        var disabled = McpProtocol.DisabledResult("s", "local", DateTimeOffset.Now);
        Assert.Equal(McpProbeStatus.Disabled, disabled.Status);
        Assert.Contains("已禁用", disabled.Error);
        Assert.Equal("已禁用", McpProtocol.ProbeBadgeText(disabled));

        var unsupported = McpProtocol.UnsupportedResult("s", "remote", DateTimeOffset.Now);
        Assert.Equal(McpProbeStatus.Unsupported, unsupported.Status);
        Assert.Contains("不支持", unsupported.Error);
        Assert.Equal("不支持", McpProtocol.ProbeBadgeText(unsupported));

        var timeout = McpProtocol.TimeoutResult("s", "remote", 6000, DateTimeOffset.Now);
        Assert.Equal(McpProbeStatus.Timeout, timeout.Status);
        Assert.Contains("超时", timeout.Error);
        Assert.Contains("6", timeout.Error);
        Assert.Equal("超时", McpProtocol.ProbeBadgeText(timeout));

        var dirty = McpProtocol.CreateFailure("s", "local", McpProbeStatus.Error, "  bad\u0001\nline " + new string('e', 800), 30, DateTimeOffset.Now);
        Assert.DoesNotContain('\u0001', dirty.Error);
        Assert.DoesNotContain('\n', dirty.Error);
        Assert.True(dirty.Error.Length <= McpProtocol.MaxErrorChars);
        Assert.EndsWith("…", dirty.Error);

        // 展示辅助
        Assert.Equal("未探测", McpProtocol.ProbeBadgeText(null));
        Assert.Equal("正常 · 70 工具", McpProtocol.ProbeBadgeText(ok));
        Assert.Equal("失败", McpProtocol.ProbeBadgeText(dirty));
        Assert.Equal("正常", McpProtocol.StatusLabel(McpProbeStatus.Ok));
        Assert.Equal("失败", McpProtocol.StatusLabel(McpProbeStatus.Error));
        Assert.Equal("已禁用", McpProtocol.StatusLabel(McpProbeStatus.Disabled));
        Assert.Equal("不支持", McpProtocol.StatusLabel(McpProbeStatus.Unsupported));
        Assert.Equal("超时", McpProtocol.StatusLabel(McpProbeStatus.Timeout));

        string meta = McpProtocol.FormatMeta(ok);
        Assert.Contains("耗时 0 ms", meta);
        Assert.Contains("协议 2024-11-05", meta);
        Assert.Contains("ctx server 1.0", meta);
        Assert.Contains("09:08:07", meta);
        Assert.Equal(string.Empty, McpProtocol.FormatMeta(null));
        Assert.Equal(string.Empty, McpProtocol.FormatMeta(disabled));
        Assert.Contains("耗时 30 ms", McpProtocol.FormatMeta(dirty));

        Assert.Contains("ctx7", McpProtocol.ToastText(ok));
        Assert.Contains("70", McpProtocol.ToastText(ok));
        Assert.Contains("失败", McpProtocol.ToastText(dirty));
        Assert.Contains("超时", McpProtocol.ToastText(timeout));
        Assert.Contains("已禁用", McpProtocol.ToastText(disabled));
        Assert.Equal("MCP 探测未返回结果", McpProtocol.ToastText(null));
    }

    [Fact]
    public void SseExtraction_FindsMatchingResponseAcrossEvents()
    {
        string body =
            ": keep-alive comment\r\n" +
            "\r\n" +
            "event: message\r\n" +
            "data: {\"jsonrpc\":\"2.0\",\"method\":\"notifications/progress\",\"params\":{}}\r\n" +
            "\r\n" +
            "event: message\r\n" +
            "data: {\"jsonrpc\":\"2.0\",\"id\":99,\"result\":{\"tools\":[]}}\r\n" +
            "\r\n" +
            "id: 4\r\n" +
            "retry: 1000\r\n" +
            "data: {\"jsonrpc\":\"2.0\",\"id\":1,\r\n" +
            "data: \"result\":{\"tools\":[{\"name\":\"read_file\"}]}}\r\n" +
            "\r\n" +
            "data: {\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"tools\":[{\"name\":\"should_not_be_used\"}]}}\r\n" +
            "\r\n";
        Assert.True(McpProtocol.TryExtractSseResponse(body, 1, out var result, out string error));
        Assert.Equal(string.Empty, error);
        Assert.Equal(McpRpcKind.Response, result.Kind);
        Assert.Equal(1, result.Id);
        Assert.Contains("read_file", result.ResultJson);
        Assert.DoesNotContain("should_not_be_used", result.ResultJson);

        // 匹配的 error 响应
        string errBody = "data: {\"jsonrpc\":\"2.0\",\"id\":2,\"error\":{\"code\":-32601,\"message\":\"Method not found\"}}\n\n";
        Assert.True(McpProtocol.TryExtractSseResponse(errBody, 2, out var errResult, out _));
        Assert.Equal(McpRpcKind.ErrorResponse, errResult.Kind);
        Assert.Equal(-32601, errResult.ErrorCode);
        Assert.Equal("Method not found", errResult.Error);

        // 末尾没有空行的事件在 EOF 时冲刷
        string tailBody = "data: {\"jsonrpc\":\"2.0\",\"id\":3,\"result\":{\"tools\":[]}}";
        Assert.True(McpProtocol.TryExtractSseResponse(tailBody, 3, out var tailResult, out _));
        Assert.Equal(McpRpcKind.Response, tailResult.Kind);

        // 只有通知 / 不匹配 id / 非法数据时给出明确错误
        Assert.False(McpProtocol.TryExtractSseResponse("data: {\"jsonrpc\":\"2.0\",\"method\":\"notifications/message\"}\n\n", 1, out _, out string notifyErr));
        Assert.Contains("通知", notifyErr);
        Assert.False(McpProtocol.TryExtractSseResponse("data: {\"jsonrpc\":\"2.0\",\"id\":5,\"result\":{}}\n\n", 1, out _, out string mismatchErr));
        Assert.Contains("不匹配", mismatchErr);
        Assert.False(McpProtocol.TryExtractSseResponse("data: not json\n\n", 1, out _, out string invalidErr));
        Assert.Contains("JSON-RPC", invalidErr);
        Assert.False(McpProtocol.TryExtractSseResponse("data: {\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{}}\n\n", 2, out _, out _));
        Assert.False(McpProtocol.TryExtractSseResponse("", 1, out _, out string emptyErr));
        Assert.Contains("为空", emptyErr);
        Assert.False(McpProtocol.TryExtractSseResponse(null, 1, out _, out _));
    }

    [Fact]
    public void Sse_HandlesOversizeEventCountAndBodyCaps()
    {
        // 单个 SSE 事件超过上限
        var hugeEvent = new McpSseResponseCollector(1, maxEventChars: 128);
        hugeEvent.FeedLine("data: " + new string('x', 400));
        hugeEvent.FeedLine(string.Empty);
        Assert.True(hugeEvent.Done);
        Assert.Contains("上限", hugeEvent.Error);
        Assert.Null(hugeEvent.Reply);

        // 事件数量超过 64
        var many = new StringBuilder();
        for (int i = 0; i < McpProtocol.MaxSseEvents + 5; i++)
            many.Append("data: {\"jsonrpc\":\"2.0\",\"method\":\"notifications/progress\"}\n\n");
        Assert.False(McpProtocol.TryExtractSseResponse(many.ToString(), 1, out _, out string countErr));
        Assert.Contains("事件数量", countErr);

        // 超过 2MB 的 SSE 正文
        string big = "data: " + new string('y', McpProtocol.MaxResponseBytes + 10) + "\n\n";
        Assert.False(McpProtocol.TryExtractSseResponse(big, 1, out _, out string bigErr));
        Assert.Contains("2 MB", bigErr);

        // 超过 1MB 的单行 data 事件（默认 maxEventChars 为 1M）
        var bigLine = new McpSseResponseCollector(1);
        bigLine.FeedLine("data: " + new string('z', McpProtocol.MaxLineChars + 10));
        Assert.True(bigLine.Done);
        Assert.Contains("上限", bigLine.Error);
    }

    [Fact]
    public void SseParser_JoinsMultilineDataAndIgnoresCommentsAndOtherFields()
    {
        var parser = new McpSseParser(4096);
        Assert.False(parser.FeedLine(": heartbeat", out _));
        Assert.False(parser.FeedLine("event: message", out _));
        Assert.False(parser.FeedLine("id: 12", out _));
        Assert.False(parser.FeedLine("retry: 3000", out _));
        Assert.False(parser.FeedLine("data: line1", out _));
        Assert.False(parser.FeedLine("data:line2", out _));
        Assert.False(parser.FeedLine("data:  two-leading-spaces", out _));
        Assert.True(parser.FeedLine(string.Empty, out string message));
        Assert.Equal("line1\nline2\n two-leading-spaces", message);
        // 空事件不产生消息
        Assert.False(parser.FeedLine(string.Empty, out _));
        Assert.False(parser.FeedLine("", out _));

        // CRLF 结束符与 EOF flush
        Assert.False(parser.FeedLine("data: tail\r", out _));
        Assert.True(parser.Flush(out string tail));
        Assert.Equal("tail", tail);
        Assert.False(parser.Flush(out _));

        // 无冒号的 data 行等价于空 data
        Assert.False(parser.FeedLine("data", out _));
        Assert.True(parser.FeedLine("", out string emptyData));
        Assert.Equal(string.Empty, emptyData);

        // 超限后标记 Oversized 并丢弃该事件，下一事件恢复正常
        var small = new McpSseParser(64);
        Assert.False(small.FeedLine("data: " + new string('x', 100), out _));
        Assert.False(small.FeedLine(string.Empty, out _));
        Assert.True(small.ConsumeOversized());
        Assert.False(small.ConsumeOversized());
        Assert.False(small.FeedLine("data: ok", out _));
        Assert.True(small.FeedLine(string.Empty, out string recovered));
        Assert.Equal("ok", recovered);
        Assert.False(small.OversizedEvent);
    }

    [Fact]
    public void ParseRemoteBody_HandlesJsonAndSseByContentTypeOrShape()
    {
        string json = "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"tools\":[{\"name\":\"read\"}]}}";
        Assert.True(McpProtocol.TryParseRemoteBody("application/json", json, 1, out var parsed, out string error));
        Assert.Equal(string.Empty, error);
        Assert.Equal(McpRpcKind.Response, parsed.Kind);
        Assert.Contains("read", parsed.ResultJson);

        // 缺少/错误的 content-type 也能按请求 id 解析 JSON
        Assert.False(McpProtocol.TryParseRemoteBody("text/plain", json, 2, out _, out string mismatch));
        Assert.Contains("id", mismatch);
        Assert.False(McpProtocol.TryParseRemoteBody("application/json", "", 1, out _, out string empty));
        Assert.Contains("为空", empty);
        Assert.False(McpProtocol.TryParseRemoteBody("application/json", "not json", 1, out _, out string invalid));
        Assert.False(McpProtocol.TryParseRemoteBody("application/json", "{\"jsonrpc\":\"2.0\",\"method\":\"x\"}", 1, out _, out string notif));
        Assert.Contains("通知", notif);

        string sse = "event: message\ndata: {\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"tools\":[]}}\n\n";
        Assert.True(McpProtocol.TryParseRemoteBody("text/event-stream", sse, 1, out var sseParsed, out _));
        Assert.Equal(McpRpcKind.Response, sseParsed.Kind);
        Assert.True(McpProtocol.TryParseRemoteBody("text/event-stream; charset=utf-8", sse, 1, out _, out _));

        // content-type 错误但正文呈现 SSE 特征时按 SSE 处理
        Assert.True(McpProtocol.TryParseRemoteBody("application/json", sse, 1, out var sniffed, out _));
        Assert.Equal(McpRpcKind.Response, sniffed.Kind);
        Assert.True(McpProtocol.TryParseRemoteBody(null, "event: message\ndata: {\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{}}\n\n", 1, out _, out _));

        // 超过 2MB 的正文被拒绝
        string tooBig = "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":\"" + new string('a', McpProtocol.MaxResponseBytes) + "\"}";
        Assert.False(McpProtocol.TryParseRemoteBody("application/json", tooBig, 1, out _, out string bigErr));
        Assert.Contains("2 MB", bigErr);
    }

    [Fact]
    public void BuildRemoteRequest_AddsDefaultsExpandsEnvAndFiltersHeaders()
    {
        var headers = new List<KeyValuePair<string, string>>
        {
            new("Authorization", "Bearer ${API_TOKEN}"),
            new("X-Unknown", "prefix-${MISSING_VAR}-suffix"),
            new("X-Empty", "   "),
            new("X-Bad\nName", "value"),
            new("X-Bad-Value", "line1\r\nInjected: 1"),
            new("Content-Type", "text/plain"),
            new("accept", "text/plain"),
            new("Mcp-Session-Id", "custom-session"),
            new("X-Dup", "first"),
            new("x-dup", "second"),
            new("X-Expanded", "${EXPANDS_TO_NEWLINE}"),
        };
        var spec = McpProtocol.BuildRemoteRequest(
            RemoteServer(headers, "  https://mcp.example.com/mcp  "),
            "{\"jsonrpc\":\"2.0\"}",
            "sess-123",
            name => name switch
            {
                "API_TOKEN" => "secret-1",
                "MISSING_VAR" => null,
                "EXPANDS_TO_NEWLINE" => "bad\nvalue",
                _ => null,
            });

        Assert.Equal("POST", spec.Method);
        Assert.Equal("https://mcp.example.com/mcp", spec.Url);
        Assert.Equal("{\"jsonrpc\":\"2.0\"}", spec.Body);

        var dict = spec.Headers.ToDictionary(h => h.Key, h => h.Value, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("application/json", dict["Content-Type"]);
        Assert.Equal("application/json, text/event-stream", dict["Accept"]);
        Assert.Equal("sess-123", dict["Mcp-Session-Id"]);
        Assert.Equal("Bearer secret-1", dict["Authorization"]);
        Assert.Equal("prefix-${MISSING_VAR}-suffix", dict["X-Unknown"]);
        Assert.Equal("first", dict["X-Dup"]);
        Assert.False(dict.ContainsKey("X-Empty"));
        Assert.False(dict.ContainsKey("X-Bad\nName"));
        Assert.False(dict.ContainsKey("X-Bad-Value"));
        Assert.False(dict.ContainsKey("X-Expanded"));
        Assert.DoesNotContain(spec.Headers, h => h.Value.Contains('\n') || h.Value.Contains('\r'));
        Assert.DoesNotContain(spec.Headers, h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) && h.Value != "application/json");
        Assert.DoesNotContain(spec.Headers, h => h.Key.Equals("Accept", StringComparison.OrdinalIgnoreCase) && h.Value != "application/json, text/event-stream");

        // 请求头数量上限 32（含默认的 2 个 + Session）
        var manyHeaders = Enumerable.Range(0, 80)
            .Select(i => new KeyValuePair<string, string>("X-H" + i, "v" + i))
            .ToList();
        var capped = McpProtocol.BuildRemoteRequest(RemoteServer(manyHeaders), "{}", "s1", null);
        Assert.True(capped.Headers.Count <= 3 + McpProtocol.MaxHttpHeaders);
        Assert.Equal(3 + McpProtocol.MaxHttpHeaders, capped.Headers.Count);

        // 非法 session id 被忽略
        var badSession = McpProtocol.BuildRemoteRequest(RemoteServer(), "{}", "bad\nsession", null);
        Assert.DoesNotContain(badSession.Headers, h => h.Key == "Mcp-Session-Id");
        var longSession = McpProtocol.BuildRemoteRequest(RemoteServer(), "{}", new string('s', 300), null);
        Assert.DoesNotContain(longSession.Headers, h => h.Key == "Mcp-Session-Id");

        // 空服务器 / 无自定义头时仅返回默认头
        var minimal = McpProtocol.BuildRemoteRequest(RemoteServer(), "body");
        Assert.Equal(2, minimal.Headers.Count);
        Assert.Equal("application/json", minimal.Headers[0].Value);
        Assert.Equal("application/json, text/event-stream", minimal.Headers[1].Value);
        var nullServer = McpProtocol.BuildRemoteRequest(null, "body");
        Assert.Equal(string.Empty, nullServer.Url);
        Assert.Equal(2, nullServer.Headers.Count);

        // 超长请求头值被裁剪到上限
        var longValue = McpProtocol.BuildRemoteRequest(RemoteServer([new("X-Long", new string('v', 3000))]), "{}");
        Assert.Equal(McpProtocol.MaxHttpHeaderValueChars, longValue.Headers.Single(h => h.Key == "X-Long").Value.Length);
    }

    [Fact]
    public void ExpandEnvVars_LeavesUnknownAndHandlesEdgeCases()
    {
        Func<string, string?> lookup = name => name switch
        {
            "A" => "alpha",
            "B" => "beta",
            "EMPTY" => "",
            "THROW" => throw new InvalidOperationException("boom"),
            _ => null,
        };
        Assert.Equal("alpha-beta", McpProtocol.ExpandEnvVars("${A}-${B}", lookup));
        Assert.Equal("Bearer alpha beta", McpProtocol.ExpandEnvVars("Bearer ${A} ${B}", lookup));
        Assert.Equal("prefix--suffix", McpProtocol.ExpandEnvVars("prefix-${EMPTY}-suffix", lookup));
        Assert.Equal("${MISSING}", McpProtocol.ExpandEnvVars("${MISSING}", lookup));
        Assert.Equal("${THROW}", McpProtocol.ExpandEnvVars("${THROW}", lookup));
        Assert.Equal("$A ${}", McpProtocol.ExpandEnvVars("$A ${}", lookup));
        Assert.Equal("${A", McpProtocol.ExpandEnvVars("${A", lookup));
        Assert.Equal("${BAD NAME}", McpProtocol.ExpandEnvVars("${BAD NAME}", lookup));
        Assert.Equal("plain text", McpProtocol.ExpandEnvVars("plain text", null));
        Assert.Equal("${A}", McpProtocol.ExpandEnvVars("${A}", null));
        Assert.Equal(string.Empty, McpProtocol.ExpandEnvVars(null, lookup));
        Assert.Equal("xalpha", McpProtocol.ExpandEnvVars("x${A}", lookup));
        Assert.Equal("alphaalpha", McpProtocol.ExpandEnvVars("${A}${A}", lookup));
    }

    [Fact]
    public void HttpErrors_DescribeStatusCodesClearly()
    {
        Assert.Contains("302", McpProtocol.DescribeHttpError(302));
        Assert.Contains("重定向", McpProtocol.DescribeHttpError(302));
        Assert.Contains("401", McpProtocol.DescribeHttpError(401));
        Assert.Contains("认证", McpProtocol.DescribeHttpError(401));
        Assert.Contains("403", McpProtocol.DescribeHttpError(403));
        Assert.Contains("404", McpProtocol.DescribeHttpError(404));
        Assert.Contains("URL", McpProtocol.DescribeHttpError(404));
        Assert.Contains("405", McpProtocol.DescribeHttpError(405));
        Assert.Contains("429", McpProtocol.DescribeHttpError(429));
        Assert.Contains("500", McpProtocol.DescribeHttpError(500));
        Assert.Contains("503", McpProtocol.DescribeHttpError(503));
        Assert.Contains("418", McpProtocol.DescribeHttpError(418));
    }

    [Fact]
    public async Task LineReader_HandlesCrlfEmptyOversizedAndCancellation()
    {
        // StringReader 一次可能读出多行：缓冲必须保留剩余字符
        var reader = new McpLineReader(new StringReader("first\r\n\nsecond\r\nlast-without-newline"), 64);
        var l1 = await reader.ReadLineAsync(CancellationToken.None);
        Assert.False(l1.Eof);
        Assert.False(l1.Oversized);
        Assert.Equal("first", l1.Line);
        var l2 = await reader.ReadLineAsync(CancellationToken.None);
        Assert.Equal(string.Empty, l2.Line);
        Assert.False(l2.Eof);
        var l3 = await reader.ReadLineAsync(CancellationToken.None);
        Assert.Equal("second", l3.Line);
        var l4 = await reader.ReadLineAsync(CancellationToken.None);
        Assert.Equal("last-without-newline", l4.Line);
        Assert.False(l4.Eof);
        var eof = await reader.ReadLineAsync(CancellationToken.None);
        Assert.True(eof.Eof);
        var eofAgain = await reader.ReadLineAsync(CancellationToken.None);
        Assert.True(eofAgain.Eof);

        // 超长行被丢弃并标记 Oversized，后续行仍可读取
        string huge = new string('h', 200);
        var limited = new McpLineReader(new StringReader("ok\n" + huge + "\nafter\n"), 32);
        Assert.Equal("ok", (await limited.ReadLineAsync(CancellationToken.None)).Line);
        var over = await limited.ReadLineAsync(CancellationToken.None);
        Assert.False(over.Eof);
        Assert.True(over.Oversized);
        Assert.Equal(string.Empty, over.Line);
        var after = await limited.ReadLineAsync(CancellationToken.None);
        Assert.Equal("after", after.Line);
        Assert.False(after.Oversized);
        Assert.True((await limited.ReadLineAsync(CancellationToken.None)).Eof);

        // 行恰好等于上限不算超长，上限 +1 算超长
        var exact = new McpLineReader(new StringReader(new string('a', 32) + "\n" + new string('b', 33) + "\n"), 32);
        var exactLine = await exact.ReadLineAsync(CancellationToken.None);
        Assert.False(exactLine.Oversized);
        Assert.Equal(32, exactLine.Line.Length);
        var overLine = await exact.ReadLineAsync(CancellationToken.None);
        Assert.True(overLine.Oversized);

        // 已取消的令牌抛出 OperationCanceledException
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var canceledReader = new McpLineReader(new StringReader("line\n"), 32);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceledReader.ReadLineAsync(cts.Token));

        // 空读者立即 EOF
        var empty = new McpLineReader(new StringReader(string.Empty), 32);
        Assert.True((await empty.ReadLineAsync(CancellationToken.None)).Eof);
        var nullReader = new McpLineReader(null, 32);
        Assert.True((await nullReader.ReadLineAsync(CancellationToken.None)).Eof);
    }

    [Fact]
    public void Builders_ListRequests_ForResourcesAndPrompts()
    {
        Assert.Equal(
            "{\"jsonrpc\":\"2.0\",\"id\":12,\"method\":\"resources/list\",\"params\":{}}",
            McpProtocol.ResourcesListRequest(12));
        Assert.Equal(
            "{\"jsonrpc\":\"2.0\",\"id\":13,\"method\":\"resources/list\",\"params\":{\"cursor\":\"res-1\"}}",
            McpProtocol.ResourcesListRequest(13, "res-1"));
        Assert.Equal(
            "{\"jsonrpc\":\"2.0\",\"id\":14,\"method\":\"prompts/list\",\"params\":{}}",
            McpProtocol.PromptsListRequest(14));
        Assert.Equal(
            "{\"jsonrpc\":\"2.0\",\"id\":15,\"method\":\"prompts/list\",\"params\":{\"cursor\":\"p-1\"}}",
            McpProtocol.PromptsListRequest(15, "p-1"));

        // 非法游标被忽略，引号正确转义
        Assert.Equal(
            "{\"jsonrpc\":\"2.0\",\"id\":16,\"method\":\"resources/list\",\"params\":{}}",
            McpProtocol.ResourcesListRequest(16, "bad\ncursor"));
        Assert.Equal(
            "{\"jsonrpc\":\"2.0\",\"id\":17,\"method\":\"prompts/list\",\"params\":{}}",
            McpProtocol.PromptsListRequest(17, new string('c', McpProtocol.MaxCursorChars + 1)));
        using (var doc = JsonDocument.Parse(McpProtocol.PromptsListRequest(18, "a\"b\\c")))
        {
            var root = doc.RootElement;
            Assert.Equal("prompts/list", root.GetProperty("method").GetString());
            Assert.Equal("a\"b\\c", root.GetProperty("params").GetProperty("cursor").GetString());
        }

        // 新增常量上限
        Assert.Equal(500, McpProtocol.MaxInstructionsPreviewChars);
        Assert.Equal(5, McpProtocol.MaxResourcePages);
        Assert.Equal(30, McpProtocol.MaxResources);
        Assert.Equal(100, McpProtocol.MaxResourceCount);
        Assert.Equal(5, McpProtocol.MaxPromptPages);
        Assert.Equal(30, McpProtocol.MaxPrompts);
        Assert.Equal(100, McpProtocol.MaxPromptCount);
        Assert.Equal(240, McpProtocol.MaxCapDescriptionChars);
        Assert.Equal(80, McpProtocol.MaxMimeTypeChars);
    }

    [Fact]
    public void ParseInitializeResult_CapturesResourcesPromptsCapabilitiesAndInstructions()
    {
        string longInstructions = " line1\n" + new string('i', 900) + "\u0001 ";
        string json = "{\"protocolVersion\":\"2024-11-05\",\"capabilities\":{\"tools\":{},\"resources\":{\"subscribe\":true,\"listChanged\":true},\"prompts\":true}," +
                      "\"serverInfo\":{\"name\":\"ctx\",\"version\":\"2.0\"},\"instructions\":\"" + longInstructions.Replace("\n", "\\n").Replace("\u0001", "\\u0001") + "\"}";
        Assert.True(McpProtocol.TryParseInitializeResult(json, out var info));
        Assert.True(info.HasToolsCapability);
        Assert.True(info.HasResourcesCapability);
        Assert.True(info.HasPromptsCapability);
        Assert.True(info.Capabilities.Tools);
        Assert.True(info.Capabilities.Resources);
        Assert.True(info.Capabilities.Prompts);
        Assert.True(info.Capabilities.Any);
        Assert.DoesNotContain('\u0001', info.InstructionsPreview);
        Assert.DoesNotContain('\n', info.InstructionsPreview);
        Assert.True(info.InstructionsPreview.Length <= McpProtocol.MaxInstructionsPreviewChars);
        Assert.EndsWith("…", info.InstructionsPreview);

        // 未声明 / false / 非对象非 true 的能力值均视为未声明
        Assert.True(McpProtocol.TryParseInitializeResult(
            "{\"capabilities\":{\"tools\":false,\"resources\":null,\"prompts\":\"yes\"}}", out var offInfo));
        Assert.False(offInfo.HasToolsCapability);
        Assert.False(offInfo.HasResourcesCapability);
        Assert.False(offInfo.HasPromptsCapability);
        Assert.False(offInfo.Capabilities.Any);

        Assert.True(McpProtocol.TryParseInitializeResult("{\"capabilities\":[1,2]}", out var arrayCaps));
        Assert.False(arrayCaps.Capabilities.Any);

        Assert.True(McpProtocol.TryParseInitializeResult("{\"capabilities\":{\"resources\":true}}", out var resOnly));
        Assert.True(resOnly.HasResourcesCapability);
        Assert.False(resOnly.HasToolsCapability);
        Assert.False(resOnly.HasPromptsCapability);
    }

    [Fact]
    public void ParseResourcesListResult_SanitizesClipsAndSkipsMalformed()
    {
        string longUri = "file:///" + new string('u', 400);
        string longDesc = "  read\n  file\u0001 " + new string('d', 600);
        string longMime = "text/" + new string('m', 200);
        string longTitle = new string('t', 200);
        string json = "{\"resources\":[" +
                      "{\"uri\":\"file:///a.txt\",\"name\":\" a\\u0001.txt \",\"title\":\"" + longTitle + "\",\"description\":\"" + longDesc.Replace("\n", "\\n").Replace("\u0001", "\\u0001") + "\",\"mimeType\":\" text/plain \"}," +
                      "{\"uri\":\"file:///no-name\"}," +
                      "{\"name\":\"missing-uri\"}," +
                      "{\"uri\":\"\",\"name\":\"empty-uri\"}," +
                      "{\"uri\":\"file:///a.txt\",\"name\":\"duplicate\"}," +
                      "42," +
                      "{\"uri\":\"" + longUri + "\",\"name\":\"" + longTitle + "\",\"mimeType\":\"" + longMime + "\"}" +
                      "],\"nextCursor\":\"res-p2\"}";
        Assert.True(McpProtocol.TryParseResourcesListResult(json, out var page));
        Assert.Equal("res-p2", page.NextCursor);
        Assert.Equal(3, page.Resources.Count);

        var first = page.Resources[0];
        Assert.Equal("file:///a.txt", first.Uri);
        Assert.Equal("a .txt", first.Name);
        Assert.Equal(McpProtocol.MaxCapTitleChars, first.Title.Length);
        Assert.EndsWith("…", first.Title);
        Assert.StartsWith("read file ", first.Description);
        Assert.EndsWith("…", first.Description);
        Assert.DoesNotContain('\u0001', first.Description);
        Assert.Equal(McpProtocol.MaxCapDescriptionChars, first.Description.Length);
        Assert.Equal("text/plain", first.MimeType);

        var fallback = page.Resources[1];
        Assert.Equal("file:///no-name", fallback.Uri);
        Assert.Equal("file:///no-name", fallback.Name);
        Assert.Equal(string.Empty, fallback.Description);

        var clipped = page.Resources[2];
        Assert.True(clipped.Uri.Length <= McpProtocol.MaxResourceUriChars);
        Assert.EndsWith("…", clipped.Uri);
        Assert.True(clipped.Name.Length <= McpProtocol.MaxCapNameChars);
        Assert.True(clipped.MimeType.Length <= McpProtocol.MaxMimeTypeChars);
        Assert.EndsWith("…", clipped.MimeType);

        // 空数组合法；非法 nextCursor 丢弃以停止分页
        Assert.True(McpProtocol.TryParseResourcesListResult("{\"resources\":[]}", out var emptyPage));
        Assert.Empty(emptyPage.Resources);
        Assert.Equal(string.Empty, emptyPage.NextCursor);
        Assert.True(McpProtocol.TryParseResourcesListResult("{\"resources\":[],\"nextCursor\":\"bad\\ncursor\"}", out var badCursor));
        Assert.Equal(string.Empty, badCursor.NextCursor);
        Assert.True(McpProtocol.TryParseResourcesListResult("{\"resources\":[],\"nextCursor\":\"" + new string('c', McpProtocol.MaxCursorChars + 1) + "\"}", out var longCursor));
        Assert.Equal(string.Empty, longCursor.NextCursor);
        Assert.True(McpProtocol.TryParseResourcesListResult("{\"resources\":[],\"nextCursor\":42}", out var numericCursor));
        Assert.Equal(string.Empty, numericCursor.NextCursor);

        // 缺 resources / 类型错误 / 非 JSON 均无效
        Assert.False(McpProtocol.TryParseResourcesListResult("{\"nextCursor\":\"x\"}", out _));
        Assert.False(McpProtocol.TryParseResourcesListResult("{\"resources\":{}}", out _));
        Assert.False(McpProtocol.TryParseResourcesListResult("{\"resources\":\"x\"}", out _));
        Assert.False(McpProtocol.TryParseResourcesListResult("[1]", out _));
        Assert.False(McpProtocol.TryParseResourcesListResult("garbage", out _));
        Assert.False(McpProtocol.TryParseResourcesListResult(null, out _));

        // 单页资源数量上限 100
        var many = new StringBuilder("{\"resources\":[");
        for (int i = 0; i < McpProtocol.MaxResourceCount + 15; i++)
        {
            if (i > 0) many.Append(',');
            many.Append("{\"uri\":\"file:///r").Append(i).Append("\"}");
        }
        many.Append("]}");
        Assert.True(McpProtocol.TryParseResourcesListResult(many.ToString(), out var capped));
        Assert.Equal(McpProtocol.MaxResourceCount, capped.Resources.Count);
    }

    [Fact]
    public void ParsePromptsListResult_CountsArgumentsSanitizesAndCaps()
    {
        string longDesc = "  prompt\n desc\u0002 " + new string('d', 600);
        string longTitle = new string('t', 200);
        var manyArgs = new StringBuilder("{\"prompts\":[{\"name\":\"too-many\",\"arguments\":[");
        for (int i = 0; i < McpProtocol.MaxPromptArgs + 20; i++)
        {
            if (i > 0) manyArgs.Append(',');
            manyArgs.Append("{\"name\":\"a").Append(i).Append("\"}");
        }
        manyArgs.Append("]}]}");
        Assert.True(McpProtocol.TryParsePromptsListResult(manyArgs.ToString(), out var manyPage));
        Assert.Equal(McpProtocol.MaxPromptArgs, manyPage.Prompts[0].ArgumentsCount);

        string json = "{\"prompts\":[" +
                      "{\"name\":\" review \",\"title\":\"" + longTitle + "\",\"description\":\"" + longDesc.Replace("\n", "\\n").Replace("\u0002", "\\u0002") + "\",\"arguments\":[{\"name\":\"a\"},{\"name\":\"b\"},\"skip\"]}," +
                      "{\"name\":\"no-args\"}," +
                      "{\"name\":\"\"}," +
                      "{\"name\":\"review\",\"description\":\"duplicate\"}," +
                      "{\"name\":\"bad-args\",\"arguments\":\"nope\"}," +
                      "42" +
                      "],\"nextCursor\":\"prompt-p2\"}";
        Assert.True(McpProtocol.TryParsePromptsListResult(json, out var page));
        Assert.Equal("prompt-p2", page.NextCursor);
        Assert.Equal(3, page.Prompts.Count);

        var first = page.Prompts[0];
        Assert.Equal("review", first.Name);
        Assert.Equal(McpProtocol.MaxCapTitleChars, first.Title.Length);
        Assert.EndsWith("…", first.Title);
        Assert.Equal(2, first.ArgumentsCount);
        Assert.DoesNotContain('\u0002', first.Description);
        Assert.DoesNotContain('\n', first.Description);
        Assert.True(first.Description.Length <= McpProtocol.MaxCapDescriptionChars);
        Assert.EndsWith("…", first.Description);

        Assert.Equal("no-args", page.Prompts[1].Name);
        Assert.Equal(0, page.Prompts[1].ArgumentsCount);
        Assert.Equal("bad-args", page.Prompts[2].Name);
        Assert.Equal(0, page.Prompts[2].ArgumentsCount);

        Assert.True(McpProtocol.TryParsePromptsListResult("{\"prompts\":[]}", out var emptyPage));
        Assert.Empty(emptyPage.Prompts);
        Assert.Equal(string.Empty, emptyPage.NextCursor);
        Assert.True(McpProtocol.TryParsePromptsListResult("{\"prompts\":[],\"nextCursor\":\"bad\\ncursor\"}", out var badCursor));
        Assert.Equal(string.Empty, badCursor.NextCursor);
        Assert.True(McpProtocol.TryParsePromptsListResult("{\"prompts\":[],\"nextCursor\":\"" + new string('c', McpProtocol.MaxCursorChars + 1) + "\"}", out var longCursor));
        Assert.Equal(string.Empty, longCursor.NextCursor);

        Assert.False(McpProtocol.TryParsePromptsListResult("{\"nextCursor\":\"x\"}", out _));
        Assert.False(McpProtocol.TryParsePromptsListResult("{\"prompts\":{}}", out _));
        Assert.False(McpProtocol.TryParsePromptsListResult("{\"prompts\":null}", out _));
        Assert.False(McpProtocol.TryParsePromptsListResult("[1]", out _));
        Assert.False(McpProtocol.TryParsePromptsListResult("garbage", out _));
        Assert.False(McpProtocol.TryParsePromptsListResult(null, out _));

        var many = new StringBuilder("{\"prompts\":[");
        for (int i = 0; i < McpProtocol.MaxPromptCount + 15; i++)
        {
            if (i > 0) many.Append(',');
            many.Append("{\"name\":\"p").Append(i).Append("\"}");
        }
        many.Append("]}");
        Assert.True(McpProtocol.TryParsePromptsListResult(many.ToString(), out var capped));
        Assert.Equal(McpProtocol.MaxPromptCount, capped.Prompts.Count);
    }

    [Fact]
    public void AccumulateResourcesAndPrompts_DedupAndCapTotalsAndDisplay()
    {
        var resCollected = new List<McpResourceInfo>();
        var resSeen = new HashSet<string>(StringComparer.Ordinal);
        int resTotal = 0;
        Assert.Equal(2, McpProtocol.AccumulateResources(
            [new McpResourceInfo("u1", " one "), new McpResourceInfo("u2", "")], resCollected, resSeen, ref resTotal));
        Assert.Equal(1, McpProtocol.AccumulateResources(
            [new McpResourceInfo("u1", "again"), new McpResourceInfo("u3", "three", "Title", " desc ", " text/plain "), new McpResourceInfo("", "skip")],
            resCollected, resSeen, ref resTotal));
        Assert.Equal(3, resTotal);
        Assert.Equal(["u1", "u2", "u3"], resCollected.Select(r => r.Uri).ToArray());
        Assert.Equal("one", resCollected[0].Name);
        Assert.Equal("u2", resCollected[1].Name);
        Assert.Equal("text/plain", resCollected[2].MimeType);
        Assert.Equal(0, McpProtocol.AccumulateResources(null, resCollected, resSeen, ref resTotal));

        // 5 页 × 30 个资源：第 4 页达到 100 上限提前停止，展示仅保留前 30 个
        var manyRes = new List<McpResourceInfo>();
        var manyResSeen = new HashSet<string>(StringComparer.Ordinal);
        int manyResTotal = 0;
        int resPages = 0;
        for (int page = 0; page < McpProtocol.MaxResourcePages; page++)
        {
            var pageItems = new List<McpResourceInfo>();
            for (int i = 0; i < 30; i++) pageItems.Add(new McpResourceInfo("file:///u" + page + "-" + i, "r" + i));
            resPages++;
            McpProtocol.AccumulateResources(pageItems, manyRes, manyResSeen, ref manyResTotal, McpProtocol.MaxResources, McpProtocol.MaxResourceCount);
            if (manyResTotal >= McpProtocol.MaxResourceCount) break;
        }
        Assert.Equal(4, resPages);
        Assert.Equal(McpProtocol.MaxResourceCount, manyResTotal);
        Assert.Equal(McpProtocol.MaxResources, manyRes.Count);
        Assert.Equal("file:///u0-0", manyRes[0].Uri);
        Assert.Equal("file:///u0-29", manyRes[29].Uri);

        var promptCollected = new List<McpPromptInfo>();
        var promptSeen = new HashSet<string>(StringComparer.Ordinal);
        int promptTotal = 0;
        Assert.Equal(2, McpProtocol.AccumulatePrompts(
            [new McpPromptInfo("p1", " T ", " d ", 999), new McpPromptInfo("p2", "", "", -3)], promptCollected, promptSeen, ref promptTotal));
        Assert.Equal(1, McpProtocol.AccumulatePrompts(
            [new McpPromptInfo("p1", "dup"), new McpPromptInfo("p3", "", "", 1), new McpPromptInfo(" ", "skip")],
            promptCollected, promptSeen, ref promptTotal));
        Assert.Equal(3, promptTotal);
        Assert.Equal(["p1", "p2", "p3"], promptCollected.Select(p => p.Name).ToArray());
        Assert.Equal(McpProtocol.MaxPromptArgs, promptCollected[0].ArgumentsCount);
        Assert.Equal(0, promptCollected[1].ArgumentsCount);
        Assert.Equal(0, McpProtocol.AccumulatePrompts(null, promptCollected, promptSeen, ref promptTotal));

        var manyPrompts = new List<McpPromptInfo>();
        var manyPromptSeen = new HashSet<string>(StringComparer.Ordinal);
        int manyPromptTotal = 0;
        int promptPages = 0;
        for (int page = 0; page < McpProtocol.MaxPromptPages; page++)
        {
            var pageItems = new List<McpPromptInfo>();
            for (int i = 0; i < 30; i++) pageItems.Add(new McpPromptInfo("p" + page + "-" + i, "", "", 1));
            promptPages++;
            McpProtocol.AccumulatePrompts(pageItems, manyPrompts, manyPromptSeen, ref manyPromptTotal, McpProtocol.MaxPrompts, McpProtocol.MaxPromptCount);
            if (manyPromptTotal >= McpProtocol.MaxPromptCount) break;
        }
        Assert.Equal(4, promptPages);
        Assert.Equal(McpProtocol.MaxPromptCount, manyPromptTotal);
        Assert.Equal(McpProtocol.MaxPrompts, manyPrompts.Count);
    }

    [Fact]
    public void ResultModels_ExtendedCapabilitiesDefaultsSanitizeAndFormat()
    {
        // 旧签名调用保持兼容：能力 / 资源 / 提示 / 说明均为空默认值
        var legacy = McpProtocol.CreateSuccess("s", "local", "2024-11-05", "demo", "1.0",
            [new McpToolInfo("t1", "d1"), new McpToolInfo("t2", "d2")], 2, 0, 10, DateTimeOffset.Now);
        Assert.Equal(McpServerCapabilities.None, legacy.Capabilities);
        Assert.Empty(legacy.ResourceItems);
        Assert.Empty(legacy.PromptItems);
        Assert.Empty(legacy.NoteItems);
        Assert.False(legacy.HasNotes);
        Assert.Equal(0, legacy.PromptsCount);
        Assert.Equal(0, legacy.ResourcePages);
        Assert.Equal(0, legacy.PromptPages);
        Assert.Equal(string.Empty, legacy.ServerInstructions);
        Assert.False(legacy.ResourcesTruncated);
        Assert.False(legacy.PromptsTruncated);
        Assert.Equal("工具 2 · 资源 0 · 提示 0", McpProtocol.CapabilitySummary(legacy));
        Assert.Equal("正常 · 2 工具", McpProtocol.ProbeBadgeText(legacy));

        // 完整调用：去重裁剪、计数夹取、页数夹取、说明清洗裁剪、局部说明清洗去重
        var caps = new McpServerCapabilities(true, true, true);
        var resources = Enumerable.Range(0, 40).Select(i => new McpResourceInfo(" file:///r" + i + " ", " r" + i + " ", "", "d", "text/plain")).ToList();
        resources.Add(new McpResourceInfo("file:///r0", "dup"));
        resources.Add(new McpResourceInfo("", "missing"));
        var prompts = Enumerable.Range(0, 40).Select(i => new McpPromptInfo(" p" + i + " ", "", "desc", 1)).ToList();
        prompts.Add(new McpPromptInfo("p0", "dup"));
        prompts.Add(new McpPromptInfo(" ", "missing"));
        var notes = new List<string> { " resources/list 不受支持：Method not found ", "resources/list 不受支持：Method not found", "", "  " };
        for (int i = 0; i < 10; i++) notes.Add("note-" + i + " " + new string('n', 300) + "\u0001");
        var rich = McpProtocol.CreateSuccess(" rich ", "remote", "2024-11-05", " rich srv ", "2.0",
            [new McpToolInfo("t", "d")], 1, 999, 20, DateTimeOffset.Now,
            caps,
            "  server\n instructions " + new string('i', 900) + "\u0001",
            999,
            resources,
            prompts,
            99,
            99,
            notes);
        Assert.Equal(caps, rich.Capabilities);
        Assert.True(rich.Capabilities.Any);
        Assert.Equal(McpProtocol.MaxResources, rich.ResourceItems.Count);
        Assert.Equal(McpProtocol.MaxResourceCount, rich.ResourcesCount);
        Assert.True(rich.ResourcesTruncated);
        Assert.Equal(McpProtocol.MaxPrompts, rich.PromptItems.Count);
        Assert.Equal(McpProtocol.MaxPromptCount, rich.PromptsCount);
        Assert.True(rich.PromptsTruncated);
        Assert.Equal(McpProtocol.MaxResourcePages, rich.ResourcePages);
        Assert.Equal(McpProtocol.MaxPromptPages, rich.PromptPages);
        Assert.DoesNotContain('\n', rich.ServerInstructions);
        Assert.DoesNotContain('\u0001', rich.ServerInstructions);
        Assert.True(rich.ServerInstructions.Length <= McpProtocol.MaxInstructionsPreviewChars);
        Assert.EndsWith("…", rich.ServerInstructions);
        Assert.Equal(McpProtocol.MaxNotes, rich.NoteItems.Count);
        Assert.True(rich.HasNotes);
        Assert.Equal("resources/list 不受支持：Method not found", rich.NoteItems[0]);
        foreach (string note in rich.NoteItems)
        {
            Assert.True(note.Length <= McpProtocol.MaxNoteChars);
            Assert.DoesNotContain('\u0001', note);
        }
        Assert.Equal("工具 1 · 资源 100 · 提示 100", McpProtocol.CapabilitySummary(rich));
        Assert.Contains("100 个资源", McpProtocol.ToastText(rich));
        Assert.Contains("100 个提示", McpProtocol.ToastText(rich));
        Assert.Contains("部分能力不可用", McpProtocol.ToastText(rich));
        Assert.Contains("工具 1", McpProtocol.CapabilitySummary(rich));

        // 失败 / 空结果的能力摘要为空；失败结果保留空列表语义
        var failed = McpProtocol.CreateFailure("s", "local", McpProbeStatus.Error, "boom", 5, DateTimeOffset.Now);
        Assert.Empty(failed.ResourceItems);
        Assert.Empty(failed.PromptItems);
        Assert.Empty(failed.NoteItems);
        Assert.Equal(McpProtocol.MaxResourceCount, McpProtocol.CreateFailure("s", "local", McpProbeStatus.Error, "x", 5, DateTimeOffset.Now, resourcesCount: 999).ResourcesCount);
        Assert.Equal(string.Empty, McpProtocol.CapabilitySummary(failed));
        Assert.Equal(string.Empty, McpProtocol.CapabilitySummary(null));
        Assert.Equal(string.Empty, McpProtocol.CapabilitySummary(McpProtocol.DisabledResult("s", "local", DateTimeOffset.Now)));
        Assert.Equal(string.Empty, McpProtocol.CapabilitySummary(McpProtocol.TimeoutResult("s", "local", 6000, DateTimeOffset.Now)));
    }
}
