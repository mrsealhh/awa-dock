using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>
/// 工具索引（Tool Hub）：从扩展快照、MCP 探测结果与内置能力构建可搜索索引，
/// 维护固定工具（受预算约束）并导出精简能力清单 / tool_search 定义。
/// 只读取其他 partial 的公开 State，不修改扩展配置。
/// </summary>
public sealed partial class AppStore
{
    public const string ToolHubPreferenceKey = "awadock.toolhub.v1";
    public const string ToolHubModeMarkdown = "md";
    public const string ToolHubModeJson = "json";

    public State<IReadOnlyList<ToolEntry>> ToolHubEntries { get; } = new(Array.Empty<ToolEntry>());
    public State<string> ToolHubQuery { get; } = new(string.Empty);
    public State<string> ToolHubKindFilter { get; } = new("all");
    public State<IReadOnlyList<string>> ToolHubPinned { get; } = new(Array.Empty<string>());
    public State<int> ToolHubBudget { get; } = new(ToolHub.DefaultMaxActive);
    public State<IReadOnlyList<ToolSearchResult>> ToolHubResults { get; } = new(Array.Empty<ToolSearchResult>());
    public State<string> ToolHubManifestMode { get; } = new(ToolHubModeMarkdown);
    public State<string> ToolHubManifest { get; } = new(string.Empty);
    public State<string> ToolHubMessage { get; } = new(string.Empty);
    public State<bool> ToolHubCopied { get; } = new(false);
    public State<bool> ToolHubLoaded { get; } = new(false);
    public State<string> ToolHubGatewaySnippet { get; } = new(string.Empty);
    public State<string> ToolHubGatewayCommand { get; } = new(string.Empty);
    public State<bool> ToolHubGatewayCopied { get; } = new(false);

    // ---------------------------------------------------------------- 工作区接入状态
    public State<bool> ToolHubApplySupported { get; } = new(false);
    public State<bool> ToolHubApplyBusy { get; } = new(false);
    public State<ToolHubApplyStatus> ToolHubApplyState { get; } = new(ToolHubApplyStatus.NotApplied);
    public State<string> ToolHubApplyMessage { get; } = new(string.Empty);
    public State<string> ToolHubApplyError { get; } = new(string.Empty);
    public State<IReadOnlyList<string>> ToolHubApplyFiles { get; } = new(Array.Empty<string>());
    public State<string> ToolHubApplyAppliedAt { get; } = new(string.Empty);

    readonly object _toolHubLock = new();
    PreferencesStore? _toolHubPrefsFor;
    bool _toolHubPrefsLoaded;
    string _toolHubApplySignature = string.Empty;
    int _toolHubApplySeq;

    // ---------------------------------------------------------------- load / refresh

    void EnsureToolHubPrefs()
    {
        lock (_toolHubLock)
        {
            if (_toolHubPrefsLoaded && ReferenceEquals(_toolHubPrefsFor, _prefs)) return;
            _toolHubPrefsLoaded = true;
            _toolHubPrefsFor = _prefs;
            ToolHubPreferences prefs = new();
            if (_prefs is not null)
            {
                try
                {
                    prefs = ToolHubPreferencesCodec.Parse(_prefs.GetString(ToolHubPreferenceKey, string.Empty));
                }
                catch
                {
                    prefs = new ToolHubPreferences();
                }
            }
            var normalized = prefs.Normalize();
            ToolHubBudget.Value = normalized.MaxActiveTools;
            ToolHubPinned.Value = normalized.Pinned.ToArray();
        }
    }

    void SaveToolHubPrefs()
    {
        if (_prefs is null) return;
        try
        {
            var dto = new ToolHubPreferences
            {
                Pinned = new List<string>(ToolHubPinned.Value),
                MaxActiveTools = ToolHubBudget.Value,
            };
            _prefs.SetString(ToolHubPreferenceKey, ToolHubPreferencesCodec.Serialize(dto));
            _prefs.Flush();
        }
        catch
        {
            // 偏好写入失败不影响当前界面状态
        }
    }

