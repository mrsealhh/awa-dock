using System;
using System.Collections.Generic;
using System.Globalization;

namespace AwaDock.Core;

/// <summary>内置本地斜杠命令定义。</summary>
public sealed record SlashCommandDefinition(
    string Name,
    string ArgsHint,
    string SummaryKey,
    IReadOnlyList<string> Keywords,
    bool AllowWhileRunning)
{
    public string ArgsKey => "slash.cmd." + Name + ".args";
    public string DefaultUsage => ArgsHint.Length > 0 ? "/" + Name + " " + ArgsHint : "/" + Name;
}

/// <summary>斜杠输入解析结果：Name 归一化为小写，Arguments 为命令名后的原始参数（去除首尾空白）。</summary>
public sealed record SlashCommandParseResult(
    bool IsSlashCommand,
    string Name,
    string Arguments,
    SlashCommandDefinition? Definition)
{
    public bool IsLocal => Definition is not null;
    public static SlashCommandParseResult None { get; } = new(false, string.Empty, string.Empty, null);
}

/// <summary>一条 /session 子命令（供参数建议与帮助复用）。</summary>
public sealed record SlashSessionSubcommand(string Name, string SummaryKey, bool AcceptsArguments);

/// <summary>本地斜杠命令目录与纯函数解析。</summary>
public static class SlashCommands
{
    public static IReadOnlyList<SlashCommandDefinition> All { get; } =
    [
        new("model", "[模型名或索引]", "slash.cmd.model.summary",
            ["model", "models", "llm", "ai", "moxing", "模型"], AllowWhileRunning: false),
        new("mode", "[模式名或索引]", "slash.cmd.mode.summary",
            ["mode", "session mode", "build", "plan", "moshi", "模式"], AllowWhileRunning: false),
        new("thinking", "[档位名或索引]", "slash.cmd.thinking.summary",
            ["thinking", "thought", "effort", "reasoning", "reasoning effort", "sikao", "思考", "强度"], AllowWhileRunning: false),
        new("session", "[info|rename <标题>|archive|export]", "slash.cmd.session.summary",
            ["session", "info", "rename", "archive", "export", "huihua", "会话"], AllowWhileRunning: true),
        new("new", string.Empty, "slash.cmd.new.summary",
            ["new", "create", "reset", "xinjian", "新建"], AllowWhileRunning: true),
        new("stop", string.Empty, "slash.cmd.stop.summary",
            ["stop", "cancel", "abort", "tingzhi", "停止"], AllowWhileRunning: true),
        new("retry", string.Empty, "slash.cmd.retry.summary",
            ["retry", "again", "resend", "chongshi", "重试"], AllowWhileRunning: false),
        new("reconnect", string.Empty, "slash.cmd.reconnect.summary",
            ["reconnect", "resume", "connection", "chonglian", "重连", "重新连接"], AllowWhileRunning: false),
        new("help", string.Empty, "slash.cmd.help.summary",
            ["help", "commands", "shortcuts", "bangzhu", "帮助"], AllowWhileRunning: true),
    ];

    public static IReadOnlyList<SlashSessionSubcommand> SessionSubcommands { get; } =
    [
        new("info", "slash.session.sub.info", AcceptsArguments: false),
        new("rename", "slash.session.sub.rename", AcceptsArguments: true),
        new("archive", "slash.session.sub.archive", AcceptsArguments: false),
        new("export", "slash.session.sub.export", AcceptsArguments: false),
    ];

    public static SlashCommandDefinition? Find(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        string key = name.Trim();
        for (int i = 0; i < All.Count; i++)
        {
            if (string.Equals(All[i].Name, key, StringComparison.OrdinalIgnoreCase)) return All[i];
        }
        return null;
    }

    /// <summary>按命令名前缀过滤（不区分大小写；空前缀返回全部）。</summary>
    public static IReadOnlyList<SlashCommandDefinition> FilterByPrefix(string? prefix)
    {
        string p = (prefix ?? string.Empty).Trim();
        if (p.StartsWith('/')) p = p[1..];
        if (p.Length == 0) return All;
        var list = new List<SlashCommandDefinition>();
        for (int i = 0; i < All.Count; i++)
        {
            if (All[i].Name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) list.Add(All[i]);
        }
        return list;
    }

