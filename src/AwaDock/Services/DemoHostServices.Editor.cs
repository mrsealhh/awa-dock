using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;

namespace AwaDock.Services;

public sealed partial class DemoHostServices : IWorkspaceWriteHost, IWorkspaceMediaHost
{
    static readonly UTF8Encoding Utf8NoBom = new(false);

    readonly object _demoFileGate = new();
    readonly Dictionary<string, byte[]> _demoOverrides = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> _demoExtraPaths = new();

    List<string> DemoAllPaths()
    {
        lock (_demoFileGate)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<string>(DemoFilePaths.Length + _demoExtraPaths.Count);
            foreach (string p in DemoFilePaths)
            {
                if (_demoRemovedBasePaths.Contains(p)) continue;
                if (seen.Add(p)) list.Add(p);
            }
            foreach (string p in _demoExtraPaths)
            {
                if (seen.Add(p)) list.Add(p);
            }
            return list;
        }
    }

    byte[] DemoBytesFor(string path)
    {
        lock (_demoFileGate)
        {
            if (_demoOverrides.TryGetValue(path, out byte[]? overridden)) return overridden;
        }
        return DemoBytes(path);
    }

    bool TryGetDemoOverride(string path, out byte[] bytes)
    {
        lock (_demoFileGate)
        {
            if (_demoOverrides.TryGetValue(path, out byte[]? found))
            {
                bytes = found;
                return true;
            }
        }
        bytes = Array.Empty<byte>();
        return false;
    }

    string CanonicalDemoExtraPath(string display)
    {
        lock (_demoFileGate)
        {
            foreach (string p in _demoExtraPaths)
            {
                if (string.Equals(p, display, StringComparison.OrdinalIgnoreCase)) return p;
            }
            return display;
        }
    }

    public Task<WorkspaceFileWriteResult> WriteWorkspaceFileAsync(string workspace, string relativePath, string content, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string root = string.IsNullOrWhiteSpace(workspace) ? DefaultWorkspace : workspace;
        string pathError = WorkspaceFiles.ValidateEditablePath(root, relativePath, out string display, out _);
        if (pathError.Length > 0)
            return Task.FromResult(new WorkspaceFileWriteResult(false, display, 0, string.Empty, pathError));
        string textError = WorkspaceFiles.ValidateWriteText(content);
        if (textError.Length > 0)
            return Task.FromResult(new WorkspaceFileWriteResult(false, display, 0, string.Empty, textError));
        content ??= string.Empty;

        string baseKey = DemoBytesPathMatch(display);
        if (baseKey.Length > 0 && _demoRemovedBasePaths.Contains(baseKey)) baseKey = string.Empty;
        string key = baseKey.Length > 0 ? baseKey : CanonicalDemoExtraPath(display);

        byte[]? existing = null;
        if (TryGetDemoOverride(key, out byte[] overridden)) existing = overridden;
        else if (baseKey.Length > 0) existing = DemoBytes(baseKey);
        if (existing is not null && existing.Length > 0 && WorkspaceFiles.IsBinary(existing))
            return Task.FromResult(new WorkspaceFileWriteResult(false, display, 0, string.Empty, "二进制文件不支持文本编辑"));

        byte[] bytes = Utf8NoBom.GetBytes(content);
        lock (_demoFileGate)
        {
            _demoOverrides[key] = bytes;
            if (baseKey.Length == 0 && !_demoExtraPaths.Contains(key, StringComparer.OrdinalIgnoreCase))
                _demoExtraPaths.Add(key);
        }
        return Task.FromResult(new WorkspaceFileWriteResult(true, key, bytes.Length, WorkspaceFiles.ComputeContentVersion(content), string.Empty));
    }

    public Task<WorkspaceImageResult> ReadWorkspaceImageAsync(string workspace, string relativePath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string root = string.IsNullOrWhiteSpace(workspace) ? DefaultWorkspace : workspace;
        string display = WorkspaceFiles.ToDisplayPath(relativePath);
        string contentType = WorkspaceFiles.ImageContentTypeFor(display);
        if (!WorkspaceFiles.IsRasterImagePath(display))
            return Task.FromResult(new WorkspaceImageResult(false, display, Array.Empty<byte>(), contentType, "该文件不是支持的图片格式"));
        if (WorkspaceFiles.NormalizeWorkspacePath(root, relativePath) is null)
            return Task.FromResult(new WorkspaceImageResult(false, display, Array.Empty<byte>(), contentType, "无效的文件路径"));

        string baseKey = DemoBytesPathMatch(display);
        if (baseKey.Length > 0 && _demoRemovedBasePaths.Contains(baseKey)) baseKey = string.Empty;
        string key = baseKey.Length > 0 ? baseKey : CanonicalDemoExtraPath(display);
        byte[]? bytes = null;
        if (TryGetDemoOverride(key, out byte[] overridden)) bytes = overridden;
        else if (baseKey.Length > 0) bytes = DemoBytes(baseKey);
        if (bytes is null || bytes.Length == 0)
            return Task.FromResult(new WorkspaceImageResult(false, display, Array.Empty<byte>(), contentType, "未找到文件：" + display));
        if (bytes.Length > WorkspaceFiles.MaxImageBytes)
            return Task.FromResult(new WorkspaceImageResult(false, display, Array.Empty<byte>(), contentType, "图片超过 " + WorkspaceFiles.FormatSize(WorkspaceFiles.MaxImageBytes) + " 预览上限"));
        return Task.FromResult(new WorkspaceImageResult(true, key, bytes, contentType, string.Empty));
    }
}
