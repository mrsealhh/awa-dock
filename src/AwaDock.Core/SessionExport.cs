using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AwaDock.Core;

/// <summary>会话导出输入：会话元数据 + 条目流（只依赖 Core 模型，便于纯函数测试与多端复用）。</summary>
public sealed record SessionExportData(
    string Id,
    string Title,
    string Backend,
    string Model,
    string Workspace,
    string Branch,
    string CreatedLabel,
    string Status,
    SessionUsage Usage,
    IReadOnlyList<ChatItem> Items,
    string ExportedAt = "");

/// <summary>会话导出纯函数：Markdown（人读）与 JSON（结构化，version=1）。</summary>
public static class SessionExport
{
    public const int FormatVersion = 1;

    // ---------------------------------------------------------------- markdown

    public static string ExportMarkdown(SessionExportData session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var sb = new StringBuilder(4096);
        string title = CleanLine(session.Title);
        if (title.Length == 0) title = "未命名会话";
        string titleText = EscapeInline(title);

        sb.Append("# ").Append(titleText).Append("\n\n");
        if (!string.IsNullOrWhiteSpace(session.ExportedAt))
            sb.Append("> 导出自 AwaDock · ").Append(EscapeInline(session.ExportedAt)).Append("\n\n");

        sb.Append("## 会话信息\n\n");
        sb.Append("- **Title**: ").Append(titleText).Append('\n');
        sb.Append("- **Backend**: ").Append(CodeSpan(session.Backend)).Append('\n');
        sb.Append("- **Model**: ").Append(CodeSpan(session.Model)).Append('\n');
        sb.Append("- **Workspace**: ").Append(CodeSpan(session.Workspace)).Append('\n');
        if (!string.IsNullOrWhiteSpace(session.Branch))
            sb.Append("- **Branch**: ").Append(CodeSpan(session.Branch)).Append('\n');
        if (!string.IsNullOrWhiteSpace(session.CreatedLabel))
            sb.Append("- **Created**: ").Append(CodeSpan(session.CreatedLabel)).Append('\n');
        if (!string.IsNullOrWhiteSpace(session.Status))
            sb.Append("- **Status**: ").Append(EscapeInline(session.Status)).Append('\n');
        if (!string.IsNullOrWhiteSpace(session.Id))
            sb.Append("- **Session ID**: ").Append(CodeSpan(session.Id)).Append('\n');
        sb.Append("- **Usage**: ").Append(UsageText(session.Usage)).Append("\n\n");

        var items = session.Items ?? Array.Empty<ChatItem>();
        if (items.Count == 0)
        {
            sb.Append("> 此会话暂无消息。\n");
            return sb.ToString();
        }

        foreach (var item in items)
        {
            if (item is null) continue;
            sb.Append("\n---\n\n");
            AppendItemMarkdown(sb, item);
        }
        return sb.ToString();
    }

