using System;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>应用内自动更新：状态、偏好持久化、启动延迟检查、下载 / 校验 / 重启流程。</summary>
public sealed partial class AppStore
{
    public const string PrefUpdateAuto = "awadock.update.auto.v1";
    public const string PrefUpdateSkip = "awadock.update.skip.v1";
    public const string ReleasesPageUrl = "https://github.com/mrsealhh/awa-dock/releases";

    public State<UpdateRelease?> UpdateAvailable { get; } = new((UpdateRelease?)null);
    public State<bool> UpdateChecking { get; } = new(false);
    public State<bool> UpdateDownloading { get; } = new(false);
    public State<bool> UpdateInstalling { get; } = new(false);
    public State<int> UpdateProgress { get; } = new(0);
    public State<string> UpdateReadyPath { get; } = new(string.Empty);
    public State<string> UpdateMessage { get; } = new(string.Empty);
    public State<bool> UpdateAutoCheck { get; } = new(true);
    public State<string> UpdateSkippedTag { get; } = new(string.Empty);

    /// <summary>是否已有发现的新版本（供侧栏等轻量 UI 判断）。</summary>
    public bool UpdateHasUpdate => UpdateAvailable.Value is not null;

    /// <summary>当前宿主是否支持应用内下载与替换（浏览器端为 false）。</summary>
    public bool SupportsAutoUpdate => _host?.SupportsAutoUpdate ?? false;

    /// <summary>启动后延迟多久执行自动检查；测试可调小。</summary>
    public int UpdateAutoCheckDelayMs { get; set; } = 3000;

    readonly CancellationTokenSource _updateLifetimeCts = new();
    CancellationTokenSource? _updateAutoCts;
    int _updateCheckGate;
    int _updateDownloadGate;
    int _updateInstallGate;
    string _updateReadyVersion = string.Empty;

    void InitUpdatePreferences(PreferencesStore? prefs)
    {
        UpdateAutoCheck.Value = prefs?.GetBool(PrefUpdateAuto, true) ?? true;
        UpdateSkippedTag.Value = prefs?.GetString(PrefUpdateSkip, string.Empty) ?? string.Empty;
        if (UpdateSkippedTag.Value is null) UpdateSkippedTag.Value = string.Empty;
    }

    void SaveUpdatePreferences(PreferencesStore prefs)
    {
        prefs.SetBool(PrefUpdateAuto, UpdateAutoCheck.Value);
        prefs.SetString(PrefUpdateSkip, UpdateSkippedTag.Value);
    }

    void ScheduleStartupUpdateCheck()
    {
        if (_disposed || _host is null) return;
        if (!_host.SupportsAutoUpdate || !UpdateAutoCheck.Value) return;

        var cts = CancellationTokenSource.CreateLinkedTokenSource(_updateLifetimeCts.Token);
        _updateAutoCts = cts;
        _ = DelayedStartupUpdateCheckAsync(cts.Token);
    }

