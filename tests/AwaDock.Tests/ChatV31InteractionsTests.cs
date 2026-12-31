using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AwaDock.Components;
using AwaDock.Core;
using AwaDock.Pages;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI;
using AwAUI.Platform;
using AwAUI.Text.Testing;
using AwAUI.UI;
using Xunit;

namespace AwaDock.Tests;

/// <summary>v3.1 对话交互增强：默认折叠工具/思考、每会话侧边子 Agent 抽屉。</summary>
public sealed class ChatV31InteractionsTests
{
    static (UIRoot Root, AppStore Store) Mount()
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, new DemoHostServices("Headless"));
        var root = new UIRoot();
        root.Mount(new MainView { Store = store });
        Frames(root, 4);
        return (root, store);
    }

    static (UIRoot Root, DetachedSessionWindow Window) MountDetached(AppStore store, string sessionId)
    {
        var component = new DetachedSessionWindow { Store = store, SessionId = sessionId };
        var pipeline = new RenderPipeline(new TestTextEngine()) { IncludeAppStyleSheets = true };
        pipeline.SetViewport(new Size(760, 760), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(component);
        Frames(root, 6);
        return (root, component);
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

    static string TreeText(UIRoot root) => TreeText(root.RootElement);

    static bool Click(UIRoot root, Element el)
    {
        bool ok = root.Input.DispatchClick(el);
        Frames(root, 4);
        return ok;
    }

    static void PressEscape(UIRoot root)
    {
        var raw = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Escape, KeyModifiers.None, false, 0, TimeSpan.Zero, "Escape");
        root.Input.DispatchKey(in raw, "Escape");
        Frames(root, 4);
    }

    static Element Pane(UIRoot root, string marker)
    {
        foreach (var pane in ByClass(root.RootElement, "chat-pane"))
        {
            if (TreeText(pane).Contains(marker, StringComparison.Ordinal)) return pane;
        }
        throw new Xunit.Sdk.XunitException("Chat pane containing marker not found: " + marker);
    }

    static ChatItem SubagentItem(string id, string title, string input = "", string output = "",
        ToolState state = ToolState.Done, string meta = "", long tokensIn = 0, long tokensOut = 0, long durationMs = 0) =>
        new(id, ItemKind.Subagent, Tool: "subagent", ToolTitle: title, Input: input, Output: output,
            Status: state, Meta: meta, TokensIn: tokensIn, TokensOut: tokensOut, DurationMs: durationMs);

    [Fact]
    public void ToolCards_DefaultCollapsed_HideDiffShellAndOutput_ExpandCollapseWithAria()
    {
        var (root, store) = Mount();
        try
        {
            var session = store.NewSession();
            session.Items.Value =
            [
                new ChatItem("tool-diff", ItemKind.Tool, Tool: "edit", ToolTitle: "TokenGuard.cs",
                    Diff: "--- a/TokenGuard.cs\n+++ b/TokenGuard.cs\n@@ -1 +1 @@\n-old\n+new",
                    Added: 1, Removed: 1, DurationMs: 42),
                new ChatItem("tool-shell", ItemKind.Tool, Tool: "shell", ToolTitle: "dotnet test --nologo",
                    Output: "all tests passed"),
                new ChatItem("tool-other", ItemKind.Tool, Tool: "read", ToolTitle: "README.md", Output: "readme body"),
            ];
            Frames(root, 4);

            var pane = Pane(root, "dotnet test --nologo");
            var cards = ByClass(pane, "tool-card");
            Assert.Equal(3, cards.Count);
            foreach (var c in cards)
            {
                Assert.Contains("is-collapsed", c.Classes);
                var t = Assert.Single(ByClass(c, "tool-card-toggle"));
                Assert.Equal("button", t.GetAttribute("role"));
                Assert.Equal("0", t.GetAttribute("tabindex"));
                Assert.Equal("false", t.GetAttribute("aria-expanded"));
                Assert.False(string.IsNullOrEmpty(t.GetAttribute("aria-label")));
            }
            Assert.Empty(ByClass(pane, "tool-diff"));
            Assert.Empty(ByClass(pane, "tool-cmd-row"));
            Assert.Empty(ByClass(pane, "tool-out-text"));
            Assert.Contains("TokenGuard.cs", TreeText(pane));
            Assert.Contains("dotnet test --nologo", TreeText(pane));
            Assert.Contains("+1", TreeText(pane));

            var diffCard = cards.First(c => TreeText(c).Contains("TokenGuard.cs", StringComparison.Ordinal));
            Assert.True(Click(root, Assert.Single(ByClass(diffCard, "tool-card-toggle"))));
            pane = Pane(root, "dotnet test --nologo");
            diffCard = ByClass(pane, "tool-card").First(c => TreeText(c).Contains("TokenGuard.cs", StringComparison.Ordinal));
            Assert.Contains("is-expanded", diffCard.Classes);
            Assert.Single(ByClass(diffCard, "tool-diff"));
            Assert.Equal("true", Assert.Single(ByClass(diffCard, "tool-card-toggle")).GetAttribute("aria-expanded"));

            var shellCard = ByClass(pane, "tool-card").First(c => TreeText(c).Contains("dotnet test --nologo", StringComparison.Ordinal));
            Assert.Contains("is-collapsed", shellCard.Classes);
            Assert.Empty(ByClass(shellCard, "tool-cmd-row"));
            Assert.True(Click(root, Assert.Single(ByClass(shellCard, "tool-card-toggle"))));
            pane = Pane(root, "dotnet test --nologo");
            shellCard = ByClass(pane, "tool-card").First(c => TreeText(c).Contains("dotnet test --nologo", StringComparison.Ordinal));
            Assert.Single(ByClass(shellCard, "tool-cmd-row"));
            Assert.Equal("all tests passed", Assert.Single(ByClass(shellCard, "tool-out-text")).TextContent.Trim());

            var otherCard = ByClass(pane, "tool-card").First(c => TreeText(c).Contains("README.md", StringComparison.Ordinal));
            Assert.Empty(ByClass(otherCard, "tool-out-text"));
            Assert.True(Click(root, Assert.Single(ByClass(otherCard, "tool-card-toggle"))));
            pane = Pane(root, "dotnet test --nologo");
            otherCard = ByClass(pane, "tool-card").First(c => TreeText(c).Contains("README.md", StringComparison.Ordinal));
            Assert.Equal("readme body", Assert.Single(ByClass(otherCard, "tool-out-text")).TextContent.Trim());

            diffCard = ByClass(pane, "tool-card").First(c => TreeText(c).Contains("TokenGuard.cs", StringComparison.Ordinal));
            Assert.True(Click(root, Assert.Single(ByClass(diffCard, "tool-card-toggle"))));
            pane = Pane(root, "dotnet test --nologo");
            Assert.Empty(ByClass(pane, "tool-diff"));
            diffCard = ByClass(pane, "tool-card").First(c => TreeText(c).Contains("TokenGuard.cs", StringComparison.Ordinal));
            Assert.Contains("is-collapsed", diffCard.Classes);
            Assert.Equal("false", Assert.Single(ByClass(diffCard, "tool-card-toggle")).GetAttribute("aria-expanded"));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void Thinking_DefaultCollapsed_TogglesStreamingKeepsState_AndRemoveOrSwitchResets()
    {
        var (root, store) = Mount();
        try
        {
            var session = store.NewSession();
            var marker = ChatItem.User("u-marker", "think-marker");
            session.Items.Value = [marker, ChatItem.Thinking("think-1", "first thought")];
            Frames(root, 4);

            var pane = Pane(root, "think-marker");
            var thinking = Assert.Single(ByClass(pane, "msg-thinking"));
            Assert.Contains("is-collapsed", thinking.Classes);
            Assert.Empty(ByClass(thinking, "msg-thinking-text"));
            var toggle = Assert.Single(ByClass(thinking, "msg-thinking-toggle"));
            Assert.Equal("button", toggle.GetAttribute("role"));
            Assert.Equal("0", toggle.GetAttribute("tabindex"));
            Assert.Equal("false", toggle.GetAttribute("aria-expanded"));
            Assert.Contains("13 字符", TreeText(thinking));
            Assert.DoesNotContain("first thought", TreeText(thinking));

            Assert.True(Click(root, toggle));
            pane = Pane(root, "think-marker");
            thinking = Assert.Single(ByClass(pane, "msg-thinking"));
            Assert.Contains("is-expanded", thinking.Classes);
            Assert.Equal("first thought", Assert.Single(ByClass(thinking, "msg-thinking-text")).TextContent.Trim());
            Assert.Equal("true", Assert.Single(ByClass(thinking, "msg-thinking-toggle")).GetAttribute("aria-expanded"));

            // 流式增长保持用户展开状态。
            session.Items.Value = [marker, ChatItem.Thinking("think-1", "first thought and more")];
            Frames(root, 4);
            pane = Pane(root, "think-marker");
            thinking = Assert.Single(ByClass(pane, "msg-thinking"));
            Assert.Contains("is-expanded", thinking.Classes);
            Assert.Equal("first thought and more", Assert.Single(ByClass(thinking, "msg-thinking-text")).TextContent.Trim());

            // 新增 thinking 默认折叠。
            session.Items.Value = [marker, ChatItem.Thinking("think-1", "first thought and more"), ChatItem.Thinking("think-2", "second thought")];
            Frames(root, 4);
            pane = Pane(root, "think-marker");
            var thinkingNodes = ByClass(pane, "msg-thinking");
            Assert.Equal(2, thinkingNodes.Count);
            Assert.Contains("is-expanded", thinkingNodes[0].Classes);
            Assert.Contains("is-collapsed", thinkingNodes[1].Classes);
            Assert.Single(ByClass(pane, "msg-thinking-text"));
            Assert.Contains("14 字符", TreeText(thinkingNodes[1]));

            // 点击收起后正文不渲染。
            Assert.True(Click(root, Assert.Single(ByClass(thinkingNodes[0], "msg-thinking-toggle"))));
            pane = Pane(root, "think-marker");
            Assert.Empty(ByClass(pane, "msg-thinking-text"));
            thinkingNodes = ByClass(pane, "msg-thinking");
            Assert.All(thinkingNodes, n => Assert.Contains("is-collapsed", n.Classes));

            // 展开后移除再添加，同一 id 也回到默认折叠。
            Assert.True(Click(root, Assert.Single(ByClass(thinkingNodes[0], "msg-thinking-toggle"))));
            pane = Pane(root, "think-marker");
            Assert.Single(ByClass(pane, "msg-thinking-text"));
            session.Items.Value = Array.Empty<ChatItem>();
            Frames(root, 4);
            session.Items.Value = [marker, ChatItem.Thinking("think-1", "fresh thought")];
            Frames(root, 4);
            pane = Pane(root, "think-marker");
            thinking = Assert.Single(ByClass(pane, "msg-thinking"));
            Assert.Contains("is-collapsed", thinking.Classes);
            Assert.Empty(ByClass(thinking, "msg-thinking-text"));

            // 展开后切换会话，同 id 条目状态重置为默认折叠。
            Assert.True(Click(root, Assert.Single(ByClass(thinking, "msg-thinking-toggle"))));
            Frames(root, 3);
            var second = store.NewSession();
            second.Items.Value =
            [
                ChatItem.User("u-switch", "switch-marker"),
                ChatItem.Thinking("think-1", "switched thought"),
            ];
            Frames(root, 4);
            var secondPane = Pane(root, "switch-marker");
            var secondThinking = Assert.Single(ByClass(secondPane, "msg-thinking"));
            Assert.Contains("is-collapsed", secondThinking.Classes);
            Assert.Empty(ByClass(secondThinking, "msg-thinking-text"));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void SubagentDrawer_ShowsSessionSubagents_LiveUpdatesSwitchesAndCloses()
    {
        var (root, store) = Mount();
        try
        {
            var session = store.NewSession();
            session.Items.Value =
            [
                ChatItem.User("u1", "please investigate"),
                SubagentItem("sub-1", "调研登录模块", "检查 TokenGuard", "", ToolState.Running, "claude-sonnet", 10, 0, 1200),
                SubagentItem("sub-2", "补测试", "写边界测试", "已新增 3 个测试", ToolState.Done, "gpt-x", 20, 30, 4500),
                SubagentItem("sub-3", "", "解析失败", "", ToolState.Failed, "qwen", 0, 0, 0),
            ];
            Frames(root, 4);

            var pane = Pane(root, "please investigate");
            var tab = Assert.Single(ByClass(pane, "chat-subagent-tab"));
            Assert.Equal("button", tab.GetAttribute("role"));
            Assert.Equal("false", tab.GetAttribute("aria-expanded"));
            Assert.Contains("has-subagents", tab.Classes);
            Assert.Contains("has-running", tab.Classes);
            Assert.Equal("3", Assert.Single(ByClass(tab, "chat-subagent-tab-count")).TextContent.Trim());
            Assert.Empty(ByClass(pane, "chat-subagent-drawer"));

            Assert.True(Click(root, tab));
            pane = Pane(root, "please investigate");
            var drawer = Assert.Single(ByClass(pane, "chat-subagent-drawer"));
            Assert.Equal("dialog", drawer.GetAttribute("role"));
            Assert.False(string.IsNullOrEmpty(drawer.GetAttribute("aria-label")));
            Assert.Equal("true", Assert.Single(ByClass(pane, "chat-subagent-tab")).GetAttribute("aria-expanded"));
            var items = ByClass(drawer, "chat-subagent-drawer-item");
            Assert.Equal(3, items.Count);
            Assert.Contains("st-run", items[0].Classes);
            Assert.Contains("st-ok", items[1].Classes);
            Assert.Contains("st-fail", items[2].Classes);
            var drawerText = TreeText(drawer);
            Assert.Contains("调研登录模块", drawerText);
            Assert.Contains("补测试", drawerText);
            Assert.Contains("子 Agent 任务", drawerText);
            Assert.Contains("检查 TokenGuard", drawerText);
            Assert.Contains("写边界测试", drawerText);
            Assert.Contains("已新增 3 个测试", drawerText);
            Assert.Contains("claude-sonnet", drawerText);
            Assert.Contains("50 tokens", drawerText);
            Assert.Contains("4.5 s", drawerText);
            Assert.Contains("运行中", drawerText);
            Assert.Contains("已完成", drawerText);
            Assert.Contains("失败", drawerText);

            // 流式更新：状态/输出/计数实时反映。
            session.Items.Value =
            [
                ChatItem.User("u1", "please investigate"),
                SubagentItem("sub-1", "调研登录模块", "检查 TokenGuard", "done output", ToolState.Done, "claude-sonnet", 10, 5, 2200),
                SubagentItem("sub-2", "补测试", "写边界测试", "已新增 3 个测试", ToolState.Done, "gpt-x", 20, 30, 4500),
                SubagentItem("sub-3", "", "解析失败", "", ToolState.Failed, "qwen", 0, 0, 0),
                SubagentItem("sub-4", "新子任务", "继续检查", "", ToolState.Running, "claude-sonnet", 0, 0, 0),
            ];
            Frames(root, 4);
            pane = Pane(root, "please investigate");
            drawer = Assert.Single(ByClass(pane, "chat-subagent-drawer"));
            Assert.Equal(4, ByClass(drawer, "chat-subagent-drawer-item").Count);
            Assert.Contains("done output", TreeText(drawer));
            Assert.Equal("4", Assert.Single(ByClass(pane, "chat-subagent-tab-count")).TextContent.Trim());
            items = ByClass(drawer, "chat-subagent-drawer-item");
            Assert.Contains("st-ok", items[0].Classes);
            Assert.Contains("st-run", items[3].Classes);

            // 关闭按钮关闭后保留计数；再次打开后 Esc 关闭。
            Assert.True(Click(root, Assert.Single(ByClass(drawer, "chat-subagent-drawer-close"))));
            pane = Pane(root, "please investigate");
            Assert.Empty(ByClass(pane, "chat-subagent-drawer"));
            Assert.Equal("false", Assert.Single(ByClass(pane, "chat-subagent-tab")).GetAttribute("aria-expanded"));
            Assert.True(Click(root, Assert.Single(ByClass(pane, "chat-subagent-tab"))));
            Frames(root, 3);
            pane = Pane(root, "please investigate");
            Assert.Single(ByClass(pane, "chat-subagent-drawer"));
            var composer = Assert.IsType<InputElement>(Assert.Single(ByClass(pane, "composer-text")));
            Assert.True(composer.Focus());
            Frames(root, 2);
            PressEscape(root);
            pane = Pane(root, "please investigate");
            Assert.Empty(ByClass(pane, "chat-subagent-drawer"));
            Assert.Equal("false", Assert.Single(ByClass(pane, "chat-subagent-tab")).GetAttribute("aria-expanded"));

            // 切换会话：抽屉关闭、计数归零、空态可见。
            Assert.True(Click(root, Assert.Single(ByClass(pane, "chat-subagent-tab"))));
            Frames(root, 3);
            pane = Pane(root, "please investigate");
            Assert.Single(ByClass(pane, "chat-subagent-drawer"));
            var second = store.NewSession();
            second.Items.Value = [ChatItem.User("u-empty", "empty-session-marker")];
            Frames(root, 4);
            var emptyPane = Pane(root, "empty-session-marker");
            Assert.Empty(ByClass(emptyPane, "chat-subagent-drawer"));
            var emptyTab = Assert.Single(ByClass(emptyPane, "chat-subagent-tab"));
            Assert.Equal("0", Assert.Single(ByClass(emptyTab, "chat-subagent-tab-count")).TextContent.Trim());
            Assert.False(string.IsNullOrEmpty(emptyTab.GetAttribute("aria-label")));
            Assert.True(Click(root, emptyTab));
            Frames(root, 3);
            emptyPane = Pane(root, "empty-session-marker");
            var emptyDrawer = Assert.Single(ByClass(emptyPane, "chat-subagent-drawer"));
            Assert.Contains("暂无子 Agent", TreeText(emptyDrawer));
            Assert.Empty(ByClass(emptyDrawer, "chat-subagent-drawer-item"));

            // 切回原会话：不自动重新打开抽屉。
            store.OpenChat(session.Id);
            Frames(root, 4);
            var restoredPane = Pane(root, "please investigate");
            Assert.Empty(ByClass(restoredPane, "chat-subagent-drawer"));
            Assert.Equal("4", Assert.Single(ByClass(restoredPane, "chat-subagent-tab-count")).TextContent.Trim());
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void SubagentDrawer_VisibleAndIndependentInDetachedSessionWindows()
    {
        var store = new AppStore { SkipDemoDelay = true };
        try
        {
            store.AttachPreferences(null, new DemoHostServices("Headless"));
            var session = store.NewSession();
            session.Items.Value =
            [
                ChatItem.User("u1", "detached marker"),
                SubagentItem("sub-1", "独立窗口子任务", "检查独立窗口", "ok", ToolState.Done, "claude", 5, 5, 900),
            ];

            var (rootA, _) = MountDetached(store, session.Id);
            var paneA = Pane(rootA, "detached marker");
            var tabA = Assert.Single(ByClass(paneA, "chat-subagent-tab"));
            Assert.Equal("1", Assert.Single(ByClass(tabA, "chat-subagent-tab-count")).TextContent.Trim());
            Assert.True(Click(rootA, tabA));
            paneA = Pane(rootA, "detached marker");
            Assert.Single(ByClass(paneA, "chat-subagent-drawer"));
            Assert.Contains("独立窗口子任务", TreeText(Assert.Single(ByClass(paneA, "chat-subagent-drawer"))));
            Assert.Single(ByClass(paneA, "subagent-card")); // inline 卡片保持显示

            // 第二个独立窗口共享 Store，但抽屉是组件本地 State，互不共享。
            var (rootB, _) = MountDetached(store, session.Id);
            var paneB = Pane(rootB, "detached marker");
            Assert.Empty(ByClass(paneB, "chat-subagent-drawer"));
            Assert.Equal("false", Assert.Single(ByClass(paneB, "chat-subagent-tab")).GetAttribute("aria-expanded"));
            Assert.True(Click(rootB, Assert.Single(ByClass(paneB, "chat-subagent-tab"))));
            paneB = Pane(rootB, "detached marker");
            Assert.Single(ByClass(paneB, "chat-subagent-drawer"));

            // 关闭 B 不影响 A。
            Assert.True(Click(rootB, Assert.Single(ByClass(paneB, "chat-subagent-drawer-close"))));
            paneB = Pane(rootB, "detached marker");
            Assert.Empty(ByClass(paneB, "chat-subagent-drawer"));
            paneA = Pane(rootA, "detached marker");
            Assert.Single(ByClass(paneA, "chat-subagent-drawer"));
        }
        finally
        {
            store.Dispose();
        }
    }
}
