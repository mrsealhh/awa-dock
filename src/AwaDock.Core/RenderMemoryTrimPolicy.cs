using System;

namespace AwaDock.Core;

/// <summary>一次渲染缓存释放计划：是否需要定时、是否激进释放、延迟毫秒与防抖代号。</summary>
public readonly record struct RenderMemoryTrimPlan(bool Schedule, bool Aggressive, int DelayMs, long Generation)
{
    public static RenderMemoryTrimPlan None(long generation) => new(false, false, 0, generation);
}

/// <summary>
/// AwAUI 渲染缓存的窗口生命周期释放策略（纯状态机，便于无头确定性测试）。
/// 规则：窗口失焦后延迟非激进释放；最小化后延迟激进释放；持续后台空闲时周期性非激进释放；
/// 重新激活 / 恢复或再次状态切换时递增 generation 取消旧计划，避免反复抖动。
/// </summary>
public sealed class RenderMemoryTrimPolicy
{
    /// <summary>失焦后等待多久执行非激进释放（避开快速 Alt+Tab 抖动）。</summary>
    public const int InactiveTrimDelayMs = 3000;

    /// <summary>最小化后等待多久执行激进释放（此时窗口不可见，释放纹理/字形/解码图片安全）。</summary>
    public const int MinimizedTrimDelayMs = 2000;

    /// <summary>窗口持续处于后台空闲时的周期性非激进释放间隔。</summary>
    public const int IdleTrimIntervalMs = 60000;

    long _generation;
    bool _active = true;
    bool _minimized;

    public long Generation => _generation;

    public bool IsActive => _active;

    public bool IsMinimized => _minimized;

    /// <summary>窗口激活态变化：激活取消待执行计划；失焦按当前是否最小化安排释放。</summary>
    public RenderMemoryTrimPlan OnActivatedChanged(bool active)
    {
        _active = active;
        _generation++;
        if (active) return RenderMemoryTrimPlan.None(_generation);
        return Schedule(_minimized, _minimized ? MinimizedTrimDelayMs : InactiveTrimDelayMs);
    }

    /// <summary>窗口最小化态变化：最小化安排激进释放；恢复且窗口仍失焦则退回非激进释放，已激活则取消。</summary>
    public RenderMemoryTrimPlan OnMinimizedChanged(bool minimized)
    {
        _minimized = minimized;
        _generation++;
        if (minimized) return Schedule(true, MinimizedTrimDelayMs);
        if (_active) return RenderMemoryTrimPlan.None(_generation);
        return Schedule(false, InactiveTrimDelayMs);
    }

    /// <summary>定时器到期：只有代号仍是最新、窗口仍不活跃时才允许执行，防止旧定时器误触发。</summary>
    public bool TryBeginTrim(long generation, out bool aggressive)
    {
        aggressive = false;
        if (generation != _generation) return false;
        if (_active) return false;
        aggressive = _minimized;
        return true;
    }

    /// <summary>释放完成后：保守渐进释放且窗口仍失焦时，安排一次周期性的后台空闲释放。</summary>
    public RenderMemoryTrimPlan OnTrimCompleted(long generation, bool aggressive)
    {
        if (generation != _generation || _active) return RenderMemoryTrimPlan.None(_generation);
        if (aggressive) return RenderMemoryTrimPlan.None(_generation);
        _generation++;
        return Schedule(false, IdleTrimIntervalMs);
    }

    /// <summary>取消全部待执行计划（卸载 / Dispose）。</summary>
    public RenderMemoryTrimPlan Cancel()
    {
        _generation++;
        return RenderMemoryTrimPlan.None(_generation);
    }

    RenderMemoryTrimPlan Schedule(bool aggressive, int delayMs)
    {
        return new RenderMemoryTrimPlan(true, aggressive, delayMs, _generation);
    }
}
