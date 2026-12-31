using System;

namespace AwaDock.Core;

/// <summary>对话消息窗口切片：显示末尾 Visible 条，隐藏较早的 Hidden 条。</summary>
public readonly record struct ChatWindowSlice(int Total, int Visible, int Hidden, int StartIndex);

/// <summary>v2.8 聊天渲染窗口与长工具文本折叠的纯逻辑规则。</summary>
public static class ChatViewWindow
{
    public const int DefaultVisibleItems = 60;
    public const int LoadOlderStep = 60;
    public const int CollapsedTextThreshold = 1200;
    public const int CollapsedLineThreshold = 16;
    public const int PreviewChars = 800;
    public const int PreviewLines = 12;
    /// <summary>v3.1：工具卡片正文（Diff / 命令 / 输出）默认折叠，仅用户显式展开后显示。</summary>
    public const bool DefaultToolBodyExpanded = false;
    /// <summary>v3.1：思考过程默认折叠，仅显示标题行与摘要。</summary>
    public const bool DefaultThinkingExpanded = false;

    /// <summary>工具卡片正文是否可见：默认折叠，用户显式展开后可见。</summary>
    public static bool IsToolBodyVisible(bool userExpanded) => DefaultToolBodyExpanded || userExpanded;

    /// <summary>思考过程正文是否可见：默认折叠，用户显式展开后可见。</summary>
    public static bool IsThinkingVisible(bool userExpanded) => DefaultThinkingExpanded || userExpanded;

    public static ChatWindowSlice Slice(int total, int visibleLimit)
    {
        int totalSafe = Math.Max(0, total);
        int limit = visibleLimit <= 0 ? DefaultVisibleItems : Math.Max(DefaultVisibleItems, visibleLimit);
        int visible = Math.Min(totalSafe, limit);
        int hidden = totalSafe - visible;
        return new ChatWindowSlice(totalSafe, visible, hidden, hidden);
    }

    public static int NextVisibleLimit(int total, int currentLimit)
    {
        int totalSafe = Math.Max(0, total);
        int current = currentLimit <= 0 ? DefaultVisibleItems : Math.Max(DefaultVisibleItems, currentLimit);
        if (totalSafe <= current) return current;
        int next = current + LoadOlderStep;
        return next >= totalSafe ? totalSafe : next;
    }

    public static bool ShouldCollapseText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        if (text!.Length > CollapsedTextThreshold) return true;
        int lines = 1;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '\n') continue;
            lines++;
            if (lines > CollapsedLineThreshold) return true;
        }
        return false;
    }

    public static string PreviewText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        int cut = text!.Length;
        int lines = 1;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '\n') continue;
            lines++;
            if (lines > PreviewLines)
            {
                cut = i;
                break;
            }
        }
        if (cut > PreviewChars) cut = PreviewChars;
        return text[..cut];
    }

    public static int OmittedChars(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        return Math.Max(0, text!.Length - PreviewText(text).Length);
    }
}
