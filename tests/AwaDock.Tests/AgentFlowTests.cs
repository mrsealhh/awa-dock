using System;
using System.Linq;
using AwaDock.Core;
using AwaDock.Services;
using AwaDock.Stores;
using Xunit;

namespace AwaDock.Tests;

public sealed class AgentFlowTests
{
    static (AppStore Store, ChatSession Session) Make()
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, new DemoHostServices("Headless"));
        var s = store.NewSession();
        return (store, s);
    }

    [Fact]
    public void DeltaTextChunks_AppendWithoutParagraphBreaks()
    {
        var (store, s) = Make();
        store.ApplyEvent(s, new AgentEvent(AgentEventKind.Text, Text: "Hello", Delta: true));
        store.ApplyEvent(s, new AgentEvent(AgentEventKind.Text, Text: " world", Delta: true));
        var item = Assert.Single(s.Items.Value, i => i.Kind == ItemKind.Assistant);
        Assert.Equal("Hello world", item.Text);

        store.ApplyEvent(s, new AgentEvent(AgentEventKind.Text, Text: "next paragraph"));
        var item2 = Assert.Single(s.Items.Value, i => i.Kind == ItemKind.Assistant);
        Assert.Equal("Hello world\n\nnext paragraph", item2.Text);
    }

    [Fact]
    public void SessionInit_StoresExternalId_AndShortModel()
    {
        var (store, s) = Make();
        store.ApplyEvent(s, new AgentEvent(AgentEventKind.SessionInit, ExternalSessionId: "ses_123", Model: "magpie/opencode-alipay/deepseek-v4.1-flash"));
        Assert.Equal("ses_123", s.ExternalSessionId);
        Assert.Equal("deepseek-v4.1-flash", s.Model.Value);
    }

    [Fact]
    public void SessionTitle_UpdatesSessionTitleAndDockWindow()
    {
        var (store, s) = Make();
        store.ApplyEvent(s, new AgentEvent(AgentEventKind.SessionTitle, Text: "ACP 会话标题"));
        Assert.Equal("ACP 会话标题", s.Title.Value);
        var win = store.Dock.Value.Find(s.WindowId);
        Assert.NotNull(win);
        Assert.Equal("ACP 会话标题", win!.Title);
    }

    [Fact]
    public void SubagentUpdate_CreatesAndUpdatesOneCard()
    {
        var (store, s) = Make();
        store.ApplyEvent(s, new AgentEvent(AgentEventKind.SubagentUpdate,
            CallId: "child_1", Text: "测试调查员", Input: "检查失败用例", State: "running"));
        var card = Assert.Single(s.Items.Value, i => i.Kind == ItemKind.Subagent);
        Assert.Equal("测试调查员", card.ToolTitle);
        Assert.Equal("检查失败用例", card.Input);
        Assert.Equal(ToolState.Running, card.Status);
        Assert.Equal("child_1", card.CallId);

        store.ApplyEvent(s, new AgentEvent(AgentEventKind.SubagentUpdate,
            CallId: "child_1", Output: "第一步完成", State: "running", InputTokens: 1200));
        card = Assert.Single(s.Items.Value, i => i.Kind == ItemKind.Subagent);
        Assert.Equal("第一步完成", card.Output);
        Assert.Equal(1200, card.TokensIn);

        store.ApplyEvent(s, new AgentEvent(AgentEventKind.SubagentUpdate,
            CallId: "child_1", Output: "第一步完成\n最终结论", State: "idle", Meta: "end_turn"));
        card = Assert.Single(s.Items.Value, i => i.Kind == ItemKind.Subagent);
        Assert.Equal(ToolState.Done, card.Status);
        Assert.Equal("第一步完成\n最终结论", card.Output);
        Assert.Contains("end_turn", card.Meta);
    }

    [Fact]
    public void SubagentUpdate_ErrorStop_MarksFailed()
    {
        var (store, s) = Make();
        store.ApplyEvent(s, new AgentEvent(AgentEventKind.SubagentUpdate,
            CallId: "child_x", Text: "子 Agent", Input: "任务", State: "idle", IsError: true, Meta: "error"));
        var card = Assert.Single(s.Items.Value, i => i.Kind == ItemKind.Subagent);
        Assert.Equal(ToolState.Failed, card.Status);
    }

    [Fact]
    public void AcpToolEvents_CreateToolAndDiffCard()
    {
        var (store, s) = Make();
        var mapper = new AcpSessionMapper("root");
        foreach (var ev in mapper.HandleUpdate(Json("""
        {
          "sessionId": "root",
          "update": {
            "sessionUpdate": "tool_call",
            "toolCallId": "call_edit",
            "title": "Editing hello.txt",
            "kind": "edit",
            "status": "in_progress",
            "rawInput": { "filePath": "C:\\work\\hello.txt" }
          }
        }
        """))) store.ApplyEvent(s, ev);
        foreach (var ev in mapper.HandleUpdate(Json("""
        {
          "sessionId": "root",
          "update": {
            "sessionUpdate": "tool_call_update",
            "toolCallId": "call_edit",
            "status": "completed",
            "content": [
              { "type": "diff", "path": "C:\\work\\hello.txt", "oldText": "a\nb\nc", "newText": "a\nB\nc" }
            ]
          }
        }
        """))) store.ApplyEvent(s, ev);

        var tool = Assert.Single(s.Items.Value, i => i.Kind == ItemKind.Tool);
        Assert.Equal("edit", tool.Tool);
        Assert.Equal(ToolState.Done, tool.Status);
        Assert.Equal(1, tool.Added);
        Assert.Equal(1, tool.Removed);
        Assert.Contains("+B", tool.Diff);
        var changes = store.CurrentChanges();
        Assert.Single(changes);
    }

    static System.Text.Json.JsonElement Json(string raw)
    {
        var doc = System.Text.Json.JsonDocument.Parse(raw);
        return doc.RootElement.Clone();
    }
}
