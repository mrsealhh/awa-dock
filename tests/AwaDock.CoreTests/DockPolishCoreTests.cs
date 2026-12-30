using System;
using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

/// <summary>v2.8 dock polish: tool window kinds, legacy JSON compatibility and new localization keys.</summary>
public sealed class DockPolishCoreTests
{
    [Fact]
    public void WindowKind_AppendsNewTools_WithoutChangingExistingValues()
    {
        Assert.Equal(0, (int)WindowKind.Chat);
        Assert.Equal(1, (int)WindowKind.Git);
        Assert.Equal(2, (int)WindowKind.Changes);
        Assert.Equal(3, (int)WindowKind.Agents);
        Assert.Equal(4, (int)WindowKind.Usage);
        Assert.Equal(5, (int)WindowKind.Terminal);
        Assert.Equal(6, (int)WindowKind.Files);
        Assert.Equal(7, (int)WindowKind.Extensions);
        Assert.Equal(8, (int)WindowKind.Tools);
    }

    [Fact]
    public void ToolId_IsUnique_ForEveryWindowKind()
    {
        var kinds = Enum.GetValues<WindowKind>();
        var ids = kinds.Select(DockEngine.ToolId).ToArray();
        Assert.Equal(kinds.Length, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("tool:files", DockEngine.ToolId(WindowKind.Files));
        Assert.Equal("tool:extensions", DockEngine.ToolId(WindowKind.Extensions));
        Assert.Equal("tool:tools", DockEngine.ToolId(WindowKind.Tools));
    }

    [Theory]
    [InlineData(WindowKind.Files, "工作区文件", "blue")]
    [InlineData(WindowKind.Extensions, "扩展中心", "violet")]
    [InlineData(WindowKind.Tools, "工具索引", "teal")]
    public void OpenTool_OpensDeduplicatesAndFocuses_NewToolKinds(WindowKind kind, string title, string accent)
    {
        var s = DockEngine.OpenTool(DockState.Empty, kind, title, accent);
        string id = DockEngine.ToolId(kind);
        var win = s.Find(id);
        Assert.NotNull(win);
        Assert.Equal(kind, win!.Kind);
        Assert.True(win.Floating);
        Assert.Equal(id, s.ActiveId);

        // Opening the same tool again focuses it without duplicating windows.
        var second = DockEngine.OpenTool(s, kind, title, accent);
        Assert.Single(second.Windows);
        Assert.Equal(id, second.ActiveId);
        Assert.Same(s, DockEngine.Focus(second, id));
    }

    [Fact]
    public void LegacyNumericJson_DeserializesOldKinds_AndRemainsCompatible()
    {
        const string legacy = """
        {"layout":2,"colSplit":0.5,"rowSplit":0.5,"slots":["chat:a","tool:git"],"windows":[
        {"id":"chat:a","kind":0,"title":"A","accent":"blue","refId":"a","floating":false,"x":0,"y":0,"w":0.5,"h":1,"minimized":false,"slot":0,"z":1},
        {"id":"tool:git","kind":1,"title":"Git","accent":"orange","refId":"","floating":false,"x":0.5,"y":0,"w":0.5,"h":1,"minimized":false,"slot":1,"z":2},
        {"id":"tool:changes","kind":2,"title":"Changes","accent":"cyan","refId":"","floating":true,"x":0.1,"y":0.1,"w":0.5,"h":0.6,"minimized":false,"slot":-1,"z":3},
        {"id":"tool:agents","kind":3,"title":"Agents","accent":"pink","refId":"","floating":true,"x":0.2,"y":0.2,"w":0.5,"h":0.6,"minimized":false,"slot":-1,"z":4},
        {"id":"tool:usage","kind":4,"title":"Usage","accent":"indigo","refId":"","floating":true,"x":0.3,"y":0.3,"w":0.5,"h":0.6,"minimized":false,"slot":-1,"z":5},
        {"id":"tool:terminal","kind":5,"title":"Terminal","accent":"green","refId":"","floating":true,"x":0.4,"y":0.4,"w":0.5,"h":0.6,"minimized":false,"slot":-1,"z":6}
        ],"activeId":"chat:a","cascade":2}
        """;

        var state = DockJson.Deserialize(legacy);
        Assert.NotNull(state);
        Assert.Equal(WindowKind.Chat, state!.Find("chat:a")!.Kind);
        Assert.Equal(WindowKind.Git, state.Find("tool:git")!.Kind);
        Assert.Equal(WindowKind.Changes, state.Find("tool:changes")!.Kind);
        Assert.Equal(WindowKind.Agents, state.Find("tool:agents")!.Kind);
        Assert.Equal(WindowKind.Usage, state.Find("tool:usage")!.Kind);
        Assert.Equal(WindowKind.Terminal, state.Find("tool:terminal")!.Kind);
        Assert.Equal(6, state.Windows.Length);
        Assert.NotNull(state.Root);
    }

    [Theory]
    [InlineData(WindowKind.Files)]
    [InlineData(WindowKind.Extensions)]
    [InlineData(WindowKind.Tools)]
    public void NewWindowKinds_JsonRoundTrip(WindowKind kind)
    {
        var s = DockEngine.OpenTool(DockState.Empty, kind, kind.ToString(), "teal");
        string json = DockJson.Serialize(s);
        var back = DockJson.Deserialize(json);
        Assert.NotNull(back);
        var win = back!.Find(DockEngine.ToolId(kind));
        Assert.NotNull(win);
        Assert.Equal(kind, win!.Kind);
    }

    [Fact]
    public void LegacyLayoutWithoutRoot_DeserializesRepaired_WithoutThrowing()
    {
        const string old = """
        {"layout":3,"colSplit":0.2,"rowSplit":0.9,"slots":["chat:a","missing","chat:b"],"windows":[
        {"id":"chat:a","kind":0,"title":"A","accent":"blue","refId":"a","floating":false,"x":0,"y":0,"w":0.33,"h":1,"minimized":false,"slot":0,"z":1},
        {"id":"chat:b","kind":0,"title":"B","accent":"violet","refId":"b","floating":false,"x":0.33,"y":0,"w":0.33,"h":1,"minimized":false,"slot":2,"z":2}
        ],"activeId":"chat:b","cascade":0}
        """;
        var state = DockJson.Deserialize(old);
        Assert.NotNull(state);
        Assert.Equal(StageLayout.Columns3, state!.Layout);
        Assert.Equal("chat:a", state.Slots[0]);
        Assert.Null(state.Slots[1]);
        Assert.Equal("chat:b", state.Slots[2]);
        Assert.Equal("chat:b", state.ActiveId);
        Assert.NotNull(state.Root);
    }

    [Fact]
    public void Localization_NewDockPolishKeys_ExistInBothLanguages()
    {
        string[] keys =
        [
            "tool.tools",
            "dock.tools.title",
            "dock.drag.title",
            "window.tool.files",
            "window.tool.extensions",
            "window.tool.tools",
        ];
        foreach (string key in keys)
        {
            Assert.True(Localization.HasKey(key, Localization.ZhCn), "missing zh: " + key);
            Assert.True(Localization.HasKey(key, Localization.EnUs), "missing en: " + key);
            Assert.NotEqual(Localization.T(key, Localization.ZhCn), Localization.T(key, Localization.EnUs));
        }
        Assert.Equal("Workspace Files", Localization.T("window.tool.files", Localization.EnUs));
        Assert.Equal("Extensions", Localization.T("window.tool.extensions", Localization.EnUs));
        Assert.Equal("Tool Hub", Localization.T("window.tool.tools", Localization.EnUs));
    }
}
