using System;
using System.Collections.Generic;
using System.Threading;
using AwaDock.Core;
using AwAUI.UI;

namespace AwaDock.Stores;

public enum SessionStatus
{
    Idle,
    Running,
    Done,
    Error,
}

/// <summary>一场对话会话：元数据 + 可响应的条目流 / 状态 / 用量。</summary>
public sealed class ChatSession
{
    public string Id { get; init; } = string.Empty;
    public string Accent { get; init; } = "blue";
    public string BackendId { get; set; } = AgentEventParser.BackendDemo;
    public bool IsSeed { get; init; }
    public State<string> Title { get; } = new("新会话");
    public State<string> BackendLabel { get; } = new("Demo");
    public State<string> Model { get; } = new("离线脚本");
    public State<SessionStatus> Status { get; } = new(SessionStatus.Idle);
    public State<IReadOnlyList<ChatItem>> Items { get; } = new(Array.Empty<ChatItem>());
    public State<SessionUsage> Usage { get; } = new(default(SessionUsage));
    public State<string> Workspace { get; } = new(string.Empty);
    public State<string> Branch { get; } = new(string.Empty);
    public State<string> CreatedLabel { get; } = new("刚刚");
    public string ExternalSessionId { get; set; } = string.Empty;
    public int Turn { get; set; }
    public CancellationTokenSource? Cts { get; set; }
    public string WindowId => "chat:" + Id;
    public bool IsDemoBackend => BackendId == AgentEventParser.BackendDemo;
}

public sealed record TermLine(int Index, string Kind, string Text);

public sealed record FileChangeView(string Path, int Added, int Removed, int Edits, string Diff, string Tool, string Language);

public sealed record AgentCardView(
    string Name,
    string Role,
    string Model,
    string Status,
    string Tone,
    string Detail,
    long TokensIn,
    long TokensOut,
    int Requests,
    string Duration,
    string Accent,
    bool IsMain);
