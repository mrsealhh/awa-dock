using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;

namespace AwaDock.Desktop.Services;

public sealed partial class DesktopHostServices : ICatalogTrustHost
{
    static readonly UTF8Encoding TrustUtf8 = new(false);
    static readonly SemaphoreSlim TrustStoreGate = new(1, 1);
    static readonly object TrustFileLock = new();

    static string TrustStorePath()
    {
        string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(root)) root = Path.Combine(Path.GetTempPath(), "AwaDock");
        return Path.Combine(root, "AwaDock", "awadock.catalogkeys.v1.json");
    }

    static CatalogTrustStore ReadTrustStoreCore()
    {
        try
        {
            string path = TrustStorePath();
            if (!File.Exists(path)) return CatalogTrustStore.Empty;
            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > CatalogTrust.MaxStoreBytes) return CatalogTrustStore.Empty;
            string json = File.ReadAllText(path, TrustUtf8);
            return CatalogTrustStore.TryParse(json, out var store, out _) ? store : CatalogTrustStore.Empty;
        }
        catch
        {
            return CatalogTrustStore.Empty;
        }
    }

    static bool WriteTrustStoreCore(CatalogTrustStore store, out string error)
    {
        error = string.Empty;
        try
        {
            string path = TrustStorePath();
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, store.ToJson(), TrustUtf8);
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            error = "保存信任密钥失败：" + ex.Message;
            return false;
        }
    }

    public Task<IReadOnlyList<TrustedCatalogKey>> ListTrustedCatalogKeysAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.Run<IReadOnlyList<TrustedCatalogKey>>(() =>
        {
            lock (TrustFileLock) return ReadTrustStoreCore().Keys;
        }, ct);
    }

    public async Task<CatalogTrustKeyResult> AddTrustedCatalogKeyAsync(string label, string publicKeyPem, string? keyId, CancellationToken ct)
    {
        await TrustStoreGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var store = ReadTrustStoreCore();
            if (!CatalogTrustStore.AddKey(store, label, publicKeyPem, out var next, out var key, out string error, keyId))
                return new CatalogTrustKeyResult(false, store.Keys, null, error);
            if (!WriteTrustStoreCore(next, out string writeError))
                return new CatalogTrustKeyResult(false, store.Keys, null, writeError);
            return new CatalogTrustKeyResult(true, next.Keys, key, string.Empty);
        }
        finally
        {
            TrustStoreGate.Release();
        }
    }

    public async Task<CatalogTrustKeyResult> RemoveTrustedCatalogKeyAsync(string keyId, CancellationToken ct)
    {
        await TrustStoreGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var store = ReadTrustStoreCore();
            if (!CatalogTrustStore.RemoveKey(store, keyId, out var next, out string error))
                return new CatalogTrustKeyResult(false, store.Keys, null, error);
            if (!WriteTrustStoreCore(next, out string writeError))
                return new CatalogTrustKeyResult(false, store.Keys, null, writeError);
            return new CatalogTrustKeyResult(true, next.Keys, null, string.Empty);
        }
        finally
        {
            TrustStoreGate.Release();
        }
    }
}