    static void AppendItemMarkdown(StringBuilder sb, ChatItem item)
    {
        switch (item.Kind)
        {
            case ItemKind.User:
                sb.Append("### User\n\n");
                AppendBody(sb, item.Text, "（空消息）");
                break;

            case ItemKind.Assistant:
                sb.Append("### Assistant\n\n");
                AppendBody(sb, item.Text, "（空消息）");
                break;

            case ItemKind.Thinking:
                sb.Append("### Thinking\n\n");
                AppendQuote(sb, item.Text);
                break;

            case ItemKind.Notice:
                sb.Append("### Notice\n\n");
                AppendQuote(sb, item.Text);
                break;

            case ItemKind.Error:
                sb.Append("### Error\n\n");
                AppendQuote(sb, item.Text);
                break;

            case ItemKind.Tool:
            case ItemKind.Subagent:
            {
                string label = item.Kind == ItemKind.Subagent ? "Subagent" : "Tool";
                sb.Append("### ").Append(label);
                if (!string.IsNullOrWhiteSpace(item.Tool))
                    sb.Append(" · ").Append(CodeSpan(item.Tool));
                if (!string.IsNullOrWhiteSpace(item.ToolTitle))
                    sb.Append(" — ").Append(EscapeInline(item.ToolTitle));
                if (item.Added > 0 || item.Removed > 0)
                    sb.Append(" (+").Append(item.Added.ToString(CultureInfo.InvariantCulture))
                      .Append(" / -").Append(item.Removed.ToString(CultureInfo.InvariantCulture)).Append(')');
                sb.Append("\n\n");

                var meta = new List<string>();
                meta.Add("Status: " + StatusName(item.Status));
                if (item.DurationMs > 0)
                    meta.Add("Duration: " + item.DurationMs.ToString("0", CultureInfo.InvariantCulture) + " ms");
                if (item.Added > 0 || item.Removed > 0)
                    meta.Add("Changes: +" + item.Added.ToString(CultureInfo.InvariantCulture) + " / -" + item.Removed.ToString(CultureInfo.InvariantCulture));
                if (item.TokensIn > 0 || item.TokensOut > 0)
                    meta.Add("Tokens: " + item.TokensIn.ToString(CultureInfo.InvariantCulture) + " in / " + item.TokensOut.ToString(CultureInfo.InvariantCulture) + " out");
                if (!string.IsNullOrWhiteSpace(item.Meta))
                    meta.Add("Meta: " + EscapeInline(item.Meta));
                sb.Append("> ").Append(string.Join(" · ", meta)).Append("\n\n");

                if (!string.IsNullOrEmpty(item.Text))
                {
                    AppendBody(sb, item.Text, "（空）");
                }
                if (!string.IsNullOrEmpty(item.Input))
                {
                    sb.Append("**Input**\n\n");
                    AppendFence(sb, item.Input, "text");
                    sb.Append('\n');
                }
                if (!string.IsNullOrEmpty(item.Output))
                {
                    sb.Append("**Output**\n\n");
                    AppendFence(sb, item.Output, "text");
                    sb.Append('\n');
                }
                if (!string.IsNullOrEmpty(item.Diff))
                {
                    sb.Append("**Diff**\n\n");
                    AppendFence(sb, item.Diff, "diff");
                    sb.Append('\n');
                }
                break;
            }

            default:
                sb.Append("### ").Append(EscapeInline(item.Kind.ToString())).Append("\n\n");
                AppendBody(sb, item.Text, "（空）");
                break;
        }
    }

    static void AppendBody(StringBuilder sb, string? text, string emptyPlaceholder)
    {
        string body = NormalizeNewlines(text ?? string.Empty);
        if (body.Length == 0)
        {
            sb.Append(emptyPlaceholder).Append("\n");
            return;
        }
        sb.Append(body);
        if (!body.EndsWith('\n')) sb.Append('\n');
    }

    static void AppendQuote(StringBuilder sb, string? text)
    {
        string body = NormalizeNewlines(text ?? string.Empty);
        if (body.Length == 0)
        {
            sb.Append("> （空）\n");
            return;
        }
        foreach (string line in body.Split('\n'))
        {
            if (line.Length == 0) sb.Append(">\n");
            else sb.Append("> ").Append(line).Append('\n');
        }
    }

    /// <summary>根据内容里最长的反引号串动态选择围栏长度，避免内容提前闭合代码块。</summary>
    static void AppendFence(StringBuilder sb, string content, string info)
    {
        string body = NormalizeNewlines(content);
        int maxRun = 0, run = 0;
        for (int i = 0; i < body.Length; i++)
        {
            if (body[i] == '`') { run++; if (run > maxRun) maxRun = run; }
            else run = 0;
        }
        int fenceLen = Math.Max(3, maxRun + 1);
        string fence = new string('`', fenceLen);
        sb.Append(fence).Append(info).Append('\n');
        sb.Append(body);
        if (body.Length > 0 && !body.EndsWith('\n')) sb.Append('\n');
        sb.Append(fence).Append('\n');
    }

