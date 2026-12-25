using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using AwaDock.Core;
using AwaDock.Pages;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.Platform;
using AwAUI.UI;
using Xunit;

namespace AwaDock.Tests;

public sealed class SupportBundleTests
{
    // ---------------------------------------------------------------- headless helpers

    static (UIRoot Root, AppStore Store, MainView View) Mount(PreferencesStore? prefs = null, string[]? args = null)
    {
        var host = new DemoHostServices("Headless");
        var store = new AppStore { SkipDemoDelay = true };
        store.AttachPreferences(prefs, host);
        if (args is not null) store.ApplyStartArgs(args);
        var root = new UIRoot();
        var view = new MainView { Store = store };
        root.Mount(view);
        Frames(root, 3);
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

    static void OpenDiagnosticsTab(UIRoot root)
    {
        Assert.True(Click(root, One(root, "diag-tab")));
    }

    static void WaitForToast(AppStore store, UIRoot root, string contains, int timeoutMs = 2000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs && !store.Toast.Value.Contains(contains, StringComparison.Ordinal))
        {
            Thread.Sleep(15);
            root.RunFrame();
        }
        Assert.Contains(contains, store.Toast.Value);
    }

    // ---------------------------------------------------------------- support bundle UI

    [Fact]
    public void SupportBundleButton_OpensPreview_SwitchesJson_CopiesAndCloses()
    {
        var (root, store, _) = Mount(new MemoryPreferencesStore(), ["--bottom"]);
        OpenDiagnosticsTab(root);

        store.LogDiagnostic(LogLevel.Error, "agent",
            "登录失败 Authorization: Bearer fakeToken123456",
            "api_key=fakeKey123456 password=fakePass123456", "sess-1");
        store.ShowToast("普通提示", "ok");
        Frames(root, 3);
        int entryCount = store.DiagnosticEntries.Value.Count;
        Assert.True(entryCount >= 2);

        // 打开诊断包预览（默认 Markdown）
        Assert.Single(ByClass(root, "diag-support-btn"));
        Assert.True(Click(root, One(root, "diag-support-btn")));
        Assert.True(store.SupportBundleOpen.Value);
        Assert.Equal(AppStore.SupportBundleModeMarkdown, store.SupportBundleMode.Value);
        Assert.Single(ByClass(root, "diag-support-panel"));
        Assert.Empty(ByClass(root, "diag-preview"));
        Assert.Contains("诊断包预览", TreeText(root));
        Assert.Contains("已自动脱敏", TreeText(root));
        Assert.Contains("仅包含本机诊断摘要与最近日志", TreeText(root));
        Assert.Contains("is-active", One(root, "diag-support-tab-md").Classes);
        Assert.DoesNotContain("is-active", One(root, "diag-support-tab-json").Classes);

        string md = store.SupportBundlePreview.Value;
        Assert.Contains("# AwaDock 诊断包", md);
        Assert.Contains("## 元数据", md);
        Assert.Contains(AppStore.AppVersion, md);
        Assert.Contains("## 摘要", md);
        Assert.Contains("sessions.total", md);
        Assert.Contains("extensions.mcp", md);
        Assert.Contains("## 最近日志", md);
        Assert.Contains("登录失败", md);
        Assert.Contains("普通提示", md);
        Assert.DoesNotContain("fakeToken123456", md);
        Assert.DoesNotContain("fakeKey123456", md);
        Assert.DoesNotContain("fakePass123456", md);
        Assert.Contains("***", md);
        Assert.Contains(md, TreeText(One(root, "diag-support-preview")));

        // 错误提示状态（可恢复）
        store.SupportBundleError.Value = "模拟失败";
        Frames(root, 2);
        Assert.Contains("模拟失败", TreeText(One(root, "diag-support-error")));
        store.SupportBundleError.Value = string.Empty;
        Frames(root, 2);
        Assert.Empty(ByClass(root, "diag-support-error"));

        // 切到 JSON
        Assert.True(Click(root, One(root, "diag-support-tab-json")));
        Assert.Equal(AppStore.SupportBundleModeJson, store.SupportBundleMode.Value);
        Assert.Contains("is-active", One(root, "diag-support-tab-json").Classes);
        Assert.DoesNotContain("is-active", One(root, "diag-support-tab-md").Classes);
        string json = store.SupportBundlePreview.Value;
        Assert.DoesNotContain("fakeToken123456", json);
        Assert.DoesNotContain("fakeKey123456", json);
        Assert.DoesNotContain("fakePass123456", json);
        using (var doc = JsonDocument.Parse(json))
        {
            var r = doc.RootElement;
            Assert.Equal(1, r.GetProperty("version").GetInt32());
            Assert.Equal(AppStore.AppVersion, r.GetProperty("app").GetProperty("version").GetString());
            Assert.Equal(entryCount, r.GetProperty("counts").GetProperty("total").GetInt32());
            Assert.Equal(entryCount, r.GetProperty("entries").GetArrayLength());
            Assert.True(int.Parse(r.GetProperty("summary").GetProperty("sessions.total").GetString()!) >= 1);
            Assert.Contains(r.GetProperty("entries").EnumerateArray(),
                e => e.GetProperty("title").GetString()!.Contains("登录失败", StringComparison.Ordinal));
            Assert.Contains(r.GetProperty("problems").EnumerateArray(),
                e => e.GetProperty("level").GetString() == "error");
        }
        Assert.Contains("awadock-support-bundle.json", TreeText(root));

        // 切回 Markdown
        Assert.True(Click(root, One(root, "diag-support-tab-md")));
        Assert.Equal(AppStore.SupportBundleModeMarkdown, store.SupportBundleMode.Value);
        Assert.Contains("# AwaDock 诊断包", store.SupportBundlePreview.Value);

        // 复制：无头平台可能成功也可能不可用，两者都给出提示且不崩溃
        Assert.True(Click(root, One(root, "diag-support-copy")));
        WaitForToast(store, root, "复制");

        // 关闭后回到日志列表
        Assert.True(Click(root, One(root, "diag-support-close")));
        Assert.False(store.SupportBundleOpen.Value);
        Assert.Equal(string.Empty, store.SupportBundlePreview.Value);
        Assert.Empty(ByClass(root, "diag-support-panel"));
        Assert.NotEmpty(ByClass(root, "diag-row"));

        // 重新生成：包含新增日志
        store.LogDiagnostic(LogLevel.Warn, "agent", "新产生的警告日志");
        Frames(root, 3);
        Assert.True(Click(root, One(root, "diag-support-btn")));
        Assert.Contains("新产生的警告日志", store.SupportBundlePreview.Value);
        Assert.Contains("新产生的警告日志", TreeText(One(root, "diag-support-preview")));
    }

