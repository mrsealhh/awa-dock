using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AwaDock.Core;

/// <summary>工作台里可打开的窗口类别。</summary>
public enum WindowKind
{
    Chat,
    Git,
    Changes,
    Agents,
    Usage,
    Terminal,
    // v2.8 dock polish: append new tool windows after existing values to keep numeric JSON compatible.
    Files,
    Extensions,
    Tools,
}

/// <summary>主工作区（舞台）的平铺模板。</summary>
public enum StageLayout
{
    Single,
    Columns2,
    Rows2,
    Columns3,
    LeftStackRight,
    LeftRightStack,
    Quad,
}

/// <summary>拖动浮窗到工作台边缘 / 角落时的吸附区域。</summary>
public enum SnapZone
{
    None,
    Left,
    Right,
    Top,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
}

/// <summary>以舞台宽高归一化的矩形（0..1）。</summary>
public readonly record struct RectF(double X, double Y, double W, double H)
{
    public double Right => X + W;
    public double Bottom => Y + H;

    public bool Contains(double x, double y) => x >= X && x <= X + W && y >= Y && y <= Y + H;

    public RectF Inset(double dx, double dy) =>
        new(X + dx, Y + dy, Math.Max(0.01, W - dx * 2), Math.Max(0.01, H - dy * 2));
}

/// <summary>工作台里的一个窗口：对话窗口（绑定一场会话）或工具窗口。</summary>
public sealed record DockWindow(
    string Id,
    WindowKind Kind,
    string Title,
    string Accent,
    string RefId,
    bool Floating,
    double X,
    double Y,
    double W,
    double H,
    bool Minimized,
    int Slot,
    long Z)
{
    public bool Docked => !Floating && Slot >= 0;
}

/// <summary>
/// 工作台布局状态（不可变快照）。所有操作都是纯函数：返回新状态，方便 State 通知、撤销与测试。
/// 语义对齐 OMP Studio 的窗口化工作台：主区模板 + 应用内浮窗 + 拖动到边缘/角落吸附 + 标签胶囊最小化。
/// </summary>
public sealed record DockState
{
    public StageLayout Layout { get; init; } = StageLayout.Single;
    public double ColSplit { get; init; } = 0.5;
    public double RowSplit { get; init; } = 0.5;
    public string?[] Slots { get; init; } = [null];
    public DockWindow[] Windows { get; init; } = [];
    public string? ActiveId { get; init; }
    public int Cascade { get; init; }
    /// <summary>分割树根节点；旧数据为 null 时由 Layout/Slots 自动迁移。</summary>
    public DockNode? Root { get; init; }

    public static DockState Empty => new();

    public DockWindow? Find(string? id) =>
        id is null ? null : Windows.FirstOrDefault(w => w.Id == id);

    public DockWindow? Active => Find(ActiveId);

    /// <summary>当前舞台格里的窗口（按格顺序，跳过空位）。</summary>
    public IEnumerable<DockWindow> DockedWindows()
    {
        if (Root is not null)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var leaf in DockEngine.TreeLeaves(this))
            {
                if (leaf.WindowId is { } id && seen.Add(id) && Find(id) is { Minimized: false } w)
                    yield return w;
            }
            yield break;
        }
        for (int i = 0; i < Slots.Length; i++)
        {
            if (Slots[i] is { } id && Find(id) is { } w && !w.Minimized) yield return w;
        }
    }

    /// <summary>浮在上层、未被最小化且不在舞台格中的窗口，按 Z 升序。</summary>
    public IEnumerable<DockWindow> FloatingWindows() =>
        Windows.Where(w => w.Floating && !w.Minimized).OrderBy(w => w.Z);

    public IEnumerable<DockWindow> VisibleWindows() =>
        Windows.Where(w => !w.Minimized).OrderBy(w => w.Z);
}

