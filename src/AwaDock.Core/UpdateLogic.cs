using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace AwaDock.Core;

/// <summary>GitHub Releases 上的一个可更新版本。</summary>
public sealed record UpdateRelease(
    string Version,
    string TagName,
    string Title,
    string Notes,
    string HtmlUrl,
    string ExeUrl,
    string ChecksumsUrl,
    string PublishedAt,
    long SizeBytes)
{
    /// <summary>GitHub Releases 资产自带 SHA-256 digest（格式 sha256:&lt;64 hex&gt;），无 SHA256SUMS 资产时用它校验。</summary>
    public string DigestSha256 { get; init; } = string.Empty;
}

/// <summary>一次检查更新的结果；Supported=false 表示当前宿主不支持应用内更新。</summary>
public sealed record UpdateCheckResult(bool Supported, bool HasUpdate, UpdateRelease? Release, string Message)
{
    /// <summary>是否为临时性失败（网络 / 超时 / 限流等），后台可自动重试且不应清除已发现的更新。</summary>
    public bool TransientFailure { get; init; }
}

/// <summary>下载并校验更新包的结果。</summary>
public sealed record UpdateDownloadResult(bool Ok, string FilePath, string Sha256, string Message);

/// <summary>下载进度回调载荷。</summary>
public sealed record UpdateProgress(int Percent, long BytesReceived, long TotalBytes, string Phase);

/// <summary>版本比较、SHA256SUMS 解析与摘要校验，全部为 NativeAOT 友好的纯逻辑。</summary>
public static class UpdateLogic
{
    public const string CheckSumsFileName = "SHA256SUMS.txt";
    public const string ExeFileName = "AwaDock.exe";

    /// <summary>单个更新包允许的最大字节数（512 MB），防止异常响应写满磁盘。</summary>
    public const long MaxUpdateBytes = 512L * 1024 * 1024;

