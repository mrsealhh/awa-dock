using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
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

public sealed class ChatV31CopyMenuTests
{
    sealed class ClipHost : IHostServices, ITextClipboardHost
    {
        readonly DemoHostServices _inner = new("Headless") { SeedDemoData = false };
        public bool Ok { get; set; } = true;
        public string? LastText { get; private set; }
        public List<string> Copied { get; } = new();
        public List<string> OpenedUrls { get; } = new();

        public string HostName => "FakeDesktop";
        public bool CanRunProcesses => true;
        public string DefaultWorkspace => @"C:\fake\ws";

        public IReadOnlyList<BackendInfo> DetectBackends() =>
        [
            new(AgentEventParser.BackendOpenCode, "OpenCode", "ACP Agent", "opencode", "opencode acp", true, "opencode 2.6.6"),
        ];

        public Task<bool> SetTextAsync(string text)
        {
            LastText = text;
            Copied.Add(text);
            return Task.FromResult(Ok);
        }

        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct) =>
            Task.CompletedTask;
        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) =>
            Task.FromResult(new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "unsupported"));
        public Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct) => _inner.RunShellAsync(command, cwd, onLine, ct);
        public Task<string?> PickFolderAsync() => _inner.PickFolderAsync();
        public Task OpenUrlAsync(string url)
        {
            OpenedUrls.Add(url);
            return Task.CompletedTask;
        }
        public void AttachPlatform(PlatformServices platform) { }
        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) => _inner.ListWorkspaceFilesAsync(workspace, ct);
        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) => _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);
        public bool SupportsAutoUpdate => false;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct) => Task.FromResult(new UpdateCheckResult(false, false, null, "unsupported"));
        public Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct) => Task.FromResult(new UpdateDownloadResult(false, string.Empty, string.Empty, "unsupported"));
        public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) => Task.FromResult(false);
        public void ExitForRestart() { }
    }

    static (UIRoot Root, AppStore Store, ClipHost Host, ChatSession Session) Mount(params ChatItem[] items)
    {
        var host = new ClipHost();
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, host);
        store.SkipOnboarding();
        var pipeline = new RenderPipeline(new TestTextEngine()) { IncludeAppStyleSheets = true };
        pipeline.SetViewport(new Size(1200, 820), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(new MainView { Store = store });
        Frames(root, 6);
        var session = store.NewSession();
        session.Title.Value = "复制菜单测试";
        session.Items.Value = items;
        Frames(root, 5);
        return (root, store, host, session);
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

    static Element Pane(UIRoot root, string marker)
    {
        foreach (var pane in ByClass(root.RootElement, "chat-pane"))
        {
            if (TreeText(pane).Contains(marker, StringComparison.Ordinal)) return pane;
        }
        throw new Xunit.Sdk.XunitException("Chat pane containing marker not found: " + marker);
    }

    static bool Click(UIRoot root, Element el)
    {
        bool ok = root.Input.DispatchClick(el);
        Frames(root, 4);
        return ok;
    }

    static (float X, float Y) Center(Element el)
    {
        var box = el.GetBoundingClientRect();
        return ((float)(box.Left + Math.Max(1, box.Width) / 2), (float)(box.Top + Math.Max(1, box.Height) / 2));
    }

    static void PointerDown(UIRoot root, Element el, PointerButtons button)
    {
        var (x, y) = Center(el);
        var buttons = button;
        var raw = new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, new Point(x, y),
            button, buttons, KeyModifiers.None, TimeSpan.Zero);
        root.Input.DispatchPointer(in raw);
        Frames(root, 4);
        var up = new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, new Point(x, y),
            button, PointerButtons.None, KeyModifiers.None, TimeSpan.Zero);
        root.Input.DispatchPointer(in up);
        Frames(root, 2);
    }

    static void RightClick(UIRoot root, Element el) => PointerDown(root, el, PointerButtons.Right);

    static void LeftPointerDown(UIRoot root, Element el) => PointerDown(root, el, PointerButtons.Left);

    static void PressEscape(UIRoot root)
    {
        var raw = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Escape, KeyModifiers.None, false, 0, TimeSpan.Zero, "Escape");
        root.Input.DispatchKey(in raw, "Escape");
        Frames(root, 4);
    }

    static Element ContextMenu(UIRoot root) => Assert.Single(ByClass(root.RootElement, "chat-context-menu"));

    // ---------------------------------------------------------------- markdown links / context menu

    [Fact]
    public void MarkdownLink_RightClick_CopiesLink_OpensLink_AndPrioritizesAddress()
    {
        const string text = "Read [docs](https://example.com/docs) and https://bare.example/path).";
        var (root, store, host, _) = Mount(ChatItem.Assistant("a-link", text));
        try
        {
            var pane = Pane(root, "Read");
            var links = ByClass(pane, "md-link");
            Assert.Equal(2, links.Count);
            Assert.Equal("docs", links[0].TextContent.Trim());
            Assert.Equal("link", links[0].GetAttribute("role"));
            Assert.Equal("https://example.com/docs", links[0].GetAttribute("title"));
            Assert.Equal("https://bare.example/path", links[1].GetAttribute("title"));
            Assert.Equal("https://bare.example/path", links[1].TextContent.Trim());

            Assert.True(Click(root, links[0]));
            Assert.Contains("https://example.com/docs", host.OpenedUrls);

            // 右键点在 Markdown 链接上：优先显示该链接，可复制 / 打开。
            RightClick(root, links[0]);
            var menu = ContextMenu(root);
            Assert.NotNull(Assert.Single(ByClass(menu, "chat-context-copy-link")));
            Assert.NotNull(Assert.Single(ByClass(menu, "chat-context-open-link")));
            Assert.NotNull(Assert.Single(ByClass(menu, "chat-context-copy-message")));
            var addresses = ByClass(menu, "chat-context-address");
            Assert.Equal(2, addresses.Count);
            Assert.Contains("https://example.com/docs", TreeText(addresses[0]));
            Assert.Contains("https://bare.example/path", TreeText(addresses[1]));

            Assert.True(Click(root, Assert.Single(ByClass(menu, "chat-context-copy-link"))));
            Assert.Equal("https://example.com/docs", host.LastText);
            Assert.Equal(store.T("chat.copy.ok"), store.Toast.Value);
            Assert.Equal("ok", store.ToastKind.Value);
            Assert.Empty(ByClass(root.RootElement, "chat-context-menu"));

            host.OpenedUrls.Clear();
            RightClick(root, links[0]);
            menu = ContextMenu(root);
            Assert.True(Click(root, Assert.Single(ByClass(menu, "chat-context-open-link"))));
            Assert.Contains("https://example.com/docs", host.OpenedUrls);
            Assert.Empty(ByClass(root.RootElement, "chat-context-menu"));

            // 右键点在裸 URL 链接上：地址列表首项切换为该链接，点击行复制。
            RightClick(root, links[1]);
            menu = ContextMenu(root);
            addresses = ByClass(menu, "chat-context-address");
            Assert.Contains("https://bare.example/path", TreeText(addresses[0]));
            Assert.True(Click(root, addresses[0]));
            Assert.Equal("https://bare.example/path", host.LastText);

            // 地址行右侧打开按钮：仅 http 链接可打开，不误触发复制。
            host.Copied.Clear();
            RightClick(root, links[0]);
            menu = ContextMenu(root);
            addresses = ByClass(menu, "chat-context-address");
            Assert.True(Click(root, Assert.Single(ByClass(addresses[0], "chat-context-address-open"))));
            Assert.Contains("https://example.com/docs", host.OpenedUrls);
            Assert.Empty(host.Copied);
            Assert.Empty(ByClass(root.RootElement, "chat-context-menu"));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void CodeBlock_RightClick_CopiesCode_AndMessage()
    {
        const string code = "var x = 1;\nConsole.WriteLine(x);";
        const string text = "Before\n```csharp\n" + code + "\n```\nAfter";
        var (root, store, host, _) = Mount(ChatItem.Assistant("a-code", text));
        try
        {
            var pane = Pane(root, "Before");
            var pre = Assert.Single(ByClass(pane, "md-pre"));
            RightClick(root, pre);
            var menu = ContextMenu(root);
            Assert.NotNull(Assert.Single(ByClass(menu, "chat-context-copy-code")));
            Assert.True(Click(root, Assert.Single(ByClass(menu, "chat-context-copy-code"))));
            Assert.Equal(code, host.LastText);
            Assert.Equal(store.T("chat.copy.ok"), store.Toast.Value);

            var bar = Assert.Single(ByClass(pane, "md-code-bar"));
            RightClick(root, bar);
            menu = ContextMenu(root);
            Assert.True(Click(root, Assert.Single(ByClass(menu, "chat-context-copy-code"))));
            Assert.Equal(code, host.LastText);

            var paragraph = ByClass(pane, "md-p").First();
            RightClick(root, paragraph);
            menu = ContextMenu(root);
            Assert.Empty(ByClass(menu, "chat-context-copy-code"));
            Assert.True(Click(root, Assert.Single(ByClass(menu, "chat-context-copy-message"))));
            Assert.Equal(text, host.LastText);
        }
        finally
        {
            store.Dispose();
        }
    }

    // ---------------------------------------------------------------- address extraction / message copy

    [Fact]
    public void UserMessage_RightClick_ShowsAddresses_CopiesAddressAndWholeMessage_SingleBareUrlCopiesLink()
    {
        const string message = """See https://example.com/a, mailto:team@example.com, C:\work\proj\file.cs and \\server\share\dir and /usr/local/bin/dotnet.""";
        var (root, store, host, session) = Mount(ChatItem.User("u-addr", message));
        try
        {
            var pane = Pane(root, "See https://example.com/a");
            var userText = Assert.Single(ByClass(pane, "msg-user-text"));
            RightClick(root, userText);
            var menu = ContextMenu(root);
            var addresses = ByClass(menu, "chat-context-address");
            Assert.Equal(5, addresses.Count);
            Assert.Empty(ByClass(menu, "chat-context-copy-link"));
            string addressText = TreeText(menu);
            Assert.Contains("https://example.com/a", addressText);
            Assert.Contains("mailto:team@example.com", addressText);
            Assert.Contains(@"C:\work\proj\file.cs", addressText);
            Assert.Contains(@"\\server\share\dir", addressText);
            Assert.Contains("/usr/local/bin/dotnet", addressText);

            var mailtoRow = addresses.First(a => TreeText(a).Contains("mailto:team@example.com", StringComparison.Ordinal));
            Assert.True(Click(root, mailtoRow));
            Assert.Equal("mailto:team@example.com", host.LastText);
            Assert.Equal(store.T("chat.copy.ok"), store.Toast.Value);

            RightClick(root, userText);
            menu = ContextMenu(root);
            addresses = ByClass(menu, "chat-context-address");
            var pathRow = addresses.First(a => TreeText(a).Contains(@"C:\work\proj\file.cs", StringComparison.Ordinal));
            Assert.True(Click(root, pathRow));
            Assert.Equal(@"C:\work\proj\file.cs", host.LastText);

            RightClick(root, userText);
            menu = ContextMenu(root);
            Assert.True(Click(root, Assert.Single(ByClass(menu, "chat-context-copy-message"))));
            Assert.Equal(message, host.LastText);
            Assert.Equal(store.T("chat.copy.ok"), store.Toast.Value);

            // 单条裸 URL 用户消息：可直接复制链接，也出现在地址列表。
            const string single = "open https://only.example/x now";
            session.Items.Value = [ChatItem.User("u-single", single)];
            Frames(root, 4);
            pane = Pane(root, "open https://only.example/x now");
            userText = Assert.Single(ByClass(pane, "msg-user-text"));
            RightClick(root, userText);
            menu = ContextMenu(root);
            Assert.NotNull(Assert.Single(ByClass(menu, "chat-context-copy-link")));
            Assert.Single(ByClass(menu, "chat-context-address"));
            Assert.True(Click(root, Assert.Single(ByClass(menu, "chat-context-copy-link"))));
            Assert.Equal("https://only.example/x", host.LastText);

            // 剪贴板失败时给出明确警告。
            host.Ok = false;
            RightClick(root, userText);
            menu = ContextMenu(root);
            Assert.True(Click(root, Assert.Single(ByClass(menu, "chat-context-copy-message"))));
            Assert.Equal(store.T("chat.copy.fail"), store.Toast.Value);
            Assert.Equal("warn", store.ToastKind.Value);
            Assert.Empty(ByClass(root.RootElement, "chat-context-menu"));
        }
        finally
        {
            store.Dispose();
        }
    }

    // ---------------------------------------------------------------- selection + menu close behaviors

    [Fact]
    public void Selection_CopySelectedContent_AndMessagesAreSelectableText()
    {
        var (root, store, host, _) = Mount(
            ChatItem.User("u-sel", "copy-select-marker"),
            ChatItem.Assistant("a-sel", "markdown-selectable"));
        try
        {
            var pane = Pane(root, "copy-select-marker");
            var userText = Assert.Single(ByClass(pane, "msg-user-text"));
            Assert.True(root.Selection.Select(userText, 0, 4));
            Assert.Equal("copy", root.Selection.SelectedText);

            var mdSpan = ByClass(pane, "md-span").First();
            Assert.True(root.Selection.Select(mdSpan, 0, 8));
            Assert.Equal("markdown", root.Selection.SelectedText);

            Assert.True(root.Selection.Select(userText, 0, 4));
            RightClick(root, userText);
            var menu = ContextMenu(root);
            Assert.NotNull(Assert.Single(ByClass(menu, "chat-context-copy-selection")));
            Assert.True(Click(root, Assert.Single(ByClass(menu, "chat-context-copy-selection"))));
            Assert.Equal("copy", host.LastText);
            Assert.Equal(store.T("chat.copy.ok"), store.Toast.Value);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void ContextMenu_ClosesOnOutsidePointerAndEscape_AndWorksForThinkingAndToolText()
    {
        var thinking = ChatItem.Thinking("t-1", "thinking text hidden");
        var tool = new ChatItem("tool-1", ItemKind.Tool, Tool: "shell", ToolTitle: "dotnet test --nologo",
            Output: "all tests passed", Status: ToolState.Done);
        var (root, store, host, _) = Mount(ChatItem.User("u-menu", "menu-open-marker"), thinking, tool);
        try
        {
            var pane = Pane(root, "menu-open-marker");
            var userText = Assert.Single(ByClass(pane, "msg-user-text"));

            RightClick(root, userText);
            Assert.Single(ByClass(root.RootElement, "chat-context-menu"));
            var meta = ByClass(pane, "chat-meta").First();
            LeftPointerDown(root, meta);
            Assert.Empty(ByClass(root.RootElement, "chat-context-menu"));

            RightClick(root, userText);
            Assert.Single(ByClass(root.RootElement, "chat-context-menu"));
            PressEscape(root);
            Assert.Empty(ByClass(root.RootElement, "chat-context-menu"));

            // 展开思考过程后右键文本：复制整条思考内容。
            pane = Pane(root, "menu-open-marker");
            Assert.True(Click(root, Assert.Single(ByClass(pane, "msg-thinking-toggle"))));
            pane = Pane(root, "menu-open-marker");
            var thinkingText = Assert.Single(ByClass(pane, "msg-thinking-text"));
            RightClick(root, thinkingText);
            var menu = ContextMenu(root);
            Assert.True(Click(root, Assert.Single(ByClass(menu, "chat-context-copy-message"))));
            Assert.Equal("thinking text hidden", host.LastText);

            // 展开工具卡片后右键输出文本：复制整条工具消息包含输出。
            pane = Pane(root, "menu-open-marker");
            var shellCard = ByClass(pane, "tool-card").First(c => TreeText(c).Contains("dotnet test --nologo", StringComparison.Ordinal));
            Assert.True(Click(root, Assert.Single(ByClass(shellCard, "tool-card-toggle"))));
            pane = Pane(root, "menu-open-marker");
            var toolOutput = Assert.Single(ByClass(pane, "tool-out-text"));
            RightClick(root, toolOutput);
            menu = ContextMenu(root);
            Assert.True(Click(root, Assert.Single(ByClass(menu, "chat-context-copy-message"))));
            Assert.Contains("dotnet test --nologo", host.LastText);
            Assert.Contains("all tests passed", host.LastText);
        }
        finally
        {
            store.Dispose();
        }
    }
}
