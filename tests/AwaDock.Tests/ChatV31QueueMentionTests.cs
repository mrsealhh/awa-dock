using System;
using System.Collections.Generic;
using System.Diagnostics;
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

public sealed class ChatV31QueueMentionTests
{
    sealed class QueueHost : IHostServices
    {
        readonly DemoHostServices _inner = new("Headless") { SeedDemoData = false };
        public Func<AgentRunRequest, Action<AgentEvent>, CancellationToken, Task>? Handler { get; set; }
        public List<string> Prompts { get; } = new();

        public string HostName => "FakeDesktop";
        public bool CanRunProcesses => true;
        public string DefaultWorkspace => @"C:\fake\ws";

        public IReadOnlyList<BackendInfo> DetectBackends() =>
        [
            new(AgentEventParser.BackendOpenCode, "OpenCode", "ACP Agent", "opencode", "opencode acp", true, "opencode 2.6.6"),
        ];

        public Task RunAgentAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct)
        {
            lock (Prompts) Prompts.Add(request.Prompt);
            if (Handler is not null) return Handler(request, onEvent, ct);
            onEvent(new AgentEvent(AgentEventKind.Text, Text: "reply:" + request.Prompt));
            onEvent(new AgentEvent(AgentEventKind.Done, Text: "reply:" + request.Prompt));
            return Task.CompletedTask;
        }

