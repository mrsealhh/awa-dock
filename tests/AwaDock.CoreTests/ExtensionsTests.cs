using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class ExtensionsTests
{
    const string FullConfig = """
    {
      "$schema": "https://opencode.ai/config.json",
      "theme": "tokyo-night",
      "unknown": { "nested": [1, 2, 3] },
      "mcp": {
        "filesystem": {
          "type": "local",
          "command": ["npx", "-y", "@modelcontextprotocol/server-filesystem", "."],
          "environment": { "DEBUG": "1" },
          "enabled": false,
          "custom": { "keep": true }
        },
        "context7": {
          "type": "remote",
          "url": "https://mcp.context7.com/mcp",
          "headers": { "Authorization": "Bearer token" }
        }
      },
      "plugin": ["opencode-gitlab", "opencode-notify"]
    }
    """;

    static McpServerDraft LocalDraft(string name = "local-demo", bool enabled = true) =>
        new(name, "local", ["npx", "-y", "demo-mcp"], string.Empty, enabled,
            [new("DEBUG", "1")]);

    static McpServerDraft RemoteDraft(string name = "remote-demo", bool enabled = true) =>
        new(name, "remote", Array.Empty<string>(), "https://example.com/mcp", enabled,
            Headers: [new("X-Token", "abc")]);

    [Fact]
    public void ParseSnapshot_ReadsMcpSkillsPluginsAndUnknownKeysArePreservedOnEdit()
    {
        Assert.True(OpenCodeConfigDocument.TryParse(FullConfig, out var doc, out string error));
        Assert.Equal(string.Empty, error);
        Assert.NotNull(doc);
        Assert.Equal("https://opencode.ai/config.json", doc!.SchemaUrl);

        var servers = doc.ReadMcpServers();
        Assert.Equal(2, servers.Count);
        var fs = servers.Single(s => s.Name == "filesystem");
        Assert.Equal("local", fs.Transport);
        Assert.Equal(["npx", "-y", "@modelcontextprotocol/server-filesystem", "."], fs.Command);
        Assert.Equal("1", fs.Environment.Single(kv => kv.Key == "DEBUG").Value);
        Assert.False(fs.Enabled);
        Assert.Equal("opencode.json", fs.Source);

        var ctx = servers.Single(s => s.Name == "context7");
        Assert.Equal("remote", ctx.Transport);
        Assert.Equal("https://mcp.context7.com/mcp", ctx.Url);
        Assert.True(ctx.Enabled); // enabled 缺省视为启用
        Assert.Equal("Bearer token", ctx.Headers.Single(kv => kv.Key == "Authorization").Value);

        var plugins = doc.ReadPlugins();
        Assert.Equal(2, plugins.Count);
        Assert.All(plugins, p => Assert.True(p.Enabled));

        Assert.Equal(string.Empty, doc.SetMcpEnabled("filesystem", true));
        string json = doc.ToJson();
        Assert.Contains("\n", json);
        Assert.Contains("  \"$schema\"", json);

        var root = JsonNode.Parse(json)!.AsObject();
        Assert.Equal("tokyo-night", root["theme"]!.GetValue<string>());
        Assert.Equal(3, root["unknown"]!["nested"]!.AsArray().Count);
        Assert.True(root["mcp"]!["filesystem"]!["enabled"]!.GetValue<bool>());
        Assert.True(root["mcp"]!["filesystem"]!["custom"]!["keep"]!.GetValue<bool>());
        Assert.Equal("https://opencode.ai/config.json", root["$schema"]!.GetValue<string>());
        Assert.Equal(["opencode-gitlab", "opencode-notify"], root["plugin"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray());

        // 完整快照包含 skills 汇总
        var skill = ExtensionsCatalog.ParseSkillMarkdown(".opencode/skills/demo/SKILL.md", "---\nname: demo\ndescription: demo desc\n---\n# Body\ncontent");
        var snap = ExtensionsCatalog.ParseJsonSnapshot(FullConfig, "/ws/opencode.json", true, [skill]);
        Assert.Equal("/ws/opencode.json", snap.ConfigPath);
        Assert.True(snap.Exists);
        Assert.Equal(2, snap.McpServers.Count);
        Assert.Equal(1, snap.EnabledMcpCount);
        Assert.Single(snap.Skills);
        Assert.Equal(2, snap.Plugins.Count);
        Assert.Equal(string.Empty, snap.Error);
        Assert.Equal("2 MCP · 1 Skills · 2 插件", ExtensionsCatalog.Summarize(snap));
        Assert.Equal("尚未加载", ExtensionsCatalog.Summarize(null));
    }

    [Fact]
    public void ParseJsonSnapshot_MissingFileAndMalformedJsonReturnClearErrors()
    {
        var missing = ExtensionsCatalog.ParseJsonSnapshot(null, "/ws/opencode.json", false);
        Assert.False(missing.Exists);
        Assert.Equal(string.Empty, missing.Error);
        Assert.Empty(missing.McpServers);
        Assert.Empty(missing.Plugins);

        Assert.False(OpenCodeConfigDocument.TryParse("{ not json", out var doc, out string err));
        Assert.Null(doc);
        Assert.Contains("解析失败", err);

        Assert.False(OpenCodeConfigDocument.TryParse("", out _, out string emptyErr));
        Assert.Contains("为空", emptyErr);

        Assert.False(OpenCodeConfigDocument.TryParse("[1,2,3]", out _, out string topErr));
        Assert.Contains("顶层", topErr);

        var malformed = ExtensionsCatalog.ParseJsonSnapshot("{ bad", "/ws/opencode.json", true);
        Assert.True(malformed.Exists);
        Assert.Contains("解析失败", malformed.Error);
        Assert.Empty(malformed.McpServers);

        // 损坏文件不会被 TryParse 自动生成新内容
        Assert.False(OpenCodeConfigDocument.TryParse("{\"mcp\": ", out var weird, out _));
        Assert.Null(weird);
    }

    [Fact]
    public void McpMutations_AddUpdateToggleRemoveLocalAndRemote_PreserveUnknownRootKeys()
    {
        Assert.True(OpenCodeConfigDocument.TryParse("{\"$schema\":\"s\",\"keep\":123,\"mcp\":{\"exist\":{\"type\":\"local\",\"command\":[\"a\"]}}}", out var doc, out _));
        Assert.Equal(string.Empty, doc!.AddOrUpdateMcpServer(LocalDraft("local-one", enabled: false)));
        Assert.Equal(string.Empty, doc.AddOrUpdateMcpServer(RemoteDraft("remote-one", enabled: true)));

        var servers = doc.ReadMcpServers();
        Assert.Equal(3, servers.Count);
        var local = servers.Single(s => s.Name == "local-one");
        Assert.Equal("local", local.Transport);
        Assert.Equal(["npx", "-y", "demo-mcp"], local.Command);
        Assert.Equal("1", local.Environment.Single().Value);
        Assert.False(local.Enabled);

        var remote = servers.Single(s => s.Name == "remote-one");
        Assert.Equal("remote", remote.Transport);
        Assert.Equal("https://example.com/mcp", remote.Url);
        Assert.Equal("abc", remote.Headers.Single(kv => kv.Key == "X-Token").Value);
        Assert.True(remote.Enabled);

        // 同名更新不新增条目
        Assert.Equal(string.Empty, doc.AddOrUpdateMcpServer(new McpServerDraft("local-one", "local", ["node", "server.js"], string.Empty, true)));
        Assert.Equal(3, doc.ReadMcpServers().Count);
        Assert.Equal(["node", "server.js"], doc.ReadMcpServers().Single(s => s.Name == "local-one").Command);

        Assert.Equal(string.Empty, doc.SetMcpEnabled("remote-one", false));
        Assert.False(doc.ReadMcpServers().Single(s => s.Name == "remote-one").Enabled);
        Assert.Contains("未找到", doc.SetMcpEnabled("nope", true));
        Assert.Contains("未找到", doc.RemoveMcp("nope"));

        Assert.Equal(string.Empty, doc.RemoveMcp("remote-one"));
        Assert.Equal(2, doc.ReadMcpServers().Count);

        var root = JsonNode.Parse(doc.ToJson())!.AsObject();
        Assert.Equal("s", root["$schema"]!.GetValue<string>());
        Assert.Equal(123, root["keep"]!.GetValue<int>());
    }

    [Fact]
    public void CreateNewDocument_WritesMinimalSchemaAndCreatesConfigOnFirstMutation()
    {
        var doc = OpenCodeConfigDocument.CreateNew();
        var root = JsonNode.Parse(doc.ToJson())!.AsObject();
        Assert.Single(root);
        Assert.Equal(ExtensionsCatalog.DefaultSchemaUrl, root["$schema"]!.GetValue<string>());
        Assert.Empty(doc.ReadMcpServers());
        Assert.Empty(doc.ReadPlugins());

        Assert.Equal(string.Empty, doc.AddPlugin("opencode-gitlab"));
        Assert.Equal(string.Empty, doc.AddOrUpdateMcpServer(RemoteDraft()));
        Assert.Single(doc.ReadPlugins());
        Assert.Single(doc.ReadMcpServers());
        // 第一次写入 mcp 时自动创建 mcp 对象
        Assert.True(JsonNode.Parse(doc.ToJson())!.AsObject().ContainsKey("mcp"));
    }

    [Fact]
    public void McpValidation_RejectsBadNamesUrlsAndEmptyCommands()
    {
        Assert.Contains("不能为空", ExtensionsCatalog.ValidateMcpName(""));
        Assert.Contains("不能为空", ExtensionsCatalog.ValidateMcpName("   "));
        Assert.Contains("首尾", ExtensionsCatalog.ValidateMcpName(" bad"));
        Assert.Contains("只能包含", ExtensionsCatalog.ValidateMcpName("bad name"));
        Assert.Contains("控制字符", ExtensionsCatalog.ValidateMcpName("bad\nname"));
        Assert.Contains("超过", ExtensionsCatalog.ValidateMcpName(new string('a', 65)));
        Assert.Equal(string.Empty, ExtensionsCatalog.ValidateMcpName("my-server_1.ok@scope/x"));

        Assert.Contains("不能为空", ExtensionsCatalog.ValidateUrl(""));
        Assert.Contains("合法 URL", ExtensionsCatalog.ValidateUrl("not-a-url"));
        Assert.Contains("http 或 https", ExtensionsCatalog.ValidateUrl("ftp://example.com/mcp"));
        Assert.Contains("http 或 https", ExtensionsCatalog.ValidateUrl("javascript:alert(1)"));
        Assert.Contains("空白", ExtensionsCatalog.ValidateUrl("https://example.com/a b"));
        Assert.Equal(string.Empty, ExtensionsCatalog.ValidateUrl("https://example.com/mcp"));
        Assert.Equal(string.Empty, ExtensionsCatalog.ValidateUrl("http://localhost:8080/mcp"));

        Assert.Contains("不能为空", ExtensionsCatalog.ValidateCommand(Array.Empty<string>()));
        Assert.Contains("不能为空", ExtensionsCatalog.ValidateCommand(["   "]));
        Assert.Contains("控制字符", ExtensionsCatalog.ValidateCommand(["npx", "bad\narg"]));
        Assert.Contains("超过上限", ExtensionsCatalog.ValidateCommand(Enumerable.Repeat("a", 65).ToArray()));
        Assert.Equal(string.Empty, ExtensionsCatalog.ValidateCommand(["npx", "-y"]));

        var badDraft = new McpServerDraft("ok", "local", [], string.Empty, true);
        Assert.Contains("命令不能为空", ExtensionsCatalog.ValidateDraft(badDraft));
        Assert.Contains("地址不能为空", ExtensionsCatalog.ValidateDraft(new McpServerDraft("ok", "remote", [], "", true)));
        Assert.Contains("local 或 remote", ExtensionsCatalog.ValidateDraft(new McpServerDraft("ok", "other", [], "", true)));
        Assert.Contains("环境变量", ExtensionsCatalog.ValidateDraft(new McpServerDraft("ok", "local", ["npx"], "", true,
            Environment: [new("BAD KEY", "v")])));

        Assert.True(OpenCodeConfigDocument.TryParse("{}", out var doc, out _));
        Assert.Contains("命令不能为空", doc!.AddOrUpdateMcpServer(badDraft));
        Assert.Equal("{}", doc.ToJson().Trim());
    }

    [Fact]
    public void PluginMutations_AddToggleDisableRemove_UseDisabledMetadata()
    {
        Assert.True(OpenCodeConfigDocument.TryParse("{\"$schema\":\"s\",\"keep\":true,\"plugin\":[\"existing\"]}", out var doc, out _));
        Assert.Equal(string.Empty, doc!.AddPlugin("opencode-gitlab"));
        Assert.Equal(string.Empty, doc.AddPlugin("opencode-gitlab")); // 重复添加不重复
        Assert.Equal(["existing", "opencode-gitlab"], doc.ReadPlugins().Select(p => p.Name).ToArray());

        Assert.Contains("不能为空", doc.AddPlugin(""));
        Assert.Contains("空白", doc.AddPlugin("bad name"));
        Assert.Contains("只能包含", doc.AddPlugin("bad;name"));

        Assert.Equal(string.Empty, doc.SetPluginEnabled("existing", false));
        var plugins = doc.ReadPlugins();
        Assert.False(plugins.Single(p => p.Name == "existing").Enabled);
        Assert.True(plugins.Single(p => p.Name == "opencode-gitlab").Enabled);

        var root = JsonNode.Parse(doc.ToJson())!.AsObject();
        Assert.Equal(["opencode-gitlab"], root["plugin"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray());
        Assert.False(root.ContainsKey("existing"));
        Assert.True(root["keep"]!.GetValue<bool>());
        Assert.Equal("existing", root[ExtensionsCatalog.DisabledPluginsMetaKey]!["disabledPlugins"]!.AsArray().Single()!.GetValue<string>());

        Assert.Equal(string.Empty, doc.SetPluginEnabled("existing", true));
        Assert.True(doc.ReadPlugins().Single(p => p.Name == "existing").Enabled);
        var afterEnable = JsonNode.Parse(doc.ToJson())!.AsObject();
        Assert.False(afterEnable.ContainsKey(ExtensionsCatalog.DisabledPluginsMetaKey));

        Assert.Contains("未找到", doc.SetPluginEnabled("missing", true));
        Assert.Equal(string.Empty, doc.RemovePlugin("opencode-gitlab"));
        Assert.Equal(["existing"], doc.ReadPlugins().Select(p => p.Name).ToArray());
        Assert.Contains("未找到", doc.RemovePlugin("opencode-gitlab"));
    }

    [Fact]
    public void PluginToggleOnConfigWithoutPluginArray_AddsAndDisablesCleanly()
    {
        Assert.True(OpenCodeConfigDocument.TryParse("{\"theme\":\"x\"}", out var doc, out _));
        Assert.Contains("未找到", doc!.SetPluginEnabled("p1", false));
        Assert.Equal(string.Empty, doc.AddPlugin("p1"));
        Assert.Equal(string.Empty, doc.SetPluginEnabled("p1", false));
        Assert.False(doc.ReadPlugins().Single().Enabled);
        Assert.Equal(string.Empty, doc.RemovePlugin("p1"));
        Assert.Empty(doc.ReadPlugins());
        var root = JsonNode.Parse(doc.ToJson())!.AsObject();
        Assert.False(root.ContainsKey("plugin"));
        Assert.False(root.ContainsKey(ExtensionsCatalog.DisabledPluginsMetaKey));
        Assert.Equal("x", root["theme"]!.GetValue<string>());
    }

    [Fact]
    public void ParseSkillMarkdown_ParsesFrontmatterBodyAndDerivesNames()
    {
        string content = "\uFEFF---\r\nname: code-review\r\ndescription: \"Review my code\"\r\nignored-key: value\r\n---\r\n# Code Review\r\n\r\nCheck **diff** carefully.\r\n";
        var skill = ExtensionsCatalog.ParseSkillMarkdown(@".opencode\skills\folder\SKILL.md", content);
        Assert.Equal("code-review", skill.Name);
        Assert.Equal("Review my code", skill.Description);
        Assert.Equal(".opencode/skills/folder/SKILL.md", skill.Path);
        Assert.Equal("workspace", skill.Scope);
        Assert.StartsWith("# Code Review", skill.Preview);
        Assert.Contains("Check **diff** carefully.", skill.Preview);
        Assert.DoesNotContain("name:", skill.Preview);

        var skillDir = ExtensionsCatalog.ParseSkillMarkdown(".opencode/skills/release-notes/SKILL.md", "Just body text\nsecond line", "global");
        Assert.Equal("release-notes", skillDir.Name);
        Assert.Equal("global", skillDir.Scope);
        Assert.Equal("Just body text", skillDir.Description);
        Assert.Contains("Just body text", skillDir.Preview);

        var command = ExtensionsCatalog.ParseSkillMarkdown(".opencode/commands/deploy.md", "# Deploy\nRun deploy steps");
        Assert.Equal("deploy", command.Name);
        Assert.Equal("Deploy", command.Description);
        Assert.Contains("Run deploy steps", command.Preview);

        var noClosing = ExtensionsCatalog.ParseSkillMarkdown("notes.md", "---\nname: broken\nbody text");
        Assert.Equal("notes", noClosing.Name);
        Assert.Contains("---", noClosing.Preview);
    }

    [Fact]
    public void ParseSkillMarkdown_ClipsLongPreviewAndDescription()
    {
        string body = new string('x', ExtensionsCatalog.MaxSkillPreviewChars + 1000);
        string desc = new string('d', ExtensionsCatalog.MaxPluginDescriptionChars + 50);
        var skill = ExtensionsCatalog.ParseSkillMarkdown(".opencode/skills/long/SKILL.md", "---\nname: long\ndescription: " + desc + "\n---\n" + body);
        Assert.Equal("long", skill.Name);
        Assert.True(skill.Description.Length <= ExtensionsCatalog.MaxPluginDescriptionChars);
        Assert.EndsWith("…", skill.Description);
        Assert.True(skill.Preview.Length <= ExtensionsCatalog.MaxSkillPreviewChars + 2);
        Assert.EndsWith("…", skill.Preview);
        Assert.True(skill.Preview.Length < body.Length);
        Assert.Equal(ExtensionsCatalog.MaxSkillPreviewChars + 2, ExtensionsCatalog.ClipText(new string('a', 5000), ExtensionsCatalog.MaxSkillPreviewChars).Length);
        Assert.Equal("short", ExtensionsCatalog.ClipText("short", 100));
        Assert.Equal(string.Empty, ExtensionsCatalog.ClipText("anything", 0));
    }

    [Fact]
    public void SplitCommandLine_HandlesQuotesAndSpaces()
    {
        Assert.Empty(ExtensionsCatalog.SplitCommandLine("   "));
        Assert.Equal(["npx", "-y", "pkg"], ExtensionsCatalog.SplitCommandLine("npx -y pkg").ToArray());
        Assert.Equal(["node", "C:\\Program Files\\server.js", "--flag"], ExtensionsCatalog.SplitCommandLine("node \"C:\\Program Files\\server.js\" --flag").ToArray());
        Assert.Equal(["cmd", "a b", "c"], ExtensionsCatalog.SplitCommandLine("  cmd   \"a b\"   c ").ToArray());
    }

    [Fact]
    public void Limits_AreEnforcedForServersPluginsArgsAndEnvironment()
    {
        Assert.True(OpenCodeConfigDocument.TryParse("{}", out var doc, out _));
        for (int i = 0; i < ExtensionsCatalog.MaxMcpServers; i++)
            Assert.Equal(string.Empty, doc!.AddOrUpdateMcpServer(new McpServerDraft("s" + i, "local", ["echo"], string.Empty, true)));
        Assert.Contains("上限", doc!.AddOrUpdateMcpServer(new McpServerDraft("overflow", "local", ["echo"], string.Empty, true)));
        // 更新已有条目不受上限影响
        Assert.Equal(string.Empty, doc.AddOrUpdateMcpServer(new McpServerDraft("s0", "local", ["echo", "updated"], string.Empty, true)));
        Assert.Equal(ExtensionsCatalog.MaxMcpServers, doc.ReadMcpServers().Count);

        Assert.True(OpenCodeConfigDocument.TryParse("{}", out var pluginDoc, out _));
        for (int i = 0; i < ExtensionsCatalog.MaxPlugins; i++)
            Assert.Equal(string.Empty, pluginDoc!.AddPlugin("plugin-" + i));
        Assert.Contains("上限", pluginDoc!.AddPlugin("plugin-overflow"));
        Assert.Contains("上限", ExtensionsCatalog.ValidateCommand(Enumerable.Repeat("a", ExtensionsCatalog.MaxCommandArgs + 1).ToArray()));
        Assert.Contains("上限", ExtensionsCatalog.ValidateDraft(new McpServerDraft("ok", "local", ["npx"], string.Empty, true,
            Environment: Enumerable.Range(0, ExtensionsCatalog.MaxEnvEntries + 1).Select(i => new KeyValuePair<string, string>("K" + i, "v")).ToArray())));
    }

    [Fact]
    public void ConfigPathAndSnapshotEmptyHelpers_Work()
    {
        Assert.EndsWith("opencode.json", ExtensionsCatalog.ConfigPathFor("C:\\ws"));
        string empty = ExtensionsCatalog.ConfigPathFor("   ");
        Assert.Equal("opencode.json", empty);
        var snap = ExtensionsSnapshot.Empty("/x/opencode.json", "boom");
        Assert.False(snap.Exists);
        Assert.Equal("boom", snap.Error);
        Assert.False(snap.EnabledMcpCount > 0);
        Assert.Equal(0, snap.EnabledPluginCount);
    }
}
