using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace AwaDock.Core;

public sealed record MdSpan(string Text, bool Bold = false, bool Code = false, bool Italic = false, string Link = "");

public enum MdBlockKind
{
    Paragraph,
    Heading,
    Bullet,
    Ordered,
    Code,
    Quote,
    Table,
    Divider,
}

public sealed record MdBlock(
    MdBlockKind Kind,
    string Text = "",
    int Level = 0,
    string Language = "",
    string Marker = "",
    IReadOnlyList<MdSpan>? Inline = null,
    IReadOnlyList<IReadOnlyList<IReadOnlyList<MdSpan>>>? Rows = null,
    IReadOnlyList<IReadOnlyList<MdSpan>>? Headers = null);

/// <summary>
/// 轻量 Markdown 子集解析（标题 / 段落 / 粗体 / 斜体 / 行内代码 / 有序无序列表 / 代码块 / 引用 / 表格 / 分隔线）。
/// 纯 C#，AOT 安全，用于对话消息的流式渲染。
/// </summary>
public static class MarkdownLite
{
    public static IReadOnlyList<MdBlock> Parse(string? markdown)
    {
        var blocks = new List<MdBlock>();
        if (string.IsNullOrEmpty(markdown)) return blocks;
        var lines = markdown.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        int i = 0;
        var para = new List<string>();

        void FlushPara()
        {
            if (para.Count == 0) return;
            string text = string.Join("\n", para).Trim();
            para.Clear();
            if (text.Length > 0) blocks.Add(new MdBlock(MdBlockKind.Paragraph, Text: text, Inline: ParseInline(text)));
        }

        while (i < lines.Length)
        {
            string line = lines[i];
            string trimmed = line.Trim();

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                FlushPara();
                string lang = trimmed.Length > 3 ? trimmed[3..].Trim() : string.Empty;
                i++;
                var code = new StringBuilder();
                while (i < lines.Length && !lines[i].Trim().StartsWith("```", StringComparison.Ordinal))
                {
                    if (code.Length > 0) code.Append('\n');
                    code.Append(lines[i]);
                    i++;
                }
                if (i < lines.Length) i++;
                blocks.Add(new MdBlock(MdBlockKind.Code, Text: code.ToString(), Language: lang));
                continue;
            }

            if (trimmed.Length == 0)
            {
                FlushPara();
                i++;
                continue;
            }

            if (trimmed is "---" or "***" or "___")
            {
                FlushPara();
                blocks.Add(new MdBlock(MdBlockKind.Divider));
                i++;
                continue;
            }

            if (trimmed.StartsWith('#'))
            {
                int level = 0;
                while (level < trimmed.Length && trimmed[level] == '#') level++;
                if (level is >= 1 and <= 6 && level < trimmed.Length && trimmed[level] == ' ')
                {
                    FlushPara();
                    string text = trimmed[(level + 1)..].Trim();
                    blocks.Add(new MdBlock(MdBlockKind.Heading, Text: text, Level: level, Inline: ParseInline(text)));
                    i++;
                    continue;
                }
            }

            if (IsTableStart(lines, i))
            {
                FlushPara();
                var headers = SplitCells(lines[i]);
                var rows = new List<IReadOnlyList<IReadOnlyList<MdSpan>>>();
                i += 2;
                while (i < lines.Length && lines[i].Trim().Length > 0 && lines[i].Contains('|'))
                {
                    rows.Add(SplitCells(lines[i]).Select(c => (IReadOnlyList<MdSpan>)ParseInline(c)).ToList());
                    i++;
                }
                blocks.Add(new MdBlock(MdBlockKind.Table,
                    Headers: headers.Select(h => (IReadOnlyList<MdSpan>)ParseInline(h)).ToList(),
                    Rows: rows));
                continue;
            }

            if (trimmed.StartsWith("> ", StringComparison.Ordinal) || trimmed == ">")
            {
                FlushPara();
                var quote = new StringBuilder();
                while (i < lines.Length && lines[i].TrimStart().StartsWith('>'))
                {
                    string q = lines[i].TrimStart();
                    q = q.Length > 1 ? q[1..].TrimStart() : string.Empty;
                    if (quote.Length > 0) quote.Append('\n');
                    quote.Append(q);
                    i++;
                }
                string qt = quote.ToString();
                blocks.Add(new MdBlock(MdBlockKind.Quote, Text: qt, Inline: ParseInline(qt)));
                continue;
            }

            if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal) || trimmed.StartsWith("+ ", StringComparison.Ordinal))
            {
                FlushPara();
                string text = trimmed[2..].Trim();
                blocks.Add(new MdBlock(MdBlockKind.Bullet, Text: text, Marker: "•", Inline: ParseInline(text)));
                i++;
                continue;
            }

            int dot = OrderedPrefix(trimmed);
            if (dot > 0)
            {
                FlushPara();
                string number = trimmed[..dot];
                string text = trimmed[(dot + 1)..].Trim();
                blocks.Add(new MdBlock(MdBlockKind.Ordered, Text: text, Marker: number + ".", Inline: ParseInline(text)));
                i++;
                continue;
            }

            para.Add(line);
            i++;
        }
        FlushPara();
        return blocks;
    }

    static int OrderedPrefix(string s)
    {
        int i = 0;
        while (i < s.Length && char.IsDigit(s[i])) i++;
        if (i == 0 || i >= s.Length - 1) return 0;
        return s[i] == '.' && s[i + 1] == ' ' ? i : 0;
    }

    static bool IsTableStart(string[] lines, int i)
    {
        if (i + 1 >= lines.Length) return false;
        string a = lines[i].Trim(), b = lines[i + 1].Trim();
        if (!a.Contains('|') || !b.Contains('-') || !b.Contains('|')) return false;
        if (a.StartsWith("```", StringComparison.Ordinal)) return false;
        foreach (char c in b)
        {
            if (c is not ('|' or '-' or ':' or ' ')) return false;
        }
        return true;
    }

    static List<string> SplitCells(string line)
    {
        string s = line.Trim();
        if (s.StartsWith('|')) s = s[1..];
        if (s.EndsWith('|')) s = s[..^1];
        return s.Split('|').Select(x => x.Trim()).ToList();
    }

    /// <summary>解析行内样式：**粗体**、*斜体*、`代码`、[链接](url) 与裸 http(s) / mailto 链接。</summary>
    public static IReadOnlyList<MdSpan> ParseInline(string? text)
    {
        var spans = new List<MdSpan>();
        if (string.IsNullOrEmpty(text)) return spans;
        var sb = new StringBuilder();
        void Flush(bool bold = false, bool code = false, bool italic = false)
        {
            if (sb.Length == 0) return;
            spans.Add(new MdSpan(sb.ToString(), bold, code, italic));
            sb.Clear();
        }
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if ((c is 'h' or 'H') && ChatLinkExtractor.TryMatchHttpUrl(text, i, out var url, out var urlEnd))
            {
                Flush();
                spans.Add(new MdSpan(url, Link: url));
                i = urlEnd;
                continue;
            }
            if ((c is 'm' or 'M') && ChatLinkExtractor.TryMatchMailto(text, i, out var mail, out var mailEnd))
            {
                Flush();
                spans.Add(new MdSpan(mail, Link: mail));
                i = mailEnd;
                continue;
            }
            if (c == '`')
            {
                int end = text.IndexOf('`', i + 1);
                if (end > i)
                {
                    Flush();
                    spans.Add(new MdSpan(text[(i + 1)..end], Code: true));
                    i = end + 1;
                    continue;
                }
            }
            if (c == '*' && i + 1 < text.Length && text[i + 1] == '*')
            {
                int end = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (end > i + 1)
                {
                    Flush();
                    spans.Add(new MdSpan(text[(i + 2)..end], Bold: true));
                    i = end + 2;
                    continue;
                }
            }
            if (c == '[')
            {
                int close = text.IndexOf(']', i + 1);
                if (close > i && close + 1 < text.Length && text[close + 1] == '(')
                {
                    int end = text.IndexOf(')', close + 2);
                    if (end > close)
                    {
                        Flush();
                        spans.Add(new MdSpan(text[(i + 1)..close], Bold: true, Link: text[(close + 2)..end].Trim()));
                        i = end + 1;
                        continue;
                    }
                }
            }
            sb.Append(c);
            i++;
        }
        Flush();
        return spans;
    }
}
