using System;
using System.Collections.Generic;
using System.Linq;
using AwaDock.Core;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>帮助中心里一条快捷键的本地化视图。</summary>
public sealed record HelpShortcutItemView(
    string Id,
    string Title,
    string Hint,
    IReadOnlyList<string> Keys,
    IReadOnlyList<string>? AlternateKeys,
    string KeysText,
    string AlternateKeysText);

/// <summary>帮助中心里一个分组的本地化视图。</summary>
public sealed record HelpShortcutGroupView(
    string Id,
    string Title,
    IReadOnlyList<HelpShortcutItemView> Items);

/// <summary>
/// v2.5 可搜索快捷键帮助中心：数据目录在 Core 的 ShortcutCatalog，
/// 这里负责本地化、搜索过滤（标题 / 说明 / 按键字符串，大小写不敏感，多 token）与对话框状态。
/// </summary>
public sealed partial class AppStore
{
    public State<string> HelpQuery { get; } = new(string.Empty);

    public void OpenHelpDialog()
    {
        ClosePalette();
        HelpQuery.Value = string.Empty;
        Dialog.Value = "help";
    }

    public void CloseHelpDialog()
    {
        if (Dialog.Value == "help") CloseDialog();
    }

    public void SetHelpQuery(string? query) => HelpQuery.Value = query ?? string.Empty;

    public void ClearHelpQuery() => HelpQuery.Value = string.Empty;

    /// <summary>按键 token 若是本地化键（如手势标签）则解析为当前语言文案，否则保持原样（Ctrl / Shift / Esc 等）。</summary>
    public string LocalizeShortcutKey(string token)
    {
        if (string.IsNullOrEmpty(token)) return string.Empty;
        bool isKey = Localization.HasKey(token, Language.Value) || Localization.HasKey(token, Localization.ZhCn);
        return isKey ? T(token) : token;
    }

    public string FormatShortcutChord(IReadOnlyList<string> keys) =>
        string.Join(" + ", keys.Select(LocalizeShortcutKey));

    static string JoinCompactChord(IReadOnlyList<string> keys) => string.Join("+", keys);

    /// <summary>按当前查询过滤快捷键目录；无匹配时返回空列表。</summary>
    public IReadOnlyList<HelpShortcutGroupView> FilteredHelpShortcuts() => SearchHelpShortcuts(HelpQuery.Value);

    /// <summary>按显式查询过滤快捷键目录（空查询返回全部）。</summary>
    public IReadOnlyList<HelpShortcutGroupView> SearchHelpShortcuts(string? query)
    {
        var tokens = (query ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var result = new List<HelpShortcutGroupView>();
        foreach (var group in ShortcutCatalog.Groups)
        {
            string groupTitle = T(group.TitleKey);
            var items = new List<HelpShortcutItemView>();
            foreach (var item in group.Items)
            {
                string title = T(item.TitleKey);
                string hint = T(item.HintKey);
                var keys = item.Keys.Select(LocalizeShortcutKey).ToList();
                var altKeys = item.AlternateKeys is { Count: > 0 }
                    ? item.AlternateKeys.Select(LocalizeShortcutKey).ToList()
                    : null;
                string keysText = string.Join(" + ", keys);
                string altText = altKeys is { Count: > 0 } ? string.Join(" + ", altKeys) : string.Empty;
                if (tokens.Length > 0 && !MatchesShortcut(tokens, title, hint, keys, altKeys, keysText, altText))
                    continue;
                items.Add(new HelpShortcutItemView(item.Id, title, hint, keys, altKeys, keysText, altText));
            }
            if (items.Count > 0)
                result.Add(new HelpShortcutGroupView(group.Id, groupTitle, items));
        }
        return result;
    }

    static bool MatchesShortcut(
        string[] tokens,
        string title,
        string hint,
        IReadOnlyList<string> keys,
        IReadOnlyList<string>? altKeys,
        string keysText,
        string altText)
    {
        string haystack = title + "\n" + hint + "\n" + keysText + "\n" + string.Join(" ", keys);
        var compactChords = new List<string> { JoinCompactChord(keys) };
        if (altKeys is { Count: > 0 })
        {
            haystack += "\n" + altText + "\n" + string.Join(" ", altKeys);
            compactChords.Add(JoinCompactChord(altKeys));
        }
        foreach (string token in tokens)
        {
            if (haystack.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0) continue;
            if (compactChords.Any(chord => ContainsTokenAtBoundary(chord, token))) continue;
            return false;
        }
        return true;
    }

    static bool ContainsTokenAtBoundary(string text, string token)
    {
        if (string.IsNullOrEmpty(token)) return false;
        int start = 0;
        while (start <= text.Length - token.Length)
        {
            int idx = text.IndexOf(token, start, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return false;
            int end = idx + token.Length;
            bool leftOk = idx == 0 || !char.IsLetterOrDigit(text[idx - 1]);
            bool rightOk = end >= text.Length || !char.IsLetterOrDigit(text[end]);
            if (leftOk && rightOk) return true;
            start = idx + 1;
        }
        return false;
    }

    public int HelpShortcutCount() => ShortcutCatalog.Groups.Sum(g => g.Items.Count);
}