/// <summary>
/// 停靠布局引擎：模板几何、浮窗拖动、边缘吸附、分屏比例、最小化 / 最大化与窗口增删。
/// 纯 C# 实现，不依赖任何 UI 层。
/// </summary>
public static partial class DockEngine
{
    public const double MinSplit = 0.22;
    public const double MaxSplit = 0.78;
    public const double MinFloatW = 0.26;
    public const double MinFloatH = 0.24;

    /// <summary>六种布局模板 + 单窗口。</summary>
    public static readonly StageLayout[] Templates =
    [
        StageLayout.Single,
        StageLayout.Columns2,
        StageLayout.Quad,
        StageLayout.Columns3,
        StageLayout.LeftStackRight,
        StageLayout.LeftRightStack,
        StageLayout.Rows2,
    ];

    public static int SlotCount(StageLayout layout) => layout switch
    {
        StageLayout.Single => 1,
        StageLayout.Columns2 => 2,
        StageLayout.Rows2 => 2,
        StageLayout.Columns3 => 3,
        StageLayout.LeftStackRight => 3,
        StageLayout.LeftRightStack => 3,
        StageLayout.Quad => 4,
        _ => 1,
    };

    public static string LayoutLabel(StageLayout layout) => layout switch
    {
        StageLayout.Single => "单窗",
        StageLayout.Columns2 => "左右分屏",
        StageLayout.Rows2 => "上下分屏",
        StageLayout.Columns3 => "三列",
        StageLayout.LeftStackRight => "左一右二",
        StageLayout.LeftRightStack => "左二右一",
        StageLayout.Quad => "四宫格",
        _ => "布局",
    };

    /// <summary>计算模板各格的归一化矩形。Columns3 固定三等分；其余由 colSplit / rowSplit 控制。</summary>
    public static RectF[] Slots(StageLayout layout, double colSplit, double rowSplit)
    {
        double c = ClampSplit(colSplit);
        double r = ClampSplit(rowSplit);
        return layout switch
        {
            StageLayout.Single => [new RectF(0, 0, 1, 1)],
            StageLayout.Columns2 => [new RectF(0, 0, c, 1), new RectF(c, 0, 1 - c, 1)],
            StageLayout.Rows2 => [new RectF(0, 0, 1, r), new RectF(0, r, 1, 1 - r)],
            StageLayout.Columns3 =>
            [
                new RectF(0, 0, 1d / 3, 1),
                new RectF(1d / 3, 0, 1d / 3, 1),
                new RectF(2d / 3, 0, 1d / 3, 1),
            ],
            StageLayout.LeftStackRight =>
            [
                new RectF(0, 0, c, 1),
                new RectF(c, 0, 1 - c, r),
                new RectF(c, r, 1 - c, 1 - r),
            ],
            StageLayout.LeftRightStack =>
            [
                new RectF(0, 0, c, r),
                new RectF(0, r, c, 1 - r),
                new RectF(c, 0, 1 - c, 1),
            ],
            StageLayout.Quad =>
            [
                new RectF(0, 0, c, r),
                new RectF(c, 0, 1 - c, r),
                new RectF(0, r, c, 1 - r),
                new RectF(c, r, 1 - c, 1 - r),
            ],
            _ => [new RectF(0, 0, 1, 1)],
        };
    }

    public static RectF[] Slots(DockState state) => Slots(state.Layout, state.ColSplit, state.RowSplit);

    /// <summary>模板是否支持第一列可拖动调整（Columns2 / LeftStackRight / LeftRightStack / Quad）。</summary>
    public static bool HasColumnSplitter(StageLayout layout) =>
        layout is StageLayout.Columns2 or StageLayout.LeftStackRight or StageLayout.LeftRightStack or StageLayout.Quad;

    /// <summary>模板是否支持行比例可拖动调整（Rows2 / LeftStackRight / LeftRightStack / Quad）。</summary>
    public static bool HasRowSplitter(StageLayout layout) =>
        layout is StageLayout.Rows2 or StageLayout.LeftStackRight or StageLayout.LeftRightStack or StageLayout.Quad;

