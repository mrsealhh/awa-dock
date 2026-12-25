using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using AwaDock.Core;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>账户 / 模型配置的保存结果（失败时 Message 可直接展示给用户）。</summary>
public sealed record ProfileOpResult(bool Ok, string Message, string? Id = null);

/// <summary>把模型配置应用到会话的结果。</summary>
public sealed record ProfileApplyResult(bool Ok, bool AppliedToAcp, int ChangeCount, string Message);

/// <summary>统一模型与账户中心：账户、模型配置、角色默认项、持久化与一键应用到当前会话。</summary>
public sealed partial class AppStore
{
    public const string ProfilesPreferenceKey = "awadock.profiles.v1";

    public State<ModelProfilesDocument> Profiles { get; } = new(ModelProfilesDocument.CreateDefaults());
    public State<bool> ApplyBusy { get; } = new(false);
    public State<string> LastApplyNote { get; } = new(string.Empty);

    // 面板内联表单 / 校验错误放在 Store，避免父级模态重渲染时丢失草稿状态。
    public State<string> ProfilePanelError { get; } = new(string.Empty);
    public State<bool> AccountFormOpen { get; } = new(false);
    public State<string> AccountEditingId { get; } = new(string.Empty);
    public State<string> AccountDraftLabel { get; } = new(string.Empty);
    public State<string> AccountDraftProvider { get; } = new("opencode");
    public State<AccountAuthType> AccountDraftAuth { get; } = new(AccountAuthType.CliLogin);
    public State<string> AccountDraftEnvVar { get; } = new(string.Empty);
    public State<string> AccountDraftNote { get; } = new(string.Empty);
    public State<string> AccountFormError { get; } = new(string.Empty);
    public State<bool> ProfileFormOpen { get; } = new(false);
    public State<string> ProfileEditingId { get; } = new(string.Empty);
    public State<string> ProfileDraftName { get; } = new(string.Empty);
    public State<ModelRole> ProfileDraftRole { get; } = new(ModelRole.Main);
    public State<string> ProfileDraftProvider { get; } = new("opencode");
    public State<string> ProfileDraftAccount { get; } = new(string.Empty);
    public State<string> ProfileDraftModel { get; } = new(string.Empty);
    public State<string> ProfileDraftEffort { get; } = new(string.Empty);
    public State<string> ProfileDraftMode { get; } = new(string.Empty);
    public State<string> ProfileFormError { get; } = new(string.Empty);

    readonly object _profilesLock = new();
    bool _profilesLoaded;
    PreferencesStore? _profilesLoadedFor;

    /// <summary>首次访问或宿主偏好变化时，从 awadock.profiles.v1 懒加载模型与账户偏好。</summary>
    public void EnsureProfilesLoaded()
    {
        lock (_profilesLock)
        {
            if (_profilesLoaded && ReferenceEquals(_profilesLoadedFor, _prefs)) return;
            _profilesLoaded = true;
            _profilesLoadedFor = _prefs;
            Profiles.Value = LoadProfilesLocked();
        }
    }

    ModelProfilesDocument LoadProfilesLocked()
    {
        if (_prefs is null) return ModelProfilesDocument.CreateDefaults();
        string raw = string.Empty;
        try
        {
            raw = _prefs.GetString(ProfilesPreferenceKey, string.Empty) ?? string.Empty;
        }
        catch
        {
            raw = string.Empty;
        }
        if (string.IsNullOrWhiteSpace(raw)) return ModelProfilesDocument.CreateDefaults();
        try
        {
            var doc = JsonSerializer.Deserialize(raw, ModelProfilesJsonContext.Default.ModelProfilesDocument);
            return doc is null ? ModelProfilesDocument.CreateDefaults() : doc.Normalize();
        }
        catch
        {
            return ModelProfilesDocument.CreateDefaults();
        }
    }

    void SaveProfilesLocked(ModelProfilesDocument doc)
    {
        if (_prefs is null) return;
        try
        {
            string json = JsonSerializer.Serialize(doc, ModelProfilesJsonContext.Default.ModelProfilesDocument);
            _prefs.SetString(ProfilesPreferenceKey, json);
            _prefs.Flush();
        }
        catch
        {
            // 偏好写入失败不影响当前界面状态
        }
    }

    ProfileOpResult SaveProfilesLocked(ModelProfilesDocument doc, string okMessage, string? id = null)
    {
        var normalized = doc.Normalize();
        Profiles.Value = normalized;
        SaveProfilesLocked(normalized);
        ShowToast(okMessage, "ok");
        return new ProfileOpResult(true, okMessage, id);
    }

    ProfileOpResult FailProfile(string message)
    {
        ShowToast(message, "warn");
        return new ProfileOpResult(false, message);
    }

