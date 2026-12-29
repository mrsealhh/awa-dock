using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class SidebarFilterTests
{
    [Fact]
    public void Tokenize_SplitsWhitespace_AndTreatsBlankAsEmpty()
    {
        Assert.Empty(SidebarFilter.Tokenize(null));
        Assert.Empty(SidebarFilter.Tokenize("   \t\n "));
        Assert.Equal(new[] { "登录", "TOKEN", "codex" }, SidebarFilter.Tokenize("  登录\tTOKEN  codex ").ToArray());
    }

    [Fact]
    public void Matches_RequiresAllTokens_CaseInsensitive_AndSupportsChinese()
    {
        const string haystack = "修复登录页 Token 过期闪退\nawa-dock\nF:\\gitlab\\awa-dock\nOpenCode\n运行中 Running";
        Assert.True(SidebarFilter.Matches("token opencode", haystack));
        Assert.True(SidebarFilter.Matches("TOKEN 登录", haystack));
        Assert.True(SidebarFilter.Matches("运行中", haystack));
        Assert.True(SidebarFilter.Matches("running opencode", haystack));
        Assert.False(SidebarFilter.Matches("token codex", haystack));
        Assert.False(SidebarFilter.Matches("不存在的词", haystack));
        Assert.True(SidebarFilter.Matches("   ", haystack));
        Assert.False(SidebarFilter.Matches("token", string.Empty));
    }
}
