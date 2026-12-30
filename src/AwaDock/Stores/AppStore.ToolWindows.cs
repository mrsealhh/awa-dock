using System;
using System.Collections.Generic;
using AwaDock.Core;
using AwaDock.Services;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>
/// v3.1 工具独立 OS 窗口：右侧 dock / 底部终端 / 内部浮窗等所有区域工具均可脱离主窗口，
/// 由 <see cref="ISessionWindowHost"/> 创建单例顶层窗口并共享同一个 AppStore。
/// 工具本身无独立数据对象，detach 只从主界面移除重复展示并记录运行期状态。
/// </summary>
public sealed partial class AppStore
{
    public State<IReadOnlyList<string>> DetachedToolIds { get; } = new(Array.Empty<string>());

    /// <summary>工具标识 → 本地化标题（独立工具窗口标题栏 / Window.Title 复用）。</summary>
    public string ToolWindowTitle(string? tool) => tool switch
    {
        "git" => T("dock.git.title"),
        "changes" => T("dock.changes.title"),
        "files" => T("dock.files.title"),
        "extensions" => T("dock.extensions.title"),
        "tools" => T("dock.tools.title"),
        "agents" => T("dock.agents.title"),
        "usage" => T("dock.usage.title"),
        "terminal" => T("tool.terminal"),
        _ => T("dock.default.title"),
    };

    /// <summary>工具标识 → 图标名（独立工具窗口标题栏 / rail 复用）。</summary>
    public string ToolWindowIcon(string? tool) => tool switch
    {
        "git" => "git-branch",
        "changes" => "file-diff",
        "files" => "folder",
        "extensions" => "layers",
        "tools" => "wrench",
        "agents" => "bot",
        "usage" => "bar-chart",
        "terminal" => "terminal",
        _ => "wrench",
    };

    /// <summary>窗口类型反查工具标识（内部浮窗 / 主窗口 tile 头部独立按钮使用）。</summary>
    public static bool TryGetToolId(WindowKind kind, out string tool)
    {
        switch (kind)
        {
            case WindowKind.Git: tool = "git"; return true;
            case WindowKind.Changes: tool = "changes"; return true;
            case WindowKind.Files: tool = "files"; return true;
            case WindowKind.Agents: tool = "agents"; return true;
            case WindowKind.Extensions: tool = "extensions"; return true;
            case WindowKind.Tools: tool = "tools"; return true;
            case WindowKind.Usage: tool = "usage"; return true;
            case WindowKind.Terminal: tool = "terminal"; return true;
            default: tool = string.Empty; return false;
        }
    }

