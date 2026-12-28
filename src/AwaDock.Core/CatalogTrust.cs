using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace AwaDock.Core;

/// <summary>能力目录签名校验状态。</summary>
public enum CatalogTrustStatus
{
    Unsigned,
    Verified,
    UntrustedKey,
    InvalidSignature,
    Malformed,
}

/// <summary>目录文档中的签名信封（顶层 trust 字段）。</summary>
public sealed record CatalogTrustEnvelope(string Algorithm, string KeyId, string Signature);

/// <summary>目录签名校验结果；Summary 为可直接展示的中文说明。</summary>
public sealed record CatalogTrustResult(
    CatalogTrustStatus Status,
    string KeyId,
    string Algorithm,
    string KeyLabel,
    string Fingerprint,
    string Summary)
{
    public bool IsTrusted => Status == CatalogTrustStatus.Verified;
    public bool RequiresAcknowledgment => Status != CatalogTrustStatus.Verified;

    public static CatalogTrustResult Unsigned(string summary = "未签名：能力目录未提供签名信息") =>
        new(CatalogTrustStatus.Unsigned, string.Empty, string.Empty, string.Empty, string.Empty, summary);

    public static CatalogTrustResult BuiltinVerified() =>
        new(CatalogTrustStatus.Verified, "builtin", string.Empty, "内置离线目录", string.Empty, "已验证：内置离线目录（随应用分发，无需签名）");
}

/// <summary>信任的目录签名公钥。</summary>
public sealed record TrustedCatalogKey(
    string KeyId,
    string Label,
    string PublicKeyPem,
    string Fingerprint,
    string AddedAt);

/// <summary>已安装能力包相对当前目录的版本状态。</summary>
public enum CapabilityUpdateKind
{
    UpToDate,
    UpdateAvailable,
    NoVersion,
    Unknown,
}

/// <summary>已安装能力包的更新状态。</summary>
public sealed record CapabilityUpdateStatus(
    CapabilityUpdateKind Kind,
    string AvailableVersion,
    string InstalledVersion,
    string CatalogVersion,
    string Summary)
{
    public bool HasUpdate => Kind == CapabilityUpdateKind.UpdateAvailable;
}

/// <summary>
/// 能力目录签名与版本逻辑（纯逻辑、BCL 加密库、NativeAOT 友好）。
/// 签名格式：目录 JSON 顶层增加可选 trust 对象
/// { "algorithm": "ecdsa-p256-sha256" | "rsa-pss-sha256", "keyId": "...", "signature": "base64" }；
/// signature 为对「去掉顶层 trust 属性后的规范化 JSON（紧凑、属性顺序保持不变、UTF-8 无 BOM）」字节的签名。
/// 规范化通过 ComputePayload 完成，因此签名结果与目录原始空白 / 缩进无关。
/// </summary>
public static partial class CatalogTrust
{
    public const string AlgorithmEcdsaP256 = "ecdsa-p256-sha256";
    public const string AlgorithmRsaPss = "rsa-pss-sha256";
    public const int MaxPemLength = 4096;
    public const int MaxKeyIdLength = 64;
    public const int MaxLabelLength = 60;
    public const int MaxSignatureLength = 8192;
    public const int MaxStoreBytes = 256 * 1024;
    public const int MaxKeys = 32;
    public const int StoreVersion = 1;

    public const string DemoKeyId = "awadock-demo-2026";
    public const string DemoKeyLabel = "AwaDock 演示签名密钥";
    public const string DemoPublicKeyPem =
        "-----BEGIN PUBLIC KEY-----\n" +
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE4ZEax1U9nN1R1EGpzNlkO34i2bjK\n" +
        "4/YZCgvdFo2UKzAvlKyr+Bqcydw45dEU+6dnsOoxHXW7SBnt/kKZMluLdg==\n" +
        "-----END PUBLIC KEY-----";

    /// <summary>由内置演示公钥签名的演示能力目录原始 JSON（供演示宿主展示「已验证」）。</summary>
    public static string DemoSignedCatalogJson => DemoCatalogSignedJson;

