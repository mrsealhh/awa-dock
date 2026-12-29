using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;
using PaletteModeEnum = AwaDock.Stores.PaletteMode;
using AwAUI.UI;
using CoreWorkspace = AwaDock.Core.WorkspaceFiles;

namespace AwaDock.Stores;

/// <summary>
/// 工作区快速打开（Ctrl+P Files 模式）与全文内容搜索：
/// 复用 WorkspaceFiles 列表做路径模糊匹配，最近打开 / 已打开文件优先；
/// 内容搜索读取工作区文本文件（异步、可取消、上限保护），结果携带 path / line / column / snippet 并支持定位行。
/// </summary>
public sealed partial class AppStore
{
    public const int QuickOpenMaxItems = 40;
    public const int WorkspaceSearchMaxCandidates = WorkspaceSearch.DefaultMaxFiles;

    public State<IReadOnlyList<WorkspaceSearchHit>> WorkspaceSearchHits { get; } = new(Array.Empty<WorkspaceSearchHit>());
    public State<bool> WorkspaceSearchLoading { get; } = new(false);
    public State<string> WorkspaceSearchError { get; } = new(string.Empty);
    public State<string> WorkspaceSearchQuery { get; } = new(string.Empty);
    public State<bool> WorkspaceSearchRan { get; } = new(false);
    public State<FileLocationTarget?> FileLocation { get; } = new((FileLocationTarget?)null);

    readonly List<string> _recentFiles = new();
    readonly object _workspaceSearchLock = new();
    int _workspaceSearchSeq;
    CancellationTokenSource? _workspaceSearchCts;

    // ---------------------------------------------------------------- recent files / quick open

    void RecordRecentFile(string? path)
    {
        string display = CoreWorkspace.ToDisplayPath(path);
        if (display.Length == 0) return;
        _recentFiles.RemoveAll(p => string.Equals(p, display, StringComparison.OrdinalIgnoreCase));
        _recentFiles.Insert(0, display);
        if (_recentFiles.Count > 30) _recentFiles.RemoveRange(30, _recentFiles.Count - 30);
    }

