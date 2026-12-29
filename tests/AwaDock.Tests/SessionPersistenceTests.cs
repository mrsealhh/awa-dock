using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using AwAUI.Platform;
using AwaDock.Core;
using AwaDock.Services;
using AwaDock.Stores;
using Xunit;

namespace AwaDock.Tests;

public sealed class SessionPersistenceTests
{
    static AppStore NewStore(PreferencesStore? prefs = null)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(prefs, new DemoHostServices("Headless"));
        return store;
    }

    [Fact]
    public void RoundTrip_PreservesSessionFieldsItemsUsageAndExternalSessionId()
    {
        var store1 = NewStore();
        var s = store1.NewSession();
        store1.AppendUser(s, "请修复登录页闪退");
        store1.ApplyEvent(s, new AgentEvent(AgentEventKind.SessionInit, ExternalSessionId: "ses_acp_123", Model: "vendor/deepseek-v4.1-flash"));
        store1.ApplyEvent(s, new AgentEvent(AgentEventKind.SessionTitle, Text: "持久化会话"));
        store1.ApplyEvent(s, new AgentEvent(AgentEventKind.Thinking, Text: "先检查 TokenGuard", Delta: true));
        store1.ApplyEvent(s, new AgentEvent(AgentEventKind.Text, Text: "你好", Delta: true));
        store1.ApplyEvent(s, new AgentEvent(AgentEventKind.Text, Text: "，世界", Delta: true));
        store1.ApplyEvent(s, new AgentEvent(AgentEventKind.ToolStart, CallId: "call_edit", ToolRaw: "edit", Input: "file: Login.cs"));
        store1.ApplyEvent(s, new AgentEvent(AgentEventKind.ToolEnd, CallId: "call_edit", ToolRaw: "edit",
            Output: "已更新", Diff: "--- a/Login.cs\n+++ b/Login.cs\n-old\n+new\n"));
        store1.ApplyEvent(s, new AgentEvent(AgentEventKind.SubagentUpdate,
            CallId: "child_1", Text: "调查员", Input: "检查失败用例", State: "running"));
        store1.ApplyEvent(s, new AgentEvent(AgentEventKind.SubagentUpdate,
            CallId: "child_1", Output: "已定位原因", State: "idle", Meta: "end_turn", InputTokens: 300, OutputTokens: 40));
        store1.ApplyEvent(s, new AgentEvent(AgentEventKind.Usage,
            InputTokens: 1200, OutputTokens: 300, CacheRead: 100, CacheWrite: 50,
            ReasoningTokens: 20, CostUsd: 0.0123m, DurationMs: 640, Requests: 2));
        s.Turn = 3;
        s.Status.Value = SessionStatus.Running;

        string json = store1.SerializeSessionsForTest()!;
        var store2 = NewStore();
        Assert.True(store2.RestoreSessionsFromJson(json));

        var r = Assert.Single(store2.Sessions.Value, x => x.Id == s.Id);
        Assert.False(r.IsSeed);
        Assert.Equal("持久化会话", r.Title.Value);
        Assert.Equal(s.BackendId, r.BackendId);
        Assert.Equal(s.Accent, r.Accent);
        Assert.Equal("deepseek-v4.1-flash", r.Model.Value);
        Assert.Equal(s.BackendLabel.Value, r.BackendLabel.Value);
        Assert.Equal(s.Workspace.Value, r.Workspace.Value);
        Assert.Equal(s.Branch.Value, r.Branch.Value);
        Assert.Equal(s.CreatedLabel.Value, r.CreatedLabel.Value);
        Assert.Equal("ses_acp_123", r.ExternalSessionId);
        Assert.Equal(3, r.Turn);
        Assert.Equal(s.Usage.Value, r.Usage.Value);
        // 旧状态为 Running：恢复后转为 Idle、标记中断并追加一条本地中断说明，不丢历史消息。
        Assert.Equal(s.Items.Value, r.Items.Value.Take(s.Items.Value.Count).ToArray());
        Assert.Equal(s.Items.Value.Count + 1, r.Items.Value.Count);
        Assert.Equal(ItemKind.Notice, r.Items.Value[^1].Kind);
        Assert.Equal(SessionStatus.Idle, r.Status.Value);
        Assert.True(r.Interrupted.Value);
        Assert.False(string.IsNullOrWhiteSpace(r.RecoveryNotice.Value));
        Assert.Null(r.Cts);

        // 恢复后 id 计数必须越过已有 sN / iN，避免新建会话或条目撞 id。
        int nextSession = int.Parse(store2.NewSession().Id.AsSpan(1));
        Assert.True(nextSession > int.Parse(s.Id.AsSpan(1)));
        int maxItem = 0;
        foreach (var it in r.Items.Value)
        {
            if (it.Id.Length > 1 && it.Id[0] == 'i' && int.TryParse(it.Id.AsSpan(1), out int n) && n > maxItem)
                maxItem = n;
        }
        store2.ApplyEvent(r, new AgentEvent(AgentEventKind.Notice, Text: "恢复后继续"));
        var added = r.Items.Value[^1];
        Assert.Equal('i', added.Id[0]);
        Assert.True(int.Parse(added.Id.AsSpan(1)) > maxItem);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"sessions\":[]}")]
    [InlineData("{\"sessions\":null}")]
    [InlineData("{\"sessions\":[{}]}")]
    [InlineData("{\"version\":1,\"sessions\":[{\"id\":\"\"}]}")]
    [InlineData("{\"sessions\": [")]
    public void CorruptOrEmptyJson_ReturnsFalse_AndKeepsSeededSessions(string json)
    {
        var store = NewStore();
        string active = store.ActiveChatId.Value;
        Assert.False(store.RestoreSessionsFromJson(json));
        Assert.Equal(3, store.Sessions.Value.Count);
        Assert.Contains(store.Sessions.Value, x => x.Id == "demo-auth");
        Assert.Contains(store.Sessions.Value, x => x.Id == "demo-worktree");
        Assert.Contains(store.Sessions.Value, x => x.Id == "demo-review");
        Assert.NotNull(store.Session(active));
        Assert.Equal(active, store.ActiveChatId.Value);
    }

    [Fact]
    public void Restore_DoesNotTurnRealSessionsIntoSeeds()
    {
        var store1 = NewStore();
        var s = store1.NewSession();
        string json = store1.SerializeSessionsForTest()!;
        Assert.Contains("\"isSeed\":false", json);
        json = json.Replace("\"isSeed\":false", "\"isSeed\":true");

        var store2 = NewStore();
        Assert.True(store2.RestoreSessionsFromJson(json));
        Assert.False(Assert.Single(store2.Sessions.Value, x => x.Id == s.Id).IsSeed);
        Assert.True(Assert.Single(store2.Sessions.Value, x => x.Id == "demo-auth").IsSeed);
    }

    [Fact]
    public void PreferencesStore_PersistsThroughDispose_AndRestoresOnNextAttach()
    {
        var prefs = new MemoryPreferencesStore();
        var host = new DemoHostServices("Headless");

        var store1 = new AppStore { SkipDemoDelay = true };
        store1.AttachPreferences(prefs, host);
        var s = store1.NewSession();
        store1.ApplyEvent(s, new AgentEvent(AgentEventKind.SessionInit, ExternalSessionId: "ses_pref_1", Model: "vendor/model-a"));
        store1.Send(s, "第一条真实消息");
        Assert.Equal(SessionStatus.Done, s.Status.Value);

        store1.Dispose();
        string? saved = prefs.GetString(AppStore.SessionsPreferenceKey, string.Empty);
        Assert.False(string.IsNullOrWhiteSpace(saved));

        var store2 = new AppStore { SkipDemoDelay = true };
        store2.AttachPreferences(prefs, host);
        var restored = Assert.Single(store2.Sessions.Value, x => x.Id == s.Id);
        Assert.Equal("ses_pref_1", restored.ExternalSessionId);
        Assert.Equal("model-a", restored.Model.Value);
        Assert.Equal(s.Title.Value, restored.Title.Value);
        Assert.Equal(s.Status.Value, restored.Status.Value);
        Assert.NotEmpty(restored.Items.Value);
        Assert.Equal(s.Id, store2.ActiveChatId.Value);
        Assert.Null(restored.Cts);
    }

    [Fact]
    public void ScheduledSave_WritesPreferencesAfterDebounce()
    {
        var prefs = new MemoryPreferencesStore();
        var store = NewStore(prefs);
        var s = store.NewSession();
        store.ApplyEvent(s, new AgentEvent(AgentEventKind.SessionInit, ExternalSessionId: "ses_debounce", Model: "vendor/model-b"));

        string saved = string.Empty;
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 4000)
        {
            try { saved = prefs.GetString(AppStore.SessionsPreferenceKey, string.Empty) ?? string.Empty; }
            catch { }
            if (saved.Length > 0) break;
            Thread.Sleep(50);
        }
        Assert.False(string.IsNullOrWhiteSpace(saved));
        Assert.Contains(s.Id, saved);
        Assert.Contains("ses_debounce", saved);
        store.Dispose();
    }

    [Fact]
    public void Save_CapsItemsToLast60_AndTrimsHugeText()
    {
        var store = NewStore();
        var s = store.NewSession();
        for (int i = 0; i < 64; i++)
            store.ApplyEvent(s, new AgentEvent(AgentEventKind.Notice, Text: "notice " + i));
        string huge = new string('x', 40_000);
        store.ApplyEvent(s, new AgentEvent(AgentEventKind.Text, Text: huge));

        string json = store.SerializeSessionsForTest()!;
        var store2 = NewStore();
        Assert.True(store2.RestoreSessionsFromJson(json));
        var restored = Assert.Single(store2.Sessions.Value, x => x.Id == s.Id);
        Assert.Equal(60, restored.Items.Value.Count);
        var assistant = Assert.Single(restored.Items.Value, i => i.Kind == ItemKind.Assistant);
        Assert.Equal(16001, assistant.Text.Length);
        Assert.EndsWith("…", assistant.Text);
        Assert.DoesNotContain(restored.Items.Value, i => i.Text == "notice 0");
        Assert.Contains(restored.Items.Value, i => i.Text == "notice 63");
    }
}
