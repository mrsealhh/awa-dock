using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace AwaDock.Core;

/// <summary>工作区中的一个可预览文件（相对路径统一使用 / 分隔）。</summary>
public sealed record WorkspaceFileEntry(
    string RelativePath,
    string Name,
    bool IsDirectory,
    long SizeBytes,
    string? Language);

/// <summary>读取单个工作区文件后的内容与状态：二进制 / 截断 / 错误都通过数据字段表达。</summary>
public sealed record WorkspaceFileContent(
    string RelativePath,
    string Text,
    string Language,
    long SizeBytes,
    bool IsBinary,
    bool IsTruncated,
    string Error);

/// <summary>
/// 工作区文件浏览的纯逻辑：忽略目录、语言识别、二进制探测、路径越界校验、预览截断与文本解码。
/// 不依赖 UI / 进程，Desktop 与 Browser / 演示宿主共用。
/// </summary>
public static class WorkspaceFiles
{
    /// <summary>单个文件预览读取上限（512 KB），超出部分截断并标记 IsTruncated。</summary>
    public const int MaxPreviewBytes = 512 * 1024;

    /// <summary>单个文件可编辑保存上限（1 MB）；超过后仍可预览（截断），但不允许整文件保存。</summary>
    public const int MaxEditableBytes = 1024 * 1024;

    /// <summary>图片预览读取上限（2 MB）。</summary>
    public const int MaxImageBytes = 2 * 1024 * 1024;

    /// <summary>一次文件列表最多返回的文件数。</summary>
    public const int MaxFiles = 800;

    /// <summary>目录遍历最大深度（相对工作区根目录）。</summary>
    public const int MaxDepth = 8;

