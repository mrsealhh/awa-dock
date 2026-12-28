using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;

namespace AwaDock.Core;

/// <summary>可离线解析预览的文档 / 媒体类型。</summary>
public enum DocumentPreviewKind
{
    Unknown,
    Docx,
    Xlsx,
    Pptx,
    Pdf,
    Audio,
    Video,
}

/// <summary>
/// 文档 / 媒体预览结果：类目、标题、元数据行、抽取出的纯文本与截断 / 错误状态。
/// 解析过程完全防御式：任何异常都会转成友好状态，不会向外抛出。
/// </summary>
public sealed record DocumentPreview(
    DocumentPreviewKind Kind,
    string Title,
    IReadOnlyList<string> Metadata,
    string Text,
    bool Truncated,
    bool PagesEstimated,
    string Error,
    string UnsupportedReason,
    string Format,
    string Path)
{
    /// <summary>是否解析成功且存在可展示内容（元数据或正文）。</summary>
    public bool Ok => Error.Length == 0 && UnsupportedReason.Length == 0 && Kind != DocumentPreviewKind.Unknown;

    public string KindLabel => DocumentPreview.KindLabelFor(Kind);

    /// <summary>是否有可展示的抽取文本。</summary>
    public bool HasText => Text.Length > 0;

    public static string KindLabelFor(DocumentPreviewKind kind) => kind switch
    {
        DocumentPreviewKind.Docx => "Word 文档",
        DocumentPreviewKind.Xlsx => "Excel 表格",
        DocumentPreviewKind.Pptx => "PowerPoint 演示",
        DocumentPreviewKind.Pdf => "PDF 文档",
        DocumentPreviewKind.Audio => "音频",
        DocumentPreviewKind.Video => "视频",
        _ => "未知类型",
    };
}

/// <summary>
/// 纯 C#（NativeAOT 友好）的文档 / 媒体预览解析：Office Open XML（docx/xlsx/pptx）、PDF 元数据与简单文本层、
/// 音频 / 视频容器头部元数据。所有解析都有严格的条目数 / 解压大小 / 压缩比 / 输出字符数上限，且只读内存流，不落盘。
/// </summary>
public static partial class DocumentPreviewer
{
    // ---------------------------------------------------------------- 上限常量

    public const int MaxEntriesExamined = 1024;
    public const long MaxEntryUncompressedBytes = 4 * 1024 * 1024;
    public const int MaxCompressionRatio = 200;
    public const int MaxOutputChars = 60_000;
    public const int MaxPdfBytes = 8 * 1024 * 1024;
    public const int MaxPdfTextStreams = 64;
    public const int MaxPdfInflateBytes = 1 * 1024 * 1024;
    public const int MaxPdfPagesToCount = 5000;
    public const int MaxMetadataLines = 16;

    static readonly UTF8Encoding Utf8 = new(false, false);

    // ---------------------------------------------------------------- 入口

    /// <summary>
    /// 统一预览入口：根据扩展名（缺省时按文件头魔数）选择解析器。永不抛出异常。
    /// </summary>
    public static DocumentPreview TryPreview(byte[]? data, string? pathOrExtension)
    {
        try
        {
            string path = WorkspaceFiles.ToDisplayPath(pathOrExtension);
            DocumentPreviewKind kind = KindFor(pathOrExtension, data);
            if (kind == DocumentPreviewKind.Unknown)
            {
                string title = FileTitle(pathOrExtension);
                return new DocumentPreview(DocumentPreviewKind.Unknown, title, Array.Empty<string>(), string.Empty, false, false, string.Empty, "不支持预览该文件类型", string.Empty, path);
            }
            if (data is null || data.Length == 0)
            {
                string title = FileTitle(pathOrExtension);
                return new DocumentPreview(kind, title, Array.Empty<string>(), string.Empty, false, false, "文件内容为空或无法读取", string.Empty, FormatFor(kind), path);
            }
            return kind switch
            {
                DocumentPreviewKind.Docx => ParseWord(data, path, "docx"),
                DocumentPreviewKind.Xlsx => ParseExcel(data, path, "xlsx"),
                DocumentPreviewKind.Pptx => ParsePptx(data, path, "pptx"),
                DocumentPreviewKind.Pdf => ParsePdf(data, path),
                DocumentPreviewKind.Audio => ParseAudio(data, path, "audio"),
                DocumentPreviewKind.Video => ParseVideo(data, path, "video"),
                _ => UnknownPreview(path),
            };
        }
        catch (Exception ex)
        {
            return new DocumentPreview(DocumentPreviewKind.Unknown, FileTitle(pathOrExtension), Array.Empty<string>(), string.Empty, false, false,
                "预览解析失败：" + SafeMessage(ex), string.Empty, string.Empty, WorkspaceFiles.ToDisplayPath(pathOrExtension));
        }
    }

    /// <summary>按扩展名 / 文件名 / 文件头判断可预览类型；不支持的类型返回 Unknown。</summary>
    public static DocumentPreviewKind KindFor(string? pathOrExtension, byte[]? data = null)
    {
        string ext = NormalizeExtension(pathOrExtension);
        switch (ext)
        {
            case ".docx": return DocumentPreviewKind.Docx;
            case ".xlsx": return DocumentPreviewKind.Xlsx;
            case ".pptx": return DocumentPreviewKind.Pptx;
            case ".pdf": return DocumentPreviewKind.Pdf;
            case ".wav":
            case ".mp3":
            case ".flac":
            case ".ogg":
            case ".m4a":
            case ".aac":
                return DocumentPreviewKind.Audio;
            case ".mp4":
            case ".mov":
            case ".webm":
            case ".mkv":
            case ".avi":
                return DocumentPreviewKind.Video;
        }
        if (data is { Length: >= 4 } && ext.Length == 0) return SniffKind(data);
        return DocumentPreviewKind.Unknown;
    }

    /// <summary>该路径 / 扩展名是否属于文档或媒体预览范围（docx/xlsx/pptx/pdf/音频/视频）。</summary>
    public static bool IsPreviewablePath(string? pathOrExtension) => KindFor(pathOrExtension) != DocumentPreviewKind.Unknown;

    /// <summary>按文件头魔数嗅探容器类型（扩展名缺失时使用）。</summary>
    public static DocumentPreviewKind SniffKind(ReadOnlySpan<byte> data)
    {
        if (StartsWith(data, "PK\x03\x04"u8)) return DocumentPreviewKind.Unknown;
        if (StartsWith(data, "%PDF-"u8)) return DocumentPreviewKind.Pdf;
        if (data.Length >= 12 && StartsWith(data, "RIFF"u8) && data.Slice(8, 4).SequenceEqual("WAVE"u8)) return DocumentPreviewKind.Audio;
        if (StartsWith(data, "fLaC"u8)) return DocumentPreviewKind.Audio;
        if (StartsWith(data, "OggS"u8)) return DocumentPreviewKind.Audio;
        if (StartsWith(data, "ID3"u8) || (data.Length >= 2 && data[0] == 0xFF && (data[1] & 0xE0) == 0xE0)) return DocumentPreviewKind.Audio;
        if (data.Length >= 12 && data.Slice(4, 4).SequenceEqual("ftyp"u8)) return DocumentPreviewKind.Video;
        if (StartsWith(data, "\x1A\x45\xDF\xA3"u8)) return DocumentPreviewKind.Video;
        if (data.Length >= 12 && StartsWith(data, "RIFF"u8) && data.Slice(8, 4).SequenceEqual("AVI "u8)) return DocumentPreviewKind.Video;
        return DocumentPreviewKind.Unknown;
    }

    static bool StartsWith(ReadOnlySpan<byte> data, ReadOnlySpan<byte> sig) => data.Length >= sig.Length && data[..sig.Length].SequenceEqual(sig);

