using System;
using System.Collections.Generic;
using System.Globalization;
using AwaDock.Core;
using AwaDock.Services;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>当前运行时内存与缓存摘要（只读快照，用于诊断面板展示）。</summary>
public sealed record RuntimeMemoryStats(
    long ManagedMemoryBytes,
    string ManagedMemoryText,
    int SessionCount,
    int SessionItemCount,
    int OpenTabCount,
    int EditorHistoryCount,
    long EditorHistoryChars,
    int PreviewBytes,
    string PreviewText,
    int TerminalLineCount,
    long RenderRetainedImageBytes = 0,
    long RenderRetainedImageBudgetBytes = 0,
    string RenderCacheText = "");

/// <summary>一次“立即释放缓存”的结果摘要。</summary>
public sealed record MemoryTrimSummary(
    int SessionsTrimmed,
    int ItemsRemoved,
    int EditorCachesCleared,
    int PreviewsCleared,
    bool ConnectionsTrimmed,
    int ConnectionsClosed = 0,
    int EditorCharsReleased = 0,
    int PreviewBytesReleased = 0,
    int TerminalLinesTrimmed = 0,
    int AuxiliaryCachesCleared = 0,
    int RenderCachesTrimmed = 0);

/// <summary>
/// 运行时内存压榨：休眠会话历史裁剪、编辑器撤销历史 / 预览 / 搜索 / 时间旅行 / 终端的按需清理，
/// 以及可观测的内存摘要。只调整内存驻留与缓存，不删除持久化会话、草稿、项目或设置。
/// </summary>
public sealed partial class AppStore
{
    /// <summary>休眠会话（未激活、未在 Dock 打开且未在运行）自动裁剪保留的最近条目数。</summary>
    public const int DormantSessionMemoryKeepItems = 60;

    /// <summary>手动清理时非运行状态会话保留的最近条目数（包含当前打开的会话）。</summary>
    public const int IdleSessionMemoryKeepItems = 160;

    /// <summary>手动清理后终端保留的最近输出行数。</summary>
    public const int TrimmedTerminalKeepLines = 200;

    /// <summary>UI 订阅用：缓存清理后递增，保证内存卡片即时刷新。</summary>
    public State<int> MemoryStatsRevision { get; } = new(0);

    /// <summary>把字节数格式化为友好的 B / KB / MB / GB 文本。</summary>
    public static string FormatMemorySize(long bytes)
    {
        if (bytes < 0) bytes = 0;
        if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        double kb = bytes / 1024d;
        if (kb < 1024) return kb.ToString("0.0", CultureInfo.InvariantCulture) + " KB";
        double mb = kb / 1024d;
        if (mb < 1024) return mb.ToString("0.0", CultureInfo.InvariantCulture) + " MB";
        return (mb / 1024d).ToString("0.00", CultureInfo.InvariantCulture) + " GB";
    }

    /// <summary>构建当前内存与缓存占用快照；跨平台安全，不依赖 System.Diagnostics.Process。</summary>
    public RuntimeMemoryStats BuildMemoryStats()
    {
        _ = MemoryStatsRevision.Value;
        long managed = 0;
        try { managed = GC.GetTotalMemory(false); } catch { }

        int sessionCount = 0;
        int itemCount = 0;
        var sessions = Sessions.Value;
        if (sessions is not null)
        {
            for (int i = 0; i < sessions.Count; i++)
            {
                var s = sessions[i];
                if (s is null) continue;
                sessionCount++;
                try
                {
                    var items = s.Items.Value;
                    if (items is not null) itemCount += items.Count;
                }
                catch
                {
                }
            }
        }

        int openTabs = OpenFileTabs.Value?.Count ?? 0;
        int editorHistoryCount = _editorHistories.Count;
        long editorChars = 0;
        foreach (var history in _editorHistories.Values)
        {
            if (history is not null) editorChars += history.TotalChars;
        }

        int previewBytes = EstimatePreviewBytes();
        int terminalLines = (InteractiveTerminal.Value?.Count ?? 0) + (Terminal.Value?.Count ?? 0);
        long renderRetained = 0;
        long renderBudget = 0;
        string renderText = "—";
        var renderHost = _renderTrimHost;
        if (renderHost is not null)
        {
            try
            {
                renderRetained = Math.Max(0, renderHost.RetainedImageBytes);
                renderBudget = Math.Max(0, renderHost.RetainedImageBudgetBytes);
            }
            catch
            {
            }
            renderText = FormatMemorySize(renderRetained) + " / " + FormatMemorySize(renderBudget);
        }
        return new RuntimeMemoryStats(
            managed,
            FormatMemorySize(managed),
            sessionCount,
            itemCount,
            openTabs,
            editorHistoryCount,
            editorChars,
            previewBytes,
            FormatMemorySize(previewBytes),
            terminalLines,
            renderRetained,
            renderBudget,
            renderText);
    }

