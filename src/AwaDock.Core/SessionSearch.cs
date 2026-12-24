using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace AwaDock.Core;

public enum SessionSearchKind
{
    Title,
    Message,
    Tool,
    Command,
}

/// <summary>可搜索的会话文档：会话标题、条目流与可用命令（由 UI 层从 ChatSession 映射而来）。</summary>
public sealed record SessionSearchDoc(
    string SessionId,
    string Title,
    string Workspace,
    string Branch,
    IReadOnlyList<ChatItem> Items,
    IReadOnlyList<AcpAvailableCommand>? Commands = null,
    bool Archived = false);

/// <summary>一条全局搜索结果：定位到会话 / 条目，并附带命中上下文片段。</summary>
public sealed record SessionSearchHit(
    string SessionId,
    string SessionTitle,
    string ItemId,
    SessionSearchKind Kind,
    string Snippet,
    int Score,
    bool Archived)
{
    public string Key => SessionId + "|" + (int)Kind + "|" + (ItemId ?? string.Empty) + "|" + Snippet;
}

/// <summary>全局搜索纯函数：大小写不敏感，标题命中优先排序，返回会话 id / 条目 id / 片段。</summary>
public static class SessionSearch
{
    public static IReadOnlyList<SessionSearchHit> Search(IEnumerable<SessionSearchDoc> docs, string? query, int maxResults = 60)
    {
        string q = (query ?? string.Empty).Trim();
        if (q.Length == 0 || maxResults <= 0 || docs is null) return Array.Empty<SessionSearchHit>();

        var ranked = new List<(SessionSearchHit Hit, int Order)>();
        int order = 0;
        foreach (var doc in docs)
        {
            if (doc is null) continue;
            string title = doc.Title ?? string.Empty;

            // 标题命中：永远排在最前。
            if (TryMatch(title, q, out int titleIndex))
            {
                int score = 900;
                if (titleIndex == 0) score = 1000;
                if (string.Equals(title.Trim(), q, StringComparison.OrdinalIgnoreCase)) score = 1100;
                ranked.Add((new SessionSearchHit(
                    doc.SessionId, title, string.Empty, SessionSearchKind.Title,
                    MakeSnippet(title, titleIndex, q.Length), score, doc.Archived), order++));
            }

            if (doc.Items is not null)
            {
                foreach (var item in doc.Items)
                {
                    if (item is null) continue;
                    if (item.Kind is ItemKind.User or ItemKind.Assistant or ItemKind.Thinking or ItemKind.Notice or ItemKind.Error)
                    {
                        if (TryMatch(item.Text, q, out int idx))
                        {
                            ranked.Add((new SessionSearchHit(
                                doc.SessionId, title, item.Id, SessionSearchKind.Message,
                                MakeSnippet(item.Text, idx, q.Length), 400, doc.Archived), order++));
                        }
                        continue;
                    }

                    // Tool / Subagent：先匹配标题，再匹配输出、输入、Diff、工具名。
                    if (TryMatch(item.ToolTitle, q, out int ti))
                    {
                        ranked.Add((new SessionSearchHit(
                            doc.SessionId, title, item.Id, SessionSearchKind.Tool,
                            MakeSnippet(item.ToolTitle, ti, q.Length), 330, doc.Archived), order++));
                    }
                    else if (TryMatch(item.Output, q, out int oi))
                    {
                        ranked.Add((new SessionSearchHit(
                            doc.SessionId, title, item.Id, SessionSearchKind.Tool,
                            MakeSnippet(item.Output, oi, q.Length), 270, doc.Archived), order++));
                    }
                    else if (TryMatch(item.Input, q, out int ii))
                    {
                        ranked.Add((new SessionSearchHit(
                            doc.SessionId, title, item.Id, SessionSearchKind.Tool,
                            MakeSnippet(item.Input, ii, q.Length), 250, doc.Archived), order++));
                    }
                    else if (TryMatch(item.Diff, q, out int di))
                    {
                        ranked.Add((new SessionSearchHit(
                            doc.SessionId, title, item.Id, SessionSearchKind.Tool,
                            MakeSnippet(item.Diff, di, q.Length), 230, doc.Archived), order++));
                    }
                    else if (TryMatch(item.Tool, q, out int toi))
                    {
                        string label = string.IsNullOrWhiteSpace(item.ToolTitle)
                            ? item.Tool
                            : item.Tool + " · " + item.ToolTitle;
                        ranked.Add((new SessionSearchHit(
                            doc.SessionId, title, item.Id, SessionSearchKind.Tool,
                            MakeSnippet(label, Math.Min(toi, label.Length - 1), q.Length), 210, doc.Archived), order++));
                    }
                }
            }

            if (doc.Commands is not null)
            {
                foreach (var cmd in doc.Commands)
                {
                    if (cmd is null) continue;
                    string name = cmd.Name ?? string.Empty;
                    string desc = cmd.Description ?? string.Empty;
                    if (TryMatch(name, q, out _) || TryMatch(desc, q, out _))
                    {
                        string text = "/" + name + (desc.Length > 0 ? " — " + desc : string.Empty);
                        ranked.Add((new SessionSearchHit(
                            doc.SessionId, title, string.Empty, SessionSearchKind.Command,
                            ClipSnippet(text), 300, doc.Archived), order++));
                    }
                }
            }
        }

        return ranked
            .OrderByDescending(x => x.Hit.Score)
            .ThenBy(x => x.Order)
            .Take(maxResults)
            .Select(x => x.Hit)
            .ToList();
    }

    static bool TryMatch(string? text, string q, out int index)
    {
        if (string.IsNullOrEmpty(text))
        {
            index = -1;
            return false;
        }
        index = text.IndexOf(q, StringComparison.OrdinalIgnoreCase);
        return index >= 0;
    }

    static string MakeSnippet(string? text, int index, int length)
    {
        if (string.IsNullOrEmpty(text) || index < 0 || index >= text.Length) return string.Empty;
        const int context = 36;
        int start = Math.Max(0, index - context);
        int end = Math.Min(text.Length, index + length + context);
        string slice = text[start..end];
        var sb = new StringBuilder(slice.Length + 4);
        bool lastSpace = false;
        foreach (char ch in slice)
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
        string cleaned = sb.ToString().Trim();
        if (start > 0) cleaned = "…" + cleaned;
        if (end < text.Length) cleaned += "…";
        return cleaned;
    }

    static string ClipSnippet(string text)
    {
        string clean = text.Replace("\r", " ").Replace("\n", " ").Trim();
        while (clean.Contains("  ", StringComparison.Ordinal)) clean = clean.Replace("  ", " ", StringComparison.Ordinal);
        return clean.Length <= 140 ? clean : clean[..139] + "…";
    }
}
