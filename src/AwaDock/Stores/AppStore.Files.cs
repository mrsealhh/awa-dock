using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using CoreWorkspace = AwaDock.Core.WorkspaceFiles;
using AwaDock.Services;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>一个打开的文件标签页：保存独立草稿、保存基线文本、内容版本与冲突状态。</summary>
public sealed record OpenFileTab(
    string Id,
    string RelativePath,
    WorkspaceFileContent? Content,
    string SavedText,
    string Draft,
    string ContentVersion,
    bool IsEditing,
    bool IsLoading,
    bool IsSaving,
    string SaveError,
    FileConflictState? Conflict,
    bool RestoredDraft = false)
{
    /// <summary>编辑中且草稿与已保存文本不一致（恢复的缺失文件草稿在保存/取消前保持脏状态）。</summary>
    public bool IsDirty => IsEditing && (RestoredDraft || !string.Equals(Draft ?? string.Empty, SavedText ?? string.Empty, StringComparison.Ordinal));
}

/// <summary>保存时检测到的过期写入冲突：携带磁盘最新内容与版本，供界面重新加载 / 覆盖保存 / 继续编辑。</summary>
public sealed record FileConflictState(
    string RelativePath,
    string DiskContent,
    string DiskContentVersion,
    bool DiskExists,
    string ExpectedVersion,
    string Message);

public sealed partial class AppStore
{
    // ---------------------------------------------------------------- 工作区文件（FilesPanel）

    public State<bool> FilesLoading { get; } = new(false);
    public State<IReadOnlyList<WorkspaceFileEntry>> WorkspaceFiles { get; } = new(Array.Empty<WorkspaceFileEntry>());
    public State<string> SelectedFilePath { get; } = new(string.Empty);
    public State<WorkspaceFileContent?> SelectedFileContent { get; } = new((WorkspaceFileContent?)null);
    public State<bool> FileContentLoading { get; } = new(false);
    public State<string> FilesError { get; } = new(string.Empty);

    // 多标签编辑状态：OpenFileTabs 为规范数据源，下面旧的单文件状态始终镜像「当前活动标签」，保持既有调用方 / 测试兼容。
    public State<IReadOnlyList<OpenFileTab>> OpenFileTabs { get; } = new(Array.Empty<OpenFileTab>());
    public State<string> ActiveTabId { get; } = new(string.Empty);
    public State<FileConflictState?> FileConflict { get; } = new((FileConflictState?)null);
    public State<string> PendingCloseTabId { get; } = new(string.Empty);
    public State<bool> IsSavingAll { get; } = new(false);

    /// <summary>是否存在未保存的脏标签（全部保存按钮启用条件）。</summary>
    public bool HasDirtyFileTabs
    {
        get
        {
            var tabs = OpenFileTabs.Value;
            for (int i = 0; i < tabs.Count; i++)
                if (tabs[i].IsDirty) return true;
            return false;
        }
    }

    // 文件操作（新建 / 重命名 / 删除）状态
    public State<bool> FileOpBusy { get; } = new(false);
    public State<string> FileOpError { get; } = new(string.Empty);

    // 目录树状态（v2.4）：展开集合、当前选中目录与本地创建的目录记录
    public State<IReadOnlyList<string>> ExpandedFolders { get; } = new(Array.Empty<string>());
    public State<string> SelectedFolderPath { get; } = new(string.Empty);
    readonly HashSet<string> _expandedFolderSet = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _knownFolderSet = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _createdFolders = new(StringComparer.OrdinalIgnoreCase);

    // 文件编辑状态（当前活动标签镜像）
    public State<bool> IsEditing { get; } = new(false);
    public State<string> EditDraft { get; } = new(string.Empty);
    public State<bool> IsDirty { get; } = new(false);
    public State<bool> IsSaving { get; } = new(false);
    public State<string> SaveError { get; } = new(string.Empty);
    public State<string> OriginalContentVersion { get; } = new(string.Empty);
    public State<string> PendingFilePath { get; } = new(string.Empty);

    // 图片预览状态
    public State<string> PreviewImageDataUrl { get; } = new(string.Empty);
    /// <summary>v3.1：当前预览图片的原始字节（用于复制图片到剪贴板，避免 base64 往返解码）。</summary>
    public State<byte[]> PreviewImageBytes { get; } = new(Array.Empty<byte>());
    public State<bool> ImagePreviewLoading { get; } = new(false);
    public State<string> ImagePreviewError { get; } = new(string.Empty);

    // 文档 / 媒体预览状态（Office / PDF / 音视频容器信息）
    public State<DocumentPreview?> PreviewDocument { get; } = new((DocumentPreview?)null);
    public State<bool> DocumentPreviewLoading { get; } = new(false);
    public State<string> DocumentPreviewError { get; } = new(string.Empty);

    int _filesSeq;
    int _imagePreviewSeq;
    int _documentPreviewSeq;
    int _tabSeq;
    bool _filesLoaded;
    string _filesLoadedWorkspace = string.Empty;
    string _filesLoadingWorkspace = string.Empty;

    /// <summary>当前宿主是否支持新建 / 重命名 / 删除（可选能力 <see cref="IWorkspaceOpsHost"/>）。</summary>
    public bool SupportsWorkspaceOps => _host is IWorkspaceOpsHost;

    /// <summary>当前宿主是否支持文件夹级操作（可选能力 <see cref="IWorkspaceFolderOpsHost"/>）。</summary>
    public bool SupportsWorkspaceFolderOps => _host is IWorkspaceFolderOpsHost;

    // ---------------------------------------------------------------- 目录树状态（v2.4）

    public bool IsFolderExpanded(string? relativePath)
    {
        string path = CoreWorkspace.ToDisplayPath(relativePath);
        return path.Length > 0 && _expandedFolderSet.Contains(path);
    }

    public void SelectFolder(string? relativePath)
    {
        if (_disposed) return;
        SelectedFolderPath.Value = CoreWorkspace.ToDisplayPath(relativePath);
    }

    public void ToggleFolderExpanded(string? relativePath)
    {
        if (_disposed) return;
        string path = CoreWorkspace.ToDisplayPath(relativePath);
        if (path.Length == 0) return;
        if (_expandedFolderSet.Contains(path))
        {
            _expandedFolderSet.Remove(path);
        }
        else
        {
            _expandedFolderSet.Add(path);
            _knownFolderSet.Add(path);
        }
        PublishExpandedFolders();
    }

    public void ExpandFolder(string? relativePath)
    {
        if (_disposed) return;
        string path = CoreWorkspace.ToDisplayPath(relativePath);
        if (path.Length == 0) return;
        if (!_expandedFolderSet.Add(path)) return;
        _knownFolderSet.Add(path);
        PublishExpandedFolders();
    }

    public void CollapseFolder(string? relativePath)
    {
        if (_disposed) return;
        string path = CoreWorkspace.ToDisplayPath(relativePath);
        if (path.Length == 0) return;
        if (!_expandedFolderSet.Remove(path)) return;
        PublishExpandedFolders();
    }

    /// <summary>展开当前工作区全部目录。</summary>
    public void ExpandAllFolders()
    {
        if (_disposed) return;
        foreach (string dir in BuildFileTree().AllDirectoryPaths)
        {
            _knownFolderSet.Add(dir);
            _expandedFolderSet.Add(dir);
        }
        PublishExpandedFolders();
    }

    /// <summary>折叠全部目录（只保留顶层目录行；当前选中目录保持不变）。</summary>
    public void CollapseAllFolders()
    {
        if (_disposed) return;
        if (_expandedFolderSet.Count == 0) return;
        _expandedFolderSet.Clear();
        PublishExpandedFolders();
    }

    void PublishExpandedFolders()
    {
        var list = new List<string>(_expandedFolderSet);
        list.Sort(StringComparer.OrdinalIgnoreCase);
        ExpandedFolders.Value = list;
    }

    void ExpandFolderChain(string? relativePath, bool includeSelf)
    {
        string path = CoreWorkspace.ToDisplayPath(relativePath);
        if (path.Length == 0) return;
        var chain = new List<string>();
        string current = path;
        while (current.Length > 0)
        {
            chain.Add(current);
            current = WorkspaceOperations.ParentDisplayPath(current);
        }
        // chain[0] 为自身，之后依次为父目录；includeSelf=false 时跳过自身（用于定位文件所在目录）。
        for (int i = includeSelf ? 0 : 1; i < chain.Count; i++)
        {
            _knownFolderSet.Add(chain[i]);
            _expandedFolderSet.Add(chain[i]);
        }
        PublishExpandedFolders();
    }

    /// <summary>在树中定位文件：展开其所有父目录。</summary>
    void RevealFileInTree(string? filePath)
    {
        string dir = WorkspaceOperations.ParentDisplayPath(filePath);
        if (dir.Length == 0) return;
        ExpandFolderChain(dir, includeSelf: true);
    }

    IReadOnlyList<WorkspaceFileEntry> MergeCreatedFolders(IReadOnlyList<WorkspaceFileEntry> list)
    {
        if (_createdFolders.Count == 0) return list;
        List<WorkspaceFileEntry>? copy = null;
        foreach (string folder in _createdFolders)
        {
            if (folder.Length == 0) continue;
            bool present = false;
            var source = copy ?? list;
            for (int i = 0; i < source.Count; i++)
            {
                if (PathEquals(source[i].RelativePath, folder))
                {
                    present = true;
                    break;
                }
            }
            if (present) continue;
            copy ??= new List<WorkspaceFileEntry>(list);
            string name = folder.Contains('/') ? folder[(folder.LastIndexOf('/') + 1)..] : folder;
            copy.Add(new WorkspaceFileEntry(folder, name, true, 0, null));
        }
        if (copy is null) return list;
        copy.Sort(CompareFileEntries);
        return copy;
    }

    bool PathExistsInList(string? displayPath)
    {
        string path = CoreWorkspace.ToDisplayPath(displayPath);
        if (path.Length == 0) return false;
        var list = WorkspaceFiles.Value;
        for (int i = 0; i < list.Count; i++)
        {
            if (PathEquals(list[i].RelativePath, path)) return true;
            // 文件列表中隐含的目录：存在位于该路径下的条目即表示该目录已存在。
            if (list[i].RelativePath.Length > path.Length && WorkspaceOperations.IsPathWithinOrEqual(list[i].RelativePath, path)) return true;
        }
        foreach (string folder in _createdFolders)
        {
            if (PathEquals(folder, path)) return true;
            if (folder.Length > path.Length && WorkspaceOperations.IsPathWithinOrEqual(folder, path)) return true;
        }
        return false;
    }

