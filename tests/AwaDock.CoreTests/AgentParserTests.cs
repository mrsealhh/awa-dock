using System;
using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class AgentParserTests
{
    // 以下 OpenCode 行取自本机 `opencode run --format json` 的真实输出（已裁短输出字段）。
    const string OpenCodeText = """{"type":"text","timestamp":1798040719752,"sessionID":"ses_d5c6c05e1ffeySzLmh0zkd7eoq","part":{"id":"prt_1","sessionID":"ses_d5c6c05e1ffeySzLmh0zkd7eoq","messageID":"msg_1","type":"text","text":"OK","time":{"start":1798040719748,"end":1798040719752}}}""";
    const string OpenCodeStepStart = """{"type":"step_start","timestamp":1798040719737,"sessionID":"ses_d5c6c05e1ffeySzLmh0zkd7eoq","part":{"type":"step-start","snapshot":"9e4b"}}""";
    const string OpenCodeStepFinish = """{"type":"step_finish","timestamp":1798040720563,"sessionID":"ses_d5c6c05e1ffeySzLmh0zkd7eoq","part":{"id":"prt_2","type":"step-finish","reason":"stop","cost":0.0042,"tokens":{"input":14243,"output":3,"reasoning":7,"cache":{"read":384,"write":12}}}}""";
    const string OpenCodeTool = """{"type":"tool_use","timestamp":1798041101693,"sessionID":"ses_d5c662b9bffejXQWjKvEDa9Ds0","part":{"id":"prt_3","sessionID":"ses_d5c662b9bffejXQWjKvEDa9Ds0","messageID":"msg_3","type":"tool","callID":"call_1","tool":"read","state":{"status":"completed","input":{"path":"F:\\temp\\probe.txt"},"output":"Read file probe.txt, lines 1-1\n1: hello from probe","title":"read"}}}""";
    const string OpenCodeError = """{"type":"error","sessionID":"ses_x","error":{"name":"ProviderError","data":{"message":"rate limit exceeded"}}}""";

    [Fact]
    public void OpenCode_ParsesTextAndSession()
    {
        var ev = Assert.Single(AgentEventParser.ParseLine(AgentEventParser.BackendOpenCode, OpenCodeText));
        Assert.Equal(AgentEventKind.Text, ev.Kind);
        Assert.Equal("OK", ev.Text);
        Assert.Equal("ses_d5c6c05e1ffeySzLmh0zkd7eoq", ev.ExternalSessionId);
    }

    [Fact]
    public void OpenCode_ParsesStepFinishTokens()
    {
        var ev = Assert.Single(AgentEventParser.ParseLine(AgentEventParser.BackendOpenCode, OpenCodeStepFinish));
        Assert.Equal(AgentEventKind.Usage, ev.Kind);
        Assert.Equal(14243, ev.InputTokens);
        Assert.Equal(3, ev.OutputTokens);
        Assert.Equal(7, ev.ReasoningTokens);
        Assert.Equal(384, ev.CacheRead);
        Assert.Equal(12, ev.CacheWrite);
        Assert.Equal(0.0042m, ev.CostUsd);
        Assert.Equal(1, ev.Requests);
        var usage = ev.ToUsage();
        Assert.Equal(14649, usage.TotalTokens);
    }

    [Fact]
    public void OpenCode_ParsesToolUseIntoStartAndEnd()
    {
        var evs = AgentEventParser.ParseLine(AgentEventParser.BackendOpenCode, OpenCodeTool);
        Assert.Equal(2, evs.Length);
        Assert.Equal(AgentEventKind.ToolStart, evs[0].Kind);
        Assert.Equal("read", evs[0].ToolRaw);
        Assert.Equal(AgentEventKind.ToolEnd, evs[1].Kind);
        Assert.Equal("call_1", evs[1].CallId);
        Assert.Contains("hello from probe", evs[1].Output);
        Assert.False(evs[1].IsError);
        Assert.Equal("read", evs[1].ToolRaw);
    }

    [Fact]
    public void OpenCode_IgnoresStepStartAndMalformedLines()
    {
        Assert.Empty(AgentEventParser.ParseLine(AgentEventParser.BackendOpenCode, OpenCodeStepStart));
        Assert.Empty(AgentEventParser.ParseLine(AgentEventParser.BackendOpenCode, "not json"));
        Assert.Empty(AgentEventParser.ParseLine(AgentEventParser.BackendOpenCode, "{broken"));
        Assert.Empty(AgentEventParser.ParseLine(AgentEventParser.BackendOpenCode, ""));
        Assert.Empty(AgentEventParser.ParseLine(AgentEventParser.BackendOpenCode, "[1,2,3]"));
    }

    [Fact]
    public void OpenCode_ParsesErrorEvent()
    {
        var ev = Assert.Single(AgentEventParser.ParseLine(AgentEventParser.BackendOpenCode, OpenCodeError));
        Assert.Equal(AgentEventKind.Error, ev.Kind);
        Assert.Equal("rate limit exceeded", ev.Text);
    }

    [Fact]
    public void Claude_ParsesInitAssistantToolUseAndResult()
    {
        string init = """{"type":"system","subtype":"init","cwd":"F:\\repo","session_id":"sess-1","model":"claude-opus-4-5"}""";
        var e0 = Assert.Single(AgentEventParser.ParseLine(AgentEventParser.BackendClaude, init));
        Assert.Equal(AgentEventKind.SessionInit, e0.Kind);
        Assert.Equal("sess-1", e0.ExternalSessionId);
        Assert.Equal("claude-opus-4-5", e0.Model);

        string assistant = """{"type":"assistant","message":{"model":"claude-opus-4-5","content":[{"type":"thinking","thinking":"先看文件"},{"type":"text","text":"我来修复。"},{"type":"tool_use","id":"tu_1","name":"Edit","input":{"file_path":"a.cs","old_string":"x","new_string":"y"}}]}}""";
        var evs = AgentEventParser.ParseLine(AgentEventParser.BackendClaude, assistant);
        Assert.Equal(3, evs.Length);
        Assert.Equal(AgentEventKind.Thinking, evs[0].Kind);
        Assert.Equal("先看文件", evs[0].Text);
        Assert.Equal(AgentEventKind.Text, evs[1].Kind);
        Assert.Equal(AgentEventKind.ToolStart, evs[2].Kind);
        Assert.Equal("Edit", evs[2].ToolRaw);
        Assert.Contains("old_string", evs[2].Input);

        string result = """{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"tu_1","content":[{"type":"text","text":"done"}],"is_error":false}]}}""";
        var ev2 = Assert.Single(AgentEventParser.ParseLine(AgentEventParser.BackendClaude, result));
        Assert.Equal(AgentEventKind.ToolEnd, ev2.Kind);
        Assert.Equal("tu_1", ev2.CallId);
        Assert.Equal("done", ev2.Output);

        string final = """{"type":"result","subtype":"success","is_error":false,"duration_ms":5310,"num_turns":3,"result":"完成","session_id":"sess-1","total_cost_usd":0.1234,"usage":{"input_tokens":1200,"output_tokens":340,"cache_read_input_tokens":5000,"cache_creation_input_tokens":800}}""";
        var ev3 = AgentEventParser.ParseLine(AgentEventParser.BackendClaude, final);
        Assert.Equal(2, ev3.Length);
        Assert.Equal(AgentEventKind.Usage, ev3[0].Kind);
        Assert.Equal(1200, ev3[0].InputTokens);
        Assert.Equal(5000, ev3[0].CacheRead);
        Assert.Equal(0.1234m, ev3[0].CostUsd);
        Assert.Equal(5310, ev3[0].DurationMs);
        Assert.Equal(AgentEventKind.Done, ev3[1].Kind);
        Assert.False(ev3[1].IsError);
    }

    [Fact]
    public void Claude_RateLimitResultMarksError()
    {
        string final = """{"type":"result","subtype":"success","is_error":true,"result":"API Error: 429","duration_ms":10,"usage":{"input_tokens":0,"output_tokens":0}}""";
        var evs = AgentEventParser.ParseLine(AgentEventParser.BackendClaude, final);
        var done = evs.First(e => e.Kind == AgentEventKind.Done);
        Assert.True(done.IsError);
        Assert.Contains("429", done.Text);
    }

    [Fact]
    public void Codex_ParsesThreadItemsAndTurnUsage()
    {
        var start = Assert.Single(AgentEventParser.ParseLine(AgentEventParser.BackendCodex, """{"type":"thread.started","thread_id":"th_1"}"""));
        Assert.Equal(AgentEventKind.SessionInit, start.Kind);
        Assert.Equal("th_1", start.ExternalSessionId);

        var started = AgentEventParser.ParseLine(AgentEventParser.BackendCodex, """{"type":"item.started","item":{"id":"it_1","type":"command_execution","command":"dotnet test","status":"in_progress"}}""");
        Assert.Single(started);
        Assert.Equal(AgentEventKind.ToolStart, started[0].Kind);
        Assert.Equal("shell", started[0].ToolRaw);

        var completed = AgentEventParser.ParseLine(AgentEventParser.BackendCodex, """{"type":"item.completed","item":{"id":"it_1","type":"command_execution","command":"dotnet test","aggregated_output":"Passed!","exit_code":0,"status":"completed"}}""");
        Assert.Single(completed);
        Assert.Equal(AgentEventKind.ToolEnd, completed[0].Kind);
        Assert.Equal("Passed!", completed[0].Output);
        Assert.False(completed[0].IsError);

        var msg = Assert.Single(AgentEventParser.ParseLine(AgentEventParser.BackendCodex, """{"type":"item.completed","item":{"id":"it_2","type":"agent_message","text":"全部通过"}}"""));
        Assert.Equal(AgentEventKind.Text, msg.Kind);
        Assert.Equal("全部通过", msg.Text);

        var finish = AgentEventParser.ParseLine(AgentEventParser.BackendCodex, """{"type":"turn.completed","usage":{"input_tokens":900,"cached_input_tokens":300,"output_tokens":120}}""");
        Assert.Equal(AgentEventKind.Usage, finish[0].Kind);
        Assert.Equal(900, finish[0].InputTokens);
        Assert.Equal(300, finish[0].CacheRead);
        Assert.Equal(AgentEventKind.Done, finish[1].Kind);
    }

    [Fact]
    public void Codex_FileChangeAndFailure()
    {
        var started = AgentEventParser.ParseLine(AgentEventParser.BackendCodex, """{"type":"item.started","item":{"id":"fc1","type":"file_change","changes":[{"path":"src/a.cs","kind":"update"}]}}""");
        Assert.Empty(started);
        var done = AgentEventParser.ParseLine(AgentEventParser.BackendCodex, """{"type":"item.completed","item":{"id":"fc1","type":"file_change","changes":[{"path":"src/a.cs","kind":"update"}],"status":"completed"}}""");
        Assert.Equal(2, done.Length);
        Assert.Equal(AgentEventKind.ToolStart, done[0].Kind);
        Assert.Equal("edit", done[0].ToolRaw);
        var view = ToolPresenter.Present(done[1].ToolRaw, done[1].Input.Length > 0 ? done[1].Input : done[0].Input, done[1].Output, false);
        Assert.Equal("edit", view.Tool);

        var fail = AgentEventParser.ParseLine(AgentEventParser.BackendCodex, """{"type":"turn.failed","error":{"message":"insufficient balance"}}""");
        Assert.Equal(AgentEventKind.Error, fail[0].Kind);
        Assert.True(fail[1].IsError);
    }

    [Fact]
    public void UnknownBackend_ReturnsEmpty()
    {
        Assert.Empty(AgentEventParser.ParseLine("mystery", OpenCodeText));
    }

    [Fact]
    public void ToolPresenter_EditBuildsDiffAndCounts()
    {
        string input = """{"filePath":"F:\\repo\\src\\Auth\\TokenGuard.cs","oldString":"a\nb\nc","newString":"a\nB\nc\nd"}""";
        var v = ToolPresenter.Present("edit", input, "ok", false);
        Assert.Equal("edit", v.Tool);
        Assert.Equal("…/Auth/TokenGuard.cs", v.Title);
        Assert.Equal("csharp", v.Language);
        Assert.Equal(4, v.Added);
        Assert.Equal(3, v.Removed);
        Assert.Contains("+B", v.Diff);
        Assert.Contains("-b", v.Diff);
        Assert.Equal("ok", v.Output);
    }

    [Fact]
    public void ToolPresenter_ClaudeEditAndWrite()
    {
        var edit = ToolPresenter.Present("Edit", """{"file_path":"/repo/app.py","old_string":"x = 1","new_string":"x = 2"}""", "Edited", false);
        Assert.Equal("edit", edit.Tool);
        Assert.Equal("repo/app.py", edit.Title);
        Assert.Equal("python", edit.Language);
        Assert.Equal(1, edit.Added);
        Assert.Equal(1, edit.Removed);
        var write = ToolPresenter.Present("Write", """{"file_path":"/repo/new.ts","content":"const a = 1;\nconst b = 2;\n"}""", "Created", false);
        Assert.Equal("write", write.Tool);
        Assert.Equal(3, write.Added);
        Assert.Contains("+++ b//repo/new.ts", write.Diff.Replace("/repo/", "/repo/"));
    }

    [Fact]
    public void ToolPresenter_ShellSearchSubagentAndUnknown()
    {
        var shell = ToolPresenter.Present("Bash", """{"command":"dotnet test","description":"run tests"}""", "Passed!", false);
        Assert.Equal("shell", shell.Tool);
        Assert.Equal("dotnet test", shell.Title);
        Assert.Equal("bash", shell.Language);

        var search = ToolPresenter.Present("Grep", """{"pattern":"EnsureAsync","path":"src/Auth"}""", "src/Auth/TokenGuard.cs:21", false);
        Assert.Equal("search", search.Tool);
        Assert.Contains("EnsureAsync", search.Title);
        Assert.Contains("src/Auth", search.Title);

        var sub = ToolPresenter.Present("Task", """{"description":"补写回归测试","prompt":"为 TokenGuard 补并发测试"}""", "done", false);
        Assert.Equal("subagent", sub.Tool);
        Assert.Equal("补写回归测试", sub.Title);
        Assert.Equal("为 TokenGuard 补并发测试", sub.Input);

        var other = ToolPresenter.Present("mcp_lookup", """{"query":"abc"}""", "", false);
        Assert.Equal("other", other.Tool);
        Assert.Equal("mcp_lookup", other.Title);
        Assert.Equal("query: abc", other.Input);
    }

    [Fact]
    public void ToolPresenter_ApplyPatchCountsAndPaths()
    {
        string patch = "*** Begin Patch\n*** Update File: src/a.cs\n@@\n-old\n+new1\n+new2\n*** Add File: src/b.cs\n+hello\n*** End Patch";
        var v = ToolPresenter.Present("apply_patch", patch, "", false);
        Assert.Equal("edit", v.Tool);
        Assert.Equal("src/a.cs 等 2 个文件", v.Title);
        Assert.Equal(3, v.Added);
        Assert.Equal(1, v.Removed);
    }

    [Fact]
    public void ToolPresenter_FailedShellWithoutOutputHasMessage()
    {
        var v = ToolPresenter.Present("shell", """{"command":"dotnet build"}""", "", true);
        Assert.Contains("失败", v.Output);
    }

    [Fact]
    public void ToolNormalize_MapsCommonAliases()
    {
        Assert.Equal("read", ToolPresenter.NormalizeTool("Read"));
        Assert.Equal("edit", ToolPresenter.NormalizeTool("apply_patch"));
        Assert.Equal("write", ToolPresenter.NormalizeTool("Write"));
        Assert.Equal("shell", ToolPresenter.NormalizeTool("bash"));
        Assert.Equal("subagent", ToolPresenter.NormalizeTool("Task"));
        Assert.Equal("search", ToolPresenter.NormalizeTool("grep"));
        Assert.Equal("glob", ToolPresenter.NormalizeTool("glob"));
        Assert.Equal("web", ToolPresenter.NormalizeTool("WebFetch"));
        Assert.Equal("todo", ToolPresenter.NormalizeTool("TodoWrite"));
        Assert.Equal("read", ToolPresenter.NormalizeTool("read_file_content"));
    }
}
