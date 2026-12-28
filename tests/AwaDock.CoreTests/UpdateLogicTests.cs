using System;
using System.IO;
using System.Text;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class UpdateLogicTests
{
    [Theory]
    [InlineData("1.3.0", "1.3.0", 0)]
    [InlineData("v1.3.0", "1.3.0", 0)]
    [InlineData("V1.3.0", "v1.3.0", 0)]
    [InlineData("1.3", "1.3.0", 0)]
    [InlineData("1.4.0", "1.3.0", 1)]
    [InlineData("1.3.0", "1.2.0", 1)]
    [InlineData("1.2.0", "1.2.1", -1)]
    [InlineData("2.0", "1.9.9", 1)]
    [InlineData("1.10.0", "1.9.9", 1)]
    public void CompareVersions_NumericAndPrefix(string a, string b, int expectedSign)
    {
        int c = UpdateLogic.CompareVersions(a, b);
        Assert.Equal(expectedSign, Math.Sign(c));
    }

    [Theory]
    [InlineData("1.3.0-beta.1", "1.3.0", -1)]
    [InlineData("1.3.0", "1.3.0-beta.1", 1)]
    [InlineData("1.3.0-alpha", "1.3.0-beta", -1)]
    [InlineData("1.3.0-beta.2", "1.3.0-beta.10", -1)]
    [InlineData("1.3.0-beta.1", "1.3.0-beta.1", 0)]
    [InlineData("1.3.1-beta.1", "1.3.0", 1)]
    [InlineData("1.3.0-rc.1", "1.3.0-beta.9", 1)]
    public void CompareVersions_Prerelease(string a, string b, int expectedSign)
    {
        Assert.Equal(expectedSign, Math.Sign(UpdateLogic.CompareVersions(a, b)));
    }

    [Fact]
    public void CompareVersions_InvalidInput_DoesNotThrow()
    {
        Assert.Equal(0, UpdateLogic.CompareVersions("", ""));
        Assert.Equal(0, UpdateLogic.CompareVersions(null, "not-a-version"));
        Assert.False(UpdateLogic.IsNewer("not-a-version", "1.2.0"));
        Assert.False(UpdateLogic.IsNewer("1.3.0", "garbage"));
    }

    [Fact]
    public void IsNewer_HandlesPrefixAndPrerelease()
    {
        Assert.True(UpdateLogic.IsNewer("v1.3.0", "1.2.0"));
        Assert.False(UpdateLogic.IsNewer("v1.2.0", "1.2.0"));
        Assert.False(UpdateLogic.IsNewer("1.1.9", "1.2.0"));
        Assert.False(UpdateLogic.IsNewer("1.2.0-beta.1", "1.2.0"));
        Assert.True(UpdateLogic.IsNewer("1.2.1-beta.1", "1.2.0"));
        Assert.True(UpdateLogic.IsNewer("1.10.0", "1.9.9"));
    }

    [Theory]
    [InlineData("v1.3.0", "1.3.0")]
    [InlineData(" V1.3.0 ", "1.3.0")]
    [InlineData("1.3.0-rc.1+build.7", "1.3.0-rc.1")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void NormalizeVersion_StripsPrefixAndBuildMetadata(string? raw, string expected)
    {
        Assert.Equal(expected, UpdateLogic.NormalizeVersion(raw));
    }

    [Fact]
    public void AssetDigest_NormalizeAndResolveExpectedSha256()
    {
        string hash = new string('a', 64);
        Assert.Equal(hash, UpdateLogic.NormalizeAssetDigest("sha256:" + hash));
        Assert.Equal(hash, UpdateLogic.NormalizeAssetDigest("SHA256:" + hash.ToUpperInvariant()));
        Assert.Equal(hash, UpdateLogic.NormalizeAssetDigest(hash));
        Assert.Equal(string.Empty, UpdateLogic.NormalizeAssetDigest("md5:" + hash));
        Assert.Equal(string.Empty, UpdateLogic.NormalizeAssetDigest("sha256:xyz"));
        Assert.Equal(hash, UpdateLogic.ResolveExpectedSha256("sha256:" + hash, null));
        string hex = new string('b', 64);
        Assert.Equal(hex, UpdateLogic.ResolveExpectedSha256("", $"{hex}  AwaDock.exe\n"));
        Assert.Equal(hex, UpdateLogic.ResolveExpectedSha256("bad", $"{hex} *AwaDock.exe\n"));
        Assert.Null(UpdateLogic.ResolveExpectedSha256("", ""));
    }

    [Fact]
    public void ParseSha256Sums_FindsExeLineAndIgnoresOthers()
    {
        string hash = new string('A', 64);
        string other = new string('b', 64);
        string text =
            $"{other}  AwaDock.Desktop.exe\r\n" +
            $"{other} *README.md\r\n" +
            $"{hash}  AwaDock.exe\r\n" +
            $"{other}  checksums.txt\r\n";
        Assert.Equal(new string('a', 64), UpdateLogic.ParseSha256Sums(text, "AwaDock.exe"));
    }

    [Fact]
    public void ParseSha256Sums_SupportsTabAndStarAndPath()
    {
        string hash = new string('c', 64);
        string text = $"{hash}\t*sub/dir/AwaDock.exe\n";
        Assert.Equal(hash, UpdateLogic.ParseSha256Sums(text, "AwaDock.exe"));
        Assert.Equal(hash, UpdateLogic.ParseSha256Sums(text, "awadock.EXE"));
    }

    [Fact]
    public void ParseSha256Sums_RejectsMalformedOrMissing()
    {
        string hash = new string('d', 64);
        Assert.Null(UpdateLogic.ParseSha256Sums("", "AwaDock.exe"));
        Assert.Null(UpdateLogic.ParseSha256Sums(null, "AwaDock.exe"));
        Assert.Null(UpdateLogic.ParseSha256Sums($"{hash}  Other.exe\n", "AwaDock.exe"));
        // 长度不足 / 含非十六进制字符 / 缺少文件名
        Assert.Null(UpdateLogic.ParseSha256Sums($"{hash[..63]}  AwaDock.exe\n", "AwaDock.exe"));
        Assert.Null(UpdateLogic.ParseSha256Sums($"{new string('z', 64)}  AwaDock.exe\n", "AwaDock.exe"));
        Assert.Null(UpdateLogic.ParseSha256Sums($"{hash}\n", "AwaDock.exe"));
        Assert.Null(UpdateLogic.ParseSha256Sums($"{hash}  AwaDock.exe\n", ""));
    }

    [Fact]
    public void ParseSha256Sums_IgnoresCommentsAndBlankLines()
    {
        string hash = new string('e', 64);
        string text = "# generated by release workflow\n\n   \n" + $"{hash}  AwaDock.exe\n";
        Assert.Equal(hash, UpdateLogic.ParseSha256Sums(text, "AwaDock.exe"));
    }

    [Fact]
    public void ComputeSha256_MatchesKnownVectorForBytesAndStream()
    {
        const string expected = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
        byte[] data = Encoding.UTF8.GetBytes("abc");
        Assert.Equal(expected, UpdateLogic.ComputeSha256(data));
        using var ms = new MemoryStream(data);
        Assert.Equal(expected, UpdateLogic.ComputeSha256(ms));
    }

    [Fact]
    public void SafeFileToken_StripsUnsafeCharacters()
    {
        Assert.Equal("1.3.0-rc.1", UpdateLogic.SafeFileToken("v1.3.0-rc.1"));
        Assert.Equal("1.3.0-rc_1", UpdateLogic.SafeFileToken("v1.3.0-rc/1"));
        Assert.Equal("unknown", UpdateLogic.SafeFileToken(null));
    }
}
