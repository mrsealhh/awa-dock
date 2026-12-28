using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwaDock.Stores;

public sealed partial class AppStore
{
    // ---------------------------------------------------------------- 扩展中心（ExtensionsPanel）

    public const string ExtensionsUnsupportedMessage = "当前宿主不支持扩展管理";

    public State<ExtensionsSnapshot?> Extensions { get; } = new((ExtensionsSnapshot?)null);
    public State<bool> ExtensionsLoading { get; } = new(false);
    public State<bool> ExtensionsBusy { get; } = new(false);
    public State<string> ExtensionsError { get; } = new(string.Empty);
    public State<bool> ExtensionsUnsupported { get; } = new(false);
    public State<string> ExtensionsTab { get; } = new("mcp");
    public State<string> ExtensionsMessage { get; } = new(string.Empty);
    public State<string> ExtensionsSelectedSkill { get; } = new(string.Empty);

    // ---------------------------------------------------------------- 能力库（Extensions Hub · Capability Library）

    public const string CapabilityLibraryUnsupportedMessage = "当前宿主不支持能力库";
    public const string CapabilityLibraryBusyMessage = "已有能力操作正在进行，请稍候";
    public const string CapabilityLibraryExtensionBusyMessage = "扩展配置正在保存，请稍候再操作能力库";
    public const string CapabilityLibraryProbeBusyMessage = "MCP 探测进行中，请稍候再操作能力库";
    public const string PrefLibraryCatalogUrl = "awadock.library.catalog.v1";

    public State<CapabilityCatalog?> CapabilityCatalog { get; } = new((CapabilityCatalog?)null);
    public State<bool> CapabilityCatalogLoading { get; } = new(false);
    public State<string> CapabilityCatalogError { get; } = new(string.Empty);
    public State<string> CapabilityCatalogUrl { get; } = new(string.Empty);
    public State<string> CapabilityLibraryQuery { get; } = new(string.Empty);
    public State<string> CapabilityLibraryKindFilter { get; } = new("all");
    public State<IReadOnlyList<InstalledCapability>> InstalledCapabilities { get; } = new(Array.Empty<InstalledCapability>());
    public State<string> CapabilityBusyId { get; } = new(string.Empty);
    public State<CapabilityDownloadProgress?> CapabilityInstallProgress { get; } = new((CapabilityDownloadProgress?)null);
    public State<string> CapabilityMessage { get; } = new(string.Empty);
    public State<string> CapabilityError { get; } = new(string.Empty);
    public State<bool> CapabilityLibraryLoaded { get; } = new(false);

    // 目录签名信任（可信公钥与确认门禁）
    public State<CatalogTrustResult?> CapabilityCatalogTrust { get; } = new((CatalogTrustResult?)null);
    public State<IReadOnlyList<TrustedCatalogKey>> CatalogTrustKeys { get; } = new(Array.Empty<TrustedCatalogKey>());
    public State<bool> CapabilityTrustAcknowledged { get; } = new(false);
    public State<string> CatalogTrustKeyLabel { get; } = new(string.Empty);
    public State<string> CatalogTrustKeyPem { get; } = new(string.Empty);
    public State<string> CatalogTrustError { get; } = new(string.Empty);
    public State<string> CatalogTrustMessage { get; } = new(string.Empty);
    public State<bool> CatalogTrustBusy { get; } = new(false);

    public bool CanManageCatalogTrust => _host is ICatalogTrustHost;

    /// <summary>当前目录未通过签名校验且用户尚未确认信任时，阻止安装以免静默执行未验证目录。</summary>
    public bool CatalogTrustNeedsAck =>
        CapabilityCatalogTrust.Value is { RequiresAcknowledgment: true } && !CapabilityTrustAcknowledged.Value;

    public void AcknowledgeCatalogTrust()
    {
        if (_disposed) return;
        if (CapabilityCatalogTrust.Value is not { RequiresAcknowledgment: true } trust) return;
        CapabilityTrustAcknowledged.Value = true;
        CatalogTrustError.Value = string.Empty;
        CatalogTrustMessage.Value = "已确认信任当前能力目录：" + trust.Summary;
        ShowToast("已确认信任当前能力目录", "ok");
    }

    public void SetCatalogTrustKeyLabel(string? value) => CatalogTrustKeyLabel.Value = value ?? string.Empty;

    public void SetCatalogTrustKeyPem(string? value) => CatalogTrustKeyPem.Value = value ?? string.Empty;

    public async Task EnsureCatalogTrustKeysLoadedAsync(bool force = false)
    {
        if (_disposed) return;
        if (_host is not ICatalogTrustHost host)
        {
            CatalogTrustKeys.Value = Array.Empty<TrustedCatalogKey>();
            return;
        }
        if (!force && CatalogTrustKeys.Value.Count > 0) return;
        try
        {
            var keys = await host.ListTrustedCatalogKeysAsync(CancellationToken.None).ConfigureAwait(false);
            if (_disposed) return;
            CatalogTrustKeys.Value = keys ?? Array.Empty<TrustedCatalogKey>();
        }
        catch (Exception ex)
        {
            if (_disposed) return;
            CatalogTrustError.Value = "读取信任密钥失败：" + ex.Message;
        }
    }

    public async Task<bool> AddCatalogTrustKeyAsync()
    {
        if (_disposed || CatalogTrustBusy.Value) return false;
        if (_host is not ICatalogTrustHost host)
        {
            CatalogTrustError.Value = "当前宿主不支持管理信任公钥";
            return false;
        }
        CatalogTrustError.Value = string.Empty;
        CatalogTrustMessage.Value = string.Empty;
        CatalogTrustBusy.Value = true;
        try
        {
            var result = await host.AddTrustedCatalogKeyAsync(CatalogTrustKeyLabel.Value, CatalogTrustKeyPem.Value, null, CancellationToken.None).ConfigureAwait(false);
            if (_disposed) return false;
            if (result is null || !result.Ok)
            {
                CatalogTrustError.Value = result is null || string.IsNullOrWhiteSpace(result.Error) ? "添加信任公钥失败" : result.Error;
                ShowToast(CatalogTrustError.Value, "warn");
                return false;
            }
            CatalogTrustKeys.Value = result.Keys ?? Array.Empty<TrustedCatalogKey>();
            CatalogTrustKeyLabel.Value = string.Empty;
            CatalogTrustKeyPem.Value = string.Empty;
            CatalogTrustMessage.Value = result.Key is null
                ? "已添加信任公钥"
                : $"已添加信任公钥：{result.Key.KeyId}（指纹 {result.Key.Fingerprint[..Math.Min(16, result.Key.Fingerprint.Length)]}…）";
            ShowToast("已添加信任公钥", "ok");
            await ReloadCatalogAfterTrustChangeAsync().ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            if (_disposed) return false;
            CatalogTrustError.Value = "添加信任公钥失败：" + ex.Message;
            ShowToast(CatalogTrustError.Value, "warn");
            return false;
        }
        finally
        {
            if (!_disposed) CatalogTrustBusy.Value = false;
        }
    }