    static readonly Dictionary<string, string> RasterImageContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".ico"] = "image/x-icon",
        [".bmp"] = "image/bmp",
    };

    static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".idea",
        "bin", "obj", "node_modules",
        "dist", "build", "artifacts", "packages",
        "TestResults", ".next", "out", "target",
        // 语言 / 工具链依赖、虚拟环境与各类构建缓存目录
        ".venv", "venv", "__pycache__",
        ".pytest_cache", ".mypy_cache", ".ruff_cache", ".tox",
        ".turbo", ".cache", ".gradle", ".mvn",
        "vendor", "Pods", "DerivedData",
        "coverage", ".nyc_output",
        ".nuxt", ".svelte-kit", ".angular", ".parcel-cache",
    };

    static readonly UTF8Encoding StrictUtf8 = new(false, true);
    static readonly UTF8Encoding LooseUtf8 = new(false, false);

    /// <summary>遍历工作区时是否跳过该目录名（构建产物 / 依赖 / IDE 元数据）。</summary>
    public static bool IsIgnoredDirectory(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        return IgnoredDirectories.Contains(name.Trim());
    }

    /// <summary>根据文件扩展名 / 文件名推断展示语言；未知类型归为纯文本。</summary>
    public static string LanguageFor(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "Text";
        string fileName = Path.GetFileName(path.Replace('\\', '/'));
        if (fileName.Length == 0) return "Text";
        string lowerName = fileName.ToLowerInvariant();
        switch (lowerName)
        {
            case "dockerfile": return "Dockerfile";
            case "makefile": return "Makefile";
            case ".gitignore":
            case ".gitattributes":
            case ".editorconfig":
            case ".npmrc":
                return "Config";
            case "license":
            case "notice":
                return "Text";
        }
        string ext = Path.GetExtension(lowerName);
        return ext switch
        {
            ".cs" => "C#",
            ".csx" => "C# Script",
            ".xaml" => "XAML",
            ".axaml" => "AXAML",
            ".awaui" => "AwAUI",
            ".razor" => "Razor",
            ".csproj" or ".props" or ".targets" => "MSBuild",
            ".sln" or ".slnx" => "Solution",
            ".json" or ".jsonc" => "JSON",
            ".md" or ".markdown" or ".mdx" => "Markdown",
            ".xml" or ".xamlx" or ".plist" => "XML",
            ".yaml" or ".yml" => "YAML",
            ".toml" => "TOML",
            ".ini" or ".cfg" or ".conf" or ".properties" => "INI",
            ".js" or ".mjs" or ".cjs" => "JavaScript",
            ".jsx" => "JSX",
            ".ts" or ".mts" or ".cts" => "TypeScript",
            ".tsx" => "TSX",
            ".vue" => "Vue",
            ".css" => "CSS",
            ".scss" => "SCSS",
            ".less" => "Less",
            ".html" or ".htm" => "HTML",
            ".ps1" or ".psm1" or ".psd1" => "PowerShell",
            ".sh" or ".bash" or ".zsh" => "Shell",
            ".bat" or ".cmd" => "Batch",
            ".py" => "Python",
            ".rb" => "Ruby",
            ".php" => "PHP",
            ".java" => "Java",
            ".kt" or ".kts" => "Kotlin",
            ".swift" => "Swift",
            ".go" => "Go",
            ".rs" => "Rust",
            ".cpp" or ".cc" or ".cxx" or ".hpp" or ".hh" => "C++",
            ".c" or ".h" => "C/C++",
            ".sql" => "SQL",
            ".txt" or ".log" or ".text" => "Text",
            ".csv" => "CSV",
            ".svg" => "SVG",
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".ico" or ".bmp" => "Image",
            ".pdf" => "PDF",
            ".zip" or ".gz" or ".tar" or ".7z" => "Archive",
            ".dll" or ".exe" or ".pdb" or ".so" or ".dylib" or ".wasm" or ".bin" => "Binary",
            ".lock" => "Lock",
            ".env" => "Env",
            ".editorconfig" => "Config",
            _ => "Text",
        };
    }

    /// <summary>是否是可内联预览的光栅图片（PNG / JPEG / GIF / WebP / ICO / BMP）。</summary>
    public static bool IsRasterImagePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string ext = Path.GetExtension(path.Replace('\\', '/').Trim());
        return ext.Length > 0 && RasterImageContentTypes.ContainsKey(ext);
    }

    /// <summary>图片扩展名对应的 MIME 类型；未知类型回退为 application/octet-stream。</summary>
    public static string ImageContentTypeFor(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "application/octet-stream";
        string ext = Path.GetExtension(path.Replace('\\', '/').Trim());
        return ext.Length > 0 && RasterImageContentTypes.TryGetValue(ext, out string? mime)
            ? mime
            : "application/octet-stream";
    }

    /// <summary>把图片字节编码为 data URL，供 AwAUI Image 控件直接预览。</summary>
    public static string BuildImageDataUrl(string? path, byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0) return string.Empty;
        return "data:" + ImageContentTypeFor(path) + ";base64," + Convert.ToBase64String(bytes);
    }

    /// <summary>简单的二进制探测：包含 NUL 字节，或前段样本中不可打印控制字符占比过高。</summary>
    public static bool IsBinary(byte[]? sample) =>
        sample is null ? false : IsBinary(sample.AsSpan());

    public static bool IsBinary(ReadOnlySpan<byte> sample)
    {
        if (sample.Length == 0) return false;
        int control = 0;
        for (int i = 0; i < sample.Length; i++)
        {
            byte b = sample[i];
            if (b == 0) return true;
            if (b < 0x09 || (b > 0x0D && b < 0x20 && b != 0x1B)) control++;
        }
        // 少量控制字符（例如换页 / 退格）不足以判定二进制；超过 10% 则按二进制处理。
        return control > 0 && control * 10 >= sample.Length && sample.Length >= 8;
    }

    /// <summary>
    /// 校验并解析工作区相对路径：拒绝绝对路径、盘符、空段、<c>.</c> / <c>..</c> 穿越，
    /// 并保证结果落在工作区根目录之内；非法时返回 null。
    /// </summary>
    public static string? NormalizeWorkspacePath(string? workspace, string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(workspace) || string.IsNullOrWhiteSpace(relativePath)) return null;
        string raw = relativePath.Trim();
        if (raw.IndexOf('\0') >= 0) return null;
        string rel = raw.Replace('\\', '/');
        if (rel.StartsWith('/') || Path.IsPathRooted(rel)) return null;
        if (rel.Length >= 2 && rel[1] == ':') return null;
        foreach (string seg in rel.Split('/'))
        {
            if (seg.Length == 0 || seg == "." || seg == "..") return null;
        }

        string root;
        try
        {
            root = Path.GetFullPath(workspace);
        }
        catch
        {
            return null;
        }
        if (root.Length == 0) return null;
        char sep = Path.DirectorySeparatorChar;
        string rootWithSep = root.EndsWith(sep) || root.EndsWith(Path.AltDirectorySeparatorChar)
            ? root
            : root + sep;
        string full;
        try
        {
            string combined = Path.Combine(root, rel.Replace('/', sep));
            full = Path.GetFullPath(combined);
        }
        catch
        {
            return null;
        }
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!full.StartsWith(rootWithSep, cmp)) return null;
        return full;
    }

    /// <summary>把相对路径规范成 / 分隔，且去掉首尾多余分隔符（仅用于展示，不做安全校验）。</summary>
    public static string ToDisplayPath(string? relativePath) =>
        (relativePath ?? string.Empty).Replace('\\', '/').Trim('/');

    /// <summary>按 UTF-8（去 BOM）解码；完整文件非法 UTF-8 回退 Latin1，截断前缀末尾残字节用替换字符。</summary>
    public static string DecodeText(byte[]? bytes, bool isTruncated = false)
    {
        if (bytes is null || bytes.Length == 0) return string.Empty;
        int offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        int count = bytes.Length - offset;
        if (count == 0) return string.Empty;
        try
        {
            return StrictUtf8.GetString(bytes, offset, count);
        }
        catch (DecoderFallbackException)
        {
            return isTruncated
                ? LooseUtf8.GetString(bytes, offset, count)
                : Encoding.Latin1.GetString(bytes, offset, count);
        }
    }

    /// <summary>根据已读取的字节构造预览结果：二进制 / 截断 / 语言 / 大小统一在这里计算。</summary>
    public static WorkspaceFileContent CreateContent(string? relativePath, byte[]? bytes, bool isTruncated = false, long? totalSizeBytes = null)
    {
        string path = ToDisplayPath(relativePath);
        string language = LanguageFor(path);
        byte[] data = bytes ?? Array.Empty<byte>();
        long size = totalSizeBytes is >= 0 ? totalSizeBytes.Value : data.Length;
        if (IsBinary(data))
            return new WorkspaceFileContent(path, string.Empty, language, size, true, isTruncated, string.Empty);
        string text = DecodeText(data, isTruncated);
        return new WorkspaceFileContent(path, text, language, size, false, isTruncated, string.Empty);
    }

    /// <summary>人类可读体积：0 B / 1 KB / 1.5 MB。固定 InvariantCulture，避免环境影响。示例：0 B、512 B、1 KB、1.5 MB。</summary>
    public static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "0 B";
        if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        double kb = bytes / 1024d;
        if (kb < 1024d) return kb.ToString("0.#", CultureInfo.InvariantCulture) + " KB";
        double mb = kb / 1024d;
        if (mb < 1024d) return mb.ToString("0.#", CultureInfo.InvariantCulture) + " MB";
        double gb = mb / 1024d;
        return gb.ToString("0.##", CultureInfo.InvariantCulture) + " GB";
    }

    /// <summary>判断已读取的文件内容是否允许进入编辑：成功读取、非二进制、未截断、非图片且不超过可编辑上限。</summary>
    public static bool IsEditableContent(WorkspaceFileContent? content)
    {
        if (content is null) return false;
        if (content.Error.Length > 0) return false;
        if (content.IsBinary || content.IsTruncated) return false;
        if (IsRasterImagePath(content.RelativePath) || string.Equals(content.Language, "Image", StringComparison.OrdinalIgnoreCase)) return false;
        return Encoding.UTF8.GetByteCount(content.Text ?? string.Empty) <= MaxEditableBytes;
    }

    /// <summary>
    /// 校验并解析可写入的工作区文件路径：拒绝绝对路径 / 穿越 / 无效路径，拒绝写入被忽略的目录（bin、obj、node_modules 等）。
    /// 返回空字符串表示通过，否则返回可直接展示的错误信息。
    /// </summary>
    public static string ValidateEditablePath(string? workspace, string? relativePath, out string displayPath, out string fullPath)
    {
        displayPath = ToDisplayPath(relativePath);
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(relativePath)) return "文件路径不能为空";
        string? resolved = NormalizeWorkspacePath(workspace, relativePath);
        if (resolved is null) return "无效的文件路径";
        if (displayPath.Length == 0) return "无效的文件路径";
        string[] segments = displayPath.Split('/');
        for (int i = 0; i < segments.Length - 1; i++)
        {
            if (IsIgnoredDirectory(segments[i]))
                return "不允许写入被忽略的目录：" + segments[i];
        }
        fullPath = resolved;
        return string.Empty;
    }

    /// <summary>校验待保存文本：禁止空引用与 NUL 字符，UTF-8 字节数不得超过 <see cref="MaxEditableBytes"/>。</summary>
    public static string ValidateWriteText(string? content)
    {
        if (content is null) return "写入内容无效";
        if (content.IndexOf('\0') >= 0) return "文本内容不能包含空字符";
        int bytes = Encoding.UTF8.GetByteCount(content);
        if (bytes > MaxEditableBytes)
            return "文件内容超过 " + FormatSize(MaxEditableBytes) + " 可编辑上限";
        return string.Empty;
    }

    /// <summary>计算文本内容的稳定版本号（FNV-1a 64 位，16 位小写十六进制），用于未保存/过期冲突检测。</summary>
    public static string ComputeContentVersion(string? text)
    {
        ReadOnlySpan<byte> bytes = Encoding.UTF8.GetBytes(text ?? string.Empty);
        const ulong offset = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        ulong hash = offset;
        for (int i = 0; i < bytes.Length; i++)
        {
            hash ^= bytes[i];
            hash *= prime;
        }
        return hash.ToString("x16", CultureInfo.InvariantCulture);
    }

    /// <summary>截断文本到最多 maxBytes 个 UTF-8 字节（按字符边界），用于需要字符串上限的场景。</summary>
    public static string TruncateText(string? text, int maxBytes = MaxPreviewBytes)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (maxBytes <= 0) return string.Empty;
        if (Encoding.UTF8.GetByteCount(text) <= maxBytes) return text;
        int bytes = 0;
        int i = 0;
        while (i < text.Length)
        {
            int len = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? 2 : 1;
            int charBytes = Encoding.UTF8.GetByteCount(text.AsSpan(i, len));
            if (bytes + charBytes > maxBytes) break;
            bytes += charBytes;
            i += len;
        }
        return text[..i];
    }
}
