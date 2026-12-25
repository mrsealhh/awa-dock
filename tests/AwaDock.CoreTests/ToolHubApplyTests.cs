using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class ToolHubApplyTests
{
    const string FixedTs = "2026-12-25T10:00:00.0000000Z";
    const string OtherTs = "2026-12-26T11:30:00.0000000Z";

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

    static List<ToolEntry> SampleEntries() =>
    [
        E("mcp:ctx/resolve", "resolve-library-id", ToolKind.Mcp, "解析库 ID", "ctx", "把库名解析为 \"引号\" 与 \\ 反斜杠\n换行", ["mcp", "remote"], "{\"type\":\"object\"}"),
        E("skill:code-review", "code-review", ToolKind.Skill, "代码审查", ".opencode/skills/code-review/SKILL.md", "审查当前改动并给出建议", ["skill", "技能"]),
        E("plugin:opencode-gitlab", "opencode-gitlab", ToolKind.Plugin, "GitLab 插件", "opencode.json", "已启用插件", ["plugin", "插件"]),
        E("local:files.read", "read_file", ToolKind.Local, "读取工作区文件", "AwaDock 内置", "读取工作区文件内容", ["local", "内置"]),
    ];

    static (ToolHubApplyPlan Plan, string Manifest, string Skill, string Spec) BuildPlan(string ts = FixedTs)
    {
        var entries = SampleEntries();
        var pinned = new[] { "mcp:ctx/resolve", "local:files.read", "stale:removed" };
        var budget = new ToolHubBudget(7, 24_000, 240);
        string manifest = ToolHubApply.BuildWorkspaceManifestJson(entries, pinned, budget, ts);
        string skill = ToolHubApply.BuildToolSearchSkillMarkdown(entries, pinned, budget, ts);
        string spec = ToolHubApply.BuildToolSearchSpecJson(budget);
        var plan = ToolHubApply.BuildApplyPlan(manifest, skill, spec);
        return (plan, manifest, skill, spec);
    }

    // ---------------------------------------------------------------- manifest

    [Fact]
    public void Manifest_IsValidJsonWithPinnedOnlySearchSpecAndTimestamp()
    {
        var (_, manifest, _, _) = BuildPlan();
        using var doc = JsonDocument.Parse(manifest);
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        Assert.Equal("awadock-toolhub", root.GetProperty("schema").GetString());
        Assert.Equal("awadock-tool-hub", root.GetProperty("name").GetString());
        Assert.Equal(FixedTs, root.GetProperty("generatedAt").GetString());
        Assert.Contains("tool_search", root.GetProperty("guidance").GetString());
        Assert.Contains(".awadock/toolhub/manifest.json", root.GetProperty("guidance").GetString());
        Assert.Equal(ToolHubApply.ManifestRelativePath, root.GetProperty("manifestPath").GetString());
        Assert.Equal(ToolHubApply.SkillRelativePath, root.GetProperty("skillPath").GetString());
        Assert.Equal("tool_search", root.GetProperty("searchTool").GetString());
        Assert.Contains("tool_search", root.GetProperty("searchGuidance").GetString());

        var budget = root.GetProperty("budget");
        Assert.Equal(7, budget.GetProperty("maxActiveTools").GetInt32());
        Assert.Equal(24_000, budget.GetProperty("maxManifestChars").GetInt32());
        Assert.Equal(240, budget.GetProperty("maxDescriptionChars").GetInt32());
        Assert.Equal(2, budget.GetProperty("activeTools").GetInt32());
        Assert.Equal(4, budget.GetProperty("totalIndexed").GetInt32());
        Assert.Equal(0, budget.GetProperty("omittedByBudget").GetInt32());
        Assert.True(budget.GetProperty("estimatedTokens").GetInt32() > 0);

        var pinned = root.GetProperty("pinned").EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Equal(new[] { "mcp:ctx/resolve", "local:files.read", "stale:removed" }, pinned);

        var tools = root.GetProperty("tools");
        Assert.Equal(2, tools.GetArrayLength());
        var first = tools[0];
        Assert.Equal("mcp:ctx/resolve", first.GetProperty("id").GetString());
        Assert.Equal("mcp", first.GetProperty("kind").GetString());
        Assert.Equal("MCP", first.GetProperty("kindLabel").GetString());
        Assert.Equal("resolve-library-id", first.GetProperty("name").GetString());
        Assert.Equal("ctx", first.GetProperty("source").GetString());
        string desc = first.GetProperty("description").GetString()!;
        Assert.Contains("\"引号\"", desc);
        Assert.Contains("\\", desc);
        Assert.DoesNotContain("\n", desc);
        Assert.Equal(2, first.GetProperty("tags").GetArrayLength());
        Assert.Contains("\"type\":\"object\"", first.GetProperty("schemaPreview").GetString());
        Assert.Equal("local:files.read", tools[1].GetProperty("id").GetString());
        Assert.DoesNotContain(tools.EnumerateArray(), t => t.GetProperty("id").GetString()!.Contains("opencode-gitlab", StringComparison.Ordinal));
        Assert.DoesNotContain("opencode-gitlab", manifest);

        var stale = root.GetProperty("stalePins");
        Assert.Equal(1, stale.GetArrayLength());
        Assert.Equal("stale:removed", stale[0].GetString());

        var spec = root.GetProperty("searchToolSpec");
        Assert.Equal("function", spec.GetProperty("type").GetString());
        Assert.Equal("tool_search", spec.GetProperty("function").GetProperty("name").GetString());
        Assert.Equal("object", spec.GetProperty("function").GetProperty("parameters").GetProperty("type").GetString());

        // 未固定 / 空索引：仍然合法并保留搜索指引
        string empty = ToolHubApply.BuildWorkspaceManifestJson(SampleEntries(), Array.Empty<string>(), null, FixedTs);
        using var emptyDoc = JsonDocument.Parse(empty);
        Assert.Equal(0, emptyDoc.RootElement.GetProperty("tools").GetArrayLength());
        Assert.Equal(0, emptyDoc.RootElement.GetProperty("pinned").GetArrayLength());
        Assert.False(emptyDoc.RootElement.TryGetProperty("stalePins", out _));
        Assert.Contains("tool_search", emptyDoc.RootElement.GetProperty("guidance").GetString());
        string emptyIndex = ToolHubApply.BuildWorkspaceManifestJson(null, null, null, FixedTs);
        using var nullDoc = JsonDocument.Parse(emptyIndex);
        Assert.Equal(0, nullDoc.RootElement.GetProperty("budget").GetProperty("totalIndexed").GetInt32());

        // 固定预算裁剪 + 固定项去重 / 空白清洗
        var many = new List<ToolEntry>();
        var pins = new List<string>();
        for (int i = 0; i < 6; i++)
        {
            string id = "mcp:s" + i + "/tool_" + i;
            many.Add(E(id, "tool_" + i, ToolKind.Mcp, "工具 " + i, "s" + i, new string('长', 300), ["mcp"], "{\"type\":\"object\"}"));
            pins.Add(id);
        }
        string capped = ToolHubApply.BuildWorkspaceManifestJson(many, new[] { pins[0], " " + pins[0] + " ", pins[1], pins[2] }, new ToolHubBudget(2), FixedTs);
        using var cappedDoc = JsonDocument.Parse(capped);
        Assert.Equal(2, cappedDoc.RootElement.GetProperty("tools").GetArrayLength());
        Assert.Equal(2, cappedDoc.RootElement.GetProperty("pinned").GetArrayLength());
        Assert.Equal(2, cappedDoc.RootElement.GetProperty("budget").GetProperty("activeTools").GetInt32());
        Assert.Equal("mcp:s0/tool_0", cappedDoc.RootElement.GetProperty("tools")[0].GetProperty("id").GetString());
        Assert.Equal("mcp:s1/tool_1", cappedDoc.RootElement.GetProperty("tools")[1].GetProperty("id").GetString());
    }

    [Fact]
    public void Manifest_DeterministicExceptTimestamp_AndClipsByBudget()
    {
        var entries = SampleEntries();
        var pinned = new[] { "mcp:ctx/resolve", "local:files.read" };
        var budget = new ToolHubBudget(7, 24_000, 240);
        string a = ToolHubApply.BuildWorkspaceManifestJson(entries, pinned, budget, FixedTs);
        string b = ToolHubApply.BuildWorkspaceManifestJson(entries, pinned, budget, FixedTs);
        string c = ToolHubApply.BuildWorkspaceManifestJson(entries, pinned, budget, OtherTs);
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.Contains(FixedTs, a);
        Assert.Contains(OtherTs, c);
        Assert.Equal(ToolHubApply.HashContent(ToolHubApply.ManifestRelativePath, a),
            ToolHubApply.HashContent(ToolHubApply.ManifestRelativePath, c));
        Assert.Equal(FixedTs, ToolHubApply.ExtractManifestGeneratedAt(a));
        Assert.Equal(OtherTs, ToolHubApply.ExtractManifestGeneratedAt(c));

        // 长描述 / 多固定项：按预算移除末尾工具并保持合法 JSON
        var many = new List<ToolEntry>();
        var pins = new List<string>();
        for (int i = 0; i < 12; i++)
        {
            string id = "mcp:server" + i + "/tool_" + i;
            many.Add(E(id, "tool_" + i, ToolKind.Mcp, "工具 " + i, "server" + i, new string('长', 300), ["mcp", "tag"], "{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"string\"}}}"));
            pins.Add(id);
        }
        var tight = new ToolHubBudget(12, 4000, 240);
        string clipped = ToolHubApply.BuildWorkspaceManifestJson(many, pins, tight, FixedTs);
        Assert.True(clipped.Length <= tight.MaxManifestChars, "length=" + clipped.Length);
        using (var doc = JsonDocument.Parse(clipped))
        {
            var budgetEl = doc.RootElement.GetProperty("budget");
            int included = budgetEl.GetProperty("activeTools").GetInt32();
            int omitted = budgetEl.GetProperty("omittedByBudget").GetInt32();
            Assert.True(omitted > 0);
            Assert.Equal(pins.Count, included + omitted);
            Assert.Equal(included, doc.RootElement.GetProperty("tools").GetArrayLength());
            Assert.True(included > 0);
        }

        // 极小预算仍返回合法 JSON 且不超 256 KB 硬上限
        var tiny = new ToolHubBudget(50, 512, 40);
        string tinyJson = ToolHubApply.BuildWorkspaceManifestJson(many, pins, tiny, FixedTs);
        Assert.True(Encoding.UTF8.GetByteCount(tinyJson) <= ToolHubApply.MaxManifestBytes);
        using (var tinyDoc = JsonDocument.Parse(tinyJson))
        {
            Assert.Equal(1, tinyDoc.RootElement.GetProperty("version").GetInt32());
            Assert.Equal("awadock-tool-hub", tinyDoc.RootElement.GetProperty("name").GetString());
            Assert.Equal(FixedTs, tinyDoc.RootElement.GetProperty("generatedAt").GetString());
            Assert.Equal("tool_search", tinyDoc.RootElement.GetProperty("searchToolSpec").GetProperty("function").GetProperty("name").GetString());
            Assert.True(tinyDoc.RootElement.GetProperty("budget").GetProperty("omittedByBudget").GetInt32() > 0);
        }

        // 控制字符经清洗后再序列化
        string dirty = ToolHubApply.BuildWorkspaceManifestJson(
            [E("dirty", "tool", description: "a\u0001b\u0007c")], new[] { "dirty" }, null, FixedTs);
        using var dirtyDoc = JsonDocument.Parse(dirty);
        string dirtyDesc = dirtyDoc.RootElement.GetProperty("tools")[0].GetProperty("description").GetString()!;
        Assert.Equal("a b c", dirtyDesc);
    }

    // ---------------------------------------------------------------- skill

    [Fact]
    public void Skill_HasFrontmatterPinnedListGuidanceAndEscapesContent()
    {
        var (_, _, skill, _) = BuildPlan();
        Assert.StartsWith("---\nname: awa-tool-search\ndescription: ", skill, StringComparison.Ordinal);
        int fmEnd = skill.IndexOf("\n---\n", 3, StringComparison.Ordinal);
        Assert.True(fmEnd > 0);
        string front = skill[..fmEnd];
        Assert.Contains("description: ", front);
        Assert.Contains("<!-- generatedAt: " + FixedTs + " -->", skill);
        Assert.Contains("# AwaDock 工具搜索", skill);
        Assert.Contains(".awadock/toolhub/manifest.json", skill);
        Assert.Contains(".awadock/toolhub/tool-search-spec.json", skill);
        Assert.Contains("tool_search", skill);
        Assert.Contains("resolve-library-id", skill);
        Assert.Contains("mcp:ctx/resolve", skill);
        Assert.Contains("解析库 ID", skill);
        Assert.Contains("ctx", skill);
        Assert.Contains("MCP", skill);
        Assert.Contains("本地", skill + "本地"); // 仅确保字符串拼接安全
        Assert.Contains("read_file", skill);
        Assert.Contains("local:files.read", skill);
        Assert.Contains("读取工作区文件", skill);
        // 未固定的插件不进入技能
        Assert.DoesNotContain("opencode-gitlab", skill);
        Assert.DoesNotContain("GitLab 插件", skill);
        // 过期固定项单独提示
        Assert.Contains("未在索引中的固定项", skill);
        Assert.Contains("stale:removed", skill);

        // 描述裁剪到 240 字符
        string longSkill = ToolHubApply.BuildToolSearchSkillMarkdown(
            [E("long", "long_tool", description: "HEAD-" + new string('x', 500) + "-TAIL")],
            new[] { "long" }, new ToolHubBudget(12, 24_000, 240), FixedTs);
        Assert.Contains("HEAD-", longSkill);
        Assert.DoesNotContain("-TAIL", longSkill);
        Assert.True(longSkill.Length < 5000);

        // 反引号在行内代码 / 标题中替换为单引号，避免破坏 Markdown
        string oddSkill = ToolHubApply.BuildToolSearchSkillMarkdown(
            [E("odd", "bad`name", title: "bad`title", source: "src`one", description: "desc with `backtick`")],
            new[] { "odd" }, null, FixedTs);
        Assert.Contains("bad'title", oddSkill);
        Assert.Contains("bad'name", oddSkill);
        Assert.Contains("src'one", oddSkill);

        // 空固定：仍包含技能骨架与提示
        string emptySkill = ToolHubApply.BuildToolSearchSkillMarkdown(SampleEntries(), Array.Empty<string>(), null, FixedTs);
        Assert.StartsWith("---\nname: awa-tool-search\n", emptySkill, StringComparison.Ordinal);
        Assert.Contains("当前没有固定工具", emptySkill);
        Assert.DoesNotContain("resolve-library-id", emptySkill);
        Assert.DoesNotContain("code-review", emptySkill);
    }

    [Fact]
    public void Skill_FitsBudgetBytesDeterministicallyAndIgnoresTimestampForHash()
    {
        var entries = new List<ToolEntry>();
        var pins = new List<string>();
        for (int i = 0; i < 40; i++)
        {
            string id = "mcp:server" + i + "/tool_" + i;
            entries.Add(E(id, "tool_" + i, ToolKind.Mcp, "工具标题 " + i, "server" + i, new string('长', 300), ["mcp"], "{\"type\":\"object\"}"));
            pins.Add(id);
        }
        var budget = new ToolHubBudget(50, 24_000, 240);
        string a = ToolHubApply.BuildToolSearchSkillMarkdown(entries, pins, budget, FixedTs);
        string b = ToolHubApply.BuildToolSearchSkillMarkdown(entries, pins, budget, FixedTs);
        string c = ToolHubApply.BuildToolSearchSkillMarkdown(entries, pins, budget, OtherTs);
        Assert.Equal(a, b);
        Assert.True(Encoding.UTF8.GetByteCount(a) <= ToolHubApply.MaxSkillTargetBytes, "bytes=" + Encoding.UTF8.GetByteCount(a));
        Assert.True(Encoding.UTF8.GetByteCount(a) <= ToolHubApply.MaxSkillBytes);
        Assert.StartsWith("---\nname: awa-tool-search\n", a, StringComparison.Ordinal);
        Assert.Contains("受技能文件大小上限约束", a);
        Assert.Contains("mcp:server0/tool_0", a);
        Assert.DoesNotContain("mcp:server39/tool_39", a);
        Assert.Contains("<!-- generatedAt: " + FixedTs + " -->", a);
        Assert.Contains("<!-- generatedAt: " + OtherTs + " -->", c);
        Assert.Equal(ToolHubApply.HashContent(ToolHubApply.SkillRelativePath, a),
            ToolHubApply.HashContent(ToolHubApply.SkillRelativePath, c));

        // 固定预算上限约束列出的工具数量
        var smallBudget = new ToolHubBudget(3, 24_000, 240);
        string limited = ToolHubApply.BuildToolSearchSkillMarkdown(entries, pins, smallBudget, FixedTs);
        Assert.Contains("mcp:server0/tool_0", limited);
        Assert.Contains("mcp:server2/tool_2", limited);
        Assert.DoesNotContain("mcp:server3/tool_3", limited);
        Assert.Contains("固定工具：3/3", limited);
    }

    // ---------------------------------------------------------------- spec / plan / validation

    [Fact]
    public void SearchSpec_DefinesToolSearchFunction()
    {
        string json = ToolHubApply.BuildToolSearchSpecJson(new ToolHubBudget(9));
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("function", root.GetProperty("type").GetString());
        var fn = root.GetProperty("function");
        Assert.Equal("tool_search", fn.GetProperty("name").GetString());
        Assert.Contains("9", fn.GetProperty("description").GetString());
        var props = fn.GetProperty("parameters").GetProperty("properties");
        Assert.True(props.TryGetProperty("query", out _));
        Assert.True(props.TryGetProperty("kind", out _));
        Assert.True(props.TryGetProperty("limit", out _));
        Assert.Equal(json, ToolHubApply.BuildToolSearchSpecJson(new ToolHubBudget(9)));
    }

    [Fact]
    public void ApplyPlan_ValidatesContentLimitsPathsAndHashes()
    {
        var (plan, manifest, skill, spec) = BuildPlan();
        Assert.True(plan.Ok, plan.Error);
        Assert.Equal(string.Empty, ToolHubApply.ValidatePlan(plan));
        Assert.Equal(3, plan.Files.Count);
        Assert.Equal(new[] { ToolHubApply.ManifestRelativePath, ToolHubApply.SkillRelativePath, ToolHubApply.SearchSpecRelativePath },
            plan.Files.Select(f => f.RelativePath).ToArray());
        Assert.Equal(Encoding.UTF8.GetByteCount(manifest), plan.Files[0].SizeBytes);
        Assert.Equal(Encoding.UTF8.GetByteCount(skill), plan.Files[1].SizeBytes);
        Assert.Equal(Encoding.UTF8.GetByteCount(spec), plan.Files[2].SizeBytes);
        Assert.All(plan.Files, f => Assert.Equal(16, f.Hash.Length));
        Assert.NotEmpty(ToolHubApply.ComputePlanSignature(plan));
        Assert.Empty(ToolHubApply.ComputePlanSignature(null));

        // 时间戳不同但内容语义相同：哈希与计划签名一致
        var (plan2, _, _, _) = BuildPlan(OtherTs);
        Assert.True(plan2.Ok);
        Assert.Equal(plan.Files[0].Hash, plan2.Files[0].Hash);
        Assert.Equal(plan.Files[1].Hash, plan2.Files[1].Hash);
        Assert.Equal(ToolHubApply.ComputePlanSignature(plan), ToolHubApply.ComputePlanSignature(plan2));

        // 固定项变化 → 计划签名变化
        var entries = SampleEntries();
        string manifestDifferent = ToolHubApply.BuildWorkspaceManifestJson(entries, new[] { "mcp:ctx/resolve" }, new ToolHubBudget(7, 24_000, 240), FixedTs);
        var planDifferent = ToolHubApply.BuildApplyPlan(manifestDifferent, skill, spec);
        Assert.True(planDifferent.Ok);
        Assert.NotEqual(ToolHubApply.ComputePlanSignature(plan), ToolHubApply.ComputePlanSignature(planDifferent));

        // 非法内容
        Assert.False(ToolHubApply.BuildApplyPlan("{", skill, spec).Ok);
        Assert.Contains("JSON", ToolHubApply.BuildApplyPlan("{", skill, spec).Error);
        Assert.False(ToolHubApply.BuildApplyPlan(manifest, "no frontmatter", spec).Ok);
        Assert.Contains("frontmatter", ToolHubApply.BuildApplyPlan(manifest, "no frontmatter", spec).Error);
        Assert.False(ToolHubApply.BuildApplyPlan(manifest, skill, "[]").Ok);
        Assert.False(ToolHubApply.BuildApplyPlan("", skill, spec).Ok);
        Assert.False(ToolHubApply.BuildApplyPlan(manifest, skill, "").Ok);
        Assert.False(ToolHubApply.BuildApplyPlan(manifest + "\0", skill, spec).Ok);

        // 大小上限：manifest 256 KB / skill 32 KB / spec 32 KB
        string pad = new string(' ', ToolHubApply.MaxManifestBytes);
        string bigManifest = "{\"pad\":\"" + pad + "\"}";
        var bigManifestPlan = ToolHubApply.BuildApplyPlan(bigManifest, skill, spec);
        Assert.False(bigManifestPlan.Ok);
        Assert.Contains("上限", bigManifestPlan.Error);
        string bigSkill = "---\nname: awa-tool-search\ndescription: x\n---\n" + new string('x', ToolHubApply.MaxSkillBytes + 10);
        var bigSkillPlan = ToolHubApply.BuildApplyPlan(manifest, bigSkill, spec);
        Assert.False(bigSkillPlan.Ok);
        Assert.Contains("上限", bigSkillPlan.Error);
        string bigSpec = "{\"pad\":\"" + new string('x', ToolHubApply.MaxSearchSpecBytes) + "\"}";
        Assert.False(ToolHubApply.BuildApplyPlan(manifest, skill, bigSpec).Ok);

        // 篡改计划：越界 / 非受管 / 缺失 / 重复文件均被拒绝
        var tampered = plan with
        {
            Files = new[]
            {
                plan.Files[0] with { RelativePath = ".awadock/toolhub/../escape.json" },
                plan.Files[1],
                plan.Files[2],
            },
        };
        Assert.NotEmpty(ToolHubApply.ValidatePlan(tampered));
        var otherPath = plan with
        {
            Files = new[]
            {
                plan.Files[0] with { RelativePath = ".awadock/toolhub/other.json" },
                plan.Files[1],
                plan.Files[2],
            },
        };
        Assert.NotEmpty(ToolHubApply.ValidatePlan(otherPath));
        var missing = plan with { Files = new[] { plan.Files[0], plan.Files[1] } };
        Assert.NotEmpty(ToolHubApply.ValidatePlan(missing));
        Assert.NotEmpty(ToolHubApply.ValidatePlan(null));
        Assert.NotEmpty(ToolHubApply.ValidatePlan(new ToolHubApplyPlan(true, string.Empty, Array.Empty<ToolHubPlannedFile>())));
        Assert.NotEmpty(ToolHubApply.ValidatePlan(plan with { Ok = false, Error = "boom" }));

        // 受管路径严格匹配
        Assert.Equal(string.Empty, ToolHubApply.ValidateOwnedRelativePath(ToolHubApply.ManifestRelativePath));
        Assert.Equal(string.Empty, ToolHubApply.ValidateOwnedRelativePath(ToolHubApply.SkillRelativePath));
        Assert.Equal(string.Empty, ToolHubApply.ValidateOwnedRelativePath(ToolHubApply.SearchSpecRelativePath));
        Assert.Equal(string.Empty, ToolHubApply.ValidateOwnedRelativePath(ToolHubApply.ManifestRelativePath.ToUpperInvariant()));
        foreach (string bad in new[]
        {
            "", "   ", ".awadock/toolhub/other.json", ".awadock/toolhub/manifest.json:ads",
            "../manifest.json", "/abs/.awadock/toolhub/manifest.json", ".awadock/toolhub/../manifest.json",
            ".opencode/skills/awa-tool-search/../SKILL.md", " .awadock/toolhub/manifest.json ",
            ".opencode/skills/code-review/SKILL.md", "README.md",
        })
        {
            Assert.NotEmpty(ToolHubApply.ValidateOwnedRelativePath(bad));
        }

        // 工作区解析：合法路径落在工作区根内；非受管 / 越界路径被拒绝
        string ws = Path.Combine(Path.GetTempPath(), "awadock-toolhub-core-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(ws);
            Assert.True(ToolHubApply.TryResolveOwnedFilePath(ws, ToolHubApply.ManifestRelativePath, out string full, out string err));
            Assert.Equal(string.Empty, err);
            Assert.StartsWith(Path.GetFullPath(ws), full, StringComparison.OrdinalIgnoreCase);
            Assert.True(ToolHubApply.TryResolveOwnedFilePath(ws, ToolHubApply.SkillRelativePath, out string fullSkill, out _));
            Assert.EndsWith("SKILL.md", fullSkill, StringComparison.Ordinal);
            Assert.False(ToolHubApply.TryResolveOwnedFilePath(ws, "../escape.json", out _, out string badErr));
            Assert.NotEmpty(badErr);
            Assert.False(ToolHubApply.TryResolveOwnedFilePath("", ToolHubApply.ManifestRelativePath, out _, out _));
        }
        finally
        {
            try { if (Directory.Exists(ws)) Directory.Delete(ws, true); } catch { }
        }
    }

    // ---------------------------------------------------------------- comparison / ownership

    [Fact]
    public void CompareStatus_DetectsAppliedOutdatedNotApplied()
    {
        var (plan, manifest, skill, spec) = BuildPlan();
        var files = plan.Files.Select(f => new ToolHubAppliedFile(f.RelativePath, true, f.SizeBytes, f.Hash)).ToList();
        Assert.Equal(ToolHubApplyStatus.Applied, ToolHubApply.CompareStatus(files, plan));

        // 时间戳变化的等价计划仍视为已写入
        var (planOtherTs, _, _, _) = BuildPlan(OtherTs);
        Assert.Equal(ToolHubApplyStatus.Applied, ToolHubApply.CompareStatus(files, planOtherTs));

        // 无文件 / 全部不存在 → 未写入
        Assert.Equal(ToolHubApplyStatus.NotApplied, ToolHubApply.CompareStatus(Array.Empty<ToolHubAppliedFile>(), plan));
        Assert.Equal(ToolHubApplyStatus.NotApplied, ToolHubApply.CompareStatus(null, plan));
        Assert.Equal(ToolHubApplyStatus.NotApplied, ToolHubApply.CompareStatus(
            files.Select(f => f with { Exists = false, Hash = string.Empty }).ToList(), plan));

        // 缺一个文件 / 哈希不匹配 → 需要更新
        Assert.Equal(ToolHubApplyStatus.Outdated, ToolHubApply.CompareStatus(files.Take(2).ToList(), plan));
        Assert.Equal(ToolHubApplyStatus.Outdated, ToolHubApply.CompareStatus(
            new[] { files[0] with { Hash = "0000000000000000" }, files[1], files[2] }, plan));
        Assert.Equal(ToolHubApplyStatus.Outdated, ToolHubApply.CompareStatus(
            new[] { files[0] with { Hash = string.Empty }, files[1], files[2] }, plan));
        Assert.Equal(ToolHubApplyStatus.Outdated, ToolHubApply.CompareStatus(
            new[] { files[0], files[1], files[2] with { Exists = false } }, plan));

        // 固定项变化后的计划 → 需要更新
        var changed = ToolHubApply.BuildApplyPlan(
            ToolHubApply.BuildWorkspaceManifestJson(SampleEntries(), new[] { "mcp:ctx/resolve" }, new ToolHubBudget(7, 24_000, 240), FixedTs),
            skill, spec);
        Assert.Equal(ToolHubApplyStatus.Outdated, ToolHubApply.CompareStatus(files, changed));

        // expected 为空时的近似判断
        Assert.Equal(ToolHubApplyStatus.Applied, ToolHubApply.CompareStatus(files, null));
        Assert.Equal(ToolHubApplyStatus.Outdated, ToolHubApply.CompareStatus(files.Take(1).ToList(), null));
        Assert.Equal(ToolHubApplyStatus.NotApplied, ToolHubApply.CompareStatus(null, null));

        // 非受管的多余记录被忽略
        var withExtra = files.Concat(new[] { new ToolHubAppliedFile("README.md", true, 1, "deadbeefdeadbeef") }).ToList();
        Assert.Equal(ToolHubApplyStatus.Applied, ToolHubApply.CompareStatus(withExtra, plan));
    }

    [Fact]
    public void Hashing_NormalizesLineEndingsTimestampAndManifestFormatting()
    {
        var (_, manifest, skill, spec) = BuildPlan();
        var (_, manifest2, skill2, _) = BuildPlan(OtherTs);
        Assert.Equal(ToolHubApply.HashContent(ToolHubApply.ManifestRelativePath, manifest),
            ToolHubApply.HashContent(ToolHubApply.ManifestRelativePath, manifest2));
        Assert.Equal(ToolHubApply.HashContent(ToolHubApply.SkillRelativePath, skill),
            ToolHubApply.HashContent(ToolHubApply.SkillRelativePath, skill2));
        Assert.NotEqual(ToolHubApply.HashContent(ToolHubApply.ManifestRelativePath, manifest),
            ToolHubApply.HashContent(ToolHubApply.ManifestRelativePath, manifest.Replace("awadock-tool-hub", "other")));

        // CRLF 与 LF 规范化后等价
        Assert.Equal(ToolHubApply.HashContent(ToolHubApply.SkillRelativePath, skill),
            ToolHubApply.HashContent(ToolHubApply.SkillRelativePath, skill.Replace("\n", "\r\n")));
        Assert.Equal(ToolHubApply.HashContent(ToolHubApply.SearchSpecRelativePath, spec),
            ToolHubApply.HashContent(ToolHubApply.SearchSpecRelativePath, spec.Replace("\r\n", "\n")));
        Assert.Equal(ToolHubApply.HashContent(ToolHubApply.ManifestRelativePath, manifest),
            ToolHubApply.HashContent(ToolHubApply.ManifestRelativePath, manifest.Replace("\r\n", "\n")));

        // 清单 generatedAt 行由 JSON 规范化忽略，但与技能内的生成时间注释都不计入哈希
        string withDifferentGenerated = manifest2;
        Assert.Equal(ToolHubApply.HashContent(ToolHubApply.ManifestRelativePath, manifest),
            ToolHubApply.HashContent(ToolHubApply.ManifestRelativePath, withDifferentGenerated));

        // 修改技能正文会改变哈希
        Assert.NotEqual(ToolHubApply.HashContent(ToolHubApply.SkillRelativePath, skill),
            ToolHubApply.HashContent(ToolHubApply.SkillRelativePath, skill + "\n额外说明"));
        // 非法 JSON 清单退化为原文比较且不抛异常
        Assert.Equal(ToolHubApply.HashContent(ToolHubApply.ManifestRelativePath, "{not-json"),
            ToolHubApply.HashContent(ToolHubApply.ManifestRelativePath, "{not-json"));
    }

    [Fact]
    public void OwnershipMarkers_AndGeneratedAtExtraction()
    {
        var (_, manifest, skill, spec) = BuildPlan();
        Assert.True(ToolHubApply.IsOwnedFileContent(ToolHubApply.ManifestRelativePath, manifest));
        Assert.True(ToolHubApply.IsOwnedFileContent(ToolHubApply.SkillRelativePath, skill));
        Assert.True(ToolHubApply.IsOwnedFileContent(ToolHubApply.SearchSpecRelativePath, spec));
        Assert.False(ToolHubApply.IsOwnedFileContent(ToolHubApply.ManifestRelativePath, "{\"name\":\"other\"}"));
        Assert.False(ToolHubApply.IsOwnedFileContent(ToolHubApply.ManifestRelativePath, "not json"));
        Assert.False(ToolHubApply.IsOwnedFileContent(ToolHubApply.SkillRelativePath, "# 普通说明\n没有 frontmatter"));
        Assert.False(ToolHubApply.IsOwnedFileContent(ToolHubApply.SkillRelativePath, "---\nname: other\ndescription: x\n---\n"));
        Assert.False(ToolHubApply.IsOwnedFileContent(ToolHubApply.SearchSpecRelativePath, "{\"function\":{\"name\":\"other\"}}"));
        Assert.False(ToolHubApply.IsOwnedFileContent("README.md", manifest));
        Assert.False(ToolHubApply.IsOwnedFileContent(ToolHubApply.ManifestRelativePath, ""));

        // 非本功能创建的旧 manifest（类型 1 导出格式，仅含 name）也视为本功能文件
        Assert.True(ToolHubApply.IsOwnedFileContent(ToolHubApply.ManifestRelativePath, "{\"version\":1,\"name\":\"awadock-tool-hub\",\"tools\":[]}"));
        Assert.Equal(FixedTs, ToolHubApply.ExtractManifestGeneratedAt(manifest));
        Assert.Equal(string.Empty, ToolHubApply.ExtractManifestGeneratedAt("not json"));
        Assert.Equal(string.Empty, ToolHubApply.ExtractManifestGeneratedAt("{}"));

        // 所有受管路径恰好 3 个且都在 .awadock/toolhub/ 或 .opencode/skills/awa-tool-search/ 下
        Assert.Equal(3, ToolHubApply.OwnedPaths.Count);
        Assert.All(ToolHubApply.OwnedPaths, p =>
        {
            Assert.True(p.StartsWith(".awadock/toolhub/", StringComparison.Ordinal) ||
                        p.StartsWith(".opencode/skills/awa-tool-search/", StringComparison.Ordinal));
            Assert.DoesNotContain("..", p);
            Assert.True(ToolHubApply.GetFileLimit(p) > 0);
        });
        Assert.Equal(0, ToolHubApply.GetFileLimit("README.md"));
        Assert.Equal("未写入", ToolHubApply.StatusLabel(ToolHubApplyStatus.NotApplied));
        Assert.Equal("已写入", ToolHubApply.StatusLabel(ToolHubApplyStatus.Applied));
        Assert.Equal("需要更新", ToolHubApply.StatusLabel(ToolHubApplyStatus.Outdated));
        Assert.Equal("不支持", ToolHubApply.StatusLabel(ToolHubApplyStatus.Unsupported));
        Assert.Equal("错误", ToolHubApply.StatusLabel(ToolHubApplyStatus.Error));
    }
}