    public bool IsToolDetached(string? tool)
    {
        if (string.IsNullOrEmpty(tool)) return false;
        var ids = DetachedToolIds.Value;
        for (int i = 0; i < ids.Count; i++)
        {
            if (string.Equals(ids[i], tool, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    void AddDetachedToolId(string tool)
    {
        if (IsToolDetached(tool)) return;
        var ids = DetachedToolIds.Value;
        var next = new string[ids.Count + 1];
        for (int i = 0; i < ids.Count; i++) next[i] = ids[i];
        next[ids.Count] = tool;
        DetachedToolIds.Value = next;
    }

    void RemoveDetachedToolId(string tool)
    {
        if (!IsToolDetached(tool)) return;
        var ids = DetachedToolIds.Value;
        if (ids.Count == 1)
        {
            DetachedToolIds.Value = Array.Empty<string>();
            return;
        }
        var next = new List<string>(ids.Count - 1);
        for (int i = 0; i < ids.Count; i++)
        {
            if (!string.Equals(ids[i], tool, StringComparison.Ordinal)) next.Add(ids[i]);
        }
        DetachedToolIds.Value = next.ToArray();
    }

    /// <summary>把工具从主界面弹出为独立 OS 窗口；宿主不支持多窗口时降级为内部浮窗。</summary>
    public bool DetachTool(string tool)
    {
        if (!TryGetToolWindow(tool, out var kind, out _, out _)) return false;

        if (IsToolDetached(tool))
        {
            bool activated = false;
            try { activated = _sessionWindowHost.ActivateTool(tool); } catch { }
            if (!activated && _sessionWindowHost.IsSupported)
            {
                try { activated = _sessionWindowHost.ShowTool(this, tool); } catch { }
            }
            SavePrefs();
            return true;
        }

        if (_sessionWindowHost is null || !_sessionWindowHost.IsSupported)
        {
            // 无真实多窗口能力（浏览器 / 无头 / 非桌面）：降级为内部浮窗，工具不丢失。
            PopOutTool(tool);
            return Dock.Value.Find(DockEngine.ToolId(kind)) is not null;
        }

        bool prevRightOpen = RightOpen.Value;
        string prevRightTool = RightTool.Value;
        bool prevBottomOpen = BottomOpen.Value;

        // 若已有内部展示副本（PopOutTool 打开的工具浮窗），先关闭，避免主窗口重复。
        string windowId = DockEngine.ToolId(kind);
        if (Dock.Value.Find(windowId) is not null)
        {
            var next = DockEngine.Close(Dock.Value, windowId);
            AfterDockChanged(next, true, false);
        }

        if (tool == "terminal")
        {
            if (BottomOpen.Value) BottomOpen.Value = false;
        }
        else if (RightOpen.Value && string.Equals(RightTool.Value, tool, StringComparison.Ordinal))
        {
            RightOpen.Value = false;
        }

        AddDetachedToolId(tool);

        bool shown = false;
        try { shown = _sessionWindowHost.ShowTool(this, tool); } catch { shown = false; }
        if (!shown)
        {
            // 独立窗口创建失败：回滚 detached 状态并回主窗口打开，避免工具消失。
            RemoveDetachedToolId(tool);
            if (tool == "terminal")
            {
                BottomOpen.Value = true;
            }
            else
            {
                RightOpen.Value = true;
                RightTool.Value = tool;
            }
            SavePrefs();
            return false;
        }

        SavePrefs();
        return true;
    }

    /// <summary>重新停靠回主窗口：关闭独立窗口并恢复右侧 dock / 底部终端展示。</summary>
    public bool ReattachTool(string tool)
    {
        if (!TryGetToolWindow(tool, out var kind, out _, out _)) return false;

        if (IsToolDetached(tool))
        {
            RemoveDetachedToolId(tool);
            try { _sessionWindowHost.CloseTool(tool); } catch { }
        }

        // 清理可能残留的内部工具浮窗，保证重新停靠后不出现重复。
        string windowId = DockEngine.ToolId(kind);
        if (Dock.Value.Find(windowId) is not null)
        {
            var next = DockEngine.Close(Dock.Value, windowId);
            AfterDockChanged(next, true, false);
        }

        if (tool == "terminal")
        {
            BottomOpen.Value = true;
        }
        else
        {
            RightOpen.Value = true;
            RightTool.Value = tool;
            if (tool == "files") _ = EnsureWorkspaceFilesLoadedAsync();
            else if (tool == "extensions") _ = EnsureExtensionsLoadedAsync();
            else if (tool == "tools") _ = EnsureToolHubLoadedAsync();
        }

        SavePrefs();
        return true;
    }

    /// <summary>激活已独立的工具窗口（rail / 菜单点击 detached 工具时调用）。</summary>
    public bool ActivateDetachedTool(string tool)
    {
        if (string.IsNullOrEmpty(tool) || !IsToolDetached(tool)) return false;
        bool ok = false;
        try { ok = _sessionWindowHost.ActivateTool(tool); } catch { }
        if (!ok && _sessionWindowHost.IsSupported)
        {
            try { ok = _sessionWindowHost.ShowTool(this, tool); } catch { }
        }
        SavePrefs();
        return ok;
    }

    /// <summary>关闭独立工具窗口（标题栏 X）：窗口消失但工具仍可从 rail / 菜单再次打开。</summary>
    public void CloseDetachedTool(string tool)
    {
        if (string.IsNullOrEmpty(tool)) return;
        bool wasDetached = IsToolDetached(tool);
        if (wasDetached) RemoveDetachedToolId(tool);
        try { _sessionWindowHost.CloseTool(tool); } catch { }
        if (wasDetached) SavePrefs();
    }

    /// <summary>独立工具窗口被系统 / 宿主关闭（例如 Alt+F4）时由宿主回调，只清理 detached 状态。</summary>
    public void DetachedToolWindowClosed(string tool)
    {
        if (string.IsNullOrEmpty(tool)) return;
        if (!IsToolDetached(tool)) return;
        RemoveDetachedToolId(tool);
        SavePrefs();
    }
}
