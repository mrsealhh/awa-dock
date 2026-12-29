using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>新手引导中单个本机 Agent CLI 的检测结果。</summary>
public sealed record OnboardingCliItem(
    string Id,
    string Name,
    bool Installed,
    string Version,
    string HintKey);

/// <summary>
/// 首次启动 / 上手引导状态与操作：
/// 仅在真实桌面宿主（能启动本机进程且不是浏览器 Demo 宿主）、未完成引导且没有既有用户偏好数据时自动展示；
/// 完成 / 跳过会持久化到 awadock.onboarded.v1，可随时从设置或侧栏重新打开。
/// </summary>
public sealed partial class AppStore
{
    public const string OnboardingPreferenceKey = "awadock.onboarded.v1";

    public State<bool> OnboardingOpen { get; } = new(false);

    /// <summary>当前宿主是否适合自动弹出引导（浏览器 Demo / 无头演示宿主不主动弹出真实 CLI 引导）。</summary>
    public bool CanShowOnboardingGuide =>
        _host is not null && CanRunProcesses && _host is not DemoHostServices;

    /// <summary>引导页里是否展示离线 / 演示宿主说明（浏览器预览、无进程能力宿主）。</summary>
    public bool OnboardingOffline =>
        _host is null || !CanRunProcesses || _host is DemoHostServices;

    public IReadOnlyList<OnboardingCliItem> OnboardingCliItems()
    {
        return
        [
            CliItem(AgentEventParser.BackendOpenCode, "OpenCode", "onboarding.cli.opencode.hint"),
            CliItem(AgentEventParser.BackendClaude, "Claude Code", "onboarding.cli.claude.hint"),
            CliItem(AgentEventParser.BackendCodex, "Codex", "onboarding.cli.codex.hint"),
        ];
    }

    OnboardingCliItem CliItem(string id, string name, string hintKey)
    {
        var b = Backend(id);
        bool installed = b is { Installed: true };
        string version = installed ? (b?.Version ?? string.Empty) : string.Empty;
        return new OnboardingCliItem(id, name, installed, version, hintKey);
    }

    void PersistOnboarding(bool completed)
    {
        if (_prefs is null) return;
        try
        {
            _prefs.SetBool(OnboardingPreferenceKey, completed);
            _prefs.Flush();
        }
        catch
        {
            // 偏好写入失败不影响当前引导状态
        }
    }

    void MarkOnboardedSilently() => PersistOnboarding(true);

    /// <summary>偏好里是否已有用户数据（升级用户 / 已有工作区或会话），用于避免把引导强塞给老用户。</summary>
    bool HasExistingUserPreferences(PreferencesStore prefs)
    {
        try
        {
            if ((prefs.GetString(SessionsPreferenceKey, string.Empty) ?? string.Empty).Length > 0) return true;
            if ((prefs.GetString(ProjectsPreferenceKey, string.Empty) ?? string.Empty).Length > 0) return true;
            if ((prefs.GetString(PrefWorkspace, string.Empty) ?? string.Empty).Length > 0) return true;
            if ((prefs.GetString(PrefActiveChat, string.Empty) ?? string.Empty).Length > 0) return true;
            if ((prefs.GetString(PrefBackend, string.Empty) ?? string.Empty).Length > 0) return true;
            if ((prefs.GetString(DockLayoutsPreferenceKey, string.Empty) ?? string.Empty).Length > 0) return true;
            if ((prefs.GetString(LegacyDockPreferenceKey, string.Empty) ?? string.Empty).Length > 0) return true;
            if ((prefs.GetString(LanguagePreferenceKey, string.Empty) ?? string.Empty).Length > 0) return true;
            if (prefs.GetBool(PrefDark, false)) return true;
            if (!prefs.GetBool(PrefRightOpen, true)) return true;
            if (prefs.GetBool(PrefBottomOpen, false)) return true;
            if (!prefs.GetBool(PrefSidebarOpen, true)) return true;
            if (prefs.GetBool(PrefShowArchived, false)) return true;
        }
        catch
        {
            // 读取失败按无既有偏好处理
        }
        return false;
    }

