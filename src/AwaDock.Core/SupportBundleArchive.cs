using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AwaDock.Core;

/// <summary>内存中构建的诊断包压缩包结果：ZIP 字节、包内文本、清单 JSON 与累计脱敏统计。</summary>
public sealed record SupportBundleArchiveResult(
    byte[] Zip,
    string Markdown,
    string Json,
    string Manifest,
    string AppVersion,
    DateTimeOffset GeneratedAt,
    SupportBundleRedactionStats Redaction);

/// <summary>
/// 诊断包归档：把 bundle.md / bundle.json / manifest.json 打包为确定性 ZIP（固定条目时间戳与顺序），
/// 并在写入前校验总大小上限。文件名与保存路径工具也在此集中校验。
/// </summary>
public static class SupportBundleArchive
{
    public const string MarkdownEntryName = "bundle.md";
    public const string JsonEntryName = "bundle.json";
    public const string ManifestEntryName = "manifest.json";
    public static readonly DateTimeOffset FixedEntryTimestamp = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    static readonly UTF8Encoding Utf8NoBom = new(false);

    /// <summary>构建确定性 ZIP 诊断包；总大小超过 MaxArchiveBytes 时抛出 InvalidOperationException。</summary>
    public static SupportBundleArchiveResult Build(SupportBundleInput? input, SupportBundleOptions? options = null)
    {
        var opts = options ?? new SupportBundleOptions();
        var generatedAt = opts.GeneratedAt ?? DateTimeOffset.Now;
        var normalized = opts with { GeneratedAt = generatedAt };
        int maxBytes = Math.Max(64 * 1024, normalized.MaxArchiveBytes);

        var mdResult = SupportBundle.BuildMarkdownResult(input, normalized);
        var jsonResult = SupportBundle.BuildJsonResult(input, normalized);
        var stats = mdResult.Redaction.Add(jsonResult.Redaction);
        string appVersion = input?.AppVersion ?? string.Empty;

        byte[] mdBytes = Utf8NoBom.GetBytes(mdResult.Text);
        byte[] jsonBytes = Utf8NoBom.GetBytes(jsonResult.Text);
        string manifest = BuildManifest(appVersion, generatedAt, stats, mdBytes, jsonBytes);
        byte[] manifestBytes = Utf8NoBom.GetBytes(manifest);

        long total = (long)mdBytes.Length + jsonBytes.Length + manifestBytes.Length;
        if (total > maxBytes)
            throw new InvalidOperationException("诊断包压缩内容超出大小上限（" + maxBytes.ToString(CultureInfo.InvariantCulture) + " 字节）");

        byte[] zip = BuildZip(mdBytes, jsonBytes, manifestBytes);
        if (zip.Length > maxBytes)
            throw new InvalidOperationException("诊断包压缩包超出大小上限（" + maxBytes.ToString(CultureInfo.InvariantCulture) + " 字节）");

        return new SupportBundleArchiveResult(zip, mdResult.Text, jsonResult.Text, manifest, appVersion, generatedAt, stats);
    }

    static string BuildManifest(
        string appVersion,
        DateTimeOffset generatedAt,
        SupportBundleRedactionStats stats,
        byte[] mdBytes,
        byte[] jsonBytes)
    {
        var files = new (string Name, byte[] Bytes)[]
        {
            (MarkdownEntryName, mdBytes),
            (JsonEntryName, jsonBytes),
        };
        using var stream = new MemoryStream(1024);
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            w.WriteStartObject();
            w.WriteNumber("formatVersion", SupportBundle.FormatVersion);
            w.WriteString("appVersion", appVersion);
            w.WriteString("generatedAt", generatedAt.ToString("O", CultureInfo.InvariantCulture));
            w.WritePropertyName("files");
            w.WriteStartArray();
            foreach (var file in files)
            {
                w.WriteStartObject();
                w.WriteString("name", file.Name);
                w.WriteNumber("size", file.Bytes.Length);
                w.WriteString("sha256", Sha256Hex(file.Bytes));
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WritePropertyName("redaction");
            w.WriteStartObject();
            w.WriteNumber("total", stats.Total);
            w.WriteNumber("tokenPrefix", stats.TokenPrefix);
            w.WriteNumber("bearer", stats.Bearer);
            w.WriteNumber("sensitiveKey", stats.SensitiveKey);
            w.WriteNumber("highEntropy", stats.HighEntropy);
            w.WriteNumber("homePath", stats.HomePath);
            w.WriteNumber("pem", stats.Pem);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    static byte[] BuildZip(byte[] mdBytes, byte[] jsonBytes, byte[] manifestBytes)
    {
        using var output = new MemoryStream(4096);
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: Utf8NoBom))
        {
            AddEntry(archive, MarkdownEntryName, mdBytes);
            AddEntry(archive, JsonEntryName, jsonBytes);
            AddEntry(archive, ManifestEntryName, manifestBytes);
        }
        return output.ToArray();
    }