    public static double ClampSplit(double v) => Math.Clamp(v, MinSplit, MaxSplit);

    /// <summary>吸附区域在舞台中对应的预览矩形（四角为四宫格对应象限）。</summary>
    public static RectF ZoneRect(SnapZone zone, double colSplit = 0.5, double rowSplit = 0.5)
    {
        double c = ClampSplit(colSplit), r = ClampSplit(rowSplit);
        return zone switch
        {
            SnapZone.Left => new RectF(0, 0, c, 1),
            SnapZone.Right => new RectF(c, 0, 1 - c, 1),
            SnapZone.Top => new RectF(0, 0, 1, 1),
            SnapZone.TopLeft => new RectF(0, 0, c, r),
            SnapZone.TopRight => new RectF(c, 0, 1 - c, r),
            SnapZone.BottomLeft => new RectF(0, r, c, 1 - r),
            SnapZone.BottomRight => new RectF(c, r, 1 - c, 1 - r),
            _ => default,
        };
    }

    /// <summary>
    /// 指针相对舞台像素坐标 → 吸附区域。角落 72px 优先，其次左右 24px 与顶部 20px。
    /// 和 OMP Studio 一致：左/右半屏、顶部最大化、四角四分之一。
    /// </summary>
    public static SnapZone DetectZone(double pointerX, double pointerY, double stageX, double stageY, double stageW, double stageH)
    {
        if (stageW <= 1 || stageH <= 1) return SnapZone.None;
        double px = pointerX - stageX;
        double py = pointerY - stageY;
        const double corner = 72, edge = 24, topBand = 20;
        bool left = px <= edge, right = px >= stageW - edge, top = py <= topBand;
        bool inLeftCorner = px <= corner, inRightCorner = px >= stageW - corner;
        bool inTopCorner = py <= corner, inBottomCorner = py >= stageH - corner;

        if (inTopCorner && inLeftCorner) return SnapZone.TopLeft;
        if (inTopCorner && inRightCorner) return SnapZone.TopRight;
        if (inBottomCorner && inLeftCorner) return SnapZone.BottomLeft;
        if (inBottomCorner && inRightCorner) return SnapZone.BottomRight;
        if (left) return SnapZone.Left;
        if (right) return SnapZone.Right;
        if (top) return SnapZone.Top;
        return SnapZone.None;
    }

    public static string ZoneLabel(SnapZone zone) => zone switch
    {
        SnapZone.Left => "吸附左半屏",
        SnapZone.Right => "吸附右半屏",
        SnapZone.Top => "最大化到主区",
        SnapZone.TopLeft => "吸附左上四分格",
        SnapZone.TopRight => "吸附右上四分格",
        SnapZone.BottomLeft => "吸附左下四分格",
        SnapZone.BottomRight => "吸附右下四分格",
        _ => string.Empty,
    };

    static RectF TileRectOf(DockState s, DockWindow w)
    {
        if (s.Root is not null || w.Docked)
        {
            foreach (var leaf in TreeLeaves(s))
                if (leaf.WindowId == w.Id) return leaf.Rect;
        }
        var rects = Slots(s);
        return w.Docked && w.Slot >= 0 && w.Slot < rects.Length ? rects[w.Slot] : new RectF(w.X, w.Y, w.W, w.H);
    }

    static DockWindow MoveFloatingTo(DockWindow w, RectF r, long z) =>
        w with { Floating = true, Slot = -1, Minimized = false, X = r.X, Y = r.Y, W = r.W, H = r.H, Z = z };

    static RectF CascadeRect(int n)
    {
        double step = (n % 5) * 0.035;
        return new RectF(0.07 + step, 0.06 + step, 0.56, 0.78);
    }

