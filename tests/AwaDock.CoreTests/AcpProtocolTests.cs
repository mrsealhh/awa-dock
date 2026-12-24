using System;
using System.Linq;
using System.Text.Json;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class AcpProtocolTests
{
    static JsonElement Json(string raw)
    {
        var doc = JsonDocument.Parse(raw);
        return doc.RootElement.Clone();
    }

    static JsonElement Update(string raw) => Json(raw);

    [Fact]
    public void Initialize_ParsesOpenCodeCapabilities_AndInfo()
    {
        var init = AcpInitializeInfo.Parse(Json("""
        {
          "protocolVersion": 1,
          "agentCapabilities": {
            "loadSession": true,
            "promptCapabilities": { "embeddedContext": true, "image": true },
            "sessionCapabilities": { "additionalDirectories": {}, "close": {}, "delete": {}, "list": {}, "resume": {} },
            "_meta": { "opencode/child-session-updates": true }
          },
          "agentInfo": { "name": "OpenCode", "version": "2.6.6" }
        }
        """));
        Assert.Equal(1, init.ProtocolVersion);
        Assert.True(init.LoadSession);
        Assert.True(init.ResumeSession);
        Assert.True(init.ListSessions);
        Assert.True(init.CloseSession);
        Assert.True(init.DeleteSession);
        Assert.True(init.SupportsSubagents);
        Assert.Equal("OpenCode", init.DisplayName);
        Assert.Equal("2.6.6", init.AgentVersion);
    }

    [Fact]
    public void SessionSetup_ReadsSessionId_AndModelCurrentValue()
    {
        var setup = AcpProtocol.ParseSessionSetup(Json("""
        {
          "sessionId": "ses_abc",
          "configOptions": [
            { "id": "model", "name": "Model", "category": "model", "type": "select", "currentValue": "magpie/opencode-alipay/deepseek-v4.1-flash", "options": [] }
          ]
        }
        """));
        Assert.Equal("ses_abc", setup.SessionId);
        Assert.Equal("magpie/opencode-alipay/deepseek-v4.1-flash", setup.ModelDisplay);
    }

    [Fact]
    public void SessionSetup_ParsesFullConfigOptions_AndModelDisplay()
    {
        var setup = AcpProtocol.ParseSessionSetup(Json("""
        {
          "sessionId": "ses_cfg",
          "configOptions": [
            {
              "id": "model", "name": "Model", "category": "model", "type": "select",
              "currentValue": "magpie/opencode-alipay/deepseek-v4.1-flash",
              "options": [
                { "value": "deepseek/deepseek-v4-pro", "name": "DeepSeek / DeepSeek V4 Pro" },
                { "value": "magpie/opencode-alipay/deepseek-v4.1-flash", "name": "DeepSeek V4.1 Flash" }
              ]
            },
            {
              "id": "effort", "name": "Effort", "category": "thought_level", "type": "select",
              "currentValue": "default",
              "options": [ { "value": "high", "name": "High" }, { "value": "default", "name": "Default" } ]
            },
            {
              "id": "mode", "name": "Session Mode", "category": "mode", "type": "select",
              "currentValue": "build",
              "options": [
                { "value": "build", "name": "Build", "description": "The default agent." },
                { "value": "plan", "name": "Plan", "description": "Read-only planning." }
              ]
            }
          ]
        }
        """));
        Assert.Equal("ses_cfg", setup.SessionId);
        Assert.Equal("magpie/opencode-alipay/deepseek-v4.1-flash", setup.ModelDisplay);
        Assert.Equal(3, setup.ConfigOptions.Count);
        var model = setup.ConfigOptions[0];
        Assert.Equal("model", model.Id);
        Assert.Equal("model", model.Category);
        Assert.Equal("select", model.Type);
        Assert.Equal(2, model.Options.Count);
        var effort = setup.ConfigOptions[1];
        Assert.Equal("thought_level", effort.Category);
        Assert.Equal("default", effort.CurrentValue);
        var mode = setup.ConfigOptions[2];
        Assert.Equal("plan", mode.Options[1].Value);
        Assert.Equal("Read-only planning.", mode.Options[1].Description);
        Assert.Equal("The default agent.", mode.Options[0].Description);
    }

    [Fact]
    public void ConfigOptions_ParseFromSetConfigOptionResult_AndMergeCurrentValue()
    {
        var options = AcpProtocol.ParseConfigOptions(Json("""
        { "configOptions": [
          { "id": "mode", "name": "Session Mode", "category": "mode", "type": "select", "currentValue": "plan",
            "options": [ { "value": "build", "name": "Build" }, { "value": "plan", "name": "Plan" } ] }
        ] }
        """));
        var opt = Assert.Single(options);
        Assert.Equal("plan", opt.CurrentValue);
        Assert.Equal("", AcpProtocol.ModelValueOf(options));
        Assert.Empty(AcpProtocol.ParseConfigOptions(Json("""{ "sessionId": "s" }""")));
    }

    [Fact]
    public void SetConfigOptionRequest_ProducesValidJson_WithEscaping()
    {
        using var doc = JsonDocument.Parse(AcpProtocol.SessionSetConfigOptionRequest(7, "ses_1", "mode", "plan\"x"));
        var root = doc.RootElement;
        Assert.Equal("2.0", root.GetProperty("jsonrpc").GetString());
        Assert.Equal(7, root.GetProperty("id").GetInt32());
        Assert.Equal("session/set_config_option", root.GetProperty("method").GetString());
        var p = root.GetProperty("params");
        Assert.Equal("ses_1", p.GetProperty("sessionId").GetString());
        Assert.Equal("mode", p.GetProperty("configId").GetString());
        Assert.Equal("plan\"x", p.GetProperty("value").GetString());
    }

    [Fact]
    public void Mapper_ConfigOptionUpdate_EmitsConfigOptionsEvent()
    {
        var mapper = new AcpSessionMapper("root");
        var events = mapper.HandleUpdate(Update("""
        {
          "sessionId": "root",
          "update": {
            "sessionUpdate": "config_option_update",
            "configOptions": [
              { "id": "model", "name": "Model", "category": "model", "type": "select", "currentValue": "deepseek/deepseek-v4-pro", "options": [ { "value": "deepseek/deepseek-v4-pro", "name": "DeepSeek V4 Pro" } ] },
              { "id": "mode", "name": "Session Mode", "category": "mode", "type": "select", "currentValue": "plan", "options": [ { "value": "plan", "name": "Plan" } ] }
            ]
          }
        }
        """));
        var ev = Assert.Single(events);
        Assert.Equal(AgentEventKind.ConfigOptions, ev.Kind);
        Assert.Equal("deepseek/deepseek-v4-pro", ev.Model);
        Assert.NotNull(ev.ConfigOptions);
        Assert.Equal(2, ev.ConfigOptions!.Count);
        Assert.Equal("plan", ev.ConfigOptions[1].CurrentValue);
    }

    [Fact]
    public void Mapper_AvailableCommandsUpdate_EmitsAvailableCommandsEvent()
    {
        var mapper = new AcpSessionMapper("root");
        var events = mapper.HandleUpdate(Update("""
        {
          "sessionId": "root",
          "update": {
            "sessionUpdate": "available_commands_update",
            "availableCommands": [
              { "name": "init", "description": "guided AGENTS.md setup" },
              { "name": "review", "description": "review changes [commit|branch|pr], defaults to uncommitted" },
              { "description": "missing name should be skipped" }
            ]
          }
        }
        """));
        var ev = Assert.Single(events);
        Assert.Equal(AgentEventKind.AvailableCommands, ev.Kind);
        Assert.NotNull(ev.Commands);
        Assert.Equal(2, ev.Commands!.Count);
        Assert.Equal("init", ev.Commands[0].Name);
        Assert.Equal("guided AGENTS.md setup", ev.Commands[0].Description);
        Assert.Equal("review", ev.Commands[1].Name);
    }

    [Fact]
    public void PromptOutcome_ParsesUsage_FromRealAcpShape()
    {
        var outcome = AcpProtocol.ParsePromptOutcome(Json("""
        { "stopReason": "end_turn", "usage": { "inputTokens": 3760, "outputTokens": 3, "totalTokens": 14772, "thoughtTokens": 1, "cachedReadTokens": 11008 } }
        """));
        Assert.Equal("end_turn", outcome.StopReason);
        Assert.False(outcome.IsCancelled);
        Assert.False(outcome.IsError);
        Assert.Equal(3760, outcome.Usage.InputTokens);
        Assert.Equal(3, outcome.Usage.OutputTokens);
        Assert.Equal(1, outcome.Usage.ReasoningTokens);
        Assert.Equal(11008, outcome.Usage.CacheRead);
        Assert.Equal(1, outcome.Usage.Requests);
    }

    [Fact]
    public void RequestBuilders_ProduceValidJson_WithEscaping()
    {
        string text = "line1\n\"quoted\" \\ 中文";
        using var init = JsonDocument.Parse(AcpProtocol.InitializeRequest(1, "awadock", "AwaDock", "1.0.1"));
        Assert.Equal("initialize", init.RootElement.GetProperty("method").GetString());
        Assert.Equal(1, init.RootElement.GetProperty("params").GetProperty("protocolVersion").GetInt32());
        Assert.True(init.RootElement.GetProperty("params").GetProperty("clientCapabilities").TryGetProperty("subagents", out _));
        Assert.True(init.RootElement.GetProperty("params").GetProperty("clientCapabilities").GetProperty("_meta").GetProperty("opencode/child-session-updates").GetBoolean());

        using var prompt = JsonDocument.Parse(AcpProtocol.PromptRequest(3, "ses_1", text));
        Assert.Equal(text, prompt.RootElement.GetProperty("params").GetProperty("prompt")[0].GetProperty("text").GetString());
        Assert.Equal("ses_1", prompt.RootElement.GetProperty("params").GetProperty("sessionId").GetString());

        using var cancel = JsonDocument.Parse(AcpProtocol.CancelNotification("ses_1"));
        Assert.Equal("session/cancel", cancel.RootElement.GetProperty("method").GetString());

        using var perm = JsonDocument.Parse(AcpProtocol.PermissionSelected(5, "allow-once"));
        Assert.Equal("selected", perm.RootElement.GetProperty("result").GetProperty("outcome").GetProperty("outcome").GetString());
        Assert.Equal("allow-once", perm.RootElement.GetProperty("result").GetProperty("outcome").GetProperty("optionId").GetString());
    }

    [Fact]
    public void PermissionPick_PrefersAllowAlways_ThenAllowOnce()
    {
        var p1 = Json("""
        { "options": [
          { "optionId": "reject", "kind": "reject_once" },
          { "optionId": "once", "kind": "allow_once" },
          { "optionId": "always", "kind": "allow_always" }
        ] }
        """);
        Assert.Equal("always", AcpProtocol.PickPermissionOption(p1, out bool allowed1));
        Assert.True(allowed1);

        var p2 = Json("""
        { "options": [
          { "optionId": "reject", "kind": "reject_once" },
          { "optionId": "once", "kind": "allow_once" }
        ] }
        """);
        Assert.Equal("once", AcpProtocol.PickPermissionOption(p2, out bool allowed2));
        Assert.True(allowed2);

        var p3 = Json("""{ "options": [ { "optionId": "reject", "kind": "reject_once" } ] }""");
        Assert.Equal("reject", AcpProtocol.PickPermissionOption(p3, out bool allowed3));
        Assert.False(allowed3);
    }

    [Fact]
    public void RootUpdates_MapTextThinkingTitleAndUsageDelta()
    {
        var mapper = new AcpSessionMapper("root");
        var t1 = mapper.HandleUpdate(Update("""
        { "sessionId": "root", "update": { "sessionUpdate": "agent_message_chunk", "messageId": "m1", "content": { "type": "text", "text": "pong" } } }
        """));
        Assert.Single(t1);
        Assert.Equal(AgentEventKind.Text, t1[0].Kind);
        Assert.Equal("pong", t1[0].Text);
        Assert.True(t1[0].Delta);

        var th = mapper.HandleUpdate(Update("""
        { "sessionId": "root", "update": { "sessionUpdate": "agent_thought_chunk", "content": { "type": "text", "text": "thinking..." } } }
        """));
        Assert.Equal(AgentEventKind.Thinking, th[0].Kind);
        Assert.True(th[0].Delta);

        var title = mapper.HandleUpdate(Update("""
        { "sessionId": "root", "update": { "sessionUpdate": "session_info_update", "title": "Ping pong test" } }
        """));
        Assert.Equal(AgentEventKind.SessionTitle, title[0].Kind);
        Assert.Equal("Ping pong test", title[0].Text);

        var u1 = mapper.HandleUpdate(Update("""
        { "sessionId": "root", "update": { "sessionUpdate": "usage_update", "used": 14772, "size": 1000000, "cost": { "amount": 0.10, "currency": "USD" } } }
        """));
        Assert.Equal(AgentEventKind.Usage, Assert.Single(u1).Kind);
        Assert.Equal(0.10m, u1[0].CostUsd);

        var u2 = mapper.HandleUpdate(Update("""
        { "sessionId": "root", "update": { "sessionUpdate": "usage_update", "used": 15000, "size": 1000000, "cost": { "amount": 0.25, "currency": "USD" } } }
        """));
        Assert.Equal(0.15m, Assert.Single(u2).CostUsd);

        var u3 = mapper.HandleUpdate(Update("""
        { "sessionId": "root", "update": { "sessionUpdate": "usage_update", "used": 15000, "size": 1000000, "cost": { "amount": 0.25, "currency": "USD" } } }
        """));
        Assert.Empty(u3);
    }

    [Fact]
    public void ToolCall_ReadAndUpdate_MapToStartAndEndWithOutput()
    {
        var mapper = new AcpSessionMapper("root");
        var start = mapper.HandleUpdate(Update("""
        {
          "sessionId": "root",
          "update": {
            "sessionUpdate": "tool_call",
            "toolCallId": "call_1",
            "title": "Reading hello.txt",
            "name": "read",
            "kind": "read",
            "status": "pending",
            "rawInput": { "filePath": "hello.txt" },
            "locations": [ { "path": "C:\\work\\hello.txt", "line": 1 } ]
          }
        }
        """));
        Assert.Equal(AgentEventKind.ToolStart, Assert.Single(start).Kind);
        Assert.Equal("read", start[0].ToolRaw);
        Assert.Contains("hello.txt", start[0].Input);

        var done = mapper.HandleUpdate(Update("""
        {
          "sessionId": "root",
          "update": {
            "sessionUpdate": "tool_call_update",
            "toolCallId": "call_1",
            "status": "completed",
            "content": [ { "type": "content", "content": { "type": "text", "text": "hello acp" } } ]
          }
        }
        """));
        Assert.Equal(AgentEventKind.ToolEnd, Assert.Single(done).Kind);
        Assert.Equal("hello acp", done[0].Output);
        Assert.False(done[0].IsError);
        Assert.Equal("read", done[0].ToolRaw);
    }

    [Fact]
    public void ToolCall_EditDiff_MapsToEditToolWithUnifiedDiff()
    {
        var mapper = new AcpSessionMapper("root");
        var start = mapper.HandleUpdate(Update("""
        {
          "sessionId": "root",
          "update": {
            "sessionUpdate": "tool_call",
            "toolCallId": "call_edit",
            "title": "Editing hello.txt",
            "kind": "edit",
            "status": "in_progress",
            "rawInput": { "filePath": "C:\\work\\hello.txt" },
            "content": [
              { "type": "diff", "path": "C:\\work\\hello.txt", "oldText": "hello acp", "newText": "hello acp\nsecond line" }
            ]
          }
        }
        """));
        Assert.Equal("edit", start[0].ToolRaw);
        var end = mapper.HandleUpdate(Update("""
        {
          "sessionId": "root",
          "update": {
            "sessionUpdate": "tool_call_update",
            "toolCallId": "call_edit",
            "status": "completed",
            "rawOutput": { "output": "Edit applied successfully." }
          }
        }
        """));
        Assert.Equal(AgentEventKind.ToolEnd, Assert.Single(end).Kind);
        Assert.Contains("+++ b/", end[0].Diff);
        Assert.Contains("+second line", end[0].Diff);
        Assert.Equal("Edit applied successfully.", end[0].Output);
        var view = ToolPresenter.Present(end[0].ToolRaw, end[0].Input, end[0].Output, end[0].IsError, end[0].Diff);
        Assert.Equal("edit", view.Tool);
        Assert.Equal(1, view.Added);
        Assert.Equal(0, view.Removed);
    }

    [Fact]
    public void ToolCall_ExecuteAndPlan_MapToShellAndTodo()
    {
        var mapper = new AcpSessionMapper("root");
        var start = mapper.HandleUpdate(Update("""
        {
          "sessionId": "root",
          "update": {
            "sessionUpdate": "tool_call",
            "toolCallId": "call_sh",
            "title": "Running command",
            "kind": "execute",
            "status": "in_progress",
            "rawInput": { "command": "dotnet test" }
          }
        }
        """));
        Assert.Equal("shell", start[0].ToolRaw);
        Assert.Contains("dotnet test", start[0].Input);

        var plan = mapper.HandleUpdate(Update("""
        {
          "sessionId": "root",
          "update": {
            "sessionUpdate": "plan",
            "entries": [
              { "content": "Read code", "priority": "high", "status": "completed" },
              { "content": "Run tests", "priority": "medium", "status": "in_progress" }
            ]
          }
        }
        """));
        Assert.Equal(AgentEventKind.ToolEnd, Assert.Single(plan).Kind);
        Assert.Equal("todo", plan[0].ToolRaw);
        Assert.Contains("Read code", plan[0].Output);
        Assert.Contains("Run tests", plan[0].Output);
    }

    [Fact]
    public void SubagentUpdate_AnnounceChildChunksAndIdle_ProduceSubagentEvents()
    {
        var mapper = new AcpSessionMapper("parent");
        var announce = mapper.HandleUpdate(Update("""
        {
          "sessionId": "parent",
          "update": {
            "sessionUpdate": "subagent_update",
            "sessionId": "child_1",
            "title": "Test investigator",
            "description": "Investigates failing tests.",
            "state": { "state": "running" },
            "cwd": "C:\\work"
          }
        }
        """));
        var a = Assert.Single(announce);
        Assert.Equal(AgentEventKind.SubagentUpdate, a.Kind);
        Assert.Equal("child_1", a.CallId);
        Assert.Equal("Test investigator", a.Text);
        Assert.Equal("Investigates failing tests.", a.Input);
        Assert.Equal("running", a.State);
        Assert.Equal(1, mapper.SubagentCount);

        var m1 = mapper.HandleUpdate(Update("""
        { "sessionId": "child_1", "update": { "sessionUpdate": "session_message", "messageId": "p2c", "senderSessionId": "parent", "content": [ { "type": "text", "text": "Find why tests fail" } ] } }
        """));
        Assert.Equal("Find why tests fail", m1[0].Input);

        var c1 = mapper.HandleUpdate(Update("""
        { "sessionId": "child_1", "update": { "sessionUpdate": "agent_message_chunk", "messageId": "c1", "content": { "type": "text", "text": "Found " } } }
        """));
        Assert.Equal("Found ", c1[0].Output);

        var c2 = mapper.HandleUpdate(Update("""
        { "sessionId": "child_1", "update": { "sessionUpdate": "agent_message_chunk", "messageId": "c1", "content": { "type": "text", "text": "3 issues." } } }
        """));
        Assert.Equal("Found 3 issues.", c2[0].Output);
        Assert.Equal("child_1", c2[0].CallId);

        var tool = mapper.HandleUpdate(Update("""
        { "sessionId": "child_1", "update": { "sessionUpdate": "tool_call", "toolCallId": "ct1", "title": "Run tests", "kind": "execute", "status": "completed", "content": [ { "type": "content", "content": { "type": "text", "text": "all green" } } ] } }
        """));
        Assert.Contains("Run tests", tool[0].Output);
        Assert.Contains("all green", tool[0].Output);

        var idle = mapper.HandleUpdate(Update("""
        { "sessionId": "parent", "update": { "sessionUpdate": "subagent_update", "sessionId": "child_1", "state": { "state": "idle", "stopReason": "end_turn" } } }
        """));
        Assert.Equal("idle", idle[0].State);
        Assert.False(idle[0].IsError);
        Assert.Contains("end_turn", idle[0].Meta);

        var failed = mapper.HandleUpdate(Update("""
        { "sessionId": "parent", "update": { "sessionUpdate": "subagent_update", "sessionId": "child_1", "state": { "state": "idle", "stopReason": "error", "error": { "code": -32000, "message": "boom" } } } }
        """));
        Assert.True(failed[0].IsError);
        Assert.Contains("boom", failed[0].Output);
    }

    [Fact]
    public void UnannouncedChildSession_IsAutoRegistered_ForOpenCodeChildUpdates()
    {
        var mapper = new AcpSessionMapper("root");
        var ev = mapper.HandleUpdate(Update("""
        { "sessionId": "child_x", "update": { "sessionUpdate": "agent_message_chunk", "content": { "type": "text", "text": "child output" } } }
        """));
        Assert.Equal(AgentEventKind.SubagentUpdate, Assert.Single(ev).Kind);
        Assert.Equal("child_x", ev[0].CallId);
        Assert.Equal("child output", ev[0].Output);
        Assert.Equal("子 Agent", ev[0].Text);
        Assert.Equal(1, mapper.SubagentCount);
    }

    [Fact]
    public void OpenCodeChildUpdates_LinkParentTaskPrompt_AndSuppressDuplicateSubagentToolCard()
    {
        var mapper = new AcpSessionMapper("root", opencodeChildUpdates: true);

        var parentStart = mapper.HandleUpdate(Update("""
        { "sessionId": "root", "update": { "sessionUpdate": "tool_call", "toolCallId": "task_1", "name": "subagent", "title": "subagent", "kind": "think", "status": "pending", "rawInput": {} } }
        """));
        Assert.Empty(parentStart);

        var parentInput = mapper.HandleUpdate(Update("""
        { "sessionId": "root", "update": { "sessionUpdate": "tool_call_update", "toolCallId": "task_1", "status": "in_progress", "kind": "think", "title": "subagent", "rawInput": { "agent": "explore", "description": "List workspace files", "prompt": "List all files in the workspace." } } }
        """));
        Assert.Empty(parentInput);

        var linked = mapper.HandleUpdate(Update("""
        { "sessionId": "root", "update": { "sessionUpdate": "tool_call_update", "toolCallId": "task_1", "status": "completed", "content": [ { "type": "content", "content": { "type": "text", "text": "subagent working in background" } } ], "rawOutput": { "metadata": { "sessionID": "child_ses" } } } }
        """));
        Assert.Empty(linked);

        var created = mapper.HandleOpenCodeChildUpdate(Json("""
        { "rootSessionId": "root", "childSessionId": "child_ses", "parentSessionId": "root", "depth": 1, "title": "List workspace files", "type": "status", "status": "created" }
        """));
        var c = Assert.Single(created);
        Assert.Equal(AgentEventKind.SubagentUpdate, c.Kind);
        Assert.Equal("child_ses", c.CallId);
        Assert.Equal("List workspace files", c.Text);
        Assert.Equal("List all files in the workspace.", c.Input);
        Assert.Equal("running", c.State);
        Assert.True(mapper.HasActiveSubagents);

        var upd = mapper.HandleOpenCodeChildUpdate(Json("""
        { "rootSessionId": "root", "childSessionId": "child_ses", "parentSessionId": "root", "depth": 1, "title": "List workspace files", "type": "update", "update": { "sessionUpdate": "agent_message_chunk", "messageId": "m1", "content": { "type": "text", "text": "Found 3 files." } } }
        """));
        Assert.Contains("Found 3 files.", Assert.Single(upd).Output);

        var tool = mapper.HandleOpenCodeChildUpdate(Json("""
        { "rootSessionId": "root", "childSessionId": "child_ses", "parentSessionId": "root", "depth": 1, "title": "List workspace files", "type": "update", "update": { "sessionUpdate": "tool_call", "toolCallId": "child_ses:call_1", "name": "shell", "title": "List workspace files: shell", "kind": "execute", "status": "completed", "content": [ { "type": "content", "content": { "type": "text", "text": "a.txt\nb.txt" } } ] } }
        """));
        Assert.Contains("工具：List workspace files: shell", Assert.Single(tool).Output);
        Assert.Contains("a.txt", tool[0].Output);

        var done = mapper.HandleOpenCodeChildUpdate(Json("""
        { "rootSessionId": "root", "childSessionId": "child_ses", "parentSessionId": "root", "depth": 1, "title": "List workspace files", "type": "status", "status": "completed" }
        """));
        Assert.Equal("idle", done[0].State);
        Assert.False(done[0].IsError);
        Assert.False(mapper.HasActiveSubagents);
        Assert.Contains("end_turn", done[0].Meta);
    }

    [Fact]
    public void UnifiedDiff_IsParsedByDiffUtil()
    {
        string diff = AcpSessionMapper.BuildUnifiedDiff("C:\\work\\a.cs", "a\nb\nc", "a\nB\nc");
        Assert.Contains("--- a/C:/work/a.cs", diff);
        Assert.Contains("-b", diff);
        Assert.Contains("+B", diff);
        var stat = DiffUtil.Stat(diff);
        Assert.Equal(1, stat.Added);
        Assert.Equal(1, stat.Removed);
        Assert.True(DiffUtil.Parse(diff).Count >= 5);
    }
}