    void SyncFolderTreeState(string workspace)
    {
        var dirs = new HashSet<string>(BuildFileTree().AllDirectoryPaths, StringComparer.OrdinalIgnoreCase);
        foreach (string folder in _createdFolders) dirs.Add(folder);
        _expandedFolderSet.RemoveWhere(p => !dirs.Contains(p));
        _knownFolderSet.RemoveWhere(p => !dirs.Contains(p));
        foreach (string dir in dirs)
        {
            bool isNew = _knownFolderSet.Add(dir);
            if (isNew) _expandedFolderSet.Add(dir);
        }
        string selected = SelectedFolderPath.Value;
        if (selected.Length > 0 && !dirs.Contains(selected)) SelectedFolderPath.Value = string.Empty;
        PublishExpandedFolders();
    }

    void ClearFolderTreeState()
    {
        _expandedFolderSet.Clear();
        _knownFolderSet.Clear();
        _createdFolders.Clear();
        SelectedFolderPath.Value = string.Empty;
        PublishExpandedFolders();
    }

    void PruneFolderTreeState()
    {
        var dirs = new HashSet<string>(BuildFileTree().AllDirectoryPaths, StringComparer.OrdinalIgnoreCase);
        foreach (string folder in _createdFolders) dirs.Add(folder);
        _expandedFolderSet.RemoveWhere(p => !dirs.Contains(p));
        _knownFolderSet.RemoveWhere(p => !dirs.Contains(p));
        string selected = SelectedFolderPath.Value;
        if (selected.Length > 0 && !dirs.Contains(selected)) SelectedFolderPath.Value = string.Empty;
        PublishExpandedFolders();
    }

    // ---------------------------------------------------------------- 标签内部辅助

    OpenFileTab? TabById(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        var tabs = OpenFileTabs.Value;
        for (int i = 0; i < tabs.Count; i++)
        {
            if (string.Equals(tabs[i].Id, id, StringComparison.Ordinal)) return tabs[i];
        }
        return null;
    }

    OpenFileTab? ActiveTab() => TabById(ActiveTabId.Value);

    OpenFileTab? TabByPath(string path)
    {
        var tabs = OpenFileTabs.Value;
        for (int i = 0; i < tabs.Count; i++)
        {
            if (string.Equals(tabs[i].RelativePath, path, StringComparison.OrdinalIgnoreCase)) return tabs[i];
        }
        return null;
    }

    void ReplaceTab(OpenFileTab tab)
    {
        var tabs = OpenFileTabs.Value;
        var copy = new List<OpenFileTab>(tabs.Count);
        bool replaced = false;
        for (int i = 0; i < tabs.Count; i++)
        {
            if (string.Equals(tabs[i].Id, tab.Id, StringComparison.Ordinal))
            {
                copy.Add(tab);
                replaced = true;
            }
            else
            {
                copy.Add(tabs[i]);
            }
        }
        if (!replaced) return;
        OpenFileTabs.Value = copy;
    }

    static bool PathEquals(string? a, string? b) =>
        string.Equals(a ?? string.Empty, b ?? string.Empty, StringComparison.OrdinalIgnoreCase);

    void ClearLegacyFileState()
    {
        SelectedFilePath.Value = string.Empty;
        SelectedFileContent.Value = null;
        FileContentLoading.Value = false;
        IsEditing.Value = false;
        EditDraft.Value = string.Empty;
        IsDirty.Value = false;
        IsSaving.Value = false;
        SaveError.Value = string.Empty;
        OriginalContentVersion.Value = string.Empty;
        FileConflict.Value = null;
        PendingFilePath.Value = string.Empty;
    }

    /// <summary>把当前活动标签快照同步到旧的单文件镜像状态；无活动标签时清空。</summary>
    void HydrateActive(bool reloadImage = false)
    {
        var tab = ActiveTab();
        if (tab is null)
        {
            ClearLegacyFileState();
            if (reloadImage)
            {
                ResetImagePreview();
                ResetDocumentPreview();
            }
            SyncEditorToolsForActiveTab();
            return;
        }
        SelectedFilePath.Value = tab.RelativePath;
        SelectedFileContent.Value = tab.Content;
        FileContentLoading.Value = tab.IsLoading;
        IsEditing.Value = tab.IsEditing;
        EditDraft.Value = tab.IsEditing ? tab.Draft ?? string.Empty : string.Empty;
        IsDirty.Value = tab.IsDirty;
        IsSaving.Value = tab.IsSaving;
        SaveError.Value = tab.SaveError ?? string.Empty;
        OriginalContentVersion.Value = tab.IsEditing ? tab.ContentVersion ?? string.Empty : string.Empty;
        FileConflict.Value = tab.Conflict;

        if (reloadImage)
        {
            int imageSeq = ResetImagePreview();
            int docSeq = ResetDocumentPreview();
            if (tab.Content is { } content && content.Error.Length == 0 && !tab.IsLoading)
            {
                if (CoreWorkspace.IsRasterImagePath(content.RelativePath))
                {
                    _ = LoadImagePreviewAsync(content.RelativePath, imageSeq);
                }
                else if (DocumentPreviewer.IsPreviewablePath(content.RelativePath))
                {
                    _ = LoadDocumentPreviewAsync(content.RelativePath, docSeq);
                }
            }
        }
        SyncEditorToolsForActiveTab();
    }

    void ActivateTab(string tabId, bool reloadImage = true)
    {
        ActiveTabId.Value = tabId;
        PendingFilePath.Value = string.Empty;
        HydrateActive(reloadImage);
    }

    async Task<WorkspaceFileContent> ReadFileContentAsync(string path)
    {
        var host = _host;
        string ws = Workspace.Value ?? string.Empty;
        try
        {
            if (host is null)
                return new WorkspaceFileContent(path, string.Empty, CoreWorkspace.LanguageFor(path), 0, false, false, T("files.err.hostNotInit"));
            return await host.ReadWorkspaceFileAsync(ws, path, CancellationToken.None).ConfigureAwait(false)
                   ?? new WorkspaceFileContent(path, string.Empty, CoreWorkspace.LanguageFor(path), 0, false, false, T("files.err.readContent"));
        }
        catch (Exception ex)
        {
            return new WorkspaceFileContent(
                path,
                string.Empty,
                CoreWorkspace.LanguageFor(path),
                0,
                false,
                false,
                string.IsNullOrWhiteSpace(ex.Message) ? T("files.err.readContent") : ex.Message);
        }
    }

    void ApplyLoadedContent(OpenFileTab tab, WorkspaceFileContent content, bool startEditing)
    {
        bool hasError = content.Error.Length > 0;
        string saved = hasError ? string.Empty : content.Text ?? string.Empty;
        bool editing = startEditing && CoreWorkspace.IsEditableContent(content);
        string path = CoreWorkspace.ToDisplayPath(content.RelativePath.Length > 0 ? content.RelativePath : tab.RelativePath);
        if (path.Length == 0) path = tab.RelativePath;
        string initialDraft = editing ? saved : string.Empty;
        var updated = tab with
        {
            RelativePath = path,
            Content = content,
            SavedText = saved,
            Draft = initialDraft,
            ContentVersion = hasError ? string.Empty : CoreWorkspace.ComputeContentVersion(saved),
            IsEditing = editing,
            IsLoading = false,
            SaveError = string.Empty,
            Conflict = null,
            RestoredDraft = false,
        };
        if (editing) ResetEditorHistory(updated.Id, initialDraft);
        else RemoveEditorHistory(updated.Id);
        ReplaceTab(updated);
        if (string.Equals(ActiveTabId.Value, updated.Id, StringComparison.Ordinal))
            HydrateActive(reloadImage: true);
    }

    async Task<string> OpenNewTabAsync(string path, bool startEditing)
    {
        if (_disposed) return string.Empty;
        SelectedFolderPath.Value = string.Empty;
        RecordRecentFile(path);
        string id = "tab-" + (++_tabSeq).ToString(CultureInfo.InvariantCulture);
        var tab = new OpenFileTab(id, path, null, string.Empty, string.Empty, string.Empty, false, true, false, string.Empty, null);
        var list = new List<OpenFileTab>(OpenFileTabs.Value.Count + 1);
        list.AddRange(OpenFileTabs.Value);
        list.Add(tab);
        OpenFileTabs.Value = list;
        ActivateTab(id, reloadImage: true);
        var content = await ReadFileContentAsync(path).ConfigureAwait(false);
        if (_disposed) return id;
        var current = TabById(id);
        if (current is null) return id;
        ApplyLoadedContent(current, content, startEditing);
        return id;
    }

    async Task ReloadTabAsync(string tabId, bool exitEditing)
    {
        var tab = TabById(tabId);
        if (tab is null) return;
        var loading = tab with
        {
            Content = null,
            IsLoading = true,
            IsEditing = false,
            Draft = string.Empty,
            SaveError = string.Empty,
            Conflict = null,
        };
        RemoveEditorHistory(tabId);
        ReplaceTab(loading);
        if (string.Equals(ActiveTabId.Value, tabId, StringComparison.Ordinal))
            HydrateActive(reloadImage: false);
        var content = await ReadFileContentAsync(tab.RelativePath).ConfigureAwait(false);
        if (_disposed) return;
        var current = TabById(tabId);
        if (current is null) return;
        ApplyLoadedContent(current, content, startEditing: false);
        SyncEditorDrafts(immediate: true);
    }

    // ---------------------------------------------------------------- 文件列表

