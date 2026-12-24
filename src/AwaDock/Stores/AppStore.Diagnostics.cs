using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwaDock.Stores;

public sealed partial class AppStore
{
    // ---------------------------------------------------------------- diagnostics state

    public const string NotificationsPreferenceKey = "awadock.notify.enabled.v1";
    public const string TerminalTabTerminal = "terminal";
    public const string TerminalTabDiagnostics = "diagnostics";

    public State<IReadOnlyList<DiagnosticEntry>> DiagnosticEntries { get; } = new(Array.Empty<DiagnosticEntry>());
    public State<LogLevel?> DiagnosticsFilterLevel { get; } = new((LogLevel?)null);
    public State<string> DiagnosticsSearch { get; } = new(string.Empty);
    public State<bool> NotificationsEnabled { get; } = new(true);
    public State<string> TerminalTab { get; } = new(TerminalTabTerminal);
    public State<string> DiagnosticsPreviewFormat { get; } = new("markdown");
    public State<string> DiagnosticsPreviewText { get; } = new(string.Empty);
    public State<bool> DiagnosticsCopied { get; } = new(false);

    long _diagSeq;
    bool _diagnosticsDefaultsLoaded;

    /// <summary>从偏好读取通知开关；多次调用只生效一次，无偏好时保持默认开启。</summary>
    public void InitializeDiagnosticsDefaults(PreferencesStore? prefs = null)
    {
        prefs ??= _prefs;
        if (prefs is null || _diagnosticsDefaultsLoaded) return;
        _diagnosticsDefaultsLoaded = true;
        try
        {
            NotificationsEnabled.Value = prefs.GetBool(NotificationsPreferenceKey, true);
        }
        catch
        {
            NotificationsEnabled.Value = true;
        }
    }

    // ---------------------------------------------------------------- logging core

    /// <summary>追加一条诊断日志（线程安全，环形缓冲最多保留 500 条）。</summary>
    public DiagnosticEntry LogDiagnostic(LogLevel level, string source, string title, string detail = "", string sessionId = "")
    {
        long id = Interlocked.Increment(ref _diagSeq);
        var entry = DiagnosticLog.Create(id, level, source, title, detail, sessionId, Workspace.Value);
        if (_disposed) return entry;
        try
        {
            DiagnosticEntries.Update(list => DiagnosticLog.Append(list, entry, DiagnosticLog.DefaultCapacity));
        }
        catch
        {
            // 状态更新失败不应影响业务操作
        }
        return entry;
    }

