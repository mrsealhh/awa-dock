using System;
using System.Globalization;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwaDock.Stores;

/// <summary>
/// v2.8 布局自由度：侧栏 / 右侧工具面板 / 底部终端尺寸偏好、专注模式与紧凑密度。
/// 尺寸与紧凑密度持久化；专注模式仅会话内生效，不修改底层各面板开合状态。
/// </summary>
public sealed partial class AppStore
{
    public const double DefaultSidebarWidth = 272;
    public const double MinSidebarWidth = 220;
    public const double MaxSidebarWidth = 420;
    public const double DefaultRightDockWidth = 348;
    public const double MinRightDockWidth = 280;
    public const double MaxRightDockWidth = 560;
    public const double DefaultBottomDockHeight = 236;
    public const double MinBottomDockHeight = 120;
    public const double MaxBottomDockHeight = 520;

    public const string PrefSidebarWidth = "awadock.layout.sidebar_width.v1";
    public const string PrefRightDockWidth = "awadock.layout.right_width.v1";
    public const string PrefBottomDockHeight = "awadock.layout.bottom_height.v1";
    public const string PrefCompact = "awadock.ui.compact.v1";

    public State<double> SidebarWidth { get; } = new(DefaultSidebarWidth);
    public State<double> RightDockWidth { get; } = new(DefaultRightDockWidth);
    public State<double> BottomDockHeight { get; } = new(DefaultBottomDockHeight);
    public State<bool> CompactMode { get; } = new(false);
    public State<bool> FocusMode { get; } = new(false);

    public static double ClampSidebarWidth(double width) =>
        double.IsFinite(width) ? Math.Clamp(width, MinSidebarWidth, MaxSidebarWidth) : DefaultSidebarWidth;

    public static double ClampRightDockWidth(double width) =>
        double.IsFinite(width) ? Math.Clamp(width, MinRightDockWidth, MaxRightDockWidth) : DefaultRightDockWidth;

    public static double ClampBottomDockHeight(double height) =>
        double.IsFinite(height) ? Math.Clamp(height, MinBottomDockHeight, MaxBottomDockHeight) : DefaultBottomDockHeight;

    void InitializeLayoutFreedom(PreferencesStore? prefs)
    {
        SidebarWidth.Value = ClampSidebarWidth(ReadDoublePreference(prefs, PrefSidebarWidth, DefaultSidebarWidth));
        RightDockWidth.Value = ClampRightDockWidth(ReadDoublePreference(prefs, PrefRightDockWidth, DefaultRightDockWidth));
        BottomDockHeight.Value = ClampBottomDockHeight(ReadDoublePreference(prefs, PrefBottomDockHeight, DefaultBottomDockHeight));
        bool compact = false;
        try
        {
            if (prefs is not null) compact = prefs.GetBool(PrefCompact, false);
        }
        catch
        {
            compact = false;
        }
        CompactMode.Value = compact;
        // 专注模式仅会话内有效：每次启动 / 重建 Store 都回到普通布局。
        FocusMode.Value = false;
    }

    static double ReadDoublePreference(PreferencesStore? prefs, string key, double fallback)
    {
        if (prefs is null) return fallback;
        try
        {
            string raw = (prefs.GetString(key, string.Empty) ?? string.Empty).Trim();
            if (raw.Length == 0) return fallback;
            return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    static string FormatSize(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    void PersistLayoutFreedom(PreferencesStore? prefs)
    {
        if (prefs is null) return;
        try
        {
            prefs.SetString(PrefSidebarWidth, FormatSize(SidebarWidth.Value));
            prefs.SetString(PrefRightDockWidth, FormatSize(RightDockWidth.Value));
            prefs.SetString(PrefBottomDockHeight, FormatSize(BottomDockHeight.Value));
            prefs.SetBool(PrefCompact, CompactMode.Value);
        }
        catch
        {
            // 偏好写入失败不影响当前会话
        }
    }

    public void SetSidebarWidth(double width)
    {
        double next = ClampSidebarWidth(width);
        if (Math.Abs(SidebarWidth.Value - next) < 0.001) return;
        SidebarWidth.Value = next;
        SavePrefs();
    }

    public void SetRightDockWidth(double width)
    {
        double next = ClampRightDockWidth(width);
        if (Math.Abs(RightDockWidth.Value - next) < 0.001) return;
        RightDockWidth.Value = next;
        SavePrefs();
    }

    public void SetBottomDockHeight(double height)
    {
        double next = ClampBottomDockHeight(height);
        if (Math.Abs(BottomDockHeight.Value - next) < 0.001) return;
        BottomDockHeight.Value = next;
        SavePrefs();
    }

    public void ResetSidebarWidth() => SetSidebarWidth(DefaultSidebarWidth);

    public void ResetRightDockWidth() => SetRightDockWidth(DefaultRightDockWidth);

    public void ResetBottomDockHeight() => SetBottomDockHeight(DefaultBottomDockHeight);

    /// <summary>恢复三块面板的默认尺寸并持久化；不影响专注模式、紧凑密度或面板开合。</summary>
    public void ResetPanelSizes()
    {
        SidebarWidth.Value = DefaultSidebarWidth;
        RightDockWidth.Value = DefaultRightDockWidth;
        BottomDockHeight.Value = DefaultBottomDockHeight;
        SavePrefs();
    }

    // ---------------------------------------------------------------- focus mode

    public void ToggleFocusMode()
    {
        FocusMode.Value = !FocusMode.Value;
    }

    public void EnterFocusMode()
    {
        if (!FocusMode.Value) FocusMode.Value = true;
    }

    public void ExitFocusMode()
    {
        if (FocusMode.Value) FocusMode.Value = false;
    }

    // ---------------------------------------------------------------- compact density

    public void SetCompactMode(bool compact)
    {
        if (CompactMode.Value == compact) return;
        CompactMode.Value = compact;
        SavePrefs();
    }

    public void ToggleCompactMode() => SetCompactMode(!CompactMode.Value);

    void ResetLayoutFreedomForInterfaceReset()
    {
        FocusMode.Value = false;
        CompactMode.Value = false;
        SidebarWidth.Value = DefaultSidebarWidth;
        RightDockWidth.Value = DefaultRightDockWidth;
        BottomDockHeight.Value = DefaultBottomDockHeight;
    }
}
