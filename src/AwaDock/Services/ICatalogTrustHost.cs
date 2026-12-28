using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;

namespace AwaDock.Services;

/// <summary>添加 / 移除信任公钥后的结果；Keys 始终为最新信任列表。</summary>
public sealed record CatalogTrustKeyResult(
    bool Ok,
    IReadOnlyList<TrustedCatalogKey> Keys,
    TrustedCatalogKey? Key,
    string Error);

/// <summary>可选宿主能力：持久化管理用于验证能力目录签名的可信公钥。</summary>
public interface ICatalogTrustHost
{
    Task<IReadOnlyList<TrustedCatalogKey>> ListTrustedCatalogKeysAsync(CancellationToken ct);

    Task<CatalogTrustKeyResult> AddTrustedCatalogKeyAsync(string label, string publicKeyPem, string? keyId, CancellationToken ct);

    Task<CatalogTrustKeyResult> RemoveTrustedCatalogKeyAsync(string keyId, CancellationToken ct);
}
