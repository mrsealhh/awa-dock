using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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

public sealed class FileCachePerfTests
{
    static void WaitUntil(Func<bool> condition, int timeoutMs = 4000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            Thread.Sleep(10);
        Assert.True(condition(), "condition not met within timeout");
    }

    static async Task<AppStore> NewLoadedStore()
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, new DemoHostServices("Headless", @"C:\demo-workspace"));
        await store.EnsureWorkspaceFilesLoadedAsync();
        Assert.Equal(6, store.WorkspaceFiles.Value.Count);
        return store;
    }

    [Fact]
    public async Task GetVisibleFileRows_CachesInstances_AndInvalidatesOnFilterExpandAndListChange()
    {
        using var store = await NewLoadedStore();

        var tree = store.BuildFileTree();
        var unfiltered = store.GetVisibleFileRows();
        Assert.Same(tree, store.BuildFileTree(null));
        Assert.Same(tree, store.BuildFileTree("   "));
        Assert.Same(unfiltered, store.GetVisibleFileRows());
        Assert.Same(unfiltered, store.GetVisibleFileRows("  \t "));

        int builds = store.FileTreeBuildCount;
        int rowBuilds = store.FileVisibleRowsBuildCount;
        Assert.Same(tree, store.BuildFileTree(""));
        Assert.Same(unfiltered, store.GetVisibleFileRows(" "));
        Assert.Equal(builds, store.FileTreeBuildCount);
        Assert.Equal(rowBuilds, store.FileVisibleRowsBuildCount);

        // 筛选变化只重建一次树与一次可见行；重复以相同（含首尾空格）筛选读取命中缓存。
        var filtered = store.GetVisibleFileRows("TokenGuard");
        Assert.NotSame(unfiltered, filtered);
        Assert.Equal(2, filtered.Count(r => !r.IsDirectory));
        Assert.Equal(builds + 1, store.FileTreeBuildCount);
        Assert.Equal(rowBuilds + 1, store.FileVisibleRowsBuildCount);
        var filteredTree = store.BuildFileTree("TokenGuard");
        Assert.Same(filteredTree, store.BuildFileTree("  TokenGuard  "));
        Assert.Same(filtered, store.GetVisibleFileRows(" TokenGuard "));
        Assert.Equal(builds + 1, store.FileTreeBuildCount);
        Assert.Equal(rowBuilds + 1, store.FileVisibleRowsBuildCount);
        // 全量树缓存不会因带筛选访问而被挤掉。
        Assert.Same(tree, store.BuildFileTree());

        // 折叠 / 展开不重建目录树，只重建可见行；展开集合相同的重复读取命中缓存。
        store.CollapseAllFolders();
        var collapsed = store.GetVisibleFileRows();
        Assert.NotSame(unfiltered, collapsed);
        Assert.Equal(builds + 1, store.FileTreeBuildCount);
        Assert.Equal(rowBuilds + 2, store.FileVisibleRowsBuildCount);
        Assert.DoesNotContain(collapsed, r => r.RelativePath == "docs/design.md");
        Assert.Same(collapsed, store.GetVisibleFileRows());

        store.ExpandFolder("docs");
        var expanded = store.GetVisibleFileRows();
        Assert.NotSame(collapsed, expanded);
        Assert.Contains(expanded, r => r.RelativePath == "docs/design.md");
        Assert.Equal(builds + 1, store.FileTreeBuildCount);
        Assert.Equal(rowBuilds + 3, store.FileVisibleRowsBuildCount);
        Assert.Same(expanded, store.GetVisibleFileRows(" "));

        store.ExpandAllFolders();
        Assert.Equal(builds + 1, store.FileTreeBuildCount);
        var allExpanded = store.GetVisibleFileRows();
        Assert.Contains(allExpanded, r => r.RelativePath == "tests/Auth.Tests/TokenGuardConcurrencyTests.cs");
        Assert.Equal(builds + 1, store.FileTreeBuildCount);

        // 文件列表引用变化（新增 / 删除 / 重命名 / 刷新最终都会发布新列表）自动失效。
        store.WorkspaceFiles.Value = new[]
        {
            new WorkspaceFileEntry("x.txt", "x.txt", false, 1, "Text"),
        };
        var custom = store.GetVisibleFileRows();
        Assert.Single(custom);
        Assert.Equal("x.txt", custom[0].RelativePath);
        Assert.Equal(builds + 2, store.FileTreeBuildCount);
    }

    [Fact]
    public async Task MoveAndResetWorkspace_InvalidateCache_AndKeepTreeCorrect()
    {
        using var store = await NewLoadedStore();
        var before = store.GetVisibleFileRows();
        int builds = store.FileTreeBuildCount;

        Assert.True(await store.MoveWorkspaceFileAsync("README.md", "docs"));
        var afterFileMove = store.GetVisibleFileRows();
        Assert.NotSame(before, afterFileMove);
        Assert.Contains(afterFileMove, r => r.RelativePath == "docs/README.md" && !r.IsDirectory);
        Assert.DoesNotContain(afterFileMove, r => r.RelativePath == "README.md");
        Assert.True(store.IsFolderExpanded("docs"));
        Assert.True(store.FileTreeBuildCount > builds);

        int builds2 = store.FileTreeBuildCount;
        Assert.True(await store.MoveWorkspaceFolderAsync("docs", "src"));
        var afterFolderMove = store.GetVisibleFileRows();
        Assert.Contains(afterFolderMove, r => r.RelativePath == "src/docs/README.md");
        Assert.Contains(afterFolderMove, r => r.RelativePath == "src/docs" && r.IsDirectory && r.IsExpanded);
        Assert.DoesNotContain(afterFolderMove, r => r.RelativePath == "docs/README.md");
        Assert.True(store.IsFolderExpanded("src/docs"));
        Assert.True(store.FileTreeBuildCount > builds2);

        var rowsBeforeReset = store.GetVisibleFileRows();
        int buildsBeforeReset = store.FileTreeBuildCount;
        store.ResetWorkspaceFiles();
        WaitUntil(() => !store.FilesLoading.Value && store.WorkspaceFiles.Value.Count == 6);
        var rowsAfterReset = store.GetVisibleFileRows();
        Assert.NotSame(rowsBeforeReset, rowsAfterReset);
        // 演示宿主为内存文件系统，Reset 后仍保留已移动的路径；重置应重建树并重新展开目录。
        Assert.Contains(rowsAfterReset, r => r.RelativePath == "src/docs/README.md");
        Assert.Contains(rowsAfterReset, r => r.RelativePath == "src/docs/design.md");
        Assert.True(store.FileTreeBuildCount > buildsBeforeReset);
    }

    // ---------------------------------------------------------------- UI drag / filter cache tests

    static IEnumerable<Element> All(Element root)
    {
        foreach (var child in root.ElementChildren)
        {
            yield return child;
            foreach (var d in All(child)) yield return d;
        }
    }

    static List<Element> ByClass(UIRoot root, string cls) =>
        All(root.RootElement).Where(e => e.Classes.Contains(cls)).ToList();

    static Element One(UIRoot root, string cls) => Assert.Single(ByClass(root, cls));

    static void Frames(UIRoot root, int count = 3)
    {
        for (int i = 0; i < count; i++) root.RunFrame();
    }

    static Element DirRow(UIRoot root, string path)
    {
        var row = ByClass(root, "files-dir-row").FirstOrDefault(r => string.Equals(r.GetAttribute("title"), path, StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(row);
        return row!;
    }

    static Element FileRow(UIRoot root, string path)
    {
        var row = ByClass(root, "files-row").FirstOrDefault(r => string.Equals(r.GetAttribute("title"), path, StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(row);
        return row!;
    }

    static RawPointerEvent Pointer(RawPointerEventType type, float x, float y, PointerButtons changed) =>
        new(type, PointerType.Mouse, 1, new Point(x, y),
            type == RawPointerEventType.Move ? PointerButtons.None : PointerButtons.Left,
            type is RawPointerEventType.Up or RawPointerEventType.Cancel ? PointerButtons.None : PointerButtons.Left,
            KeyModifiers.None, TimeSpan.Zero);

    static (float X, float Y) RowPoint(Element row)
    {
        var r = row.GetBoundingClientRect();
        return ((float)(r.Left + r.Width * 0.35), (float)(r.Top + r.Height / 2));
    }

    static void BeginDrag(UIRoot root, Element row, float dx = 9, float dy = 4)
    {
        var (sx, sy) = RowPoint(row);
        root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, sx, sy, PointerButtons.Left));
        Frames(root, 2);
        root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, sx + dx, sy + dy, PointerButtons.None));
        Frames(root, 3);
    }

    static void PointerMoveTo(UIRoot root, Element target)
    {
        var r = target.GetBoundingClientRect();
        float x = (float)(r.Left + r.Width / 2);
        float y = (float)(r.Top + r.Height / 2);
        root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, x, y, PointerButtons.None));
        Frames(root, 3);
    }

    static void PressEscape(UIRoot root)
    {
        var ev = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Escape, KeyModifiers.None, false, 0, TimeSpan.Zero, "Escape");
        root.Input.DispatchKey(in ev, "Escape");
        Frames(root, 3);
    }

    [Fact]
    public void FilesPanel_DragHover_DoesNotRebuildTreeOrRows_AndFilterRebuildsOnce()
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, new DemoHostServices("Headless", @"C:\demo-workspace"));
        store.ApplyStartArgs(["--tool", "files"]);
        var pipeline = new RenderPipeline(new TestTextEngine()) { IncludeAppStyleSheets = true };
        pipeline.SetViewport(new Size(1400, 1600), 1);
        var root = new UIRoot { Pipeline = pipeline };
        try
        {
            root.Mount(new MainView { Store = store });
            Frames(root, 4);
            WaitUntil(() => store.WorkspaceFiles.Value.Count > 0 && ByClass(root, "files-tree").Count == 1);
            Frames(root, 2);

            store.CollapseAllFolders();
            store.ExpandFolder("docs");
            store.ExpandFolder("src");
            Frames(root, 3);
            var rows = store.GetVisibleFileRows();
            int builds = store.FileTreeBuildCount;
            int rowBuilds = store.FileVisibleRowsBuildCount;

            BeginDrag(root, FileRow(root, "docs/design.md"));
            Assert.Single(ByClass(root, "files-drag-ghost"));
            PointerMoveTo(root, DirRow(root, "src"));
            Assert.Contains("is-drop-target", DirRow(root, "src").Classes);
            PointerMoveTo(root, DirRow(root, "docs"));
            PointerMoveTo(root, DirRow(root, "src"));
            PointerMoveTo(root, DirRow(root, "docs"));
            Assert.Equal(builds, store.FileTreeBuildCount);
            Assert.Equal(rowBuilds, store.FileVisibleRowsBuildCount);
            Assert.Same(rows, store.GetVisibleFileRows());
            PressEscape(root);
            Assert.Empty(ByClass(root, "files-drag-ghost"));
            Assert.Equal(builds, store.FileTreeBuildCount);
            Assert.Equal(rowBuilds, store.FileVisibleRowsBuildCount);

            // 筛选输入：一次变更只重建一次目录树与可见行，后续多帧 / 重绘全部命中缓存。
            var search = Assert.IsType<InputElement>(One(root, "files-search-input"));
            Assert.True(search.Focus());
            Frames(root, 2);
            int buildsBefore = store.FileTreeBuildCount;
            int rowBuildsBefore = store.FileVisibleRowsBuildCount;
            search.SelectAll();
            root.Input.DispatchTextInput("TokenGuard");
            Frames(root, 4);
            Assert.Equal(buildsBefore + 1, store.FileTreeBuildCount);
            Assert.Equal(rowBuildsBefore + 1, store.FileVisibleRowsBuildCount);
            Assert.Contains(ByClass(root, "files-row"), r => r.GetAttribute("title") == "src/Auth/TokenGuard.cs");
            Frames(root, 3);
            Assert.Equal(buildsBefore + 1, store.FileTreeBuildCount);
            Assert.Equal(rowBuildsBefore + 1, store.FileVisibleRowsBuildCount);
        }
        finally
        {
            store.Dispose();
        }
    }
}