    static string NormalizeExtension(string? pathOrExtension)
    {
        if (string.IsNullOrWhiteSpace(pathOrExtension)) return string.Empty;
        string s = pathOrExtension.Trim().Replace('\\', '/');
        int slash = s.LastIndexOf('/');
        if (slash >= 0) s = s[(slash + 1)..];
        int dot = s.LastIndexOf('.');
        if (dot < 0) return string.Empty;
        return s[dot..].ToLowerInvariant();
    }

    static string FileTitle(string? pathOrExtension)
    {
        string s = (pathOrExtension ?? string.Empty).Trim().Replace('\\', '/');
        int slash = s.LastIndexOf('/');
        return slash >= 0 && slash < s.Length - 1 ? s[(slash + 1)..] : s;
    }

    static string FormatFor(DocumentPreviewKind kind) => kind switch
    {
        DocumentPreviewKind.Docx => "docx",
        DocumentPreviewKind.Xlsx => "xlsx",
        DocumentPreviewKind.Pptx => "pptx",
        DocumentPreviewKind.Pdf => "pdf",
        DocumentPreviewKind.Audio => "audio",
        DocumentPreviewKind.Video => "video",
        _ => string.Empty,
    };

    static string SafeMessage(Exception ex)
    {
        string m = ex.Message ?? string.Empty;
        return m.Length > 160 ? m[..160] : m;
    }

    static DocumentPreview UnknownPreview(string path) =>
        new(DocumentPreviewKind.Unknown, FileTitle(path), Array.Empty<string>(), string.Empty, false, false, string.Empty, "不支持预览该文件类型", string.Empty, path);

    static DocumentPreview Failed(DocumentPreviewKind kind, string path, string title, string error, string format, IReadOnlyList<string>? metadata = null) =>
        new(kind, title, metadata ?? Array.Empty<string>(), string.Empty, false, false, error, string.Empty, format, path);

    static string Fmt(long n) => n.ToString(CultureInfo.InvariantCulture);

    // ---------------------------------------------------------------- ZIP 安全读取

    /// <summary>
    /// 在已打开且通过压缩比 / 大小校验的条目流上应用「已解压字节数上限」；超出后停止读取而不是信任条目头部声明。
    /// </summary>
    sealed class BoundedReadStream : Stream
    {
        readonly Stream _inner;
        long _remaining;

        public BoundedReadStream(Stream inner, long maxBytes)
        {
            _inner = inner;
            _remaining = maxBytes;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public bool Exceeded { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count <= 0) return 0;
            int want = (int)Math.Min(count, _remaining + 1);
            int n = _inner.Read(buffer, offset, want);
            if (n > _remaining)
            {
                Exceeded = true;
                _remaining = 0;
                throw new InvalidDataException("zip entry exceeds size limit");
            }
            _remaining -= n;
            return n;
        }
    }

    /// <summary>打开 ZIP 中指定名称条目并校验压缩比 / 声明大小；失败时返回 null（不抛出）。</summary>
    static Stream? TryOpenZipEntry(ZipArchive zip, string entryName, out string failure)
    {
        failure = string.Empty;
        ZipArchiveEntry? entry;
        try
        {
            entry = zip.GetEntry(entryName);
        }
        catch
        {
            failure = "zip-invalid";
            return null;
        }
        if (entry is null)
        {
            failure = "missing";
            return null;
        }
        long declared = entry.Length;
        long compressed = entry.CompressedLength;
        if (declared < 0 || declared > MaxEntryUncompressedBytes)
        {
            failure = "entry-too-large";
            return null;
        }
        if (compressed < 0 || (declared > 0 && compressed == 0))
        {
            failure = "ratio";
            return null;
        }
        if (compressed == 0 ? declared > 4096 : declared / Math.Max(1, compressed) > MaxCompressionRatio)
        {
            failure = "ratio";
            return null;
        }
        try
        {
            return entry.Open();
        }
        catch
        {
            failure = "zip-corrupt";
            return null;
        }
    }

    /// <summary>读取整个条目到字符串（UTF-8），实际解压字节数受 <see cref="MaxEntryUncompressedBytes"/> 硬限制。</summary>
    static string? TryReadZipText(ZipArchive zip, string entryName, out string failure)
    {
        using Stream? raw = TryOpenZipEntry(zip, entryName, out failure);
        if (raw is null) return null;
        try
        {
            using var bounded = new BoundedReadStream(raw, MaxEntryUncompressedBytes);
            using var reader = new StreamReader(bounded, Utf8, detectEncodingFromByteOrderMarks: true);
            var sb = new StringBuilder();
            char[] buf = new char[8192];
            int n;
            while ((n = reader.Read(buf, 0, buf.Length)) > 0)
                sb.Append(buf, 0, n);
            return sb.ToString();
        }
        catch
        {
            failure = "zip-corrupt";
            return null;
        }
    }

