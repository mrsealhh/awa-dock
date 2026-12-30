using System;
using System.IO;
using System.Text;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class WorkspaceFilesTests
{
    [Theory]
    [InlineData(".git", true)]
    [InlineData(".vs", true)]
    [InlineData(".idea", true)]
    [InlineData("bin", true)]
    [InlineData("obj", true)]
    [InlineData("node_modules", true)]
    [InlineData("dist", true)]
    [InlineData("build", true)]
    [InlineData("artifacts", true)]
    [InlineData("packages", true)]
    [InlineData("TestResults", true)]
    [InlineData(".next", true)]
    [InlineData("out", true)]
    [InlineData("target", true)]
    [InlineData("BIN", true)]
    [InlineData(".venv", true)]
    [InlineData("venv", true)]
    [InlineData("__pycache__", true)]
    [InlineData(".pytest_cache", true)]
    [InlineData(".mypy_cache", true)]
    [InlineData(".ruff_cache", true)]
    [InlineData(".tox", true)]
    [InlineData(".turbo", true)]
    [InlineData(".cache", true)]
    [InlineData(".gradle", true)]
    [InlineData(".mvn", true)]
    [InlineData("vendor", true)]
    [InlineData("Pods", true)]
    [InlineData("DerivedData", true)]
    [InlineData("coverage", true)]
    [InlineData(".nyc_output", true)]
    [InlineData(".nuxt", true)]
    [InlineData(".svelte-kit", true)]
    [InlineData(".angular", true)]
    [InlineData(".parcel-cache", true)]
    [InlineData("COVERAGE", true)]
    [InlineData("src", false)]
    [InlineData("docs", false)]
    [InlineData("Auth.Tests", false)]
    [InlineData("tmp", false)]
    [InlineData("builder", false)]
    [InlineData("vendor-src", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsIgnoredDirectory_MatchesCaseInsensitiveBuildAndToolFolders(string? name, bool expected)
    {
        Assert.Equal(expected, WorkspaceFiles.IsIgnoredDirectory(name));
    }

    [Theory]
    [InlineData("src/Auth/TokenGuard.cs", "C#")]
    [InlineData("src/Auth/TokenGuard.csx", "C# Script")]
    [InlineData("src/App.xaml", "XAML")]
    [InlineData("src/App.axaml", "AXAML")]
    [InlineData("src/Components/FilesPanel.awaui", "AwAUI")]
    [InlineData("appsettings.json", "JSON")]
    [InlineData("README.md", "Markdown")]
    [InlineData("docs/notes.markdown", "Markdown")]
    [InlineData("src/AwaDock.csproj", "MSBuild")]
    [InlineData("AwaDock.slnx", "Solution")]
    [InlineData("config.xml", "XML")]
    [InlineData("ci.yml", "YAML")]
    [InlineData("web/app.ts", "TypeScript")]
    [InlineData("web/app.tsx", "TSX")]
    [InlineData("web/app.js", "JavaScript")]
    [InlineData("web/app.jsx", "JSX")]
    [InlineData("styles/app.css", "CSS")]
    [InlineData("wwwroot/index.html", "HTML")]
    [InlineData("scripts/build.ps1", "PowerShell")]
    [InlineData("scripts/run.sh", "Shell")]
    [InlineData("tools/check.py", "Python")]
    [InlineData("server/Main.java", "Java")]
    [InlineData("cmd/main.go", "Go")]
    [InlineData("core/lib.rs", "Rust")]
    [InlineData("native/a.cpp", "C++")]
    [InlineData("native/a.h", "C/C++")]
    [InlineData("db/schema.sql", "SQL")]
    [InlineData("Cargo.toml", "TOML")]
    [InlineData("notes.txt", "Text")]
    [InlineData("assets/logo.png", "Image")]
    [InlineData("Dockerfile", "Dockerfile")]
    [InlineData(".gitignore", "Config")]
    [InlineData("UNKNOWN.weirdext", "Text")]
    public void LanguageFor_DetectsCommonExtensionsAndNames(string path, string expected)
    {
        Assert.Equal(expected, WorkspaceFiles.LanguageFor(path));
    }

    [Fact]
    public void IsBinary_DetectsNulAndControlHeavySamples()
    {
        Assert.False(WorkspaceFiles.IsBinary(Array.Empty<byte>()));
        Assert.False(WorkspaceFiles.IsBinary(Encoding.UTF8.GetBytes("class TokenGuard { }\n// 中文注释\n")));
        Assert.True(WorkspaceFiles.IsBinary(new byte[] { (byte)'a', 0, (byte)'b' }));
        Assert.True(WorkspaceFiles.IsBinary(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }));
        Assert.False(WorkspaceFiles.IsBinary(null));
    }

    [Fact]
    public void NormalizeWorkspacePath_AcceptsRelativePathsInsideWorkspace()
    {
        string root = Path.Combine(Path.GetTempPath(), "awadock-ws-test");
        string? full = WorkspaceFiles.NormalizeWorkspacePath(root, "src/Auth/TokenGuard.cs");
        Assert.NotNull(full);
        Assert.Equal(Path.Combine(root, "src", "Auth", "TokenGuard.cs"), full);

        string? withBackslashes = WorkspaceFiles.NormalizeWorkspacePath(root, @"docs\design.md");
        Assert.Equal(Path.Combine(root, "docs", "design.md"), withBackslashes);
    }

    [Theory]
    [InlineData("../secret.txt")]
    [InlineData(@"..\secret.txt")]
    [InlineData("src/../../secret.txt")]
    [InlineData("src/./TokenGuard.cs")]
    [InlineData("/etc/passwd")]
    [InlineData(@"C:\Windows\win.ini")]
    [InlineData("C:secret.txt")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("src//Auth/TokenGuard.cs")]
    [InlineData("src/Auth/TokenGuard.cs\0.txt")]
    public void NormalizeWorkspacePath_RejectsTraversalRootedAndMalformedPaths(string relativePath)
    {
        string root = Path.Combine(Path.GetTempPath(), "awadock-ws-test");
        Assert.Null(WorkspaceFiles.NormalizeWorkspacePath(root, relativePath));
    }

    [Fact]
    public void NormalizeWorkspacePath_RejectsBlankWorkspaceAndTrailingSlashEscape()
    {
        Assert.Null(WorkspaceFiles.NormalizeWorkspacePath("", "README.md"));
        Assert.Null(WorkspaceFiles.NormalizeWorkspacePath(null, "README.md"));
        string root = Path.Combine(Path.GetTempPath(), "awadock-ws-test");
        Assert.Null(WorkspaceFiles.NormalizeWorkspacePath(root, ".."));
        Assert.Equal(Path.Combine(root, "README.md"), WorkspaceFiles.NormalizeWorkspacePath(root + Path.DirectorySeparatorChar, "README.md"));
    }

    [Fact]
    public void DecodeText_StripsBomAndFallsBackForInvalidUtf8()
    {
        byte[] bom = [0xEF, 0xBB, 0xBF, (byte)'h', (byte)'i'];
        Assert.Equal("hi", WorkspaceFiles.DecodeText(bom));

        byte[] latin = [(byte)'c', (byte)'a', (byte)'f', 0xE9];
        Assert.Equal("café", WorkspaceFiles.DecodeText(latin, isTruncated: false));
    }

    [Fact]
    public void DecodeText_TruncatedMultiByteTailDoesNotThrowOrMojibakePrefix()
    {
        byte[] full = Encoding.UTF8.GetBytes("你好世界");
        byte[] cut = full[..(full.Length - 2)];
        string text = WorkspaceFiles.DecodeText(cut, isTruncated: true);
        Assert.StartsWith("你好", text);
        Assert.Contains('\uFFFD', text);
    }

    [Fact]
    public void CreateContent_MarksBinaryTruncatedAndLanguage()
    {
        byte[] binary = [0x00, 0x01, 0x02, 0x03];
        var bin = WorkspaceFiles.CreateContent("assets/logo.png", binary);
        Assert.True(bin.IsBinary);
        Assert.Equal(string.Empty, bin.Text);
        Assert.Equal("Image", bin.Language);
        Assert.Equal(4, bin.SizeBytes);
        Assert.False(bin.IsTruncated);
        Assert.Equal(string.Empty, bin.Error);

        byte[] text = Encoding.UTF8.GetBytes("# Title\nbody");
        var truncated = WorkspaceFiles.CreateContent("README.md", text, isTruncated: true, totalSizeBytes: 2_000_000);
        Assert.False(truncated.IsBinary);
        Assert.True(truncated.IsTruncated);
        Assert.Equal("Markdown", truncated.Language);
        Assert.Equal(2_000_000, truncated.SizeBytes);
        Assert.Equal("# Title\nbody", truncated.Text);
    }

    [Fact]
    public void TruncateText_RespectsUtf8ByteBudgetAndSurrogatePairs()
    {
        Assert.Equal("abcdef", WorkspaceFiles.TruncateText("abcdef", 100));
        Assert.Equal("abc", WorkspaceFiles.TruncateText("abcdef", 3));
        Assert.Equal("你", WorkspaceFiles.TruncateText("你好", 4));
        Assert.Equal("a", WorkspaceFiles.TruncateText("a😀b", 4));
        Assert.Equal(string.Empty, WorkspaceFiles.TruncateText("abc", 0));
        Assert.Equal(string.Empty, WorkspaceFiles.TruncateText(null, 10));
    }

    [Fact]
    public void FormatSize_UsesReadableUnits()
    {
        Assert.Equal("0 B", WorkspaceFiles.FormatSize(0));
        Assert.Equal("512 B", WorkspaceFiles.FormatSize(512));
        Assert.Equal("1 KB", WorkspaceFiles.FormatSize(1024));
        Assert.Equal("1.5 KB", WorkspaceFiles.FormatSize(1536));
        Assert.Equal("2 MB", WorkspaceFiles.FormatSize(2 * 1024 * 1024));
    }

    [Fact]
    public void ToDisplayPath_NormalizesSeparatorsAndTrimsEdges()
    {
        Assert.Equal("src/Auth/TokenGuard.cs", WorkspaceFiles.ToDisplayPath(@"\src\Auth\TokenGuard.cs\"));
        Assert.Equal(string.Empty, WorkspaceFiles.ToDisplayPath(null));
    }
}
