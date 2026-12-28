using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AwaDock.Services;

public sealed partial class DemoHostServices : ISupportBundleHost
{
    readonly object _supportFilesGate = new();
    readonly Dictionary<string, byte[]> _demoSupportFiles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>演示宿主保存的诊断包内容（用于测试 / 预览，不写入浏览器磁盘）。</summary>
    public IReadOnlyDictionary<string, byte[]> SavedSupportFiles
    {
        get
        {
            lock (_supportFilesGate) return new Dictionary<string, byte[]>(_demoSupportFiles, StringComparer.OrdinalIgnoreCase);
        }
    }

    public Task<SupportBundleSaveResult> SaveSupportBundleAsync(string fileName, byte[] content, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string safe = string.IsNullOrWhiteSpace(fileName) ? "awadock-support.md" : System.IO.Path.GetFileName(fileName);
        string path = "support/" + safe;
        lock (_supportFilesGate) _demoSupportFiles[safe] = content is null ? Array.Empty<byte>() : (byte[])content.Clone();
        return Task.FromResult(new SupportBundleSaveResult(true, path, string.Empty));
    }
}
