using System;
using System.Collections.Generic;
using System.Linq;
using AwaDock.Core;
using AwaDock.Pages;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.Platform;
using AwAUI.UI;
using Xunit;

namespace AwaDock.Tests;

public sealed class SidebarUxUiTests
{
    static (UIRoot Root, AppStore Store) Mount(PreferencesStore? prefs = null, Action<AppStore>? beforeMount = null)
    {
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 600_000 };
        store.AttachPreferences(prefs, new DemoHostServices("Headless", @"F:\gitlab\awa-dock"));
        beforeMount?.Invoke(store);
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
    static Element One(UIRoot root, string cls) => Assert.Single(ByClass(root, cls));
    static Element One(Element root, string cls) => Assert.Single(ByClass(root, cls));
    static Element FindIn(Element root, string cls) => Assert.Single(ByClass(root, cls));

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

    static string TreeText(UIRoot root) => TreeText(root.RootElement);

    static bool Click(UIRoot root, Element el)
    {
        bool ok = root.Input.DispatchClick(el);
        Frames(root, 3);
        return ok;
    }

    static void TypeInto(UIRoot root, Element el, string text)
    {
        var input = Assert.IsType<InputElement>(el);
        Assert.True(input.Focus());
        Frames(root, 2);
        input.SelectAll();
        root.Input.DispatchTextInput(text);
        Frames(root, 3);
    }

    static void PressKey(UIRoot root, PhysicalKey key, KeyModifiers modifiers, string logical)
    {
        var ev = new RawKeyEvent(RawKeyEventType.Down, key, modifiers, false, 0, TimeSpan.Zero, logical);
        root.Input.DispatchKey(in ev, logical);
        Frames(root, 3);
    }

    static Element RowFor(UIRoot root, AppStore store, string sessionId)
    {
        string title = store.Session(sessionId)!.Title.Value;
        return ByClass(root, "sess-row")
            .First(e => TreeText(e).Contains(title, StringComparison.Ordinal));
    }

    static Element CurrentHead(UIRoot root) =>
        ByClass(root, "proj-head").Single(h => h.Classes.Contains("is-current"));

