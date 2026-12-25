using System;
using System.Collections.Generic;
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

    readonly object _toolHubLock = new();
    PreferencesStore? _toolHubPrefsFor;
    bool _toolHubPrefsLoaded;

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
