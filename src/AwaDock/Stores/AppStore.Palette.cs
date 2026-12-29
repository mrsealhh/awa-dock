using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>
/// v2.5 命令面板最近使用：记录成功执行过的命令 Id（去重、最近优先、最多保留 6 条），
/// 持久化到 awadock.palette.recent.v1（AOT 安全的换行分隔纯文本，不保存任何敏感内容）。
/// </summary>
public sealed partial class AppStore
{
    public const string RecentPalettePreferenceKey = "awadock.palette.recent.v1";
    public const int MaxRecentPaletteCommands = 6;

    /// <summary>最近使用命令 Id 的响应式快照（最近优先）。</summary>
    public State<IReadOnlyList<string>> RecentPaletteCommandIds { get; } = new(Array.Empty<string>());

    readonly List<string> _recentPaletteCommandIds = new();

    static bool TryGetPaletteCommand(string? id, out PaletteCommand command)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            foreach (var cmd in AllPaletteCommands)
            {
                if (string.Equals(cmd.Id, id, StringComparison.Ordinal))
                {
                    command = cmd;
                    return true;
                }
            }
        }
        command = null!;
        return false;
    }

    /// <summary>读取最近使用偏好：忽略损坏数据与当前命令表里已不存在的 Id，去重并限制上限。</summary>
    void InitializePalettePreferences(PreferencesStore? prefs)
    {
        _recentPaletteCommandIds.Clear();
        if (prefs is not null)
        {
            string raw = string.Empty;
            try
            {
                raw = prefs.GetString(RecentPalettePreferenceKey, string.Empty) ?? string.Empty;
            }
            catch
            {
                raw = string.Empty;
            }
            string trimmed = raw.Trim();
            if (trimmed.StartsWith("[", StringComparison.Ordinal))
            {
                // 兼容 JSON 字符串数组（旧 / 外部写入），解析失败时按空处理。
                try
                {
                    using var doc = JsonDocument.Parse(trimmed);
                    if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in doc.RootElement.EnumerateArray())
                        {
                            if (el.ValueKind == JsonValueKind.String)
                                AppendRecentPaletteId(el.GetString());
                        }
                    }
                }
                catch
                {
                    // 忽略损坏的 JSON，保持空最近列表
                }
            }
            else
            {
                foreach (string part in trimmed.Split(['\n', '\r', ',', ';'], StringSplitOptions.RemoveEmptyEntries))
                    AppendRecentPaletteId(part);
            }
        }
        RecentPaletteCommandIds.Value = _recentPaletteCommandIds.ToArray();
    }

    void AppendRecentPaletteId(string? value)
    {
        if (_recentPaletteCommandIds.Count >= MaxRecentPaletteCommands) return;
        string id = (value ?? string.Empty).Trim();
        if (!TryGetPaletteCommand(id, out _)) return;
        if (_recentPaletteCommandIds.Contains(id, StringComparer.Ordinal)) return;
        _recentPaletteCommandIds.Add(id);
    }

    void PersistRecentPaletteCommands()
    {
        RecentPaletteCommandIds.Value = _recentPaletteCommandIds.ToArray();
        if (_prefs is null) return;
        try
        {
            _prefs.SetString(RecentPalettePreferenceKey, string.Join("\n", _recentPaletteCommandIds));
            _prefs.Flush();
        }
        catch
        {
            // 偏好写入失败不影响当前会话与命令面板使用
        }
    }

    /// <summary>记录一条成功执行过的命令：空 Id、未知命令、当前禁用命令均忽略。</summary>
    public void RecordRecentPaletteCommand(string? id)
    {
        string trimmed = (id ?? string.Empty).Trim();
        if (trimmed.Length == 0) return;
        if (!TryGetPaletteCommand(trimmed, out _)) return;
        if (!IsPaletteCommandEnabled(trimmed)) return;
        _recentPaletteCommandIds.RemoveAll(x => string.Equals(x, trimmed, StringComparison.Ordinal));
        _recentPaletteCommandIds.Insert(0, trimmed);
        if (_recentPaletteCommandIds.Count > MaxRecentPaletteCommands)
            _recentPaletteCommandIds.RemoveRange(MaxRecentPaletteCommands, _recentPaletteCommandIds.Count - MaxRecentPaletteCommands);
        PersistRecentPaletteCommands();
    }

    /// <summary>清空最近使用记录（同时清空偏好值）。</summary>
    public void ClearRecentPaletteCommands()
    {
        if (_recentPaletteCommandIds.Count == 0 && RecentPaletteCommandIds.Value.Count == 0)
        {
            PersistRecentPaletteCommands();
            return;
        }
        _recentPaletteCommandIds.Clear();
        PersistRecentPaletteCommands();
    }

    /// <summary>最近使用的命令（最近优先，仅保留当前命令表里仍存在的 Id）。</summary>
    public IReadOnlyList<PaletteCommand> RecentPaletteCommands()
    {
        var list = new List<PaletteCommand>(_recentPaletteCommandIds.Count);
        foreach (string id in _recentPaletteCommandIds)
        {
            if (TryGetPaletteCommand(id, out var cmd)) list.Add(cmd);
        }
        return list;
    }

    public bool IsRecentPaletteCommand(string? id) =>
        !string.IsNullOrEmpty(id) && _recentPaletteCommandIds.Contains(id, StringComparer.Ordinal);

    /// <summary>
    /// Commands 模式实际展示与键盘导航共用的可见列表：
    /// 空查询：最近使用（最近优先）在前，随后是全部命令的剩余项；
    /// 非空查询：在完整命令中匹配，最近匹配项优先排序；每个 Id 只出现一次。
    /// </summary>
    public IReadOnlyList<PaletteCommand> VisiblePaletteCommands()
    {
        string query = (PaletteQuery.Value ?? string.Empty).Trim();
        var recent = RecentPaletteCommands();
        if (query.Length == 0)
        {
            var all = new List<PaletteCommand>(AllPaletteCommands.Length);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var cmd in recent)
            {
                if (seen.Add(cmd.Id)) all.Add(cmd);
            }
            foreach (var cmd in AllPaletteCommands)
            {
                if (seen.Add(cmd.Id)) all.Add(cmd);
            }
            return all;
        }

        return FilteredPaletteCommands();
    }

    public int VisiblePaletteCommandIndex(string? id)
    {
        if (string.IsNullOrEmpty(id)) return -1;
        var list = VisiblePaletteCommands();
        for (int i = 0; i < list.Count; i++)
            if (string.Equals(list[i].Id, id, StringComparison.Ordinal)) return i;
        return -1;
    }
}