    static long NextZ(DockState s) => s.Windows.Length == 0 ? 1 : s.Windows.Max(w => w.Z) + 1;

    static DockState WithWindows(DockState s, IEnumerable<DockWindow> windows, string? active = null, int? cascade = null)
    {
        var list = windows.ToArray();
        return s with
        {
            Windows = list,
            ActiveId = active ?? s.ActiveId,
            Cascade = cascade ?? s.Cascade,
        };
    }

    /// <summary>
    /// 打开窗口：已存在则聚焦；首个对话直接落在主区；其余以浮窗叠放（与 OMP Studio 的“主区有对话时新对话浮出”一致）。
    /// </summary>
    public static DockState Open(DockState s, string id, WindowKind kind, string title, string accent, string refId = "")
    {
        if (s.Find(id) is { } existing) return Focus(s, id);

        long z = NextZ(s);
        bool stageEmpty = !s.Slots.Any(x => x is not null);
        bool anyVisible = s.Windows.Any(w => !w.Minimized);
        if (stageEmpty && !anyVisible && kind == WindowKind.Chat && s.Layout == StageLayout.Single)
        {
            var w = new DockWindow(id, kind, title, accent, refId, false, 0, 0, 1, 1, false, 0, z);
            var slots = s.Slots.Length == 1 ? s.Slots : new string?[1];
            var copy = (string?[])slots.Clone();
            copy[0] = id;
            var windows = s.Windows.Append(w).ToArray();
            return s with { Windows = windows, Slots = copy, ActiveId = id, Root = DockNode.Leaf(id) };
        }

        RectF rect = CascadeRect(s.Cascade);
        var added = new DockWindow(id, kind, title, accent, refId, true, rect.X, rect.Y, rect.W, rect.H, false, -1, z);
        return s with
        {
            Windows = s.Windows.Append(added).ToArray(),
            ActiveId = id,
            Cascade = s.Cascade + 1,
        };
    }

    /// <summary>打开（或聚焦）工具浮窗。</summary>
    public static DockState OpenTool(DockState s, WindowKind kind, string title, string accent) =>
        Open(s, ToolId(kind), kind, title, accent, "");

    public static string ToolId(WindowKind kind) => "tool:" + kind.ToString().ToLowerInvariant();

    public static DockState Focus(DockState s, string id)
    {
        var w = s.Find(id);
        if (w is null) return s;
        if (s.ActiveId == id && !w.Minimized) return s;
        long z = NextZ(s);
        var windows = s.Windows.Select(x => x.Id == id ? x with { Minimized = false, Z = z } : x).ToArray();
        if (w.Minimized && w.Floating && !w.Docked)
        {
            // 最小化浮窗恢复：放到层叠位置
            var rect = CascadeRect(s.Cascade);
            windows = windows.Select(x => x.Id == id ? x with { X = rect.X, Y = rect.Y, W = rect.W, H = rect.H } : x).ToArray();
            return s with { Windows = windows, ActiveId = id, Cascade = s.Cascade + 1 };
        }
        if (w.Minimized && w.Slot >= 0 && w.Slot < s.Slots.Length && s.Slots[w.Slot] is null)
        {
            // 最小化舞台窗口恢复：原格仍空时回到原格
            var slots = (string?[])s.Slots.Clone();
            slots[w.Slot] = id;
            return s with { Windows = windows, Slots = slots, ActiveId = id };
        }
        return s with { Windows = windows, ActiveId = id };
    }

    /// <summary>最近使用的可见窗口（用于关闭 / 最小化后的焦点回落）。</summary>
    public static string? NextFocus(DockState s, string? excluding = null)
    {
        var candidate = s.Windows
            .Where(w => !w.Minimized && w.Id != excluding)
            .OrderByDescending(w => w.Z)
            .FirstOrDefault();
        return candidate?.Id;
    }

