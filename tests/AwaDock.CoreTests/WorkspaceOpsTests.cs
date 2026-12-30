using System;
using System.IO;
using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class WorkspaceOpsTests
{
    static string Root => Path.Combine(Path.GetTempPath(), "awadock-ops-test");

    [Theory]
    [InlineData("notes.md")]
    [InlineData("docs/notes.md")]
    [InlineData("src/Auth/TokenGuard.cs")]
    [InlineData("docs\\guide.md")]
    [InlineData(".gitignore")]
    [InlineData("a/b/c/d.txt")]
    public void ValidateNewFilePath_AcceptsSafeRelativePaths(string relativePath)
    {
        string err = WorkspaceOperations.ValidateNewFilePath(Root, relativePath, out string display, out string full);
        Assert.Equal(string.Empty, err);
        Assert.DoesNotContain("\\", display);
        Assert.False(string.IsNullOrWhiteSpace(full));
        Assert.StartsWith(Path.GetFullPath(Root), full, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("", "不能为空")]
    [InlineData("   ", "不能为空")]
    [InlineData("../secret.md", "无效")]
    [InlineData("docs/../../secret.md", "无效")]
    [InlineData("/etc/passwd", "无效")]
    [InlineData("C:\\Windows\\win.ini", "无效")]
    [InlineData("docs//notes.md", "无效")]
    public void ValidateNewFilePath_RejectsUnsafePaths(string relativePath, string expectedPart)
    {
        string err = WorkspaceOperations.ValidateNewFilePath(Root, relativePath, out _, out string full);
        Assert.Contains(expectedPart, err);
        Assert.Equal(string.Empty, full);
    }

    [Theory]
    [InlineData("bin/tool.cs")]
    [InlineData("src/obj/gen.cs")]
    [InlineData("node_modules/pkg/index.js")]
    [InlineData(".git/config")]
    [InlineData("dist/app.js")]
    [InlineData(".venv/lib.py")]
    [InlineData("coverage/report.txt")]
    [InlineData("vendor/dep.go")]
    public void ValidateNewFilePath_RejectsIgnoredDirectories(string relativePath)
    {
        string err = WorkspaceOperations.ValidateNewFilePath(Root, relativePath, out _, out string full);
        Assert.Contains("忽略", err);
        Assert.Equal(string.Empty, full);
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("con.txt")]
    [InlineData("docs/NUL.md")]
    [InlineData("AUX.txt")]
    [InlineData("COM1.log")]
    [InlineData("lpt9")]
    [InlineData("CON .txt")]
    public void ValidateNewFilePath_RejectsWindowsReservedDeviceNames(string relativePath)
    {
        string err = WorkspaceOperations.ValidateNewFilePath(Root, relativePath, out _, out string full);
        Assert.Contains("保留名称", err);
        Assert.Equal(string.Empty, full);
    }

    [Theory]
    [InlineData("bad:name.txt")]
    [InlineData("what?.md")]
    [InlineData("star*.txt")]
    [InlineData("pipe|name.txt")]
    [InlineData("quote\".txt")]
    [InlineData("angle<.txt")]
    [InlineData("angle>.txt")]
    [InlineData("trailingdot.")]
    [InlineData(" leading.txt")]
    [InlineData("trailing.txt ")]
    [InlineData("control\u0001.txt")]
    public void ValidateNewFilePath_RejectsInvalidNames(string relativePath)
    {
        string err = WorkspaceOperations.ValidateNewFilePath(Root, relativePath, out _, out string full);
        Assert.NotEqual(string.Empty, err);
        Assert.Equal(string.Empty, full);
    }

    [Fact]
    public void ValidateNewFilePath_EnforcesNameAndPathLengthLimits()
    {
        string longSegment = new string('a', WorkspaceOperations.MaxSegmentLength + 1);
        string err = WorkspaceOperations.ValidateNewFilePath(Root, longSegment, out _, out _);
        Assert.Contains("名称过长", err);

        string atLimit = new string('a', WorkspaceOperations.MaxSegmentLength) + ".txt";
        atLimit = atLimit[..WorkspaceOperations.MaxSegmentLength];
        Assert.Equal(string.Empty, WorkspaceOperations.ValidateFileNameSegments(atLimit));

        string longPath = string.Join("/", Enumerable.Repeat(new string('d', 40), 6)) + "/x.md";
        Assert.True(longPath.Length > WorkspaceOperations.MaxPathLength);
        err = WorkspaceOperations.ValidateNewFilePath(@"C:\w", longPath, out _, out _);
        Assert.Contains("路径过长", err);
    }

    [Fact]
    public void ValidateNewFilePath_RejectsBlankWorkspace()
    {
        Assert.NotEqual(string.Empty, WorkspaceOperations.ValidateNewFilePath("", "notes.md", out _, out _));
        Assert.NotEqual(string.Empty, WorkspaceOperations.ValidateNewFilePath(null, "notes.md", out _, out _));
    }

    [Fact]
    public void ValidateRenamePath_AcceptsValidRenameAndRejectsSameOrUnsafeTargets()
    {
        string err = WorkspaceOperations.ValidateRenamePath(Root, "docs/old.md", "docs/new.md", out string oldDisplay, out string newDisplay, out string oldFull, out string newFull);
        Assert.Equal(string.Empty, err);
        Assert.Equal("docs/old.md", oldDisplay);
        Assert.Equal("docs/new.md", newDisplay);
        Assert.EndsWith("old.md", oldFull, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("new.md", newFull, StringComparison.OrdinalIgnoreCase);

        // 同路径 / 仅大小写不同都视为相同
        Assert.Contains("相同", WorkspaceOperations.ValidateRenamePath(Root, "docs/old.md", "/docs/old.md".TrimStart('/'), out _, out _, out _, out _));
        Assert.Contains("相同", WorkspaceOperations.ValidateRenamePath(Root, "docs/old.md", "DOCS/OLD.MD", out _, out _, out _, out _));

        // 旧路径非法
        Assert.NotEqual(string.Empty, WorkspaceOperations.ValidateRenamePath(Root, "../outside.md", "docs/new.md", out _, out _, out _, out _));
        // 新路径非法 / 穿越 / 忽略目录 / 保留名
        Assert.NotEqual(string.Empty, WorkspaceOperations.ValidateRenamePath(Root, "docs/old.md", "../new.md", out _, out _, out _, out _));
        Assert.Contains("忽略", WorkspaceOperations.ValidateRenamePath(Root, "docs/old.md", "bin/new.cs", out _, out _, out _, out _));
        Assert.Contains("保留名称", WorkspaceOperations.ValidateRenamePath(Root, "docs/old.md", "docs/CON.txt", out _, out _, out _, out _));
        Assert.NotEqual(string.Empty, WorkspaceOperations.ValidateRenamePath(Root, "docs/old.md", "docs/bad:name.md", out _, out _, out _, out _));
    }

    [Theory]
    [InlineData("notes.md", "")]
    [InlineData("docs/notes.md", "")]
    [InlineData("bin/tool.cs", "忽略")]
    [InlineData("../secret.txt", "无效")]
    [InlineData("/etc/passwd", "无效")]
    [InlineData("C:\\Windows\\win.ini", "无效")]
    public void ValidateDeletePath_OnlyAllowsWorkspaceFiles(string relativePath, string expectedPart)
    {
        string err = WorkspaceOperations.ValidateDeletePath(Root, relativePath, out string display, out string full);
        if (expectedPart.Length == 0)
        {
            Assert.Equal(string.Empty, err);
            Assert.Equal(relativePath.Replace('\\', '/'), display);
            Assert.False(string.IsNullOrEmpty(full));
        }
        else
        {
            Assert.Contains(expectedPart, err);
            Assert.Equal(string.Empty, full);
        }
    }

    [Fact]
    public void IsSameVersion_AndHasConflict_CoverAllVersionStates()
    {
        string v1 = WorkspaceFiles.ComputeContentVersion("one");
        string v2 = WorkspaceFiles.ComputeContentVersion("two");

        Assert.True(WorkspaceOperations.IsSameVersion(v1, v1));
        Assert.False(WorkspaceOperations.IsSameVersion(v1, v2));
        Assert.False(WorkspaceOperations.IsSameVersion("", ""));
        Assert.False(WorkspaceOperations.IsSameVersion(null, null));
        Assert.False(WorkspaceOperations.IsSameVersion(v1, null));

        // 期望版本为空：磁盘上已存在才算冲突
        Assert.False(WorkspaceOperations.HasConflict(null, null, false));
        Assert.False(WorkspaceOperations.HasConflict("", "", false));
        Assert.True(WorkspaceOperations.HasConflict("", "", true));
        Assert.True(WorkspaceOperations.HasConflict(null, v1, true));

        // 期望版本非空：磁盘缺失或版本不一致即冲突
        Assert.True(WorkspaceOperations.HasConflict(v1, "", false));
        Assert.True(WorkspaceOperations.HasConflict(v1, v1, false));
        Assert.True(WorkspaceOperations.HasConflict(v1, v2, true));
        Assert.True(WorkspaceOperations.HasConflict(v1, "", true));
        Assert.False(WorkspaceOperations.HasConflict(v1, v1, true));
    }

    [Fact]
    public void SuggestCopyPath_ProducesDeterministicNonConflictingNames()
    {
        Assert.Equal("notes copy.md", WorkspaceOperations.SuggestCopyPath("notes.md"));
        Assert.Equal("notes copy.md", WorkspaceOperations.SuggestCopyPath("notes.md", Array.Empty<string>()));

        string[] existing = ["notes.md", "NOTES COPY.MD"];
        Assert.Equal("notes copy 2.md", WorkspaceOperations.SuggestCopyPath("notes.md", existing));

        string[] existing3 = ["notes.md", "notes copy.md", "notes copy 2.md"];
        Assert.Equal("notes copy 3.md", WorkspaceOperations.SuggestCopyPath("notes.md", existing3));

        Assert.Equal("docs/a.b copy.cs", WorkspaceOperations.SuggestCopyPath("docs/a.b.cs"));
        Assert.Equal("docs/guide copy 2.md", WorkspaceOperations.SuggestCopyPath("docs/guide.md", ["docs/Guide Copy.md"]));
        Assert.Equal(".gitignore copy", WorkspaceOperations.SuggestCopyPath(".gitignore"));
        Assert.Equal("README copy", WorkspaceOperations.SuggestCopyPath("README"));
        Assert.Equal(string.Empty, WorkspaceOperations.SuggestCopyPath(""));
    }

    [Fact]
    public void ValidateNoReparsePoints_AcceptsNewPathInsideWorkspaceAndRejectsOutside()
    {
        string root = Path.Combine(Path.GetTempPath(), "awadock-reparse-root");
        string target = Path.Combine(root, "docs", "new.md");
        Assert.Equal(string.Empty, WorkspaceOperations.ValidateNoReparsePoints(root, target));
        Assert.NotEqual(string.Empty, WorkspaceOperations.ValidateNoReparsePoints(root, Path.Combine(Path.GetTempPath(), "elsewhere.md")));
        Assert.NotEqual(string.Empty, WorkspaceOperations.ValidateNoReparsePoints("", target));
        Assert.False(WorkspaceOperations.IsReparsePoint(null));
        Assert.False(WorkspaceOperations.IsReparsePoint(Path.Combine(root, "does-not-exist.md")));
    }

    [Fact]
    public void ValidateNoReparsePoints_RejectsSymlinkedDirectoryWhenSupported()
    {
        string root = Path.Combine(Path.GetTempPath(), "awadock-reparse-" + Guid.NewGuid().ToString("N"));
        string outside = Path.Combine(Path.GetTempPath(), "awadock-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(outside);
        string link = Path.Combine(root, "link");
        try
        {
            try
            {
                Directory.CreateSymbolicLink(link, outside);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
            {
                return; // 当前环境无创建符号链接权限，跳过（纯路径校验仍由其它测试覆盖）
            }
            Assert.True(WorkspaceOperations.IsReparsePoint(link));
            string err = WorkspaceOperations.ValidateNoReparsePoints(root, Path.Combine(link, "escape.md"));
            Assert.Contains("符号链接", err);
        }
        finally
        {
            try
            {
                if (Directory.Exists(link)) Directory.Delete(link);
            }
            catch
            {
            }
            try { Directory.Delete(root, recursive: true); } catch { }
            try { Directory.Delete(outside, recursive: true); } catch { }
        }
    }
}