    /// <summary>把 ShowToast 的提示同步记入诊断日志（ok→成功、warn→警告、err→错误、其余→信息）。</summary>
    void RecordToastDiagnostic(string? text, string? kind)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        LogLevel level = (kind ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "ok" or "success" => LogLevel.Success,
            "warn" or "warning" => LogLevel.Warn,
            "err" or "error" => LogLevel.Error,
            _ => LogLevel.Info,
        };
        LogDiagnostic(level, "toast", text!.Trim());
    }

    /// <summary>记录文件保存结果（source = files）。</summary>
    void RecordFileSaveDiagnostic(bool ok, string? path, string? detail)
    {
        string p = (path ?? string.Empty).Trim();
        string d = (detail ?? string.Empty).Trim();
        string message = d.Length > 0 ? d : (ok ? "已保存" : "保存失败");
        if (p.Length > 0 && !message.Contains(p, StringComparison.Ordinal)) message = message + " · " + p;
        LogDiagnostic(ok ? LogLevel.Success : LogLevel.Warn, "files", ok ? "文件已保存" : "文件保存失败", message);
    }

    void RecordPermissionRequest(ChatSession s, AgentPermissionRequest req)
    {
        string title = string.IsNullOrWhiteSpace(req.Title) ? "工具调用" : req.Title.Trim();
        string kind = (req.Kind ?? string.Empty).Trim();
        string detail = (req.Detail ?? string.Empty).Trim();
        if (kind.Length > 0 && detail.Length > 0) detail = kind + " · " + detail;
        else if (detail.Length == 0) detail = kind;
        LogDiagnostic(LogLevel.Info, "agent", "等待授权：" + title, detail, s.Id);
    }

    void RecordTurnOutcome(ChatSession s, bool sawError, bool cancelled, string errorText, double elapsedMs, string prompt)
    {
        string title = string.IsNullOrWhiteSpace(s.Title.Value) ? "新会话" : s.Title.Value.Trim();
        if (cancelled)
        {
            LogDiagnostic(LogLevel.Info, "agent", "已停止：" + title, "本轮生成已手动停止", s.Id);
            return;
        }
        if (sawError || s.Status.Value == SessionStatus.Error || !string.IsNullOrWhiteSpace(errorText))
        {
            string error = !string.IsNullOrWhiteSpace(errorText) ? errorText : "后端返回错误";
            string clipped = DiagnosticLog.Clip(error, 280);
            LogDiagnostic(LogLevel.Error, "agent", "回合失败：" + title,
                clipped + " · 耗时 " + AppStore.FmtDuration(elapsedMs), s.Id);
            _ = NotifyAsync("AwaDock · 回合失败", title + "：" + DiagnosticLog.Clip(clipped, 90), s.Id);
            return;
        }
        string preview = LastAssistantPreview(s);
        string detail = (preview.Length > 0 ? preview + " · " : string.Empty) + "耗时 " + AppStore.FmtDuration(elapsedMs);
        LogDiagnostic(LogLevel.Success, "agent", "回合完成：" + title, detail, s.Id);
        _ = NotifyAsync("AwaDock · 回合完成",
            title + (preview.Length > 0 ? "：" + DiagnosticLog.Clip(preview, 90) : string.Empty), s.Id);
    }

    string LastAssistantPreview(ChatSession s)
    {
        var items = s.Items.Value;
        for (int i = items.Count - 1; i >= 0; i--)
        {
            var it = items[i];
            if (it is null) continue;
            if (it.Kind == ItemKind.Assistant && !string.IsNullOrWhiteSpace(it.Text))
                return DiagnosticLog.Clip(it.Text, 120);
        }
        return string.Empty;
    }

    // ---------------------------------------------------------------- filters / previews / clearing

    public void SetDiagnosticsFilter(LogLevel? level) => DiagnosticsFilterLevel.Value = level;

    public void SetDiagnosticsSearch(string? query) => DiagnosticsSearch.Value = query ?? string.Empty;

    public IReadOnlyList<DiagnosticEntry> VisibleDiagnostics() =>
        DiagnosticLog.Filter(DiagnosticEntries.Value, DiagnosticsFilterLevel.Value, null, DiagnosticsSearch.Value, newestFirst: true);

    public DiagnosticCounts DiagnosticCounts() => DiagnosticLog.CountByLevel(DiagnosticEntries.Value);

    public void RefreshDiagnosticsView()
    {
        if (_disposed) return;
        DiagnosticEntries.Value = DiagnosticLog.Snapshot(DiagnosticEntries.Value, DiagnosticLog.DefaultCapacity);
    }

    public void ClearDiagnostics()
    {
        DiagnosticEntries.Value = Array.Empty<DiagnosticEntry>();
        DiagnosticsFilterLevel.Value = null;
        DiagnosticsSearch.Value = string.Empty;
        CloseDiagnosticsPreview();
    }

    public DiagnosticExportMeta BuildDiagnosticExportMeta()
    {
        string os;
        try { os = System.Runtime.InteropServices.RuntimeInformation.OSDescription ?? string.Empty; }
        catch { os = string.Empty; }
        return new DiagnosticExportMeta(
            AppVersion,
            string.IsNullOrWhiteSpace(PlatformLabel) ? "Desktop" : PlatformLabel,
            HostName,
            os,
            Workspace.Value,
            DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
    }

    public string ExportDiagnosticsMarkdown() =>
        DiagnosticLog.ExportMarkdown(DiagnosticEntries.Value, BuildDiagnosticExportMeta());

    public string ExportDiagnosticsJson() =>
        DiagnosticLog.ExportJson(DiagnosticEntries.Value, BuildDiagnosticExportMeta());

    public void ShowDiagnosticsPreview(string? format)
    {
        bool json = string.Equals(format, "json", StringComparison.OrdinalIgnoreCase);
        DiagnosticsPreviewFormat.Value = json ? "json" : "markdown";
        DiagnosticsPreviewText.Value = json ? ExportDiagnosticsJson() : ExportDiagnosticsMarkdown();
        DiagnosticsCopied.Value = false;
    }

    public void CloseDiagnosticsPreview()
    {
        DiagnosticsPreviewText.Value = string.Empty;
        DiagnosticsCopied.Value = false;
    }

    public void MarkDiagnosticsCopied(bool ok)
    {
        DiagnosticsCopied.Value = ok;
        if (ok) ShowToast("已复制导出内容到剪贴板", "ok");
        else ShowToast("无法访问剪贴板，请手动选择文本复制", "warn");
    }

    // ---------------------------------------------------------------- terminal / diagnostics tab

    public void SetTerminalTab(string? tab)
    {
        TerminalTab.Value = string.Equals(tab, TerminalTabDiagnostics, StringComparison.OrdinalIgnoreCase)
            ? TerminalTabDiagnostics
            : TerminalTabTerminal;
    }

    public void ShowTerminalPanel()
    {
        TerminalTab.Value = TerminalTabTerminal;
        BottomOpen.Value = true;
    }

    public void OpenDiagnosticsPanel()
    {
        TerminalTab.Value = TerminalTabDiagnostics;
        BottomOpen.Value = true;
    }

    // ---------------------------------------------------------------- notifications

    public bool SupportsNotifications => _host is INotificationHost h && h.SupportsNotifications;

    public string NotificationHostNote =>
        SupportsNotifications ? "当前宿主支持系统通知" : "当前宿主不支持系统通知（仅记录日志）";

    public void ToggleNotifications() => SetNotificationsEnabled(!NotificationsEnabled.Value);

    public void SetNotifications(bool enabled) => SetNotificationsEnabled(enabled);

    public void SetNotificationsEnabled(bool enabled)
    {
        InitializeDiagnosticsDefaults();
        bool changed = NotificationsEnabled.Value != enabled;
        NotificationsEnabled.Value = enabled;
        if (_prefs is not null && !_disposed)
        {
            try { _prefs.SetBool(NotificationsPreferenceKey, enabled); } catch { }
        }
        if (changed)
        {
            LogDiagnostic(LogLevel.Info, "notify",
                enabled ? "系统通知已开启" : "系统通知已关闭",
                enabled ? "后续回合完成或失败时将尝试发送系统通知" : "后续不再发送系统通知");
        }
    }

    /// <summary>
    /// 发送系统通知：关闭 / 宿主不支持 / 发送失败都会写入诊断日志，绝不抛出异常。
    /// 调用方可以 await，也可以 fire-and-forget。
    /// </summary>
    public async Task<NotificationResult> NotifyAsync(string title, string body, string? sessionId = null)
    {
        string t = (title ?? string.Empty).Trim();
        if (t.Length == 0) t = "AwaDock 通知";
        string b = (body ?? string.Empty).Trim();
        string sid = sessionId ?? string.Empty;
        string summary = b.Length > 0 ? t + "：" + DiagnosticLog.Clip(b, 160) : t;

        if (!NotificationsEnabled.Value)
        {
            LogDiagnostic(LogLevel.Info, "notify", "通知已跳过", "系统通知已关闭 · " + summary, sid);
            return new NotificationResult(false, "系统通知已关闭");
        }
        if (_host is not INotificationHost nh || !nh.SupportsNotifications)
        {
            LogDiagnostic(LogLevel.Info, "notify", "通知已跳过", "当前宿主不支持系统通知 · " + summary, sid);
            return new NotificationResult(false, "当前宿主不支持系统通知");
        }
        try
        {
            var result = await nh.NotifyAsync(t, b, CancellationToken.None).ConfigureAwait(false);
            if (result is null)
            {
                LogDiagnostic(LogLevel.Warn, "notify", "通知发送失败", "宿主未返回结果 · " + summary, sid);
                return new NotificationResult(false, "宿主未返回通知结果");
            }
            if (result.Ok)
            {
                LogDiagnostic(LogLevel.Success, "notify", "通知已发送", summary, sid);
            }
            else
            {
                string reason = string.IsNullOrWhiteSpace(result.Message) ? "宿主返回失败" : result.Message.Trim();
                LogDiagnostic(LogLevel.Warn, "notify", "通知发送失败", reason + " · " + summary, sid);
            }
            return result;
        }
        catch (Exception ex)
        {
            string message = string.IsNullOrWhiteSpace(ex.Message) ? "未知错误" : DiagnosticLog.Clip(ex.Message, 200);
            LogDiagnostic(LogLevel.Warn, "notify", "通知发送失败", message + " · " + summary, sid);
            return new NotificationResult(false, message);
        }
    }
}
