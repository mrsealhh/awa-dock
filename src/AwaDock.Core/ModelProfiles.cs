using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace AwaDock.Core;

/// <summary>模型提供方类型。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProviderKind>))]
public enum ProviderKind
{
    BuiltInCli,
    OpenAICompatible,
    Anthropic,
    Ollama,
    Custom,
}

/// <summary>账户认证方式：登录态/环境变量只记录引用；API Key 只通过宿主凭据保险库的安全引用保存，绝不保存明文。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AccountAuthType>))]
public enum AccountAuthType
{
    CliLogin,
    OAuth,
    EnvKey,
    None,
    ApiKey,
}

/// <summary>模型配置在会话流程中承担的角色。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ModelRole>))]
public enum ModelRole
{
    Main,
    Plan,
    Subagent,
    Commit,
}

/// <summary>内置模型提供方预设。</summary>
public sealed record ProviderPreset(
    string Id,
    string Name,
    ProviderKind Kind,
    string DefaultBaseUrl,
    string AuthHint,
    string EnvVarHint);

/// <summary>
/// 统一模型与账户中心里的一个账户条目。只记录登录态类型、环境变量名或安全引用元数据，
/// 绝不包含 API Key 明文；明文仅短暂存在于宿主凭据保险库。
/// </summary>
public sealed record AccountEntry(
    string Id,
    string Label,
    string ProviderId,
    AccountAuthType AuthType,
    string EnvVar = "",
    string Note = "",
    string Status = "",
    string SecretKind = "",
    bool HasSavedSecret = false,
    string SecretKeyName = "");

/// <summary>可复用的模型配置（模型 + 提供方 + 账户 + 思考强度 + 模式）。</summary>
public sealed record ModelProfile(
    string Id,
    string Name,
    ModelRole Role,
    string ProviderId,
    string AccountId,
    string Model,
    string Effort = "",
    string Mode = "");

/// <summary>把模型配置映射到 ACP 会话配置项的目标变更。</summary>
public sealed record ProfileConfigChange(string ConfigId, string Value);

/// <summary>统一模型与账户偏好文档（持久化到 awadock.profiles.v1）。</summary>
public sealed class ModelProfilesDocument
{
    public int Version { get; set; } = ModelProfiles.CurrentVersion;
    public List<AccountEntry> Accounts { get; set; } = new();
    public List<ModelProfile> Profiles { get; set; } = new();
    public Dictionary<string, string> DefaultProfiles { get; set; } = new();
    public List<string> EnabledProviders { get; set; } = new();

    public static ModelProfilesDocument CreateDefaults() => ModelProfiles.CreateDefaultDocument();

    public ModelProfilesDocument Normalize() => ModelProfiles.NormalizeDocument(this);

    public ModelProfilesDocument Clone() => new()
    {
        Version = Version,
        Accounts = new List<AccountEntry>(Accounts ?? new List<AccountEntry>()),
        Profiles = new List<ModelProfile>(Profiles ?? new List<ModelProfile>()),
        DefaultProfiles = DefaultProfiles is null
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(DefaultProfiles, StringComparer.OrdinalIgnoreCase),
        EnabledProviders = new List<string>(EnabledProviders ?? new List<string>()),
    };
}

/// <summary>统一模型与账户中心的纯逻辑：预设、默认值、校验、JSON 持久化与 ACP 配置映射。</summary>
public static class ModelProfiles
{
    public const int CurrentVersion = 1;
    public const int MaxAccounts = 32;
    public const int MaxProfiles = 64;
    public const int MaxIdLength = 64;
    public const int MaxNameLength = 80;
    public const int MaxLabelLength = 80;
    public const int MaxModelLength = 120;
    public const int MaxEnvVarLength = 64;
    public const int MaxNoteLength = 240;
    public const int MaxSecretLength = 4096;
    public const int MaxSecretKindLength = 32;
    public const int MaxSecretKeyLength = 96;
    public const string AccountSecretKeyPrefix = "AwaDock:account:";
    public const string CustomProviderId = "custom";

