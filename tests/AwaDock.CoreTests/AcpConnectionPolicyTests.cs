using System;
using System.Collections.Generic;
using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class AcpConnectionPolicyTests
{
    [Fact]
    public void Key_NormalizesBackendWorkspaceAndExternalId()
    {
        var key = AcpConnectionKey.Create(" OpenCode ", @" C:\Work\Project\ ", " ses_1 ", windows: true);
        Assert.Equal("opencode", key.BackendId);
        Assert.Equal(@"c:\work\project", key.Workspace);
        Assert.Equal("ses_1", key.ExternalSessionId);
    }

    [Fact]
    public void Key_WindowsComparison_IgnoresCaseAndSeparatorAndTrailingSlash()
    {
        var a = AcpConnectionKey.Create("opencode", @"C:\Work\Project\", "ses_1", windows: true);
        var b = AcpConnectionKey.Create(" OPENCODE ", "c:/work/project/", "  ses_1  ", windows: true);
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());

        var map = new Dictionary<AcpConnectionKey, string> { [a] = "cached" };
        Assert.Equal("cached", map[b]);
    }

    [Fact]
    public void Key_NonWindows_PreservesCaseAndUsesForwardSlash()
    {
        var key = AcpConnectionKey.Create("OpenCode", @"C:\Work\Project\", "ses_1", windows: false);
        Assert.Equal("opencode", key.BackendId);
        Assert.Equal("C:/Work/Project", key.Workspace);
        Assert.Equal("ses_1", key.ExternalSessionId);
        Assert.NotEqual(
            AcpConnectionKey.Create("opencode", "/work/project", "s", windows: false),
            AcpConnectionKey.Create("opencode", "/Work/project", "s", windows: false));
    }

    [Fact]
    public void Key_EmptyExternalSessionId_NormalizedToEmpty()
    {
        var a = AcpConnectionKey.Create("opencode", @"C:\Work", null, windows: true);
        var b = AcpConnectionKey.Create("opencode", @"C:\Work", "   ", windows: true);
        Assert.Equal(string.Empty, a.ExternalSessionId);
        Assert.Equal(a, b);
        Assert.NotEqual(
            AcpConnectionKey.Create("opencode", @"C:\Work", "ses_1", windows: true),
            a);
    }

    [Fact]
    public void Key_RootWorkspace_KeepsRootSeparator()
    {
        Assert.Equal(@"c:\", AcpConnectionKey.NormalizeWorkspace(@"C:\", windows: true));
        Assert.Equal("/", AcpConnectionKey.NormalizeWorkspace("///", windows: false));
        Assert.Equal(string.Empty, AcpConnectionKey.NormalizeWorkspace("   ", windows: true));
    }

    [Fact]
    public void IdleExpired_SelectsOnlyInactiveExpiredOldestFirst()
    {
        long now = 10_000_000;
        long timeoutMs = (long)AcpConnectionPolicy.DefaultIdleTimeout.TotalMilliseconds;
        var expiredOld = AcpConnectionKey.Create("opencode", @"C:\a", "old", windows: true);
        var expiredNew = AcpConnectionKey.Create("opencode", @"C:\b", "new", windows: true);
        var activeExpired = AcpConnectionKey.Create("opencode", @"C:\c", "active", windows: true);
        var fresh = AcpConnectionKey.Create("opencode", @"C:\d", "fresh", windows: true);
        var entries = new[]
        {
            new AcpConnectionSnapshot(fresh, now - 1_000, false),
            new AcpConnectionSnapshot(expiredNew, now - timeoutMs - 500, false),
            new AcpConnectionSnapshot(activeExpired, now - timeoutMs - 10_000, true),
            new AcpConnectionSnapshot(expiredOld, now - timeoutMs - 5_000, false),
        };

        var selected = AcpConnectionPolicy.SelectIdleExpired(entries, now, AcpConnectionPolicy.DefaultIdleTimeout);

        Assert.Equal(new[] { expiredOld, expiredNew }, selected);
        Assert.False(AcpConnectionPolicy.IsIdleExpired(entries[2], now, AcpConnectionPolicy.DefaultIdleTimeout));
        Assert.True(AcpConnectionPolicy.IsIdleExpired(entries[1], now, AcpConnectionPolicy.DefaultIdleTimeout));
    }

    [Fact]
    public void CapacityEvictions_EvictsLeastRecentlyUsed()
    {
        var a = AcpConnectionKey.Create("opencode", @"C:\a", "a", windows: true);
        var b = AcpConnectionKey.Create("opencode", @"C:\b", "b", windows: true);
        var c = AcpConnectionKey.Create("opencode", @"C:\c", "c", windows: true);
        var d = AcpConnectionKey.Create("opencode", @"C:\d", "d", windows: true);
        var entries = new[]
        {
            new AcpConnectionSnapshot(c, 300, false),
            new AcpConnectionSnapshot(a, 100, false),
            new AcpConnectionSnapshot(d, 400, false),
            new AcpConnectionSnapshot(b, 200, false),
        };

        var evicted = AcpConnectionPolicy.SelectCapacityEvictions(entries, maxConnections: 3);

        Assert.Equal(new[] { a }, evicted);
        Assert.Empty(AcpConnectionPolicy.SelectCapacityEvictions(entries, maxConnections: 4));
        Assert.Equal(new[] { a, b }, AcpConnectionPolicy.SelectCapacityEvictions(entries, maxConnections: 2));
    }

    [Fact]
    public void CapacityEvictions_RespectsProtectAndActiveConnections()
    {
        var activeOldest = AcpConnectionKey.Create("opencode", @"C:\a", "a", windows: true);
        var protectedKey = AcpConnectionKey.Create("opencode", @"C:\b", "b", windows: true);
        var c = AcpConnectionKey.Create("opencode", @"C:\c", "c", windows: true);
        var d = AcpConnectionKey.Create("opencode", @"C:\d", "d", windows: true);
        var entries = new[]
        {
            new AcpConnectionSnapshot(activeOldest, 100, true),
            new AcpConnectionSnapshot(protectedKey, 200, false),
            new AcpConnectionSnapshot(c, 300, false),
            new AcpConnectionSnapshot(d, 400, false),
        };

        var evicted = AcpConnectionPolicy.SelectCapacityEvictions(entries, maxConnections: 3, protect: protectedKey);
        Assert.Equal(new[] { c }, evicted);

        // 活跃连接永远不参与淘汰，即使它们超出上限也最多暂时允许超额。
        var allActive = entries.Select(e => e with { IsActive = true }).ToArray();
        Assert.Empty(AcpConnectionPolicy.SelectCapacityEvictions(allActive, maxConnections: 1));
    }

    [Fact]
    public void Constants_MatchRuntimePolicy()
    {
        Assert.Equal(3, AcpConnectionPolicy.DefaultMaxConnections);
        Assert.Equal(TimeSpan.FromSeconds(90), AcpConnectionPolicy.DefaultIdleTimeout);
        Assert.True(AcpConnectionPolicy.DefaultIdleSweepInterval > TimeSpan.Zero);
        Assert.True(AcpConnectionPolicy.DefaultIdleSweepInterval <= TimeSpan.FromSeconds(30));
        Assert.Equal(TimeSpan.FromSeconds(5), AcpConnectionPolicy.CancelGracePeriod);
        Assert.True(AcpConnectionPolicy.GracefulShutdownTimeout > TimeSpan.Zero);
        Assert.True(AcpConnectionPolicy.GracefulShutdownTimeout < AcpConnectionPolicy.CancelGracePeriod);
    }

    [Fact]
    public void IdleExpired_Default90Seconds_KeepsWarmAndExpiresAtBoundary()
    {
        long now = 50_000_000;
        var key = AcpConnectionKey.Create("opencode", @"C:\a", "s", windows: true);
        var warm = new AcpConnectionSnapshot(key, now - 89_999, false);
        var boundary = new AcpConnectionSnapshot(key, now - 90_000, false);
        Assert.False(AcpConnectionPolicy.IsIdleExpired(warm, now, AcpConnectionPolicy.DefaultIdleTimeout));
        Assert.True(AcpConnectionPolicy.IsIdleExpired(boundary, now, AcpConnectionPolicy.DefaultIdleTimeout));
        Assert.Empty(AcpConnectionPolicy.SelectIdleExpired(new[] { warm }, now, AcpConnectionPolicy.DefaultIdleTimeout));
        Assert.Equal(new[] { key }, AcpConnectionPolicy.SelectIdleExpired(new[] { boundary }, now, AcpConnectionPolicy.DefaultIdleTimeout));
    }

    [Fact]
    public void CapacityEvictions_DefaultMax3_EvictsLeastRecentlyUsedTwo()
    {
        var keys = Enumerable.Range(0, 5)
            .Select(i => AcpConnectionKey.Create("opencode", @"C:\w" + i, "s" + i, windows: true))
            .ToArray();
        var entries = keys
            .Select((k, i) => new AcpConnectionSnapshot(k, i * 100, false))
            .ToArray();
        var evicted = AcpConnectionPolicy.SelectCapacityEvictions(entries, AcpConnectionPolicy.DefaultMaxConnections);
        Assert.Equal(new[] { keys[0], keys[1] }, evicted);
    }

    [Fact]
    public void IdleExpired_WithDefault90Seconds_SkipsActiveConnections()
    {
        var active = AcpConnectionKey.Create("opencode", @"C:\a", "active", windows: true);
        var idle = AcpConnectionKey.Create("opencode", @"C:\b", "idle", windows: true);
        long now = 1_000_000;
        var entries = new[]
        {
            new AcpConnectionSnapshot(active, now - 600_000, true),
            new AcpConnectionSnapshot(idle, now - 91_000, false),
        };
        Assert.Equal(new[] { idle }, AcpConnectionPolicy.SelectIdleExpired(entries, now, AcpConnectionPolicy.DefaultIdleTimeout));
    }
}
