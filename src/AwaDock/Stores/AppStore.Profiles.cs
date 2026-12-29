using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;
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
    public State<string> AccountDraftApiKey { get; } = new(string.Empty);
    public State<bool> AccountSecretClearedNotice { get; } = new(false);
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

    /// <summary>当前宿主是否提供安全凭据保险库（桌面端 Windows 凭据管理器 / 演示内存保险库）。</summary>
    public bool SupportsSecretVault => _host is ISecretVaultHost;

    public AccountEntry? AccountById(string? id)
    {
        EnsureProfilesLoaded();
        if (string.IsNullOrWhiteSpace(id)) return null;
        var doc = Profiles.Value;
        for (int i = 0; i < doc.Accounts.Count; i++)
        {
            if (string.Equals(doc.Accounts[i].Id, id.Trim(), StringComparison.OrdinalIgnoreCase)) return doc.Accounts[i];
        }
        return null;
    }

    public bool AccountHasSavedSecret(string? id) => AccountById(id)?.HasSavedSecret == true;

    static bool KeyListContains(IReadOnlyList<string>? keys, string target)
    {
        if (keys is null) return false;
        for (int i = 0; i < keys.Count; i++)
        {
            if (string.Equals(keys[i], target, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>绝不把密钥或可能夹带密钥的外部错误文本回显到 Toast / 诊断。</summary>
    static string SafeVaultMessage(string? message, string? secret = null)
    {
        string text = (message ?? string.Empty).Trim();
        if (text.Length == 0) text = "凭据保险库操作失败";
        if (!string.IsNullOrEmpty(secret) && text.Contains(secret, StringComparison.Ordinal))
            text = "凭据保险库操作失败";
        return DiagnosticLog.Clip(text, 160);
    }

    /// <summary>检查账户在宿主保险库中的密钥是否存在（只查询键名，不读取明文）。</summary>
    public async Task<bool> AccountSecretExistsAsync(string id, CancellationToken ct = default)
    {
        EnsureProfilesLoaded();
        var acc = AccountById(id);
        if (acc is null || acc.AuthType != AccountAuthType.ApiKey) return false;
        if (_host is not ISecretVaultHost vault) return false;
        string target = ModelProfiles.AccountSecretKey(acc.Id);
        try
        {
            var keys = await vault.ListSecretKeysAsync(ct).ConfigureAwait(true);
            return keys is not null && keys.Ok && KeyListContains(keys.Keys, target);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>检查凭据是否已配置，并把偏好中的 HasSavedSecret 元数据与保险库实际状态同步。</summary>
    public async Task<ProfileOpResult> VerifyAccountSecretAsync(string id, CancellationToken ct = default)
    {
        EnsureProfilesLoaded();
        var acc = AccountById(id);
        if (acc is null) return FailProfile(T("profiles.err.accountMissing"));
        if (acc.AuthType != AccountAuthType.ApiKey || !acc.HasSavedSecret)
            return FailProfile(T("profiles.err.noSavedSecret"));
        if (_host is not ISecretVaultHost vault) return FailProfile(T("profiles.err.vaultUnsupported"));
        string target = ModelProfiles.AccountSecretKey(acc.Id);
        bool exists;
        try
        {
            var keys = await vault.ListSecretKeysAsync(ct).ConfigureAwait(true);
            exists = keys is not null && keys.Ok && KeyListContains(keys.Keys, target);
        }
        catch
        {
            exists = false;
        }
        lock (_profilesLock)
        {
            var doc = Profiles.Value;
            int idx = -1;
            for (int i = 0; i < doc.Accounts.Count; i++)
            {
                if (string.Equals(doc.Accounts[i].Id, acc.Id, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
            }
            if (idx < 0) return new ProfileOpResult(false, T("profiles.err.accountMissing"));
            var current = doc.Accounts[idx];
            if (!exists)
            {
                if (current.HasSavedSecret || current.SecretKeyName.Length > 0 || current.SecretKind.Length > 0)
                {
                    var next = doc.Clone();
                    next.Accounts[idx] = current with { HasSavedSecret = false, SecretKind = string.Empty, SecretKeyName = string.Empty };
                    var normalized = next.Normalize();
                    Profiles.Value = normalized;
                    SaveProfilesLocked(normalized);
                }
                return new ProfileOpResult(false, T("profiles.err.vaultSecretMissing"));
            }
            if (!current.HasSavedSecret || !string.Equals(current.SecretKeyName, target, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(current.SecretKind, vault.Kind, StringComparison.OrdinalIgnoreCase))
            {
                var next = doc.Clone();
                next.Accounts[idx] = current with
                {
                    HasSavedSecret = true,
                    SecretKind = vault.Kind,
                    SecretKeyName = target,
                };
                var normalized = next.Normalize();
                Profiles.Value = normalized;
                SaveProfilesLocked(normalized);
            }
        }
        return new ProfileOpResult(true, string.Empty, acc.Id);
    }

    public ProfileOpResult AddAccount(string label, string providerId, AccountAuthType authType, string envVar = "", string note = "", string? apiKey = null) =>
        AddAccountAsync(label, providerId, authType, envVar, note, apiKey).GetAwaiter().GetResult();

    public async Task<ProfileOpResult> AddAccountAsync(string label, string providerId, AccountAuthType authType, string envVar = "", string note = "", string? apiKey = null, CancellationToken ct = default)
    {
        return await SaveAccountCoreAsync(null, label, providerId, authType, envVar, note, apiKey, ct).ConfigureAwait(true);
    }

    public ProfileOpResult UpdateAccount(string id, string label, string providerId, AccountAuthType authType, string envVar = "", string note = "", string? apiKey = null) =>
        UpdateAccountAsync(id, label, providerId, authType, envVar, note, apiKey).GetAwaiter().GetResult();

    public async Task<ProfileOpResult> UpdateAccountAsync(string id, string label, string providerId, AccountAuthType authType, string envVar = "", string note = "", string? apiKey = null, CancellationToken ct = default)
    {
        return await SaveAccountCoreAsync(id, label, providerId, authType, envVar, note, apiKey, ct).ConfigureAwait(true);
    }

    async Task<ProfileOpResult> SaveAccountCoreAsync(
        string? editingId,
        string label,
        string providerId,
        AccountAuthType authType,
        string envVar,
        string note,
        string? apiKey,
        CancellationToken ct)
    {
        EnsureProfilesLoaded();
        bool isAdd = string.IsNullOrWhiteSpace(editingId);
        string accountId;
        AccountEntry? old = null;
        string cleanedProvider = (providerId ?? string.Empty).Trim().ToLowerInvariant();
        lock (_profilesLock)
        {
            var doc = Profiles.Value;
            if (isAdd)
            {
                if (doc.Accounts.Count >= ModelProfiles.MaxAccounts)
                    return FailProfile(FormatT("profiles.err.maxAccounts", ModelProfiles.MaxAccounts));
                var errors = ModelProfiles.ValidateAccountInput(label, providerId, authType, envVar);
                if (errors.Count > 0) return FailProfile(errors[0]);
                accountId = GenerateId("acc", label, doc.Accounts.Select(a => a.Id));
            }
            else
            {
                int idx = -1;
                for (int i = 0; i < doc.Accounts.Count; i++)
                {
                    if (string.Equals(doc.Accounts[i].Id, editingId, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
                }
                if (idx < 0) return FailProfile(T("profiles.err.accountMissing"));
                old = doc.Accounts[idx];
                var errors = ModelProfiles.ValidateAccountInput(label, providerId, authType, envVar);
                if (errors.Count > 0) return FailProfile(errors[0]);
                if (!string.Equals(old.ProviderId, cleanedProvider, StringComparison.OrdinalIgnoreCase))
                {
                    int refs = doc.Profiles.Count(p => string.Equals(p.AccountId, old.Id, StringComparison.OrdinalIgnoreCase));
                    if (refs > 0)
                        return FailProfile(FormatT("profiles.err.accountReferencedProvider", refs));
                }
                accountId = old.Id;
            }
        }

        string secretInput = (apiKey ?? string.Empty).Trim();
        if (secretInput.Length > ModelProfiles.MaxSecretLength)
            return FailProfile(FormatT("profiles.err.apiKeyTooLong", ModelProfiles.MaxSecretLength));

        bool hasSavedSecret = false;
        string secretKind = string.Empty;
        string secretKeyName = string.Empty;
        string target = ModelProfiles.AccountSecretKey(accountId);
        if (authType == AccountAuthType.ApiKey)
        {
            if (_host is not ISecretVaultHost vault)
                return FailProfile(T("profiles.err.vaultUnsupported"));
            if (secretInput.Length > 0)
            {
                SecretVaultResult stored;
                try
                {
                    stored = await vault.StoreSecretAsync(target, secretInput, ct).ConfigureAwait(true)
                        ?? SecretVaultResult.Fail("凭据保险库未返回结果");
                }
                catch (OperationCanceledException)
                {
                    return FailProfile(FormatT("profiles.err.vaultStoreFailed", "已取消"));
                }
                catch (Exception ex)
                {
                    stored = SecretVaultResult.Fail(SafeVaultMessage(ex.Message, secretInput));
                }
                if (stored is null || !stored.Ok)
                    return FailProfile(FormatT("profiles.err.vaultStoreFailed", SafeVaultMessage(stored?.Message, secretInput)));
                hasSavedSecret = true;
                secretKind = vault.Kind;
                secretKeyName = target;
            }
            else
            {
                if (isAdd || old is null || old.AuthType != AccountAuthType.ApiKey || !old.HasSavedSecret)
                    return FailProfile(T("profiles.err.apiKeyRequired"));
                bool exists;
                try
                {
                    var keys = await vault.ListSecretKeysAsync(ct).ConfigureAwait(true);
                    exists = keys is not null && keys.Ok && KeyListContains(keys.Keys, target);
                }
                catch
                {
                    exists = false;
                }
                if (!exists) return FailProfile(T("profiles.err.vaultSecretMissing"));
                hasSavedSecret = true;
                secretKind = vault.Kind;
                secretKeyName = target;
            }
        }

        string cleanupKey = string.Empty;
        ProfileOpResult result;
        lock (_profilesLock)
        {
            var doc = Profiles.Value;
            var next = doc.Clone();
            if (isAdd)
            {
                if (next.Accounts.Count >= ModelProfiles.MaxAccounts)
                    return FailProfile(FormatT("profiles.err.maxAccounts", ModelProfiles.MaxAccounts));
                next.Accounts.Add(new AccountEntry(
                    accountId,
                    label.Trim(),
                    cleanedProvider,
                    authType,
                    ModelProfiles.NormalizeEnvVar(envVar),
                    (note ?? string.Empty).Trim(),
                    "ready",
                    secretKind,
                    hasSavedSecret,
                    secretKeyName));
            }
            else
            {
                int idx = -1;
                for (int i = 0; i < next.Accounts.Count; i++)
                {
                    if (string.Equals(next.Accounts[i].Id, accountId, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
                }
                if (idx < 0) return FailProfile(T("profiles.err.accountMissing"));
                var current = next.Accounts[idx];
                if (!string.Equals(current.ProviderId, cleanedProvider, StringComparison.OrdinalIgnoreCase))
                {
                    int refs = next.Profiles.Count(p => string.Equals(p.AccountId, current.Id, StringComparison.OrdinalIgnoreCase));
                    if (refs > 0)
                        return FailProfile(FormatT("profiles.err.accountReferencedProvider", refs));
                }
                if (old is not null && old.HasSavedSecret && old.AuthType == AccountAuthType.ApiKey &&
                    (authType != AccountAuthType.ApiKey || !hasSavedSecret))
                {
                    cleanupKey = ModelProfiles.AccountSecretKey(old.Id);
                }
                next.Accounts[idx] = new AccountEntry(
                    current.Id,
                    label.Trim(),
                    cleanedProvider,
                    authType,
                    ModelProfiles.NormalizeEnvVar(envVar),
                    (note ?? string.Empty).Trim(),
                    current.Status.Length > 0 ? current.Status : "ready",
                    secretKind,
                    hasSavedSecret,
                    secretKeyName);
            }
            result = SaveProfilesLocked(next, FormatT("profiles.toast.accountSaved", label.Trim()), accountId);
            AccountDraftApiKey.Value = string.Empty;
            AccountSecretClearedNotice.Value = false;
        }

        if (cleanupKey.Length > 0)
        {
            string? cleanupError = await TryDeleteVaultSecretAsync(cleanupKey, ct).ConfigureAwait(true);
            if (cleanupError is not null)
            {
                string warning = FormatT("profiles.toast.secretCleanupFailed", cleanupError);
                LogDiagnostic(LogLevel.Warn, "profiles", warning, "account=" + accountId);
            }
        }
        return result;
    }

    /// <summary>删除保险库中的密钥；成功或不存在返回 null，失败返回安全错误消息（不含密钥）。</summary>
    async Task<string?> TryDeleteVaultSecretAsync(string targetKey, CancellationToken ct = default)
    {
        if (_host is not ISecretVaultHost vault)
            return T("profiles.err.vaultUnsupported");
        try
        {
            var deleted = await vault.DeleteSecretAsync(targetKey, ct).ConfigureAwait(true);
            if (deleted is null || !deleted.Ok)
                return SafeVaultMessage(deleted?.Message);
            return null;
        }
        catch (Exception ex)
        {
            return SafeVaultMessage(ex.Message);
        }
    }

    public ProfileOpResult ClearAccountSecret(string id) =>
        ClearAccountSecretAsync(id).GetAwaiter().GetResult();

    public ProfileOpResult VerifyAccountSecret(string id) =>
        VerifyAccountSecretAsync(id).GetAwaiter().GetResult();

    /// <summary>清除账户已保存的 API Key：同步删除保险库凭据并清除偏好中的安全引用元数据。</summary>
    public async Task<ProfileOpResult> ClearAccountSecretAsync(string id, CancellationToken ct = default)
    {
        EnsureProfilesLoaded();
        AccountEntry? acc = AccountById(id);
        if (acc is null) return FailProfile(T("profiles.err.accountMissing"));
        if (acc.AuthType != AccountAuthType.ApiKey) return FailProfile(T("profiles.err.noSavedSecret"));
        if (_host is not ISecretVaultHost vault) return FailProfile(T("profiles.err.vaultUnsupported"));
        string target = ModelProfiles.AccountSecretKey(acc.Id);
        SecretVaultResult deleted;
        try
        {
            deleted = await vault.DeleteSecretAsync(target, ct).ConfigureAwait(true)
                ?? SecretVaultResult.Fail("凭据保险库未返回结果");
        }
        catch (OperationCanceledException)
        {
            return FailProfile(FormatT("profiles.err.vaultDeleteFailed", "已取消"));
        }
        catch (Exception ex)
        {
            deleted = SecretVaultResult.Fail(SafeVaultMessage(ex.Message));
        }
        if (!deleted.Ok)
            return FailProfile(FormatT("profiles.err.vaultDeleteFailed", SafeVaultMessage(deleted.Message)));

        lock (_profilesLock)
        {
            var doc = Profiles.Value;
            int idx = -1;
            for (int i = 0; i < doc.Accounts.Count; i++)
            {
                if (string.Equals(doc.Accounts[i].Id, acc.Id, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
            }
            if (idx < 0) return FailProfile(T("profiles.err.accountMissing"));
            var current = doc.Accounts[idx];
            var next = doc.Clone();
            next.Accounts[idx] = current with
            {
                HasSavedSecret = false,
                SecretKind = string.Empty,
                SecretKeyName = string.Empty,
            };
            AccountSecretClearedNotice.Value = true;
            AccountDraftApiKey.Value = string.Empty;
            return SaveProfilesLocked(next, FormatT("profiles.toast.secretCleared", current.Label), current.Id);
        }
    }

    public ProfileOpResult RemoveAccount(string id) =>
        RemoveAccountAsync(id).GetAwaiter().GetResult();

    public async Task<ProfileOpResult> RemoveAccountAsync(string id, CancellationToken ct = default)
    {
        EnsureProfilesLoaded();
        AccountEntry removed;
        ProfileOpResult result;
        lock (_profilesLock)
        {
            var doc = Profiles.Value;
            int idx = -1;
            for (int i = 0; i < doc.Accounts.Count; i++)
            {
                if (string.Equals(doc.Accounts[i].Id, id, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
            }
            if (idx < 0) return FailProfile(T("profiles.err.accountMissing"));
            int refs = doc.Profiles.Count(p => string.Equals(p.AccountId, id, StringComparison.OrdinalIgnoreCase));
            if (refs > 0)
                return FailProfile(FormatT("profiles.err.accountReferencedDelete", refs));
            removed = doc.Accounts[idx];
            var next = doc.Clone();
            next.Accounts.RemoveAt(idx);
            if (string.Equals(AccountEditingId.Value, removed.Id, StringComparison.OrdinalIgnoreCase))
            {
                AccountDraftApiKey.Value = string.Empty;
                AccountSecretClearedNotice.Value = false;
            }
            result = SaveProfilesLocked(next, T("profiles.toast.accountDeleted"));
        }

        if (removed.AuthType == AccountAuthType.ApiKey || removed.HasSavedSecret)
        {
            string target = ModelProfiles.AccountSecretKey(removed.Id);
            string? cleanupError = await TryDeleteVaultSecretAsync(target, ct).ConfigureAwait(true);
            if (cleanupError is not null)
            {
                string warning = FormatT("profiles.toast.secretCleanupFailed", cleanupError);
                LogDiagnostic(LogLevel.Warn, "profiles", warning, "account=" + removed.Id);
                ShowToast(warning, "warn");
                return result with { Message = warning };
            }
        }
        return result;
    }

    // ---------------------------------------------------------------- profiles

    public ProfileOpResult AddProfile(string name, ModelRole role, string providerId, string accountId, string model, string effort = "", string mode = "")
    {
        EnsureProfilesLoaded();
        lock (_profilesLock)
        {
            var doc = Profiles.Value;
            if (doc.Profiles.Count >= ModelProfiles.MaxProfiles)
                return FailProfile(FormatT("profiles.err.maxProfiles", ModelProfiles.MaxProfiles));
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
            return SaveProfilesLocked(next, FormatT("profiles.toast.profileSaved", name.Trim()), id);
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
            if (idx < 0) return FailProfile(T("profiles.err.profileMissing"));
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
            return SaveProfilesLocked(next, FormatT("profiles.toast.profileSaved", name.Trim()), id);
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
            if (idx < 0) return FailProfile(T("profiles.err.profileMissing"));
            var next = doc.Clone();
            next.Profiles.RemoveAt(idx);
            foreach (var key in next.DefaultProfiles.Keys.ToList())
            {
                if (string.Equals(next.DefaultProfiles[key], id, StringComparison.OrdinalIgnoreCase))
                    next.DefaultProfiles.Remove(key);
            }
            return SaveProfilesLocked(next, T("profiles.toast.profileDeleted"));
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
            if (found is null) return FailProfile(T("profiles.err.profileMissing"));
            if (found.Role != role) return FailProfile(FormatT("profiles.err.profileRoleMismatch", LocalizeRole(role)));
            var next = doc.Clone();
            next.DefaultProfiles[ModelProfiles.RoleKey(role)] = found.Id;
            return SaveProfilesLocked(next, FormatT("profiles.toast.defaultSet", LocalizeRole(role), found.Name));
        }
    }

    public ProfileOpResult ResetProfilesToDefaults()
    {
        EnsureProfilesLoaded();
        var secretKeys = new List<string>();
        ProfileOpResult result;
        lock (_profilesLock)
        {
            LastApplyNote.Value = string.Empty;
            ProfilePanelError.Value = string.Empty;
            AccountFormOpen.Value = false;
            AccountEditingId.Value = string.Empty;
            AccountDraftApiKey.Value = string.Empty;
            AccountSecretClearedNotice.Value = false;
            AccountFormError.Value = string.Empty;
            ProfileFormOpen.Value = false;
            ProfileEditingId.Value = string.Empty;
            ProfileFormError.Value = string.Empty;
            var oldDoc = Profiles.Value;
            for (int i = 0; i < oldDoc.Accounts.Count; i++)
            {
                var acc = oldDoc.Accounts[i];
                if (acc.AuthType == AccountAuthType.ApiKey && acc.HasSavedSecret)
                    secretKeys.Add(ModelProfiles.AccountSecretKey(acc.Id));
            }
            var defaults = ModelProfilesDocument.CreateDefaults();
            Profiles.Value = defaults;
            SaveProfilesLocked(defaults);
            ShowToast(T("profiles.toast.reset"), "ok");
            result = new ProfileOpResult(true, T("profiles.toast.reset"));
        }
        for (int i = 0; i < secretKeys.Count; i++)
        {
            try
            {
                string? err = TryDeleteVaultSecretAsync(secretKeys[i]).GetAwaiter().GetResult();
                if (err is not null)
                    LogDiagnostic(LogLevel.Warn, "profiles", FormatT("profiles.toast.secretCleanupFailed", err));
            }
            catch
            {
                LogDiagnostic(LogLevel.Warn, "profiles", T("profiles.err.vaultUnsupported"));
            }
        }
        return result;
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
        if (s is null) return FailApply(T("profiles.err.selectSession"));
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
        if (profile is null) return FailApply(T("profiles.err.noProfile"));
        if (s.Status.Value == SessionStatus.Running)
            return FailApply(T("profiles.err.sessionRunning"));
        if (ApplyBusy.Value) return FailApply(T("profiles.err.busy"));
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
                            string failure = outcome.Message.Length > 0 ? outcome.Message : T("profiles.err.applyFailed");
                            if (applied > 0)
                                failure = FormatT("profiles.err.applyPartial", applied, changes.Count, change.ConfigId, failure);
                            return FailApply(failure);
                        }
                        applied++;
                    }
                    string note = FormatT("profiles.note.applied", profile.Name, applied);
                    LastApplyNote.Value = note;
                    ShowToast(FormatT("profiles.toast.applied", profile.Name), "ok");
                    return new ProfileApplyResult(true, true, applied, note);
                }
            }

            s.Model.Value = profile.Model;
            ScheduleSaveSessions();
            string fallbackNote = canAcp
                ? FormatT("profiles.note.fallbackMismatch", profile.Name)
                : FormatT("profiles.note.fallbackOnly", profile.Name);
            LastApplyNote.Value = fallbackNote;
            ShowToast(FormatT("profiles.toast.applied", profile.Name), "ok");
            return new ProfileApplyResult(true, false, 0, fallbackNote);
        }
        catch (Exception ex)
        {
            return FailApply(FormatT("profiles.err.applyFailedDetail", ex.Message));
        }
        finally
        {
            ApplyBusy.Value = false;
        }
    }
}
