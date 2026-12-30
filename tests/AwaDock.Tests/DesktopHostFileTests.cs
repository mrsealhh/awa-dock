using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Desktop.Services;
using Xunit;

namespace AwaDock.Tests;

public sealed class DesktopHostFileTests
{
    static string NewTempRoot(string tag)
    {
        string root = Path.Combine(Path.GetTempPath(), "awadock-fileperf-" + tag + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public async Task ListWorkspaceFiles_EnumeratesMetadataSkipsIgnoredAndSorts()
    {
        string root = NewTempRoot("list");
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "A"));
            Directory.CreateDirectory(Path.Combine(root, "中文"));
            Directory.CreateDirectory(Path.Combine(root, "tmp"));
            File.WriteAllText(Path.Combine(root, "b.txt"), "hello", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(root, "A", "a.txt"), "abc", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(root, "a.md"), "# hi", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(root, "tmp", "keep.txt"), "keep", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(root, "中文", "笔记.md"), "你好", new UTF8Encoding(false));

            string[] ignoredFiles =
            [
                ".git/config",
                "node_modules/pkg/index.js",
                "bin/tool.cs",
                "obj/gen.cs",
                ".venv/lib.py",
                "__pycache__/x.pyc",
                ".pytest_cache/cache",
                ".gradle/cache.bin",
                "vendor/dep.go",
                "coverage/lcov.info",
                "dist/app.js",
                "DerivedData/out",
                ".parcel-cache/data",
            ];
            foreach (string rel in ignoredFiles)
            {
                string full = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, "ignored", new UTF8Encoding(false));
            }

            var host = new DesktopHostServices();
            var list = await host.ListWorkspaceFilesAsync(root, CancellationToken.None);

