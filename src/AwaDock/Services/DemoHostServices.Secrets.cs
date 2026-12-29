using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AwaDock.Services;

/// <summary>
/// 演示 / 浏览器端内存凭据保险库：只在当前进程会话内保存，不写磁盘；Dispose 时清空。
/// 浏览器端没有系统凭据管理器，因此所有密钥仅在当前演示会话有效。
/// </summary>
public sealed partial class DemoHostServices : ISecretVaultHost, IDisposable
{
    readonly object _secretsGate = new();
    readonly Dictionary<string, string> _demoSecrets = new(StringComparer.OrdinalIgnoreCase);
    bool _secretsDisposed;

    public string Kind => "memory";

    /// <summary>当前会话保险库中的键数量（用于测试 / 预览，不暴露任何密钥值）。</summary>
    public int SecretCount
    {
        get
        {
            lock (_secretsGate) return _demoSecrets.Count;
        }
    }

    public Task<SecretVaultResult> StoreSecretAsync(string key, string secret, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string target = SecretVaultKeys.NormalizeAccountKey(key);
        if (string.IsNullOrWhiteSpace(target) || target.Length <= SecretVaultKeys.AccountPrefix.Length)
            return Task.FromResult(SecretVaultResult.Fail("凭据引用键不能为空"));
        if (string.IsNullOrEmpty(secret))
            return Task.FromResult(SecretVaultResult.Fail("密钥不能为空"));
        lock (_secretsGate)
        {
            if (_secretsDisposed)
                return Task.FromResult(SecretVaultResult.Fail("演示凭据保险库已释放"));
            _demoSecrets[target] = secret;
        }
        return Task.FromResult(SecretVaultResult.Success());
    }

    public Task<SecretVaultSecretResult> GetSecretAsync(string key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string target = SecretVaultKeys.NormalizeAccountKey(key);
        lock (_secretsGate)
        {
            if (_secretsDisposed)
                return Task.FromResult(new SecretVaultSecretResult(false, null, "演示凭据保险库已释放"));
            if (_demoSecrets.TryGetValue(target, out string? value) && !string.IsNullOrEmpty(value))
                return Task.FromResult(new SecretVaultSecretResult(true, value, string.Empty));
        }
        return Task.FromResult(new SecretVaultSecretResult(false, null, "未找到已保存的凭据"));
    }

    public Task<SecretVaultResult> DeleteSecretAsync(string key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string target = SecretVaultKeys.NormalizeAccountKey(key);
        lock (_secretsGate)
        {
            if (_secretsDisposed)
                return Task.FromResult(SecretVaultResult.Fail("演示凭据保险库已释放"));
            _demoSecrets.Remove(target);
        }
        return Task.FromResult(SecretVaultResult.Success());
    }

    public Task<SecretVaultKeysResult> ListSecretKeysAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_secretsGate)
        {
            if (_secretsDisposed)
                return Task.FromResult(SecretVaultKeysResult.Fail("演示凭据保险库已释放"));
            if (_demoSecrets.Count == 0)
                return Task.FromResult(SecretVaultKeysResult.Success(Array.Empty<string>()));
            var keys = new List<string>(_demoSecrets.Keys);
            keys.Sort(StringComparer.OrdinalIgnoreCase);
            return Task.FromResult(SecretVaultKeysResult.Success(keys));
        }
    }

    /// <summary>清空当前会话保存的全部密钥（不触碰磁盘）。</summary>
    public void Dispose()
    {
        lock (_secretsGate)
        {
            _demoSecrets.Clear();
            _secretsDisposed = true;
        }
    }
}
