using System;
using AwaDock.Services;

namespace AwaDock.Desktop.Services;

/// <summary>
/// Shell_NotifyIcon 回调消息解码纯逻辑（不创建窗口、不依赖平台）。
/// 同时兼容 NOTIFYICON_VERSION_4（事件在 lParam 低字、坐标在 wParam）与旧版经典回调（lParam 直接为鼠标消息）。
/// </summary>
public static class TrayMessageDecoder
{
    public const uint WmContextMenu = 0x007B;
    public const uint WmLeftButtonUp = 0x0202;
    public const uint WmLeftButtonDoubleClick = 0x0203;
    public const uint WmRightButtonUp = 0x0205;
    public const uint NinSelect = 0x0400;
    public const uint NinKeySelect = 0x0401;

    public static bool TryDecode(
        uint callbackMessage,
        uint message,
        nint wParam,
        nint lParam,
        uint iconId,
        out TrayInvokeKind kind,
        out int screenX,
        out int screenY,
        out bool version4)
    {
        kind = default;
        screenX = 0;
        screenY = 0;
        version4 = false;
        if (callbackMessage == 0 || message != callbackMessage) return false;

        ulong l = unchecked((ulong)lParam.ToInt64());
        ulong w = unchecked((ulong)wParam.ToInt64());
        uint lo = (uint)(l & 0xFFFF);
        uint hi = (uint)((l >> 16) & 0xFFFF);

        bool isV4 = (hi == iconId && IsClickCode(lo)) || lo is NinSelect or NinKeySelect;
        uint click = lo;
        if (isV4)
        {
            version4 = true;
            screenX = unchecked((short)(w & 0xFFFF));
            screenY = unchecked((short)((w >> 16) & 0xFFFF));
        }
        else if (hi == 0 && IsClassicClickCode(lo))
        {
            // 旧版回调：lParam 即鼠标消息，坐标由调用方用 GetCursorPos 获取。
            click = lo;
        }
        else
        {
            return false;
        }

        switch (click)
        {
            case NinSelect:
            case NinKeySelect:
            case WmLeftButtonUp:
            case WmLeftButtonDoubleClick:
                kind = TrayInvokeKind.LeftClick;
                return true;
            case WmContextMenu:
            case WmRightButtonUp:
                kind = TrayInvokeKind.RightClick;
                return true;
            default:
                return false;
        }
    }

    static bool IsClickCode(uint code) =>
        code is NinSelect or NinKeySelect or WmLeftButtonUp or WmLeftButtonDoubleClick or WmContextMenu or WmRightButtonUp;

    static bool IsClassicClickCode(uint code) =>
        code is WmLeftButtonUp or WmLeftButtonDoubleClick or WmContextMenu or WmRightButtonUp;
}
