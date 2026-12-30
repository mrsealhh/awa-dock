using System;
using System.Collections.Generic;
using AwaDock.Core;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>界面语言选项（原生名称用于语言切换控件）。</summary>
public sealed record LanguageOption(string Code, string NativeName);

/// <summary>
/// 国际化状态与偏好：awadock.lang.v1（默认 zh-CN）。语言切换立即生效并通过 State 驱动 UI 重渲染。
/// </summary>
public sealed partial class AppStore
{
    public const string LanguagePreferenceKey = "awadock.lang.v1";

    public State<string> Language { get; } = new(Localization.DefaultLanguage);

    public IReadOnlyList<LanguageOption> LanguageOptions { get; } = new[]
    {
        new LanguageOption(Localization.ZhCn, Localization.NativeName(Localization.ZhCn)),
        new LanguageOption(Localization.EnUs, Localization.NativeName(Localization.EnUs)),
    };

    readonly object _langLock = new();
    bool _langLoaded;
    PreferencesStore? _langLoadedFor;

    /// <summary>首次访问或宿主偏好变化时，从 awadock.lang.v1 懒加载语言偏好。</summary>
    public void EnsureLocalizationLoaded()
    {
        lock (_langLock)
        {
            if (_langLoaded && ReferenceEquals(_langLoadedFor, _prefs)) return;
            _langLoaded = true;
            _langLoadedFor = _prefs;
            string code = Localization.DefaultLanguage;
            try
            {
                if (_prefs is not null)
                {
                    string raw = _prefs.GetString(LanguagePreferenceKey, Localization.DefaultLanguage) ?? Localization.DefaultLanguage;
                    code = Localization.Normalize(raw);
                }
            }
            catch
            {
                code = Localization.DefaultLanguage;
            }
            if (!string.Equals(Language.Value, code, StringComparison.Ordinal))
                Language.Value = code;
            else
                _ = Language.Value; // 确保读取一次 State 以建立渲染订阅
        }
    }

    public bool IsEnglish => Localization.IsEnglish(Language.Value);

    public string T(string key)
    {
        EnsureLocalizationLoaded();
        return Localization.T(key, Language.Value);
    }

    public string FormatT(string key, params object?[] args)
    {
        EnsureLocalizationLoaded();
        return Localization.Format(key, Language.Value, args);
    }

    /// <summary>切换界面语言：归一化、写 State、持久化并给轻提示。</summary>
    public void SetLanguage(string? code)
    {
        EnsureLocalizationLoaded();
        string next = Localization.Normalize(code);
        bool changed = !string.Equals(Language.Value, next, StringComparison.Ordinal);
        Language.Value = next;
        try
        {
            if (_prefs is not null)
            {
                _prefs.SetString(LanguagePreferenceKey, next);
                _prefs.Flush();
            }
        }
        catch
        {
            // 偏好写入失败不影响当前界面语言
        }
        if (changed)
        {
            RefreshTrayTooltip();
            ShowToast(Localization.Format("toast.languageChanged", next, Localization.NativeName(next)), "ok");
        }
    }

    // ---------------------------------------------------------------- localized view helpers

    public string LocalizeCommandTitle(PaletteCommand cmd)
    {
        if (cmd is null) return string.Empty;
        if (!IsEnglish) return cmd.Title;
        string key = "palette.cmd." + cmd.Id + ".title";
        return Localization.EnUsTable.ContainsKey(key) ? Localization.T(key, Language.Value) : cmd.Title;
    }

    public string LocalizeCommandHint(PaletteCommand cmd)
    {
        if (cmd is null) return string.Empty;
        if (!IsEnglish) return cmd.Hint;
        string key = "palette.cmd." + cmd.Id + ".hint";
        return Localization.EnUsTable.ContainsKey(key) ? Localization.T(key, Language.Value) : cmd.Hint;
    }

