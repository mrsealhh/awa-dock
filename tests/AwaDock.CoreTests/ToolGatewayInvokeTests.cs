using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class ToolGatewayInvokeTests
{
    sealed class FakeUpstreamClient : IToolGatewayUpstreamClient
    {
        readonly object _lock = new();
        public readonly List<string> Calls = new();
        public int ListCalls;
        public Func<McpServer, CancellationToken, Task<McpToolsPage>>? ListHandler;
        public Func<McpServer, string, string, CancellationToken, Task<McpRpcParseResult>>? CallHandler;

        public Task<McpToolsPage> ListToolsAsync(McpServer server, CancellationToken ct)
        {
            Interlocked.Increment(ref ListCalls);
            if (ListHandler is not null) return ListHandler(server, ct);
            return Task.FromResult(new McpToolsPage(Array.Empty<McpToolInfo>(), string.Empty));
        }

        public Task<McpRpcParseResult> CallToolAsync(McpServer server, string toolName, string argumentsJson, CancellationToken ct)
        {
            lock (_lock) Calls.Add(server.Name + "/" + toolName + "|" + argumentsJson);
            if (CallHandler is not null) return CallHandler(server, toolName, argumentsJson, ct);
            return Task.FromResult(Result("{\"content\":[{\"type\":\"text\",\"text\":\"ok\"}],\"isError\":false}"));
        }

        public int CallCount
        {
            get { lock (_lock) return Calls.Count; }
        }
    }

    static McpRpcParseResult Result(string resultJson) =>
        new(McpRpcKind.Response, 2, true, string.Empty, resultJson, string.Empty, 0);

    static McpServer LocalServer(string name = "demo", bool enabled = true, IReadOnlyList<KeyValuePair<string, string>>? env = null) =>
        new(name, "local", ["fake-cmd", "--stdio"], env ?? Array.Empty<KeyValuePair<string, string>>(), string.Empty,
            Array.Empty<KeyValuePair<string, string>>(), enabled, "opencode.json");

    static string BuildManifest(params (string Server, string Tool)[] tools)
    {
        var sb = new StringBuilder();
        sb.Append("{\"version\":1,\"schema\":\"awadock-toolhub\",\"pinned\":[],\"tools\":[");
        for (int i = 0; i < tools.Length; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append("{\"id\":\"mcp:").Append(tools[i].Server).Append('/').Append(tools[i].Tool)
              .Append("\",\"kind\":\"mcp\",\"name\":\"").Append(tools[i].Tool)
              .Append("\",\"title\":\"").Append(tools[i].Tool)
              .Append("\",\"source\":\"").Append(tools[i].Server)
              .Append("\",\"description\":\"test tool\",\"tags\":[\"mcp\"]}");
        }
        sb.Append("]}");
        return sb.ToString();
    }

    static string J(string value)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStringValue(value);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    static JsonElement Parse(string? json)
    {
        Assert.NotNull(json);
        using var doc = JsonDocument.Parse(json!);
        return doc.RootElement.Clone();
    }

    static JsonElement CallTool(ToolGateway gw, string name, string argumentsJson = "{}", int id = 1)
    {
        string line = "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"tools/call\",\"params\":{\"name\":\"tool_invoke\",\"arguments\":{\"name\":" + J(name) + ",\"arguments\":" + argumentsJson + "}}}";
        return Parse(gw.HandleLine(line));
    }

    static string ResultText(JsonElement response) =>
        response.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString() ?? string.Empty;

    static bool ResultIsError(JsonElement response) =>
        response.GetProperty("result").GetProperty("isError").GetBoolean();

    // ---------------------------------------------------------------- tools/list schema

    [Fact]
    public void ToolsList_ExposesToolSearchAndToolInvoke_WithValidSchemas()
    {
        var gw = ToolGateway.FromManifestJson("{}", includeBuiltIns: true);
        var response = Parse(gw.HandleLine("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""));
        var tools = response.GetProperty("result").GetProperty("tools").EnumerateArray().ToList();
        Assert.Equal(2, tools.Count);
        Assert.Equal("tool_search", tools[0].GetProperty("name").GetString());
        Assert.Equal("object", tools[0].GetProperty("inputSchema").GetProperty("type").GetString());
        Assert.Equal("tool_invoke", tools[1].GetProperty("name").GetString());
        var invoke = tools[1];
        Assert.Contains("server/tool", invoke.GetProperty("description").GetString() ?? string.Empty);
        Assert.Contains("truncated", invoke.GetProperty("description").GetString() ?? string.Empty);
        var schema = invoke.GetProperty("inputSchema");
        Assert.Equal("object", schema.GetProperty("type").GetString());
        Assert.Equal("string", schema.GetProperty("properties").GetProperty("name").GetProperty("type").GetString());
        Assert.Equal("object", schema.GetProperty("properties").GetProperty("arguments").GetProperty("type").GetString());
        Assert.True(schema.GetProperty("properties").GetProperty("arguments").GetProperty("additionalProperties").GetBoolean());
        Assert.Contains("name", schema.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());

        var init = Parse(gw.HandleLine("""{"jsonrpc":"2.0","id":2,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}"""));
        string instructions = init.GetProperty("result").GetProperty("instructions").GetString() ?? string.Empty;
        Assert.Contains("tool_search", instructions);
        Assert.Contains("tool_invoke", instructions);
        Assert.Contains("上游 MCP 服务器", instructions);
    }

    // ---------------------------------------------------------------- forwarding via fake invoker

    [Fact]
    public void ToolInvoke_ForwardsArguments_ForServerToolAndUniquePlainName()
    {
        var fake = new FakeUpstreamClient
        {
            CallHandler = (server, tool, args, ct) =>
            {
                using var doc = JsonDocument.Parse(args);
                string message = doc.RootElement.GetProperty("message").GetString() ?? string.Empty;
                string raw = "{\"content\":[{\"type\":\"text\",\"text\":\"echo:" + message + "\"},{\"type\":\"text\",\"text\":\"second\"}]," +
                             "\"structuredContent\":{\"message\":\"" + message + "\"},\"isError\":false}";
                return Task.FromResult(Result(raw));
            }
        };
        var gw = ToolGateway.FromManifestJson(BuildManifest(("demo", "echo")), includeBuiltIns: false,
            upstreamServers: [LocalServer("demo")], upstreamClient: fake);

        var response = CallTool(gw, "demo/echo", "{\"message\":\"hello\"}");
        Assert.False(ResultIsError(response));
        var result = response.GetProperty("result");
        var content = result.GetProperty("content").EnumerateArray().ToList();
        Assert.Equal(2, content.Count);
        Assert.Equal("echo:hello", content[0].GetProperty("text").GetString());
        Assert.Equal("second", content[1].GetProperty("text").GetString());
        var sc = result.GetProperty("structuredContent");
        Assert.Equal("demo", sc.GetProperty("server").GetString());
        Assert.Equal("echo", sc.GetProperty("tool").GetString());
        Assert.False(sc.GetProperty("truncated").GetBoolean());
        Assert.Equal("hello", sc.GetProperty("upstreamStructuredContent").GetProperty("message").GetString());
        Assert.Equal("demo/echo|{\"message\":\"hello\"}", fake.Calls.Single());
        Assert.Equal(0, fake.ListCalls);

        // mcp: 前缀与唯一纯工具名也可解析；清单命中不触发 tools/list 发现。
        var viaId = CallTool(gw, "mcp:demo/echo", "{\"message\":\"id\"}", 2);
        Assert.False(ResultIsError(viaId));
        Assert.Equal("echo:id", ResultText(viaId));
        var plain = CallTool(gw, "echo", "{\"message\":\"plain\"}", 3);
        Assert.False(ResultIsError(plain));
        Assert.Equal("echo:plain", ResultText(plain));
        Assert.Equal(3, fake.CallCount);
        Assert.Equal(0, fake.ListCalls);

        // tool_search 回归仍然可用
        var search = Parse(gw.HandleLine("""{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"tool_search","arguments":{"query":"echo"}}}"""));
        Assert.False(search.GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Contains("echo", search.GetRawText());
    }

    [Fact]
    public void ToolInvoke_LazyDiscovery_ResolvesToolsAndRejectsAmbiguousPlainName()
    {
        var fake = new FakeUpstreamClient
        {
            ListHandler = (server, ct) =>
            {
                var tools = server.Name == "a"
                    ? new[] { new McpToolInfo("echo", "echo"), new McpToolInfo("dup", "dup") }
                    : new[] { new McpToolInfo("sum", "sum"), new McpToolInfo("dup", "dup") };
                return Task.FromResult(new McpToolsPage(tools, string.Empty));
            },
            CallHandler = (server, tool, args, ct) => Task.FromResult(Result("{\"content\":[{\"type\":\"text\",\"text\":\"" + server.Name + ":" + tool + "\"}],\"isError\":false}"))
        };
        var upstream = new[] { LocalServer("a"), LocalServer("b") };
        var gw = ToolGateway.FromManifestJson("{}", options: new ToolGatewayOptions(), includeBuiltIns: false,
            upstreamServers: upstream, upstreamClient: fake);

        // 清单为空：按需 tools/list 发现纯工具名 sum -> b/sum
        var sum = CallTool(gw, "sum", "{\"a\":1,\"b\":2}");
        Assert.False(ResultIsError(sum));
        Assert.Equal("b:sum", ResultText(sum));
        Assert.Equal(2, fake.ListCalls); // 依次探测 a / b 并缓存两者的 tools/list 结果

        // 服务器/工具直呼发现并缓存：a/echo -> a:echo，tools/list 结果缓存
        var echo = CallTool(gw, "a/echo", "{}", 2);
        Assert.False(ResultIsError(echo));
        Assert.Equal("a:echo", ResultText(echo));
        int listCallsAfter = fake.ListCalls;
        var echoAgain = CallTool(gw, "echo", "{}", 3);
        Assert.False(ResultIsError(echoAgain));
        Assert.Equal("a:echo", ResultText(echoAgain));
        Assert.Equal(listCallsAfter, fake.ListCalls);

        // 纯工具名 dup 在 a / b 都存在 -> 歧义错误，提示 server/tool
        var dup = CallTool(gw, "dup", "{}", 4);
        Assert.True(ResultIsError(dup));
        Assert.Contains("歧义", ResultText(dup));
        Assert.Contains("server/tool", ResultText(dup));

        // 显式 server/tool 可消除歧义
        var dupB = CallTool(gw, "b/dup", "{}", 5);
        Assert.False(ResultIsError(dupB));
        Assert.Equal("b:dup", ResultText(dupB));
    }

    [Fact]
    public void ToolInvoke_RejectsInvalidParamsUnknownToolsAndDisabledServers()
    {
        var fake = new FakeUpstreamClient
        {
            ListHandler = (server, ct) => Task.FromResult(new McpToolsPage([new McpToolInfo("known", "known")], string.Empty))
        };
        var gw = ToolGateway.FromManifestJson(BuildManifest(("demo", "listed")), includeBuiltIns: false,
            upstreamServers: [LocalServer("demo"), LocalServer("off", enabled: false)],
            upstreamClient: fake);

        // 缺少 params / name
        var noParams = Parse(gw.HandleLine("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"tool_invoke"}}"""));
        Assert.Equal(-32602, noParams.GetProperty("error").GetProperty("code").GetInt32());
        var emptyName = Parse(gw.HandleLine("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"tool_invoke","arguments":{"name":"   "}}}"""));
        Assert.Equal(-32602, emptyName.GetProperty("error").GetProperty("code").GetInt32());
        // arguments 必须是 JSON 对象
        var badArgs = Parse(gw.HandleLine("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"tool_invoke","arguments":{"name":"demo/listed","arguments":["x"]}}}"""));
        Assert.Equal(-32602, badArgs.GetProperty("error").GetProperty("code").GetInt32());
        var badArgsString = Parse(gw.HandleLine("""{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"tool_invoke","arguments":{"name":"demo/listed","arguments":"x"}}}"""));
        Assert.Equal(-32602, badArgsString.GetProperty("error").GetProperty("code").GetInt32());
        // 未知参数
        var extra = Parse(gw.HandleLine("""{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"tool_invoke","arguments":{"name":"demo/listed","arguments":{},"extra":1}}}"""));
        Assert.Equal(-32602, extra.GetProperty("error").GetProperty("code").GetInt32());

        // 未配置服务器
        var unknownServer = CallTool(gw, "missing/known");
        Assert.True(ResultIsError(unknownServer));
        Assert.Contains("未配置上游 MCP 服务器", ResultText(unknownServer));
        // 已禁用服务器
        var disabled = CallTool(gw, "off/known", "{}", 2);
        Assert.True(ResultIsError(disabled));
        Assert.Contains("已禁用", ResultText(disabled));
        // 已配置服务器但没有该工具（未在清单且 tools/list 不含）
        var unknownTool = CallTool(gw, "demo/unknown-tool", "{}", 3);
        Assert.True(ResultIsError(unknownTool));
        Assert.Contains("不存在或未在允许列表", ResultText(unknownTool));
        // 清单列出但服务器仍必须启用/配置
        var disabledPlain = CallTool(gw, "off/known", "{}", 4);
        Assert.True(ResultIsError(disabledPlain));
        Assert.Equal(0, fake.CallCount);
    }

    [Fact]
    public void ToolInvoke_UpstreamErrors_AreReturnedAsToolErrors()
    {
        var fake = new FakeUpstreamClient();
        var gw = ToolGateway.FromManifestJson(BuildManifest(("demo", "echo")), includeBuiltIns: false,
            upstreamServers: [LocalServer("demo")], upstreamClient: fake);

        fake.CallHandler = (s, t, a, ct) => Task.FromResult(new McpRpcParseResult(McpRpcKind.ErrorResponse, 2, true, string.Empty, string.Empty, "upstream json error", -32001));
        var jsonError = CallTool(gw, "demo/echo", "{}", 1);
        Assert.True(ResultIsError(jsonError));
        Assert.Contains("JSON-RPC -32001", ResultText(jsonError));
        Assert.Contains("upstream json error", ResultText(jsonError));
        Assert.Equal(-32001, jsonError.GetProperty("result").GetProperty("structuredContent").GetProperty("errorCode").GetInt32());

        fake.CallHandler = (s, t, a, ct) => Task.FromResult(Result("{\"content\":[{\"type\":\"text\",\"text\":\"upstream failure\"}],\"isError\":true}"));
        var toolError = CallTool(gw, "demo/echo", "{}", 2);
        Assert.True(ResultIsError(toolError));
        Assert.Equal("upstream failure", ResultText(toolError));

        fake.CallHandler = (s, t, a, ct) => throw new InvalidOperationException("boom");
        var exception = CallTool(gw, "demo/echo", "{}", 3);
        Assert.True(ResultIsError(exception));
        Assert.Contains("异常", ResultText(exception));
        Assert.Contains("boom", ResultText(exception));
    }

    [Fact]
    public void ToolInvoke_TruncatesLargeOutput_AndMarksTruncated()
    {
        var fake = new FakeUpstreamClient
        {
            CallHandler = (s, t, a, ct) =>
            {
                string huge = new string('x', 5000);
                return Task.FromResult(Result("{\"content\":[{\"type\":\"text\",\"text\":\"" + huge + "\"}],\"isError\":false}"));
            }
        };
        int limit = 1024;
        var gw = ToolGateway.FromManifestJson(BuildManifest(("demo", "echo")),
            options: new ToolGatewayOptions(MaxInvokeOutputChars: limit), includeBuiltIns: false,
            upstreamServers: [LocalServer("demo")], upstreamClient: fake);
        var response = CallTool(gw, "demo/echo");
        Assert.False(ResultIsError(response));
        var result = response.GetProperty("result");
        var text = result.GetProperty("content")[0].GetProperty("text").GetString() ?? string.Empty;
        Assert.True(text.Length <= limit);
        Assert.Contains("truncated", text);
        var sc = result.GetProperty("structuredContent");
        Assert.True(sc.GetProperty("truncated").GetBoolean());
        Assert.True(sc.GetProperty("originalChars").GetInt32() > limit);
        Assert.True(sc.GetProperty("returnedChars").GetInt32() <= limit);
        Assert.Equal(limit, sc.GetProperty("maxOutputChars").GetInt32());
    }

    // ---------------------------------------------------------------- timeout / cancellation / concurrency

    [Fact]
    public async Task ToolInvoke_Timeout_AndClientCancellation_ReturnErrorsAndCancelUpstream()
    {
        var fake = new FakeUpstreamClient();
        var gw = ToolGateway.FromManifestJson(BuildManifest(("demo", "slow")),
            options: new ToolGatewayOptions(InvokeTimeoutMs: 120), includeBuiltIns: false,
            upstreamServers: [LocalServer("demo")], upstreamClient: fake);

        fake.CallHandler = async (s, t, a, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return Result("{}");
        };
        var sw = Stopwatch.StartNew();
        var timeoutLine = await gw.HandleLineAsync("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"tool_invoke\",\"arguments\":{\"name\":\"demo/slow\"}}}");
        sw.Stop();
        var timeoutResponse = Parse(timeoutLine);
        Assert.True(ResultIsError(timeoutResponse));
        Assert.Contains("超时", ResultText(timeoutResponse));
        Assert.True(sw.ElapsedMilliseconds < 5000);

        // 客户端通过 notifications/cancelled 取消正在进行的调用
        var gw2 = ToolGateway.FromManifestJson(BuildManifest(("demo", "slow")),
            options: new ToolGatewayOptions(InvokeTimeoutMs: 30_000), includeBuiltIns: false,
            upstreamServers: [LocalServer("demo")], upstreamClient: fake);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool upstreamCancelled = false;
        fake.CallHandler = async (s, t, a, ct) =>
        {
            using var reg = ct.Register(() => upstreamCancelled = true);
            started.TrySetResult(true);
            await Task.Delay(Timeout.Infinite, ct);
            return Result("{}");
        };
        var invokeTask = gw2.HandleLineAsync("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"tools/call\",\"params\":{\"name\":\"tool_invoke\",\"arguments\":{\"name\":\"demo/slow\"}}}");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(await gw2.HandleLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/cancelled\",\"params\":{\"requestId\":7,\"reason\":\"test\"}}"));
        var cancelled = Parse(await invokeTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(ResultIsError(cancelled));
        Assert.Contains("取消", ResultText(cancelled));
        Assert.True(upstreamCancelled);
    }

    [Fact]
    public async Task ToolInvoke_EnforcesMaxConcurrency()
    {
        var fake = new FakeUpstreamClient();
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int active = 0;
        int maxActive = 0;
        fake.CallHandler = async (s, t, a, ct) =>
        {
            int now = Interlocked.Increment(ref active);
            if (now > maxActive) maxActive = now;
            try
            {
                string args = a;
                if (args.Contains("first", StringComparison.Ordinal)) await gate.Task.WaitAsync(ct);
                return Result("{\"content\":[{\"type\":\"text\",\"text\":\"done\"}],\"isError\":false}");
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        };
        var gw = ToolGateway.FromManifestJson(BuildManifest(("demo", "work")),
            options: new ToolGatewayOptions(MaxConcurrentInvokes: 1, InvokeTimeoutMs: 5000), includeBuiltIns: false,
            upstreamServers: [LocalServer("demo")], upstreamClient: fake);
        var first = gw.HandleLineAsync("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"tool_invoke\",\"arguments\":{\"name\":\"demo/work\",\"arguments\":{\"tag\":\"first\"}}}}");
        await Task.Delay(100);
        Assert.False(first.IsCompleted);
        var second = gw.HandleLineAsync("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"tool_invoke\",\"arguments\":{\"name\":\"demo/work\",\"arguments\":{\"tag\":\"second\"}}}}");
        await Task.Delay(100);
        Assert.False(second.IsCompleted);
        gate.TrySetResult(true);
        var r1 = Parse(await first.WaitAsync(TimeSpan.FromSeconds(5)));
        var r2 = Parse(await second.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(ResultIsError(r1));
        Assert.False(ResultIsError(r2));
        Assert.Equal(1, maxActive);
    }

    // ---------------------------------------------------------------- real stdio upstream (FakeMcpServer helper)

    static (string Dll, string RuntimeConfig) LocateFakeServer()
    {
        string dir = AppContext.BaseDirectory;
        string dll = Path.Combine(dir, "AwaDock.FakeMcpServer.dll");
        string runtimeConfig = Path.Combine(dir, "AwaDock.CoreTests.runtimeconfig.json");
        Assert.True(File.Exists(dll), "fake upstream dll not found: " + dll);
        Assert.True(File.Exists(runtimeConfig), "test runtimeconfig not found: " + runtimeConfig);
        return (dll, runtimeConfig);
    }

    static IReadOnlyList<string> FakeServerCommand()
    {
        var (dll, runtimeConfig) = LocateFakeServer();
        return ["dotnet", "exec", "--runtimeconfig", runtimeConfig, dll];
    }

    [Fact]
    public async Task ToolInvoke_RealStdioUpstream_ForwardsCallsDiscoversAndHandlesErrors()
    {
        var server = new McpServer("fake", "local", FakeServerCommand(), Array.Empty<KeyValuePair<string, string>>(),
            string.Empty, Array.Empty<KeyValuePair<string, string>>(), true, "opencode.json");
        var gw = ToolGateway.FromManifestJson("{}", options: new ToolGatewayOptions(InvokeTimeoutMs: 10_000),
            includeBuiltIns: false, upstreamServers: [server]);

        // 清单为空：先 tools/list 按需发现，再 tools/call 转发参数并保留多个 content 块
        var echo = CallTool(gw, "fake/echo", "{\"message\":\"hello\"}");
        Assert.False(ResultIsError(echo));
        var result = echo.GetProperty("result");
        var blocks = result.GetProperty("content").EnumerateArray().ToList();
        Assert.Equal(2, blocks.Count);
        Assert.Equal("echo:hello", blocks[0].GetProperty("text").GetString());
        Assert.Equal("second-block", blocks[1].GetProperty("text").GetString());
        Assert.Equal("hello", result.GetProperty("structuredContent").GetProperty("upstreamStructuredContent").GetProperty("message").GetString());

        // 唯一纯工具名（发现结果已缓存）与参数转发
        var sum = CallTool(gw, "sum", "{\"a\":2.5,\"b\":4}", 2);
        Assert.False(ResultIsError(sum));
        Assert.Equal("6.5", ResultText(sum));
        var args = CallTool(gw, "fake/echoargs", "{\"nested\":{\"k\":[1,2,3]}}", 3);
        Assert.False(ResultIsError(args));
        Assert.Equal("{\"nested\":{\"k\":[1,2,3]}}", ResultText(args));

        // 上游 isError 结果与 JSON-RPC 错误
        var fail = CallTool(gw, "fake/fail", "{}", 4);
        Assert.True(ResultIsError(fail));
        Assert.Equal("upstream failure", ResultText(fail));
        var jsonError = CallTool(gw, "fake/jsonerror", "{}", 5);
        Assert.True(ResultIsError(jsonError));
        Assert.Contains("upstream json error", ResultText(jsonError));

        // 未知工具
        var unknown = CallTool(gw, "fake/nope", "{}", 6);
        Assert.True(ResultIsError(unknown));
        Assert.Contains("未提供工具", ResultText(unknown));
    }

    [Fact]
    public async Task ToolInvoke_RealStdioUpstream_TruncatesOutput()
    {
        var server = new McpServer("fake", "local", FakeServerCommand(), Array.Empty<KeyValuePair<string, string>>(),
            string.Empty, Array.Empty<KeyValuePair<string, string>>(), true, "opencode.json");
        var gw = ToolGateway.FromManifestJson(BuildManifest(("fake", "large")),
            options: new ToolGatewayOptions(MaxInvokeOutputChars: 1024, InvokeTimeoutMs: 10_000),
            includeBuiltIns: false, upstreamServers: [server]);
        var response = CallTool(gw, "fake/large", "{\"count\":5000}");
        Assert.False(ResultIsError(response));
        var result = response.GetProperty("result");
        Assert.True(result.GetProperty("structuredContent").GetProperty("truncated").GetBoolean());
        string text = result.GetProperty("content")[0].GetProperty("text").GetString() ?? string.Empty;
        Assert.True(text.Length <= 1024);
        Assert.Contains("truncated", text);
    }

    [Fact]
    public async Task ToolInvoke_RealStdioUpstream_TimeoutKillsProcessTree()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "awadock-gw-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string pidFile = Path.Combine(tempDir, "pid.txt");
        try
        {
            var env = new[] { new KeyValuePair<string, string>("FAKE_MCP_PID_FILE", pidFile) };
            var server = new McpServer("fake", "local", FakeServerCommand(), env,
                string.Empty, Array.Empty<KeyValuePair<string, string>>(), true, "opencode.json");
            var gw = ToolGateway.FromManifestJson(BuildManifest(("fake", "sleep")),
                options: new ToolGatewayOptions(InvokeTimeoutMs: 2_000),
                includeBuiltIns: false, upstreamServers: [server]);
            var sw = Stopwatch.StartNew();
            var response = Parse(await gw.HandleLineAsync(
                "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"tool_invoke\",\"arguments\":{\"name\":\"fake/sleep\",\"arguments\":{\"ms\":30000}}}}"));
            sw.Stop();
            Assert.True(ResultIsError(response));
            Assert.Contains("超时", ResultText(response));
            Assert.True(sw.ElapsedMilliseconds < 10_000);

            Assert.True(File.Exists(pidFile), "fake upstream did not write pid file");
            int pid = int.Parse(File.ReadAllText(pidFile).Trim());
            bool alive = true;
            var deadline = Stopwatch.StartNew();
            while (deadline.ElapsedMilliseconds < 3000)
            {
                try
                {
                    var proc = Process.GetProcessById(pid);
                    if (proc.HasExited) { alive = false; break; }
                    proc.Dispose();
                }
                catch
                {
                    alive = false;
                    break;
                }
                await Task.Delay(50);
            }
            Assert.False(alive, "timed out upstream process was not killed: pid=" + pid);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    // ---------------------------------------------------------------- real remote streamable HTTP upstream

    sealed class MiniMcpHttpServer : IAsyncDisposable
    {
        readonly TcpListener _listener;
        readonly CancellationTokenSource _cts = new();
        readonly Task _loop;
        public int Port { get; }
        public List<string> Requests { get; } = new();

        public MiniMcpHttpServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _loop = Task.Run(AcceptLoopAsync);
        }

        async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch { break; }
                _ = Task.Run(() => HandleClientAsync(client));
            }
        }

        async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    using var reader = new StreamReader(stream, new UTF8Encoding(false), false, 4096, leaveOpen: true);
                    var headerLines = new List<string>();
                    string? line;
                    while ((line = await reader.ReadLineAsync()) is not null)
                    {
                        if (line.Length == 0) break;
                        headerLines.Add(line);
                    }
                    int contentLength = 0;
                    foreach (string h in headerLines)
                    {
                        if (h.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) int.TryParse(h[15..].Trim(), out contentLength);
                    }
                    char[] bodyChars = new char[contentLength];
                    int read = 0;
                    while (read < contentLength)
                    {
                        int n = await reader.ReadAsync(bodyChars, read, contentLength - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    string body = new string(bodyChars, 0, read);
                    lock (Requests) Requests.Add(body);
                    using var doc = JsonDocument.Parse(body);
                    string method = doc.RootElement.TryGetProperty("method", out var m) ? m.GetString() ?? string.Empty : string.Empty;
                    int id = doc.RootElement.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out int idv) ? idv : 0;
                    if (method.StartsWith("notifications/", StringComparison.Ordinal))
                    {
                        await WriteResponseAsync(stream, 202, "Accepted", "", string.Empty, null);
                        return;
                    }
                    if (method == "initialize")
                    {
                        string resp = "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":{\"protocolVersion\":\"2024-11-05\",\"capabilities\":{\"tools\":{}},\"serverInfo\":{\"name\":\"mini-remote\",\"version\":\"1\"}}}";
                        await WriteResponseAsync(stream, 200, "OK", "application/json", resp, "sess-1");
                        return;
                    }
                    if (method == "tools/list")
                    {
                        string resp = "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":{\"tools\":[{\"name\":\"remote_echo\",\"description\":\"remote echo\",\"inputSchema\":{\"type\":\"object\"}}]}}";
                        await WriteResponseAsync(stream, 200, "OK", "application/json", resp, null);
                        return;
                    }
                    if (method == "tools/call")
                    {
                        string tool = doc.RootElement.GetProperty("params").GetProperty("name").GetString() ?? string.Empty;
                        bool hasHeader = headerLines.Any(h => h.Equals("X-Test: yes", StringComparison.OrdinalIgnoreCase));
                        string resp = "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":{\"content\":[{\"type\":\"text\",\"text\":\"remote:" + tool + ":" + (hasHeader ? "hdr" : "nohdr") + "\"}],\"isError\":false}}";
                        await WriteResponseAsync(stream, 200, "OK", "application/json", resp, null);
                        return;
                    }
                    await WriteResponseAsync(stream, 400, "Bad Request", "text/plain", "bad", null);
                }
                catch
                {
                }
            }
        }

        static async Task WriteResponseAsync(Stream stream, int status, string reason, string contentType, string body, string? sessionId)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            var sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n");
            if (contentType.Length > 0) sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
            if (sessionId is not null) sb.Append("Mcp-Session-Id: ").Append(sessionId).Append("\r\n");
            sb.Append("Content-Length: ").Append(bytes.Length).Append("\r\n");
            sb.Append("Connection: close\r\n\r\n");
            byte[] head = Encoding.ASCII.GetBytes(sb.ToString());
            await stream.WriteAsync(head);
            if (bytes.Length > 0) await stream.WriteAsync(bytes);
            await stream.FlushAsync();
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            try { await _loop.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            _cts.Dispose();
        }
    }

    [Fact]
    public async Task ToolInvoke_RealRemoteHttpUpstream_ForwardsSessionHeadersAndResult()
    {
        await using var server = new MiniMcpHttpServer();
        var remote = new McpServer("remote", "remote", Array.Empty<string>(), Array.Empty<KeyValuePair<string, string>>(),
            "http://127.0.0.1:" + server.Port + "/mcp",
            new[] { new KeyValuePair<string, string>("X-Test", "yes") }, true, "opencode.json");
        var gw = ToolGateway.FromManifestJson("{}", options: new ToolGatewayOptions(InvokeTimeoutMs: 10_000),
            includeBuiltIns: false, upstreamServers: [remote]);
        var response = await gw.HandleLineAsync(
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"tool_invoke\",\"arguments\":{\"name\":\"remote/remote_echo\",\"arguments\":{\"text\":\"hi\"}}}}");
        var parsed = Parse(response);
        Assert.False(ResultIsError(parsed));
        Assert.Equal("remote:remote_echo:hdr", ResultText(parsed));
        Assert.Contains(server.Requests, r => r.Contains("\"tools/list\"", StringComparison.Ordinal));
        Assert.Contains(server.Requests, r => r.Contains("\"tools/call\"", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- workspace config loading

    [Fact]
    public void FromWorkspace_LoadsUpstreamServersFromOpenCodeJson_ExcludingSelf()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "awadock-gw-ws-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string config = """
            {
              "$schema": "https://opencode.ai/config.json",
              "mcp": {
                "awadock-tool-gateway": { "type": "local", "command": ["AwaDock.exe", "tool-gateway", "--workspace", "."], "enabled": true },
                "demo": { "type": "local", "command": ["node", "demo.js"], "enabled": true },
                "off": { "type": "remote", "url": "https://example.com/mcp", "enabled": false }
              }
            }
            """;
            File.WriteAllText(Path.Combine(tempDir, "opencode.json"), config, new UTF8Encoding(false));
            var gw = ToolGateway.FromWorkspace(tempDir, options: new ToolGatewayOptions(), includeBuiltIns: false);
            Assert.Equal(string.Empty, gw.UpstreamConfigError);
            Assert.Equal(2, gw.UpstreamServers.Count);
            Assert.DoesNotContain(gw.UpstreamServers, s => s.Name == ToolGateway.McpServerKey);
            Assert.Contains(gw.UpstreamServers, s => s.Name == "demo" && s.Enabled);
            Assert.Contains(gw.UpstreamServers, s => s.Name == "off" && !s.Enabled);
            // 清单缺失仍能构建，instructions 说明两个元工具与上游数量
            Assert.False(gw.Manifest.Available);
            var init = Parse(gw.HandleLine("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}"""));
            string instructions = init.GetProperty("result").GetProperty("instructions").GetString() ?? string.Empty;
            Assert.Contains("tool_invoke", instructions);
            Assert.Contains("上游 MCP 服务器：已启用 1 / 共 2 个", instructions);
            string snippet = ToolGateway.BuildGatewaySnippet("AwaDock.exe", tempDir);
            Assert.Contains("tool_invoke", snippet);
            Assert.Contains("truncated", snippet);

            // 损坏的 opencode.json 给出错误提示但不崩溃
            File.WriteAllText(Path.Combine(tempDir, "opencode.json"), "{broken", new UTF8Encoding(false));
            var broken = ToolGateway.FromWorkspace(tempDir, includeBuiltIns: false);
            Assert.NotEqual(string.Empty, broken.UpstreamConfigError);
            Assert.Empty(broken.UpstreamServers);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