    public async Task<bool> RemoveCatalogTrustKeyAsync(string keyId)
    {
        if (_disposed || CatalogTrustBusy.Value) return false;
        if (_host is not ICatalogTrustHost host)
        {
            CatalogTrustError.Value = "当前宿主不支持管理信任公钥";
            return false;
        }
        CatalogTrustError.Value = string.Empty;
        CatalogTrustMessage.Value = string.Empty;
        CatalogTrustBusy.Value = true;
        try
        {
            var result = await host.RemoveTrustedCatalogKeyAsync(keyId, CancellationToken.None).ConfigureAwait(false);
            if (_disposed) return false;
            if (result is null || !result.Ok)
            {
                CatalogTrustError.Value = result is null || string.IsNullOrWhiteSpace(result.Error) ? "移除信任公钥失败" : result.Error;
                ShowToast(CatalogTrustError.Value, "warn");
                return false;
            }
            CatalogTrustKeys.Value = result.Keys ?? Array.Empty<TrustedCatalogKey>();
            CatalogTrustMessage.Value = "已移除信任公钥：" + keyId;
            ShowToast(CatalogTrustMessage.Value, "ok");
            await ReloadCatalogAfterTrustChangeAsync().ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            if (_disposed) return false;
            CatalogTrustError.Value = "移除信任公钥失败：" + ex.Message;
            ShowToast(CatalogTrustError.Value, "warn");
            return false;
        }
        finally
        {
            if (!_disposed) CatalogTrustBusy.Value = false;
        }
    }

    async Task ReloadCatalogAfterTrustChangeAsync()
    {
        if (_disposed || _host is not ICapabilityLibraryHost) return;
        if (CapabilityCatalogLoading.Value || CapabilityBusyId.Value.Length > 0) return;
        await EnsureCapabilityLibraryLoadedAsync(force: true).ConfigureAwait(false);
    }

    /// <summary>当前宿主是否实现能力库可选能力。</summary>
    public bool CanUseCapabilityLibrary => _host is ICapabilityLibraryHost;

    int _capabilitySeq;
    int _capabilityEpoch;
    PreferencesStore? _capabilityPrefsSource;
    string _capabilityLoadedWorkspace = string.Empty;
    string _capabilityLoadedCatalogUrl = string.Empty;
    string _capabilityCatalogBaseUrl = string.Empty;
    string _capabilityLoadingKey = string.Empty;

    // MCP 实时探测（临时态，不持久化；重载 / 工作区切换 / 编辑服务器后清理）
    public const int MaxProbeBatch = 8;
    public const string McpProbeUnsupportedMessage = "当前宿主不支持 MCP 探测";
    public const string McpProbeBusyMessage = "已有 MCP 探测正在进行，请稍候";
    public const string McpProbeWriteBusyMessage = "配置正在保存，请稍后再探测";

    public State<IReadOnlyList<McpProbeResult>> McpProbeResults { get; } = new(Array.Empty<McpProbeResult>());
    public State<string> McpProbeBusy { get; } = new(string.Empty);
    public State<int> McpProbeBatchDone { get; } = new(0);
    public State<int> McpProbeBatchTotal { get; } = new(0);
    public State<string> McpProbeError { get; } = new(string.Empty);
    public State<string> McpProbeExpanded { get; } = new(string.Empty);

    /// <summary>当前宿主是否同时支持扩展配置与 MCP 探测。</summary>
    public bool CanProbeMcp => _host is IExtensionsHost and IMcpProbeHost;

    int _mcpProbeGate;
    int _mcpProbeEpoch;
    CancellationTokenSource? _mcpProbeCts;

    // MCP 新增表单草稿
    public State<string> ExtensionsMcpName { get; } = new(string.Empty);
    public State<string> ExtensionsMcpTransport { get; } = new("local");
    public State<string> ExtensionsMcpCommand { get; } = new(string.Empty);
    public State<string> ExtensionsMcpUrl { get; } = new(string.Empty);
    public State<bool> ExtensionsMcpEnabled { get; } = new(true);
    public State<string> ExtensionsMcpFormError { get; } = new(string.Empty);

    // 插件新增表单草稿
    public State<string> ExtensionsPluginDraft { get; } = new(string.Empty);
    public State<string> ExtensionsPluginError { get; } = new(string.Empty);

    int _extensionsSeq;
    int _extensionsEpoch;
    bool _extensionsLoaded;
    string _extensionsLoadedWorkspace = string.Empty;
    string _extensionsLoadingWorkspace = string.Empty;

    /// <summary>加载当前工作区的扩展配置；同一工作区已加载且非 force 时复用缓存，并发请求合并。</summary>
    public async Task EnsureExtensionsLoadedAsync(bool force = false)
    {
        if (_disposed) return;
        string ws = Workspace.Value ?? string.Empty;
        if (!force)
        {
            if (_extensionsLoaded && string.Equals(_extensionsLoadedWorkspace, ws, StringComparison.Ordinal)) return;
            if (ExtensionsLoading.Value && string.Equals(_extensionsLoadingWorkspace, ws, StringComparison.Ordinal)) return;
        }
        if (_host is not IExtensionsHost ext)
        {
            ExtensionsUnsupported.Value = true;
            ExtensionsError.Value = ExtensionsUnsupportedMessage;
            ExtensionsLoading.Value = false;
            Extensions.Value = ExtensionsSnapshot.Empty(ExtensionsCatalog.ConfigPathFor(ws), ExtensionsUnsupportedMessage);
            return;
        }

        ExtensionsUnsupported.Value = false;
        int seq = ++_extensionsSeq;
        _extensionsLoadingWorkspace = ws;
        ExtensionsLoading.Value = true;
        ExtensionsError.Value = string.Empty;
        try
        {
            var snapshot = await ext.LoadExtensionsAsync(ws, CancellationToken.None).ConfigureAwait(false);
            if (_disposed || seq != _extensionsSeq) return;
            snapshot ??= ExtensionsSnapshot.Empty(ExtensionsCatalog.ConfigPathFor(ws), "扩展配置读取返回空结果");
            Extensions.Value = snapshot;
            ExtensionsError.Value = snapshot.Error ?? string.Empty;
            _extensionsLoaded = true;
            _extensionsLoadedWorkspace = ws;
            ClearMcpProbeState();
            EnsureSelectedSkillExists(snapshot);
        }
        catch (Exception ex)
        {
            if (_disposed || seq != _extensionsSeq) return;
            _extensionsLoaded = false;
            string message = string.IsNullOrWhiteSpace(ex.Message) ? "读取扩展配置失败" : ex.Message;
            ExtensionsError.Value = message;
            Extensions.Value = ExtensionsSnapshot.Empty(ExtensionsCatalog.ConfigPathFor(ws), message);
            ClearMcpProbeState();
        }
        finally
        {
            if (!_disposed && seq == _extensionsSeq)
            {
                ExtensionsLoading.Value = false;
                _extensionsLoadingWorkspace = string.Empty;
            }
        }
    }

    /// <summary>强制重新读取当前工作区扩展配置（不弹 toast）。</summary>
    public Task RefreshExtensionsAsync() => EnsureExtensionsLoadedAsync(force: true);

    /// <summary>重载配置：重新读取 opencode.json 并清理缓存，提示新会话生效。</summary>
    public async Task ReloadExtensionsAsync()
    {
        if (_disposed || ExtensionsBusy.Value) return;
        if (_host is not IExtensionsHost)
        {
            ExtensionsUnsupported.Value = true;
            ExtensionsError.Value = ExtensionsUnsupportedMessage;
            ShowToast(ExtensionsUnsupportedMessage, "warn");
            return;
        }
        await EnsureExtensionsLoadedAsync(force: true).ConfigureAwait(false);
        if (_disposed) return;
        if (ExtensionsError.Value.Length > 0)
        {
            ShowToast(ExtensionsError.Value, "warn");
            return;
        }
        string message = "配置已重载，新会话生效";
        ExtensionsMessage.Value = message;
        ShowToast(message, "ok");
    }

