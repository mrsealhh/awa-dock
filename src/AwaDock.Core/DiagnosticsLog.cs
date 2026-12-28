using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AwaDock.Core;

/// <summary>诊断日志级别。</summary>
public enum LogLevel
{
    Info,
    Success,
    Warn,
    Error,
}

/// <summary>一条诊断日志：时间、级别、来源、标题/详情与可选的会话/工作区上下文。</summary>
public sealed record DiagnosticEntry(
    long Id,
    DateTimeOffset Timestamp,
    LogLevel Level,
    string Source,
    string Title,
    string Detail = "",
    string SessionId = "",
    string Workspace = "")
{
    public DateTimeOffset TimestampUtc => Timestamp.ToUniversalTime();
    public string Message => Title;
    public string Category => Source;
}

/// <summary>按级别汇总的日志数量。</summary>
public sealed record DiagnosticCounts(int Total, int Info, int Success, int Warn, int Error);

/// <summary>RedactSecrets 各类脱敏次数：Bearer 令牌 / 供应商前缀令牌 / 敏感键值字段。</summary>
public sealed record SecretRedactionCounts(int Bearer, int TokenPrefix, int SensitiveKey);

/// <summary>导出诊断日志时的环境元数据。</summary>
public sealed record DiagnosticExportMeta(
    string AppVersion = "",
    string Platform = "",
    string HostName = "",
    string OsDescription = "",
    string Workspace = "",
    string ExportedAt = "");

/// <summary>
/// 诊断日志的纯函数核心：有界环形缓冲追加、过滤、计数、Markdown / JSON 导出。
/// 不依赖 UI 或平台，NativeAOT / WASM 均可用。
/// </summary>
public static class DiagnosticLog
{
    public const int DefaultCapacity = 500;
    public const int FormatVersion = 1;
    public const int MaxTitleLength = 200;
    public const int MaxDetailLength = 4000;

    // ---------------------------------------------------------------- ring buffer / entries

