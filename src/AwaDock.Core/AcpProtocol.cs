using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace AwaDock.Core;

/// <summary>ACP initialize 协商结果（协议版本、能力与 Agent 自述）。</summary>
public sealed record AcpInitializeInfo(
    int ProtocolVersion,
    bool LoadSession,
    bool ResumeSession,
    bool ListSessions,
    bool CloseSession,
    bool DeleteSession,
    bool SupportsSubagents,
    string AgentName,
    string AgentTitle,
    string AgentVersion)
{
    public string DisplayName => !string.IsNullOrWhiteSpace(AgentTitle) ? AgentTitle : (string.IsNullOrWhiteSpace(AgentName) ? "ACP Agent" : AgentName);

    public static AcpInitializeInfo Parse(JsonElement result)
    {
        var caps = J.Obj(result, "agentCapabilities");
        var promptCaps = J.Obj(caps, "promptCapabilities");
        var sessionCaps = J.Obj(caps, "sessionCapabilities");
        var info = J.Obj(result, "agentInfo");
        var meta = J.Obj(caps, "_meta");
        bool supportsSubagents = J.Bool(meta, "opencode/child-session-updates") || sessionCaps.ValueKind == JsonValueKind.Object && sessionCaps.TryGetProperty("subagents", out _);
        return new AcpInitializeInfo(
            ProtocolVersion: (int)J.Long(result, "protocolVersion"),
            LoadSession: J.Bool(caps, "loadSession"),
            ResumeSession: HasObject(sessionCaps, "resume"),
            ListSessions: HasObject(sessionCaps, "list"),
            CloseSession: HasObject(sessionCaps, "close"),
            DeleteSession: HasObject(sessionCaps, "delete"),
            SupportsSubagents: supportsSubagents,
            AgentName: J.Str(info, "name"),
            AgentTitle: J.Str(info, "title"),
            AgentVersion: J.Str(info, "version"));
    }

    static bool HasObject(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var v)) return false;
        return v.ValueKind == JsonValueKind.Object;
    }
}

/// <summary>ACP 会话配置项（模型 / 思考强度 / 模式等）的可选值。</summary>
public sealed record AcpConfigOptionValue(string Value, string Name, string Description = "");

/// <summary>ACP 会话配置项（session/new、session/resume 与 config_option_update 下发）。</summary>
public sealed record AcpConfigOption(
    string Id,
    string Name,
    string Category,
    string Type,
    string CurrentValue,
    IReadOnlyList<AcpConfigOptionValue> Options);

/// <summary>ACP 会话可用的斜杠命令（available_commands_update 下发）。</summary>
public sealed record AcpAvailableCommand(string Name, string Description = "");

/// <summary>session/new、session/resume 或 session/load 的结果。</summary>
public sealed record AcpSessionSetup
{
    public AcpSessionSetup(string sessionId, string modelDisplay) : this(sessionId, modelDisplay, Array.Empty<AcpConfigOption>())
    {
    }

    public AcpSessionSetup(string sessionId, string modelDisplay, IReadOnlyList<AcpConfigOption>? configOptions)
    {
        SessionId = sessionId ?? string.Empty;
        ModelDisplay = modelDisplay ?? string.Empty;
        ConfigOptions = configOptions ?? Array.Empty<AcpConfigOption>();
    }

    public string SessionId { get; init; }
    public string ModelDisplay { get; init; }
    public IReadOnlyList<AcpConfigOption> ConfigOptions { get; init; }
}

/// <summary>ACP prompt 回合结果。</summary>
public sealed record AcpPromptOutcome(string StopReason, bool IsCancelled, bool IsError, AgentEvent Usage);

/// <summary>构建 ACP（JSON-RPC 2.0 over stdio）出站消息；所有字符串都经 J.Quote 转义，NativeAOT 安全。</summary>
public static class AcpProtocol
{
    public const int ProtocolVersion = 1;

    public static string Quote(string? s) => J.Quote(s);
    public static string JsonStr(JsonElement e, string name) => J.Str(e, name);
    public static JsonElement JsonObj(JsonElement e, string name) => J.Obj(e, name);
    public static long JsonLong(JsonElement e, string name) => J.Long(e, name);

    public static string InitializeRequest(int id, string clientName, string clientTitle, string clientVersion) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id.ToString(CultureInfo.InvariantCulture) + ",\"method\":\"initialize\",\"params\":{" +
        "\"protocolVersion\":" + ProtocolVersion.ToString(CultureInfo.InvariantCulture) + "," +
        "\"clientCapabilities\":{" +
            "\"fs\":{\"readTextFile\":true,\"writeTextFile\":false}," +
            "\"subagents\":{}," +
            "\"_meta\":{\"opencode/child-session-updates\":true}," +
            "\"session\":{\"notices\":{}}" +
        "}," +
        "\"clientInfo\":{\"name\":" + J.Quote(clientName) + ",\"title\":" + J.Quote(clientTitle) + ",\"version\":" + J.Quote(clientVersion) + "}}}";

    public static string SessionNewRequest(int id, string cwd) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id.ToString(CultureInfo.InvariantCulture) + ",\"method\":\"session/new\",\"params\":{" +
        "\"cwd\":" + J.Quote(cwd) + ",\"mcpServers\":[]}}";

    public static string SessionResumeRequest(int id, string sessionId, string cwd) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id.ToString(CultureInfo.InvariantCulture) + ",\"method\":\"session/resume\",\"params\":{" +
        "\"sessionId\":" + J.Quote(sessionId) + ",\"cwd\":" + J.Quote(cwd) + ",\"mcpServers\":[]}}";

    public static string SessionLoadRequest(int id, string sessionId, string cwd) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id.ToString(CultureInfo.InvariantCulture) + ",\"method\":\"session/load\",\"params\":{" +
        "\"sessionId\":" + J.Quote(sessionId) + ",\"cwd\":" + J.Quote(cwd) + ",\"mcpServers\":[]}}";

    public static string SessionCloseRequest(int id, string sessionId) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id.ToString(CultureInfo.InvariantCulture) + ",\"method\":\"session/close\",\"params\":{\"sessionId\":" + J.Quote(sessionId) + "}}";

