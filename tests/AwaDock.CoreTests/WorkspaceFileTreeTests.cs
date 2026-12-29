using System;
using System.Collections.Generic;
using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class WorkspaceFileTreeTests
{
    static WorkspaceFileEntry File(string path, long size = 1) =>
        new(path, path[(path.LastIndexOf('/') + 1)..], false, size, WorkspaceFiles.LanguageFor(path));

    static WorkspaceFileEntry Dir(string path) =>
        new(path, path[(path.LastIndexOf('/') + 1)..], true, 0, null);

    static List<WorkspaceFileEntry> Sample() =>
    [
        File("README.md", 10),
        File("src/Auth/TokenGuard.cs", 20),
        File("src/Auth/TokenClient.cs", 30),
        File("src/app.cs", 40),
        File("docs/design.md", 50),
        File("assets/demo.bin", 60),
        File("tests/Auth.Tests/TokenGuardTests.cs", 70),
    ];

    [Fact]
    public void Build_SynthesizesDirectories_SortsDirectoriesFirstThenName_AndComputesCounts()
    {
        var tree = WorkspaceFileTree.Build(Sample());

        Assert.False(tree.IsFiltered);
        Assert.False(tree.Truncated);
        Assert.Equal(7, tree.FileCount);
        Assert.Equal(6, tree.DirectoryCount);
        Assert.Equal(13, tree.TotalNodes);

        var top = tree.Root.Children;
        Assert.Equal(new[] { "assets", "docs", "src", "tests", "README.md" }, top.Select(n => n.Name).ToArray());
        Assert.True(top[0].IsDirectory);
        Assert.False(top[^1].IsDirectory);

        var src = tree.Root.Children.Single(n => n.Name == "src");
        Assert.Equal(new[] { "Auth", "app.cs" }, src.Children.Select(n => n.Name).ToArray());

        var auth = src.Children.Single(n => n.Name == "Auth");
        Assert.Equal(new[] { "TokenClient.cs", "TokenGuard.cs" }, auth.Children.Select(n => n.Name).ToArray());

        Assert.Equal(new[] { "assets", "docs", "src", "src/Auth", "tests", "tests/Auth.Tests" }, tree.AllDirectoryPaths.ToArray());
        Assert.Equal(50, tree.Root.Children.Single(n => n.Name == "docs").Children.Single().SizeBytes);
        Assert.Equal("Markdown", tree.Root.Children.Single(n => n.Name == "docs").Children.Single().Language);
    }

    [Fact]
    public void Build_IncludesExplicitEmptyDirectories_AndIgnoresInvalidOrDuplicatePaths()
    {
        var entries = new List<WorkspaceFileEntry>
        {
            Dir("empty"),
            Dir("nested/empty"),
            File("nested/empty/a.txt"),
            File("../escape.txt"),
            File("bad/./x.txt"),
            File("bad//y.txt"),
            null!,
        };

        var tree = WorkspaceFileTree.Build(entries);
        Assert.Contains(tree.Root.Children, n => n.Name == "empty" && n.IsDirectory && n.Children.Count == 0);
        var nested = tree.Root.Children.Single(n => n.Name == "nested");
        Assert.True(nested.Children.Single(n => n.Name == "empty").IsDirectory);
        Assert.Equal(1, tree.FileCount);
        Assert.DoesNotContain(tree.Root.Children, n => n.Name == ".." || n.Name == "bad");
    }

    [Fact]
    public void GetVisibleRows_ExpandsAndCollapsesByFolderSet_WithDepthAndMetadata()
    {
        var tree = WorkspaceFileTree.Build(Sample());

        var collapsed = tree.GetVisibleRows(Array.Empty<string>());
        Assert.Equal(5, collapsed.Count);
        Assert.All(collapsed, r => Assert.Equal(0, r.Depth));
        var assets = collapsed.First(r => r.RelativePath == "assets");
        Assert.True(assets.IsDirectory);
        Assert.False(assets.IsExpanded);
        Assert.True(assets.HasChildren);
        Assert.Equal(1, assets.ChildCount);
        Assert.Equal("assets", tree.GetVisibleRows(Array.Empty<string>()).First().RelativePath);

        var expanded = tree.GetVisibleRows(new[] { "src", "src/Auth" });
        Assert.Contains(expanded, r => r.RelativePath == "src/Auth" && r.Depth == 1 && r.IsExpanded);
        Assert.Contains(expanded, r => r.RelativePath == "src/Auth/TokenGuard.cs" && r.Depth == 2);
        Assert.DoesNotContain(expanded, r => r.RelativePath == "src/app.cs" && r.Depth != 1);
        Assert.Contains(expanded, r => r.RelativePath == "src/app.cs" && r.Depth == 1);
        // 未展开的 docs / tests 子项不可见
        Assert.DoesNotContain(expanded, r => r.RelativePath == "docs/design.md");
        Assert.DoesNotContain(expanded, r => r.RelativePath == "tests/Auth.Tests");

        // 大小写不敏感匹配展开集合
        var caseInsensitive = tree.GetVisibleRows(new[] { "SRC", "src/auth" });
        Assert.Contains(caseInsensitive, r => r.RelativePath == "src/Auth/TokenGuard.cs");

        var all = tree.GetVisibleRows(tree.AllDirectoryPaths);
        Assert.Equal(tree.FileCount, all.Count(r => !r.IsDirectory));
        Assert.All(tree.AllDirectoryPaths, d => Assert.Contains(all, r => r.RelativePath == d && r.IsDirectory && r.IsExpanded));
    }

    [Fact]
    public void Build_WithFilter_KeepsMatchesAndAncestors_AndAutoExpandsMatches()
    {
        var tree = WorkspaceFileTree.Build(Sample(), "tokenguard");
        Assert.True(tree.IsFiltered);
        Assert.Equal(2, tree.FileCount);
        Assert.Equal(4, tree.DirectoryCount); // src, src/Auth, tests, tests/Auth.Tests

        var rows = tree.GetVisibleRows(Array.Empty<string>());
        Assert.Contains(rows, r => r.RelativePath == "src" && r.IsDirectory && r.IsExpanded && r.Depth == 0);
        Assert.Contains(rows, r => r.RelativePath == "src/Auth" && r.IsDirectory && r.IsExpanded && r.Depth == 1);
        Assert.Contains(rows, r => r.RelativePath == "src/Auth/TokenGuard.cs" && r.Depth == 2);
        Assert.Contains(rows, r => r.RelativePath == "tests/Auth.Tests/TokenGuardTests.cs" && r.Depth == 2);
        Assert.DoesNotContain(rows, r => r.RelativePath == "README.md" || r.RelativePath == "docs");
        Assert.DoesNotContain(rows, r => r.RelativePath == "src/Auth/TokenClient.cs");
    }

    [Fact]
    public void Build_WithDirectoryFilterMatch_KeepsWholeSubtree_AndNoMatchIsEmpty()
    {
        var tree = WorkspaceFileTree.Build(Sample(), "docs");
        Assert.True(tree.IsFiltered);
        Assert.Equal(1, tree.FileCount);
        var rows = tree.GetVisibleRows(Array.Empty<string>());
        Assert.Contains(rows, r => r.RelativePath == "docs" && r.IsExpanded);
        Assert.Contains(rows, r => r.RelativePath == "docs/design.md" && r.Depth == 1);

        var none = WorkspaceFileTree.Build(Sample(), "zzz-no-match");
        Assert.Equal(0, none.TotalNodes);
        Assert.Empty(none.GetVisibleRows(Array.Empty<string>()));
    }

    [Fact]
    public void Build_RespectsMaxNodesAndMaxDepth_WithTruncatedFlag()
    {
        var entries = new List<WorkspaceFileEntry>
        {
            File("a/1.txt"),
            File("a/2.txt"),
            File("b/3.txt"),
            File("c/4.txt"),
            File("deep/one/two/three/four.txt"),
        };

        var limited = WorkspaceFileTree.Build(entries, maxNodes: 3);
        Assert.True(limited.Truncated);
        Assert.True(limited.TotalNodes <= 3);

        var shallow = WorkspaceFileTree.Build(entries, maxDepth: 2);
        Assert.True(shallow.Truncated);
        Assert.DoesNotContain(shallow.GetVisibleRows(shallow.AllDirectoryPaths), r => r.RelativePath.Contains("deep/", StringComparison.Ordinal));
        Assert.Equal(4, shallow.FileCount);
    }

    [Fact]
    public void Build_WithBackslashPathsAndDirectoryEntries_IsConsistent()
    {
        var entries = new List<WorkspaceFileEntry>
        {
            new(@"src\Auth\TokenGuard.cs", "TokenGuard.cs", false, 12, "C#"),
            Dir("empty"),
        };
        var tree = WorkspaceFileTree.Build(entries);
        Assert.Contains(tree.AllDirectoryPaths, d => d == "src/Auth");
        Assert.Contains(tree.AllDirectoryPaths, d => d == "empty");
        var row = tree.GetVisibleRows(tree.AllDirectoryPaths).Single(r => r.RelativePath == "src/Auth/TokenGuard.cs");
        Assert.Equal(2, row.Depth);
        Assert.Equal("C#", row.Language);
        Assert.Equal("TokenGuard.cs", row.Name);
    }

    [Fact]
    public void CollectDirectoryPaths_MatchesBuiltTree()
    {
        var entries = Sample();
        var dirs = WorkspaceFileTree.CollectDirectoryPaths(entries);
        Assert.Equal(WorkspaceFileTree.Build(entries).AllDirectoryPaths, dirs);
        Assert.Empty(WorkspaceFileTree.CollectDirectoryPaths(null));
    }
}
