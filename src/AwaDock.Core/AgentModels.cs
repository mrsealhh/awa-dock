using System;
using System.Collections.Generic;
using System.Linq;

namespace AwaDock.Core;

public enum ItemKind
{
    User,
    Assistant,
    Thinking,
    Tool,
    Subagent,
    Notice,
    Error,
}

public enum ToolState
{
    Running,
    Done,
    Failed,
}

/// <summary>对话流里的一个条目：用户消息、助手消息、思考、工具调用、子 Agent 或系统提示。</summary>
public sealed record ChatItem(
    string Id,
    ItemKind Kind,
    string Text = "",
    string Tool = "",
    string ToolTitle = "",
    string Input = "",
    string Output = "",
    string Diff = "",
    ToolState Status = ToolState.Done,
    int Added = 0,
    int Removed = 0,
    long DurationMs = 0,
    string CallId = "",
    string Meta = "",
    string Language = "",
    long TokensIn = 0,
    long TokensOut = 0)
{
    public static ChatItem User(string id, string text) => new(id, ItemKind.User, text);

    public static ChatItem Assistant(string id, string text) => new(id, ItemKind.Assistant, text);

    public static ChatItem Thinking(string id, string text) => new(id, ItemKind.Thinking, text);

    public static ChatItem Notice(string id, string text) => new(id, ItemKind.Notice, text);

    public static ChatItem Error(string id, string text) => new(id, ItemKind.Error, text);
}

/// <summary>本地 Agent CLI（opencode / claude / codex）探测结果。</summary>
public sealed record BackendInfo(
    string Id,
    string Name,
    string Vendor,
    string Command,
    string Tagline,
    bool Installed,
    string Version = "",
    bool IsDemo = false);

/// <summary>会话累计用量。</summary>
public readonly record struct SessionUsage(
    long InputTokens = 0,
    long OutputTokens = 0,
    long CacheRead = 0,
    long CacheWrite = 0,
    long ReasoningTokens = 0,
    decimal CostUsd = 0m,
    double DurationMs = 0,
    int Requests = 0)
{
    public long TotalTokens => InputTokens + OutputTokens + CacheRead + CacheWrite + ReasoningTokens;

    public SessionUsage Add(SessionUsage u) => new(
        InputTokens + u.InputTokens,
        OutputTokens + u.OutputTokens,
        CacheRead + u.CacheRead,
        CacheWrite + u.CacheWrite,
        ReasoningTokens + u.ReasoningTokens,
        CostUsd + u.CostUsd,
        Math.Max(DurationMs, u.DurationMs),
        Requests + u.Requests);
}

/// <summary>对话条目的统计汇总：工具调用次数、改动文件、Token、子 Agent 数。</summary>
public sealed record SessionSummary(
    int ToolCalls,
    int Subagents,
    int FilesChanged,
    int Added,
    int Removed,
    int Messages)
{
    public static SessionSummary From(IEnumerable<ChatItem> items)
    {
        var list = items.ToList();
        int tools = list.Count(i => i.Kind is ItemKind.Tool or ItemKind.Subagent);
        int subagents = list.Count(i => i.Kind == ItemKind.Subagent);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int added = 0, removed = 0;
        foreach (var i in list)
        {
            if (i.Kind != ItemKind.Tool) continue;
            if (i.Tool is "edit" or "write" && !string.IsNullOrWhiteSpace(i.ToolTitle))
                files.Add(i.ToolTitle);
            added += i.Added;
            removed += i.Removed;
        }
        int messages = list.Count(i => i.Kind is ItemKind.User or ItemKind.Assistant);
        return new SessionSummary(tools, subagents, files.Count, added, removed, messages);
    }
}

/// <summary>解析后的归一化 Agent 事件（后端无关）。</summary>
public enum AgentEventKind
{
    SessionInit,
    Text,
    Thinking,
    ToolStart,
    ToolEnd,
    Usage,
    Done,
    Error,
    SubagentUpdate,
    SessionTitle,
    Notice,
    ConfigOptions,
    AvailableCommands,
}

public sealed record AgentEvent(
    AgentEventKind Kind,
    string Text = "",
    string CallId = "",
    string ToolRaw = "",
    string Input = "",
    string Output = "",
    bool IsError = false,
    long InputTokens = 0,
    long OutputTokens = 0,
    long CacheRead = 0,
    long CacheWrite = 0,
    long ReasoningTokens = 0,
    decimal CostUsd = 0m,
    double DurationMs = 0,
    string ExternalSessionId = "",
    string Model = "",
    int Requests = 0,
    string Diff = "",
    bool Delta = false,
    string State = "",
    string Meta = "",
    IReadOnlyList<AcpConfigOption>? ConfigOptions = null,
    IReadOnlyList<AcpAvailableCommand>? Commands = null,
    string ConfigId = "",
    string ConfigValue = "")
{
    public SessionUsage ToUsage() => new(
        InputTokens, OutputTokens, CacheRead, CacheWrite, ReasoningTokens, CostUsd, DurationMs, Requests);
}

/// <summary>工具调用归一化后的展示信息。</summary>
public sealed record ToolView(
    string Tool,
    string Title,
    string Input,
    string Output,
    string Diff = "",
    int Added = 0,
    int Removed = 0,
    string Language = "")
{
    public string IconKey => Tool switch
    {
        "read" => "file-text",
        "edit" => "pencil-line",
        "write" => "file-plus",
        "shell" => "terminal",
        "search" => "search",
        "glob" => "folder-search",
        "subagent" => "bot",
        "web" => "globe",
        "todo" => "list-checks",
        _ => "wrench",
    };

    public string Label => Tool switch
    {
        "read" => "读取文件",
        "edit" => "编辑文件",
        "write" => "写入文件",
        "shell" => "执行命令",
        "search" => "搜索内容",
        "glob" => "查找文件",
        "subagent" => "子 Agent",
        "web" => "联网查询",
        "todo" => "更新计划",
        _ => "工具调用",
    };
}
