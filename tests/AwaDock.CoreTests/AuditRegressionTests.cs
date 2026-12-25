using System;
using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class AuditRegressionTests
{
    [Fact]
    public void EvaluateResult_CommitSubjectContainingFailureWords_IsSuccess()
    {
        var r = GitCommands.EvaluateResult(
            "[main abc1234] fix: handle failed login and nothing to commit conflict", "提交");
        Assert.True(r.Success);
        Assert.Contains("提交成功", r.Summary);
        Assert.Contains("[main abc1234]", r.Summary);
    }

    [Fact]
    public void EvaluateResult_RejectedPushStillFails()
    {
        var r = GitCommands.EvaluateResult("To github.com:x\n ! [rejected] main -> main (fetch first)", "推送");
        Assert.False(r.Success);
        Assert.Contains("rejected", r.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DiffUtil_HunkLinesStartingWithDoubleDashOrDoublePlus_AreNotHeaders()
    {
        string diff = "--- a/q.sql\n+++ b/q.sql\n@@ -1,2 +1,2 @@\n-- old comment\n++ new comment\n ctx\n";
        var (added, removed) = DiffUtil.Stat(diff);
        Assert.Equal(1, added);
        Assert.Equal(1, removed);
        var lines = DiffUtil.Parse(diff);
        Assert.Contains(lines, l => l.Kind == DiffLineKind.Remove && l.Text == "- old comment");
        Assert.Contains(lines, l => l.Kind == DiffLineKind.Add && l.Text == "+ new comment");
        Assert.Equal(2, lines.Count(l => l.Kind == DiffLineKind.File));
    }

    [Fact]
    public void DiffUtil_StatStillSkipsRealHeaders()
    {
        var (added, removed) = DiffUtil.Stat("--- a/x\n+++ b/x\n@@ -1 +1 @@\n-a\n+b\n");
        Assert.Equal(1, added);
        Assert.Equal(1, removed);
    }

    [Theory]
    [InlineData("src/Auth/TokenGuard.cs", true)]
    [InlineData("a.txt", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("../evil.txt", false)]
    [InlineData("a/../../evil.txt", false)]
    [InlineData("/etc/passwd", false)]
    [InlineData("C:/Windows/win.ini", false)]
    [InlineData("a\0b", false)]
    [InlineData("a//b", false)]
    [InlineData("a/./b", false)]
    public void TimeTravel_IsSafeRelativePath_RejectsTraversalAndRoots(string path, bool expected)
    {
        Assert.Equal(expected, TimeTravelRules.IsSafeRelativePath(path));
    }

    [Fact]
    public void TimeTravel_IsSafeRelativePath_RejectsWindowsAdsAndDeviceNames_OnWindows()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.False(TimeTravelRules.IsSafeRelativePath("secret.txt:hidden"));
        Assert.False(TimeTravelRules.IsSafeRelativePath("a/CON"));
        Assert.False(TimeTravelRules.IsSafeRelativePath("NUL.txt"));
        Assert.False(TimeTravelRules.IsSafeRelativePath("COM1"));
        Assert.False(TimeTravelRules.IsSafeRelativePath("dir/trailing."));
        Assert.False(TimeTravelRules.IsSafeRelativePath("dir/trailing "));
        Assert.False(TimeTravelRules.IsSafeRelativePath("bad|name.txt"));
        Assert.True(TimeTravelRules.IsSafeRelativePath("src/console.cs"));
    }

    [Fact]
    public void TimeTravel_Diff_IgnoresUnsafeSnapshotPaths()
    {
        var snapshot = TimeTravelCapture.CreateSnapshot("snap-bad", "s1", @"C:\repo", 1, "回合 1", "t", 1, DateTimeOffset.Now,
            new[]
            {
                TimeTravelCapture.FromText("../outside.txt", "evil"),
                TimeTravelCapture.FromText("src/ok.cs", "v1"),
            });
        var current = new[]
        {
            TimeTravelCapture.FromText("src/ok.cs", "v2"),
        };
        var diff = TimeTravelDiffCalculator.Compute(snapshot, current);
        Assert.DoesNotContain(diff.Files, f => f.RelativePath.Contains(".."));
        Assert.Single(diff.Files);
        Assert.Equal("src/ok.cs", diff.Files[0].RelativePath);
        Assert.Equal(TimeTravelChangeKind.Modified, diff.Files[0].Kind);
    }

    [Fact]
    public void TimeTravel_SnapshotFilePolicy_IsAtLeastTotalBytes()
    {
        Assert.True(TimeTravelPolicy.MaxSnapshotFileBytes >= TimeTravelPolicy.MaxTotalBytes);
    }

    [Theory]
    [InlineData("https://github.com/mrsealhh/awa-dock/releases/download/v1.7.0/AwaDock.exe", true)]
    [InlineData("http://github.com/x", false)]
    [InlineData("file:///C:/Windows/System32/calc.exe", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void UpdateLogic_IsHttpsUrl_OnlyAcceptsHttps(string? url, bool expected)
    {
        Assert.Equal(expected, UpdateLogic.IsHttpsUrl(url));
    }

    [Fact]
    public void DiagnosticLog_RedactSecrets_MasksCommonCredentials()
    {
        string raw = "Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.payload.sig\n" +
                     "OPENAI_API_KEY=sk-proj-abcdefgh12345678 and ghp_abcdefgh12345678\n" +
                     "leaked sk-proj-zzzzzzzzzzzz1234\n" +
                     "header Bearer zyxwvutsrqponm\n" +
                     "password=hunter2 api_key: my-secret-value\n" +
                     "plain message TokenGuard tokens 1234";
        string redacted = DiagnosticLog.RedactSecrets(raw);
        Assert.DoesNotContain("dxJxeWglObRTYiN1BiK7", redacted);
        Assert.DoesNotContain("sk-proj-abcdefgh12345678", redacted);
        Assert.DoesNotContain("sk-proj-zzzzzzzzzzzz1234", redacted);
        Assert.DoesNotContain("ghp_abcdefgh12345678", redacted);
        Assert.DoesNotContain("hunter2", redacted);
        Assert.DoesNotContain("my-secret-value", redacted);
        Assert.DoesNotContain("zyxwvutsrqponm", redacted);
        Assert.Contains("Bearer ***", redacted);
        Assert.Contains("sk-***", redacted);
        Assert.Contains("ghp_***", redacted);
        Assert.Contains("password=***", redacted);
        Assert.Contains("TokenGuard", redacted);
        Assert.Contains("tokens 1234", redacted);

        var entry = DiagnosticLog.Create(1, LogLevel.Warn, "git", "push failed token=abcd1234",
            "Bearer abcdefghijklmnop and password=secret123");
        Assert.DoesNotContain("abcd1234", entry.Title);
        Assert.DoesNotContain("abcdefghijklmnop", entry.Detail);
        Assert.DoesNotContain("secret123", entry.Detail);
    }
}
