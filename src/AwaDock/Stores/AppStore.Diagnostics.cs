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
        string message = d.Length > 0 ? d : (ok ? T("files.diag.saved") : T("files.diag.failed"));
        if (p.Length > 0 && !message.Contains(p, StringComparison.Ordinal)) message = message + " · " + p;
        LogDiagnostic(ok ? LogLevel.Success : LogLevel.Warn, "files", ok ? T("files.diag.savedTitle") : T("files.diag.failedTitle"), message);
    }

    void RecordPermissionRequest(ChatSession s, AgentPermissionRequest req)
    {
        string title = string.IsNullOrWhiteSpace(req.Title) ? T("diag.record.toolCall") : req.Title.Trim();
        string kind = (req.Kind ?? string.Empty).Trim();
        string detail = (req.Detail ?? string.Empty).Trim();
        if (kind.Length > 0 && detail.Length > 0) detail = kind + " · " + detail;
        else if (detail.Length == 0) detail = kind;
        LogDiagnostic(LogLevel.Info, "agent", FormatT("diag.record.waitAuth", title), detail, s.Id);
    }

    void RecordTurnOutcome(ChatSession s, bool sawError, bool cancelled, string errorText, double elapsedMs, string prompt)
    {
        string title = string.IsNullOrWhiteSpace(s.Title.Value) ? T("diag.record.newSession") : s.Title.Value.Trim();
        if (cancelled)
        {
            LogDiagnostic(LogLevel.Info, "agent", FormatT("diag.record.stopped", title), T("diag.record.stoppedDetail"), s.Id);
            return;
        }
        if (sawError || s.Status.Value == SessionStatus.Error || !string.IsNullOrWhiteSpace(errorText))
        {
            string error = !string.IsNullOrWhiteSpace(errorText) ? errorText : T("diag.record.backendError");
            string clipped = DiagnosticLog.Clip(error, 280);
            LogDiagnostic(LogLevel.Error, "agent", FormatT("diag.record.turnFailed", title),
                clipped + " · " + FormatT("diag.record.elapsed", AppStore.FmtDuration(elapsedMs)), s.Id);
            _ = NotifyAsync(T("diag.notify.turnFail.title"), title + "：" + DiagnosticLog.Clip(clipped, 90), s.Id);
            return;
        }
        string preview = LastAssistantPreview(s);
        string detail = (preview.Length > 0 ? preview + " · " : string.Empty) + FormatT("diag.record.elapsed", AppStore.FmtDuration(elapsedMs));
        LogDiagnostic(LogLevel.Success, "agent", FormatT("diag.record.turnDone", title), detail, s.Id);
        _ = NotifyAsync(T("diag.notify.turnDone.title"),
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
        if (ok) ShowToast(T("diag.copy.ok"), "ok");
        else ShowToast(T("diag.copy.fail"), "warn");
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
        SupportsNotifications ? T("diag.host.supports") : T("diag.host.unsupported");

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
                enabled ? T("diag.notify.on.title") : T("diag.notify.off.title"),
                enabled ? T("diag.notify.on.detail") : T("diag.notify.off.detail"));
        }
    }

    /// <summary>
    /// 发送系统通知：关闭 / 宿主不支持 / 发送失败都会写入诊断日志，绝不抛出异常。
    /// 调用方可以 await，也可以 fire-and-forget。
    /// </summary>
    public async Task<NotificationResult> NotifyAsync(string title, string body, string? sessionId = null)
    {
        string t = (title ?? string.Empty).Trim();
        if (t.Length == 0) t = T("diag.notify.defaultTitle");
        string b = (body ?? string.Empty).Trim();
        string sid = sessionId ?? string.Empty;
        string summary = b.Length > 0 ? t + "：" + DiagnosticLog.Clip(b, 160) : t;

        if (!NotificationsEnabled.Value)
        {
            LogDiagnostic(LogLevel.Info, "notify", T("diag.notify.skipped"), T("diag.notify.offReason") + " · " + summary, sid);
            return new NotificationResult(false, T("diag.notify.offReason"));
        }
        if (_host is not INotificationHost nh || !nh.SupportsNotifications)
        {
            LogDiagnostic(LogLevel.Info, "notify", T("diag.notify.skipped"), T("diag.notify.unsupportedReason") + " · " + summary, sid);
            return new NotificationResult(false, T("diag.notify.unsupportedReason"));
        }
        try
        {
            var result = await nh.NotifyAsync(t, b, CancellationToken.None).ConfigureAwait(false);
            if (result is null)
            {
                LogDiagnostic(LogLevel.Warn, "notify", T("diag.notify.failed"), T("diag.notify.noResultDetail") + " · " + summary, sid);
                return new NotificationResult(false, T("diag.notify.noResult"));
            }
            if (result.Ok)
            {
                LogDiagnostic(LogLevel.Success, "notify", T("diag.notify.sent"), summary, sid);
            }
            else
            {
                string reason = string.IsNullOrWhiteSpace(result.Message) ? T("diag.notify.hostFail") : result.Message.Trim();
                LogDiagnostic(LogLevel.Warn, "notify", T("diag.notify.failed"), reason + " · " + summary, sid);
            }
            return result;
        }
        catch (Exception ex)
        {
            string message = string.IsNullOrWhiteSpace(ex.Message) ? T("files.err.unknown") : DiagnosticLog.Clip(ex.Message, 200);
            LogDiagnostic(LogLevel.Warn, "notify", T("diag.notify.failed"), message + " · " + summary, sid);
            return new NotificationResult(false, message);
        }
    }
}
