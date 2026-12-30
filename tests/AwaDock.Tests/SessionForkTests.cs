using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using AwaDock.Core;
using AwaDock.Pages;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.Platform;
using AwAUI.UI;
using Xunit;

namespace AwaDock.Tests;

public sealed class SessionForkTests
{
    static AppStore NewStore(PreferencesStore? prefs = null)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(prefs, new DemoHostServices("Headless"));
        return store;
    }

    static (UIRoot Root, AppStore Store) Mount(PreferencesStore? prefs = null)
    {
        var store = NewStore(prefs);
        var root = new UIRoot();
        root.Mount(new MainView { Store = store });
        Frames(root, 4);
        return (root, store);
    }

    static void Frames(UIRoot root, int count = 3)
    {
        for (int i = 0; i < count; i++) root.RunFrame();
    }

    static IEnumerable<Element> All(Element root)
    {
        foreach (var child in root.ElementChildren)
        {
            yield return child;
            foreach (var d in All(child)) yield return d;
        }
    }

    static List<Element> ByClass(Element root, string cls) => All(root).Where(e => e.Classes.Contains(cls)).ToList();
    static List<Element> ByClass(UIRoot root, string cls) => ByClass(root.RootElement, cls);

    static string TreeText(Element root)
    {
        var sb = new StringBuilder();
        void Walk(Element e)
        {
            if (e.IsTextNode || e.ElementChildren.Count == 0) sb.AppendLine(e.TextContent);
            foreach (var c in e.ElementChildren) Walk(c);
        }
        Walk(root);
        return sb.ToString();
    }

    static bool Click(UIRoot root, Element el)
    {
        bool ok = root.Input.DispatchClick(el);
        Frames(root, 3);
        return ok;
    }

    static IReadOnlyList<AcpConfigOption> ConfigOptions() =>
    [
        new AcpConfigOption("model", "Model", "model", "select", "deepseek-flash",
        [
            new AcpConfigOptionValue("deepseek-flash", "DeepSeek V4.1 Flash"),
            new AcpConfigOptionValue("deepseek-pro", "DeepSeek V4 Pro"),
        ]),
        new AcpConfigOption("mode", "Mode", "mode", "select", "build",
        [
            new AcpConfigOptionValue("build", "Build"),
            new AcpConfigOptionValue("plan", "Plan", "Read-only planning"),
        ]),
    ];

    // ---------------------------------------------------------------- store API

    [Fact]
    public void ForkSessionAtItem_FromUserItem_CopiesPrefixAndResetsBranchState()
    {
        var store = NewStore();
        var cts = new CancellationTokenSource();
        try
        {
            var source = store.NewSession();
            source.Title.Value = "原会话标题";
            source.BackendId = AgentEventParser.BackendOpenCode;
            source.BackendLabel.Value = "OpenCode";
            source.Model.Value = "deepseek-flash";
            source.Workspace.Value = @"F:\gitlab\demo";
            source.Branch.Value = "main";
            source.ExternalSessionId = "ses_ext_source";
            source.LastPrompt = "上一条提示";
            source.Interrupted.Value = true;
            source.RecoveryNotice.Value = "恢复提示";
            source.Connection.Value = SessionConnectionState.Connected;
            source.Status.Value = SessionStatus.Done;
            source.CreatedLabel.Value = "昨天";
            source.Turn = 4;
            source.Commands.Value = [new AcpAvailableCommand("init", "Initialize")];
            source.Usage.Value = new SessionUsage(100, 50, 5, 2, 1, 0.25m, 900, 3);
            var options = ConfigOptions();
            source.ConfigOptions.Value = options;
            source.Cts = cts;
            source.Items.Value =
            [
                ChatItem.User("iu1", "第一条"),
                ChatItem.Assistant("ia1", "回答一"),
                ChatItem.User("iu2", "第二条"),
            ];
            int beforeCount = store.Sessions.Value.Count;

            var fork = store.ForkSessionAtItem(source.Id, "iu1");

            Assert.NotNull(fork);
            Assert.Equal(beforeCount + 1, store.Sessions.Value.Count);
            Assert.Same(fork, store.Sessions.Value[^1]);
            Assert.NotEqual(source.Id, fork!.Id);
            Assert.StartsWith("s", fork.Id);
            Assert.NotSame(source, fork);
            Assert.Equal("原会话标题 · 分支", fork.Title.Value);
            Assert.Contains(store.Sessions.Value, s => s.Id == fork.Id);
            Assert.Single(fork.Items.Value);
            Assert.Equal(ItemKind.User, fork.Items.Value[0].Kind);
            Assert.Equal("第一条", fork.Items.Value[0].Text);
            Assert.NotEqual("iu1", fork.Items.Value[0].Id);
            Assert.StartsWith("i", fork.Items.Value[0].Id);

            // 复制的配置与会话元数据
            Assert.Equal(source.BackendId, fork.BackendId);
            Assert.Equal("OpenCode", fork.BackendLabel.Value);
            Assert.Equal("deepseek-flash", fork.Model.Value);
            Assert.Equal(@"F:\gitlab\demo", fork.Workspace.Value);
            Assert.Equal("main", fork.Branch.Value);
            Assert.Equal(4, fork.Turn);
            Assert.Equal("刚刚", fork.CreatedLabel.Value);
            Assert.Contains(fork.Accent, new[] { "blue", "violet", "rose", "emerald", "amber", "cyan", "indigo", "teal" });
            Assert.False(fork.IsSeed);
            Assert.Equal(2, fork.ConfigOptions.Value.Count);
            Assert.NotSame(options, fork.ConfigOptions.Value);
            Assert.NotSame(options[0], fork.ConfigOptions.Value[0]);
            Assert.NotSame(options[0].Options, fork.ConfigOptions.Value[0].Options);
            Assert.Equal(options[0].Options.Select(v => (v.Value, v.Name, v.Description)),
                fork.ConfigOptions.Value[0].Options.Select(v => (v.Value, v.Name, v.Description)));
            Assert.Equal("deepseek-flash", fork.ConfigOptions.Value[0].CurrentValue);
            Assert.Equal("build", fork.ConfigOptions.Value[1].CurrentValue);

            // 分支必须是独立的运行上下文
            Assert.Equal(string.Empty, fork.ExternalSessionId);
            Assert.Null(fork.Cts);
            Assert.Equal(string.Empty, fork.LastPrompt);
            Assert.False(fork.Interrupted.Value);
            Assert.Equal(string.Empty, fork.RecoveryNotice.Value);
            Assert.Equal(SessionConnectionState.Disconnected, fork.Connection.Value);
            Assert.False(fork.Archived.Value);
            Assert.Empty(fork.PendingPermissions.Value);
            Assert.Empty(fork.Commands.Value);
            Assert.Equal(SessionStatus.Idle, fork.Status.Value);
            Assert.Equal(default(SessionUsage), fork.Usage.Value);

            // 源会话完全不受影响
            Assert.Equal("原会话标题", source.Title.Value);
            Assert.Equal("ses_ext_source", source.ExternalSessionId);
            Assert.Same(cts, source.Cts);
            Assert.Equal("上一条提示", source.LastPrompt);
            Assert.True(source.Interrupted.Value);
            Assert.Equal("恢复提示", source.RecoveryNotice.Value);
            Assert.Equal(SessionConnectionState.Connected, source.Connection.Value);
            Assert.Equal(SessionStatus.Done, source.Status.Value);
            Assert.Equal(3, source.Usage.Value.Requests);
            Assert.Single(source.Commands.Value);
            Assert.Equal(new[] { "iu1", "ia1", "iu2" }, source.Items.Value.Select(i => i.Id));
            Assert.Equal(3, source.Items.Value.Count);
            Assert.Equal(2, source.ConfigOptions.Value.Count);
            source.Cts = null;

            // 修改分支配置列表不会反向影响源会话（反之亦然）
            source.ConfigOptions.Value = Array.Empty<AcpConfigOption>();
            Assert.Equal(2, fork.ConfigOptions.Value.Count);

            Assert.Equal(fork.Id, store.ActiveChatId.Value);
            Assert.Same(fork, store.ActiveChat);
            Assert.NotNull(store.Dock.Value.Find(fork.WindowId));
            Assert.NotNull(store.Dock.Value.Find(source.WindowId));
            Assert.Contains("已创建分支会话", store.Toast.Value);
            Assert.Contains(fork.Title.Value, store.Toast.Value);
        }
        finally
        {
            cts.Dispose();
            store.Dispose();
        }
    }

    [Fact]
    public void ForkSessionAtItem_FromAssistantItem_NormalizesRunningTool_AndAllowsRunningSource()
    {
        var store = NewStore();
        var cts = new CancellationTokenSource();
        try
        {
            var source = store.NewSession();
            source.Title.Value = "运行中会话";
            source.Status.Value = SessionStatus.Running;
            source.Cts = cts;
            source.Items.Value =
            [
                ChatItem.User("iu1", "问题"),
                new ChatItem("it1", ItemKind.Tool, Tool: "edit", ToolTitle: "A.cs", Input: "in", Output: "out",
                    Diff: "--- a/A.cs\n+++ b/A.cs\n", Status: ToolState.Running, Added: 2, Removed: 1,
                    DurationMs: 33, CallId: "call1", Language: "csharp", TokensIn: 3, TokensOut: 4),
                new ChatItem("is1", ItemKind.Subagent, Tool: "subagent", ToolTitle: "子任务",
                    Input: "检查", Output: "结果", Status: ToolState.Running, CallId: "child1"),
                ChatItem.Assistant("ia1", "答案"),
                ChatItem.User("iu2", "后续"),
            ];

            var fork = store.ForkSessionAtItem(source.Id, "ia1");

            Assert.NotNull(fork);
            Assert.Equal(4, fork!.Items.Value.Count);
            Assert.Equal(new[] { ItemKind.User, ItemKind.Tool, ItemKind.Subagent, ItemKind.Assistant },
                fork.Items.Value.Select(i => i.Kind));
            Assert.Equal("答案", fork.Items.Value[^1].Text);
            Assert.Equal(ToolState.Done, fork.Items.Value[1].Status);
            Assert.Equal(ToolState.Done, fork.Items.Value[2].Status);
            var tool = fork.Items.Value[1];
            Assert.Equal("edit", tool.Tool);
            Assert.Equal("A.cs", tool.ToolTitle);
            Assert.Equal("in", tool.Input);
            Assert.Equal("out", tool.Output);
            Assert.Contains("+++ b/A.cs", tool.Diff);
            Assert.Equal(2, tool.Added);
            Assert.Equal(1, tool.Removed);
            Assert.Equal(33, tool.DurationMs);
            Assert.Equal("call1", tool.CallId);
            Assert.Equal("csharp", tool.Language);
            Assert.Equal(3, tool.TokensIn);
            Assert.Equal(4, tool.TokensOut);
            Assert.Equal(new[] { "iu1", "it1", "is1", "ia1" }, source.Items.Value.Take(4).Select(i => i.Id));

            var forkIds = fork.Items.Value.Select(i => i.Id).ToList();
            Assert.Equal(forkIds.Count, forkIds.Distinct().Count());
            Assert.DoesNotContain("iu1", forkIds);
            Assert.DoesNotContain("it1", forkIds);
            Assert.DoesNotContain("is1", forkIds);
            Assert.DoesNotContain("ia1", forkIds);

            Assert.Equal(SessionStatus.Idle, fork.Status.Value);
            Assert.Null(fork.Cts);
            Assert.Equal(string.Empty, fork.ExternalSessionId);
            Assert.Equal(string.Empty, fork.LastPrompt);
            Assert.False(fork.Interrupted.Value);
            Assert.Equal(string.Empty, fork.RecoveryNotice.Value);

            // 源会话保持运行与原始工具状态
            Assert.Equal(SessionStatus.Running, source.Status.Value);
            Assert.Same(cts, source.Cts);
            Assert.Equal(ToolState.Running, source.Items.Value[1].Status);
            Assert.Equal(ToolState.Running, source.Items.Value[2].Status);
            Assert.Equal(5, source.Items.Value.Count);
            source.Status.Value = SessionStatus.Idle;
            source.Cts = null;
        }
        finally
        {
            cts.Dispose();
            store.Dispose();
        }
    }

    [Fact]
    public void ForkSessionFromEnd_CopiesEmptyAndFullSessions_AndDeduplicatesTitles()
    {
        var store = NewStore();
        try
        {
            var empty = store.NewSession();
            empty.Title.Value = "空会话";
            var first = store.ForkSessionFromEnd(empty.Id);
            Assert.NotNull(first);
            Assert.Empty(first!.Items.Value);
            Assert.Equal("空会话 · 分支", first.Title.Value);
            Assert.Equal(string.Empty, first.ExternalSessionId);
            Assert.Equal(SessionStatus.Idle, first.Status.Value);

            var second = store.ForkSessionFromEnd(empty.Id);
            Assert.NotNull(second);
            Assert.Empty(second!.Items.Value);
            Assert.Equal("空会话 · 分支 2", second.Title.Value);
            Assert.NotEqual(first.Id, second.Id);

            var source = store.NewSession();
            source.Title.Value = "完整会话";
            source.Items.Value =
            [
                ChatItem.User("iu1", "一"),
                ChatItem.Assistant("ia1", "二"),
                ChatItem.User("iu2", "三"),
            ];
            var full = store.ForkSessionFromEnd(source.Id);
            Assert.NotNull(full);
            Assert.Equal(3, full!.Items.Value.Count);
            Assert.Equal("完整会话 · 分支", full.Title.Value);
            Assert.Equal(new[] { "一", "二", "三" }, full.Items.Value.Select(i => i.Text));
            Assert.Equal(3, source.Items.Value.Count);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void Fork_AppendsSessionOpensWindowBecomesActive_AndShowsToast()
    {
        var store = NewStore();
        try
        {
            var source = store.NewSession();
            source.Title.Value = "顺序测试";
            int before = store.Sessions.Value.Count;

            var fork = store.ForkSessionFromEnd(source.Id);

            Assert.NotNull(fork);
            Assert.Equal(before + 1, store.Sessions.Value.Count);
            Assert.Same(fork, store.Sessions.Value[^1]);
            Assert.Equal(fork!.Id, store.ActiveChatId.Value);
            Assert.Same(fork, store.ActiveChat);
            Assert.NotNull(store.Dock.Value.Find(fork.WindowId));
            Assert.NotNull(store.Dock.Value.Find(source.WindowId));
            Assert.Contains("已创建分支会话", store.Toast.Value);
            Assert.Contains(fork.Title.Value, store.Toast.Value);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void Fork_InvalidSourceOrItem_ReturnsNull_AndDoesNotAddSession()
    {
        var store = NewStore();
        try
        {
            Assert.Null(store.ForkSessionAtItem("missing", "x"));
            Assert.Contains("未找到", store.Toast.Value);

            var source = store.NewSession();
            source.Title.Value = "非法测试";
            source.Items.Value =
            [
                ChatItem.User("IDup", "exact"),
                ChatItem.User("idup", "lower"),
            ];
            int count = store.Sessions.Value.Count;

            Assert.Null(store.ForkSessionAtItem("missing", "IDup"));
            Assert.Equal(count, store.Sessions.Value.Count);
            Assert.Null(store.ForkSessionAtItem(source.Id, "no-such-item"));
            Assert.Equal(count, store.Sessions.Value.Count);
            Assert.Contains("未找到", store.Toast.Value);
            Assert.Null(store.ForkSessionFromEnd("missing"));
            Assert.Equal(count, store.Sessions.Value.Count);
            Assert.Null(store.ForkSessionAtItem(source.Id, ""));
            Assert.Equal(count, store.Sessions.Value.Count);

            // 精确大小写匹配优先于大小写不敏感回退
            var fork = store.ForkSessionAtItem(source.Id, "IDup");
            Assert.NotNull(fork);
            Assert.Single(fork!.Items.Value);
            Assert.Equal("exact", fork.Items.Value[0].Text);
            Assert.Equal(count + 1, store.Sessions.Value.Count);

            // 仅大小写不同时仍可按不区分大小写命中
            var forkLower = store.ForkSessionAtItem(source.Id, "IDUP");
            Assert.NotNull(forkLower);
            Assert.Equal("exact", forkLower!.Items.Value[0].Text);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void ForkSession_PersistsAndRestoresIndependently()
    {
        var prefs = new MemoryPreferencesStore();
        var store1 = NewStore(prefs);
        var source = store1.NewSession();
        source.Title.Value = "持久化分支源";
        source.ExternalSessionId = "ses_persist_orig";
        source.Model.Value = "model-x";
        source.BackendId = AgentEventParser.BackendOpenCode;
        source.BackendLabel.Value = "OpenCode";
        source.Workspace.Value = @"F:\ws";
        source.Branch.Value = "feature";
        source.Turn = 2;
        source.Status.Value = SessionStatus.Done;
        source.ConfigOptions.Value = ConfigOptions();
        source.Items.Value =
        [
            ChatItem.User("iu1", "持久化问题"),
            ChatItem.Assistant("ia1", "持久化回答"),
        ];

        var fork = store1.ForkSessionAtItem(source.Id, "ia1");
        Assert.NotNull(fork);
        store1.FlushSessions();
        store1.Dispose();

        var store2 = NewStore(prefs);
        try
        {
            var restoredSource = store2.Session(source.Id);
            var restoredFork = store2.Session(fork!.Id);
            Assert.NotNull(restoredSource);
            Assert.NotNull(restoredFork);
            Assert.Equal(fork.Title.Value, restoredFork!.Title.Value);
            Assert.Equal("持久化分支源 · 分支", restoredFork.Title.Value);
            Assert.Equal("持久化分支源", restoredSource!.Title.Value);
            Assert.Equal("ses_persist_orig", restoredSource.ExternalSessionId);
            Assert.Equal(string.Empty, restoredFork.ExternalSessionId);
            Assert.Equal(SessionStatus.Idle, restoredFork.Status.Value);
            Assert.Equal(default(SessionUsage), restoredFork.Usage.Value);
            Assert.False(restoredFork.Archived.Value);
            Assert.False(restoredFork.Interrupted.Value);
            Assert.Equal(string.Empty, restoredFork.LastPrompt);
            Assert.Equal(string.Empty, restoredFork.RecoveryNotice.Value);
            Assert.Null(restoredFork.Cts);
            Assert.Equal(fork.BackendId, restoredFork.BackendId);
            Assert.Equal("OpenCode", restoredFork.BackendLabel.Value);
            Assert.Equal("model-x", restoredFork.Model.Value);
            Assert.Equal(@"F:\ws", restoredFork.Workspace.Value);
            Assert.Equal("feature", restoredFork.Branch.Value);
            Assert.Equal(fork.Accent, restoredFork.Accent);
            Assert.Equal(2, restoredFork.Turn);
            Assert.Equal(fork.Items.Value.Count, restoredFork.Items.Value.Count);
            Assert.Equal(fork.Items.Value.Select(i => (i.Id, i.Kind, i.Text, i.Status)),
                restoredFork.Items.Value.Select(i => (i.Id, i.Kind, i.Text, i.Status)));
            Assert.Equal(2, restoredFork.ConfigOptions.Value.Count);
            Assert.Equal("deepseek-flash", restoredFork.ConfigOptions.Value[0].CurrentValue);
            Assert.Equal("build", restoredFork.ConfigOptions.Value[1].CurrentValue);
            Assert.Equal(2, restoredSource.Items.Value.Count);

            // 恢复后分支与源各自独立修改
            store2.AppendUser(restoredFork, "分支后续");
            Assert.Equal(3, restoredFork.Items.Value.Count);
            Assert.Equal(2, restoredSource.Items.Value.Count);

            // 恢复后新建分支 Id 不与已有冲突
            var fork2 = store2.ForkSessionFromEnd(restoredSource.Id);
            Assert.NotNull(fork2);
            Assert.NotEqual(fork.Id, fork2!.Id);
            Assert.NotEqual(source.Id, fork2.Id);
            Assert.Equal("持久化分支源 · 分支 2", fork2.Title.Value);
        }
        finally
        {
            store2.Dispose();
        }
    }

    [Fact]
    public void PaletteCommand_SessionFork_DisabledWithoutActive_AndEnabledWithActive()
    {
        var store = NewStore();
        try
        {
            Assert.True(store.IsPaletteCommandEnabled("session.fork"));
            var cmd = store.PaletteCommands().Single(c => c.Id == "session.fork");
            Assert.Equal("创建分支会话", cmd.Title);
            Assert.Equal("会话", cmd.Group);
            Assert.Contains("fork", cmd.Keywords, StringComparison.OrdinalIgnoreCase);

            store.Sessions.Value = Array.Empty<ChatSession>();
            store.ActiveChatId.Value = string.Empty;
            Assert.Null(store.ActiveChat);
            Assert.False(store.IsPaletteCommandEnabled("session.fork"));
            Assert.False(store.ExecutePaletteCommand("session.fork"));
        }
        finally
        {
            store.Dispose();
        }
    }

    // ---------------------------------------------------------------- UI

    [Fact]
    public void ChatPane_ForkFromUserMessage_CreatesActiveBranchWithPrefix()
    {
        var (root, store) = Mount();
        try
        {
            var source = store.NewSession();
            source.Title.Value = "UI 分叉源会话";
            source.Items.Value =
            [
                ChatItem.User("iu1", "UI 第一问 Alpha"),
                ChatItem.Assistant("ia1", "UI 第一答 Beta"),
                ChatItem.User("iu2", "UI 第二问 Gamma"),
            ];
            Frames(root, 4);

            int sessionCount = store.Sessions.Value.Count;
            var msg = ByClass(root, "msg-user").First(e => TreeText(e).Contains("UI 第一问 Alpha", StringComparison.Ordinal));
            var forkBtn = Assert.Single(ByClass(msg, "msg-fork"));
            Assert.True(Click(root, forkBtn));

            Assert.Equal(sessionCount + 1, store.Sessions.Value.Count);
            var fork = store.ActiveChat;
            Assert.NotNull(fork);
            Assert.NotEqual(source.Id, fork!.Id);
            Assert.Equal(fork.Id, store.ActiveChatId.Value);
            Assert.Single(fork.Items.Value);
            Assert.Equal(ItemKind.User, fork.Items.Value[0].Kind);
            Assert.Equal("UI 第一问 Alpha", fork.Items.Value[0].Text);
            Assert.NotEqual("iu1", fork.Items.Value[0].Id);
            Assert.Equal("UI 分叉源会话 · 分支", fork.Title.Value);

            // 源会话、源窗口与历史保持完整不变
            Assert.Same(source, store.Session(source.Id));
            Assert.Equal(3, source.Items.Value.Count);
            Assert.Equal(new[] { "iu1", "ia1", "iu2" }, source.Items.Value.Select(i => i.Id));
            Assert.Equal("UI 第一问 Alpha", source.Items.Value[0].Text);
            Assert.Equal("UI 分叉源会话", source.Title.Value);
            Assert.NotNull(store.Dock.Value.Find(source.WindowId));
            Assert.NotNull(store.Dock.Value.Find(fork.WindowId));
            Assert.Contains("已创建分支会话", store.Toast.Value);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void ChatPane_ForkFromAssistantMessage_WhileSourceRunning_CreatesIdleBranchWithTwoItems()
    {
        var (root, store) = Mount();
        try
        {
            var source = store.NewSession();
            source.Title.Value = "UI 助手分叉源";
            source.Status.Value = SessionStatus.Running;
            source.Items.Value =
            [
                ChatItem.User("iu1", "UI 问题 One"),
                ChatItem.Assistant("ia1", "UI 回答 Two"),
                ChatItem.User("iu2", "UI 后续 Three"),
            ];
            Frames(root, 4);

            int sessionCount = store.Sessions.Value.Count;
            var msg = ByClass(root, "msg-assistant").First(e => TreeText(e).Contains("UI 回答 Two", StringComparison.Ordinal));
            var forkBtn = Assert.Single(ByClass(msg, "msg-fork"));
            Assert.True(Click(root, forkBtn));

            Assert.Equal(sessionCount + 1, store.Sessions.Value.Count);
            var fork = store.ActiveChat;
            Assert.NotNull(fork);
            Assert.NotEqual(source.Id, fork!.Id);
            Assert.Equal(SessionStatus.Idle, fork.Status.Value);
            Assert.Null(fork.Cts);
            Assert.Equal(2, fork.Items.Value.Count);
            Assert.Equal(ItemKind.User, fork.Items.Value[0].Kind);
            Assert.Equal("UI 问题 One", fork.Items.Value[0].Text);
            Assert.Equal(ItemKind.Assistant, fork.Items.Value[1].Kind);
            Assert.Equal("UI 回答 Two", fork.Items.Value[1].Text);
            Assert.NotEqual("iu1", fork.Items.Value[0].Id);
            Assert.NotEqual("ia1", fork.Items.Value[1].Id);

            Assert.Equal(SessionStatus.Running, source.Status.Value);
            Assert.Equal(3, source.Items.Value.Count);
            Assert.Equal(new[] { "iu1", "ia1", "iu2" }, source.Items.Value.Select(i => i.Id));
            source.Status.Value = SessionStatus.Idle;
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void SessionRow_MenuFork_CreatesBranchAndClosesMenu()
    {
        var (root, store) = Mount();
        try
        {
            var source = store.Session("demo-review")!;
            string sourceTitle = source.Title.Value;
            int sourceItems = source.Items.Value.Count;
            int beforeCount = store.Sessions.Value.Count;

            var row = ByClass(root, "sess-row").First(r => TreeText(r).Contains(sourceTitle, StringComparison.Ordinal));
            Assert.True(Click(root, Assert.Single(ByClass(row, "sess-more-btn"))));
            Assert.Equal(source.Id, store.SessionMenuId.Value);

            var forkItem = Assert.Single(ByClass(row, "menu-fork"));
            Assert.Contains("创建分支会话", TreeText(forkItem));
            Assert.True(Click(root, forkItem));

            Assert.Null(store.SessionMenuId.Value);
            Assert.Equal(beforeCount + 1, store.Sessions.Value.Count);
            var fork = store.ActiveChat;
            Assert.NotNull(fork);
            Assert.NotEqual(source.Id, fork!.Id);
            Assert.Equal(sourceTitle + " · 分支", fork.Title.Value);
            Assert.Equal(sourceItems, fork.Items.Value.Count);
            Assert.Equal(source.Items.Value.Select(i => (i.Kind, i.Text)), fork.Items.Value.Select(i => (i.Kind, i.Text)));
            Assert.NotNull(store.Session(source.Id));
            Assert.NotNull(store.Dock.Value.Find(fork.WindowId));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void CommandPalette_SessionFork_IsSearchableAndCreatesBranch()
    {
        var (root, store) = Mount();
        try
        {
            var source = store.ActiveChat!;
            string sourceTitle = source.Title.Value;
            int sourceItems = source.Items.Value.Count;
            int beforeCount = store.Sessions.Value.Count;

            store.OpenPalette(PaletteMode.Commands);
            store.SetPaletteQuery("fork branch");
            Frames(root, 3);

            var row = Assert.Single(ByClass(root, "cmd-session-fork"));
            Assert.Contains("创建分支会话", TreeText(row));
            Assert.True(Click(root, row));

            Assert.False(store.PaletteOpen.Value);
            Assert.Equal(beforeCount + 1, store.Sessions.Value.Count);
            var fork = store.ActiveChat;
            Assert.NotNull(fork);
            Assert.NotEqual(source.Id, fork!.Id);
            Assert.Equal(sourceTitle + " · 分支", fork.Title.Value);
            Assert.Equal(sourceItems, fork.Items.Value.Count);
            Assert.NotNull(store.Dock.Value.Find(fork.WindowId));
            Assert.Contains("已创建分支会话", store.Toast.Value);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void CommandPalette_SessionFork_ExecutesViaExecutePaletteCommand()
    {
        var store = NewStore();
        try
        {
            var source = store.ActiveChat!;
            int sourceItems = source.Items.Value.Count;
            int beforeCount = store.Sessions.Value.Count;

            Assert.True(store.ExecutePaletteCommand("session.fork"));

            Assert.Equal(beforeCount + 1, store.Sessions.Value.Count);
            var fork = store.ActiveChat!;
            Assert.NotEqual(source.Id, fork.Id);
            Assert.Equal(source.Title.Value + " · 分支", fork.Title.Value);
            Assert.Equal(sourceItems, fork.Items.Value.Count);
        }
        finally
        {
            store.Dispose();
        }
    }
}
