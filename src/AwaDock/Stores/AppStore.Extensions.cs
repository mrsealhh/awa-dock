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
        if (RightOpen.Value && RightTool.Value == "extensions")
            _ = EnsureExtensionsLoadedAsync(force: true);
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