    /// <summary>基于最后一条日志 id 计算下一个单调递增 id。</summary>
    public static long NextId(IReadOnlyList<DiagnosticEntry>? entries, long lastIssued = 0)
    {
        long max = lastIssued;
        if (entries is not null)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (e is not null && e.Id > max) max = e.Id;
            }
        }
        return max + 1;
    }

    /// <summary>创建一个规范化后的日志条目（字符串裁剪到安全长度）。</summary>
    public static DiagnosticEntry Create(
        long id,
        LogLevel level,
        string? source,
        string? title,
        string? detail = "",
        string? sessionId = "",
        string? workspace = "",
        DateTimeOffset? timestamp = null)
    {
        string src = CleanSingleLine(source, 40);
        if (src.Length == 0) src = "app";
        string t = CleanSingleLine(RedactSecrets(title), MaxTitleLength);
        if (t.Length == 0) t = "（无标题）";
        string d = CleanDetail(RedactSecrets(detail));
        return new DiagnosticEntry(
            id,
            timestamp ?? DateTimeOffset.Now,
            level,
            src,
            t,
            d,
            (sessionId ?? string.Empty).Trim(),
            (workspace ?? string.Empty).Trim());
    }

    /// <summary>
    /// 追加一条日志并保留最新 capacity 条；超出容量时淘汰最旧的条目。
    /// 返回新列表，不修改入参。
    /// </summary>
    public static IReadOnlyList<DiagnosticEntry> Append(
        IReadOnlyList<DiagnosticEntry>? entries,
        DiagnosticEntry entry,
        int capacity = DefaultCapacity)
    {
        ArgumentNullException.ThrowIfNull(entry);
        int cap = Math.Max(1, capacity);
        int count = entries?.Count ?? 0;
        if (count == 0) return new[] { entry };
        int skip = Math.Max(0, count + 1 - cap);
        int keep = count - skip;
        var next = new List<DiagnosticEntry>(Math.Min(cap, keep + 1));
        for (int i = skip; i < count; i++)
        {
            var e = entries![i];
            if (e is not null) next.Add(e);
        }
        next.Add(entry);
        if (next.Count > cap) next.RemoveRange(0, next.Count - cap);
        return next;
    }

    /// <summary>追加一条日志并保留最新 capacity 条（Append 的别名）。</summary>
    public static IReadOnlyList<DiagnosticEntry> Add(
        IReadOnlyList<DiagnosticEntry>? entries,
        DiagnosticEntry entry,
        int capacity = DefaultCapacity) => Append(entries, entry, capacity);

    /// <summary>复制一份有界快照（旧 → 新），用于刷新 UI 状态。</summary>
    public static IReadOnlyList<DiagnosticEntry> Snapshot(
        IReadOnlyList<DiagnosticEntry>? entries,
        int capacity = DefaultCapacity)
    {
        if (entries is null || entries.Count == 0) return Array.Empty<DiagnosticEntry>();
        int cap = Math.Max(1, capacity);
        int start = Math.Max(0, entries.Count - cap);
        var next = new List<DiagnosticEntry>(entries.Count - start);
        for (int i = start; i < entries.Count; i++)
        {
            var e = entries[i];
            if (e is not null) next.Add(e);
        }
        return next;
    }

    // ---------------------------------------------------------------- secret redaction

    static readonly string[] SecretTokenPrefixes =
    [
        "sk-", "sk_live_", "sk_test_",
        "ghp_", "gho_", "ghu_", "ghs_", "ghr_", "github_pat_",
        "xoxb-", "xoxp-", "xoxa-", "xoxr-",
    ];

    static readonly HashSet<string> SensitiveKeyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "token", "access_token", "refresh_token", "id_token", "auth_token", "session_token",
        "api_key", "apikey", "api-key", "secret", "client_secret", "private_key",
        "password", "passwd", "pwd", "authorization", "cookie",
    };

    /// <summary>
    /// 对诊断文本做保守的凭据脱敏：Bearer 令牌、常见供应商密钥前缀（sk-/ghp_/github_pat_/xoxb- 等）
    /// 与 key=value / key: value 形式的口令字段。用于防止导出的诊断报告泄露密钥。
    /// </summary>
    public static string RedactSecrets(string? text) => RedactSecretsCore(text, null);

    /// <summary>统计 RedactSecrets 各类脱敏次数：Bearer 令牌、供应商前缀令牌、key=value 口令字段。</summary>
    public static SecretRedactionCounts RedactSecretsCounts(string? text)
    {
        var counts = new int[3];
        _ = RedactSecretsCore(text, counts);
        return new SecretRedactionCounts(counts[0], counts[1], counts[2]);
    }

    static string RedactSecretsCore(string? text, int[]? counts)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var sb = new StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            if (StartsWithWord(text, i, "Bearer"))
            {
                int j = i + 6;
                int wsStart = j;
                while (j < text.Length && char.IsWhiteSpace(text[j])) j++;
                int tokenStart = j;
                while (j < text.Length && IsSecretTokenChar(text[j], stopAtColonSlash: true)) j++;
                if (j - tokenStart >= 6)
                {
                    sb.Append(text, i, tokenStart - i).Append("***");
                    if (counts is not null) counts[0]++;
                    i = j;
                    continue;
                }
                j = wsStart;
            }

            string? prefix = SecretPrefixAt(text, i);
            if (prefix is not null)
            {
                int j = i + prefix.Length;
                int tokenStart = j;
                while (j < text.Length && IsSecretTokenChar(text[j], stopAtColonSlash: prefix == "sk-" ? false : true)) j++;
                if (j - tokenStart >= 8)
                {
                    sb.Append(prefix).Append("***");
                    if (counts is not null) counts[1]++;
                    i = j;
                    continue;
                }
            }

            if (IsWordStart(text, i))
            {
                int k = i;
                while (k < text.Length && (char.IsLetter(text[k]) || char.IsDigit(text[k]) || text[k] == '_' || text[k] == '-')) k++;
                if (k > i)
                {
                    string key = text[i..k];
                    if (IsSensitiveKeyName(key))
                    {
                        int sep = k;
                        while (sep < text.Length && (text[sep] == ' ' || text[sep] == '\t')) sep++;
                        if (sep < text.Length && (text[sep] == '=' || text[sep] == ':'))
                        {
                            int valStart = sep + 1;
                            while (valStart < text.Length && (text[valStart] == ' ' || text[valStart] == '\t')) valStart++;
                            char quote = valStart < text.Length && (text[valStart] == '"' || text[valStart] == '\'') ? text[valStart] : '\0';
                            if (quote != '\0') valStart++;
                            int valEnd = valStart;
                            if (quote != '\0')
                            {
                                while (valEnd < text.Length && text[valEnd] != quote && text[valEnd] != '\n' && text[valEnd] != '\r') valEnd++;
                            }
                            else
                            {
                                while (valEnd < text.Length && !char.IsWhiteSpace(text[valEnd]) &&
                                       text[valEnd] != '&' && text[valEnd] != '"' && text[valEnd] != '\'' &&
                                       text[valEnd] != ',' && text[valEnd] != ')' && text[valEnd] != ']')
                                    valEnd++;
                                // Authorization: Bearer <token> / Basic <token>：连同方案后的令牌一起脱敏。
                                if (valEnd < text.Length && char.IsWhiteSpace(text[valEnd]) &&
                                    (IsAsciiWordAt(text, valStart, valEnd - valStart, "Bearer") ||
                                     IsAsciiWordAt(text, valStart, valEnd - valStart, "Basic")))
                                {
                                    int nextStart = valEnd;
                                    while (nextStart < text.Length && (text[nextStart] == ' ' || text[nextStart] == '\t')) nextStart++;
                                    int nextEnd = nextStart;
                                    while (nextEnd < text.Length && IsSecretTokenChar(text[nextEnd], stopAtColonSlash: true)) nextEnd++;
                                    if (nextEnd - nextStart >= 4) valEnd = nextEnd;
                                }
                            }
                            if (valEnd - valStart >= (quote != '\0' ? 1 : 4))
                            {
                                sb.Append(text, i, valStart - i).Append("***");
                                if (counts is not null) counts[2]++;
                                i = valEnd;
                                continue;
                            }
                        }
                    }
                }
            }

            sb.Append(text[i]);
            i++;
        }
        return sb.ToString();
    }

    static bool IsSensitiveKeyName(string key) =>
        SensitiveKeyNames.Contains(key) ||
        key.EndsWith("_api_key", StringComparison.OrdinalIgnoreCase) ||
        key.EndsWith("-api-key", StringComparison.OrdinalIgnoreCase) ||
        key.EndsWith("_token", StringComparison.OrdinalIgnoreCase) ||
        key.EndsWith("-token", StringComparison.OrdinalIgnoreCase) ||
        key.EndsWith("_secret", StringComparison.OrdinalIgnoreCase) ||
        key.EndsWith("_password", StringComparison.OrdinalIgnoreCase);

    static bool IsAsciiWordAt(string s, int start, int length, string word) =>
        length == word.Length &&
        start + length <= s.Length &&
        string.Compare(s, start, word, 0, length, StringComparison.OrdinalIgnoreCase) == 0;

    static bool IsWordStart(string s, int i) =>
        i == 0 || (!char.IsLetterOrDigit(s[i - 1]) && s[i - 1] != '_' && s[i - 1] != '-');

    static bool StartsWithWord(string s, int i, string word)
    {
        if (i + word.Length > s.Length) return false;
        if (string.Compare(s, i, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) != 0) return false;
        if (!IsWordStart(s, i)) return false;
        int after = i + word.Length;
        return after >= s.Length || (!char.IsLetterOrDigit(s[after]) && s[after] != '_');
    }

    static string? SecretPrefixAt(string s, int i)
    {
        if (!IsWordStart(s, i)) return null;
        foreach (string prefix in SecretTokenPrefixes)
        {
            if (i + prefix.Length <= s.Length &&
                string.Compare(s, i, prefix, 0, prefix.Length, StringComparison.OrdinalIgnoreCase) == 0)
                return prefix;
        }
        return null;
    }

    static bool IsSecretTokenChar(char c, bool stopAtColonSlash) =>
        !char.IsWhiteSpace(c) && c != '"' && c != '\'' && c != ',' && c != ')' && c != ']' &&
        (!stopAtColonSlash || (c != ':' && c != '/' && c != '?' && c != '&'));

    // ---------------------------------------------------------------- filtering / counts / formatting

    /// <summary>按级别 / 来源 / 关键词过滤；默认按最新在前排序。</summary>
    public static IReadOnlyList<DiagnosticEntry> Filter(
        IReadOnlyList<DiagnosticEntry>? entries,
        LogLevel? level = null,
        string? source = null,
        string? query = null,
        bool newestFirst = true)
    {
        if (entries is null || entries.Count == 0) return Array.Empty<DiagnosticEntry>();
        string src = (source ?? string.Empty).Trim();
        bool filterSource = src.Length > 0 && !string.Equals(src, "all", StringComparison.OrdinalIgnoreCase);
        string q = (query ?? string.Empty).Trim();
        bool filterQuery = q.Length > 0;

        var result = new List<DiagnosticEntry>();
        if (newestFirst)
        {
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                var e = entries[i];
                if (Matches(e, level, filterSource, src, filterQuery, q)) result.Add(e);
            }
        }
        else
        {
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (Matches(e, level, filterSource, src, filterQuery, q)) result.Add(e);
            }
        }
        return result.Count == 0 ? Array.Empty<DiagnosticEntry>() : result;
    }

    static bool Matches(DiagnosticEntry? e, LogLevel? level, bool filterSource, string source, bool filterQuery, string query)
    {
        if (e is null) return false;
        if (level is { } lv && e.Level != lv) return false;
        if (filterSource && !string.Equals(e.Source, source, StringComparison.OrdinalIgnoreCase)) return false;
        if (!filterQuery) return true;
        if (ContainsIgnoreCase(e.Title, query)) return true;
        if (ContainsIgnoreCase(e.Detail, query)) return true;
        if (ContainsIgnoreCase(e.Source, query)) return true;
        if (ContainsIgnoreCase(e.SessionId, query)) return true;
        if (ContainsIgnoreCase(e.Workspace, query)) return true;
        if (ContainsIgnoreCase(FormatLevel(e.Level), query)) return true;
        if (ContainsIgnoreCase(LevelKey(e.Level), query)) return true;
        return false;
    }

    static bool ContainsIgnoreCase(string? text, string query) =>
        !string.IsNullOrEmpty(text) && text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>按级别统计（跳过 null 条目）。</summary>
    public static DiagnosticCounts CountByLevel(IReadOnlyList<DiagnosticEntry>? entries)
    {
        int info = 0, success = 0, warn = 0, error = 0;
        if (entries is not null)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (e is null) continue;
                switch (e.Level)
                {
                    case LogLevel.Success: success++; break;
                    case LogLevel.Warn: warn++; break;
                    case LogLevel.Error: error++; break;
                    default: info++; break;
                }
            }
        }
        return new DiagnosticCounts(info + success + warn + error, info, success, warn, error);
    }

    public static string LevelKey(LogLevel level) => level switch
    {
        LogLevel.Success => "success",
        LogLevel.Warn => "warn",
        LogLevel.Error => "error",
        _ => "info",
    };

    public static string FormatLevel(LogLevel level) => level switch
    {
        LogLevel.Success => "成功",
        LogLevel.Warn => "警告",
        LogLevel.Error => "错误",
        _ => "信息",
    };

    public static bool TryParseLevel(string? key, out LogLevel level)
    {
        switch ((key ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "info": level = LogLevel.Info; return true;
            case "success": case "ok": level = LogLevel.Success; return true;
            case "warn": case "warning": level = LogLevel.Warn; return true;
            case "error": case "err": level = LogLevel.Error; return true;
            default: level = LogLevel.Info; return false;
        }
    }

    /// <summary>UI 使用的短时间（本地时区 HH:mm:ss）。</summary>
    public static string FormatTime(DateTimeOffset timestamp) =>
        timestamp.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>导出使用的完整时间（本地时区）。</summary>
    public static string FormatFullTime(DateTimeOffset timestamp) =>
        timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>折叠换行/空白并截断为单行文本，超长时以省略号结尾（总长度不超过 max）。</summary>
    public static string Clip(string? text, int max = 120)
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
        if (max == 1) return "…";
        return clean[..(max - 1)] + "…";
    }

    // ---------------------------------------------------------------- export: markdown

    /// <summary>导出为按级别分组的人读 Markdown。</summary>
    public static string ExportMarkdown(IReadOnlyList<DiagnosticEntry>? entries, DiagnosticExportMeta? meta = null)
    {
        var safe = Snapshot(entries, DefaultCapacity);
        meta ??= new DiagnosticExportMeta();
        var counts = CountByLevel(safe);
        var sb = new StringBuilder(4096);

        sb.Append("# AwaDock 诊断日志\n\n");
        sb.Append("## 元数据\n\n");
        AppendMetaLine(sb, "应用版本", CodeSpan(meta.AppVersion));
        AppendMetaLine(sb, "平台", EscapeInline(meta.Platform));
        AppendMetaLine(sb, "宿主", EscapeInline(string.IsNullOrWhiteSpace(meta.HostName) ? meta.Platform : meta.HostName));
        AppendMetaLine(sb, "系统", EscapeInline(meta.OsDescription));
        AppendMetaLine(sb, "工作区", CodeSpan(meta.Workspace));
        AppendMetaLine(sb, "导出时间", EscapeInline(meta.ExportedAt));
        AppendMetaLine(sb, "日志总数", counts.Total.ToString(CultureInfo.InvariantCulture)
            + string.Create(CultureInfo.InvariantCulture, $"（信息 {counts.Info} / 成功 {counts.Success} / 警告 {counts.Warn} / 错误 {counts.Error}）"));

        if (safe.Count == 0)
        {
            sb.Append("\n> 暂无诊断日志。\n");
            return sb.ToString();
        }

        LogLevel[] order = [LogLevel.Error, LogLevel.Warn, LogLevel.Success, LogLevel.Info];
        foreach (var lv in order)
        {
            var group = new List<DiagnosticEntry>();
            for (int i = safe.Count - 1; i >= 0; i--)
            {
                if (safe[i].Level == lv) group.Add(safe[i]);
            }
            if (group.Count == 0) continue;
            sb.Append("\n## ").Append(FormatLevel(lv)).Append("（")
              .Append(group.Count.ToString(CultureInfo.InvariantCulture)).Append("）\n");
            foreach (var e in group)
            {
                sb.Append("\n### #").Append(e.Id.ToString(CultureInfo.InvariantCulture))
                  .Append(" · [").Append(FormatLevel(e.Level)).Append("] ")
                  .Append(EscapeInline(e.Title)).Append("\n\n");
                sb.Append("- 时间: ").Append(FormatFullTime(e.Timestamp)).Append('\n');
                sb.Append("- 来源: ").Append(CodeSpan(e.Source)).Append('\n');
                if (!string.IsNullOrWhiteSpace(e.SessionId))
                    sb.Append("- 会话: ").Append(CodeSpan(e.SessionId)).Append('\n');
                if (!string.IsNullOrWhiteSpace(e.Workspace))
                    sb.Append("- 工作区: ").Append(CodeSpan(e.Workspace)).Append('\n');
                if (!string.IsNullOrEmpty(e.Detail))
                {
                    sb.Append("- 详情:\n\n");
                    AppendQuote(sb, e.Detail);
                }
                sb.Append('\n');
            }
        }
        return sb.ToString();
    }

    static void AppendMetaLine(StringBuilder sb, string label, string value)
    {
        sb.Append("- **").Append(label).Append("**: ").Append(value.Length == 0 ? "—" : value).Append('\n');
    }

    static void AppendQuote(StringBuilder sb, string detail)
    {
        string body = NormalizeNewlines(detail);
        foreach (string line in body.Split('\n'))
        {
            if (line.Length == 0) sb.Append(">\n");
            else sb.Append("> ").Append(line).Append('\n');
        }
    }

    // ---------------------------------------------------------------- export: json

    /// <summary>导出为结构化 JSON（version 1）；使用 Utf8JsonWriter，AOT 安全。</summary>
    public static string ExportJson(IReadOnlyList<DiagnosticEntry>? entries, DiagnosticExportMeta? meta = null)
    {
        var safe = Snapshot(entries, DefaultCapacity);
        meta ??= new DiagnosticExportMeta();
        var counts = CountByLevel(safe);
        using var stream = new MemoryStream(4096);
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            w.WriteStartObject();
            w.WriteNumber("version", FormatVersion);
            w.WriteString("exportedAt", meta.ExportedAt ?? string.Empty);
            w.WriteString("appVersion", meta.AppVersion ?? string.Empty);
            w.WriteString("platform", meta.Platform ?? string.Empty);
            w.WriteString("hostName", meta.HostName ?? string.Empty);
            w.WriteString("osDescription", meta.OsDescription ?? string.Empty);
            w.WriteString("workspace", meta.Workspace ?? string.Empty);

            w.WritePropertyName("counts");
            w.WriteStartObject();
            w.WriteNumber("total", counts.Total);
            w.WriteNumber("info", counts.Info);
            w.WriteNumber("success", counts.Success);
            w.WriteNumber("warn", counts.Warn);
            w.WriteNumber("error", counts.Error);
            w.WriteEndObject();

            w.WritePropertyName("entries");
            w.WriteStartArray();
            for (int i = safe.Count - 1; i >= 0; i--)
            {
                var e = safe[i];
                if (e is null) continue;
                w.WriteStartObject();
                w.WriteNumber("id", e.Id);
                w.WriteString("timestamp", e.Timestamp.ToString("O", CultureInfo.InvariantCulture));
                w.WriteString("level", LevelKey(e.Level));
                w.WriteString("levelLabel", FormatLevel(e.Level));
                w.WriteString("source", e.Source ?? string.Empty);
                w.WriteString("title", e.Title ?? string.Empty);
                w.WriteString("detail", e.Detail ?? string.Empty);
                w.WriteString("sessionId", e.SessionId ?? string.Empty);
                w.WriteString("workspace", e.Workspace ?? string.Empty);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    // ---------------------------------------------------------------- text helpers

    static string NormalizeNewlines(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');

    static string CleanSingleLine(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        var sb = new StringBuilder(Math.Min(s.Length, max + 8));
        bool lastSpace = false;
        foreach (char ch in s)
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

    static string CleanDetail(string? detail)
    {
        string d = NormalizeNewlines(detail ?? string.Empty).Trim();
        if (d.Length <= MaxDetailLength) return d;
        return d[..(MaxDetailLength - 1)] + "…";
    }

    static string EscapeInline(string? s)
    {
        string clean = CleanSingleLine(s, 240);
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

    static string CodeSpan(string? s)
    {
        string clean = CleanSingleLine(s, 240);
        if (clean.Length == 0) return "—";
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
