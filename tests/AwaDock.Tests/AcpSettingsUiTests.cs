using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AwaDock.Core;
using AwaDock.Pages;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.UI;
using Xunit;

namespace AwaDock.Tests;

public sealed class AcpSettingsUiTests
{
    static (UIRoot Root, AppStore Store) MountSettings()
    {
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(null, new DemoHostServices("Headless"));
        var root = new UIRoot();
        var view = new MainView { Store = store };
        root.Mount(view);
        root.RunFrame();
        root.RunFrame();
        store.OpenDialog("settings");
        for (int i = 0; i < 3; i++) root.RunFrame();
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

    [Fact]
    public void Settings_ShowsAcpConnectionSectionAndBackendDetails()
    {
        var (root, store) = MountSettings();
        Assert.Equal("settings", store.Dialog.Value);
        var text = TreeText(root.RootElement);

        Assert.Contains("工作区与 Agent 后端", text);
        Assert.Contains("ACP 协议连接", text);
        Assert.Contains("opencode acp", text);
        Assert.Contains("JSON-RPC 2.0 over stdio", text);
        Assert.Contains("流式文本与思考", text);
        Assert.Contains("claude-agent-acp", text);
        Assert.Contains("AWADOCK_LEGACY_CLI=1", text);
        Assert.Contains("浏览器端为离线演示", text);

        var acpRows = All(root.RootElement).Where(e => e.Classes.Contains("acp-info-row")).ToList();
        Assert.Equal(3, acpRows.Count);
    }
}