    public static DockState Close(DockState s, string id)
    {
        var w = s.Find(id);
        if (w is null) return s;
        var slots = (string?[])s.Slots.Clone();
        for (int i = 0; i < slots.Length; i++)
            if (slots[i] == id) slots[i] = null;
        var windows = s.Windows.Where(x => x.Id != id).ToArray();
        var next = NextFocus(s with { Windows = windows }, id);
        var root = NormalizeTree(s, TreeRoot(s));
        root = RemoveWindowNode(root, id);
        return s with { Windows = windows, Slots = slots, ActiveId = next, Root = root };
    }

    /// <summary>最小化 / 恢复。最小化把舞台格腾空；恢复回到原格（若仍空）或成为浮窗。</summary>
    public static DockState ToggleMinimize(DockState s, string id)
    {
        var w = s.Find(id);
        if (w is null) return s;
        if (!w.Minimized)
        {
            var slots = (string?[])s.Slots.Clone();
            for (int i = 0; i < slots.Length; i++)
                if (slots[i] == id) slots[i] = null;
            var windows = s.Windows.Select(x => x.Id == id ? x with { Minimized = true } : x).ToArray();
            var next = windows.Where(x => !x.Minimized).OrderByDescending(x => x.Z).FirstOrDefault()?.Id;
            return s with { Windows = windows, Slots = slots, ActiveId = next };
        }
        else
        {
            return Focus(s, id);
        }
    }

    public static bool IsMaximized(DockState s, string id)
    {
        if (s.Root is { IsLeaf: true } root)
            return root.WindowId == id && s.Find(id) is { Floating: false } w && !w.Minimized;
        if (s.Root is not null) return false;
        return s.Layout == StageLayout.Single && s.Slots.Length > 0 && s.Slots[0] == id;
    }

    /// <summary>最大化到主区（等价于吸附到顶部）；在单窗主区已经最大化时不做任何事。</summary>
    public static DockState ToggleMaximize(DockState s, string id)
    {
        if (s.Find(id) is null) return s;
        if (IsMaximized(s, id)) return s;
        return Snap(s, id, SnapZone.Top);
    }

    /// <summary>把窗口拖离舞台成为浮窗（保留给定矩形；不给则沿用原格位置）。</summary>
    public static DockState Float(DockState s, string id, RectF? rect = null)
    {
        var w = s.Find(id);
        if (w is null) return s;
        RectF target = rect ?? (w.Docked ? TileRectOf(s, w) : new RectF(w.X, w.Y, w.W, w.H));
        target = ClampFloatingRect(target);
        var slots = (string?[])s.Slots.Clone();
        for (int i = 0; i < slots.Length; i++)
            if (slots[i] == id) slots[i] = null;
        long z = NextZ(s);
        var windows = s.Windows.Select(x => x.Id == id ? MoveFloatingTo(x, target, z) : x).ToArray();
        var root = NormalizeTree(s, TreeRoot(s));
        root = RemoveWindowNode(root, id);
        return s with { Windows = windows, Slots = slots, ActiveId = id, Root = root };
    }

    public static RectF ClampFloatingRect(RectF r)
    {
        double w = Math.Clamp(r.W, MinFloatW, 1);
        double h = Math.Clamp(r.H, MinFloatH, 1);
        double x = Math.Clamp(r.X, 0, Math.Max(0, 1 - w));
        double y = Math.Clamp(r.Y, 0, Math.Max(0, 1 - h));
        return new RectF(Round4(x), Round4(y), Round4(w), Round4(h));
    }

    static double Round4(double v) => Math.Round(v, 4);

    /// <summary>拖动浮窗（X/Y 为新的左上角归一化坐标）。</summary>
    public static DockState MoveFloating(DockState s, string id, double x, double y)
    {
        var w = s.Find(id);
        if (w is null || !w.Floating) return s;
        var r = ClampFloatingRect(new RectF(x, y, w.W, w.H));
        var windows = s.Windows.Select(v => v.Id == id ? v with { X = r.X, Y = r.Y } : v).ToArray();
        return s with { Windows = windows, ActiveId = id };
    }