    /// <summary>加载当前工作区文件列表；同一工作区已加载且非 force 时直接复用。并发请求以序号丢弃旧结果。</summary>
    public async Task EnsureWorkspaceFilesLoadedAsync(bool force = false)
    {
        if (_disposed) return;
        string ws = Workspace.Value ?? string.Empty;
        if (!force)
        {
            if (_filesLoaded && string.Equals(_filesLoadedWorkspace, ws, StringComparison.Ordinal)) return;
            if (FilesLoading.Value && string.Equals(_filesLoadingWorkspace, ws, StringComparison.Ordinal)) return;
        }

        int seq = ++_filesSeq;
        _filesLoadingWorkspace = ws;
        FilesLoading.Value = true;
        FilesError.Value = string.Empty;
        try
        {
            var host = _host;
            IReadOnlyList<WorkspaceFileEntry> list;
            if (host is null)
            {
                list = Array.Empty<WorkspaceFileEntry>();
            }
            else
            {
                list = await host.ListWorkspaceFilesAsync(ws, CancellationToken.None).ConfigureAwait(false)
                       ?? Array.Empty<WorkspaceFileEntry>();
            }
            if (_disposed || seq != _filesSeq) return;
            bool workspaceChanged = !string.Equals(_filesLoadedWorkspace, ws, StringComparison.Ordinal);
            if (workspaceChanged) ClearFolderTreeState();
            var mergedList = MergeCreatedFolders(list);
            WorkspaceFiles.Value = mergedList;
            InvalidateFileTreeCache();
            _filesLoaded = true;
            _filesLoadedWorkspace = ws;
            SyncFolderTreeState(ws);

            // 同步标签：列表中已消失的干净标签关闭；仍有未保存草稿的标签保留以免丢失修改。
            var tabs = OpenFileTabs.Value;
            List<OpenFileTab>? kept = null;
            var removedTabIds = new List<string>();
            for (int i = 0; i < tabs.Count; i++)
            {
                var t = tabs[i];
                bool exists = mergedList.Any(f => !f.IsDirectory && PathEquals(f.RelativePath, t.RelativePath));
                bool keep = exists || (t.IsEditing && t.IsDirty);
                if (!keep && kept is null)
                {
                    kept = new List<OpenFileTab>(tabs.Count);
                    for (int j = 0; j < i; j++) kept.Add(tabs[j]);
                }
                if (keep && kept is not null) kept.Add(t);
                if (!keep) removedTabIds.Add(t.Id);
            }
            if (kept is not null)
            {
                for (int i = 0; i < removedTabIds.Count; i++) RemoveEditorHistory(removedTabIds[i]);
                bool activeRemoved = ActiveTabId.Value.Length > 0 && !kept.Any(t => string.Equals(t.Id, ActiveTabId.Value, StringComparison.Ordinal));
                OpenFileTabs.Value = kept;
                if (PendingCloseTabId.Value.Length > 0 && !kept.Any(t => string.Equals(t.Id, PendingCloseTabId.Value, StringComparison.Ordinal)))
                    PendingCloseTabId.Value = string.Empty;
                if (activeRemoved)
                {
                    ActiveTabId.Value = string.Empty;
                    HydrateActive(reloadImage: true);
                }
            }
        }
        catch (Exception ex)
        {
            if (_disposed || seq != _filesSeq) return;
            _filesLoaded = false;
            FilesError.Value = string.IsNullOrWhiteSpace(ex.Message) ? T("files.err.readList") : ex.Message;
            WorkspaceFiles.Value = Array.Empty<WorkspaceFileEntry>();
            InvalidateFileTreeCache();
        }
        finally
        {
            if (seq == _filesSeq)
            {
                FilesLoading.Value = false;
                _filesLoadingWorkspace = string.Empty;
            }
        }
    }

