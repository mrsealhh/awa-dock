using System;
using AwaDock.Desktop.Services;
using AwaDock.Services;
using Xunit;

namespace AwaDock.Tests;

/// <summary>Desktop 托盘服务纯逻辑：Shell_NotifyIcon 回调解码与安全 no-op（不创建真实 Win32 窗口）。</summary>
public sealed class DesktopTrayTests
{
    const uint Callback = 0x8000 + 0x20;
    const uint IconId = 1;

    static nint MakeLParam(uint lo, uint hi) => (nint)((long)((hi << 16) | (lo & 0xFFFF)));

    static nint MakeWParam(short x, short y) =>
        (nint)((long)(((uint)(ushort)y << 16) | (uint)(ushort)x));

    [Fact]
    public void Version4LeftClick_DecodesCoordinatesIncludingNegativeMonitor()
    {
        nint l = MakeLParam(TrayMessageDecoder.NinSelect, IconId);
        nint w = MakeWParam(1200, 1050);
        Assert.True(TrayMessageDecoder.TryDecode(Callback, Callback, w, l, IconId,
            out var kind, out int x, out int y, out bool v4));
        Assert.Equal(TrayInvokeKind.LeftClick, kind);
        Assert.Equal(1200, x);
        Assert.Equal(1050, y);
        Assert.True(v4);

        nint wNeg = MakeWParam(-40, 1060);
        Assert.True(TrayMessageDecoder.TryDecode(Callback, Callback, wNeg, l, IconId,
            out kind, out x, out y, out v4));
        Assert.Equal(TrayInvokeKind.LeftClick, kind);
        Assert.Equal(-40, x);
        Assert.Equal(1060, y);
        Assert.True(v4);
    }

    [Fact]
    public void Version4RightClick_MapsContextMenuAndRightButtonUp()
    {
        nint lContext = MakeLParam(TrayMessageDecoder.WmContextMenu, IconId);
        Assert.True(TrayMessageDecoder.TryDecode(Callback, Callback, MakeWParam(1900, 1040), lContext, IconId,
            out var kind, out int x, out int y, out bool v4));
        Assert.Equal(TrayInvokeKind.RightClick, kind);
        Assert.Equal(1900, x);
        Assert.Equal(1040, y);
        Assert.True(v4);

        nint lRightUp = MakeLParam(TrayMessageDecoder.WmRightButtonUp, IconId);
        Assert.True(TrayMessageDecoder.TryDecode(Callback, Callback, MakeWParam(10, 20), lRightUp, IconId,
            out kind, out x, out y, out v4));
        Assert.Equal(TrayInvokeKind.RightClick, kind);
        Assert.True(v4);
    }

    [Fact]
    public void ClassicCallback_WithoutVersion4_StillDecodesKind()
    {
        nint l = (nint)TrayMessageDecoder.WmRightButtonUp;
        Assert.True(TrayMessageDecoder.TryDecode(Callback, Callback, (nint)IconId, l, IconId,
            out var kind, out int x, out int y, out bool v4));
        Assert.Equal(TrayInvokeKind.RightClick, kind);
        Assert.Equal(0, x);
        Assert.Equal(0, y);
        Assert.False(v4);

        Assert.True(TrayMessageDecoder.TryDecode(Callback, Callback, (nint)IconId, (nint)TrayMessageDecoder.WmLeftButtonUp, IconId,
            out kind, out _, out _, out v4));
        Assert.Equal(TrayInvokeKind.LeftClick, kind);
        Assert.False(v4);
    }

    [Fact]
    public void OtherMessages_OrUnknownCodes_AreIgnored()
    {
        Assert.False(TrayMessageDecoder.TryDecode(Callback, 0x1234, 0, MakeLParam(TrayMessageDecoder.NinSelect, IconId), IconId,
            out _, out _, out _, out _));
        Assert.False(TrayMessageDecoder.TryDecode(Callback, Callback, 0, MakeLParam(0x0200, IconId), IconId,
            out _, out _, out _, out _));
        Assert.False(TrayMessageDecoder.TryDecode(0, 0, 0, 0, IconId, out _, out _, out _, out _));
    }

    [Fact]
    public void DesktopTrayService_ConstructTooltipStopDispose_AreSafeWithoutStarting()
    {
        using var service = new DesktopTrayService();
        Assert.Equal(OperatingSystem.IsWindows(), service.IsSupported);
        Assert.False(service.IsRunning);
        service.SetTooltip("AwaDock");
        service.Stop();
        service.Dispose();
        service.Dispose();
    }
}