    /// <summary>拖动浮窗右下角调整大小。</summary>
    public static DockState ResizeFloating(DockState s, string id, double w, double h)
    {
        var win = s.Find(id);
        if (win is null || !win.Floating) return s;
        var r = ClampFloatingRect(new RectF(win.X, win.Y, w, h));
        var windows = s.Windows.Select(v => v.Id == id ? v with { W = r.W, H = r.H, X = r.X, Y = r.Y } : v).ToArray();
        return s with { Windows = windows };
    }

    /// <summary>
    /// 把窗口吸附到指定区域：重排舞台模板、保留原有舞台窗口（能放下的继续占格，放不下的回落为浮窗）。
    /// </summary>
    public static DockState Snap(DockState s, string id, SnapZone zone)
    {
        var win = s.Find(id);
        if (win is null || zone == SnapZone.None) return s;

        // 其他仍在舞台里的窗口（按分割树 / 模板顺序），以及它们是否处于浮窗。
        var others = new List<DockWindow>();
        foreach (var ow in s.DockedWindows())
        {
            if (ow.Id != id && !ow.Minimized) others.Add(ow);
        }

        StageLayout layout;
        int targetSlot;
        (StageLayout, int) plan = zone switch
        {
            SnapZone.Left => (StageLayout.Columns2, 0),
            SnapZone.Right => (StageLayout.Columns2, 1),
            SnapZone.Top => (StageLayout.Single, 0),
            SnapZone.TopLeft => (StageLayout.Quad, 0),
            SnapZone.TopRight => (StageLayout.Quad, 1),
            SnapZone.BottomLeft => (StageLayout.Quad, 2),
            SnapZone.BottomRight => (StageLayout.Quad, 3),
            _ => (s.Layout, -1),
        };
        layout = plan.Item1;
        targetSlot = plan.Item2;

        int count = SlotCount(layout);
        var newSlots = new string?[count];
        newSlots[targetSlot] = id;
        double col = 0.5, row = 0.5;
        var rects = Slots(layout, col, row);

        // 现有舞台成员依次落进其余空位；放不下就保持 / 回落为浮窗。
        long z = NextZ(s) + 1;
        var placed = new HashSet<string> { id };
        var converted = new Dictionary<string, DockWindow>();
        foreach (var ow in others)
        {
            int free = -1;
            if (layout != StageLayout.Single)
            {
                for (int i = 0; i < newSlots.Length; i++)
                {
                    if (newSlots[i] is null) { free = i; break; }
                }
            }
            if (free >= 0) newSlots[free] = ow.Id;
            else
            {
                // 放不下：占得住的记忆位置（浮窗保持原矩形，舞台格用原格矩形）
                RectF r = ow.Floating ? new RectF(ow.X, ow.Y, ow.W, ow.H) : TileRectOf(s, ow);
                converted[ow.Id] = MoveFloatingTo(ow, ClampFloatingRect(r), z++);
            }
        }

        var windows = new List<DockWindow>();
        foreach (var w in s.Windows)
        {
            if (w.Id == id)
            {
                RectF tr = rects[targetSlot];
                windows.Add(w with { Floating = false, Slot = targetSlot, Minimized = false, X = tr.X, Y = tr.Y, W = tr.W, H = tr.H, Z = NextZ(s) });
            }
            else if (converted.TryGetValue(w.Id, out var fw)) windows.Add(fw);
            else if (newSlots.Contains(w.Id))
            {
                int slot = Array.IndexOf(newSlots, w.Id);
                RectF tr = rects[slot];
                windows.Add(w with { Floating = false, Slot = slot, X = tr.X, Y = tr.Y, W = tr.W, H = tr.H });
            }
            else windows.Add(w);
        }

        var result = s with
        {
            Layout = layout,
            ColSplit = col,
            RowSplit = row,
            Slots = newSlots,
            Windows = windows.ToArray(),
            ActiveId = id,
        };
        result = result with { Root = BuildLegacyTree(result) };
        return FloatUnplacedWindows(result);
    }