    /// <summary>只允许通过 HTTPS 下载更新包与校验文件。</summary>
    public static bool IsHttpsUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url) &&
        Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps &&
        !string.IsNullOrWhiteSpace(uri.Host);

    /// <summary>去掉可选的 v 前缀与 +build 元数据，保留预发布后缀。</summary>
    public static string NormalizeVersion(string? raw)
    {
        string s = (raw ?? string.Empty).Trim();
        if (s.Length == 0) return string.Empty;
        if (s[0] == 'v' || s[0] == 'V') s = s[1..];
        int plus = s.IndexOf('+');
        if (plus >= 0) s = s[..plus];
        return s.Trim();
    }

    /// <summary>
    /// 比较两个版本号：支持可选 v 前缀、2-4 段数字与 -prerelease 后缀。
    /// 返回负数表示 a &lt; b，0 表示相等，正数表示 a &gt; b；无法解析的段按 0 处理，不抛异常。
    /// </summary>
    public static int CompareVersions(string? a, string? b)
    {
        var pa = ParseVersion(a);
        var pb = ParseVersion(b);

        for (int i = 0; i < 4; i++)
        {
            int c = pa.Numbers[i].CompareTo(pb.Numbers[i]);
            if (c != 0) return c;
        }

        // 正式版高于同号预发布版。
        if (!pa.HasPre && !pb.HasPre) return 0;
        if (!pa.HasPre) return 1;
        if (!pb.HasPre) return -1;
        return ComparePrerelease(pa.Pre, pb.Pre);
    }

    /// <summary>remote 是否比 current 更新。</summary>
    public static bool IsNewer(string? remote, string? current)
    {
        var r = ParseVersion(remote);
        var c = ParseVersion(current);
        // 任一侧完全没有可解析数字时不做更新提示，避免误报。
        if (!r.Valid || !c.Valid) return false;
        return CompareVersions(remote, current) > 0;
    }

    readonly record struct ParsedVersion(int[] Numbers, bool HasPre, string Pre, bool Valid);

    static ParsedVersion ParseVersion(string? raw)
    {
        string s = NormalizeVersion(raw);
        string pre = string.Empty;
        bool hasPre = false;
        int dash = s.IndexOf('-');
        if (dash >= 0)
        {
            hasPre = true;
            pre = s[(dash + 1)..].Trim();
            s = s[..dash];
        }

        int[] nums = new int[4];
        bool valid = false;
        string[] parts = s.Split('.');
        for (int i = 0; i < parts.Length && i < 4; i++)
        {
            string p = parts[i].Trim();
            if (p.Length == 0) continue;
            // 仅接受纯数字段，避免 "1.3.0-beta.1" 之类的段被误解析；
            // 若带非数字字符，截取前导数字。
            int n = 0;
            int digits = 0;
            foreach (char ch in p)
            {
                if (ch < '0' || ch > '9') break;
                if (n > (int.MaxValue - 9) / 10) break;
                n = n * 10 + (ch - '0');
                digits++;
            }
            if (digits > 0)
            {
                nums[i] = n;
                valid = true;
            }
        }
        if (!valid) return new ParsedVersion(nums, false, string.Empty, false);
        return new ParsedVersion(nums, hasPre, pre, true);
    }

    static int ComparePrerelease(string a, string b)
    {
        if (a.Length == 0 && b.Length == 0) return 0;
        if (a.Length == 0) return -1;
        if (b.Length == 0) return 1;
        string[] ai = a.Split('.');
        string[] bi = b.Split('.');
        int n = Math.Min(ai.Length, bi.Length);
        for (int i = 0; i < n; i++)
        {
            bool an = int.TryParse(ai[i], NumberStyles.None, CultureInfo.InvariantCulture, out int av);
            bool bn = int.TryParse(bi[i], NumberStyles.None, CultureInfo.InvariantCulture, out int bv);
            if (an && bn)
            {
                int c = av.CompareTo(bv);
                if (c != 0) return c;
            }
            else if (an != bn)
            {
                // 数字标识符低于字母数字标识符（SemVer 2.0）。
                return an ? -1 : 1;
            }
            else
            {
                int c = string.Compare(ai[i], bi[i], StringComparison.OrdinalIgnoreCase);
                if (c != 0) return c < 0 ? -1 : 1;
            }
        }
        return ai.Length.CompareTo(bi.Length);
    }

    /// <summary>
    /// 从 SHA256SUMS.txt 中解析指定文件的 64 位十六进制摘要。
    /// 支持 "&lt;hash&gt;  file"、"&lt;hash&gt; *file" 与任意空白分隔，忽略其他文件与畸形行；
    /// 返回统一小写摘要，找不到或格式非法时返回 null。
    /// </summary>
    public static string? ParseSha256Sums(string? text, string fileName)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(fileName)) return null;
        string target = Path.GetFileName(fileName.Trim());
        foreach (string rawLine in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            // 允许 hash 后跟空格或制表符，再跟可选 * 与文件名。
            int sep = 0;
            while (sep < line.Length && line[sep] != ' ' && line[sep] != '\t') sep++;
            if (sep != 64) continue;
            string hash = line[..sep];
            if (!IsHex64(hash)) continue;
            string rest = line[sep..].TrimStart(' ', '\t');
            if (rest.Length == 0) continue;
            if (rest[0] == '*') rest = rest[1..];
            // 兼容带路径的条目，只比较文件名部分。
            string name = Path.GetFileName(rest.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)).Trim();
            if (!string.Equals(name, target, StringComparison.OrdinalIgnoreCase)) continue;
            return hash.ToLowerInvariant();
        }
        return null;
    }

    /// <summary>规范化 GitHub 资产 digest 字段：接受 "sha256:&lt;64 hex&gt;" 或纯 64 位十六进制，非法返回空字符串。</summary>
    public static string NormalizeAssetDigest(string? digest)
    {
        string s = (digest ?? string.Empty).Trim();
        if (s.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) s = s[7..].Trim();
        if (!IsHex64(s)) return string.Empty;
        return s.ToLowerInvariant();
    }

    /// <summary>兼容旧逻辑：从 GitHub 资产 digest 或 SHA256SUMS.txt 文本解析 AwaDock.exe 的 SHA-256。</summary>
    public static string? ResolveExpectedSha256(string? assetDigest, string? checksumsText, string? fileName = null)
    {
        string digest = NormalizeAssetDigest(assetDigest);
        if (digest.Length == 64) return digest;
        return ParseSha256Sums(checksumsText, fileName ?? ExeFileName);
    }

    static bool IsHex64(string s)
    {
        if (s.Length != 64) return false;
        foreach (char ch in s)
        {
            bool ok = (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F');
            if (!ok) return false;
        }
        return true;
    }

    /// <summary>计算字节数组的 SHA-256（小写十六进制）。</summary>
    public static string ComputeSha256(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        byte[] hash = SHA256.HashData(data);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>计算流的 SHA-256（小写十六进制），不关闭流。</summary>
    public static string ComputeSha256(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>计算文件的 SHA-256（小写十六进制）。</summary>
    public static string ComputeFileSha256(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return ComputeSha256(fs);
    }

    /// <summary>把版本号转成安全的文件名片段。</summary>
    public static string SafeFileToken(string? version)
    {
        string v = NormalizeVersion(version);
        if (v.Length == 0) return "unknown";
        var sb = new StringBuilder(v.Length);
        foreach (char ch in v)
        {
            bool ok = (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || ch == '.' || ch == '-' || ch == '_';
            sb.Append(ok ? ch : '_');
        }
        return sb.ToString();
    }
}