            string[] actualPaths = list.Select(e => e.RelativePath).ToArray();
            string[] expectedPaths = actualPaths
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ThenBy(p => p, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(expectedPaths, actualPaths);

            Assert.Equal(new[] { "a.md", "A/a.txt", "b.txt", "tmp/keep.txt", "中文/笔记.md" }, actualPaths);
            Assert.All(list, e => Assert.False(e.IsDirectory));
            Assert.DoesNotContain(list, e => WorkspaceOperations.IsIgnoredPath(e.RelativePath));

            var md = list.Single(e => e.RelativePath == "中文/笔记.md");
            Assert.Equal("笔记.md", md.Name);
            Assert.Equal(Encoding.UTF8.GetByteCount("你好"), md.SizeBytes);
            Assert.Equal("Markdown", md.Language);

            var cs = list.Single(e => e.RelativePath == "A/a.txt");
            Assert.Equal(3, cs.SizeBytes);
            Assert.Equal("Text", cs.Language);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task ListWorkspaceFiles_RespectsMaxFilesAndMaxDepthAndSkipsReparsePoints()
    {
        string manyRoot = NewTempRoot("many");
        string depthRoot = NewTempRoot("depth");
        string linkRoot = NewTempRoot("link");
        string linkTarget = NewTempRoot("target");
        try
        {
            for (int i = 0; i < WorkspaceFiles.MaxFiles + 5; i++)
                File.WriteAllText(Path.Combine(manyRoot, "f" + i.ToString("0000") + ".txt"), "x");
            var host = new DesktopHostServices();
            var many = await host.ListWorkspaceFilesAsync(manyRoot, CancellationToken.None);
            Assert.Equal(WorkspaceFiles.MaxFiles, many.Count);

            File.WriteAllText(Path.Combine(depthRoot, "root.txt"), "r");
            string dir = depthRoot;
            for (int depth = 1; depth <= 9; depth++)
            {
                dir = Path.Combine(dir, "d" + depth);
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "f" + depth + ".txt"), "d");
            }
            var deep = await host.ListWorkspaceFilesAsync(depthRoot, CancellationToken.None);
            Assert.Contains(deep, e => e.RelativePath == "root.txt");
            Assert.Contains(deep, e => e.RelativePath == "d1/f1.txt");
            Assert.Contains(deep, e => e.RelativePath == string.Join("/", Enumerable.Range(1, 8).Select(i => "d" + i).Append("f8.txt")));
            Assert.DoesNotContain(deep, e => e.RelativePath.Contains("d9/", StringComparison.OrdinalIgnoreCase));

            File.WriteAllText(Path.Combine(linkRoot, "visible.txt"), "v");
            File.WriteAllText(Path.Combine(linkTarget, "secret.txt"), "s");
            string linkPath = Path.Combine(linkRoot, "linked");
            bool linkCreated = TryCreateDirectoryLink(linkPath, linkTarget);
            Assert.True(linkCreated, "could not create directory link/junction for reparse point test");
            var scanned = await host.ListWorkspaceFilesAsync(linkRoot, CancellationToken.None);
            Assert.Contains(scanned, e => e.RelativePath == "visible.txt");
            Assert.DoesNotContain(scanned, e => e.RelativePath.StartsWith("linked/", StringComparison.OrdinalIgnoreCase) || e.RelativePath == "linked");
            try
            {
                if (Directory.Exists(linkPath))
                {
                    FileAttributes attrs = File.GetAttributes(linkPath);
                    if ((attrs & FileAttributes.ReparsePoint) != 0) Directory.Delete(linkPath);
                }
            }
            catch
            {
            }
        }
        finally
        {
            TryDelete(manyRoot);
            TryDelete(depthRoot);
            TryDelete(linkRoot);
            TryDelete(linkTarget);
        }
    }

    static bool TryCreateDirectoryLink(string linkPath, string targetPath)
    {
        try
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
            if (Directory.Exists(linkPath)) return true;
        }
        catch
        {
        }
        if (OperatingSystem.IsWindows())
        {
            try
            {
                var psi = new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + linkPath + "\" \"" + targetPath + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using var p = Process.Start(psi);
                if (p is null) return false;
                p.WaitForExit(5000);
                return p.ExitCode == 0 && Directory.Exists(linkPath);
            }
            catch
            {
                return false;
            }
        }
        return false;
    }

    [Fact]
    public async Task ReadWorkspaceFile_HandlesEmptyBinaryTruncatedMissingAndUnicode()
    {
        string root = NewTempRoot("read");
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "中文"));
            Directory.CreateDirectory(Path.Combine(root, "folder"));
            File.WriteAllBytes(Path.Combine(root, "empty.txt"), Array.Empty<byte>());
            File.WriteAllText(Path.Combine(root, "text.txt"), "line1\nline2", new UTF8Encoding(false));
            File.WriteAllBytes(Path.Combine(root, "bin.dat"), new byte[] { 0x01, 0x00, 0x02 });
            File.WriteAllText(Path.Combine(root, "big.txt"), new string('a', WorkspaceFiles.MaxPreviewBytes + 123), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(root, "中文", "笔记.md"), "# 标题\n正文", new UTF8Encoding(false));

            var host = new DesktopHostServices();

            var empty = await host.ReadWorkspaceFileAsync(root, "empty.txt", CancellationToken.None);
            Assert.Equal(string.Empty, empty.Error);
            Assert.Equal(string.Empty, empty.Text);
            Assert.Equal(0, empty.SizeBytes);
            Assert.False(empty.IsBinary);
            Assert.False(empty.IsTruncated);

            var text = await host.ReadWorkspaceFileAsync(root, "text.txt", CancellationToken.None);
            Assert.Equal(string.Empty, text.Error);
            Assert.Equal("line1\nline2", text.Text);
            Assert.Equal(11, text.SizeBytes);
            Assert.Equal("Text", text.Language);

            var bin = await host.ReadWorkspaceFileAsync(root, "bin.dat", CancellationToken.None);
            Assert.Equal(string.Empty, bin.Error);
            Assert.True(bin.IsBinary);
            Assert.Equal(string.Empty, bin.Text);
            Assert.Equal(3, bin.SizeBytes);
            Assert.False(bin.IsTruncated);

            var big = await host.ReadWorkspaceFileAsync(root, "big.txt", CancellationToken.None);
            Assert.Equal(string.Empty, big.Error);
            Assert.True(big.IsTruncated);
            Assert.False(big.IsBinary);
            Assert.Equal(WorkspaceFiles.MaxPreviewBytes + 123, big.SizeBytes);
            Assert.Equal(WorkspaceFiles.MaxPreviewBytes, big.Text.Length);

            var missing = await host.ReadWorkspaceFileAsync(root, "nope.txt", CancellationToken.None);
            Assert.Equal("文件不存在或已被移除", missing.Error);
            Assert.Equal(string.Empty, missing.Text);
            Assert.Equal("Text", missing.Language);

            var folder = await host.ReadWorkspaceFileAsync(root, "folder", CancellationToken.None);
            Assert.Equal("这是一个文件夹，无法预览", folder.Error);

            var traversal = await host.ReadWorkspaceFileAsync(root, "../outside.txt", CancellationToken.None);
            Assert.Equal("无效的文件路径", traversal.Error);

            var unicode = await host.ReadWorkspaceFileAsync(root, "中文/笔记.md", CancellationToken.None);
            Assert.Equal(string.Empty, unicode.Error);
            Assert.Equal("中文/笔记.md", unicode.RelativePath);
            Assert.Equal("Markdown", unicode.Language);
            Assert.Equal("# 标题\n正文", unicode.Text);
        }
        finally
        {
            TryDelete(root);
        }
    }
}
