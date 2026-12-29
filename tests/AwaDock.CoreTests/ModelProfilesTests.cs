using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class ModelProfilesTests
{
    static IReadOnlyList<AcpConfigOption> SampleOptions(string mode = "build", string effort = "default")
    {
        return
        [
            new AcpConfigOption("model", "Model", "model", "select", "deepseek/deepseek-v4-pro",
            [
                new AcpConfigOptionValue("deepseek/deepseek-v4-pro", "DeepSeek / DeepSeek V4 Pro"),
                new AcpConfigOptionValue("deepseek/deepseek-flash", "DeepSeek / DeepSeek V4.1 Flash"),
            ]),
            new AcpConfigOption("effort", "Effort", "thought_level", "select", effort,
            [
                new AcpConfigOptionValue("low", "Low"),
                new AcpConfigOptionValue("high", "High"),
                new AcpConfigOptionValue("default", "Default"),
            ]),
            new AcpConfigOption("mode", "Session Mode", "mode", "select", mode,
            [
                new AcpConfigOptionValue("build", "Build", "The default agent."),
                new AcpConfigOptionValue("plan", "Plan", "Read-only planning."),
            ]),
        ];
    }

    static ModelProfile Profile(
        string model = "deepseek/deepseek-v4-pro",
        string effort = "high",
        string mode = "plan",
        ModelRole role = ModelRole.Main) =>
        new("prof-test", "Test", role, "opencode", "acc-opencode", model, effort, mode);

    [Fact]
    public void Providers_ContainExpectedPresetsWithKindsAndHints()
    {
        var ids = ModelProfiles.Providers.Select(p => p.Id).ToList();
        Assert.Equal(8, ids.Count);
        foreach (string id in new[] { "opencode", "claude", "codex", "anthropic", "openai", "deepseek", "ollama", "custom" })
            Assert.Contains(id, ids);
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(ProviderKind.BuiltInCli, ModelProfiles.Provider("opencode")!.Kind);
        Assert.Equal(ProviderKind.BuiltInCli, ModelProfiles.Provider("claude")!.Kind);
        Assert.Equal(ProviderKind.BuiltInCli, ModelProfiles.Provider("codex")!.Kind);
        Assert.Equal(ProviderKind.Anthropic, ModelProfiles.Provider("anthropic")!.Kind);
        Assert.Equal(ProviderKind.OpenAICompatible, ModelProfiles.Provider("openai")!.Kind);
        Assert.Equal(ProviderKind.OpenAICompatible, ModelProfiles.Provider("deepseek")!.Kind);
        Assert.Equal(ProviderKind.Ollama, ModelProfiles.Provider("ollama")!.Kind);
        Assert.Equal(ProviderKind.Custom, ModelProfiles.Provider("custom")!.Kind);
        Assert.Equal(string.Empty, ModelProfiles.Provider("opencode")!.DefaultBaseUrl);
        Assert.Equal("ANTHROPIC_API_KEY", ModelProfiles.Provider("anthropic")!.EnvVarHint);
        Assert.Equal("https://api.openai.com/v1", ModelProfiles.Provider("openai")!.DefaultBaseUrl);
        foreach (var p in ModelProfiles.Providers)
        {
            Assert.False(string.IsNullOrWhiteSpace(p.Name));
            Assert.False(string.IsNullOrWhiteSpace(p.AuthHint));
        }
        Assert.Null(ModelProfiles.Provider("nope"));
    }

    [Fact]
    public void Defaults_HaveCliAccountsProfilesAndPerRoleDefaults()
    {
        var doc = ModelProfilesDocument.CreateDefaults();
        Assert.Equal(ModelProfiles.CurrentVersion, doc.Version);
        Assert.Equal(3, doc.Accounts.Count);
        Assert.All(doc.Accounts, a =>
        {
            Assert.Equal(AccountAuthType.CliLogin, a.AuthType);
            Assert.Equal(string.Empty, a.EnvVar);
            Assert.True(ModelProfiles.Provider(a.ProviderId) is not null);
        });
        Assert.Contains(doc.Accounts, a => a.Id == "acc-opencode" && a.ProviderId == "opencode");
        Assert.Contains(doc.Accounts, a => a.Id == "acc-claude" && a.ProviderId == "claude");
        Assert.Contains(doc.Accounts, a => a.Id == "acc-codex" && a.ProviderId == "codex");

        Assert.True(doc.Profiles.Count >= 4);
        foreach (var role in ModelProfiles.Roles)
        {
            Assert.True(doc.DefaultProfiles.TryGetValue(ModelProfiles.RoleKey(role), out string? defId));
            var def = doc.Profiles.Single(p => p.Id == defId);
            Assert.Equal(role, def.Role);
            Assert.False(string.IsNullOrWhiteSpace(def.Model));
        }
        var main = doc.Profiles.Single(p => p.Id == doc.DefaultProfiles["main"]);
        Assert.Equal("opencode", main.ProviderId);
        Assert.Equal("deepseek/deepseek-v4-pro", main.Model);
        Assert.Equal("build", main.Mode);
        var plan = doc.Profiles.Single(p => p.Id == doc.DefaultProfiles["plan"]);
        Assert.Equal("plan", plan.Mode);
        Assert.Contains(doc.Profiles, p => p.Role == ModelRole.Subagent);
        Assert.Equal(ModelProfiles.Providers.Count, doc.EnabledProviders.Count);

        var again = doc.Normalize();
        Assert.Equal(doc.Profiles.Select(p => p.Id), again.Profiles.Select(p => p.Id));
        Assert.Equal(doc.Accounts.Select(a => a.Id), again.Accounts.Select(a => a.Id));
        Assert.Equal(doc.DefaultProfiles, again.DefaultProfiles);
    }

    [Fact]
    public void JsonRoundTrip_UsesSourceGenAndNeverStoresPlaintextSecret()
    {
        var doc = ModelProfilesDocument.CreateDefaults().Clone();
        doc.Accounts.Add(new AccountEntry("acc-deepseek", "团队 DeepSeek", "deepseek", AccountAuthType.EnvKey,
            "DEEPSEEK_API_KEY", "环境变量读取", "ready"));
        var normalized = doc.Normalize();
        string json = JsonSerializer.Serialize(normalized, ModelProfilesJsonContext.Default.ModelProfilesDocument);

        Assert.Contains("\"version\":1", json);
        Assert.Contains("\"defaultProfiles\"", json);
        Assert.Contains("\"authType\":\"EnvKey\"", json);
        Assert.Contains("\"role\":\"Main\"", json);
        Assert.Contains("DEEPSEEK_API_KEY", json);
        Assert.DoesNotContain("sk-", json);

        var back = JsonSerializer.Deserialize(json, ModelProfilesJsonContext.Default.ModelProfilesDocument);
        Assert.NotNull(back);
        var copy = back!.Normalize();
        Assert.Equal(normalized.Accounts.Count, copy.Accounts.Count);
        Assert.Equal(normalized.Profiles.Count, copy.Profiles.Count);
        Assert.Equal(normalized.DefaultProfiles["main"], copy.DefaultProfiles["main"]);
        var acc = copy.Accounts.Single(a => a.Id == "acc-deepseek");
        Assert.Equal(AccountAuthType.EnvKey, acc.AuthType);
        Assert.Equal("DEEPSEEK_API_KEY", acc.EnvVar);
        var plan = copy.Profiles.Single(p => p.Id == "prof-plan");
        Assert.Equal(ModelRole.Plan, plan.Role);
        Assert.Equal("plan", plan.Mode);
        Assert.Equal("high", plan.Effort);
    }

    [Fact]
    public void Normalize_TrimsDedupesDropsInvalidEntriesAndClearsSecretLikeEnv()
    {
        var doc = new ModelProfilesDocument
        {
            Accounts =
            [
                new AccountEntry(" a1 ", " 主账号 ", " OPENCODE ", AccountAuthType.CliLogin, "sk-secret", "  备注  ", " ready "),
                new AccountEntry("A1", "重复账号", "openai", AccountAuthType.EnvKey, "OPENAI_API_KEY"),
                new AccountEntry("", "空 id", "openai", AccountAuthType.None),
                new AccountEntry("a2", "  ", "unknown-provider", AccountAuthType.None, "BAD-NAME"),
            ],
            Profiles =
            [
                new ModelProfile(" p1 ", " 主力 ", ModelRole.Main, " OPENCODE ", "a1", " deepseek/deepseek-v4-pro ", "HIGH", "Plan"),
                new ModelProfile("P1", "重复配置", ModelRole.Main, "opencode", "a1", "x"),
                new ModelProfile("p2", "", ModelRole.Main, "opencode", "a1", "x"),
                new ModelProfile("p3", "空模型", ModelRole.Main, "opencode", "a1", "  "),
                new ModelProfile("p4", "非法字段", (ModelRole)99, "opencode", "missing-account", "model-x", "extreme", "yolo"),
            ],
            DefaultProfiles = new Dictionary<string, string>
            {
                ["main"] = "p1",
                ["plan"] = "missing",
            },
            EnabledProviders = ["openai", "OPENAI", "bad-provider"],
        };

        var result = doc.Normalize();
        Assert.Equal(2, result.Accounts.Count);
        var a1 = result.Accounts.Single(a => a.Id == "a1");
        Assert.Equal("主账号", a1.Label);
        Assert.Equal("opencode", a1.ProviderId);
        Assert.Equal(string.Empty, a1.EnvVar);
        Assert.Equal("备注", a1.Note);
        var a2 = result.Accounts.Single(a => a.Id == "a2");
        Assert.Equal(ModelProfiles.ProviderName("custom"), a2.Label);
        Assert.Equal("custom", a2.ProviderId);
        Assert.Equal(string.Empty, a2.EnvVar);

        Assert.Equal(2, result.Profiles.Count);
        var p1 = result.Profiles.Single(p => p.Id == "p1");
        Assert.Equal("主力", p1.Name);
        Assert.Equal("opencode", p1.ProviderId);
        Assert.Equal("deepseek/deepseek-v4-pro", p1.Model);
        Assert.Equal("high", p1.Effort);
        Assert.Equal("plan", p1.Mode);
        var p4 = result.Profiles.Single(p => p.Id == "p4");
        Assert.Equal(ModelRole.Main, p4.Role);
        Assert.Equal("opencode", p4.ProviderId);
        Assert.Equal(string.Empty, p4.AccountId);
        Assert.Equal(string.Empty, p4.Effort);
        Assert.Equal(string.Empty, p4.Mode);
        Assert.Equal("p1", result.DefaultProfiles["main"]);
        Assert.False(result.DefaultProfiles.ContainsKey("plan"));
        Assert.False(result.DefaultProfiles.ContainsKey("commit"));
        Assert.Equal(["openai"], result.EnabledProviders);
    }

    [Fact]
    public void Normalize_ClearsMismatchedAccountReference_AndReassignsDefaults()
    {
        var doc = new ModelProfilesDocument
        {
            Accounts = [new AccountEntry("a1", "OpenAI 账号", "openai", AccountAuthType.EnvKey, "OPENAI_API_KEY")],
            Profiles =
            [
                new ModelProfile("p1", "不匹配", ModelRole.Main, "deepseek", "a1", "deepseek-chat"),
                new ModelProfile("p2", "匹配", ModelRole.Main, "openai", "a1", "gpt-5"),
            ],
            DefaultProfiles = new Dictionary<string, string> { ["main"] = "p1" },
        };
        var result = doc.Normalize();
        Assert.Equal(string.Empty, result.Profiles.Single(p => p.Id == "p1").AccountId);
        Assert.Equal("a1", result.Profiles.Single(p => p.Id == "p2").AccountId);
        Assert.Equal("p1", result.DefaultProfiles["main"]);

        // 默认配置被删掉后自动落到同角色的下一条配置。
        var next = result.Clone();
        next.Profiles.RemoveAll(p => p.Id == "p1");
        var after = next.Normalize();
        Assert.Equal("p2", after.DefaultProfiles["main"]);
    }

    [Fact]
    public void Normalize_ClampsAccountsAndProfilesToLimits()
    {
        var doc = new ModelProfilesDocument();
        for (int i = 0; i < ModelProfiles.MaxAccounts + 7; i++)
            doc.Accounts.Add(new AccountEntry("a" + i, "账户 " + i, "openai", AccountAuthType.None));
        for (int i = 0; i < ModelProfiles.MaxProfiles + 9; i++)
            doc.Profiles.Add(new ModelProfile("p" + i, "配置 " + i, ModelRole.Main, "openai", "a0", "gpt-" + i));
        var result = doc.Normalize();
        Assert.Equal(ModelProfiles.MaxAccounts, result.Accounts.Count);
        Assert.Equal(ModelProfiles.MaxProfiles, result.Profiles.Count);
        Assert.Equal("p0", result.DefaultProfiles["main"]);
        // 超长字段被裁剪。
        var longName = new string('长', 300);
        var longDoc = new ModelProfilesDocument
        {
            Accounts = [new AccountEntry("a1", longName, "openai", AccountAuthType.None, "", longName)],
            Profiles = [new ModelProfile("p1", longName, ModelRole.Main, "openai", "a1", longName)],
        };
        var longResult = longDoc.Normalize();
        Assert.Equal(ModelProfiles.MaxLabelLength, longResult.Accounts[0].Label.Length);
        Assert.Equal(ModelProfiles.MaxNoteLength, longResult.Accounts[0].Note.Length);
        Assert.Equal(ModelProfiles.MaxNameLength, longResult.Profiles[0].Name.Length);
        Assert.Equal(ModelProfiles.MaxModelLength, longResult.Profiles[0].Model.Length);
    }

    [Fact]
    public void Normalize_NullCollectionsFallBackToDefaultsShape()
    {
        var doc = new ModelProfilesDocument
        {
            Accounts = null!,
            Profiles = null!,
            DefaultProfiles = null!,
            EnabledProviders = null!,
        };
        var result = doc.Normalize();
        Assert.Empty(result.Accounts);
        Assert.Empty(result.Profiles);
        Assert.Empty(result.DefaultProfiles);
        Assert.Equal(ModelProfiles.Providers.Count, result.EnabledProviders.Count);
    }

    [Theory]
    [InlineData("OPENAI_API_KEY", true)]
    [InlineData("_private_key_2", true)]
    [InlineData("sk-abc123", false)]
    [InlineData("sk-proj-123456", false)]
    [InlineData("1BAD", false)]
    [InlineData("HAS SPACE", false)]
    [InlineData("A=B", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValidEnvVarName_RejectsSecretLikeValues(string? input, bool expected)
    {
        Assert.Equal(expected, ModelProfiles.IsValidEnvVarName(input));
        if (!expected) Assert.Equal(string.Empty, ModelProfiles.NormalizeEnvVar(input));
        else Assert.Equal(input!.Trim(), ModelProfiles.NormalizeEnvVar(input));
    }

    [Fact]
    public void ValidateAccountInput_ChecksLabelProviderAuthAndEnvVar()
    {
        Assert.NotEmpty(ModelProfiles.ValidateAccountInput("", "openai", AccountAuthType.EnvKey, "OPENAI_API_KEY"));
        Assert.NotEmpty(ModelProfiles.ValidateAccountInput("Key", "unknown", AccountAuthType.None, ""));
        Assert.NotEmpty(ModelProfiles.ValidateAccountInput("Key", "openai", AccountAuthType.EnvKey, ""));
        Assert.NotEmpty(ModelProfiles.ValidateAccountInput("Key", "openai", AccountAuthType.EnvKey, "sk-abc"));
        Assert.NotEmpty(ModelProfiles.ValidateAccountInput("Key", "openai", AccountAuthType.CliLogin, "sk-abc"));
        Assert.NotEmpty(ModelProfiles.ValidateAccountInput(new string('x', 200), "openai", AccountAuthType.None, ""));
        Assert.Empty(ModelProfiles.ValidateAccountInput("OpenCode 本机", "opencode", AccountAuthType.CliLogin, ""));
        Assert.Empty(ModelProfiles.ValidateAccountInput("DeepSeek", "deepseek", AccountAuthType.EnvKey, "DEEPSEEK_API_KEY"));
        Assert.Empty(ModelProfiles.ValidateAccountInput("Ollama 本地", "ollama", AccountAuthType.None, ""));
    }

    [Fact]
    public void ValidateProfileInput_ChecksRequiredFieldsAccountAndEnums()
    {
        var accounts = ModelProfilesDocument.CreateDefaults().Accounts;
        Assert.NotEmpty(ModelProfiles.ValidateProfileInput("", ModelRole.Main, "opencode", "acc-opencode", "m", "", "", accounts));
        Assert.NotEmpty(ModelProfiles.ValidateProfileInput("P", ModelRole.Main, "opencode", "acc-opencode", "", "", "", accounts));
        Assert.NotEmpty(ModelProfiles.ValidateProfileInput("P", ModelRole.Main, "nope", "", "m", "", "", accounts));
        Assert.NotEmpty(ModelProfiles.ValidateProfileInput("P", ModelRole.Main, "opencode", "missing", "m", "", "", accounts));
        Assert.NotEmpty(ModelProfiles.ValidateProfileInput("P", ModelRole.Main, "openai", "acc-opencode", "m", "", "", accounts));
        Assert.NotEmpty(ModelProfiles.ValidateProfileInput("P", (ModelRole)99, "opencode", "acc-opencode", "m", "", "", accounts));
        Assert.NotEmpty(ModelProfiles.ValidateProfileInput("P", ModelRole.Main, "opencode", "acc-opencode", "m", "extreme", "", accounts));
        Assert.NotEmpty(ModelProfiles.ValidateProfileInput("P", ModelRole.Main, "opencode", "acc-opencode", "m", "", "yolo", accounts));
        Assert.NotEmpty(ModelProfiles.ValidateProfileInput(new string('n', 200), ModelRole.Main, "opencode", "acc-opencode", "m", "", "", accounts));
        Assert.NotEmpty(ModelProfiles.ValidateProfileInput("P", ModelRole.Main, "opencode", "acc-opencode", new string('m', 300), "", "", accounts));
        Assert.Empty(ModelProfiles.ValidateProfileInput("主力", ModelRole.Main, "opencode", "acc-opencode", "deepseek/deepseek-v4-pro", "high", "build", accounts));
        Assert.Empty(ModelProfiles.ValidateProfileInput("自定义", ModelRole.Commit, "custom", "", "my-model", "", "", accounts));
    }

    [Fact]
    public void MapToConfigChanges_MatchesExactModelEffortAndModeInOrder()
    {
        var changes = ModelProfiles.MapToConfigChanges(Profile(), SampleOptions());
        Assert.Equal(3, changes.Count);
        Assert.Equal(new ProfileConfigChange("model", "deepseek/deepseek-v4-pro"), changes[0]);
        Assert.Equal(new ProfileConfigChange("effort", "high"), changes[1]);
        Assert.Equal(new ProfileConfigChange("mode", "plan"), changes[2]);
    }

    [Theory]
    [InlineData("deepseek-v4-pro", "high", "plan", "deepseek/deepseek-v4-pro", "high", "plan")]
    [InlineData("DEEPSEEK/DEEPSEEK-V4-PRO", "HIGH", "PLAN", "deepseek/deepseek-v4-pro", "high", "plan")]
    [InlineData("DeepSeek-Flash", "low", "build", "deepseek/deepseek-flash", "low", "build")]
    [InlineData("v4-pro", "High", "Plan", "deepseek/deepseek-v4-pro", "high", "plan")]
    public void MapToConfigChanges_IsCaseInsensitiveAndSupportsModelSuffix(
        string model, string effort, string mode, string expectedModel, string expectedEffort, string expectedMode)
    {
        var changes = ModelProfiles.MapToConfigChanges(Profile(model, effort, mode), SampleOptions());
        Assert.Equal(expectedModel, changes.Single(c => c.ConfigId == "model").Value);
        Assert.Equal(expectedEffort, changes.Single(c => c.ConfigId == "effort").Value);
        Assert.Equal(expectedMode, changes.Single(c => c.ConfigId == "mode").Value);
    }

    [Fact]
    public void MapToConfigChanges_SkipsUnsupportedValuesAndMissingOptions()
    {
        var options = SampleOptions();
        var changes = ModelProfiles.MapToConfigChanges(Profile("unknown/model", "max", "plan"), options);
        // 模型未匹配、effort=max 不在选项里，仅模式可匹配。
        var onlyMode = Assert.Single(changes);
        Assert.Equal(new ProfileConfigChange("mode", "plan"), onlyMode);

        var emptyProfile = Profile("", "", "");
        Assert.Empty(ModelProfiles.MapToConfigChanges(emptyProfile, options));

        Assert.Empty(ModelProfiles.MapToConfigChanges(Profile(), null));
        Assert.Empty(ModelProfiles.MapToConfigChanges(Profile(), Array.Empty<AcpConfigOption>()));
        Assert.Empty(ModelProfiles.MapToConfigChanges(null, options));
    }

    [Fact]
    public void MapToConfigChanges_UsesOptionNamesAndCategoryHeuristics()
    {
        var options = new List<AcpConfigOption>
        {
            new("llm", "模型", "custom", "select", "a", [new AcpConfigOptionValue("a", "A")]),
            new("reasoning", "Reasoning", "thinking", "select", "low", [new AcpConfigOptionValue("low", "Low"), new AcpConfigOptionValue("medium", "Medium")]),
            new("session_mode", "Session Mode", "", "select", "build", [new AcpConfigOptionValue("build", "Build"), new AcpConfigOptionValue("plan", "Plan")]),
        };
        var changes = ModelProfiles.MapToConfigChanges(Profile("a", "Medium", "plan"), options);
        Assert.Equal(3, changes.Count);
        Assert.Equal(new ProfileConfigChange("llm", "a"), changes[0]);
        Assert.Equal(new ProfileConfigChange("reasoning", "medium"), changes[1]);
        Assert.Equal(new ProfileConfigChange("session_mode", "plan"), changes[2]);
    }

    [Fact]
    public void MapToConfigChanges_ModelOptionWithNoValuesAcceptsRawProfileModel()
    {
        var options = new List<AcpConfigOption>
        {
            new("model", "Model", "model", "text", "", Array.Empty<AcpConfigOptionValue>()),
        };
        var changes = ModelProfiles.MapToConfigChanges(Profile("custom-model-x", "", ""), options);
        var change = Assert.Single(changes);
        Assert.Equal("model", change.ConfigId);
        Assert.Equal("custom-model-x", change.Value);
    }

    [Fact]
    public void MapToConfigChanges_DoesNotConfuseModelOptionWithMode()
    {
        var options = new List<AcpConfigOption>
        {
            new("model", "Model", "model", "select", "m1", [new AcpConfigOptionValue("m1", "M1")]),
            new("effort", "Effort", "thought_level", "select", "low", [new AcpConfigOptionValue("low", "Low")]),
        };
        // 没有 mode 选项时不能把 model 当成 mode。
        var changes = ModelProfiles.MapToConfigChanges(Profile("m1", "low", "plan"), options);
        Assert.Equal(2, changes.Count);
        Assert.DoesNotContain(changes, c => c.ConfigId == "mode");
        Assert.Equal("model", changes[0].ConfigId);
        Assert.Equal("m1", changes[0].Value);
        Assert.Equal("effort", changes[1].ConfigId);
    }

    [Fact]
    public void RoleAndLabelHelpers_AreStable()
    {
        Assert.Equal("main", ModelProfiles.RoleKey(ModelRole.Main));
        Assert.Equal("plan", ModelProfiles.RoleKey(ModelRole.Plan));
        Assert.Equal("subagent", ModelProfiles.RoleKey(ModelRole.Subagent));
        Assert.Equal("commit", ModelProfiles.RoleKey(ModelRole.Commit));
        Assert.Equal(ModelRole.Plan, ModelProfiles.ParseRoleKey("PLAN"));
        Assert.Equal(ModelRole.Main, ModelProfiles.ParseRoleKey("unknown"));
        Assert.Equal("主对话", ModelProfiles.RoleLabel(ModelRole.Main));
        Assert.Equal("规划", ModelProfiles.RoleLabel(ModelRole.Plan));
        Assert.Equal("CLI 登录态", ModelProfiles.AuthLabel(AccountAuthType.CliLogin));
        Assert.Equal("默认", ModelProfiles.EffortLabel(""));
        Assert.Equal("High", ModelProfiles.EffortLabel("HIGH"));
        Assert.Equal("Plan", ModelProfiles.ModeLabel("plan"));
    }

    [Fact]
    public void ApiKeyAccount_NormalizesSecretReferenceMetadataWithoutPlaintext()
    {
        Assert.Contains(AccountAuthType.ApiKey, ModelProfiles.AuthTypes);
        Assert.Equal("API Key（安全保存）", ModelProfiles.AuthLabel(AccountAuthType.ApiKey));
        Assert.Equal("AwaDock:account:acc-1", ModelProfiles.AccountSecretKey(" acc-1 "));

        var doc = new ModelProfilesDocument
        {
            Accounts =
            [
                new AccountEntry("acc-1", "团队 Key", "deepseek", AccountAuthType.ApiKey, "", "备注", "ready",
                    "windows-credential", true, "evil/other-key"),
                new AccountEntry("acc-2", "环境变量", "openai", AccountAuthType.EnvKey, "OPENAI_API_KEY", "", "ready",
                    "windows-credential", true, "AwaDock:account:acc-2"),
            ],
        };
        var normalized = doc.Normalize();
        var api = normalized.Accounts.Single(a => a.Id == "acc-1");
        Assert.Equal(AccountAuthType.ApiKey, api.AuthType);
        Assert.True(api.HasSavedSecret);
        Assert.Equal("windows-credential", api.SecretKind);
        Assert.Equal("AwaDock:account:acc-1", api.SecretKeyName);

        // 非 ApiKey 认证不保留已保存密钥标记
        var env = normalized.Accounts.Single(a => a.Id == "acc-2");
        Assert.False(env.HasSavedSecret);
        Assert.Equal(string.Empty, env.SecretKind);
        Assert.Equal(string.Empty, env.SecretKeyName);

        string secretLike = "sk-never-serialize-this";
        string json = JsonSerializer.Serialize(normalized, ModelProfilesJsonContext.Default.ModelProfilesDocument);
        Assert.Contains("\"authType\":\"ApiKey\"", json);
        Assert.Contains("\"hasSavedSecret\":true", json);
        Assert.Contains("\"secretKind\":\"windows-credential\"", json);
        Assert.Contains("\"secretKeyName\":\"AwaDock:account:acc-1\"", json);
        Assert.DoesNotContain(secretLike, json);

        var back = JsonSerializer.Deserialize(json, ModelProfilesJsonContext.Default.ModelProfilesDocument)!.Normalize();
        var apiBack = back.Accounts.Single(a => a.Id == "acc-1");
        Assert.True(apiBack.HasSavedSecret);
        Assert.Equal("windows-credential", apiBack.SecretKind);
        Assert.Equal("AwaDock:account:acc-1", apiBack.SecretKeyName);
        Assert.Empty(ModelProfiles.ValidateAccountInput("Key", "deepseek", AccountAuthType.ApiKey, ""));
        Assert.NotEmpty(ModelProfiles.ValidateAccountInput("Key", "deepseek", AccountAuthType.ApiKey, "sk-abc"));
    }

    [Fact]
    public void LegacyJsonWithoutSecretMetadata_RoundTripsLosslessly()
    {
        const string legacy = """
        {"version":1,"accounts":[{"id":"acc-old","label":"旧账户","providerId":"deepseek","authType":"EnvKey","envVar":"DEEPSEEK_API_KEY","note":"旧备注","status":"ready"}],"profiles":[{"id":"prof-old","name":"旧配置","role":"Main","providerId":"deepseek","accountId":"acc-old","model":"deepseek-chat","effort":"high","mode":"build"}],"defaultProfiles":{"main":"prof-old"},"enabledProviders":["deepseek"]}
        """;
        var parsed = JsonSerializer.Deserialize(legacy, ModelProfilesJsonContext.Default.ModelProfilesDocument);
        Assert.NotNull(parsed);
        var doc = parsed!.Normalize();
        var acc = Assert.Single(doc.Accounts);
        Assert.Equal("acc-old", acc.Id);
        Assert.Equal("旧账户", acc.Label);
        Assert.Equal("deepseek", acc.ProviderId);
        Assert.Equal(AccountAuthType.EnvKey, acc.AuthType);
        Assert.Equal("DEEPSEEK_API_KEY", acc.EnvVar);
        Assert.Equal("旧备注", acc.Note);
        Assert.False(acc.HasSavedSecret);
        Assert.Equal(string.Empty, acc.SecretKind);
        Assert.Equal(string.Empty, acc.SecretKeyName);
        Assert.Equal("deepseek-chat", Assert.Single(doc.Profiles).Model);
    }
}
