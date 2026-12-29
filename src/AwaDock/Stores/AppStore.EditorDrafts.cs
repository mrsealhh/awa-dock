using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwAUI.Platform;
using AwAUI.UI;
using CoreWorkspace = AwaDock.Core.WorkspaceFiles;

namespace AwaDock.Stores;

/// <summary>编辑器未保存草稿持久化：按工作区 + 相对路径保存，重启后恢复为脏标签。</summary>
public sealed partial class AppStore
{
    public const string EditorDraftsPreferenceKey = "awadock.editor.drafts.v1";

    const int EditorDraftDebounceMs = 400;
    const int MaxPersistedEditorDrafts = 12;
    const int MaxPersistedEditorDraftBytes = 512 * 1024;
    const int MaxPersistedEditorDraftsTotalBytes = 1024 * 1024;

    readonly object _editorDraftLock = new();
    List<PersistedEditorDraftDto> _editorDraftEntries = new();
    Timer? _editorDraftTimer;
    int _editorDraftRestoreSeq;
    long _editorDraftStamp;
    string _editorTabsWorkspace = string.Empty;

    /// <summary>立即把当前标签中的脏草稿同步到偏好存储（退出 / 测试用）。</summary>
    public void FlushEditorDrafts()
    {
        if (_disposed) return;
        SyncEditorDrafts(immediate: true);
    }

    void InitializeEditorDrafts(PreferencesStore? prefs)
    {
        _editorTabsWorkspace = Workspace.Value ?? string.Empty;
        lock (_editorDraftLock)
        {
            DisposeEditorDraftTimerLocked();
            _editorDraftEntries = LoadEditorDraftsLocked(prefs);
            long maxStamp = 0;
            foreach (var entry in _editorDraftEntries)
                if (entry.UpdatedAt > maxStamp) maxStamp = entry.UpdatedAt;
            if (maxStamp > _editorDraftStamp) _editorDraftStamp = maxStamp;
        }
        if (!string.IsNullOrWhiteSpace(_editorTabsWorkspace))
            _ = RestoreEditorDraftsForWorkspaceAsync(_editorTabsWorkspace);
    }

    void InvalidateEditorDraftRestore()
    {
        Interlocked.Increment(ref _editorDraftRestoreSeq);
    }

    List<PersistedEditorDraftDto> LoadEditorDraftsLocked(PreferencesStore? prefs)
    {
        var result = new List<PersistedEditorDraftDto>();
        if (prefs is null) return result;
        string raw;
        try
        {
            raw = prefs.GetString(EditorDraftsPreferenceKey, string.Empty) ?? string.Empty;
        }
        catch
        {
            return result;
        }
        if (string.IsNullOrWhiteSpace(raw)) return result;
        PersistedEditorDraftsDoc? doc;
        try
        {
            doc = JsonSerializer.Deserialize(raw, EditorDraftsJsonContext.Default.PersistedEditorDraftsDoc);
        }
        catch
        {
            return result;
        }
        if (doc?.Drafts is null) return result;

        var byKey = new Dictionary<string, PersistedEditorDraftDto>(StringComparer.Ordinal);
        foreach (var dto in doc.Drafts)
        {
            if (dto is null) continue;
            string wsKey = NormalizeEditorDraftWorkspace(dto.Workspace);
            string path = CoreWorkspace.ToDisplayPath(dto.RelativePath);
            if (wsKey.Length == 0 || path.Length == 0) continue;
            string draft = dto.Draft ?? string.Empty;
            if (Encoding.UTF8.GetByteCount(draft) > MaxPersistedEditorDraftBytes) continue;
            var normalized = new PersistedEditorDraftDto
            {
                Workspace = (dto.Workspace ?? string.Empty).Trim(),
                RelativePath = path,
                Draft = draft,
                BaselineVersion = dto.BaselineVersion ?? string.Empty,
                UpdatedAt = dto.UpdatedAt,
            };
            string key = wsKey + "\n" + path.ToUpperInvariant();
            if (!byKey.TryGetValue(key, out var existing) || normalized.UpdatedAt >= existing.UpdatedAt)
                byKey[key] = normalized;
        }
        result.AddRange(byKey.Values);
        PruneEditorDraftsLocked(result);
        return result;
    }