    /// <summary>强制刷新文件列表；若当前活动文件仍存在且没有未保存修改，则同时重新读取其内容。编辑中且有未保存修改时只刷新列表并保留草稿。</summary>
    public async Task RefreshWorkspaceFilesAsync()
    {
        if (_disposed) return;
        string selected = SelectedFilePath.Value;
        await EnsureWorkspaceFilesLoadedAsync(force: true).ConfigureAwait(false);
        if (_disposed) return;
        if (selected.Length == 0) return;
        var tab = ActiveTab();
        if (tab is null) return;
        if (tab.IsEditing && tab.IsDirty) return;
        bool stillExists = FilesError.Value.Length == 0
            && WorkspaceFiles.Value.Any(f => !f.IsDirectory && PathEquals(f.RelativePath, selected));
        if (stillExists)
            await ReloadTabAsync(tab.Id, exitEditing: true).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- 打开 / 切换 / 关闭标签

    /// <summary>
    /// 打开（或切换到已打开的）工作区文件。若目标已是一个标签页则直接切换并保留各标签草稿；
    /// 若当前活动标签有未保存修改且目标是新标签，则不静默丢弃草稿，而是记录待打开路径交由界面确认。
    /// </summary>
    public async Task OpenWorkspaceFileAsync(string relativePath)
    {
        if (_disposed) return;
        string path = CoreWorkspace.ToDisplayPath(relativePath);
        if (path.Length == 0) return;
        SelectedFolderPath.Value = string.Empty;
        RecordRecentFile(path);
        var existing = TabByPath(path);
        if (existing is not null)
        {
            PendingFilePath.Value = string.Empty;
            if (!string.Equals(ActiveTabId.Value, existing.Id, StringComparison.Ordinal))
                ActivateTab(existing.Id);
            else
                HydrateActive();
            return;
        }
        var active = ActiveTab();
        if (active is not null && active.IsEditing && active.IsDirty)
        {
            PendingFilePath.Value = path;
            return;
        }
        PendingFilePath.Value = string.Empty;
        await OpenNewTabAsync(path, startEditing: false).ConfigureAwait(false);
    }

    /// <summary>切换到指定标签页（保留每个标签的草稿与编辑状态）。</summary>
    public void ActivateFileTab(string tabId)
    {
        if (_disposed) return;
        var tab = TabById(tabId);
        if (tab is null) return;
        PendingFilePath.Value = string.Empty;
        PendingCloseTabId.Value = string.Empty;
        if (string.Equals(ActiveTabId.Value, tabId, StringComparison.Ordinal))
        {
            HydrateActive(reloadImage: true);
            SyncEditorDrafts(immediate: true);
            return;
        }
        ActivateTab(tabId, reloadImage: true);
        SyncEditorDrafts(immediate: true);
    }

    /// <summary>请求关闭标签：有未保存修改且非强制时记录 PendingCloseTabId 等待确认；保存中禁止关闭。</summary>
    public void RequestCloseFileTab(string tabId, bool force = false)
    {
        if (_disposed) return;
        var tab = TabById(tabId);
        if (tab is null) return;
        if (tab.IsSaving)
        {
            FailFileOp(T("files.err.savingClose"));
            return;
        }
        if (tab.IsDirty && !force)
        {
            PendingCloseTabId.Value = tabId;
            PendingFilePath.Value = string.Empty;
            return;
        }
        PendingCloseTabId.Value = string.Empty;
        CloseTabCore(tabId);
    }

    /// <summary>放弃未保存草稿并关闭待确认的标签。</summary>
    public void ConfirmClosePendingTab()
    {
        if (_disposed) return;
        string id = PendingCloseTabId.Value;
        PendingCloseTabId.Value = string.Empty;
        if (id.Length == 0) return;
        var tab = TabById(id);
        if (tab is null) return;
        if (tab.IsSaving)
        {
            FailFileOp(T("files.err.savingClose"));
            return;
        }
        CloseTabCore(id);
    }

    /// <summary>取消关闭标签，继续编辑。</summary>
    public void CancelClosePendingTab()
    {
        if (_disposed) return;
        PendingCloseTabId.Value = string.Empty;
    }

    void CloseTabCore(string tabId)
    {
        var tabs = OpenFileTabs.Value;
        int index = -1;
        for (int i = 0; i < tabs.Count; i++)
        {
            if (string.Equals(tabs[i].Id, tabId, StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }
        if (index < 0) return;
        bool wasActive = string.Equals(ActiveTabId.Value, tabId, StringComparison.Ordinal);
        var copy = new List<OpenFileTab>(tabs.Count - 1);
        for (int i = 0; i < tabs.Count; i++)
        {
            if (i != index) copy.Add(tabs[i]);
        }
        RemoveEditorHistory(tabId);
        OpenFileTabs.Value = copy;
        PendingCloseTabId.Value = string.Empty;
        PendingFilePath.Value = string.Empty;
        if (!wasActive)
        {
            SyncEditorDrafts(immediate: true);
            return;
        }
        if (copy.Count == 0)
        {
            ActiveTabId.Value = string.Empty;
            HydrateActive(reloadImage: true);
        }
        else
        {
            var next = copy[Math.Min(index, copy.Count - 1)];
            ActivateTab(next.Id, reloadImage: true);
        }
        SyncEditorDrafts(immediate: true);
    }

    // ---------------------------------------------------------------- 文件编辑

    /// <summary>进入编辑模式：仅对活动标签中可编辑的文本文件生效，并以已保存内容初始化草稿与版本号。</summary>
    public void BeginEdit()
    {
        if (_disposed) return;
        var tab = ActiveTab();
        if (tab is null || tab.IsLoading || tab.IsSaving) return;
        if (!CoreWorkspace.IsEditableContent(tab.Content)) return;
        string saved = tab.Content!.Text ?? string.Empty;
        string version = tab.ContentVersion.Length > 0 ? tab.ContentVersion : CoreWorkspace.ComputeContentVersion(saved);
        var updated = tab with
        {
            SavedText = saved,
            Draft = saved,
            ContentVersion = version,
            IsEditing = true,
            SaveError = string.Empty,
            Conflict = null,
            RestoredDraft = false,
        };
        ResetEditorHistory(updated.Id, saved);
        ReplaceTab(updated);
        PendingFilePath.Value = string.Empty;
        HydrateActive();
        SyncEditorDrafts(immediate: true);
    }

    /// <summary>更新活动标签的编辑草稿并重新计算脏状态（同时记录撤销历史）。</summary>
    public void UpdateDraft(string? text)
    {
        if (_disposed) return;
        var tab = ActiveTab();
        if (tab is null || !tab.IsEditing || tab.IsSaving) return;
        string next = text ?? string.Empty;
        EnsureEditorHistory(tab.Id, tab.Draft ?? string.Empty).Push(next);
        ApplyEditorTextChange(tab, next);
    }

    /// <summary>放弃活动标签的草稿并退出编辑模式（标签仍保持打开）。</summary>
    public void CancelEdit()
    {
        if (_disposed) return;
        var tab = ActiveTab();
        if (tab is null || tab.IsSaving) return;
        var updated = tab with { IsEditing = false, Draft = string.Empty, SaveError = string.Empty, Conflict = null, RestoredDraft = false };
        RemoveEditorHistory(tab.Id);
        ReplaceTab(updated);
        PendingFilePath.Value = string.Empty;
        HydrateActive();
        SyncEditorDrafts(immediate: true);
    }

    /// <summary>保存活动标签的编辑草稿（带内容版本校验）：磁盘被外部修改时进入冲突状态而不覆盖。</summary>
    public Task<bool> SaveEditAsync() => SaveActiveEditAsync(force: false);

    /// <summary>忽略磁盘版本冲突，用当前草稿强制覆盖保存。</summary>
    public Task<bool> OverwriteConflictAsync() => SaveActiveEditAsync(force: true);

    /// <summary>
    /// 依次保存全部脏标签：单文件失败或冲突不阻断后续保存，失败标签保持脏状态；
    /// 成功时汇总提示，全部成功返回 true。
    /// </summary>
    public async Task<bool> SaveAllFilesAsync()
    {
        if (_disposed) return false;
        if (IsSavingAll.Value) return false;
        var tabs = OpenFileTabs.Value;
        for (int i = 0; i < tabs.Count; i++)
            if (tabs[i].IsSaving) return false;
        var ids = new List<string>();
        for (int i = 0; i < tabs.Count; i++)
        {
            var t = tabs[i];
            if (t.IsEditing && t.IsDirty && !t.IsSaving) ids.Add(t.Id);
        }
        if (ids.Count == 0) return false;

        IsSavingAll.Value = true;
        int saved = 0;
        int failed = 0;
        try
        {
            foreach (string id in ids)
            {
                if (_disposed) return false;
                var tab = TabById(id);
                if (tab is null || !tab.IsEditing || !tab.IsDirty || tab.IsSaving) continue;
                bool ok = await SaveTabCoreAsync(id, force: false, notify: false).ConfigureAwait(false);
                if (_disposed) return false;
                if (ok) saved++;
                else failed++;
            }
        }
        finally
        {
            if (!_disposed) IsSavingAll.Value = false;
        }
        SyncEditorDrafts(immediate: true);
        if (saved > 0 && failed == 0)
            ShowToast(FormatT("files.toast.savedAll", saved), "ok");
        else if (saved == 0 && failed > 0)
            ShowToast(FormatT("files.toast.saveAllFailed", failed), "warn");
        else if (saved > 0 && failed > 0)
            ShowToast(FormatT("files.toast.saveAllMixed", saved, failed), "warn");
        return failed == 0 && saved > 0;
    }

    /// <summary>冲突时重新加载磁盘版本：丢弃本地草稿并退出编辑，展示磁盘最新内容。</summary>
    public async Task<bool> ReloadConflictFromDiskAsync()
    {
        if (_disposed) return false;
        var tab = ActiveTab();
        if (tab is null || tab.Conflict is null || tab.IsSaving) return false;
        await ReloadTabAsync(tab.Id, exitEditing: true).ConfigureAwait(false);
        if (_disposed) return false;
        ShowToast(T("files.toast.reloaded"), "ok");
        return true;
    }

    /// <summary>冲突时继续编辑：仅关闭冲突提示，保留本地草稿。</summary>
    public void CancelConflict()
    {
        if (_disposed) return;
        var tab = ActiveTab();
        if (tab is null || tab.Conflict is null) return;
        var updated = tab with { Conflict = null };
        ReplaceTab(updated);
        HydrateActive();
    }

    async Task<bool> SaveActiveEditAsync(bool force)
    {
        if (_disposed) return false;
        var tab = ActiveTab();
        if (tab is null || !tab.IsEditing || tab.IsSaving) return false;
        return await SaveTabCoreAsync(tab.Id, force, notify: true).ConfigureAwait(false);
    }

    async Task<bool> SaveTabCoreAsync(string tabId, bool force, bool notify)
    {
        if (_disposed) return false;
        var tab = TabById(tabId);
        if (tab is null || !tab.IsEditing || tab.IsSaving) return false;
        var content = tab.Content;
        string path = tab.RelativePath;
        if (!CoreWorkspace.IsEditableContent(content))
        {
            string unsupported = T("files.err.saveUnsupported");
            if (notify)
            {
                FailTabSave(tab, unsupported, path);
            }
            else
            {
                ApplyTabFailure(tab, unsupported);
                RecordFileSaveDiagnostic(false, path, unsupported);
            }
            return false;
        }
        string draft = tab.Draft ?? string.Empty;
        string validation = CoreWorkspace.ValidateWriteText(draft);
        if (validation.Length > 0)
        {
            FailTabSave(tab, validation, path, notify);
            return false;
        }
        var host = _host;
        IWorkspaceOpsHost? ops = host as IWorkspaceOpsHost;
        IWorkspaceWriteHost? writer = host as IWorkspaceWriteHost;
        if (ops is null && writer is null)
        {
            FailTabSave(tab, T("files.err.saveHostUnsupported"), path, notify);
            return false;
        }

        string expectedVersion = tab.ContentVersion ?? string.Empty;
        var saving = tab with { IsSaving = true, SaveError = string.Empty };
        ReplaceTab(saving);
        if (string.Equals(ActiveTabId.Value, tab.Id, StringComparison.Ordinal))
            HydrateActive();
        try
        {
            string ws = Workspace.Value ?? string.Empty;
            if (ops is not null)
            {
                var result = await ops.WriteWorkspaceFileWithVersionAsync(ws, path, draft, expectedVersion, force, CancellationToken.None).ConfigureAwait(false);
                if (_disposed) return false;
                var current = TabById(tab.Id);
                if (result is null)
                {
                    string nullMessage = T("files.err.saveFailed");
                    if (current is not null) ApplyTabFailure(current, nullMessage);
                    if (notify) ShowToast(nullMessage, "warn");
                    RecordFileSaveDiagnostic(false, current?.RelativePath ?? path, nullMessage);
                    return false;
                }
                if (result.Conflict)
                {
                    string conflictMessage = string.IsNullOrWhiteSpace(result.Error) ? T("files.err.conflict") : result.Error;
                    if (current is not null)
                    {
                        var conflicted = current with
                        {
                            IsSaving = false,
                            SaveError = string.Empty,
                            Conflict = new FileConflictState(
                                current.RelativePath,
                                result.DiskContent ?? string.Empty,
                                result.DiskContentVersion ?? string.Empty,
                                result.DiskExists,
                                expectedVersion,
                                conflictMessage),
                        };
                        ReplaceTab(conflicted);
                        if (string.Equals(ActiveTabId.Value, conflicted.Id, StringComparison.Ordinal))
                            HydrateActive();
                    }
                    if (notify) ShowToast(conflictMessage, "warn");
                    RecordFileSaveDiagnostic(false, current?.RelativePath ?? path, conflictMessage);
                    return false;
                }
                if (!result.Ok)
                {
                    string message = string.IsNullOrWhiteSpace(result.Error) ? T("files.err.saveFailed") : result.Error;
                    if (current is not null) ApplyTabFailure(current, message);
                    if (notify) ShowToast(message, "warn");
                    RecordFileSaveDiagnostic(false, current?.RelativePath ?? path, message);
                    return false;
                }
                return ApplySaveSuccess(tab.Id, draft, result.RelativePath, result.SizeBytes, result.ContentVersion, path, notify);
            }
            else
            {
                var result = await writer!.WriteWorkspaceFileAsync(ws, path, draft, CancellationToken.None).ConfigureAwait(false);
                if (_disposed) return false;
                var current = TabById(tab.Id);
                if (result is null || !result.Ok)
                {
                    string message = result is null || string.IsNullOrWhiteSpace(result.Error) ? T("files.err.saveFailed") : result.Error;
                    if (current is not null) ApplyTabFailure(current, message);
                    if (notify) ShowToast(message, "warn");
                    RecordFileSaveDiagnostic(false, current?.RelativePath ?? path, message);
                    return false;
                }
                return ApplySaveSuccess(tab.Id, draft, result.RelativePath, result.SizeBytes, result.ContentVersion, path, notify);
            }
        }
        catch (Exception ex)
        {
            if (_disposed) return false;
            string message = FormatT("files.err.saveFailedDetail", string.IsNullOrWhiteSpace(ex.Message) ? T("files.err.unknown") : ex.Message);
            var current = TabById(tab.Id);
            if (current is not null) ApplyTabFailure(current, message);
            if (notify) ShowToast(message, "warn");
            RecordFileSaveDiagnostic(false, current?.RelativePath ?? path, message);
            return false;
        }
    }

    void ApplyTabFailure(OpenFileTab tab, string message)
    {
        var failed = tab with { IsSaving = false, SaveError = message };
        ReplaceTab(failed);
        if (string.Equals(ActiveTabId.Value, failed.Id, StringComparison.Ordinal))
            HydrateActive();
    }

    void FailTabSave(OpenFileTab tab, string message, string path, bool notify = true)
    {
        ApplyTabFailure(tab, message);
        if (notify) ShowToast(message, "warn");
        RecordFileSaveDiagnostic(false, path, message);
    }

    bool ApplySaveSuccess(string tabId, string draft, string? resultPath, long resultSize, string? resultVersion, string fallbackPath, bool notify = true)
    {
        var tab = TabById(tabId);
        if (tab is null) return true;
        string savedPath = CoreWorkspace.ToDisplayPath(string.IsNullOrWhiteSpace(resultPath) ? fallbackPath : resultPath);
        if (savedPath.Length == 0) savedPath = fallbackPath;
        long size = resultSize > 0 ? resultSize : Encoding.UTF8.GetByteCount(draft);
        string version = !string.IsNullOrWhiteSpace(resultVersion) ? resultVersion! : CoreWorkspace.ComputeContentVersion(draft);
        var updatedContent = tab.Content is { } existing
            ? existing with
            {
                RelativePath = savedPath,
                Language = CoreWorkspace.LanguageFor(savedPath),
                Text = draft,
                SizeBytes = size,
                IsTruncated = false,
                IsBinary = false,
                Error = string.Empty,
            }
            : CoreWorkspace.CreateContent(savedPath, Encoding.UTF8.GetBytes(draft));
        updatedContent = updatedContent with { IsBinary = false };
        var updated = tab with
        {
            RelativePath = savedPath,
            Content = updatedContent,
            SavedText = draft,
            Draft = draft,
            ContentVersion = version,
            IsEditing = true,
            IsSaving = false,
            SaveError = string.Empty,
            Conflict = null,
            RestoredDraft = false,
        };
        ReplaceTab(updated);
        UpdateFileSizeInList(savedPath, size);
        if (string.Equals(ActiveTabId.Value, tabId, StringComparison.Ordinal))
            HydrateActive();
        SyncEditorDrafts(immediate: true);
        if (notify) ShowToast(FormatT("files.toast.saved", savedPath), "ok");
        RecordFileSaveDiagnostic(true, savedPath, null);
        return true;
    }

    /// <summary>确认放弃未保存修改并打开之前请求切换的文件（原标签转为干净状态并保留在标签栏）。</summary>
    public async Task DiscardPendingAndOpenAsync()
    {
        if (_disposed) return;
        string target = PendingFilePath.Value;
        PendingFilePath.Value = string.Empty;
        if (target.Length == 0) return;
        var tab = ActiveTab();
        if (tab is not null && (tab.IsEditing || tab.IsDirty || tab.Conflict is not null))
        {
            var updated = tab with { IsEditing = false, Draft = string.Empty, SaveError = string.Empty, Conflict = null, RestoredDraft = false };
            RemoveEditorHistory(tab.Id);
            ReplaceTab(updated);
            HydrateActive();
            SyncEditorDrafts(immediate: true);
        }
        var existing = TabByPath(target);
        if (existing is not null)
        {
            ActivateTab(existing.Id);
            return;
        }
        await OpenNewTabAsync(target, startEditing: false).ConfigureAwait(false);
    }

    /// <summary>继续编辑，取消待切换文件的提示。</summary>
    public void CancelPendingOpen()
    {
        if (_disposed) return;
        PendingFilePath.Value = string.Empty;
    }

    // ---------------------------------------------------------------- 文件操作（新建 / 重命名 / 删除）

    /// <summary>当前宿主不支持文件操作时的统一提示入口。</summary>
    public void ReportWorkspaceOpsUnsupported()
    {
        if (_disposed) return;
        string message = T("files.err.hostUnsupported");
        FileOpError.Value = message;
        ShowToast(message, "warn");
    }

    /// <summary>清空文件操作错误提示（打开内联表单时调用）。</summary>
    public void ClearFileOpError()
    {
        if (_disposed) return;
        FileOpError.Value = string.Empty;
    }

    /// <summary>在当前工作区新建文本文件（UTF-8 无 BOM，默认空内容），成功后加入列表并打开编辑标签。</summary>
    public async Task<bool> CreateWorkspaceFileAsync(string relativePath, string? content = null)
    {
        if (_disposed) return false;
        if (FileOpBusy.Value) return false;
        FileOpError.Value = string.Empty;
        if (_host is not IWorkspaceOpsHost ops)
        {
            ReportWorkspaceOpsUnsupported();
            return false;
        }
        string ws = Workspace.Value ?? string.Empty;
        string pathError = WorkspaceOperations.ValidateNewFilePath(ws, relativePath, out string display, out _);
        if (pathError.Length > 0)
        {
            FailFileOp(pathError);
            return false;
        }
        if (PathExistsInList(display))
        {
            FailFileOp(FormatT("files.err.exists", display));
            return false;
        }
        string text = content ?? string.Empty;
        string textError = CoreWorkspace.ValidateWriteText(text);
        if (textError.Length > 0)
        {
            FailFileOp(textError);
            return false;
        }
        FileOpBusy.Value = true;
        try
        {
            var result = await ops.CreateWorkspaceFileAsync(ws, display, text, CancellationToken.None).ConfigureAwait(false);
            if (_disposed) return false;
            if (result is null || !result.Ok)
            {
                FailFileOp(result is null || string.IsNullOrWhiteSpace(result.Error) ? T("files.err.createFailed") : result.Error);
                return false;
            }
            string created = CoreWorkspace.ToDisplayPath(result.RelativePath.Length > 0 ? result.RelativePath : display);
            if (created.Length == 0) created = display;
            long size = result.SizeBytes > 0 ? result.SizeBytes : Encoding.UTF8.GetByteCount(text);
            InsertFileEntry(created, size);
            RevealFileInTree(created);
            FileOpError.Value = string.Empty;
            ShowToast(FormatT("files.toast.created", created), "ok");
            await OpenNewTabAsync(created, startEditing: true).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            if (_disposed) return false;
            FailFileOp(FormatT("files.err.createFailedDetail", string.IsNullOrWhiteSpace(ex.Message) ? T("files.err.unknown") : ex.Message));
            return false;
        }
        finally
        {
            if (!_disposed) FileOpBusy.Value = false;
        }
    }

    /// <summary>重命名工作区文件：拒绝覆盖已存在目标；同步更新文件列表与已打开标签路径，保留草稿。</summary>
    public async Task<bool> RenameWorkspaceFileAsync(string oldPath, string newPath)
    {
        if (_disposed) return false;
        if (FileOpBusy.Value) return false;
        FileOpError.Value = string.Empty;
        if (_host is not IWorkspaceOpsHost ops)
        {
            ReportWorkspaceOpsUnsupported();
            return false;
        }
        string ws = Workspace.Value ?? string.Empty;
        string pathError = WorkspaceOperations.ValidateRenamePath(ws, oldPath, newPath, out string oldDisplay, out string newDisplay, out _, out _);
        if (pathError.Length > 0)
        {
            FailFileOp(pathError);
            return false;
        }
        if (OpenFileTabs.Value.Any(t => t.IsSaving && PathEquals(t.RelativePath, oldDisplay)))
        {
            FailFileOp(T("files.err.saving"));
            return false;
        }
        if (PathExistsInList(newDisplay)
            || OpenFileTabs.Value.Any(t => PathEquals(t.RelativePath, newDisplay)))
        {
            FailFileOp(FormatT("files.err.targetExists", newDisplay));
            return false;
        }
        FileOpBusy.Value = true;
        try
        {
            var result = await ops.RenameWorkspaceFileAsync(ws, oldDisplay, newDisplay, CancellationToken.None).ConfigureAwait(false);
            if (_disposed) return false;
            if (result is null || !result.Ok)
            {
                FailFileOp(result is null || string.IsNullOrWhiteSpace(result.Error) ? T("files.err.renameFailed") : result.Error);
                return false;
            }
            string renamed = CoreWorkspace.ToDisplayPath(!string.IsNullOrEmpty(result.RelativePath) ? result.RelativePath : newDisplay);
            if (renamed.Length == 0) renamed = newDisplay;
            string previous = CoreWorkspace.ToDisplayPath(!string.IsNullOrEmpty(result.OldRelativePath) ? result.OldRelativePath : oldDisplay);
            if (previous.Length == 0) previous = oldDisplay;
            RenameFileEntry(previous, renamed);
            RenameTabsForPath(previous, renamed);
            RevealFileInTree(renamed);
            PendingFilePath.Value = string.Empty;
            FileOpError.Value = string.Empty;
            ShowToast(FormatT("files.toast.renamed", renamed), "ok");
            return true;
        }
        catch (Exception ex)
        {
            if (_disposed) return false;
            FailFileOp(FormatT("files.err.renameFailedDetail", string.IsNullOrWhiteSpace(ex.Message) ? T("files.err.unknown") : ex.Message));
            return false;
        }
        finally
        {
            if (!_disposed) FileOpBusy.Value = false;
        }
    }

    /// <summary>删除工作区内的单个文件：移除列表项并关闭引用它的标签（活动标签被删则切换到相邻标签）。</summary>
    public async Task<bool> DeleteWorkspaceFileAsync(string relativePath)
    {
        if (_disposed) return false;
        if (FileOpBusy.Value) return false;
        FileOpError.Value = string.Empty;
        if (_host is not IWorkspaceOpsHost ops)
        {
            ReportWorkspaceOpsUnsupported();
            return false;
        }
        string ws = Workspace.Value ?? string.Empty;
        string pathError = WorkspaceOperations.ValidateDeletePath(ws, relativePath, out string display, out _);
        if (pathError.Length > 0)
        {
            FailFileOp(pathError);
            return false;
        }
        if (OpenFileTabs.Value.Any(t => t.IsSaving && PathEquals(t.RelativePath, display)))
        {
            FailFileOp(T("files.err.saving"));
            return false;
        }
        FileOpBusy.Value = true;
        try
        {
            var result = await ops.DeleteWorkspaceFileAsync(ws, display, CancellationToken.None).ConfigureAwait(false);
            if (_disposed) return false;
            if (result is null || !result.Ok)
            {
                FailFileOp(result is null || string.IsNullOrWhiteSpace(result.Error) ? T("files.err.deleteFailed") : result.Error);
                return false;
            }
            string deleted = CoreWorkspace.ToDisplayPath(!string.IsNullOrEmpty(result.RelativePath) ? result.RelativePath : display);
            if (deleted.Length == 0) deleted = display;
            RemoveFileEntry(deleted);
            CloseTabsForPath(deleted);
            PendingFilePath.Value = string.Empty;
            FileOpError.Value = string.Empty;
            ShowToast(FormatT("files.toast.deleted", deleted), "ok");
            return true;
        }
        catch (Exception ex)
        {
            if (_disposed) return false;
            FailFileOp(FormatT("files.err.deleteFailedDetail", string.IsNullOrWhiteSpace(ex.Message) ? T("files.err.unknown") : ex.Message));
            return false;
        }
        finally
        {
            if (!_disposed) FileOpBusy.Value = false;
        }
    }

    // ---------------------------------------------------------------- 文件夹级操作（v2.4 目录树）

    /// <summary>当前宿主不支持文件夹级操作时的统一提示入口。</summary>
    public void ReportWorkspaceFolderOpsUnsupported()
    {
        if (_disposed) return;
        string message = T("files.err.folderHostUnsupported");
        FileOpError.Value = message;
        ShowToast(message, "warn");
    }

    /// <summary>在当前工作区新建目录（默认父目录由调用方拼好路径）；成功后加入目录树并展开、选中。</summary>
    public async Task<bool> CreateWorkspaceFolderAsync(string relativePath)
    {
        if (_disposed) return false;
        if (FileOpBusy.Value) return false;
        FileOpError.Value = string.Empty;
        if (_host is not IWorkspaceFolderOpsHost ops)
        {
            ReportWorkspaceFolderOpsUnsupported();
            return false;
        }
        string ws = Workspace.Value ?? string.Empty;
        string pathError = WorkspaceOperations.ValidateNewFolderPath(ws, relativePath, out string display, out _);
        if (pathError.Length > 0)
        {
            FailFileOp(pathError);
            return false;
        }
        if (PathExistsInList(display) || OpenFileTabs.Value.Any(t => WorkspaceOperations.IsPathWithinOrEqual(t.RelativePath, display)))
        {
            FailFileOp(FormatT("files.err.folderExists", display));
            return false;
        }
        FileOpBusy.Value = true;
        try
        {
            var result = await ops.CreateWorkspaceFolderAsync(ws, display, CancellationToken.None).ConfigureAwait(false);
            if (_disposed) return false;
            if (result is null || !result.Ok)
            {
                FailFileOp(result is null || string.IsNullOrWhiteSpace(result.Error) ? T("files.err.createFolderFailed") : result.Error);
                return false;
            }
            string created = CoreWorkspace.ToDisplayPath(!string.IsNullOrEmpty(result.RelativePath) ? result.RelativePath : display);
            if (created.Length == 0) created = display;
            AddCreatedFolderChain(created);
            InsertDirectoryEntry(created);
            ExpandFolderChain(created, includeSelf: true);
            SelectedFolderPath.Value = created;
            FileOpError.Value = string.Empty;
            ShowToast(FormatT("files.toast.folderCreated", created), "ok");
            return true;
        }
        catch (Exception ex)
        {
            if (_disposed) return false;
            FailFileOp(FormatT("files.err.createFolderFailedDetail", string.IsNullOrWhiteSpace(ex.Message) ? T("files.err.unknown") : ex.Message));
            return false;
        }
        finally
        {
            if (!_disposed) FileOpBusy.Value = false;
        }
    }

    /// <summary>重命名 / 移动工作区目录：同步更新其下所有文件项、打开标签路径、选中目录与展开状态。</summary>
    public async Task<bool> RenameWorkspaceFolderAsync(string oldPath, string newPath)
    {
        if (_disposed) return false;
        if (FileOpBusy.Value) return false;
        FileOpError.Value = string.Empty;
        if (_host is not IWorkspaceFolderOpsHost ops)
        {
            ReportWorkspaceFolderOpsUnsupported();
            return false;
        }
        string ws = Workspace.Value ?? string.Empty;
        string pathError = WorkspaceOperations.ValidateFolderRenamePath(
            ws, oldPath, newPath, out string oldDisplay, out string newDisplay, out _, out _);
        if (pathError.Length > 0)
        {
            FailFileOp(pathError);
            return false;
        }
        if (OpenFileTabs.Value.Any(t => t.IsSaving && WorkspaceOperations.IsPathWithinOrEqual(t.RelativePath, oldDisplay)))
        {
            FailFileOp(T("files.err.saving"));
            return false;
        }
        if (PathExistsInList(newDisplay)
            || OpenFileTabs.Value.Any(t => WorkspaceOperations.IsPathWithinOrEqual(t.RelativePath, newDisplay)))
        {
            FailFileOp(FormatT("files.err.targetExists", newDisplay));
            return false;
        }
        FileOpBusy.Value = true;
        try
        {
            var result = await ops.RenameWorkspaceFolderAsync(ws, oldDisplay, newDisplay, CancellationToken.None).ConfigureAwait(false);
            if (_disposed) return false;
            if (result is null || !result.Ok)
            {
                FailFileOp(result is null || string.IsNullOrWhiteSpace(result.Error) ? T("files.err.renameFolderFailed") : result.Error);
                return false;
            }
            string renamed = CoreWorkspace.ToDisplayPath(!string.IsNullOrEmpty(result.RelativePath) ? result.RelativePath : newDisplay);
            if (renamed.Length == 0) renamed = newDisplay;
            string previous = CoreWorkspace.ToDisplayPath(!string.IsNullOrEmpty(result.OldRelativePath) ? result.OldRelativePath : oldDisplay);
            if (previous.Length == 0) previous = oldDisplay;
            RenameEntriesForPrefix(previous, renamed);
            RemapFolderPrefixSets(previous, renamed);
            ExpandFolderChain(renamed, includeSelf: true);
            RenameTabsForPathPrefix(previous, renamed);
            string selected = SelectedFolderPath.Value;
            if (selected.Length > 0 && WorkspaceOperations.IsPathWithinOrEqual(selected, previous))
                SelectedFolderPath.Value = WorkspaceOperations.ReplacePathPrefix(selected, previous, renamed);
            PendingFilePath.Value = string.Empty;
            FileOpError.Value = string.Empty;
            ShowToast(FormatT("files.toast.folderRenamed", renamed), "ok");
            return true;
        }
        catch (Exception ex)
        {
            if (_disposed) return false;
            FailFileOp(FormatT("files.err.renameFolderFailedDetail", string.IsNullOrWhiteSpace(ex.Message) ? T("files.err.unknown") : ex.Message));
            return false;
        }
        finally
        {
            if (!_disposed) FileOpBusy.Value = false;
        }
    }

    /// <summary>
    /// 递归删除工作区目录：移除其下所有文件项、关闭引用它们的标签（活动标签被删则切换 / 清空并提示），
    /// 清理选中目录与展开状态。确认由界面在调用前完成。
    /// </summary>
    public async Task<bool> DeleteWorkspaceFolderAsync(string relativePath)
    {
        if (_disposed) return false;
        if (FileOpBusy.Value) return false;
        FileOpError.Value = string.Empty;
        if (_host is not IWorkspaceFolderOpsHost ops)
        {
            ReportWorkspaceFolderOpsUnsupported();
            return false;
        }
        string ws = Workspace.Value ?? string.Empty;
        string pathError = WorkspaceOperations.ValidateDeleteFolderPath(ws, relativePath, out string display, out _);
        if (pathError.Length > 0)
        {
            FailFileOp(pathError);
            return false;
        }
        if (OpenFileTabs.Value.Any(t => t.IsSaving && WorkspaceOperations.IsPathWithinOrEqual(t.RelativePath, display)))
        {
            FailFileOp(T("files.err.saving"));
            return false;
        }
        FileOpBusy.Value = true;
        try
        {
            var result = await ops.DeleteWorkspaceFolderAsync(ws, display, CancellationToken.None).ConfigureAwait(false);
            if (_disposed) return false;
            if (result is null || !result.Ok)
            {
                FailFileOp(result is null || string.IsNullOrWhiteSpace(result.Error) ? T("files.err.deleteFolderFailed") : result.Error);
                return false;
            }
            string deleted = CoreWorkspace.ToDisplayPath(!string.IsNullOrEmpty(result.RelativePath) ? result.RelativePath : display);
            if (deleted.Length == 0) deleted = display;
            RemoveEntriesForPrefix(deleted);
            _createdFolders.RemoveWhere(f => WorkspaceOperations.IsPathWithinOrEqual(f, deleted));
            _expandedFolderSet.RemoveWhere(p => WorkspaceOperations.IsPathWithinOrEqual(p, deleted));
            _knownFolderSet.RemoveWhere(p => WorkspaceOperations.IsPathWithinOrEqual(p, deleted));
            if (WorkspaceOperations.IsPathWithinOrEqual(SelectedFolderPath.Value, deleted))
                SelectedFolderPath.Value = string.Empty;
            PruneFolderTreeState();
            int closedTabs = CloseTabsForPrefix(deleted);
            PendingFilePath.Value = string.Empty;
            FileOpError.Value = string.Empty;
            ShowToast(closedTabs > 0
                ? FormatT("files.toast.folderDeletedTabs", deleted, closedTabs)
                : FormatT("files.toast.folderDeleted", deleted), "ok");
            return true;
        }
        catch (Exception ex)
        {
            if (_disposed) return false;
            FailFileOp(FormatT("files.err.deleteFolderFailedDetail", string.IsNullOrWhiteSpace(ex.Message) ? T("files.err.unknown") : ex.Message));
            return false;
        }
        finally
        {
            if (!_disposed) FileOpBusy.Value = false;
        }
    }

    /// <summary>把工作区文件移动到目标目录（targetFolder 为空表示根目录）；保留标签草稿并同步路径。</summary>
    public async Task<bool> MoveWorkspaceFileAsync(string relativePath, string targetFolder)
    {
        if (_disposed) return false;
        if (FileOpBusy.Value) return false;
        FileOpError.Value = string.Empty;
        if (_host is not IWorkspaceFolderOpsHost ops)
        {
            ReportWorkspaceFolderOpsUnsupported();
            return false;
        }
        string ws = Workspace.Value ?? string.Empty;
        string pathError = WorkspaceOperations.ValidateMoveFilePath(
            ws, relativePath, targetFolder, out string fileDisplay, out string folderDisplay, out _, out _);
        if (pathError.Length > 0)
        {
            FailFileOp(pathError);
            return false;
        }
        string fileName = fileDisplay.Contains('/') ? fileDisplay[(fileDisplay.LastIndexOf('/') + 1)..] : fileDisplay;
        string destination = folderDisplay.Length == 0 ? fileName : folderDisplay + "/" + fileName;
        if (PathEquals(WorkspaceOperations.ParentDisplayPath(fileDisplay), folderDisplay))
        {
            FailFileOp(T("files.err.fileAlreadyInFolder"));
            return false;
        }
        if (OpenFileTabs.Value.Any(t => t.IsSaving && PathEquals(t.RelativePath, fileDisplay)))
        {
            FailFileOp(T("files.err.saving"));
            return false;
        }
        if (PathExistsInList(destination) || OpenFileTabs.Value.Any(t => PathEquals(t.RelativePath, destination)))
        {
            FailFileOp(FormatT("files.err.targetExists", destination));
            return false;
        }
        FileOpBusy.Value = true;
        try
        {
            var result = await ops.MoveWorkspaceFileAsync(ws, fileDisplay, folderDisplay, CancellationToken.None).ConfigureAwait(false);
            if (_disposed) return false;
            if (result is null || !result.Ok)
            {
                FailFileOp(result is null || string.IsNullOrWhiteSpace(result.Error) ? T("files.err.moveFileFailed") : result.Error);
                return false;
            }
            string moved = CoreWorkspace.ToDisplayPath(!string.IsNullOrEmpty(result.RelativePath) ? result.RelativePath : destination);
            if (moved.Length == 0) moved = destination;
            string previous = CoreWorkspace.ToDisplayPath(!string.IsNullOrEmpty(result.OldRelativePath) ? result.OldRelativePath : fileDisplay);
            if (previous.Length == 0) previous = fileDisplay;
            RenameFileEntry(previous, moved);
            RenameTabsForPath(previous, moved);
            RevealFileInTree(moved);
            SelectedFolderPath.Value = folderDisplay;
            PendingFilePath.Value = string.Empty;
            FileOpError.Value = string.Empty;
            ShowToast(FormatT("files.toast.fileMoved", moved), "ok");
            return true;
        }
        catch (Exception ex)
        {
            if (_disposed) return false;
            FailFileOp(FormatT("files.err.moveFileFailedDetail", string.IsNullOrWhiteSpace(ex.Message) ? T("files.err.unknown") : ex.Message));
            return false;
        }
        finally
        {
            if (!_disposed) FileOpBusy.Value = false;
        }
    }

    /// <summary>把工作区文件夹移动到目标目录（targetFolder 为空表示根目录）；保留标签草稿与会话状态并同步路径。</summary>
    public async Task<bool> MoveWorkspaceFolderAsync(string relativePath, string targetFolder)
    {
        if (_disposed) return false;
        if (FileOpBusy.Value) return false;
        FileOpError.Value = string.Empty;
        if (_host is not IWorkspaceFolderOpsHost ops)
        {
            ReportWorkspaceFolderOpsUnsupported();
            return false;
        }
        string ws = Workspace.Value ?? string.Empty;
        string pathError = WorkspaceOperations.ValidateMoveFolderPath(
            ws,
            relativePath,
            targetFolder,
            out string folderDisplay,
            out string targetDisplay,
            out _,
            out string destinationDisplay,
            out _);
        if (pathError.Length > 0)
        {
            FailFileOp(pathError);
            return false;
        }
        if (OpenFileTabs.Value.Any(t => t.IsSaving && WorkspaceOperations.IsPathWithinOrEqual(t.RelativePath, folderDisplay)))
        {
            FailFileOp(T("files.err.saving"));
            return false;
        }
        if (PathExistsInList(destinationDisplay)
            || OpenFileTabs.Value.Any(t => WorkspaceOperations.IsPathWithinOrEqual(t.RelativePath, destinationDisplay)))
        {
            FailFileOp(FormatT("files.err.targetExists", destinationDisplay));
            return false;
        }
        FileOpBusy.Value = true;
        try
        {
            var result = await ops.MoveWorkspaceFolderAsync(ws, folderDisplay, targetDisplay, CancellationToken.None).ConfigureAwait(false);
            if (_disposed) return false;
            if (result is null || !result.Ok)
            {
                FailFileOp(result is null || string.IsNullOrWhiteSpace(result.Error) ? T("files.err.moveFolderFailed") : result.Error);
                return false;
            }
            string moved = CoreWorkspace.ToDisplayPath(!string.IsNullOrEmpty(result.RelativePath) ? result.RelativePath : destinationDisplay);
            if (moved.Length == 0) moved = destinationDisplay;
            string previous = CoreWorkspace.ToDisplayPath(!string.IsNullOrEmpty(result.OldRelativePath) ? result.OldRelativePath : folderDisplay);
            if (previous.Length == 0) previous = folderDisplay;
            // 仅在宿主成功后一次性更新本地树与标签，失败 / 冲突时不存在半更新状态。
            RenameEntriesForPrefix(previous, moved);
            RemapFolderPrefixSets(previous, moved);
            ExpandFolderChain(moved, includeSelf: true);
            RenameTabsForPathPrefix(previous, moved);
            SelectedFolderPath.Value = moved;
            PendingFilePath.Value = string.Empty;
            FileOpError.Value = string.Empty;
            ShowToast(FormatT("files.toast.folderMoved", moved), "ok");
            return true;
        }
        catch (Exception ex)
        {
            if (_disposed) return false;
            FailFileOp(FormatT("files.err.moveFolderFailedDetail", string.IsNullOrWhiteSpace(ex.Message) ? T("files.err.unknown") : ex.Message));
            return false;
        }
        finally
        {
            if (!_disposed) FileOpBusy.Value = false;
        }
    }

    void AddCreatedFolderChain(string folder)
    {
        string current = CoreWorkspace.ToDisplayPath(folder);
        while (current.Length > 0)
        {
            _createdFolders.Add(current);
            current = WorkspaceOperations.ParentDisplayPath(current);
        }
    }

    void InsertDirectoryEntry(string relativePath)
    {
        string path = CoreWorkspace.ToDisplayPath(relativePath);
        if (path.Length == 0) return;
        var list = WorkspaceFiles.Value;
        for (int i = 0; i < list.Count; i++)
        {
            if (PathEquals(list[i].RelativePath, path))
            {
                if (list[i].IsDirectory) return;
                return;
            }
        }
        string name = path.Contains('/') ? path[(path.LastIndexOf('/') + 1)..] : path;
        var copy = new List<WorkspaceFileEntry>(list.Count + 1);
        copy.AddRange(list);
        copy.Add(new WorkspaceFileEntry(path, name, true, 0, null));
        copy.Sort(CompareFileEntries);
        WorkspaceFiles.Value = copy;
        InvalidateFileTreeCache();
    }

    void RenameEntriesForPrefix(string oldPrefix, string newPrefix)
    {
        var list = WorkspaceFiles.Value;
        var copy = new List<WorkspaceFileEntry>(list.Count);
        bool changed = false;
        for (int i = 0; i < list.Count; i++)
        {
            var entry = list[i];
            if (!WorkspaceOperations.IsPathWithinOrEqual(entry.RelativePath, oldPrefix))
            {
                copy.Add(entry);
                continue;
            }
            string nextPath = WorkspaceOperations.ReplacePathPrefix(entry.RelativePath, oldPrefix, newPrefix);
            string name = nextPath.Contains('/') ? nextPath[(nextPath.LastIndexOf('/') + 1)..] : nextPath;
            copy.Add(entry with
            {
                RelativePath = nextPath,
                Name = name,
                Language = entry.IsDirectory ? entry.Language : CoreWorkspace.LanguageFor(nextPath),
            });
            changed = true;
        }
        if (!changed) return;
        copy.Sort(CompareFileEntries);
        WorkspaceFiles.Value = copy;
        InvalidateFileTreeCache();
    }

    void RemapFolderPrefixSets(string oldPrefix, string newPrefix)
    {
        void Remap(HashSet<string> set)
        {
            if (set.Count == 0) return;
            var mapped = new List<string>(set.Count);
            foreach (string item in set)
                mapped.Add(WorkspaceOperations.ReplacePathPrefix(item, oldPrefix, newPrefix));
            set.Clear();
            foreach (string item in mapped)
                if (item.Length > 0) set.Add(item);
        }
        Remap(_createdFolders);
        Remap(_knownFolderSet);
        Remap(_expandedFolderSet);
        PublishExpandedFolders();
    }

    void RemoveEntriesForPrefix(string prefix)
    {
        var list = WorkspaceFiles.Value;
        var copy = new List<WorkspaceFileEntry>(list.Count);
        bool removed = false;
        for (int i = 0; i < list.Count; i++)
        {
            if (WorkspaceOperations.IsPathWithinOrEqual(list[i].RelativePath, prefix))
            {
                removed = true;
                continue;
            }
            copy.Add(list[i]);
        }
        if (removed)
        {
            WorkspaceFiles.Value = copy;
            InvalidateFileTreeCache();
        }
    }

    void RenameTabsForPathPrefix(string oldPrefix, string newPrefix)
    {
        var tabs = OpenFileTabs.Value;
        var copy = new List<OpenFileTab>(tabs.Count);
        bool changed = false;
        bool activeChanged = false;
        for (int i = 0; i < tabs.Count; i++)
        {
            var t = tabs[i];
            if (!WorkspaceOperations.IsPathWithinOrEqual(t.RelativePath, oldPrefix))
            {
                copy.Add(t);
                continue;
            }
            changed = true;
            string nextPath = WorkspaceOperations.ReplacePathPrefix(t.RelativePath, oldPrefix, newPrefix);
            bool isActive = string.Equals(t.Id, ActiveTabId.Value, StringComparison.Ordinal);
            if (isActive) activeChanged = true;
            WorkspaceFileContent? content = t.Content;
            if (content is not null)
            {
                content = content with
                {
                    RelativePath = nextPath,
                    Language = CoreWorkspace.LanguageFor(nextPath),
                };
            }
            copy.Add(t with
            {
                RelativePath = nextPath,
                Content = content,
                Conflict = null,
                SaveError = string.Empty,
            });
        }
        if (changed)
        {
            OpenFileTabs.Value = copy;
            if (activeChanged) HydrateActive(reloadImage: true);
            SyncEditorDrafts(immediate: true);
        }
    }

    int CloseTabsForPrefix(string prefix) =>
        CloseTabsWhere(t => WorkspaceOperations.IsPathWithinOrEqual(t.RelativePath, prefix));

    void FailFileOp(string message)
    {
        FileOpError.Value = message;
        ShowToast(message, "warn");
    }

    void InsertFileEntry(string relativePath, long size)
    {
        string path = CoreWorkspace.ToDisplayPath(relativePath);
        if (path.Length == 0) return;
        var list = WorkspaceFiles.Value;
        for (int i = 0; i < list.Count; i++)
        {
            if (!list[i].IsDirectory && PathEquals(list[i].RelativePath, path))
            {
                UpdateFileSizeInList(path, size);
                return;
            }
        }
        string name = path.Contains('/') ? path[(path.LastIndexOf('/') + 1)..] : path;
        var entry = new WorkspaceFileEntry(path, name, false, size, CoreWorkspace.LanguageFor(path));
        var copy = new List<WorkspaceFileEntry>(list.Count + 1);
        copy.AddRange(list);
        copy.Add(entry);
        copy.Sort(CompareFileEntries);
        WorkspaceFiles.Value = copy;
        InvalidateFileTreeCache();
    }

    void RenameFileEntry(string oldPath, string newPath)
    {
        var list = WorkspaceFiles.Value;
        int index = -1;
        for (int i = 0; i < list.Count; i++)
        {
            if (!list[i].IsDirectory && PathEquals(list[i].RelativePath, oldPath))
            {
                index = i;
                break;
            }
        }
        if (index < 0)
        {
            InsertFileEntry(newPath, 0);
            return;
        }
        string name = newPath.Contains('/') ? newPath[(newPath.LastIndexOf('/') + 1)..] : newPath;
        var copy = new List<WorkspaceFileEntry>(list);
        copy[index] = copy[index] with { RelativePath = newPath, Name = name, Language = CoreWorkspace.LanguageFor(newPath) };
        copy.Sort(CompareFileEntries);
        WorkspaceFiles.Value = copy;
        InvalidateFileTreeCache();
    }

    static int CompareFileEntries(WorkspaceFileEntry a, WorkspaceFileEntry b)
    {
        int c = string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase);
        return c != 0 ? c : string.CompareOrdinal(a.RelativePath, b.RelativePath);
    }

    void RemoveFileEntry(string relativePath)
    {
        var list = WorkspaceFiles.Value;
        var copy = new List<WorkspaceFileEntry>(list.Count);
        bool removed = false;
        for (int i = 0; i < list.Count; i++)
        {
            if (!list[i].IsDirectory && PathEquals(list[i].RelativePath, relativePath))
            {
                removed = true;
                continue;
            }
            copy.Add(list[i]);
        }
        if (removed)
        {
            WorkspaceFiles.Value = copy;
            InvalidateFileTreeCache();
        }
    }

    void RenameTabsForPath(string oldPath, string newPath)
    {
        var tabs = OpenFileTabs.Value;
        var copy = new List<OpenFileTab>(tabs.Count);
        bool changed = false;
        bool activeChanged = false;
        for (int i = 0; i < tabs.Count; i++)
        {
            var t = tabs[i];
            if (!PathEquals(t.RelativePath, oldPath))
            {
                copy.Add(t);
                continue;
            }
            changed = true;
            bool isActive = string.Equals(t.Id, ActiveTabId.Value, StringComparison.Ordinal);
            if (isActive) activeChanged = true;
            WorkspaceFileContent? content = t.Content;
            if (content is not null)
            {
                content = content with
                {
                    RelativePath = newPath,
                    Language = CoreWorkspace.LanguageFor(newPath),
                };
            }
            copy.Add(t with
            {
                RelativePath = newPath,
                Content = content,
                Conflict = null,
                SaveError = string.Empty,
            });
        }
        if (changed)
        {
            OpenFileTabs.Value = copy;
            if (activeChanged) HydrateActive(reloadImage: true);
            SyncEditorDrafts(immediate: true);
        }
    }

    void CloseTabsForPath(string relativePath) => _ = CloseTabsWhere(t => PathEquals(t.RelativePath, relativePath));

    int CloseTabsWhere(Func<OpenFileTab, bool> match)
    {
        var tabs = OpenFileTabs.Value;
        var kept = new List<OpenFileTab>(tabs.Count);
        int removedActiveIndex = -1;
        int removedCount = 0;
        for (int i = 0; i < tabs.Count; i++)
        {
            var t = tabs[i];
            if (match(t))
            {
                removedCount++;
                RemoveEditorHistory(t.Id);
                if (string.Equals(t.Id, ActiveTabId.Value, StringComparison.Ordinal))
                    removedActiveIndex = kept.Count;
                continue;
            }
            kept.Add(t);
        }
        if (removedCount == 0) return 0;
        OpenFileTabs.Value = kept;
        if (PendingCloseTabId.Value.Length > 0 && !kept.Any(t => string.Equals(t.Id, PendingCloseTabId.Value, StringComparison.Ordinal)))
            PendingCloseTabId.Value = string.Empty;
        if (removedActiveIndex >= 0)
        {
            if (kept.Count == 0)
            {
                ActiveTabId.Value = string.Empty;
                HydrateActive(reloadImage: true);
            }
            else
            {
                ActivateTab(kept[Math.Min(removedActiveIndex, kept.Count - 1)].Id, reloadImage: true);
            }
        }
        SyncEditorDrafts(immediate: true);
        return removedCount;
    }

    void UpdateFileSizeInList(string relativePath, long size)
    {
        var list = WorkspaceFiles.Value;
        int index = -1;
        for (int i = 0; i < list.Count; i++)
        {
            if (!list[i].IsDirectory && string.Equals(list[i].RelativePath, relativePath, StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                break;
            }
        }
        if (index < 0 || list[index].SizeBytes == size) return;
        var copy = new List<WorkspaceFileEntry>(list);
        copy[index] = copy[index] with { SizeBytes = size };
        WorkspaceFiles.Value = copy;
        InvalidateFileTreeCache();
    }

    // ---------------------------------------------------------------- 图片预览

    int ResetImagePreview()
    {
        _imagePreviewSeq++;
        PreviewImageDataUrl.Value = string.Empty;
        PreviewImageBytes.Value = Array.Empty<byte>();
        ImagePreviewLoading.Value = false;
        ImagePreviewError.Value = string.Empty;
        return _imagePreviewSeq;
    }

    async Task LoadImagePreviewAsync(string relativePath, int seq)
    {
        if (_disposed || seq != _imagePreviewSeq) return;
        if (_host is not IWorkspaceMediaHost media)
        {
            ImagePreviewLoading.Value = false;
            ImagePreviewError.Value = T("files.err.imageUnsupported");
            return;
        }
        ImagePreviewLoading.Value = true;
        ImagePreviewError.Value = string.Empty;
        PreviewImageDataUrl.Value = string.Empty;
        PreviewImageBytes.Value = Array.Empty<byte>();
        try
        {
            string ws = Workspace.Value ?? string.Empty;
            var result = await media.ReadWorkspaceImageAsync(ws, relativePath, CancellationToken.None).ConfigureAwait(false);
            if (_disposed || seq != _imagePreviewSeq) return;
            if (result is null || !result.Ok || result.Bytes is null || result.Bytes.Length == 0)
            {
                ImagePreviewError.Value = result is null || string.IsNullOrWhiteSpace(result.Error) ? T("files.err.imageRead") : result.Error;
                PreviewImageDataUrl.Value = string.Empty;
                PreviewImageBytes.Value = Array.Empty<byte>();
                return;
            }
            if (result.Bytes.Length > CoreWorkspace.MaxImageBytes)
            {
                ImagePreviewError.Value = FormatT("files.err.imageTooLarge", CoreWorkspace.FormatSize(CoreWorkspace.MaxImageBytes));
                PreviewImageDataUrl.Value = string.Empty;
                PreviewImageBytes.Value = Array.Empty<byte>();
                return;
            }
            string dataUrl = CoreWorkspace.BuildImageDataUrl(relativePath, result.Bytes);
            if (dataUrl.Length == 0)
            {
                ImagePreviewError.Value = T("files.err.imagePreview");
                PreviewImageDataUrl.Value = string.Empty;
                PreviewImageBytes.Value = Array.Empty<byte>();
                return;
            }
            PreviewImageDataUrl.Value = dataUrl;
            PreviewImageBytes.Value = result.Bytes;
            ImagePreviewError.Value = string.Empty;
        }
        catch (Exception ex)
        {
            if (_disposed || seq != _imagePreviewSeq) return;
            ImagePreviewError.Value = string.IsNullOrWhiteSpace(ex.Message) ? T("files.err.imageRead") : ex.Message;
            PreviewImageDataUrl.Value = string.Empty;
            PreviewImageBytes.Value = Array.Empty<byte>();
        }
        finally
        {
            if (!_disposed && seq == _imagePreviewSeq) ImagePreviewLoading.Value = false;
        }
    }

    // ---------------------------------------------------------------- 图片复制到剪贴板（v3.1）

    string CurrentPreviewImagePath()
    {
        string rel = SelectedFileContent.Value?.RelativePath ?? SelectedFilePath.Value ?? string.Empty;
        return CoreWorkspace.ToDisplayPath(rel);
    }

    /// <summary>把当前预览图片作为位图写入系统剪贴板；失败时以 Toast 给出本地化原因。</summary>
    public async Task<bool> CopyPreviewImageToClipboardAsync()
    {
        if (_disposed) return false;
        string relative = CurrentPreviewImagePath();
        byte[] bytes = PreviewImageBytes.Value ?? Array.Empty<byte>();
        if (relative.Length == 0 || !CoreWorkspace.IsRasterImagePath(relative) || bytes.Length == 0)
        {
            ShowToast(T("files.copy.err.decode"), "warn");
            return false;
        }
        if (_host is not IWorkspaceClipboardHost clipboard)
        {
            ShowToast(T("files.copy.err.unsupported"), "warn");
            return false;
        }
        WorkspaceClipboardResult result;
        try
        {
            result = await clipboard.CopyWorkspaceImageAsync(
                Workspace.Value ?? string.Empty,
                relative,
                bytes,
                CoreWorkspace.ImageContentTypeFor(relative),
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            result = WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.Failed, ex.Message ?? string.Empty);
        }
        if (_disposed) return false;
        if (result is not null && result.Ok)
        {
            ShowToast(T("files.copy.ok.image"), "ok");
            return true;
        }
        ShowToast(ClipboardErrorText(result), "warn");
        return false;
    }

    /// <summary>把当前预览图片文件作为文件列表写入系统剪贴板；失败时以 Toast 给出本地化原因。</summary>
    public async Task<bool> CopyPreviewImageFileToClipboardAsync()
    {
        if (_disposed) return false;
        string relative = CurrentPreviewImagePath();
        if (relative.Length == 0 || !CoreWorkspace.IsRasterImagePath(relative))
        {
            ShowToast(T("files.copy.err.nofile"), "warn");
            return false;
        }
        if (_host is not IWorkspaceClipboardHost clipboard)
        {
            ShowToast(T("files.copy.err.unsupported"), "warn");
            return false;
        }
        WorkspaceClipboardResult result;
        try
        {
            result = await clipboard.CopyWorkspaceFileAsync(Workspace.Value ?? string.Empty, relative, CancellationToken.None);
        }
        catch (Exception ex)
        {
            result = WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.Failed, ex.Message ?? string.Empty);
        }
        if (_disposed) return false;
        if (result is not null && result.Ok)
        {
            ShowToast(FormatT("files.copy.ok.file", relative), "ok");
            return true;
        }
        ShowToast(ClipboardErrorText(result), "warn");
        return false;
    }

    string ClipboardErrorText(WorkspaceClipboardResult? result)
    {
        var status = result?.Status ?? WorkspaceClipboardStatus.Failed;
        return status switch
        {
            WorkspaceClipboardStatus.Unsupported => T("files.copy.err.unsupported"),
            WorkspaceClipboardStatus.DecodeFailed => T("files.copy.err.decode"),
            WorkspaceClipboardStatus.NoFile => T("files.copy.err.nofile"),
            WorkspaceClipboardStatus.Denied => T("files.copy.err.denied"),
            _ => FormatT("files.copy.err.failed", string.IsNullOrWhiteSpace(result?.Error) ? T("files.err.unknown") : result!.Error),
        };
    }

    // ---------------------------------------------------------------- 文档 / 媒体预览

    int ResetDocumentPreview()
    {
        _documentPreviewSeq++;
        PreviewDocument.Value = null;
        DocumentPreviewLoading.Value = false;
        DocumentPreviewError.Value = string.Empty;
        return _documentPreviewSeq;
    }

    async Task LoadDocumentPreviewAsync(string relativePath, int seq)
    {
        if (_disposed || seq != _documentPreviewSeq) return;
        if (_host is not IWorkspaceDocumentHost docs)
        {
            DocumentPreviewLoading.Value = false;
            DocumentPreviewError.Value = "当前宿主不支持文档 / 媒体预览";
            return;
        }
        DocumentPreviewLoading.Value = true;
        DocumentPreviewError.Value = string.Empty;
        PreviewDocument.Value = null;
        try
        {
            string ws = Workspace.Value ?? string.Empty;
            var result = await docs.ReadWorkspaceDocumentAsync(ws, relativePath, CancellationToken.None).ConfigureAwait(false);
            if (_disposed || seq != _documentPreviewSeq) return;
            if (result is null || !result.Ok || result.Bytes is null || result.Bytes.Length == 0)
            {
                DocumentPreviewError.Value = result is null || string.IsNullOrWhiteSpace(result.Error) ? "读取文档失败" : result.Error;
                return;
            }
            var preview = DocumentPreviewer.TryPreview(result.Bytes, relativePath);
            if (_disposed || seq != _documentPreviewSeq) return;
            PreviewDocument.Value = preview;
            DocumentPreviewError.Value = preview.Error.Length > 0 ? preview.Error : preview.UnsupportedReason;
        }
        catch (Exception ex)
        {
            if (_disposed || seq != _documentPreviewSeq) return;
            DocumentPreviewError.Value = string.IsNullOrWhiteSpace(ex.Message) ? "文档预览失败" : ex.Message;
        }
        finally
        {
            if (!_disposed && seq == _documentPreviewSeq) DocumentPreviewLoading.Value = false;
        }
    }

    /// <summary>工作区切换时清空文件选择、标签与操作状态，并重新加载新工作区的文件列表。</summary>
    public void ResetWorkspaceFiles()
    {
        if (_disposed) return;
        // 先按当前标签所属工作区保存脏草稿（调用方通常已把 Workspace.Value 切到新目录）。
        SyncEditorDrafts(immediate: true);
        InvalidateEditorDraftRestore();
        _filesSeq++;
        _filesLoaded = false;
        _filesLoadedWorkspace = string.Empty;
        _filesLoadingWorkspace = string.Empty;
        FilesLoading.Value = false;
        FileContentLoading.Value = false;
        WorkspaceFiles.Value = Array.Empty<WorkspaceFileEntry>();
        InvalidateFileTreeCache();
        OpenFileTabs.Value = Array.Empty<OpenFileTab>();
        ActiveTabId.Value = string.Empty;
        PendingCloseTabId.Value = string.Empty;
        PendingFilePath.Value = string.Empty;
        FilesError.Value = string.Empty;
        FileOpBusy.Value = false;
        FileOpError.Value = string.Empty;
        IsSavingAll.Value = false;
        ClearFolderTreeState();
        ClearLegacyFileState();
        ResetEditorToolsState();
        ResetWorkspaceSearchState();
        ResetImagePreview();
        ResetDocumentPreview();
        _editorTabsWorkspace = Workspace.Value ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(_editorTabsWorkspace))
            _ = RestoreEditorDraftsForWorkspaceAsync(_editorTabsWorkspace);
        _ = EnsureWorkspaceFilesLoadedAsync(force: true);
        AutoTrimDormantSessionMemory();
    }
}