    ToolHubBudget CurrentToolHubBudget() =>
        new(ToolHubBudget.Value, ToolHub.DefaultMaxManifestChars, ToolHub.DefaultMaxDescriptionChars);

    /// <summary>同步确保工具索引已加载（偏好 + 当前数据重建），适合测试 / 已在内存中的数据。</summary>
    public void EnsureToolHubLoaded()
    {
        if (_disposed) return;
        EnsureToolHubPrefs();
        RefreshToolHubIndex();
    }

    /// <summary>
    /// 打开工具索引面板时调用：确保扩展快照已从宿主读取，再按当前探测结果与扩展数据重建索引。
    /// 不会主动发起 MCP 探测，也不会清除已有探测结果。
    /// </summary>
    public async Task EnsureToolHubLoadedAsync(bool force = false)
    {
        if (_disposed) return;
        EnsureToolHubPrefs();
        if (Extensions.Value is null && _host is IExtensionsHost && !ExtensionsUnsupported.Value)
        {
            try
            {
                await EnsureExtensionsLoadedAsync(force).ConfigureAwait(true);
            }
            catch
            {
                // 扩展读取失败时仍用内置能力与已有探测结果构建索引
            }
        }
        if (_disposed) return;
        RefreshToolHubIndex();
    }

    /// <summary>按当前 Extensions / McpProbeResults 重建索引、结果列表与清单预览（保留固定与预算）。</summary>
    public void RefreshToolHubIndex()
    {
        if (_disposed) return;
        EnsureToolHubPrefs();
        var entries = ToolHub.BuildIndex(
            Extensions.Value,
            McpProbeResults.Value,
            includeBuiltIns: true,
            maxEntries: ToolHub.MaxIndexEntries,
            maxDescriptionChars: ToolHub.DefaultMaxDescriptionChars);
        ToolHubEntries.Value = entries;
        ToolHubLoaded.Value = true;
        ToolHubCopied.Value = false;
        RecomputeToolHubResults();
        RebuildToolHubManifest();
        RefreshToolHubGatewaySnippet();
    }

    void RefreshToolHubGatewaySnippet()
    {
        string binary = Environment.ProcessPath ?? "AwaDock.exe";
        string workspace = Workspace.Value ?? string.Empty;
        var cmd = ToolGateway.BuildGatewayCommand(binary, workspace);
        ToolHubGatewayCommand.Value = string.Join(" ", cmd);
        ToolHubGatewaySnippet.Value = ToolGateway.BuildGatewaySnippet(binary, workspace);
        ToolHubGatewayCopied.Value = false;
    }

    public void MarkToolHubGatewayCopied(bool ok)
    {
        if (_disposed) return;
        ToolHubGatewayCopied.Value = ok;
        if (ok)
        {
            ToolHubMessage.Value = "已复制工具网关（MCP）配置说明到剪贴板";
            ShowToast(ToolHubMessage.Value, "ok");
        }
        else
        {
            ToolHubMessage.Value = "当前环境不支持剪贴板，请手动复制网关配置";
        }
    }

    /// <summary>面板「刷新」按钮：若扩展尚未读取则先读取，否则只重建索引（不清空探测结果）。</summary>
    public void RefreshToolHub()
    {
        if (_disposed) return;
        if (Extensions.Value is null && _host is IExtensionsHost && !ExtensionsUnsupported.Value)
        {
            _ = EnsureToolHubLoadedAsync();
            return;
        }
        RefreshToolHubIndex();
        ToolHubMessage.Value = "已刷新工具索引（共 " + ToolHubEntries.Value.Count + " 个工具）";
    }

    void RecomputeToolHubResults()
    {
        var kind = ToolHub.KindForFilter(ToolHubKindFilter.Value);
        ToolHubResults.Value = ToolHub.Search(
            ToolHubEntries.Value,
            ToolHubQuery.Value,
            kind,
            ToolHubPinned.Value,
            ToolHub.DefaultSearchLimit);
    }

