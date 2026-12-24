using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Pages;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.UI;
using Xunit;

namespace AwaDock.Tests;

public sealed class PermissionFlowTests
{
    static (AppStore Store, ChatSession Session) Make()
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, new DemoHostServices("Headless"));
        var s = store.NewSession();
        return (store, s);
    }

    static AgentPermissionRequest SampleRequest(string title = "执行命令：dotnet test")
    {
        return new AgentPermissionRequest(
            title,
            "execute",
            "命令：dotnet test\n路径：F:\\gitlab\\awa-dock",
            [
                new AgentPermissionOption("allow_once", "Allow once", "allow_once"),
                new AgentPermissionOption("allow_always", "Always allow", "allow_always"),
                new AgentPermissionOption("reject_once", "Reject", "reject_once"),
            ]);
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

    [Fact]
    public async Task RequestPermission_RemainsPending_ThenResolvesWithChosenOption()
    {
        var (store, session) = Make();
        var task = store.RequestPermissionAsync(session, SampleRequest(), CancellationToken.None);

        Assert.False(task.IsCompleted);
        var pending = Assert.Single(session.PendingPermissions.Value);
        Assert.Equal("执行命令：dotnet test", pending.Title);
        Assert.Equal("execute", pending.Kind);
        Assert.Contains("dotnet test", pending.Detail);
        Assert.Equal(3, pending.Options.Count);

        store.ResolvePermission(session, pending.Id, "allow_once");

        var decision = await task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(decision.Cancelled);
        Assert.Equal("allow_once", decision.OptionId);
        Assert.Empty(session.PendingPermissions.Value);
    }

    [Fact]
    public async Task ResolvePermission_WithReject_ReturnsRejectOptionId()
    {
        var (store, session) = Make();
        var task = store.RequestPermissionAsync(session, SampleRequest(), CancellationToken.None);
        var pending = Assert.Single(session.PendingPermissions.Value);

        store.ResolvePermission(session, pending.Id, "reject_once");

        var decision = await task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(decision.Cancelled);
        Assert.Equal("reject_once", decision.OptionId);
        Assert.Empty(session.PendingPermissions.Value);
    }

    [Fact]
    public async Task ResolvePermission_WithEmptyOptionId_TreatedAsCancelled()
    {
        var (store, session) = Make();
        var task = store.RequestPermissionAsync(session, SampleRequest(), CancellationToken.None);
        var pending = Assert.Single(session.PendingPermissions.Value);

        store.ResolvePermission(session, pending.Id, "");

        var decision = await task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(decision.Cancelled);
        Assert.Null(decision.OptionId);
        Assert.Empty(session.PendingPermissions.Value);
    }

    [Fact]
    public async Task CancellationToken_CancelsRequest_AndRemovesPendingCard()
    {
        var (store, session) = Make();
        using var cts = new CancellationTokenSource();
        var task = store.RequestPermissionAsync(session, SampleRequest(), cts.Token);
        Assert.Single(session.PendingPermissions.Value);

        cts.Cancel();

        var decision = await task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(decision.Cancelled);
        Assert.Null(decision.OptionId);
        Assert.Empty(session.PendingPermissions.Value);
    }

    [Fact]
    public async Task AlreadyCancelledToken_CompletesCancelled_WithoutQueueing()
    {
        var (store, session) = Make();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var decision = await store.RequestPermissionAsync(session, SampleRequest(), cts.Token);

        Assert.True(decision.Cancelled);
        Assert.Empty(session.PendingPermissions.Value);
    }

    [Fact]
    public async Task CancelPendingPermissions_CancelsAllAndClearsCards()
    {
        var (store, session) = Make();
        var first = store.RequestPermissionAsync(session, SampleRequest("A"), CancellationToken.None);
        var second = store.RequestPermissionAsync(session, SampleRequest("B"), CancellationToken.None);
        Assert.Equal(2, session.PendingPermissions.Value.Count);

        store.CancelPendingPermissions(session);

        Assert.True((await first.WaitAsync(TimeSpan.FromSeconds(2))).Cancelled);
        Assert.True((await second.WaitAsync(TimeSpan.FromSeconds(2))).Cancelled);
        Assert.Empty(session.PendingPermissions.Value);
    }

    [Fact]
    public async Task MultiplePending_ResolveIndependently()
    {
        var (store, session) = Make();
        var first = store.RequestPermissionAsync(session, SampleRequest("first"), CancellationToken.None);
        var second = store.RequestPermissionAsync(session, SampleRequest("second"), CancellationToken.None);
        var pending = session.PendingPermissions.Value;
        Assert.Equal(2, pending.Count);

        store.ResolvePermission(session, pending[1].Id, "allow_always");

        var secondDecision = await second.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal("allow_always", secondDecision.OptionId);
        Assert.False(secondDecision.Cancelled);
        Assert.False(first.IsCompleted);
        var remaining = Assert.Single(session.PendingPermissions.Value);
        Assert.Equal("first", remaining.Title);

        store.ResolvePermission(session, remaining.Id, "reject_once");

        var firstDecision = await first.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal("reject_once", firstDecision.OptionId);
        Assert.False(firstDecision.Cancelled);
        Assert.Empty(session.PendingPermissions.Value);
    }

    [Fact]
    public async Task ResolvePermission_UnknownId_IsIgnored()
    {
        var (store, session) = Make();
        var task = store.RequestPermissionAsync(session, SampleRequest(), CancellationToken.None);
        var pending = Assert.Single(session.PendingPermissions.Value);

        store.ResolvePermission(session, "missing", "allow_once");

        Assert.False(task.IsCompleted);
        Assert.Single(session.PendingPermissions.Value);
        store.ResolvePermission(session, pending.Id, "allow_once");
        Assert.True((await task.WaitAsync(TimeSpan.FromSeconds(2))).OptionId == "allow_once");
    }

    [Fact]
    public async Task HeadlessUi_RendersPermissionCard_AndClickResolves()
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, new DemoHostServices("Headless"));
        var root = new UIRoot();
        var view = new MainView { Store = store };
        root.Mount(view);
        for (int i = 0; i < 3; i++) root.RunFrame();

        var session = store.ActiveChat;
        Assert.NotNull(session);
        var task = store.RequestPermissionAsync(session!, SampleRequest(), CancellationToken.None);
        for (int i = 0; i < 3; i++) root.RunFrame();

        var card = Assert.Single(ByClass(root.RootElement, "perm-card"));
        Assert.Contains("执行命令：dotnet test", All(card).Select(e => e.TextContent));
        var allowOnce = Assert.Single(ByClass(card, "perm-btn-allow"));
        var allowAlways = Assert.Single(ByClass(card, "perm-btn-allow-always"));
        var reject = Assert.Single(ByClass(card, "perm-btn-reject"));

        Assert.True(root.Input.DispatchClick(allowAlways));
        for (int i = 0; i < 3; i++) root.RunFrame();

        var decision = await task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal("allow_always", decision.OptionId);
        Assert.False(decision.Cancelled);
        Assert.Empty(ByClass(root.RootElement, "perm-card"));
        _ = allowOnce;
        _ = reject;
    }
}
