using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class CapabilityLibraryTests
{
    const string SkillContent = "---\nname: demo-skill\ndescription: demo\n---\n# Demo\n\nHello";

    static string CatalogWith(string packsJson) =>
        "{\"version\":\"1\",\"name\":\"Test Catalog\",\"generatedAt\":\"2026-12-25\",\"packs\":[" + packsJson + "]}";

    static string SkillPack(
        string id = "demo-skill",
        string path = ".opencode/skills/demo/SKILL.md",
        string content = SkillContent,
        string extra = "")
    {
        string contentJson = System.Text.Json.JsonSerializer.Serialize(content);
        return "{\"id\":\"" + id + "\",\"name\":\"Demo Skill\",\"description\":\"demo skill\",\"kind\":\"skill\",\"version\":\"1.0.0\"," +
               "\"path\":\"" + path + "\",\"content\":" + contentJson + extra + "}";
    }

    static CapabilityPack NormalizeOrThrow(CapabilityPack raw, string? baseUrl = null)
    {
        Assert.True(CapabilityLibrary.TryNormalizePack(raw, baseUrl, out var normalized, out string error), error);
        return normalized!;
    }

    // ---------------------------------------------------------------- built-in / demo catalogs

    [Fact]
    public void BuiltInAndDemoCatalogsAreValidAndContainExpectedPacks()
    {
        var builtIn = CapabilityLibrary.BuiltInCatalog;
        Assert.NotEmpty(builtIn.Packs);
        Assert.Equal(builtIn.Packs.Count, builtIn.Packs.Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains(builtIn.Packs, p => p.Id == "filesystem-mcp" && p.Kind == CapabilityKind.Mcp && p.Mcp!.Transport == "local");
        Assert.Contains(builtIn.Packs, p => p.Id == "context7-mcp" && p.Kind == CapabilityKind.Mcp && p.Mcp!.Transport == "remote");
        Assert.Contains(builtIn.Packs, p => p.Id == "code-review-skill" && p.Kind == CapabilityKind.Skill);
        Assert.Contains(builtIn.Packs, p => p.Kind == CapabilityKind.Plugin && p.Plugin.Length > 0);
        Assert.Contains(builtIn.Packs, p => p.Kind == CapabilityKind.Bundle && p.Files.Count > 0 && p.Plugin.Length > 0);
        foreach (var pack in builtIn.Packs)
        {
            Assert.Equal(64, pack.Sha256.Length);
            Assert.True(CapabilityLibrary.TryPlanInstall(pack, null, out var plan, out string error), error);
            Assert.NotNull(plan);
            Assert.All(pack.Files, f => Assert.StartsWith(".opencode/skills/", f.RelativePath));
        }

        var demo = CapabilityLibrary.DemoCatalog;
        Assert.True(demo.Packs.Count >= 8);
        Assert.Contains(demo.Packs, p => p.Id.Contains("broken", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(demo.Packs, p => p.Id == "filesystem-mcp");
    }

    // ---------------------------------------------------------------- catalog parsing / normalization

    [Fact]
    public void ParseCatalog_ReadsAllKindsNormalizesTextTagsShaAndResolvesRelativeUrls()
    {
        string remoteSha = new string('a', 64);
        string packs = string.Join(",",
            "{\"id\":\"filesystem-mcp\",\"name\":\"  FS\\u0001 MCP  \",\"description\":\"" + new string('长', 500) + "\",\"kind\":\"mcp\",\"version\":\"1.2.0\"," +
            "\"author\":\"Author\\nName\",\"tags\":[\"MCP\",\"files\",\"MCP\",\"mcp\",\"a\",\"b\",\"c\",\"d\",\"e\",\"f\",\"g\",\"h\"] ," +
            "\"sha256\":\"" + new string('B', 64) + "\"," +
            "\"mcp\":{\"name\":\"filesystem-mcp\",\"transport\":\"local\",\"command\":[\"npx\",\"-y\",\"@modelcontextprotocol/server-filesystem\",\".\"],\"environment\":{\"DEBUG\":\"1\"},\"enabled\":true}}",
            "{\"id\":\"remote-skill\",\"name\":\"Remote Skill\",\"kind\":\"skill\",\"path\":\".opencode/skills/remote/SKILL.md\"," +
            "\"url\":\"packs/remote.md\",\"sha256\":\"" + remoteSha + "\",\"sizeBytes\":123}",
            "{\"id\":\"notify-plugin\",\"name\":\"Notify Plugin\",\"kind\":\"plugin\",\"plugin\":\"opencode-notify\"}",
            "{\"id\":\"code-review-skill\",\"name\":\"Code Review\",\"kind\":\"skill\",\"content\":" + System.Text.Json.JsonSerializer.Serialize(SkillContent) + "}",
            "{\"id\":\"combo\",\"name\":\"Combo\",\"kind\":\"bundle\",\"plugin\":\"opencode-gitlab\"," +
            "\"files\":[{\"path\":\"skills/combo/SKILL.md\",\"content\":" + System.Text.Json.JsonSerializer.Serialize(SkillContent) + "}]," +
            "\"mcp\":{\"transport\":\"remote\",\"url\":\"https://example.com/mcp\"}}");
        string json = CatalogWith(packs);

        Assert.True(CapabilityLibrary.TryParseCatalog(json, "https://example.com/catalog/index.json", out var catalog, out string error), error);
        Assert.NotNull(catalog);
        Assert.Equal("1", catalog!.Version);
        Assert.Equal("Test Catalog", catalog.Name);
        Assert.Equal(5, catalog.Packs.Count);

        var fs = catalog.Packs.Single(p => p.Id == "filesystem-mcp");
        Assert.Equal(CapabilityKind.Mcp, fs.Kind);
        Assert.Equal("FS MCP", fs.Name);
        Assert.Equal(CapabilityLibrary.MaxDescriptionChars, fs.Description.Length);
        Assert.Equal("Author Name", fs.Author);
        Assert.Equal(new string('b', 64), fs.Sha256);
        Assert.Equal(["mcp", "files", "a", "b", "c", "d", "e", "f"], fs.Tags);
        Assert.Equal("local", fs.Mcp!.Transport);
        Assert.True(fs.Mcp.Enabled);
        Assert.Equal(["npx", "-y", "@modelcontextprotocol/server-filesystem", "."], fs.Mcp.Command);
        Assert.Equal("1", fs.Mcp.Environment.Single(kv => kv.Key == "DEBUG").Value);

        var remote = catalog.Packs.Single(p => p.Id == "remote-skill");
        Assert.True(remote.Files.Single().IsDownload);
        Assert.Equal("https://example.com/catalog/packs/remote.md", remote.Files.Single().Url);
        Assert.Equal(remoteSha, remote.Files.Single().Sha256);
        Assert.Equal(123, remote.Files.Single().SizeBytes);

        var plugin = catalog.Packs.Single(p => p.Id == "notify-plugin");
        Assert.Equal(CapabilityKind.Plugin, plugin.Kind);
        Assert.Equal("opencode-notify", plugin.Plugin);

        var skill = catalog.Packs.Single(p => p.Id == "code-review-skill");
        Assert.Equal(".opencode/skills/code-review-skill/SKILL.md", skill.Files.Single().RelativePath);
        Assert.Equal(SkillContent, skill.Files.Single().Content);
        Assert.Equal(UpdateLogic.ComputeSha256(Encoding.UTF8.GetBytes(SkillContent)), skill.Files.Single().Sha256);
        Assert.Equal(Encoding.UTF8.GetByteCount(SkillContent), skill.SizeBytes);

        var combo = catalog.Packs.Single(p => p.Id == "combo");
        Assert.Equal(CapabilityKind.Bundle, combo.Kind);
        Assert.Equal(".opencode/skills/combo/SKILL.md", combo.Files.Single().RelativePath);
        Assert.Equal("opencode-gitlab", combo.Plugin);
        Assert.Equal("combo", combo.Mcp!.Name);
        Assert.Equal("remote", combo.Mcp.Transport);
        Assert.Equal("https://example.com/mcp", combo.Mcp.Url);
        Assert.Equal(64, combo.Sha256.Length);
    }

    [Theory]
    [InlineData("bad json", "{ bad", "解析失败")]
    [InlineData("empty", "   ", "为空")]
    [InlineData("top array", "[]", "顶层")]
    [InlineData("missing packs", "{\"name\":\"x\"}", "packs")]
    [InlineData("packs not array", "{\"packs\":{}}", "packs")]
    [InlineData("pack not object", "{\"packs\":[1]}", "packs[0]")]
    [InlineData("id uppercase", "{\"packs\":[{\"id\":\"Bad\",\"name\":\"x\",\"kind\":\"plugin\",\"plugin\":\"p\"}]}", "id")]
    [InlineData("id empty", "{\"packs\":[{\"id\":\"\",\"name\":\"x\",\"kind\":\"plugin\",\"plugin\":\"p\"}]}", "id")]
    [InlineData("missing name", "{\"packs\":[{\"id\":\"p\",\"kind\":\"plugin\",\"plugin\":\"p\"}]}", "name")]
    [InlineData("bad kind", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"widget\"}]}", "kind")]
    [InlineData("duplicate id", "{\"packs\":[{\"id\":\"p\",\"name\":\"a\",\"kind\":\"plugin\",\"plugin\":\"a\"},{\"id\":\"p\",\"name\":\"b\",\"kind\":\"plugin\",\"plugin\":\"b\"}]}", "重复")]
    [InlineData("bad top sha", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"plugin\",\"plugin\":\"p\",\"sha256\":\"abc\"}]}", "sha256")]
    [InlineData("bad content sha", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"skill\",\"content\":\"hi\",\"path\":\".opencode/skills/x/SKILL.md\",\"sha256\":\"0000000000000000000000000000000000000000000000000000000000000000\"}]}", "不匹配")]
    [InlineData("http url", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"skill\",\"url\":\"http://example.com/a.md\",\"sha256\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"}]}", "HTTPS")]
    [InlineData("protocol relative url", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"skill\",\"url\":\"//example.com/a.md\",\"sha256\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"}]}", "协议相对")]
    [InlineData("url traversal", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"skill\",\"url\":\"packs/../a.md\",\"sha256\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"}]}", "穿越")]
    [InlineData("url missing sha", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"skill\",\"url\":\"https://example.com/a.md\"}]}", "缺少 sha256")]
    [InlineData("path traversal", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"bundle\",\"files\":[{\"path\":\"../evil.md\",\"content\":\"x\"}]}]}", "穿越")]
    [InlineData("absolute path", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"bundle\",\"files\":[{\"path\":\"/etc/passwd\",\"content\":\"x\"}]}]}", "相对路径")]
    [InlineData("windows reserved", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"bundle\",\"files\":[{\"path\":\".opencode/skills/CON/SKILL.md\",\"content\":\"x\"}]}]}", "保留名称")]
    [InlineData("ignored dir", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"bundle\",\"files\":[{\"path\":\".opencode/node_modules/x.md\",\"content\":\"x\"}]}]}", "忽略")]
    [InlineData("outside opencode", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"bundle\",\"files\":[{\"path\":\"src/main.cs\",\"content\":\"x\"}]}]}", ".opencode")]
    [InlineData("skill non-md", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"skill\",\"path\":\".opencode/skills/x/a.txt\",\"content\":\"x\"}]}", "Markdown")]
    [InlineData("skill empty content", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"skill\",\"path\":\".opencode/skills/x/SKILL.md\",\"content\":\"\"}]}", "内容为空")]
    [InlineData("file both content and url", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"bundle\",\"files\":[{\"path\":\".opencode/skills/x/SKILL.md\",\"content\":\"x\",\"url\":\"https://example.com/a\"}]}]}", "不能同时")]
    [InlineData("file neither", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"bundle\",\"files\":[{\"path\":\".opencode/skills/x/SKILL.md\"}]}]}", "content 或 url")]
    [InlineData("duplicate file paths", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"bundle\",\"files\":[{\"path\":\".opencode/skills/x/SKILL.md\",\"content\":\"a\"},{\"path\":\"skills/x/SKILL.md\",\"content\":\"b\"}]}]}", "重复文件路径")]
    [InlineData("mcp missing", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"mcp\"}]}", "缺少 mcp")]
    [InlineData("mcp bad transport", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"mcp\",\"mcp\":{\"transport\":\"stdio\",\"url\":\"https://example.com/mcp\"}}]}", "local 或 remote")]
    [InlineData("mcp empty command", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"mcp\",\"mcp\":{\"transport\":\"local\"}}]}", "命令不能为空")]
    [InlineData("mcp bad name", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"mcp\",\"mcp\":{\"name\":\"bad name\",\"transport\":\"local\",\"command\":[\"a\"]}}]}", "MCP 名称")]
    [InlineData("plugin missing", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"plugin\"}]}", "缺少 plugin")]
    [InlineData("plugin invalid", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"plugin\",\"plugin\":\"bad plugin\"}]}", "插件名无效")]
    [InlineData("nothing to install", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"bundle\"}]}", "没有任何安装内容")]
    [InlineData("size too large", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"plugin\",\"plugin\":\"p\",\"sizeBytes\":2097153}]}", "sizeBytes")]
    [InlineData("top content and files", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"skill\",\"content\":\"x\",\"files\":[{\"path\":\".opencode/skills/x/SKILL.md\",\"content\":\"y\"}]}]}", "不能同时")]
    [InlineData("bad tags type", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"plugin\",\"plugin\":\"p\",\"tags\":\"x\"}]}", "tags")]
    [InlineData("bad homepage", "{\"packs\":[{\"id\":\"p\",\"name\":\"x\",\"kind\":\"plugin\",\"plugin\":\"p\",\"homepage\":\"ftp://example.com\"}]}", "homepage")]
    public void ParseCatalog_RejectsMalformedInputsWithFriendlyErrors(string name, string json, string expected)
    {
        _ = name;
        Assert.False(CapabilityLibrary.TryParseCatalog(json, null, out var catalog, out string error));
        Assert.Null(catalog);
        Assert.Contains(expected, error);
    }

    [Fact]
    public void ParseCatalog_EnforcesSizeAndCountLimits()
    {
        // 单文件超过 1 MB
        var bigContent = new string('a', CapabilityLibrary.MaxFileBytes + 1);
        var bigFilePack = new JsonObject
        {
            ["id"] = "big-skill",
            ["name"] = "Big Skill",
            ["kind"] = "skill",
            ["path"] = ".opencode/skills/big/SKILL.md",
            ["content"] = bigContent,
        };
        var doc = new JsonObject { ["packs"] = new JsonArray(bigFilePack) };
        Assert.False(CapabilityLibrary.TryParseCatalog(doc.ToJsonString(), null, out _, out string bigError));
        Assert.Contains("上限", bigError);

        // 单包总大小超过 2 MB（多个下载文件声明的体积累计）
        string sha = new string('a', 64);
        var totalPack = new JsonObject
        {
            ["id"] = "heavy-pack",
            ["name"] = "Heavy Pack",
            ["kind"] = "bundle",
            ["files"] = new JsonArray(
                new JsonObject { ["path"] = ".opencode/skills/heavy/a.md", ["url"] = "https://example.com/a.md", ["sha256"] = sha, ["sizeBytes"] = 900 * 1024 },
                new JsonObject { ["path"] = ".opencode/skills/heavy/b.md", ["url"] = "https://example.com/b.md", ["sha256"] = sha, ["sizeBytes"] = 900 * 1024 },
                new JsonObject { ["path"] = ".opencode/skills/heavy/c.md", ["url"] = "https://example.com/c.md", ["sha256"] = sha, ["sizeBytes"] = 900 * 1024 }),
        };
        var doc2 = new JsonObject { ["packs"] = new JsonArray(totalPack) };
        Assert.False(CapabilityLibrary.TryParseCatalog(doc2.ToJsonString(), null, out _, out string totalError));
        Assert.Contains("总大小超过", totalError);

        // 超过 200 个能力包
        var many = new JsonArray();
        for (int i = 0; i < CapabilityLibrary.MaxPacks + 1; i++)
            many.Add(new JsonObject { ["id"] = "p" + i, ["name"] = "P" + i, ["kind"] = "plugin", ["plugin"] = "plugin-" + i });
        var doc3 = new JsonObject { ["packs"] = many };
        Assert.False(CapabilityLibrary.TryParseCatalog(doc3.ToJsonString(), null, out _, out string manyError));
        Assert.Contains(CapabilityLibrary.MaxPacks.ToString(), manyError);

        // 目录声明总大小超过 10 MB
        var huge = new JsonArray();
        for (int i = 0; i < 6; i++)
            huge.Add(new JsonObject { ["id"] = "h" + i, ["name"] = "H" + i, ["kind"] = "plugin", ["plugin"] = "plugin-" + i, ["sizeBytes"] = 2 * 1024 * 1024 });
        var doc4 = new JsonObject { ["packs"] = huge };
        Assert.False(CapabilityLibrary.TryParseCatalog(doc4.ToJsonString(), null, out _, out string hugeError));
        Assert.Contains("总大小超过", hugeError);

        // 超过 1 MB 的目录文本
        string oversized = "{\"packs\":[],\"name\":\"" + new string('a', CapabilityLibrary.MaxCatalogBytes) + "\"}";
        Assert.False(CapabilityLibrary.TryParseCatalog(oversized, null, out _, out string catalogError));
        Assert.Contains("大小上限", catalogError);
    }

    [Fact]
    public void NormalizeTargetPath_AllowsOnlySafeSkillAndCommandRoots()
    {
        Assert.True(CapabilityLibrary.TryNormalizeTargetPath(".opencode/skills/demo/SKILL.md", out string a, out _));
        Assert.Equal(".opencode/skills/demo/SKILL.md", a);
        Assert.True(CapabilityLibrary.TryNormalizeTargetPath("skills\\demo\\SKILL.md", out string b, out _));
        Assert.Equal(".opencode/skills/demo/SKILL.md", b);
        Assert.True(CapabilityLibrary.TryNormalizeTargetPath(".opencode/commands/release-notes.md", out string c, out _));
        Assert.Equal(".opencode/commands/release-notes.md", c);
        Assert.True(CapabilityLibrary.TryNormalizeTargetPath("commands/release.md", out string d, out _));
        Assert.Equal(".opencode/commands/release.md", d);

        string[] bad =
        [
            "",
            "../evil.md",
            "skills/../../evil.md",
            "/abs/path.md",
            "C:\\temp\\x.md",
            ".opencode/skills/CON/SKILL.md",
            ".opencode/skills/demo/SKILL.md.",
            ".opencode/skills/demo/a:b.md",
            ".opencode/skills/demo/a?.md",
            ".opencode/skills/SKILL.md",
            ".opencode/bin/x.md",
            ".git/config",
            "skills/demo/SK\tILL.md",
            "opencode.json",
        ];
        foreach (string path in bad)
        {
            Assert.False(CapabilityLibrary.TryNormalizeTargetPath(path, out _, out string error), "should reject: " + path);
            Assert.NotEqual(string.Empty, error);
        }
    }

    // ---------------------------------------------------------------- filter / installed state

    [Fact]
    public void FilterPacks_MatchesQueryTokensAndKindWhilePreservingOrder()
    {
        var packs = CapabilityLibrary.BuiltInCatalog.Packs;
        var all = CapabilityLibrary.FilterPacks(packs, "", "all");
        Assert.Equal(packs.Select(p => p.Id), all.Select(p => p.Id));

        var mcp = CapabilityLibrary.FilterPacks(packs, null, "MCP");
        Assert.NotEmpty(mcp);
        Assert.All(mcp, p => Assert.Equal(CapabilityKind.Mcp, p.Kind));

        var skill = CapabilityLibrary.FilterPacks(packs, "review", "skill");
        Assert.Single(skill);
        Assert.Equal("code-review-skill", skill[0].Id);

        var tagSearch = CapabilityLibrary.FilterPacks(packs, "gitlab bundle", "all");
        Assert.Single(tagSearch);
        Assert.Equal("gitlab-workflow-bundle", tagSearch[0].Id);

        var multi = CapabilityLibrary.FilterPacks(packs, "MCP docs", "all");
        Assert.Contains(multi, p => p.Id == "context7-mcp");

        Assert.Empty(CapabilityLibrary.FilterPacks(packs, "不存在的能力xyz", "all"));
        Assert.Equal("all", CapabilityLibrary.NormalizeKindFilter("unknown"));
        Assert.Equal("skill", CapabilityLibrary.NormalizeKindFilter(" SKILL "));
        Assert.Empty(CapabilityLibrary.FilterPacks(null, "x", "all"));
    }

    [Fact]
    public void InstalledStatus_DetectsNotInstalledInstalledAndUpdateAvailable()
    {
        var pack = CapabilityLibrary.BuiltInCatalog.Packs.Single(p => p.Id == "code-review-skill");
        Assert.Equal(CapabilityInstallStatus.NotInstalled, CapabilityLibrary.GetInstallStatus(pack, null));
        Assert.Equal(CapabilityInstallStatus.NotInstalled, CapabilityLibrary.GetInstallStatus(null, null));

        var installed = new InstalledCapability(pack.Id, "0.9.0", pack.Name, pack.Kind, "now", [".opencode/skills/code-review/SKILL.md"], "", "", null);
        Assert.Equal(CapabilityInstallStatus.UpdateAvailable, CapabilityLibrary.GetInstallStatus(pack, installed));
        Assert.Same(installed, CapabilityLibrary.FindInstalled([installed], pack.Id));
        Assert.Null(CapabilityLibrary.FindInstalled([installed], "other"));

        var same = installed with { Id = pack.Id, Version = pack.Version };
        Assert.Equal(CapabilityInstallStatus.Installed, CapabilityLibrary.GetInstallStatus(pack, same));

        var newerInstalled = installed with { Version = "9.9.9" };
        Assert.Equal(CapabilityInstallStatus.Installed, CapabilityLibrary.GetInstallStatus(pack, newerInstalled));

        Assert.Equal("未安装", CapabilityLibrary.StatusLabel(CapabilityInstallStatus.NotInstalled));
        Assert.Equal("已安装", CapabilityLibrary.StatusLabel(CapabilityInstallStatus.Installed));
        Assert.Equal("可更新", CapabilityLibrary.StatusLabel(CapabilityInstallStatus.UpdateAvailable));
        Assert.Equal("MCP", CapabilityLibrary.KindLabel(CapabilityKind.Mcp));
        Assert.Equal("技能", CapabilityLibrary.KindLabel(CapabilityKind.Skill));
        Assert.Equal("插件", CapabilityLibrary.KindLabel(CapabilityKind.Plugin));
        Assert.Equal("组合包", CapabilityLibrary.KindLabel(CapabilityKind.Bundle));
    }

    // ---------------------------------------------------------------- install / uninstall planning

    [Fact]
    public void PlanInstall_ResolvesRelativeDownloadsAndRejectsMissingBaseOrTraversal()
    {
        string sha = new string('c', 64);
        var raw = new CapabilityPack(
            "remote-skill", "Remote", "desc", CapabilityKind.Skill, "1.0.0", "", "", [], 100, "",
            [new CapabilityFile(".opencode/skills/remote/SKILL.md", null, "packs/remote.md", sha, 100)],
            null, "");

        Assert.True(CapabilityLibrary.TryPlanInstall(raw, "https://example.com/catalog/index.json", out var plan, out string error), error);
        Assert.Equal("https://example.com/catalog/packs/remote.md", plan!.Files.Single().DownloadUrl);
        Assert.True(plan.Files.Single().IsDownload);
        Assert.Equal(sha, plan.Files.Single().Sha256);

        Assert.False(CapabilityLibrary.TryPlanInstall(raw, null, out _, out string noBaseError));
        Assert.Contains("HTTPS", noBaseError);

        var traversal = raw with
        {
            Files = [new CapabilityFile(".opencode/skills/remote/SKILL.md", null, "../secret.md", sha, 100)],
        };
        Assert.False(CapabilityLibrary.TryPlanInstall(traversal, "https://example.com/catalog/index.json", out _, out string traversalError));
        Assert.Contains("穿越", traversalError);

        var unsafeTarget = raw with
        {
            Files = [new CapabilityFile("../evil.md", null, "https://example.com/a.md", sha, 100)],
        };
        Assert.False(CapabilityLibrary.TryPlanInstall(unsafeTarget, null, out _, out string pathError));
        Assert.Contains("穿越", pathError);

        // 非规范化的手写包同样会被校验：kind=skill 但没有文件
        var emptySkill = new CapabilityPack("empty-skill", "Empty", "", CapabilityKind.Skill, "1.0.0", "", "", [], 0, "", [], null, "");
        Assert.False(CapabilityLibrary.TryPlanInstall(emptySkill, null, out _, out string emptyError));
        Assert.Contains("缺少技能文件", emptyError);
    }

    [Fact]
    public void ApplyConfig_WritesAndRemovesMcpAndPluginWhilePreservingUnknownKeys()
    {
        const string existing = """
        {
          "$schema": "https://opencode.ai/config.json",
          "theme": "tokyo-night",
          "unknown": { "nested": [1, 2] },
          "mcp": {
            "keep-me": { "type": "local", "command": ["echo", "keep"], "custom": true }
          },
          "plugin": ["opencode-existing"]
        }
        """;
        Assert.True(OpenCodeConfigDocument.TryParse(existing, out var doc, out string parseError), parseError);

        var mcp = new CapabilityMcp("filesystem-mcp", "local", ["npx", "-y", "server"], [new("DEBUG", "1")], "", [], true);
        var plan = new CapabilityInstallPlan("filesystem-mcp", "Filesystem", "1.0.0", CapabilityKind.Bundle,
            [], mcp, "opencode-notify", 0);
        Assert.Equal(string.Empty, CapabilityLibrary.ApplyInstallToConfig(doc, plan));

        var servers = doc!.ReadMcpServers();
        Assert.Equal(2, servers.Count);
        var added = servers.Single(s => s.Name == "filesystem-mcp");
        Assert.Equal("local", added.Transport);
        Assert.Equal(["npx", "-y", "server"], added.Command);
        Assert.Contains(doc.ReadPlugins(), p => p.Name == "opencode-notify" && p.Enabled);
        Assert.Contains(doc.ReadPlugins(), p => p.Name == "opencode-existing");
        string json = doc.ToJson();
        var root = JsonNode.Parse(json)!.AsObject();
        Assert.Equal("tokyo-night", root["theme"]!.GetValue<string>());
        Assert.Equal(2, root["unknown"]!["nested"]!.AsArray().Count);
        Assert.True(root["mcp"]!["keep-me"]!["custom"]!.GetValue<bool>());

        var installed = new InstalledCapability("filesystem-mcp", "1.0.0", "Filesystem", CapabilityKind.Bundle, "now", [], "filesystem-mcp", "opencode-notify", mcp);
        Assert.True(CapabilityLibrary.TryPlanUninstall(installed, out var uninstallPlan, out string planError), planError);
        Assert.Equal(string.Empty, CapabilityLibrary.ApplyUninstallFromConfig(doc, uninstallPlan, out bool changed));
        Assert.True(changed);
        Assert.DoesNotContain(doc.ReadMcpServers(), s => s.Name == "filesystem-mcp");
        Assert.Contains(doc.ReadMcpServers(), s => s.Name == "keep-me");
        Assert.DoesNotContain(doc.ReadPlugins(), p => p.Name == "opencode-notify");
        Assert.Contains(doc.ReadPlugins(), p => p.Name == "opencode-existing");
        root = JsonNode.Parse(doc.ToJson())!.AsObject();
        Assert.Equal("tokyo-night", root["theme"]!.GetValue<string>());
    }

    [Fact]
    public void Uninstall_KeepsModifiedMcpEntry_AndDoesNotTouchNonMatchingNames()
    {
        Assert.True(OpenCodeConfigDocument.TryParse("{\"mcp\":{\"filesystem-mcp\":{\"type\":\"local\",\"command\":[\"npx\",\"-y\",\"server\"],\"enabled\":true}}}", out var doc, out _));
        var spec = new CapabilityMcp("filesystem-mcp", "local", ["npx", "-y", "server"], [], "", [], true);
        var plan = new CapabilityUninstallPlan("filesystem-mcp", "Filesystem", [], "filesystem-mcp", "", spec);

        // 用户改过 enabled / command 后，卸载时保留 MCP 条目
        Assert.Equal(string.Empty, doc!.SetMcpEnabled("filesystem-mcp", false));
        Assert.Equal(string.Empty, CapabilityLibrary.ApplyUninstallFromConfig(doc, plan, out bool changed));
        Assert.False(changed);
        Assert.Contains(doc.ReadMcpServers(), s => s.Name == "filesystem-mcp");

        var otherSpec = spec with { Command = ["different"] };
        Assert.Equal(string.Empty, CapabilityLibrary.ApplyUninstallFromConfig(doc, plan with { Mcp = otherSpec }, out changed));
        Assert.False(changed);

        // MCP 不存在时安全跳过
        var missingDoc = OpenCodeConfigDocument.CreateNew();
        Assert.Equal(string.Empty, CapabilityLibrary.ApplyUninstallFromConfig(missingDoc, plan, out changed));
        Assert.False(changed);

        // 插件停用后仍能被清理
        var pluginDoc = OpenCodeConfigDocument.CreateNew();
        Assert.Equal(string.Empty, pluginDoc.AddPlugin("opencode-notify"));
        Assert.Equal(string.Empty, pluginDoc.SetPluginEnabled("opencode-notify", false));
        var pluginPlan = new CapabilityUninstallPlan("notify", "Notify", [], "", "opencode-notify", null);
        Assert.Equal(string.Empty, CapabilityLibrary.ApplyUninstallFromConfig(pluginDoc, pluginPlan, out changed));
        Assert.True(changed);
        Assert.Empty(pluginDoc.ReadPlugins());
    }

    [Fact]
    public void PlanUninstall_RejectsUnsafeRecordedPathsAndInvalidConfigNames()
    {
        var installed = new InstalledCapability("p1", "1.0.0", "P", CapabilityKind.Skill, "now", ["../evil.md"], "", "", null);
        Assert.False(CapabilityLibrary.TryPlanUninstall(installed, out _, out string pathError));
        Assert.Contains("不安全", pathError);

        var abs = installed with { Files = ["/etc/passwd"] };
        Assert.False(CapabilityLibrary.TryPlanUninstall(abs, out _, out _));

        var badMcp = installed with { Files = [], McpName = "bad name", Mcp = null };
        Assert.False(CapabilityLibrary.TryPlanUninstall(badMcp, out _, out string mcpError));
        Assert.Contains("MCP 名称", mcpError);

        var badPlugin = installed with { Files = [], PluginName = "bad plugin" };
        Assert.False(CapabilityLibrary.TryPlanUninstall(badPlugin, out _, out string pluginError));
        Assert.Contains("插件名", pluginError);

        var valid = installed with
        {
            Files = [".opencode/skills/demo/SKILL.md", "skills/demo/SKILL.md", ".opencode/commands/x.md"],
            McpName = "demo-mcp",
            Mcp = new CapabilityMcp("demo-mcp", "remote", [], [], "https://example.com/mcp", [], true),
        };
        Assert.True(CapabilityLibrary.TryPlanUninstall(valid, out var plan, out string error), error);
        Assert.Equal([".opencode/skills/demo/SKILL.md", ".opencode/commands/x.md"], plan!.Files);
        Assert.Equal("demo-mcp", plan.McpName);
        Assert.Equal("https://example.com/mcp", plan.Mcp!.Url);
    }

    // ---------------------------------------------------------------- manifest

    [Fact]
    public void Manifest_RoundTripsInstalledRecordsIncludingMcpSpec()
    {
        var mcp = new CapabilityMcp("ctx-mcp", "remote", [], [new("X", "1")], "https://example.com/mcp", [new("Authorization", "Bearer t")], false);
        var list = new List<InstalledCapability>
        {
            new("remote-skill", "1.0.0", "Remote Skill", CapabilityKind.Skill, "2026-12-25T00:00:00.0000000+00:00",
                [".opencode/skills/remote/SKILL.md", ".opencode/commands/x.md"], "", "", null),
            new("ctx-pack", "2.0.0", "Context", CapabilityKind.Mcp, "2026-12-25T00:00:01.0000000+00:00",
                [], "ctx-mcp", "", mcp),
        };
        string json = CapabilityLibrary.SerializeManifest(list);
        Assert.Contains("\"version\": 1", json);
        Assert.Contains("remote-skill", json);

        Assert.True(CapabilityLibrary.TryParseManifest(json, out var parsed, out string error), error);
        Assert.Equal(2, parsed.Count);
        var skill = parsed.Single(x => x.Id == "remote-skill");
        Assert.Equal(CapabilityKind.Skill, skill.Kind);
        Assert.Equal([".opencode/skills/remote/SKILL.md", ".opencode/commands/x.md"], skill.Files);
        Assert.Null(skill.Mcp);
        var mcpItem = parsed.Single(x => x.Id == "ctx-pack");
        Assert.Equal(CapabilityKind.Mcp, mcpItem.Kind);
        Assert.Equal("ctx-mcp", mcpItem.McpName);
        Assert.NotNull(mcpItem.Mcp);
        Assert.Equal("remote", mcpItem.Mcp!.Transport);
        Assert.Equal("https://example.com/mcp", mcpItem.Mcp.Url);
        Assert.False(mcpItem.Mcp.Enabled);
        Assert.Equal("Bearer t", mcpItem.Mcp.Headers.Single(kv => kv.Key == "Authorization").Value);

        Assert.True(CapabilityLibrary.TryParseManifest("", out var empty, out _));
        Assert.Empty(empty);
        Assert.True(CapabilityLibrary.TryParseManifest(null, out var empty2, out _));
        Assert.Empty(empty2);
    }

    [Theory]
    [InlineData("bad json", "{ bad", "合法 JSON")]
    [InlineData("top array", "[]", "顶层")]
    [InlineData("missing installed", "{\"version\":1}", "installed")]
    [InlineData("bad id", "{\"installed\":[{\"id\":\"Bad\",\"version\":\"1\",\"kind\":\"skill\"}]}", "id")]
    [InlineData("duplicate id", "{\"installed\":[{\"id\":\"a\",\"version\":\"1\",\"kind\":\"skill\"},{\"id\":\"a\",\"version\":\"1\",\"kind\":\"skill\"}]}", "重复")]
    [InlineData("bad kind", "{\"installed\":[{\"id\":\"a\",\"version\":\"1\",\"kind\":\"wat\"}]}", "kind")]
    [InlineData("unsafe file", "{\"installed\":[{\"id\":\"a\",\"version\":\"1\",\"kind\":\"skill\",\"files\":[\"../x.md\"]}]}", "不安全")]
    [InlineData("bad mcp", "{\"installed\":[{\"id\":\"a\",\"version\":\"1\",\"kind\":\"mcp\",\"mcpName\":\"bad name\",\"mcp\":{\"transport\":\"local\",\"command\":[\"x\"]}}]}", "mcpName")]
    public void Manifest_RejectsMalformedOrUnsafeContent(string name, string json, string expected)
    {
        _ = name;
        Assert.False(CapabilityLibrary.TryParseManifest(json, out _, out string error));
        Assert.Contains(expected, error);
    }

    [Fact]
    public void NormalizePack_SanitizesTextAndClipsLimits()
    {
        string longName = new string('N', 200);
        string longDesc = new string('D', 800);
        var raw = new CapabilityPack(
            "sanitize", "  " + longName + "\n\t ", longDesc, CapabilityKind.Plugin, "1.0", " A\r\nB ", "", [" T1 ", "t1", "", new string('x', 50)],
            0, "", [], null, "opencode-notify");
        var pack = NormalizeOrThrow(raw);
        Assert.True(pack.Name.Length <= CapabilityLibrary.MaxNameLength);
        Assert.True(pack.Description.Length <= CapabilityLibrary.MaxDescriptionChars);
        Assert.Equal("A B", pack.Author);
        Assert.Equal(2, pack.Tags.Count);
        Assert.Equal("t1", pack.Tags[0]);
        Assert.True(pack.Tags[1].Length <= CapabilityLibrary.MaxTagLength);
        Assert.Equal(64, pack.Sha256.Length);
        Assert.Equal(64, pack.Sha256.ToLowerInvariant().Length);
    }
}
