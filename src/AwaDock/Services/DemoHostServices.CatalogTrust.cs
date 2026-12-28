using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;

namespace AwaDock.Services;

public sealed partial class DemoHostServices : ICatalogTrustHost
{
    readonly object _trustGate = new();
    CatalogTrustStore? _demoTrustStore;

    CatalogTrustStore GetDemoTrustStoreLocked() => _demoTrustStore ??= CatalogTrustStore.CreateDemo();

    public Task<IReadOnlyList<TrustedCatalogKey>> ListTrustedCatalogKeysAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_trustGate) return Task.FromResult(GetDemoTrustStoreLocked().Keys);
    }

    public Task<CatalogTrustKeyResult> AddTrustedCatalogKeyAsync(string label, string publicKeyPem, string? keyId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_trustGate)
        {
            var store = GetDemoTrustStoreLocked();
            if (!CatalogTrustStore.AddKey(store, label, publicKeyPem, out var next, out var key, out string error, keyId))
                return Task.FromResult(new CatalogTrustKeyResult(false, store.Keys, null, error));
            _demoTrustStore = next;
            return Task.FromResult(new CatalogTrustKeyResult(true, next.Keys, key, string.Empty));
        }
    }

    public Task<CatalogTrustKeyResult> RemoveTrustedCatalogKeyAsync(string keyId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_trustGate)
        {
            var store = GetDemoTrustStoreLocked();
            if (!CatalogTrustStore.RemoveKey(store, keyId, out var next, out string error))
                return Task.FromResult(new CatalogTrustKeyResult(false, store.Keys, null, error));
            _demoTrustStore = next;
            return Task.FromResult(new CatalogTrustKeyResult(true, next.Keys, null, string.Empty));
        }
    }
}