    [Fact]
    public void SidebarFilter_FiltersImmediately_ShowsCountEmptyStateClearAndEsc()
    {
        var prefs = new MemoryPreferencesStore();
        var (root, store) = Mount(prefs);
        try
        {
            Assert.Equal(3, ByClass(root, "sess-row").Count);
            var input = Assert.IsType<InputElement>(One(root, "side-filter-input"));
            Assert.Equal(store.T("sidebar.filter.placeholder"), input.GetAttribute("placeholder"));
            string activeBefore = store.ActiveChatId.Value;
            string dockBefore = DockJson.Serialize(store.Dock.Value);

            // 输入即时筛选：只显示命中会话，计数 x / y，不改变活动会话 / 工作区
            TypeInto(root, input, "Token");
            Assert.Equal("Token", store.SidebarFilterQuery.Value);
            var only = Assert.Single(ByClass(root, "sess-row"));
            Assert.Contains("修复登录页 Token 过期闪退", TreeText(only));
            Assert.Contains("1 / 3", TreeText(One(root, "side-filter-count")));
            Assert.NotEmpty(ByClass(root, "side-filter-clear"));
            Assert.Equal(activeBefore, store.ActiveChatId.Value);
            Assert.Equal(dockBefore, DockJson.Serialize(store.Dock.Value));
            Assert.Equal(3, store.Sessions.Value.Count);

            // 清除按钮恢复全部会话
            Assert.True(Click(root, One(root, "side-filter-clear")));
            Assert.Equal(string.Empty, store.SidebarFilterQuery.Value);
            Assert.Equal(3, ByClass(root, "sess-row").Count);
            Assert.Empty(ByClass(root, "side-filter-count"));

            // 无匹配：清晰空态 + 清除按钮，隐藏无关空项目提示
            input = Assert.IsType<InputElement>(One(root, "side-filter-input"));
            TypeInto(root, input, "zzz-no-match");
            Assert.Empty(ByClass(root, "sess-row"));
            var empty = One(root, "side-filter-empty");
            Assert.Contains(store.T("sidebar.filter.empty.title"), TreeText(empty));
            Assert.Contains("清除筛选", TreeText(empty));
            Assert.Empty(ByClass(root, "proj-head"));
            Assert.Empty(ByClass(root, "proj-list-empty"));
            Assert.Empty(ByClass(root, "side-project-add"));
            Assert.True(Click(root, One(root, "side-filter-empty-clear")));
            Assert.Equal(3, ByClass(root, "sess-row").Count);

            // Esc 清空筛选
            input = Assert.IsType<InputElement>(One(root, "side-filter-input"));
            TypeInto(root, input, "Worktree");
            Assert.Single(ByClass(root, "sess-row"));
            PressKey(root, PhysicalKey.Escape, KeyModifiers.None, "Escape");
            Assert.Equal(string.Empty, store.SidebarFilterQuery.Value);
            Assert.Equal(3, ByClass(root, "sess-row").Count);

            // 归档区域同步筛选
            Assert.True(store.ArchiveSession("demo-review"));
            Frames(root, 3);
            Assert.Single(ByClass(root, "archived-toggle"));
            input = Assert.IsType<InputElement>(One(root, "side-filter-input"));
            TypeInto(root, input, "archived");
            Assert.Empty(ByClass(root, "sess-row"));
            var toggle = One(root, "archived-toggle");
            Assert.Contains("1", TreeText(toggle));
            Assert.True(Click(root, toggle));
            var archivedRow = Assert.Single(ByClass(root, "sess-row"));
            Assert.Contains("审查停靠引擎的边界条件", TreeText(archivedRow));

            input = Assert.IsType<InputElement>(One(root, "side-filter-input"));
            TypeInto(root, input, "opencode");
            Assert.Single(ByClass(root, "sess-row"));
            Assert.Empty(ByClass(root, "archived-toggle"));
            Assert.True(Click(root, One(root, "side-filter-clear")));
            Assert.Single(ByClass(root, "archived-toggle"));
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void SessionPin_FromMenu_ReordersShowsBadgePersists_AndUnpinsWithoutOpening()
    {
        var prefs = new MemoryPreferencesStore();
        string reviewTitle = string.Empty;
        var (root, store) = Mount(prefs);
        try
        {
            string activeBefore = store.ActiveChatId.Value;
            string dockBefore = DockJson.Serialize(store.Dock.Value);
            reviewTitle = store.Session("demo-review")!.Title.Value;

            var row = RowFor(root, store, "demo-review");
            Assert.True(Click(root, FindIn(row, "sess-more-btn")));
            var menu = One(root, "sess-menu");
            Assert.NotEmpty(ByClass(menu, "menu-pin"));
            Assert.Contains("置顶会话", TreeText(One(menu, "menu-pin")));
            Assert.True(Click(root, One(menu, "menu-pin")));
            Frames(root, 3);

            Assert.True(store.IsSessionPinned("demo-review"));
            Assert.Null(store.SessionMenuId.Value);
            Assert.Empty(ByClass(root, "sess-menu"));
            // 置顶菜单不触发打开会话 / 不改布局
            Assert.Equal(activeBefore, store.ActiveChatId.Value);
            Assert.Equal(dockBefore, DockJson.Serialize(store.Dock.Value));

            var rows = ByClass(root, "sess-row");
            Assert.Equal(3, rows.Count);
            Assert.Contains(reviewTitle, TreeText(rows[0]));
            Assert.Contains("is-pinned", rows[0].Classes);
            Assert.NotEmpty(ByClass(rows[0], "sess-pin-badge"));
            Assert.Empty(ByClass(rows[1], "sess-pin-badge"));
            Assert.Contains("已置顶会话", store.Toast.Value);
            Assert.Contains("demo-review", prefs.GetString(AppStore.SidebarPinsPreferenceKey, string.Empty) ?? string.Empty);
            // 全局会话顺序不被改写
            Assert.Equal(new[] { "demo-auth", "demo-worktree", "demo-review" }, store.Sessions.Value.Select(s => s.Id).ToArray());

            // 再点取消置顶
            Assert.True(Click(root, FindIn(rows[0], "sess-more-btn")));
            var menu2 = One(root, "sess-menu");
            Assert.Contains("取消置顶", TreeText(menu2));
            Assert.True(Click(root, One(menu2, "menu-pin")));
            Frames(root, 3);
            Assert.False(store.IsSessionPinned("demo-review"));
            Assert.Equal(activeBefore, store.ActiveChatId.Value);
            rows = ByClass(root, "sess-row");
            Assert.Contains("修复登录页 Token 过期闪退", TreeText(rows[0]));
            Assert.DoesNotContain(rows, r => r.Classes.Contains("is-pinned"));
            Assert.Empty(ByClass(root, "sess-pin-badge"));
            Assert.Contains("已取消置顶", store.Toast.Value);

            Assert.True(store.ToggleSessionPin("demo-review"));
            Frames(root, 3);
            Assert.Contains(reviewTitle, TreeText(ByClass(root, "sess-row")[0]));
        }
        finally { store.Dispose(); }

        // 重建 Store + 重新挂载后置顶恢复
        var (root2, store2) = Mount(prefs);
        try
        {
            Assert.True(store2.IsSessionPinned("demo-review"));
            var rows2 = ByClass(root2, "sess-row");
            Assert.Contains(reviewTitle, TreeText(rows2[0]));
            Assert.Contains("is-pinned", rows2[0].Classes);
            Assert.NotEmpty(ByClass(rows2[0], "sess-pin-badge"));
        }
        finally { store2.Dispose(); }
    }

    [Fact]
    public void ProjectCollapse_HidesSessionsShowsBadge_DoesNotSwitch_AndFilterAutoExpandsWithoutLosingState()
    {
        var prefs = new MemoryPreferencesStore();
        var (root, store) = Mount(prefs, s =>
        {
            s.OpenProjectFromStartArgs(@"C:\work\other");
            s.OpenProjectFromStartArgs(@"F:\gitlab\awa-dock");
        });
        try
        {
            Assert.Equal(2, store.Projects.Value.Count);
            Assert.Equal(@"F:\gitlab\awa-dock", store.Workspace.Value);
            Assert.Equal(3, ByClass(root, "sess-row").Count);
            string activeBefore = store.ActiveChatId.Value;
            string dockBefore = DockJson.Serialize(store.Dock.Value);

            // 点击项目头折叠按钮：仅折叠，不切换当前项目 / 活动会话
            var collapseBtn = FindIn(CurrentHead(root), "proj-collapse-btn");
            Assert.Equal("true", collapseBtn.GetAttribute("aria-expanded"));
            Assert.True(Click(root, collapseBtn));
            Assert.True(store.IsProjectGroupCollapsed(@"F:\gitlab\awa-dock"));
            Assert.Equal(@"F:\gitlab\awa-dock", store.Workspace.Value);
            Assert.Equal(activeBefore, store.ActiveChatId.Value);
            Assert.Equal(dockBefore, DockJson.Serialize(store.Dock.Value));
            Assert.Empty(ByClass(root, "sess-row"));

            var head = CurrentHead(root);
            Assert.Contains("is-collapsed", head.Classes);
            Assert.Equal("false", FindIn(head, "proj-collapse-btn").GetAttribute("aria-expanded"));
            var badge = One(root, "proj-count-badge");
            Assert.Equal("3", badge.TextContent.Trim());
            Assert.Contains(store.T("sidebar.project.current"), TreeText(head));
            Assert.Contains("awa-dock", TreeText(head));

            // 筛选激活时命中分组自动展开，但不改写持久折叠状态
            var input = Assert.IsType<InputElement>(One(root, "side-filter-input"));
            TypeInto(root, input, "Token");
            Assert.True(store.IsProjectGroupCollapsed(@"F:\gitlab\awa-dock"));
            Assert.True(store.IsSidebarGroupExpanded(@"F:\gitlab\awa-dock"));
            Assert.Single(ByClass(root, "sess-row"));
            Assert.Contains("修复登录页 Token 过期闪退", TreeText(One(root, "sess-row")));
            Assert.Empty(ByClass(root, "proj-count-badge"));

            // 清空筛选后恢复折叠
            Assert.True(Click(root, One(root, "side-filter-clear")));
            Assert.Empty(ByClass(root, "sess-row"));
            Assert.Contains("is-collapsed", CurrentHead(root).Classes);
            Assert.Equal("3", One(root, "proj-count-badge").TextContent.Trim());

            // 再次点击展开恢复会话
            Assert.True(Click(root, FindIn(CurrentHead(root), "proj-collapse-btn")));
            Assert.False(store.IsProjectGroupCollapsed(@"F:\gitlab\awa-dock"));
            Assert.Equal(3, ByClass(root, "sess-row").Count);
            Assert.Empty(ByClass(root, "proj-count-badge"));

            // 折叠后等待重建，折叠状态持久化
            Assert.True(Click(root, FindIn(CurrentHead(root), "proj-collapse-btn")));
            Assert.True(store.IsProjectGroupCollapsed(@"F:\gitlab\awa-dock"));
        }
        finally { store.Dispose(); }

        var (root2, store2) = Mount(prefs);
        try
        {
            Assert.True(store2.IsProjectGroupCollapsed(@"F:\gitlab\awa-dock"));
            Assert.Empty(ByClass(root2, "sess-row"));
            Assert.Contains("is-collapsed", CurrentHead(root2).Classes);
            Assert.Equal("3", One(root2, "proj-count-badge").TextContent.Trim());

            // 展开后点击项目主体仍切换项目
            Assert.True(Click(root2, FindIn(CurrentHead(root2), "proj-collapse-btn")));
            Assert.Equal(3, ByClass(root2, "sess-row").Count);
            var otherHead = ByClass(root2, "proj-head").Single(h => !h.Classes.Contains("is-current"));
            Assert.True(Click(root2, otherHead));
            Assert.Equal(@"C:\work\other", store2.Workspace.Value);
        }
        finally { store2.Dispose(); }
    }
}