    void RebuildToolHubManifest()
    {
        var budget = CurrentToolHubBudget();
        bool json = string.Equals(ToolHubManifestMode.Value, ToolHubModeJson, StringComparison.Ordinal);
        ToolHubManifest.Value = json
            ? ToolHub.BuildManifestJson(ToolHubEntries.Value, ToolHubPinned.Value, budget)
            : ToolHub.BuildManifestMarkdown(ToolHubEntries.Value, ToolHubPinned.Value, budget);
        MarkToolHubApplyOutdatedIfChanged();
    }

    // ---------------------------------------------------------------- workspace apply

    ToolHubApplyPlan BuildCurrentToolHubApplyPlan()
    {
        var budget = CurrentToolHubBudget();
        string stamp = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        string manifest = ToolHubApply.BuildWorkspaceManifestJson(ToolHubEntries.Value, ToolHubPinned.Value, budget, stamp);
        string skill = ToolHubApply.BuildToolSearchSkillMarkdown(ToolHubEntries.Value, ToolHubPinned.Value, budget, stamp);
        string spec = ToolHubApply.BuildToolSearchSpecJson(budget);
        return ToolHubApply.BuildApplyPlan(manifest, skill, spec);
    }

    void MarkToolHubApplyOutdatedIfChanged()
    {
        if (_disposed) return;
        var status = ToolHubApplyState.Value;
        if (status != ToolHubApplyStatus.Applied && status != ToolHubApplyStatus.Outdated) return;
        var plan = BuildCurrentToolHubApplyPlan();
        string signature = plan.Ok ? ToolHubApply.ComputePlanSignature(plan) : string.Empty;
        bool matchesApplied = plan.Ok && signature.Length > 0 &&
                              string.Equals(signature, _toolHubApplySignature, StringComparison.Ordinal);
        if (matchesApplied)
        {
            if (status == ToolHubApplyStatus.Outdated)
            {
                ToolHubApplyState.Value = ToolHubApplyStatus.Applied;
                if (ToolHubApplyMessage.Value.Contains("更新", StringComparison.Ordinal))
                    ToolHubApplyMessage.Value = "工作区接入已是最新";
            }
        }
        else
        {
            if (status == ToolHubApplyStatus.Applied)
            {
                ToolHubApplyState.Value = ToolHubApplyStatus.Outdated;
                ToolHubApplyMessage.Value = "固定工具、预算或索引已变化，请更新工作区接入";
            }
        }
    }

    void SetToolHubApplyFiles(IReadOnlyList<ToolHubAppliedFile>? files)
    {
        var paths = new List<string>();
        if (files is not null)
        {
            for (int i = 0; i < files.Count; i++)
            {
                var f = files[i];
                if (f is not null && f.Exists && !string.IsNullOrEmpty(f.RelativePath)) paths.Add(f.RelativePath);
            }
        }
        ToolHubApplyFiles.Value = paths;
    }

    void ApplyToolHubState(ToolHubApplyResult state, string signature, bool fromStatus)
    {
        ToolHubApplySupported.Value = true;
        SetToolHubApplyFiles(state.Files);
        if (state.Ok)
        {
            ToolHubApplyState.Value = state.Status;
            ToolHubApplyError.Value = string.Empty;
            if (!string.IsNullOrEmpty(state.AppliedAt)) ToolHubApplyAppliedAt.Value = state.AppliedAt;
            else if (state.Status == ToolHubApplyStatus.NotApplied) ToolHubApplyAppliedAt.Value = string.Empty;
            if (state.Status == ToolHubApplyStatus.Applied && signature.Length > 0)
                _toolHubApplySignature = signature;
            else if (state.Status == ToolHubApplyStatus.NotApplied)
                _toolHubApplySignature = string.Empty;
            if (state.Message.Length > 0) ToolHubApplyMessage.Value = state.Message;
            else if (!fromStatus && state.Status == ToolHubApplyStatus.Applied)
                ToolHubApplyMessage.Value = "已写入工作区接入（" + ToolHubApplyFiles.Value.Count + " 个文件）";
        }
        else
        {
            ToolHubApplyState.Value = ToolHubApplyStatus.Error;
            ToolHubApplyMessage.Value = string.Empty;
            ToolHubApplyError.Value = string.IsNullOrWhiteSpace(state.Error) ? "工作区接入操作失败" : state.Error;
            if (!string.IsNullOrEmpty(state.AppliedAt)) ToolHubApplyAppliedAt.Value = state.AppliedAt;
        }
    }

