using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;

namespace AwaDock.FakeMcpServer;

/// <summary>
/// 测试用的最小 MCP stdio 上游服务器：支持 initialize / tools/list / tools/call，
/// 提供 echo、echoargs、sum、large、fail、jsonerror、sleep 等工具，用于验证网关转发、截断、错误与超时清理。
/// </summary>
public static class Program
{
    static readonly UTF8Encoding Utf8NoBom = new(false);

    public static int Main()
    {
        using var stdin = new StreamReader(Console.OpenStandardInput(), Utf8NoBom, detectEncodingFromByteOrderMarks: false, bufferSize: 4096);
        using var stdout = new StreamWriter(Console.OpenStandardOutput(), Utf8NoBom, bufferSize: 4096) { AutoFlush = true, NewLine = "\n" };
        string? line;
        while ((line = stdin.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            HandleLine(line, stdout);
        }
        return 0;
    }

    static void HandleLine(string line, StreamWriter stdout)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(line);
        }
        catch
        {
            return;
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            if (!root.TryGetProperty("method", out var methodEl) || methodEl.ValueKind != JsonValueKind.String) return;
            string method = methodEl.GetString() ?? string.Empty;
            if (method.StartsWith("notifications/", StringComparison.Ordinal)) return;
            if (!root.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.Number || !idEl.TryGetInt32(out int id)) return;
            if (method == "ping")
            {
                WriteResult(stdout, id, w => { });
                return;
            }
            if (method == "initialize")
            {
                WriteResult(stdout, id, w =>
                {
                    w.WriteString("protocolVersion", "2024-11-05");
                    w.WriteStartObject("capabilities");
                    w.WriteStartObject("tools");
                    w.WriteBoolean("listChanged", false);
                    w.WriteEndObject();
                    w.WriteEndObject();
                    w.WriteStartObject("serverInfo");
                    w.WriteString("name", "fake-upstream");
                    w.WriteString("version", "1.0.0");
                    w.WriteEndObject();
                });
                return;
            }
            if (method == "tools/list")
            {
                WriteResult(stdout, id, w =>
                {
                    w.WriteStartArray("tools");
                    WriteTool(w, "echo", "回显消息");
                    WriteTool(w, "echoargs", "返回收到的参数 JSON");
                    WriteTool(w, "sum", "两数求和");
                    WriteTool(w, "large", "返回大段文本");
                    WriteTool(w, "fail", "返回 isError 的工具结果");
                    WriteTool(w, "jsonerror", "返回 JSON-RPC 错误");
                    WriteTool(w, "sleep", "延迟后返回，用于超时/清理测试");
                    w.WriteEndArray();
                });
                return;
            }
            if (method == "tools/call")
            {
                HandleToolCall(root, id, stdout);
                return;
            }
            WriteError(stdout, id, -32601, "Method not found");
        }
    }

    static void WriteTool(Utf8JsonWriter w, string name, string description)
    {
        w.WriteStartObject();
        w.WriteString("name", name);
        w.WriteString("description", description);
        w.WriteStartObject("inputSchema");
        w.WriteString("type", "object");
        w.WriteEndObject();
        w.WriteEndObject();
    }

    static void HandleToolCall(JsonElement root, int id, StreamWriter stdout)
    {
        if (!root.TryGetProperty("params", out var p) || p.ValueKind != JsonValueKind.Object ||
            !p.TryGetProperty("name", out var nameEl) || nameEl.ValueKind != JsonValueKind.String)
        {
            WriteError(stdout, id, -32602, "missing tool name");
            return;
        }
        string name = nameEl.GetString() ?? string.Empty;
        JsonElement args = default;
        bool hasArgs = p.TryGetProperty("arguments", out args) && args.ValueKind == JsonValueKind.Object;
        switch (name)
        {
            case "echo":
            {
                string message = ReadString(args, hasArgs, "message");
                WriteResult(stdout, id, w =>
                {
                    w.WriteStartArray("content");
                    w.WriteStartObject();
                    w.WriteString("type", "text");
                    w.WriteString("text", "echo:" + message);
                    w.WriteEndObject();
                    w.WriteStartObject();
                    w.WriteString("type", "text");
                    w.WriteString("text", "second-block");
                    w.WriteEndObject();
                    w.WriteEndArray();
                    w.WriteStartObject("structuredContent");
                    w.WriteString("message", message);
                    w.WriteEndObject();
                    w.WriteBoolean("isError", false);
                });
                return;
            }
            case "echoargs":
            {
                string raw = hasArgs ? args.GetRawText() : "{}";
                WriteResult(stdout, id, w =>
                {
                    w.WriteStartArray("content");
                    w.WriteStartObject();
                    w.WriteString("type", "text");
                    w.WriteString("text", raw);
                    w.WriteEndObject();
                    w.WriteEndArray();
                    w.WriteBoolean("isError", false);
                });
                return;
            }
            case "sum":
            {
                double a = ReadNumber(args, hasArgs, "a");
                double b = ReadNumber(args, hasArgs, "b");
                string text = (a + b).ToString(CultureInfo.InvariantCulture);
                WriteResult(stdout, id, w =>
                {
                    w.WriteStartArray("content");
                    w.WriteStartObject();
                    w.WriteString("type", "text");
                    w.WriteString("text", text);
                    w.WriteEndObject();
                    w.WriteEndArray();
                    w.WriteBoolean("isError", false);
                });
                return;
            }
            case "large":
            {
                int count = (int)ReadNumber(args, hasArgs, "count");
                if (count < 0) count = 0;
                string text = new string('x', count);
                WriteResult(stdout, id, w =>
                {
                    w.WriteStartArray("content");
                    w.WriteStartObject();
                    w.WriteString("type", "text");
                    w.WriteString("text", text);
                    w.WriteEndObject();
                    w.WriteEndArray();
                    w.WriteBoolean("isError", false);
                });
                return;
            }
            case "fail":
            {
                WriteResult(stdout, id, w =>
                {
                    w.WriteStartArray("content");
                    w.WriteStartObject();
                    w.WriteString("type", "text");
                    w.WriteString("text", "upstream failure");
                    w.WriteEndObject();
                    w.WriteEndArray();
                    w.WriteBoolean("isError", true);
                });
                return;
            }
            case "jsonerror":
            {
                WriteError(stdout, id, -32001, "upstream json error");
                return;
            }
            case "sleep":
            {
                string? pidFile = Environment.GetEnvironmentVariable("FAKE_MCP_PID_FILE");
                if (!string.IsNullOrWhiteSpace(pidFile))
                {
                    try { File.WriteAllText(pidFile!, Environment.ProcessId.ToString(CultureInfo.InvariantCulture)); } catch { }
                }
                int ms = (int)ReadNumber(args, hasArgs, "ms");
                if (ms < 0) ms = 0;
                Thread.Sleep(ms);
                WriteResult(stdout, id, w =>
                {
                    w.WriteStartArray("content");
                    w.WriteStartObject();
                    w.WriteString("type", "text");
                    w.WriteString("text", "slept:" + ms.ToString(CultureInfo.InvariantCulture));
                    w.WriteEndObject();
                    w.WriteEndArray();
                    w.WriteBoolean("isError", false);
                });
                return;
            }
            default:
                WriteError(stdout, id, -32602, "unknown tool: " + name);
                return;
        }
    }

    static string ReadString(JsonElement args, bool hasArgs, string key)
    {
        if (hasArgs && args.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.String)
            return el.GetString() ?? string.Empty;
        return string.Empty;
    }

    static double ReadNumber(JsonElement args, bool hasArgs, string key)
    {
        if (hasArgs && args.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double v))
            return v;
        return 0;
    }

    static void WriteResult(StreamWriter stdout, int id, Action<Utf8JsonWriter> writeResult)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WriteNumber("id", id);
            w.WritePropertyName("result");
            w.WriteStartObject();
            writeResult(w);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        stdout.WriteLine(Encoding.UTF8.GetString(ms.ToArray()));
    }

    static void WriteError(StreamWriter stdout, int id, int code, string message)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WriteNumber("id", id);
            w.WriteStartObject("error");
            w.WriteNumber("code", code);
            w.WriteString("message", message);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        stdout.WriteLine(Encoding.UTF8.GetString(ms.ToArray()));
    }
}