    public static string SessionSetConfigOptionRequest(int id, string sessionId, string configId, string value) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id.ToString(CultureInfo.InvariantCulture) + ",\"method\":\"session/set_config_option\",\"params\":{" +
        "\"sessionId\":" + J.Quote(sessionId) + ",\"configId\":" + J.Quote(configId) + ",\"value\":" + J.Quote(value) + "}}";

    public static string PromptRequest(int id, string sessionId, string text) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id.ToString(CultureInfo.InvariantCulture) + ",\"method\":\"session/prompt\",\"params\":{" +
        "\"sessionId\":" + J.Quote(sessionId) + ",\"prompt\":[{\"type\":\"text\",\"text\":" + J.Quote(text) + "}]}}";

    public static string CancelNotification(string sessionId) =>
        "{\"jsonrpc\":\"2.0\",\"method\":\"session/cancel\",\"params\":{\"sessionId\":" + J.Quote(sessionId) + "}}";

    public static string PermissionSelected(int id, string optionId) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id.ToString(CultureInfo.InvariantCulture) + ",\"result\":{\"outcome\":{\"outcome\":\"selected\",\"optionId\":" + J.Quote(optionId) + "}}}";

    public static string PermissionCancelled(int id) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id.ToString(CultureInfo.InvariantCulture) + ",\"result\":{\"outcome\":{\"outcome\":\"cancelled\"}}}";

    public static string JsonRpcResult(int id, string resultJson) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id.ToString(CultureInfo.InvariantCulture) + ",\"result\":" + resultJson + "}";

    public static string JsonRpcError(int id, int code, string message) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id.ToString(CultureInfo.InvariantCulture) + ",\"error\":{\"code\":" + code.ToString(CultureInfo.InvariantCulture) + ",\"message\":" + J.Quote(message) + "}}";

    public static AcpSessionSetup ParseSessionSetup(JsonElement result)
    {
        string sessionId = J.Str(result, "sessionId");
        var configOptions = ParseConfigOptions(result);
        string model = ModelValueOf(configOptions);
        return new AcpSessionSetup(sessionId, model, configOptions);
    }

    /// <summary>解析 configOptions 数组（session/new、session/resume、set_config_option 结果或 config_option_update）。</summary>
    public static IReadOnlyList<AcpConfigOption> ParseConfigOptions(JsonElement container)
    {
        JsonElement options;
        if (container.ValueKind == JsonValueKind.Array) options = container;
        else if (container.ValueKind == JsonValueKind.Object) options = J.Arr(container, "configOptions");
        else return Array.Empty<AcpConfigOption>();
        if (options.ValueKind != JsonValueKind.Array) return Array.Empty<AcpConfigOption>();

        var list = new List<AcpConfigOption>();
        foreach (var opt in options.EnumerateArray())
        {
            if (opt.ValueKind != JsonValueKind.Object) continue;
            string id = J.Str(opt, "id");
            string category = J.Str(opt, "category");
            if (id.Length == 0) id = category;
            if (id.Length == 0) continue;
            string name = J.Str(opt, "name");
            if (name.Length == 0) name = id;
            string type = J.Str(opt, "type");
            if (type.Length == 0) type = "select";
            string current = ScalarText(opt, "currentValue");

            var values = new List<AcpConfigOptionValue>();
            var arr = J.Arr(opt, "options");
            if (arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var v in arr.EnumerateArray())
                {
                    if (v.ValueKind != JsonValueKind.Object) continue;
                    string value = ScalarText(v, "value");
                    if (value.Length == 0) continue;
                    string vname = J.Str(v, "name");
                    if (vname.Length == 0) vname = value;
                    values.Add(new AcpConfigOptionValue(value, vname, J.Str(v, "description")));
                }
            }
            list.Add(new AcpConfigOption(id, name, category, type, current, values));
        }
        return list;
    }

    /// <summary>解析 available_commands_update 的 availableCommands 数组。</summary>
    public static IReadOnlyList<AcpAvailableCommand> ParseAvailableCommands(JsonElement container)
    {
        JsonElement arr;
        if (container.ValueKind == JsonValueKind.Array) arr = container;
        else if (container.ValueKind == JsonValueKind.Object) arr = J.Arr(container, "availableCommands");
        else return Array.Empty<AcpAvailableCommand>();
        if (arr.ValueKind != JsonValueKind.Array) return Array.Empty<AcpAvailableCommand>();

        var list = new List<AcpAvailableCommand>();
        foreach (var cmd in arr.EnumerateArray())
        {
            if (cmd.ValueKind != JsonValueKind.Object) continue;
            string name = J.Str(cmd, "name");
            if (name.Length == 0) continue;
            list.Add(new AcpAvailableCommand(name, J.Str(cmd, "description")));
        }
        return list;
    }

    /// <summary>从配置项列表中取模型当前值（category 或 id 为 model）。</summary>
    public static string ModelValueOf(IReadOnlyList<AcpConfigOption>? options)
    {
        if (options is null) return string.Empty;
        for (int i = 0; i < options.Count; i++)
        {
            var opt = options[i];
            if (string.Equals(opt.Category, "model", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(opt.Id, "model", StringComparison.OrdinalIgnoreCase))
                return opt.CurrentValue ?? string.Empty;
        }
        return string.Empty;
    }

    static string ScalarText(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var v)) return string.Empty;
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? string.Empty,
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => string.Empty,
        };
    }

    /// <summary>优先选择 allow_always，其次 allow_once；没有允许选项时拒绝。</summary>
    public static string PickPermissionOption(JsonElement param, out bool allowed)
    {
        string best = string.Empty;
        int bestRank = 99;
        var options = J.Arr(param, "options");
        if (options.ValueKind == JsonValueKind.Array)
        {
            foreach (var opt in options.EnumerateArray())
            {
                string id = J.Str(opt, "optionId");
                string kind = J.Str(opt, "kind");
                int rank = kind switch
                {
                    "allow_always" => 0,
                    "allow_once" => 1,
                    "reject_once" => 2,
                    "reject_always" => 3,
                    _ => 4,
                };
                if (rank < bestRank && id.Length > 0)
                {
                    bestRank = rank;
                    best = id;
                }
            }
        }
        allowed = bestRank <= 1 && best.Length > 0;
        return best;
    }

    public static AcpPromptOutcome ParsePromptOutcome(JsonElement result)
    {
        string stop = J.Str(result, "stopReason");
        var usage = J.Obj(result, "usage");
        var ev = new AgentEvent(
            AgentEventKind.Usage,
            InputTokens: J.LongAny(usage, "inputTokens", "input_tokens"),
            OutputTokens: J.LongAny(usage, "outputTokens", "output_tokens"),
            CacheRead: J.LongAny(usage, "cachedReadTokens", "cacheReadTokens", "cache_read_input_tokens"),
            CacheWrite: J.LongAny(usage, "cacheWriteTokens", "cache_creation_input_tokens"),
            ReasoningTokens: J.LongAny(usage, "thoughtTokens", "reasoningTokens"),
            Requests: 1);
        bool cancelled = string.Equals(stop, "cancelled", StringComparison.OrdinalIgnoreCase);
        bool isError = string.Equals(stop, "refusal", StringComparison.OrdinalIgnoreCase);
        return new AcpPromptOutcome(stop, cancelled, isError, ev);
    }
}

