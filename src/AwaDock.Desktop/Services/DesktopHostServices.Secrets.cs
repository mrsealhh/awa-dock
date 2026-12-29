using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Services;

namespace AwaDock.Desktop.Services;

/// <summary>
/// 桌面端安全凭据保险库：通过纯 P/Invoke 调用 Windows Credential Manager（advapi32 的
/// CredWriteW / CredReadW / CredDeleteW / CredEnumerateW / CredFree），不新增任何 NuGet 依赖。
/// 密钥以 CRED_TYPE_GENERIC 保存到目标机器凭据库，TargetName 统一使用
/// <c>AwaDock:account:&lt;id&gt;</c>；中文/任意 Unicode 密钥按 UTF-16LE 写入 CredentialBlob。
/// 内存中的非托管 / 托管临时缓冲区在写入或读取后立即清零；错误消息与日志绝不包含密钥明文。
/// </summary>
public sealed partial class DesktopHostServices : ISecretVaultHost
{
    const uint CredTypeGeneric = 1;
    const uint CredPersistLocalMachine = 2;
    const int ErrorNotFound = 1168;

    public string Kind => "windows-credential";

    static bool UnsupportedPlatform(out string message)
    {
        if (OperatingSystem.IsWindows())
        {
            message = string.Empty;
            return false;
        }
        message = "当前平台不支持 Windows 凭据管理器";
        return true;
    }

    static string KeyErrorCode(int code) => "Windows 错误码 " + code.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public Task<SecretVaultResult> StoreSecretAsync(string key, string secret, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (UnsupportedPlatform(out string unsupported))
            return Task.FromResult(SecretVaultResult.Fail(unsupported));
        string target = SecretVaultKeys.NormalizeAccountKey(key);
        if (string.IsNullOrWhiteSpace(target) || target.Length <= SecretVaultKeys.AccountPrefix.Length)
            return Task.FromResult(SecretVaultResult.Fail("凭据引用键不能为空"));
        if (string.IsNullOrEmpty(secret))
            return Task.FromResult(SecretVaultResult.Fail("密钥不能为空"));

        byte[] blob = Encoding.Unicode.GetBytes(secret);
        GCHandle pinned = default;
        IntPtr targetPtr = IntPtr.Zero;
        try
        {
            pinned = GCHandle.Alloc(blob, GCHandleType.Pinned);
            targetPtr = Marshal.StringToHGlobalUni(target);
            var credential = new CREDENTIALW
            {
                Flags = 0,
                Type = CredTypeGeneric,
                TargetName = targetPtr,
                Comment = IntPtr.Zero,
                CredentialBlobSize = (uint)blob.Length,
                CredentialBlob = pinned.AddrOfPinnedObject(),
                Persist = CredPersistLocalMachine,
                AttributeCount = 0,
                Attributes = IntPtr.Zero,
                TargetAlias = IntPtr.Zero,
                UserName = IntPtr.Zero,
            };
            if (!CredWriteW(ref credential, 0))
            {
                int err = Marshal.GetLastWin32Error();
                return Task.FromResult(SecretVaultResult.Fail("写入 Windows 凭据管理器失败（" + KeyErrorCode(err) + "）"));
            }
            return Task.FromResult(SecretVaultResult.Success());
        }
        catch (Exception ex)
        {
            return Task.FromResult(SecretVaultResult.Fail("写入 Windows 凭据管理器失败：" + ex.Message));
        }
        finally
        {
            if (pinned.IsAllocated) pinned.Free();
            if (targetPtr != IntPtr.Zero) Marshal.FreeHGlobal(targetPtr);
            if (blob.Length > 0) CryptographicOperations.ZeroMemory(blob);
        }
    }