    /// <summary>
    /// 解析首字符为 / 的输入。空 "/"、包含非法命令名字符（例如路径 /foo/bar 或 URL）返回 None。
    /// 未知命令仍解析为 IsSlashCommand=true、Definition=null，由调用方作为普通 prompt 透传给 Agent。
    /// </summary>
    public static SlashCommandParseResult Parse(string? input)
    {
        string raw = input ?? string.Empty;
        if (raw.Length < 2 || raw[0] != '/') return SlashCommandParseResult.None;
        int i = 1;
        while (i < raw.Length && !char.IsWhiteSpace(raw[i])) i++;
        string name = raw[1..i];
        if (name.Length == 0 || !IsValidName(name)) return SlashCommandParseResult.None;
        string args = i < raw.Length ? raw[i..].Trim() : string.Empty;
        var def = Find(name);
        return new SlashCommandParseResult(true, name.ToLowerInvariant(), args, def);
    }

    static bool IsValidName(string name)
    {
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (char.IsLetterOrDigit(c) || c is '_' or '-' or '.') continue;
            return false;
        }
        return true;
    }
}

/// <summary>ACP 配置项类别：模型 / 会话模式 / 思考强度。</summary>
public enum AcpConfigOptionKind
{
    Model,
    Mode,
    Thinking,
}

public enum OptionMatchStatus
{
    Empty,
    Matched,
    Ambiguous,
    NotFound,
}

public sealed record OptionMatchResult(
    OptionMatchStatus Status,
    AcpConfigOptionValue? Value,
    IReadOnlyList<AcpConfigOptionValue> Candidates)
{
    public static OptionMatchResult Empty { get; } = new(OptionMatchStatus.Empty, null, Array.Empty<AcpConfigOptionValue>());
    public static OptionMatchResult NotFound { get; } = new(OptionMatchStatus.NotFound, null, Array.Empty<AcpConfigOptionValue>());
    public static OptionMatchResult Match(AcpConfigOptionValue value) => new(OptionMatchStatus.Matched, value, [value]);
    public static OptionMatchResult Multiple(IReadOnlyList<AcpConfigOptionValue> candidates) => new(OptionMatchStatus.Ambiguous, null, candidates);
}

/// <summary>ACP 配置项查找与选项参数匹配纯函数（供本地 /model /mode /thinking 与 UI 参数建议复用）。</summary>
public static class SlashConfigOptions
{
    public static AcpConfigOption? Find(IReadOnlyList<AcpConfigOption>? options, AcpConfigOptionKind kind)
    {
        if (options is null || options.Count == 0) return null;
        AcpConfigOption? fallback = null;
        for (int i = 0; i < options.Count; i++)
        {
            var opt = options[i];
            if (opt is null) continue;
            string id = (opt.Id ?? string.Empty).Trim().ToLowerInvariant();
            string category = (opt.Category ?? string.Empty).Trim().ToLowerInvariant();
            bool exact = kind switch
            {
                AcpConfigOptionKind.Model => id == "model" || category == "model",
                AcpConfigOptionKind.Mode => id is "mode" or "session_mode" || category is "mode" or "session_mode",
                AcpConfigOptionKind.Thinking => IsThinkingName(id) || IsThinkingName(category),
                _ => false,
            };
            if (exact) return opt;
            bool loose = kind switch
            {
                AcpConfigOptionKind.Model => ContainsToken(id, "model") || ContainsToken(category, "model"),
                AcpConfigOptionKind.Mode => ContainsToken(id, "mode") || ContainsToken(category, "mode"),
                AcpConfigOptionKind.Thinking => ContainsToken(id, "thought") || ContainsToken(category, "thought")
                    || ContainsToken(id, "effort") || ContainsToken(category, "effort")
                    || ContainsToken(id, "reasoning") || ContainsToken(category, "reasoning")
                    || ContainsToken(id, "think") || ContainsToken(category, "think"),
                _ => false,
            };
            if (fallback is null && loose) fallback = opt;
        }
        return fallback;
    }