    /// <summary>
    /// 套用布局模板：按「当前舞台顺序 + 浮窗最近使用顺序」把可见窗口填进模板格，多余的回落为浮窗。
    /// </summary>
    public static DockState ApplyLayout(DockState s, StageLayout layout)
    {
        var rects = Slots(layout, 0.5, 0.5);
        var order = new List<DockWindow>();
        order.AddRange(s.DockedWindows());
        order.AddRange(s.FloatingWindows().Where(w => !order.Any(o => o.Id == w.Id)));
        // 不可见（最小化）窗口保持原状。
        var slots = new string?[SlotCount(layout)];
        var assign = new Dictionary<string, int>();
        var spilled = new HashSet<string>();
        long z = NextZ(s) + 1;
        for (int i = 0; i < order.Count; i++)
        {
            if (i < slots.Length)
            {
                slots[i] = order[i].Id;
                assign[order[i].Id] = i;
            }
            else spilled.Add(order[i].Id);
        }

        var windows = s.Windows.Select(w =>
        {
            if (assign.TryGetValue(w.Id, out int slot))
            {
                RectF r = rects[slot];
                return w with { Floating = false, Slot = slot, X = r.X, Y = r.Y, W = r.W, H = r.H };
            }
            if (spilled.Contains(w.Id))
            {
                RectF r = w.Floating ? new RectF(w.X, w.Y, w.W, w.H) : CascadeRect(s.Cascade + (int)w.Z);
                return MoveFloatingTo(w, ClampFloatingRect(r), z + w.Z % 7);
            }
            return w;
        }).ToArray();

        var result = s with
        {
            Layout = layout,
            ColSplit = 0.5,
            RowSplit = 0.5,
            Slots = slots,
            Windows = windows,
            Cascade = s.Cascade + 1,
        };
        result = result with { Root = BuildLegacyTree(result) };
        return FloatUnplacedWindows(result);
    }

    /// <summary>调整分屏比例（col 或 row），自动夹紧到可读范围。</summary>
    public static DockState SetSplit(DockState s, double? colSplit = null, double? rowSplit = null)
    {
        var next = s with
        {
            ColSplit = colSplit is { } c ? ClampSplit(c) : s.ColSplit,
            RowSplit = rowSplit is { } r ? ClampSplit(r) : s.RowSplit,
        };
        if (UsesLegacyLayout(s) || s.Root is null)
            next = next with { Root = BuildLegacyTree(next) };
        return next;
    }

    /// <summary>整组整理：所有可见窗口依次填入最合适的模板（1 单窗 / 2 左右 / 3 三列 / 4 四宫格）。</summary>
    public static DockState ArrangeAll(DockState s)
    {
        int visible = s.Windows.Count(w => !w.Minimized);
        StageLayout layout = visible switch
        {
            <= 1 => StageLayout.Single,
            2 => StageLayout.Columns2,
            3 => StageLayout.Columns3,
            _ => StageLayout.Quad,
        };
        return ApplyLayout(s, layout);
    }

    public static DockState SetTitle(DockState s, string id, string title)
    {
        if (s.Find(id) is null) return s;
        return s with { Windows = s.Windows.Select(w => w.Id == id ? w with { Title = title } : w).ToArray() };
    }

    /// <summary>移除已不存在（会话被删除等）的窗口。</summary>
    public static DockState Prune(DockState s, Func<DockWindow, bool> keep)
    {
        DockState next = s;
        foreach (var w in s.Windows.Where(w => !keep(w)).ToArray())
            next = Close(next, w.Id);
        return next;
    }

