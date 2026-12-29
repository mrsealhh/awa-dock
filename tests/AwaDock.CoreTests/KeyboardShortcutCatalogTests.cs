using System;
using System.Collections.Generic;
using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

/// <summary>v2.5 快捷键帮助中心数据目录：结构分组、快捷键覆盖与中英文本地化键完整性。</summary>
public sealed class KeyboardShortcutCatalogTests
{
    static void AssertLocalizedKey(string key, string label)
    {
        Assert.False(string.IsNullOrWhiteSpace(key), label + " key is empty");
        Assert.True(Localization.HasKey(key, Localization.ZhCn), "missing zh-CN key " + key + " for " + label);
        Assert.True(Localization.HasKey(key, Localization.EnUs), "missing en-US key " + key + " for " + label);
        Assert.NotEqual(key, Localization.T(key, Localization.ZhCn));
        Assert.NotEqual(key, Localization.T(key, Localization.EnUs));
    }

    [Fact]
    public void Catalog_HasExpectedGroups_AndAllLocalizationKeysExistInBothLanguages()
    {
        var groups = ShortcutCatalog.Groups;
        Assert.True(groups.Count >= 5);
        var groupIds = groups.Select(g => g.Id).ToList();
        Assert.Equal(groupIds.Count, groupIds.Distinct(StringComparer.Ordinal).Count());
        foreach (string id in new[] { "global", "workbench", "panels", "editor", "sessions", "gestures" })
            Assert.Contains(id, groupIds);

        var itemIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in groups)
        {
            AssertLocalizedKey(group.TitleKey, "group " + group.Id);
            Assert.NotEmpty(group.Items);
            foreach (var item in group.Items)
            {
                Assert.True(itemIds.Add(item.Id), "duplicate shortcut id " + item.Id);
                AssertLocalizedKey(item.TitleKey, "title " + item.Id);
                AssertLocalizedKey(item.HintKey, "hint " + item.Id);
                Assert.NotEmpty(item.Keys);
                foreach (string token in item.Keys)
                {
                    Assert.False(string.IsNullOrWhiteSpace(token));
                    if (token.Contains('.', StringComparison.Ordinal))
                        AssertLocalizedKey(token, "key token " + item.Id);
                }
                if (item.AlternateKeys is not null)
                {
                    Assert.NotEmpty(item.AlternateKeys);
                    foreach (string token in item.AlternateKeys)
                    {
                        Assert.False(string.IsNullOrWhiteSpace(token));
                        if (token.Contains('.', StringComparison.Ordinal))
                            AssertLocalizedKey(token, "alt key token " + item.Id);
                    }
                }
            }
        }
    }

    static bool HasExactChord(IEnumerable<ShortcutItem> items, params string[] chord) =>
        items.Any(i => i.Keys.SequenceEqual(chord, StringComparer.Ordinal));

    [Fact]
    public void Catalog_CoversAllImplementedShortcutsAndGestures()
    {
        var items = ShortcutCatalog.Groups.SelectMany(g => g.Items).ToList();
        string[][] requiredChords =
        [
            ["F1"],
            ["Ctrl", "K"],
            ["Ctrl", "P"],
            ["Ctrl", "Shift", "P"],
            ["Ctrl", "Tab"],
            ["Ctrl", "Shift", "Tab"],
            ["Alt", "1-9"],
            ["Ctrl", "`"],
            ["Ctrl", "S"],
            ["Ctrl", "Shift", "S"],
            ["Ctrl", "F"],
            ["Ctrl", "H"],
            ["Ctrl", "Z"],
            ["Ctrl", "Shift", "Z"],
            ["Ctrl", "Y"],
            ["Esc"],
            ["Enter"],
            ["Shift", "Enter"],
        ];
        foreach (var chord in requiredChords)
        {
            bool matched = HasExactChord(items, chord) ||
                items.Any(i => i.AlternateKeys is not null && i.AlternateKeys.SequenceEqual(chord, StringComparer.Ordinal));
            Assert.True(matched, "missing chord in catalog: " + string.Join(" + ", chord));
        }

        // 关键手势（拖动标题栏 / 边缘吸附 / 分隔线 / 双击重置 / 停靠 / 侧栏会话拖拽）必须以本地化键形式列出。
        var gestureGroup = ShortcutCatalog.Groups.Single(g => g.Id == "gestures");
        Assert.True(gestureGroup.Items.Count >= 5);
        Assert.Contains(gestureGroup.Items, i => i.Keys.Contains("dialog.help.key.dragTitlebar"));
        Assert.Contains(gestureGroup.Items, i => i.Keys.Contains("dialog.help.key.dropEdge"));
        Assert.Contains(gestureGroup.Items, i => i.Keys.Contains("dialog.help.key.dragSplitter"));
        Assert.Contains(gestureGroup.Items, i => i.Keys.Contains("dialog.help.key.doubleClickSplitter"));
        Assert.Contains(gestureGroup.Items, i => i.Keys.Contains("dialog.help.key.dragSession"));

        // 撤销 / 重做同时说明布局（非输入区）与文本（输入区）语义。
        var undo = items.Single(i => i.Keys.SequenceEqual(["Ctrl", "Z"], StringComparer.Ordinal));
        Assert.NotNull(undo);
        var redo = items.Single(i => i.Keys.SequenceEqual(["Ctrl", "Shift", "Z"], StringComparer.Ordinal));
        Assert.NotNull(redo.AlternateKeys);
        Assert.Equal(["Ctrl", "Y"], redo.AlternateKeys);
    }
}
