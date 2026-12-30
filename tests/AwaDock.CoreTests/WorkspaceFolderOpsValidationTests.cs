using System;
using System.Diagnostics;
using System.IO;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class WorkspaceFolderOpsValidationTests
{
    const string Workspace = @"C:\repo";

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("../escape")]
    [InlineData("a/../b")]
    [InlineData("/abs/path")]
    [InlineData(@"\abs\path")]
    [InlineData("C:/drive")]
    [InlineData("a//b")]
    [InlineData("./a")]
    public void ValidateNewFolderPath_RejectsInvalidOrTraversalPaths(string path)
    {
        string error = WorkspaceOperations.ValidateNewFolderPath(Workspace, path, out _, out string full);
        Assert.NotEqual(string.Empty, error);
        Assert.Equal(string.Empty, full);
    }

    [Theory]
    [InlineData("bin")]
    [InlineData("node_modules/pkg")]
    [InlineData("docs/bin")]
    [InlineData(".git/hooks")]
    [InlineData("obj/Debug")]
    public void ValidateNewFolderPath_RejectsIgnoredDirectories(string path)
    {
        string error = WorkspaceOperations.ValidateNewFolderPath(Workspace, path, out _, out string full);
        Assert.Contains("忽略", error);
        Assert.Equal(string.Empty, full);
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("nul")]
    [InlineData("docs/COM1")]
    [InlineData("LPT1.txt")]
    public void ValidateNewFolderPath_RejectsReservedDeviceNames(string path)
    {
        string error = WorkspaceOperations.ValidateNewFolderPath(Workspace, path, out _, out _);
        Assert.Contains("保留名称", error);
    }

    [Theory]
    [InlineData("bad:name")]
    [InlineData("file.txt:ads")]
    [InlineData("bad?name")]
    [InlineData("bad*name")]
    [InlineData("trailing.")]
    [InlineData(" leading")]
    [InlineData("trailing ")]
    public void ValidateNewFolderPath_RejectsIllegalNamesAndAds(string path)
    {
        string error = WorkspaceOperations.ValidateNewFolderPath(Workspace, path, out _, out _);
        Assert.NotEqual(string.Empty, error);
    }

    [Fact]
    public void ValidateNewFolderPath_AcceptsSafeNames()
    {
        string error = WorkspaceOperations.ValidateNewFolderPath(Workspace, "docs/notes", out string display, out string full);
        Assert.Equal(string.Empty, error);
        Assert.Equal("docs/notes", display);
        Assert.Equal(System.IO.Path.GetFullPath(@"C:\repo\docs\notes"), full);

        error = WorkspaceOperations.ValidateNewFolderPath(Workspace, @"docs\中文目录", out display, out _);
        Assert.Equal(string.Empty, error);
        Assert.Equal("docs/中文目录", display);
    }

    [Fact]
    public void ValidateFolderRenamePath_RejectsMoveIntoSelf_SamePath_IgnoredAndInvalidTargets()
    {
        string error = WorkspaceOperations.ValidateFolderRenamePath(Workspace, "docs", "docs/child", out _, out _, out _, out string newFull);
        Assert.Contains("自身内部", error);
        Assert.Equal(string.Empty, newFull);

        error = WorkspaceOperations.ValidateFolderRenamePath(Workspace, "docs", "DOCS", out _, out _, out _, out _);
        Assert.Contains("相同", error);

        error = WorkspaceOperations.ValidateFolderRenamePath(Workspace, "docs", "bin/docs", out _, out _, out _, out _);
        Assert.Contains("忽略", error);

        error = WorkspaceOperations.ValidateFolderRenamePath(Workspace, "bin/docs", "docs", out _, out _, out _, out _);
        Assert.Contains("忽略", error);

        error = WorkspaceOperations.ValidateFolderRenamePath(Workspace, "docs", "../outside", out _, out _, out _, out _);
        Assert.NotEqual(string.Empty, error);

        error = WorkspaceOperations.ValidateFolderRenamePath(Workspace, "docs", "archive/docs", out string oldDisplay, out string newDisplay, out string oldFull, out string newFull2);
        Assert.Equal(string.Empty, error);
        Assert.Equal("docs", oldDisplay);
        Assert.Equal("archive/docs", newDisplay);
        Assert.Equal(System.IO.Path.GetFullPath(@"C:\repo\docs"), oldFull);
        Assert.Equal(System.IO.Path.GetFullPath(@"C:\repo\archive\docs"), newFull2);
    }

    [Fact]
    public void ValidateDeleteFolderPath_RejectsRootTraversalAndIgnored()
    {
        Assert.NotEqual(string.Empty, WorkspaceOperations.ValidateDeleteFolderPath(Workspace, "", out _, out _));
        Assert.NotEqual(string.Empty, WorkspaceOperations.ValidateDeleteFolderPath(Workspace, ".", out _, out _));
        Assert.NotEqual(string.Empty, WorkspaceOperations.ValidateDeleteFolderPath(Workspace, "../other", out _, out _));
        Assert.Contains("忽略", WorkspaceOperations.ValidateDeleteFolderPath(Workspace, "node_modules", out _, out _));
        Assert.Contains("忽略", WorkspaceOperations.ValidateDeleteFolderPath(Workspace, "docs/.git", out _, out _));
        Assert.Equal(string.Empty, WorkspaceOperations.ValidateDeleteFolderPath(Workspace, "docs", out string display, out string full));
        Assert.Equal("docs", display);
        Assert.EndsWith(@"\repo\docs", full, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidateMoveFilePath_ValidatesSourceTargetAndSameDirectory()
    {
        string error = WorkspaceOperations.ValidateMoveFilePath(Workspace, "README.md", "", out string file, out string folder, out _, out string dest);
        Assert.Equal(string.Empty, error);
        Assert.Equal("README.md", file);
        Assert.Equal(string.Empty, folder);
        Assert.EndsWith(@"\repo\README.md", dest, StringComparison.OrdinalIgnoreCase);

        error = WorkspaceOperations.ValidateMoveFilePath(Workspace, "README.md", "docs", out _, out _, out _, out dest);
        Assert.Equal(string.Empty, error);
        Assert.EndsWith(@"\repo\docs\README.md", dest, StringComparison.OrdinalIgnoreCase);

        error = WorkspaceOperations.ValidateMoveFilePath(Workspace, "docs/a.md", "docs", out _, out _, out _, out _);
        Assert.Contains("已经在目标目录", error);

        error = WorkspaceOperations.ValidateMoveFilePath(Workspace, "../secret.txt", "docs", out _, out _, out _, out _);
        Assert.NotEqual(string.Empty, error);

        error = WorkspaceOperations.ValidateMoveFilePath(Workspace, "README.md", "../outside", out _, out _, out _, out _);
        Assert.NotEqual(string.Empty, error);

        error = WorkspaceOperations.ValidateMoveFilePath(Workspace, "README.md", "bin", out _, out _, out _, out _);
        Assert.Contains("忽略", error);

        error = WorkspaceOperations.ValidateMoveFilePath(Workspace, "bin/tool.cs", "docs", out _, out _, out _, out _);
        Assert.Contains("忽略", error);
    }

    [Fact]
    public void ValidateMoveFolderPath_ValidatesTargetsCycleIgnoredAndInvalidNames()
    {
        string error = WorkspaceOperations.ValidateMoveFolderPath(
            Workspace,
            "docs",
            "archive",
            out string folder,
            out string target,
            out string folderFull,
            out string destination,
            out string destinationFull);
        Assert.Equal(string.Empty, error);
        Assert.Equal("docs", folder);
        Assert.Equal("archive", target);
        Assert.Equal("archive/docs", destination);
        Assert.EndsWith(@"\repo\docs", folderFull, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(@"\repo\archive\docs", destinationFull, StringComparison.OrdinalIgnoreCase);

        error = WorkspaceOperations.ValidateMoveFolderPath(Workspace, "archive/docs", "", out folder, out target, out _, out destination, out destinationFull);
        Assert.Equal(string.Empty, error);
        Assert.Equal("archive/docs", folder);
        Assert.Equal(string.Empty, target);
        Assert.Equal("docs", destination);
        Assert.EndsWith(@"\repo\docs", destinationFull, StringComparison.OrdinalIgnoreCase);

        // 已在目标目录 / 目标为自身或后代 / 忽略目录 / 非法字符 / 保留名 / 越界
        Assert.Contains("已经在目标目录", WorkspaceOperations.ValidateMoveFolderPath(Workspace, "docs", "", out _, out _, out _, out _, out _));
        Assert.Contains("已经在目标目录", WorkspaceOperations.ValidateMoveFolderPath(Workspace, "src/Auth", "src", out _, out _, out _, out _, out _));
        Assert.Contains("自身内部", WorkspaceOperations.ValidateMoveFolderPath(Workspace, "src", "src", out _, out _, out _, out _, out _));
        Assert.Contains("自身内部", WorkspaceOperations.ValidateMoveFolderPath(Workspace, "src", "src/Auth", out _, out _, out _, out _, out _));
        Assert.Contains("忽略", WorkspaceOperations.ValidateMoveFolderPath(Workspace, "src", "bin", out _, out _, out _, out _, out _));
        Assert.Contains("忽略", WorkspaceOperations.ValidateMoveFolderPath(Workspace, "node_modules/pkg", "docs", out _, out _, out _, out _, out _));
        Assert.NotEqual(string.Empty, WorkspaceOperations.ValidateMoveFolderPath(Workspace, "docs", "../outside", out _, out _, out _, out _, out _));
        Assert.Contains("保留名称", WorkspaceOperations.ValidateMoveFolderPath(Workspace, "docs", "CON", out _, out _, out _, out _, out _));
        Assert.Contains("保留名称", WorkspaceOperations.ValidateMoveFolderPath(Workspace, "CON", "docs", out _, out _, out _, out _, out _));
        Assert.Contains("非法字符", WorkspaceOperations.ValidateMoveFolderPath(Workspace, "docs", "bad:name", out _, out _, out _, out _, out _));
        Assert.Contains("非法字符", WorkspaceOperations.ValidateMoveFolderPath(Workspace, "bad:name", "docs", out _, out _, out _, out _, out _));
        Assert.NotEqual(string.Empty, WorkspaceOperations.ValidateMoveFolderPath(Workspace, "", "docs", out _, out _, out _, out _, out _));
        Assert.NotEqual(string.Empty, WorkspaceOperations.ValidateMoveFolderPath(Workspace, "/abs", "docs", out _, out _, out _, out _, out _));
        Assert.Equal("archive/docs", WorkspaceOperations.FolderMoveDestination("docs", "archive"));
        Assert.Equal("docs", WorkspaceOperations.FolderMoveDestination("docs", ""));
    }

    [Fact]
    public void PathHelpers_AreCaseInsensitiveAndBoundaryAware()
    {
        Assert.True(WorkspaceOperations.IsPathWithinOrEqual("docs/a.md", "docs"));
        Assert.True(WorkspaceOperations.IsPathWithinOrEqual("DOCS/Sub/a.md", "docs"));
        Assert.False(WorkspaceOperations.IsPathWithinOrEqual("docs2/a.md", "docs"));
        Assert.False(WorkspaceOperations.IsPathWithinOrEqual("docs", "docs/a.md"));
        Assert.True(WorkspaceOperations.IsPathWithinOrEqual("docs/a.md", ""));

        Assert.Equal("archive/docs/a.md", WorkspaceOperations.ReplacePathPrefix("docs/a.md", "docs", "archive/docs"));
        Assert.Equal("docs2/a.md", WorkspaceOperations.ReplacePathPrefix("docs2/a.md", "docs", "archive"));
        Assert.Equal("archive", WorkspaceOperations.ReplacePathPrefix("docs", "docs", "archive"));
        Assert.Equal("docs/a.md", WorkspaceOperations.ReplacePathPrefix("docs/a.md", "", "x"));

        Assert.Equal("src/Auth", WorkspaceOperations.ParentDisplayPath("src/Auth/TokenGuard.cs"));
        Assert.Equal(string.Empty, WorkspaceOperations.ParentDisplayPath("README.md"));
        Assert.True(WorkspaceOperations.IsIgnoredPath("src/bin/tool"));
        Assert.False(WorkspaceOperations.IsIgnoredPath("src/binary.txt"));
    }

    [Fact]
    public void ValidateNoReparsePoints_RejectsLinksInPathChain()
    {
        string root = Path.Combine(Path.GetTempPath(), "awadock-reparse-" + Guid.NewGuid().ToString("N"));
        string target = Path.Combine(root, "target");
        string link = Path.Combine(root, "link");
        Directory.CreateDirectory(target);
        bool created = false;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var psi = new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                using var process = Process.Start(psi);
                if (process is not null)
                {
                    process.WaitForExit(5000);
                    created = process.ExitCode == 0 && Directory.Exists(link);
                }
            }
            else
            {
                try
                {
                    Directory.CreateSymbolicLink(link, target);
                    created = Directory.Exists(link);
                }
                catch
                {
                    created = false;
                }
            }
            if (!created) return; // 当前环境不允许创建目录链接时跳过（Windows 本机 junction 无需管理员权限）

            Assert.False(WorkspaceOperations.IsReparsePoint(target));
            Assert.True(WorkspaceOperations.IsReparsePoint(link));
            Assert.Equal(string.Empty, WorkspaceOperations.ValidateNoReparsePoints(root, Path.Combine(target, "new.txt")));
            Assert.NotEqual(string.Empty, WorkspaceOperations.ValidateNoReparsePoints(root, Path.Combine(link, "new.txt")));
            Assert.NotEqual(string.Empty, WorkspaceOperations.ValidateNoReparsePoints(root, Path.Combine(link, "existing.txt")));
        }
        finally
        {
            if (Directory.Exists(link))
            {
                try { Directory.Delete(link, false); } catch { }
            }
            try
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
            catch
            {
            }
        }
    }
}
