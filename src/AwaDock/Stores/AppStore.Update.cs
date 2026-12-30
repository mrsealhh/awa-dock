using System;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>应用内自动更新：状态、偏好持久化、后台定时检查（失败退避重试）、下载 / 校验 / 重启流程。</summary>
public sealed partial class AppStore
{
    public const string PrefUpdateAuto = "awadock.update.auto.v1";
    public const string PrefUpdateSkip = "awadock.update.skip.v1";
    public const string PrefUpdateBanner = "awadock.update.banner.v1";
    public const string ReleasesPageUrl = "https://github.com/mrsealhh/awa-dock/releases";
    public const string UpdateTransientFailureMessage = "暂时无法检查更新，将自动重试；也可前往 Releases 页面查看";

    const int UpdateMaxRetryDelayMs = 30 * 60 * 1000;

    public State<UpdateRelease?> UpdateAvailable { get; } = new((UpdateRelease?)null);
    public State<bool> UpdateChecking { get; } = new(false);
    public State<bool> UpdateDownloading { get; } = new(false);
    public State<bool> UpdateInstalling { get; } = new(false);
    public State<int> UpdateProgress { get; } = new(0);
    public State<string> UpdateReadyPath { get; } = new(string.Empty);
    public State<string> UpdateMessage { get; } = new(string.Empty);
    public State<bool> UpdateAutoCheck { get; } = new(true);
    public State<string> UpdateSkippedTag { get; } = new(string.Empty);
    public State<string> UpdateBannerDismissedTag { get; } = new(string.Empty);

    /// <summary>是否已有发现的新版本（供侧栏等轻量 UI 判断）。</summary>
    public bool UpdateHasUpdate => UpdateAvailable.Value is not null;

    /// <summary>是否显示全局更新通知横幅：存在新版本且该版本未被用户「稍后」关闭（不同 tag 自动重新显示）。</summary>
    public bool UpdateBannerVisible
    {
        get
        {
            string dismissed = UpdateBannerDismissedTag.Value ?? string.Empty;
            if (UpdateAvailable.Value is not { } rel) return false;
            return !IsBannerDismissedFor(rel, dismissed);
        }
    }

    /// <summary>当前宿主是否支持应用内下载与替换（浏览器端为 false）。</summary>
    public bool SupportsAutoUpdate => _host?.SupportsAutoUpdate ?? false;

    /// <summary>启动后延迟多久执行首次自动检查；测试可调小。</summary>
    public int UpdateAutoCheckDelayMs { get; set; } = 3000;

    /// <summary>检查失败后的首次重试延迟（之后指数退避，上限 30 分钟）；测试可调小。</summary>
    public int UpdateRetryBaseDelayMs { get; set; } = 60_000;

    /// <summary>成功检查后的周期轮询间隔（默认 4 小时）；测试可调小。</summary>
    public int UpdateAutoPollIntervalMs { get; set; } = 4 * 60 * 60 * 1000;

    readonly CancellationTokenSource _updateLifetimeCts = new();
    CancellationTokenSource? _updateAutoCts;
    int _updateCheckGate;
    int _updateDownloadGate;
    int _updateInstallGate;
    string _updateReadyVersion = string.Empty;
    string _updateAnnouncedVersion = string.Empty;

    enum UpdateCheckOutcome
    {
        Success,
        Busy,
        TransientFailure,
        Failed,
        Unsupported,
        Cancelled,
    }

    void InitUpdatePreferences(PreferencesStore? prefs)
    {
        UpdateAutoCheck.Value = prefs?.GetBool(PrefUpdateAuto, true) ?? true;
        UpdateSkippedTag.Value = prefs?.GetString(PrefUpdateSkip, string.Empty) ?? string.Empty;
        if (UpdateSkippedTag.Value is null) UpdateSkippedTag.Value = string.Empty;
        UpdateBannerDismissedTag.Value = prefs?.GetString(PrefUpdateBanner, string.Empty) ?? string.Empty;
        if (UpdateBannerDismissedTag.Value is null) UpdateBannerDismissedTag.Value = string.Empty;
    }

    void SaveUpdatePreferences(PreferencesStore prefs)
    {
        prefs.SetBool(PrefUpdateAuto, UpdateAutoCheck.Value);
        prefs.SetString(PrefUpdateSkip, UpdateSkippedTag.Value);
        prefs.SetString(PrefUpdateBanner, UpdateBannerDismissedTag.Value);
    }