/// <summary>
/// 把 ACP session/update 通知映射为 AwaDock 统一的 AgentEvent 流。
/// 负责合并 tool_call / tool_call_update、还原 Diff、跟踪子 Agent 会话（subagent_update 与 child session updates）。
/// </summary>
public sealed class AcpSessionMapper
{
    sealed class ToolState
    {
        public string Id = string.Empty;
        public string Title = string.Empty;
        public string Name = string.Empty;
        public string Kind = string.Empty;
        public string ToolRaw = "other";
        public string RawInput = string.Empty;
        public string Output = string.Empty;
        public string RawOutput = string.Empty;
        public string Diff = string.Empty;
        public string Path = string.Empty;
        public string Status = "pending";
        public string EmittedInput = string.Empty;
        public bool Started;
        public bool Ended;
    }

    sealed class ChildState
    {
        public string SessionId = string.Empty;
        public string ParentId = string.Empty;
        public string Title = string.Empty;
        public string Description = string.Empty;
        public string Prompt = string.Empty;
        public string Transcript = string.Empty;
        public string State = string.Empty;
        public string StopReason = string.Empty;
        public string Cwd = string.Empty;
        public string Model = string.Empty;
        public long ContextUsed;
        public long ContextSize;
        public decimal Cost;
        public string LastKind = string.Empty;
        public string LastMessageId = string.Empty;
        public readonly Dictionary<string, ToolState> Tools = new(StringComparer.Ordinal);
    }

    sealed class PendingTaskInput
    {
        public string ToolCallId = string.Empty;
        public string Agent = string.Empty;
        public string Description = string.Empty;
        public string Prompt = string.Empty;
        public bool Used;
    }

    readonly string _rootSessionId;
    readonly bool _opencodeChildUpdates;
    readonly Dictionary<string, ToolState> _tools = new(StringComparer.Ordinal);
    readonly Dictionary<string, ChildState> _children = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> _childParent = new(StringComparer.Ordinal);
    readonly Dictionary<string, decimal> _lastCost = new(StringComparer.Ordinal);
    readonly List<PendingTaskInput> _pendingTaskInputs = [];
    readonly Dictionary<string, PendingTaskInput> _taskInputBySession = new(StringComparer.Ordinal);
    string _lastAssistantMessageId = string.Empty;

    public AcpSessionMapper(string rootSessionId, bool opencodeChildUpdates = false)
    {
        _rootSessionId = rootSessionId ?? string.Empty;
        _opencodeChildUpdates = opencodeChildUpdates;
    }

    public string RootSessionId => _rootSessionId;

    public int SubagentCount
    {
        get { lock (_children) return _children.Count; }
    }