    static string UsageText(SessionUsage u) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{u.TotalTokens:N0} tokens (input {u.InputTokens:N0} / output {u.OutputTokens:N0} / cache read {u.CacheRead:N0} / cache write {u.CacheWrite:N0} / reasoning {u.ReasoningTokens:N0}) · {u.Requests} requests · ${u.CostUsd:0.0000}");

    static string NormalizeNewlines(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');

    static string CleanLine(string? s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        var sb = new StringBuilder(s.Length);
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
        return sb.ToString().Trim();
    }

    /// <summary>行内元数据转义：折叠换行并转义 Markdown 行内语法字符。</summary>
    static string EscapeInline(string? s)
    {
        string clean = CleanLine(s);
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

    /// <summary>生成安全的行内代码片段（自动选择反引号分隔符，保留 Windows 路径反斜杠）。</summary>
    static string CodeSpan(string? s)
    {
        string clean = CleanLine(s);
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

    // ---------------------------------------------------------------- json

    public static string ExportJson(SessionExportData session)
    {
        ArgumentNullException.ThrowIfNull(session);
        using var stream = new MemoryStream(4096);
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            w.WriteStartObject();
            w.WriteNumber("version", FormatVersion);
            w.WriteString("exportedAt", session.ExportedAt ?? string.Empty);

            w.WritePropertyName("session");
            w.WriteStartObject();
            w.WriteString("id", session.Id ?? string.Empty);
            w.WriteString("title", session.Title ?? string.Empty);
            w.WriteString("backend", session.Backend ?? string.Empty);
            w.WriteString("model", session.Model ?? string.Empty);
            w.WriteString("workspace", session.Workspace ?? string.Empty);
            w.WriteString("branch", session.Branch ?? string.Empty);
            w.WriteString("createdLabel", session.CreatedLabel ?? string.Empty);
            w.WriteString("status", session.Status ?? string.Empty);
            var u = session.Usage;
            w.WritePropertyName("usage");
            w.WriteStartObject();
            w.WriteNumber("inputTokens", u.InputTokens);
            w.WriteNumber("outputTokens", u.OutputTokens);
            w.WriteNumber("cacheRead", u.CacheRead);
            w.WriteNumber("cacheWrite", u.CacheWrite);
            w.WriteNumber("reasoningTokens", u.ReasoningTokens);
            w.WriteNumber("costUsd", u.CostUsd);
            w.WriteNumber("durationMs", u.DurationMs);
            w.WriteNumber("requests", u.Requests);
            w.WriteNumber("totalTokens", u.TotalTokens);
            w.WriteEndObject();
            w.WriteEndObject();

            w.WritePropertyName("items");
            w.WriteStartArray();
            if (session.Items is not null)
            {
                foreach (var item in session.Items)
                {
                    if (item is null) continue;
                    w.WriteStartObject();
                    w.WriteString("id", item.Id ?? string.Empty);
                    w.WriteString("kind", item.Kind.ToString().ToLowerInvariant());
                    w.WriteString("text", item.Text ?? string.Empty);
                    w.WriteString("tool", item.Tool ?? string.Empty);
                    w.WriteString("toolTitle", item.ToolTitle ?? string.Empty);
                    w.WriteString("input", item.Input ?? string.Empty);
                    w.WriteString("output", item.Output ?? string.Empty);
                    w.WriteString("diff", item.Diff ?? string.Empty);
                    w.WriteString("status", StatusName(item.Status));
                    w.WriteNumber("added", item.Added);
                    w.WriteNumber("removed", item.Removed);
                    w.WriteNumber("durationMs", item.DurationMs);
                    w.WriteString("callId", item.CallId ?? string.Empty);
                    w.WriteString("meta", item.Meta ?? string.Empty);
                    w.WriteString("language", item.Language ?? string.Empty);
                    w.WriteNumber("tokensIn", item.TokensIn);
                    w.WriteNumber("tokensOut", item.TokensOut);
                    w.WriteEndObject();
                }
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    static string StatusName(ToolState status) => status switch
    {
        ToolState.Running => "running",
        ToolState.Failed => "failed",
        _ => "done",
    };
}
