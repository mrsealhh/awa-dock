using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AwaDock.Core;

/// <summary>生成支持诊断包时的输入：环境元数据、可选的业务摘要键值与诊断日志条目。</summary>
public sealed record SupportBundleInput(
    string AppVersion = "",
    string Platform = "",
    string HostName = "",
    string OsDescription = "",
    string Workspace = "",
    IReadOnlyList<DiagnosticEntry>? Entries = null,
    IReadOnlyList<KeyValuePair<string, string>>? Summary = null,
    string Language = "",
    string OsArchitecture = "",
    string ProcessArchitecture = "");

/// <summary>支持诊断包的有界与脱敏选项；GeneratedAt 可固定以保证输出确定性。</summary>
public sealed record SupportBundleOptions(
    DateTimeOffset? GeneratedAt = null,
    int MaxEntries = SupportBundle.DefaultMaxEntries,
    int MaxTotalChars = SupportBundle.DefaultMaxTotalChars,
    int MaxPerEntryDetail = SupportBundle.DefaultMaxPerEntryDetail,
    int MaxTitleLength = SupportBundle.DefaultMaxTitleLength,
    int MaxRecentProblems = SupportBundle.DefaultMaxRecentProblems,
    bool RedactHighEntropy = true,
    int MaxArchiveBytes = SupportBundle.DefaultMaxArchiveBytes);

/// <summary>诊断包脱敏统计：按类别记录替换次数。</summary>
public sealed record SupportBundleRedactionStats(
    int TokenPrefix = 0,
    int Bearer = 0,
    int SensitiveKey = 0,
    int HighEntropy = 0,
    int HomePath = 0,
    int Pem = 0)
{
    public static SupportBundleRedactionStats Empty { get; } = new();

    public int Total => TokenPrefix + Bearer + SensitiveKey + HighEntropy + HomePath + Pem;

    public SupportBundleRedactionStats Add(SupportBundleRedactionStats other) => new(
        TokenPrefix + other.TokenPrefix,
        Bearer + other.Bearer,
        SensitiveKey + other.SensitiveKey,
        HighEntropy + other.HighEntropy,
        HomePath + other.HomePath,
        Pem + other.Pem);
}

/// <summary>单段文本脱敏结果及其统计。</summary>
public sealed record SupportBundleRedactionResult(string Text, SupportBundleRedactionStats Stats);

/// <summary>诊断包文本构建结果及其脱敏统计。</summary>
public sealed record SupportBundleBuildResult(string Text, SupportBundleRedactionStats Redaction);

/// <summary>
/// 面向问题反馈的“诊断包”纯函数核心：把环境摘要、业务统计与最近诊断日志整理为
/// 经过额外脱敏、长度有界的 Markdown 或 JSON（version 1）。NativeAOT / WASM 安全。
/// </summary>
public static class SupportBundle
{
    public const int FormatVersion = 1;
    public const int DefaultMaxEntries = 200;
    public const int DefaultMaxTotalChars = 120_000;
    public const int DefaultMaxPerEntryDetail = 2000;
    public const int DefaultMaxTitleLength = 160;
    public const int DefaultMaxRecentProblems = 20;
    public const int MinTotalChars = 1024;
    public const int DefaultMaxArchiveBytes = 2_000_000;
    public const string HighEntropyMarker = "[REDACTED:high-entropy]";
    public const int HighEntropyMinLength = 20;
    public const double HighEntropyMinBits = 3.6;

    const int MaxFieldLength = 240;
    const int MaxSummaryKeyLength = 64;
    const int MaxSummaryValueLength = 300;

    // ---------------------------------------------------------------- redaction

    /// <summary>
    /// 诊断包专用的保守脱敏：在 DiagnosticsLog.RedactSecrets 的基础上额外移除 PEM 私钥块，
    /// 并把用户主目录中的用户名段替换为 &lt;user&gt;。可对所有输出字段重复调用。
    /// </summary>
    public static string RedactForBundle(string? text) => RedactForBundleWithStats(text).Text;

    /// <summary>脱敏并返回各类别统计；RedactHighEntropy=false 时跳过高熵凭据扫描。</summary>
    public static SupportBundleRedactionResult RedactForBundleWithStats(string? text, bool redactHighEntropy = true)
    {
        if (string.IsNullOrEmpty(text)) return new SupportBundleRedactionResult(string.Empty, SupportBundleRedactionStats.Empty);
        var counts = new int[6];
        string redacted = RedactForBundleCore(text, redactHighEntropy, counts);
        return new SupportBundleRedactionResult(redacted, ToStats(counts));
    }