        public Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct) =>
            Task.FromResult(new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "unsupported"));
        public Task<string> RunShellAsync(string command, string cwd, Action<string>? onLine, CancellationToken ct) => _inner.RunShellAsync(command, cwd, onLine, ct);
        public Task<string?> PickFolderAsync() => _inner.PickFolderAsync();
        public Task OpenUrlAsync(string url) => Task.CompletedTask;
        public void AttachPlatform(PlatformServices platform) { }
        public Task<IReadOnlyList<WorkspaceFileEntry>> ListWorkspaceFilesAsync(string workspace, CancellationToken ct) => _inner.ListWorkspaceFilesAsync(workspace, ct);
        public Task<WorkspaceFileContent> ReadWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct) => _inner.ReadWorkspaceFileAsync(workspace, relativePath, ct);
        public bool SupportsAutoUpdate => false;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct) => Task.FromResult(new UpdateCheckResult(false, false, null, "unsupported"));
        public Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct) => Task.FromResult(new UpdateDownloadResult(false, string.Empty, string.Empty, "unsupported"));
        public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct) => Task.FromResult(false);
        public void ExitForRestart() { }
    }

    static (AppStore Store, ChatSession Session, QueueHost Host) Make()
    {
        var host = new QueueHost();
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, host);
        store.SkipOnboarding();
        var session = store.NewSession();
        return (store, session, host);
    }

    static TaskCompletionSource<bool>[] Gated(QueueHost host, int count)
    {
        var gates = Enumerable.Range(0, count)
            .Select(_ => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously))
            .ToArray();
        int calls = 0;
        host.Handler = async (request, onEvent, ct) =>
        {
            int idx = Interlocked.Increment(ref calls) - 1;
            if (idx >= gates.Length) throw new InvalidOperationException("unexpected turn: " + request.Prompt);
            using var reg = ct.Register(() => gates[idx].TrySetCanceled(ct));
            await gates[idx].Task.ConfigureAwait(false);
            onEvent(new AgentEvent(AgentEventKind.Text, Text: "reply:" + request.Prompt));
            onEvent(new AgentEvent(AgentEventKind.Done, Text: "reply:" + request.Prompt));
        };
        return gates;
    }

    static void WaitUntil(Func<bool> condition, int timeoutMs = 4000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            Thread.Sleep(10);
        Assert.True(condition(), "condition not met within timeout");
    }

    static (UIRoot Root, MainView View) Mount(AppStore store)
    {
        var root = new UIRoot();
        var view = new MainView { Store = store };
        root.Mount(view);
        Frames(root, 6);
        return (root, view);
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

    static InputElement TypeComposer(UIRoot root, Element pane, string text)
    {
        var composer = Assert.IsType<InputElement>(Assert.Single(ByClass(pane, "composer-text")));
        Assert.True(composer.Focus());
        Frames(root, 1);
        composer.SelectAll();
        root.Input.DispatchTextInput(text);
        Frames(root, 3);
        return composer;
    }

    static void PressKey(UIRoot root, PhysicalKey key, string logical)
    {
        var ev = new RawKeyEvent(RawKeyEventType.Down, key, KeyModifiers.None, false, 0, TimeSpan.Zero, logical);
        root.Input.DispatchKey(in ev, logical);
        Frames(root, 4);
    }

    // ---------------------------------------------------------------- queue store lifecycle

    [Fact]
    public void Send_WhileRunning_QueuesAndAutoAdvancesFifo_OnlyAppendingUserBubbleWhenTurnStarts()
    {
        var (store, session, host) = Make();
        try
        {
            var gates = Gated(host, 3);
            store.Send(session, "first");
            WaitUntil(() => host.Prompts.Count == 1);
            Assert.Equal(SessionStatus.Running, session.Status.Value);

            store.Send(session, "second");
            store.Send(session, "third");

            Assert.Equal(2, session.QueuedMessages.Value.Count);
            Assert.Equal(["second", "third"], session.QueuedMessages.Value.Select(q => q.Text).ToArray());
            Assert.Equal(1, host.Prompts.Count);
            Assert.Equal(["first"], session.Items.Value.Where(i => i.Kind == ItemKind.User).Select(i => i.Text).ToArray());
            Assert.Equal(store.T("chat.queue.added"), store.Toast.Value);

            gates[0].SetResult(true);
            WaitUntil(() => host.Prompts.Count == 2);
            Assert.Equal(["first", "second"], session.Items.Value.Where(i => i.Kind == ItemKind.User).Select(i => i.Text).ToArray());
            Assert.Single(session.QueuedMessages.Value);
            Assert.Equal("third", session.QueuedMessages.Value[0].Text);

            gates[1].SetResult(true);
            WaitUntil(() => host.Prompts.Count == 3);
            Assert.Equal(["first", "second", "third"], session.Items.Value.Where(i => i.Kind == ItemKind.User).Select(i => i.Text).ToArray());
            Assert.Empty(session.QueuedMessages.Value);

            gates[2].SetResult(true);
            WaitUntil(() => session.Status.Value == SessionStatus.Done && host.Prompts.Count == 3);
            Assert.Equal(["first", "second", "third"], host.Prompts.ToArray());
            Assert.Equal(3, session.Items.Value.Count(i => i.Kind == ItemKind.User));
            Assert.All(session.Items.Value.Where(i => i.Kind == ItemKind.Assistant), a => Assert.StartsWith("reply:", a.Text));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void Stop_ClearsQueue_AndCancelledTurnDoesNotStartQueuedMessage()
    {
        var (store, session, host) = Make();
        try
        {
            var gates = Gated(host, 2);
            store.Send(session, "first");
            WaitUntil(() => host.Prompts.Count == 1);
            store.Send(session, "queued-message");
            Assert.Single(session.QueuedMessages.Value);

            store.Stop(session);
            Assert.Empty(session.QueuedMessages.Value);
            WaitUntil(() => session.Status.Value == SessionStatus.Idle);
            Assert.Equal(1, host.Prompts.Count);
            Assert.Equal(["first"], session.Items.Value.Where(i => i.Kind == ItemKind.User).Select(i => i.Text).ToArray());
            Assert.Empty(session.QueuedMessages.Value);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void Queue_RemoveClearArchiveDeleteAndDispose_AllCleanUp()
    {
        var (store, session, _) = Make();
        try
        {
            var q1 = store.EnqueueMessage(session, "one");
            var q2 = store.EnqueueMessage(session, "two");
            var q3 = store.EnqueueMessage(session, "three");
            Assert.Equal(3, session.QueuedMessages.Value.Count);
            Assert.True(store.RemoveQueuedMessage(session, q2.Id));
            Assert.False(store.RemoveQueuedMessage(session, "missing"));
            Assert.Equal(["one", "three"], session.QueuedMessages.Value.Select(q => q.Text).ToArray());
            store.ClearQueuedMessages(session);
            Assert.Empty(session.QueuedMessages.Value);

            var archived = store.NewSession();
            store.EnqueueMessage(archived, "a");
            store.EnqueueMessage(archived, "b");
            Assert.True(store.ArchiveSession(archived.Id));
            Assert.Empty(archived.QueuedMessages.Value);

            var deleted = store.NewSession();
            store.EnqueueMessage(deleted, "c");
            Assert.True(store.DeleteSession(deleted.Id));
            Assert.Empty(deleted.QueuedMessages.Value);

            store.EnqueueMessage(session, "before dispose");
            Assert.Single(session.QueuedMessages.Value);
            store.Dispose();
            Assert.Empty(session.QueuedMessages.Value);
        }
        finally
        {
            store.Dispose();
        }
    }

    // ---------------------------------------------------------------- mention candidates / routing

    [Fact]
    public void MentionCandidates_ExcludeCurrentAndArchived_FilterAndSortRunningFirst()
    {
        var (store, current, _) = Make();
        try
        {
            current.Title.Value = "当前会话";
            current.Workspace.Value = @"C:\work\proj-current";

            var running = store.NewSession();
            running.Title.Value = "运行中的前端";
            running.Workspace.Value = @"C:\work\proj-running";
            running.Status.Value = SessionStatus.Running;
            store.EnqueueMessage(running, "waiting");

            var idle = store.NewSession();
            idle.Title.Value = "空闲后端";
            idle.Workspace.Value = @"C:\work\proj-idle";
            idle.BackendLabel.Value = "Claude Code";

            var archived = store.NewSession();
            archived.Title.Value = "归档会话";
            archived.Archived.Value = true;

            var all = store.SessionMentionCandidates(current.Id, "");
            Assert.Equal(2, all.Count);
            Assert.Equal(running.Id, all[0].SessionId);
            Assert.True(all[0].Running);
            Assert.Equal("运行中的前端", all[0].Title);
            Assert.Equal("proj-running", all[0].Project);
            Assert.Equal("OpenCode", all[0].BackendLabel);
            Assert.Equal(1, all[0].QueuedCount);
            Assert.Equal(idle.Id, all[1].SessionId);
            Assert.False(all[1].Running);
            Assert.Equal("proj-idle", all[1].Project);
            Assert.DoesNotContain(all, c => c.SessionId == current.Id || c.SessionId == archived.Id);

            Assert.Equal(running.Id, Assert.Single(store.SessionMentionCandidates(current.Id, "前端")).SessionId);
            Assert.Equal(idle.Id, Assert.Single(store.SessionMentionCandidates(current.Id, "proj-idle")).SessionId);
            Assert.Equal(idle.Id, Assert.Single(store.SessionMentionCandidates(current.Id, "@claude")).SessionId);
            Assert.Equal(running.Id, Assert.Single(store.SessionMentionCandidates(current.Id, running.Id)).SessionId);
            Assert.Empty(store.SessionMentionCandidates(current.Id, "no-such-session"));

            // Running 会话磁盘顺序在后时也排在前面。
            var laterRunning = store.NewSession();
            laterRunning.Title.Value = "后来的运行会话";
            laterRunning.Status.Value = SessionStatus.Running;
            var ordered = store.SessionMentionCandidates(current.Id, "");
            int laterIdx = ordered.ToList().FindIndex(c => c.SessionId == laterRunning.Id);
            int idleIdx = ordered.ToList().FindIndex(c => c.SessionId == idle.Id);
            Assert.True(laterIdx >= 0 && idleIdx >= 0 && laterIdx < idleIdx);
            Assert.All(ordered.Take(2), c => Assert.True(c.Running));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void SendToSession_IdleStartsRunningQueues_CurrentUnchanged_AndInvalidFailsSafely()
    {
        var (store, current, host) = Make();
        try
        {
            current.Title.Value = "当前会话";
            var target = store.NewSession();
            target.Title.Value = "目标会话";
            var gates = Gated(host, 3);

            var sent = store.SendToSession(target.Id, "hello target");
            Assert.True(sent.Ok);
            Assert.False(sent.Queued);
            Assert.Equal(CrossSessionSendStatus.Sent, sent.Status);
            Assert.Equal(target.Id, sent.SessionId);
            Assert.Equal(store.FormatT("chat.mention.toast.sent", "目标会话"), store.Toast.Value);
            Assert.Equal(SessionStatus.Running, target.Status.Value);
            Assert.Equal(["hello target"], target.Items.Value.Where(i => i.Kind == ItemKind.User).Select(i => i.Text).ToArray());
            Assert.Empty(current.Items.Value);
            Assert.NotEqual(SessionStatus.Running, current.Status.Value);
            Assert.Equal(1, host.Prompts.Count);

            gates[0].SetResult(true);
            WaitUntil(() => target.Status.Value == SessionStatus.Done);

            store.Send(target, "busy");
            WaitUntil(() => host.Prompts.Count == 2);
            var queued = store.SendToSession(target.Id, "queued via mention");
            Assert.True(queued.Ok);
            Assert.True(queued.Queued);
            Assert.Equal(CrossSessionSendStatus.Queued, queued.Status);
            Assert.Equal(store.FormatT("chat.mention.toast.queued", "目标会话"), store.Toast.Value);
            Assert.Single(target.QueuedMessages.Value);
            Assert.Equal("queued via mention", target.QueuedMessages.Value[0].Text);
            Assert.Equal(["hello target", "busy"], target.Items.Value.Where(i => i.Kind == ItemKind.User).Select(i => i.Text).ToArray());
            Assert.Empty(current.Items.Value);

            gates[1].SetResult(true);
            WaitUntil(() => host.Prompts.Count == 3);
            gates[2].SetResult(true);
            WaitUntil(() => target.Status.Value == SessionStatus.Done);
            Assert.Equal(["hello target", "busy", "queued via mention"], host.Prompts.ToArray());
            Assert.Empty(target.QueuedMessages.Value);
            Assert.Empty(current.Items.Value);

            var missing = store.SendToSession("missing-id", "hello");
            Assert.False(missing.Ok);
            Assert.Equal(CrossSessionSendStatus.Missing, missing.Status);
            Assert.Equal(store.T("chat.mention.toast.missing"), store.Toast.Value);

            var archived = store.NewSession();
            archived.Title.Value = "已归档目标";
            archived.Archived.Value = true;
            var archivedResult = store.SendToSession(archived.Id, "hello");
            Assert.False(archivedResult.Ok);
            Assert.Equal(CrossSessionSendStatus.Archived, archivedResult.Status);
            Assert.Equal(store.FormatT("chat.mention.toast.archived", "已归档目标"), store.Toast.Value);

            var empty = store.SendToSession(target.Id, "   ");
            Assert.False(empty.Ok);
            Assert.Equal(CrossSessionSendStatus.Empty, empty.Status);
            Assert.Equal(store.T("chat.mention.toast.empty"), store.Toast.Value);
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void SendToSession_ToIndependentDetachedWindowSession_IsVisibleViaSharedStore()
    {
        var host = new QueueHost();
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, host);
        store.SkipOnboarding();
        try
        {
            var current = store.NewSession();
            current.Title.Value = "当前会话";
            current.Items.Value = [ChatItem.User("u-current", "current-marker")];
            var target = store.NewSession();
            target.Title.Value = "独立目标";
            target.Items.Value = [ChatItem.User("u-target", "detached-marker")];
            store.OpenChat(current.Id);

            var pipeline = new RenderPipeline(new TestTextEngine()) { IncludeAppStyleSheets = true };
            pipeline.SetViewport(new Size(760, 760), 1);
            var root = new UIRoot { Pipeline = pipeline };
            root.Mount(new DetachedSessionWindow { Store = store, SessionId = target.Id });
            Frames(root, 6);
            Assert.Contains("detached-marker", TreeText(root.RootElement));

            var sent = store.SendToSession(target.Id, "from other window");
            Assert.True(sent.Ok);
            Frames(root, 4);
            Assert.Contains("from other window", TreeText(root.RootElement));
            Assert.DoesNotContain(current.Items.Value, i => i.Kind == ItemKind.User && i.Text == "from other window");
            Assert.Single(current.Items.Value, i => i.Kind == ItemKind.User && i.Text == "current-marker");
        }
        finally
        {
            store.Dispose();
        }
    }

    // ---------------------------------------------------------------- UI: queue

    [Fact]
    public void ChatPane_RunningSendEnqueues_ShowsQueue_RemoveAndQueueClearsWhenTurnStarts()
    {
        var (store, session, host) = Make();
        var (root, _) = Mount(store);
        try
        {
            session.Title.Value = "队列界面";
            var gates = Gated(host, 2);
            store.Send(session, "first");
            WaitUntil(() => host.Prompts.Count == 1);
            Frames(root, 4);
            var pane = Pane(root, "first");

            var send = Assert.Single(ByClass(pane, "composer-send"));
            Assert.NotNull(Assert.Single(ByClass(pane, "composer-stop")));
            Assert.Equal("true", send.GetAttribute("aria-disabled"));

            TypeComposer(root, pane, "queued one");
            pane = Pane(root, "first");
            send = Assert.Single(ByClass(pane, "composer-send"));
            Assert.False(send.Classes.Contains("composer-send-idle"));
            Assert.Equal("false", send.GetAttribute("aria-disabled"));
            Assert.True(Click(root, send));

            Assert.Equal(["queued one"], session.QueuedMessages.Value.Select(q => q.Text).ToArray());
            pane = Pane(root, "first");
            var queue = Assert.Single(ByClass(pane, "chat-queue"));
            Assert.Contains("排队中 1", TreeText(queue));
            Assert.Single(ByClass(queue, "chat-queue-item"));
            Assert.Contains("queued one", TreeText(queue));
            Assert.Equal(1, session.Items.Value.Count(i => i.Kind == ItemKind.User));
            Assert.Equal(string.Empty, Assert.IsType<InputElement>(Assert.Single(ByClass(pane, "composer-text"))).Value);

            TypeComposer(root, pane, "queued two");
            pane = Pane(root, "first");
            Assert.True(Click(root, Assert.Single(ByClass(pane, "composer-send"))));
            Assert.Equal(2, session.QueuedMessages.Value.Count);
            pane = Pane(root, "first");
            queue = Assert.Single(ByClass(pane, "chat-queue"));
            Assert.Equal(2, ByClass(queue, "chat-queue-item").Count);
            Assert.Contains("排队中 2", TreeText(queue));

            var removeButtons = ByClass(queue, "chat-queue-remove");
            Assert.Equal(2, removeButtons.Count);
            Assert.True(Click(root, removeButtons[0]));
            Assert.Equal(["queued two"], session.QueuedMessages.Value.Select(q => q.Text).ToArray());
            pane = Pane(root, "first");
            Assert.Contains("queued two", TreeText(Assert.Single(ByClass(pane, "chat-queue"))));
            Assert.DoesNotContain("queued one", TreeText(Assert.Single(ByClass(pane, "chat-queue"))));

            gates[0].SetResult(true);
            WaitUntil(() => host.Prompts.Count == 2);
            Frames(root, 4);
            WaitUntil(() => session.QueuedMessages.Value.Count == 0);
            Frames(root, 3);
            pane = Pane(root, "first");
            Assert.Empty(ByClass(pane, "chat-queue"));
            Assert.Contains("queued two", TreeText(pane));
            Assert.Equal(["first", "queued two"], session.Items.Value.Where(i => i.Kind == ItemKind.User).Select(i => i.Text).ToArray());

            gates[1].SetResult(true);
            WaitUntil(() => session.Status.Value == SessionStatus.Done);
            Frames(root, 3);
        }
        finally
        {
            store.Dispose();
        }
    }

    // ---------------------------------------------------------------- UI: mention

    [Fact]
    public void ChatPane_MentionCandidates_FilterKeyboardSelectChipCancelAndRoute()
    {
        var host = new QueueHost();
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, host);
        store.SkipOnboarding();

        var current = store.NewSession();
        current.Title.Value = "当前会话";
        current.Workspace.Value = @"C:\work\proj-current";
        current.Items.Value = [ChatItem.User("u-current", "current-marker")];

        var running = store.NewSession();
        running.Title.Value = "运行目标";
        running.Workspace.Value = @"C:\work\proj-run";
        running.Status.Value = SessionStatus.Running;

        var idle = store.NewSession();
        idle.Title.Value = "空闲目标";
        idle.Workspace.Value = @"C:\work\proj-idle";
        idle.BackendLabel.Value = "Claude Code";

        store.OpenChat(current.Id);
        var (root, _) = Mount(store);
        try
        {
            var pane = Pane(root, "current-marker");
            TypeComposer(root, pane, "@");
            Frames(root, 3);
            pane = Pane(root, "current-marker");

            var suggest = Assert.Single(ByClass(pane, "mention-suggest"));
            Assert.Equal("选择目标会话", TreeText(Assert.Single(ByClass(suggest, "mention-suggest-title"))).Trim());
            Assert.Contains("2 个会话", TreeText(suggest));
            var rows = ByClass(suggest, "mention-row");
            Assert.Equal(2, rows.Count);
            Assert.Contains("is-running", rows[0].Classes);
            Assert.Contains("is-selected", rows[0].Classes);
            var row0Text = TreeText(rows[0]);
            Assert.Contains("运行目标", row0Text);
            Assert.Contains("proj-run", row0Text);
            Assert.Contains("OpenCode", row0Text);
            Assert.Contains("运行中", row0Text);
            Assert.Contains("is-running", rows[0].Classes);
            Assert.True(rows[0].Classes.Contains("mention-row"));
            var row1Text = TreeText(rows[1]);
            Assert.Contains("空闲目标", row1Text);
            Assert.Contains("proj-idle", row1Text);
            Assert.Contains("Claude Code", row1Text);
            Assert.DoesNotContain("当前会话", TreeText(suggest));

            TypeComposer(root, pane, "@空闲");
            pane = Pane(root, "current-marker");
            rows = ByClass(Assert.Single(ByClass(pane, "mention-suggest")), "mention-row");
            Assert.Single(rows);
            Assert.Contains("空闲目标", TreeText(rows[0]));

            TypeComposer(root, pane, "@不存在");
            pane = Pane(root, "current-marker");
            suggest = Assert.Single(ByClass(pane, "mention-suggest"));
            Assert.Empty(ByClass(suggest, "mention-row"));
            var empty = Assert.Single(ByClass(suggest, "mention-empty"));
            Assert.Contains("没有匹配的会话", TreeText(empty));

            TypeComposer(root, pane, "@");
            pane = Pane(root, "current-marker");
            var composer = Assert.IsType<InputElement>(Assert.Single(ByClass(pane, "composer-text")));
            Assert.True(composer.Focus());
            Frames(root, 1);
            PressKey(root, PhysicalKey.Escape, "Escape");
            pane = Pane(root, "current-marker");
            Assert.Empty(ByClass(pane, "mention-suggest"));
            Assert.Equal("@", Assert.IsType<InputElement>(Assert.Single(ByClass(pane, "composer-text"))).Value);

            Assert.True(Click(root, Assert.Single(ByClass(pane, "composer-mention-btn"))));
            pane = Pane(root, "current-marker");
            Assert.Single(ByClass(pane, "mention-suggest"));
            Assert.Equal("@", Assert.IsType<InputElement>(Assert.Single(ByClass(pane, "composer-text"))).Value);

            // 键盘上下选择 + Enter 确认：默认第一项为运行中，向下切到空闲目标。
            composer = Assert.IsType<InputElement>(Assert.Single(ByClass(pane, "composer-text")));
            Assert.True(composer.Focus());
            Frames(root, 1);
            Assert.Contains("is-selected", ByClass(pane, "mention-row")[0].Classes);
            PressKey(root, PhysicalKey.ArrowDown, "ArrowDown");
            pane = Pane(root, "current-marker");
            rows = ByClass(pane, "mention-row");
            Assert.Contains("is-selected", rows[1].Classes);
            Assert.DoesNotContain("is-selected", rows[0].Classes);
            PressKey(root, PhysicalKey.Enter, "Enter");
            pane = Pane(root, "current-marker");
            Assert.Empty(ByClass(pane, "mention-suggest"));
            var chip = Assert.Single(ByClass(pane, "composer-mention-chip"));
            Assert.Contains("@空闲目标", TreeText(chip));
            Assert.Equal(string.Empty, Assert.IsType<InputElement>(Assert.Single(ByClass(pane, "composer-text"))).Value);
            Assert.Empty(idle.Items.Value);

            // 发送到空闲目标：启动目标回合，当前会话不变，chip 和 draft 清空。
            TypeComposer(root, pane, "hello idle target");
            pane = Pane(root, "current-marker");
            Assert.True(Click(root, Assert.Single(ByClass(pane, "composer-send"))));
            WaitUntil(() => idle.Items.Value.Any(i => i.Kind == ItemKind.User && i.Text == "hello idle target"));
            Assert.Equal(store.FormatT("chat.mention.toast.sent", "空闲目标"), store.Toast.Value);
            pane = Pane(root, "current-marker");
            Assert.Empty(ByClass(pane, "composer-mention-chip"));
            Assert.Equal(string.Empty, Assert.IsType<InputElement>(Assert.Single(ByClass(pane, "composer-text"))).Value);
            Assert.DoesNotContain(current.Items.Value, i => i.Kind == ItemKind.User && i.Text == "hello idle target");

            // 发送到运行中目标：进入目标队列，当前会话不变。
            TypeComposer(root, pane, "@运行");
            pane = Pane(root, "current-marker");
            Assert.True(Click(root, Assert.Single(ByClass(pane, "mention-row"))));
            pane = Pane(root, "current-marker");
            Assert.Contains("@运行目标", TreeText(Assert.Single(ByClass(pane, "composer-mention-chip"))));
            TypeComposer(root, pane, "queue for running");
            pane = Pane(root, "current-marker");
            Assert.True(Click(root, Assert.Single(ByClass(pane, "composer-send"))));
            Assert.Single(running.QueuedMessages.Value);
            Assert.Equal("queue for running", running.QueuedMessages.Value[0].Text);
            Assert.Equal(store.FormatT("chat.mention.toast.queued", "运行目标"), store.Toast.Value);
            Assert.DoesNotContain(current.Items.Value, i => i.Kind == ItemKind.User && i.Text == "queue for running");

            // 取消目标 chip 后回退当前会话。
            pane = Pane(root, "current-marker");
            TypeComposer(root, pane, "@空闲");
            pane = Pane(root, "current-marker");
            Assert.True(Click(root, Assert.Single(ByClass(pane, "mention-row"))));
            pane = Pane(root, "current-marker");
            Assert.Single(ByClass(pane, "composer-mention-chip"));
            Assert.True(Click(root, Assert.Single(ByClass(pane, "composer-mention-cancel"))));
            pane = Pane(root, "current-marker");
            Assert.Empty(ByClass(pane, "composer-mention-chip"));

            TypeComposer(root, pane, "back to current");
            pane = Pane(root, "current-marker");
            Assert.True(Click(root, Assert.Single(ByClass(pane, "composer-send"))));
            WaitUntil(() => current.Items.Value.Any(i => i.Kind == ItemKind.User && i.Text == "back to current"));
            Assert.DoesNotContain(idle.Items.Value, i => i.Kind == ItemKind.User && i.Text == "back to current");

            // @ 按钮在空 draft 尾部插入 @ 并显示候选。
            pane = Pane(root, "current-marker");
            Assert.Equal(string.Empty, Assert.IsType<InputElement>(Assert.Single(ByClass(pane, "composer-text"))).Value);
            Assert.True(Click(root, Assert.Single(ByClass(pane, "composer-mention-btn"))));
            pane = Pane(root, "current-marker");
            Assert.Equal("@", Assert.IsType<InputElement>(Assert.Single(ByClass(pane, "composer-text"))).Value);
            Assert.Single(ByClass(pane, "mention-suggest"));
        }
        finally
        {
            store.Dispose();
        }
    }
}
