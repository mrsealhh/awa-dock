using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Services;
using Xunit;

namespace AwaDock.Tests;

public sealed class FolderOpsHostTests
{
    [Fact]
    public async Task DemoHost_FolderOperations_CreateRenameDeleteAndMoveFile()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        string ws = host.DefaultWorkspace;
        Assert.IsAssignableFrom<IWorkspaceFolderOpsHost>(host);

        // 创建嵌套目录与重复 / 校验失败
        var created = await host.CreateWorkspaceFolderAsync(ws, @"notes\sub", CancellationToken.None);
        Assert.True(created.Ok);
        Assert.Equal("notes/sub", created.RelativePath);

        var duplicate = await host.CreateWorkspaceFolderAsync(ws, "notes/sub", CancellationToken.None);
        Assert.False(duplicate.Ok);
        Assert.Contains("已存在", duplicate.Error);

        Assert.False((await host.CreateWorkspaceFolderAsync(ws, "../escape", CancellationToken.None)).Ok);
        Assert.Contains("忽略", (await host.CreateWorkspaceFolderAsync(ws, "bin", CancellationToken.None)).Error);
        Assert.Contains("保留名称", (await host.CreateWorkspaceFolderAsync(ws, "CON", CancellationToken.None)).Error);
        Assert.False((await host.CreateWorkspaceFolderAsync(ws, "README.md", CancellationToken.None)).Ok);

        // 目录内新建文件后整体重命名（跨目录移动）
        Assert.True((await host.CreateWorkspaceFileAsync(ws, "notes/sub/a.txt", "alpha", CancellationToken.None)).Ok);
        Assert.True((await host.CreateWorkspaceFileAsync(ws, "notes/sub/b.txt", "beta", CancellationToken.None)).Ok);

        var renamed = await host.RenameWorkspaceFolderAsync(ws, "notes", "archive/notes", CancellationToken.None);
        Assert.True(renamed.Ok);
        Assert.Equal("archive/notes", renamed.RelativePath);
        Assert.Equal("notes", renamed.OldRelativePath);

        var list = await host.ListWorkspaceFilesAsync(ws, CancellationToken.None);
        Assert.DoesNotContain(list, f => f.RelativePath.StartsWith("notes/", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(list, f => f.RelativePath == "archive/notes/sub/a.txt");
        Assert.Contains(list, f => f.RelativePath == "archive/notes/sub/b.txt");
        Assert.Equal("alpha", (await host.ReadWorkspaceFileAsync(ws, "archive/notes/sub/a.txt", CancellationToken.None)).Text);

        // 重命名拒绝：移入自身子目录、目标已存在、忽略目录
        var intoSelf = await host.RenameWorkspaceFolderAsync(ws, "archive", "archive/child", CancellationToken.None);
        Assert.False(intoSelf.Ok);
        Assert.Contains("自身内部", intoSelf.Error);
        Assert.False((await host.RenameWorkspaceFolderAsync(ws, "archive/notes", "docs", CancellationToken.None)).Ok);
        Assert.Contains("忽略", (await host.RenameWorkspaceFolderAsync(ws, "archive/notes", "bin/notes", CancellationToken.None)).Error);

        // 移动文件到目录 / 根目录 / 拒绝不存在目录与忽略目录
        var moved = await host.MoveWorkspaceFileAsync(ws, "archive/notes/sub/a.txt", "docs", CancellationToken.None);
        Assert.True(moved.Ok);
        Assert.Equal("docs/a.txt", moved.RelativePath);
        Assert.Equal("alpha", (await host.ReadWorkspaceFileAsync(ws, "docs/a.txt", CancellationToken.None)).Text);
        Assert.NotEqual(string.Empty, (await host.ReadWorkspaceFileAsync(ws, "archive/notes/sub/a.txt", CancellationToken.None)).Error);

        var movedRoot = await host.MoveWorkspaceFileAsync(ws, "docs/a.txt", "", CancellationToken.None);
        Assert.True(movedRoot.Ok);
        Assert.Equal("a.txt", movedRoot.RelativePath);
        Assert.Equal("alpha", (await host.ReadWorkspaceFileAsync(ws, "a.txt", CancellationToken.None)).Text);

        Assert.False((await host.MoveWorkspaceFileAsync(ws, "a.txt", "missing-folder", CancellationToken.None)).Ok);
        Assert.Contains("忽略", (await host.MoveWorkspaceFileAsync(ws, "a.txt", "bin", CancellationToken.None)).Error);
        Assert.Contains("已经在目标目录", (await host.MoveWorkspaceFileAsync(ws, "README.md", "", CancellationToken.None)).Error);
        Assert.Contains("忽略", (await host.MoveWorkspaceFileAsync(ws, "README.md", "node_modules", CancellationToken.None)).Error);

        var movedReadme = await host.MoveWorkspaceFileAsync(ws, "README.md", "docs", CancellationToken.None);
        Assert.True(movedReadme.Ok);
        Assert.Equal("docs/README.md", movedReadme.RelativePath);
        Assert.StartsWith("# AwaDock 演示工作区", (await host.ReadWorkspaceFileAsync(ws, "docs/README.md", CancellationToken.None)).Text);
        Assert.Contains("已经在目标目录", (await host.MoveWorkspaceFileAsync(ws, "docs/README.md", "docs", CancellationToken.None)).Error);
        var movedBack = await host.MoveWorkspaceFileAsync(ws, "docs/README.md", "", CancellationToken.None);
        Assert.True(movedBack.Ok);
        Assert.Equal("README.md", movedBack.RelativePath);
        Assert.Contains("# AwaDock 演示工作区", (await host.ReadWorkspaceFileAsync(ws, "README.md", CancellationToken.None)).Text);

        // 递归删除目录：移除其下全部文件
        var deleted = await host.DeleteWorkspaceFolderAsync(ws, "archive", CancellationToken.None);
        Assert.True(deleted.Ok);
        list = await host.ListWorkspaceFilesAsync(ws, CancellationToken.None);
        Assert.DoesNotContain(list, f => f.RelativePath.StartsWith("archive/", StringComparison.OrdinalIgnoreCase));
        Assert.NotEqual(string.Empty, (await host.ReadWorkspaceFileAsync(ws, "archive/notes/sub/b.txt", CancellationToken.None)).Error);

        var missingDelete = await host.DeleteWorkspaceFolderAsync(ws, "archive", CancellationToken.None);
        Assert.False(missingDelete.Ok);
        Assert.Contains("不存在", missingDelete.Error);
        Assert.Contains("忽略", (await host.DeleteWorkspaceFolderAsync(ws, "bin", CancellationToken.None)).Error);
        Assert.False((await host.DeleteWorkspaceFolderAsync(ws, "README.md", CancellationToken.None)).Ok);
        Assert.False((await host.DeleteWorkspaceFolderAsync(ws, "../outside", CancellationToken.None)).Ok);
    }
}
