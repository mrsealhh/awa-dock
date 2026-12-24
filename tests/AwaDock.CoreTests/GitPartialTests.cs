using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class GitPartialTests
{
    const string TwoHunkDiff =
        "diff --git a/src/App.cs b/src/App.cs\n" +
        "index 1111111..2222222 100644\n" +
        "--- a/src/App.cs\n" +
        "+++ b/src/App.cs\n" +
        "@@ -1,2 +1,2 @@\n" +
        "-old1\n" +
        "+new1\n" +
        " keep\n" +
        "@@ -10,2 +10,3 @@ class X\n" +
        "-a\n" +
        "+b\n" +
        "+c\n" +
        " d\n" +
        "diff --git a/src/Other.cs b/src/Other.cs\n" +
        "index 3333333..4444444 100644\n" +
        "--- a/src/Other.cs\n" +
        "+++ b/src/Other.cs\n" +
        "@@ -1 +1 @@\n" +
        "-x\n" +
        "+y\n";

    [Fact]
    public void Parse_MultiHunkAndMultiFile_ExtractsHeadersHunksAndStats()
    {
        var patch = GitPatch.Parse(TwoHunkDiff);
        Assert.Equal(2, patch.Files.Count);

        var app = patch.Files[0];
        Assert.Equal("src/App.cs", app.OldPath);
        Assert.Equal("src/App.cs", app.NewPath);
        Assert.Equal("src/App.cs", app.Path);
        Assert.False(app.IsNew);
        Assert.False(app.IsDeleted);
        Assert.False(app.IsRename);
        Assert.Equal(4, app.Header.Count);
        Assert.Equal("diff --git a/src/App.cs b/src/App.cs", app.Header[0]);
        Assert.Equal("index 1111111..2222222 100644", app.Header[1]);
        Assert.Equal("--- a/src/App.cs", app.Header[2]);
        Assert.Equal("+++ b/src/App.cs", app.Header[3]);

        Assert.Equal(2, app.Hunks.Count);
        Assert.Equal("@@ -1,2 +1,2 @@", app.Hunks[0].Header);
        Assert.Equal(new[] { "-old1", "+new1", " keep" }, app.Hunks[0].Lines);
        Assert.Equal(1, app.Hunks[0].Added);
        Assert.Equal(1, app.Hunks[0].Removed);
        Assert.Equal("@@ -10,2 +10,3 @@ class X", app.Hunks[1].Header);
        Assert.Equal(new[] { "-a", "+b", "+c", " d" }, app.Hunks[1].Lines);
        Assert.Equal(2, app.Hunks[1].Added);
        Assert.Equal(1, app.Hunks[1].Removed);
        Assert.Equal(3, app.Added);
        Assert.Equal(2, app.Removed);

        var other = patch.Files[1];
        Assert.Equal("src/Other.cs", other.Path);
        Assert.Single(other.Hunks);
        Assert.Equal(1, other.Added);
        Assert.Equal(1, other.Removed);
    }

    [Fact]
    public void Parse_NormalizesCrLfAndCrLineEndings()
    {
        string crlf = TwoHunkDiff.Replace("\n", "\r\n");
        var patch = GitPatch.Parse(crlf);
        Assert.Equal(2, patch.Files.Count);
        Assert.Equal("@@ -1,2 +1,2 @@", patch.Files[0].Hunks[0].Header);
        Assert.Equal("-old1", patch.Files[0].Hunks[0].Lines[0]);
        Assert.DoesNotContain("\r", patch.Files[0].Header[0]);

        string crOnly = TwoHunkDiff.Replace("\n", "\r");
        var patchCr = GitPatch.Parse(crOnly);
        Assert.Equal(2, patchCr.Files.Count);
        Assert.Equal("+new1", patchCr.Files[0].Hunks[0].Lines[1]);
    }

    [Fact]
    public void Parse_NewDeletedAndRenamedFiles_WithSpacesAndQuotes()
    {
        string raw =
            "diff --git a/docs/My File.md b/docs/My File.md\n" +
            "new file mode 100644\n" +
            "index 0000000..1111111\n" +
            "--- /dev/null\n" +
            "+++ b/docs/My File.md\n" +
            "@@ -0,0 +1,2 @@\n" +
            "+hello\n" +
            "+world\n" +
            "diff --git a/old.txt b/old.txt\n" +
            "deleted file mode 100644\n" +
            "index 1111111..0000000\n" +
            "--- a/old.txt\n" +
            "+++ /dev/null\n" +
            "@@ -1,2 +0,0 @@\n" +
            "-bye\n" +
            "-now\n" +
            "diff --git a/old name.txt b/new name.txt\n" +
            "similarity index 88%\n" +
            "rename from old name.txt\n" +
            "rename to new name.txt\n" +
            "--- a/old name.txt\n" +
            "+++ b/new name.txt\n" +
            "@@ -1 +1 @@\n" +
            "-a\n" +
            "+b\n" +
            "diff --git \"a/dir/\\344\\270\\255\\346\\226\\207.txt\" \"b/dir/\\344\\270\\255\\346\\226\\207.txt\"\n" +
            "--- \"a/dir/\\344\\270\\255\\346\\226\\207.txt\"\n" +
            "+++ \"b/dir/\\344\\270\\255\\346\\226\\207.txt\"\n" +
            "@@ -1 +1 @@\n" +
            "-x\n" +
            "+y\n";

        var patch = GitPatch.Parse(raw);
        Assert.Equal(4, patch.Files.Count);

        var added = patch.Files[0];
        Assert.Equal("docs/My File.md", added.NewPath);
        Assert.Equal(string.Empty, added.OldPath);
        Assert.Equal("docs/My File.md", added.Path);
        Assert.True(added.IsNew);
        Assert.False(added.IsDeleted);
        Assert.Equal(2, added.Added);
        Assert.Equal(0, added.Removed);

        var deleted = patch.Files[1];
        Assert.Equal("old.txt", deleted.OldPath);
        Assert.Equal(string.Empty, deleted.NewPath);
        Assert.Equal("old.txt", deleted.Path);
        Assert.True(deleted.IsDeleted);
        Assert.Equal(2, deleted.Removed);

        var renamed = patch.Files[2];
        Assert.Equal("old name.txt", renamed.OldPath);
        Assert.Equal("new name.txt", renamed.NewPath);
        Assert.True(renamed.IsRename);
        Assert.Contains("rename from old name.txt", renamed.Header);

        var quoted = patch.Files[3];
        Assert.Equal("dir/中文.txt", quoted.OldPath);
        Assert.Equal("dir/中文.txt", quoted.NewPath);

        // 带空格路径也能从 diff --git 头部（无 ---/+++ 时）回退解析
        string modeOnly =
            "diff --git a/dir/My File.txt b/dir/My File.txt\n" +
            "old mode 100644\n" +
            "new mode 100755\n";
        var modePatch = GitPatch.Parse(modeOnly);
        var modeFile = Assert.Single(modePatch.Files);
        Assert.Equal("dir/My File.txt", modeFile.Path);
        Assert.Empty(modeFile.Hunks);
    }

    [Fact]
    public void Parse_IgnoresBinarySections_AndKeepsTextSections()
    {
        string raw =
            "diff --git a/logo.png b/logo.png\n" +
            "index 1111111..2222222 100644\n" +
            "GIT binary patch\n" +
            "literal 12\n" +
            "TcmZQzU|?VB00031X+2\n" +
            "\n" +
            "diff --git a/src/a.cs b/src/a.cs\n" +
            "index 1111111..2222222 100644\n" +
            "--- a/src/a.cs\n" +
            "+++ b/src/a.cs\n" +
            "@@ -1 +1 @@\n" +
            "-a\n" +
            "+b\n" +
            "diff --git a/sound.bin b/sound.bin\n" +
            "index 3333333..4444444 100644\n" +
            "Binary files a/sound.bin and b/sound.bin differ\n";

        var patch = GitPatch.Parse(raw);
        var file = Assert.Single(patch.Files);
        Assert.Equal("src/a.cs", file.Path);
        Assert.Equal(1, file.Added);
    }

    [Fact]
    public void Parse_PreservesNoNewlineMarkerInsideHunk_AndBuildPatchKeepsIt()
    {
        string raw =
            "diff --git a/note.txt b/note.txt\n" +
            "index 1111111..2222222 100644\n" +
            "--- a/note.txt\n" +
            "+++ b/note.txt\n" +
            "@@ -1 +1 @@\n" +
            "-old\n" +
            "\\ No newline at end of file\n" +
            "+new\n" +
            "\\ No newline at end of file\n";

        var patch = GitPatch.Parse(raw);
        var file = Assert.Single(patch.Files);
        var hunk = Assert.Single(file.Hunks);
        Assert.Equal(new[]
        {
            "-old",
            "\\ No newline at end of file",
            "+new",
            "\\ No newline at end of file",
        }, hunk.Lines);

        string built = GitPatch.BuildHunkPatch(file, 0)!;
        Assert.EndsWith("\\ No newline at end of file\n", built);
        Assert.Contains("+new\n\\ No newline at end of file\n", built);
    }

    [Fact]
    public void Parse_PlainUnifiedDiffWithoutGitHeader()
    {
        string raw =
            "--- a/plain.txt\n" +
            "+++ b/plain.txt\n" +
            "@@ -1,2 +1,2 @@\n" +
            " one\n" +
            "-two\n" +
            "+TWO\n";
        var patch = GitPatch.Parse(raw);
        var file = Assert.Single(patch.Files);
        Assert.Equal("plain.txt", file.Path);
        Assert.Equal(2, file.Header.Count);
        Assert.Single(file.Hunks);
        Assert.Equal(1, file.Added);
        Assert.Equal(1, file.Removed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n\n")]
    [InlineData("not a diff at all\njust some text\n")]
    [InlineData("diff --git\n")]
    public void Parse_MalformedOrEmpty_ReturnsEmptyWithoutThrowing(string? raw)
    {
        var patch = GitPatch.Parse(raw);
        Assert.Empty(patch.Files);
        Assert.True(patch.IsEmpty);
    }

    [Fact]
    public void BuildHunkPatch_SelectsSingleHunkAndPreservesHeaderAndTrailingNewline()
    {
        var patch = GitPatch.Parse(TwoHunkDiff);
        var file = patch.Files[0];

        string? expected =
            "diff --git a/src/App.cs b/src/App.cs\n" +
            "index 1111111..2222222 100644\n" +
            "--- a/src/App.cs\n" +
            "+++ b/src/App.cs\n" +
            "@@ -10,2 +10,3 @@ class X\n" +
            "-a\n" +
            "+b\n" +
            "+c\n" +
            " d\n";
        string? built = GitPatch.BuildHunkPatch(file, 1);
        Assert.Equal(expected, built);
        Assert.EndsWith("\n", built);
        Assert.DoesNotContain("@@ -1,2 +1,2 @@", built);
        Assert.DoesNotContain("-old1", built);

        string? first = GitPatch.BuildHunkPatch(file, 0);
        Assert.Equal(
            "diff --git a/src/App.cs b/src/App.cs\n" +
            "index 1111111..2222222 100644\n" +
            "--- a/src/App.cs\n" +
            "+++ b/src/App.cs\n" +
            "@@ -1,2 +1,2 @@\n" +
            "-old1\n" +
            "+new1\n" +
            " keep\n", first);
    }

    [Fact]
    public void BuildHunksPatch_SortsDeduplicatesAndGuardsInvalid()
    {
        var patch = GitPatch.Parse(TwoHunkDiff);
        var file = patch.Files[0];

        string? both = GitPatch.BuildHunksPatch(file, new[] { 1, 0, 1 });
        Assert.NotNull(both);
        Assert.True(both!.IndexOf("@@ -1,2 +1,2 @@", StringComparison.Ordinal) < both.IndexOf("@@ -10,2 +10,3 @@", StringComparison.Ordinal));
        Assert.Contains("@@ -1,2 +1,2 @@", both);
        Assert.Contains("@@ -10,2 +10,3 @@", both);
        Assert.DoesNotContain("diff --git a/src/Other.cs", both);

        Assert.Null(GitPatch.BuildHunkPatch(file, -1));
        Assert.Null(GitPatch.BuildHunkPatch(file, 2));
        Assert.Null(GitPatch.BuildHunksPatch(file, Array.Empty<int>()));
        Assert.Null(GitPatch.BuildHunksPatch(file, new[] { 5 }));
        Assert.Null(GitPatch.BuildHunkPatch(null, 0));

        var noHeader = new PatchFile("a", "b", Array.Empty<string>(), file.Hunks);
        Assert.Null(GitPatch.BuildHunkPatch(noHeader, 0));
    }

    [Fact]
    public void BuildSelectionPatch_CombinesMultipleFilesAndRejectsBadSelections()
    {
        var patch = GitPatch.Parse(TwoHunkDiff);
        var app = patch.Files[0];
        var other = patch.Files[1];

        string? combined = GitPatch.BuildSelectionPatch(new[]
        {
            new PatchSelection(other, 0),
            new PatchSelection(app, 1),
        });
        Assert.NotNull(combined);
        Assert.Contains("diff --git a/src/Other.cs b/src/Other.cs", combined);
        Assert.Contains("diff --git a/src/App.cs b/src/App.cs", combined);
        Assert.DoesNotContain("-old1", combined);
        Assert.Contains("+y", combined);

        Assert.Null(GitPatch.BuildSelectionPatch(null));
        Assert.Null(GitPatch.BuildSelectionPatch(Array.Empty<PatchSelection>()));
        Assert.Null(GitPatch.BuildSelectionPatch(new[] { new PatchSelection(other, 9) }));
    }

    [Fact]
    public void BuildHunkPatch_RejectsOversizedPatch()
    {
        var hugeLine = "+" + new string('x', GitPatch.MaxPatchBytes + 64);
        string raw =
            "diff --git a/big.txt b/big.txt\n" +
            "--- a/big.txt\n" +
            "+++ b/big.txt\n" +
            "@@ -1 +1 @@\n" +
            "-small\n" +
            hugeLine + "\n";
        var patch = GitPatch.Parse(raw);
        var file = Assert.Single(patch.Files);
        Assert.Single(file.Hunks);
        Assert.Null(GitPatch.BuildHunkPatch(file, 0));
    }

    [Fact]
    public void StageAndUnstageHunkPatch_EncodeBase64AndUseGitApply()
    {
        string patchText =
            "diff --git a/src/App.cs b/src/App.cs\n" +
            "--- a/src/App.cs\n" +
            "+++ b/src/App.cs\n" +
            "@@ -1 +1 @@\n" +
            "-旧\n" +
            "+新\n";
        string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(patchText));

        string? stage = GitCommands.StageHunkPatch(patchText);
        Assert.NotNull(stage);
        Assert.Contains("FromBase64String('" + b64 + "')", stage);
        Assert.Contains("[IO.File]::WriteAllBytes", stage);
        Assert.Contains("[IO.Path]::GetTempFileName()", stage);
        Assert.Contains("git apply --cached --whitespace=nowarn $p", stage);
        Assert.DoesNotContain("--reverse", stage);
        Assert.Contains("Remove-Item -LiteralPath $p", stage);
        Assert.Contains("exit $c", stage);

        string? unstage = GitCommands.UnstageHunkPatch(patchText);
        Assert.NotNull(unstage);
        Assert.Contains("FromBase64String('" + b64 + "')", unstage);
        Assert.Contains("git apply --cached --whitespace=nowarn --reverse $p", unstage);
        Assert.Contains("Remove-Item -LiteralPath $p", unstage);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n\t")]
    [InlineData("patch\0with nul")]
    public void StageAndUnstageHunkPatch_RejectEmptyOrInvalid(string? patchText)
    {
        Assert.Null(GitCommands.StageHunkPatch(patchText));
        Assert.Null(GitCommands.UnstageHunkPatch(patchText));
    }

    [Fact]
    public void StageAndUnstageHunkPatch_RejectOversizedPatch()
    {
        string huge = new('x', GitPatch.MaxPatchBytes + 1);
        Assert.Null(GitCommands.StageHunkPatch(huge));
        Assert.Null(GitCommands.UnstageHunkPatch(huge));
    }

    [Fact]
    public void GetFileDiffCommand_BuildsStagedAndUnstagedCommandsWithQuoting()
    {
        Assert.Equal("git diff --no-color -- 'src/a.cs'", GitCommands.GetFileDiffCommand("src/a.cs"));
        Assert.Equal("git diff --no-color -- 'src/a.cs'", GitCommands.GetFileDiffCommand("src/a.cs", false));
        Assert.Equal("git diff --cached --no-color -- 'src/a.cs'", GitCommands.GetFileDiffCommand("src/a.cs", true));
        Assert.Equal("git diff --no-color -- 'it''s a file.cs'", GitCommands.GetFileDiffCommand("it's a file.cs"));
        Assert.Equal("git diff --cached --no-color -- '-- -x.cs'", GitCommands.GetFileDiffCommand("-- -x.cs", true));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a\nb")]
    [InlineData("a\rb")]
    [InlineData("a\0b")]
    [InlineData("a.cs'; rm -rf /")]
    public void GetFileDiffCommand_RejectsUnsafePaths_ButQuotesInjectionChars(string? path)
    {
        if (path == "a.cs'; rm -rf /")
        {
            // 引号被安全转义，仍作为单引号字面量路径参数
            string? cmd = GitCommands.GetFileDiffCommand(path, false);
            Assert.NotNull(cmd);
            Assert.Equal("git diff --no-color -- 'a.cs''; rm -rf /'", cmd);
        }
        else
        {
            Assert.Null(GitCommands.GetFileDiffCommand(path, false));
            Assert.Null(GitCommands.GetFileDiffCommand(path, true));
        }
    }

    [Theory]
    [InlineData("HEAD")]
    [InlineData("8cd913a")]
    [InlineData("8cd913a000000000000000000000000000000001")]
    [InlineData("ABCDEF0123456789ABCDEF0123456789ABCDEF01")]
    public void IsValidCommitRev_AcceptsHeadAndHexShas(string rev)
    {
        Assert.True(GitCommands.IsValidCommitRev(rev));
        string? cmd = GitCommands.GetCommitDetailCommand(rev);
        Assert.NotNull(cmd);
        Assert.StartsWith("git --no-pager show --no-color --stat --patch --format='", cmd);
        Assert.Contains(GitCommands.CommitMarker, cmd);
        Assert.Contains("%H%x1f%an%x1f%ae%x1f%aI%x1f%ar%x1f%s%x1f%b%x1e", cmd);
        Assert.EndsWith(" '" + rev + "'", cmd);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc123")]
    [InlineData("8cd913a00000000000000000000000000000000012")]
    [InlineData("8cd913g")]
    [InlineData("HEAD~1")]
    [InlineData("HEAD ")]
    [InlineData("--all")]
    [InlineData("8cd913a; rm -rf /")]
    [InlineData("8cd913a --stat")]
    [InlineData("8cd913a\n")]
    public void IsValidCommitRev_RejectsInvalidRevs_AndCommandIsNull(string? rev)
    {
        Assert.False(GitCommands.IsValidCommitRev(rev));
        Assert.Null(GitCommands.GetCommitDetailCommand(rev));
    }

    static string SampleCommitRaw()
    {
        string sha = "8cd913a000000000000000000000000000000001";
        return GitCommands.CommitMarker + sha +
            "\u001fAlice\u001falice@example.com\u001f2026-12-24T10:00:00+08:00\u001f2 hours ago\u001ffeat: partial staging\u001fLine 1 of body\nLine 2 of body\u001e\n" +
            "---\n" +
            " src/App.cs | 2 +-\n" +
            " src/New.cs | 2 ++\n" +
            " logo.png   | Bin 0 -> 120 bytes\n" +
            " 3 files changed, 4 insertions(+), 1 deletion(-)\n" +
            "\n" +
            "diff --git a/src/App.cs b/src/App.cs\n" +
            "index 1111111..2222222 100644\n" +
            "--- a/src/App.cs\n" +
            "+++ b/src/App.cs\n" +
            "@@ -1,2 +1,2 @@\n" +
            "-old\n" +
            "+new\n" +
            " keep\n" +
            "diff --git a/src/New.cs b/src/New.cs\n" +
            "new file mode 100644\n" +
            "index 0000000..3333333\n" +
            "--- /dev/null\n" +
            "+++ b/src/New.cs\n" +
            "@@ -0,0 +1,2 @@\n" +
            "+one\n" +
            "+two\n" +
            "diff --git a/logo.png b/logo.png\n" +
            "index 1111111..2222222 100644\n" +
            "Binary files a/logo.png and b/logo.png differ\n" +
            "diff --git a/old name.cs b/new name.cs\n" +
            "similarity index 90%\n" +
            "rename from old name.cs\n" +
            "rename to new name.cs\n" +
            "--- a/old name.cs\n" +
            "+++ b/new name.cs\n" +
            "@@ -1 +1 @@\n" +
            "-a\n" +
            "+b\n" +
            "diff --git a/gone.txt b/gone.txt\n" +
            "deleted file mode 100644\n" +
            "index 4444444..0000000\n" +
            "--- a/gone.txt\n" +
            "+++ /dev/null\n" +
            "@@ -1 +0,0 @@\n" +
            "-bye\n";
    }

    [Fact]
    public void ParseCommitDetail_ParsesHeaderFilesStatsAndPatch()
    {
        var detail = GitCommands.ParseCommitDetail(SampleCommitRaw());

        Assert.Equal("8cd913a000000000000000000000000000000001", detail.Sha);
        Assert.Equal("Alice", detail.Author);
        Assert.Equal("alice@example.com", detail.Email);
        Assert.Equal("2026-12-24T10:00:00+08:00", detail.Date);
        Assert.Equal("2 hours ago", detail.RelativeDate);
        Assert.Equal("feat: partial staging", detail.Subject);
        Assert.Equal("Line 1 of body\nLine 2 of body", detail.Body);
        Assert.False(detail.PatchTruncated);
        Assert.False(detail.StatTruncated);
        Assert.True(detail.HasTextPatch);
        Assert.Contains("3 files changed", detail.Stat);
        Assert.DoesNotContain("---\n", detail.Stat);
        Assert.StartsWith("diff --git a/src/App.cs b/src/App.cs", detail.Patch);

        Assert.Equal(5, detail.Files.Count);
        var app = detail.Files[0];
        Assert.Equal("src/App.cs", app.Path);
        Assert.Equal(1, app.Added);
        Assert.Equal(1, app.Removed);
        Assert.Equal("修改", app.Status);
        Assert.Equal(2, app.Total);

        var added = detail.Files[1];
        Assert.Equal("src/New.cs", added.Path);
        Assert.Equal(2, added.Added);
        Assert.Equal(0, added.Removed);
        Assert.Equal("新增", added.Status);

        var binary = detail.Files[2];
        Assert.Equal("logo.png", binary.Path);
        Assert.Equal(0, binary.Added);
        Assert.Equal(0, binary.Removed);
        Assert.Equal("二进制", binary.Status);

        var renamed = detail.Files[3];
        Assert.Equal("new name.cs", renamed.Path);
        Assert.Equal(1, renamed.Added);
        Assert.Equal(1, renamed.Removed);
        Assert.Equal("重命名", renamed.Status);

        var deleted = detail.Files[4];
        Assert.Equal("gone.txt", deleted.Path);
        Assert.Equal(0, deleted.Added);
        Assert.Equal(1, deleted.Removed);
        Assert.Equal("删除", deleted.Status);
    }

    [Fact]
    public void ParseCommitDetail_StatOnlyMergeOutput_FallsBackToStatParsing()
    {
        string raw = GitCommands.CommitMarker + "abcdef1234567890abcdef1234567890abcdef12" +
            "\u001fBob\u001fbob@example.com\u001f2026-12-24T09:00:00+08:00\u001fyesterday\u001fMerge branch 'main'\u001f\u001e\n" +
            "---\n" +
            " src/Merged File.cs | 4 ++--\n" +
            " assets/logo.png    | Bin 10 -> 20 bytes\n" +
            " 2 files changed, 2 insertions(+)...\n";

        var detail = GitCommands.ParseCommitDetail(raw);
        Assert.Equal("Merge branch 'main'", detail.Subject);
        Assert.Equal(string.Empty, detail.Patch);
        Assert.Equal(2, detail.Files.Count);
        Assert.Equal("src/Merged File.cs", detail.Files[0].Path);
        Assert.Equal(2, detail.Files[0].Added);
        Assert.Equal(2, detail.Files[0].Removed);
        Assert.Equal("修改", detail.Files[0].Status);
        Assert.Equal("assets/logo.png", detail.Files[1].Path);
        Assert.Equal("二进制", detail.Files[1].Status);
        Assert.Contains("src/Merged File.cs | 4 ++--", detail.Stat);
    }

    [Fact]
    public void ParseCommitDetail_HandlesMissingMarkerAndGarbage()
    {
        var empty = GitCommands.ParseCommitDetail(null);
        Assert.Equal(string.Empty, empty.Sha);
        Assert.Empty(empty.Files);
        Assert.Empty(empty.Patch);

        var garbage = GitCommands.ParseCommitDetail("fatal: bad object deadbeef");
        Assert.Equal(string.Empty, garbage.Sha);
        Assert.Empty(garbage.Files);
        Assert.Empty(garbage.Patch);

        // 缺失字段仍可容错解析，不抛异常
        var partial = GitCommands.ParseCommitDetail(GitCommands.CommitMarker + "abc1234\u001fOnlyAuthor\u001e\n");
        Assert.Equal("abc1234", partial.Sha);
        Assert.Equal("OnlyAuthor", partial.Author);
        Assert.Equal(string.Empty, partial.Subject);
    }

    [Fact]
    public void ParseCommitDetail_ClipsOversizedPatchAndSetsFlag()
    {
        var sb = new StringBuilder();
        sb.Append(GitCommands.CommitMarker).Append("deadbeefdeadbeefdeadbeefdeadbeefdeadbeef")
            .Append("\u001fDev\u001fdev@example.com\u001f2026-01-01T00:00:00Z\u001fnow\u001fbig\u001f\u001e\n");
        sb.Append("diff --git a/big.txt b/big.txt\n--- a/big.txt\n+++ b/big.txt\n@@ -1 +1,5001 @@\n keep\n");
        for (int i = 0; i < 5000; i++) sb.Append('+').Append("0123456789abcdef0123456789abcdef\n");

        var detail = GitCommands.ParseCommitDetail(sb.ToString());
        Assert.True(detail.PatchTruncated);
        Assert.True(detail.Patch.Length > GitCommands.MaxCommitPatchChars);
        Assert.True(detail.Patch.Length < GitCommands.MaxCommitPatchChars + 64);
        Assert.EndsWith("…（已截断）", detail.Patch);
        // 文件统计仍基于完整 Patch 计算
        Assert.Single(detail.Files);
        Assert.Equal(5000, detail.Files[0].Added);
    }
}