    static bool IsThinkingName(string s) =>
        s is "thought_level" or "thoughtlevel" or "effort" or "reasoning_effort" or "reasoning" or "thought" or "thinking" or "thinking_level" or "reasoning_effort_level"
        || s.EndsWith("_effort", StringComparison.Ordinal)
        || s.EndsWith("_thought_level", StringComparison.Ordinal);

    // 按分隔符边界匹配 token，避免 "model" 被误判成 "mode"。
    static bool ContainsToken(string value, string token)
    {
        if (value.Length == 0 || token.Length == 0) return false;
        int idx = 0;
        while (idx <= value.Length - token.Length)
        {
            int found = value.IndexOf(token, idx, StringComparison.Ordinal);
            if (found < 0) return false;
            bool leftOk = found == 0 || value[found - 1] is '_' or '-' or '.' or ' ';
            int end = found + token.Length;
            bool rightOk = end == value.Length || value[end] is '_' or '-' or '.' or ' ';
            if (leftOk && rightOk) return true;
            idx = found + 1;
        }
        return false;
    }

    /// <summary>
    /// 按 value、name 或 1-based 索引匹配配置项值：先精确 value/name，再唯一前缀，再唯一子串；
    /// 多匹配返回歧义候选列表；空参数返回 Empty；无匹配返回 NotFound。
    /// </summary>
    public static OptionMatchResult MatchValue(IReadOnlyList<AcpConfigOptionValue>? options, string? query)
    {
        string q = (query ?? string.Empty).Trim();
        if (q.Length == 0) return OptionMatchResult.Empty;
        if (options is null || options.Count == 0) return OptionMatchResult.NotFound;

        var exact = new List<AcpConfigOptionValue>();
        for (int i = 0; i < options.Count; i++)
        {
            var v = options[i];
            if (v is null) continue;
            if (EqualsText(v.Value, q) || EqualsText(v.Name, q)) exact.Add(v);
        }
        if (exact.Count == 1) return OptionMatchResult.Match(exact[0]);
        if (exact.Count > 1) return OptionMatchResult.Multiple(exact);

        if (int.TryParse(q, NumberStyles.None, CultureInfo.InvariantCulture, out int index) &&
            index >= 1 && index <= options.Count && options[index - 1] is { } indexed)
            return OptionMatchResult.Match(indexed);

        var prefix = new List<AcpConfigOptionValue>();
        for (int i = 0; i < options.Count; i++)
        {
            var v = options[i];
            if (v is null) continue;
            if (StartsWithText(v.Value, q) || StartsWithText(v.Name, q)) prefix.Add(v);
        }
        if (prefix.Count == 1) return OptionMatchResult.Match(prefix[0]);
        if (prefix.Count > 1) return OptionMatchResult.Multiple(prefix);

        var contains = new List<AcpConfigOptionValue>();
        for (int i = 0; i < options.Count; i++)
        {
            var v = options[i];
            if (v is null) continue;
            if (ContainsText(v.Value, q) || ContainsText(v.Name, q)) contains.Add(v);
        }
        if (contains.Count == 1) return OptionMatchResult.Match(contains[0]);
        if (contains.Count > 1) return OptionMatchResult.Multiple(contains);
        return OptionMatchResult.NotFound;
    }

    static bool EqualsText(string? text, string query) =>
        !string.IsNullOrEmpty(text) && string.Equals(text.Trim(), query, StringComparison.OrdinalIgnoreCase);

    static bool StartsWithText(string? text, string query) =>
        !string.IsNullOrEmpty(text) && text.TrimStart().StartsWith(query, StringComparison.OrdinalIgnoreCase);

    static bool ContainsText(string? text, string query) =>
        !string.IsNullOrEmpty(text) && text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
}