    public static readonly IReadOnlyList<ProviderPreset> Providers =
    [
        new("opencode", "OpenCode", ProviderKind.BuiltInCli, string.Empty,
            "复用本机 OpenCode CLI 登录态（opencode auth login），AwaDock 不保存密钥", "由 OpenCode CLI 管理"),
        new("claude", "Claude Code", ProviderKind.BuiltInCli, string.Empty,
            "复用本机 Claude Code CLI 登录态（claude login），AwaDock 不保存密钥", "由 Claude Code CLI 管理"),
        new("codex", "Codex", ProviderKind.BuiltInCli, string.Empty,
            "复用本机 Codex CLI 登录态（codex login），AwaDock 不保存密钥", "由 Codex CLI 管理"),
        new("anthropic", "Anthropic", ProviderKind.Anthropic, "https://api.anthropic.com",
            "API Key 通过环境变量注入，界面只记录变量名", "ANTHROPIC_API_KEY"),
        new("openai", "OpenAI", ProviderKind.OpenAICompatible, "https://api.openai.com/v1",
            "API Key 通过环境变量注入，界面只记录变量名", "OPENAI_API_KEY"),
        new("deepseek", "DeepSeek", ProviderKind.OpenAICompatible, "https://api.deepseek.com/v1",
            "API Key 通过环境变量注入，界面只记录变量名", "DEEPSEEK_API_KEY"),
        new("ollama", "Ollama", ProviderKind.Ollama, "http://localhost:11434",
            "本地 Ollama 服务无需密钥，可选环境变量指定服务地址", "OLLAMA_HOST"),
        new(CustomProviderId, "自定义端点", ProviderKind.Custom, string.Empty,
            "任意 OpenAI / Anthropic 兼容端点；密钥通过环境变量注入", "CUSTOM_API_KEY"),
    ];

    public static readonly IReadOnlyList<ModelRole> Roles =
    [
        ModelRole.Main,
        ModelRole.Plan,
        ModelRole.Subagent,
        ModelRole.Commit,
    ];

    public static readonly IReadOnlyList<AccountAuthType> AuthTypes =
    [
        AccountAuthType.CliLogin,
        AccountAuthType.OAuth,
        AccountAuthType.EnvKey,
        AccountAuthType.ApiKey,
        AccountAuthType.None,
    ];

    /// <summary>思考强度候选：空字符串表示交由 Agent 默认。</summary>
    public static readonly IReadOnlyList<string> EffortOptions = ["", "minimal", "low", "medium", "high", "max"];

    /// <summary>会话模式候选：空字符串表示交由 Agent 默认。</summary>
    public static readonly IReadOnlyList<string> ModeOptions = ["", "build", "plan"];

    public static ProviderPreset? Provider(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        string key = id.Trim();
        for (int i = 0; i < Providers.Count; i++)
        {
            if (string.Equals(Providers[i].Id, key, StringComparison.OrdinalIgnoreCase))
                return Providers[i];
        }
        return null;
    }

    public static ProviderPreset CustomProvider => Providers[Providers.Count - 1];

    public static string ProviderName(string? id) => Provider(id)?.Name ?? (string.IsNullOrWhiteSpace(id) ? "未知提供方" : id!.Trim());

    public static string RoleKey(ModelRole role) => role switch
    {
        ModelRole.Plan => "plan",
        ModelRole.Subagent => "subagent",
        ModelRole.Commit => "commit",
        _ => "main",
    };

    public static ModelRole ParseRoleKey(string? key) => (key ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "plan" => ModelRole.Plan,
        "subagent" => ModelRole.Subagent,
        "commit" => ModelRole.Commit,
        _ => ModelRole.Main,
    };

