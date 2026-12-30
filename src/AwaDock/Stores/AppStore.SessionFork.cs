using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using AwaDock.Core;

namespace AwaDock.Stores;

/// <summary>会话分支（Fork）：从指定消息或整会话复制独立分支，不修改源会话历史与状态。</summary>
public sealed partial class AppStore
{
    /// <summary>从源会话的某条消息处分叉：复制该消息及之前全部条目到新的独立会话。</summary>
    public ChatSession? ForkSessionAtItem(string sourceId, string itemId)
    {
        var source = Session(sourceId);
        if (source is null)
        {
            ShowToast(T("toast.session.fork.missing"), "warn");
            return null;
        }
        var items = source.Items.Value;
        int index = FindForkItemIndex(items, itemId);
        if (index < 0)
        {
            ShowToast(T("toast.session.fork.itemMissing"), "warn");
            return null;
        }
        var plan = SessionFork.SliceForFork(items, index, source.Title.Value);
        if (!plan.HasValidIndex)
        {
            ShowToast(T("toast.session.fork.itemMissing"), "warn");
            return null;
        }
        return CreateForkSession(source, plan.Items);
    }

    /// <summary>复制整个会话历史创建分支（空会话也允许，复制配置与标题）。</summary>
    public ChatSession? ForkSessionFromEnd(string sourceId)
    {
        var source = Session(sourceId);
        if (source is null)
        {
            ShowToast(T("toast.session.fork.missing"), "warn");
            return null;
        }
        var plan = SessionFork.CopyAllForFork(source.Items.Value, source.Title.Value);
        return CreateForkSession(source, plan.Items);
    }

    static int FindForkItemIndex(IReadOnlyList<ChatItem> items, string? itemId)
    {
        if (items is null || string.IsNullOrEmpty(itemId)) return -1;
        for (int i = 0; i < items.Count; i++)
        {
            if (string.Equals(items[i].Id, itemId, StringComparison.Ordinal)) return i;
        }
        for (int i = 0; i < items.Count; i++)
        {
            if (string.Equals(items[i].Id, itemId, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }

    ChatSession? CreateForkSession(ChatSession? source, IReadOnlyList<ChatItem> sourceItems)
    {
        if (source is null) return null;
        var existing = Sessions.Value;
        string id = NextForkSessionId();
        var fork = new ChatSession
        {
            Id = id,
            Accent = ChatAccents[existing.Count % ChatAccents.Length],
            BackendId = source.BackendId,
        };

        var existingTitles = new List<string>(existing.Count);
        foreach (var s in existing) existingTitles.Add(s.Title.Value);
        string title = SessionFork.UniqueForkTitle(source.Title.Value, existingTitles);
        fork.Title.Value = title;
        fork.BackendLabel.Value = source.BackendLabel.Value;
        fork.Model.Value = source.Model.Value;
        fork.Workspace.Value = source.Workspace.Value;
        fork.Branch.Value = source.Branch.Value;
        fork.CreatedLabel.Value = "刚刚";
        fork.ConfigOptions.Value = CloneForkConfigOptions(source.ConfigOptions.Value);
        // 保留演示后端的回合计数，让分支上的离线脚本能从同一进度继续。
        fork.Turn = source.Turn;

        var items = new List<ChatItem>(sourceItems.Count);
        foreach (var item in sourceItems)
        {
            if (item is null) continue;
            // 分支条目使用全新本地 Id，避免和源会话条目冲突。
            items.Add(item with { Id = NewItemId() });
        }
        fork.Items.Value = items;

        // 分支是全新的独立会话：不继承外部 Agent 会话、运行上下文、待处理权限、命令、恢复状态或累计用量。
        fork.ExternalSessionId = string.Empty;
        fork.LastPrompt = string.Empty;
        fork.Cts = null;
        fork.Status.Value = SessionStatus.Idle;
        fork.Connection.Value = SessionConnectionState.Disconnected;
        fork.Interrupted.Value = false;
        fork.RecoveryNotice.Value = string.Empty;
        fork.Archived.Value = false;
        fork.PendingPermissions.Value = Array.Empty<PendingPermission>();
        fork.Commands.Value = Array.Empty<AcpAvailableCommand>();
        fork.Usage.Value = default;

        Sessions.Value = [.. existing, fork];
        ScheduleSaveSessions();
        OpenChat(fork.Id);
        ShowToast(FormatT("toast.session.forked", fork.Title.Value), "ok");
        return fork;
    }

    string NextForkSessionId()
    {
        while (true)
        {
            string id = "s" + Interlocked.Increment(ref _sessionSeq).ToString(CultureInfo.InvariantCulture);
            if (Session(id) is null) return id;
        }
    }

    static IReadOnlyList<AcpConfigOption> CloneForkConfigOptions(IReadOnlyList<AcpConfigOption>? options)
    {
        if (options is null || options.Count == 0) return Array.Empty<AcpConfigOption>();
        var list = new List<AcpConfigOption>(options.Count);
        foreach (var opt in options)
        {
            if (opt is null) continue;
            var values = new List<AcpConfigOptionValue>(opt.Options?.Count ?? 0);
            if (opt.Options is not null)
            {
                foreach (var v in opt.Options)
                {
                    if (v is null) continue;
                    values.Add(new AcpConfigOptionValue(v.Value, v.Name, v.Description));
                }
            }
            list.Add(new AcpConfigOption(opt.Id, opt.Name, opt.Category, opt.Type, opt.CurrentValue, values.ToArray()));
        }
        return list;
    }
}
