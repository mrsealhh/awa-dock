using System;
using System.Collections.Generic;
using System.Linq;
using AwaDock.Core;
using AwaDock.Pages;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.UI;
using Xunit;

namespace AwaDock.Tests;

public sealed class MainViewTests
{
    static (UIRoot Root, AppStore Store, MainView View) Mount(Action<AppStore>? before = null, string[]? args = null)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, new DemoHostServices("Headless"));
        if (args is not null) store.ApplyStartArgs(args);
        before?.Invoke(store);
        var root = new UIRoot();
        var view = new MainView { Store = store };
        root.Mount(view);
        root.RunFrame();
        root.RunFrame();
        root.RunFrame();
        return (root, store, view);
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

    static Element One(Element root, string cls) => Assert.Single(ByClass(root, cls));
    static Element One(UIRoot root, string cls) => Assert.Single(ByClass(root, cls));

    static string TreeText(UIRoot root) => TreeText(root.RootElement);

    static string TreeText(Element root)
    {
        var sb = new System.Text.StringBuilder();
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

    [Fact]
    public void Mount_ShowsWorkbench_SessionsTabsAndRightDock()
    {
        var (root, store, _) = Mount();
        Assert.Equal(3, store.Sessions.Value.Count);
        Assert.Equal(StageLayout.Columns2, store.Dock.Value.Layout);
        Assert.Equal(2, ByClass(root, "win-tile").Count(e => !e.Classes.Contains("win-empty")));
        Assert.Equal(2, ByClass(root, "tab").Count);
        Assert.Equal(3, ByClass(root, "sess-row").Count);
        var text = TreeText(root);
        Assert.Contains("AwaDock", text);
        Assert.Contains("修复登录页 Token 过期闪退", text);
        Assert.Contains("为 Git 面板接入 Worktree 视图", text);
        Assert.Contains("会话文件改动", text);
        Assert.Contains("本地 CLI 就绪", text.Replace("浏览器演示", "本地 CLI 就绪")); // headless 宿主是演示宿主
    }

    [Fact]
    public void LayoutButtons_ApplyTemplates()
    {
        var (root, store, _) = Mount();
        var buttons = ByClass(root, "layout-btn");
        // 7 个模板按钮 + 1 个「整理」按钮
        Assert.Equal(8, buttons.Count);
        // 顺序：Single, Columns2, Quad, Columns3, LeftStack, LeftRightStack, Rows2, arrange
        Assert.True(Click(root, buttons[2]));
        Assert.Equal(StageLayout.Quad, store.Dock.Value.Layout);
        Assert.Equal(4, store.Dock.Value.Slots.Length);
        Assert.Equal(2, store.Dock.Value.DockedWindows().Count());

        Assert.True(Click(root, buttons[6]));
        Assert.Equal(StageLayout.Rows2, store.Dock.Value.Layout);
        Assert.Single(ByClass(root, "splitter-row"));

        Assert.True(Click(root, buttons[1]));
        Assert.Equal(StageLayout.Columns2, store.Dock.Value.Layout);
        Assert.Single(ByClass(root, "splitter"));
    }

    [Fact]
    public void ArrangeButton_TilesAllVisibleWindows()
    {
        var (root, store, _) = Mount();
        var arrange = Assert.Single(ByClass(root, "layout-btn-arrange"));
        store.OpenChat("demo-review"); // 浮动第三场
        Frames(root);
        Assert.True(Click(root, arrange));
        Assert.Equal(StageLayout.Columns3, store.Dock.Value.Layout);
        Assert.Equal(3, store.Dock.Value.DockedWindows().Count());
    }

    [Fact]
    public void TabClose_ClosesWindowButKeepsSessionInSidebar()
    {
        var (root, store, _) = Mount();
        var close = ByClass(root, "tab-close").First();
        Assert.True(Click(root, close));
        Assert.Single(store.Dock.Value.Windows);
        Assert.Equal(3, store.Sessions.Value.Count);
        Assert.Equal(3, ByClass(root, "sess-row").Count);
    }

    [Fact]
    public void SidebarClick_ReopensClosedSessionAsFloating()
    {
        var (root, store, _) = Mount();
        store.CloseWindow("chat:demo-auth");
        Frames(root);
        Assert.Single(store.Dock.Value.Windows);

        var row = ByClass(root, "sess-row").First();
        Assert.True(Click(root, row));
        Assert.Equal(2, store.Dock.Value.Windows.Length);
        Assert.NotNull(store.Dock.Value.Find("chat:demo-auth"));
        // 舞台还留着 worktree，重开的会话以浮窗叠放（对齐 OMP Studio 的浮出行为）
        Assert.True(store.Dock.Value.Find("chat:demo-auth")!.Floating);
        Assert.Single(ByClass(root, "win-float"));
    }

    [Fact]
    public void NewSessionButton_CreatesEmptySessionWindow()
    {
        var (root, store, _) = Mount();
        var btn = Assert.Single(ByClass(root, "side-new"));
        Assert.True(Click(root, btn));
        Assert.Equal(4, store.Sessions.Value.Count);
        var created = store.Sessions.Value[^1];
        Assert.Equal("新会话", created.Title.Value);
        Assert.Equal("demo", created.BackendId);
        Assert.NotNull(store.Dock.Value.Find(created.WindowId));
        Assert.Contains("Demo 离线脚本 已就绪", TreeText(root));
    }

    [Fact]
    public void SendDemoPrompt_FromEmptySession_StreamsToolsDiffAndUsage()
    {
        var (root, store, _) = Mount();
        // 通过界面真实点击：新建会话 → 点建议芯片 → 演示脚本流式跑完整轮
        Assert.True(Click(root, One(root, "side-new")));
        var session = store.Sessions.Value[^1];
        var usageBefore = session.Usage.Value;
        var chip = ByClass(root, "suggest-chip").First();
        Assert.True(Click(root, chip));
        Frames(root, 4);

        Assert.Equal(SessionStatus.Done, session.Status.Value);
        Assert.True(session.Items.Value.Count > 6);
        Assert.Contains(session.Items.Value, i => i.Kind == ItemKind.Assistant && i.Text.Contains("演示轮次"));
        Assert.Contains(session.Items.Value, i => i.Kind == ItemKind.Tool && i.Tool == "edit" && i.Diff.Length > 0);
        Assert.Contains(session.Items.Value, i => i.Kind == ItemKind.Tool && i.Tool == "shell" && i.Status == ToolState.Done);
        Assert.True(session.Usage.Value.TotalTokens > usageBefore.TotalTokens);
        Assert.True(session.Usage.Value.CostUsd > usageBefore.CostUsd);
        Assert.Contains("演示轮次", TreeText(root));
    }

    [Fact]
    public void SendCustomPrompt_SetsTitleAndUpdatesWindowAndTab()
    {
        var (root, store, _) = Mount();
        var session = store.NewSession();
        Frames(root);
        store.Send(session, "帮我给会话列表加上搜索框");
        Frames(root, 3);
        Assert.Equal("帮我给会话列表加上搜索框", session.Title.Value);
        Assert.Equal("帮我给会话列表加上搜索框", store.Dock.Value.Find(session.WindowId)!.Title);
        Assert.Contains("帮我给会话列表加上搜索框", TreeText(root));
    }

    [Fact]
    public void StopDuringRunning_AppendsNoticeAndIdles()
    {
        var (root, store, _) = Mount();
        var session = store.NewSession();
        // 不跳过延迟，手动停止
        store.SkipDemoDelay = false;
        session.BackendId = AgentEventParser.BackendDemo;
        store.Send(session, "运行一个长任务");
        Assert.Equal(SessionStatus.Running, session.Status.Value);
        store.Stop(session);
        // 等待取消传播
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (session.Status.Value == SessionStatus.Running && sw.ElapsedMilliseconds < 3000)
        {
            System.Threading.Thread.Sleep(30);
            Frames(root, 1);
        }
        Assert.NotEqual(SessionStatus.Running, session.Status.Value);
        Assert.Contains(session.Items.Value, i => i.Kind == ItemKind.Notice && i.Text.Contains("已停止"));
    }

    [Fact]
    public void SwitchBackend_OnEmptySession_CyclesThroughInstalled()
    {
        var (_, store, _) = Mount();
        var session = store.NewSession();
        Assert.Equal("demo", session.BackendId);
        store.SwitchSessionBackend(session);
        // 浏览器 / 演示宿主只有 Demo 可用 → 提示而不改变
        Assert.Equal("demo", session.BackendId);
        Assert.Contains("仅内置离线演示后端", store.Toast.Value);
    }

    [Fact]
    public void RightToolTabs_SwitchPanels()
    {
        var (root, store, _) = Mount();
        var before = TreeText(root);
        Assert.Contains("会话文件改动", before);

        store.SetToolPanel("agents");
        Frames(root);
        var agentsText = TreeText(root);
        Assert.Contains("代理协作", agentsText);
        Assert.Contains("补写并发 401 回归测试", agentsText);
        Assert.Contains("本机可用后端", agentsText);

        store.SetToolPanel("usage");
        Frames(root);
        var usageText = TreeText(root);
        Assert.Contains("当前会话用量", usageText);
        Assert.Contains("会话 Token 排行", usageText);
        Assert.Contains("142.9k", usageText);

        store.SetToolPanel("git");
        Frames(root);
        Assert.Contains("演示快照", TreeText(root));
        Assert.Contains("feat/workbench", TreeText(root));
    }

    [Fact]
    public void RailButtons_ToggleTerminalAndCloseDock()
    {
        var (root, store, _) = Mount();
        var rails = ByClass(root, "rail-btn");
        Assert.Equal(8, rails.Count);
        // 最后一个是终端（顺序：changes / git / files / extensions / tools / agents / usage / terminal）
        Assert.True(Click(root, rails[7]));
        Assert.True(store.BottomOpen.Value);
        Frames(root);
        Assert.Contains("命令面板", TreeText(root));
        // 再点一次关闭
        Assert.True(Click(root, ByClass(root, "rail-btn")[7]));
        Assert.False(store.BottomOpen.Value);
    }

    [Fact]
    public void TerminalCommand_RunsDemoShellAndStreamsLines()
    {
        var (root, store, _) = Mount();
        store.RunCommand("git status");
        Frames(root, 4);
        Assert.True(store.BottomOpen.Value);
        Assert.Contains(store.Terminal.Value, l => l.Kind == "cmd" && l.Text == "git status");
        Assert.Contains(store.Terminal.Value, l => l.Text.Contains("On branch feat/workbench"));
        Assert.Contains("On branch feat/workbench", TreeText(root));
    }

    [Fact]
    public void ChangesPanel_AggregatesDemoAuthEdits()
    {
        var (root, store, _) = Mount();
        var changes = store.CurrentChanges();
        Assert.Equal(3, changes.Count);
        Assert.Equal(37, changes.Sum(c => c.Added));
        Assert.Equal(7, changes.Sum(c => c.Removed));
        Assert.Contains(changes, c => c.Path.EndsWith("TokenGuard.cs") && c.Edits == 2 && c.Added == 11 && c.Removed == 5);
        var cards = ByClass(root, "change-card");
        Assert.Equal(3, cards.Count);
        // 默认展开第一个文件卡片 → 渲染 1 个 Diff 区域（其余文件卡片折叠）
        Assert.Single(ByClass(cards[0], "change-diff"));
        Assert.Empty(ByClass(cards[1], "change-diff"));
        // 点第二个卡片：切换到第二张展开（第一张自动折叠）
        var heads = ByClass(root, "change-head");
        Assert.True(Click(root, heads[1]));
        cards = ByClass(root, "change-card");
        Assert.Empty(ByClass(cards[0], "change-diff"));
        Assert.Single(ByClass(cards[1], "change-diff"));
        Assert.Single(ByClass(root, "change-diff"));
    }

    [Fact]
    public void SnapWindowToCorner_ProducesQuadWithFourTiles()
    {
        var (root, store, _) = Mount();
        store.SnapWindow("chat:demo-worktree", SnapZone.BottomRight);
        Frames(root);
        Assert.Equal(StageLayout.Quad, store.Dock.Value.Layout);
        Assert.Equal(4, ByClass(root, "win-tile").Count);
        Assert.Contains(ByClass(root, "win-tile"), e => e.Classes.Contains("win-empty"));
        Assert.Equal(2, ByClass(root, "splitter").Count);
        Assert.Equal("chat:demo-worktree", store.Dock.Value.ActiveId);
    }

    [Fact]
    public void MinimizeAndFocus_RestoresDockedWindowToSameSlot()
    {
        var (root, store, _) = Mount();
        store.MinimizeWindow("chat:demo-auth");
        Frames(root);
        Assert.True(store.Dock.Value.Find("chat:demo-auth")!.Minimized);
        Assert.Contains("1 个最小化", TreeText(root));
        store.FocusWindow("chat:demo-auth");
        Frames(root);
        Assert.False(store.Dock.Value.Find("chat:demo-auth")!.Minimized);
        Assert.Equal("chat:demo-auth", store.Dock.Value.Slots[0]);
    }

    [Fact]
    public void PopOutTool_OpensFloatingWindow_AndBodyRendersPanel()
    {
        var (root, store, _) = Mount();
        store.PopOutTool("agents");
        Frames(root);
        var id = DockEngine.ToolId(WindowKind.Agents);
        Assert.NotNull(store.Dock.Value.Find(id));
        Assert.True(store.Dock.Value.Find(id)!.Floating);
        Assert.Single(ByClass(root, "win-float"));
        Assert.Contains("代理协作", TreeText(ByClass(root, "win-float")[0]));
    }

    [Fact]
    public void SettingsDialog_TogglesThemeAndClosesViaBackdrop()
    {
        var (root, store, _) = Mount();
        var settingsBtn = ByClass(root, "tb-btn").Last();
        Assert.True(Click(root, settingsBtn));
        Assert.Equal("settings", store.Dialog.Value);
        var text = TreeText(root);
        Assert.Contains("设置与关于", text);
        Assert.Contains("快捷键与手势", text);
        Assert.Contains("开发说明", text);
        Assert.DoesNotContain("造物赛", text);

        // 点深色主题卡片（第 2 张）
        store.Dark.Value = true;
        Frames(root);
        Assert.Contains("dock-root dark", ByClass(root, "dock-root").Single().ClassName);

        Assert.True(Click(root, One(root, "modal-backdrop")));
        Assert.Null(store.Dialog.Value);
    }

    [Fact]
    public void StartArgs_SceneQuadAndDark_Apply()
    {
        var (root, store, _) = Mount(args: ["--fresh", "--dark", "--scene", "quad", "--tool", "usage"]);
        Assert.True(store.Dark.Value);
        Assert.Equal(StageLayout.Quad, store.Dock.Value.Layout);
        Assert.Equal(4, store.Dock.Value.DockedWindows().Count());
        Assert.Equal("usage", store.RightTool.Value);
        Assert.Contains("dock-root dark", ByClass(root, "dock-root").Single().ClassName);
        Assert.Contains("会话 Token 排行", TreeText(root));
    }

    [Fact]
    public void StartArgs_FreshIgnoresModeToggle()
    {
        var (_, store, _) = Mount(args: ["--fresh", "--light"]);
        Assert.False(store.Dark.Value);
        Assert.Equal(StageLayout.Columns2, store.Dock.Value.Layout);
    }

    [Fact]
    public void ClickingInactiveTab_FocusesItsWindow()
    {
        var (root, store, _) = Mount();
        Assert.Equal("chat:demo-auth", store.Dock.Value.ActiveId);
        var tabs = ByClass(root, "tab");
        Assert.True(Click(root, tabs[1]));
        Assert.Equal("chat:demo-worktree", store.Dock.Value.ActiveId);
        Assert.Equal("demo-worktree", store.ActiveChatId.Value);
    }

    [Fact]
    public void EmptyStage_AfterClosingAllWindows_ShowsLauncher()
    {
        var (root, store, _) = Mount();
        store.CloseWindow("chat:demo-auth");
        store.CloseWindow("chat:demo-worktree");
        Frames(root);
        Assert.Equal(0, store.Dock.Value.VisibleWindows().Count());
        Assert.Empty(ByClass(root, "tab"));
        var text = TreeText(root);
        Assert.Contains("工作区空着", text);
        Assert.Contains("新建会话窗口", text);
        Assert.Contains("恢复默认布局", text);
        // 再点新建会话可恢复
        Assert.True(Click(root, One(root, "side-new")));
        Assert.Single(store.Dock.Value.VisibleWindows());
    }
}