    static SupportBundleRedactionStats ToStats(int[] c) => new(c[0], c[1], c[2], c[3], c[4], c[5]);

    static string RedactForBundleCore(string text, bool redactHighEntropy, int[] counts)
    {
        SecretRedactionCounts secretCounts = DiagnosticLog.RedactSecretsCounts(text);
        counts[1] += secretCounts.Bearer;
        counts[0] += secretCounts.TokenPrefix;
        counts[2] += secretCounts.SensitiveKey;
        string redacted = DiagnosticLog.RedactSecrets(text);
        redacted = RedactPemPrivateKeys(redacted, counts);
        redacted = RedactHomePaths(redacted, counts);
        if (redactHighEntropy) redacted = RedactHighEntropyTokens(redacted, counts);
        return redacted;
    }

    static string RedactPemPrivateKeys(string text, int[]? counts = null)
    {
        int search = 0;
        while (search < text.Length)
        {
            int begin = text.IndexOf("-----BEGIN ", search, StringComparison.OrdinalIgnoreCase);
            if (begin < 0) break;
            int headerEnd = text.IndexOf("-----", begin + 11, StringComparison.Ordinal);
            if (headerEnd < 0) break;
            string header = text.Substring(begin, headerEnd + 5 - begin);
            if (header.IndexOf("PRIVATE KEY", StringComparison.OrdinalIgnoreCase) < 0)
            {
                search = headerEnd + 5;
                continue;
            }
            int endIdx = text.IndexOf("-----END ", headerEnd + 5, StringComparison.OrdinalIgnoreCase);
            int end = -1;
            if (endIdx >= 0)
            {
                int endLine = text.IndexOf("-----", endIdx + 9, StringComparison.Ordinal);
                if (endLine >= 0) end = endLine + 5;
            }
            if (end < 0) end = headerEnd + 5;
            text = string.Concat(text.AsSpan(0, begin), "[已脱敏私钥]", text.AsSpan(end));
            if (counts is not null) counts[5]++;
            search = begin + 6;
        }
        return text;
    }

    static string RedactHomePaths(string text, int[]? counts = null)
    {
        string[] prefixes = ["C:\\Users\\", "/home/", "/Users/"];
        string result = text;
        foreach (string prefix in prefixes)
        {
            int pos = 0;
            var sb = new StringBuilder(result.Length);
            bool changed = false;
            while (pos < result.Length)
            {
                int idx = result.IndexOf(prefix, pos, StringComparison.OrdinalIgnoreCase);
                if (idx < 0)
                {
                    sb.Append(result, pos, result.Length - pos);
                    break;
                }
                int nameStart = idx + prefix.Length;
                int nameEnd = nameStart;
                while (nameEnd < result.Length)
                {
                    char c = result[nameEnd];
                    if (c == '\\' || c == '/' || char.IsWhiteSpace(c) || c == '"' || c == '\'' ||
                        c == ',' || c == ')' || c == ']' || c == ';' || c == ':' || c == '<' || c == '>')
                        break;
                    nameEnd++;
                }
                if (nameEnd <= nameStart)
                {
                    sb.Append(result, pos, nameStart - pos);
                    pos = nameStart;
                    continue;
                }
                string name = result[nameStart..nameEnd];
                if (name == "<user>" || name == "...")
                {
                    sb.Append(result, pos, nameEnd - pos);
                    pos = nameEnd;
                    continue;
                }
                sb.Append(result, pos, nameStart - pos).Append("<user>");
                if (counts is not null) counts[4]++;
                changed = true;
                pos = nameEnd;
            }
            if (changed) result = sb.ToString();
        }
        return result;
    }

    /// <summary>
    /// 高熵凭据扫描：仅替换长度 &gt;= 20、同时含大小写字母与数字、香农熵 &gt;= 3.6 bits/char 的 ASCII 令牌。
    /// 十六进制摘要 / Git SHA / UUID、路径、URL（无内嵌凭据）、中文、snake_case / kebab-case 标识符不会被替换。
    /// </summary>
    static string RedactHighEntropyTokens(string text, int[]? counts = null)
    {
        int i = 0;
        int last = 0;
        StringBuilder? sb = null;
        while (i < text.Length)
        {
            if (!IsEntropyTokenChar(text[i])) { i++; continue; }
            int start = i;
            while (i < text.Length && IsEntropyTokenChar(text[i])) i++;
            int len = i - start;
            if (len < HighEntropyMinLength || len > 4096) continue;
            if (!LooksHighEntropy(text.AsSpan(start, len))) continue;
            sb ??= new StringBuilder(text.Length + 32);
            sb.Append(text, last, start - last).Append(HighEntropyMarker);
            last = i;
            if (counts is not null) counts[3]++;
        }
        if (sb is null) return text;
        sb.Append(text, last, text.Length - last);
        return sb.ToString();
    }