    /// <summary>已打开 / 最近打开文件路径（已打开标签优先，其次最近打开，去重）。</summary>
    public IReadOnlyList<string> RecentWorkspaceFiles()
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string activeId = ActiveTabId.Value;
        var tabs = OpenFileTabs.Value;
        // 活动标签优先，其次其余已打开标签，再其次最近打开记录。
        for (int i = 0; i < tabs.Count; i++)
        {
            if (string.Equals(tabs[i].Id, activeId, StringComparison.Ordinal) && seen.Add(tabs[i].RelativePath))
                list.Add(tabs[i].RelativePath);
        }
        for (int i = 0; i < tabs.Count; i++)
        {
            var tab = tabs[i];
            if (tab.IsLoading || tab.RelativePath.Length == 0) continue;
            if (seen.Add(tab.RelativePath)) list.Add(tab.RelativePath);
        }
        for (int i = 0; i < _recentFiles.Count; i++)
        {
            if (seen.Add(_recentFiles[i])) list.Add(_recentFiles[i]);
        }
        return list;
    }

    /// <summary>Files 模式当前查询的快速打开候选（空查询返回最近 / 已打开文件；否则模糊匹配排序并优先最近）。</summary>
    public IReadOnlyList<QuickOpenItem> QuickOpenFileItems()
    {
        string q = (PaletteQuery.Value ?? string.Empty).Trim();
        var recent = RecentWorkspaceFiles();
        var paths = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < recent.Count; i++)
            if (seen.Add(recent[i])) paths.Add(recent[i]);
        var workspaceFiles = WorkspaceFiles.Value;
        for (int i = 0; i < workspaceFiles.Count; i++)
        {
            var f = workspaceFiles[i];
            if (f.IsDirectory) continue;
            if (seen.Add(f.RelativePath)) paths.Add(f.RelativePath);
        }

        var matches = WorkspaceSearch.RankFiles(paths, q, recent, QuickOpenMaxItems);
        var openSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tabs = OpenFileTabs.Value;
        for (int i = 0; i < tabs.Count; i++) openSet.Add(tabs[i].RelativePath);

        var items = new List<QuickOpenItem>(matches.Count);
        for (int i = 0; i < matches.Count; i++)
        {
            var m = matches[i];
            string name = m.Path;
            string dir = string.Empty;
            int slash = m.Path.LastIndexOf('/');
            if (slash >= 0)
            {
                name = m.Path[(slash + 1)..];
                dir = slash > 0 ? m.Path[..slash] : string.Empty;
            }
            bool open = openSet.Contains(m.Path);
            items.Add(new QuickOpenItem(m.Path, name, dir, m.Recent || open, open, m.Score));
        }
        return items;
    }

    /// <summary>Files 模式当前可选条目总数（快速打开文件 + 内容命中）。</summary>
    public int PaletteFileSelectableCount()
    {
        if (PaletteMode.Value != PaletteModeEnum.Files) return 0;
        return QuickOpenFileItems().Count + WorkspaceSearchHits.Value.Count;
    }

    /// <summary>上下键在 Files 模式结果间移动选中项（夹在有效范围内）。</summary>
    public void MovePaletteSelection(int delta)
    {
        if (!PaletteOpen.Value) return;
        if (PaletteMode.Value == PaletteModeEnum.Files)
        {
            int count = PaletteFileSelectableCount();
            if (count <= 0)
            {
                PaletteMove.Value = 0;
                return;
            }
            int next = PaletteMove.Value + delta;
            if (next < 0) next = 0;
            else if (next >= count) next = count - 1;
            PaletteMove.Value = next;
            return;
        }
        if (PaletteMode.Value == PaletteModeEnum.Commands)
        {
            int count = FilteredPaletteCommands().Count;
            if (count > 0) PaletteMove.Value = Math.Clamp(PaletteMove.Value + delta, 0, count - 1);
        }
    }

    /// <summary>当前选中的快速打开文件路径；未选中文件时为空。</summary>
    public string SelectedPaletteFilePath()
    {
        if (!PaletteOpen.Value || PaletteMode.Value != PaletteModeEnum.Files) return string.Empty;
        var files = QuickOpenFileItems();
        int index = PaletteMove.Value;
        return index >= 0 && index < files.Count ? files[index].Path : string.Empty;
    }

    /// <summary>当前选中的内容命中；未选中内容命中时返回 null。</summary>
    public WorkspaceSearchHit? SelectedPaletteHit()
    {
        if (!PaletteOpen.Value || PaletteMode.Value != PaletteModeEnum.Files) return null;
        int fileCount = QuickOpenFileItems().Count;
        int hitIndex = PaletteMove.Value - fileCount;
        var hits = WorkspaceSearchHits.Value;
        return hitIndex >= 0 && hitIndex < hits.Count ? hits[hitIndex] : null;
    }

    /// <summary>Files 模式中指定快速打开文件是否为当前上下键选中项。</summary>
    public bool IsPaletteFileSelected(string path)
    {
        if (!PaletteOpen.Value || PaletteMode.Value != PaletteModeEnum.Files) return false;
        var files = QuickOpenFileItems();
        for (int i = 0; i < files.Count; i++)
        {
            if (string.Equals(files[i].Path, path, StringComparison.OrdinalIgnoreCase))
                return PaletteMove.Value == i;
        }
        return false;
    }

    /// <summary>Files 模式中指定内容命中是否为当前上下键选中项。</summary>
    public bool IsPaletteHitSelected(WorkspaceSearchHit hit)
    {
        if (hit is null || !PaletteOpen.Value || PaletteMode.Value != PaletteModeEnum.Files) return false;
        var files = QuickOpenFileItems();
        var hits = WorkspaceSearchHits.Value;
        for (int i = 0; i < hits.Count; i++)
        {
            if (ReferenceEquals(hits[i], hit) || (string.Equals(hits[i].Path, hit.Path, StringComparison.OrdinalIgnoreCase) && hits[i].Line == hit.Line && hits[i].Column == hit.Column))
                return PaletteMove.Value == files.Count + i;
        }
        return false;
    }

    /// <summary>回车激活当前选中项（Files 模式：打开文件或跳转到内容命中行）。</summary>
    public bool ActivatePaletteSelection()
    {
        if (!PaletteOpen.Value) return false;
        if (PaletteMode.Value == PaletteModeEnum.Files)
        {
            var files = QuickOpenFileItems();
            int index = PaletteMove.Value;
            if (index < 0) return false;
            if (index < files.Count)
            {
                OpenQuickOpen(files[index].Path);
                return true;
            }
            int hitIndex = index - files.Count;
            var hits = WorkspaceSearchHits.Value;
            if (hitIndex >= 0 && hitIndex < hits.Count)
            {
                OpenQuickOpenHit(hits[hitIndex]);
                return true;
            }
        }
        return false;
    }

    /// <summary>UI 点击入口：打开快速打开候选（Fire-and-forget，实际工作由 OpenQuickOpenAsync 完成）。</summary>
    public void OpenQuickOpen(string relativePath)
    {
        _ = OpenQuickOpenAsync(relativePath);
    }

    /// <summary>UI 点击入口：打开全文搜索命中的文件并定位到对应行。</summary>
    public void OpenQuickOpenHit(WorkspaceSearchHit hit)
    {
        if (hit is null) return;
        _ = OpenQuickOpenAsync(hit.Path, hit.Line, hit.Column);
    }

    /// <summary>打开快速打开 / 搜索命中的文件：切到右侧文件面板、打开（或切换）标签并记录定位行。</summary>
    public async Task<bool> OpenQuickOpenAsync(string relativePath, int line = 0, int column = 0)
    {
        if (_disposed) return false;
        string path = CoreWorkspace.ToDisplayPath(relativePath);
        if (path.Length == 0) return false;
        ClosePalette();
        RecordRecentFile(path);
        FileLocation.Value = line > 0 ? new FileLocationTarget(path, line, column) : null;
        OpenRightTool("files");
        await EnsureWorkspaceFilesLoadedAsync().ConfigureAwait(false);
        if (_disposed) return false;
        await OpenWorkspaceFileAsync(path).ConfigureAwait(false);
        return true;
    }

    public void ClearFileLocation() => FileLocation.Value = null;

    // ---------------------------------------------------------------- workspace content search

    /// <summary>
    /// 异步搜索工作区文本文件内容：忽略二进制 / 大文件 / 忽略目录，限制文件数与结果条数；
    /// 新查询会取消旧查询，旧结果按序号丢弃；失败写入 WorkspaceSearchError。
    /// </summary>
    public Task SearchWorkspaceContentAsync(string? query = null) => SearchWorkspaceContentCoreAsync(query, CancellationToken.None);

    async Task SearchWorkspaceContentCoreAsync(string? query, CancellationToken externalCt)
    {
        if (_disposed) return;
        string q = (query ?? PaletteQuery.Value ?? string.Empty).Trim();
        int seq = Interlocked.Increment(ref _workspaceSearchSeq);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
        CancellationTokenSource? previous;
        lock (_workspaceSearchLock)
        {
            previous = _workspaceSearchCts;
            _workspaceSearchCts = cts;
        }
        try { previous?.Cancel(); } catch { }

        WorkspaceSearchQuery.Value = q;
        WorkspaceSearchError.Value = string.Empty;
        if (q.Length == 0)
        {
            WorkspaceSearchHits.Value = Array.Empty<WorkspaceSearchHit>();
            WorkspaceSearchLoading.Value = false;
            WorkspaceSearchRan.Value = false;
            FinishWorkspaceSearch(seq, cts);
            return;
        }

        WorkspaceSearchLoading.Value = true;
        WorkspaceSearchRan.Value = true;
        WorkspaceSearchHits.Value = Array.Empty<WorkspaceSearchHit>();
        try
        {
            var host = _host;
            if (host is null)
            {
                if (seq == _workspaceSearchSeq) WorkspaceSearchError.Value = T("files.err.hostNotInit");
                return;
            }
            string ws = Workspace.Value ?? string.Empty;
            IReadOnlyList<WorkspaceFileEntry> files = WorkspaceFiles.Value;
            if (files.Count == 0)
            {
                files = await host.ListWorkspaceFilesAsync(ws, cts.Token).ConfigureAwait(false)
                    ?? Array.Empty<WorkspaceFileEntry>();
            }
            if (_disposed || seq != _workspaceSearchSeq) return;
            var candidates = WorkspaceSearch.FilterSearchableEntries(files, WorkspaceSearchMaxCandidates, WorkspaceSearch.DefaultMaxFileBytes);
            var hits = new List<WorkspaceSearchHit>();
            var options = new WorkspaceSearchOptions { MaxResults = WorkspaceSearch.DefaultMaxResults };
            for (int i = 0; i < candidates.Count; i++)
            {
                if (_disposed || seq != _workspaceSearchSeq) return;
                cts.Token.ThrowIfCancellationRequested();
                var entry = candidates[i];
                var content = await host.ReadWorkspaceFileAsync(ws, entry.RelativePath, cts.Token).ConfigureAwait(false);
                if (content is null || content.Error.Length > 0 || content.IsBinary) continue;
                WorkspaceSearch.SearchText(entry.RelativePath, content.Text, q, hits, options);
                if (hits.Count >= options.MaxResults) break;
            }
            if (_disposed || seq != _workspaceSearchSeq) return;
            WorkspaceSearchHits.Value = hits;
        }
        catch (OperationCanceledException)
        {
            // 被更新的查询或关闭面板取消：保留新查询状态，不报错。
        }
        catch (Exception ex)
        {
            if (!_disposed && seq == _workspaceSearchSeq)
                WorkspaceSearchError.Value = FormatT("palette.files.searchError",
                    string.IsNullOrWhiteSpace(ex.Message) ? T("terminal.err.unknown") : ex.Message);
        }
        finally
        {
            if (!_disposed && seq == _workspaceSearchSeq) WorkspaceSearchLoading.Value = false;
            FinishWorkspaceSearch(seq, cts);
        }
    }

    void FinishWorkspaceSearch(int seq, CancellationTokenSource cts)
    {
        lock (_workspaceSearchLock)
        {
            if (ReferenceEquals(_workspaceSearchCts, cts)) _workspaceSearchCts = null;
        }
        try { cts.Dispose(); } catch { }
    }

    /// <summary>关闭面板 / 切换模式 / 工作区切换时取消正在进行的搜索并清空结果状态。</summary>
    public void CancelWorkspaceSearch()
    {
        Interlocked.Increment(ref _workspaceSearchSeq);
        CancellationTokenSource? cts;
        lock (_workspaceSearchLock)
        {
            cts = _workspaceSearchCts;
            _workspaceSearchCts = null;
        }
        try { cts?.Cancel(); } catch { }
        WorkspaceSearchLoading.Value = false;
        WorkspaceSearchHits.Value = Array.Empty<WorkspaceSearchHit>();
        WorkspaceSearchError.Value = string.Empty;
        WorkspaceSearchQuery.Value = string.Empty;
        WorkspaceSearchRan.Value = false;
    }

    void ResetWorkspaceSearchState()
    {
        CancelWorkspaceSearch();
        _recentFiles.Clear();
        FileLocation.Value = null;
    }
}
