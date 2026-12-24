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
    // ---------------------------------------------------------------- 工作区文件（FilesPanel）

    public State<bool> FilesLoading { get; } = new(false);
    public State<IReadOnlyList<WorkspaceFileEntry>> WorkspaceFiles { get; } = new(Array.Empty<WorkspaceFileEntry>());
    public State<string> SelectedFilePath { get; } = new(string.Empty);
    public State<WorkspaceFileContent?> SelectedFileContent { get; } = new((WorkspaceFileContent?)null);
    public State<bool> FileContentLoading { get; } = new(false);
    public State<string> FilesError { get; } = new(string.Empty);

    // 文件编辑状态
    public State<bool> IsEditing { get; } = new(false);
    public State<string> EditDraft { get; } = new(string.Empty);
    public State<bool> IsDirty { get; } = new(false);
    public State<bool> IsSaving { get; } = new(false);
    public State<string> SaveError { get; } = new(string.Empty);
    public State<string> OriginalContentVersion { get; } = new(string.Empty);
    public State<string> PendingFilePath { get; } = new(string.Empty);

    // 图片预览状态
    public State<string> PreviewImageDataUrl { get; } = new(string.Empty);
    public State<bool> ImagePreviewLoading { get; } = new(false);
    public State<string> ImagePreviewError { get; } = new(string.Empty);

    int _filesSeq;
    int _fileContentSeq;
    int _imagePreviewSeq;
    int _editSeq;
    string _editSavedText = string.Empty;
    bool _filesLoaded;
    string _filesLoadedWorkspace = string.Empty;
    string _filesLoadingWorkspace = string.Empty;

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
            WorkspaceFiles.Value = list;
            _filesLoaded = true;
            _filesLoadedWorkspace = ws;

            string selected = SelectedFilePath.Value;
            if (selected.Length > 0 && !list.Any(f => !f.IsDirectory && string.Equals(f.RelativePath, selected, StringComparison.OrdinalIgnoreCase)))
            {
                // 正在编辑且有未保存修改时保留当前选择与草稿，避免刷新静默丢失修改。
                if (!(IsEditing.Value && IsDirty.Value))
                {
                    _fileContentSeq++;
                    ResetImagePreview();
                    SelectedFilePath.Value = string.Empty;
                    SelectedFileContent.Value = null;
                    FileContentLoading.Value = false;
                    ResetEditState();
                }
            }
        }
        catch (Exception ex)
        {
            if (_disposed || seq != _filesSeq) return;
            _filesLoaded = false;
            FilesError.Value = string.IsNullOrWhiteSpace(ex.Message) ? "读取工作区文件列表失败" : ex.Message;
            WorkspaceFiles.Value = Array.Empty<WorkspaceFileEntry>();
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

    /// <summary>强制刷新文件列表；若当前选中的文件仍存在，同时刷新预览内容。编辑中且有未保存修改时只刷新列表并保留草稿。</summary>
    public async Task RefreshWorkspaceFilesAsync()
    {
        if (_disposed) return;
        string selected = SelectedFilePath.Value;
        await EnsureWorkspaceFilesLoadedAsync(force: true).ConfigureAwait(false);
        if (_disposed) return;
        if (selected.Length == 0) return;
        if (IsEditing.Value && IsDirty.Value) return;
        bool stillExists = FilesError.Value.Length == 0
            && WorkspaceFiles.Value.Any(f => !f.IsDirectory && string.Equals(f.RelativePath, selected, StringComparison.OrdinalIgnoreCase));
        if (stillExists)
        {
            await OpenWorkspaceFileAsync(selected).ConfigureAwait(false);
        }
        else if (FilesError.Value.Length == 0)
        {
            _fileContentSeq++;
            ResetImagePreview();
            SelectedFilePath.Value = string.Empty;
            SelectedFileContent.Value = null;
            FileContentLoading.Value = false;
            ResetEditState();
        }
    }

    /// <summary>
    /// 打开（或重新读取）工作区中的某个文件并更新预览内容。
    /// 若当前正在编辑且有未保存修改，不静默丢弃草稿，而是记录待打开路径交由界面确认。
    /// </summary>
    public async Task OpenWorkspaceFileAsync(string relativePath)
    {
        if (_disposed) return;
        string path = AwaDock.Core.WorkspaceFiles.ToDisplayPath(relativePath);
        if (path.Length == 0) return;
        if (IsEditing.Value && IsDirty.Value)
        {
            PendingFilePath.Value = path;
            return;
        }
        PendingFilePath.Value = string.Empty;
        if (IsEditing.Value) ResetEditState();
        await LoadWorkspaceFileAsync(path).ConfigureAwait(false);
    }

    async Task LoadWorkspaceFileAsync(string path)
    {
        if (_disposed) return;
        int seq = ++_fileContentSeq;
        int imageSeq = ResetImagePreview();
        SelectedFilePath.Value = path;
        SelectedFileContent.Value = null;
        FileContentLoading.Value = true;
        try
        {
            var host = _host;
            string ws = Workspace.Value ?? string.Empty;
            WorkspaceFileContent content;
            if (host is null)
            {
                content = new WorkspaceFileContent(path, string.Empty, AwaDock.Core.WorkspaceFiles.LanguageFor(path), 0, false, false, "宿主尚未初始化");
            }
            else
            {
                content = await host.ReadWorkspaceFileAsync(ws, path, CancellationToken.None).ConfigureAwait(false)
                          ?? new WorkspaceFileContent(path, string.Empty, AwaDock.Core.WorkspaceFiles.LanguageFor(path), 0, false, false, "无法读取文件内容");
            }
            if (_disposed || seq != _fileContentSeq) return;
            SelectedFileContent.Value = content;
            if (AwaDock.Core.WorkspaceFiles.IsRasterImagePath(content.RelativePath) && content.Error.Length == 0)
                _ = LoadImagePreviewAsync(content.RelativePath, imageSeq);
        }
        catch (Exception ex)
        {
            if (_disposed || seq != _fileContentSeq) return;
            SelectedFileContent.Value = new WorkspaceFileContent(
                path,
                string.Empty,
                AwaDock.Core.WorkspaceFiles.LanguageFor(path),
                0,
                false,
                false,
                string.IsNullOrWhiteSpace(ex.Message) ? "无法读取文件内容" : ex.Message);
        }
        finally
        {
            if (seq == _fileContentSeq) FileContentLoading.Value = false;
        }
    }

    // ---------------------------------------------------------------- 文件编辑

    /// <summary>进入编辑模式：仅对可编辑的文本文件生效，并以当前预览内容初始化草稿。</summary>
    public void BeginEdit()
    {
        if (_disposed) return;
        var content = SelectedFileContent.Value;
        if (!AwaDock.Core.WorkspaceFiles.IsEditableContent(content)) return;
        _editSeq++;
        _editSavedText = content!.Text ?? string.Empty;
        EditDraft.Value = _editSavedText;
        IsDirty.Value = false;
        IsSaving.Value = false;
        SaveError.Value = string.Empty;
        OriginalContentVersion.Value = AwaDock.Core.WorkspaceFiles.ComputeContentVersion(_editSavedText);
        PendingFilePath.Value = string.Empty;
        IsEditing.Value = true;
    }

    /// <summary>更新编辑草稿并重新计算脏状态。</summary>
    public void UpdateDraft(string? text)
    {
        if (_disposed || !IsEditing.Value || IsSaving.Value) return;
        string next = text ?? string.Empty;
        EditDraft.Value = next;
        IsDirty.Value = !string.Equals(next, _editSavedText, StringComparison.Ordinal);
        if (SaveError.Value.Length > 0) SaveError.Value = string.Empty;
    }

    /// <summary>放弃当前草稿并退出编辑模式。</summary>
    public void CancelEdit()
    {
        if (_disposed) return;
        if (IsSaving.Value) return;
        ResetEditState();
    }

    /// <summary>保存当前编辑草稿：校验大小/路径，通过宿主写回工作区并更新预览、列表大小与脏状态。</summary>
    public async Task<bool> SaveEditAsync()
    {
        if (_disposed) return false;
        if (!IsEditing.Value || IsSaving.Value) return false;
        var content = SelectedFileContent.Value;
        if (!AwaDock.Core.WorkspaceFiles.IsEditableContent(content))
        {
            SaveError.Value = "当前文件不支持编辑保存";
            return false;
        }
        string draft = EditDraft.Value ?? string.Empty;
        string validation = AwaDock.Core.WorkspaceFiles.ValidateWriteText(draft);
        if (validation.Length > 0)
        {
            SaveError.Value = validation;
            ShowToast(validation, "warn");
            RecordFileSaveDiagnostic(false, content?.RelativePath, validation);
            return false;
        }
        if (_host is not IWorkspaceWriteHost writer)
        {
            const string unsupported = "当前宿主不支持保存文件";
            SaveError.Value = unsupported;
            ShowToast(unsupported, "warn");
            RecordFileSaveDiagnostic(false, content?.RelativePath, unsupported);
            return false;
        }

        int editSeq = _editSeq;
        IsSaving.Value = true;
        SaveError.Value = string.Empty;
        try
        {
            string ws = Workspace.Value ?? string.Empty;
            string path = content!.RelativePath;
            var result = await writer.WriteWorkspaceFileAsync(ws, path, draft, CancellationToken.None).ConfigureAwait(false);
            if (_disposed) return false;
            if (result is null || !result.Ok)
            {
                string message = result is null || string.IsNullOrWhiteSpace(result.Error) ? "保存失败" : result.Error;
                if (editSeq == _editSeq)
                {
                    SaveError.Value = message;
                    ShowToast(message, "warn");
                }
                RecordFileSaveDiagnostic(false, path, message);
                return false;
            }
            string savedPath = AwaDock.Core.WorkspaceFiles.ToDisplayPath(result.RelativePath.Length > 0 ? result.RelativePath : path);
            long size = result.SizeBytes > 0 ? result.SizeBytes : System.Text.Encoding.UTF8.GetByteCount(draft);
            if (editSeq == _editSeq && IsEditing.Value)
            {
                if (SelectedFileContent.Value is { } current
                    && string.Equals(AwaDock.Core.WorkspaceFiles.ToDisplayPath(current.RelativePath), savedPath, StringComparison.OrdinalIgnoreCase))
                {
                    SelectedFileContent.Value = current with { Text = draft, SizeBytes = size, IsTruncated = false, Error = string.Empty };
                }
                UpdateFileSizeInList(savedPath, size);
                _editSavedText = draft;
                EditDraft.Value = draft;
                IsDirty.Value = false;
                OriginalContentVersion.Value = result.ContentVersion.Length > 0 ? result.ContentVersion : AwaDock.Core.WorkspaceFiles.ComputeContentVersion(draft);
                SaveError.Value = string.Empty;
                ShowToast("已保存 " + savedPath, "ok");
                RecordFileSaveDiagnostic(true, savedPath, null);
            }
            return true;
        }
        catch (Exception ex)
        {
            if (_disposed) return false;
            string message = "保存失败：" + (string.IsNullOrWhiteSpace(ex.Message) ? "未知错误" : ex.Message);
            if (editSeq == _editSeq)
            {
                SaveError.Value = message;
                ShowToast(message, "warn");
            }
            RecordFileSaveDiagnostic(false, content?.RelativePath, message);
            return false;
        }
        finally
        {
            if (!_disposed && editSeq == _editSeq) IsSaving.Value = false;
        }
    }

    /// <summary>确认放弃未保存修改并打开之前请求切换的文件。</summary>
    public async Task DiscardPendingAndOpenAsync()
    {
        if (_disposed) return;
        string target = PendingFilePath.Value;
        PendingFilePath.Value = string.Empty;
        if (target.Length == 0) return;
        ResetEditState();
        await LoadWorkspaceFileAsync(target).ConfigureAwait(false);
    }

    /// <summary>继续编辑，取消待切换文件的提示。</summary>
    public void CancelPendingOpen()
    {
        if (_disposed) return;
        PendingFilePath.Value = string.Empty;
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
    }

    void ResetEditState()
    {
        _editSeq++;
        _editSavedText = string.Empty;
        IsEditing.Value = false;
        EditDraft.Value = string.Empty;
        IsDirty.Value = false;
        IsSaving.Value = false;
        SaveError.Value = string.Empty;
        OriginalContentVersion.Value = string.Empty;
        PendingFilePath.Value = string.Empty;
    }

    // ---------------------------------------------------------------- 图片预览

    int ResetImagePreview()
    {
        _imagePreviewSeq++;
        PreviewImageDataUrl.Value = string.Empty;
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
            ImagePreviewError.Value = "当前宿主不支持图片预览";
            return;
        }
        ImagePreviewLoading.Value = true;
        ImagePreviewError.Value = string.Empty;
        PreviewImageDataUrl.Value = string.Empty;
        try
        {
            string ws = Workspace.Value ?? string.Empty;
            var result = await media.ReadWorkspaceImageAsync(ws, relativePath, CancellationToken.None).ConfigureAwait(false);
            if (_disposed || seq != _imagePreviewSeq) return;
            if (result is null || !result.Ok || result.Bytes is null || result.Bytes.Length == 0)
            {
                ImagePreviewError.Value = result is null || string.IsNullOrWhiteSpace(result.Error) ? "无法读取图片内容" : result.Error;
                PreviewImageDataUrl.Value = string.Empty;
                return;
            }
            if (result.Bytes.Length > AwaDock.Core.WorkspaceFiles.MaxImageBytes)
            {
                ImagePreviewError.Value = "图片超过 " + AwaDock.Core.WorkspaceFiles.FormatSize(AwaDock.Core.WorkspaceFiles.MaxImageBytes) + " 预览上限";
                PreviewImageDataUrl.Value = string.Empty;
                return;
            }
            string dataUrl = AwaDock.Core.WorkspaceFiles.BuildImageDataUrl(relativePath, result.Bytes);
            if (dataUrl.Length == 0)
            {
                ImagePreviewError.Value = "无法生成图片预览";
                PreviewImageDataUrl.Value = string.Empty;
                return;
            }
            PreviewImageDataUrl.Value = dataUrl;
            ImagePreviewError.Value = string.Empty;
        }
        catch (Exception ex)
        {
            if (_disposed || seq != _imagePreviewSeq) return;
            ImagePreviewError.Value = string.IsNullOrWhiteSpace(ex.Message) ? "无法读取图片内容" : ex.Message;
            PreviewImageDataUrl.Value = string.Empty;
        }
        finally
        {
            if (!_disposed && seq == _imagePreviewSeq) ImagePreviewLoading.Value = false;
        }
    }

    /// <summary>工作区切换时清空文件选择并重新加载新工作区的文件列表。</summary>
    public void ResetWorkspaceFiles()
    {
        if (_disposed) return;
        _filesSeq++;
        _fileContentSeq++;
        _filesLoaded = false;
        _filesLoadedWorkspace = string.Empty;
        _filesLoadingWorkspace = string.Empty;
        FilesLoading.Value = false;
        FileContentLoading.Value = false;
        WorkspaceFiles.Value = Array.Empty<WorkspaceFileEntry>();
        SelectedFilePath.Value = string.Empty;
        SelectedFileContent.Value = null;
        FilesError.Value = string.Empty;
        ResetEditState();
        ResetImagePreview();
        _ = EnsureWorkspaceFilesLoadedAsync(force: true);
    }
}