    /// <summary>绑定桌面端 UIHost 渲染缓存释放适配器；传 null 解除绑定（Headless / 浏览器安全降级）。</summary>
    public void AttachRenderMemoryTrimHost(IRenderMemoryTrimHost? host) => _renderTrimHost = host;

    /// <summary>仅当当前绑定仍是该适配器时解除，避免旧视图卸载误清掉新绑定。</summary>
    public void DetachRenderMemoryTrimHost(IRenderMemoryTrimHost host)
    {
        if (ReferenceEquals(_renderTrimHost, host)) _renderTrimHost = null;
    }

    int EstimatePreviewBytes()
    {
        long total = 0;
        string image = PreviewImageDataUrl.Value ?? string.Empty;
        total += image.Length;
        total += PreviewImageBytes.Value?.Length ?? 0;
        var doc = PreviewDocument.Value;
        if (doc is not null)
        {
            total += EstimateTextBytes(doc.Title);
            total += EstimateTextBytes(doc.Error);
            total += EstimateTextBytes(doc.UnsupportedReason);
            total += EstimateTextBytes(doc.Format);
            total += EstimateTextBytes(doc.Path);
            total += EstimateTextBytes(doc.Text);
            if (doc.Metadata is not null)
            {
                for (int i = 0; i < doc.Metadata.Count; i++)
                    total += EstimateTextBytes(doc.Metadata[i]);
            }
        }
        return (int)Math.Min(int.MaxValue, total);
    }

    static long EstimateTextBytes(string? text) => string.IsNullOrEmpty(text) ? 0 : (long)text.Length * 2;

    // ---------------------------------------------------------------- 会话历史内存裁剪

    /// <summary>
    /// 把休眠会话（非当前活动、Dock 中没有对应对话窗口、非运行中）的历史条裁到最近 <paramref name="keepItems"/> 条，
    /// 并同步累加 HiddenItemsBefore，使后续持久化 HiddenItemCount 与时间线边界保持一致。
    /// 返回实际移除的条目总数。
    /// </summary>
    public int TrimDormantSessionMemory(int keepItems = DormantSessionMemoryKeepItems)
    {
        if (_disposed) return 0;
        return TrimSessionsCore(keepItems, dormantOnly: true, out _);
    }

    /// <summary>
    /// 手动清理会话历史内存：把全部非运行会话（含当前打开但空闲的会话）裁到最近 <paramref name="maxItemsForIdle"/> 条。
    /// 正在运行的回合永远跳过；返回实际移除的条目总数。
    /// </summary>
    public int TrimSessionMemory(int maxItemsForIdle = IdleSessionMemoryKeepItems)
    {
        if (_disposed) return 0;
        return TrimSessionsCore(maxItemsForIdle, dormantOnly: false, out _);
    }

    bool IsSessionDormantForTrim(ChatSession s)
    {
        if (s is null || string.IsNullOrEmpty(s.Id)) return false;
        if (s.Status.Value == SessionStatus.Running || s.Cts is not null) return false;
        if (string.Equals(s.Id, ActiveChatId.Value, StringComparison.Ordinal)) return false;
        return !IsSessionWindowOpen(s.Id);
    }

    bool IsSessionIdleForTrim(ChatSession s)
    {
        if (s is null || string.IsNullOrEmpty(s.Id)) return false;
        return s.Status.Value != SessionStatus.Running && s.Cts is null;
    }

