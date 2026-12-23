using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace AwaDock.Core;

internal static class J
{
    public static string Str(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object) return string.Empty;
        if (!e.TryGetProperty(name, out var v)) return string.Empty;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? string.Empty,
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => string.Empty,
        };
    }

    public static string StrAny(JsonElement e, params string[] names)
    {
        if (e.ValueKind != JsonValueKind.Object) return string.Empty;
        foreach (var n in names)
        {
            if (e.TryGetProperty(n, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                return v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : v.GetRawText();
        }
        return string.Empty;
    }

    public static long Long(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long l) ? l : 0;

    public static long LongAny(JsonElement e, params string[] names)
    {
        if (e.ValueKind != JsonValueKind.Object) return 0;
        foreach (var n in names)
        {
            if (e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long l)) return l;
        }
        return 0;
    }

    public static decimal Dec(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out decimal d) ? d : 0m;

    public static decimal DecAny(JsonElement e, params string[] names)
    {
        if (e.ValueKind != JsonValueKind.Object) return 0m;
        foreach (var n in names)
        {
            if (e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out decimal d)) return d;
        }
        return 0m;
    }

    public static bool Bool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    public static JsonElement Obj(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : default;

    public static JsonElement Arr(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v : default;

    public static string Raw(JsonElement e) => e.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? string.Empty : e.GetRawText();

    /// <summary>轻量 JSON 字符串转义（仅用于拼接工具输入，不依赖反射序列化，AOT 安全）。</summary>
    public static string Quote(string? s)
    {
        var sb = new StringBuilder((s ?? string.Empty).Length + 2);
        sb.Append('"');
        foreach (char c in s ?? string.Empty)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }
}

/// <summary>
/// 把不同 Agent CLI 的 JSONL 事件流归一化为 <see cref="AgentEvent"/>。
/// 已接入：OpenCode（run --format json，本机实测）、Claude Code（-p --output-format stream-json）、Codex（exec --json）。
/// </summary>
public static class AgentEventParser
{
    public const string BackendOpenCode = "opencode";
    public const string BackendClaude = "claude";
    public const string BackendCodex = "codex";
    public const string BackendDemo = "demo";

    public static AgentEvent[] ParseLine(string backend, string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return [];
        line = line.Trim();
        if (line[0] != '{') return [];
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            return backend switch
            {
                BackendOpenCode => ParseOpenCode(root),
                BackendClaude => ParseClaude(root),
                BackendCodex => ParseCodex(root),
                _ => [],
            };
        }
        catch (JsonException)
        {
            return [];
        }
    }

    // ---------------------------------------------------------------- OpenCode

    static AgentEvent[] ParseOpenCode(JsonElement root)
    {
        string type = J.Str(root, "type");
        string session = J.Str(root, "sessionID");
        var part = J.Obj(root, "part");
        switch (type)
        {
            case "text":
            {
                string text = J.Str(part, "text");
                return text.Length == 0 ? [] : [new AgentEvent(AgentEventKind.Text, Text: text, ExternalSessionId: session)];
            }
            case "reasoning":
            {
                string text = J.StrAny(part, "text", "reasoning");
                return text.Length == 0 ? [] : [new AgentEvent(AgentEventKind.Thinking, Text: text, ExternalSessionId: session)];
            }
            case "tool_use":
            {
                string tool = J.Str(part, "tool");
                string callId = J.Str(part, "callID");
                if (callId.Length == 0) callId = J.Str(part, "id");
                if (callId.Length == 0) callId = J.Str(part, "partID");
                var state = J.Obj(part, "state");
                if (state.ValueKind != JsonValueKind.Object) state = part;
                string input = J.Raw(J.Obj(state, "input"));
                if (input.Length == 0) input = J.Str(state, "input");
                string output = J.StrAny(state, "output", "error");
                bool isError = string.Equals(J.Str(state, "status"), "error", StringComparison.OrdinalIgnoreCase);
                return
                [
                    new AgentEvent(AgentEventKind.ToolStart, CallId: callId, ToolRaw: tool, Input: input, ExternalSessionId: session),
                    new AgentEvent(AgentEventKind.ToolEnd, CallId: callId, ToolRaw: tool, Input: input, Output: output, IsError: isError, ExternalSessionId: session),
                ];
            }
            case "step_finish":
            {
                var tokens = J.Obj(part, "tokens");
                var cache = J.Obj(tokens, "cache");
                var ev = new AgentEvent(
                    AgentEventKind.Usage,
                    InputTokens: J.Long(tokens, "input"),
                    OutputTokens: J.Long(tokens, "output"),
                    CacheRead: J.Long(cache, "read"),
                    CacheWrite: J.Long(cache, "write"),
                    ReasoningTokens: J.Long(tokens, "reasoning"),
                    CostUsd: J.Dec(part, "cost"),
                    ExternalSessionId: session,
                    Requests: 1);
                return [ev];
            }
            case "error":
            {
                var err = J.Obj(root, "error");
                var data = J.Obj(err, "data");
                string msg = J.StrAny(data, "message") is { Length: > 0 } m ? m : J.StrAny(err, "message", "name");
                if (msg.Length == 0) msg = J.StrAny(root, "message");
                return msg.Length == 0 ? [] : [new AgentEvent(AgentEventKind.Error, Text: msg, ExternalSessionId: session)];
            }
            default:
                return [];
        }
    }

    // ---------------------------------------------------------------- Claude Code

    static AgentEvent[] ParseClaude(JsonElement root)
    {
        string type = J.Str(root, "type");
        var events = new List<AgentEvent>();
        switch (type)
        {
            case "system":
            {
                if (J.Str(root, "subtype") == "init")
                {
                    events.Add(new AgentEvent(AgentEventKind.SessionInit,
                        ExternalSessionId: J.Str(root, "session_id"),
                        Model: J.Str(root, "model")));
                }
                break;
            }
            case "assistant":
            {
                var message = J.Obj(root, "message");
                string model = J.Str(message, "model");
                var content = J.Arr(message, "content");
                if (content.ValueKind == JsonValueKind.Array)
                {
                    foreach (var block in content.EnumerateArray())
                    {
                        string bt = J.Str(block, "type");
                        switch (bt)
                        {
                            case "text":
                            {
                                string text = J.Str(block, "text");
                                if (text.Length > 0)
                                    events.Add(new AgentEvent(AgentEventKind.Text, Text: text, Model: model));
                                break;
                            }
                            case "thinking":
                            {
                                string text = J.StrAny(block, "thinking", "text");
                                if (text.Length > 0)
                                    events.Add(new AgentEvent(AgentEventKind.Thinking, Text: text, Model: model));
                                break;
                            }
                            case "tool_use":
                            {
                                events.Add(new AgentEvent(AgentEventKind.ToolStart,
                                    CallId: J.Str(block, "id"),
                                    ToolRaw: J.Str(block, "name"),
                                    Input: J.Raw(J.Obj(block, "input")) is { Length: > 0 } raw ? raw : J.Str(block, "input")));
                                break;
                            }
                        }
                    }
                }
                break;
            }
            case "user":
            {
                var message = J.Obj(root, "message");
                var content = J.Arr(message, "content");
                if (content.ValueKind == JsonValueKind.Array)
                {
                    foreach (var block in content.EnumerateArray())
                    {
                        if (J.Str(block, "type") != "tool_result") continue;
                        var c = block.TryGetProperty("content", out var cv) ? cv : default;
                        string output = c.ValueKind switch
                        {
                            JsonValueKind.String => c.GetString() ?? string.Empty,
                            JsonValueKind.Array => string.Join("\n", c.EnumerateArray().Select(x => J.Str(x, "text")).Where(x => x.Length > 0)),
                            _ => J.Raw(c),
                        };
                        events.Add(new AgentEvent(AgentEventKind.ToolEnd,
                            CallId: J.Str(block, "tool_use_id"),
                            Output: output,
                            IsError: J.Bool(block, "is_error")));
                    }
                }
                break;
            }
            case "result":
            {
                var usage = J.Obj(root, "usage");
                string resultText = J.StrAny(root, "result");
                bool isError = J.Bool(root, "is_error") || J.Str(root, "subtype") is "error" or "error_max_turns";
                events.Add(new AgentEvent(AgentEventKind.Usage,
                    InputTokens: J.Long(usage, "input_tokens"),
                    OutputTokens: J.Long(usage, "output_tokens"),
                    CacheRead: J.Long(usage, "cache_read_input_tokens"),
                    CacheWrite: J.Long(usage, "cache_creation_input_tokens"),
                    CostUsd: J.Dec(root, "total_cost_usd"),
                    DurationMs: (double)J.Long(root, "duration_ms"),
                    ExternalSessionId: J.Str(root, "session_id"),
                    Requests: Math.Max(1, (int)J.Long(root, "num_turns"))));
                events.Add(new AgentEvent(AgentEventKind.Done, Text: isError ? resultText : string.Empty, IsError: isError));
                break;
            }
        }
        return events.ToArray();
    }

    // ---------------------------------------------------------------- Codex

    static AgentEvent[] ParseCodex(JsonElement root)
    {
        string type = J.Str(root, "type");
        var events = new List<AgentEvent>();
        switch (type)
        {
            case "thread.started":
                events.Add(new AgentEvent(AgentEventKind.SessionInit, ExternalSessionId: J.StrAny(root, "thread_id", "session_id")));
                break;
            case "item.completed":
            case "item.started":
            case "item.updated":
            {
                var item = J.Obj(root, "item");
                string it = J.Str(item, "type");
                bool started = type == "item.started";
                bool completed = type == "item.completed";
                string callId = J.Str(item, "id");
                switch (it)
                {
                    case "agent_message":
                        if (completed && J.StrAny(item, "text", "content") is { Length: > 0 } text)
                            events.Add(new AgentEvent(AgentEventKind.Text, Text: text));
                        break;
                    case "reasoning":
                        if (completed && J.StrAny(item, "text", "summary") is { Length: > 0 } reasoning)
                            events.Add(new AgentEvent(AgentEventKind.Thinking, Text: reasoning));
                        break;
                    case "command_execution":
                    {
                        string command = J.StrAny(item, "command", "cmd");
                        string input = $"{{\"command\":{J.Quote(command)}}}";
                        if (started)
                            events.Add(new AgentEvent(AgentEventKind.ToolStart, CallId: callId, ToolRaw: "shell", Input: input));
                        if (completed)
                        {
                            long exit = J.Long(item, "exit_code");
                            string output = J.StrAny(item, "aggregated_output", "output");
                            events.Add(new AgentEvent(AgentEventKind.ToolEnd, CallId: callId, ToolRaw: "shell", Input: input, Output: output, IsError: exit != 0));
                        }
                        break;
                    }
                    case "file_change":
                    {
                        if (started) break;
                        var changes = J.Arr(item, "changes");
                        string tool = "edit";
                        string input = J.Raw(item);
                        if (changes.ValueKind == JsonValueKind.Array)
                        {
                            var paths = new List<string>();
                            var diff = new StringBuilder();
                            foreach (var ch in changes.EnumerateArray())
                            {
                                string path = J.Str(ch, "path");
                                string kind = J.StrAny(ch, "kind", "type");
                                paths.Add(path);
                                diff.AppendLine($"--- a/{path}").AppendLine($"+++ b/{path}");
                                diff.AppendLine(kind == "add" ? "+ (新增文件)" : kind == "delete" ? "- (删除文件)" : "± (修改文件)");
                            }
                            string first = paths.FirstOrDefault() ?? "文件变更";
                            string title = paths.Count > 1 ? $"{first} 等 {paths.Count} 个文件" : first;
                            events.Add(new AgentEvent(AgentEventKind.ToolStart, CallId: callId, ToolRaw: tool, Input: $"{{\"filePath\":{J.Quote(first)},\"paths\":{J.Quote(string.Join("|", paths))},\"summary\":{J.Quote(title)}}}"));
                            events.Add(new AgentEvent(AgentEventKind.ToolEnd, CallId: callId, ToolRaw: tool, Input: input, Output: diff.ToString(), IsError: J.Str(item, "status") == "failed", Diff: diff.ToString()));
                        }
                        break;
                    }
                    case "mcp_tool_call":
                    {
                        string server = J.Str(item, "server"), tool = J.Str(item, "tool");
                        string input = $"{{\"mcp\":{J.Quote(server + "/" + tool)},\"arguments\":{J.Quote(J.Raw(J.Obj(item, "arguments")))}}}";
                        if (started)
                            events.Add(new AgentEvent(AgentEventKind.ToolStart, CallId: callId, ToolRaw: tool.Length > 0 ? tool : "mcp", Input: input));
                        if (completed)
                        {
                            string output = J.StrAny(item, "result") is { Length: > 0 } r ? r : J.Raw(J.Obj(item, "result"));
                            events.Add(new AgentEvent(AgentEventKind.ToolEnd, CallId: callId, ToolRaw: tool.Length > 0 ? tool : "mcp", Input: input, Output: output, IsError: J.Str(item, "status") == "failed"));
                        }
                        break;
                    }
                    case "error":
                        if (completed) events.Add(new AgentEvent(AgentEventKind.Error, Text: J.Str(item, "message")));
                        break;
                }
                break;
            }
            case "turn.completed":
            {
                var usage = J.Obj(root, "usage");
                events.Add(new AgentEvent(AgentEventKind.Usage,
                    InputTokens: J.LongAny(usage, "input_tokens", "inputTokens"),
                    OutputTokens: J.LongAny(usage, "output_tokens", "outputTokens"),
                    CacheRead: J.LongAny(usage, "cached_input_tokens", "cache_read_input_tokens"),
                    Requests: 1));
                events.Add(new AgentEvent(AgentEventKind.Done));
                break;
            }
            case "turn.failed":
            {
                var err = J.Obj(root, "error");
                string msg = J.StrAny(err, "message");
                events.Add(new AgentEvent(AgentEventKind.Error, Text: msg.Length > 0 ? msg : "Codex 执行失败"));
                events.Add(new AgentEvent(AgentEventKind.Done, IsError: true));
                break;
            }
            case "error":
                events.Add(new AgentEvent(AgentEventKind.Error, Text: J.Str(root, "message")));
                break;
        }
        return events.ToArray();
    }
}