    // ---------------------------------------------------------------- tab / drafts / selection

    public void SetExtensionsTab(string? tab)
    {
        string normalized = (tab ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized is not ("mcp" or "skills" or "plugins" or "library")) return;
        ExtensionsTab.Value = normalized;
    }

    public void SetMcpNameDraft(string? value)
    {
        ExtensionsMcpName.Value = value ?? string.Empty;
        if (ExtensionsMcpFormError.Value.Length > 0) ExtensionsMcpFormError.Value = string.Empty;
    }

    public void SetMcpTransportDraft(string? transport)
    {
        string normalized = string.Equals((transport ?? string.Empty).Trim(), "remote", StringComparison.OrdinalIgnoreCase) ? "remote" : "local";
        ExtensionsMcpTransport.Value = normalized;
        if (ExtensionsMcpFormError.Value.Length > 0) ExtensionsMcpFormError.Value = string.Empty;
    }

    public void SetMcpCommandDraft(string? value)
    {
        ExtensionsMcpCommand.Value = value ?? string.Empty;
        if (ExtensionsMcpFormError.Value.Length > 0) ExtensionsMcpFormError.Value = string.Empty;
    }

    public void SetMcpUrlDraft(string? value)
    {
        ExtensionsMcpUrl.Value = value ?? string.Empty;
        if (ExtensionsMcpFormError.Value.Length > 0) ExtensionsMcpFormError.Value = string.Empty;
    }

    public void SetMcpEnabledDraft(bool enabled) => ExtensionsMcpEnabled.Value = enabled;

    public void ToggleMcpEnabledDraft() => ExtensionsMcpEnabled.Value = !ExtensionsMcpEnabled.Value;

    public void SetPluginDraft(string? value)
    {
        ExtensionsPluginDraft.Value = value ?? string.Empty;
        if (ExtensionsPluginError.Value.Length > 0) ExtensionsPluginError.Value = string.Empty;
    }

    public void ClearExtensionsFormErrors()
    {
        ExtensionsMcpFormError.Value = string.Empty;
        ExtensionsPluginError.Value = string.Empty;
    }

    public void SelectSkill(string? name)
    {
        ExtensionsSelectedSkill.Value = (name ?? string.Empty).Trim();
    }

    void EnsureSelectedSkillExists(ExtensionsSnapshot snapshot)
    {
        string selected = ExtensionsSelectedSkill.Value;
        if (selected.Length == 0) return;
        if (!snapshot.Skills.Any(s => string.Equals(s.Name, selected, StringComparison.Ordinal)))
            ExtensionsSelectedSkill.Value = string.Empty;
    }

    // ---------------------------------------------------------------- mutation core

    async Task<bool> RunExtensionsMutationAsync(
        ExtensionsConfigMutation mutation,
        string fallbackMessage,
        State<string>? formError = null,
        Action? onSuccess = null)
    {
        if (_disposed) return false;
        if (ExtensionsBusy.Value) return false;
        if (_host is not IExtensionsHost ext)
        {
            ExtensionsUnsupported.Value = true;
            ExtensionsError.Value = ExtensionsUnsupportedMessage;
            if (formError is not null) formError.Value = ExtensionsUnsupportedMessage;
            ShowToast(ExtensionsUnsupportedMessage, "warn");
            return false;
        }
        int epoch = _extensionsEpoch;
        string ws = Workspace.Value ?? string.Empty;
        ExtensionsBusy.Value = true;
        if (formError is not null) formError.Value = string.Empty;
        try
        {
            var result = await ext.SaveExtensionsAsync(ws, mutation, CancellationToken.None).ConfigureAwait(false);
            if (_disposed || epoch != _extensionsEpoch) return false;
            if (result is null)
            {
                string msg = "扩展配置操作失败";
                ExtensionsError.Value = msg;
                if (formError is not null) formError.Value = msg;
                ShowToast(msg, "warn");
                return false;
            }
            if (result.Snapshot is not null)
            {
                Extensions.Value = result.Snapshot;
                _extensionsLoaded = true;
                _extensionsLoadedWorkspace = ws;
                EnsureSelectedSkillExists(result.Snapshot);
            }
            if (!result.Ok)
            {
                string msg = string.IsNullOrWhiteSpace(result.Error) ? "操作失败" : result.Error;
                ExtensionsError.Value = msg;
                if (formError is not null) formError.Value = msg;
                ShowToast(msg, "warn");
                return false;
            }
            ExtensionsError.Value = result.Snapshot?.Error ?? string.Empty;
            InvalidateMcpProbeForMutation(mutation);
            string okMsg = string.IsNullOrWhiteSpace(result.Message) ? fallbackMessage : result.Message;
            ExtensionsMessage.Value = okMsg;
            onSuccess?.Invoke();
            ShowToast(okMsg, "ok");
            return true;
        }
        catch (Exception ex)
        {
            if (_disposed || epoch != _extensionsEpoch) return false;
            string msg = string.IsNullOrWhiteSpace(ex.Message) ? "扩展配置操作失败" : ex.Message;
            ExtensionsError.Value = msg;
            if (formError is not null) formError.Value = msg;
            ShowToast(msg, "warn");
            return false;
        }
        finally
        {
            if (!_disposed && epoch == _extensionsEpoch) ExtensionsBusy.Value = false;
        }
    }

    // ---------------------------------------------------------------- MCP actions

