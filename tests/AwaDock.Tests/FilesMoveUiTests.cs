using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Pages;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI;
using AwAUI.Platform;
using AwAUI.Text.Testing;
using AwAUI.UI;
using Xunit;

namespace AwaDock.Tests;

public sealed class FilesMoveUiTests
{
    static (UIRoot Root, AppStore Store) Mount()
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, new DemoHostServices("Headless", @"C:\demo-workspace"));
        store.ApplyStartArgs(["--tool", "files"]);
        var pipeline = new RenderPipeline(new TestTextEngine()) { IncludeAppStyleSheets = true };
        pipeline.SetViewport(new Size(1400, 1600), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(new MainView { Store = store });
        Frames(root, 4);
        WaitUntil(() => store.WorkspaceFiles.Value.Count > 0 && ByClass(root, "files-tree").Count == 1);
        Frames(root, 3);
        return (root, store);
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

    static void Frames(UIRoot root, int count = 3)
    {
        for (int i = 0; i < count; i++) root.RunFrame();
    }

    static void WaitUntil(Func<bool> condition, int timeoutMs = 4000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            Thread.Sleep(10);
        Assert.True(condition(), "condition not met within timeout");
    }

    static bool Click(UIRoot root, Element el)
    {
        bool ok = root.Input.DispatchClick(el);
        Frames(root, 3);
        return ok;
    }

    static Element DirRow(UIRoot root, string path)
    {
        var row = ByClass(root, "files-dir-row").FirstOrDefault(r => string.Equals(r.GetAttribute("title"), path, StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(row);
        return row!;
    }

    static Element FileRow(UIRoot root, string path)
    {
        var row = ByClass(root, "files-row").FirstOrDefault(r => string.Equals(r.GetAttribute("title"), path, StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(row);
        return row!;
    }

    static RawPointerEvent Pointer(RawPointerEventType type, float x, float y, PointerButtons changed) =>
        new(type, PointerType.Mouse, 1, new Point(x, y),
            type == RawPointerEventType.Move ? PointerButtons.None : PointerButtons.Left,
            type is RawPointerEventType.Up or RawPointerEventType.Cancel ? PointerButtons.None : PointerButtons.Left,
            KeyModifiers.None, TimeSpan.Zero);

    static (float X, float Y) Center(Element el)
    {
        var r = el.GetBoundingClientRect();
        return ((float)(r.Left + r.Width / 2), (float)(r.Top + r.Height / 2));
    }

    static (float X, float Y) RowPoint(Element row)
    {
        var r = row.GetBoundingClientRect();
        return ((float)(r.Left + r.Width * 0.35), (float)(r.Top + r.Height / 2));
    }

    static void BeginDrag(UIRoot root, Element row, float dx = 9, float dy = 4)
    {
        var (sx, sy) = RowPoint(row);
        root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, sx, sy, PointerButtons.Left));
        Frames(root, 2);
        root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, sx + dx, sy + dy, PointerButtons.None));
        Frames(root, 3);
    }

    static void PointerMoveTo(UIRoot root, Element target)
    {
        var (x, y) = Center(target);
        root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, x, y, PointerButtons.None));
        Frames(root, 3);
    }

    static void PointerUpAt(UIRoot root, Element target)
    {
        var (x, y) = Center(target);
        root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, x, y, PointerButtons.None));
        Frames(root, 4);
    }

    static void PointerUp(UIRoot root, float x, float y)
    {
        root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, x, y, PointerButtons.None));
        Frames(root, 4);
    }

    static void PressEscape(UIRoot root)
    {
        var ev = new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Escape, KeyModifiers.None, false, 0, TimeSpan.Zero, "Escape");
        root.Input.DispatchKey(in ev, "Escape");
        Frames(root, 3);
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

    [Fact]
    public async Task DragFileRow_ToFolderAndRoot_MovesTreeTabPreviewAndShowsToast()
    {
        var (root, store) = Mount();
        try
        {
            Assert.True(Click(root, FileRow(root, "docs/design.md")));
            WaitUntil(() => store.SelectedFilePath.Value == "docs/design.md" && store.SelectedFileContent.Value is not null && !store.FileContentLoading.Value);
            Frames(root, 3);

            BeginDrag(root, FileRow(root, "docs/design.md"));
            Assert.Single(ByClass(root, "files-drag-ghost"));
            Assert.Contains("is-dragging", FileRow(root, "docs/design.md").Classes);
            Assert.Single(ByClass(root, "files-tree-root-drop"));
            Assert.Contains("design.md", TreeText(One(root, "files-drag-ghost")));

            var srcRow = DirRow(root, "src");
            PointerMoveTo(root, srcRow);
            Assert.Contains("is-drop-target", DirRow(root, "src").Classes);
            Assert.Contains("src", TreeText(One(root, "files-drag-ghost")));

            PointerUpAt(root, DirRow(root, "src"));
            WaitUntil(() => !store.FileOpBusy.Value && store.WorkspaceFiles.Value.Any(f => f.RelativePath == "src/design.md"));
            Frames(root, 4);

            Assert.Empty(ByClass(root, "files-drag-ghost"));
            Assert.Empty(ByClass(root, "files-tree-root-drop"));
            Assert.DoesNotContain(ByClass(root, "files-dir-row"), r => r.Classes.Contains("is-drop-target"));
            Assert.DoesNotContain(store.WorkspaceFiles.Value, f => f.RelativePath == "docs/design.md");
            Assert.Equal("src/design.md", store.SelectedFilePath.Value);
            Assert.Equal("src/design.md", store.SelectedFileContent.Value!.RelativePath);
            Assert.Equal("src/design.md", Assert.Single(store.OpenFileTabs.Value).RelativePath);
            Assert.Equal("src", store.SelectedFolderPath.Value);
            Assert.True(store.IsFolderExpanded("src"));
            Assert.Contains("已移动文件到 src/design.md", store.Toast.Value);
            Assert.Contains(ByClass(root, "files-row"), r => r.GetAttribute("title") == "src/design.md");
            Assert.DoesNotContain(ByClass(root, "files-row"), r => r.GetAttribute("title") == "docs/design.md");

            // 拖到根目录放置区域：移回根目录（折叠其他目录以保持行可见）
            store.CollapseAllFolders();
            store.ExpandFolder("src");
            Frames(root, 3);
            BeginDrag(root, FileRow(root, "src/design.md"));
            var rootDrop = One(root, "files-tree-root-drop");
            PointerMoveTo(root, rootDrop);
            Assert.Contains("is-drop-target", One(root, "files-tree-root-drop").Classes);
            PointerUpAt(root, One(root, "files-tree-root-drop"));
            WaitUntil(() => !store.FileOpBusy.Value && store.WorkspaceFiles.Value.Any(f => f.RelativePath == "design.md"));
            Frames(root, 4);

            Assert.Empty(ByClass(root, "files-drag-ghost"));
            Assert.Empty(ByClass(root, "files-tree-root-drop"));
            Assert.Equal("design.md", store.SelectedFilePath.Value);
            Assert.Equal("design.md", store.SelectedFileContent.Value!.RelativePath);
            Assert.Equal("design.md", Assert.Single(store.OpenFileTabs.Value).RelativePath);
            Assert.Equal(string.Empty, store.SelectedFolderPath.Value);
            Assert.Contains("已移动文件到 design.md", store.Toast.Value);
            Assert.Contains(ByClass(root, "files-row"), r => r.GetAttribute("title") == "design.md");
            Assert.DoesNotContain(ByClass(root, "files-row"), r => r.GetAttribute("title") == "src/design.md");
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public async Task DragFolderRow_ValidTargetMovesSubtree_InvalidSelfDescendantDoesNothing()
    {
        var (root, store) = Mount();
        try
        {
            // 折叠无关目录，保持拖拽测试目标行可见
            store.CollapseAllFolders();
            store.ExpandFolder("src");
            Frames(root, 3);

            // 拖到自身：无放置高亮，松手静默不移动
            BeginDrag(root, DirRow(root, "src"));
            PointerMoveTo(root, DirRow(root, "src"));
            Assert.DoesNotContain("is-drop-target", DirRow(root, "src").Classes);
            PointerUpAt(root, DirRow(root, "src"));
            Assert.Contains(store.WorkspaceFiles.Value, f => f.RelativePath == "src/Auth/TokenGuard.cs");
            Assert.Empty(ByClass(root, "files-drag-ghost"));
            Assert.Equal(string.Empty, store.Toast.Value);

            // 拖到自身后代：不显示放置高亮，松手静默不移动
            BeginDrag(root, DirRow(root, "src"));
            Assert.Contains("is-dragging", DirRow(root, "src").Classes);
            PointerMoveTo(root, DirRow(root, "src/Auth"));
            Assert.DoesNotContain("is-drop-target", DirRow(root, "src/Auth").Classes);
            PointerUpAt(root, DirRow(root, "src/Auth"));
            Frames(root, 4);
            Assert.Empty(ByClass(root, "files-drag-ghost"));
            Assert.Empty(ByClass(root, "files-tree-root-drop"));
            Assert.Contains(store.WorkspaceFiles.Value, f => f.RelativePath == "src/Auth/TokenGuard.cs");
            Assert.DoesNotContain(store.WorkspaceFiles.Value, f => f.RelativePath.StartsWith("src/Auth/src/", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(string.Empty, store.Toast.Value);

            // 文件夹拖到另一个目录：整棵子树同步移动并展开/选中
            BeginDrag(root, DirRow(root, "src/Auth"));
            PointerMoveTo(root, DirRow(root, "docs"));
            Assert.Contains("is-drop-target", DirRow(root, "docs").Classes);
            PointerUpAt(root, DirRow(root, "docs"));
            WaitUntil(() => !store.FileOpBusy.Value && store.WorkspaceFiles.Value.Any(f => f.RelativePath == "docs/Auth/TokenGuard.cs"));
            Frames(root, 4);

            Assert.Empty(ByClass(root, "files-drag-ghost"));
            Assert.DoesNotContain(store.WorkspaceFiles.Value, f => WorkspaceOperations.IsPathWithinOrEqual(f.RelativePath, "src/Auth"));
            Assert.Contains(store.WorkspaceFiles.Value, f => f.RelativePath == "docs/Auth/TokenClient.cs");
            Assert.Equal("docs/Auth", store.SelectedFolderPath.Value);
            Assert.True(store.IsFolderExpanded("docs/Auth"));
            Assert.True(store.IsFolderExpanded("docs"));
            Assert.Contains("已移动文件夹到 docs/Auth", store.Toast.Value);
            Assert.Contains(ByClass(root, "files-dir-row"), r => r.GetAttribute("title") == "docs/Auth");

            // 拖到根目录放置区
            store.CollapseAllFolders();
            store.ExpandFolder("docs");
            Frames(root, 3);
            BeginDrag(root, DirRow(root, "docs/Auth"));
            PointerMoveTo(root, One(root, "files-tree-root-drop"));
            Assert.Contains("is-drop-target", One(root, "files-tree-root-drop").Classes);
            PointerUpAt(root, One(root, "files-tree-root-drop"));
            WaitUntil(() => !store.FileOpBusy.Value && store.WorkspaceFiles.Value.Any(f => f.RelativePath == "Auth/TokenGuard.cs"));
            Frames(root, 4);
            Assert.Equal("Auth", store.SelectedFolderPath.Value);
            Assert.Contains(store.WorkspaceFiles.Value, f => f.RelativePath == "Auth/TokenGuard.cs");
            Assert.DoesNotContain(store.WorkspaceFiles.Value, f => f.RelativePath.StartsWith("docs/Auth/", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(ByClass(root, "files-dir-row"), r => r.GetAttribute("title") == "Auth");
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public async Task DragCancel_EscPointerCancelInvalidAreaAndClicks_WorkCleanly()
    {
        var (root, store) = Mount();
        try
        {
            // 拖到同一父目录：无高亮、松手静默不调用宿主
            BeginDrag(root, FileRow(root, "docs/design.md"));
            PointerMoveTo(root, DirRow(root, "docs"));
            Assert.DoesNotContain("is-drop-target", DirRow(root, "docs").Classes);
            PointerUpAt(root, DirRow(root, "docs"));
            Assert.Contains(store.WorkspaceFiles.Value, f => f.RelativePath == "docs/design.md");
            Assert.Equal(string.Empty, store.Toast.Value);
            Assert.Empty(ByClass(root, "files-drag-ghost"));

            // Esc 取消：不移动、不打开文件
            BeginDrag(root, FileRow(root, "docs/design.md"));
            PointerMoveTo(root, DirRow(root, "src"));
            Assert.Contains("is-drop-target", DirRow(root, "src").Classes);
            PressEscape(root);
            Assert.Empty(ByClass(root, "files-drag-ghost"));
            Assert.Empty(ByClass(root, "files-tree-root-drop"));
            Assert.DoesNotContain(ByClass(root, "files-dir-row"), r => r.Classes.Contains("is-drop-target"));
            var srcRow = DirRow(root, "src");
            PointerUpAt(root, srcRow);
            Frames(root, 3);
            Assert.Contains(store.WorkspaceFiles.Value, f => f.RelativePath == "docs/design.md");
            Assert.DoesNotContain(store.WorkspaceFiles.Value, f => f.RelativePath == "src/design.md");
            Assert.Equal(string.Empty, store.SelectedFilePath.Value);
            Assert.Equal(string.Empty, store.Toast.Value);

            // pointercancel 取消
            BeginDrag(root, FileRow(root, "docs/design.md"));
            PointerMoveTo(root, DirRow(root, "src"));
            var (cx, cy) = Center(DirRow(root, "src"));
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Cancel, cx, cy, PointerButtons.None));
            Frames(root, 4);
            Assert.Empty(ByClass(root, "files-drag-ghost"));
            Assert.Empty(ByClass(root, "files-tree-root-drop"));
            Assert.DoesNotContain(ByClass(root, "files-dir-row"), r => r.Classes.Contains("is-drop-target"));
            PointerUp(root, cx, cy);
            Assert.Contains(store.WorkspaceFiles.Value, f => f.RelativePath == "docs/design.md");
            Assert.Equal(string.Empty, store.Toast.Value);

            // 无效区域松手：静默清理，不打开文件
            BeginDrag(root, FileRow(root, "docs/design.md"));
            var headPoint = Center(One(root, "files-head"));
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Move, headPoint.X, headPoint.Y, PointerButtons.None));
            Frames(root, 3);
            Assert.Single(ByClass(root, "files-drag-ghost"));
            // 指针捕获后仍处于拖拽态；此处应无高亮
            Assert.DoesNotContain(ByClass(root, "files-dir-row"), r => r.Classes.Contains("is-drop-target"));
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, headPoint.X, headPoint.Y, PointerButtons.None));
            Frames(root, 4);
            Assert.Contains(store.WorkspaceFiles.Value, f => f.RelativePath == "docs/design.md");
            Assert.Equal(string.Empty, store.SelectedFilePath.Value);
            Assert.Equal(string.Empty, store.Toast.Value);

            // 普通点击仍能预览文件 / 展开折叠目录（指针按下抬起不越过阈值）
            var designRow = FileRow(root, "docs/design.md");
            var (sx, sy) = RowPoint(designRow);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Down, sx, sy, PointerButtons.Left));
            Frames(root, 2);
            root.Input.DispatchPointer(Pointer(RawPointerEventType.Up, sx, sy, PointerButtons.None));
            Frames(root, 4);
            WaitUntil(() => store.SelectedFilePath.Value == "docs/design.md" && store.SelectedFileContent.Value is not null && !store.FileContentLoading.Value);
            Frames(root, 3);
            Assert.Contains("工作区文件面板设计", store.SelectedFileContent.Value!.Text);

            bool wasExpanded = store.IsFolderExpanded("docs");
            Assert.True(Click(root, DirRow(root, "docs")));
            Assert.Equal(!wasExpanded, store.IsFolderExpanded("docs"));
            Assert.True(Click(root, DirRow(root, "docs")));
            Assert.Equal(wasExpanded, store.IsFolderExpanded("docs"));
        }
        finally
        {
            store.Dispose();
        }
    }

    [Fact]
    public async Task MovePicker_ButtonOpensFilterSelectConfirm_KeyboardEsc_AndErrors()
    {
        var (root, store) = Mount();
        try
        {
            // 文件行移动到…：默认未选目标时给出提示
            Assert.True(Click(root, Descendant(FileRow(root, "README.md"), "files-file-move")));
            var picker = One(root, "files-move-picker");
            Assert.Contains("README.md", TreeText(picker));
            Assert.Contains("工作区根目录", TreeText(picker));
            Assert.Contains("docs", TreeText(picker));
            Assert.True(Click(root, One(root, "files-move-confirm")));
            Assert.Contains("请先选择目标文件夹", TreeText(One(root, "files-move-picker")));
            Assert.Contains(store.WorkspaceFiles.Value, f => f.RelativePath == "README.md");

            // 筛选并选择 src/Auth 后确认
            TypeInto(root, One(root, "files-move-filter"), "src/Auth");
            var options = ByClass(root, "files-move-option");
            Assert.Single(options);
            Assert.Equal("src/Auth", options[0].GetAttribute("title"));
            Assert.True(Click(root, options[0]));
            Assert.Contains("is-selected", ByClass(root, "files-move-option")[0].Classes);
            Assert.True(Click(root, One(root, "files-move-confirm")));
            WaitUntil(() => !store.FileOpBusy.Value && store.WorkspaceFiles.Value.Any(f => f.RelativePath == "src/Auth/README.md"));
            Frames(root, 4);
            Assert.Empty(ByClass(root, "files-move-picker"));
            Assert.DoesNotContain(store.WorkspaceFiles.Value, f => f.RelativePath == "README.md");
            Assert.Contains("已移动文件到 src/Auth/README.md", store.Toast.Value);

            // 文件夹移动到…：排除自身与后代目录
            Assert.True(Click(root, Descendant(DirRow(root, "src"), "files-dir-move")));
            Assert.Single(ByClass(root, "files-move-picker"));
            var titles = ByClass(root, "files-move-option").Select(o => o.GetAttribute("title")).ToList();
            Assert.Contains("docs", titles);
            Assert.DoesNotContain("src", titles);
            Assert.DoesNotContain("src/Auth", titles);

            // 筛选无结果提示 + Esc 关闭
            TypeInto(root, One(root, "files-move-filter"), "zzz-no-such-folder");
            Assert.Empty(ByClass(root, "files-move-option"));
            Assert.Contains("没有匹配的文件夹", TreeText(One(root, "files-move-picker")));
            PressEscape(root);
            Assert.Empty(ByClass(root, "files-move-picker"));
            Assert.Equal(string.Empty, store.FileOpError.Value);

            // 冲突错误：docs/src 已存在时移动 src 到 docs
            Assert.True(await store.CreateWorkspaceFolderAsync("docs/src"));
            Frames(root, 3);
            Assert.True(Click(root, Descendant(DirRow(root, "src"), "files-dir-move")));
            var docsOption = ByClass(root, "files-move-option").First(o => string.Equals(o.GetAttribute("title"), "docs", StringComparison.OrdinalIgnoreCase));
            Assert.True(Click(root, docsOption));
            Assert.True(Click(root, One(root, "files-move-confirm")));
            WaitUntil(() => store.FileOpError.Value.Contains("已存在", StringComparison.Ordinal));
            Frames(root, 3);
            Assert.Single(ByClass(root, "files-move-picker"));
            Assert.Contains("已存在", TreeText(One(root, "files-op-error")));
            Assert.Contains(store.WorkspaceFiles.Value, f => f.RelativePath == "src/Auth/TokenGuard.cs");
            Assert.DoesNotContain(store.WorkspaceFiles.Value, f => f.RelativePath == "docs/src/Auth/TokenGuard.cs");
            Assert.True(Click(root, One(root, "files-op-cancel")));
            Assert.Empty(ByClass(root, "files-move-picker"));
            Assert.Equal(string.Empty, store.FileOpError.Value);
        }
        finally
        {
            store.Dispose();
        }
    }

    static Element Descendant(Element root, string cls) =>
        All(root).First(e => e.Classes.Contains(cls));
}
