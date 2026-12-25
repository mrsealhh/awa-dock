using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class ToolHubTests
{
    static ToolEntry E(
        string id,
        string name,
        ToolKind kind = ToolKind.Local,
        string? title = null,
        string source = "",
        string description = "",
        string[]? tags = null,
        string schema = "") =>
        new(id, kind, name, title ?? name, source, description, tags ?? Array.Empty<string>(), schema, true);

    static McpProbeResult OkProbe(string server, string transport, params McpToolInfo[] tools) =>
        McpProtocol.CreateSuccess(server, transport, "2024-11-05", server + "-mcp", "1.0", tools, tools.Length, 0, 12, DateTimeOffset.Now);

    static ExtensionsSnapshot Snapshot(
        IReadOnlyList<McpServer>? servers = null,
        IReadOnlyList<ExtensionSkill>? skills = null,
        IReadOnlyList<ExtensionPlugin>? plugins = null) =>
        new("opencode.json", true,
            servers ?? Array.Empty<McpServer>(),
            skills ?? Array.Empty<ExtensionSkill>(),
            plugins ?? Array.Empty<ExtensionPlugin>(),
            string.Empty);

    // ---------------------------------------------------------------- index building

    [Fact]
    public void BuiltIns_AreCuratedAotSafeDescriptors()
    {
        Assert.InRange(ToolHub.BuiltInTools.Count, 6, 10);
        Assert.All(ToolHub.BuiltInTools, e =>
        {
            Assert.Equal(ToolKind.Local, e.Kind);
            Assert.StartsWith("local:", e.Id, StringComparison.Ordinal);
            Assert.NotEmpty(e.Name);
            Assert.NotEmpty(e.Title);
            Assert.NotEmpty(e.Description);
            Assert.NotEmpty(e.Source);
            Assert.NotEmpty(e.Tags);
            Assert.True(e.Enabled);
            Assert.Equal("local", e.KindKey);
        });
        Assert.Equal(ToolHub.BuiltInTools.Count, ToolHub.BuiltInTools.Select(e => e.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Contains(ToolHub.BuiltInTools, e => e.Name == "read_file");
        Assert.Contains(ToolHub.BuiltInTools, e => e.Name == "run_terminal");
    }

    [Fact]
    public void BuildIndex_CombinesSourcesDedupesSkipsFailedProbesAndSanitizes()
    {
        var extensions = Snapshot(
            servers: [new McpServer("ctx", "remote", Array.Empty<string>(), Array.Empty<KeyValuePair<string, string>>(), "https://example.com/mcp", Array.Empty<KeyValuePair<string, string>>(), true, "opencode.json")],
            skills:
            [
                new ExtensionSkill("code-review", "审查改动\u0001并给出建议\n第二行", ".opencode/skills/code-review/SKILL.md", "workspace", "body"),
                new ExtensionSkill("global-style", "全局风格", "~/.config/opencode/skills/global-style/SKILL.md", "global", "body"),
                new ExtensionSkill("   ", "空名称应跳过", ".opencode/skills/empty/SKILL.md", "workspace", "body"),
            ],
            plugins:
            [
                new ExtensionPlugin("opencode-gitlab", "opencode.json", true),
                new ExtensionPlugin("opencode-legacy", "opencode.json", false),
            ]);
        var probes = new List<McpProbeResult>
        {
            OkProbe("ctx", "remote",
                new McpToolInfo("resolve-library-id", "把库名解析为 ID\u0007并\t压缩空白", "{\"type\":\"object\",\"properties\":{\"libraryName\":{\"type\":\"string\"}}}"),
                new McpToolInfo("get-library-docs", new string('长', 400), "{\"type\":\"object\"}")),
            OkProbe("ctx", "remote", new McpToolInfo("resolve-library-id", "重复的工具应去重")),
            McpProtocol.CreateFailure("broken", "local", McpProbeStatus.Error, "boom", 1, DateTimeOffset.Now, tools: [new McpToolInfo("ghost_tool", "失败探测不收录")]),
            McpProtocol.DisabledResult("filesystem", "local", DateTimeOffset.Now),
            null!,
        };

        var index = ToolHub.BuildIndex(extensions, probes, includeBuiltIns: true, maxEntries: 500, maxDescriptionChars: 60);
        var ids = index.Select(e => e.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());

        Assert.Equal(ToolHub.BuiltInTools.Count, index.Count(e => e.Kind == ToolKind.Local));
        var mcp = index.Where(e => e.Kind == ToolKind.Mcp).ToList();
        Assert.Equal(2, mcp.Count);
        Assert.Equal(new[] { "mcp:ctx/resolve-library-id", "mcp:ctx/get-library-docs" }, mcp.Select(e => e.Id));
        Assert.Equal("ctx", mcp[0].Source);
        Assert.Contains("mcp", mcp[0].Tags);
        Assert.Contains("remote", mcp[0].Tags);
        Assert.DoesNotContain(mcp, e => e.Id.Contains("ghost", StringComparison.Ordinal));
        Assert.Equal("把库名解析为 ID 并 压缩空白", mcp[0].Description);
        Assert.DoesNotContain('\u0007', mcp[0].Description);

        var longDesc = mcp[1].Description;
        Assert.True(longDesc.Length <= 60);
        Assert.EndsWith("…", longDesc, StringComparison.Ordinal);
        Assert.True(mcp[0].SchemaPreview.Length <= ToolHub.MaxSchemaChars);
        Assert.Contains("libraryName", mcp[0].SchemaPreview);

        var skills = index.Where(e => e.Kind == ToolKind.Skill).ToList();
        Assert.Equal(2, skills.Count);
        var review = skills.Single(e => e.Name == "code-review");
        Assert.Equal("skill:code-review", review.Id);
        Assert.Equal(".opencode/skills/code-review/SKILL.md", review.Source);
        Assert.Contains("技能", review.Tags);
        Assert.Contains("工作区", review.Tags);
        Assert.DoesNotContain('\u0001', review.Description);
        Assert.NotEmpty(review.Description);
        Assert.True(review.Description.Length <= 60);
        var global = skills.Single(e => e.Name == "global-style");
        Assert.Contains("全局", global.Tags);
        Assert.Contains("技能", global.Tags);

        var plugins = index.Where(e => e.Kind == ToolKind.Plugin).ToList();
        Assert.Equal(2, plugins.Count);
        Assert.Equal("plugin:opencode-gitlab", plugins[0].Id);
        Assert.True(plugins[0].Enabled);
        Assert.Equal("已启用插件", plugins[0].Description);
        Assert.Contains("插件", plugins[0].Tags);
        Assert.False(plugins[1].Enabled);
        Assert.Equal("已停用插件", plugins[1].Description);

        var withoutBuiltIns = ToolHub.BuildIndex(extensions, Array.Empty<McpProbeResult>(), includeBuiltIns: false);
        Assert.Equal(4, withoutBuiltIns.Count);
        Assert.DoesNotContain(withoutBuiltIns, e => e.Kind == ToolKind.Local);

        // 纯内置也能在没有任何扩展 / 探测结果时工作
        var builtInsOnly = ToolHub.BuildIndex(null, null);
        Assert.Equal(ToolHub.BuiltInTools.Count, builtInsOnly.Count);
        Assert.All(builtInsOnly, e => Assert.Equal(ToolKind.Local, e.Kind));
    }

    [Fact]
    public void BuildIndex_RespectsEntryCapAndHardLimit()
    {
        var small = ToolHub.BuildIndex(null, null, includeBuiltIns: true, maxEntries: 4);
        Assert.Equal(4, small.Count);
        Assert.All(small, e => Assert.Equal(ToolKind.Local, e.Kind));

        var zeroFallsBackToDefault = ToolHub.BuildIndex(null, null, includeBuiltIns: true, maxEntries: 0);
        Assert.Equal(ToolHub.BuiltInTools.Count, zeroFallsBackToDefault.Count);

        var manyTools = new List<McpToolInfo>();
        for (int i = 0; i < 600; i++) manyTools.Add(new McpToolInfo("tool_" + i.ToString("000"), "desc " + i));
        // 绕过 McpProtocol 的单服务器 50 工具上限，直接构造 600 个工具验证工具索引总量硬上限 500。
        var bigProbe = new McpProbeResult("huge", "local", McpProbeStatus.Ok, "2024-11-05", "huge", "1.0", 600, manyTools, 0, string.Empty, 5, "12:00:00");
        var capped = ToolHub.BuildIndex(null, [bigProbe], includeBuiltIns: true);
        Assert.Equal(ToolHub.MaxIndexEntries, capped.Count);
        Assert.Equal(capped.Count, capped.Select(e => e.Id).Distinct(StringComparer.Ordinal).Count());

        var moreThanHardLimit = ToolHub.BuildIndex(null, [bigProbe], includeBuiltIns: false, maxEntries: 10_000);
        Assert.Equal(ToolHub.MaxIndexEntries, moreThanHardLimit.Count);
        Assert.Equal(ToolHub.MaxIndexEntries, ToolHub.BuildIndex(null, [bigProbe], includeBuiltIns: true).Count);

        // 描述长度下限 / 上限归一化
        var clipped = ToolHub.BuildIndex(Snapshot(skills: [new ExtensionSkill("s", new string('x', 2000), "a.md", "workspace", "")]), null, includeBuiltIns: false, maxDescriptionChars: 10);
        Assert.True(clipped[0].Description.Length >= ToolHub.MinDescriptionChars);

        // 探测结果中的服务器名 / 工具名清洗
        var dirty = McpProtocol.CreateSuccess(" bad\nserver\u0001name ", "remote", "1", "", "", [new McpToolInfo("tool\u0002name", "ok")], 1, 0, 0, DateTimeOffset.Now);
        var dirtyIndex = ToolHub.BuildIndex(null, [dirty], includeBuiltIns: false);
        Assert.Single(dirtyIndex);
        Assert.DoesNotContain('\n', dirtyIndex[0].Source);
        Assert.DoesNotContain('\u0001', dirtyIndex[0].Source);
        Assert.DoesNotContain('\u0002', dirtyIndex[0].Name);
        Assert.StartsWith("mcp:", dirtyIndex[0].Id, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- search ranking

    [Fact]
    public void Search_RanksExactThenPrefixThenSubstringThenSourceThenTagThenDescription()
    {
        var entries = new List<ToolEntry>
        {
            E("e1", "deploy"),
            E("e2", "deploy_tool"),
            E("e3", "auto_deploy_helper"),
            E("e4", "alpha", source: "deploy-server"),
            E("e5", "beta", tags: ["deploy"]),
            E("e6", "gamma", description: "can deploy things"),
            E("e7", "zeta", description: "nothing relevant"),
        };

        var results = ToolHub.Search(entries, "deploy");
        Assert.Equal(new[] { "e1", "e2", "e3", "e4", "e5", "e6" }, results.Select(r => r.Entry.Id));
        Assert.DoesNotContain(results, r => r.Entry.Id == "e7");
        Assert.True(results[0].Score > results[1].Score);
        Assert.True(results[1].Score > results[2].Score);
        Assert.True(results[2].Score > results[3].Score);
        Assert.True(results[3].Score > results[4].Score);
        Assert.True(results[4].Score > results[5].Score);
        Assert.Equal("name", results[0].MatchedFields[0]);
        Assert.Contains("source", results.Single(r => r.Entry.Id == "e4").MatchedFields);
        Assert.Contains("tag", results.Single(r => r.Entry.Id == "e5").MatchedFields);
        Assert.Contains("description", results.Single(r => r.Entry.Id == "e6").MatchedFields);
        Assert.All(results, r => Assert.Contains("deploy", r.MatchedTerms));

        // 大小写不敏感，结果稳定
        var upper = ToolHub.Search(entries, "  DEPLOY  ");
        Assert.Equal(results.Select(r => r.Entry.Id), upper.Select(r => r.Entry.Id));
        var again = ToolHub.Search(entries, "deploy");
        Assert.Equal(results.Select(r => (r.Entry.Id, r.Score)), again.Select(r => (r.Entry.Id, r.Score)));
    }

    [Fact]
    public void Search_TieBreaksDeterministicallyByKindThenNameThenId()
    {
        var entries = new List<ToolEntry>
        {
            E("z", "tool_b", ToolKind.Mcp),
            E("a", "tool_a", ToolKind.Mcp),
            E("s", "tool_c", ToolKind.Skill),
            E("p", "tool_a", ToolKind.Plugin),
        };
        var results = ToolHub.Search(entries, "tool");
        // 同为前缀命中：MCP 先于 Skill 先于 Plugin；同类内按名称、再按 Id。
        Assert.Equal(new[] { "a", "z", "s", "p" }, results.Select(r => r.Entry.Id));
    }

    [Fact]
    public void Search_MultiTermRequiresAtLeastOneTermAndBoostsAllTerms()
    {
        var entries = new List<ToolEntry>
        {
            E("a", "deploy_tool", description: "one shot"),
            E("b", "deploy", description: "tool for things"),
            E("c", "deploy_only", description: "only one term"),
            E("d", "unrelated", description: "nothing"),
        };
        var results = ToolHub.Search(entries, "deploy tool");
        Assert.Equal(new[] { "a", "b", "c" }, results.Select(r => r.Entry.Id));
        Assert.DoesNotContain(results, r => r.Entry.Id == "d");
        // 全词命中（a、b）高于只命中一个词的 c；c 仍因至少命中一个词而保留。
        Assert.True(results.Single(r => r.Entry.Id == "a").Score > results.Single(r => r.Entry.Id == "c").Score);
        Assert.True(results.Single(r => r.Entry.Id == "b").Score > results.Single(r => r.Entry.Id == "c").Score);
        var b = results.Single(r => r.Entry.Id == "b");
        Assert.Equal(new[] { "deploy", "tool" }, b.MatchedTerms);
        var c = results.Single(r => r.Entry.Id == "c");
        Assert.Equal(new[] { "deploy" }, c.MatchedTerms);
    }

    [Fact]
    public void Search_CompactMatchingBridgesSnakeKebabCamelCase()
    {
        var entries = new List<ToolEntry>
        {
            E("snake", "read_file"),
            E("kebab", "read-file"),
            E("camel", "readFile"),
            E("other", "write_file"),
        };
        var camelQuery = ToolHub.Search(entries, "readFile");
        Assert.Equal(new[] { "kebab", "camel", "snake" }, camelQuery.Select(r => r.Entry.Id));
        Assert.DoesNotContain(camelQuery, r => r.Entry.Id == "other");
        Assert.All(camelQuery, r => Assert.Equal(180, r.Score));

        var spaced = ToolHub.Search(entries, "read file");
        Assert.Equal(new[] { "kebab", "camel", "snake", "other" }, spaced.Select(r => r.Entry.Id));
        Assert.All(spaced.Take(3), r => Assert.Equal(270, r.Score));
        Assert.Equal(75, spaced[3].Score); // write_file 只命中 file 一个词

        var hyphen = ToolHub.Search(entries, "resolve-library-id");
        Assert.Empty(hyphen);

        var libEntries = new List<ToolEntry>
        {
            E("lib", "resolveLibraryId"),
            E("lib2", "resolve_library_id"),
        };
        var libResults = ToolHub.Search(libEntries, "resolve-library-id");
        Assert.Equal(2, libResults.Count);
        Assert.All(libResults, r => Assert.True(r.Score >= 120));
    }

    [Fact]
    public void Search_SupportsCjkSubstringQueries()
    {
        var entries = new List<ToolEntry>
        {
            E("read", "read_file", title: "读取工作区文件", source: "AwaDock 内置", description: "读取文件内容并处理编码", tags: ["文件", "内置"]),
            E("term", "run_terminal", title: "运行终端命令", source: "AwaDock 内置", description: "执行命令并流式返回输出"),
            E("tagged", "tagged_tool", title: "普通工具", source: "local", description: "普通描述", tags: ["独特标签"]),
        };
        var results = ToolHub.Search(entries, "文件");
        Assert.Equal("read", Assert.Single(results).Entry.Id);
        Assert.Contains("title", results[0].MatchedFields);

        var byDesc = ToolHub.Search(entries, "流式返回");
        Assert.Equal("term", Assert.Single(byDesc).Entry.Id);
        Assert.Contains("description", byDesc[0].MatchedFields);

        var byTag = ToolHub.Search(entries, "独特");
        Assert.Equal("tagged", Assert.Single(byTag).Entry.Id);
        Assert.Contains("tag", byTag[0].MatchedFields);

        Assert.Empty(ToolHub.Search(entries, "完全不存在的词"));
    }

    [Fact]
    public void Search_FiltersByKindAndHonorsLimitClamping()
    {
        var entries = new List<ToolEntry>
        {
            E("m1", "tool_mcp", ToolKind.Mcp),
            E("s1", "tool_skill", ToolKind.Skill),
            E("p1", "tool_plugin", ToolKind.Plugin),
            E("l1", "tool_local", ToolKind.Local),
        };
        Assert.Equal(new[] { "m1" }, ToolHub.Search(entries, "tool", ToolKind.Mcp).Select(r => r.Entry.Id));
        Assert.Equal(new[] { "p1" }, ToolHub.Search(entries, "tool", ToolKind.Plugin).Select(r => r.Entry.Id));
        Assert.Equal("l1", Assert.Single(ToolHub.Search(entries, "tool", ToolKind.Local)).Entry.Id);
        Assert.Equal(4, ToolHub.Search(entries, "tool", null).Count);
        Assert.Equal(2, ToolHub.Search(entries, "tool", null, limit: 2).Count);
        Assert.Single(ToolHub.Search(entries, "tool", ToolKind.Skill, limit: 0));
        Assert.Single(ToolHub.Search(entries, "tool", ToolKind.Skill, limit: -5));

        var many = new List<ToolEntry>();
        for (int i = 0; i < 130; i++) many.Add(E("id" + i.ToString("000"), "match_" + i.ToString("000")));
        Assert.Equal(ToolHub.DefaultSearchLimit, ToolHub.Search(many, "match", limit: 0).Count);
        Assert.Equal(ToolHub.SearchLimitMax, ToolHub.Search(many, "match", limit: 10_000).Count);
        Assert.Equal(10, ToolHub.Search(many, "match", limit: 10).Count);
        Assert.Empty(ToolHub.Search(null, "match"));
        Assert.Empty(ToolHub.Search(Array.Empty<ToolEntry>(), "match"));
    }

    [Fact]
    public void Search_EmptyQueryReturnsPinnedFirstThenDeterministicOrder()
    {
        var entries = new List<ToolEntry>
        {
            E("b", "beta", ToolKind.Plugin),
            E("a", "alpha", ToolKind.Mcp),
            E("c", "gamma", ToolKind.Mcp),
            E("d", "delta", ToolKind.Skill),
        };
        var pinned = new[] { "d", "c", "not-in-index" };
        var results = ToolHub.Search(entries, "", null, pinned);
        // 已固定：d、c（保持固定顺序）；其余按类别（MCP 先于 Plugin）再按名称：a、b
        Assert.Equal(new[] { "d", "c", "a", "b" }, results.Select(r => r.Entry.Id));
        Assert.All(results, r => Assert.Equal(0, r.Score));
        Assert.All(results, r => Assert.Empty(r.MatchedTerms));

        var whitespace = ToolHub.Search(entries, "   \t\n ", null, pinned);
        Assert.Equal(results.Select(r => r.Entry.Id), whitespace.Select(r => r.Entry.Id));

        var onlySkills = ToolHub.Search(entries, "", ToolKind.Skill, pinned);
        Assert.Equal(new[] { "d" }, onlySkills.Select(r => r.Entry.Id));

        var onlyPlugins = ToolHub.Search(entries, "", ToolKind.Plugin, pinned);
        Assert.Equal(new[] { "b" }, onlyPlugins.Select(r => r.Entry.Id));

        var limited = ToolHub.Search(entries, "", null, pinned, limit: 2);
        Assert.Equal(new[] { "d", "c" }, limited.Select(r => r.Entry.Id));

        // 长查询不会异常
        var longQuery = ToolHub.Search(entries, new string('x', 5000));
        Assert.Empty(longQuery);
    }

    // ---------------------------------------------------------------- pins & budget

    [Fact]
    public void TogglePin_AddsRemovesAndRejectsOverBudget()
    {
        var first = ToolHub.TogglePin(Array.Empty<string>(), "local:files.read", 2);
        Assert.True(first.Ok);
        Assert.True(first.IsPinned);
        Assert.Equal(new[] { "local:files.read" }, first.Pinned);

        var second = ToolHub.TogglePin(first.Pinned, " skill:code-review ", 2);
        Assert.True(second.Ok);
        Assert.True(second.IsPinned);
        Assert.Equal(new[] { "local:files.read", "skill:code-review" }, second.Pinned);

        var rejected = ToolHub.TogglePin(second.Pinned, "plugin:opencode-gitlab", 2);
        Assert.False(rejected.Ok);
        Assert.False(rejected.IsPinned);
        Assert.Equal(2, rejected.Pinned.Count);
        Assert.Contains("预算上限", rejected.Message);
        Assert.Contains("2", rejected.Message);

        // 提高预算后可以继续固定
        var more = ToolHub.TogglePin(rejected.Pinned, "plugin:opencode-gitlab", 3);
        Assert.True(more.Ok);
        Assert.Equal(3, more.Pinned.Count);

        // 取消固定
        var removed = ToolHub.TogglePin(more.Pinned, "skill:code-review", 3);
        Assert.True(removed.Ok);
        Assert.False(removed.IsPinned);
        Assert.Equal(new[] { "local:files.read", "plugin:opencode-gitlab" }, removed.Pinned);
        var repinned = ToolHub.TogglePin(removed.Pinned, "skill:code-review", 3);
        Assert.True(repinned.Ok);
        Assert.True(repinned.IsPinned);
        Assert.Equal(new[] { "local:files.read", "plugin:opencode-gitlab", "skill:code-review" }, repinned.Pinned);

        // 重复项 / 空白清洗
        var normalized = ToolHub.NormalizePinned(new[] { " a ", "a", "", "  ", "b", "c" }, 2);
        Assert.Equal(new[] { "a", "b" }, normalized);
        Assert.True(ToolHub.IsPinned(normalized, "a"));
        Assert.False(ToolHub.IsPinned(normalized, "c"));
        Assert.False(ToolHub.IsPinned(normalized, " "));
        Assert.Empty(ToolHub.NormalizePinned(null, 3));

        // 空 Id 拒绝
        var bad = ToolHub.TogglePin(first.Pinned, "   ", 2);
        Assert.False(bad.Ok);
        Assert.Equal(first.Pinned, bad.Pinned);

        // 预算边界归一化
        Assert.Equal(ToolHub.MinActiveTools, ToolHub.NormalizeBudget(-10));
        Assert.Equal(ToolHub.MinActiveTools, ToolHub.NormalizeBudget(0));
        Assert.Equal(ToolHub.MaxActiveToolsLimit, ToolHub.NormalizeBudget(999));
        var clamped = ToolHub.TogglePin(new[] { "a", "b" }, "c", 0);
        Assert.False(clamped.Ok);
        Assert.Equal(new[] { "a" }, clamped.Pinned);
    }

    [Fact]
    public void RequestBudget_ClampsToLimitsAndRefusesBelowPinnedCount()
    {
        var pinned = new[] { "a", "b", "c" };
        var refused = ToolHub.RequestBudget(5, pinned, 2);
        Assert.False(refused.Ok);
        Assert.Equal(5, refused.MaxActive);
        Assert.Contains("3", refused.Message);
        Assert.Contains("不能低于", refused.Message);

        var same = ToolHub.RequestBudget(5, pinned, 5);
        Assert.True(same.Ok);
        Assert.Equal(5, same.MaxActive);
        Assert.Equal(string.Empty, same.Message);

        var raised = ToolHub.RequestBudget(5, pinned, 8);
        Assert.True(raised.Ok);
        Assert.Equal(8, raised.MaxActive);
        Assert.Contains("8", raised.Message);

        var high = ToolHub.RequestBudget(8, pinned, 99);
        Assert.True(high.Ok);
        Assert.Equal(ToolHub.MaxActiveToolsLimit, high.MaxActive);

        var floor = ToolHub.RequestBudget(8, pinned, -3);
        Assert.False(floor.Ok);
        Assert.Equal(8, floor.MaxActive);
        Assert.Equal(ToolHub.MinActiveTools, ToolHub.NormalizeBudget(-3));

        var emptyPinsFloor = ToolHub.RequestBudget(8, Array.Empty<string>(), 0);
        Assert.True(emptyPinsFloor.Ok);
        Assert.Equal(ToolHub.MinActiveTools, emptyPinsFloor.MaxActive);
    }

    // ---------------------------------------------------------------- manifest

    [Fact]
    public void ManifestMarkdown_ExportsOnlyPinnedToolsWithGuidanceSchemaAndStaleNote()
    {
        var entries = new List<ToolEntry>
        {
            E("mcp:ctx/resolve", "resolve-library-id", ToolKind.Mcp, "解析库 ID", "ctx", "把库名解析为 Context7 兼容的 library ID", ["mcp", "remote"], "{\"type\":\"object\"}"),
            E("skill:code-review", "code-review", ToolKind.Skill, "代码审查", ".opencode/skills/code-review/SKILL.md", "审查当前改动并给出建议", ["skill", "技能"]),
            E("plugin:opencode-gitlab", "opencode-gitlab", ToolKind.Plugin, "opencode-gitlab", "opencode.json", "已启用插件", ["plugin", "插件"]),
            E("local:files.read", "read_file", ToolKind.Local, "读取工作区文件", "AwaDock 内置", "读取工作区文件", ["local", "内置"]),
        };
        var pinned = new[] { "mcp:ctx/resolve", "skill:code-review", "stale:removed" };
        string md = ToolHub.BuildManifestMarkdown(entries, pinned, new ToolHubBudget(12, 24_000, 240));

        Assert.StartsWith("# AwaDock 工具索引清单", md, StringComparison.Ordinal);
        Assert.Contains("tool_search", md);
        Assert.Contains("固定工具：2/12", md);
        Assert.Contains("索引总量：4", md);
        Assert.Contains("估算 Token：~", md);
        Assert.Contains("resolve-library-id", md);
        Assert.Contains("mcp:ctx/resolve", md);
        Assert.Contains("MCP", md);
        Assert.Contains("ctx", md);
        Assert.Contains("把库名解析为 Context7 兼容的 library ID", md);
        Assert.Contains("Schema 摘要", md);
        Assert.Contains("{\"type\":\"object\"}", md);
        Assert.Contains("代码审查", md);
        Assert.Contains("skill:code-review", md);
        // 未固定的工具不进入清单
        Assert.DoesNotContain("opencode-gitlab", md);
        Assert.DoesNotContain("读取工作区文件", md);
        // 过期固定项单独提示
        Assert.Contains("未在索引中的固定项", md);
        Assert.Contains("stale:removed", md);

        string emptyPinned = ToolHub.BuildManifestMarkdown(entries, Array.Empty<string>());
        Assert.Contains("固定工具：0/12", emptyPinned);
        Assert.Contains("尚未固定任何工具", emptyPinned);
        Assert.Contains("tool_search", emptyPinned);
        Assert.DoesNotContain("resolve-library-id", emptyPinned);
        Assert.DoesNotContain("读取工作区文件", emptyPinned);

        string emptyIndex = ToolHub.BuildManifestMarkdown(null, null);
        Assert.Contains("索引总量：0", emptyIndex);
        Assert.Contains("尚未固定任何工具", emptyIndex);
    }

    [Fact]
    public void ManifestMarkdown_EscapesBackticksAndTruncatesToBudget()
    {
        var entries = new List<ToolEntry>
        {
            E("odd", "bad`name", title: "bad`title", source: "src`one", description: "desc with `backtick` and | pipe", tags: ["tag`x"]),
        };
        string md = ToolHub.BuildManifestMarkdown(entries, new[] { "odd" }, new ToolHubBudget(12, 24_000, 240));
        Assert.DoesNotContain("`bad`title`", md);
        Assert.Contains("bad'title", md);
        Assert.Contains("bad'name", md);
        Assert.Contains("src'one", md);
        Assert.Contains("tag'x", md);
        Assert.Contains("desc with `backtick` and | pipe", md);

        var many = new List<ToolEntry>();
        var pins = new List<string>();
        for (int i = 0; i < 10; i++)
        {
            string id = "mcp:s" + i + "/tool" + i;
            many.Add(E(id, "tool" + i, ToolKind.Mcp, "工具 " + i, "s" + i, new string('长', 300), ["mcp"], "{\"type\":\"object\"}"));
            pins.Add(id);
        }
        var budget = new ToolHubBudget(12, 600, 240);
        string clipped = ToolHub.BuildManifestMarkdown(many, pins, budget);
        Assert.True(clipped.Length <= budget.MaxManifestChars, "clipped length=" + clipped.Length);
        Assert.Contains("已按清单上限截断", clipped);
        Assert.StartsWith("# AwaDock 工具索引清单", clipped, StringComparison.Ordinal);

        var tiny = new ToolHubBudget(12, 10, 240).Normalize();
        Assert.Equal(ToolHub.MinManifestChars, tiny.MaxManifestChars);

        // 描述裁剪长度生效
        var longEntry = E("long", "long_tool", description: "HEAD-" + new string('x', 300) + "-TAIL");
        string descClipped = ToolHub.BuildManifestMarkdown([longEntry], new[] { "long" }, new ToolHubBudget(12, 24_000, 40));
        Assert.Contains("HEAD-", descClipped);
        Assert.DoesNotContain("-TAIL", descClipped);
    }

    [Fact]
    public void ManifestJson_IsValidJsonWithBudgetAndEscapesContent()
    {
        var entries = new List<ToolEntry>
        {
            E("mcp:ctx/resolve", "resolve-library-id", ToolKind.Mcp, "解析库 ID", "ctx", "描述含 \"引号\"、反斜杠 \\ 与\n换行", ["mcp", "remote"], "{\"type\":\"object\",\"properties\":{\"libraryName\":{\"type\":\"string\"},\"topic\":{\"type\":\"string\"}}}"),
            E("skill:code-review", "code-review", ToolKind.Skill, "代码审查", ".opencode/skills/code-review/SKILL.md", "审查当前改动", ["skill"]),
            E("local:files.read", "read_file", ToolKind.Local, "读取工作区文件", "AwaDock 内置", "读取文件", ["local"]),
        };
        var pinned = new[] { "mcp:ctx/resolve", "skill:code-review", "stale:old" };
        string json = ToolHub.BuildManifestJson(entries, pinned, new ToolHubBudget(7, 24_000, 240));
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        Assert.Equal("awadock-tool-hub", root.GetProperty("name").GetString());
        Assert.Contains("tool_search", root.GetProperty("guidance").GetString());
        var budget = root.GetProperty("budget");
        Assert.Equal(7, budget.GetProperty("maxActiveTools").GetInt32());
        Assert.Equal(24_000, budget.GetProperty("maxManifestChars").GetInt32());
        Assert.Equal(240, budget.GetProperty("maxDescriptionChars").GetInt32());
        Assert.Equal(2, budget.GetProperty("activeTools").GetInt32());
        Assert.Equal(3, budget.GetProperty("totalIndexed").GetInt32());
        Assert.Equal(0, budget.GetProperty("omittedByBudget").GetInt32());
        Assert.True(budget.GetProperty("estimatedTokens").GetInt32() > 0);

        var tools = root.GetProperty("tools");
        Assert.Equal(2, tools.GetArrayLength());
        var first = tools[0];
        Assert.Equal("mcp:ctx/resolve", first.GetProperty("id").GetString());
        Assert.Equal("mcp", first.GetProperty("kind").GetString());
        Assert.Equal("MCP", first.GetProperty("kindLabel").GetString());
        Assert.Equal("resolve-library-id", first.GetProperty("name").GetString());
        Assert.Equal("解析库 ID", first.GetProperty("title").GetString());
        Assert.Equal("ctx", first.GetProperty("source").GetString());
        string desc = first.GetProperty("description").GetString()!;
        Assert.Contains("\"引号\"", desc);
        Assert.Contains("\\", desc);
        Assert.Contains("换行", desc);
        Assert.DoesNotContain("\n", desc);
        Assert.Equal(2, first.GetProperty("tags").GetArrayLength());
        Assert.True(first.GetProperty("schemaPreview").GetString()!.Length <= ToolHub.ManifestSchemaChars);
        var stale = root.GetProperty("stalePins");
        Assert.Equal(1, stale.GetArrayLength());
        Assert.Equal("stale:old", stale[0].GetString());

        string emptyJson = ToolHub.BuildManifestJson(entries, Array.Empty<string>());
        using var emptyDoc = JsonDocument.Parse(emptyJson);
        Assert.Equal(0, emptyDoc.RootElement.GetProperty("tools").GetArrayLength());
        Assert.Equal(0, emptyDoc.RootElement.GetProperty("budget").GetProperty("activeTools").GetInt32());
        Assert.Contains("tool_search", emptyDoc.RootElement.GetProperty("guidance").GetString());
        Assert.False(emptyDoc.RootElement.TryGetProperty("stalePins", out _));

        // 控制字符经清洗后再序列化
        string dirtyJson = ToolHub.BuildManifestJson([E("dirty", "tool", description: "a\u0001b\u0007c")], new[] { "dirty" });
        using var dirtyDoc = JsonDocument.Parse(dirtyJson);
        string dirtyDesc = dirtyDoc.RootElement.GetProperty("tools")[0].GetProperty("description").GetString()!;
        Assert.DoesNotContain('\u0001', dirtyDesc);
        Assert.DoesNotContain('\u0007', dirtyDesc);
        Assert.Equal("a b c", dirtyDesc);
    }

    [Fact]
    public void ManifestJson_ClipsByDroppingToolsAndStaysValidUnderTinyBudget()
    {
        var many = new List<ToolEntry>();
        var pins = new List<string>();
        for (int i = 0; i < 12; i++)
        {
            string id = "mcp:server" + i + "/tool_" + i;
            many.Add(E(id, "tool_" + i, ToolKind.Mcp, "工具 " + i, "server" + i, new string('长', 240), ["mcp", "tag"], "{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"string\"},\"b\":{\"type\":\"string\"}}}"));
            pins.Add(id);
        }
        var budget = new ToolHubBudget(12, 900, 240);
        string json = ToolHub.BuildManifestJson(many, pins, budget);
        Assert.True(json.Length <= budget.MaxManifestChars, "json length=" + json.Length);
        using (var doc = JsonDocument.Parse(json))
        {
            var b = doc.RootElement.GetProperty("budget");
            int included = b.GetProperty("activeTools").GetInt32();
            int omitted = b.GetProperty("omittedByBudget").GetInt32();
            Assert.True(omitted > 0);
            Assert.Equal(pins.Count, included + omitted);
            Assert.Equal(included, doc.RootElement.GetProperty("tools").GetArrayLength());
            Assert.True(b.GetProperty("estimatedTokens").GetInt32() > 0);
        }

        // 极小预算 + 大量过期固定项：仍返回不超过上限的合法 JSON，并统计被预算移除的固定工具
        var tinyBudget = new ToolHubBudget(50, 1, 40);
        Assert.Equal(ToolHub.MinManifestChars, tinyBudget.Normalize().MaxManifestChars);
        var mixedPins = Enumerable.Range(0, 50)
            .Select(i => i < 12 ? "mcp:server" + i + "/tool_" + i : "stale:long-pinned-tool-identifier-" + i)
            .ToArray();
        string tiny = ToolHub.BuildManifestJson(many, mixedPins, tinyBudget);
        Assert.True(tiny.Length <= ToolHub.MinManifestChars, "tiny length=" + tiny.Length);
        using var tinyDoc = JsonDocument.Parse(tiny);
        Assert.Equal(1, tinyDoc.RootElement.GetProperty("version").GetInt32());
        Assert.True(tinyDoc.RootElement.GetProperty("budget").GetProperty("omittedByBudget").GetInt32() > 0);
        Assert.Equal(0, tinyDoc.RootElement.GetProperty("tools").GetArrayLength());

        // 仅有过期固定项时不会崩溃，仍返回合法 JSON
        var staleOnly = Enumerable.Range(0, 50).Select(i => "stale:long-pinned-tool-identifier-" + i).ToArray();
        string staleOnlyJson = ToolHub.BuildManifestJson(many, staleOnly, tinyBudget);
        Assert.True(staleOnlyJson.Length <= ToolHub.MinManifestChars);
        using var staleDoc = JsonDocument.Parse(staleOnlyJson);
        Assert.Equal(1, staleDoc.RootElement.GetProperty("version").GetInt32());

        // 自定义预算下描述裁剪生效
        string clippedDesc = ToolHub.BuildManifestJson([E("long", "long_tool", description: "HEAD-" + new string('x', 300) + "-TAIL")], new[] { "long" }, new ToolHubBudget(12, 24_000, 40));
        using var cd = JsonDocument.Parse(clippedDesc);
        string d = cd.RootElement.GetProperty("tools")[0].GetProperty("description").GetString()!;
        Assert.Contains("HEAD-", d);
        Assert.DoesNotContain("-TAIL", d);
    }

    [Fact]
    public void SearchToolSpec_DefinesDeferredToolSearchFunction()
    {
        string json = ToolHub.BuildSearchToolSpecJson(new ToolHubBudget(7));
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("function", root.GetProperty("type").GetString());
        var fn = root.GetProperty("function");
        Assert.Equal("tool_search", fn.GetProperty("name").GetString());
        Assert.Contains("7", fn.GetProperty("description").GetString());
        Assert.Contains("延迟", fn.GetProperty("description").GetString());
        var parameters = fn.GetProperty("parameters");
        Assert.Equal("object", parameters.GetProperty("type").GetString());
        var props = parameters.GetProperty("properties");
        Assert.Equal("string", props.GetProperty("query").GetProperty("type").GetString());
        var kind = props.GetProperty("kind");
        Assert.Equal("string", kind.GetProperty("type").GetString());
        var allowed = kind.GetProperty("enum").EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Equal(new[] { "all", "mcp", "skill", "plugin", "local" }, allowed);
        var limit = props.GetProperty("limit");
        Assert.Equal("integer", limit.GetProperty("type").GetString());
        Assert.Equal(1, limit.GetProperty("minimum").GetInt32());
        Assert.Equal(ToolHub.SearchLimitMax, limit.GetProperty("maximum").GetInt32());
        Assert.Equal(ToolHub.DefaultSearchLimit, limit.GetProperty("default").GetInt32());
        Assert.Equal(new[] { "query" }, parameters.GetProperty("required").EnumerateArray().Select(x => x.GetString()).ToArray());
        Assert.False(parameters.GetProperty("additionalProperties").GetBoolean());

        string defaults = ToolHub.BuildSearchToolSpecJson(null);
        using var d2 = JsonDocument.Parse(defaults);
        Assert.Contains(ToolHub.DefaultMaxActive.ToString(), d2.RootElement.GetProperty("function").GetProperty("description").GetString());
    }

    [Fact]
    public void ActiveCountAndStalePins_ReflectOnlyExistingEntries()
    {
        var entries = new List<ToolEntry> { E("a", "alpha"), E("b", "beta") };
        var pinned = new[] { "a", "ghost", "b", "ghost2" };
        Assert.Equal(2, ToolHub.CountActive(entries, pinned));
        Assert.Equal(new[] { "ghost", "ghost2" }, ToolHub.StalePins(entries, pinned));
        Assert.Equal(0, ToolHub.CountActive(null, pinned));
        Assert.Empty(ToolHub.StalePins(entries, Array.Empty<string>()));
        Assert.Equal(4, ToolHub.StalePins(entries, pinned).Count + ToolHub.CountActive(entries, pinned));

        var summary = ToolHub.Summarize(entries, pinned, new ToolHubBudget(3, 1000, 100), 401);
        Assert.Equal(2, summary.ActiveCount);
        Assert.Equal(3, summary.Budget);
        Assert.Equal(2, summary.Total);
        Assert.Equal(101, summary.EstimatedTokens);
        Assert.Equal(401, summary.ManifestChars);
        var emptySummary = ToolHub.Summarize(null, null, null, -5);
        Assert.Equal(0, emptySummary.ActiveCount);
        Assert.Equal(ToolHub.DefaultMaxActive, emptySummary.Budget);
        Assert.Equal(0, emptySummary.Total);
        Assert.Equal(0, emptySummary.EstimatedTokens);
        Assert.Equal(0, emptySummary.ManifestChars);
    }

    // ---------------------------------------------------------------- token estimate / preferences

    [Fact]
    public void EstimateTokens_UsesCeilingCharsOverFourAndIsDeterministic()
    {
        Assert.Equal(0, ToolHub.EstimateTokens(null));
        Assert.Equal(0, ToolHub.EstimateTokens(""));
        Assert.Equal(0, ToolHub.EstimateTokensFromChars(-5));
        Assert.Equal(0, ToolHub.EstimateTokensFromChars(0));
        Assert.Equal(1, ToolHub.EstimateTokensFromChars(1));
        Assert.Equal(1, ToolHub.EstimateTokensFromChars(4));
        Assert.Equal(2, ToolHub.EstimateTokensFromChars(5));
        Assert.Equal(2, ToolHub.EstimateTokensFromChars(8));
        Assert.Equal(100, ToolHub.EstimateTokensFromChars(400));
        Assert.Equal(101, ToolHub.EstimateTokensFromChars(401));
        string text = new string('a', 401);
        Assert.Equal(101, ToolHub.EstimateTokens(text));
        Assert.Equal(ToolHub.EstimateTokensFromChars(text.Length), ToolHub.EstimateTokens(text));
        Assert.Equal(ToolHub.EstimateTokens(text), ToolHub.EstimateTokens(text));
        for (int n = 0; n <= 64; n++)
        {
            int v = ToolHub.EstimateTokensFromChars(n);
            Assert.Equal((n + 3) / 4, v);
            Assert.True(v >= ToolHub.EstimateTokensFromChars(n - 1));
        }
    }

    [Fact]
    public void PreferencesCodec_RoundTripsAndToleratesCorruptInput()
    {
        var prefs = new ToolHubPreferences
        {
            Pinned = new List<string> { "local:files.read", "skill:code-review", "local:files.read", "  ", "mcp:ctx/tool" },
            MaxActiveTools = 8,
        };
        string json = ToolHubPreferencesCodec.Serialize(prefs);
        Assert.Contains("\"version\":1", json);
        Assert.Contains("\"maxActiveTools\":8", json);
        var parsed = ToolHubPreferencesCodec.Parse(json);
        Assert.Equal(ToolHubPreferencesCodec.CurrentVersion, parsed.Version);
        Assert.Equal(8, parsed.MaxActiveTools);
        Assert.Equal(new[] { "local:files.read", "skill:code-review", "mcp:ctx/tool" }, parsed.Pinned);

        // 归一化：去重 / 空白 / 预算裁剪 / 预算范围
        var overflow = new ToolHubPreferences { Pinned = new List<string> { "a", "b", "c", "d" }, MaxActiveTools = 500 };
        var normalized = overflow.Normalize();
        Assert.Equal(ToolHub.MaxActiveToolsLimit, normalized.MaxActiveTools);
        Assert.Equal(4, normalized.Pinned.Count); // 4 <= 50
        var tiny = new ToolHubPreferences { Pinned = new List<string> { "a", "b", "c" }, MaxActiveTools = -1 }.Normalize();
        Assert.Equal(ToolHub.MinActiveTools, tiny.MaxActiveTools);
        Assert.Equal(new[] { "a" }, tiny.Pinned);

        // 非法输入回退默认值，不抛异常
        foreach (string? bad in new[] { null, "", "   ", "not json", "[]", "123", "{\"pinned\":", "null" })
        {
            var fallback = ToolHubPreferencesCodec.Parse(bad);
            Assert.Equal(ToolHub.DefaultMaxActive, fallback.MaxActiveTools);
            Assert.Empty(fallback.Pinned);
            Assert.Equal(ToolHubPreferencesCodec.CurrentVersion, fallback.Version);
        }

        // 字段类型错误 / 越界：尽量容错
        var badTypes = ToolHubPreferencesCodec.Parse("{\"version\":99,\"maxActiveTools\":\"oops\",\"pinned\":{\"x\":1}}");
        Assert.Equal(ToolHubPreferencesCodec.CurrentVersion, badTypes.Version);
        Assert.Equal(ToolHub.DefaultMaxActive, badTypes.MaxActiveTools);
        Assert.Empty(badTypes.Pinned);

        var mixed = ToolHubPreferencesCodec.Parse("{\"version\":1,\"maxActiveTools\":1000,\"pinned\":[\"a\",1,null,\"a\",\"b\",\"c\"]}");
        Assert.Equal(ToolHub.MaxActiveToolsLimit, mixed.MaxActiveTools);
        Assert.Equal(new[] { "a", "b", "c" }, mixed.Pinned);

        var outOfRange = ToolHubPreferencesCodec.Parse("{\"version\":1,\"maxActiveTools\":0,\"pinned\":[\"a\",\"b\"]}");
        Assert.Equal(ToolHub.MinActiveTools, outOfRange.MaxActiveTools);
        Assert.Equal(new[] { "a" }, outOfRange.Pinned);

        // 序列化 null 产出合法默认 JSON
        string defaultsJson = ToolHubPreferencesCodec.Serialize(null);
        var defaults = ToolHubPreferencesCodec.Parse(defaultsJson);
        Assert.Equal(ToolHub.DefaultMaxActive, defaults.MaxActiveTools);
        Assert.Empty(defaults.Pinned);
    }

    // ---------------------------------------------------------------- kind helpers

    [Fact]
    public void KindHelpers_NormalizeFiltersAndLabels()
    {
        Assert.Equal("mcp", ToolHub.KindKey(ToolKind.Mcp));
        Assert.Equal("skill", ToolHub.KindKey(ToolKind.Skill));
        Assert.Equal("plugin", ToolHub.KindKey(ToolKind.Plugin));
        Assert.Equal("local", ToolHub.KindKey(ToolKind.Local));
        Assert.Equal("MCP", ToolHub.KindLabel(ToolKind.Mcp));
        Assert.Equal("技能", ToolHub.KindLabel(ToolKind.Skill));
        Assert.Equal("插件", ToolHub.KindLabel(ToolKind.Plugin));
        Assert.Equal("内置", ToolHub.KindLabel(ToolKind.Local));
        Assert.Equal("all", ToolHub.NormalizeKindFilter(null));
        Assert.Equal("all", ToolHub.NormalizeKindFilter("unknown"));
        Assert.Equal("mcp", ToolHub.NormalizeKindFilter(" MCP "));
        Assert.Equal("skill", ToolHub.NormalizeKindFilter("skills"));
        Assert.Equal("plugin", ToolHub.NormalizeKindFilter("Plugins"));
        Assert.Equal("local", ToolHub.NormalizeKindFilter("builtin"));
        Assert.Null(ToolHub.KindForFilter("all"));
        Assert.Null(ToolHub.KindForFilter("bogus"));
        Assert.Equal(ToolKind.Mcp, ToolHub.KindForFilter("mcp"));
        Assert.Equal(ToolKind.Skill, ToolHub.KindForFilter("skill"));
        Assert.Equal(ToolKind.Plugin, ToolHub.KindForFilter("plugin"));
        Assert.Equal(ToolKind.Local, ToolHub.KindForFilter("local"));
    }
}
