using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AwaDock.Core;
using AwaDock.Pages;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.UI;
using Xunit;

namespace AwaDock.Tests;

public sealed class ProjectHubUiTests
{
    static (UIRoot Root, AppStore Store) Mount(IHostServices? host = null)
    {
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 600_000 };
        store.AttachPreferences(null, host ?? new DemoHostServices("Headless", @"C:\work\alpha"));
        var root = new UIRoot();
        root.Mount(new MainView { Store = store });
        Frames(root);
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
        Frames(root);
        return ok;
    }

    static Element FindIn(Element root, string cls) => Assert.Single(ByClass(root, cls));

    [Fact]
    public void TitlebarProjectSwitcher_ShowsCurrentProject_AndOpensProjectHub()
    {
        var (root, store) = Mount();
        try
        {
            var capsule = One(root, "titlebar-project");
            Assert.Contains("alpha", TreeText(capsule));
            Assert.Contains(@"C:\work\alpha", TreeText(capsule));

            Assert.True(Click(root, capsule));
            Assert.True(store.ProjectSwitcherOpen.Value);
            var panel = One(root, "project-hub-panel");
            Assert.Contains(store.T("project.switcher.title"), TreeText(panel));
            Assert.Equal(store.Projects.Value.Count, ByClass(root, "proj-switch-row").Count);
            Assert.Single(ByClass(root, "proj-switch-current"));
            Assert.Contains("alpha", TreeText(panel));
            Assert.NotEmpty(ByClass(root, "project-hub-add"));

            // 点击当前项目行也会关闭切换器
            var currentRow = Assert.Single(ByClass(root, "proj-switch-row"), e => e.Classes.Contains("is-current"));
            Assert.True(Click(root, currentRow));
            Assert.False(store.ProjectSwitcherOpen.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void ProjectSwitcher_PinRenameRemove_FolderActionsAndMissingHint()
    {
        var (root, store) = Mount();
        try
        {
            store.OpenProjectFromStartArgs(@"C:\work\alpha");
            store.OpenProjectFromStartArgs(@"C:\work\beta");
            Frames(root);
            var session = store.NewSession();
            Assert.Equal(@"C:\work\beta", session.Workspace.Value);

            Assert.True(Click(root, One(root, "titlebar-project")));
            Assert.True(store.ProjectSwitcherOpen.Value);

            var rows = ByClass(root, "proj-switch-row");
            Assert.Equal(store.Projects.Value.Count, rows.Count);
            var betaRow = rows.Single(r => TreeText(r).Contains("beta"));
            Assert.True(betaRow.Classes.Contains("is-current"));
            Assert.NotEmpty(ByClass(betaRow, "proj-switch-missing"));

            // Pin
            Assert.True(Click(root, FindIn(betaRow, "proj-switch-pin-btn")));
            Assert.True(store.ProjectByPath(@"C:\work\beta")!.Pinned);

            // Rename via inline input
            betaRow = ByClass(root, "proj-switch-row").Single(r => TreeText(r).Contains("beta"));
            Assert.True(Click(root, FindIn(betaRow, "proj-switch-rename-btn")));
            Assert.Equal(store.ProjectByPath(@"C:\work\beta")!.Id, store.ProjectRenameId.Value);
            var input = Assert.IsType<InputElement>(One(root, "project-rename-input"));
            Assert.True(input.Focus());
            input.SelectAll();
            root.Input.DispatchTextInput("Beta 主力");
            Frames(root);
            Assert.Equal("Beta 主力", store.ProjectRenameDraft.Value);
            Assert.True(Click(root, One(root, "project-rename-save")));
            Assert.Equal("Beta 主力", store.ProjectByPath(@"C:\work\beta")!.Name);
            Assert.Equal(string.Empty, store.ProjectRenameId.Value);

            // Remove 只移出列表、保留会话
            int projectCount = store.Projects.Value.Count;
            var alphaRow = ByClass(root, "proj-switch-row").Single(r => TreeText(r).Contains("alpha"));
            Assert.True(Click(root, FindIn(alphaRow, "proj-switch-remove-btn")));
            Assert.Equal(projectCount - 1, store.Projects.Value.Count);
            Assert.Null(store.ProjectByPath(@"C:\work\alpha"));
            Assert.NotNull(store.Session(session.Id));
            Assert.Equal(@"C:\work\beta", store.Workspace.Value);

            // 文件夹操作在浏览器 Demo 宿主下给出提示而不是崩溃
            betaRow = ByClass(root, "proj-switch-row").Single(r => TreeText(r).Contains("Beta 主力"));
            Assert.True(Click(root, FindIn(betaRow, "proj-switch-folder-btn")));
            Assert.Equal(store.T("toast.project.openFolderUnsupported"), store.Toast.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void Sidebar_ProjectGroups_ShowCurrentMissingBadges_AndActions()
    {
        var (root, store) = Mount();
        try
        {
            store.OpenProjectFromStartArgs(@"C:\work\missing-dir");
            Frames(root);

            var heads = ByClass(root, "proj-head");
            Assert.Equal(store.Projects.Value.Count, heads.Count);
            Assert.True(heads.Count >= 3);
            var currentHead = heads.Single(h => h.Classes.Contains("is-current"));
            Assert.True(currentHead.Classes.Contains("is-missing"));
            Assert.Contains("missing-dir", TreeText(currentHead));
            Assert.Contains(store.T("sidebar.project.current"), TreeText(currentHead));
            Assert.NotEmpty(ByClass(root, "proj-missing-badge"));
            Assert.NotEmpty(ByClass(root, "proj-branch"));
            Assert.NotEmpty(ByClass(root, "side-project-add"));

            // 在项目头里新建会话：归属当前项目
            int before = store.Sessions.Value.Count;
            var newBtn = FindIn(currentHead, "proj-new-btn");
            Assert.True(Click(root, newBtn));
            Assert.Equal(before + 1, store.Sessions.Value.Count);
            Assert.Equal(@"C:\work\missing-dir", store.ActiveChat!.Workspace.Value);

            // 固定按钮切换固定状态
            var pin = FindIn(ByClass(root, "proj-head").Single(h => h.Classes.Contains("is-current")), "proj-pin-btn");
            Assert.True(Click(root, pin));
            Assert.True(store.ProjectByPath(@"C:\work\missing-dir")!.Pinned);
            Frames(root);
            var pinnedHead = ByClass(root, "proj-head").Single(h => h.Classes.Contains("is-current"));
            Assert.Contains("is-on", FindIn(pinnedHead, "proj-pin-btn").Classes);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void Sidebar_EmptyProject_ShowsAddEntry_AndSwitcherEmptyStateWorks()
    {
        var (root, store) = Mount();
        try
        {
            foreach (var p in store.Projects.Value.ToList())
                store.RemoveProject(p.Id);
            store.Sessions.Value = Array.Empty<ChatSession>();
            store.Dock.Value = DockState.Empty;
            Frames(root);

            Assert.False(store.HasProjects);
            Assert.Empty(store.Sessions.Value);
            Assert.NotEmpty(ByClass(root, "proj-list-empty"));
            Assert.NotEmpty(ByClass(root, "proj-list-add-btn"));
            Assert.NotEmpty(ByClass(root, "stage-empty-btn-project"));

            store.OpenProjectSwitcher();
            Frames(root);
            Assert.NotEmpty(ByClass(root, "project-hub-empty"));
            Assert.True(Click(root, One(root, "project-hub-empty-add")));
            Assert.Equal(store.T("toast.project.pickUnsupported"), store.Toast.Value);
            Assert.False(store.HasProjects);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void RecentProjectShortcut_SwitchesBackInOneClick()
    {
        var (root, store) = Mount();
        try
        {
            store.OpenProjectFromStartArgs(@"C:\work\beta");
            Frames(root);
            Assert.Equal(@"C:\work\beta", store.Workspace.Value);
            var recent = One(root, "tb-project-recent");
            Assert.Contains("alpha", TreeText(recent));

            Assert.True(Click(root, recent));
            Assert.Equal(@"C:\work\alpha", store.Workspace.Value);
            Assert.True(store.IsCurrentProject(store.ProjectByPath(@"C:\work\alpha")!));
        }
        finally { store.Dispose(); }
    }
}