    [Fact]
    public void SupportBundleAndDiagnosticsExportPreview_AreMutuallyExclusive_AndExistingExportStillWorks()
    {
        var (root, store, _) = Mount(new MemoryPreferencesStore(), ["--bottom"]);
        OpenDiagnosticsTab(root);
        store.LogDiagnostic(LogLevel.Info, "toast", "测试日志", "detail-1");
        Frames(root, 3);

        // 原有导出预览仍正常
        Assert.True(Click(root, One(root, "diag-export-md")));
        Assert.Single(ByClass(root, "diag-preview"));
        Assert.Empty(ByClass(root, "diag-support-panel"));
        Assert.Contains("# AwaDock 诊断日志", One(root, "diag-code-text").TextContent);
        Assert.Contains("测试日志", One(root, "diag-code-text").TextContent);

        // 打开诊断包会关闭原有导出预览
        Assert.True(Click(root, One(root, "diag-support-btn")));
        Assert.Single(ByClass(root, "diag-support-panel"));
        Assert.Empty(ByClass(root, "diag-preview"));
        Assert.Equal(string.Empty, store.DiagnosticsPreviewText.Value);

        // 原有导出按钮会关闭诊断包
        Assert.True(Click(root, One(root, "diag-export-json")));
        Assert.False(store.SupportBundleOpen.Value);
        Assert.Empty(ByClass(root, "diag-support-panel"));
        Assert.Single(ByClass(root, "diag-preview"));
        string json = One(root, "diag-code-text").TextContent;
        using (var doc = JsonDocument.Parse(json))
        {
            Assert.Equal(1, doc.RootElement.GetProperty("version").GetInt32());
            Assert.Contains(doc.RootElement.GetProperty("entries").EnumerateArray(),
                e => e.GetProperty("title").GetString() == "测试日志");
        }
        Assert.True(Click(root, One(root, "diag-preview-close")));

        // 再次打开诊断包，然后清空：诊断包面板一并关闭
        Assert.True(Click(root, One(root, "diag-support-btn")));
        Assert.True(store.SupportBundleOpen.Value);
        Assert.True(Click(root, One(root, "diag-clear")));
        Assert.False(store.SupportBundleOpen.Value);
        Assert.Empty(store.DiagnosticEntries.Value);
        Assert.Empty(ByClass(root, "diag-support-panel"));
        Assert.Contains("暂无诊断日志", TreeText(root));
    }