    public static string RoleLabel(ModelRole role) => role switch
    {
        ModelRole.Plan => "规划",
        ModelRole.Subagent => "子代理",
        ModelRole.Commit => "提交",
        _ => "主对话",
    };

    public static string AuthLabel(AccountAuthType auth) => auth switch
    {
        AccountAuthType.CliLogin => "CLI 登录态",
        AccountAuthType.OAuth => "OAuth",
        AccountAuthType.EnvKey => "环境变量 Key",
        AccountAuthType.ApiKey => "API Key（安全保存）",
        _ => "无认证",
    };

    /// <summary>账户凭据在保险库中的约定引用键名：AwaDock:account:&lt;id&gt;。</summary>
    public static string AccountSecretKey(string accountId) =>
        AccountSecretKeyPrefix + (accountId ?? string.Empty).Trim();

    public static string KindLabel(ProviderKind kind) => kind switch
    {
        ProviderKind.BuiltInCli => "本机 CLI",
        ProviderKind.OpenAICompatible => "OpenAI 兼容",
        ProviderKind.Anthropic => "Anthropic",
        ProviderKind.Ollama => "本地 Ollama",
        _ => "自定义端点",
    };

    public static string EffortLabel(string? effort) => NormalizeEffort(effort) switch
    {
        "minimal" => "Minimal",
        "low" => "Low",
        "medium" => "Medium",
        "high" => "High",
        "max" => "Max",
        _ => "默认",
    };

    public static string ModeLabel(string? mode) => NormalizeMode(mode) switch
    {
        "build" => "Build",
        "plan" => "Plan",
        _ => "默认",
    };

    public static string NormalizeEffort(string? effort)
    {
        string v = (effort ?? string.Empty).Trim().ToLowerInvariant();
        return v is "minimal" or "low" or "medium" or "high" or "max" ? v : string.Empty;
    }

    public static string NormalizeMode(string? mode)
    {
        string v = (mode ?? string.Empty).Trim().ToLowerInvariant();
        return v is "build" or "plan" ? v : string.Empty;
    }

