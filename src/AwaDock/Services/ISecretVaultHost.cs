using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AwaDock.Services;

/// <summary>
/// 写入 / 删除凭据保险库的结果。Message 只用于展示错误原因，绝不包含密钥明文。
/// </summary>
public sealed record SecretVaultResult(bool Ok, string Message = "")
{
    public static SecretVaultResult Success(string message = "") => new(true, message);
    public static SecretVaultResult Fail(string message) => new(false, message);
}

/// <summary>
/// 读取凭据的结果。Secret 仅在调用方需要时短暂存在；ToString 不输出明文。
/// </summary>
public sealed record SecretVaultSecretResult(bool Ok, string? Secret = null, string Message = "")
{
    public bool Found => Ok && !string.IsNullOrEmpty(Secret);

    public override string ToString() =>
        "SecretVaultSecretResult { Ok = " + Ok + ", Found = " + Found + ", Message = " + Message + " }";
}

/// <summary>
/// 列出凭据键名的结果。只包含引用键名，不包含密钥值。
/// </summary>
public sealed record SecretVaultKeysResult(bool Ok, IReadOnlyList<string> Keys, string Message = "")
{
    public static SecretVaultKeysResult Success(IReadOnlyList<string> keys) => new(true, keys, string.Empty);
    public static SecretVaultKeysResult Fail(string message) => new(false, Array.Empty<string>(), message);
}

/// <summary>
/// 账户凭据键名约定：<c>AwaDock:account:&lt;id&gt;</c>。
/// 偏好文件（awadock.profiles.v1）只记录该引用键名与状态，不记录密钥明文。
/// </summary>
public static class SecretVaultKeys
{
    public const string AccountPrefix = "AwaDock:account:";

    public static string Account(string accountId) => AccountPrefix + (accountId ?? string.Empty).Trim();

    public static string NormalizeAccountKey(string? key)
    {
        string trimmed = (key ?? string.Empty).Trim();
        if (trimmed.StartsWith("AwaDock:", StringComparison.Ordinal)) return trimmed;
        return AccountPrefix + trimmed;
    }
}

/// <summary>
/// 可选宿主能力：安全凭据保险库（桌面端为 Windows 凭据管理器，演示/浏览器端为会话内存保险库）。
/// 未实现该接口的宿主不需要改动；模型账户中心会在保存 API Key 时给出明确的“不支持”错误。
///
/// 安全约束（所有实现都必须遵守）：
/// 1. 不得把密钥明文写入偏好文件、诊断日志、Toast、错误消息、崩溃报告或 SupportBundle。
/// 2. 返回结果与异常消息只能描述操作结果，不得回显密钥。
/// 3. 桌面端使用系统凭据管理器保存密文；演示端只在进程内存中保存，不写磁盘，Dispose 后清空。
/// </summary>
public interface ISecretVaultHost
{
    /// <summary>保险库类型标识，例如 windows-credential / memory（用于偏好中的引用元数据，不含敏感信息）。</summary>
    string Kind { get; }

    /// <summary>把密钥写入保险库；key 必须是 <c>AwaDock:account:&lt;id&gt;</c> 形式的引用键。</summary>
    Task<SecretVaultResult> StoreSecretAsync(string key, string secret, CancellationToken ct);

    /// <summary>按引用键读取密钥；返回结果不得被记录到日志或诊断包。</summary>
    Task<SecretVaultSecretResult> GetSecretAsync(string key, CancellationToken ct);

    /// <summary>按引用键删除密钥；删除不存在的条目应视为成功（幂等）。</summary>
    Task<SecretVaultResult> DeleteSecretAsync(string key, CancellationToken ct);

    /// <summary>列出当前账户前缀下的所有引用键名（不含密钥值）。</summary>
    Task<SecretVaultKeysResult> ListSecretKeysAsync(CancellationToken ct);
}