    public Task<SecretVaultSecretResult> GetSecretAsync(string key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (UnsupportedPlatform(out string unsupported))
            return Task.FromResult(new SecretVaultSecretResult(false, null, unsupported));
        string target = SecretVaultKeys.NormalizeAccountKey(key);
        IntPtr credPtr = IntPtr.Zero;
        byte[]? blob = null;
        try
        {
            if (!CredReadW(target, CredTypeGeneric, 0, out credPtr) || credPtr == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                string message = err == ErrorNotFound ? "未找到已保存的凭据" : "读取 Windows 凭据管理器失败（" + KeyErrorCode(err) + "）";
                return Task.FromResult(new SecretVaultSecretResult(false, null, message));
            }
            var credential = Marshal.PtrToStructure<CREDENTIALW>(credPtr);
            if (credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize == 0)
                return Task.FromResult(new SecretVaultSecretResult(false, null, "凭据内容为空"));
            blob = new byte[credential.CredentialBlobSize];
            Marshal.Copy(credential.CredentialBlob, blob, 0, blob.Length);
            string secret = Encoding.Unicode.GetString(blob);
            return Task.FromResult(new SecretVaultSecretResult(true, secret, string.Empty));
        }
        catch (Exception ex)
        {
            return Task.FromResult(new SecretVaultSecretResult(false, null, "读取 Windows 凭据管理器失败：" + ex.Message));
        }
        finally
        {
            if (blob is not null && blob.Length > 0) CryptographicOperations.ZeroMemory(blob);
            if (credPtr != IntPtr.Zero) CredFree(credPtr);
        }
    }

    public Task<SecretVaultResult> DeleteSecretAsync(string key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (UnsupportedPlatform(out string unsupported))
            return Task.FromResult(SecretVaultResult.Fail(unsupported));
        string target = SecretVaultKeys.NormalizeAccountKey(key);
        try
        {
            if (CredDeleteW(target, CredTypeGeneric, 0))
                return Task.FromResult(SecretVaultResult.Success());
            int err = Marshal.GetLastWin32Error();
            if (err == ErrorNotFound)
                return Task.FromResult(SecretVaultResult.Success("凭据不存在"));
            return Task.FromResult(SecretVaultResult.Fail("删除 Windows 凭据失败（" + KeyErrorCode(err) + "）"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(SecretVaultResult.Fail("删除 Windows 凭据失败：" + ex.Message));
        }
    }

    public Task<SecretVaultKeysResult> ListSecretKeysAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (UnsupportedPlatform(out string unsupported))
            return Task.FromResult(SecretVaultKeysResult.Fail(unsupported));
        IntPtr credsPtr = IntPtr.Zero;
        try
        {
            if (!CredEnumerateW(SecretVaultKeys.AccountPrefix + "*", 0, out uint count, out credsPtr))
            {
                int err = Marshal.GetLastWin32Error();
                if (err == ErrorNotFound)
                    return Task.FromResult(SecretVaultKeysResult.Success(Array.Empty<string>()));
                return Task.FromResult(SecretVaultKeysResult.Fail("枚举 Windows 凭据失败（" + KeyErrorCode(err) + "）"));
            }
            var keys = new List<string>();
            int size = IntPtr.Size;
            for (uint i = 0; i < count; i++)
            {
                IntPtr credPtr = Marshal.ReadIntPtr(credsPtr, checked((int)i * size));
                if (credPtr == IntPtr.Zero) continue;
                var credential = Marshal.PtrToStructure<CREDENTIALW>(credPtr);
                string? name = credential.TargetName == IntPtr.Zero ? null : Marshal.PtrToStringUni(credential.TargetName);
                if (!string.IsNullOrEmpty(name) && name!.StartsWith(SecretVaultKeys.AccountPrefix, StringComparison.Ordinal))
                    keys.Add(name);
            }
            keys.Sort(StringComparer.OrdinalIgnoreCase);
            return Task.FromResult(SecretVaultKeysResult.Success(keys));
        }
        catch (Exception ex)
        {
            return Task.FromResult(SecretVaultKeysResult.Fail("枚举 Windows 凭据失败：" + ex.Message));
        }
        finally
        {
            if (credsPtr != IntPtr.Zero) CredFree(credsPtr);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct CREDENTIALW
    {
        public uint Flags;
        public uint Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredWriteW(ref CREDENTIALW userCredential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredReadW(string targetName, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredDeleteW(string targetName, uint type, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredEnumerateW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredEnumerateW(string? filter, uint flags, out uint count, out IntPtr credentials);

    [DllImport("advapi32.dll", EntryPoint = "CredFree", SetLastError = false)]
    static extern void CredFree(IntPtr buffer);
}
