using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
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

    int _filesSeq;
    int _fileContentSeq;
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
                _fileContentSeq++;
                SelectedFilePath.Value = string.Empty;
                SelectedFileContent.Value = null;
                FileContentLoading.Value = false;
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

    /// <summary>强制刷新文件列表；若当前选中的文件仍存在，同时刷新预览内容。</summary>
    public async Task RefreshWorkspaceFilesAsync()
    {
        if (_disposed) return;
        string selected = SelectedFilePath.Value;
        await EnsureWorkspaceFilesLoadedAsync(force: true).ConfigureAwait(false);
        if (_disposed) return;
        if (selected.Length == 0) return;
        bool stillExists = FilesError.Value.Length == 0
            && WorkspaceFiles.Value.Any(f => !f.IsDirectory && string.Equals(f.RelativePath, selected, StringComparison.OrdinalIgnoreCase));
        if (stillExists)
        {
            await OpenWorkspaceFileAsync(selected).ConfigureAwait(false);
        }
        else if (FilesError.Value.Length == 0)
        {
            _fileContentSeq++;
            SelectedFilePath.Value = string.Empty;
            SelectedFileContent.Value = null;
            FileContentLoading.Value = false;
        }
    }

    /// <summary>打开（或重新读取）工作区中的某个文件并更新预览内容。</summary>
    public async Task OpenWorkspaceFileAsync(string relativePath)
    {
        if (_disposed) return;
        string path = AwaDock.Core.WorkspaceFiles.ToDisplayPath(relativePath);
        if (path.Length == 0) return;
        int seq = ++_fileContentSeq;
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
        _ = EnsureWorkspaceFilesLoadedAsync(force: true);
    }
}
