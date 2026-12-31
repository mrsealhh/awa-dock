using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AwaDock.Core;
using AwaDock.Pages;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI;
using AwAUI.Text.Testing;
using AwAUI.UI;
using Xunit;

namespace AwaDock.Tests;

public sealed class ChatPerformanceTests
{
    static (UIRoot Root, AppStore Store) Mount(bool withLayout = false)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, new DemoHostServices("Headless"));
        UIRoot root;
        if (withLayout)
        {
            var pipeline = new RenderPipeline(new TestTextEngine()) { IncludeAppStyleSheets = true };
            pipeline.SetViewport(new Size(1000, 640), 1);
            root = new UIRoot { Pipeline = pipeline };
        }
        else
        {
            root = new UIRoot();
        }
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

    static Element Pane(UIRoot root, string marker)
    {
        foreach (var pane in ByClass(root.RootElement, "chat-pane"))
        {
            if (TreeText(pane).Contains(marker, StringComparison.Ordinal)) return pane;
        }
        throw new Xunit.Sdk.XunitException("Chat pane containing marker not found: " + marker);
    }

    static List<ChatItem> UserItems(string prefix, int count) =>
        Enumerable.Range(1, count)
            .Select(i => ChatItem.User(prefix + "-id-" + i, prefix + "-" + i.ToString("000")))
            .ToList();

    [Fact]
    public void ChatPane_ThirtyMessages_RendersAll_WithoutLoadOlderButton()
    {
        var (root, store) = Mount();
        try
        {
            var session = store.NewSession();
            session.Items.Value = UserItems("small-msg", 30);
            Frames(root, 4);

            var pane = Pane(root, "small-msg-030");
            Assert.Equal(30, ByClass(pane, "msg-user").Count);
            Assert.Contains("small-msg-001", TreeText(pane));
            Assert.Contains("small-msg-030", TreeText(pane));
            Assert.Empty(ByClass(pane, "chat-load-older"));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void ChatPane_FiftyMessages_RendersAll_WithoutLoadOlderButton()
    {
        var (root, store) = Mount();
        try
        {
            var session = store.NewSession();
            session.Items.Value = UserItems("edge-msg", ChatViewWindow.DefaultVisibleItems);
            Frames(root, 4);

            var pane = Pane(root, "edge-msg-060");
            Assert.Equal(ChatViewWindow.DefaultVisibleItems, ByClass(pane, "msg-user").Count);
            Assert.Contains("edge-msg-001", TreeText(pane));
            Assert.Empty(ByClass(pane, "chat-load-older"));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void ChatPane_150Messages_WindowLoadsOlderInStepsUntilAllShown()
    {
        var (root, store) = Mount();
        try
        {
            var session = store.NewSession();
            session.Items.Value = UserItems("window-msg", 150);
            Frames(root, 4);

            var pane = Pane(root, "window-msg-150");
            Assert.Equal(60, ByClass(pane, "msg-user").Count);
            Assert.DoesNotContain("window-msg-001", TreeText(pane));
            Assert.Contains("window-msg-091", TreeText(pane));
            var older = Assert.Single(ByClass(pane, "chat-load-older"));
            Assert.Contains("90", older.TextContent);

            Assert.True(Click(root, older));
            pane = Pane(root, "window-msg-150");
            Assert.Equal(120, ByClass(pane, "msg-user").Count);
            Assert.DoesNotContain("window-msg-030", TreeText(pane));
            Assert.Contains("window-msg-031", TreeText(pane));
            older = Assert.Single(ByClass(pane, "chat-load-older"));
            Assert.Contains("30", older.TextContent);

            Assert.True(Click(root, older));
            pane = Pane(root, "window-msg-150");
            Assert.Equal(150, ByClass(pane, "msg-user").Count);
            Assert.Contains("window-msg-001", TreeText(pane));
            Assert.Empty(ByClass(pane, "chat-load-older"));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void ChatPane_NewSessionAndReopenedSession_ResetWindowToDefault()
    {
        var (root, store) = Mount();
        try
        {
            var first = store.NewSession();
            first.Items.Value = UserItems("switch-a", 200);
            Frames(root, 4);
            var pane = Pane(root, "switch-a-200");
            Assert.Equal(60, ByClass(pane, "msg-user").Count);
            Assert.True(Click(root, Assert.Single(ByClass(pane, "chat-load-older"))));
            pane = Pane(root, "switch-a-200");
            Assert.Equal(120, ByClass(pane, "msg-user").Count);

            var second = store.NewSession();
            second.Items.Value = UserItems("switch-b", 200);
            Frames(root, 4);
            var secondPane = Pane(root, "switch-b-200");
            Assert.Equal(60, ByClass(secondPane, "msg-user").Count);
            var older = Assert.Single(ByClass(secondPane, "chat-load-older"));
            Assert.Contains("140", older.TextContent);

            store.CloseWindow(first.WindowId);
            Frames(root, 3);
            store.OpenChat(first.Id);
            Frames(root, 4);
            var reopened = Pane(root, "switch-a-200");
            Assert.Equal(60, ByClass(reopened, "msg-user").Count);
            // v2.8 memory pressure trims a dormant (closed) session to its latest 60 items;
            // rehydrate the full history on the reopened window to verify its windowing resets to default.
            first.Items.Value = UserItems("switch-a", 200);
            Frames(root, 4);
            reopened = Pane(root, "switch-a-200");
            Assert.Equal(60, ByClass(reopened, "msg-user").Count);
            Assert.Contains("140", Assert.Single(ByClass(reopened, "chat-load-older")).TextContent);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void ChatPane_StreamingAppend_KeepsLatestWindow_AndLoadedEarlierCount()
    {
        var (root, store) = Mount();
        try
        {
            var session = store.NewSession();
            session.Items.Value = UserItems("stream-msg", 150);
            Frames(root, 4);
            var pane = Pane(root, "stream-msg-150");
            Assert.True(Click(root, Assert.Single(ByClass(pane, "chat-load-older"))));
            pane = Pane(root, "stream-msg-150");
            Assert.Equal(120, ByClass(pane, "msg-user").Count);

            session.Items.Value = [.. session.Items.Value, ChatItem.User("stream-new-id", "stream-msg-new")];
            Frames(root, 4);
            pane = Pane(root, "stream-msg-new");
            Assert.Equal(120, ByClass(pane, "msg-user").Count);
            Assert.Contains("stream-msg-new", TreeText(pane));
            Assert.Contains("stream-msg-150", TreeText(pane));
            Assert.DoesNotContain("stream-msg-031", TreeText(pane));
            Assert.Contains("31", Assert.Single(ByClass(pane, "chat-load-older")).TextContent);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void ChatPane_LoadOlder_PreservesScrollAnchor_AndDoesNotForceEnd()
    {
        var (root, store) = Mount(withLayout: true);
        try
        {
            var session = store.NewSession();
            session.Items.Value = UserItems("scroll-msg", 150);
            Frames(root, 8);

            var pane = Pane(root, "scroll-msg-150");
            var transcript = Assert.Single(ByClass(pane, "chat-transcript"));
            var controller = transcript.ScrollController;
            Assert.NotNull(controller);
            Assert.True(controller!.ContentSize.Height > controller.ViewportSize.Height);
            controller.JumpTo(0, 0);
            Frames(root, 2);
            double beforeOffset = controller.OffsetY;
            double beforeHeight = controller.ContentSize.Height;

            pane = Pane(root, "scroll-msg-150");
            Assert.True(Click(root, Assert.Single(ByClass(pane, "chat-load-older"))));
            Frames(root, 4);
            pane = Pane(root, "scroll-msg-150");
            transcript = Assert.Single(ByClass(pane, "chat-transcript"));
            controller = transcript.ScrollController;
            Assert.NotNull(controller);
            double maxY = Math.Max(0, controller!.ContentSize.Height - controller.ViewportSize.Height);
            double added = Math.Max(0, controller.ContentSize.Height - beforeHeight);
            Assert.True(added > 0);
            Assert.InRange(controller.OffsetY, Math.Max(0, beforeOffset + added - 2), Math.Max(0, beforeOffset + added + 2));
            Assert.True(controller.OffsetY < maxY - 2, $"expected anchor not forced to end: offset={controller.OffsetY}, max={maxY}");
        }
        finally
        {
            store.Dispose();
        }
    }

    static string LongText(char head, char tail, int headLen = 800, int tailLen = 5000) =>
        new string(head, headLen) + new string(tail, tailLen);

    [Fact]
    public void ToolCard_LongOutput_CollapsesByDefault_ExpandsAndCollapses()
    {
        var (root, store) = Mount();
        try
        {
            var session = store.NewSession();
            string output = LongText('A', 'B');
            session.Items.Value =
            [
                new ChatItem("tool-long-out", ItemKind.Tool, Tool: "shell", ToolTitle: "run-long-output", Output: output),
                new ChatItem("tool-short-out", ItemKind.Tool, Tool: "shell", ToolTitle: "run-short-output", Output: "short output"),
                new ChatItem("tool-long-out-2", ItemKind.Tool, Tool: "shell", ToolTitle: "run-long-output-2", Output: LongText('C', 'D')),
            ];
            Frames(root, 4);

            var pane = Pane(root, "run-long-output");
            var cards = ByClass(pane, "tool-card");
            var longCard = cards.First(c => TreeText(c).Contains("run-long-output", StringComparison.Ordinal));
            var otherCard = cards.First(c => TreeText(c).Contains("run-long-output-2", StringComparison.Ordinal));
            var shortCard = cards.First(c => TreeText(c).Contains("run-short-output", StringComparison.Ordinal));

            // v3.1: 整张工具卡片默认折叠，正文（Diff / 命令 / 输出）不渲染。
            Assert.Contains("is-collapsed", longCard.Classes);
            Assert.Empty(ByClass(longCard, "tool-out-text"));
            Assert.Empty(ByClass(longCard, "tool-expand-btn"));
            var toggle = Assert.Single(ByClass(longCard, "tool-card-toggle"));
            Assert.Equal("false", toggle.GetAttribute("aria-expanded"));
            Assert.Empty(ByClass(otherCard, "tool-out-text"));
            Assert.Empty(ByClass(shortCard, "tool-out-text"));
            Assert.Empty(ByClass(shortCard, "tool-expand-btn"));

            Assert.True(Click(root, toggle));
            pane = Pane(root, "run-long-output");
            longCard = ByClass(pane, "tool-card").First(c => TreeText(c).Contains("run-long-output", StringComparison.Ordinal));
            otherCard = ByClass(pane, "tool-card").First(c => TreeText(c).Contains("run-long-output-2", StringComparison.Ordinal));
            shortCard = ByClass(pane, "tool-card").First(c => TreeText(c).Contains("run-short-output", StringComparison.Ordinal));
            Assert.Contains("is-expanded", longCard.Classes);
            toggle = Assert.Single(ByClass(longCard, "tool-card-toggle"));
            Assert.Equal("true", toggle.GetAttribute("aria-expanded"));
            var text = Assert.Single(ByClass(longCard, "tool-out-text"));
            Assert.Equal(ChatViewWindow.PreviewChars, text.TextContent.Length);
            Assert.DoesNotContain(new string('B', 64), TreeText(longCard));
            Assert.Contains("5000", TreeText(longCard));
            var expand = Assert.Single(ByClass(longCard, "tool-expand-btn"));
            Assert.Contains("展开", expand.TextContent);
            Assert.Equal("false", expand.GetAttribute("aria-expanded"));
            Assert.Empty(ByClass(otherCard, "tool-out-text"));
            Assert.Empty(ByClass(shortCard, "tool-out-text"));

            Assert.True(Click(root, expand));
            pane = Pane(root, "run-long-output");
            longCard = ByClass(pane, "tool-card").First(c => TreeText(c).Contains("run-long-output", StringComparison.Ordinal));
            otherCard = ByClass(pane, "tool-card").First(c => TreeText(c).Contains("run-long-output-2", StringComparison.Ordinal));
            text = Assert.Single(ByClass(longCard, "tool-out-text"));
            Assert.Equal(output.Length, text.TextContent.Length);
            Assert.Contains(new string('B', 64), text.TextContent);
            expand = Assert.Single(ByClass(longCard, "tool-expand-btn"));
            Assert.Contains("收起", expand.TextContent);
            Assert.Equal("true", expand.GetAttribute("aria-expanded"));
            Assert.Empty(ByClass(otherCard, "tool-out-text"));

            Assert.True(Click(root, expand));
            pane = Pane(root, "run-long-output");
            longCard = ByClass(pane, "tool-card").First(c => TreeText(c).Contains("run-long-output", StringComparison.Ordinal));
            text = Assert.Single(ByClass(longCard, "tool-out-text"));
            Assert.Equal(ChatViewWindow.PreviewChars, text.TextContent.Length);
            expand = Assert.Single(ByClass(longCard, "tool-expand-btn"));
            Assert.Contains("展开", expand.TextContent);
            Assert.Equal("false", expand.GetAttribute("aria-expanded"));

            // 点击 header 收起整张卡片后正文不再渲染；再次点击可重新展开。
            toggle = Assert.Single(ByClass(longCard, "tool-card-toggle"));
            Assert.True(Click(root, toggle));
            pane = Pane(root, "run-long-output");
            longCard = ByClass(pane, "tool-card").First(c => TreeText(c).Contains("run-long-output", StringComparison.Ordinal));
            Assert.Contains("is-collapsed", longCard.Classes);
            Assert.Empty(ByClass(longCard, "tool-out-text"));
            Assert.True(Click(root, Assert.Single(ByClass(longCard, "tool-card-toggle"))));
            pane = Pane(root, "run-long-output");
            longCard = ByClass(pane, "tool-card").First(c => TreeText(c).Contains("run-long-output", StringComparison.Ordinal));
            Assert.Contains("is-expanded", longCard.Classes);
            Assert.Equal(ChatViewWindow.PreviewChars, Assert.Single(ByClass(longCard, "tool-out-text")).TextContent.Length);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void ToolCard_LongInput_CollapsesIndependentlyFromOutput()
    {
        var (root, store) = Mount();
        try
        {
            var session = store.NewSession();
            string input = LongText('I', 'J');
            session.Items.Value =
            [
                new ChatItem("tool-input-long", ItemKind.Tool, Tool: "todo", ToolTitle: "todo-long", Input: input, Output: "done"),
            ];
            Frames(root, 4);

            var pane = Pane(root, "todo-long");
            var card = Assert.Single(ByClass(pane, "tool-card"));
            Assert.Empty(ByClass(card, "tool-input-text"));
            Assert.Empty(ByClass(card, "tool-out-text"));
            Assert.True(Click(root, Assert.Single(ByClass(card, "tool-card-toggle"))));
            pane = Pane(root, "todo-long");
            card = Assert.Single(ByClass(pane, "tool-card"));
            var inputText = Assert.Single(ByClass(card, "tool-input-text"));
            Assert.Equal(ChatViewWindow.PreviewChars, inputText.TextContent.Length);
            Assert.Equal("done", Assert.Single(ByClass(card, "tool-out-text")).TextContent.Trim());
            var expand = Assert.Single(ByClass(card, "tool-expand-btn"));
            Assert.Contains("展开", expand.TextContent);

            Assert.True(Click(root, expand));
            pane = Pane(root, "todo-long");
            card = Assert.Single(ByClass(pane, "tool-card"));
            Assert.Equal(input.Length, Assert.Single(ByClass(card, "tool-input-text")).TextContent.Length);
            Assert.Contains("收起", Assert.Single(ByClass(card, "tool-expand-btn")).TextContent);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void ToolCard_StreamingGrowth_PreservesExpandedState_AndRemovedItemClearsState()
    {
        var (root, store) = Mount();
        try
        {
            var session = store.NewSession();
            var first = new ChatItem("tool-stream", ItemKind.Tool, Tool: "shell", ToolTitle: "run-stream", Output: LongText('A', 'B'));
            session.Items.Value = [first];
            Frames(root, 4);

            var pane = Pane(root, "run-stream");
            var card = Assert.Single(ByClass(pane, "tool-card"));
            Assert.Contains("is-collapsed", card.Classes);
            Assert.Empty(ByClass(card, "tool-out-text"));
            Assert.True(Click(root, Assert.Single(ByClass(card, "tool-card-toggle"))));
            pane = Pane(root, "run-stream");
            card = Assert.Single(ByClass(pane, "tool-card"));
            Assert.Equal(ChatViewWindow.PreviewChars, Assert.Single(ByClass(card, "tool-out-text")).TextContent.Length);
            Assert.True(Click(root, Assert.Single(ByClass(card, "tool-expand-btn"))));

            string grown = LongText('A', 'B') + "TAIL-MARKER";
            session.Items.Value = [first with { Output = grown }];
            Frames(root, 4);
            pane = Pane(root, "run-stream");
            card = Assert.Single(ByClass(pane, "tool-card"));
            Assert.Contains("is-expanded", card.Classes);
            Assert.Contains("TAIL-MARKER", Assert.Single(ByClass(card, "tool-out-text")).TextContent);
            Assert.Contains("收起", Assert.Single(ByClass(card, "tool-expand-btn")).TextContent);

            session.Items.Value = Array.Empty<ChatItem>();
            Frames(root, 4);
            session.Items.Value = [first];
            Frames(root, 4);
            pane = Pane(root, "run-stream");
            card = Assert.Single(ByClass(pane, "tool-card"));
            Assert.Contains("is-collapsed", card.Classes);
            Assert.Empty(ByClass(card, "tool-out-text"));
            Assert.True(Click(root, Assert.Single(ByClass(card, "tool-card-toggle"))));
            pane = Pane(root, "run-stream");
            card = Assert.Single(ByClass(pane, "tool-card"));
            Assert.Equal(ChatViewWindow.PreviewChars, Assert.Single(ByClass(card, "tool-out-text")).TextContent.Length);
            Assert.Contains("展开", Assert.Single(ByClass(card, "tool-expand-btn")).TextContent);
        }
        finally
        {
            store.Dispose();
        }
    }
}