    /// <summary>默认的演示布局：两列对话 + 右侧 Git 面板（用于首屏与截图）。</summary>
    public static DockState CreateDemoLayout(string chatAId, string chatBId, string accentA = "blue", string accentB = "violet")
    {
        var s = DockState.Empty;
        string winA = "chat:" + chatAId;
        string winB = "chat:" + chatBId;
        s = Open(s, winA, WindowKind.Chat, "修复登录页 Token 过期闪退", accentA, chatAId);
        s = Open(s, winB, WindowKind.Chat, "为工作台接入 OpenCode 后端", accentB, chatBId);
        // 第二场对话默认浮出；这里把它吸附到右半边，形成左右并排，并把焦点放回第一场会话。
        s = Snap(s, winB, SnapZone.Right);
        return Focus(s, winA);
    }
}

/// <summary>工作台布局的 JSON 持久化（AOT 安全，源生成）。</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = false)]
[JsonSerializable(typeof(DockState))]
public sealed partial class DockJsonContext : JsonSerializerContext
{
}

public static class DockJson
{
    public static string Serialize(DockState state) => JsonSerializer.Serialize(state, DockJsonContext.Default.DockState);

    public static DockState? Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var s = JsonSerializer.Deserialize(json, DockJsonContext.Default.DockState);
            if (s is null) return null;
            return Normalize(s);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>修复旧 / 损坏数据：槽位长度、越界槽位、分割树迁移与浮动窗口矩形夹紧。</summary>
    public static DockState Normalize(DockState s)
    {
        double col = DockEngine.ClampSplit(s.ColSplit);
        double row = DockEngine.ClampSplit(s.RowSplit);
        if (s.Root is not null)
        {
            var synced = DockEngine.NormalizeWithTree(s with { ColSplit = col, RowSplit = row });
            var fixedWindows = synced.Windows.Select(w =>
            {
                if (!w.Floating) return w;
                var r = DockEngine.ClampFloatingRect(new RectF(w.X, w.Y, w.W, w.H));
                return w with { X = r.X, Y = r.Y, W = r.W, H = r.H, Slot = -1 };
            }).ToArray();
            string? activeTree = s.ActiveId is not null && fixedWindows.Any(w => w.Id == s.ActiveId)
                ? s.ActiveId
                : fixedWindows.Where(w => !w.Minimized).OrderByDescending(w => w.Z).FirstOrDefault()?.Id;
            return synced with { Windows = fixedWindows, ActiveId = activeTree, ColSplit = col, RowSplit = row };
        }
        int count = DockEngine.SlotCount(s.Layout);
        var slots = new string?[count];
        var seen = new HashSet<string>();
        for (int i = 0; i < count; i++)
        {
            string? id = i < s.Slots.Length ? s.Slots[i] : null;
            if (id is not null && s.Find(id) is { } w && !w.Floating && !w.Minimized && seen.Add(id))
            {
                slots[i] = id;
            }
        }
        var windows = s.Windows.Select(w =>
        {
            if (w.Floating)
            {
                var r = DockEngine.ClampFloatingRect(new RectF(w.X, w.Y, w.W, w.H));
                return w with { X = r.X, Y = r.Y, W = r.W, H = r.H, Slot = -1 };
            }
            int slot = Array.IndexOf(slots, w.Id);
            if (slot < 0) return w with { Floating = true, Slot = -1, Minimized = w.Minimized };
            return w with { Slot = slot };
        }).ToArray();
        string? active = s.ActiveId is not null && windows.Any(w => w.Id == s.ActiveId) ? s.ActiveId : windows.Where(w => !w.Minimized).OrderByDescending(w => w.Z).FirstOrDefault()?.Id;
        var migrated = s with
        {
            Slots = slots,
            Windows = windows,
            ColSplit = col,
            RowSplit = row,
            ActiveId = active,
        };
        return migrated with { Root = DockEngine.TreeRoot(migrated) };
    }
}