    public Task<bool> ToggleMcpAsync(string name)
    {
        if (_disposed || ExtensionsBusy.Value) return Task.FromResult(false);
        var server = Extensions.Value?.McpServers.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal));
        if (server is null)
        {
            ShowToast("未找到 MCP 服务器：" + name, "warn");
            return Task.FromResult(false);
        }
        return RunExtensionsMutationAsync(
            new ExtensionsConfigMutation(ExtensionsMutationKind.ToggleMcp, name, !server.Enabled),
            (server.Enabled ? "已禁用" : "已启用") + " MCP：" + name);
    }

    /// <summary>从界面表单草稿校验并新增（同名则更新）MCP 服务器。</summary>
    public Task<bool> AddMcpDraftAsync()
    {
        if (_disposed || ExtensionsBusy.Value) return Task.FromResult(false);
        string name = (ExtensionsMcpName.Value ?? string.Empty).Trim();
        string transport = string.Equals((ExtensionsMcpTransport.Value ?? string.Empty).Trim(), "remote", StringComparison.OrdinalIgnoreCase) ? "remote" : "local";
        IReadOnlyList<string> command = transport == "local"
            ? ExtensionsCatalog.SplitCommandLine(ExtensionsMcpCommand.Value)
            : Array.Empty<string>();
        string url = transport == "remote" ? (ExtensionsMcpUrl.Value ?? string.Empty).Trim() : string.Empty;
        var draft = new McpServerDraft(name, transport, command, url, ExtensionsMcpEnabled.Value);
        return AddMcpAsync(draft);
    }

    public Task<bool> AddMcpAsync(McpServerDraft draft)
    {
        if (_disposed || ExtensionsBusy.Value) return Task.FromResult(false);
        string validation = ExtensionsCatalog.ValidateDraft(draft);
        if (validation.Length > 0)
        {
            ExtensionsMcpFormError.Value = validation;
            ShowToast(validation, "warn");
            return Task.FromResult(false);
        }
        string transport = draft.Transport.Trim().ToLowerInvariant();
        var normalized = draft with { Name = draft.Name.Trim(), Transport = transport, Url = transport == "remote" ? draft.Url.Trim() : string.Empty };
        return RunExtensionsMutationAsync(
            new ExtensionsConfigMutation(ExtensionsMutationKind.AddMcp, normalized.Name, normalized.Enabled, normalized),
            "已保存 MCP 服务器：" + normalized.Name,
            ExtensionsMcpFormError,
            () =>
            {
                ExtensionsMcpName.Value = string.Empty;
                ExtensionsMcpCommand.Value = string.Empty;
                ExtensionsMcpUrl.Value = string.Empty;
                ExtensionsMcpEnabled.Value = true;
            });
    }

    public Task<bool> RemoveMcpAsync(string name)
    {
        if (_disposed || ExtensionsBusy.Value) return Task.FromResult(false);
        string trimmed = (name ?? string.Empty).Trim();
        return RunExtensionsMutationAsync(
            new ExtensionsConfigMutation(ExtensionsMutationKind.RemoveMcp, trimmed),
            "已移除 MCP：" + trimmed);
    }

    // ---------------------------------------------------------------- plugin actions

    public Task<bool> TogglePluginAsync(string name)
    {
        if (_disposed || ExtensionsBusy.Value) return Task.FromResult(false);
        var plugin = Extensions.Value?.Plugins.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal));
        if (plugin is null)
        {
            ShowToast("未找到插件：" + name, "warn");
            return Task.FromResult(false);
        }
        return RunExtensionsMutationAsync(
            new ExtensionsConfigMutation(ExtensionsMutationKind.TogglePlugin, name, !plugin.Enabled),
            (plugin.Enabled ? "已禁用" : "已启用") + " 插件：" + name);
    }

    public Task<bool> AddPluginDraftAsync() => AddPluginAsync(ExtensionsPluginDraft.Value);

    public Task<bool> AddPluginAsync(string pluginName)
    {
        if (_disposed || ExtensionsBusy.Value) return Task.FromResult(false);
        string trimmed = (pluginName ?? string.Empty).Trim();
        string validation = ExtensionsCatalog.ValidatePluginName(trimmed);
        if (validation.Length > 0)
        {
            ExtensionsPluginError.Value = validation;
            ShowToast(validation, "warn");
            return Task.FromResult(false);
        }
        return RunExtensionsMutationAsync(
            new ExtensionsConfigMutation(ExtensionsMutationKind.AddPlugin, trimmed),
            "已添加插件：" + trimmed,
            ExtensionsPluginError,
            () => ExtensionsPluginDraft.Value = string.Empty);
    }

    public Task<bool> RemovePluginAsync(string name)
    {
        if (_disposed || ExtensionsBusy.Value) return Task.FromResult(false);
        string trimmed = (name ?? string.Empty).Trim();
        return RunExtensionsMutationAsync(
            new ExtensionsConfigMutation(ExtensionsMutationKind.RemovePlugin, trimmed),
            "已移除插件：" + trimmed);
    }

    // ---------------------------------------------------------------- workspace reset

    /// <summary>工作区切换时清空扩展缓存与面板草稿；若扩展面板正打开则立即重新加载。</summary>
    public void ResetWorkspaceExtensions()
    {
        if (_disposed) return;
        _extensionsSeq++;
        _extensionsEpoch++;
        _extensionsLoaded = false;
        _extensionsLoadedWorkspace = string.Empty;
        _extensionsLoadingWorkspace = string.Empty;
        ExtensionsLoading.Value = false;
        ExtensionsBusy.Value = false;
        ExtensionsUnsupported.Value = false;
        Extensions.Value = null;
        ExtensionsError.Value = string.Empty;
        ExtensionsMessage.Value = string.Empty;
        ExtensionsSelectedSkill.Value = string.Empty;
        ExtensionsMcpFormError.Value = string.Empty;
        ExtensionsPluginError.Value = string.Empty;
        ClearMcpProbeState();
        ResetWorkspaceCapabilityLibrary();
        if (RightOpen.Value && RightTool.Value == "extensions")
        {
            _ = EnsureExtensionsLoadedAsync(force: true);
            if (string.Equals(ExtensionsTab.Value, "library", StringComparison.Ordinal))
                _ = EnsureCapabilityLibraryLoadedAsync(force: true);
        }
    }

    // ---------------------------------------------------------------- 能力库（Capability Library）

    void EnsureCapabilityPrefsLoaded()
    {
        if (ReferenceEquals(_capabilityPrefsSource, _prefs)) return;
        _capabilityPrefsSource = _prefs;
        string url = string.Empty;
        try
        {
            url = _prefs?.GetString(PrefLibraryCatalogUrl, string.Empty) ?? string.Empty;
        }
        catch
        {
            url = string.Empty;
        }
        CapabilityCatalogUrl.Value = (url ?? string.Empty).Trim();
    }

    void SaveCapabilityCatalogUrlPreference(string url)
    {
        try
        {
            _prefs?.SetString(PrefLibraryCatalogUrl, url ?? string.Empty);
        }
        catch
        {
            // 偏好写入失败不影响当前会话
        }
    }

    void ResetWorkspaceCapabilityLibrary()
    {
        _capabilitySeq++;
        _capabilityEpoch++;
        _capabilityLoadedWorkspace = string.Empty;
        _capabilityLoadedCatalogUrl = string.Empty;
        _capabilityCatalogBaseUrl = string.Empty;
        _capabilityLoadingKey = string.Empty;
        CapabilityCatalogLoading.Value = false;
        CapabilityCatalogError.Value = string.Empty;
        CapabilityCatalog.Value = null;
        CapabilityLibraryLoaded.Value = false;
        InstalledCapabilities.Value = Array.Empty<InstalledCapability>();
        CapabilityBusyId.Value = string.Empty;
        CapabilityInstallProgress.Value = null;
        CapabilityMessage.Value = string.Empty;
        CapabilityError.Value = string.Empty;
        CapabilityCatalogTrust.Value = null;
        CapabilityTrustAcknowledged.Value = false;
        CatalogTrustError.Value = string.Empty;
        CatalogTrustMessage.Value = string.Empty;
    }

    public void SetCapabilityCatalogUrl(string? url)
    {
        CapabilityCatalogUrl.Value = CapabilityLibrary.ClipText((url ?? string.Empty).Trim(), CapabilityLibrary.MaxUrlLength);
        if (CapabilityCatalogError.Value.Length > 0) CapabilityCatalogError.Value = string.Empty;
    }

    public void SetCapabilityLibraryQuery(string? query)
    {
        CapabilityLibraryQuery.Value = CapabilityLibrary.ClipText(query ?? string.Empty, 100);
    }

    public void SetCapabilityLibraryKindFilter(string? kind)
    {
        CapabilityLibraryKindFilter.Value = CapabilityLibrary.NormalizeKindFilter(kind);
    }

    public void ClearCapabilityLibraryErrors()
    {
        CapabilityError.Value = string.Empty;
        CapabilityCatalogError.Value = string.Empty;
    }

    /// <summary>当前目录经搜索词与类型过滤后的能力包（保持目录原始顺序）。</summary>
    public IReadOnlyList<CapabilityPack> FilteredCapabilityPacks() =>
        CapabilityLibrary.FilterPacks(CapabilityCatalog.Value?.Packs, CapabilityLibraryQuery.Value, CapabilityLibraryKindFilter.Value);

    public InstalledCapability? InstalledCapabilityOf(string? packId) =>
        CapabilityLibrary.FindInstalled(InstalledCapabilities.Value, packId);

    public CapabilityInstallStatus CapabilityStatusOf(CapabilityPack? pack) =>
        CapabilityLibrary.GetInstallStatus(pack, InstalledCapabilityOf(pack?.Id));

    public bool IsCapabilityBusy(string? packId) =>
        !string.IsNullOrEmpty(packId) && string.Equals(CapabilityBusyId.Value, packId, StringComparison.Ordinal);

    /// <summary>按当前目录地址与工作区加载能力目录与已安装清单；同一条件下已加载且非 force 时复用缓存。</summary>
    public async Task EnsureCapabilityLibraryLoadedAsync(bool force = false)
    {
        if (_disposed) return;
        EnsureCapabilityPrefsLoaded();
        if (_host is not ICapabilityLibraryHost lib)
        {
            CapabilityCatalogLoading.Value = false;
            CapabilityCatalogError.Value = CapabilityLibraryUnsupportedMessage;
            CapabilityLibraryLoaded.Value = false;
            return;
        }
        string ws = Workspace.Value ?? string.Empty;
        string url = (CapabilityCatalogUrl.Value ?? string.Empty).Trim();
        string key = ws + "\u001f" + url;
        if (!force)
        {
            if (CapabilityLibraryLoaded.Value &&
                CapabilityCatalog.Value is not null &&
                string.Equals(_capabilityLoadedWorkspace, ws, StringComparison.Ordinal) &&
                string.Equals(_capabilityLoadedCatalogUrl, url, StringComparison.Ordinal))
                return;
            if (CapabilityCatalogLoading.Value && string.Equals(_capabilityLoadingKey, key, StringComparison.Ordinal))
                return;
        }
        int seq = ++_capabilitySeq;
        _capabilityLoadingKey = key;
        bool needCatalog = force || CapabilityCatalog.Value is null || !string.Equals(_capabilityLoadedCatalogUrl, url, StringComparison.Ordinal);
        CapabilityCatalogLoading.Value = true;
        CatalogTrustError.Value = string.Empty;
        CapabilityCatalogError.Value = string.Empty;
        try
        {
            if (_host is ICatalogTrustHost trustHost && (force || CatalogTrustKeys.Value.Count == 0))
            {
                try
                {
                    var keys = await trustHost.ListTrustedCatalogKeysAsync(CancellationToken.None).ConfigureAwait(false);
                    if (!_disposed) CatalogTrustKeys.Value = keys ?? Array.Empty<TrustedCatalogKey>();
                }
                catch
                {
                    // 信任密钥读取失败不阻断目录展示，但后续校验会以空信任列表处理
                }
            }
            if (needCatalog)
            {
                var result = await lib.LoadCatalogAsync(url, CancellationToken.None).ConfigureAwait(false);
                if (_disposed || seq != _capabilitySeq) return;
                if (result is null)
                {
                    CapabilityCatalogError.Value = "加载能力目录失败";
                }
                else if (!result.Ok || result.Catalog is null)
                {
                    CapabilityCatalogError.Value = string.IsNullOrWhiteSpace(result.Error) ? "加载能力目录失败" : result.Error;
                    CatalogTrustError.Value = string.IsNullOrWhiteSpace(result.Error) ? string.Empty : result.Error;
                    CapabilityCatalogTrust.Value = result.Trust;
                }
                else
                {
                    CapabilityCatalog.Value = result.Catalog;
                    CapabilityCatalogTrust.Value = result.Trust ?? (result.BuiltIn
                        ? CatalogTrustResult.BuiltinVerified()
                        : CatalogTrustResult.Unsigned("未签名：能力目录未提供签名信息"));
                    CapabilityTrustAcknowledged.Value = CapabilityCatalogTrust.Value.IsTrusted;
                    _capabilityCatalogBaseUrl = result.BuiltIn
                        ? string.Empty
                        : (string.IsNullOrWhiteSpace(result.SourceUrl) ? url : result.SourceUrl);
                    _capabilityLoadedCatalogUrl = url;
                    CapabilityCatalogError.Value = string.Empty;
                    CatalogTrustError.Value = string.Empty;
                }
            }
            var installed = await lib.ListInstalledAsync(ws, CancellationToken.None).ConfigureAwait(false);
            if (_disposed || seq != _capabilitySeq) return;
            InstalledCapabilities.Value = installed ?? Array.Empty<InstalledCapability>();
            _capabilityLoadedWorkspace = ws;
            CapabilityLibraryLoaded.Value = true;
        }
        catch (Exception ex)
        {
            if (_disposed || seq != _capabilitySeq) return;
            string msg = string.IsNullOrWhiteSpace(ex.Message) ? "能力库操作失败" : ex.Message;
            if (needCatalog) CapabilityCatalogError.Value = msg;
            else CapabilityError.Value = "读取已安装能力失败：" + msg;
            CapabilityLibraryLoaded.Value = true;
        }
        finally
        {
            if (!_disposed && seq == _capabilitySeq)
            {
                CapabilityCatalogLoading.Value = false;
                _capabilityLoadingKey = string.Empty;
            }
        }
    }

    /// <summary>从输入地址加载能力目录；地址为空表示使用内置离线目录。校验失败与加载错误以内联错误呈现。</summary>
    public async Task<bool> LoadCatalogFromUrlAsync(string? url)
    {
        if (_disposed) return false;
        EnsureCapabilityPrefsLoaded();
        if (_host is not ICapabilityLibraryHost)
        {
            CapabilityCatalogError.Value = CapabilityLibraryUnsupportedMessage;
            ShowToast(CapabilityLibraryUnsupportedMessage, "warn");
            return false;
        }
        if (CapabilityCatalogLoading.Value) return false;
        string trimmed = (url ?? string.Empty).Trim();
        if (trimmed.Length > 0)
        {
            string validation = CapabilityLibrary.ValidateCatalogUrl(trimmed);
            if (validation.Length > 0)
            {
                CapabilityCatalogError.Value = validation;
                ShowToast(validation, "warn");
                return false;
            }
        }
        CapabilityCatalogUrl.Value = trimmed;
        CapabilityMessage.Value = string.Empty;
        CapabilityCatalogError.Value = string.Empty;
        CapabilityError.Value = string.Empty;
        if (!string.Equals(_capabilityLoadedCatalogUrl, trimmed, StringComparison.Ordinal))
        {
            CapabilityCatalog.Value = null;
            CapabilityCatalogTrust.Value = null;
            CapabilityTrustAcknowledged.Value = false;
            _capabilityLoadedCatalogUrl = string.Empty;
            _capabilityCatalogBaseUrl = string.Empty;
        }
        SaveCapabilityCatalogUrlPreference(trimmed);
        await EnsureCapabilityLibraryLoadedAsync(force: true).ConfigureAwait(false);
        if (_disposed) return false;
        if (CapabilityCatalogError.Value.Length > 0)
        {
            ShowToast(CapabilityCatalogError.Value, "warn");
            return false;
        }
        int count = CapabilityCatalog.Value?.Packs.Count ?? 0;
        CapabilityMessage.Value = "已加载能力目录（" + count + " 个能力包）";
        ShowToast(CapabilityMessage.Value, "ok");
        return true;
    }

    public Task<bool> ResetCapabilityCatalogUrlAsync() => LoadCatalogFromUrlAsync(string.Empty);

    void ReportCapabilityGuard(string message)
    {
        CapabilityError.Value = message;
        ShowToast(message, "warn");
    }

    async Task RefreshExtensionsAfterCapabilityChangeAsync()
    {
        if (_disposed || _host is not IExtensionsHost) return;
        _extensionsLoaded = false;
        _extensionsLoadedWorkspace = string.Empty;
        ClearMcpProbeState();
        await EnsureExtensionsLoadedAsync(force: true).ConfigureAwait(false);
    }

    /// <summary>安装（或更新）能力包：校验忙 / 不支持 / 探测中守卫，更新进度、已安装列表与扩展快照。</summary>
    public async Task<bool> InstallCapabilityAsync(string packId)
    {
        if (_disposed) return false;
        if (_host is not ICapabilityLibraryHost lib)
        {
            CapabilityError.Value = CapabilityLibraryUnsupportedMessage;
            ShowToast(CapabilityLibraryUnsupportedMessage, "warn");
            return false;
        }
        if (CapabilityBusyId.Value.Length > 0)
        {
            ReportCapabilityGuard(CapabilityLibraryBusyMessage);
            return false;
        }
        if (ExtensionsBusy.Value)
        {
            ReportCapabilityGuard(CapabilityLibraryExtensionBusyMessage);
            return false;
        }
        if (McpProbeBusy.Value.Length > 0)
        {
            ReportCapabilityGuard(CapabilityLibraryProbeBusyMessage);
            return false;
        }
        string id = (packId ?? string.Empty).Trim();
        CapabilityPack? pack = null;
        var packs = CapabilityCatalog.Value?.Packs;
        if (packs is not null)
        {
            for (int i = 0; i < packs.Count; i++)
            {
                if (string.Equals(packs[i].Id, id, StringComparison.Ordinal))
                {
                    pack = packs[i];
                    break;
                }
            }
        }
        if (pack is null)
        {
            CapabilityError.Value = "未找到能力包：" + id;
            ShowToast(CapabilityError.Value, "warn");
            return false;
        }
        var existing = InstalledCapabilityOf(pack.Id);
        if (CapabilityLibrary.GetInstallStatus(pack, existing) == CapabilityInstallStatus.Installed)
        {
            CapabilityError.Value = "能力已安装：" + pack.Name + "；如需重装请先卸载";
            ShowToast(CapabilityError.Value, "info");
            return false;
        }
        string ws = Workspace.Value ?? string.Empty;
        if (CatalogTrustNeedsAck)
        {
            string trustMsg = "能力目录未通过签名校验（" + (CapabilityCatalogTrust.Value?.Summary ?? "未签名") + "），请先在能力库顶部确认信任后再安装";
            CapabilityError.Value = trustMsg;
            ShowToast(trustMsg, "warn");
            return false;
        }
        int epoch = _capabilityEpoch;
        CapabilityBusyId.Value = pack.Id;
        CapabilityError.Value = string.Empty;
        CapabilityMessage.Value = string.Empty;
        CapabilityInstallProgress.Value = new CapabilityDownloadProgress(pack.Id, "准备中", string.Empty, 0, 0, pack.SizeBytes);
        var progress = new InlineProgress<CapabilityDownloadProgress>(p =>
        {
            if (_disposed || epoch != _capabilityEpoch) return;
            if (!string.Equals(CapabilityBusyId.Value, pack.Id, StringComparison.Ordinal)) return;
            CapabilityInstallProgress.Value = p;
        });
        try
        {
            var result = await lib.InstallPackAsync(ws, pack, _capabilityCatalogBaseUrl, progress, CancellationToken.None).ConfigureAwait(false);
            if (_disposed || epoch != _capabilityEpoch) return false;
            if (result is null)
            {
                CapabilityError.Value = "安装能力包失败";
                ShowToast(CapabilityError.Value, "warn");
                return false;
            }
            if (!result.Ok)
            {
                CapabilityError.Value = string.IsNullOrWhiteSpace(result.Error) ? "安装能力包失败" : result.Error;
                ShowToast(CapabilityError.Value, "warn");
                return false;
            }
            if (result.InstalledList is not null) InstalledCapabilities.Value = result.InstalledList;
            string message = string.IsNullOrWhiteSpace(result.Message) ? "已安装能力：" + pack.Name : result.Message;
            CapabilityMessage.Value = message;
            CapabilityError.Value = string.Empty;
            ShowToast(message, "ok");
            await RefreshExtensionsAfterCapabilityChangeAsync().ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            if (_disposed || epoch != _capabilityEpoch) return false;
            string msg = string.IsNullOrWhiteSpace(ex.Message) ? "安装能力包失败" : ex.Message;
            CapabilityError.Value = msg;
            ShowToast(msg, "warn");
            return false;
        }
        finally
        {
            if (!_disposed && epoch == _capabilityEpoch)
            {
                CapabilityBusyId.Value = string.Empty;
                CapabilityInstallProgress.Value = null;
            }
        }
    }

    /// <summary>卸载已安装能力包：只移除清单记录的文件与匹配配置，并刷新扩展快照与探测结果。</summary>
    public async Task<bool> UninstallCapabilityAsync(string packId)
    {
        if (_disposed) return false;
        if (_host is not ICapabilityLibraryHost lib)
        {
            CapabilityError.Value = CapabilityLibraryUnsupportedMessage;
            ShowToast(CapabilityLibraryUnsupportedMessage, "warn");
            return false;
        }
        if (CapabilityBusyId.Value.Length > 0)
        {
            ReportCapabilityGuard(CapabilityLibraryBusyMessage);
            return false;
        }
        if (ExtensionsBusy.Value)
        {
            ReportCapabilityGuard(CapabilityLibraryExtensionBusyMessage);
            return false;
        }
        if (McpProbeBusy.Value.Length > 0)
        {
            ReportCapabilityGuard(CapabilityLibraryProbeBusyMessage);
            return false;
        }
        string id = (packId ?? string.Empty).Trim();
        var existing = InstalledCapabilityOf(id);
        if (existing is null)
        {
            CapabilityError.Value = "未安装能力：" + id;
            ShowToast(CapabilityError.Value, "warn");
            return false;
        }
        string ws = Workspace.Value ?? string.Empty;
        int epoch = _capabilityEpoch;
        CapabilityBusyId.Value = id;
        CapabilityError.Value = string.Empty;
        CapabilityMessage.Value = string.Empty;
        CapabilityInstallProgress.Value = new CapabilityDownloadProgress(id, "卸载中", string.Empty, 50, 0, 0);
        try
        {
            var result = await lib.UninstallPackAsync(ws, id, CancellationToken.None).ConfigureAwait(false);
            if (_disposed || epoch != _capabilityEpoch) return false;
            if (result is null)
            {
                CapabilityError.Value = "卸载能力包失败";
                ShowToast(CapabilityError.Value, "warn");
                return false;
            }
            if (!result.Ok)
            {
                CapabilityError.Value = string.IsNullOrWhiteSpace(result.Error) ? "卸载能力包失败" : result.Error;
                ShowToast(CapabilityError.Value, "warn");
                return false;
            }
            if (result.InstalledList is not null) InstalledCapabilities.Value = result.InstalledList;
            string fallbackName = string.IsNullOrWhiteSpace(existing.Name) ? existing.Id : existing.Name;
            string message = string.IsNullOrWhiteSpace(result.Message) ? "已卸载能力：" + fallbackName : result.Message;
            CapabilityMessage.Value = message;
            CapabilityError.Value = string.Empty;
            ShowToast(message, "ok");
            await RefreshExtensionsAfterCapabilityChangeAsync().ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            if (_disposed || epoch != _capabilityEpoch) return false;
            string msg = string.IsNullOrWhiteSpace(ex.Message) ? "卸载能力包失败" : ex.Message;
            CapabilityError.Value = msg;
            ShowToast(msg, "warn");
            return false;
        }
        finally
        {
            if (!_disposed && epoch == _capabilityEpoch)
            {
                CapabilityBusyId.Value = string.Empty;
                CapabilityInstallProgress.Value = null;
            }
        }
    }

    /// <summary>仅重新读取已安装能力清单（不重新加载目录）。</summary>
    public async Task<bool> RefreshInstalledAsync()
    {
        if (_disposed) return false;
        if (_host is not ICapabilityLibraryHost lib)
        {
            CapabilityError.Value = CapabilityLibraryUnsupportedMessage;
            return false;
        }
        try
        {
            var list = await lib.ListInstalledAsync(Workspace.Value ?? string.Empty, CancellationToken.None).ConfigureAwait(false);
            if (_disposed) return false;
            InstalledCapabilities.Value = list ?? Array.Empty<InstalledCapability>();
            return true;
        }
        catch (Exception ex)
        {
            if (!_disposed)
                CapabilityError.Value = "读取已安装能力失败：" + (string.IsNullOrWhiteSpace(ex.Message) ? "未知错误" : ex.Message);
            return false;
        }
    }

    sealed class InlineProgress<T> : IProgress<T>
    {
        readonly Action<T> _handler;

        public InlineProgress(Action<T> handler)
        {
            _handler = handler;
        }

        public void Report(T value)
        {
            try
            {
                _handler(value);
            }
            catch
            {
                // 进度回调失败不影响宿主操作
            }
        }
    }

    // ---------------------------------------------------------------- MCP 探测（临时态）

    McpServer? FindMcpServer(string? name)
    {
        string key = (name ?? string.Empty).Trim();
        if (key.Length == 0) return null;
        var list = Extensions.Value?.McpServers;
        if (list is null) return null;
        for (int i = 0; i < list.Count; i++)
            if (string.Equals(list[i].Name, key, StringComparison.Ordinal)) return list[i];
        return null;
    }

    static bool McpSequenceEqual(IReadOnlyList<string>? a, IReadOnlyList<string>? b)
    {
        int ac = a?.Count ?? 0;
        int bc = b?.Count ?? 0;
        if (ac != bc) return false;
        for (int i = 0; i < ac; i++)
            if (!string.Equals(a![i], b![i], StringComparison.Ordinal)) return false;
        return true;
    }

    static bool McpPairsEqual(IReadOnlyList<KeyValuePair<string, string>>? a, IReadOnlyList<KeyValuePair<string, string>>? b)
    {
        int ac = a?.Count ?? 0;
        int bc = b?.Count ?? 0;
        if (ac != bc) return false;
        for (int i = 0; i < ac; i++)
        {
            if (!string.Equals(a![i].Key, b![i].Key, StringComparison.Ordinal) ||
                !string.Equals(a[i].Value, b[i].Value, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    static bool SameMcpConfig(McpServer a, McpServer b)
    {
        if (!string.Equals(a.Name, b.Name, StringComparison.Ordinal)) return false;
        if (a.Enabled != b.Enabled) return false;
        if (!string.Equals(a.Transport, b.Transport, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(a.Url ?? string.Empty, b.Url ?? string.Empty, StringComparison.Ordinal)) return false;
        if (!McpSequenceEqual(a.Command, b.Command)) return false;
        if (!McpPairsEqual(a.Environment, b.Environment)) return false;
        if (!McpPairsEqual(a.Headers, b.Headers)) return false;
        return true;
    }

    static McpServer CloneMcpServer(McpServer s) =>
        s with
        {
            Command = s.Command is null ? Array.Empty<string>() : s.Command.ToList(),
            Environment = s.Environment is null ? Array.Empty<KeyValuePair<string, string>>() : s.Environment.ToList(),
            Headers = s.Headers is null ? Array.Empty<KeyValuePair<string, string>>() : s.Headers.ToList(),
        };

    bool McpServerStillCurrent(McpServer snapshot)
    {
        var current = FindMcpServer(snapshot.Name);
        return current is not null && SameMcpConfig(current, snapshot);
    }

    void SetMcpProbeResult(McpProbeResult result)
    {
        var list = McpProbeResults.Value;
        var next = new List<McpProbeResult>(list.Count + 1);
        bool replaced = false;
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].ServerName, result.ServerName, StringComparison.Ordinal))
            {
                if (!replaced)
                {
                    next.Add(result);
                    replaced = true;
                }
                continue;
            }
            next.Add(list[i]);
        }
        if (!replaced) next.Add(result);
        McpProbeResults.Value = next.ToArray();
    }

    void RemoveMcpProbe(string? name)
    {
        string key = (name ?? string.Empty).Trim();
        if (key.Length == 0) return;
        ClearMcpDetailForServer(key);
        if (string.Equals(McpProbeExpanded.Value, key, StringComparison.Ordinal))
            McpProbeExpanded.Value = string.Empty;
        var list = McpProbeResults.Value;
        if (list.Count == 0) return;
        var next = new List<McpProbeResult>(list.Count);
        bool removed = false;
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].ServerName, key, StringComparison.Ordinal))
            {
                removed = true;
                continue;
            }
            next.Add(list[i]);
        }
        if (removed) McpProbeResults.Value = next.ToArray();
    }

    void ClearMcpProbeState()
    {
        _mcpProbeEpoch++;
        var cts = _mcpProbeCts;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
        }
        McpProbeResults.Value = Array.Empty<McpProbeResult>();
        McpProbeBusy.Value = string.Empty;
        McpProbeBatchDone.Value = 0;
        McpProbeBatchTotal.Value = 0;
        McpProbeError.Value = string.Empty;
        McpProbeExpanded.Value = string.Empty;
        ClearMcpDetailState();
    }

    void InvalidateMcpProbeForMutation(ExtensionsConfigMutation? mutation)
    {
        if (mutation is null) return;
        switch (mutation.Kind)
        {
            case ExtensionsMutationKind.AddMcp:
                RemoveMcpProbe(mutation.Draft?.Name?.Trim() ?? mutation.Name);
                break;
            case ExtensionsMutationKind.ToggleMcp:
            case ExtensionsMutationKind.RemoveMcp:
                RemoveMcpProbe(mutation.Name);
                break;
        }
    }

    void DisposeMcpProbeCts(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            var current = _mcpProbeCts;
            _mcpProbeCts = null;
            try { current?.Dispose(); } catch { }
            return;
        }
        if (ReferenceEquals(_mcpProbeCts, cts)) _mcpProbeCts = null;
        try { cts.Dispose(); } catch { }
    }

    /// <summary>按名称读取某个 MCP 服务器最近一次探测结果（未探测返回 null）。</summary>
    public McpProbeResult? CurrentMcpProbe(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        var list = McpProbeResults.Value;
        for (int i = 0; i < list.Count; i++)
            if (string.Equals(list[i].ServerName, name, StringComparison.Ordinal)) return list[i];
        return null;
    }

    /// <summary>指定服务器当前是否正在探测。</summary>
    public bool IsMcpProbing(string? name) =>
        !string.IsNullOrEmpty(name) && string.Equals(McpProbeBusy.Value, name, StringComparison.Ordinal);

    /// <summary>展开 / 收起某个正常服务器的工具列表（同一时刻仅展开一个）。</summary>
    public void ToggleMcpTools(string? name)
    {
        string key = (name ?? string.Empty).Trim();
        if (key.Length == 0) return;
        McpProbeExpanded.Value = string.Equals(McpProbeExpanded.Value, key, StringComparison.Ordinal) ? string.Empty : key;
    }

    public bool IsMcpToolsExpanded(string? name) =>
        !string.IsNullOrEmpty(name) && string.Equals(McpProbeExpanded.Value, name, StringComparison.Ordinal);

    void ReportMcpProbeUnsupported()
    {
        string message = _host is IExtensionsHost ? McpProbeUnsupportedMessage : ExtensionsUnsupportedMessage;
        McpProbeError.Value = message;
        ShowToast(message, "warn");
    }

    void ReportMcpProbeGuard(string message)
    {
        McpProbeError.Value = message;
        ShowToast(message, "warn");
    }

    /// <summary>
    /// 探测单个 MCP 服务器：已禁用服务器直接标记为已禁用且不调用宿主；忙 / 不支持 / 保存中会被拦截。
    /// 探测结果按服务器名称覆盖保存；配置在探测期间变化时丢弃过期结果。
    /// </summary>
    public async Task<McpProbeResult?> ProbeMcpServerAsync(string name)
    {
        if (_disposed) return null;
        if (!CanProbeMcp)
        {
            ReportMcpProbeUnsupported();
            return null;
        }
        if (ExtensionsBusy.Value)
        {
            ReportMcpProbeGuard(McpProbeWriteBusyMessage);
            return null;
        }
        if (Interlocked.CompareExchange(ref _mcpProbeGate, 1, 0) != 0)
        {
            ReportMcpProbeGuard(McpProbeBusyMessage);
            return null;
        }
        int epoch = _mcpProbeEpoch;
        try
        {
            var server = FindMcpServer(name);
            if (server is null)
            {
                ShowToast("未找到 MCP 服务器：" + (name ?? string.Empty), "warn");
                return null;
            }
            McpProbeError.Value = string.Empty;
            return await ProbeMcpServerCoreAsync(CloneMcpServer(server), epoch, announce: true).ConfigureAwait(false);
        }
        finally
        {
            if (!_disposed && Volatile.Read(ref _mcpProbeEpoch) == epoch)
            {
                McpProbeBusy.Value = string.Empty;
                McpProbeBatchDone.Value = 0;
                McpProbeBatchTotal.Value = 0;
            }
            DisposeMcpProbeCts(null);
            Interlocked.Exchange(ref _mcpProbeGate, 0);
        }
    }

    async Task<McpProbeResult?> ProbeMcpServerCoreAsync(McpServer server, int epoch, bool announce)
    {
        McpProbeBusy.Value = server.Name;
        if (!server.Enabled)
        {
            var disabled = McpProtocol.DisabledResult(server.Name, server.Transport, DateTimeOffset.Now);
            if (_disposed || Volatile.Read(ref _mcpProbeEpoch) != epoch) return null;
            bool stored = false;
            if (McpServerStillCurrent(server))
            {
                SetMcpProbeResult(disabled);
                stored = true;
            }
            if (announce) ShowToast(McpProtocol.ToastText(disabled), "info");
            return stored || !announce ? disabled : null;
        }
        if (_host is not IMcpProbeHost host) return null;
        var cts = new CancellationTokenSource();
        _mcpProbeCts = cts;
        McpProbeResult? result;
        try
        {
            result = await host.ProbeMcpAsync(server, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            result = McpProtocol.CreateFailure(server.Name, server.Transport, McpProbeStatus.Error, "探测已取消", 0, DateTimeOffset.Now);
        }
        catch (Exception ex)
        {
            string message = "探测失败：" + (string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message);
            result = McpProtocol.CreateFailure(server.Name, server.Transport, McpProbeStatus.Error, message, 0, DateTimeOffset.Now);
        }
        finally
        {
            DisposeMcpProbeCts(cts);
        }
        if (_disposed || Volatile.Read(ref _mcpProbeEpoch) != epoch) return null;
        result ??= McpProtocol.CreateFailure(server.Name, server.Transport, McpProbeStatus.Error, "探测未返回结果", 0, DateTimeOffset.Now);
        if (!string.Equals(result.ServerName, server.Name, StringComparison.Ordinal))
            result = result with { ServerName = server.Name };
        if (!McpServerStillCurrent(server))
            return null; // 探测期间配置被修改 / 删除 / 禁用，丢弃过期结果
        SetMcpProbeResult(result);
        McpProbeError.Value = string.Empty;
        if (announce)
            ShowToast(McpProtocol.ToastText(result), result.Status == McpProbeStatus.Ok ? "ok" : "warn");
        return result;
    }

    /// <summary>
    /// 依次探测前 <see cref="MaxProbeBatch"/> 个已启用的 MCP 服务器（串行执行，避免同时拉起过多进程）。
    /// 返回实际完成探测的数量；忙 / 不支持 / 保存中会被拦截并返回 0。
    /// </summary>
    public async Task<int> ProbeAllMcpAsync()
    {
        if (_disposed) return 0;
        if (!CanProbeMcp)
        {
            ReportMcpProbeUnsupported();
            return 0;
        }
        if (ExtensionsBusy.Value)
        {
            ReportMcpProbeGuard(McpProbeWriteBusyMessage);
            return 0;
        }
        if (Interlocked.CompareExchange(ref _mcpProbeGate, 1, 0) != 0)
        {
            ReportMcpProbeGuard(McpProbeBusyMessage);
            return 0;
        }
        int epoch = _mcpProbeEpoch;
        try
        {
            var all = Extensions.Value?.McpServers ?? Array.Empty<McpServer>();
            var enabled = new List<McpServer>();
            for (int i = 0; i < all.Count; i++)
                if (all[i].Enabled) enabled.Add(all[i]);
            if (enabled.Count == 0)
            {
                ShowToast("没有可探测的已启用 MCP 服务器", "info");
                return 0;
            }
            var batch = new List<McpServer>();
            for (int i = 0; i < enabled.Count && i < MaxProbeBatch; i++) batch.Add(CloneMcpServer(enabled[i]));
            McpProbeError.Value = string.Empty;
            McpProbeBatchTotal.Value = batch.Count;
            McpProbeBatchDone.Value = 0;
            int ok = 0;
            int failed = 0;
            int probed = 0;
            foreach (var server in batch)
            {
                if (_disposed || Volatile.Read(ref _mcpProbeEpoch) != epoch) break;
                var result = await ProbeMcpServerCoreAsync(server, epoch, announce: false).ConfigureAwait(false);
                if (_disposed || Volatile.Read(ref _mcpProbeEpoch) != epoch) break;
                probed++;
                McpProbeBatchDone.Value = probed;
                if (result is { Status: McpProbeStatus.Ok }) ok++;
                else failed++;
            }
            if (!_disposed && Volatile.Read(ref _mcpProbeEpoch) == epoch && probed > 0)
            {
                string summary = "探测完成：" + ok + " 正常";
                if (failed > 0) summary += " · " + failed + " 失败";
                if (enabled.Count > batch.Count) summary += "（仅探测前 " + batch.Count + " 个）";
                ShowToast(summary, failed == 0 ? "ok" : "warn");
            }
            return probed;
        }
        finally
        {
            if (!_disposed && Volatile.Read(ref _mcpProbeEpoch) == epoch)
            {
                McpProbeBusy.Value = string.Empty;
                McpProbeBatchDone.Value = 0;
                McpProbeBatchTotal.Value = 0;
            }
            DisposeMcpProbeCts(null);
            Interlocked.Exchange(ref _mcpProbeGate, 0);
        }
    }
}
