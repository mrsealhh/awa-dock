using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;

namespace AwaDock.Desktop.Services;

public sealed partial class DesktopHostServices : ISupportBundleHost
{
    public Task<SupportBundleSaveResult> SaveSupportBundleAsync(string fileName, byte[] content, CancellationToken ct) =>
        Task.Run(() => SaveSupportBundleCore(fileName, content, ct), ct);

    static SupportBundleSaveResult SaveSupportBundleCore(string fileName, byte[] content, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            string safeName = SupportBundleArchive.SanitizeFileComponent(Path.GetFileNameWithoutExtension(fileName ?? string.Empty)) +
                              "." + (SupportBundleArchive.NormalizeFormat(Path.GetExtension(fileName)) is { Length: > 0 } ext ? ext : "md");
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrWhiteSpace(docs)) docs = Path.GetTempPath();
            string dir = Path.Combine(docs, "AwaDock", "support");
            Directory.CreateDirectory(dir);
            string full = Path.Combine(dir, safeName);
            File.WriteAllBytes(full, content ?? Array.Empty<byte>());
            return new SupportBundleSaveResult(true, full, string.Empty);
        }
        catch (OperationCanceledException)
        {
            return new SupportBundleSaveResult(false, string.Empty, "已取消保存");
        }
        catch (Exception ex)
        {
            return new SupportBundleSaveResult(false, string.Empty, "保存诊断包失败：" + ex.Message);
        }
    }
}