    async Task DelayedStartupUpdateCheckAsync(CancellationToken ct)
    {
        try
        {
            int delay = Math.Max(0, UpdateAutoCheckDelayMs);
            if (delay > 0) await Task.Delay(delay, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch
        {
            return;
        }
        if (ct.IsCancellationRequested || _disposed) return;
        try
        {
            await CheckForUpdatesAsync(false).ConfigureAwait(false);
        }
        catch
        {
            // 自动检查永远不向启动路径抛出异常
        }
    }

    void CancelUpdateTasks()
    {
        try { _updateAutoCts?.Cancel(); } catch { }
        try { _updateLifetimeCts.Cancel(); } catch { }
    }

    // ---------------------------------------------------------------- actions

    public async Task CheckForUpdatesAsync(bool manual = false)
    {
        if (_disposed) return;
        if (_host is null)
        {
            UpdateMessage.Value = "当前宿主未初始化";
            return;
        }
        if (!_host.SupportsAutoUpdate)
        {
            UpdateMessage.Value = DemoHostServices.AutoUpdateUnsupportedMessage;
            UpdateAvailable.Value = null;
            if (manual) ShowToast(UpdateMessage.Value, "info");
            return;
        }
        if (Interlocked.CompareExchange(ref _updateCheckGate, 1, 0) != 0) return;
        if (UpdateDownloading.Value)
        {
            if (manual) ShowToast("正在下载更新，请稍候", "info");
            Interlocked.Exchange(ref _updateCheckGate, 0);
            return;
        }

        try
        {
            UpdateChecking.Value = true;
            if (manual) UpdateMessage.Value = "正在检查更新…";
            var result = await _host.CheckForUpdatesAsync(AppVersion, _updateLifetimeCts.Token).ConfigureAwait(false);
            if (_disposed) return;

            if (!result.Supported)
            {
                UpdateAvailable.Value = null;
                UpdateMessage.Value = string.IsNullOrWhiteSpace(result.Message) ? DemoHostServices.AutoUpdateUnsupportedMessage : result.Message;
                if (manual) ShowToast(UpdateMessage.Value, "info");
                return;
            }

            if (result.HasUpdate && result.Release is { } rel)
            {
                string version = string.IsNullOrWhiteSpace(rel.Version) ? UpdateLogic.NormalizeVersion(rel.TagName) : rel.Version;
                bool skipped = IsSkippedRelease(rel);
                if (!manual && skipped)
                {
                    // 自动检查时跳过用户已忽略的版本，不提示、不打扰。
                    UpdateAvailable.Value = null;
                    UpdateMessage.Value = "已跳过 v" + version;
                    return;
                }

                UpdateAvailable.Value = rel;
                if (!string.Equals(_updateReadyVersion, version, StringComparison.OrdinalIgnoreCase))
                {
                    UpdateReadyPath.Value = string.Empty;
                    _updateReadyVersion = string.Empty;
                    UpdateProgress.Value = 0;
                    UpdateMessage.Value = "发现新版本 v" + version;
                    ShowToast("发现新版本 v" + version, "info");
                }
                else
                {
                    UpdateMessage.Value = "发现新版本 v" + version;
                    if (manual) ShowToast("发现新版本 v" + version, "info");
                }
                return;
            }

            UpdateAvailable.Value = null;
            string upToDate = string.IsNullOrWhiteSpace(result.Message) ? "已是最新版本" : result.Message;
            UpdateMessage.Value = upToDate;
            if (manual) ShowToast("已是最新版本", "ok");
        }
        catch (OperationCanceledException)
        {
            if (!_disposed) UpdateMessage.Value = "已取消检查更新";
        }
        catch (Exception ex)
        {
            if (_disposed) return;
            UpdateMessage.Value = "检查更新失败：" + ex.Message;
            if (manual) ShowToast(UpdateMessage.Value, "warn");
        }
        finally
        {
            UpdateChecking.Value = false;
            Interlocked.Exchange(ref _updateCheckGate, 0);
        }
    }

    bool IsSkippedRelease(UpdateRelease rel)
    {
        string skipped = UpdateSkippedTag.Value ?? string.Empty;
        if (skipped.Length == 0) return false;
        string skippedNorm = UpdateLogic.NormalizeVersion(skipped);
        string relTag = rel.TagName ?? string.Empty;
        string relVer = string.IsNullOrWhiteSpace(rel.Version) ? UpdateLogic.NormalizeVersion(relTag) : rel.Version;
        return string.Equals(skipped, relTag, StringComparison.OrdinalIgnoreCase)
            || string.Equals(UpdateLogic.NormalizeVersion(skipped), relVer, StringComparison.OrdinalIgnoreCase)
            || (relVer.Length > 0 && string.Equals(skippedNorm, relVer, StringComparison.OrdinalIgnoreCase));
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
            string version = string.IsNullOrWhiteSpace(rel.Version) ? UpdateLogic.NormalizeVersion(rel.TagName) : rel.Version;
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
        string tag = string.IsNullOrWhiteSpace(rel.TagName) ? "v" + rel.Version : rel.TagName;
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
    }

    public void ToggleUpdateAutoCheck()
    {
        bool next = !UpdateAutoCheck.Value;
        SetUpdateAutoCheck(next);
        ShowToast(next ? "已开启启动时自动检查更新" : "已关闭启动时自动检查更新", "info");
    }

    public void OpenReleasePage()
    {
        string url = UpdateAvailable.Value?.HtmlUrl is { Length: > 0 } html ? html : ReleasesPageUrl;
        OpenLink(url);
    }
}