    /// <summary>重置工作区接入的界面状态（工作区切换或面板重新挂载前可调用）；进行中的请求结果会被丢弃。</summary>
    public void ResetToolHubApplyState()
    {
        if (_disposed) return;
        Interlocked.Increment(ref _toolHubApplySeq);
        _toolHubApplySignature = string.Empty;
        ToolHubApplyBusy.Value = false;
        ToolHubApplySupported.Value = false;
        ToolHubApplyState.Value = ToolHubApplyStatus.NotApplied;
        ToolHubApplyMessage.Value = string.Empty;
        ToolHubApplyError.Value = string.Empty;
        ToolHubApplyFiles.Value = Array.Empty<string>();
        ToolHubApplyAppliedAt.Value = string.Empty;
    }

    /// <summary>读取宿主中的工作区接入状态（比较当前计划与磁盘文件哈希），不改变固定项或预算。</summary>
    public async Task EnsureToolHubApplyStatusAsync(bool force = false)
    {
        if (_disposed) return;
        if (ToolHubApplyBusy.Value) return;
        if (_host is not IToolHubHost host)
        {
            ToolHubApplySupported.Value = false;
            ToolHubApplyState.Value = ToolHubApplyStatus.Unsupported;
            ToolHubApplyError.Value = string.Empty;
            ToolHubApplyMessage.Value = "当前宿主不支持工作区接入，请使用桌面端";
            ToolHubApplyFiles.Value = Array.Empty<string>();
            ToolHubApplyAppliedAt.Value = string.Empty;
            _toolHubApplySignature = string.Empty;
            return;
        }
        if (!ToolHubLoaded.Value)
        {
            try
            {
                await EnsureToolHubLoadedAsync(force).ConfigureAwait(true);
            }
            catch
            {
                // 加载失败时仍用当前内存数据构建计划
            }
        }
        if (_disposed || ToolHubApplyBusy.Value) return;
        ToolHubApplySupported.Value = true;
        int seq = Interlocked.Increment(ref _toolHubApplySeq);
        string workspace = Workspace.Value;
        var plan = BuildCurrentToolHubApplyPlan();
        string signature = plan.Ok ? ToolHubApply.ComputePlanSignature(plan) : string.Empty;
        ToolHubApplyResult state;
        try
        {
            state = await host.GetToolHubStatusAsync(workspace, plan.Ok ? plan : null, CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            state = new ToolHubApplyResult(false, ToolHubApplyStatus.Error, string.Empty, Array.Empty<ToolHubAppliedFile>(),
                "读取工作区接入状态失败：" + ex.Message, string.Empty);
        }
        if (_disposed || seq != Volatile.Read(ref _toolHubApplySeq) || ToolHubApplyBusy.Value) return;
        ApplyToolHubState(state, signature, fromStatus: true);
    }

    /// <summary>把当前固定工具 / 预算生成的清单、技能与工具定义写入当前工作区（要求至少固定一个工具）。</summary>
    public async Task ApplyToolHubToWorkspaceAsync()
    {
        if (_disposed || ToolHubApplyBusy.Value) return;
        if (_host is not IToolHubHost host)
        {
            ToolHubApplySupported.Value = false;
            ToolHubApplyState.Value = ToolHubApplyStatus.Unsupported;
            const string unsupported = "当前宿主不支持工作区接入，请使用桌面端";
            ToolHubApplyError.Value = unsupported;
            ToolHubApplyMessage.Value = unsupported;
            ShowToast(unsupported, "warn");
            return;
        }
        EnsureToolHubPrefs();
        if (ToolHubPinned.Value.Count == 0)
        {
            const string needPin = "请先固定至少一个工具，再写入工作区";
            ToolHubApplyError.Value = needPin;
            ToolHubApplyMessage.Value = string.Empty;
            ShowToast(needPin, "warn");
            return;
        }
        var plan = BuildCurrentToolHubApplyPlan();
        if (!plan.Ok)
        {
            ToolHubApplyError.Value = plan.Error;
            ToolHubApplyMessage.Value = string.Empty;
            ShowToast(plan.Error, "warn");
            return;
        }
        string signature = ToolHubApply.ComputePlanSignature(plan);
        int seq = Interlocked.Increment(ref _toolHubApplySeq);
        ToolHubApplyBusy.Value = true;
        ToolHubApplyError.Value = string.Empty;
        ToolHubApplyResult state;
        try
        {
            state = await host.ApplyToolHubAsync(Workspace.Value, plan, CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            state = new ToolHubApplyResult(false, ToolHubApplyStatus.Error, string.Empty, Array.Empty<ToolHubAppliedFile>(),
                "写入工作区接入失败：" + ex.Message, string.Empty);
        }
        ToolHubApplyBusy.Value = false;
        if (_disposed || seq != Volatile.Read(ref _toolHubApplySeq)) return;
        ApplyToolHubState(state, signature, fromStatus: false);
        if (state.Ok)
        {
            if (ToolHubApplyState.Value == ToolHubApplyStatus.Applied) _toolHubApplySignature = signature;
            ShowToast("已写入工具索引工作区接入", "ok");
        }
        else
        {
            ShowToast(ToolHubApplyError.Value, "warn");
        }
    }

    /// <summary>移除由本功能写入当前工作区的接入文件（不动其他文件），并刷新状态。</summary>
    public async Task RemoveToolHubFromWorkspaceAsync()
    {
        if (_disposed || ToolHubApplyBusy.Value) return;
        if (_host is not IToolHubHost host)
        {
            ToolHubApplySupported.Value = false;
            ToolHubApplyState.Value = ToolHubApplyStatus.Unsupported;
            const string unsupported = "当前宿主不支持工作区接入，请使用桌面端";
            ToolHubApplyError.Value = unsupported;
            ToolHubApplyMessage.Value = unsupported;
            ShowToast(unsupported, "warn");
            return;
        }
        int seq = Interlocked.Increment(ref _toolHubApplySeq);
        ToolHubApplyBusy.Value = true;
        ToolHubApplyError.Value = string.Empty;
        ToolHubApplyResult state;
        try
        {
            state = await host.RemoveToolHubAsync(Workspace.Value, CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            state = new ToolHubApplyResult(false, ToolHubApplyStatus.Error, string.Empty, Array.Empty<ToolHubAppliedFile>(),
                "移除工作区接入失败：" + ex.Message, string.Empty);
        }
        ToolHubApplyBusy.Value = false;
        if (_disposed || seq != Volatile.Read(ref _toolHubApplySeq)) return;
        ApplyToolHubState(state, string.Empty, fromStatus: false);
        if (state.Ok)
        {
            _toolHubApplySignature = string.Empty;
            ToolHubApplyMessage.Value = state.Message.Length > 0 ? state.Message : "已移除工作区接入";
            ShowToast("已移除工具索引工作区接入", "ok");
        }
        else
        {
            ShowToast(ToolHubApplyError.Value, "warn");
        }
    }

    // ---------------------------------------------------------------- query / filter / mode

    public void SetToolHubQuery(string? value)
    {
        if (_disposed) return;
        EnsureToolHubPrefs();
        string query = value ?? string.Empty;
        if (query.Length > ToolHub.MaxQueryChars) query = query[..ToolHub.MaxQueryChars];
        ToolHubQuery.Value = query;
        RecomputeToolHubResults();
    }

    public void SetToolHubKindFilter(string? kind)
    {
        if (_disposed) return;
        EnsureToolHubPrefs();
        ToolHubKindFilter.Value = ToolHub.NormalizeKindFilter(kind);
        RecomputeToolHubResults();
    }

    public void SetToolHubManifestMode(string? mode)
    {
        if (_disposed) return;
        EnsureToolHubPrefs();
        string normalized = string.Equals((mode ?? string.Empty).Trim(), ToolHubModeJson, StringComparison.OrdinalIgnoreCase)
            ? ToolHubModeJson
            : ToolHubModeMarkdown;
        ToolHubManifestMode.Value = normalized;
        ToolHubCopied.Value = false;
        if (ToolHubLoaded.Value) RebuildToolHubManifest();
    }

    public void ToggleToolHubManifestMode() =>
        SetToolHubManifestMode(ToolHubManifestMode.Value == ToolHubModeJson ? ToolHubModeMarkdown : ToolHubModeJson);

    // ---------------------------------------------------------------- pins / budget

    string ToolHubEntryLabel(string? entryId)
    {
        string id = (entryId ?? string.Empty).Trim();
        var entries = ToolHubEntries.Value;
        for (int i = 0; i < entries.Count; i++)
        {
            if (!string.Equals(entries[i].Id, id, StringComparison.Ordinal)) continue;
            return entries[i].Title.Length > 0 ? entries[i].Title : entries[i].Name;
        }
        return id;
    }

    /// <summary>固定 / 取消固定一个工具；超出预算时拒绝并提示。</summary>
    public void ToggleToolHubPin(string? entryId)
    {
        if (_disposed) return;
        EnsureToolHubPrefs();
        var result = ToolHub.TogglePin(ToolHubPinned.Value, entryId, ToolHubBudget.Value);
        if (!result.Ok)
        {
            ToolHubMessage.Value = result.Message;
            ShowToast(result.Message, "warn");
            return;
        }
        ToolHubPinned.Value = result.Pinned;
        string label = ToolHubEntryLabel(entryId);
        string message = result.IsPinned
            ? "已固定：" + label + "（" + result.Pinned.Count + "/" + ToolHubBudget.Value + "）"
            : "已取消固定：" + label;
        ToolHubMessage.Value = message;
        ToolHubCopied.Value = false;
        SaveToolHubPrefs();
        RecomputeToolHubResults();
        RebuildToolHubManifest();
        ShowToast(message, "ok");
    }

    public void ClearToolHubPins()
    {
        if (_disposed) return;
        EnsureToolHubPrefs();
        if (ToolHubPinned.Value.Count == 0)
        {
            ToolHubMessage.Value = "当前没有固定工具";
            return;
        }
        ToolHubPinned.Value = Array.Empty<string>();
        ToolHubMessage.Value = "已清空全部固定工具";
        ToolHubCopied.Value = false;
        SaveToolHubPrefs();
        RecomputeToolHubResults();
        RebuildToolHubManifest();
        ShowToast("已清空全部固定工具", "ok");
    }

    /// <summary>将固定预算调整到指定值（限制在 1–50，且不能低于当前固定数量）。</summary>
    public void SetToolHubBudget(int value)
    {
        if (_disposed) return;
        EnsureToolHubPrefs();
        var result = ToolHub.RequestBudget(ToolHubBudget.Value, ToolHubPinned.Value, value);
        if (!result.Ok)
        {
            ToolHubMessage.Value = result.Message;
            ShowToast(result.Message, "warn");
            return;
        }
        bool changed = ToolHubBudget.Value != result.MaxActive;
        if (changed)
        {
            ToolHubBudget.Value = result.MaxActive;
            SaveToolHubPrefs();
        }
        ToolHubCopied.Value = false;
        ToolHubMessage.Value = result.Message.Length > 0
            ? result.Message
            : "工具预算保持 " + result.MaxActive + " 个";
        RebuildToolHubManifest();
    }

    public void ChangeToolHubBudget(int delta) => SetToolHubBudget(ToolHubBudget.Value + delta);

    // ---------------------------------------------------------------- clipboard feedback

    public void MarkToolHubCopied(bool ok)
    {
        if (_disposed) return;
        ToolHubCopied.Value = ok;
        if (ok)
        {
            ToolHubMessage.Value = "已复制能力清单到剪贴板";
            ShowToast("已复制能力清单到剪贴板", "ok");
        }
        else
        {
            ToolHubMessage.Value = "当前环境不支持剪贴板，请手动选择并复制清单文本";
        }
    }

    public bool IsToolHubPinned(string? entryId) => ToolHub.IsPinned(ToolHubPinned.Value, entryId);
}