    static string NormalizeEditorDraftWorkspace(string? workspace)
    {
        string ws = (workspace ?? string.Empty).Trim();
        if (ws.Length == 0) return string.Empty;
        ws = ws.Replace('\\', '/');
        while (ws.Length > 1 && ws.EndsWith('/') && !(ws.Length == 3 && ws[1] == ':'))
            ws = ws[..^1];
        return ws;
    }

    static bool EditorDraftWorkspaceMatches(string? left, string? right)
    {
        string a = NormalizeEditorDraftWorkspace(left);
        string b = NormalizeEditorDraftWorkspace(right);
        return a.Length > 0 && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    static bool EditorDraftPathMatches(string? left, string? right) =>
        string.Equals(CoreWorkspace.ToDisplayPath(left), CoreWorkspace.ToDisplayPath(right), StringComparison.OrdinalIgnoreCase);

    static void PruneEditorDraftsLocked(List<PersistedEditorDraftDto> entries)
    {
        if (entries.Count == 0) return;
        var ordered = new List<PersistedEditorDraftDto>(entries);
        ordered.Sort((a, b) => b.UpdatedAt.CompareTo(a.UpdatedAt));
        var kept = new List<PersistedEditorDraftDto>(Math.Min(ordered.Count, MaxPersistedEditorDrafts));
        int totalBytes = 0;
        foreach (var entry in ordered)
        {
            if (kept.Count >= MaxPersistedEditorDrafts) break;
            string draft = entry.Draft ?? string.Empty;
            int bytes = Encoding.UTF8.GetByteCount(draft);
            if (bytes > MaxPersistedEditorDraftBytes) continue;
            if (totalBytes + bytes > MaxPersistedEditorDraftsTotalBytes) continue;
            totalBytes += bytes;
            kept.Add(entry);
        }
        kept.Sort((a, b) => a.UpdatedAt.CompareTo(b.UpdatedAt));
        entries.Clear();
        entries.AddRange(kept);
    }

    void PruneEditorDraftsLocked()
    {
        PruneEditorDraftsLocked(_editorDraftEntries);
    }

    long NextEditorDraftStamp()
    {
        lock (_editorDraftLock)
        {
            long now = DateTime.UtcNow.Ticks;
            if (now <= _editorDraftStamp) now = _editorDraftStamp + 1;
            _editorDraftStamp = now;
            return now;
        }
    }

    void ScheduleEditorDraftSaveLocked()
    {
        if (_prefs is null || _disposed) return;
        _editorDraftTimer ??= new Timer(OnEditorDraftTimer, null, Timeout.Infinite, Timeout.Infinite);
        _editorDraftTimer.Change(EditorDraftDebounceMs, Timeout.Infinite);
    }

    void OnEditorDraftTimer(object? state)
    {
        lock (_editorDraftLock)
        {
            if (_disposed) return;
            SaveEditorDraftsLocked();
        }
    }

    void DisposeEditorDraftTimerLocked()
    {
        if (_editorDraftTimer is not null)
        {
            try { _editorDraftTimer.Dispose(); } catch { }
            _editorDraftTimer = null;
        }
    }

    void FlushEditorDraftsLocked()
    {
        DisposeEditorDraftTimerLocked();
        SaveEditorDraftsLocked();
    }

    void SaveEditorDraftsLocked()
    {
        if (_prefs is null) return;
        try
        {
            var persisted = new List<PersistedEditorDraftDto>(_editorDraftEntries);
            PruneEditorDraftsLocked(persisted);
            var doc = new PersistedEditorDraftsDoc
            {
                Version = 1,
                Drafts = new List<PersistedEditorDraftDto>(persisted.Count),
            };
            foreach (var entry in persisted)
            {
                doc.Drafts.Add(new PersistedEditorDraftDto
                {
                    Workspace = entry.Workspace,
                    RelativePath = entry.RelativePath,
                    Draft = entry.Draft,
                    BaselineVersion = entry.BaselineVersion,
                    UpdatedAt = entry.UpdatedAt,
                });
            }
            string json = JsonSerializer.Serialize(doc, EditorDraftsJsonContext.Default.PersistedEditorDraftsDoc);
            _prefs.SetString(EditorDraftsPreferenceKey, json);
            _prefs.Flush();
        }
        catch
        {
            // 偏好写入失败不影响当前编辑状态
        }
    }

    /// <summary>把当前工作区打开标签中的脏草稿同步到持久化列表；其他工作区的草稿保持不变。</summary>
    void SyncEditorDrafts(bool immediate)
    {
        if (_disposed) return;
        string ws = string.IsNullOrEmpty(_editorTabsWorkspace) ? (Workspace.Value ?? string.Empty) : _editorTabsWorkspace;
        if (string.IsNullOrWhiteSpace(ws)) return;
        var dirty = new List<PersistedEditorDraftDto>();
        var tabs = OpenFileTabs.Value;
        for (int i = 0; i < tabs.Count; i++)
        {
            var tab = tabs[i];
            if (!tab.IsDirty || !tab.IsEditing) continue;
            string path = CoreWorkspace.ToDisplayPath(tab.RelativePath);
            if (path.Length == 0) continue;
            string draft = tab.Draft ?? string.Empty;
            if (Encoding.UTF8.GetByteCount(draft) > MaxPersistedEditorDraftBytes) continue;
            string baseline = tab.ContentVersion ?? string.Empty;
            if (baseline.Length == 0 && tab.Content is not null)
                baseline = CoreWorkspace.ComputeContentVersion(tab.SavedText);
            long updated = 0;
            lock (_editorDraftLock)
            {
                foreach (var existing in _editorDraftEntries)
                {
                    if (!EditorDraftWorkspaceMatches(existing.Workspace, ws)) continue;
                    if (!EditorDraftPathMatches(existing.RelativePath, path)) continue;
                    if (string.Equals(existing.Draft ?? string.Empty, draft, StringComparison.Ordinal)
                        && string.Equals(existing.BaselineVersion ?? string.Empty, baseline, StringComparison.Ordinal))
                    {
                        updated = existing.UpdatedAt;
                    }
                    break;
                }
            }
            if (updated == 0) updated = NextEditorDraftStamp();
            dirty.Add(new PersistedEditorDraftDto
            {
                Workspace = ws.Trim(),
                RelativePath = path,
                Draft = draft,
                BaselineVersion = baseline,
                UpdatedAt = updated,
            });
        }
        lock (_editorDraftLock)
        {
            _editorDraftEntries.RemoveAll(e => EditorDraftWorkspaceMatches(e.Workspace, ws));
            _editorDraftEntries.AddRange(dirty);
            if (immediate) FlushEditorDraftsLocked();
            else ScheduleEditorDraftSaveLocked();
        }
    }

    async Task RestoreEditorDraftsForWorkspaceAsync(string workspace)
    {
        string wsKey = NormalizeEditorDraftWorkspace(workspace);
        if (wsKey.Length == 0) return;
        int seq = Interlocked.Increment(ref _editorDraftRestoreSeq);
        List<PersistedEditorDraftDto> pending;
        lock (_editorDraftLock)
        {
            pending = new List<PersistedEditorDraftDto>();
            foreach (var entry in _editorDraftEntries)
            {
                if (!EditorDraftWorkspaceMatches(entry.Workspace, workspace)) continue;
                pending.Add(new PersistedEditorDraftDto
                {
                    Workspace = entry.Workspace,
                    RelativePath = entry.RelativePath,
                    Draft = entry.Draft,
                    BaselineVersion = entry.BaselineVersion,
                    UpdatedAt = entry.UpdatedAt,
                });
            }
        }
        if (pending.Count == 0) return;
        pending.Sort((a, b) => a.UpdatedAt.CompareTo(b.UpdatedAt));

        string lastAddedId = string.Empty;
        bool removedAny = false;
        foreach (var dto in pending)
        {
            if (_disposed || seq != Volatile.Read(ref _editorDraftRestoreSeq)) return;
            if (!EditorDraftWorkspaceMatches(_editorTabsWorkspace, workspace)) return;
            string path = CoreWorkspace.ToDisplayPath(dto.RelativePath);
            if (path.Length == 0 || TabByPath(path) is not null) continue;
            var content = await ReadFileContentAsync(path).ConfigureAwait(false);
            if (_disposed || seq != Volatile.Read(ref _editorDraftRestoreSeq)) return;
            if (!EditorDraftWorkspaceMatches(_editorTabsWorkspace, workspace)) return;
            if (TabByPath(path) is not null) continue;

            string draft = dto.Draft ?? string.Empty;
            string baselineVersion = dto.BaselineVersion ?? string.Empty;
            bool readable = content.Error.Length == 0;
            bool editable = readable && CoreWorkspace.IsEditableContent(content);
            string id = "tab-" + (++_tabSeq).ToString(CultureInfo.InvariantCulture);
            OpenFileTab tab;
            if (editable)
            {
                string diskText = content.Text ?? string.Empty;
                if (string.Equals(draft, diskText, StringComparison.Ordinal))
                {
                    RemoveEditorDraftEntry(dto.Workspace ?? workspace, path);
                    removedAny = true;
                    continue;
                }
                string diskVersion = CoreWorkspace.ComputeContentVersion(diskText);
                string expected = baselineVersion.Length > 0 ? baselineVersion : diskVersion;
                tab = new OpenFileTab(id, path, content, diskText, draft, expected, true, false, false, string.Empty, null);
            }
            else
            {
                var synthetic = new WorkspaceFileContent(
                    path,
                    string.Empty,
                    CoreWorkspace.LanguageFor(path),
                    Encoding.UTF8.GetByteCount(draft),
                    false,
                    false,
                    string.Empty);
                string warning = readable ? T("files.draft.restoreUnavailable") : T("files.draft.restoreMissing");
                tab = new OpenFileTab(id, path, synthetic, string.Empty, draft, baselineVersion, true, false, false, warning, null, RestoredDraft: true);
            }
            AddRestoredDraftTab(tab);
            lastAddedId = id;
        }

        if (_disposed || seq != Volatile.Read(ref _editorDraftRestoreSeq)) return;
        if (removedAny)
        {
            lock (_editorDraftLock)
            {
                PruneEditorDraftsLocked();
                SaveEditorDraftsLocked();
            }
        }
        if (lastAddedId.Length > 0 && ActiveTabId.Value.Length == 0)
        {
            var active = TabById(lastAddedId);
            if (active is not null) ActivateTab(active.Id, reloadImage: true);
        }
    }

    void AddRestoredDraftTab(OpenFileTab tab)
    {
        var list = new List<OpenFileTab>(OpenFileTabs.Value.Count + 1);
        list.AddRange(OpenFileTabs.Value);
        list.Add(tab);
        OpenFileTabs.Value = list;
    }

    void RemoveEditorDraftEntry(string workspace, string relativePath)
    {
        lock (_editorDraftLock)
        {
            _editorDraftEntries.RemoveAll(e =>
                EditorDraftWorkspaceMatches(e.Workspace, workspace)
                && EditorDraftPathMatches(e.RelativePath, relativePath));
        }
    }

    // ---------------------------------------------------------------- 编辑器 UX：撤销/重做与文件内查找替换（v2.5）

    public State<bool> EditorFindOpen { get; } = new(false);
    public State<bool> EditorReplaceOpen { get; } = new(false);
    public State<string> EditorFindQuery { get; } = new(string.Empty);
    public State<string> EditorReplaceText { get; } = new(string.Empty);
    public State<bool> EditorMatchCase { get; } = new(false);
    public State<bool> EditorWholeWord { get; } = new(false);
    public State<int> EditorFindIndex { get; } = new(-1);
    public State<int> EditorFindMatchCount { get; } = new(0);
    public State<bool> EditorFindTruncated { get; } = new(false);
    public State<int> EditorMatchStart { get; } = new(-1);
    public State<int> EditorMatchLength { get; } = new(0);
    public State<int> EditorMatchLine { get; } = new(0);
    public State<int> EditorMatchColumn { get; } = new(0);
    public State<string> EditorReplaceError { get; } = new(string.Empty);
    public State<bool> EditorCanUndo { get; } = new(false);
    public State<bool> EditorCanRedo { get; } = new(false);
    public State<int> EditorFindFocusRequest { get; } = new(0);
    public State<int> EditorFindSelectionRequest { get; } = new(0);

    readonly Dictionary<string, TextEditHistory> _editorHistories = new(StringComparer.Ordinal);
    EditorSearchResult _editorFindResult = EditorSearchResult.Empty;

    static void SetEditorStateIfChanged<T>(State<T> state, T value)
    {
        if (!EqualityComparer<T>.Default.Equals(state.Value, value)) state.Value = value;
    }

    TextEditHistory? EditorHistoryFor(string tabId) =>
        _editorHistories.TryGetValue(tabId, out var history) ? history : null;

    TextEditHistory EnsureEditorHistory(string tabId, string currentDraft)
    {
        if (!_editorHistories.TryGetValue(tabId, out var history))
        {
            history = new TextEditHistory();
            history.Reset(currentDraft);
            _editorHistories[tabId] = history;
        }
        else if (!string.Equals(history.Current, currentDraft, StringComparison.Ordinal))
        {
            history.Reset(currentDraft);
        }
        return history;
    }

    void ResetEditorHistory(string tabId, string? currentDraft)
    {
        if (string.IsNullOrEmpty(tabId)) return;
        var history = new TextEditHistory();
        history.Reset(currentDraft ?? string.Empty);
        _editorHistories[tabId] = history;
    }

    void RemoveEditorHistory(string tabId)
    {
        if (!string.IsNullOrEmpty(tabId)) _editorHistories.Remove(tabId);
    }

    void SyncEditorHistoryStates()
    {
        var tab = ActiveTab();
        bool blocked = tab is null || !tab.IsEditing || tab.IsSaving || tab.Conflict is not null;
        var history = tab is null ? null : EditorHistoryFor(tab.Id);
        SetEditorStateIfChanged(EditorCanUndo, !blocked && history is not null && history.CanUndo);
        SetEditorStateIfChanged(EditorCanRedo, !blocked && history is not null && history.CanRedo);
    }

    void ClearEditorFindState()
    {
        _editorFindResult = EditorSearchResult.Empty;
        SetEditorStateIfChanged(EditorFindIndex, -1);
        SetEditorStateIfChanged(EditorFindMatchCount, 0);
        SetEditorStateIfChanged(EditorFindTruncated, false);
        SetEditorStateIfChanged(EditorMatchStart, -1);
        SetEditorStateIfChanged(EditorMatchLength, 0);
        SetEditorStateIfChanged(EditorMatchLine, 0);
        SetEditorStateIfChanged(EditorMatchColumn, 0);
    }

    /// <summary>由 HydrateActive 调用：同步当前标签的撤销/重做可用状态与查找匹配。</summary>
    void SyncEditorToolsForActiveTab()
    {
        SyncEditorHistoryStates();
        if (EditorFindOpen.Value)
            RefreshEditorFindCore(keepIndex: true, preferredOffset: -1, bumpSelection: false);
        else
            ClearEditorFindState();
    }

    void ResetEditorToolsState()
    {
        _editorHistories.Clear();
        EditorFindOpen.Value = false;
        EditorReplaceOpen.Value = false;
        EditorFindQuery.Value = string.Empty;
        EditorReplaceText.Value = string.Empty;
        EditorMatchCase.Value = false;
        EditorWholeWord.Value = false;
        EditorReplaceError.Value = string.Empty;
        ClearEditorFindState();
        SyncEditorHistoryStates();
    }

    void ApplyEditorTextChange(OpenFileTab tab, string nextText)
    {
        var updated = tab with { Draft = nextText, SaveError = string.Empty };
        ReplaceTab(updated);
        HydrateActive();
        SyncEditorDrafts(immediate: !updated.IsDirty);
    }

    void ApplyEditorMatchIndex(int index, bool bumpSelection)
    {
        SetEditorStateIfChanged(EditorFindIndex, index);
        if (index >= 0 && index < _editorFindResult.Matches.Count)
        {
            var match = _editorFindResult.Matches[index];
            SetEditorStateIfChanged(EditorMatchStart, match.Start);
            SetEditorStateIfChanged(EditorMatchLength, match.Length);
            SetEditorStateIfChanged(EditorMatchLine, match.Line);
            SetEditorStateIfChanged(EditorMatchColumn, match.Column);
        }
        else
        {
            SetEditorStateIfChanged(EditorMatchStart, -1);
            SetEditorStateIfChanged(EditorMatchLength, 0);
            SetEditorStateIfChanged(EditorMatchLine, 0);
            SetEditorStateIfChanged(EditorMatchColumn, 0);
        }
        if (bumpSelection)
            EditorFindSelectionRequest.Value = EditorFindSelectionRequest.Value + 1;
    }

    void RefreshEditorFindCore(bool keepIndex, int preferredOffset, bool bumpSelection)
    {
        var tab = ActiveTab();
        string draft = tab is not null && tab.IsEditing ? tab.Draft ?? string.Empty : string.Empty;
        string query = EditorFindQuery.Value ?? string.Empty;
        EditorSearchResult result;
        if (!EditorFindOpen.Value || query.Length == 0)
        {
            result = new EditorSearchResult(query, Array.Empty<EditorTextMatch>(), false);
        }
        else
        {
            result = EditorSearch.Find(
                draft,
                query,
                new EditorSearchOptions(EditorMatchCase.Value, EditorWholeWord.Value));
        }
        _editorFindResult = result;
        int count = result.Count;
        SetEditorStateIfChanged(EditorFindMatchCount, count);
        SetEditorStateIfChanged(EditorFindTruncated, result.Truncated);
        int index;
        if (count == 0)
        {
            index = -1;
        }
        else if (preferredOffset >= 0)
        {
            index = EditorSearch.FindIndexAtOrAfter(result, preferredOffset, forward: true);
        }
        else if (keepIndex)
        {
            int previous = EditorFindIndex.Value;
            index = previous < 0 ? 0 : Math.Clamp(previous, 0, count - 1);
        }
        else
        {
            index = 0;
        }
        ApplyEditorMatchIndex(index, bumpSelection);
    }

    string ValidateEditorReplacementText(string nextText)
    {
        string validation = CoreWorkspace.ValidateWriteText(nextText);
        if (validation.Length == 0) return string.Empty;
        if (Encoding.UTF8.GetByteCount(nextText) > CoreWorkspace.MaxEditableBytes)
            return T("files.find.error.limit");
        if (nextText.IndexOf('\0') >= 0)
            return T("files.find.error.invalid");
        return validation;
    }

    /// <summary>打开查找栏；<paramref name="replace"/> 为 true 时同时显示替换输入。</summary>
    public void OpenEditorFind(bool replace = false)
    {
        if (_disposed) return;
        var tab = ActiveTab();
        if (tab is null || !tab.IsEditing) return;
        if (!EditorFindOpen.Value) EditorReplaceError.Value = string.Empty;
        SetEditorStateIfChanged(EditorReplaceOpen, replace);
        SetEditorStateIfChanged(EditorFindOpen, true);
        RefreshEditorFindCore(keepIndex: true, preferredOffset: -1, bumpSelection: true);
        EditorFindFocusRequest.Value = EditorFindFocusRequest.Value + 1;
    }

    public void OpenEditorReplace() => OpenEditorFind(true);

    public void CloseEditorFind()
    {
        if (_disposed) return;
        SetEditorStateIfChanged(EditorFindOpen, false);
        SetEditorStateIfChanged(EditorReplaceOpen, false);
        SetEditorStateIfChanged(EditorReplaceError, string.Empty);
        ClearEditorFindState();
    }

    public void SetEditorFindQuery(string? text)
    {
        if (_disposed) return;
        SetEditorStateIfChanged(EditorFindQuery, text ?? string.Empty);
        SetEditorStateIfChanged(EditorReplaceError, string.Empty);
        if (EditorFindOpen.Value)
            RefreshEditorFindCore(keepIndex: false, preferredOffset: -1, bumpSelection: true);
    }

    public void SetEditorReplaceText(string? text)
    {
        if (_disposed) return;
        SetEditorStateIfChanged(EditorReplaceText, text ?? string.Empty);
        SetEditorStateIfChanged(EditorReplaceError, string.Empty);
    }

    public void SetEditorMatchCase(bool matchCase)
    {
        if (_disposed) return;
        SetEditorStateIfChanged(EditorMatchCase, matchCase);
        if (EditorFindOpen.Value)
            RefreshEditorFindCore(keepIndex: true, preferredOffset: -1, bumpSelection: true);
    }

    public void SetEditorWholeWord(bool wholeWord)
    {
        if (_disposed) return;
        SetEditorStateIfChanged(EditorWholeWord, wholeWord);
        if (EditorFindOpen.Value)
            RefreshEditorFindCore(keepIndex: true, preferredOffset: -1, bumpSelection: true);
    }

    public void ToggleEditorMatchCase() => SetEditorMatchCase(!EditorMatchCase.Value);

    public void ToggleEditorWholeWord() => SetEditorWholeWord(!EditorWholeWord.Value);

    public void RefreshEditorFind()
    {
        if (_disposed) return;
        if (!EditorFindOpen.Value) return;
        RefreshEditorFindCore(keepIndex: true, preferredOffset: -1, bumpSelection: false);
    }

    bool StepEditorFindMatch(bool forward)
    {
        if (!EditorFindOpen.Value) return false;
        int count = _editorFindResult.Count;
        if (count == 0)
        {
            RefreshEditorFindCore(keepIndex: true, preferredOffset: -1, bumpSelection: false);
            count = _editorFindResult.Count;
            if (count == 0) return false;
        }
        int next = EditorSearch.StepIndex(count, EditorFindIndex.Value, forward);
        if (next < 0) return false;
        ApplyEditorMatchIndex(next, bumpSelection: true);
        return true;
    }

    public bool FindNextEditorMatch() => StepEditorFindMatch(forward: true);

    public bool FindPreviousEditorMatch() => StepEditorFindMatch(forward: false);

    /// <summary>替换当前匹配；保存中或冲突未处理时不修改草稿。超限或无效内容保留原草稿并给出内联错误。</summary>
    public bool ReplaceCurrentEditorMatch()
    {
        if (_disposed) return false;
        var tab = ActiveTab();
        if (tab is null || !tab.IsEditing || tab.IsSaving || tab.Conflict is not null) return false;
        if (!EditorFindOpen.Value) return false;
        string query = EditorFindQuery.Value ?? string.Empty;
        if (query.Length == 0) return false;
        string draft = tab.Draft ?? string.Empty;
        if (_editorFindResult.Count == 0 || EditorFindIndex.Value < 0 || EditorFindIndex.Value >= _editorFindResult.Count)
        {
            RefreshEditorFindCore(keepIndex: true, preferredOffset: -1, bumpSelection: false);
            if (_editorFindResult.Count == 0) return false;
        }
        int index = EditorFindIndex.Value;
        if (index < 0 || index >= _editorFindResult.Count) return false;
        var match = _editorFindResult.Matches[index];
        if (match.End > draft.Length)
        {
            RefreshEditorFindCore(keepIndex: true, preferredOffset: -1, bumpSelection: false);
            return false;
        }
        string replacement = EditorReplaceText.Value ?? string.Empty;
        var outcome = EditorSearch.ReplaceCurrent(draft, _editorFindResult, index, replacement);
        if (!outcome.Ok) return false;
        string validation = ValidateEditorReplacementText(outcome.Text);
        if (validation.Length > 0)
        {
            EditorReplaceError.Value = validation;
            return false;
        }
        EditorReplaceError.Value = string.Empty;
        EnsureEditorHistory(tab.Id, draft).Push(outcome.Text);
        int nextOffset = match.Start + replacement.Length;
        ApplyEditorTextChange(tab, outcome.Text);
        RefreshEditorFindCore(keepIndex: false, preferredOffset: nextOffset, bumpSelection: true);
        return true;
    }

    /// <summary>替换全部匹配；匹配被截断或替换后超过 1 MB 上限时整体失败并保留原草稿。</summary>
    public bool ReplaceAllEditorMatches()
    {
        if (_disposed) return false;
        var tab = ActiveTab();
        if (tab is null || !tab.IsEditing || tab.IsSaving || tab.Conflict is not null) return false;
        if (!EditorFindOpen.Value) return false;
        string query = EditorFindQuery.Value ?? string.Empty;
        if (query.Length == 0) return false;
        string draft = tab.Draft ?? string.Empty;
        string replacement = EditorReplaceText.Value ?? string.Empty;
        var outcome = EditorSearch.ReplaceAll(
            draft,
            query,
            replacement,
            new EditorSearchOptions(EditorMatchCase.Value, EditorWholeWord.Value));
        if (outcome.TooManyMatches)
        {
            EditorReplaceError.Value = FormatT("files.find.error.tooMany", EditorSearch.DefaultMaxMatches);
            return false;
        }
        if (!outcome.Ok || outcome.Replaced <= 0)
        {
            SetEditorStateIfChanged(EditorReplaceError, string.Empty);
            return false;
        }
        string validation = ValidateEditorReplacementText(outcome.Text);
        if (validation.Length > 0)
        {
            EditorReplaceError.Value = validation;
            return false;
        }
        EditorReplaceError.Value = string.Empty;
        EnsureEditorHistory(tab.Id, draft).Push(outcome.Text);
        ApplyEditorTextChange(tab, outcome.Text);
        RefreshEditorFindCore(keepIndex: false, preferredOffset: 0, bumpSelection: true);
        return true;
    }

    /// <summary>撤销当前标签草稿；保存中或冲突待处理时保持原状。</summary>
    public bool UndoEditDraft()
    {
        if (_disposed) return false;
        var tab = ActiveTab();
        if (tab is null || !tab.IsEditing || tab.IsSaving || tab.Conflict is not null) return false;
        var history = EditorHistoryFor(tab.Id);
        if (history is null) return false;
        string draft = tab.Draft ?? string.Empty;
        if (!string.Equals(history.Current, draft, StringComparison.Ordinal))
        {
            history.Reset(draft);
            SyncEditorHistoryStates();
            return false;
        }
        if (!history.Undo(out string text)) return false;
        SetEditorStateIfChanged(EditorReplaceError, string.Empty);
        ApplyEditorTextChange(tab, text);
        return true;
    }

    /// <summary>重做当前标签草稿；保存中或冲突待处理时保持原状。</summary>
    public bool RedoEditDraft()
    {
        if (_disposed) return false;
        var tab = ActiveTab();
        if (tab is null || !tab.IsEditing || tab.IsSaving || tab.Conflict is not null) return false;
        var history = EditorHistoryFor(tab.Id);
        if (history is null) return false;
        string draft = tab.Draft ?? string.Empty;
        if (!string.Equals(history.Current, draft, StringComparison.Ordinal))
        {
            history.Reset(draft);
            SyncEditorHistoryStates();
            return false;
        }
        if (!history.Redo(out string text)) return false;
        SetEditorStateIfChanged(EditorReplaceError, string.Empty);
        ApplyEditorTextChange(tab, text);
        return true;
    }
}

sealed class PersistedEditorDraftsDoc
{
    public int Version { get; set; } = 1;
    public List<PersistedEditorDraftDto>? Drafts { get; set; } = new();
}

sealed class PersistedEditorDraftDto
{
    public string? Workspace { get; set; }
    public string? RelativePath { get; set; }
    public string? Draft { get; set; }
    public string? BaselineVersion { get; set; }
    public long UpdatedAt { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = false)]
[JsonSerializable(typeof(PersistedEditorDraftsDoc))]
internal sealed partial class EditorDraftsJsonContext : JsonSerializerContext
{
}
