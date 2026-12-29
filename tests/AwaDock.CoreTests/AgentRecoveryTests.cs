using System;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class AgentRecoveryTests
{
    [Theory]
    [InlineData("The operation was canceled.", AgentFailureKind.Cancelled, true, false)]
    [InlineData("spawn opencode ENOENT", AgentFailureKind.MissingCli, false, false)]
    [InlineData("未检测到本机 OpenCode CLI，请先安装并登录后再试", AgentFailureKind.MissingCli, false, false)]
    [InlineData("401 Unauthorized: invalid api key", AgentFailureKind.Auth, false, false)]
    [InlineData("HTTP 429 rate_limit exceeded", AgentFailureKind.Quota, false, false)]
    [InlineData("402 payment required", AgentFailureKind.Quota, false, false)]
    [InlineData("request timed out after 30s", AgentFailureKind.Timeout, true, true)]
    [InlineData("连接超时，请重试", AgentFailureKind.Timeout, true, true)]
    [InlineData("write EPIPE broken pipe", AgentFailureKind.Connection, true, true)]
    [InlineData("unexpected EOF while reading stream", AgentFailureKind.Connection, true, true)]
    [InlineData("process exited with code 1", AgentFailureKind.Connection, true, true)]
    [InlineData("ACP 连接断开", AgentFailureKind.Connection, true, true)]
    [InlineData("invalid configuration for model", AgentFailureKind.Config, false, false)]
    [InlineData("something unexpected happened", AgentFailureKind.Unknown, true, false)]
    public void Classify_MapsCommonFailures_AndBuildsAdvice(
        string message,
        AgentFailureKind expectedKind,
        bool retryable,
        bool reconnect)
    {
        var advice = AgentRecovery.Classify(message);

        Assert.Equal(expectedKind, advice.Kind);
        Assert.Equal(retryable, advice.Retryable);
        Assert.Equal(retryable, advice.CanRetry);
        Assert.Equal(reconnect, advice.ReconnectSuggested);
        Assert.Equal(reconnect, advice.ShouldReconnect);
        Assert.Equal(expectedKind is AgentFailureKind.Connection or AgentFailureKind.Timeout, advice.IsInterruption);
        Assert.True(Localization.HasKey(advice.NoticeKey, Localization.ZhCn));
        Assert.True(Localization.HasKey(advice.NoticeKey, Localization.EnUs));
    }

    [Fact]
    public void Classify_CancelledFlagAndEmptyMessage()
    {
        var cancelled = AgentRecovery.Classify("anything", cancelled: true);
        Assert.Equal(AgentFailureKind.Cancelled, cancelled.Kind);
        Assert.True(cancelled.Retryable);
        Assert.False(cancelled.ReconnectSuggested);
        Assert.Equal("retry", cancelled.Action);

        var empty = AgentRecovery.Classify("   ");
        Assert.Equal(AgentFailureKind.Unknown, empty.Kind);
        Assert.True(empty.Retryable);
        Assert.False(empty.ReconnectSuggested);
        Assert.Equal("chat.recovery.unknown", empty.NoticeKey);
    }

    [Theory]
    [InlineData("这是正常的回答，已经完成修复并补充了测试。")]
    [InlineData("Here is a normal answer about connection pools and auth flows.")]
    public void Classify_DoesNotMisclassifyNormalAnswerText(string text)
    {
        var advice = AgentRecovery.Classify(text);
        Assert.Equal(AgentFailureKind.Unknown, advice.Kind);
        Assert.False(advice.ReconnectSuggested);
    }

    [Fact]
    public void For_AllKinds_HaveStableActionAndLocalizedNoticeKeys()
    {
        foreach (AgentFailureKind kind in Enum.GetValues<AgentFailureKind>())
        {
            var advice = AgentRecovery.For(kind);
            Assert.Equal(kind, advice.Kind);
            Assert.True(Localization.HasKey(advice.NoticeKey, Localization.ZhCn), "missing zh key " + advice.NoticeKey);
            Assert.True(Localization.HasKey(advice.NoticeKey, Localization.EnUs), "missing en key " + advice.NoticeKey);
            Assert.Contains(advice.Action, new[] { "retry-or-reconnect", "retry", "reconnect", "none" });
        }
    }

    [Fact]
    public void ExceptionOverload_UsesMessageAndCancellation()
    {
        Assert.Equal(AgentFailureKind.Connection,
            AgentRecovery.Classify(new InvalidOperationException("broken pipe")).Kind);
        Assert.Equal(AgentFailureKind.Cancelled,
            AgentRecovery.Classify(new OperationCanceledException(), cancelled: true).Kind);
        Assert.Equal(AgentFailureKind.Unknown, AgentRecovery.Classify((Exception?)null).Kind);
        Assert.False(AgentRecovery.IsRetryable("429 rate limit"));
        Assert.True(AgentRecovery.IsRetryable("request timed out"));
    }
}