/// <summary>把各家的工具名与参数归一化成统一的展示模型（标题 / 输入 / 输出 / Diff / 增删行数）。</summary>
public static class ToolPresenter
{
    static readonly string[] PathKeys = ["filePath", "file_path", "path", "file", "targetFile", "notebook_path"];
    const int MaxOutput = 6000;

    public static ToolView Present(string toolRaw, string input, string output, bool isError, string diffHint = "")
    {
        string kind = NormalizeTool(toolRaw);
        string title = kind;
        string inputText = string.Empty;
        string diff = string.Empty;
        int added = 0, removed = 0;
        string language = string.Empty;

        string trimmed = (input ?? string.Empty).Trim();
        string outText = (output ?? string.Empty).Trim();

        if (trimmed.StartsWith("*** Begin Patch", StringComparison.Ordinal))
        {
            return PresentPatch(trimmed, outText, isError);
        }

        JsonElement root = default;
        bool parsed = false;
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                root = doc.RootElement.Clone();
                parsed = root.ValueKind == JsonValueKind.Object;
            }
            catch (JsonException)
            {
                parsed = false;
            }
        }

        switch (kind)
        {
            case "read":
            {
                string path = parsed ? FirstPath(root) : FirstLine(trimmed);
                title = ShortPath(path);
                inputText = parsed && path.Length > 0 ? path : trimmed;
                language = LangOf(path);
                break;
            }
            case "edit":
            case "write":
            {
                string path = parsed ? FirstPath(root) : string.Empty;
                if (parsed)
                {
                    string oldText = kind == "edit" ? J.StrAny(root, "oldString", "old_string", "old_str", "oldText", "old") : string.Empty;
                    string newText = kind == "edit"
                        ? J.StrAny(root, "newString", "new_string", "new_str", "newText", "new")
                        : J.StrAny(root, "content", "file_text", "newString", "new_string");
                    string rawPatch = J.StrAny(root, "patch", "diff", "unified_diff");
                    if (rawPatch.Length > 0) diff = rawPatch;
                    else if (kind == "edit" && (oldText.Length > 0 || newText.Length > 0)) diff = BuildDiff(path, oldText, newText);
                    else if (newText.Length > 0) diff = BuildNewFileDiff(path, newText);
                    if (diff.Length > 0) (added, removed) = DiffUtil.Stat(diff);
                    inputText = newText.Length > 0 ? newText : (oldText.Length > 0 ? oldText : PrettyInput(root));
                    if (path.Length == 0) path = J.StrAny(root, "summary");
                }
                else
                {
                    inputText = trimmed;
                }
                title = kind == "write" ? ShortPath(path.Length > 0 ? path : "新文件") : ShortPath(path.Length > 0 ? path : "文件修改");
                if (title.Length == 0) title = kind == "write" ? "写入文件" : "编辑文件";
                language = LangOf(path);
                break;
            }
            case "shell":
            {
                string cmd = parsed ? J.StrAny(root, "command", "cmd", "script") : trimmed;
                if (cmd.Length == 0 && parsed) cmd = J.StrAny(root, "summary");
                title = OneLine(cmd, 96);
                inputText = cmd;
                language = "bash";
                break;
            }
            case "search":
            {
                string pattern = parsed ? J.StrAny(root, "pattern", "query", "regex") : trimmed;
                string path = parsed ? J.StrAny(root, "path", "directory") : string.Empty;
                title = path.Length > 0 ? $"{OneLine(pattern, 40)} · {ShortPath(path)}" : OneLine(pattern, 56);
                if (title.Length == 0) title = "搜索";
                inputText = parsed ? PrettyInput(root) : trimmed;
                break;
            }
            case "glob":
            {
                string pattern = parsed ? J.StrAny(root, "pattern", "path", "query") : trimmed;
                title = OneLine(pattern, 56);
                inputText = parsed ? PrettyInput(root) : trimmed;
                break;
            }
            case "subagent":
            {
                string desc = parsed ? J.StrAny(root, "description", "name", "title", "agent") : string.Empty;
                string prompt = parsed ? J.StrAny(root, "prompt", "task", "description") : trimmed;
                title = desc.Length > 0 ? desc : "子 Agent 任务";
                inputText = prompt.Length > 0 ? prompt : (parsed ? PrettyInput(root) : trimmed);
                break;
            }
            case "web":
            {
                string q = parsed ? J.StrAny(root, "url", "query", "q", "pattern") : trimmed;
                title = OneLine(q, 72);
                inputText = parsed ? PrettyInput(root) : trimmed;
                break;
            }
            case "todo":
            {
                title = "任务计划";
                inputText = parsed ? PrettyInput(root) : trimmed;
                break;
            }
            default:
            {
                title = toolRaw.Length > 0 ? toolRaw : "工具调用";
                inputText = parsed ? PrettyInput(root) : trimmed;
                break;
            }
        }

        if (output.Length > 0 && kind is "read" or "search" or "glob" or "web" or "other")
            inputText = inputText.Length > 0 ? inputText : string.Empty;

        if (!string.IsNullOrWhiteSpace(diffHint))
        {
            diff = diffHint;
            (added, removed) = DiffUtil.Stat(diffHint);
        }
        string clipped = Clip(outText);
        if (isError && clipped.Length == 0) clipped = "执行失败（无错误输出）";
        return new ToolView(kind, title, ClipInput(inputText), clipped is { Length: > 0 } ? clipped : (kind == "shell" && !isError ? "（命令已执行，无输出）" : string.Empty), diff, added, removed, language);
    }

    static ToolView PresentPatch(string patch, string output, bool isError)
    {
        var files = new List<string>();
        int added = 0, removed = 0;
        string? current = null;
        string firstFile = "补丁";
        foreach (var raw in patch.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw;
            if (line.StartsWith("*** Add File:", StringComparison.Ordinal) || line.StartsWith("*** Update File:", StringComparison.Ordinal) || line.StartsWith("*** Delete File:", StringComparison.Ordinal))
            {
                current = line[(line.IndexOf(':') + 1)..].Trim();
                files.Add(current);
                if (firstFile == "补丁") firstFile = current;
                continue;
            }
            if (line.StartsWith("+++") || line.StartsWith("---")) continue;
            if (line.StartsWith('+')) added++;
            else if (line.StartsWith('-')) removed++;
        }
        string title = files.Count > 1 ? $"{ShortPath(firstFile)} 等 {files.Count} 个文件" : ShortPath(firstFile);
        return new ToolView("edit", title, patch.Length > 4000 ? patch[..4000] + "\n…" : patch, Clip(output), patch, added, removed, LangOf(firstFile));
    }

    public static string NormalizeTool(string raw)
    {
        string t = (raw ?? string.Empty).Trim().ToLowerInvariant();
        if (t.Length == 0) return "other";
        if (t is "read" or "read_file" or "view" or "open_file" or "readfile") return "read";
        if (t is "edit" or "edit_file" or "replace" or "str_replace" or "str_replace_editor" or "notebookedit" or "apply_patch" or "patch" or "multiedit") return "edit";
        if (t is "write" or "write_file" or "create_file" or "writefile") return "write";
        if (t is "bash" or "shell" or "terminal" or "command" or "exec" or "run_command" or "execute") return "shell";
        if (t is "grep" or "search" or "rg" or "ripgrep" or "grep_search") return "search";
        if (t is "glob" or "find_files" or "list_files" or "file_search") return "glob";
        if (t is "task" or "agent" or "subagent" or "spawn_agent" or "dispatch_agent") return "subagent";
        if (t is "webfetch" or "web_fetch" or "websearch" or "web_search" or "fetch" or "web") return "web";
        if (t is "todowrite" or "todo_write" or "todo" or "update_plan") return "todo";
        if (t.Contains("read")) return "read";
        if (t.Contains("edit") || t.Contains("patch")) return "edit";
        if (t.Contains("write")) return "write";
        if (t.Contains("bash") || t.Contains("shell") || t.Contains("exec")) return "shell";
        if (t.Contains("grep") || t.Contains("search")) return "search";
        if (t.Contains("glob")) return "glob";
        return "other";
    }

    static string FirstPath(JsonElement root)
    {
        foreach (var k in PathKeys)
        {
            string v = J.Str(root, k);
            if (v.Length > 0) return v;
        }
        var files = J.Arr(root, "paths");
        if (files.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in files.EnumerateArray())
            {
                if (f.ValueKind == JsonValueKind.String && f.GetString() is { Length: > 0 } s) return s;
            }
        }
        return string.Empty;
    }

    static string PrettyInput(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return J.Raw(root);
        // 只挑出值不是超长嵌套对象的字段，展示成 key: value 列表
        var sb = new StringBuilder();
        foreach (var p in root.EnumerateObject())
        {
            string v = p.Value.ValueKind switch
            {
                JsonValueKind.String => p.Value.GetString() ?? string.Empty,
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => p.Value.GetRawText(),
                _ => p.Value.GetRawText(),
            };
            if (v.Length > 240) v = v[..240] + "…";
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(p.Name).Append(": ").Append(v);
        }
        return sb.Length > 1200 ? sb.ToString(0, 1200) + "\n…" : sb.ToString();
    }

    static string FirstLine(string s)
    {
        int i = s.IndexOfAny(['\r', '\n']);
        return (i < 0 ? s : s[..i]).Trim();
    }

    static string OneLine(string s, int max)
    {
        s = s.Replace("\r", " ").Replace("\n", " ").Trim();
        while (s.Contains("  ")) s = s.Replace("  ", " ");
        return s.Length <= max ? s : s[..(max - 1)] + "…";
    }

    public static string ShortPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        string p = path.Trim().Replace('\\', '/');
        var parts = p.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return p;
        if (parts.Length == 1) return parts[0];
        string tail = parts[^2] + "/" + parts[^1];
        if (tail.Length > 42) tail = tail.Substring(tail.Length - 42);
        return parts.Length > 2 ? "…/" + tail : tail;
    }

    public static string LangOf(string path)
    {
        string ext = System.IO.Path.GetExtension(path ?? string.Empty).ToLowerInvariant();
        return ext switch
        {
            ".cs" => "csharp",
            ".csproj" or ".xml" or ".xaml" or ".axaml" => "xml",
            ".json" => "json",
            ".md" => "markdown",
            ".css" or ".scss" => "css",
            ".js" or ".mjs" => "javascript",
            ".ts" or ".tsx" => "typescript",
            ".py" => "python",
            ".yml" or ".yaml" => "yaml",
            ".sh" or ".ps1" => "bash",
            ".cshtml" or ".awaui" => "csharp",
            _ => string.Empty,
        };
    }

    /// <summary>根据 old/new 文本生成可渲染的轻量 unified diff。</summary>
    public static string BuildDiff(string path, string oldText, string newText)
    {
        var oldLines = (oldText ?? string.Empty).Replace("\r\n", "\n").Split('\n');
        var newLines = (newText ?? string.Empty).Replace("\r\n", "\n").Split('\n');
        var sb = new StringBuilder();
        string name = string.IsNullOrWhiteSpace(path) ? "file" : path.Replace('\\', '/');
        sb.Append("--- a/").Append(name).Append('\n');
        sb.Append("+++ b/").Append(name).Append('\n');
        sb.Append("@@ -1,").Append(oldLines.Length).Append(" +1,").Append(newLines.Length).Append(" @@\n");
        foreach (var l in oldLines) sb.Append('-').Append(l).Append('\n');
        foreach (var l in newLines) sb.Append('+').Append(l).Append('\n');
        return sb.ToString();
    }

    public static string BuildNewFileDiff(string path, string content)
    {
        var lines = (content ?? string.Empty).Replace("\r\n", "\n").Split('\n');
        var sb = new StringBuilder();
        string name = string.IsNullOrWhiteSpace(path) ? "file" : path.Replace('\\', '/');
        sb.Append("--- /dev/null\n");
        sb.Append("+++ b/").Append(name).Append('\n');
        sb.Append("@@ -0,0 +1,").Append(lines.Length).Append(" @@\n");
        foreach (var l in lines) sb.Append('+').Append(l).Append('\n');
        return sb.ToString();
    }

    static string Clip(string s) => s.Length <= MaxOutput ? s : s[..MaxOutput] + "\n… （输出较长，已截断展示）";

    static string ClipInput(string s) => s.Length <= 2400 ? s : s[..2400] + "\n…";
}
