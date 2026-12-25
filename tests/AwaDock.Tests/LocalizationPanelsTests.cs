using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AwaDock.Core;
using AwaDock.Pages;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.Platform;
using AwAUI.UI;
using Xunit;

namespace AwaDock.Tests;

public sealed class LocalizationPanelsTests
{
    static (UIRoot Root, AppStore Store, MainView View) Mount(string? lang = null, string[]? args = null)
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, new DemoHostServices("Headless"));
        if (args is not null) store.ApplyStartArgs(args);
        if (lang is not null) store.SetLanguage(lang);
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

    static string TreeText(UIRoot root)
    {
        var sb = new StringBuilder();
        void Walk(Element e)
        {
            if (e.IsTextNode || e.ElementChildren.Count == 0) sb.AppendLine(e.TextContent);
            foreach (var c in e.ElementChildren) Walk(c);
        }
        Walk(root.RootElement);
        return sb.ToString();
    }

    static bool Click(UIRoot root, Element el)
    {
        bool ok = root.Input.DispatchClick(el);
        Frames(root, 3);
        return ok;
    }

    static string En(string key) => Localization.T(key, Localization.EnUs);
    static string Zh(string key) => Localization.T(key, Localization.ZhCn);

    [Fact]
    public void FilesPanel_SwitchesEnglishAndChineseLive()
    {
        var (root, store, _) = Mount("en-US", ["--tool", "files"]);
        string text = TreeText(root);
        Assert.Contains(En("files.kicker"), text);
        Assert.Contains(En("files.new"), text);
        Assert.Contains(En("files.preview.title"), text);

        store.SetLanguage("zh-CN");
        Frames(root, 3);
        text = TreeText(root);
        Assert.Contains(Zh("files.kicker"), text);
        Assert.Contains(Zh("files.new"), text);
        Assert.Contains(Zh("files.preview.title"), text);
    }

    [Fact]
    public void GitPanel_RendersEnglishSectionLabels()
    {
        var (root, _, _) = Mount("en-US", ["--tool", "git"]);
        string text = TreeText(root);
        Assert.Contains(En("git.section.branches"), text);
        Assert.Contains(En("git.refresh"), text);
    }

    [Fact]
    public void TerminalAndDiagnosticsPanel_RenderEnglishTabsAndHeadings()
    {
        var (root, _, _) = Mount("en-US", ["--bottom"]);
        string text = TreeText(root);
        Assert.Contains(En("terminal.tab.terminal"), text);
        Assert.Contains(En("terminal.tab.diag"), text);

        var diagTab = ByClass(root, "diag-tab").Single();
        Assert.True(Click(root, diagTab));
        text = TreeText(root);
        Assert.Contains(En("diag.center"), text);
        Assert.Contains(En("diag.exportMd"), text);
        Assert.Contains(En("diag.exportJson"), text);
    }

    [Fact]
    public void SettingsProfilesPanel_RendersEnglishLabels()
    {
        var (root, _, _) = Mount("en-US", ["--settings"]);
        string text = TreeText(root);
        Assert.Contains(En("profiles.title"), text);
        Assert.Contains(En("profiles.defaults.title"), text);
    }

    [Fact]
    public void TimeTravelPanel_RendersEnglishLabelsWhenOpened()
    {
        var (root, store, _) = Mount("en-US");
        var toggle = ByClass(root, "tt-toggle").FirstOrDefault();
        Assert.NotNull(toggle);
        Assert.True(Click(root, toggle!));
        string text = TreeText(root);
        Assert.Contains(En("tt.title"), text);
        Assert.True(store.TimeTravelOpen.Value);
    }
}