    static XmlReaderSettings SafeXmlSettings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        CheckCharacters = false,
        CloseInput = true,
    };

    static string ZipFailureMessage(string failure) => failure switch
    {
        "ratio" => "压缩包条目压缩比异常，已拒绝解析（可能的压缩炸弹）",
        "entry-too-large" => "压缩包条目解压后超过 " + WorkspaceFiles.FormatSize(MaxEntryUncompressedBytes) + " 上限，已拒绝解析",
        "zip-invalid" or "zip-corrupt" => "文件不是有效的 Office Open XML 压缩包，或已损坏",
        "missing" => "压缩包缺少必需的文档内容条目",
        _ => "无法解析压缩包内容",
    };

    // ---------------------------------------------------------------- 输出累加器

    sealed class TextSink
    {
        readonly StringBuilder _sb = new();
        int _limit;

        public TextSink(int limit = MaxOutputChars)
        {
            _limit = Math.Max(1, limit);
        }

        public bool Truncated { get; private set; }
        public int Length => _sb.Length;

        public void Append(string? value)
        {
            if (string.IsNullOrEmpty(value) || Truncated) return;
            int room = _limit - _sb.Length;
            if (room <= 0)
            {
                Truncated = true;
                return;
            }
            if (value.Length > room)
            {
                int cut = room;
                if (cut > 0 && char.IsHighSurrogate(value[cut - 1])) cut--;
                if (cut > 0) _sb.Append(value, 0, cut);
                Truncated = true;
                return;
            }
            _sb.Append(value);
        }

        public void NewLine()
        {
            if (_sb.Length == 0) return;
            Append("\n");
        }

        public override string ToString()
        {
            string s = _sb.ToString().TrimEnd('\n', '\r');
            return s.Length > _limit ? s[.._limit] : s;
        }
    }

    static ZipArchive? TryOpenZip(byte[] data, DocumentPreviewKind kind, string path, string format, out DocumentPreview? failure)
    {
        failure = null;
        try
        {
            var zip = new ZipArchive(new MemoryStream(data, writable: false), ZipArchiveMode.Read, leaveOpen: false);
            // 预检：整体条目数与总解压大小。
            int count = 0;
            long total = 0;
            try
            {
                foreach (var e in zip.Entries)
                {
                    count++;
                    if (count > 4096)
                    {
                        zip.Dispose();
                        failure = Failed(kind, path, FileTitle(path), "压缩包条目数量异常，已拒绝解析", format);
                        return null;
                    }
                    try
                    {
                        total += e.Length;
                    }
                    catch
                    {
                        // 单个条目长度异常时交给后续条目检查处理。
                    }
                    if (total > 64L * 1024 * 1024)
                    {
                        zip.Dispose();
                        failure = Failed(kind, path, FileTitle(path), "压缩包解压后总大小异常，已拒绝解析", format);
                        return null;
                    }
                }
            }
            catch
            {
                zip.Dispose();
                failure = Failed(kind, path, FileTitle(path), ZipFailureMessage("zip-invalid"), format);
                return null;
            }
            if (count == 0)
            {
                zip.Dispose();
                failure = Failed(kind, path, FileTitle(path), ZipFailureMessage("zip-invalid"), format);
                return null;
            }
            return zip;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or NotSupportedException)
        {
            failure = Failed(kind, path, FileTitle(path), ZipFailureMessage("zip-invalid"), format);
            return null;
        }
    }

    static List<string> CoreProperties(ZipArchive zip)
    {
        var lines = new List<string>();
        string? core = TryReadZipText(zip, "docProps/core.xml", out _);
        if (string.IsNullOrEmpty(core)) return lines;
        string title = string.Empty, creator = string.Empty, created = string.Empty, modified = string.Empty;
        try
        {
            using var reader = XmlReader.Create(new StringReader(core), SafeXmlSettings());
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element) continue;
                string name = reader.LocalName;
                if (name is not ("title" or "creator" or "created" or "modified")) continue;
                if (reader.IsEmptyElement) continue;
                string val = reader.ReadElementContentAsString();
                val = (val ?? string.Empty).Trim();
                if (val.Length > 200) val = val[..200];
                switch (name)
                {
                    case "title": title = val; break;
                    case "creator": creator = val; break;
                    case "created": created = val; break;
                    case "modified": modified = val; break;
                }
            }
        }
        catch
        {
            // 元数据损坏不影响正文提取。
        }
        if (title.Length > 0) lines.Add("标题：" + title);
        if (creator.Length > 0) lines.Add("作者：" + creator);
        if (created.Length > 0) lines.Add("创建时间：" + created);
        if (modified.Length > 0) lines.Add("修改时间：" + modified);
        return lines;
    }

    // ---------------------------------------------------------------- Word (.docx)

    static DocumentPreview ParseWord(byte[] data, string path, string format)
    {
        const DocumentPreviewKind kind = DocumentPreviewKind.Docx;
        var zip = TryOpenZip(data, kind, path, format, out var failure);
        if (zip is null) return failure!;
        using (zip)
        {
            string? xml = TryReadZipText(zip, "word/document.xml", out string err);
            if (xml is null)
            {
                string msg = err == "missing" ? "不是有效的 Word 文档：缺少 word/document.xml" : ZipFailureMessage(err);
                return Failed(kind, path, FileTitle(path), msg, format);
            }
            var meta = CoreProperties(zip);
            var sink = new TextSink();
            int paragraphs = 0;
            try
            {
                using var reader = XmlReader.Create(new StringReader(xml), SafeXmlSettings());
                bool inText = false;
                while (reader.Read())
                {
                    if (reader.NodeType == XmlNodeType.Element)
                    {
                        string local = reader.LocalName;
                        if (local == "p") { if (!reader.IsEmptyElement) paragraphs++; }
                        else if (local == "t") { if (!reader.IsEmptyElement) inText = true; }
                        else if (local == "tab") sink.Append("\t");
                        else if (local == "br" || local == "cr") sink.Append("\n");
                    }
                    else if (reader.NodeType == XmlNodeType.EndElement)
                    {
                        if (reader.LocalName == "t") inText = false;
                        else if (reader.LocalName == "p") sink.NewLine();
                    }
                    else if (reader.NodeType is XmlNodeType.Text or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
                    {
                        if (inText) sink.Append(reader.Value);
                    }
                }
            }
            catch
            {
                if (sink.Length == 0)
                    return Failed(kind, path, FileTitle(path), "Word 文档内容已损坏，无法提取文本", format, meta);
            }
            meta.Add("段落数：" + Fmt(paragraphs));
            meta.Add("抽取字符数：" + Fmt(sink.Length) + (sink.Truncated ? "（已截断）" : string.Empty));
            if (sink.Length == 0) meta.Add("说明：文档中没有可提取的文字");
            return new DocumentPreview(kind, FileTitle(path), meta, sink.ToString(), sink.Truncated, false, string.Empty, string.Empty, format, path);
        }
    }

    // ---------------------------------------------------------------- Excel (.xlsx)

    static DocumentPreview ParseExcel(byte[] data, string path, string format)
    {
        const DocumentPreviewKind kind = DocumentPreviewKind.Xlsx;
        var zip = TryOpenZip(data, kind, path, format, out var failure);
        if (zip is null) return failure!;
        using (zip)
        {
            string? sharedXml = TryReadZipText(zip, "xl/sharedStrings.xml", out _);
            var shared = new List<string>();
            if (sharedXml is not null) shared = ParseSharedStrings(sharedXml);

            string? wb = TryReadZipText(zip, "xl/workbook.xml", out _);
            int sheetCount = 0;
            string firstSheetName = string.Empty;
            if (wb is not null)
            {
                try
                {
                    using var r = XmlReader.Create(new StringReader(wb), SafeXmlSettings());
                    while (r.Read())
                    {
                        if (r.NodeType == XmlNodeType.Element && r.LocalName == "sheet")
                        {
                            sheetCount++;
                            string? n = r.GetAttribute("name");
                            if (firstSheetName.Length == 0 && !string.IsNullOrWhiteSpace(n)) firstSheetName = n!.Trim();
                        }
                    }
                }
                catch
                {
                }
            }

            string sheetXml = string.Empty;
            string sheetEntry = "xl/worksheets/sheet1.xml";
            if (TryReadZipText(zip, sheetEntry, out _) is { } s1) sheetXml = s1;
            if (sheetXml.Length == 0)
            {
                // 回退：选择压缩包中第一个 worksheet 条目（仍受条目级限制）。
                foreach (var e in zip.Entries)
                {
                    if (e.FullName.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && e.FullName.IndexOf("rels", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        if (TryReadZipText(zip, e.FullName, out _) is { } alt) { sheetXml = alt; sheetEntry = e.FullName; break; }
                    }
                }
            }
            if (sheetXml.Length == 0)
                return Failed(kind, path, FileTitle(path), "不是有效的 Excel 工作簿：缺少工作表内容", format);

            var meta = CoreProperties(zip);
            if (sheetCount > 0) meta.Add("工作表数量：" + Fmt(sheetCount));
            if (firstSheetName.Length > 0) meta.Add("首个工作表：" + firstSheetName);
            if (shared.Count > 0) meta.Add("共享字符串数：" + Fmt(shared.Count));

            var sink = new TextSink();
            int rows = 0, cells = 0;
            bool inRow = false, rowHasCell = false;
            var row = new List<string>();
            try
            {
                using var reader = XmlReader.Create(new StringReader(sheetXml), SafeXmlSettings());
                while (reader.Read())
                {
                    if (reader.NodeType == XmlNodeType.Element)
                    {
                        string local = reader.LocalName;
                        if (local == "row")
                        {
                            inRow = !reader.IsEmptyElement;
                            row.Clear();
                            rowHasCell = false;
                            if (!inRow) { rows++; sink.NewLine(); }
                        }
                        else if (local == "c" && inRow)
                        {
                            if (TryReadCell(reader, shared, out string cellText))
                            {
                                row.Add(cellText.Length > 300 ? cellText[..300] : cellText);
                                cells++;
                                rowHasCell = true;
                            }
                        }
                    }
                    else if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "row" && inRow)
                    {
                        inRow = false;
                        rows++;
                        if (rowHasCell) sink.Append(string.Join("\t", row));
                        sink.NewLine();
                    }
                    if (sink.Truncated) break;
                }
            }
            catch
            {
                if (sink.Length == 0)
                    return Failed(kind, path, FileTitle(path), "Excel 工作表内容已损坏，无法提取单元格文本", format, meta);
            }
            meta.Add("已读取行数：" + Fmt(rows));
            meta.Add("已读取单元格：" + Fmt(cells));
            meta.Add("数据来源：" + sheetEntry);
            if (sink.Length == 0) meta.Add("说明：工作表中没有可显示的文本单元格");
            return new DocumentPreview(kind, FileTitle(path), meta, sink.ToString(), sink.Truncated, false, string.Empty, string.Empty, format, path);
        }
    }

    static List<string> ParseSharedStrings(string xml)
    {
        var list = new List<string>();
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), SafeXmlSettings());
            StringBuilder? current = null;
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "si")
        {
                    if (reader.IsEmptyElement) { list.Add(string.Empty); continue; }
                    current = new StringBuilder();
                }
                else if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "si")
                {
                    string s = current?.ToString() ?? string.Empty;
                    list.Add(s.Length > 2000 ? s[..2000] : s);
                    current = null;
                    if (list.Count >= 50_000) break;
                }
                else if (current is not null && reader.NodeType == XmlNodeType.Element && reader.LocalName == "t")
                {
                    if (!reader.IsEmptyElement)
                    {
                        string val = reader.ReadElementContentAsString();
                        if (current.Length < 4000) current.Append(val);
                    }
                }
            }
        }
        catch
        {
        }
        return list;
    }

    static bool TryReadCell(XmlReader reader, List<string> shared, out string text)
    {
        text = string.Empty;
        string? type = reader.GetAttribute("t");
        if (reader.IsEmptyElement) return false;
        string? raw = null;
        string? inline = null;
        int depth = reader.Depth;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth && reader.LocalName == "c") break;
            if (reader.NodeType != XmlNodeType.Element) continue;
            string local = reader.LocalName;
            if (local == "v" && !reader.IsEmptyElement)
            {
                raw = reader.ReadElementContentAsString();
            }
            else if (local == "is")
            {
                inline = ReadInlineString(reader);
            }
        }
        if (type == "s")
        {
            if (raw is not null && int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx) && idx >= 0 && idx < shared.Count)
            {
                text = shared[idx];
                return text.Length > 0;
            }
            return false;
        }
        if (type == "inlineStr")
        {
            text = inline ?? string.Empty;
            return text.Length > 0;
        }
        if (raw is null) return false;
        text = raw.Trim();
        return text.Length > 0;
    }

    static string ReadInlineString(XmlReader reader)
    {
        if (reader.IsEmptyElement) return string.Empty;
        var sb = new StringBuilder();
        int depth = reader.Depth;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth && reader.LocalName == "is") break;
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "t" && !reader.IsEmptyElement)
            {
                string val = reader.ReadElementContentAsString();
                sb.Append(val);
            }
        }
        return sb.ToString();
    }

    // ---------------------------------------------------------------- PowerPoint (.pptx)

    static DocumentPreview ParsePptx(byte[] data, string path, string format)
    {
        const DocumentPreviewKind kind = DocumentPreviewKind.Pptx;
        var zip = TryOpenZip(data, kind, path, format, out var failure);
        if (zip is null) return failure!;
        using (zip)
        {
            var slides = new List<(int Number, string Name)>();
            int examined = 0;
            try
            {
                foreach (var e in zip.Entries)
                {
                    if (++examined > MaxEntriesExamined) break;
                    string name = e.FullName;
                    if (!name.StartsWith("ppt/slides/slide", StringComparison.OrdinalIgnoreCase) || !name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) continue;
                    string mid = name["ppt/slides/slide".Length..^4];
                    if (int.TryParse(mid, NumberStyles.Integer, CultureInfo.InvariantCulture, out int num)) slides.Add((num, name));
                }
            }
            catch
            {
            }
            if (slides.Count == 0)
                return Failed(kind, path, FileTitle(path), "不是有效的 PowerPoint 演示文稿：缺少 ppt/slides 幻灯片", format);
            slides.Sort((a, b) => a.Number != b.Number ? a.Number.CompareTo(b.Number) : string.CompareOrdinal(a.Name, b.Name));

            var meta = CoreProperties(zip);
            meta.Add("幻灯片数量：" + Fmt(slides.Count));
            var sink = new TextSink();
            int shown = 0, textSlides = 0;
            bool lastWasText = false;
            foreach (var (number, name) in slides)
            {
                if (sink.Truncated) break;
                string? xml = TryReadZipText(zip, name, out _);
                if (xml is null) continue;
                var slideText = new StringBuilder();
                try
                {
                    using var reader = XmlReader.Create(new StringReader(xml), SafeXmlSettings());
                    bool inText = false;
                    while (reader.Read())
                    {
                        if (reader.NodeType == XmlNodeType.Element)
                        {
                            if (reader.LocalName == "t") inText = !reader.IsEmptyElement;
                            else if (reader.LocalName == "p" && slideText.Length > 0) slideText.Append('\n');
                        }
                        else if (reader.NodeType == XmlNodeType.EndElement)
                        {
                            if (reader.LocalName == "t") inText = false;
                        }
                        else if (inText && reader.NodeType is XmlNodeType.Text or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
                        {
                            slideText.Append(reader.Value);
                        }
                    }
                }
                catch
                {
                    continue;
                }
                string text = slideText.ToString().Trim();
                if (sink.Length > 0) sink.Append("\n\n");
                sink.Append("—— 幻灯片 " + Fmt(number) + " ——");
                sink.Append("\n");
                if (text.Length > 0)
                {
                    sink.Append(text);
                    textSlides++;
                }
                else
                {
                    sink.Append("（无文字内容）");
                }
                lastWasText = text.Length > 0;
                shown++;
            }
            _ = lastWasText;
            meta.Add("已读取幻灯片：" + Fmt(shown));
            meta.Add("含文字幻灯片：" + Fmt(textSlides));
            return new DocumentPreview(kind, FileTitle(path), meta, sink.ToString(), sink.Truncated, false, string.Empty, string.Empty, format, path);
        }
    }

    // ---------------------------------------------------------------- PDF

    sealed record PdfStreamInfo(int Start, int End, string Dictionary, bool Flate);

    static DocumentPreview ParsePdf(byte[] data, string path)
    {
        const DocumentPreviewKind kind = DocumentPreviewKind.Pdf;
        const string format = "pdf";
        string title = FileTitle(path);
        if (data.Length < 5 || !StartsWith(data, "%PDF-"u8))
            return Failed(kind, path, title, "不是有效的 PDF 文件（缺少 %PDF- 文件头）", format);
        int scanLen = Math.Min(data.Length, MaxPdfBytes);
        bool truncatedScan = data.Length > scanLen;
        string latin = Encoding.Latin1.GetString(data, 0, scanLen);
        string version = string.Empty;
        int eol = latin.IndexOfAny(['\r', '\n'], 5);
        if (eol > 5 && eol < 16)
        {
            version = latin[5..eol].Trim();
            if (version.Length > 16) version = version[..16];
        }

        var meta = new List<string>();
        if (version.Length > 0 && version.All(c => char.IsDigit(c) || c == '.')) meta.Add("PDF 版本：" + version);

        // 页数估算：统计 /Type /Page（排除 /Pages 与 /Type/Page）。
        int pageCount = 0;
        int idx = 0;
        while (pageCount < MaxPdfPagesToCount)
        {
            int hit = latin.IndexOf("/Type", idx, StringComparison.Ordinal);
            if (hit < 0) break;
            int p = hit + 5;
            while (p < latin.Length && IsPdfWhite(latin[p])) p++;
            if (p < latin.Length && latin[p] == '/')
            {
                p++;
                if (string.CompareOrdinal(latin, p, "Page", 0, 4) == 0)
                {
                    int after = p + 4;
                    char next = after < latin.Length ? latin[after] : '\0';
                    bool boundary = !(char.IsLetterOrDigit(next));
                    if (boundary) pageCount++;
                }
            }
            idx = hit + 5;
        }
        meta.Add("页数（估算）：" + Fmt(pageCount) + (pageCount >= MaxPdfPagesToCount ? "+" : string.Empty));

        // Info 字典字符串
        var info = ExtractPdfInfo(latin);
        string[] keys = ["Title", "Author", "Subject", "Creator", "Producer", "CreationDate", "ModDate"];
        foreach (string key in keys)
        {
            if (info.TryGetValue(key, out string? val) && val.Length > 0) meta.Add(PdfLabel(key) + "：" + val);
        }

        // 文本层（仅未加密 PDF）
        bool encrypted = latin.IndexOf("/Encrypt", StringComparison.Ordinal) >= 0;
        var sink = new TextSink();
        bool textTruncated = false;
        string note;
        int streamsParsed = 0;
        if (encrypted)
        {
            note = "PDF 已加密，未提取正文文本；完整渲染需要外部 PDF 阅读器。";
        }
        else
        {
            ExtractPdfText(latin, sink, ref textTruncated, ref streamsParsed);
            if (sink.Length == 0)
                note = "未发现可直接提取的文本层（可能为扫描件、使用了对象流或字体编码映射）。完整渲染需要外部 PDF 阅读器。";
            else
                note = "已提取文本层（" + Fmt(streamsParsed) + " 个内容流）；排版还原与完整渲染需要外部 PDF 阅读器。";
        }
        meta.Add("扫描范围：" + WorkspaceFiles.FormatSize(scanLen) + (truncatedScan ? "（文件过大，仅扫描前段）" : string.Empty));
        if (sink.Length == 0) meta.Add("说明：" + note);
        return new DocumentPreview(kind, title, meta, sink.ToString(), textTruncated, false, string.Empty, string.Empty, format, path);
    }

    static bool IsPdfWhite(char c) => c is ' ' or '\t' or '\r' or '\n' or '\f' or '\0';

    static string PdfLabel(string key) => key switch
    {
        "Title" => "标题",
        "Author" => "作者",
        "Subject" => "主题",
        "Creator" => "创建程序",
        "Producer" => "生成器",
        "CreationDate" => "创建时间",
        "ModDate" => "修改时间",
        _ => key,
    };

    /// <summary>从 PDF 字节流中提取 Info / 对象字典里的字符串字段（支持字面量与 UTF-16BE 十六进制）。</summary>
    static Dictionary<string, string> ExtractPdfInfo(string latin)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        string[] keys = ["Title", "Author", "Subject", "Creator", "Producer", "CreationDate", "ModDate"];
        foreach (string key in keys)
        {
            string token = "/" + key;
            int search = 0;
            while (true)
            {
                int hit = latin.IndexOf(token, search, StringComparison.Ordinal);
                if (hit < 0) break;
                search = hit + token.Length;
                int p = hit + token.Length;
                if (p < latin.Length && (char.IsLetterOrDigit(latin[p]) || latin[p] == '_')) continue;
                while (p < latin.Length && IsPdfWhite(latin[p])) p++;
                if (p >= latin.Length) continue;
                string decoded = latin[p] == '(' ? ReadPdfLiteral(latin, p) : latin[p] == '<' ? ReadPdfHex(latin, p) : string.Empty;
                decoded = decoded.Trim();
                if (decoded.Length > 0)
                {
                    if (decoded.Length > 200) decoded = decoded[..200];
                    result[key] = decoded;
                    break;
                }
            }
        }
        return result;
    }

    static string ReadPdfLiteral(string s, int start)
    {
        var bytes = new List<byte>();
        int depth = 0;
        int i = start;
        int limit = Math.Min(s.Length, start + 4096);
        while (i < limit)
        {
            char c = s[i];
            if (c == '\\')
            {
                if (i + 1 >= limit) break;
                char n = s[i + 1];
                i += 2;
                switch (n)
                {
                    case 'n': bytes.Add((byte)'\n'); break;
                    case 'r': bytes.Add((byte)'\r'); break;
                    case 't': bytes.Add((byte)'\t'); break;
                    case 'b': bytes.Add((byte)'\b'); break;
                    case 'f': bytes.Add((byte)'\f'); break;
                    case '(': bytes.Add((byte)'('); break;
                    case ')': bytes.Add((byte)')'); break;
                    case '\\': bytes.Add((byte)'\\'); break;
                    case '\r':
                        if (i < limit && s[i] == '\n') i++;
                        break;
                    case '\n': break;
                    default:
                        if (n >= '0' && n <= '7')
                        {
                            int val = n - '0';
                            for (int k = 0; k < 2 && i < limit; k++)
                            {
                                char d = s[i];
                                if (d < '0' || d > '7') break;
                                val = val * 8 + (d - '0');
                                i++;
                            }
                            bytes.Add((byte)(val & 0xFF));
                        }
                        else bytes.Add((byte)n);
                        break;
                }
                continue;
            }
            if (c == '(') { depth++; bytes.Add((byte)c); i++; continue; }
            if (c == ')')
            {
                if (depth == 0) break;
                depth--;
                bytes.Add((byte)c);
                i++;
                continue;
            }
            bytes.Add((byte)c);
            i++;
        }
        return DecodePdfBytes(bytes.ToArray());
    }

    static string ReadPdfHex(string s, int start)
    {
        var bytes = new List<byte>();
        int i = start + 1;
        int limit = Math.Min(s.Length, start + 4096);
        int hi = -1;
        while (i < limit)
        {
            char c = s[i++];
            if (c == '>') break;
            int v = HexVal(c);
            if (v < 0) continue;
            if (hi < 0) hi = v;
            else { bytes.Add((byte)((hi << 4) | v)); hi = -1; }
        }
        if (hi >= 0) bytes.Add((byte)(hi << 4));
        return DecodePdfBytes(bytes.ToArray());
    }

    static int HexVal(char c) => c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;

    static string DecodePdfBytes(byte[] bytes)
    {
        if (bytes.Length == 0) return string.Empty;
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Utf8.GetString(bytes, 3, bytes.Length - 3);
        bool hasHigh = false;
        for (int i = 0; i < bytes.Length; i++) if (bytes[i] >= 0x80) { hasHigh = true; break; }
        return hasHigh ? Utf8.GetString(bytes) : Encoding.Latin1.GetString(bytes);
    }

    /// <summary>枚举 PDF 流对象（限制数量 / 单流解压大小），对 FlateDecode 与未压缩流尝试提取 BT…ET 文本。</summary>
    static void ExtractPdfText(string latin, TextSink sink, ref bool truncated, ref int streamsParsed)
    {
        int search = 0;
        int streamsSeen = 0;
        while (streamsSeen < MaxPdfTextStreams && !sink.Truncated)
        {
            int s = latin.IndexOf("stream", search, StringComparison.Ordinal);
            if (s < 0) break;
            search = s + 6;
            // 排除 endstream
            if (s >= 3 && string.CompareOrdinal(latin, s - 3, "end", 0, 3) == 0) continue;
            // 字典范围：向上回溯到最近的 "obj" 或 2KB
            int dictStart = latin.LastIndexOf("<<", s, StringComparison.Ordinal);
            if (dictStart < 0) continue;
            if (s - dictStart > 4096) continue;
            string dict = latin[dictStart..s];
            bool isImage = dict.Contains("/Subtype/Image", StringComparison.Ordinal) || dict.Contains("/Subtype /Image", StringComparison.Ordinal);
            bool isXObjectForm = dict.Contains("/Subtype/Form", StringComparison.Ordinal) || dict.Contains("/Subtype /Form", StringComparison.Ordinal);
            if (isImage) continue;
            bool flate = dict.Contains("FlateDecode", StringComparison.Ordinal);
            // stream 关键字后应为 CRLF 或 LF
            int p = s + 6;
            if (p < latin.Length && latin[p] == '\r') p++;
            if (p < latin.Length && latin[p] == '\n') p++;
            int end = latin.IndexOf("endstream", p, StringComparison.Ordinal);
            if (end < 0) break;
            search = end + 9;
            int len = end - p;
            while (len > 0 && (latin[p + len - 1] == '\r' || latin[p + len - 1] == '\n')) len--;
            if (len <= 0) continue;
            streamsSeen++;
            string content;
            if (flate)
            {
                if (len > MaxPdfInflateBytes * 4) continue;
                byte[] compressed = new byte[len];
                Array.Copy(Encoding.Latin1.GetBytes(latin.Substring(p, len)), 0, compressed, 0, len);
                string? inflated = TryInflate(compressed, MaxPdfInflateBytes);
                if (inflated is null) continue;
                content = inflated;
            }
            else
            {
                if (len > MaxPdfInflateBytes) continue;
                content = latin.Substring(p, len);
            }
            // 仅处理包含文本操作符的内容
            if (content.IndexOf("BT", StringComparison.Ordinal) < 0 || !(content.Contains("Tj", StringComparison.Ordinal) || content.Contains("TJ", StringComparison.Ordinal))) continue;
            streamsParsed++;
            ExtractPdfOperators(content, sink);
            if (sink.Truncated) { truncated = true; break; }
        }
    }

    static string? TryInflate(byte[] compressed, int maxBytes)
    {
        try
        {
            using var input = new MemoryStream(compressed, writable: false);
            using var z = new ZLibStream(input, CompressionMode.Decompress, leaveOpen: false);
            using var output = new MemoryStream();
            byte[] buf = new byte[8192];
            int n;
            while ((n = z.Read(buf, 0, buf.Length)) > 0)
            {
                if (output.Length + n > maxBytes) { output.Write(buf, 0, maxBytes - (int)output.Length); break; }
                output.Write(buf, 0, n);
            }
            return Encoding.Latin1.GetString(output.ToArray());
        }
        catch
        {
            return null;
        }
    }

    /// <summary>在内容流中识别 BT…ET 块内的 Tj / TJ / ' / " 文本操作，仅处理字面量字符串。</summary>
    static void ExtractPdfOperators(string content, TextSink sink)
    {
        int i = 0;
        int n = content.Length;
        while (i < n && !sink.Truncated)
        {
            int bt = content.IndexOf("BT", i, StringComparison.Ordinal);
            if (bt < 0) break;
            int afterBt = bt + 2;
            if (bt > 0 && char.IsLetter(content[bt - 1])) { i = afterBt; continue; }
            if (afterBt < n && char.IsLetter(content[afterBt])) { i = afterBt; continue; }
            int et = content.IndexOf("ET", afterBt, StringComparison.Ordinal);
            if (et < 0) et = n;
            int p = afterBt;
            bool wroteInBlock = false;
            while (p < et && !sink.Truncated)
            {
                char c = content[p];
                if (c == '(')
                {
                    string lit = ReadPdfLiteral(content, p);
                    int q = SkipLiteral(content, p);
                    int op = SkipWsAndArrays(content, q, et);
                    string oper = ReadOperator(content, op, et);
                    if (oper is "Tj" or "'" or "\"" )
                    {
                        if (wroteInBlock) sink.Append(" ");
                        sink.Append(lit);
                        wroteInBlock = true;
                        if (oper is "'" or "\"") sink.NewLine();
                    }
                    p = Math.Max(q, p + 1);
                    continue;
                }
                if (c == '[')
                {
                    // TJ 数组：按元素拼接，字面量字符串收集，较大负值视为词间距。
                    int q = p + 1;
                    var parts = new StringBuilder();
                    while (q < et && content[q] != ']')
                    {
                        char d = content[q];
                        if (d == '(')
                        {
                            parts.Append(ReadPdfLiteral(content, q));
                            q = SkipLiteral(content, q);
                            continue;
                        }
                        q++;
                    }
                    int close = q < et ? q + 1 : et;
                    int op = SkipWsAndArrays(content, close, et);
                    string oper = ReadOperator(content, op, et);
                    if (oper == "TJ" && parts.Length > 0)
                    {
                        if (wroteInBlock) sink.Append(" ");
                        sink.Append(parts.ToString());
                        wroteInBlock = true;
                    }
                    p = Math.Max(close, p + 1);
                    continue;
                }
                if (c == 'T' && (content.AsSpan(p).StartsWith("Td") || content.AsSpan(p).StartsWith("TD") || content.AsSpan(p).StartsWith("Tm") || content.AsSpan(p).StartsWith("T*")))
                {
                    if (wroteInBlock) { sink.NewLine(); wroteInBlock = false; }
                    p += 2;
                    continue;
                }
                p++;
            }
            if (wroteInBlock) sink.NewLine();
            i = et >= n ? n : et + 2;
        }
    }

    static int SkipLiteral(string s, int start)
    {
        int i = start + 1;
        int depth = 0;
        int limit = Math.Min(s.Length, start + 65_536);
        while (i < limit)
        {
            char c = s[i];
            if (c == '\\') { i += 2; continue; }
            if (c == '(') { depth++; i++; continue; }
            if (c == ')') { if (depth == 0) return i + 1; depth--; i++; continue; }
            i++;
        }
        return limit;
    }

    static int SkipWsAndArrays(string s, int p, int limit)
    {
        while (p < limit)
        {
            char c = s[p];
            if (IsPdfWhite(c)) { p++; continue; }
            if (c == ']' || c == '>') { p++; continue; }
            break;
        }
        return p;
    }

    static string ReadOperator(string s, int p, int limit)
    {
        int start = p;
        while (p < limit && p - start < 4 && !IsPdfWhite(s[p]) && s[p] != '(' && s[p] != '[' && s[p] != '/') p++;
        return s.Substring(start, p - start);
    }

    // ---------------------------------------------------------------- audio / video metadata

    static ushort U16LE(byte[] b, int o) => o >= 0 && o + 1 < b.Length ? (ushort)(b[o] | b[o + 1] << 8) : (ushort)0;
    static uint U32LE(byte[] b, int o) => o >= 0 && o + 3 < b.Length ? (uint)(b[o] | b[o + 1] << 8 | b[o + 2] << 16 | b[o + 3] << 24) : 0u;
    static ulong U64LE(byte[] b, int o) => o >= 0 && o + 7 < b.Length ? (ulong)U32LE(b, o) | ((ulong)U32LE(b, o + 4) << 32) : 0ul;
    static uint U32BE(byte[] b, int o) => o >= 0 && o + 3 < b.Length ? (uint)(b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3]) : 0u;
    static ulong U64BE(byte[] b, int o) => o >= 0 && o + 7 < b.Length ? ((ulong)U32BE(b, o) << 32) | U32BE(b, o + 4) : 0ul;
    static bool HasAscii(byte[] b, int o, string tag) => o >= 0 && o + tag.Length <= b.Length && StartsWith(b.AsSpan(o), System.Text.Encoding.ASCII.GetBytes(tag));
    static string Ascii(byte[] b, int o, int len) => o >= 0 && len > 0 && o + len <= b.Length ? Encoding.ASCII.GetString(b, o, len).TrimEnd('\0', ' ') : string.Empty;

    static string FmtDuration(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) return string.Empty;
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    static string FmtBitrate(double bps) => bps <= 0 ? string.Empty : (bps >= 1_000_000 ? (bps / 1_000_000d).ToString("0.0", CultureInfo.InvariantCulture) + " Mbps" : (bps / 1_000d).ToString("0", CultureInfo.InvariantCulture) + " kbps");

    static string NameOfContainer(byte[] data, string ext)
    {
        if (HasAscii(data, 0, "RIFF") && HasAscii(data, 8, "WAVE")) return "WAV";
        if (HasAscii(data, 0, "RIFF") && HasAscii(data, 8, "AVI ")) return "AVI";
        if (HasAscii(data, 0, "fLaC")) return "FLAC";
        if (HasAscii(data, 0, "OggS")) return "Ogg";
        if (HasAscii(data, 4, "ftyp")) return ext is ".mov" ? "QuickTime MOV" : "MP4";
        if (HasAscii(data, 0, "ID3") || (data.Length > 1 && data[0] == 0xFF && (data[1] & 0xE0) == 0xE0)) return "MP3 / AAC";
        if (data.Length >= 4 && data[0] == 0x1A && data[1] == 0x45 && data[2] == 0xDF && data[3] == 0xA3) return "Matroska / WebM";
        return ext.TrimStart('.').ToUpperInvariant();
    }

    static DocumentPreview ParseAudio(byte[] data, string path, string format)
    {
        const DocumentPreviewKind kind = DocumentPreviewKind.Audio;
        string title = FileTitle(path);
        string ext = Path.GetExtension(path).ToLowerInvariant();
        var meta = new List<string>();
        string container = NameOfContainer(data, ext);
        meta.Add("容器格式：" + container);
        meta.Add("文件大小：" + WorkspaceFiles.FormatSize(data.Length));
        try
        {
            if (HasAscii(data, 0, "RIFF") && HasAscii(data, 8, "WAVE"))
            {
                int p = 12;
                int fmtTag = 0, channels = 0, sampleRate = 0, bits = 0;
                long dataBytes = 0;
                while (p + 8 <= data.Length)
                {
                    string id = Ascii(data, p, 4);
                    uint size = U32LE(data, p + 4);
                    int body = p + 8;
                    if (HasAscii(data, p, "fmt ") && body + 16 <= data.Length)
                    {
                        fmtTag = U16LE(data, body);
                        channels = U16LE(data, body + 2);
                        sampleRate = (int)U32LE(data, body + 4);
                        bits = U16LE(data, body + 14);
                    }
                    else if (HasAscii(data, p, "data")) dataBytes = Math.Min(size, (uint)Math.Max(0, data.Length - body));
                    long next = (long)body + size + (size & 1);
                    if (next <= p || next > data.Length) break;
                    p = (int)next;
                }
                if (channels > 0) meta.Add("声道数：" + channels);
                if (sampleRate > 0) meta.Add("采样率：" + sampleRate.ToString(CultureInfo.InvariantCulture) + " Hz");
                if (bits > 0) meta.Add("位深：" + bits + " bit");
                if (fmtTag > 0) meta.Add("编码：" + (fmtTag == 1 ? "PCM" : fmtTag == 3 ? "IEEE Float" : "Format " + fmtTag));
                long byteRate = (long)sampleRate * channels * Math.Max(1, bits / 8);
                if (byteRate > 0 && dataBytes > 0)
                {
                    double sec = dataBytes / (double)byteRate;
                    meta.Add("时长：" + FmtDuration(sec));
                    meta.Add("码率：" + FmtBitrate(byteRate * 8));
                }
            }
            else if (HasAscii(data, 0, "fLaC"))
            {
                // STREAMINFO block starts after "fLaC" + 4-byte block header.
                if (data.Length >= 42)
                {
                    int o = 8;
                    int sr = (data[o + 10] & 0x0F) << 12 | data[o + 11] << 4 | data[o + 12] >> 4;
                    int ch = ((data[o + 12] >> 1) & 0x07) + 1;
                    int bps = (((data[o + 12] & 1) << 4) | (data[o + 13] >> 4)) + 1;
                    ulong total = ((ulong)(data[o + 13] & 0x0F) << 32) | U32BE(data, o + 14);
                    meta.Add("声道数：" + ch);
                    if (sr > 0) meta.Add("采样率：" + sr.ToString(CultureInfo.InvariantCulture) + " Hz");
                    meta.Add("位深：" + bps + " bit");
                    if (sr > 0 && total > 0) meta.Add("时长：" + FmtDuration(total / (double)sr));
                    if (total > 0 && sr > 0) meta.Add("平均码率：" + FmtBitrate(data.Length * 8.0 / (total / (double)sr)));
                }
            }
            else if (HasAscii(data, 4, "ftyp"))
            {
                var v = ReadMp4Info(data);
                if (v.DurationSeconds > 0) meta.Add("时长：" + FmtDuration(v.DurationSeconds));
                if (v.Channels > 0) meta.Add("声道数：" + v.Channels);
                if (v.SampleRate > 0) meta.Add("采样率：" + v.SampleRate.ToString(CultureInfo.InvariantCulture) + " Hz");
                if (v.Brand.Length > 0) meta.Add("Brand：" + v.Brand);
                if (v.DurationSeconds > 0) meta.Add("平均码率：" + FmtBitrate(data.Length * 8.0 / v.DurationSeconds));
            }
            else if (HasAscii(data, 0, "OggS"))
            {
                meta.Add("说明：Ogg 容器可包含 Vorbis / Opus 音频；当前仅解析容器头与文件大小。");
            }
            else
            {
                int frame = FindMp3Frame(data, out int bitrate, out int sampleRate, out int channels, out bool adts);
                if (frame >= 0)
                {
                    if (adts)
                    {
                        meta.Add("编码：AAC (ADTS)");
                        if (channels > 0) meta.Add("声道数：" + channels);
                        if (sampleRate > 0) meta.Add("采样率：" + sampleRate.ToString(CultureInfo.InvariantCulture) + " Hz");
                        if (bitrate > 0 && data.Length > frame)
                        {
                            double sec = (data.Length - frame) * 8.0 / bitrate;
                            meta.Add("时长：" + FmtDuration(sec));
                            meta.Add("码率：" + FmtBitrate(bitrate));
                        }
                    }
                    else
                    {
                        meta.Add("编码：MPEG Layer " + (bitrate > 0 ? "音频" : "Audio"));
                        if (channels > 0) meta.Add("声道数：" + channels);
                        if (sampleRate > 0) meta.Add("采样率：" + sampleRate.ToString(CultureInfo.InvariantCulture) + " Hz");
                        if (bitrate > 0 && data.Length > frame)
                        {
                            double sec = (data.Length - frame) * 8.0 / bitrate;
                            meta.Add("时长：" + FmtDuration(sec));
                            meta.Add("码率：" + FmtBitrate(bitrate));
                        }
                    }
                }
                else meta.Add("说明：未识别到音频帧头，可能为 VBR / 加密或特殊编码容器。");
            }
        }
        catch (Exception ex)
        {
            meta.Add("解析提示：部分容器信息不可用（" + SafeMessage(ex) + "）");
        }
        string summary = string.Join(" · ", meta);
        return new DocumentPreview(kind, title, meta, summary, false, false, string.Empty, string.Empty, format, path);
    }

    static int FindMp3Frame(byte[] data, out int bitrate, out int sampleRate, out int channels, out bool adts)
    {
        bitrate = 0; sampleRate = 0; channels = 0; adts = false;
        int start = 0;
        if (HasAscii(data, 0, "ID3") && data.Length >= 10)
        {
            int size = (data[6] & 0x7F) << 21 | (data[7] & 0x7F) << 14 | (data[8] & 0x7F) << 7 | (data[9] & 0x7F);
            start = Math.Min(data.Length, 10 + size);
        }
        int limit = Math.Min(data.Length - 4, start + 256 * 1024);
        for (int i = start; i < limit; i++)
        {
            if (data[i] != 0xFF || (data[i + 1] & 0xE0) != 0xE0) continue;
            int b1 = data[i + 1], b2 = data[i + 2];
            if ((b1 & 0xF6) == 0xF0) // ADTS
            {
                int profile = (b2 >> 6) & 3;
                int srIdx = (b2 >> 2) & 0x0F;
                int ch = ((b2 & 1) << 2) | ((data[i + 3] >> 6) & 3);
                int[] rates = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];
                if (srIdx >= rates.Length) continue;
                sampleRate = rates[srIdx];
                channels = ch == 7 ? 8 : ch;
                adts = true;
                return i;
            }
            int version = (b1 >> 3) & 3;
            int layer = (b1 >> 1) & 3;
            int brIdx = (b2 >> 4) & 0x0F;
            int srIdx2 = (b2 >> 2) & 3;
            if (version == 1 || layer == 0 || brIdx == 0 || brIdx == 15 || srIdx2 == 3) continue;
            int[,] brTable = {
                {0,32,64,96,128,160,192,224,256,288,320,352,384,416,448,0 },
                {0,32,48,56,64,80,96,112,128,160,192,224,256,320,384,0 },
                {0,32,40,48,56,64,80,96,112,128,160,192,224,256,320,0 },
            };
            int row = version == 3 ? (layer == 3 ? 0 : layer == 2 ? 1 : 2) : 2;
            int[] ratesV1 = [44100, 48000, 32000];
            int[] ratesV2 = [22050, 24000, 16000];
            int[] ratesV25 = [11025, 12000, 8000];
            sampleRate = version == 3 ? ratesV1[srIdx2] : version == 2 ? ratesV2[srIdx2] : ratesV25[srIdx2];
            int kbps = brTable[row, brIdx];
            bitrate = kbps * 1000;
            channels = ((data[i + 3] >> 6) & 3) == 3 ? 1 : 2;
            return i;
        }
        return -1;
    }

    readonly record struct Mp4Info(double DurationSeconds, int Width, int Height, int Channels, int SampleRate, string Brand);

    static Mp4Info ReadMp4Info(byte[] data)
    {
        double duration = 0;
        int width = 0, height = 0, channels = 0, sampleRate = 0;
        string brand = data.Length >= 12 ? Ascii(data, 8, 4) : string.Empty;
        var stack = new Stack<(int Start, int End, int Depth)>();
        ScanBoxes(data, 0, Math.Min(data.Length, 8 * 1024 * 1024), 0, ref duration, ref width, ref height, ref channels, ref sampleRate);
        return new Mp4Info(duration, width, height, channels, sampleRate, brand);
    }

    static void ScanBoxes(byte[] data, int start, int end, int depth, ref double duration, ref int width, ref int height, ref int channels, ref int sampleRate)
    {
        if (depth > 5) return;
        int p = start;
        while (p + 8 <= end)
        {
            ulong size = U32BE(data, p);
            string type = Ascii(data, p + 4, 4);
            int header = 8;
            if (size == 1 && p + 16 <= end) { size = U64BE(data, p + 8); header = 16; }
            else if (size == 0) size = (ulong)(end - p);
            if (size < (ulong)header || p + (long)size > end) break;
            int body = p + header;
            int boxEnd = p + (int)size;
            if (type == "mvhd" && body + 20 <= boxEnd)
            {
                int version = data[body];
                if (version == 1 && body + 32 <= boxEnd)
                {
                    uint timescale = U32BE(data, body + 20);
                    ulong dur = U64BE(data, body + 24);
                    if (timescale > 0) duration = dur / (double)timescale;
                }
                else
                {
                    uint timescale = U32BE(data, body + 12);
                    uint dur = U32BE(data, body + 16);
                    if (timescale > 0) duration = dur / (double)timescale;
                }
            }
            else if (type == "tkhd" && body + 84 <= boxEnd)
            {
                int w = (int)(U32BE(data, boxEnd - 8) >> 16);
                int h = (int)(U32BE(data, boxEnd - 4) >> 16);
                if (w > width && h > height) { width = w; height = h; }
            }
            else if (type == "mdhd" && body + 24 <= boxEnd)
            {
                if (data[body] == 1 && body + 32 <= boxEnd) sampleRate = (int)(U32BE(data, body + 20) >> 16);
                else sampleRate = (int)(U32BE(data, body + 12) >> 16);
            }
            if (type == "stsd" && body + 36 <= boxEnd)
            {
                int entryCount = (int)U32BE(data, body + 4);
                if (entryCount > 0)
                {
                    int entry = body + 8;
                    string codec = Ascii(data, entry + 4, 4);
                    if (codec is "mp4a" or "alac" or "Opus" or "fLaC")
                    {
                        if (entry + 28 <= boxEnd) channels = U16BE(data, entry + 24);
                        if (entry + 32 <= boxEnd) sampleRate = (int)(U32BE(data, entry + 28) >> 16);
                    }
                }
            }
            if (type is "moov" or "trak" or "mdia" or "minf" or "stbl")
                ScanBoxes(data, body, boxEnd, depth + 1, ref duration, ref width, ref height, ref channels, ref sampleRate);
            p = boxEnd;
        }
    }

    static ushort U16BE(byte[] b, int o) => o >= 0 && o + 1 < b.Length ? (ushort)(b[o] << 8 | b[o + 1]) : (ushort)0;

    static DocumentPreview ParseVideo(byte[] data, string path, string format)
    {
        const DocumentPreviewKind kind = DocumentPreviewKind.Video;
        string title = FileTitle(path);
        string ext = Path.GetExtension(path).ToLowerInvariant();
        var meta = new List<string>();
        string container = NameOfContainer(data, ext);
        meta.Add("容器格式：" + container);
        meta.Add("文件大小：" + WorkspaceFiles.FormatSize(data.Length));
        try
        {
            if (HasAscii(data, 4, "ftyp"))
            {
                var info = ReadMp4Info(data);
                if (info.Brand.Length > 0) meta.Add("Brand：" + info.Brand);
                if (info.DurationSeconds > 0) meta.Add("时长：" + FmtDuration(info.DurationSeconds));
                if (info.Width > 0 && info.Height > 0) meta.Add("分辨率：" + info.Width + " × " + info.Height);
                if (info.SampleRate > 0) meta.Add("音频采样率：" + info.SampleRate.ToString(CultureInfo.InvariantCulture) + " Hz");
                if (info.Channels > 0) meta.Add("音频声道：" + info.Channels);
                if (info.DurationSeconds > 0) meta.Add("平均码率：" + FmtBitrate(data.Length * 8.0 / info.DurationSeconds));
            }
            else if (HasAscii(data, 0, "RIFF") && HasAscii(data, 8, "AVI "))
            {
                int avih = FindBytes(data, "avih", 12);
                if (avih >= 0 && avih + 8 + 40 <= data.Length)
                {
                    int b = avih + 8;
                    uint usecPerFrame = U32LE(data, b);
                    uint totalFrames = U32LE(data, b + 16);
                    uint streams = U32LE(data, b + 24);
                    uint w = U32LE(data, b + 32), h = U32LE(data, b + 36);
                    if (w > 0 && h > 0) meta.Add("分辨率：" + w + " × " + h);
                    if (streams > 0) meta.Add("流数量：" + streams);
                    if (usecPerFrame > 0 && totalFrames > 0)
                    {
                        double sec = usecPerFrame * totalFrames / 1_000_000.0;
                        meta.Add("时长：" + FmtDuration(sec));
                        if (sec > 0) meta.Add("平均码率：" + FmtBitrate(data.Length * 8.0 / sec));
                    }
                }
            }
            else if (data.Length >= 4 && data[0] == 0x1A && data[1] == 0x45 && data[2] == 0xDF && data[3] == 0xA3)
            {
                string docType = FindAsciiText(data, "webm", 64) ? "webm" : FindAsciiText(data, "matroska", 64) ? "matroska" : string.Empty;
                if (docType.Length > 0) meta.Add("DocType：" + docType);
                meta.Add("说明：Matroska / WebM 仅解析容器标识；完整时长与轨道信息需要解码器。");
            }
            else meta.Add("说明：未识别到受支持的视频容器头，无法提取更多元数据。");
        }
        catch (Exception ex)
        {
            meta.Add("解析提示：部分容器信息不可用（" + SafeMessage(ex) + "）");
        }
        string summary = string.Join(" · ", meta);
        return new DocumentPreview(kind, title, meta, summary, false, false, string.Empty, string.Empty, format, path);
    }

    static int FindBytes(byte[] data, string ascii, int start)
    {
        byte[] needle = Encoding.ASCII.GetBytes(ascii);
        int limit = data.Length - needle.Length;
        for (int i = Math.Max(0, start); i <= limit; i++)
        {
            bool ok = true;
            for (int j = 0; j < needle.Length; j++)
                if (data[i + j] != needle[j]) { ok = false; break; }
            if (ok) return i;
        }
        return -1;
    }

    static bool FindAsciiText(byte[] data, string ascii, int scanLimit)
    {
        int idx = FindBytes(data, ascii, 0);
        return idx >= 0 && idx < scanLimit;
    }
}