    public string LocalizeCommandGroup(PaletteCommand cmd)
    {
        if (cmd is null) return string.Empty;
        if (!IsEnglish) return cmd.Group;
        string? key = cmd.Group switch
        {
            "会话" => "palette.cmd.group.session",
            "外观" => "palette.cmd.group.appearance",
            "布局" => "palette.cmd.group.layout",
            "工具" => "palette.cmd.group.tools",
            "窗口" => "palette.cmd.group.window",
            "文件" => "palette.cmd.group.files",
            "应用" => "palette.cmd.group.app",
            _ => null,
        };
        return key is not null && Localization.EnUsTable.ContainsKey(key)
            ? Localization.T(key, Language.Value)
            : cmd.Group;
    }

    /// <summary>弹出工具窗口标题（由 AppStore.PopOutTool 写入 DockWindow.Title）的英文映射。</summary>
    public string LocalizeToolWindowTitle(string title)
    {
        if (string.IsNullOrEmpty(title) || !IsEnglish) return title;
        string? key = title switch
        {
            "Git 分支与改动" => "window.tool.git",
            "文件改动" => "window.tool.changes",
            "代理协作" => "window.tool.agents",
            "Token 用量" => "window.tool.usage",
            "命令面板" => "window.tool.terminal",
            "工作区文件" => "window.tool.files",
            "扩展中心" => "window.tool.extensions",
            "工具索引" => "window.tool.tools",
            "工具" => "window.tool.default",
            _ => null,
        };
        return key is not null && Localization.EnUsTable.ContainsKey(key)
            ? Localization.T(key, Language.Value)
            : title;
    }

    // ---------------------------------------------------------------- panel label helpers

    public string LocalizeRole(ModelRole role) => role switch
    {
        ModelRole.Plan => T("profiles.role.plan"),
        ModelRole.Subagent => T("profiles.role.subagent"),
        ModelRole.Commit => T("profiles.role.commit"),
        _ => T("profiles.role.main"),
    };

    public string LocalizeAuth(AccountAuthType auth) => auth switch
    {
        AccountAuthType.CliLogin => T("profiles.auth.cli"),
        AccountAuthType.OAuth => T("profiles.auth.oauth"),
        AccountAuthType.EnvKey => T("profiles.auth.env"),
        AccountAuthType.ApiKey => T("profiles.auth.apikey"),
        _ => T("profiles.auth.none"),
    };

    public string LocalizeEffort(string? effort) => ModelProfiles.NormalizeEffort(effort) switch
    {
        "minimal" => "Minimal",
        "low" => "Low",
        "medium" => "Medium",
        "high" => "High",
        "max" => "Max",
        _ => T("profiles.effort.default"),
    };

    public string LocalizeMode(string? mode) => ModelProfiles.NormalizeMode(mode) switch
    {
        "build" => "Build",
        "plan" => "Plan",
        _ => T("profiles.mode.default"),
    };

    public string LocalizeProviderName(string id) =>
        ModelProfiles.Provider(id)?.Name is { Length: > 0 } name && name != "自定义端点"
            ? name
            : T("profiles.provider.custom");

    public string LocalizeProviderHint(string id)
    {
        var preset = ModelProfiles.Provider(id);
        if (preset is null) return string.Empty;
        return preset.Id switch
        {
            "opencode" => T("profiles.provider.opencode.hint"),
            "claude" => T("profiles.provider.claude.hint"),
            "codex" => T("profiles.provider.codex.hint"),
            "anthropic" or "openai" or "deepseek" => T("profiles.provider.api.hint"),
            "ollama" => T("profiles.provider.ollama.hint"),
            _ => T("profiles.provider.custom.hint"),
        };
    }

    public string LocalizeLogLevel(LogLevel level)
    {
        string key = level switch
        {
            LogLevel.Success => "diag.filter.success",
            LogLevel.Warn => "diag.filter.warn",
            LogLevel.Error => "diag.filter.error",
            _ => "diag.filter.info",
        };
        return T(key);
    }
}