    static bool IsEntropyTokenChar(char c) =>
        (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') ||
        c == '+' || c == '-' || c == '_';

    static bool LooksHighEntropy(ReadOnlySpan<char> token)
    {
        bool lower = false, upper = false, digit = false;
        Span<int> freq = stackalloc int[128];
        for (int i = 0; i < token.Length; i++)
        {
            char c = token[i];
            if (c >= 'a' && c <= 'z') lower = true;
            else if (c >= 'A' && c <= 'Z') upper = true;
            else if (c >= '0' && c <= '9') digit = true;
            if (c < 128) freq[c]++;
        }
        // 混合字符类：必须同时含大小写字母与数字，避免普通英文短语 / 纯小写标识符误伤。
        if (!lower || !upper || !digit) return false;
        // 十六进制摘要 / Git SHA / UUID 不脱敏。
        bool hexOnly = true;
        int distinct = 0;
        for (int i = 0; i < freq.Length; i++)
        {
            if (freq[i] == 0) continue;
            distinct++;
            char c = (char)i;
            bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F') || c == '-';
            if (!isHex) hexOnly = false;
        }
        if (hexOnly) return false;
        if (distinct < 8) return false;
        double entropy = 0;
        for (int i = 0; i < freq.Length; i++)
        {
            int f = freq[i];
            if (f == 0) continue;
            double p = (double)f / token.Length;
            entropy -= p * Math.Log2(p);
        }
        return entropy >= HighEntropyMinBits;
    }

    // ---------------------------------------------------------------- markdown

    /// <summary>生成经过脱敏、按条目数与总字符数有界的 Markdown 诊断包。</summary>
    public static string BuildMarkdown(SupportBundleInput? input, SupportBundleOptions? options = null) =>
        BuildMarkdownResult(input, options).Text;

    /// <summary>生成 Markdown 诊断包并返回累计的脱敏统计。</summary>
    public static SupportBundleBuildResult BuildMarkdownResult(SupportBundleInput? input, SupportBundleOptions? options = null)
    {
        var opts = NormalizeOptions(options);
        var prepared = Prepare(input, opts);
        var all = prepared.AllEntries;
        var counts = DiagnosticLog.CountByLevel(all);
        var included = prepared.Entries;
        int originalCount = included.Count;
        bool entriesTruncated = prepared.EntriesTruncated;
        bool sizeTruncated = false;

        string md = BuildMarkdownCore(prepared, opts, counts, originalCount, all.Count, included, entriesTruncated, sizeTruncated);
        while (md.Length > opts.MaxTotalChars && included.Count > 0)
        {
            included = included.GetRange(0, included.Count - 1);
            sizeTruncated = true;
            md = BuildMarkdownCore(prepared, opts, counts, originalCount, all.Count, included, entriesTruncated, sizeTruncated);
        }
        if (md.Length > opts.MaxTotalChars)
        {
            sizeTruncated = true;
            md = BuildMarkdownCore(prepared, opts, counts, originalCount, all.Count, included, entriesTruncated, sizeTruncated);
            string notice = "\n\n> …（诊断包已截断：超出最大长度上限 " + opts.MaxTotalChars.ToString(CultureInfo.InvariantCulture) + " 字符）\n";
            int keep = Math.Max(0, opts.MaxTotalChars - notice.Length);
            if (md.Length > keep) md = md[..keep];
            md += notice;
        }
        return new SupportBundleBuildResult(md, prepared.Stats);
    }

    static string BuildMarkdownCore(
        PreparedBundle input,
        NormalizedOptions opts,
        DiagnosticCounts counts,
        int originalIncluded,
        int totalEntries,
        List<BoundedEntry> included,
        bool entriesTruncated,
        bool sizeTruncated)
    {
        var sb = new StringBuilder(8192);
        sb.Append("# AwaDock 诊断包\n\n");
        sb.Append("> 本诊断包由 AwaDock 自动生成并已自动脱敏，仅包含本机诊断摘要与最近日志。\n\n");

        sb.Append("## 元数据\n\n");
        AppendMetaLine(sb, "诊断包版本", CodeSpan(FormatVersion.ToString(CultureInfo.InvariantCulture)));
        AppendMetaLine(sb, "生成时间", EscapeInline(opts.GeneratedAt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture))
            + "（" + CodeSpan(opts.GeneratedAt.ToString("O", CultureInfo.InvariantCulture)) + "）");
        AppendMetaLine(sb, "应用版本", CodeSpan(input.AppVersion));
        AppendMetaLine(sb, "平台", EscapeInline(input.Platform));
        AppendMetaLine(sb, "宿主", EscapeInline(input.HostName));
        AppendMetaLine(sb, "系统", EscapeInline(input.OsDescription));
        AppendMetaLine(sb, "系统架构", EscapeInline(input.OsArchitecture));
        AppendMetaLine(sb, "进程架构", EscapeInline(input.ProcessArchitecture));
        AppendMetaLine(sb, "语言", EscapeInline(input.Language));
        AppendMetaLine(sb, "工作区", CodeSpan(input.Workspace));
        AppendMetaLine(sb, "脱敏统计", EscapeInline(DescribeRedaction(input.Stats)));

        sb.Append("\n## 摘要\n\n");
        var summary = input.Summary;
        if (summary.Count == 0)
        {
            sb.Append("- 暂无额外摘要信息。\n");
        }
        else
        {
            foreach (var kv in summary)
                AppendMetaLine(sb, EscapeLabel(kv.Key), EscapeInline(kv.Value));
        }

        sb.Append("\n## 诊断统计\n\n");
        AppendMetaLine(sb, "日志总数", counts.Total.ToString(CultureInfo.InvariantCulture)
            + "（信息 " + counts.Info.ToString(CultureInfo.InvariantCulture)
            + " / 成功 " + counts.Success.ToString(CultureInfo.InvariantCulture)
            + " / 警告 " + counts.Warn.ToString(CultureInfo.InvariantCulture)
            + " / 错误 " + counts.Error.ToString(CultureInfo.InvariantCulture) + "）");
        AppendMetaLine(sb, "本包收录", included.Count.ToString(CultureInfo.InvariantCulture) + " 条（最新在前）");
        if (totalEntries > included.Count)
        {
            AppendMetaLine(sb, "截断提示", "超出上限，已省略较早的 " + (totalEntries - included.Count).ToString(CultureInfo.InvariantCulture)
                + " 条日志" + (sizeTruncated ? "（含总长度上限约束）" : string.Empty));
        }

        sb.Append("\n## 最近问题（错误 / 警告）\n\n");
        var problems = CollectProblems(included, opts.MaxRecentProblems);
        if (problems.Count == 0)
        {
            sb.Append("> 暂无错误或警告日志。\n");
        }
        else
        {
            foreach (var e in problems)
            {
                sb.Append("- **[").Append(FormatLevel(e.Entry.Level)).Append("]** ")
                  .Append(InlineCode(e.Source)).Append(' ')
                  .Append(FormatFullTime(e.Entry.Timestamp)).Append(" · ")
                  .Append(EscapeInline(e.Title));
                if (e.Detail.Length > 0)
                    sb.Append(" — ").Append(EscapeInline(DiagnosticLog.Clip(e.Detail, 200)));
                sb.Append('\n');
            }
        }

        sb.Append("\n## 最近日志\n\n");
        if (included.Count == 0)
        {
            sb.Append("> 暂无诊断日志。\n");
        }
        else
        {
            foreach (var e in included)
            {
                sb.Append("### #").Append(e.Entry.Id.ToString(CultureInfo.InvariantCulture))
                  .Append(" · [").Append(FormatLevel(e.Entry.Level)).Append("] ")
                  .Append(EscapeInline(e.Title)).Append("\n\n");
                sb.Append("- 时间: ").Append(FormatFullTime(e.Entry.Timestamp)).Append('\n');
                sb.Append("- 级别: ").Append(EscapeInline(FormatLevel(e.Entry.Level))).Append('\n');
                sb.Append("- 来源: ").Append(InlineCode(e.Source)).Append('\n');
                if (e.SessionId.Length > 0) sb.Append("- 会话: ").Append(InlineCode(e.SessionId)).Append('\n');
                if (e.Workspace.Length > 0) sb.Append("- 工作区: ").Append(InlineCode(e.Workspace)).Append('\n');
                if (e.Detail.Length > 0)
                {
                    sb.Append("- 详情").Append(e.DetailTruncated ? "（已截断）" : string.Empty).Append(":\n\n");
                    AppendFenced(sb, e.Detail);
                }
                sb.Append('\n');
            }
        }

        if (entriesTruncated || sizeTruncated)
        {
            sb.Append("> 注意：诊断包内容已按上限截断（最多 ")
              .Append(opts.MaxEntries.ToString(CultureInfo.InvariantCulture)).Append(" 条日志 / 总长度 ")
              .Append(opts.MaxTotalChars.ToString(CultureInfo.InvariantCulture)).Append(" 字符）。\n");
        }
        return sb.ToString();
    }

