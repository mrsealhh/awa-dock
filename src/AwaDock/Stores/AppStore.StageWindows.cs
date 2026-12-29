using System;
using System.Collections.Generic;
using System.Linq;
using AwaDock.Core;

namespace AwaDock.Stores;

/// <summary>
/// v2.5 舞台窗口键盘切换（Ctrl+Tab / Ctrl+Shift+Tab / Alt+1..9）：
/// 顺序稳定：先按布局树叶子从左到右 / 从上到下排列可见停靠窗口，再按 Id 排列可见浮窗；
/// 最小化窗口不参与切换；聚焦复用现有 FocusWindow 逻辑，不写入布局撤销历史。
/// </summary>
public sealed partial class AppStore
{
    public IReadOnlyList<string> StageSwitchableWindows()
    {
        var dock = Dock.Value;
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var leaf in DockEngine.TreeLeaves(dock))
        {
            if (leaf.WindowId is { Length: > 0 } id &&
                dock.Find(id) is { Minimized: false, Floating: false } &&
                seen.Add(id))
            {
                list.Add(id);
            }
        }
        foreach (var w in dock.Windows.Where(w => w.Floating && !w.Minimized).OrderBy(w => w.Id, StringComparer.Ordinal))
        {
            if (seen.Add(w.Id)) list.Add(w.Id);
        }
        return list;
    }

    public int StageSwitchableWindowCount() => StageSwitchableWindows().Count;

    /// <summary>在可见舞台窗口之间循环切换：delta=+1 下一个，delta=-1 上一个；少于两个窗口时 no-op。</summary>
    public bool CycleStageWindow(int delta)
    {
        if (delta == 0) return false;
        var list = StageSwitchableWindows();
        if (list.Count <= 1) return false;
        var dock = Dock.Value;
        int current = -1;
        if (!string.IsNullOrEmpty(dock.ActiveId))
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], dock.ActiveId, StringComparison.Ordinal)) { current = i; break; }
            }
        }
        int next;
        if (current < 0)
        {
            next = delta > 0 ? 0 : list.Count - 1;
        }
        else
        {
            int step = delta % list.Count;
            next = (current + step) % list.Count;
            if (next < 0) next += list.Count;
        }
        string target = list[next];
        if (string.Equals(dock.ActiveId, target, StringComparison.Ordinal)) return false;
        FocusWindow(target);
        return true;
    }

    /// <summary>按 1 起始的舞台窗口序号（Alt+1..9）激活窗口；超出范围或窗口不足时 no-op。</summary>
    public bool FocusStageWindowAt(int index)
    {
        if (index < 1 || index > 9) return false;
        var list = StageSwitchableWindows();
        if (index > list.Count) return false;
        string target = list[index - 1];
        if (string.Equals(Dock.Value.ActiveId, target, StringComparison.Ordinal)) return false;
        FocusWindow(target);
        return true;
    }
}
