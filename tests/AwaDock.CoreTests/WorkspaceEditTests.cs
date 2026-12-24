using System;
using System.IO;
using System.Linq;
using System.Text;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class WorkspaceEditTests
{
    static string TempRoot() => Path.Combine(Path.GetTempPath(), "awadock-edit-test");

    [Fact]
    public void ValidateWriteText_ChecksNullNulAndEditableSizeLimit()
    {
        Assert.Equal(string.Empty, WorkspaceFiles.ValidateWriteText("hello 世界\n"));
        Assert.Equal(string.Empty, WorkspaceFiles.ValidateWriteText(string.Empty));
        Assert.NotEqual(string.Empty, WorkspaceFiles.ValidateWriteText(null));
        Assert.Contains("空字符", WorkspaceFiles.ValidateWriteText("a\0b"));

        string atLimit = new string('a', WorkspaceFiles.MaxEditableBytes);
        Assert.Equal(string.Empty, WorkspaceFiles.ValidateWriteText(atLimit));

        string overLimit = new string('a', WorkspaceFiles.MaxEditableBytes + 1);
        string error = WorkspaceFiles.ValidateWriteText(overLimit);
        Assert.Contains("1 MB", error);
        Assert.Equal(1024 * 1024, WorkspaceFiles.MaxEditableBytes);
    }

    [Fact]
    public void ValidateWriteText_MeasuresUtf8BytesNotCharCount()
    {
        // 每个中文字符 3 字节；字符数低于上限，但 UTF-8 字节数超过上限。
        string chineseOver = new string('中', (WorkspaceFiles.MaxEditableBytes / 3) + 2);
        Assert.True(chineseOver.Length < WorkspaceFiles.MaxEditableBytes);
        Assert.NotEqual(string.Empty, WorkspaceFiles.ValidateWriteText(chineseOver));
    }

    [Fact]
    public void ValidateEditablePath_AcceptsSafeWorkspacePathsAndNormalizesDisplay()
    {
        string root = TempRoot();
        string err = WorkspaceFiles.ValidateEditablePath(root, @"src\Auth\TokenGuard.cs", out string display, out string full);
        Assert.Equal(string.Empty, err);
        Assert.Equal("src/Auth/TokenGuard.cs", display);
        Assert.Equal(Path.Combine(root, "src", "Auth", "TokenGuard.cs"), full);

        string newFileErr = WorkspaceFiles.ValidateEditablePath(root, "docs/new-file.md", out string newDisplay, out string newFull);
        Assert.Equal(string.Empty, newFileErr);
        Assert.Equal("docs/new-file.md", newDisplay);
        Assert.Equal(Path.Combine(root, "docs", "new-file.md"), newFull);
    }

    [Theory]
    [InlineData("", "不能为空")]
    [InlineData("   ", "不能为空")]
    [InlineData("../secret.txt", "无效")]
    [InlineData(@"..\secret.txt", "无效")]
    [InlineData("src/../../secret.txt", "无效")]
    [InlineData("/etc/passwd", "无效")]
    [InlineData(@"C:\Windows\win.ini", "无效")]
    [InlineData("C:secret.txt", "无效")]
    [InlineData("src//Auth/TokenGuard.cs", "无效")]
    [InlineData("src/Auth/TokenGuard.cs\0.txt", "无效")]
    public void ValidateEditablePath_RejectsUnsafeAndMalformedPaths(string relativePath, string expectedErrorPart)
    {
        string err = WorkspaceFiles.ValidateEditablePath(TempRoot(), relativePath, out _, out string full);
        Assert.Contains(expectedErrorPart, err);
        Assert.Equal(string.Empty, full);
    }

    [Theory]
    [InlineData("bin/tool.cs")]
    [InlineData("src/obj/gen.cs")]
    [InlineData("node_modules/pkg/index.js")]
    [InlineData(".git/config")]
    [InlineData("dist/app.js")]
    [InlineData("BIN/tool.cs")]
    public void ValidateEditablePath_RejectsIgnoredDirectories(string relativePath)
    {
        string err = WorkspaceFiles.ValidateEditablePath(TempRoot(), relativePath, out _, out string full);
        Assert.Contains("忽略", err);
        Assert.Equal(string.Empty, full);
    }

    [Fact]
    public void ValidateEditablePath_RejectsBlankWorkspace()
    {
        Assert.NotEqual(string.Empty, WorkspaceFiles.ValidateEditablePath("", "README.md", out _, out _));
        Assert.NotEqual(string.Empty, WorkspaceFiles.ValidateEditablePath(null, "README.md", out _, out _));
    }

    [Fact]
    public void IsEditableContent_AllowsTextAndRejectsBinaryTruncatedErrorImageAndOversize()
    {
        byte[] textBytes = Encoding.UTF8.GetBytes("# Hello\nbody");
        var text = WorkspaceFiles.CreateContent("README.md", textBytes);
        Assert.True(WorkspaceFiles.IsEditableContent(text));

        Assert.False(WorkspaceFiles.IsEditableContent(null));
        Assert.False(WorkspaceFiles.IsEditableContent(new WorkspaceFileContent("a.txt", "", "Text", 0, false, false, "错误")));
        Assert.False(WorkspaceFiles.IsEditableContent(new WorkspaceFileContent("big.txt", "abc", "Text", 2_000_000, false, true, string.Empty)));
        Assert.False(WorkspaceFiles.IsEditableContent(new WorkspaceFileContent("blob.bin", "", "Binary", 128, true, false, string.Empty)));
        Assert.False(WorkspaceFiles.IsEditableContent(new WorkspaceFileContent("assets/logo.png", "", "Image", 100, true, false, string.Empty)));
        Assert.False(WorkspaceFiles.IsEditableContent(new WorkspaceFileContent("assets/weird.png", "text", "Text", 100, false, false, string.Empty)));
        Assert.False(WorkspaceFiles.IsEditableContent(new WorkspaceFileContent("huge.txt", new string('a', WorkspaceFiles.MaxEditableBytes + 1), "Text", WorkspaceFiles.MaxEditableBytes + 1, false, false, string.Empty)));
    }

    [Theory]
    [InlineData("assets/logo.png", true, "image/png")]
    [InlineData("assets/photo.JPG", true, "image/jpeg")]
    [InlineData("assets/photo.jpeg", true, "image/jpeg")]
    [InlineData("assets/anim.gif", true, "image/gif")]
    [InlineData("assets/pic.webp", true, "image/webp")]
    [InlineData("assets/icon.ico", true, "image/x-icon")]
    [InlineData("assets/pic.bmp", true, "image/bmp")]
    [InlineData("README.md", false, "application/octet-stream")]
    [InlineData("vector.svg", false, "application/octet-stream")]
    [InlineData("", false, "application/octet-stream")]
    [InlineData(null, false, "application/octet-stream")]
    public void ImageHelpers_DetectRasterImagesAndMimeTypes(string? path, bool isImage, string contentType)
    {
        Assert.Equal(isImage, WorkspaceFiles.IsRasterImagePath(path));
        Assert.Equal(contentType, WorkspaceFiles.ImageContentTypeFor(path));
    }

    [Fact]
    public void BuildImageDataUrl_UsesMimeAndBase64AndRejectsEmpty()
    {
        byte[] bytes = [0x89, 0x50, 0x4E, 0x47];
        string url = WorkspaceFiles.BuildImageDataUrl("assets/logo.png", bytes);
        Assert.Equal("data:image/png;base64," + Convert.ToBase64String(bytes), url);
        Assert.Equal(string.Empty, WorkspaceFiles.BuildImageDataUrl("assets/logo.png", Array.Empty<byte>()));
        Assert.Equal(string.Empty, WorkspaceFiles.BuildImageDataUrl("assets/logo.png", null));
        Assert.Equal(2 * 1024 * 1024, WorkspaceFiles.MaxImageBytes);
    }

    [Fact]
    public void ComputeContentVersion_IsStableLengthFixedAndSensitiveToContent()
    {
        string a = WorkspaceFiles.ComputeContentVersion("hello");
        string b = WorkspaceFiles.ComputeContentVersion("hello");
        string c = WorkspaceFiles.ComputeContentVersion("hello!");
        string empty = WorkspaceFiles.ComputeContentVersion(string.Empty);
        string nullValue = WorkspaceFiles.ComputeContentVersion(null);

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.Equal(16, a.Length);
        Assert.All(a, ch => Assert.True((ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f')));
        Assert.Equal(empty, nullValue);
        Assert.NotEqual(a, empty);
    }
}