    // ---------------------------------------------------------------- payload / signing

    static readonly JsonDocumentOptions PayloadDocOptions = new()
    {
        MaxDepth = 32,
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    static readonly JsonWriterOptions PayloadWriterOptions = new()
    {
        Indented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// 计算目录待签名载荷：解析目录 JSON，去掉顶层 trust 属性后按原始属性顺序写成紧凑 UTF-8 JSON。
    /// 载荷与目录的缩进 / 换行 / 空白无关，同一份未签名内容始终得到相同字节。
    /// </summary>
    public static byte[] ComputePayload(string catalogJson)
    {
        if (!TryComputePayload(catalogJson, out byte[] payload, out string error))
            throw new FormatException(error);
        return payload;
    }

    public static bool TryComputePayload(string? catalogJson, out byte[] payload, out string error)
    {
        payload = Array.Empty<byte>();
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(catalogJson))
        {
            error = "能力目录内容为空";
            return false;
        }
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(catalogJson, PayloadDocOptions);
        }
        catch (JsonException)
        {
            error = "能力目录不是合法 JSON";
            return false;
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "能力目录顶层必须是 JSON 对象";
                return false;
            }
            try
            {
                using var ms = new MemoryStream();
                using (var writer = new Utf8JsonWriter(ms, PayloadWriterOptions))
                {
                    writer.WriteStartObject();
                    foreach (var prop in root.EnumerateObject())
                    {
                        if (string.Equals(prop.Name, "trust", StringComparison.Ordinal)) continue;
                        writer.WritePropertyName(prop.Name);
                        prop.Value.WriteTo(writer);
                    }
                    writer.WriteEndObject();
                }
                payload = ms.ToArray();
                return true;
            }
            catch (Exception ex)
            {
                error = "规范化能力目录失败：" + ex.Message;
                return false;
            }
        }
    }

    /// <summary>读取目录顶层 trust 信封；无 trust 字段返回 true 且 envelope 为 null；格式错误返回 false。</summary>
    public static bool TryReadEnvelope(string? catalogJson, out CatalogTrustEnvelope? envelope, out string error)
    {
        envelope = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(catalogJson)) return true;
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(catalogJson, PayloadDocOptions);
        }
        catch (JsonException)
        {
            return true;
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return true;
            if (!root.TryGetProperty("trust", out var trustEl) || trustEl.ValueKind == JsonValueKind.Null) return true;
            if (trustEl.ValueKind != JsonValueKind.Object)
            {
                error = "目录 trust 字段必须是 JSON 对象";
                return false;
            }
            if (!TryReadEnvelopeString(trustEl, "algorithm", out string algorithm, out error) ||
                !TryReadEnvelopeString(trustEl, "keyId", out string keyId, out error) ||
                !TryReadEnvelopeString(trustEl, "signature", out string signature, out error))
            {
                return false;
            }
            if (algorithm.Length > 40)
            {
                error = "目录 trust.algorithm 过长";
                return false;
            }
            if (keyId.Length > MaxKeyIdLength)
            {
                error = "目录 trust.keyId 过长";
                return false;
            }
            if (signature.Length > MaxSignatureLength)
            {
                error = "目录 trust.signature 过长";
                return false;
            }
            envelope = new CatalogTrustEnvelope(algorithm, keyId, signature);
            return true;
        }
    }

    static bool TryReadEnvelopeString(JsonElement obj, string name, out string value, out string error)
    {
        value = string.Empty;
        error = string.Empty;
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.String)
        {
            error = "目录 trust 缺少字符串字段 " + name;
            return false;
        }
        value = (el.GetString() ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            error = "目录 trust." + name + " 不能为空";
            return false;
        }
        return true;
    }

    /// <summary>用私钥 PEM 对载荷签名，返回 Base64 签名。</summary>
    public static string SignPayload(byte[] payload, string algorithm, string privateKeyPem)
    {
        ArgumentNullException.ThrowIfNull(payload);
        string alg = (algorithm ?? string.Empty).Trim();
        string pem = (privateKeyPem ?? string.Empty).Trim().Replace("\r\n", "\n");
        if (alg == AlgorithmEcdsaP256)
        {
            using var ec = ECDsa.Create();
            ec.ImportFromPem(pem);
            return Convert.ToBase64String(ec.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        }
        if (alg == AlgorithmRsaPss)
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(pem);
            return Convert.ToBase64String(rsa.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pss));
        }
        throw new NotSupportedException("不支持的签名算法：" + alg);
    }

    /// <summary>给未签名目录 JSON 注入 trust 信封并返回带签名的目录 JSON。</summary>
    public static string BuildSignedCatalog(string unsignedCatalogJson, string algorithm, string keyId, string privateKeyPem)
    {
        byte[] payload = ComputePayload(unsignedCatalogJson);
        string signature = SignPayload(payload, algorithm, privateKeyPem);
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(unsignedCatalogJson, documentOptions: PayloadDocOptions);
        }
        catch (JsonException ex)
        {
            throw new FormatException("能力目录不是合法 JSON：" + ex.Message, ex);
        }
        if (node is not JsonObject root) throw new FormatException("能力目录顶层必须是 JSON 对象");
        root["trust"] = new JsonObject
        {
            ["algorithm"] = algorithm,
            ["keyId"] = keyId,
            ["signature"] = signature,
        };
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            root.WriteTo(writer);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    // ---------------------------------------------------------------- verification

    /// <summary>校验目录签名：从目录 JSON 提取 trust 信封与载荷，并对照信任密钥列表验证。</summary>
    public static CatalogTrustResult VerifyCatalogSignature(string? catalogJson, IReadOnlyList<TrustedCatalogKey>? trustedKeys)
    {
        if (string.IsNullOrWhiteSpace(catalogJson))
            return Malformed(string.Empty, string.Empty, "能力目录内容为空");
        if (!TryComputePayload(catalogJson, out byte[] payload, out string payloadError))
            return Malformed(string.Empty, string.Empty, payloadError);

        if (!TryExtractTrustProperty(catalogJson, out bool hasTrust, out CatalogTrustEnvelope? envelope, out string trustError))
            return Malformed(string.Empty, string.Empty, trustError);
        if (!hasTrust)
            return CatalogTrustResult.Unsigned();
        if (envelope is null)
            return Malformed(string.Empty, string.Empty, trustError.Length > 0 ? trustError : "目录 trust 字段格式无效");

        string alg = envelope.Algorithm;
        if (alg != AlgorithmEcdsaP256 && alg != AlgorithmRsaPss)
            return Malformed(envelope.KeyId, alg, "不支持的目录签名算法：" + CapabilityLibrary.SanitizeText(alg, 40));

        TrustedCatalogKey? key = null;
        if (trustedKeys is not null)
        {
            for (int i = 0; i < trustedKeys.Count; i++)
            {
                if (string.Equals(trustedKeys[i].KeyId, envelope.KeyId, StringComparison.Ordinal))
                {
                    key = trustedKeys[i];
                    break;
                }
            }
        }
        if (key is null)
        {
            return new CatalogTrustResult(
                CatalogTrustStatus.UntrustedKey,
                envelope.KeyId,
                alg,
                string.Empty,
                string.Empty,
                "未知密钥：目录签名密钥 " + CapabilityLibrary.SanitizeText(envelope.KeyId, MaxKeyIdLength) + " 不在信任列表中");
        }

        string fingerprint = string.IsNullOrWhiteSpace(key.Fingerprint) ? string.Empty : key.Fingerprint;
        if (fingerprint.Length == 0 && TryComputeFingerprint(key.PublicKeyPem, out string computed, out _)) fingerprint = computed;

        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(envelope.Signature);
        }
        catch (FormatException)
        {
            return Malformed(envelope.KeyId, alg, "签名无效：signature 不是合法 Base64");
        }
        if (signature.Length == 0)
            return Malformed(envelope.KeyId, alg, "签名无效：signature 为空");

        bool ok;
        try
        {
            ok = VerifyBytes(payload, signature, alg, key.PublicKeyPem);
        }
        catch (Exception)
        {
            return new CatalogTrustResult(
                CatalogTrustStatus.InvalidSignature,
                envelope.KeyId,
                alg,
                key.Label ?? string.Empty,
                fingerprint,
                "签名无效：无法使用信任密钥完成校验（密钥或签名格式不匹配）");
        }
        if (!ok)
        {
            return new CatalogTrustResult(
                CatalogTrustStatus.InvalidSignature,
                envelope.KeyId,
                alg,
                key.Label ?? string.Empty,
                fingerprint,
                "签名无效：目录内容与签名不匹配，可能已被篡改");
        }
        return new CatalogTrustResult(
            CatalogTrustStatus.Verified,
            envelope.KeyId,
            alg,
            key.Label ?? string.Empty,
            fingerprint,
            "已验证：签名有效（" + (string.IsNullOrWhiteSpace(key.Label) ? envelope.KeyId : key.Label) + "）");
    }

    static CatalogTrustResult Malformed(string keyId, string algorithm, string summary) =>
        new(CatalogTrustStatus.Malformed, keyId, algorithm, string.Empty, string.Empty, summary);

    static bool TryExtractTrustProperty(string catalogJson, out bool hasTrust, out CatalogTrustEnvelope? envelope, out string error)
    {
        hasTrust = false;
        envelope = null;
        error = string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(catalogJson, PayloadDocOptions);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return true;
            if (!root.TryGetProperty("trust", out var trustEl) || trustEl.ValueKind == JsonValueKind.Null) return true;
            hasTrust = true;
            if (trustEl.ValueKind != JsonValueKind.Object)
            {
                error = "签名格式无效：目录 trust 字段必须是 JSON 对象";
                return false;
            }
            if (!TryReadEnvelopeString(trustEl, "algorithm", out string algorithm, out error) ||
                !TryReadEnvelopeString(trustEl, "keyId", out string keyId, out error) ||
                !TryReadEnvelopeString(trustEl, "signature", out string signature, out error))
            {
                error = "签名格式无效：" + error;
                return false;
            }
            if (algorithm.Length > 40 || keyId.Length > MaxKeyIdLength || signature.Length > MaxSignatureLength)
            {
                error = "签名格式无效：trust 字段内容过长";
                return false;
            }
            envelope = new CatalogTrustEnvelope(algorithm, keyId, signature);
            return true;
        }
        catch (JsonException)
        {
            error = "能力目录不是合法 JSON";
            return false;
        }
    }

    static bool VerifyBytes(byte[] payload, byte[] signature, string algorithm, string publicKeyPem)
    {
        string pem = (publicKeyPem ?? string.Empty).Trim();
        if (algorithm == AlgorithmEcdsaP256)
        {
            if (signature.Length != 64) return false;
            using var ec = ECDsa.Create();
            ec.ImportFromPem(pem);
            if (ec.KeySize != 256) throw new CryptographicException("not p256");
            return ec.VerifyData(payload, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        if (algorithm == AlgorithmRsaPss)
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(pem);
            if (rsa.KeySize < 2048) throw new CryptographicException("rsa key too small");
            return rsa.VerifyData(payload, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        }
        return false;
    }

    // ---------------------------------------------------------------- public key validation / fingerprint

    /// <summary>校验 PEM 公钥（SPKI PUBLIC KEY；支持 ECDSA P-256 与 RSA ≥ 2048 位），返回对应算法。</summary>
    public static bool TryValidatePublicKey(string? publicKeyPem, out string normalizedPem, out string algorithm, out string error)
    {
        normalizedPem = string.Empty;
        algorithm = string.Empty;
        error = string.Empty;
        string pem = (publicKeyPem ?? string.Empty).Trim().Replace("\r\n", "\n").Replace('\r', '\n');
        if (pem.Length == 0)
        {
            error = "公钥 PEM 不能为空";
            return false;
        }
        if (pem.Length > MaxPemLength)
        {
            error = "公钥 PEM 超过 " + MaxPemLength + " 字符上限";
            return false;
        }
        if (pem.Contains("PRIVATE KEY", StringComparison.OrdinalIgnoreCase))
        {
            error = "只接受公钥 PEM，不能填写私钥";
            return false;
        }
        if (!pem.Contains("-----BEGIN PUBLIC KEY-----", StringComparison.Ordinal) ||
            !pem.Contains("-----END PUBLIC KEY-----", StringComparison.Ordinal))
        {
            error = "公钥必须是 SPKI PEM 格式（-----BEGIN PUBLIC KEY----- 开头）";
            return false;
        }

        bool looksEc = true;
        try
        {
            using var ec = ECDsa.Create();
            ec.ImportFromPem(pem);
            var parameters = ec.ExportParameters(false);
            string? oid = parameters.Curve.Oid.Value;
            if (ec.KeySize != 256 || !string.Equals(oid, "1.2.840.10045.3.1.7", StringComparison.Ordinal))
            {
                error = "仅支持 ECDSA P-256（prime256v1）公钥";
                return false;
            }
            _ = ec.ExportSubjectPublicKeyInfo();
            normalizedPem = pem;
            algorithm = AlgorithmEcdsaP256;
            return true;
        }
        catch (Exception)
        {
            looksEc = false;
        }
        if (!looksEc)
        {
            try
            {
                using var rsa = RSA.Create();
                rsa.ImportFromPem(pem);
                if (rsa.KeySize < 2048)
                {
                    error = "RSA 公钥长度至少需要 2048 位";
                    return false;
                }
                normalizedPem = pem;
                algorithm = AlgorithmRsaPss;
                return true;
            }
            catch (Exception)
            {
                error = "公钥不是有效的 PEM 公钥（支持 ECDSA P-256 或 RSA ≥ 2048 位）";
                return false;
            }
        }
        error = "公钥不是有效的 PEM 公钥";
        return false;
    }

    /// <summary>计算公钥指纹：SPKI DER 的 SHA-256（小写十六进制）。</summary>
    public static string ComputeFingerprint(string publicKeyPem)
    {
        if (!TryComputeFingerprint(publicKeyPem, out string fingerprint, out string error))
            throw new FormatException(error);
        return fingerprint;
    }

    public static bool TryComputeFingerprint(string? publicKeyPem, out string fingerprint, out string error)
    {
        fingerprint = string.Empty;
        error = string.Empty;
        if (!TryValidatePublicKey(publicKeyPem, out string normalized, out string algorithm, out error)) return false;
        try
        {
            byte[] spki;
            if (algorithm == AlgorithmEcdsaP256)
            {
                using var ec = ECDsa.Create();
                ec.ImportFromPem(normalized);
                spki = ec.ExportSubjectPublicKeyInfo();
            }
            else
            {
                using var rsa = RSA.Create();
                rsa.ImportFromPem(normalized);
                spki = rsa.ExportSubjectPublicKeyInfo();
            }
            fingerprint = Convert.ToHexString(SHA256.HashData(spki)).ToLowerInvariant();
            return true;
        }
        catch (Exception ex)
        {
            error = "计算公钥指纹失败：" + ex.Message;
            return false;
        }
    }

    // ---------------------------------------------------------------- version / update status

    /// <summary>比较两个版本号（语义化版本，支持 v 前缀与预发布后缀）。</summary>
    public static int CompareVersions(string? a, string? b) => UpdateLogic.CompareVersions(a, b);

    static bool LooksLikeVersion(string? raw)
    {
        string s = UpdateLogic.NormalizeVersion(raw);
        if (s.Length == 0) return false;
        return s[0] >= '0' && s[0] <= '9';
    }

    /// <summary>
    /// 计算已安装能力包相对当前目录的更新状态：
    /// 目录版本更新时返回 UpdateAvailable；版本相同但目录文档版本（catalogVersion）更新也视为可更新；
    /// 缺少版本号返回 NoVersion；目录中不存在该能力包或版本号无法比较返回 Unknown。
    /// </summary>
    public static CapabilityUpdateStatus GetUpdateStatus(CapabilityPack? pack, InstalledCapability? installed, string? activeCatalogVersion)
    {
        string installedVersion = installed?.Version ?? string.Empty;
        string available = pack?.Version ?? string.Empty;
        string installedCatalogVersion = installed?.CatalogVersion ?? string.Empty;
        string catalogVersion = (activeCatalogVersion ?? string.Empty).Trim();
        if (installed is null)
            return new CapabilityUpdateStatus(CapabilityUpdateKind.Unknown, available, installedVersion, catalogVersion, "未安装");
        if (pack is null)
            return new CapabilityUpdateStatus(CapabilityUpdateKind.Unknown, available, installedVersion, catalogVersion, "目录中未找到该能力包");
        if (installedVersion.Trim().Length == 0 || available.Trim().Length == 0)
            return new CapabilityUpdateStatus(CapabilityUpdateKind.NoVersion, available, installedVersion, catalogVersion, "缺少可比较的版本号");
        if (!LooksLikeVersion(installedVersion) || !LooksLikeVersion(available))
            return new CapabilityUpdateStatus(CapabilityUpdateKind.Unknown, available, installedVersion, catalogVersion, "版本号格式无法比较");
        if (UpdateLogic.IsNewer(available, installedVersion))
        {
            return new CapabilityUpdateStatus(
                CapabilityUpdateKind.UpdateAvailable,
                available,
                installedVersion,
                catalogVersion,
                "可更新到 v" + available + "（已安装 v" + installedVersion + "）");
        }
        if (CompareVersions(available, installedVersion) == 0 &&
            installedCatalogVersion.Trim().Length > 0 &&
            LooksLikeVersion(installedCatalogVersion) &&
            LooksLikeVersion(catalogVersion) &&
            UpdateLogic.IsNewer(catalogVersion, installedCatalogVersion))
        {
            return new CapabilityUpdateStatus(
                CapabilityUpdateKind.UpdateAvailable,
                available,
                installedVersion,
                catalogVersion,
                "目录已更新到 v" + catalogVersion + "（安装时为 v" + installedCatalogVersion + "）");
        }
        return new CapabilityUpdateStatus(CapabilityUpdateKind.UpToDate, available, installedVersion, catalogVersion, "已是最新版本 v" + installedVersion);
    }
}

/// <summary>
/// 信任密钥列表（版本化 JSON 持久化；桌面端保存在 %LOCALAPPDATA%\AwaDock\awadock.catalogkeys.v1.json，演示宿主保存在内存）。
/// </summary>
public sealed record CatalogTrustStore(IReadOnlyList<TrustedCatalogKey> Keys)
{
    public static CatalogTrustStore Empty { get; } = new(Array.Empty<TrustedCatalogKey>());

    /// <summary>演示宿主的默认信任库：仅包含内置演示签名公钥。</summary>
    public static CatalogTrustStore CreateDemo() => new(new[]
    {
        new TrustedCatalogKey(
            CatalogTrust.DemoKeyId,
            CatalogTrust.DemoKeyLabel,
            CatalogTrust.DemoPublicKeyPem,
            CatalogTrust.ComputeFingerprint(CatalogTrust.DemoPublicKeyPem),
            "2026-12-25"),
    });

    public TrustedCatalogKey? Find(string? keyId)
    {
        string id = (keyId ?? string.Empty).Trim();
        if (id.Length == 0 || Keys is null) return null;
        for (int i = 0; i < Keys.Count; i++)
            if (string.Equals(Keys[i].KeyId, id, StringComparison.OrdinalIgnoreCase)) return Keys[i];
        return null;
    }

    /// <summary>添加信任公钥：校验 PEM、推导指纹与密钥 ID，拒绝重复 keyId / 指纹。</summary>
    public static bool AddKey(
        CatalogTrustStore? store,
        string? label,
        string? publicKeyPem,
        out CatalogTrustStore next,
        out TrustedCatalogKey? key,
        out string error,
        string? keyId = null,
        string? addedAt = null)
    {
        next = store ?? Empty;
        key = null;
        error = string.Empty;
        string trimmedLabel = CapabilityLibrary.SanitizeText((label ?? string.Empty).Trim(), CatalogTrust.MaxLabelLength);
        if (trimmedLabel.Length > CatalogTrust.MaxLabelLength)
        {
            error = "密钥名称不能超过 " + CatalogTrust.MaxLabelLength + " 个字符";
            return false;
        }
        if (!CatalogTrust.TryValidatePublicKey(publicKeyPem, out string pem, out _, out string pemError))
        {
            error = pemError;
            return false;
        }
        if (!CatalogTrust.TryComputeFingerprint(pem, out string fingerprint, out string fpError))
        {
            error = fpError;
            return false;
        }
        string id = (keyId ?? string.Empty).Trim();
        if (id.Length == 0) id = "k-" + fingerprint[..16];
        if (!IsValidKeyId(id))
        {
            error = "密钥 ID 无效：只能包含字母、数字、点、下划线和连字符，长度 1-" + CatalogTrust.MaxKeyIdLength;
            return false;
        }
        if (trimmedLabel.Length == 0) trimmedLabel = id;
        var existing = next.Keys ?? Array.Empty<TrustedCatalogKey>();
        if (existing.Count >= CatalogTrust.MaxKeys)
        {
            error = "信任密钥数量已达到上限（" + CatalogTrust.MaxKeys + " 个）";
            return false;
        }
        for (int i = 0; i < existing.Count; i++)
        {
            if (string.Equals(existing[i].KeyId, id, StringComparison.OrdinalIgnoreCase))
            {
                error = "已存在相同密钥 ID：" + id;
                return false;
            }
            if (string.Equals(existing[i].Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase))
            {
                error = "该公钥已在信任列表中";
                return false;
            }
        }
        string when = string.IsNullOrWhiteSpace(addedAt) ? DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture) : addedAt!.Trim();
        if (when.Length > 40) when = when[..40];
        key = new TrustedCatalogKey(id, trimmedLabel, pem, fingerprint, when);
        var list = new List<TrustedCatalogKey>(existing.Count + 1);
        list.AddRange(existing);
        list.Add(key);
        next = new CatalogTrustStore(list);
        return true;
    }

    /// <summary>移除指定 keyId 的信任密钥。</summary>
    public static bool RemoveKey(CatalogTrustStore? store, string? keyId, out CatalogTrustStore next, out string error)
    {
        next = store ?? Empty;
        error = string.Empty;
        string id = (keyId ?? string.Empty).Trim();
        if (id.Length == 0)
        {
            error = "密钥 ID 不能为空";
            return false;
        }
        var existing = next.Keys ?? Array.Empty<TrustedCatalogKey>();
        int index = -1;
        for (int i = 0; i < existing.Count; i++)
        {
            if (string.Equals(existing[i].KeyId, id, StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                break;
            }
        }
        if (index < 0)
        {
            error = "未找到信任密钥：" + id;
            return false;
        }
        var list = new List<TrustedCatalogKey>(existing.Count - 1);
        for (int i = 0; i < existing.Count; i++)
            if (i != index) list.Add(existing[i]);
        next = new CatalogTrustStore(list);
        return true;
    }

    public static bool IsValidKeyId(string? id)
    {
        string s = (id ?? string.Empty).Trim();
        if (s.Length == 0 || s.Length > CatalogTrust.MaxKeyIdLength) return false;
        foreach (char ch in s)
        {
            bool ok = (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') || ch == '.' || ch == '_' || ch == '-';
            if (!ok) return false;
        }
        return true;
    }

    public string ToJson()
    {
        var root = new JsonObject
        {
            ["version"] = CatalogTrust.StoreVersion,
        };
        var arr = new JsonArray();
        if (Keys is not null)
        {
            foreach (var k in Keys)
            {
                if (k is null) continue;
                arr.Add((JsonNode?)new JsonObject
                {
                    ["keyId"] = k.KeyId ?? string.Empty,
                    ["label"] = k.Label ?? string.Empty,
                    ["publicKeyPem"] = k.PublicKeyPem ?? string.Empty,
                    ["fingerprint"] = k.Fingerprint ?? string.Empty,
                    ["addedAt"] = k.AddedAt ?? string.Empty,
                });
            }
        }
        root["keys"] = arr;
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            root.WriteTo(writer);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public static bool TryParse(string? json, out CatalogTrustStore store, out string error)
    {
        store = Empty;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(json)) return true;
        if (Encoding.UTF8.GetByteCount(json) > CatalogTrust.MaxStoreBytes)
        {
            error = "信任密钥文件超过 " + WorkspaceFiles.FormatSize(CatalogTrust.MaxStoreBytes) + " 大小上限";
            return false;
        }
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
        }
        catch (JsonException)
        {
            error = "信任密钥文件不是合法 JSON";
            return false;
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "信任密钥文件顶层必须是 JSON 对象";
                return false;
            }
            var list = new List<TrustedCatalogKey>();
            if (!root.TryGetProperty("keys", out var keysEl) || keysEl.ValueKind == JsonValueKind.Null)
            {
                store = new CatalogTrustStore(list);
                return true;
            }
            if (keysEl.ValueKind != JsonValueKind.Array)
            {
                error = "信任密钥文件的 keys 必须是数组";
                return false;
            }
            int count = keysEl.GetArrayLength();
            if (count > CatalogTrust.MaxKeys)
            {
                error = "信任密钥数量超过上限（" + CatalogTrust.MaxKeys + " 个）";
                return false;
            }
            int index = 0;
            foreach (var el in keysEl.EnumerateArray())
            {
                string ctx = "keys[" + index + "]";
                if (el.ValueKind != JsonValueKind.Object)
                {
                    error = "信任密钥文件 " + ctx + " 必须是对象";
                    return false;
                }
                string keyId = ReadStoreString(el, "keyId").Trim();
                if (!IsValidKeyId(keyId))
                {
                    error = "信任密钥文件 " + ctx + " 的 keyId 无效";
                    return false;
                }
                string label = CapabilityLibrary.SanitizeText(ReadStoreString(el, "label").Trim(), CatalogTrust.MaxLabelLength);
                if (label.Length == 0) label = keyId;
                string pem = ReadStoreString(el, "publicKeyPem");
                if (!CatalogTrust.TryComputeFingerprint(pem, out string computed, out string fpError))
                {
                    error = "信任密钥文件 " + ctx + " 的公钥无效：" + fpError;
                    return false;
                }
                string storedFp = ReadStoreString(el, "fingerprint").Trim();
                if (storedFp.Length > 0 && !string.Equals(storedFp, computed, StringComparison.OrdinalIgnoreCase))
                {
                    error = "信任密钥文件 " + ctx + " 的指纹与公钥不匹配";
                    return false;
                }
                for (int i = 0; i < list.Count; i++)
                {
                    if (string.Equals(list[i].KeyId, keyId, StringComparison.OrdinalIgnoreCase))
                    {
                        error = "信任密钥文件包含重复 keyId：" + keyId;
                        return false;
                    }
                    if (string.Equals(list[i].Fingerprint, computed, StringComparison.OrdinalIgnoreCase))
                    {
                        error = "信任密钥文件包含重复公钥指纹";
                        return false;
                    }
                }
                string addedAt = CapabilityLibrary.SanitizeText(ReadStoreString(el, "addedAt").Trim(), 40);
                list.Add(new TrustedCatalogKey(keyId, label, pem.Trim().Replace("\r\n", "\n").Replace('\r', '\n'), computed, addedAt));
                index++;
            }
            store = new CatalogTrustStore(list);
            return true;
        }
    }

    static string ReadStoreString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.String) return string.Empty;
        return el.GetString() ?? string.Empty;
    }
}
