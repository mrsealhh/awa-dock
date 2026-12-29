using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Pages;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.Platform;
using AwAUI.UI;
using Xunit;

namespace AwaDock.Tests;

public sealed class EditorUxTests
{
    static (UIRoot Root, AppStore Store, MainView View) Mount(IHostServices host, string[]? args = null)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, host);
        if (args is not null) store.ApplyStartArgs(args);
        var root = new UIRoot();
        var view = new MainView { Store = store };
        root.Mount(view);
        Frames(root, 4);
        return (root, store, view);
    }

    static void Frames(UIRoot root, int count = 3)
    {
        for (int i = 0; i < count; i++) root.RunFrame();
    }

    static void WaitUntil(Func<bool> condition, int timeoutMs = 3000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            Thread.Sleep(15);
        Assert.True(condition(), "condition not met within timeout");
    }

    static IEnumerable<Element> All(Element root)
    {
        foreach (var child in root.ElementChildren)
        {
            yield return child;
            foreach (var d in All(child)) yield return d;
        }
    }

    static List<Element> ByClass(UIRoot root, string cls) =>
        All(root.RootElement).Where(e => e.Classes.Contains(cls)).ToList();

    static Element One(UIRoot root, string cls) => Assert.Single(ByClass(root, cls));

    static string TreeText(Element root)
    {
        var sb = new StringBuilder();
        void Walk(Element e)
        {
            if (e.IsTextNode || e.ElementChildren.Count == 0) sb.AppendLine(e.TextContent);
            foreach (var c in e.ElementChildren) Walk(c);
        }
        Walk(root);
        return sb.ToString();
    }

    static string TreeText(UIRoot root) => TreeText(root.RootElement);

    static bool Click(UIRoot root, Element el)
    {
        bool ok = root.Input.DispatchClick(el);
        Frames(root, 3);
        return ok;
    }

    static void PressKey(UIRoot root, PhysicalKey physical, KeyModifiers modifiers, string logical)
    {
        var ev = new RawKeyEvent(RawKeyEventType.Down, physical, modifiers, false, 0, TimeSpan.Zero, logical);
        root.Input.DispatchKey(in ev, logical);
        Frames(root, 4);
    }

    static Element RowForPath(UIRoot root, string path)
    {
        var rows = ByClass(root, "files-row");
        var byTitle = rows.FirstOrDefault(r => string.Equals(r.GetAttribute("title"), path, StringComparison.OrdinalIgnoreCase));
        if (byTitle is not null) return byTitle;
        string name = path.Contains('/') ? path[(path.LastIndexOf('/') + 1)..] : path;
        return rows.First(r => TreeTextContains(r, name));
    }

    static bool TreeTextContains(Element e, string text)
    {
        var sb = new StringBuilder();
        void Walk(Element n)
        {
            if (n.IsTextNode || n.ElementChildren.Count == 0) sb.AppendLine(n.TextContent);
            foreach (var c in n.ElementChildren) Walk(c);
        }
        Walk(e);
        return sb.ToString().Contains(text, StringComparison.Ordinal);
    }

    static Element TabForPath(UIRoot root, string path)
    {
        var tabs = ByClass(root, "files-tab");
        return tabs.FirstOrDefault(t => string.Equals(t.GetAttribute("title"), path, StringComparison.OrdinalIgnoreCase))
            ?? tabs.First(t => TreeTextContains(t, path.Contains('/') ? path[(path.LastIndexOf('/') + 1)..] : path));
    }

    static void OpenFile(UIRoot root, AppStore store, string path)
    {
        Assert.True(Click(root, RowForPath(root, path)));
        WaitUntil(() => string.Equals(store.SelectedFilePath.Value, path, StringComparison.OrdinalIgnoreCase)
            && store.SelectedFileContent.Value is not null
            && !store.FileContentLoading.Value);
        Frames(root, 2);
    }

    static void BeginEditViaUi(UIRoot root, AppStore store)
    {
        var editBtn = Assert.Single(ByClass(root, "files-edit-btn"));
        Assert.True(Click(root, editBtn));
        Assert.True(store.IsEditing.Value);
        Frames(root, 2);
    }

    static void TypeInto(UIRoot root, Element el, string text)
    {
        var input = Assert.IsType<InputElement>(el);
        Assert.True(input.Focus());
        Frames(root, 2);
        input.SelectAll();
        root.Input.DispatchTextInput(text);
        Frames(root, 3);
    }

    static void TypeDraft(UIRoot root, AppStore store, string text)
    {
        var inputEl = Assert.IsType<InputElement>(Assert.Single(ByClass(root, "files-editor-input")));
        TypeInto(root, inputEl, text);
        Assert.Equal(text, store.EditDraft.Value);
    }

    [Fact]
    public void UndoRedo_UpdatesDraftDirtyStateAndToolbarButtons()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        var (root, store, _) = Mount(host, ["--tool", "files"]);
        OpenFile(root, store, "README.md");
        BeginEditViaUi(root, store);
        string original = store.EditDraft.Value;

        var undo = One(root, "files-editor-undo");
        var redo = One(root, "files-editor-redo");
        Assert.Contains("is-disabled", undo.Classes);
        Assert.Equal("true", undo.GetAttribute("aria-disabled"));
        Assert.Contains("is-disabled", redo.Classes);
        Assert.False(store.EditorCanUndo.Value);
        Assert.False(store.EditorCanRedo.Value);

        TypeDraft(root, store, "first draft");
        Assert.True(store.IsDirty.Value);
        Assert.True(store.EditorCanUndo.Value);
        undo = One(root, "files-editor-undo");
        Assert.DoesNotContain("is-disabled", undo.Classes);
        Assert.Equal("false", undo.GetAttribute("aria-disabled"));
        Assert.False(string.IsNullOrEmpty(undo.GetAttribute("title")));
        Assert.False(string.IsNullOrEmpty(undo.GetAttribute("aria-label")));

        TypeDraft(root, store, "second draft");
        Assert.True(Click(root, One(root, "files-editor-undo")));
        Assert.Equal("first draft", store.EditDraft.Value);
        Assert.Equal("first draft", Assert.IsType<InputElement>(One(root, "files-editor-input")).Value);
        Assert.True(store.IsDirty.Value);
        Assert.True(store.EditorCanRedo.Value);

        Assert.True(Click(root, One(root, "files-editor-undo")));
        Assert.Equal(original, store.EditDraft.Value);
        Assert.False(store.IsDirty.Value);
        Assert.False(store.EditorCanUndo.Value);
        Assert.Contains("is-disabled", One(root, "files-editor-undo").Classes);

        Assert.True(Click(root, One(root, "files-editor-redo")));
        Assert.Equal("first draft", store.EditDraft.Value);
        Assert.True(store.IsDirty.Value);
        Assert.True(Click(root, One(root, "files-editor-redo")));
        Assert.Equal("second draft", store.EditDraft.Value);
        Assert.False(store.EditorCanRedo.Value);
        Assert.Contains("is-disabled", One(root, "files-editor-redo").Classes);
    }

    [Fact]
    public void KeyboardShortcuts_UndoRedoFindReplaceAndEscape_WorkFromEditorAndFindInputs()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        var (root, store, _) = Mount(host, ["--tool", "files"]);
        OpenFile(root, store, "README.md");
        BeginEditViaUi(root, store);
        string original = store.EditDraft.Value;
        string edited = "foo bar foo\nFOO foo";
        TypeDraft(root, store, edited);

        var editor = Assert.IsType<InputElement>(One(root, "files-editor-input"));
        Assert.True(editor.Focus());
        Frames(root, 2);

        PressKey(root, PhysicalKey.KeyZ, KeyModifiers.Control, "z");
        Assert.Equal(original, store.EditDraft.Value);
        Assert.False(store.IsDirty.Value);
        Assert.True(store.EditorCanRedo.Value);

        PressKey(root, PhysicalKey.KeyY, KeyModifiers.Control, "y");
        Assert.Equal(edited, store.EditDraft.Value);
        Assert.True(store.IsDirty.Value);

        PressKey(root, PhysicalKey.KeyZ, KeyModifiers.Control, "z");
        Assert.Equal(original, store.EditDraft.Value);
        PressKey(root, PhysicalKey.KeyZ, KeyModifiers.Control | KeyModifiers.Shift, "z");
        Assert.Equal(edited, store.EditDraft.Value);

        PressKey(root, PhysicalKey.KeyF, KeyModifiers.Control, "f");
        Assert.True(store.EditorFindOpen.Value);
        Assert.False(store.EditorReplaceOpen.Value);
        var findInput = Assert.IsType<InputElement>(One(root, "files-find-query"));
        Assert.True(findInput.IsFocused);
        Assert.False(string.IsNullOrEmpty(findInput.GetAttribute("aria-label")));

        TypeInto(root, findInput, "foo");
        Assert.Equal(4, store.EditorFindMatchCount.Value);
        Assert.Equal(0, store.EditorFindIndex.Value);
        Assert.Equal(0, store.EditorMatchStart.Value);
        Assert.Equal(3, store.EditorMatchLength.Value);
        Assert.Contains("1 / 4", TreeText(root));
        editor = Assert.IsType<InputElement>(One(root, "files-editor-input"));
        Assert.Equal(0, editor.SelectionStart);
        Assert.Equal(3, editor.SelectionEnd);

        PressKey(root, PhysicalKey.Enter, KeyModifiers.None, "Enter");
        Assert.Equal(1, store.EditorFindIndex.Value);
        Assert.Equal(8, store.EditorMatchStart.Value);
        PressKey(root, PhysicalKey.Enter, KeyModifiers.Shift, "Enter");
        Assert.Equal(0, store.EditorFindIndex.Value);
        PressKey(root, PhysicalKey.Enter, KeyModifiers.Shift, "Enter");
        Assert.Equal(3, store.EditorFindIndex.Value);
        Assert.Equal(16, store.EditorMatchStart.Value);
        PressKey(root, PhysicalKey.Enter, KeyModifiers.None, "Enter");
        Assert.Equal(0, store.EditorFindIndex.Value);

        // 查找输入里 Ctrl+Z 保留原生输入行为，不能改动编辑器草稿。
        PressKey(root, PhysicalKey.KeyZ, KeyModifiers.Control, "z");
        Assert.Equal(edited, store.EditDraft.Value);
        Assert.True(store.EditorFindOpen.Value);

        PressKey(root, PhysicalKey.KeyH, KeyModifiers.Control, "h");
        Assert.True(store.EditorFindOpen.Value);
        Assert.True(store.EditorReplaceOpen.Value);
        var replaceInput = Assert.IsType<InputElement>(One(root, "files-find-replace-input"));
        Assert.False(string.IsNullOrEmpty(replaceInput.GetAttribute("aria-label")));

        PressKey(root, PhysicalKey.Escape, KeyModifiers.None, "Escape");
        Assert.False(store.EditorFindOpen.Value);
        Assert.False(store.EditorReplaceOpen.Value);
        Frames(root, 2);
        Assert.Empty(ByClass(root, "files-find-bar"));
        Assert.True(Assert.IsType<InputElement>(One(root, "files-editor-input")).IsFocused);

        // 编辑器内 Ctrl+S 仍然保存。
        PressKey(root, PhysicalKey.KeyS, KeyModifiers.Control, "s");
        WaitUntil(() => !store.IsDirty.Value && !store.IsSaving.Value);
        Assert.False(store.IsDirty.Value);
    }

    [Fact]
    public void FindReplace_ToolbarOptionsNavigationNoMatchAndCrLfPreservation()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        var (root, store, _) = Mount(host, ["--tool", "files"]);
        OpenFile(root, store, "README.md");
        BeginEditViaUi(root, store);
        string draft = "cat CAT cat_ cat2 cat\r\nfoo bar foo";
        store.UpdateDraft(draft);
        Frames(root, 3);

        Assert.True(Click(root, One(root, "files-editor-find")));
        Assert.True(store.EditorFindOpen.Value);
        Assert.False(store.EditorReplaceOpen.Value);
        Assert.Contains("输入关键词", TreeText(One(root, "files-find-bar")));
        Assert.Equal(string.Empty, store.Toast.Value);

        var findInput = Assert.IsType<InputElement>(One(root, "files-find-query"));
        TypeInto(root, findInput, "cat");
        Assert.Equal(5, store.EditorFindMatchCount.Value);
        Assert.Equal(1, store.EditorFindIndex.Value + 1);
        Assert.Equal(0, store.EditorMatchStart.Value);
        Assert.Equal(3, store.EditorMatchLength.Value);
        Assert.Equal(1, store.EditorMatchLine.Value);
        Assert.Equal(1, store.EditorMatchColumn.Value);

        Assert.True(Click(root, One(root, "files-find-next")));
        Assert.Equal(1, store.EditorFindIndex.Value);
        Assert.Equal(4, store.EditorMatchStart.Value);
        Assert.True(Click(root, One(root, "files-find-prev")));
        Assert.Equal(0, store.EditorFindIndex.Value);
        Assert.True(Click(root, One(root, "files-find-prev")));
        Assert.Equal(4, store.EditorFindIndex.Value);
        Assert.Equal(18, store.EditorMatchStart.Value);
        Assert.Contains("5 / 5", TreeText(root));

        Assert.True(Click(root, One(root, "files-find-case")));
        Assert.True(store.EditorMatchCase.Value);
        Assert.Contains("is-on", One(root, "files-find-case").Classes);
        Assert.Equal(4, store.EditorFindMatchCount.Value);
        Assert.InRange(store.EditorFindIndex.Value, 0, 3);

        Assert.True(Click(root, One(root, "files-find-word")));
        Assert.True(store.EditorWholeWord.Value);
        Assert.Contains("is-on", One(root, "files-find-word").Classes);
        Assert.Equal(2, store.EditorFindMatchCount.Value);

        Assert.True(Click(root, One(root, "files-find-case")));
        Assert.False(store.EditorMatchCase.Value);
        Assert.Equal(3, store.EditorFindMatchCount.Value);

        // 无匹配：清晰反馈、替换按钮禁用且不产生错误。
        findInput = Assert.IsType<InputElement>(One(root, "files-find-query"));
        TypeInto(root, findInput, "zzz");
        Assert.Equal(0, store.EditorFindMatchCount.Value);
        Assert.Equal(-1, store.EditorFindIndex.Value);
        Assert.Equal(-1, store.EditorMatchStart.Value);
        Assert.Contains("无匹配", TreeText(One(root, "files-find-bar")));

        Assert.True(Click(root, One(root, "files-editor-replace")));
        Assert.True(store.EditorReplaceOpen.Value);
        var replaceCurrentBtn = One(root, "files-find-replace-current");
        var replaceAllBtn = One(root, "files-find-replace-all");
        Assert.Contains("is-disabled", replaceCurrentBtn.Classes);
        Assert.Contains("is-disabled", replaceAllBtn.Classes);
        Assert.Equal("true", replaceCurrentBtn.GetAttribute("aria-disabled"));
        Assert.Equal("true", replaceAllBtn.GetAttribute("aria-disabled"));
        Assert.True(Click(root, replaceCurrentBtn));
        Assert.True(Click(root, replaceAllBtn));
        Assert.Equal(draft, store.EditDraft.Value);
        Assert.Equal(string.Empty, store.EditorReplaceError.Value);

        // 替换当前 + 全部替换，保留 CRLF。
        findInput = Assert.IsType<InputElement>(One(root, "files-find-query"));
        TypeInto(root, findInput, "cat");
        Assert.Equal(3, store.EditorFindMatchCount.Value);
        var replaceInput = Assert.IsType<InputElement>(One(root, "files-find-replace-input"));
        TypeInto(root, replaceInput, "dog");
        Assert.True(Click(root, One(root, "files-find-replace-current")));
        Assert.StartsWith("dog CAT cat_ cat2 cat\r\n", store.EditDraft.Value, StringComparison.Ordinal);
        Assert.Equal(2, store.EditorFindMatchCount.Value);
        Assert.Equal(4, store.EditorMatchStart.Value);

        Assert.True(Click(root, One(root, "files-find-replace-all")));
        Assert.Equal("dog dog cat_ cat2 dog\r\nfoo bar foo", store.EditDraft.Value);
        Assert.Equal(0, store.EditorFindMatchCount.Value);
        Assert.Contains("is-disabled", One(root, "files-find-replace-all").Classes);
        Assert.Contains("\r\n", store.EditDraft.Value);
        Assert.DoesNotContain("\n", store.EditDraft.Value.Replace("\r\n", string.Empty));

        // 替换也进入撤销历史。
        Assert.True(store.UndoEditDraft());
        Assert.StartsWith("dog CAT cat_ cat2 cat\r\n", store.EditDraft.Value, StringComparison.Ordinal);
        Assert.True(store.UndoEditDraft());
        Assert.Equal(draft, store.EditDraft.Value);
    }

    [Fact]
    public void Find_ClampsMatchStateWhenDraftChangesOrTabSwitches()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        var (root, store, _) = Mount(host, ["--tool", "files"]);
        OpenFile(root, store, "README.md");
        OpenFile(root, store, "src/Auth/TokenGuard.cs");
        Assert.True(Click(root, TabForPath(root, "README.md")));
        Frames(root, 2);
        BeginEditViaUi(root, store);
        store.UpdateDraft("foo foo foo foo");
        store.OpenEditorFind();
        store.SetEditorFindQuery("foo");
        Assert.Equal(4, store.EditorFindMatchCount.Value);
        store.FindNextEditorMatch();
        store.FindNextEditorMatch();
        store.FindNextEditorMatch();
        Assert.Equal(3, store.EditorFindIndex.Value);

        store.UpdateDraft("foo foo");
        Frames(root, 3);
        Assert.Equal(2, store.EditorFindMatchCount.Value);
        Assert.Equal(1, store.EditorFindIndex.Value);
        Assert.Equal(4, store.EditorMatchStart.Value);

        store.UpdateDraft("no matches here");
        Frames(root, 2);
        Assert.Equal(0, store.EditorFindMatchCount.Value);
        Assert.Equal(-1, store.EditorFindIndex.Value);
        Assert.Equal(-1, store.EditorMatchStart.Value);

        // 切换标签后在活动标签草稿上重新匹配。
        store.UpdateDraft("foo");
        Assert.Equal(1, store.EditorFindMatchCount.Value);
        Frames(root, 2);
        Assert.True(Click(root, TabForPath(root, "src/Auth/TokenGuard.cs")));
        Frames(root, 3);
        Assert.Equal("src/Auth/TokenGuard.cs", store.SelectedFilePath.Value);
        Assert.True(store.EditorFindOpen.Value);
        Assert.Equal(0, store.EditorFindMatchCount.Value);
        Assert.Equal(-1, store.EditorFindIndex.Value);
    }

    [Fact]
    public void ReplaceAll_OverLimitAndTooManyMatchesFailAtomically()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        var (root, store, _) = Mount(host, ["--tool", "files"]);
        OpenFile(root, store, "README.md");
        BeginEditViaUi(root, store);

        string block = new string('x', 100_000);
        string draft = string.Concat(Enumerable.Repeat(block, 10));
        store.UpdateDraft(draft);
        store.OpenEditorReplace();
        store.SetEditorFindQuery(block);
        store.SetEditorReplaceText(new string('y', 120_000));
        Frames(root, 2);
        Assert.Equal(10, store.EditorFindMatchCount.Value);

        Assert.False(store.ReplaceAllEditorMatches());
        Assert.Equal(draft, store.EditDraft.Value);
        Assert.False(store.IsSaving.Value);
        Assert.Contains("1 MB", store.EditorReplaceError.Value);
        Frames(root, 3);
        Assert.Contains("1 MB", TreeText(One(root, "files-find-bar")));
        Assert.False(store.EditorCanRedo.Value);

        string many = new string('a', 6000);
        store.UpdateDraft(many);
        store.SetEditorFindQuery("a");
        store.SetEditorReplaceText("b");
        Frames(root, 2);
        Assert.Equal(EditorSearch.DefaultMaxMatches, store.EditorFindMatchCount.Value);
        Assert.True(store.EditorFindTruncated.Value);
        Assert.False(store.ReplaceAllEditorMatches());
        Assert.Equal(many, store.EditDraft.Value);
        Assert.Contains(EditorSearch.DefaultMaxMatches.ToString(), store.EditorReplaceError.Value);
        Frames(root, 3);
        Assert.Contains("+", TreeText(One(root, "files-find-bar")));
    }

    [Fact]
    public async Task ConflictAndSaveGuards_BlockUndoRedoAndReplace_UntilResolved()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        var (root, store, _) = Mount(host, ["--tool", "files"]);
        OpenFile(root, store, "README.md");
        BeginEditViaUi(root, store);
        string original = store.EditDraft.Value;
        store.UpdateDraft("local draft");
        store.OpenEditorReplace();
        store.SetEditorFindQuery("local");
        store.SetEditorReplaceText("x");
        Assert.Equal(1, store.EditorFindMatchCount.Value);

        var write = await host.WriteWorkspaceFileAsync(@"C:\demo-workspace", "README.md", "external disk change", CancellationToken.None);
        Assert.True(write.Ok);
        Assert.False(await store.SaveEditAsync());
        Assert.NotNull(store.FileConflict.Value);
        Assert.Equal("local draft", store.EditDraft.Value);
        Frames(root, 2);
        Assert.False(store.EditorCanUndo.Value);
        Assert.False(store.EditorCanRedo.Value);
        Assert.False(store.UndoEditDraft());
        Assert.False(store.ReplaceCurrentEditorMatch());
        Assert.False(store.ReplaceAllEditorMatches());
        Assert.Equal("local draft", store.EditDraft.Value);
        Assert.False(CanReplaceInUi(root));

        store.CancelConflict();
        Frames(root, 2);
        Assert.True(store.EditorCanUndo.Value);
        Assert.True(store.UndoEditDraft());
        Assert.Equal(original, store.EditDraft.Value);
        Assert.False(store.IsDirty.Value);
    }

    static bool CanReplaceInUi(UIRoot root)
    {
        var btn = ByClass(root, "files-find-replace-current").SingleOrDefault();
        return btn is not null && !btn.Classes.Contains("is-disabled");
    }

    [Fact]
    public async Task PerTabHistory_Isolated_LifecycleResets_AndSurvivesSave()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        var (root, store, _) = Mount(host, ["--tool", "files"]);
        OpenFile(root, store, "README.md");
        OpenFile(root, store, "src/Auth/TokenGuard.cs");
        Assert.True(Click(root, TabForPath(root, "README.md")));
        Frames(root, 2);
        BeginEditViaUi(root, store);
        string readmeOriginal = store.EditDraft.Value;
        store.UpdateDraft("r1");
        store.UpdateDraft("r2");

        Assert.True(Click(root, TabForPath(root, "src/Auth/TokenGuard.cs")));
        Frames(root, 2);
        BeginEditViaUi(root, store);
        string tokenOriginal = store.EditDraft.Value;
        store.UpdateDraft("token edit");
        Assert.True(store.UndoEditDraft());
        Assert.Equal(tokenOriginal, store.EditDraft.Value);
        Assert.False(store.IsDirty.Value);
        Assert.True(store.RedoEditDraft());
        Assert.Equal("token edit", store.EditDraft.Value);
        store.CancelEdit();

        Assert.True(Click(root, TabForPath(root, "README.md")));
        Frames(root, 2);
        Assert.Equal("README.md", store.SelectedFilePath.Value);
        Assert.Equal("r2", store.EditDraft.Value);
        Assert.True(store.UndoEditDraft());
        Assert.Equal("r1", store.EditDraft.Value);
        Assert.True(store.UndoEditDraft());
        Assert.Equal(readmeOriginal, store.EditDraft.Value);
        Assert.False(store.IsDirty.Value);
        Assert.True(store.RedoEditDraft());
        Assert.Equal("r1", store.EditDraft.Value);

        // 保存后保留历史；撤销回到保存前的内容时重新变脏。
        Assert.True(await store.SaveEditAsync());
        Assert.False(store.IsDirty.Value);
        Assert.True(store.EditorCanUndo.Value);
        Assert.True(store.UndoEditDraft());
        Assert.Equal(readmeOriginal, store.EditDraft.Value);
        Assert.True(store.IsDirty.Value);
        Assert.True(store.RedoEditDraft());
        Assert.Equal("r1", store.EditDraft.Value);
        Assert.False(store.IsDirty.Value);

        // 放弃编辑并重新进入编辑后历史重置。
        store.CancelEdit();
        Assert.False(store.IsEditing.Value);
        Assert.False(store.EditorCanUndo.Value);
        Assert.False(store.UndoEditDraft());
        store.BeginEdit();
        Assert.False(store.EditorCanUndo.Value);
        Assert.False(store.UndoEditDraft());
        Assert.Equal("r1", store.EditDraft.Value);

        // 干净刷新导致外部重新加载，历史重置。
        store.UpdateDraft("r3");
        Assert.True(store.EditorCanUndo.Value);
        Assert.True(await store.SaveEditAsync());
        Assert.True(store.EditorCanUndo.Value);
        await store.RefreshWorkspaceFilesAsync();
        Frames(root, 2);
        Assert.False(store.EditorCanUndo.Value);
        Assert.False(store.EditorCanRedo.Value);
        Assert.False(store.UndoEditDraft());

        // 目录操作删除文件后关闭标签并清理历史。
        store.BeginEdit();
        store.UpdateDraft("deleted draft");
        Assert.True(store.EditorCanUndo.Value);
        Assert.True(await store.DeleteWorkspaceFileAsync("README.md"));
        Frames(root, 2);
        Assert.DoesNotContain(store.OpenFileTabs.Value, t => string.Equals(t.RelativePath, "README.md", StringComparison.OrdinalIgnoreCase));
        Assert.False(store.EditorCanUndo.Value);
        Assert.False(store.UndoEditDraft());
    }

    [Fact]
    public void FindAndReplaceInputs_KeepNativeCtrlZ_AndCtrlSSaveWorksFromInputs()
    {
        var host = new DemoHostServices("Headless", @"C:\demo-workspace");
        var (root, store, _) = Mount(host, ["--tool", "files"]);
        OpenFile(root, store, "README.md");
        BeginEditViaUi(root, store);
        TypeDraft(root, store, "alpha alpha");

        store.OpenEditorFind();
        Frames(root, 2);
        var findInput = Assert.IsType<InputElement>(One(root, "files-find-query"));
        TypeInto(root, findInput, "alpha");
        Assert.Equal(2, store.EditorFindMatchCount.Value);
        Assert.True(findInput.Focus());
        Frames(root, 2);

        PressKey(root, PhysicalKey.KeyZ, KeyModifiers.Control, "z");
        Assert.Equal("alpha alpha", store.EditDraft.Value);
        Assert.True(store.IsDirty.Value);

        PressKey(root, PhysicalKey.KeyS, KeyModifiers.Control, "s");
        WaitUntil(() => !store.IsSaving.Value && !store.IsDirty.Value);
        Assert.Equal("alpha alpha", store.SelectedFileContent.Value!.Text);

        // 替换输入内同样保留原生 Ctrl+Z，且 Ctrl+S 保存。
        store.OpenEditorReplace();
        Frames(root, 2);
        var replaceInput = Assert.IsType<InputElement>(One(root, "files-find-replace-input"));
        TypeInto(root, replaceInput, "beta");
        store.UpdateDraft("alpha gamma");
        Frames(root, 2);
        Assert.True(store.IsDirty.Value);
        Assert.True(replaceInput.Focus());
        Frames(root, 2);
        PressKey(root, PhysicalKey.KeyZ, KeyModifiers.Control, "z");
        Assert.Equal("alpha gamma", store.EditDraft.Value);
        PressKey(root, PhysicalKey.KeyS, KeyModifiers.Control, "s");
        WaitUntil(() => !store.IsDirty.Value && !store.IsSaving.Value);
        Assert.Equal("alpha gamma", store.SelectedFileContent.Value!.Text);
    }
}