    /// <summary>挂载时根据宿主与偏好决定是否自动展示引导。</summary>
    void InitializeOnboardingState(PreferencesStore? prefs, bool hadExistingUserPrefs)
    {
        bool completed = false;
        if (prefs is not null)
        {
            try { completed = prefs.GetBool(OnboardingPreferenceKey, false); }
            catch { completed = false; }
        }
        if (!CanShowOnboardingGuide)
        {
            OnboardingOpen.Value = false;
            return;
        }
        if (completed)
        {
            OnboardingOpen.Value = false;
            return;
        }
        if (prefs is null || !hadExistingUserPrefs)
        {
            OnboardingOpen.Value = true;
            return;
        }
        // 已有偏好 / 会话 / 项目数据的升级用户：不强行展示，静默记为已完成。
        OnboardingOpen.Value = false;
        MarkOnboardedSilently();
    }

    /// <summary>手动重新打开引导（设置 / 侧栏入口）。</summary>
    public void OpenOnboarding()
    {
        CloseProjectSwitcher();
        ClosePalette();
        if (Dialog.Value is not null) Dialog.Value = null;
        OnboardingOpen.Value = true;
    }

    /// <summary>重置引导状态（--fresh / 测试用）；show=true 时立即展示。</summary>
    public void ResetOnboarding(bool show = true)
    {
        PersistOnboarding(false);
        OnboardingOpen.Value = show;
    }

    /// <summary>完成 / 跳过引导：关闭并持久化已完成标记（不再自动弹出）。</summary>
    public void CompleteOnboarding()
    {
        OnboardingOpen.Value = false;
        PersistOnboarding(true);
    }

    /// <summary>跳过 / 稍后：与完成一致，不创建会话也不登记额外记录。</summary>
    public void SkipOnboarding() => CompleteOnboarding();

    /// <summary>引导第 1 步：选择项目文件夹，登记并切换后完成引导（取消不产生脏记录）。</summary>
    public async Task<bool> OnboardingPickProjectAsync()
    {
        if (_host is null || !_host.CanRunProcesses || _host is DemoHostServices)
        {
            ShowToast(T("toast.onboarding.offline"), "info");
            return false;
        }
        try
        {
            string? folder = await _host.PickFolderAsync().ConfigureAwait(true);
            if (string.IsNullOrWhiteSpace(folder))
            {
                ShowToast(T("toast.project.pickCancelled"), "info");
                return false;
            }
            bool ok = await OpenProjectAsync(folder).ConfigureAwait(true);
            if (!ok) return false;
            CompleteOnboarding();
            return true;
        }
        catch (Exception ex)
        {
            ShowToast(FormatT("toast.project.pickFailed", ex.Message), "warn");
            return false;
        }
    }

    /// <summary>引导第 1 步：使用当前目录并进入第一场会话（已有会话则聚焦）。</summary>
    public bool OnboardingUseCurrentWorkspace()
    {
        string ws = ProjectRegistry.NormalizePath(Workspace.Value);
        if (ws.Length == 0)
        {
            ws = ProjectRegistry.NormalizePath(_host?.DefaultWorkspace ?? Environment.CurrentDirectory);
            if (ws.Length > 0) OpenProjectFromStartArgs(ws);
        }
        CompleteOnboarding();
        var preferred = PreferredSessionForWorkspace(ws);
        if (preferred is not null)
            OpenChat(preferred.Id);
        else
            NewSession();
        return true;
    }

    /// <summary>引导第 3 步：开始第一场会话（无会话则新建，有则打开最近一场）。</summary>
    public bool OnboardingStartFirstSession()
    {
        CompleteOnboarding();
        var preferred = PreferredSessionForWorkspace(Workspace.Value);
        if (preferred is not null)
            OpenChat(preferred.Id);
        else
            NewSession();
        return true;
    }
}
