using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;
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
            EnsureSelectedSkillExists(snapshot);
        }
        catch (Exception ex)
        {
            if (_disposed || seq != _extensionsSeq) return;
            _extensionsLoaded = false;
            string message = string.IsNullOrWhiteSpace(ex.Message) ? "读取扩展配置失败" : ex.Message;
            ExtensionsError.Value = message;
            Extensions.Value = ExtensionsSnapshot.Empty(ExtensionsCatalog.ConfigPathFor(ws), message);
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
        if (normalized is not ("mcp" or "skills" or "plugins")) return;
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
        if (RightOpen.Value && RightTool.Value == "extensions")
            _ = EnsureExtensionsLoadedAsync(force: true);
    }
}