    [Fact]
    public void Store_BuildSupportBundle_IsDeterministicWithFixedTimestamp_AndIncludesSummaryCounts()
    {
        var (root, store, _) = Mount(new MemoryPreferencesStore(), ["--bottom"]);
        OpenDiagnosticsTab(root);
        var s = store.NewSession();
        s.Archived.Value = true;
        int baseline = store.DiagnosticEntries.Value.Count;
        store.LogDiagnostic(LogLevel.Error, "agent", "错误A", "详情A");
        store.LogDiagnostic(LogLevel.Warn, "notify", "警告B");
        var fixedTime = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.FromHours(8));

        var input = store.BuildSupportBundleInput();
        Assert.Equal(AppStore.AppVersion, input.AppVersion);
        Assert.Contains(input.Summary!, kv => kv.Key == "sessions.total");
        Assert.Contains(input.Summary!, kv => kv.Key == "sessions.archived");
        Assert.Contains(input.Summary!, kv => kv.Key == "extensions.mcp");
        Assert.Contains(input.Summary!, kv => kv.Key == "toolhub.entries");
        Assert.Contains(input.Summary!, kv => kv.Key == "backends.total");
        Assert.Equal(baseline + 2, input.Entries!.Count);

        string md1 = store.BuildSupportBundleText("md", fixedTime);
        string md2 = store.BuildSupportBundleText("md", fixedTime);
        Assert.Equal(md1, md2);
        Assert.Contains("2026-12-24 12:00:00 +08:00", md1);
        Assert.Contains("错误A", md1);
        Assert.Contains("警告B", md1);

        string json1 = store.BuildSupportBundleText("json", fixedTime);
        string json2 = store.BuildSupportBundleText("json", fixedTime);
        Assert.Equal(json1, json2);
        using var doc = JsonDocument.Parse(json1);
        var rootEl = doc.RootElement;
        Assert.Equal("2026-12-24T12:00:00.0000000+08:00", rootEl.GetProperty("generatedAt").GetString());
        Assert.True(int.Parse(rootEl.GetProperty("summary").GetProperty("sessions.archived").GetString()!) >= 1);
        Assert.Equal(baseline + 2, rootEl.GetProperty("counts").GetProperty("total").GetInt32());
        var problems = rootEl.GetProperty("problems").EnumerateArray().ToList();
        Assert.Contains(problems, e => e.GetProperty("title").GetString() == "错误A");
        Assert.Contains(problems, e => e.GetProperty("title").GetString() == "警告B");
    }
}
