using System;
using System.Collections.Generic;
using System.Globalization;

namespace AwaDock.Core;

/// <summary>一次会话分叉的计划：是否命中有效下标、裁剪到的下标、独立条目列表与建议标题。</summary>
public sealed record ForkPlan(
    bool HasValidIndex,
    int ThroughIndex,
    IReadOnlyList<ChatItem> Items,
    string Title);

/// <summary>会话分支（Fork）的纯逻辑：前缀切片、条目归一化与标题生成，不依赖 Store / UI。</summary>
public static class SessionFork
{
    public const string DefaultTitle = "新会话";
    public const string TitleSuffix = " · 分支";
    public const int DefaultMaxTitleLength = 80;

    /// <summary>复制 0..<paramref name="throughIndex"/> 前缀为新列表；下标越界时返回失败结果与空列表。</summary>
    public static ForkPlan SliceForFork(
        IReadOnlyList<ChatItem>? items,
        int throughIndex,
        string? sourceTitle = null,
        int maxLen = DefaultMaxTitleLength)
    {
        string title = ForkTitle(sourceTitle, maxLen);
        if (items is null || throughIndex < 0 || throughIndex >= items.Count)
            return new ForkPlan(false, throughIndex, Array.Empty<ChatItem>(), title);

        var copy = new List<ChatItem>(throughIndex + 1);
        for (int i = 0; i <= throughIndex; i++)
        {
            var normalized = NormalizeForFork(items[i]);
            if (normalized is not null) copy.Add(normalized);
        }
        return new ForkPlan(true, throughIndex, copy, title);
    }

    /// <summary>复制全部会话历史为独立列表；空会话同样允许分叉。</summary>
    public static ForkPlan CopyAllForFork(
        IReadOnlyList<ChatItem>? items,
        string? sourceTitle = null,
        int maxLen = DefaultMaxTitleLength)
    {
        string title = ForkTitle(sourceTitle, maxLen);
        var copy = new List<ChatItem>(items?.Count ?? 0);
        if (items is not null)
        {
            foreach (var item in items)
            {
                var normalized = NormalizeForFork(item);
                if (normalized is not null) copy.Add(normalized);
            }
        }
        return new ForkPlan(true, copy.Count - 1, copy, title);
    }

    /// <summary>对单个条目做分支安全归一化：复制为新实例，运行中的工具 / 子 Agent 转为 Done。</summary>
    public static ChatItem? NormalizeForFork(ChatItem? item)
    {
        if (item is null) return null;
        // 分支是新的独立会话：原会话中仍在 Running 的工具/子 Agent 不会在分支里继续推进，
        // 归一化为 Done，避免分支界面永远转圈；Failed / Done 保持不变。
        if (item.Kind is ItemKind.Tool or ItemKind.Subagent && item.Status == ToolState.Running)
            return item with { Status = ToolState.Done };
        return item with { Id = item.Id };
    }

    /// <summary>生成分支标题，如「原标题 · 分支」；空标题回退「新会话 · 分支」，并裁剪到 maxLen 内。</summary>
    public static string ForkTitle(string? sourceTitle, int maxLen = DefaultMaxTitleLength)
    {
        if (maxLen <= 0) maxLen = DefaultMaxTitleLength;
        string raw = NormalizeTitleText(sourceTitle);
        if (raw.Length == 0) raw = DefaultTitle;

        // 已是分支标题时先去掉尾部后缀，避免「标题 · 分支 · 分支」这类重复分隔符。
        while (raw.EndsWith(TitleSuffix, StringComparison.Ordinal))
            raw = TrimTitleTail(raw[..^TitleSuffix.Length]);
        if (raw.Length == 0) raw = DefaultTitle;

        if (maxLen <= TitleSuffix.Length)
        {
            const string compact = "分支";
            return compact.Length <= maxLen ? compact : compact[..maxLen];
        }

        int budget = maxLen - TitleSuffix.Length;
        if (raw.Length > budget)
        {
            if (budget <= 1)
            {
                raw = raw[..Math.Max(1, budget)];
            }
            else
            {
                int cut = budget - 1;
                if (cut > 0 && char.IsHighSurrogate(raw[cut - 1])) cut--;
                raw = TrimTitleTail(raw[..Math.Max(1, cut)]);
                if (raw.Length == 0)
                {
                    string fallback = DefaultTitle;
                    if (fallback.Length > budget) fallback = fallback[..budget];
                    raw = fallback;
                }
                raw += "…";
            }
        }
        return raw + TitleSuffix;
    }

    /// <summary>在给定已有标题集合中生成不重复的分支标题；重复时追加「 2」「 3」…</summary>
    public static string UniqueForkTitle(
        string? sourceTitle,
        IEnumerable<string>? existingTitles,
        int maxLen = DefaultMaxTitleLength)
    {
        if (maxLen <= 0) maxLen = DefaultMaxTitleLength;
        string baseTitle = ForkTitle(sourceTitle, maxLen);
        var taken = new HashSet<string>(StringComparer.Ordinal);
        if (existingTitles is not null)
        {
            foreach (string? title in existingTitles)
            {
                if (!string.IsNullOrEmpty(title)) taken.Add(title);
            }
        }
        if (!taken.Contains(baseTitle)) return baseTitle;

        for (int n = 2; n < 10_000; n++)
        {
            string suffix = " " + n.ToString(CultureInfo.InvariantCulture);
            string candidate = baseTitle;
            if (candidate.Length + suffix.Length > maxLen)
            {
                int keep = Math.Max(0, maxLen - suffix.Length);
                if (keep > 0 && char.IsHighSurrogate(candidate[keep - 1])) keep--;
                candidate = keep > 0 ? candidate[..keep].TrimEnd() : string.Empty;
            }
            candidate += suffix;
            if (!taken.Contains(candidate)) return candidate;
        }
        return baseTitle;
    }

    static string NormalizeTitleText(string? source)
    {
        string raw = (source ?? string.Empty)
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Trim();
        while (raw.Contains("  ", StringComparison.Ordinal))
            raw = raw.Replace("  ", " ", StringComparison.Ordinal);
        return TrimTitleTail(raw);
    }

    static string TrimTitleTail(string value) =>
        value.Trim().TrimEnd(' ', '·', '-', '—', ':', '：', '/', '|').Trim();
}
