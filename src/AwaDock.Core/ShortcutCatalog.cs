using System.Collections.Generic;

namespace AwaDock.Core;

/// <summary>帮助中心里的一条快捷键 / 手势说明：文案通过本地化键解析，Keys 为按键 token 数组。</summary>
public sealed record ShortcutItem(
    string Id,
    string TitleKey,
    string HintKey,
    IReadOnlyList<string> Keys,
    IReadOnlyList<string>? AlternateKeys = null);

/// <summary>帮助中心的一个快捷键分组。</summary>
public sealed record ShortcutGroup(
    string Id,
    string TitleKey,
    IReadOnlyList<ShortcutItem> Items);

/// <summary>
/// v2.5 快捷键帮助中心数据目录：集中列出已实现（或随 v2.5 同步上线）的快捷键与关键手势。
/// 纯数据、AOT 安全；文案键与 Localization 的 dialog.help.* 一一对应。
/// </summary>
public static class ShortcutCatalog
{
    static ShortcutItem Item(string id, string titleKey, string hintKey, string[] keys, string[]? alt = null) =>
        new(id, titleKey, hintKey, keys, alt);

    public static IReadOnlyList<ShortcutGroup> Groups { get; } = Build();

    static IReadOnlyList<ShortcutGroup> Build() =>
    [
        new("global", "dialog.help.group.global", [
            Item("help.f1", "dialog.help.item.help.title", "dialog.help.item.help.hint", ["F1"]),
            Item("global.search", "dialog.help.item.globalSearch.title", "dialog.help.kb.globalSearch", ["Ctrl", "K"]),
            Item("files.quickOpen", "dialog.help.item.quickOpen.title", "dialog.help.item.quickOpen.hint", ["Ctrl", "P"]),
            Item("commands.palette", "dialog.help.item.palette.title", "dialog.help.kb.palette", ["Ctrl", "Shift", "P"]),
            Item("window.next", "dialog.help.item.windowNext.title", "dialog.help.item.windowNext.hint", ["Ctrl", "Tab"]),
            Item("window.prev", "dialog.help.item.windowPrev.title", "dialog.help.item.windowPrev.hint", ["Ctrl", "Shift", "Tab"]),
            Item("window.nth", "dialog.help.item.windowNth.title", "dialog.help.item.windowNth.hint", ["Alt", "1-9"]),
            Item("global.esc", "dialog.help.item.esc.title", "dialog.help.kb.esc", ["Esc"]),
        ]),
        new("workbench", "dialog.help.group.workbench", [
            Item("layout.undo", "dialog.help.item.undo.title", "dialog.help.item.undo.hint", ["Ctrl", "Z"]),
            Item("layout.redo", "dialog.help.item.redo.title", "dialog.help.item.redo.hint", ["Ctrl", "Shift", "Z"], ["Ctrl", "Y"]),
        ]),
        new("panels", "dialog.help.group.panels", [
            Item("terminal.focus", "dialog.help.item.terminal.title", "dialog.help.item.terminal.hint", ["Ctrl", "`"]),
        ]),
        new("editor", "dialog.help.group.editor", [
            Item("editor.save", "dialog.help.item.save.title", "dialog.help.item.save.hint", ["Ctrl", "S"]),
            Item("editor.saveAll", "dialog.help.item.saveAll.title", "dialog.help.item.saveAll.hint", ["Ctrl", "Shift", "S"]),
            Item("editor.find", "dialog.help.item.find.title", "dialog.help.item.find.hint", ["Ctrl", "F"]),
            Item("editor.replace", "dialog.help.item.replace.title", "dialog.help.item.replace.hint", ["Ctrl", "H"]),
        ]),
        new("sessions", "dialog.help.group.sessions", [
            Item("chat.send", "dialog.help.item.send.title", "dialog.help.item.send.hint", ["Enter"]),
            Item("chat.newline", "dialog.help.item.newline.title", "dialog.help.kb.newline", ["Shift", "Enter"]),
            Item("session.menu", "dialog.help.item.sessionMenu.title", "dialog.help.kb.sessionMenu", ["dialog.help.key.sessionMenu"]),
        ]),
        new("gestures", "dialog.help.group.gestures", [
            Item("gesture.titlebar", "dialog.help.item.dragTitlebar.title", "dialog.help.kb.dragTitlebar", ["dialog.help.key.dragTitlebar"]),
            Item("gesture.edge", "dialog.help.item.edge.title", "dialog.help.kb.edge", ["dialog.help.key.dropEdge"]),
            Item("gesture.splitter", "dialog.help.item.splitter.title", "dialog.help.kb.splitter", ["dialog.help.key.dragSplitter"]),
            Item("gesture.splitterReset", "dialog.help.item.splitterReset.title", "shortcuts.splitterReset.hint", ["dialog.help.key.doubleClickSplitter"]),
            Item("gesture.dock", "dialog.help.item.dock.title", "dialog.help.item.dock.hint", ["dialog.help.key.dragTitlebar"]),
            Item("gesture.sessionDrag", "dialog.help.item.sessionDrag.title", "dialog.help.item.sessionDrag.hint", ["dialog.help.key.dragSession"]),
            Item("gesture.tabClose", "dialog.help.item.tabClose.title", "shortcuts.tabClose.hint", ["dialog.help.key.tabClose"]),
        ]),
    ];
}