    static void AppendMetaLine(StringBuilder sb, string label, string value)
    {
        sb.Append("- **").Append(label).Append("**: ").Append(value.Length == 0 ? "—" : value).Append('\n');
    }

    static void AppendFenced(StringBuilder sb, string body)
    {
        string text = body.Replace("\r\n", "\n").Replace('\r', '\n');
        int maxRun = 0, run = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '`') { run++; if (run > maxRun) maxRun = run; }
            else run = 0;
        }
        string fence = new string('`', Math.Max(3, maxRun + 1));
        sb.Append(fence).Append("text\n");
        if (text.Length > 0) sb.Append(text);
        if (!text.EndsWith('\n')) sb.Append('\n');
        sb.Append(fence).Append('\n');
    }

    // ---------------------------------------------------------------- json

    /// <summary>生成经过脱敏、按条目数与总字符数有界的 JSON 诊断包（version 1）。</summary>
    public static string BuildJson(SupportBundleInput? input, SupportBundleOptions? options = null) =>
        BuildJsonResult(input, options).Text;

    /// <summary>生成 JSON 诊断包并返回累计的脱敏统计。</summary>
    public static SupportBundleBuildResult BuildJsonResult(SupportBundleInput? input, SupportBundleOptions? options = null)
    {
        var opts = NormalizeOptions(options);
        var prepared = Prepare(input, opts);
        var all = prepared.AllEntries;
        var counts = DiagnosticLog.CountByLevel(all);
        var included = prepared.Entries;
        var summary = new List<KeyValuePair<string, string>>(prepared.Summary);
        bool entriesTruncated = prepared.EntriesTruncated;
        bool sizeTruncated = false;

        string json = BuildJsonCore(prepared, opts, counts, all.Count, included, summary, entriesTruncated, sizeTruncated);
        while (json.Length > opts.MaxTotalChars && included.Count > 0)
        {
            included = included.GetRange(0, included.Count - 1);
            sizeTruncated = true;
            json = BuildJsonCore(prepared, opts, counts, all.Count, included, summary, entriesTruncated, sizeTruncated);
        }
        while (json.Length > opts.MaxTotalChars && summary.Count > 0)
        {
            summary = summary.GetRange(0, summary.Count - 1);
            sizeTruncated = true;
            json = BuildJsonCore(prepared, opts, counts, all.Count, included, summary, entriesTruncated, sizeTruncated);
        }
        return new SupportBundleBuildResult(json, prepared.Stats);
    }

    static string BuildJsonCore(
        PreparedBundle input,
        NormalizedOptions opts,
        DiagnosticCounts counts,
        int totalEntries,
        List<BoundedEntry> included,
        List<KeyValuePair<string, string>> summary,
        bool entriesTruncated,
        bool sizeTruncated)
    {
        using var stream = new MemoryStream(4096);
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            w.WriteStartObject();
            w.WriteNumber("version", FormatVersion);
            w.WriteString("generatedAt", opts.GeneratedAt.ToString("O", CultureInfo.InvariantCulture));

            w.WritePropertyName("app");
            w.WriteStartObject();
            w.WriteString("version", input.AppVersion);
            w.WriteString("platform", input.Platform);
            w.WriteString("hostName", input.HostName);
            w.WriteString("osDescription", input.OsDescription);
            w.WriteString("osArchitecture", input.OsArchitecture);
            w.WriteString("processArchitecture", input.ProcessArchitecture);
            w.WriteString("workspace", input.Workspace);
            w.WriteString("language", input.Language);
            w.WriteEndObject();

            w.WritePropertyName("redaction");
            w.WriteStartObject();
            w.WriteNumber("total", input.Stats.Total);
            w.WriteNumber("tokenPrefix", input.Stats.TokenPrefix);
            w.WriteNumber("bearer", input.Stats.Bearer);
            w.WriteNumber("sensitiveKey", input.Stats.SensitiveKey);
            w.WriteNumber("highEntropy", input.Stats.HighEntropy);
            w.WriteNumber("homePath", input.Stats.HomePath);
            w.WriteNumber("pem", input.Stats.Pem);
            w.WriteEndObject();

            w.WritePropertyName("summary");
            w.WriteStartObject();
            foreach (var kv in summary) w.WriteString(kv.Key, kv.Value);
            w.WriteEndObject();

            w.WritePropertyName("counts");
            w.WriteStartObject();
            w.WriteNumber("total", counts.Total);
            w.WriteNumber("info", counts.Info);
            w.WriteNumber("success", counts.Success);
            w.WriteNumber("warn", counts.Warn);
            w.WriteNumber("error", counts.Error);
            w.WriteNumber("included", included.Count);
            w.WriteNumber("omitted", Math.Max(0, totalEntries - included.Count));
            w.WriteEndObject();

            w.WritePropertyName("truncated");
            w.WriteStartObject();
            w.WriteBoolean("entries", entriesTruncated);
            w.WriteBoolean("totalChars", sizeTruncated);
            w.WriteNumber("maxEntries", opts.MaxEntries);
            w.WriteNumber("maxTotalChars", opts.MaxTotalChars);
            w.WriteNumber("maxPerEntryDetail", opts.MaxPerEntryDetail);
            w.WriteEndObject();

            w.WritePropertyName("problems");
            w.WriteStartArray();
            foreach (var e in CollectProblems(included, opts.MaxRecentProblems))
                WriteEntry(w, e);
            w.WriteEndArray();

            w.WritePropertyName("entries");
            w.WriteStartArray();
            foreach (var e in included) WriteEntry(w, e);
            w.WriteEndArray();

            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    static void WriteEntry(Utf8JsonWriter w, BoundedEntry e)
    {
        w.WriteStartObject();
        w.WriteNumber("id", e.Entry.Id);
        w.WriteString("timestamp", e.Entry.Timestamp.ToString("O", CultureInfo.InvariantCulture));
        w.WriteString("level", DiagnosticLog.LevelKey(e.Entry.Level));
        w.WriteString("levelLabel", FormatLevel(e.Entry.Level));
        w.WriteString("source", e.Source);
        w.WriteString("title", e.Title);
        w.WriteString("detail", e.Detail);
        w.WriteString("sessionId", e.SessionId);
        w.WriteString("workspace", e.Workspace);
        w.WriteBoolean("detailTruncated", e.DetailTruncated);
        w.WriteEndObject();
    }

    // ---------------------------------------------------------------- model helpers

    sealed record BoundedEntry(
        DiagnosticEntry Entry,
        string Source,
        string Title,
        string Detail,
        string SessionId,
        string Workspace,
        bool DetailTruncated);

    sealed record PreparedBundle(
        string AppVersion,
        string Platform,
        string HostName,
        string OsDescription,
        string OsArchitecture,
        string ProcessArchitecture,
        string Language,
        string Workspace,
        List<KeyValuePair<string, string>> Summary,
        List<BoundedEntry> Entries,
        bool EntriesTruncated,
        List<DiagnosticEntry> AllEntries,
        SupportBundleRedactionStats Stats);

    sealed record NormalizedOptions(
        DateTimeOffset GeneratedAt,
        int MaxEntries,
        int MaxTotalChars,
        int MaxPerEntryDetail,
        int MaxTitleLength,
        int MaxRecentProblems,
        bool RedactHighEntropy,
        int MaxArchiveBytes);

    static NormalizedOptions NormalizeOptions(SupportBundleOptions? options)
    {
        options ??= new SupportBundleOptions();
        return new NormalizedOptions(
            options.GeneratedAt ?? DateTimeOffset.Now,
            Math.Max(1, options.MaxEntries),
            Math.Max(MinTotalChars, options.MaxTotalChars),
            Math.Max(0, options.MaxPerEntryDetail),
            Math.Max(16, options.MaxTitleLength),
            Math.Max(0, options.MaxRecentProblems),
            options.RedactHighEntropy,
            Math.Max(64 * 1024, options.MaxArchiveBytes));
    }

    static PreparedBundle Prepare(SupportBundleInput? input, NormalizedOptions opts)
    {
        input ??= new SupportBundleInput();
        var all = CollectEntries(input.Entries);
        var counts = new int[6];
        bool highEntropy = opts.RedactHighEntropy;
        string appVersion = SafeField(input.AppVersion, highEntropy, counts);
        string platform = SafeField(input.Platform, highEntropy, counts);
        string hostName = SafeField(input.HostName, highEntropy, counts);
        string osDescription = SafeField(input.OsDescription, highEntropy, counts);
        string osArchitecture = SafeField(input.OsArchitecture, highEntropy, counts);
        string processArchitecture = SafeField(input.ProcessArchitecture, highEntropy, counts);
        string language = SafeField(input.Language, highEntropy, counts);
        string workspace = SafeField(input.Workspace, highEntropy, counts);
        var summary = NormalizeSummary(input.Summary, highEntropy, counts);
        var entries = SelectEntries(all, opts, highEntropy, counts, out bool entriesTruncated);
        return new PreparedBundle(
            appVersion, platform, hostName, osDescription, osArchitecture, processArchitecture,
            language, workspace, summary, entries, entriesTruncated, all, ToStats(counts));
    }

    /// <summary>生成“已脱敏 N 处”及分类明细，用于 Markdown 元数据与界面预览。</summary>
    public static string DescribeRedaction(SupportBundleRedactionStats stats)
    {
        stats ??= SupportBundleRedactionStats.Empty;
        return "已脱敏 " + stats.Total.ToString(CultureInfo.InvariantCulture) + " 处（令牌前缀 "
            + stats.TokenPrefix.ToString(CultureInfo.InvariantCulture) + " / Bearer "
            + stats.Bearer.ToString(CultureInfo.InvariantCulture) + " / 敏感字段 "
            + stats.SensitiveKey.ToString(CultureInfo.InvariantCulture) + " / 高熵 "
            + stats.HighEntropy.ToString(CultureInfo.InvariantCulture) + " / 主目录 "
            + stats.HomePath.ToString(CultureInfo.InvariantCulture) + " / 私钥 "
            + stats.Pem.ToString(CultureInfo.InvariantCulture) + "）";
    }

    static List<DiagnosticEntry> CollectEntries(IReadOnlyList<DiagnosticEntry>? entries)
    {
        var list = new List<DiagnosticEntry>();
        if (entries is null) return list;
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            if (e is not null) list.Add(e);
        }
        return list;
    }

    static List<BoundedEntry> SelectEntries(List<DiagnosticEntry> all, NormalizedOptions opts, bool highEntropy, int[] counts, out bool truncated)
    {
        int take = Math.Min(all.Count, opts.MaxEntries);
        truncated = all.Count > take;
        var result = new List<BoundedEntry>(take);
        for (int i = all.Count - 1; i >= all.Count - take; i--)
        {
            var e = all[i];
            string source = ClipSingleLine(RedactWithCounts(e.Source, highEntropy, counts), 80);
            string title = ClipSingleLine(RedactWithCounts(e.Title, highEntropy, counts), opts.MaxTitleLength);
            string detail = RedactDetail(e.Detail, highEntropy, counts);
            bool detailTruncated = false;
            if (detail.Length > opts.MaxPerEntryDetail)
            {
                detailTruncated = true;
                detail = opts.MaxPerEntryDetail <= 1
                    ? (opts.MaxPerEntryDetail == 1 ? "…" : string.Empty)
                    : detail[..(opts.MaxPerEntryDetail - 1)] + "…";
            }
            string sid = ClipSingleLine(RedactWithCounts(e.SessionId, highEntropy, counts), 120);
            string ws = ClipSingleLine(RedactWithCounts(e.Workspace, highEntropy, counts), MaxFieldLength);
            result.Add(new BoundedEntry(e, source, title, detail, sid, ws, detailTruncated));
        }
        return result;
    }

    static string RedactWithCounts(string? text, bool highEntropy, int[] counts)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return RedactForBundleCore(text, highEntropy, counts);
    }

    static string RedactDetail(string? detail, bool highEntropy, int[] counts)
    {
        string redacted = RedactWithCounts(detail, highEntropy, counts);
        return redacted.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
    }

    static List<BoundedEntry> CollectProblems(List<BoundedEntry> entries, int max)
    {
        var list = new List<BoundedEntry>();
        if (max <= 0) return list;
        foreach (var e in entries)
        {
            if (e.Entry.Level is not (LogLevel.Error or LogLevel.Warn)) continue;
            list.Add(e);
            if (list.Count >= max) break;
        }
        return list;
    }

    static List<KeyValuePair<string, string>> NormalizeSummary(IReadOnlyList<KeyValuePair<string, string>>? summary, bool highEntropy, int[] counts)
    {
        var result = new List<KeyValuePair<string, string>>();
        if (summary is null) return result;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < summary.Count; i++)
        {
            var kv = summary[i];
            string key = ClipSingleLine(RedactWithCounts(kv.Key, highEntropy, counts), MaxSummaryKeyLength);
            if (key.Length == 0) key = "item";
            if (!seen.Add(key))
            {
                int n = 2;
                string candidate;
                do { candidate = key + "#" + n.ToString(CultureInfo.InvariantCulture); n++; }
                while (!seen.Add(candidate));
                key = candidate;
            }
            string value = IsSensitiveSummaryKey(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value)
                ? "***"
                : ClipSingleLine(RedactWithCounts(kv.Value, highEntropy, counts), MaxSummaryValueLength);
            result.Add(new KeyValuePair<string, string>(key, value));
        }
        return result;
    }

    static bool IsSensitiveSummaryKey(string? key)
    {
        string k = (key ?? string.Empty).Trim().ToLowerInvariant();
        if (k.Length == 0) return false;
        return k is "token" or "access_token" or "refresh_token" or "id_token" or "auth_token" or "session_token"
            or "api_key" or "apikey" or "api-key" or "secret" or "client_secret" or "private_key"
            or "password" or "passwd" or "pwd" or "authorization" or "cookie"
            || k.EndsWith("_api_key", StringComparison.Ordinal)
            || k.EndsWith("-api-key", StringComparison.Ordinal)
            || k.EndsWith("_token", StringComparison.Ordinal)
            || k.EndsWith("-token", StringComparison.Ordinal)
            || k.EndsWith("_secret", StringComparison.Ordinal)
            || k.EndsWith("_password", StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- text helpers

    static string SafeField(string? value, bool highEntropy = true, int[]? counts = null)
    {
        string redacted = counts is null ? RedactForBundle(value) : RedactWithCounts(value, highEntropy, counts);
        return ClipSingleLine(redacted, MaxFieldLength);
    }

    static string ClipSingleLine(string? text, int max)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (max <= 0) return string.Empty;
        var sb = new StringBuilder(Math.Min(text.Length, max + 8));
        bool lastSpace = false;
        foreach (char ch in text)
        {
            char c = ch is '\r' or '\n' or '\t' ? ' ' : ch;
            if (c == ' ')
            {
                if (lastSpace) continue;
                lastSpace = true;
                sb.Append(' ');
            }
            else
            {
                lastSpace = false;
                sb.Append(c);
            }
        }
        string clean = sb.ToString().Trim();
        if (clean.Length <= max) return clean;
        if (max <= 1) return max == 1 ? "…" : string.Empty;
        return clean[..(max - 1)] + "…";
    }

    static string FormatLevel(LogLevel level) => DiagnosticLog.FormatLevel(level);

    static string FormatFullTime(DateTimeOffset timestamp) =>
        DiagnosticLog.FormatFullTime(timestamp);

    static string EscapeInline(string? s)
    {
        string clean = string.IsNullOrEmpty(s) ? string.Empty : s;
        if (clean.Length == 0) return "—";
        var sb = new StringBuilder(clean.Length + 8);
        foreach (char c in clean)
        {
            switch (c)
            {
                case '\\': case '`': case '*': case '_': case '[': case ']':
                case '<': case '>': case '#': case '|': case '~':
                    sb.Append('\\').Append(c);
                    break;
                default:
                    sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }

    static string EscapeLabel(string s)
    {
        if (s.Length == 0) return "—";
        var sb = new StringBuilder(s.Length + 8);
        foreach (char c in s)
        {
            switch (c)
            {
                case '\\': case '*': case '_': case '[': case ']':
                case '<': case '>': case '#': case '|': case '~': case '`':
                    sb.Append('\\').Append(c);
                    break;
                default:
                    sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }

    static string CodeSpan(string? s) => InlineCode(s ?? string.Empty, "—");

    static string InlineCode(string? s, string empty = "")
    {
        string clean = string.IsNullOrEmpty(s) ? string.Empty : s;
        if (clean.Length == 0) return empty;
        int maxRun = 0, run = 0;
        for (int i = 0; i < clean.Length; i++)
        {
            if (clean[i] == '`') { run++; if (run > maxRun) maxRun = run; }
            else run = 0;
        }
        string fence = new string('`', maxRun + 1);
        bool pad = clean[0] == '`' || clean[^1] == '`' || clean[0] == ' ' || clean[^1] == ' ';
        return pad ? fence + " " + clean + " " + fence : fence + clean + fence;
    }
}
