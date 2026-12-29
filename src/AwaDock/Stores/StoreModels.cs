using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;
using AwAUI.UI;

namespace AwaDock.Stores;

public enum SessionStatus
{
    Idle,
    Running,
    Done,
    Error,
}

/// <summary>会话与本地 Agent（ACP）进程的连接状态，用于恢复提示与状态区展示。</summary>
public enum SessionConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Error,
}

public enum PaletteMode
{
    Commands,
    Search,
    Files,
}

/// <summary>终端会话连接状态（交互式持久 Shell 与一次性命令兼容路径共用 UI）。</summary>
public enum TerminalConnectionState
{
    Disconnected,
    Starting,
    Ready,
    Busy,
    Exited,
    Unsupported,
}

/// <summary>命令面板快速打开中的一条文件候选。</summary>
public sealed record QuickOpenItem(string Path, string Name, string Dir, bool Recent, bool Open, int Score);

/// <summary>文件预览定位目标（由内容搜索 / 快速打开写入，FilesPanel 用于高亮目标行）。</summary>
public sealed record FileLocationTarget(string Path, int Line, int Column);

/// <summary>命令面板里的一条命令（执行逻辑在 AppStore.ExecutePaletteCommand 中按 Id 分发）。</summary>
public sealed record PaletteCommand(
    string Id,
    string Title,
    string Hint,
    string Group,
    string Icon,
    string Keywords,
    string Shortcut = "");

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
    public State<SessionConnectionState> Connection { get; } = new(SessionConnectionState.Disconnected);
    public State<bool> Interrupted { get; } = new(false);
    public State<string> RecoveryNotice { get; } = new(string.Empty);
    public State<IReadOnlyList<ChatItem>> Items { get; } = new(Array.Empty<ChatItem>());
    public State<SessionUsage> Usage { get; } = new(default(SessionUsage));
    public State<string> Workspace { get; } = new(string.Empty);
    public State<string> Branch { get; } = new(string.Empty);
    public State<string> CreatedLabel { get; } = new("刚刚");
    public State<bool> Archived { get; } = new(false);
    public State<IReadOnlyList<PendingPermission>> PendingPermissions { get; } = new(Array.Empty<PendingPermission>());
    public State<IReadOnlyList<AcpConfigOption>> ConfigOptions { get; } = new(Array.Empty<AcpConfigOption>());
    public State<IReadOnlyList<AcpAvailableCommand>> Commands { get; } = new(Array.Empty<AcpAvailableCommand>());
    public string ExternalSessionId { get; set; } = string.Empty;
    /// <summary>最近一次用户提示（用于失败 / 中断后的重试；仅本地持久化，不写入日志或诊断包）。</summary>
    public string LastPrompt { get; set; } = string.Empty;
    public int Turn { get; set; }
    public CancellationTokenSource? Cts { get; set; }
    public string WindowId => "chat:" + Id;
    public bool IsDemoBackend => BackendId == AgentEventParser.BackendDemo;
}

/// <summary>等待用户确认的一条 ACP 权限申请（UI 只读取展示字段，Completion 用于回传决定）。</summary>
public sealed record PendingPermission(
    string Id,
    string Title,
    string Kind,
    string Detail,
    IReadOnlyList<AgentPermissionOption> Options)
{
    internal TaskCompletionSource<AgentPermissionDecision> Completion { get; init; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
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
