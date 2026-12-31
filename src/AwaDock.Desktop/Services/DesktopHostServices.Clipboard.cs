using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;
using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.Platform;

namespace AwaDock.Desktop.Services;

public sealed partial class DesktopHostServices : IWorkspaceClipboardHost, ITextClipboardHost
{
    public async Task<bool> SetTextAsync(string text)
    {
        var platform = _platform;
        if (platform is null) return false;
        try
        {
            Clipboard? clipboard = platform.Clipboard;
            if (clipboard is null || !clipboard.IsSupported) return false;
            return await clipboard.SetTextAsync(text ?? string.Empty).ConfigureAwait(true);
        }
        catch
        {
            return false;
        }
    }

    public async Task<WorkspaceClipboardResult> CopyWorkspaceImageAsync(string workspace, string relativePath, byte[] imageBytes, string contentType, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string display = WorkspaceFiles.ToDisplayPath(relativePath);
        if (display.Length == 0 || !WorkspaceFiles.IsRasterImagePath(display))
            return WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.DecodeFailed, "unsupported image type");
        if (imageBytes is null || imageBytes.Length == 0)
            return WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.DecodeFailed, "empty image");
        var platform = _platform;
        if (platform is null)
            return WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.Unsupported, "platform unavailable");
        Clipboard? clipboard;
        try
        {
            clipboard = platform.Clipboard;
        }
        catch (Exception ex)
        {
            return WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.Unsupported, ex.Message);
        }
        if (!IsSupported(clipboard))
            return WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.Unsupported, "clipboard image unsupported");

        Bitmap? bitmap = null;
        try
        {
            bitmap = await Task.Run(() => ImageDecoder.Decode(imageBytes), ct).ConfigureAwait(true);
            if (bitmap is null || bitmap.IsDisposed)
                return WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.DecodeFailed, "decoder returned no bitmap");
            ct.ThrowIfCancellationRequested();
            bool ok = await clipboard!.SetImageAsync(bitmap).ConfigureAwait(true);
            return ok
                ? WorkspaceClipboardResult.Success()
                : WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.Failed, "clipboard rejected image");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            return WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.Denied, ex.Message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            string message = ex.Message ?? string.Empty;
            bool decode = bitmap is null || bitmap.IsDisposed;
            return WorkspaceClipboardResult.Failure(decode ? WorkspaceClipboardStatus.DecodeFailed : WorkspaceClipboardStatus.Failed, message);
        }
        finally
        {
            try { bitmap?.Dispose(); } catch { }
        }
    }

    public async Task<WorkspaceClipboardResult> CopyWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string display = WorkspaceFiles.ToDisplayPath(relativePath);
        if (display.Length == 0 || !WorkspaceFiles.IsRasterImagePath(display))
            return WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.NoFile, "not an image file");
        string? full = WorkspaceFiles.NormalizeWorkspacePath(workspace, relativePath);
        if (full is null)
            return WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.Denied, "invalid path");
        string linkError = WorkspaceOperations.ValidateNoReparsePoints(workspace, full);
        if (linkError.Length > 0)
            return WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.Denied, linkError);
        if (!File.Exists(full))
            return WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.NoFile, "file missing");

        var platform = _platform;
        if (platform is null)
            return WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.Unsupported, "platform unavailable");
        Clipboard? clipboard;
        try
        {
            clipboard = platform.Clipboard;
        }
        catch (Exception ex)
        {
            return WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.Unsupported, ex.Message);
        }
        if (!IsSupported(clipboard))
            return WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.Unsupported, "clipboard files unsupported");
        try
        {
            ct.ThrowIfCancellationRequested();
            StorageFile? file = await platform.Files.TryGetFileFromPathAsync(full).ConfigureAwait(true);
            if (file is null)
                return WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.NoFile, "cannot resolve file");
            bool ok = await clipboard!.SetFilesAsync(new[] { file }).ConfigureAwait(true);
            return ok
                ? WorkspaceClipboardResult.Success()
                : WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.Failed, "clipboard rejected file");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            return WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.Denied, ex.Message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return WorkspaceClipboardResult.Failure(WorkspaceClipboardStatus.Failed, ex.Message ?? string.Empty);
        }
    }

    static bool IsSupported(Clipboard? clipboard)
    {
        if (clipboard is null) return false;
        try { return clipboard.IsSupported; }
        catch { return false; }
    }
}