    static void AddEntry(ZipArchive archive, string name, byte[] content)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = FixedEntryTimestamp;
        using var stream = entry.Open();
        stream.Write(content, 0, content.Length);
    }

    public static string Sha256Hex(byte[] data)
    {
        byte[] hash = SHA256.HashData(data);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    // ---------------------------------------------------------------- file name / save path

    /// <summary>规范化格式别名：md / markdown、json、zip；未知格式返回空字符串。</summary>
    public static string NormalizeFormat(string? format)
    {
        string f = (format ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant();
        return f switch
        {
            "md" or "markdown" => "md",
            "json" => "json",
            "zip" => "zip",
            _ => string.Empty,
        };
    }

    /// <summary>默认文件名：awadock-support-&lt;yyyyMMdd-HHmmss&gt;.&lt;md|json|zip&gt;（已清理非法字符）。</summary>
    public static string DefaultFileName(string? format, DateTimeOffset? generatedAt = null)
    {
        string ext = NormalizeFormat(format);
        if (ext.Length == 0) ext = "md";
        string stamp = (generatedAt ?? DateTimeOffset.Now).ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        return "awadock-support-" + SanitizeFileComponent(stamp) + "." + ext;
    }

    /// <summary>清理文件名片段：仅保留字母、数字、'-'、'_'、'.'，其余替换为 '-'。</summary>
    public static string SanitizeFileComponent(string? value)
    {
        string raw = (value ?? string.Empty).Trim();
        if (raw.Length == 0) return "bundle";
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            if (char.IsLetterOrDigit(c) && c < 128) sb.Append(c);
            else if (c == '-' || c == '_' || c == '.') sb.Append(c);
            else sb.Append('-');
        }
        string cleaned = sb.ToString().Trim('-', '.');
        return cleaned.Length == 0 ? "bundle" : cleaned;
    }

    /// <summary>
    /// 解析保存路径：空路径使用基础目录 + 默认文件名；相对路径必须位于基础目录内且不允许 ".."；
    /// 绝对路径允许任意位置，但同样拒绝 ".." 穿越；目录路径自动拼接默认文件名。
    /// 仅允许 .md / .json / .zip 扩展名。失败时返回空字符串并给出错误信息。
    /// </summary>
    public static string ResolveSavePath(string? baseDirectory, string? requestedPath, string defaultFileName, out string error)
    {
        error = string.Empty;
        string baseRaw = (baseDirectory ?? string.Empty).Trim();
        if (baseRaw.Length == 0)
        {
            error = "未配置诊断包保存目录";
            return string.Empty;
        }
        string defaultName = SanitizeFileComponent(Path.GetFileNameWithoutExtension(defaultFileName)) + "." + DefaultExtensionOf(defaultFileName);
        string baseFull;
        try
        {
            baseFull = Path.GetFullPath(baseRaw);
        }
        catch (Exception)
        {
            error = "诊断包保存目录无效";
            return string.Empty;
        }

        string requested = (requestedPath ?? string.Empty).Trim().Trim('"');
        if (requested.Length == 0)
            return Path.Combine(baseFull, defaultName);

        if (requested.IndexOf('\0') >= 0 || requested.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            error = "保存路径包含非法字符";
            return string.Empty;
        }
        string[] segments = requested.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        foreach (string seg in segments)
        {
            if (seg == "..")
            {
                error = "保存路径不允许包含上级目录引用（..）";
                return string.Empty;
            }
        }
        if (requested.Contains(':', StringComparison.Ordinal) && !Path.IsPathRooted(requested))
        {
            error = "保存路径包含非法的驱动器前缀";
            return string.Empty;
        }

        string candidate;
        try
        {
            bool rooted = Path.IsPathRooted(requested);
            string full = rooted ? Path.GetFullPath(requested) : Path.GetFullPath(Path.Combine(baseFull, requested));
            if (!rooted)
            {
                string baseWithSep = baseFull.EndsWith(Path.DirectorySeparatorChar) ? baseFull : baseFull + Path.DirectorySeparatorChar;
                if (!full.StartsWith(baseWithSep, StringComparison.OrdinalIgnoreCase))
                {
                    error = "保存路径必须位于默认诊断包目录内";
                    return string.Empty;
                }
            }
            bool looksDirectory = requested.EndsWith('/') || requested.EndsWith('\\') || Directory.Exists(full);
            if (looksDirectory)
            {
                candidate = Path.Combine(full, defaultName);
            }
            else if (Path.GetExtension(full).Length == 0)
            {
                candidate = full + "." + DefaultExtensionOf(defaultName);
            }
            else
            {
                candidate = full;
            }
        }
        catch (Exception)
        {
            error = "保存路径无效";
            return string.Empty;
        }

        string ext = Path.GetExtension(candidate).ToLowerInvariant();
        if (ext is not (".md" or ".json" or ".zip"))
        {
            error = "仅支持保存为 .md、.json 或 .zip 诊断包";
            return string.Empty;
        }
        string fileName = Path.GetFileName(candidate);
        if (fileName.Length == 0 || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            error = "保存文件名无效";
            return string.Empty;
        }
        return candidate;
    }

    static string DefaultExtensionOf(string defaultFileName)
    {
        string ext = Path.GetExtension(defaultFileName).TrimStart('.').ToLowerInvariant();
        return ext is "md" or "json" or "zip" ? ext : "md";
    }
}