    static string ReleaseTagFor(UpdateRelease rel)
    {
        string tag = (rel.TagName ?? string.Empty).Trim();
        if (tag.Length > 0) return tag;
        string version = UpdateLogic.NormalizeVersion(rel.Version);
        return version.Length > 0 ? "v" + version : string.Empty;
    }

    static string ReleaseVersionFor(UpdateRelease rel) =>
        string.IsNullOrWhiteSpace(rel.Version) ? UpdateLogic.NormalizeVersion(rel.TagName) : rel.Version;

    bool IsBannerDismissedFor(UpdateRelease rel, string dismissed)
    {
        if (string.IsNullOrWhiteSpace(dismissed)) return false;
        string tag = ReleaseTagFor(rel);
        if (tag.Length > 0 && string.Equals(dismissed.Trim(), tag, StringComparison.OrdinalIgnoreCase)) return true;
        string version = ReleaseVersionFor(rel);
        string dismissedVersion = UpdateLogic.NormalizeVersion(dismissed);
        return version.Length > 0 && dismissedVersion.Length > 0 &&
            string.Equals(version, dismissedVersion, StringComparison.OrdinalIgnoreCase);
    }

    void ScheduleStartupUpdateCheck()
    {
        if (_disposed || _host is null) return;
        // --fresh 启动时宿主不挂载偏好（_prefs 为空），不自动启动后台检查循环。
        if (_prefs is null) return;
        if (!_host.SupportsAutoUpdate || !UpdateAutoCheck.Value) return;
        CancelAutoUpdateLoop();
        if (_updateLifetimeCts.IsCancellationRequested) return;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_updateLifetimeCts.Token);
        _updateAutoCts = cts;
        _ = RunAutoUpdateLoopAsync(cts);
    }

    void CancelAutoUpdateLoop()
    {
        var cts = Interlocked.Exchange(ref _updateAutoCts, null);
        if (cts is null) return;
        try { cts.Cancel(); } catch { }
        // 循环自身在 finally 中释放 CTS。
    }

    async Task RunAutoUpdateLoopAsync(CancellationTokenSource cts)
    {
        CancellationToken ct = cts.Token;
        try
        {
            int startupDelay = Math.Max(0, UpdateAutoCheckDelayMs);
            if (startupDelay > 0) await Task.Delay(startupDelay, ct).ConfigureAwait(false);

            int baseRetry = Math.Max(1, UpdateRetryBaseDelayMs);
            int retryDelay = baseRetry;

            while (!ct.IsCancellationRequested && !_disposed && UpdateAutoCheck.Value)
            {
                UpdateCheckOutcome outcome;
                try
                {
                    outcome = await RunUpdateCheckAsync(false).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    outcome = UpdateCheckOutcome.Failed;
                }

                if (ct.IsCancellationRequested || _disposed || !UpdateAutoCheck.Value) break;

                int nextDelay;
                switch (outcome)
                {
                    case UpdateCheckOutcome.Success:
                        retryDelay = baseRetry;
                        nextDelay = Math.Max(1, UpdateAutoPollIntervalMs);
                        break;
                    case UpdateCheckOutcome.Busy:
                        // 手动检查正在进行时后台 tick 优雅跳过，不当作失败累计退避。
                        nextDelay = baseRetry;
                        break;
                    case UpdateCheckOutcome.TransientFailure:
                    case UpdateCheckOutcome.Failed:
                        nextDelay = retryDelay;
                        retryDelay = (int)Math.Min((long)retryDelay * 2L, UpdateMaxRetryDelayMs);
                        break;
                    default:
                        return;
                }
                await Task.Delay(nextDelay, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 取消 / 关闭 / 释放时安静退出。
        }
        catch
        {
            // 后台自动检查循环永不向调用方抛出未观察异常。
        }
        finally
        {
            if (ReferenceEquals(_updateAutoCts, cts)) _updateAutoCts = null;
            try { cts.Dispose(); } catch { }
        }
    }

    void CancelUpdateTasks()
    {
        CancelAutoUpdateLoop();
        try { _updateLifetimeCts.Cancel(); } catch { }
    }

    // ---------------------------------------------------------------- actions

    public async Task CheckForUpdatesAsync(bool manual = false)
    {
        await RunUpdateCheckAsync(manual).ConfigureAwait(false);
    }

    async Task<UpdateCheckOutcome> RunUpdateCheckAsync(bool manual)
    {
        if (_disposed) return UpdateCheckOutcome.Cancelled;
        if (_host is null)
        {
            UpdateMessage.Value = "当前宿主未初始化";
            return UpdateCheckOutcome.Unsupported;
        }
        if (!_host.SupportsAutoUpdate)
        {
            UpdateMessage.Value = DemoHostServices.AutoUpdateUnsupportedMessage;
            UpdateAvailable.Value = null;
            if (manual) ShowToast(UpdateMessage.Value, "info");
            return UpdateCheckOutcome.Unsupported;
        }
        if (Interlocked.CompareExchange(ref _updateCheckGate, 1, 0) != 0)
            return UpdateCheckOutcome.Busy;
        if (UpdateDownloading.Value || UpdateInstalling.Value)
        {
            if (manual) ShowToast("正在下载更新，请稍候", "info");
            Interlocked.Exchange(ref _updateCheckGate, 0);
            return UpdateCheckOutcome.Busy;
        }

        try
        {
            UpdateChecking.Value = true;
            if (manual) UpdateMessage.Value = "正在检查更新…";
            var result = await _host.CheckForUpdatesAsync(AppVersion, _updateLifetimeCts.Token).ConfigureAwait(false);
            if (_disposed) return UpdateCheckOutcome.Cancelled;

            if (!result.Supported)
            {
                UpdateAvailable.Value = null;
                UpdateMessage.Value = string.IsNullOrWhiteSpace(result.Message) ? DemoHostServices.AutoUpdateUnsupportedMessage : result.Message;
                if (manual) ShowToast(UpdateMessage.Value, "info");
                return UpdateCheckOutcome.Unsupported;
            }

            if (result.HasUpdate && result.Release is { } rel)
            {
                string version = ReleaseVersionFor(rel);
                bool skipped = IsSkippedRelease(rel);
                if (!manual && skipped)
                {
                    // 自动检查时跳过用户已忽略的版本，不提示、不打扰。
                    UpdateAvailable.Value = null;
                    _updateAnnouncedVersion = string.Empty;
                    UpdateMessage.Value = "已跳过 v" + version;
                    return UpdateCheckOutcome.Success;
                }

                UpdateAvailable.Value = rel;
                bool versionChanged = !string.Equals(_updateReadyVersion, version, StringComparison.OrdinalIgnoreCase);
                if (versionChanged)
                {
                    UpdateReadyPath.Value = string.Empty;
                    _updateReadyVersion = string.Empty;
                    UpdateProgress.Value = 0;
                }
                bool shouldAnnounce = !string.Equals(_updateAnnouncedVersion, version, StringComparison.OrdinalIgnoreCase);
                UpdateMessage.Value = "发现新版本 v" + version;
                if (shouldAnnounce || manual) ShowToast("发现新版本 v" + version, "info");
                _updateAnnouncedVersion = version;
                return UpdateCheckOutcome.Success;
            }

            if (IsFailedCheckResult(result))
            {
                // 失败时保留已发现的 UpdateAvailable，只更新提示，等待自动重试。
                string failureMessage = string.IsNullOrWhiteSpace(result.Message) ? UpdateTransientFailureMessage : result.Message;
                UpdateMessage.Value = failureMessage;
                if (manual) ShowToast(failureMessage, "warn");
                return UpdateCheckOutcome.TransientFailure;
            }

            UpdateAvailable.Value = null;
            _updateAnnouncedVersion = string.Empty;
            string upToDate = string.IsNullOrWhiteSpace(result.Message) ? "已是最新版本" : result.Message;
            UpdateMessage.Value = upToDate;
            if (manual) ShowToast("已是最新版本", "ok");
            return UpdateCheckOutcome.Success;
        }
        catch (OperationCanceledException)
        {
            if (!_disposed) UpdateMessage.Value = "已取消检查更新";
            return UpdateCheckOutcome.Cancelled;
        }
        catch (Exception ex)
        {
            if (_disposed) return UpdateCheckOutcome.Cancelled;
            string failureMessage = "检查更新失败：" + ex.Message;
            UpdateMessage.Value = failureMessage;
            if (manual) ShowToast(failureMessage, "warn");
            return UpdateCheckOutcome.Failed;
        }
        finally
        {
            UpdateChecking.Value = false;
            Interlocked.Exchange(ref _updateCheckGate, 0);
        }
    }

    static bool IsFailedCheckResult(UpdateCheckResult result)
    {
        if (result.TransientFailure) return true;
        if (result.HasUpdate) return true; // HasUpdate=true 却没有 Release 视为异常失败。
        if (result.Release is not null) return false;
        if (string.IsNullOrWhiteSpace(result.Message)) return false;
        return !string.Equals(result.Message.Trim(), "已是最新版本", StringComparison.Ordinal);
    }

    bool IsSkippedRelease(UpdateRelease rel)
    {
        string skipped = UpdateSkippedTag.Value ?? string.Empty;
        if (skipped.Length == 0) return false;
        string skippedNorm = UpdateLogic.NormalizeVersion(skipped);
        string relTag = rel.TagName ?? string.Empty;
        string relVer = ReleaseVersionFor(rel);
        return string.Equals(skipped, relTag, StringComparison.OrdinalIgnoreCase)
            || string.Equals(UpdateLogic.NormalizeVersion(skipped), relVer, StringComparison.OrdinalIgnoreCase)
            || (relVer.Length > 0 && string.Equals(skippedNorm, relVer, StringComparison.OrdinalIgnoreCase));
    }

    public void DismissUpdateBanner()
    {
        var rel = UpdateAvailable.Value;
        if (rel is null) return;
        string tag = ReleaseTagFor(rel);
        if (tag.Length == 0) return;
        UpdateBannerDismissedTag.Value = tag;
        if (_prefs is not null)
        {
            try
            {
                _prefs.SetString(PrefUpdateBanner, tag);
                _prefs.Flush();
            }
            catch
            {
            }
        }
    }

    public void ShowUpdateBanner()
    {
        UpdateBannerDismissedTag.Value = string.Empty;
        if (_prefs is not null)
        {
            try
            {
                _prefs.SetString(PrefUpdateBanner, string.Empty);
                _prefs.Flush();
            }
            catch
            {
            }
        }
    }

    public async Task DownloadUpdateAsync()
    {
        var rel = UpdateAvailable.Value;
        if (rel is null || _disposed) return;
        if (_host is null) return;
        if (!_host.SupportsAutoUpdate)
        {
            UpdateMessage.Value = DemoHostServices.AutoUpdateUnsupportedMessage;
            return;
        }
        if (Interlocked.CompareExchange(ref _updateDownloadGate, 1, 0) != 0) return;

        try
        {
            UpdateDownloading.Value = true;
            UpdateProgress.Value = 0;
            UpdateReadyPath.Value = string.Empty;
            _updateReadyVersion = string.Empty;
            string version = ReleaseVersionFor(rel);
            UpdateMessage.Value = "正在下载更新 v" + version + "…";

            var result = await _host.DownloadUpdateAsync(rel, p =>
            {
                if (_disposed) return;
                int pct = Math.Clamp(p.Percent, 0, 100);
                UpdateProgress.Value = pct;
                if (!string.IsNullOrEmpty(p.Phase) && p.Phase.Contains("校验", StringComparison.Ordinal))
                    UpdateMessage.Value = "正在校验 SHA-256…";
                else
                    UpdateMessage.Value = "正在下载更新 v" + version + "… " + pct + "%";
            }, _updateLifetimeCts.Token).ConfigureAwait(false);
            if (_disposed) return;

            if (result.Ok && !string.IsNullOrWhiteSpace(result.FilePath))
            {
                UpdateProgress.Value = 100;
                UpdateReadyPath.Value = result.FilePath;
                _updateReadyVersion = version;
                UpdateMessage.Value = string.IsNullOrWhiteSpace(result.Message) ? "已下载并校验 SHA-256" : result.Message;
                ShowToast("更新已下载并校验完成", "ok");
            }
            else
            {
                UpdateReadyPath.Value = string.Empty;
                UpdateMessage.Value = string.IsNullOrWhiteSpace(result.Message) ? "下载更新失败" : result.Message;
                ShowToast(UpdateMessage.Value, "warn");
            }
        }
        catch (OperationCanceledException)
        {
            if (!_disposed)
            {
                UpdateReadyPath.Value = string.Empty;
                UpdateMessage.Value = "已取消下载更新";
            }
        }
        catch (Exception ex)
        {
            if (_disposed) return;
            UpdateReadyPath.Value = string.Empty;
            UpdateMessage.Value = "下载更新失败：" + ex.Message;
            ShowToast(UpdateMessage.Value, "warn");
        }
        finally
        {
            UpdateDownloading.Value = false;
            UpdateInstalling.Value = false;
            Interlocked.Exchange(ref _updateDownloadGate, 0);
        }
    }

    /// <summary>一键更新：自动下载、校验、退出并重启安装；已在下载中或正在安装时安全跳过。</summary>
    public async Task UpdateAndRestartAsync()
    {
        if (_disposed) return;
        if (UpdateInstalling.Value) return;
        if (UpdateReadyPath.Value.Length == 0)
        {
            await DownloadUpdateAsync().ConfigureAwait(false);
            if (_disposed) return;
        }
        if (UpdateReadyPath.Value.Length == 0)
        {
            if (UpdateMessage.Value.Length == 0)
                UpdateMessage.Value = "下载更新失败，未执行安装";
            return;
        }
        await InstallUpdateAsync().ConfigureAwait(false);
    }

    public async Task InstallUpdateAsync()
    {
        string path = UpdateReadyPath.Value;
        if (string.IsNullOrWhiteSpace(path) || _disposed) return;
        if (_host is null || !_host.SupportsAutoUpdate)
        {
            UpdateMessage.Value = DemoHostServices.AutoUpdateUnsupportedMessage;
            return;
        }
        if (Interlocked.CompareExchange(ref _updateInstallGate, 1, 0) != 0) return;

        UpdateInstalling.Value = true;
        try
        {
            UpdateMessage.Value = "正在准备重启并应用更新…";
            try { FlushSessions(); } catch { }
            try { SavePrefs(); } catch { }

            bool started = await _host.ApplyUpdateAndRestartAsync(path, CancellationToken.None).ConfigureAwait(false);
            if (started)
            {
                UpdateMessage.Value = "正在退出并安装更新…";
                ShowToast("正在退出并应用更新", "info");
                _host.ExitForRestart();
            }
            else
            {
                UpdateMessage.Value = "无法启动更新助手，请前往 Releases 手动下载安装";
                ShowToast(UpdateMessage.Value, "warn");
            }
        }
        catch (Exception ex)
        {
            UpdateMessage.Value = "应用更新失败：" + ex.Message;
            ShowToast(UpdateMessage.Value, "warn");
        }
        finally
        {
            UpdateInstalling.Value = false;
            Interlocked.Exchange(ref _updateInstallGate, 0);
        }
    }

    public void SkipUpdateVersion()
    {
        var rel = UpdateAvailable.Value;
        if (rel is null) return;
        string tag = ReleaseTagFor(rel);
        if (tag.Length == 0) return;
        UpdateSkippedTag.Value = tag;
        if (_prefs is not null)
        {
            try
            {
                _prefs.SetString(PrefUpdateSkip, tag);
                _prefs.Flush();
            }
            catch
            {
            }
        }
        UpdateAvailable.Value = null;
        UpdateReadyPath.Value = string.Empty;
        _updateReadyVersion = string.Empty;
        _updateAnnouncedVersion = string.Empty;
        UpdateProgress.Value = 0;
        UpdateMessage.Value = "已跳过 " + tag;
        ShowToast("已跳过 " + tag + "，不再自动提示", "info");
    }

    public void ClearSkippedVersion()
    {
        UpdateSkippedTag.Value = string.Empty;
        if (_prefs is not null)
        {
            try
            {
                _prefs.SetString(PrefUpdateSkip, string.Empty);
                _prefs.Flush();
            }
            catch
            {
            }
        }
    }

    public void RecheckUpdateAfterSkip()
    {
        ClearSkippedVersion();
        UpdateMessage.Value = string.Empty;
        _ = CheckForUpdatesAsync(true);
    }

    public void SetUpdateAutoCheck(bool enabled)
    {
        UpdateAutoCheck.Value = enabled;
        if (_prefs is not null)
        {
            try
            {
                _prefs.SetBool(PrefUpdateAuto, enabled);
                _prefs.Flush();
            }
            catch
            {
            }
        }
        if (enabled)
        {
            if (!_disposed && _host is not null && _host.SupportsAutoUpdate)
                ScheduleStartupUpdateCheck();
        }
        else
        {
            CancelAutoUpdateLoop();
        }
    }

    public void ToggleUpdateAutoCheck()
    {
        bool next = !UpdateAutoCheck.Value;
        SetUpdateAutoCheck(next);
        ShowToast(next ? "已开启后台自动检查更新" : "已关闭后台自动检查更新", "info");
    }

    public void OpenReleasePage()
    {
        string url = UpdateAvailable.Value?.HtmlUrl is { Length: > 0 } html ? html : ReleasesPageUrl;
        OpenLink(url);
    }
}
