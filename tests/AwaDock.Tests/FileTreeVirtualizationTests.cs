using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using AwaDock.Core;
using AwaDock.Pages;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI;
using AwAUI.Text.Testing;
using AwAUI.UI;
using Xunit;

namespace AwaDock.Tests;

public sealed class FileTreeVirtualizationTests
{
    static (UIRoot Root, AppStore Store) Mount()
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, new DemoHostServices("Headless", @"C:\demo-workspace"));
        store.ApplyStartArgs(["--tool", "files"]);
        var pipeline = new RenderPipeline(new TestTextEngine()) { IncludeAppStyleSheets = true };
        pipeline.SetViewport(new Size(1400, 1600), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(new MainView { Store = store });
        Frames(root, 4);
        WaitUntil(() => store.WorkspaceFiles.Value.Count > 0 && ByClass(root, "files-tree").Count == 1);
        Frames(root, 3);
        return (root, store);
    }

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

    static void WaitUntil(Func<bool> condition, int timeoutMs = 4000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            Thread.Sleep(10);
        Assert.True(condition(), "condition not met within timeout");
    }

    static bool Click(UIRoot root, Element el)
    {
        bool ok = root.Input.DispatchClick(el);
        Frames(root, 3);
        return ok;
    }

    static Element DirRow(UIRoot root, string path)
    {
        var row = ByClass(root, "files-dir-row").FirstOrDefault(r => string.Equals(r.GetAttribute("title"), path, StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(row);
        return row!;
    }

    static List<WorkspaceFileEntry> RootFiles(int count) =>
        Enumerable.Range(0, count)
            .Select(i =>
            {
                string name = "f" + i.ToString("0000") + ".txt";
                return new WorkspaceFileEntry(name, name, false, 16 + i % 5, "Text");
            })
            .ToList();

    static List<WorkspaceFileEntry> NestedFiles(string folder, int count) =>
        Enumerable.Range(0, count)
            .Select(i =>
            {
                string name = "item" + i.ToString("0000") + ".txt";
                string path = folder + "/" + name;
                return new WorkspaceFileEntry(path, path, false, 32 + i % 7, "Text");
            })
            .ToList();

    static List<string> RowTitles(UIRoot root) =>
        ByClass(root, "files-tree-row")
            .Select(r => r.GetAttribute("title") ?? string.Empty)
            .ToList();

    [Fact]
    public void SmallTree_RemainsFullyRendered_AndClickStillExpands()
    {
        var (root, store) = Mount();
        try
        {
            Assert.Empty(ByClass(root, "files-tree-spacer"));
            Assert.Equal(6, ByClass(root, "files-row").Count);
            Assert.True(Click(root, DirRow(root, "docs")));
            Assert.False(store.IsFolderExpanded("docs"));
            Assert.Equal(5, ByClass(root, "files-row").Count);
            Assert.True(Click(root, DirRow(root, "docs")));
            Assert.True(store.IsFolderExpanded("docs"));
            Assert.Equal(6, ByClass(root, "files-row").Count);
            Assert.Empty(ByClass(root, "files-tree-spacer"));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void LargeTree_MountsOnlyWindowRows_AndScrollsToStartMiddleEnd()
    {
        var (root, store) = Mount();
        try
        {
            store.WorkspaceFiles.Value = RootFiles(1000);
            Frames(root, 4);

            var tree = One(root, "files-tree");
            var titles = RowTitles(root);
            Assert.InRange(titles.Count, 1, 30);
            Assert.Equal("f0000.txt", titles[0]);
            Assert.Contains("f0005.txt", titles);
            Assert.DoesNotContain("f0500.txt", titles);
            Assert.DoesNotContain("f0999.txt", titles);
            var bottomSpacers = ByClass(root, "files-tree-spacer-bottom");
            Assert.Single(bottomSpacers);
            Assert.Empty(ByClass(root, "files-tree-spacer-top"));
            Assert.Contains("height:", bottomSpacers[0].GetAttribute("style") ?? string.Empty);

            var controller = tree.ScrollController;
            Assert.NotNull(controller);
            Assert.True(controller!.ContentSize.Height > FileTreeWindow.RowStride * 900,
                $"virtualized content height too small: {controller.ContentSize.Height}");

            int middleRow = 500;
            controller.JumpTo(0, middleRow * FileTreeWindow.RowStride);
            Frames(root, 4);
            titles = RowTitles(root);
            Assert.InRange(titles.Count, 1, 30);
            Assert.Contains("f0500.txt", titles);
            Assert.DoesNotContain("f0000.txt", titles);
            Assert.DoesNotContain("f0999.txt", titles);
            Assert.Single(ByClass(root, "files-tree-spacer-top"));
            Assert.Single(ByClass(root, "files-tree-spacer-bottom"));

            tree = One(root, "files-tree");
            controller = tree.ScrollController!;
            double maxY = Math.Max(0, controller.ContentSize.Height - controller.ViewportSize.Height);
            controller.JumpTo(0, maxY);
            Frames(root, 4);
            titles = RowTitles(root);
            Assert.InRange(titles.Count, 1, 30);
            Assert.Contains("f0999.txt", titles);
            Assert.DoesNotContain("f0500.txt", titles);
            Assert.DoesNotContain("f0000.txt", titles);
            Assert.Single(ByClass(root, "files-tree-spacer-top"));
            Assert.Empty(ByClass(root, "files-tree-spacer-bottom"));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public void LargeFolderExpand_FilterAndClear_RecomputeWindowBounds()
    {
        var (root, store) = Mount();
        try
        {
            store.WorkspaceFiles.Value = NestedFiles("big", 500);
            Frames(root, 4);
            Assert.Single(ByClass(root, "files-tree-row"));
            Assert.Equal("big", DirRow(root, "big").GetAttribute("title"));

            Assert.True(Click(root, DirRow(root, "big")));
            Frames(root, 3);
            var titles = RowTitles(root);
            Assert.InRange(titles.Count, 2, 30);
            Assert.Equal("big", titles[0]);
            Assert.DoesNotContain("big/item0499.txt", titles);
            Assert.Single(ByClass(root, "files-tree-spacer-bottom"));

            var search = Assert.IsType<InputElement>(One(root, "files-search-input"));
            Assert.True(search.Focus());
            Frames(root, 2);
            search.SelectAll();
            root.Input.DispatchTextInput("item0499");
            Frames(root, 4);
            titles = RowTitles(root);
            Assert.Contains("big/item0499.txt", titles);
            Assert.DoesNotContain("big/item0400.txt", titles);
            Assert.Empty(ByClass(root, "files-tree-spacer"));

            Assert.True(Click(root, One(root, "files-search-clear")));
            Frames(root, 4);
            titles = RowTitles(root);
            Assert.InRange(titles.Count, 2, 30);
            Assert.Equal("big", titles[0]);
            Assert.DoesNotContain("big/item0499.txt", titles);

            search = Assert.IsType<InputElement>(One(root, "files-search-input"));
            Assert.True(search.Focus());
            Frames(root, 2);
            search.SelectAll();
            root.Input.DispatchTextInput("item04");
            Frames(root, 4);
            titles = RowTitles(root);
            Assert.InRange(titles.Count, 1, 30);
            Assert.Contains("big/item0400.txt", titles);
            Assert.DoesNotContain("big/item0499.txt", titles);
            Assert.Single(ByClass(root, "files-tree-spacer-bottom"));
        }
        finally
        {
            store.Dispose();
        }
    }
}