    bool IsSessionWindowOpen(string sessionId)
    {
        var dock = Dock.Value;
        if (dock is null) return false;
        var windows = dock.Windows;
        if (windows is null) return false;
        for (int i = 0; i < windows.Length; i++)
        {
            var w = windows[i];
            if (w.Kind == WindowKind.Chat && string.Equals(w.RefId, sessionId, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    int TrimSessionsCore(int keepItems, bool dormantOnly, out int sessionsTrimmed)
    {
        sessionsTrimmed = 0;
        int totalRemoved = 0;
        int keep = Math.Max(0, keepItems);
        var sessions = Sessions.Value;
        if (sessions is null) return 0;
        for (int i = 0; i < sessions.Count; i++)
        {
            var s = sessions[i];
            if (s is null) continue;
            if (dormantOnly ? !IsSessionDormantForTrim(s) : !IsSessionIdleForTrim(s)) continue;

            int removed = 0;
            lock (_persistLock)
            {
                if (dormantOnly ? !IsSessionDormantForTrim(s) : !IsSessionIdleForTrim(s)) continue;
                var items = s.Items.Value;
                if (items is null || items.Count <= keep) continue;
                removed = items.Count - keep;
                var trimmed = new List<ChatItem>(keep);
                for (int j = removed; j < items.Count; j++) trimmed.Add(items[j]);
                int prior = _hiddenItemsBySession.TryGetValue(s.Id, out int hidden) ? Math.Max(0, hidden) : 0;
                _hiddenItemsBySession[s.Id] = (int)Math.Min(int.MaxValue, (long)prior + removed);
                s.Items.Value = trimmed;
            }
            if (removed > 0)
            {
                sessionsTrimmed++;
                totalRemoved += removed;
            }
        }
        return totalRemoved;
    }

    /// <summary>自动清理入口：只裁休眠会话，静默执行且不抛出，避免影响保存 / 切换流程。</summary>
    void AutoTrimDormantSessionMemory()
    {
        if (_disposed) return;
        try { TrimDormantSessionMemory(); } catch { }
    }

    // ---------------------------------------------------------------- 手动清理全部缓存

    /// <summary>
    /// “立即释放缓存”：裁剪非运行会话历史、清空编辑器撤销快照与匹配缓存、释放图片 / 文档预览、
    /// 收缩终端缓冲、清理工作区搜索 / 时间旅行缓存并请求宿主释放空闲 ACP 连接。
    /// 不删除持久化会话、草稿、项目、设置或正在运行会话的内容；重复调用安全幂等。
    /// </summary>
    public MemoryTrimSummary TrimMemoryCaches()
    {
        if (_disposed) return new MemoryTrimSummary(0, 0, 0, 0, false);

        int itemsRemoved = TrimSessionsCore(IdleSessionMemoryKeepItems, dormantOnly: false, out int sessionsTrimmed);
        int editorCleared = ClearEditorMemoryCaches(out int editorCharsReleased);
        int previewsCleared = ClearPreviewCaches(out int previewBytesReleased);
        int terminalTrimmed = TrimTerminalBuffers(TrimmedTerminalKeepLines);
        int auxiliaryCleared = ClearAuxiliaryCaches();

        int connectionsClosed = 0;
        if (_host is IAcpConnectionControlHost control)
        {
            try { connectionsClosed = Math.Max(0, control.TrimAcpConnections()); } catch { }
        }

        // 渲染层激进释放：UIHost.TrimMemory(true) 释放后端纹理/图层/字形缓存并清空解码图片保留缓存。
        int renderTrimmed = 0;
        var renderHost = _renderTrimHost;
        if (renderHost is not null)
        {
            try { if (renderHost.TrimRenderMemory(aggressive: true)) renderTrimmed = 1; } catch { }
        }

        var summary = new MemoryTrimSummary(
            sessionsTrimmed,
            itemsRemoved,
            editorCleared,
            previewsCleared,
            connectionsClosed > 0,
            connectionsClosed,
            editorCharsReleased,
            previewBytesReleased,
            terminalTrimmed,
            auxiliaryCleared,
            renderTrimmed);

        MemoryStatsRevision.Value = MemoryStatsRevision.Value + 1;
        try { GC.Collect(2, GCCollectionMode.Optimized, blocking: false, compacting: false); } catch { }

        string detail = FormatT(
            "diag.memory.trimDetail",
            summary.SessionsTrimmed,
            summary.ItemsRemoved,
            summary.EditorCachesCleared,
            summary.EditorCharsReleased,
            summary.PreviewsCleared,
            summary.PreviewBytesReleased,
            summary.ConnectionsClosed,
            summary.TerminalLinesTrimmed,
            summary.AuxiliaryCachesCleared,
            summary.RenderCachesTrimmed);
        LogDiagnostic(LogLevel.Success, "memory", T("diag.memory.trimmedTitle"), detail);
        ShowToast(
            FormatT("diag.memory.trimToast",
                summary.ItemsRemoved,
                summary.EditorCachesCleared,
                summary.PreviewsCleared,
                summary.ConnectionsClosed,
                summary.TerminalLinesTrimmed),
            "ok");
        return summary;
    }

    int ClearEditorMemoryCaches(out int charsReleased)
    {
        int cleared = 0;
        charsReleased = 0;
        var liveTabs = new HashSet<string>(StringComparer.Ordinal);
        var tabs = OpenFileTabs.Value;
        if (tabs is not null)
        {
            for (int i = 0; i < tabs.Count; i++) liveTabs.Add(tabs[i].Id);
        }
        var ids = new List<string>(_editorHistories.Keys);
        for (int i = 0; i < ids.Count; i++)
        {
            string id = ids[i];
            if (!_editorHistories.TryGetValue(id, out var history) || history is null) continue;
            if (!liveTabs.Contains(id))
            {
                charsReleased += history.TotalChars;
                _editorHistories.Remove(id);
                cleared++;
                continue;
            }
            if (history.UndoCount > 0 || history.RedoCount > 0 || history.TotalChars > 0)
            {
                charsReleased += history.TotalChars;
                history.Reset(history.Current);
                cleared++;
            }
        }
        if (_editorFindResult.Count > 0 || _editorFindResult.Matches.Count > 0)
        {
            cleared++;
        }
        _editorFindResult = EditorSearchResult.Empty;
        ClearEditorFindState();
        SyncEditorHistoryStates();
        return cleared;
    }

    int ClearPreviewCaches(out int bytesReleased)
    {
        int cleared = 0;
        bytesReleased = 0;
        string image = PreviewImageDataUrl.Value ?? string.Empty;
        int imageBytes = PreviewImageBytes.Value?.Length ?? 0;
        bool imageLoading = ImagePreviewLoading.Value;
        if (image.Length > 0 || imageBytes > 0 || imageLoading)
        {
            if (image.Length > 0 || imageBytes > 0)
            {
                bytesReleased += image.Length + imageBytes;
                cleared++;
            }
            ResetImagePreview();
        }
        var doc = PreviewDocument.Value;
        if (doc is not null)
        {
            bytesReleased += (int)Math.Min(int.MaxValue, EstimateTextBytes(doc.Title) + EstimateTextBytes(doc.Error) +
                EstimateTextBytes(doc.UnsupportedReason) + EstimateTextBytes(doc.Format) + EstimateTextBytes(doc.Path) +
                EstimateTextBytes(doc.Text) + EstimateDocumentMetaBytes(doc));
            cleared++;
            ResetDocumentPreview();
        }
        else if (DocumentPreviewLoading.Value)
        {
            ResetDocumentPreview();
        }
        return cleared;
    }

    static long EstimateDocumentMetaBytes(DocumentPreview doc)
    {
        long total = 0;
        if (doc.Metadata is not null)
        {
            for (int i = 0; i < doc.Metadata.Count; i++)
                total += EstimateTextBytes(doc.Metadata[i]);
        }
        return total;
    }

    int TrimTerminalBuffers(int keepLines)
    {
        int keep = Math.Max(0, keepLines);
        int removed = 0;
        var interactive = InteractiveTerminal.Value;
        if (interactive is not null && interactive.Count > keep)
        {
            var tail = new List<TermLine>(keep);
            for (int i = interactive.Count - keep; i < interactive.Count; i++) tail.Add(interactive[i]);
            InteractiveTerminal.Value = tail;
            removed += interactive.Count - keep;
        }
        var oneShot = Terminal.Value;
        if (oneShot is not null && oneShot.Count > keep)
        {
            var tail = new List<TermLine>(keep);
            for (int i = oneShot.Count - keep; i < oneShot.Count; i++) tail.Add(oneShot[i]);
            Terminal.Value = tail;
            removed += oneShot.Count - keep;
        }
        return removed;
    }

    int ClearAuxiliaryCaches()
    {
        int cleared = 0;

        if (!WorkspaceSearchLoading.Value &&
            (WorkspaceSearchHits.Value.Count > 0 || WorkspaceSearchRan.Value || WorkspaceSearchQuery.Value.Length > 0))
        {
            if (WorkspaceSearchHits.Value.Count > 0) cleared++;
            CancelWorkspaceSearch();
        }

        if (_ttCache.Count > 0)
        {
            cleared += _ttCache.Count;
            _ttCache.Clear();
            SnapshotsRevision.Value = SnapshotsRevision.Value + 1;
        }
        if (!TimeTravelOpen.Value && SnapshotPreview.Value is not null)
        {
            SnapshotPreview.Value = null;
            cleared++;
        }
        return cleared;
    }

    /// <summary>Dispose 时释放仅存在于内存中的编辑器 / 预览 / 搜索缓存，不触碰持久化数据。</summary>
    void ReleaseTransientMemoryOnDispose()
    {
        try
        {
            _editorHistories.Clear();
            _editorFindResult = EditorSearchResult.Empty;
            _ttCache.Clear();
        }
        catch
        {
        }
    }
}