    /// <summary>环境变量名校验：只允许 ASCII 字母/数字/下划线，且不能以数字开头。</summary>
    public static bool IsValidEnvVarName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string t = name.Trim();
        if (t.Length > MaxEnvVarLength) return false;
        char first = t[0];
        if (!(IsAsciiLetter(first) || first == '_')) return false;
        for (int i = 1; i < t.Length; i++)
        {
            char c = t[i];
            if (!(IsAsciiLetter(c) || (c >= '0' && c <= '9') || c == '_')) return false;
        }
        return true;
    }

    /// <summary>把用户输入规范化为环境变量名；包含密钥特征（空格、连字符、等号等）时直接清空。</summary>
    public static string NormalizeEnvVar(string? value)
    {
        string t = (value ?? string.Empty).Trim();
        return IsValidEnvVarName(t) ? t : string.Empty;
    }

    static bool IsAsciiLetter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

    static string Clean(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        string t = text.Trim();
        if (t.Length <= max) return t;
        int cut = max;
        if (cut > 0 && char.IsHighSurrogate(t[cut - 1])) cut--;
        return t[..cut].TrimEnd();
    }

    public static ModelProfilesDocument CreateDefaultDocument()
    {
        var accounts = new List<AccountEntry>
        {
            new("acc-opencode", "OpenCode CLI", "opencode", AccountAuthType.CliLogin,
                string.Empty, "复用本机 OpenCode CLI 登录态，不保存密钥", "ready"),
            new("acc-claude", "Claude Code CLI", "claude", AccountAuthType.CliLogin,
                string.Empty, "复用本机 Claude Code CLI 登录态，不保存密钥", "ready"),
            new("acc-codex", "Codex CLI", "codex", AccountAuthType.CliLogin,
                string.Empty, "复用本机 Codex CLI 登录态，不保存密钥", "ready"),
        };
        var profiles = new List<ModelProfile>
        {
            new("prof-main", "OpenCode 默认", ModelRole.Main, "opencode", "acc-opencode",
                "deepseek/deepseek-v4-pro", "high", "build"),
            new("prof-plan", "OpenCode 预案", ModelRole.Plan, "opencode", "acc-opencode",
                "deepseek/deepseek-v4-pro", "high", "plan"),
            new("prof-subagent", "OpenCode 子代理", ModelRole.Subagent, "opencode", "acc-opencode",
                "deepseek/deepseek-flash", "low", "build"),
            new("prof-commit", "Codex 提交", ModelRole.Commit, "codex", "acc-codex",
                "gpt-5-codex", "low", string.Empty),
        };
        var defaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["main"] = "prof-main",
            ["plan"] = "prof-plan",
            ["subagent"] = "prof-subagent",
            ["commit"] = "prof-commit",
        };
        var doc = new ModelProfilesDocument
        {
            Version = CurrentVersion,
            Accounts = accounts,
            Profiles = profiles,
            DefaultProfiles = defaults,
            EnabledProviders = AllProviderIds(),
        };
        return NormalizeDocument(doc);
    }

    static List<string> AllProviderIds()
    {
        var list = new List<string>(Providers.Count);
        for (int i = 0; i < Providers.Count; i++) list.Add(Providers[i].Id);
        return list;
    }

    /// <summary>规范化文档：去空、去重、裁剪超长文本、修正无效引用与越界数量，并补齐角色默认配置。</summary>
    public static ModelProfilesDocument NormalizeDocument(ModelProfilesDocument? source)
    {
        var accounts = new List<AccountEntry>();
        var accountIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var accountProvider = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (source?.Accounts is not null)
        {
            foreach (var raw in source.Accounts)
            {
                if (raw is null) continue;
                if (accounts.Count >= MaxAccounts) break;
                string id = Clean(raw.Id, MaxIdLength);
                if (id.Length == 0 || !accountIds.Add(id)) continue;
                string providerId = Clean(raw.ProviderId, MaxIdLength).ToLowerInvariant();
                if (Provider(providerId) is null) providerId = CustomProviderId;
                string label = Clean(raw.Label, MaxLabelLength);
                if (label.Length == 0) label = ProviderName(providerId);
                AccountAuthType auth = Enum.IsDefined(raw.AuthType) ? raw.AuthType : AccountAuthType.None;
                string envVar = NormalizeEnvVar(raw.EnvVar);
                string note = Clean(raw.Note, MaxNoteLength);
                string status = Clean(raw.Status, 32);
                // 安全引用元数据只保留键名与状态；即使旧/损坏 JSON 携带其它字段也不会进入文档。
                // ApiKey 之外的认证方式不保留已保存密钥标记；引用键名始终按账户 id 规范化，拒绝指向其它凭据。
                bool hasSavedSecret = auth == AccountAuthType.ApiKey && raw.HasSavedSecret;
                string secretKind = hasSavedSecret ? Clean(raw.SecretKind, MaxSecretKindLength) : string.Empty;
                if (hasSavedSecret && secretKind.Length == 0) secretKind = "vault";
                string secretKeyName = hasSavedSecret ? AccountSecretKey(id) : string.Empty;
                accounts.Add(new AccountEntry(id, label, providerId, auth, envVar, note, status,
                    secretKind, hasSavedSecret, secretKeyName));
                accountProvider[id] = providerId;
            }
        }

        var profiles = new List<ModelProfile>();
        var profileIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (source?.Profiles is not null)
        {
            foreach (var raw in source.Profiles)
            {
                if (raw is null) continue;
                if (profiles.Count >= MaxProfiles) break;
                string id = Clean(raw.Id, MaxIdLength);
                if (id.Length == 0 || !profileIds.Add(id)) continue;
                string name = Clean(raw.Name, MaxNameLength);
                if (name.Length == 0) continue;
                string model = Clean(raw.Model, MaxModelLength);
                if (model.Length == 0) continue;
                ModelRole role = Enum.IsDefined(raw.Role) ? raw.Role : ModelRole.Main;
                string providerId = Clean(raw.ProviderId, MaxIdLength).ToLowerInvariant();
                if (Provider(providerId) is null) providerId = CustomProviderId;
                string accountId = Clean(raw.AccountId, MaxIdLength);
                if (accountId.Length > 0 && !accountIds.Contains(accountId)) accountId = string.Empty;
                if (accountId.Length > 0 && accountProvider.TryGetValue(accountId, out var accProv) &&
                    !string.Equals(accProv, providerId, StringComparison.OrdinalIgnoreCase))
                    accountId = string.Empty;
                string effort = NormalizeEffort(raw.Effort);
                string mode = NormalizeMode(raw.Mode);
                profiles.Add(new ModelProfile(id, name, role, providerId, accountId, model, effort, mode));
            }
        }

        var byId = new Dictionary<string, ModelProfile>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < profiles.Count; i++) byId[profiles[i].Id] = profiles[i];

        var defaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Roles.Count; i++)
        {
            ModelRole role = Roles[i];
            string key = RoleKey(role);
            string candidate = string.Empty;
            if (source?.DefaultProfiles is not null)
            {
                foreach (var kv in source.DefaultProfiles)
                {
                    if (!string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)) continue;
                    candidate = Clean(kv.Value, MaxIdLength);
                    break;
                }
            }
            if (candidate.Length > 0 && byId.TryGetValue(candidate, out var def) && def.Role == role)
            {
                defaults[key] = def.Id;
                continue;
            }
            for (int p = 0; p < profiles.Count; p++)
            {
                if (profiles[p].Role != role) continue;
                defaults[key] = profiles[p].Id;
                break;
            }
        }

        var enabled = new List<string>();
        if (source?.EnabledProviders is { Count: > 0 })
        {
            foreach (string? rawId in source.EnabledProviders)
            {
                var preset = Provider(rawId);
                if (preset is null) continue;
                bool exists = false;
                for (int i = 0; i < enabled.Count; i++)
                {
                    if (string.Equals(enabled[i], preset.Id, StringComparison.OrdinalIgnoreCase)) { exists = true; break; }
                }
                if (!exists) enabled.Add(preset.Id);
            }
        }
        if (enabled.Count == 0) enabled = AllProviderIds();

        return new ModelProfilesDocument
        {
            Version = CurrentVersion,
            Accounts = accounts,
            Profiles = profiles,
            DefaultProfiles = defaults,
            EnabledProviders = enabled,
        };
    }

    public static IReadOnlyList<string> ValidateAccountInput(string? label, string? providerId, AccountAuthType authType, string? envVar)
    {
        var errors = new List<string>();
        string name = (label ?? string.Empty).Trim();
        if (name.Length == 0) errors.Add("请填写账户名称");
        else if (name.Length > MaxLabelLength) errors.Add("账户名称不能超过 " + MaxLabelLength + " 个字符");
        if (Provider(providerId) is null) errors.Add("请选择模型提供方");
        if (!Enum.IsDefined(authType)) errors.Add("请选择认证方式");
        string env = (envVar ?? string.Empty).Trim();
        if (authType == AccountAuthType.EnvKey)
        {
            if (!IsValidEnvVarName(env))
                errors.Add("请填写合法的环境变量名（仅字母、数字、下划线，不要填写密钥本身）");
        }
        else if (env.Length > 0 && !IsValidEnvVarName(env))
        {
            errors.Add("环境变量名不合法（仅字母、数字、下划线，不要填写密钥本身）");
        }
        return errors;
    }

    public static IReadOnlyList<string> ValidateProfileInput(
        string? name,
        ModelRole role,
        string? providerId,
        string? accountId,
        string? model,
        string? effort,
        string? mode,
        IReadOnlyList<AccountEntry>? accounts)
    {
        var errors = new List<string>();
        string n = (name ?? string.Empty).Trim();
        if (n.Length == 0) errors.Add("请填写配置名称");
        else if (n.Length > MaxNameLength) errors.Add("配置名称不能超过 " + MaxNameLength + " 个字符");
        if (!Enum.IsDefined(role)) errors.Add("请选择配置角色");
        if (Provider(providerId) is null) errors.Add("请选择模型提供方");
        string m = (model ?? string.Empty).Trim();
        if (m.Length == 0) errors.Add("请填写模型名称");
        else if (m.Length > MaxModelLength) errors.Add("模型名称不能超过 " + MaxModelLength + " 个字符");
        string rawEffort = (effort ?? string.Empty).Trim();
        if (rawEffort.Length > 0 && NormalizeEffort(rawEffort).Length == 0) errors.Add("思考强度不受支持");
        string rawMode = (mode ?? string.Empty).Trim();
        if (rawMode.Length > 0 && NormalizeMode(rawMode).Length == 0) errors.Add("模式不受支持");
        string accId = (accountId ?? string.Empty).Trim();
        if (accId.Length > 0)
        {
            AccountEntry? found = null;
            if (accounts is not null)
            {
                for (int i = 0; i < accounts.Count; i++)
                {
                    if (accounts[i] is not null && string.Equals(accounts[i].Id, accId, StringComparison.OrdinalIgnoreCase))
                    {
                        found = accounts[i];
                        break;
                    }
                }
            }
            if (found is null) errors.Add("所选账户不存在");
            else if (Provider(providerId) is not null &&
                     !string.Equals(found.ProviderId, providerId!.Trim(), StringComparison.OrdinalIgnoreCase))
                errors.Add("所选账户与模型提供方不匹配");
        }
        return errors;
    }

    // ---------------------------------------------------------------- ACP mapping

    public static IReadOnlyList<ProfileConfigChange> MapToConfigChanges(ModelProfile? profile, IReadOnlyList<AcpConfigOption>? options)
    {
        var changes = new List<ProfileConfigChange>(3);
        if (profile is null || options is null || options.Count == 0) return changes;
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string model = (profile.Model ?? string.Empty).Trim();
        if (model.Length > 0)
        {
            AcpConfigOption? opt = FindOption(options, IsModelOption);
            if (opt is null)
            {
                for (int i = 0; i < options.Count; i++)
                {
                    if (PickOptionValue(options[i], model, allowRawWhenNoOptions: false, allowSuffix: true).Length > 0)
                    {
                        opt = options[i];
                        break;
                    }
                }
            }
            if (opt is not null)
            {
                string picked = PickOptionValue(opt, model, allowRawWhenNoOptions: true, allowSuffix: true);
                if (picked.Length > 0 && used.Add(opt.Id)) changes.Add(new ProfileConfigChange(opt.Id, picked));
            }
        }

        string effort = NormalizeEffort(profile.Effort);
        if (effort.Length > 0)
        {
            AcpConfigOption? opt = FindOption(options, IsEffortOption);
            if (opt is not null)
            {
                string picked = PickOptionValue(opt, effort, allowRawWhenNoOptions: false, allowSuffix: false);
                if (picked.Length > 0 && used.Add(opt.Id)) changes.Add(new ProfileConfigChange(opt.Id, picked));
            }
        }

        string mode = NormalizeMode(profile.Mode);
        if (mode.Length > 0)
        {
            AcpConfigOption? opt = FindOption(options, IsModeOption);
            if (opt is not null)
            {
                string picked = PickOptionValue(opt, mode, allowRawWhenNoOptions: false, allowSuffix: false);
                if (picked.Length > 0 && used.Add(opt.Id)) changes.Add(new ProfileConfigChange(opt.Id, picked));
            }
        }

        return changes;
    }

    static AcpConfigOption? FindOption(IReadOnlyList<AcpConfigOption> options, Func<AcpConfigOption, bool> predicate)
    {
        for (int i = 0; i < options.Count; i++)
        {
            var opt = options[i];
            if (opt is not null && predicate(opt)) return opt;
        }
        return null;
    }

    static bool IsModelOption(AcpConfigOption opt)
    {
        string cat = (opt.Category ?? string.Empty).Trim();
        string id = (opt.Id ?? string.Empty).Trim();
        string name = (opt.Name ?? string.Empty).Trim();
        if (IsToken(cat, "model") || IsToken(id, "model") || IsToken(name, "model") || IsToken(cat, "llm") || IsToken(id, "llm")) return true;
        if (cat.Contains("model", StringComparison.OrdinalIgnoreCase) ||
            id.Contains("model", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("model", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.Contains("模型", StringComparison.Ordinal)) return true;
        return false;
    }

    static bool IsEffortOption(AcpConfigOption opt)
    {
        string cat = (opt.Category ?? string.Empty).Trim();
        string id = (opt.Id ?? string.Empty).Trim();
        string name = (opt.Name ?? string.Empty).Trim();
        if (IsToken(cat, "effort") || IsToken(id, "effort") || IsToken(name, "effort")) return true;
        if (IsToken(cat, "thought_level") || IsToken(id, "thought_level") || IsToken(cat, "thinking") || IsToken(id, "thinking")) return true;
        if (IsToken(cat, "reasoning") || IsToken(id, "reasoning") || IsToken(id, "reasoning_effort")) return true;
        if (name.Contains("effort", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("thinking", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("reasoning", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("thought", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("思考", StringComparison.Ordinal)) return true;
        return false;
    }

    static bool IsModeOption(AcpConfigOption opt)
    {
        string cat = (opt.Category ?? string.Empty).Trim();
        string id = (opt.Id ?? string.Empty).Trim();
        string name = (opt.Name ?? string.Empty).Trim();
        if (IsToken(cat, "mode") || IsToken(id, "mode") || IsToken(cat, "session_mode") || IsToken(id, "session_mode")) return true;
        if (IsToken(name, "mode") || IsToken(name, "session mode") || IsToken(name, "session_mode")) return true;
        if (name.Contains("模式", StringComparison.Ordinal)) return true;
        return false;
    }

    static bool IsToken(string? value, string token) =>
        string.Equals((value ?? string.Empty).Trim(), token, StringComparison.OrdinalIgnoreCase);

    static string PickOptionValue(AcpConfigOption opt, string target, bool allowRawWhenNoOptions, bool allowSuffix)
    {
        var values = opt.Options;
        if (values is null || values.Count == 0) return allowRawWhenNoOptions ? target : string.Empty;

        for (int i = 0; i < values.Count; i++)
        {
            if (values[i] is not null && string.Equals(values[i].Value, target, StringComparison.OrdinalIgnoreCase))
                return values[i].Value;
        }
        for (int i = 0; i < values.Count; i++)
        {
            if (values[i] is not null && string.Equals(values[i].Name, target, StringComparison.OrdinalIgnoreCase))
                return values[i].Value;
        }
        if (allowSuffix)
        {
            for (int i = 0; i < values.Count; i++)
            {
                string v = values[i]?.Value ?? string.Empty;
                if (v.Length == 0) continue;
                if (v.EndsWith("/" + target, StringComparison.OrdinalIgnoreCase) ||
                    target.EndsWith("/" + v, StringComparison.OrdinalIgnoreCase) ||
                    v.EndsWith(target, StringComparison.OrdinalIgnoreCase))
                    return v;
            }
        }
        return string.Empty;
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = false)]
[JsonSerializable(typeof(ModelProfilesDocument))]
[JsonSerializable(typeof(AccountEntry))]
[JsonSerializable(typeof(ModelProfile))]
[JsonSerializable(typeof(ProviderPreset))]
public partial class ModelProfilesJsonContext : JsonSerializerContext
{
}
