using System;
using System.Collections.Generic;
using System.Linq;

namespace AwaDock.Core;

/// <summary>分割树节点方向：Columns 为左右分栏，Rows 为上下分行。</summary>
public enum DockSplitAxis
{
    Columns,
    Rows,
}

/// <summary>拖拽窗口到目标窗口 / 舞台区域时的停靠方向。</summary>
public enum DockDropZone
{
    None,
    Left,
    Right,
    Top,
    Bottom,
    Center,
}

/// <summary>
/// 停靠分割树节点（不可变记录）。叶子保存窗口 id（null 表示空占位格），
/// 分割节点保存方向、第一子节点占比（0..1）与两个子树。
/// </summary>
public sealed record DockNode
{
    public string? WindowId { get; init; }
    public DockSplitAxis? Axis { get; init; }
    public double Ratio { get; init; } = 0.5;
    public DockNode? First { get; init; }
    public DockNode? Second { get; init; }

    public bool IsLeaf => Axis is null;
    public bool IsSplit => Axis is not null;

    public static DockNode Leaf(string? windowId) => new() { WindowId = windowId };

    public static DockNode Split(DockSplitAxis axis, double ratio, DockNode first, DockNode second) =>
        new()
        {
            Axis = axis,
            Ratio = double.IsFinite(ratio) ? DockEngine.ClampSplit(ratio) : 0.5,
            First = first,
            Second = second,
        };
}

/// <summary>分割树叶子几何：归一化路径、窗口 id 与舞台矩形。</summary>
public sealed record DockLeafView(string Path, string? WindowId, RectF Rect);

/// <summary>分割树分割线几何：路径、方向、第一子占比与分割节点覆盖矩形。</summary>
public sealed record DockSplitView(string Path, DockSplitAxis Axis, double Ratio, RectF Rect);

/// <summary>指针位置命中的停靠目标（目标叶子 + 方向 + 高亮矩形）。</summary>
public sealed record DockTarget(
    string LeafPath,
    string? WindowId,
    DockDropZone Zone,
    RectF LeafRect,
    RectF PreviewRect);

public static partial class DockEngine
{
    const string RootPath = "r";

    static double ClampTreeRatio(double v) => double.IsFinite(v) ? ClampSplit(v) : 0.5;

    static string? SlotAt(string?[] slots, int index) =>
        index >= 0 && index < slots.Length ? slots[index] : null;