    public bool HasActiveSubagents
    {
        get
        {
            lock (_children)
            {
                foreach (var c in _children.Values)
                {
                    if (string.Equals(c.State, "running", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(c.State, "requires_action", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// OpenCode 自定义的 opencode/session/child_update 通知：把子会话状态与更新导入为 SubagentUpdate 事件。
    /// </summary>
    public IReadOnlyList<AgentEvent> HandleOpenCodeChildUpdate(JsonElement param)
    {
        string childId = J.Str(param, "childSessionId");
        if (childId.Length == 0) return [];
        string parentId = J.Str(param, "parentSessionId");
        if (parentId.Length == 0) parentId = _rootSessionId;
        string title = J.Str(param, "title");
        var child = EnsureChild(childId, parentId, null);
        if (title.Length > 0) child.Title = title;
        AttachPendingTaskInput(child, title);
        string type = J.Str(param, "type");
        if (string.Equals(type, "status", StringComparison.OrdinalIgnoreCase))
        {
            string status = J.Str(param, "status").ToLowerInvariant();
            switch (status)
            {
                case "created":
                case "running":
                    child.State = "running";
                    child.StopReason = string.Empty;
                    break;
                case "completed":
                    child.State = "idle";
                    child.StopReason = "end_turn";
                    break;
                case "failed":
                case "error":
                    child.State = "idle";
                    child.StopReason = "error";
                    break;
                case "cancelled":
                    child.State = "idle";
                    child.StopReason = "cancelled";
                    break;
                case "idle":
                    child.State = "idle";
                    break;
            }
            return [ChildEvent(child)];
        }
        if (string.Equals(type, "update", StringComparison.OrdinalIgnoreCase))
        {
            var upd = J.Obj(param, "update");
            if (upd.ValueKind != JsonValueKind.Object) return [];
            if (!string.Equals(child.State, "idle", StringComparison.OrdinalIgnoreCase)) child.State = "running";
            return HandleChildUpdate(childId, upd);
        }
        return [];
    }

    void AttachPendingTaskInput(ChildState child, string title)
    {
        PendingTaskInput? pending = null;
        if (_taskInputBySession.TryGetValue(child.SessionId, out var byId)) pending = byId;
        else
        {
            foreach (var p in _pendingTaskInputs)
            {
                if (p.Used) continue;
                if (title.Length == 0 || p.Description.Length == 0 || string.Equals(p.Description, title, StringComparison.OrdinalIgnoreCase))
                {
                    pending = p;
                    break;
                }
            }
        }
        if (pending is null) return;
        pending.Used = true;
        if (pending.Prompt.Length > 0) child.Prompt = pending.Prompt;
        if (pending.Description.Length > 0) child.Description = pending.Description;
        if (pending.Agent.Length > 0 && child.Model.Length == 0) child.Model = pending.Agent;
    }

    void TrackSubagentToolCall(JsonElement update)
    {
        string id = J.Str(update, "toolCallId");
        var rawInput = J.Obj(update, "rawInput");
        string desc = rawInput.ValueKind == JsonValueKind.Object ? J.StrAny(rawInput, "description", "title", "name") : string.Empty;
        string prompt = rawInput.ValueKind == JsonValueKind.Object ? J.StrAny(rawInput, "prompt", "task", "description") : string.Empty;
        string agent = rawInput.ValueKind == JsonValueKind.Object ? J.Str(rawInput, "agent") : string.Empty;
        if (id.Length == 0) return;
        PendingTaskInput? p = null;
        foreach (var x in _pendingTaskInputs)
        {
            if (string.Equals(x.ToolCallId, id, StringComparison.Ordinal)) { p = x; break; }
        }
        if (p is null)
        {
            p = new PendingTaskInput { ToolCallId = id };
            _pendingTaskInputs.Add(p);
        }
        if (desc.Length > 0) p.Description = desc;
        if (prompt.Length > 0) p.Prompt = prompt;
        if (agent.Length > 0) p.Agent = agent;
        var meta = J.Obj(J.Obj(update, "rawOutput"), "metadata");
        string linked = J.Str(meta, "sessionID");
        if (linked.Length > 0) _taskInputBySession[linked] = p;
    }

    bool IsOpenCodeSubagentTool(JsonElement update)
    {
        string name = J.Str(update, "name");
        if (name.Length > 0 && ToolPresenter.NormalizeTool(name) == "subagent") return true;
        string id = J.Str(update, "toolCallId");
        if (id.Length == 0) return false;
        if (_tools.TryGetValue(id, out var st) && st.ToolRaw == "subagent") return true;
        for (int i = 0; i < _pendingTaskInputs.Count; i++)
        {
            if (string.Equals(_pendingTaskInputs[i].ToolCallId, id, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    public IReadOnlyList<AgentEvent> HandleUpdate(JsonElement param)
    {
        string sessionId = J.Str(param, "sessionId");
        var update = J.Obj(param, "update");
        if (update.ValueKind != JsonValueKind.Object) return [];

        if (sessionId.Length == 0) sessionId = _rootSessionId;

        // 斜杠命令列表属于根会话能力：即使 sessionId 尚未对齐也直接交给根会话处理。
        if (string.Equals(J.Str(update, "sessionUpdate"), "available_commands_update", StringComparison.Ordinal) &&
            (sessionId.Length == 0 || string.Equals(sessionId, _rootSessionId, StringComparison.Ordinal)))
            return HandleRootUpdate(update);

        // 非根会话且尚未登记的更新：某些 Agent 通过 _meta 直接推子会话事件，这里兜底建档避免丢内容。
        if (sessionId.Length > 0 && !string.Equals(sessionId, _rootSessionId, StringComparison.Ordinal) && !_childParent.ContainsKey(sessionId))
        {
            string kind0 = J.Str(update, "sessionUpdate");
            if (kind0 is not ("subagent_update" or "available_commands_update"))
                EnsureChild(sessionId, _rootSessionId, null);
        }

        if (_childParent.TryGetValue(sessionId, out string? parent))
        {
            if (string.Equals(J.Str(update, "sessionUpdate"), "subagent_update", StringComparison.Ordinal))
                return [HandleSubagentUpdate(sessionId, update)];
            return HandleChildUpdate(sessionId, update);
        }

        if (!string.Equals(sessionId, _rootSessionId, StringComparison.Ordinal) && _rootSessionId.Length > 0)
        {
            // 根会话之外没有登记的会话：同样作为子 Agent 处理。
            EnsureChild(sessionId, _rootSessionId, null);
            return HandleChildUpdate(sessionId, update);
        }

        return HandleRootUpdate(update);
    }

    IReadOnlyList<AgentEvent> HandleRootUpdate(JsonElement update)
    {
        string kind = J.Str(update, "sessionUpdate");
        switch (kind)
        {
            case "agent_message_chunk":
            {
                string text = ContentText(J.Obj(update, "content"));
                if (text.Length == 0) return [];
                string mid = J.Str(update, "messageId");
                bool newMessage = mid.Length > 0 && _lastAssistantMessageId.Length > 0 && !string.Equals(mid, _lastAssistantMessageId, StringComparison.Ordinal);
                _lastAssistantMessageId = mid;
                return [new AgentEvent(AgentEventKind.Text, Text: newMessage ? "\n\n" + text : text, Delta: true)];
            }
            case "agent_thought_chunk":
            {
                string text = ContentText(J.Obj(update, "content"));
                return text.Length == 0 ? [] : [new AgentEvent(AgentEventKind.Thinking, Text: text, Delta: true)];
            }
            case "tool_call":
                if (_opencodeChildUpdates && IsOpenCodeSubagentTool(update)) { TrackSubagentToolCall(update); return []; }
                return HandleToolCall(_tools, update);
            case "tool_call_update":
                if (_opencodeChildUpdates && IsOpenCodeSubagentTool(update)) { TrackSubagentToolCall(update); return []; }
                return HandleToolCallUpdate(_tools, update);
            case "plan":
                return BuildPlanEvents(update);
            case "subagent_update":
                return [HandleSubagentUpdate(_rootSessionId, update)];
            case "usage_update":
                return BuildUsageEvents(_rootSessionId, update);
            case "session_info_update":
            {
                string title = J.Str(update, "title");
                return title.Length == 0 ? [] : [new AgentEvent(AgentEventKind.SessionTitle, Text: title)];
            }
            case "config_option_update":
            {
                var options = AcpProtocol.ParseConfigOptions(update);
                string model = AcpProtocol.ModelValueOf(options);
                if (model.Length == 0) model = FindModel(update);
                if (options.Count > 0)
                    return [new AgentEvent(AgentEventKind.ConfigOptions, Model: model, ConfigOptions: options)];
                return model.Length > 0 ? [new AgentEvent(AgentEventKind.SessionInit, Model: model)] : [];
            }
            case "available_commands_update":
            {
                var commands = AcpProtocol.ParseAvailableCommands(update);
                return [new AgentEvent(AgentEventKind.AvailableCommands, Commands: commands)];
            }
            case "notice":
            {
                string title = J.Str(update, "title");
                string desc = J.Str(update, "description");
                string text = title.Length > 0 && desc.Length > 0 ? title + "：" + desc : (title.Length > 0 ? title : desc);
                return text.Length == 0 ? [] : [new AgentEvent(AgentEventKind.Notice, Text: text)];
            }
            default:
                return [];
        }
    }

    IReadOnlyList<AgentEvent> HandleChildUpdate(string childId, JsonElement update)
    {
        var child = EnsureChild(childId, _childParent.TryGetValue(childId, out var p) ? p : _rootSessionId, null);
        string kind = J.Str(update, "sessionUpdate");
        switch (kind)
        {
            case "agent_message_chunk":
            {
                string text = ContentText(J.Obj(update, "content"));
                if (text.Length == 0) return [];
                child.Transcript = AppendTranscript(child.Transcript, text, child.LastKind == "text" && string.Equals(child.LastMessageId, J.Str(update, "messageId")));
                child.LastKind = "text";
                child.LastMessageId = J.Str(update, "messageId");
                if (child.State.Length == 0) child.State = "running";
                return [ChildEvent(child)];
            }
            case "agent_thought_chunk":
                child.LastKind = "thinking";
                return [];
            case "session_message":
            {
                var content = J.Arr(update, "content");
                string text = ContentArrayText(content);
                if (text.Length > 0)
                {
                    child.Prompt = text;
                    child.LastKind = "prompt";
                }
                return [ChildEvent(child)];
            }
            case "session_message_chunk":
            {
                string text = ContentText(J.Obj(update, "content"));
                if (text.Length > 0)
                {
                    child.Prompt = AppendTranscript(child.Prompt, text, child.LastKind == "prompt" || child.LastKind == "prompt-meta");
                    child.LastKind = "prompt";
                }
                return [ChildEvent(child)];
            }
            case "tool_call":
            {
                var evs = HandleToolCall(child.Tools, update);
                AppendChildToolActivity(child, child.Tools, update, isUpdate: false);
                return [ChildEvent(child)];
            }
            case "tool_call_update":
            {
                HandleToolCallUpdate(child.Tools, update);
                AppendChildToolActivity(child, child.Tools, update, isUpdate: true);
                return [ChildEvent(child)];
            }
            case "plan":
                child.Transcript = AppendLine(child.Transcript, "计划：" + string.Join("；", PlanEntries(update)));
                return [ChildEvent(child)];
            case "usage_update":
            {
                child.ContextUsed = J.Long(update, "used");
                child.ContextSize = J.Long(update, "size");
                child.Cost = J.Dec(J.Obj(update, "cost"), "amount");
                return [ChildEvent(child)];
            }
            case "session_info_update":
            {
                string model = J.Str(update, "model");
                if (model.Length > 0) child.Model = model;
                return [ChildEvent(child)];
            }
            case "config_option_update":
            {
                string model = FindModel(update);
                if (model.Length > 0)
                {
                    child.Model = model;
                    return [ChildEvent(child)];
                }
                return [];
            }
            case "notice":
            {
                string t = J.Str(update, "title");
                if (t.Length > 0)
                {
                    child.Transcript = AppendLine(child.Transcript, "提示：" + t);
                    return [ChildEvent(child)];
                }
                return [];
            }
            default:
                return [];
        }
    }

    AgentEvent HandleSubagentUpdate(string parentId, JsonElement update)
    {
        string childId = J.Str(update, "sessionId");
        var child = EnsureChild(childId, parentId, update);
        string title = J.Str(update, "title");
        string desc = J.Str(update, "description");
        string cwd = J.Str(update, "cwd");
        if (title.Length > 0) child.Title = title;
        if (desc.Length > 0) child.Description = desc;
        if (cwd.Length > 0) child.Cwd = cwd;
        var state = J.Obj(update, "state");
        if (state.ValueKind == JsonValueKind.Object)
        {
            string st = J.Str(state, "state");
            if (st.Length > 0) child.State = st;
            string stop = J.Str(state, "stopReason");
            if (state.TryGetProperty("stopReason", out var sr))
                child.StopReason = sr.ValueKind == JsonValueKind.String ? sr.GetString() ?? string.Empty : string.Empty;
            else if (st.Length > 0)
                child.StopReason = string.Empty;
            if (stop.Length > 0 && !string.Equals(stop, child.StopReason, StringComparison.Ordinal)) child.StopReason = stop;
            var err = J.Obj(state, "error");
            if (err.ValueKind == JsonValueKind.Object)
                child.Transcript = AppendLine(child.Transcript, "错误：" + J.Str(err, "message"));
        }
        return ChildEvent(child);
    }

    ChildState EnsureChild(string childId, string parentId, JsonElement? update)
    {
        if (!_children.TryGetValue(childId, out var child))
        {
            lock (_children)
            {
                if (!_children.TryGetValue(childId, out child))
                {
                    child = new ChildState
                    {
                        SessionId = childId,
                        ParentId = parentId.Length > 0 ? parentId : _rootSessionId,
                        Title = "子 Agent",
                    };
                    _children[childId] = child;
                    _childParent[childId] = child.ParentId;
                }
            }
        }
        else if (parentId.Length > 0 && !string.Equals(child.ParentId, parentId, StringComparison.Ordinal))
        {
            // 第一宣布的父会话为准；后续不迁移。
        }
        if (child.Title.Length == 0) child.Title = "子 Agent";
        return child;
    }

    AgentEvent ChildEvent(ChildState c)
    {
        string meta = string.Empty;
        if (!string.IsNullOrEmpty(c.Model)) meta = c.Model;
        else if (!string.IsNullOrEmpty(c.Cwd)) meta = c.Cwd;
        return new AgentEvent(
            AgentEventKind.SubagentUpdate,
            Text: c.Title,
            CallId: c.SessionId,
            Input: string.IsNullOrWhiteSpace(c.Prompt) ? c.Description : c.Prompt,
            Output: c.Transcript,
            IsError: string.Equals(c.StopReason, "error", StringComparison.OrdinalIgnoreCase),
            InputTokens: c.ContextUsed,
            OutputTokens: 0,
            ExternalSessionId: _rootSessionId,
            Model: c.Model,
            CostUsd: 0m,
            State: c.State,
            Meta: c.StopReason.Length > 0 ? (meta.Length > 0 ? meta + " · " + c.StopReason : c.StopReason) : meta);
    }

    static void AppendChildToolActivity(ChildState child, Dictionary<string, ToolState> tools, JsonElement update, bool isUpdate)
    {
        string id = J.Str(update, "toolCallId");
        if (id.Length == 0 || !tools.TryGetValue(id, out var tool)) return;
        if (!isUpdate)
        {
            if (!string.IsNullOrWhiteSpace(tool.Title))
                child.Transcript = AppendLine(child.Transcript, "工具：" + tool.Title);
        }
        if (string.Equals(tool.Status, "completed", StringComparison.Ordinal) || string.Equals(tool.Status, "failed", StringComparison.Ordinal))
        {
            string outText = ToolOutput(tool);
            if (outText.Length > 0 && !string.Equals(outText, tool.Title, StringComparison.Ordinal))
            {
                string clipped = outText.Length > 400 ? outText[..400] + "…" : outText;
                child.Transcript = AppendLine(child.Transcript, clipped);
            }
        }
    }

    static IReadOnlyList<AgentEvent> HandleToolCall(Dictionary<string, ToolState> tools, JsonElement update)
    {
        string id = J.Str(update, "toolCallId");
        if (id.Length == 0) return [];
        if (!tools.TryGetValue(id, out var tool))
        {
            tool = new ToolState { Id = id };
            tools[id] = tool;
        }
        ApplyToolFields(tool, update, isInitial: true);
        var events = new List<AgentEvent>();
        if (!tool.Started)
        {
            tool.Started = true;
            string input0 = BuildToolInput(tool);
            tool.EmittedInput = input0;
            events.Add(new AgentEvent(AgentEventKind.ToolStart,
                CallId: tool.Id,
                ToolRaw: tool.ToolRaw,
                Input: input0));
        }
        if (IsTerminal(tool.Status) && !tool.Ended)
        {
            tool.Ended = true;
            events.Add(BuildToolEnd(tool));
        }
        return events;
    }

    static IReadOnlyList<AgentEvent> HandleToolCallUpdate(Dictionary<string, ToolState> tools, JsonElement update)
    {
        string id = J.Str(update, "toolCallId");
        if (id.Length == 0) return [];
        if (!tools.TryGetValue(id, out var tool))
        {
            tool = new ToolState { Id = id };
            tools[id] = tool;
        }
        ApplyToolFields(tool, update, isInitial: false);
        var events = new List<AgentEvent>();
        if (!tool.Started)
        {
            tool.Started = true;
            string input0 = BuildToolInput(tool);
            tool.EmittedInput = input0;
            events.Add(new AgentEvent(AgentEventKind.ToolStart,
                CallId: tool.Id,
                ToolRaw: tool.ToolRaw,
                Input: input0));
        }
        else if (!IsTerminal(tool.Status) && !tool.Ended)
        {
            string input = BuildToolInput(tool);
            if (!string.Equals(input, tool.EmittedInput, StringComparison.Ordinal))
            {
                tool.EmittedInput = input;
                events.Add(new AgentEvent(AgentEventKind.ToolStart,
                    CallId: tool.Id,
                    ToolRaw: tool.ToolRaw,
                    Input: input));
            }
        }
        if (IsTerminal(tool.Status) && !tool.Ended)
        {
            tool.Ended = true;
            events.Add(BuildToolEnd(tool));
        }
        return events;
    }

    static void ApplyToolFields(ToolState tool, JsonElement update, bool isInitial)
    {
        string title = J.Str(update, "title");
        if (title.Length > 0) tool.Title = title;
        string name = J.Str(update, "name");
        if (name.Length > 0) tool.Name = name;
        string kind = J.Str(update, "kind");
        if (kind.Length > 0) tool.Kind = kind;
        string status = J.Str(update, "status");
        if (status.Length > 0) tool.Status = status;
        else if (isInitial && tool.Status.Length == 0) tool.Status = "pending";

        if (update.TryGetProperty("rawInput", out var ri) && ri.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            tool.RawInput = ri.ValueKind == JsonValueKind.String ? (ri.GetString() ?? string.Empty) : ri.GetRawText();
        if (update.TryGetProperty("rawOutput", out var ro) && ro.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            tool.RawOutput = ro.ValueKind == JsonValueKind.String ? (ro.GetString() ?? string.Empty) : ro.GetRawText();

        var locations = J.Arr(update, "locations");
        if (locations.ValueKind == JsonValueKind.Array)
        {
            foreach (var loc in locations.EnumerateArray())
            {
                string path = J.Str(loc, "path");
                if (path.Length > 0) { tool.Path = path; break; }
            }
        }

        if (update.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            var texts = new List<string>();
            string diff = string.Empty;
            foreach (var item in content.EnumerateArray())
            {
                string type = J.Str(item, "type");
                if (type == "content")
                {
                    string t = ContentText(J.Obj(item, "content"));
                    if (t.Length > 0) texts.Add(t);
                }
                else if (type == "diff")
                {
                    string path = J.Str(item, "path");
                    string oldText = J.Str(item, "oldText");
                    string newText = J.Str(item, "newText");
                    if (path.Length > 0) tool.Path = path;
                    diff = BuildUnifiedDiff(path.Length > 0 ? path : tool.Path, oldText, newText);
                }
                else if (type == "session")
                {
                    string sid = J.Str(item, "sessionId");
                    if (sid.Length > 0 && tool.Path.Length == 0)
                        tool.Path = string.Empty;
                }
            }
            if (texts.Count > 0) tool.Output = string.Join("\n", texts);
            if (diff.Length > 0) tool.Diff = diff;
        }

        tool.ToolRaw = MapToolRaw(tool.Kind, tool.Name, tool.Title);
    }

    static AgentEvent BuildToolEnd(ToolState tool) => new(
        AgentEventKind.ToolEnd,
        CallId: tool.Id,
        ToolRaw: tool.ToolRaw,
        Input: BuildToolInput(tool),
        Output: ToolOutput(tool),
        IsError: string.Equals(tool.Status, "failed", StringComparison.OrdinalIgnoreCase),
        Diff: tool.Diff);

    static string ToolOutput(ToolState tool)
    {
        if (tool.Output.Length > 0) return tool.Output;
        if (tool.RawOutput.Length > 0)
        {
            string raw = tool.RawOutput.Trim();
            if (raw.StartsWith('{') || raw.StartsWith('['))
            {
                try
                {
                    using var doc = JsonDocument.Parse(raw);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var key in new[] { "output", "text", "stdout", "content", "result", "error", "message" })
                        {
                            string v = J.Str(doc.RootElement, key);
                            if (v.Length > 0) return v;
                        }
                    }
                }
                catch (JsonException)
                {
                }
            }
            return raw;
        }
        return string.Empty;
    }

    static bool IsTerminal(string status) =>
        string.Equals(status, "completed", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase);

    static string MapToolRaw(string kind, string name, string title)
    {
        string n = (name ?? string.Empty).Trim().ToLowerInvariant();
        if (n.Length > 0)
        {
            string norm = ToolPresenter.NormalizeTool(n);
            if (norm != "other") return norm;
        }
        return kind.ToLowerInvariant() switch
        {
            "read" => "read",
            "edit" => "edit",
            "delete" => "write",
            "move" => "edit",
            "search" => "search",
            "execute" => "shell",
            "fetch" => "web",
            "think" => "todo",
            _ => "other",
        };
    }

    static string BuildToolInput(ToolState tool)
    {
        JsonElement root = default;
        bool parsed = false;
        string raw = tool.RawInput.Trim();
        if (raw.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(raw);
                root = doc.RootElement.Clone();
                parsed = root.ValueKind == JsonValueKind.Object;
            }
            catch (JsonException)
            {
                parsed = false;
            }
        }

        string path = parsed ? FirstPath(root) : string.Empty;
        if (path.Length == 0) path = tool.Path;
        string title = tool.Title ?? string.Empty;

        switch (tool.ToolRaw)
        {
            case "read":
            {
                string target = path.Length > 0 ? path : title;
                return target.StartsWith('{') ? raw : "{\"filePath\":" + J.Quote(target) + "}";
            }
            case "edit":
            case "write":
            {
                string newText = parsed ? J.StrAny(root, "newString", "new_string", "newText", "content", "new") : string.Empty;
                string oldText = parsed ? J.StrAny(root, "oldString", "old_string", "oldText", "old", "content") : string.Empty;
                if (newText.Length == 0 && tool.Diff.Length > 0) newText = ExtractDiffNewText(tool.Diff);
                if (oldText.Length == 0 && tool.Diff.Length > 0) oldText = ExtractDiffOldText(tool.Diff);
                return "{\"filePath\":" + J.Quote(path) + ",\"oldString\":" + J.Quote(oldText) + ",\"newString\":" + J.Quote(newText) + "}";
            }
            case "shell":
            {
                string cmd = parsed ? J.StrAny(root, "command", "cmd", "script", "cmdline") : string.Empty;
                if (cmd.Length == 0) cmd = raw.Length > 0 && !raw.StartsWith('{') ? raw : title;
                return "{\"command\":" + J.Quote(cmd) + "}";
            }
            case "search":
            case "glob":
            {
                string pattern = parsed ? J.StrAny(root, "pattern", "query", "regex", "path") : string.Empty;
                if (pattern.Length == 0) pattern = title;
                return "{\"pattern\":" + J.Quote(pattern) + ",\"path\":" + J.Quote(path) + "}";
            }
            case "subagent":
            {
                string desc = parsed ? J.StrAny(root, "description", "name", "title", "agent") : string.Empty;
                string prompt = parsed ? J.StrAny(root, "prompt", "task", "description") : string.Empty;
                if (desc.Length == 0) desc = title;
                if (prompt.Length == 0) prompt = title;
                return "{\"description\":" + J.Quote(desc) + ",\"prompt\":" + J.Quote(prompt) + "}";
            }
            case "web":
            {
                string q = parsed ? J.StrAny(root, "url", "query", "q", "pattern") : string.Empty;
                if (q.Length == 0) q = title;
                return "{\"query\":" + J.Quote(q) + "}";
            }
            case "todo":
                return parsed ? raw : "{\"summary\":" + J.Quote(title) + "}";
            default:
                if (raw.Length > 0) return raw;
                return title;
        }
    }

    static string FirstPath(JsonElement root)
    {
        foreach (var k in new[] { "filePath", "file_path", "path", "file", "targetFile", "notebook_path" })
        {
            string v = J.Str(root, k);
            if (v.Length > 0) return v;
        }
        return string.Empty;
    }

    static IReadOnlyList<AgentEvent> BuildPlanEvents(JsonElement update)
    {
        var entries = PlanEntries(update);
        if (entries.Count == 0) return [];
        string text = string.Join("\n", entries.Select(e => "- " + e));
        return
        [
            new AgentEvent(AgentEventKind.ToolEnd,
                CallId: "plan",
                ToolRaw: "todo",
                Input: "{\"summary\":\"执行计划\"}",
                Output: text,
                IsError: false)
        ];
    }

    static IReadOnlyList<string> PlanEntries(JsonElement update)
    {
        var list = new List<string>();
        var arr = J.Arr(update, "entries");
        if (arr.ValueKind != JsonValueKind.Array) return list;
        foreach (var e in arr.EnumerateArray())
        {
            string content = J.Str(e, "content");
            if (content.Length == 0) continue;
            string status = J.Str(e, "status");
            string mark = status switch { "completed" => "✓", "in_progress" => "…", _ => "·" };
            list.Add(mark + " " + content);
        }
        return list;
    }

    IReadOnlyList<AgentEvent> BuildUsageEvents(string sessionId, JsonElement update)
    {
        var events = new List<AgentEvent>();
        decimal cost = J.Dec(J.Obj(update, "cost"), "amount");
        if (cost > 0)
        {
            _lastCost.TryGetValue(sessionId, out decimal prev);
            decimal delta = cost - prev;
            if (delta > 0)
            {
                _lastCost[sessionId] = cost;
                events.Add(new AgentEvent(AgentEventKind.Usage, CostUsd: delta, Requests: 0,
                    InputTokens: 0, OutputTokens: 0));
            }
            else
            {
                _lastCost[sessionId] = cost;
            }
        }
        return events;
    }

    static string FindModel(JsonElement update)
    {
        var options = J.Arr(update, "configOptions");
        if (options.ValueKind != JsonValueKind.Array) return string.Empty;
        foreach (var opt in options.EnumerateArray())
        {
            string category = J.Str(opt, "category");
            string id = J.Str(opt, "id");
            if (string.Equals(category, "model", StringComparison.OrdinalIgnoreCase) || string.Equals(id, "model", StringComparison.OrdinalIgnoreCase))
                return J.Str(opt, "currentValue");
        }
        return string.Empty;
    }

    static string ContentText(JsonElement block)
    {
        if (block.ValueKind != JsonValueKind.Object) return string.Empty;
        return J.Str(block, "type") switch
        {
            "text" => J.Str(block, "text"),
            "resource" => J.Str(J.Obj(block, "resource"), "text"),
            "resource_link" => J.StrAny(block, "title", "name", "uri"),
            _ => string.Empty,
        };
    }

    static string ContentArrayText(JsonElement arr)
    {
        if (arr.ValueKind != JsonValueKind.Array) return string.Empty;
        var parts = new List<string>();
        foreach (var b in arr.EnumerateArray())
        {
            string t = ContentText(b);
            if (t.Length > 0) parts.Add(t);
        }
        return string.Join("\n", parts);
    }

    static string AppendTranscript(string current, string delta, bool append)
    {
        if (delta.Length == 0) return current;
        if (current.Length == 0) return delta;
        if (append) return current + delta;
        return current.EndsWith('\n') || delta.StartsWith('\n') ? current + delta : current + "\n" + delta;
    }

    static string AppendLine(string current, string line)
    {
        if (line.Length == 0) return current;
        if (current.Length == 0) return line;
        return current.EndsWith('\n') ? current + line : current + "\n" + line;
    }

    public static string BuildUnifiedDiff(string path, string oldText, string newText)
    {
        if (oldText.Length == 0 && newText.Length == 0) return string.Empty;
        string p = string.IsNullOrWhiteSpace(path) ? "file" : path.Replace('\\', '/');
        var oldLines = (oldText ?? string.Empty).Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        var newLines = (newText ?? string.Empty).Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        if (oldText.Length == 0) oldLines = [];
        if (newText.Length == 0) newLines = [];
        int min = Math.Min(oldLines.Length, newLines.Length);
        int prefix = 0;
        while (prefix < min && string.Equals(oldLines[prefix], newLines[prefix], StringComparison.Ordinal)) prefix++;
        int suffix = 0;
        while (suffix < min - prefix && string.Equals(oldLines[oldLines.Length - 1 - suffix], newLines[newLines.Length - 1 - suffix], StringComparison.Ordinal)) suffix++;
        var sb = new StringBuilder();
        sb.Append("--- a/").Append(p).Append('\n');
        sb.Append("+++ b/").Append(p).Append('\n');
        sb.Append("@@ -1,").Append(oldLines.Length.ToString(CultureInfo.InvariantCulture))
          .Append(" +1,").Append(newLines.Length.ToString(CultureInfo.InvariantCulture)).Append(" @@\n");
        for (int i = 0; i < prefix; i++) sb.Append(' ').Append(oldLines[i]).Append('\n');
        for (int i = prefix; i < oldLines.Length - suffix; i++) sb.Append('-').Append(oldLines[i]).Append('\n');
        for (int i = prefix; i < newLines.Length - suffix; i++) sb.Append('+').Append(newLines[i]).Append('\n');
        for (int i = oldLines.Length - suffix; i < oldLines.Length; i++) sb.Append(' ').Append(oldLines[i]).Append('\n');
        return sb.ToString();
    }

    static string ExtractDiffNewText(string diff)
    {
        var sb = new StringBuilder();
        foreach (var raw in diff.Replace("\r\n", "\n").Split('\n'))
        {
            if (raw.StartsWith("+++", StringComparison.Ordinal)) continue;
            if (raw.StartsWith('+')) sb.Append(raw.Length > 1 ? raw[1..] : string.Empty).Append('\n');
        }
        return sb.ToString().TrimEnd('\n');
    }

    static string ExtractDiffOldText(string diff)
    {
        var sb = new StringBuilder();
        foreach (var raw in diff.Replace("\r\n", "\n").Split('\n'))
        {
            if (raw.StartsWith("---", StringComparison.Ordinal)) continue;
            if (raw.StartsWith('-')) sb.Append(raw.Length > 1 ? raw[1..] : string.Empty).Append('\n');
        }
        return sb.ToString().TrimEnd('\n');
    }
}