    static string GenerateId(string prefix, string? seed, IEnumerable<string> existingIds)
    {
        var existing = new HashSet<string>(existingIds ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var slug = new System.Text.StringBuilder();
        string text = (seed ?? string.Empty).Trim().ToLowerInvariant();
        for (int i = 0; i < text.Length && slug.Length < 16; i++)
        {
            char c = text[i];
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) slug.Append(c);
            else if (slug.Length > 0 && slug[^1] != '-') slug.Append('-');
        }
        string stem = slug.ToString().Trim('-');
        if (stem.Length == 0) stem = "item";
        for (int n = 1; n < 100000; n++)
        {
            string id = prefix + "-" + stem + "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!existing.Contains(id)) return id;
        }
        return prefix + "-" + Guid.NewGuid().ToString("N")[..8];
    }

    // ---------------------------------------------------------------- accounts

    public ProfileOpResult AddAccount(string label, string providerId, AccountAuthType authType, string envVar = "", string note = "")
    {
        EnsureProfilesLoaded();
        lock (_profilesLock)
        {
            var doc = Profiles.Value;
            if (doc.Accounts.Count >= ModelProfiles.MaxAccounts)
                return FailProfile("账户数量已达上限（" + ModelProfiles.MaxAccounts + "）");
            var errors = ModelProfiles.ValidateAccountInput(label, providerId, authType, envVar);
            if (errors.Count > 0) return FailProfile(errors[0]);
            string id = GenerateId("acc", label, doc.Accounts.Select(a => a.Id));
            var next = doc.Clone();
            string env = ModelProfiles.NormalizeEnvVar(envVar);
            string cleanedProvider = providerId.Trim().ToLowerInvariant();
            next.Accounts.Add(new AccountEntry(
                id,
                label.Trim(),
                cleanedProvider,
                authType,
                env,
                (note ?? string.Empty).Trim(),
                "ready"));
            return SaveProfilesLocked(next, "已保存账户：" + label.Trim(), id);
        }
    }

