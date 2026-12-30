using System;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class RenderMemoryTrimPolicyTests
{
    [Fact]
    public void Deactivate_SchedulesNonAggressiveTrim_AfterDelay()
    {
        var policy = new RenderMemoryTrimPolicy();
        var plan = policy.OnActivatedChanged(false);

        Assert.True(plan.Schedule);
        Assert.False(plan.Aggressive);
        Assert.Equal(RenderMemoryTrimPolicy.InactiveTrimDelayMs, plan.DelayMs);
        Assert.True(policy.TryBeginTrim(plan.Generation, out bool aggressive));
        Assert.False(aggressive);
    }

    [Fact]
    public void Reactivate_CancelsPendingTrim_AndRejectsStaleGeneration()
    {
        var policy = new RenderMemoryTrimPolicy();
        var plan = policy.OnActivatedChanged(false);
        var cancel = policy.OnActivatedChanged(true);

        Assert.False(cancel.Schedule);
        Assert.False(policy.TryBeginTrim(plan.Generation, out _));
        Assert.False(policy.TryBeginTrim(cancel.Generation, out _));
    }

    [Fact]
    public void Minimize_UpgradesToAggressiveTrim_AndInvalidatesEarlierPlan()
    {
        var policy = new RenderMemoryTrimPolicy();
        var blurred = policy.OnActivatedChanged(false);
        var minimized = policy.OnMinimizedChanged(true);

        Assert.True(minimized.Schedule);
        Assert.True(minimized.Aggressive);
        Assert.Equal(RenderMemoryTrimPolicy.MinimizedTrimDelayMs, minimized.DelayMs);
        Assert.False(policy.TryBeginTrim(blurred.Generation, out _));
        Assert.True(policy.TryBeginTrim(minimized.Generation, out bool aggressive));
        Assert.True(aggressive);

        var after = policy.OnTrimCompleted(minimized.Generation, aggressive: true);
        Assert.False(after.Schedule);
    }

    [Fact]
    public void RestoreWhileInactive_FallsBackToNonAggressive_WhileRestoreActivatedCancels()
    {
        var policy = new RenderMemoryTrimPolicy();
        policy.OnActivatedChanged(false);
        var minimized = policy.OnMinimizedChanged(true);
        var restoredInactive = policy.OnMinimizedChanged(false);
        Assert.True(restoredInactive.Schedule);
        Assert.False(restoredInactive.Aggressive);
        Assert.Equal(RenderMemoryTrimPolicy.InactiveTrimDelayMs, restoredInactive.DelayMs);
        Assert.False(policy.TryBeginTrim(minimized.Generation, out _));

        policy.OnActivatedChanged(true);
        var activeStateChange = policy.OnMinimizedChanged(false);
        Assert.False(activeStateChange.Schedule);
        Assert.False(policy.TryBeginTrim(restoredInactive.Generation, out _));
    }

    [Fact]
    public void BackgroundIdle_SchedulesPeriodicNonAggressiveTrim_UntilCancelled()
    {
        var policy = new RenderMemoryTrimPolicy();
        var plan = policy.OnActivatedChanged(false);
        Assert.True(policy.TryBeginTrim(plan.Generation, out bool aggressive));
        Assert.False(aggressive);

        var idle = policy.OnTrimCompleted(plan.Generation, aggressive);
        Assert.True(idle.Schedule);
        Assert.False(idle.Aggressive);
        Assert.Equal(RenderMemoryTrimPolicy.IdleTrimIntervalMs, idle.DelayMs);
        Assert.True(policy.TryBeginTrim(idle.Generation, out _));

        var cancelled = policy.Cancel();
        Assert.False(cancelled.Schedule);
        Assert.False(policy.TryBeginTrim(idle.Generation, out _));
    }

    [Fact]
    public void RepeatedDeactivate_DebouncesToLatestGenerationOnly()
    {
        var policy = new RenderMemoryTrimPolicy();
        var first = policy.OnActivatedChanged(false);
        var second = policy.OnActivatedChanged(false);

        Assert.True(second.Schedule);
        Assert.True(second.Generation > first.Generation);
        Assert.False(policy.TryBeginTrim(first.Generation, out _));
        Assert.True(policy.TryBeginTrim(second.Generation, out _));
    }
}
