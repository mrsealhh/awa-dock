using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class McpReadTests
{
    static string Q(string s) => JsonSerializer.Serialize(s);

    [Fact]
    public void Builders_ResourcesReadAndPromptsGet_ProduceValidJsonRpc()
    {
        string read = McpProtocol.ResourcesReadRequest(7, "file:///a b\"c.txt");
        using (var doc = JsonDocument.Parse(read))
        {
            var root = doc.RootElement;
            Assert.Equal("2.0", root.GetProperty("jsonrpc").GetString());
            Assert.Equal(7, root.GetProperty("id").GetInt32());
            Assert.Equal("resources/read", root.GetProperty("method").GetString());
            Assert.Equal("file:///a b\"c.txt", root.GetProperty("params").GetProperty("uri").GetString());
        }

        // 无参数时省略 arguments；有参数时按名称排序、过滤空名、裁剪超长值
        string plain = McpProtocol.PromptsGetRequest(8, " review ");
        Assert.Equal(
            "{\"jsonrpc\":\"2.0\",\"id\":8,\"method\":\"prompts/get\",\"params\":{\"name\":\"review\"}}",
            plain);

        var args = new Dictionary<string, string>
        {
            ["zeta"] = "z",
            ["alpha"] = "a\"b\\c",
            ["empty"] = "",
            [" "] = "skip",
        };
        string withArgs = McpProtocol.PromptsGetRequest(9, "review", args);
        using (var doc = JsonDocument.Parse(withArgs))
        {
            var root = doc.RootElement;
            Assert.Equal("prompts/get", root.GetProperty("method").GetString());
            var p = root.GetProperty("params");
            Assert.Equal("review", p.GetProperty("name").GetString());
            var a = p.GetProperty("arguments");
            Assert.Equal("a\"b\\c", a.GetProperty("alpha").GetString());
            Assert.Equal("", a.GetProperty("empty").GetString());
            Assert.Equal("z", a.GetProperty("zeta").GetString());
            Assert.False(a.TryGetProperty(" ", out _));
            // 输出顺序按 key 排序：alpha, empty, zeta
            var keys = new List<string>();
            foreach (var prop in a.EnumerateObject()) keys.Add(prop.Name);
            Assert.Equal(["alpha", "empty", "zeta"], keys);
        }

        var longArgs = new Dictionary<string, string>();
        for (int i = 0; i < McpProtocol.MaxPromptGetArguments + 10; i++) longArgs["k" + i] = "v";
        longArgs["big"] = new string('x', McpProtocol.MaxPromptArgumentValueChars + 20);
        using (var doc = JsonDocument.Parse(McpProtocol.PromptsGetRequest(10, "too-many", longArgs)))
        {
            var a = doc.RootElement.GetProperty("params").GetProperty("arguments");
            int count = 0;
            foreach (var prop in a.EnumerateObject()) count++;
            Assert.Equal(McpProtocol.MaxPromptGetArguments, count);
        }

        var single = new Dictionary<string, string> { ["big"] = new string('x', McpProtocol.MaxPromptArgumentValueChars + 20) };
        using (var doc = JsonDocument.Parse(McpProtocol.PromptsGetRequest(11, "one", single)))
        {
            Assert.Equal(McpProtocol.MaxPromptArgumentValueChars, doc.RootElement.GetProperty("params").GetProperty("arguments").GetProperty("big").GetString()!.Length);
        }
    }

    [Fact]
    public void ParseResourcesReadResult_TextContentSanitizesAndClips()
    {
        string longText = " line1\nline2 " + new string('x', McpProtocol.MaxResourceContentChars + 100);
        string json = "{\"contents\":[" +
                      "{\"uri\":\"file:///a.txt\",\"mimeType\":\"text/plain\",\"text\":" + Q(longText) + "}," +
                      "{\"uri\":\"file:///b.json\",\"text\":\"{\\\"ok\\\":true}\"}," +
                      "42," +
                      "{\"uri\":\"file:///empty.txt\",\"text\":\"\"}," +
                      "{\"uri\":\"file:///neither\"}" +
                      "]}";
        Assert.True(McpProtocol.TryParseResourcesReadResult(json, out var result));
        Assert.True(result.IsOk);
        Assert.Equal(4, result.Items.Count);

        var first = result.Items[0];
        Assert.Equal("file:///a.txt", first.Uri);
        Assert.Equal("text/plain", first.MimeType);
        Assert.False(first.IsBinary);
        Assert.True(first.IsTruncated);
        Assert.Equal(McpProtocol.MaxResourceContentChars, first.Text.Length);
        Assert.StartsWith(" line1\nline2 ", first.Text);
        Assert.Equal(Encoding.UTF8.GetByteCount(longText), first.Size);
        Assert.True(first.IsOk);

        var second = result.Items[1];
        Assert.Equal("{\"ok\":true}", second.Text);
        Assert.Equal(string.Empty, second.MimeType);
        Assert.False(second.IsTruncated);
        Assert.Equal("", result.Items[2].Text);
        Assert.False(result.Items[2].IsTruncated);

        var neither = result.Items[3];
        Assert.False(neither.IsOk);
        Assert.Contains("缺少 text 或 blob", neither.Error);

        // 空 contents 合法；非法结构返回 false
        Assert.True(McpProtocol.TryParseResourcesReadResult("{\"contents\":[]}", out var empty));
        Assert.True(empty.IsOk);
        Assert.Empty(empty.Items);
        Assert.False(McpProtocol.TryParseResourcesReadResult("{\"resources\":[]}", out _));
        Assert.False(McpProtocol.TryParseResourcesReadResult("{\"contents\":{}}", out _));
        Assert.False(McpProtocol.TryParseResourcesReadResult("[]", out _));
        Assert.False(McpProtocol.TryParseResourcesReadResult("garbage", out _));
        Assert.False(McpProtocol.TryParseResourcesReadResult(null, out _));
    }

    [Fact]
    public void ParseResourcesReadResult_BlobDecodesTextBinaryAndErrors()
    {
        string textBytes = Convert.ToBase64String(Encoding.UTF8.GetBytes("hello 世界"));
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x01, 0x02];
        string pngB64 = Convert.ToBase64String(png);
        string json = "{\"contents\":[" +
                      "{\"uri\":\"blob://text\",\"mimeType\":\"text/plain\",\"blob\":" + Q(textBytes) + "}," +
                      "{\"uri\":\"blob://img\",\"mimeType\":\"image/png\",\"blob\":" + Q(pngB64) + "}," +
                      "{\"uri\":\"blob://bad\",\"mimeType\":\"application/octet-stream\",\"blob\":\"%%%not-base64%%%\"}," +
                      "{\"uri\":\"blob://ws\",\"blob\":" + Q("aGVs\nbG8=") + "}" +
                      "]}";
        Assert.True(McpProtocol.TryParseResourcesReadResult(json, out var result));
        Assert.Equal(4, result.Items.Count);

        var text = result.Items[0];
        Assert.True(text.IsOk);
        Assert.False(text.IsBinary);
        Assert.Equal("hello 世界", text.Text);
        Assert.Equal(Encoding.UTF8.GetByteCount("hello 世界"), text.Size);
        Assert.False(text.IsTruncated);

        var binary = result.Items[1];
        Assert.True(binary.IsOk);
        Assert.True(binary.IsBinary);
        Assert.Equal(string.Empty, binary.Text);
        Assert.Equal(png.Length, binary.Size);
        Assert.False(binary.IsTruncated);

        var bad = result.Items[2];
        Assert.False(bad.IsOk);
        Assert.True(bad.IsBinary);
        Assert.Contains("base64", bad.Error);

        var ws = result.Items[3];
        Assert.True(ws.IsOk);
        Assert.Equal("hello", ws.Text);
        Assert.False(ws.IsBinary);
    }

    [Fact]
    public void ParseResourcesReadResult_BlobCapsPreviewAndMarksTruncated()
    {
        byte[] large = Encoding.UTF8.GetBytes(new string('a', 200 * 1024));
        string b64 = Convert.ToBase64String(large);
        string json = "{\"contents\":[{\"uri\":\"blob://large\",\"mimeType\":\"text/plain\",\"blob\":" + Q(b64) + "}]}";
        Assert.True(McpProtocol.TryParseResourcesReadResult(json, out var result));
        var item = Assert.Single(result.Items);
        Assert.True(item.IsOk);
        Assert.True(item.IsTruncated);
        Assert.False(item.IsBinary);
        Assert.Equal(large.Length, item.Size);
        Assert.True(item.Text.Length <= McpProtocol.MaxResourceContentChars);
        Assert.Equal(McpProtocol.MaxResourceContentChars, item.Text.Length);
        Assert.StartsWith("aaaa", item.Text);
    }

    [Fact]
    public void ParsePromptResult_ParsesMessagesTextAndPlaceholders()
    {
        string json = "{\"description\":\"  demo\\n prompt \\u0001\"," +
                      "\"messages\":[" +
                      "{\"role\":\"user\",\"content\":{\"type\":\"text\",\"text\":\"hello\\nworld\"}}," +
                      "{\"role\":\"assistant\",\"content\":{\"type\":\"image\",\"data\":\"AAAA\",\"mimeType\":\"image/png\"}}," +
                      "{\"role\":\"user\",\"content\":{\"type\":\"resource\",\"resource\":{\"uri\":\"file:///a.md\",\"mimeType\":\"text/markdown\",\"text\":\"# Title\"}}}," +
                      "{\"role\":\"user\",\"content\":{\"type\":\"resource\",\"resource\":{\"uri\":\"file:///bin\",\"mimeType\":\"application/octet-stream\",\"blob\":\"AAAA\"}}}," +
                      "{\"role\":\"assistant\",\"content\":{\"type\":\"resource_link\",\"uri\":\"file:///doc.md\",\"name\":\"Doc\"}}," +
                      "42," +
                      "{\"role\":\"\",\"content\":\"plain string\"}," +
                      "{\"role\":\"tool\"}" +
                      "]}";
        Assert.True(McpProtocol.TryParsePromptResult(json, out var result));
        Assert.True(result.IsOk);
        Assert.DoesNotContain('\n', result.Description);
        Assert.DoesNotContain('\u0001', result.Description);
        Assert.Equal(7, result.MessageItems.Count);

        var first = result.MessageItems[0];
        Assert.Equal("user", first.Role);
        Assert.Equal("text", first.Kind);
        Assert.Equal("hello\nworld", first.Text);

        var image = result.MessageItems[1];
        Assert.Equal("assistant", image.Role);
        Assert.Equal("image", image.Kind);
        Assert.Contains("image/png", image.Text);
        Assert.Contains("无法以文本预览", image.Text);

        var res = result.MessageItems[2];
        Assert.Equal("resource", res.Kind);
        Assert.Equal("# Title", res.Text);

        var resBin = result.MessageItems[3];
        Assert.Contains("file:///bin", resBin.Text);
        Assert.Contains("无文本预览", resBin.Text);

        var link = result.MessageItems[4];
        Assert.Equal("resource_link", link.Kind);
        Assert.Contains("Doc", link.Text);
        Assert.Contains("file:///doc.md", link.Text);

        var plain = result.MessageItems[6];
        Assert.Equal("tool", plain.Role);
        Assert.Equal("text", plain.Kind);
        Assert.Equal("（空内容）", plain.Text);

        Assert.True(McpProtocol.TryParsePromptResult("{\"messages\":[]}", out var empty));
        Assert.True(empty.IsOk);
        Assert.Empty(empty.MessageItems);
        Assert.False(McpProtocol.TryParsePromptResult("{\"description\":\"no messages\"}", out _));
        Assert.False(McpProtocol.TryParsePromptResult("{\"messages\":{}}", out _));
        Assert.False(McpProtocol.TryParsePromptResult("[]", out _));
        Assert.False(McpProtocol.TryParsePromptResult("garbage", out _));
        Assert.False(McpProtocol.TryParsePromptResult(null, out _));
    }

    [Fact]
    public void ParsePromptResult_CapsMessageLengthCountAndTotal()
    {
        string longText = new string('y', McpProtocol.MaxPromptMessageChars + 100);
        string singleJson = "{\"messages\":[{\"role\":\"user\",\"content\":{\"type\":\"text\",\"text\":" + Q(longText) + "}}]}";
        Assert.True(McpProtocol.TryParsePromptResult(singleJson, out var single));
        Assert.True(single.IsTruncated);
        var msg = Assert.Single(single.MessageItems);
        Assert.Equal(McpProtocol.MaxPromptMessageChars, msg.Text.Length);

        var many = new StringBuilder("{\"messages\":[");
        for (int i = 0; i < McpProtocol.MaxPromptMessages + 5; i++)
        {
            if (i > 0) many.Append(',');
            many.Append("{\"role\":\"user\",\"content\":{\"type\":\"text\",\"text\":\"m").Append(i).Append("\"}}");
        }
        many.Append("]}");
        Assert.True(McpProtocol.TryParsePromptResult(many.ToString(), out var manyResult));
        Assert.Equal(McpProtocol.MaxPromptMessages, manyResult.MessageItems.Count);
        Assert.True(manyResult.IsTruncated);

        var total = new StringBuilder("{\"messages\":[");
        string chunk = new string('z', McpProtocol.MaxPromptMessageChars);
        for (int i = 0; i < 5; i++)
        {
            if (i > 0) total.Append(',');
            total.Append("{\"role\":\"assistant\",\"content\":{\"type\":\"text\",\"text\":").Append(Q(chunk)).Append("}}");
        }
        total.Append("]}");
        Assert.True(McpProtocol.TryParsePromptResult(total.ToString(), out var totalResult));
        Assert.True(totalResult.IsTruncated);
        int sum = 0;
        foreach (var m in totalResult.MessageItems) sum += m.Text.Length;
        Assert.True(sum <= McpProtocol.MaxPromptContentChars);
    }

    [Fact]
    public void ParsePromptsListResult_CapturesArgumentMetadata()
    {
        string json = "{\"prompts\":[{\"name\":\"review\",\"arguments\":[" +
                      "{\"name\":\" code \",\"description\":\" source\\n code \",\"required\":true}," +
                      "{\"name\":\"style\",\"required\":false}," +
                      "{\"name\":\"code\",\"description\":\"dup\"}," +
                      "{\"description\":\"no name\"},\"skip\"" +
                      "]}]}";
        Assert.True(McpProtocol.TryParsePromptsListResult(json, out var page));
        var prompt = Assert.Single(page.Prompts);
        Assert.Equal(2, prompt.ArgumentsCount);
        Assert.Equal(2, prompt.ArgumentItems.Count);
        Assert.Equal("code", prompt.ArgumentItems[0].Name);
        Assert.True(prompt.ArgumentItems[0].Required);
        Assert.DoesNotContain('\n', prompt.ArgumentItems[0].Description);
        Assert.Equal("style", prompt.ArgumentItems[1].Name);
        Assert.False(prompt.ArgumentItems[1].Required);

        // 聚合与清洗保留参数元数据
        var collected = new List<McpPromptInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int total = 0;
        Assert.Equal(1, McpProtocol.AccumulatePrompts(page.Prompts, collected, seen, ref total));
        Assert.Equal(2, collected[0].ArgumentItems.Count);

        var success = McpProtocol.CreateSuccess("s", "local", "2024-11-05", "demo", "1.0",
            Array.Empty<McpToolInfo>(), 0, 0, 1, DateTimeOffset.Now,
            prompts: page.Prompts, promptsCount: 1);
        Assert.Equal(2, success.PromptItems[0].ArgumentItems.Count);
        Assert.Equal("code", success.PromptItems[0].ArgumentItems[0].Name);
    }

    [Fact]
    public void RemoteBodySseAndJson_FeedNewResultParsers()
    {
        string readResult = "{\"contents\":[{\"uri\":\"file:///sse.txt\",\"mimeType\":\"text/plain\",\"text\":\"from sse\"}]}";
        string sse = "event: message\ndata: {\"jsonrpc\":\"2.0\",\"id\":2,\"result\":" + readResult + "}\n\n";
        Assert.True(McpProtocol.TryParseRemoteBody("text/event-stream", sse, 2, out var sseRpc, out string sseError), sseError);
        Assert.Equal(McpRpcKind.Response, sseRpc.Kind);
        Assert.True(McpProtocol.TryParseResourcesReadResult(sseRpc.ResultJson, out var sseContent));
        Assert.Equal("from sse", sseContent.Items[0].Text);

        string promptResult = "{\"description\":\"via json\",\"messages\":[{\"role\":\"user\",\"content\":{\"type\":\"text\",\"text\":\"hi\"}}]}";
        string body = "{\"jsonrpc\":\"2.0\",\"id\":3,\"result\":" + promptResult + "}";
        Assert.True(McpProtocol.TryParseRemoteBody("application/json", body, 3, out var jsonRpc, out string jsonError), jsonError);
        Assert.True(McpProtocol.TryParsePromptResult(jsonRpc.ResultJson, out var prompt));
        Assert.Equal("via json", prompt.Description);
        Assert.Equal("hi", prompt.MessageItems[0].Text);

        // JSON-RPC 错误响应（如 -32601 未实现）由 DescribeCallFailure 转换为友好说明
        var notFound = McpProtocol.ParseLine(McpProtocol.JsonRpcError(2, -32601, "Method not found"), 2);
        Assert.Equal(McpRpcKind.ErrorResponse, notFound.Kind);
        string msg = McpProtocol.DescribeCallFailure("读取资源", "resources/read", notFound);
        Assert.Contains("不受支持", msg);
        Assert.Contains("resources/read", msg);
        var other = McpProtocol.ParseLine(McpProtocol.JsonRpcError(2, -32000, "boom"), 2);
        string otherMsg = McpProtocol.DescribeCallFailure("获取提示", "prompts/get", other);
        Assert.Contains("获取提示失败", otherMsg);
        Assert.Contains("boom", otherMsg);
        string invalidMsg = McpProtocol.DescribeCallFailure("读取资源", "resources/read", McpRpcParseResult.Invalid("bad"));
        Assert.Contains("未返回有效响应", invalidMsg);
        Assert.Contains("bad", invalidMsg);
    }
}