    public ProfileOpResult UpdateAccount(string id, string label, string providerId, AccountAuthType authType, string envVar = "", string note = "")
    {
        EnsureProfilesLoaded();
        lock (_profilesLock)
        {
            var doc = Profiles.Value;
            int idx = -1;
            for (int i = 0; i < doc.Accounts.Count; i++)
            {
                if (string.Equals(doc.Accounts[i].Id, id, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
            }
            if (idx < 0) return FailProfile("账户不存在");
            var errors = ModelProfiles.ValidateAccountInput(label, providerId, authType, envVar);
            if (errors.Count > 0) return FailProfile(errors[0]);
            string newProvider = providerId.Trim().ToLowerInvariant();
            var old = doc.Accounts[idx];
            if (!string.Equals(old.ProviderId, newProvider, StringComparison.OrdinalIgnoreCase))
            {
                int refs = doc.Profiles.Count(p => string.Equals(p.AccountId, old.Id, StringComparison.OrdinalIgnoreCase));
                if (refs > 0)
                    return FailProfile("该账户正被 " + refs + " 个模型配置引用，不能修改提供方");
            }
            var next = doc.Clone();
            next.Accounts[idx] = new AccountEntry(
                old.Id,
                label.Trim(),
                newProvider,
                authType,
                ModelProfiles.NormalizeEnvVar(envVar),
                (note ?? string.Empty).Trim(),
                old.Status.Length > 0 ? old.Status : "ready");
            return SaveProfilesLocked(next, "已保存账户：" + label.Trim(), old.Id);
        }
    }

    public ProfileOpResult RemoveAccount(string id)
    {
        EnsureProfilesLoaded();
        lock (_profilesLock)
        {
            var doc = Profiles.Value;
            int idx = -1;
            for (int i = 0; i < doc.Accounts.Count; i++)
            {
                if (string.Equals(doc.Accounts[i].Id, id, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
            }
            if (idx < 0) return FailProfile("账户不存在");
            int refs = doc.Profiles.Count(p => string.Equals(p.AccountId, id, StringComparison.OrdinalIgnoreCase));
            if (refs > 0)
                return FailProfile("该账户正被 " + refs + " 个模型配置引用，请先修改或删除相关配置");
            var next = doc.Clone();
            next.Accounts.RemoveAt(idx);
            return SaveProfilesLocked(next, "已删除账户");
        }
    }

    // ---------------------------------------------------------------- profiles

    public ProfileOpResult AddProfile(string name, ModelRole role, string providerId, string accountId, string model, string effort = "", string mode = "")
    {
        EnsureProfilesLoaded();
        lock (_profilesLock)
        {
            var doc = Profiles.Value;
            if (doc.Profiles.Count >= ModelProfiles.MaxProfiles)
                return FailProfile("模型配置数量已达上限（" + ModelProfiles.MaxProfiles + "）");
            var errors = ModelProfiles.ValidateProfileInput(name, role, providerId, accountId, model, effort, mode, doc.Accounts);
            if (errors.Count > 0) return FailProfile(errors[0]);
            string id = GenerateId("prof", name, doc.Profiles.Select(p => p.Id));
            var next = doc.Clone();
            string provider = providerId.Trim().ToLowerInvariant();
            string acc = (accountId ?? string.Empty).Trim();
            if (acc.Length > 0)
            {
                var match = doc.Accounts.FirstOrDefault(a => string.Equals(a.Id, acc, StringComparison.OrdinalIgnoreCase));
                acc = match?.Id ?? acc;
            }
            next.Profiles.Add(new ModelProfile(
                id,
                name.Trim(),
                role,
                provider,
                acc,
                model.Trim(),
                ModelProfiles.NormalizeEffort(effort),
                ModelProfiles.NormalizeMode(mode)));
            string key = ModelProfiles.RoleKey(role);
            if (!next.DefaultProfiles.ContainsKey(key)) next.DefaultProfiles[key] = id;
            return SaveProfilesLocked(next, "已保存模型配置：" + name.Trim(), id);
        }
    }

    public ProfileOpResult UpdateProfile(string id, string name, ModelRole role, string providerId, string accountId, string model, string effort = "", string mode = "")
    {
        EnsureProfilesLoaded();
        lock (_profilesLock)
        {
            var doc = Profiles.Value;
            int idx = -1;
            for (int i = 0; i < doc.Profiles.Count; i++)
            {
                if (string.Equals(doc.Profiles[i].Id, id, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
            }
            if (idx < 0) return FailProfile("模型配置不存在");
            var errors = ModelProfiles.ValidateProfileInput(name, role, providerId, accountId, model, effort, mode, doc.Accounts);
            if (errors.Count > 0) return FailProfile(errors[0]);
            var next = doc.Clone();
            string provider = providerId.Trim().ToLowerInvariant();
            string acc = (accountId ?? string.Empty).Trim();
            if (acc.Length > 0)
            {
                var match = doc.Accounts.FirstOrDefault(a => string.Equals(a.Id, acc, StringComparison.OrdinalIgnoreCase));
                acc = match?.Id ?? acc;
            }
            next.Profiles[idx] = new ModelProfile(
                doc.Profiles[idx].Id,
                name.Trim(),
                role,
                provider,
                acc,
                model.Trim(),
                ModelProfiles.NormalizeEffort(effort),
                ModelProfiles.NormalizeMode(mode));
            return SaveProfilesLocked(next, "已保存模型配置：" + name.Trim(), id);
        }
    }

    public ProfileOpResult RemoveProfile(string id)
    {
        EnsureProfilesLoaded();
        lock (_profilesLock)
        {
            var doc = Profiles.Value;
            int idx = -1;
            for (int i = 0; i < doc.Profiles.Count; i++)
            {
                if (string.Equals(doc.Profiles[i].Id, id, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
            }
            if (idx < 0) return FailProfile("模型配置不存在");
            var next = doc.Clone();
            next.Profiles.RemoveAt(idx);
            foreach (var key in next.DefaultProfiles.Keys.ToList())
            {
                if (string.Equals(next.DefaultProfiles[key], id, StringComparison.OrdinalIgnoreCase))
                    next.DefaultProfiles.Remove(key);
            }
            return SaveProfilesLocked(next, "已删除模型配置");
        }
    }

    public ProfileOpResult SetDefaultProfile(ModelRole role, string profileId)
    {
        EnsureProfilesLoaded();
        lock (_profilesLock)
        {
            var doc = Profiles.Value;
            ModelProfile? found = null;
            for (int i = 0; i < doc.Profiles.Count; i++)
            {
                if (string.Equals(doc.Profiles[i].Id, profileId, StringComparison.OrdinalIgnoreCase))
                {
                    found = doc.Profiles[i];
                    break;
                }
            }
            if (found is null) return FailProfile("模型配置不存在");
            if (found.Role != role) return FailProfile("该配置不适用于「" + ModelProfiles.RoleLabel(role) + "」角色");
            var next = doc.Clone();
            next.DefaultProfiles[ModelProfiles.RoleKey(role)] = found.Id;
            return SaveProfilesLocked(next, "已设置「" + ModelProfiles.RoleLabel(role) + "」默认配置：" + found.Name);
        }
    }

    public ProfileOpResult ResetProfilesToDefaults()
    {
        EnsureProfilesLoaded();
        lock (_profilesLock)
        {
            LastApplyNote.Value = string.Empty;
            ProfilePanelError.Value = string.Empty;
            AccountFormOpen.Value = false;
            AccountEditingId.Value = string.Empty;
            AccountFormError.Value = string.Empty;
            ProfileFormOpen.Value = false;
            ProfileEditingId.Value = string.Empty;
            ProfileFormError.Value = string.Empty;
            var defaults = ModelProfilesDocument.CreateDefaults();
            Profiles.Value = defaults;
            SaveProfilesLocked(defaults);
            ShowToast("已恢复默认模型与账户配置", "ok");
            return new ProfileOpResult(true, "已恢复默认模型与账户配置");
        }
    }

    public ModelProfile? ProfileById(string? id)
    {
        EnsureProfilesLoaded();
        if (string.IsNullOrWhiteSpace(id)) return null;
        var doc = Profiles.Value;
        for (int i = 0; i < doc.Profiles.Count; i++)
        {
            if (string.Equals(doc.Profiles[i].Id, id.Trim(), StringComparison.OrdinalIgnoreCase)) return doc.Profiles[i];
        }
        return null;
    }

    public ModelProfile? DefaultProfileFor(ModelRole role)
    {
        EnsureProfilesLoaded();
        var doc = Profiles.Value;
        if (!doc.DefaultProfiles.TryGetValue(ModelProfiles.RoleKey(role), out var id)) return null;
        return ProfileById(id);
    }

    // ---------------------------------------------------------------- apply to session

    ProfileApplyResult FailApply(string message)
    {
        LastApplyNote.Value = message;
        ShowToast(message, "warn");
        return new ProfileApplyResult(false, false, 0, message);
    }

    /// <summary>
    /// 把指定模型配置（或某角色的默认配置）应用到会话。
    /// 真实 ACP 会话存在外部 session 与 ConfigOptions 时逐项调用 SetAcpConfigOptionAsync；
    /// 演示 / 尚无配置项的会话只更新显示模型并给出提示。
    /// </summary>
    public async Task<ProfileApplyResult> ApplyProfileToSessionAsync(ChatSession? s, string? profileId = null, ModelRole? role = null)
    {
        EnsureProfilesLoaded();
        if (s is null) return FailApply("请先选择一个会话");
        ModelProfile? profile = null;
        if (!string.IsNullOrWhiteSpace(profileId))
        {
            profile = ProfileById(profileId);
        }
        else
        {
            ModelRole targetRole = role ?? ModelRole.Main;
            profile = DefaultProfileFor(targetRole);
            if (profile is null && !role.HasValue)
            {
                var doc = Profiles.Value;
                for (int i = 0; i < doc.Profiles.Count; i++)
                {
                    if (doc.Profiles[i].Role == ModelRole.Main) { profile = doc.Profiles[i]; break; }
                }
            }
        }
        if (profile is null) return FailApply("未找到可应用的模型配置");
        if (s.Status.Value == SessionStatus.Running)
            return FailApply("会话正在运行，请等待本轮完成后应用模型配置");
        if (ApplyBusy.Value) return FailApply("正在应用模型配置，请稍候");
        ApplyBusy.Value = true;
        try
        {
            var options = s.ConfigOptions.Value;
            bool canAcp = !s.IsSeed && !s.IsDemoBackend && CanRunProcesses && _host is not null &&
                          !string.IsNullOrWhiteSpace(s.ExternalSessionId) && options.Count > 0;
            if (canAcp)
            {
                var changes = ModelProfiles.MapToConfigChanges(profile, options);
                if (changes.Count > 0)
                {
                    int applied = 0;
                    for (int i = 0; i < changes.Count; i++)
                    {
                        var change = changes[i];
                        var outcome = await SetAcpConfigOptionCoreAsync(s, change.ConfigId, change.Value).ConfigureAwait(true);
                        if (!outcome.Ok)
                        {
                            string failure = outcome.Message.Length > 0 ? outcome.Message : "应用模型配置失败";
                            if (applied > 0)
                                failure = "已应用 " + applied + "/" + changes.Count + " 项 ACP 配置后失败（" + change.ConfigId + "）：" + failure;
                            return FailApply(failure);
                        }
                        applied++;
                    }
                    string note = "已应用「" + profile.Name + "」到当前会话（" + applied + " 项 ACP 配置）";
                    LastApplyNote.Value = note;
                    ShowToast("已应用模型配置：" + profile.Name, "ok");
                    return new ProfileApplyResult(true, true, applied, note);
                }
            }

            s.Model.Value = profile.Model;
            ScheduleSaveSessions();
            string fallbackNote = canAcp
                ? "当前会话的配置项与「" + profile.Name + "」不匹配，已更新会话显示"
                : "已应用模型配置（仅更新会话显示）：" + profile.Name;
            LastApplyNote.Value = fallbackNote;
            ShowToast("已应用模型配置：" + profile.Name, "ok");
            return new ProfileApplyResult(true, false, 0, fallbackNote);
        }
        catch (Exception ex)
        {
            return FailApply("应用模型配置失败：" + ex.Message);
        }
        finally
        {
            ApplyBusy.Value = false;
        }
    }
}