    /// <summary>由旧模板几何构建等价分割树（保留空占位格与每层比例）。</summary>
    static DockNode BuildLegacyTree(DockState s)
    {
        var layout = s.Layout;
        double c = ClampSplit(s.ColSplit);
        double r = ClampSplit(s.RowSplit);
        var slots = (string?[])s.Slots.Clone();
        // 旧数据中最小化窗口会从槽位清空；这里按原 Slot 补回空槽，保证恢复时回到原格。
        var used = new HashSet<string>(slots.Where(x => x is not null).Select(x => x!));
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i] is not null) continue;
            var min = s.Windows.FirstOrDefault(w => w.Minimized && !w.Floating && w.Slot == i && used.Add(w.Id));
            if (min is not null) slots[i] = min.Id;
        }
        string? S0 = SlotAt(slots, 0);
        string? S1 = SlotAt(slots, 1);
        string? S2 = SlotAt(slots, 2);
        string? S3 = SlotAt(slots, 3);
        return layout switch
        {
            StageLayout.Columns2 => DockNode.Split(DockSplitAxis.Columns, c, DockNode.Leaf(S0), DockNode.Leaf(S1)),
            StageLayout.Rows2 => DockNode.Split(DockSplitAxis.Rows, r, DockNode.Leaf(S0), DockNode.Leaf(S1)),
            StageLayout.Columns3 => DockNode.Split(
                DockSplitAxis.Columns,
                1d / 3,
                DockNode.Leaf(S0),
                DockNode.Split(DockSplitAxis.Columns, 0.5, DockNode.Leaf(S1), DockNode.Leaf(S2))),
            StageLayout.LeftStackRight => DockNode.Split(
                DockSplitAxis.Columns,
                c,
                DockNode.Leaf(S0),
                DockNode.Split(DockSplitAxis.Rows, r, DockNode.Leaf(S1), DockNode.Leaf(S2))),
            StageLayout.LeftRightStack => DockNode.Split(
                DockSplitAxis.Columns,
                c,
                DockNode.Split(DockSplitAxis.Rows, r, DockNode.Leaf(S0), DockNode.Leaf(S1)),
                DockNode.Leaf(S2)),
            StageLayout.Quad => DockNode.Split(
                DockSplitAxis.Rows,
                r,
                DockNode.Split(DockSplitAxis.Columns, c, DockNode.Leaf(S0), DockNode.Leaf(S1)),
                DockNode.Split(DockSplitAxis.Columns, c, DockNode.Leaf(S2), DockNode.Leaf(S3))),
            _ => DockNode.Leaf(S0),
        };
    }

    /// <summary>获取状态对应的分割树；旧状态没有树时自动按旧模板迁移。</summary>
    public static DockNode? TreeRoot(DockState s) => s.Root ?? BuildLegacyTree(s);

    /// <summary>规范化分割树：剔除不存在或重复的窗口叶子并保持结构空子节点整理。</summary>
    static DockNode? NormalizeTreeNode(DockNode? node, DockState s, HashSet<string> seen)
    {
        if (node is null) return null;
        if (node.IsLeaf)
        {
            string? id = node.WindowId;
            if (id is null || s.Find(id) is null) return DockNode.Leaf(null);
            if (!seen.Add(id)) return DockNode.Leaf(null);
            return DockNode.Leaf(id);
        }
        var first = NormalizeTreeNode(node.First, s, seen);
        var second = NormalizeTreeNode(node.Second, s, seen);
        if (first is null) return second;
        if (second is null) return first;
        return DockNode.Split(node.Axis!.Value, node.Ratio, first, second);
    }

    static DockNode? NormalizeTree(DockState s, DockNode? root) =>
        NormalizeTreeNode(root, s, new HashSet<string>());

    static void WalkTree(
        DockNode? node,
        string path,
        RectF bounds,
        List<DockLeafView> leaves,
        List<DockSplitView>? splits)
    {
        if (node is null) return;
        if (node.IsLeaf)
        {
            leaves.Add(new DockLeafView(path, node.WindowId, bounds));
            return;
        }
        double ratio = ClampTreeRatio(node.Ratio);
        var axis = node.Axis!.Value;
        splits?.Add(new DockSplitView(path, axis, ratio, bounds));
        RectF first, second;
        if (axis == DockSplitAxis.Columns)
        {
            first = new RectF(bounds.X, bounds.Y, bounds.W * ratio, bounds.H);
            second = new RectF(bounds.X + bounds.W * ratio, bounds.Y, bounds.W * (1 - ratio), bounds.H);
        }
        else
        {
            first = new RectF(bounds.X, bounds.Y, bounds.W, bounds.H * ratio);
            second = new RectF(bounds.X, bounds.Y + bounds.H * ratio, bounds.W, bounds.H * (1 - ratio));
        }
        WalkTree(node.First, path + "0", first, leaves, splits);
        WalkTree(node.Second, path + "1", second, leaves, splits);
    }

    /// <summary>当前分割树叶子几何（按从左到右 / 从上到下遍历顺序）。</summary>
    public static IReadOnlyList<DockLeafView> TreeLeaves(DockState s)
    {
        var leaves = new List<DockLeafView>();
        var root = TreeRoot(s);
        WalkTree(root, RootPath, new RectF(0, 0, 1, 1), leaves, null);
        return leaves;
    }

    /// <summary>当前分割树的所有分割线几何。</summary>
    public static IReadOnlyList<DockSplitView> TreeSplits(DockState s)
    {
        var leaves = new List<DockLeafView>();
        var splits = new List<DockSplitView>();
        var root = TreeRoot(s);
        WalkTree(root, RootPath, new RectF(0, 0, 1, 1), leaves, splits);
        return splits;
    }

    /// <summary>分割树是否仍与旧模板几何一致（用于兼容旧模板分隔线呈现）。</summary>
    public static bool UsesLegacyLayout(DockState s)
    {
        if (s.Root is null) return true;
        int count = SlotCount(s.Layout);
        var leaves = TreeLeaves(s);
        if (leaves.Count != count) return false;
        var rects = Slots(s.Layout, s.ColSplit, s.RowSplit);
        for (int i = 0; i < count; i++)
        {
            string? legacyId = i < s.Slots.Length ? s.Slots[i] : null;
            if (legacyId is not null && s.Find(legacyId) is not { Minimized: false } lw) legacyId = null;
            string? leafId = leaves[i].WindowId;
            if (leafId is not null && s.Find(leafId) is not { Minimized: false }) leafId = null;
            if (legacyId != leafId) return false;
            var a = leaves[i].Rect;
            var b = rects[i];
            if (Math.Abs(a.X - b.X) > 1e-4 || Math.Abs(a.Y - b.Y) > 1e-4 ||
                Math.Abs(a.W - b.W) > 1e-4 || Math.Abs(a.H - b.H) > 1e-4)
                return false;
        }
        return true;
    }

    static DockNode? UpdateNodeAt(DockNode? node, string currentPath, string targetPath, Func<DockNode, DockNode?> update)
    {
        if (node is null) return null;
        if (currentPath == targetPath) return update(node);
        if (node.IsLeaf) return node;
        if (targetPath.Length <= currentPath.Length || !targetPath.StartsWith(currentPath, StringComparison.Ordinal))
            return node;
        char branch = targetPath[currentPath.Length];
        if (branch == '0')
        {
            var next = UpdateNodeAt(node.First, currentPath + "0", targetPath, update);
            return next is null ? node.Second : node with { First = next };
        }
        else if (branch == '1')
        {
            var next = UpdateNodeAt(node.Second, currentPath + "1", targetPath, update);
            return next is null ? node.First : node with { Second = next };
        }
        return node;
    }

    static DockNode? RemoveWindowNode(DockNode? node, string id)
    {
        if (node is null) return null;
        if (node.IsLeaf) return node.WindowId == id ? null : node;
        var first = RemoveWindowNode(node.First, id);
        var second = RemoveWindowNode(node.Second, id);
        if (first is null) return second;
        if (second is null) return first;
        return node with { First = first, Second = second };
    }

    static string? FindWindowPath(DockNode? node, string currentPath, string id)
    {
        if (node is null) return null;
        if (node.IsLeaf) return node.WindowId == id ? currentPath : null;
        return FindWindowPath(node.First, currentPath + "0", id)
            ?? FindWindowPath(node.Second, currentPath + "1", id);
    }

    static bool IsAllEmptyLeaves(DockNode? node)
    {
        if (node is null) return true;
        if (node.IsLeaf) return node.WindowId is null;
        return IsAllEmptyLeaves(node.First) && IsAllEmptyLeaves(node.Second);
    }

    static RectF? FindLeafRectAt(DockNode? root, string path)
    {
        var leaves = new List<DockLeafView>();
        WalkTree(root, RootPath, new RectF(0, 0, 1, 1), leaves, null);
        return leaves.FirstOrDefault(l => l.Path == path)?.Rect;
    }

    /// <summary>
    /// 同步分割树到 DockState：树内窗口标记停靠并写入格子矩形与槽位序号；
    /// 树外窗口保持 / 回落为浮窗，绝不丢窗口。
    /// </summary>
    static DockState ApplyTree(DockState s, DockNode? root)
    {
        var normalized = NormalizeTree(s, root);
        var leaves = new List<DockLeafView>();
        WalkTree(normalized, RootPath, new RectF(0, 0, 1, 1), leaves, null);
        var slotOf = new Dictionary<string, int>(StringComparer.Ordinal);
        var rectOf = new Dictionary<string, RectF>(StringComparer.Ordinal);
        for (int i = 0; i < leaves.Count; i++)
        {
            if (leaves[i].WindowId is { } id && s.Find(id) is not null && !slotOf.ContainsKey(id))
            {
                slotOf[id] = i;
                rectOf[id] = leaves[i].Rect;
            }
        }
        long z = NextZ(s) + 1;
        var windows = new List<DockWindow>(s.Windows.Length);
        foreach (var w in s.Windows)
        {
            if (slotOf.TryGetValue(w.Id, out int slot))
            {
                var r = rectOf[w.Id];
                windows.Add(w with { Floating = false, Slot = slot, X = r.X, Y = r.Y, W = r.W, H = r.H });
            }
            else if (w.Floating)
            {
                windows.Add(w with { Slot = -1 });
            }
            else
            {
                var r = ClampFloatingRect(TreeRectOf(s, w));
                windows.Add(w with
                {
                    Floating = true,
                    Slot = -1,
                    X = r.X,
                    Y = r.Y,
                    W = r.W,
                    H = r.H,
                    Z = z++,
                });
            }
        }
        var slots = leaves.Select(l =>
        {
            if (l.WindowId is not { } id) return null;
            var w = s.Find(id);
            return w is { Minimized: false } ? id : null;
        }).ToArray();
        return s with
        {
            Root = normalized,
            Windows = windows.ToArray(),
            Slots = slots,
        };
    }

    static RectF TreeRectOf(DockState s, DockWindow w)
    {
        foreach (var leaf in TreeLeaves(s))
        {
            if (leaf.WindowId == w.Id) return leaf.Rect;
        }
        return w.Floating ? new RectF(w.X, w.Y, w.W, w.H) : new RectF(w.X, w.Y, w.W, w.H);
    }

    /// <summary>指针在矩形内的分区：外圈 30% 为上/下/左/右，其余为中心。</summary>
    public static DockDropZone DropZoneInRect(double fx, double fy, RectF rect, double edgeRatio = 0.3)
    {
        if (rect.W <= 0 || rect.H <= 0) return DockDropZone.Center;
        double rx = (fx - rect.X) / rect.W;
        double ry = (fy - rect.Y) / rect.H;
        if (rx < 0 || rx > 1 || ry < 0 || ry > 1) return DockDropZone.None;
        double dl = rx, dr = 1 - rx, dt = ry, db = 1 - ry;
        double min = Math.Min(Math.Min(dl, dr), Math.Min(dt, db));
        if (min > edgeRatio) return DockDropZone.Center;
        if (min == dl) return DockDropZone.Left;
        if (min == dr) return DockDropZone.Right;
        if (min == dt) return DockDropZone.Top;
        return DockDropZone.Bottom;
    }

    static RectF PreviewRectFor(RectF r, DockDropZone zone) => zone switch
    {
        DockDropZone.Left => new RectF(r.X, r.Y, r.W * 0.5, r.H),
        DockDropZone.Right => new RectF(r.X + r.W * 0.5, r.Y, r.W * 0.5, r.H),
        DockDropZone.Top => new RectF(r.X, r.Y, r.W, r.H * 0.5),
        DockDropZone.Bottom => new RectF(r.X, r.Y + r.H * 0.5, r.W, r.H * 0.5),
        DockDropZone.Center => new RectF(r.X + r.W * 0.12, r.Y + r.H * 0.12, r.W * 0.76, r.H * 0.76),
        _ => r,
    };

    /// <summary>在舞台归一化坐标处检测目标叶子与五方向停靠区。</summary>
    public static DockTarget? FindDropTarget(DockState s, double fx, double fy)
    {
        foreach (var leaf in TreeLeaves(s))
        {
            if (!leaf.Rect.Contains(fx, fy)) continue;
            var zone = DropZoneInRect(fx, fy, leaf.Rect);
            if (zone == DockDropZone.None) continue;
            return new DockTarget(leaf.Path, leaf.WindowId, zone, leaf.Rect, PreviewRectFor(leaf.Rect, zone));
        }
        return null;
    }

    static DockNode? InsertAdjacent(DockNode? root, string targetPath, string id, DockDropZone zone)
    {
        var dragged = DockNode.Leaf(id);
        return UpdateNodeAt(root, RootPath, targetPath, leaf =>
        {
            var target = DockNode.Leaf(leaf.WindowId);
            return zone switch
            {
                DockDropZone.Left => DockNode.Split(DockSplitAxis.Columns, 0.5, dragged, target),
                DockDropZone.Right => DockNode.Split(DockSplitAxis.Columns, 0.5, target, dragged),
                DockDropZone.Top => DockNode.Split(DockSplitAxis.Rows, 0.5, dragged, target),
                DockDropZone.Bottom => DockNode.Split(DockSplitAxis.Rows, 0.5, target, dragged),
                _ => leaf,
            };
        });
    }

    static DockNode? WrapStage(DockNode root, string id, DockDropZone zone)
    {
        var dragged = DockNode.Leaf(id);
        return zone switch
        {
            DockDropZone.Left => DockNode.Split(DockSplitAxis.Columns, 0.5, dragged, root),
            DockDropZone.Right => DockNode.Split(DockSplitAxis.Columns, 0.5, root, dragged),
            DockDropZone.Top => DockNode.Split(DockSplitAxis.Rows, 0.5, dragged, root),
            DockDropZone.Bottom => DockNode.Split(DockSplitAxis.Rows, 0.5, root, dragged),
            _ => root,
        };
    }

    static DockState PlaceDocked(DockState s, DockNode? root, string id, string? floatedId = null, RectF floatedRect = default)
    {
        var next = ApplyTree(s, root);
        long z = NextZ(s);
        var windows = next.Windows.Select(w =>
        {
            if (w.Id == id)
                return w with { Floating = false, Minimized = false, Z = z };
            if (floatedId is not null && w.Id == floatedId)
            {
                var r = ClampFloatingRect(floatedRect);
                return w with
                {
                    Floating = true,
                    Slot = -1,
                    Minimized = false,
                    X = r.X,
                    Y = r.Y,
                    W = r.W,
                    H = r.H,
                    Z = z + 1,
                };
            }
            return w;
        }).ToArray();
        return next with { Windows = windows, ActiveId = id };
    }

    static DockState MaximizeAtStage(DockState s, string id, DockNode? root)
    {
        // 其余仍停靠的窗口按当前格子矩形浮出，不丢窗口。
        var others = new List<(string Id, RectF Rect)>();
        var seen = new HashSet<string> { id };
        foreach (var leaf in TreeLeaves(s))
        {
            if (leaf.WindowId is { } wid && wid != id && seen.Add(wid) && s.Find(wid) is { Minimized: false })
                others.Add((wid, leaf.Rect));
        }
        var next = ApplyTree(s, DockNode.Leaf(id));
        long z = NextZ(s);
        var windows = next.Windows.Select(w =>
        {
            if (w.Id == id) return w with { Floating = false, Minimized = false, Z = z };
            var o = others.FirstOrDefault(x => x.Id == w.Id);
            if (o.Id is not null)
            {
                var r = ClampFloatingRect(o.Rect);
                return w with { Floating = true, Slot = -1, X = r.X, Y = r.Y, W = r.W, H = r.H, Z = z + 1 };
            }
            return w;
        }).ToArray();
        return next with { Windows = windows, ActiveId = id };
    }

    /// <summary>
    /// 将窗口停靠到目标窗口的 左/右/上/下/中心 区域。
    /// targetId 为 null 时相对整个舞台：左/右/上/下分割整个舞台，中心最大化到主区。
    /// </summary>
    public static DockState DockTo(DockState s, string id, string? targetId, DockDropZone zone)
    {
        if (zone == DockDropZone.None) return s;
        if (s.Find(id) is null) return s;
        if (targetId is null) return DockToStage(s, id, zone);
        if (targetId == id)
        {
            if (zone == DockDropZone.Center) return DockToStage(s, id, DockDropZone.Center);
            return s;
        }
        var normRoot = NormalizeTree(s, TreeRoot(s));
        string? targetPath = FindWindowPath(normRoot, RootPath, targetId);
        if (targetPath is null) return s;
        return DockToPathCore(s, id, normRoot, targetPath, zone);
    }

    /// <summary>相对整个舞台停靠：边缘分割舞台（空舞台直接落位），中心最大化。</summary>
    public static DockState DockToStage(DockState s, string id, DockDropZone zone)
    {
        if (zone == DockDropZone.None) return s;
        if (s.Find(id) is null) return s;
        var root = NormalizeTree(s, TreeRoot(s));
        if (zone == DockDropZone.Center) return MaximizeAtStage(s, id, root);
        if (root is null || IsAllEmptyLeaves(root))
            return PlaceDocked(s, DockNode.Leaf(id), id);
        root = RemoveWindowNode(root, id);
        if (root is null || IsAllEmptyLeaves(root))
            return PlaceDocked(s, DockNode.Leaf(id), id);
        return PlaceDocked(s, WrapStage(root, id, zone), id);
    }

    /// <summary>将窗口停靠到指定叶子路径（支持空占位格）。</summary>
    public static DockState DockToPath(DockState s, string id, string targetPath, DockDropZone zone)
    {
        if (zone == DockDropZone.None) return s;
        if (s.Find(id) is null || string.IsNullOrEmpty(targetPath)) return s;
        var root = NormalizeTree(s, TreeRoot(s));
        if (root is null) return s;
        var targetLeaf = FindLeafAtPath(root, targetPath);
        if (targetLeaf is null) return s;
        // 拖到自身所在叶子：非中心方向直接忽略，避免自分割产生重复/空叶；中心等价于最大化舞台。
        if (targetLeaf.WindowId == id)
        {
            if (zone == DockDropZone.Center) return DockToStage(s, id, DockDropZone.Center);
            return s;
        }
        if (FindLeafRectAt(root, targetPath) is null) return s;
        return DockToPathCore(s, id, root, targetPath, zone);
    }

    static DockState DockToPathCore(DockState s, string id, DockNode? root, string targetPath, DockDropZone zone)
    {
        if (root is null) return s;
        string? dragPath = FindWindowPath(root, RootPath, id);
        if (zone == DockDropZone.Center)
        {
            if (dragPath is not null)
            {
                if (dragPath == targetPath) return DockToStage(s, id, DockDropZone.Center);
                // 两个停靠窗口之间中心互换，保持布局骨架与窗口不丢失。
                string? targetId = FindLeafAtPath(root, targetPath)?.WindowId;
                var swapped = UpdateNodeAt(root, RootPath, dragPath, _ => DockNode.Leaf(targetId));
                swapped = UpdateNodeAt(swapped, RootPath, targetPath, _ => DockNode.Leaf(id));
                return PlaceDocked(s, swapped, id);
            }
            var targetLeaf = FindLeafAtPath(root, targetPath);
            if (targetLeaf is null) return s;
            var targetRect = FindLeafRectAt(root, targetPath) ?? new RectF(0, 0, 1, 1);
            if (targetLeaf.WindowId is { } displacedId && displacedId != id)
            {
                var replaced = UpdateNodeAt(root, RootPath, targetPath, _ => DockNode.Leaf(id));
                return PlaceDocked(s, replaced, id, displacedId, targetRect);
            }
            var filled = UpdateNodeAt(root, RootPath, targetPath, _ => DockNode.Leaf(id));
            return PlaceDocked(s, filled, id);
        }
        // 左/右/上/下：先移除拖动窗口原叶子（兄弟提升），再相对目标叶子分割插入。
        var targetBefore = FindLeafAtPath(root, targetPath);
        if (targetBefore is null) return s;
        string? targetWindowId = targetBefore.WindowId;
        if (dragPath is not null) root = RemoveWindowNode(root, id);
        root = NormalizeTree(s, root);
        if (root is null) root = DockNode.Leaf(null);
        string? newTargetPath = targetWindowId is not null
            ? FindWindowPath(root, RootPath, targetWindowId)
            : null;
        if (newTargetPath is null)
        {
            // 目标为空占位格且路径因兄弟提升变化：沿祖先路径查找被提升的叶子。
            string probe = targetPath;
            while (probe.Length >= RootPath.Length && FindLeafAtPath(root, probe) is null)
                probe = probe[..^1];
            if (probe.Length >= RootPath.Length) newTargetPath = probe;
        }
        if (newTargetPath is null) return s;
        var next = InsertAdjacent(root, newTargetPath, id, zone);
        return PlaceDocked(s, next, id);
    }

    static DockNode? FindLeafAtPath(DockNode? node, string currentPath, string targetPath)
    {
        if (node is null) return null;
        if (currentPath == targetPath) return node.IsLeaf ? node : null;
        if (node.IsLeaf) return null;
        if (targetPath.Length <= currentPath.Length || !targetPath.StartsWith(currentPath, StringComparison.Ordinal))
            return null;
        char branch = targetPath[currentPath.Length];
        return branch == '0'
            ? FindLeafAtPath(node.First, currentPath + "0", targetPath)
            : FindLeafAtPath(node.Second, currentPath + "1", targetPath);
    }

    static DockNode? FindLeafAtPath(DockNode? node, string targetPath) =>
        FindLeafAtPath(node, RootPath, targetPath);

    static DockState OpenFloatingAtCascade(DockState s, string id, WindowKind kind, string title, string accent, string refId)
    {
        long z = NextZ(s);
        RectF rect = CascadeRect(s.Cascade);
        var w = new DockWindow(id, kind, title, accent, refId, true, rect.X, rect.Y, rect.W, rect.H, false, -1, z);
        return s with
        {
            Windows = s.Windows.Append(w).ToArray(),
            ActiveId = id,
            Cascade = s.Cascade + 1,
        };
    }

    /// <summary>
    /// 打开或移动会话窗口到目标窗口 / 整个舞台的 5 向停靠区：未打开会话先创建窗口，
    /// 已最小化或浮出的会话恢复并停靠；同 id 不重复叶；无效目标退回整舞台规则。
    /// </summary>
    public static DockState OpenOrMoveAtZone(DockState s, string id, WindowKind kind, string title, string accent, string refId, string? targetId, DockDropZone zone) =>
        OpenOrMoveAtZone(s, id, kind, title, accent, refId, targetId, null, zone);

    public static DockState OpenOrMoveAtZone(
        DockState s,
        string id,
        WindowKind kind,
        string title,
        string accent,
        string refId,
        string? targetId,
        string? targetPath,
        DockDropZone zone)
    {
        if (string.IsNullOrEmpty(id)) return s;
        bool existed = s.Find(id) is not null;
        if (existed && zone == DockDropZone.None) return Focus(s, id);

        DockState next = s;
        if (!existed)
        {
            if (zone == DockDropZone.None)
            {
                next = Open(s, id, kind, title, accent, refId);
            }
            else
            {
                bool hasStageLeaves = TreeLeaves(s).Any(l => l.WindowId is { } wid && s.Find(wid) is not null);
                next = hasStageLeaves
                    ? OpenFloatingAtCascade(s, id, kind, title, accent, refId)
                    : Open(s, id, kind, title, accent, refId);
            }
        }
        if (next.Find(id) is null) return s;
        if (zone == DockDropZone.None) return next;

        string? resolvedPath = null;
        string? resolvedWindow = null;
        var normRoot = NormalizeTree(next, TreeRoot(next));
        if (!string.IsNullOrEmpty(targetPath))
        {
            var leaf = FindLeafAtPath(normRoot, targetPath!);
            if (leaf is not null && leaf.WindowId != id)
            {
                resolvedPath = targetPath;
                resolvedWindow = leaf.WindowId;
            }
        }
        if (resolvedPath is null && !string.IsNullOrEmpty(targetId) && targetId != id &&
            next.Find(targetId) is { Minimized: false, Floating: false })
        {
            string? path = FindWindowPath(normRoot, RootPath, targetId!);
            if (path is not null)
            {
                resolvedPath = path;
                resolvedWindow = targetId;
            }
        }

        DockState docked;
        if (resolvedPath is not null)
        {
            docked = resolvedWindow is not null
                ? DockTo(next, id, resolvedWindow, zone)
                : DockToPath(next, id, resolvedPath, zone);
        }
        else
        {
            docked = DockToStage(next, id, zone);
        }

        if (docked.Find(id) is not { Minimized: false, Floating: false })
            docked = DockToStage(next, id, zone);
        var normalized = NormalizeTree(docked, TreeRoot(docked));
        if (normalized is not null) docked = ApplyTree(docked, normalized);
        return docked with { ActiveId = id };
    }

    /// <summary>按舞台外围吸附区打开 / 移动窗口；空舞台或首个窗口保持整舞台正常落位。</summary>
    public static DockState OpenOrMoveAtSnap(DockState s, string id, WindowKind kind, string title, string accent, string refId, SnapZone zone)
    {
        if (string.IsNullOrEmpty(id) || zone == SnapZone.None) return s;
        DockState next = s;
        if (s.Find(id) is null)
        {
            bool hasStageLeaves = TreeLeaves(s).Any(l => l.WindowId is { } wid && s.Find(wid) is not null);
            next = hasStageLeaves
                ? OpenFloatingAtCascade(s, id, kind, title, accent, refId)
                : Open(s, id, kind, title, accent, refId);
        }
        if (next.Find(id) is null) return s;
        bool hasVisibleDockedOthers = TreeLeaves(next)
            .Any(l => l.WindowId is { } wid && wid != id && next.Find(wid) is { Minimized: false });
        if (!hasVisibleDockedOthers)
        {
            var placed = DockToStage(next, id, DockDropZone.Center);
            return placed with { ActiveId = id };
        }
        var snapped = Snap(next, id, zone);
        return snapped.Find(id) is null ? next : snapped with { ActiveId = id };
    }

    /// <summary>打开（未打开时）并强制为浮窗；已打开窗口恢复或浮出，不新增重复窗口。</summary>
    public static DockState OpenOrFloat(DockState s, string id, WindowKind kind, string title, string accent, string refId)
    {
        if (string.IsNullOrEmpty(id)) return s;
        bool existed = s.Find(id) is not null;
        DockState next = existed ? s : Open(s, id, kind, title, accent, refId);
        var w = next.Find(id);
        if (w is null) return s;
        if (w.Minimized)
        {
            next = Focus(next, id);
            w = next.Find(id);
            if (w is null) return next;
        }
        if (w.Floating) return next;
        return Float(next, id);
    }

    /// <summary>调整分割树指定分割节点的比例（夹紧到可读范围）。</summary>
    public static DockState SetTreeRatio(DockState s, string path, double ratio)
    {
        if (string.IsNullOrEmpty(path)) return s;
        var root = NormalizeTree(s, TreeRoot(s));
        if (root is null) return s;
        bool changed = false;
        double clamped = ClampTreeRatio(ratio);
        var next = UpdateNodeAt(root, RootPath, path, node =>
        {
            if (node.IsLeaf) return node;
            changed = true;
            return node with { Ratio = clamped };
        });
        if (!changed || next is null) return s;
        DockState synced;
        if (UsesLegacyLayout(s) && path == RootPath)
        {
            // 旧模板顶层分割同时写回 ColSplit / RowSplit，保持旧接口与几何一致。
            synced = next.Axis == DockSplitAxis.Columns
                ? s with { Root = next, ColSplit = clamped }
                : s with { Root = next, RowSplit = clamped };
            synced = ApplyTree(synced, next);
        }
        else
        {
            synced = ApplyTree(s, next);
        }
        return synced;
    }

    internal static DockState NormalizeWithTree(DockState s) => ApplyTree(s, TreeRoot(s));

    /// <summary>确保没有未出现在分割树中的“停靠”窗口：这类窗口回落为浮窗而不是消失。</summary>
    static DockState FloatUnplacedWindows(DockState s)
    {
        if (s.Root is null) return s;
        var treeIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var leaf in TreeLeaves(s))
            if (leaf.WindowId is { } id) treeIds.Add(id);
        if (s.Windows.All(w => w.Floating || treeIds.Contains(w.Id))) return s;
        long z = NextZ(s) + 1;
        var windows = s.Windows.Select(w =>
        {
            if (w.Floating || treeIds.Contains(w.Id)) return w;
            var r = ClampFloatingRect(new RectF(w.X, w.Y, w.W, w.H));
            return w with { Floating = true, Slot = -1, X = r.X, Y = r.Y, W = r.W, H = r.H, Z = z++ };
        }).ToArray();
        return s with { Windows = windows };
    }

    /// <summary>整理根节点：移除结构空引用并折叠空子树。</summary>
    public static DockState TidyTree(DockState s)
    {
        var root = TreeRoot(s);
        var tidy = TidyNode(root);
        if (tidy is null && root is null) return s;
        return ApplyTree(s, tidy ?? DockNode.Leaf(null));
    }

    static DockNode? TidyNode(DockNode? node)
    {
        if (node is null) return null;
        if (node.IsLeaf) return node;
        var first = TidyNode(node.First);
        var second = TidyNode(node.Second);
        if (first is null) return second;
        if (second is null) return first;
        return node with { Ratio = ClampTreeRatio(node.Ratio), First = first, Second = second };
    }
}
