using System;
using System.Runtime.InteropServices;
using System.Threading;
using AwaDock.Services;

namespace AwaDock.Desktop.Services;

/// <summary>
/// Windows 常驻托盘服务：独立 STA 后台线程 + 隐藏顶层消息窗口（可接收 TaskbarCreated 广播）+ Shell_NotifyIconW。
/// 图标来自当前 exe 嵌入的应用图标（ExtractIconEx(Environment.ProcessPath, ...)），不使用 SystemIcons.Information。
/// 支持 Explorer 重启后重新添加图标；Dispose / Stop 时 NIM_DELETE、销毁图标与窗口并退出 STA 线程。
/// 非 Windows 或初始化失败时安全降级为 no-op，不影响 Browser / Headless / 测试。
/// </summary>
public sealed class DesktopTrayService : ITrayHost
{
    const uint WmDestroy = 0x0002;
    const uint WmClose = 0x0010;
    const uint WmTimer = 0x0113;
    const uint WmQueryEndSession = 0x0011;
    const uint WmEndSession = 0x0016;
    const uint TrayCallbackMessage = 0x8000 + 0x20;
    const uint TrayUpdateMessage = 0x8000 + 0x21;
    const uint TrayShutdownMessage = 0x8000 + 0x22;
    const uint TrayIconId = 1;

    const uint NifMessage = 0x00000001;
    const uint NifIcon = 0x00000002;
    const uint NifTip = 0x00000004;
    const uint NifShowTip = 0x00000080;
    const uint NimAdd = 0x00000000;
    const uint NimModify = 0x00000001;
    const uint NimDelete = 0x00000002;
    const uint NimSetVersion = 0x00000004;
    const uint NotifyIconVersion4 = 4;
    const uint TrayRetryTimerId = 1;
    const uint RetryIntervalMs = 2000;

    static readonly IntPtr IdiApplication = new(32512);
    static DesktopTrayService? s_active;
    static int s_classSequence;

    readonly object _gate = new();
    readonly WndProcDelegate _wndProc;
    readonly string _className;

    Thread? _thread;
    IntPtr _hwnd;
    IntPtr _icon;
    bool _ownsIcon;
    bool _iconAdded;
    bool _started;
    bool _disposed;
    string _tooltip = string.Empty;
    uint _taskbarCreatedMessage;
    long _lastLeftTick;
    long _lastRightTick;

    public DesktopTrayService()
    {
        _wndProc = WndProc;
        _className = "AwaDockTrayWindow_" + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) +
            "_" + Interlocked.Increment(ref s_classSequence).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public bool IsSupported => OperatingSystem.IsWindows();

    public bool IsRunning
    {
        get
        {
            lock (_gate) return _started;
        }
    }

    public event Action<TrayInvokeEvent>? Invoked;

    public void Start()
    {
        if (!IsSupported) return;
        ManualResetEventSlim ready;
        lock (_gate)
        {
            if (_disposed || _started) return;
            _started = true;
            ready = new ManualResetEventSlim(false);
            var thread = new Thread(() => ThreadMain(ready))
            {
                IsBackground = true,
                Name = "AwaDock.Tray",
            };
            if (OperatingSystem.IsWindows())
            {
                try { thread.SetApartmentState(ApartmentState.STA); } catch { }
            }
            _thread = thread;
            thread.Start();
        }
        try { ready.Wait(3000); } catch { }
        ready.Dispose();
    }

    public void Stop()
    {
        Thread? thread;
        IntPtr hwnd;
        lock (_gate)
        {
            if (!_started) return;
            _started = false;
            thread = _thread;
            _thread = null;
            hwnd = _hwnd;
        }
        if (hwnd != IntPtr.Zero)
        {
            try { PostMessageW(hwnd, TrayShutdownMessage, IntPtr.Zero, IntPtr.Zero); } catch { }
        }
        if (thread is not null && thread != Thread.CurrentThread)
        {
            try { thread.Join(3000); } catch { }
        }
    }

    public void SetTooltip(string tooltip)
    {
        string next = tooltip ?? string.Empty;
        IntPtr hwnd;
        lock (_gate)
        {
            _tooltip = next;
            hwnd = _hwnd;
        }
        if (hwnd != IntPtr.Zero)
        {
            try { PostMessageW(hwnd, TrayUpdateMessage, IntPtr.Zero, IntPtr.Zero); } catch { }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        Stop();
    }

    void ThreadMain(ManualResetEventSlim ready)
    {
        IntPtr hwnd = IntPtr.Zero;
        bool classRegistered = false;
        try
        {
            var module = GetModuleHandleW(null);
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                style = 0,
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                cbClsExtra = 0,
                cbWndExtra = 0,
                hInstance = module,
                hIcon = IntPtr.Zero,
                hCursor = IntPtr.Zero,
                hbrBackground = IntPtr.Zero,
                lpszMenuName = null,
                lpszClassName = _className,
                hIconSm = IntPtr.Zero,
            };
            if (RegisterClassExW(ref wc) != 0)
            {
                classRegistered = true;
                _taskbarCreatedMessage = RegisterWindowMessageW("TaskbarCreated");
                s_active = this;
                // 隐藏顶层窗口（非 HWND_MESSAGE）：只有顶层窗口能接收 Explorer 的 TaskbarCreated 广播。
                hwnd = CreateWindowExW(0, _className, "AwaDockTray", 0, 0, 0, 0, 0,
                    IntPtr.Zero, IntPtr.Zero, module, IntPtr.Zero);
                if (hwnd != IntPtr.Zero)
                {
                    lock (_gate) _hwnd = hwnd;
                    EnsureIcon();
                    if (!AddIconCore(hwnd))
                    {
                        // Explorer 未就绪时定时重试，同时等待 TaskbarCreated 广播。
                        try { SetTimer(hwnd, new UIntPtr(TrayRetryTimerId), RetryIntervalMs, IntPtr.Zero); } catch { }
                    }
                }
            }
        }
        catch
        {
            hwnd = IntPtr.Zero;
        }
        finally
        {
            try { ready.Set(); } catch { }
        }

        if (hwnd == IntPtr.Zero)
        {
            CleanupThreadResources(IntPtr.Zero, classRegistered);
            lock (_gate)
            {
                _started = false;
                _thread = null;
            }
            return;
        }

        try
        {
            while (true)
            {
                int result = GetMessageW(out MSG msg, IntPtr.Zero, 0, 0);
                if (result <= 0) break;
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        catch
        {
            // 消息循环异常时仍走下面的资源清理，避免遗留托盘幽灵图标。
        }
        finally
        {
            CleanupThreadResources(hwnd, classRegistered);
            lock (_gate)
            {
                _hwnd = IntPtr.Zero;
                _started = false;
                _thread = null;
            }
        }
    }

    void CleanupThreadResources(IntPtr hwnd, bool classRegistered)
    {
        if (hwnd != IntPtr.Zero)
        {
            try { KillTimer(hwnd, new UIntPtr(TrayRetryTimerId)); } catch { }
            RemoveIconCore(hwnd);
            try { DestroyWindow(hwnd); } catch { }
        }
        if (_icon != IntPtr.Zero)
        {
            if (_ownsIcon)
            {
                try { DestroyIcon(_icon); } catch { }
            }
            _icon = IntPtr.Zero;
            _ownsIcon = false;
        }
        if (classRegistered)
        {
            try { UnregisterClassW(_className, GetModuleHandleW(null)); } catch { }
        }
        if (ReferenceEquals(s_active, this)) s_active = null;
    }

    void EnsureIcon()
    {
        if (_icon != IntPtr.Zero) return;
        IntPtr large = IntPtr.Zero;
        IntPtr small = IntPtr.Zero;
        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe) && ExtractIconExW(exe!, 0, out large, out small, 1) > 0)
            {
                if (small != IntPtr.Zero)
                {
                    _icon = small;
                    _ownsIcon = true;
                    if (large != IntPtr.Zero) DestroyIcon(large);
                }
                else if (large != IntPtr.Zero)
                {
                    _icon = large;
                    _ownsIcon = true;
                }
            }
        }
        catch
        {
            if (large != IntPtr.Zero) DestroyIcon(large);
            if (small != IntPtr.Zero) DestroyIcon(small);
        }
        if (_icon == IntPtr.Zero)
        {
            // 最后兜底用系统应用程序图标（IDI_APPLICATION），不使用 SystemIcons.Information。
            try
            {
                _icon = LoadIconW(IntPtr.Zero, IdiApplication);
                _ownsIcon = false;
            }
            catch
            {
                _icon = IntPtr.Zero;
            }
        }
    }

    bool AddIconCore(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (_icon == IntPtr.Zero) EnsureIcon();
        string tooltip;
        lock (_gate) tooltip = _tooltip;
        if (tooltip.Length > 127) tooltip = tooltip[..127];
        var data = CreateIconData(hwnd, NifMessage | NifIcon | NifTip | NifShowTip);
        data.uCallbackMessage = TrayCallbackMessage;
        data.hIcon = _icon;
        data.szTip = tooltip;
        bool ok = false;
        try { ok = Shell_NotifyIconW(NimAdd, ref data); } catch { ok = false; }
        if (ok)
        {
            _iconAdded = true;
            try
            {
                var version = CreateIconData(hwnd, 0);
                version.uTimeoutOrVersion = NotifyIconVersion4;
                Shell_NotifyIconW(NimSetVersion, ref version);
            }
            catch { }
        }
        return ok;
    }

    void UpdateIconCore(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !_iconAdded) return;
        string tooltip;
        lock (_gate) tooltip = _tooltip;
        if (tooltip.Length > 127) tooltip = tooltip[..127];
        var data = CreateIconData(hwnd, NifTip | NifShowTip);
        data.szTip = tooltip;
        try { Shell_NotifyIconW(NimModify, ref data); } catch { }
    }

    void RemoveIconCore(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        if (!_iconAdded) return;
        _iconAdded = false;
        try
        {
            var data = CreateIconData(hwnd, 0);
            Shell_NotifyIconW(NimDelete, ref data);
        }
        catch { }
    }

    static NOTIFYICONDATAW CreateIconData(IntPtr hwnd, uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = hwnd,
        uID = TrayIconId,
        uFlags = flags,
        uCallbackMessage = 0,
        hIcon = IntPtr.Zero,
        szTip = string.Empty,
        dwState = 0,
        dwStateMask = 0,
        szInfo = string.Empty,
        uTimeoutOrVersion = 0,
        szInfoTitle = string.Empty,
        dwInfoFlags = 0,
        guidItem = Guid.Empty,
        hBalloonIcon = IntPtr.Zero,
    };

    IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (msg == TrayCallbackMessage)
            {
                if (TrayMessageDecoder.TryDecode(TrayCallbackMessage, msg, wParam, lParam, TrayIconId,
                        out var kind, out int x, out int y, out bool version4))
                {
                    // 统一以当前光标位置为锚点；即使回调坐标为 0 也能贴近托盘弹出。
                    if (!version4 || (x == 0 && y == 0))
                    {
                        if (TryGetCursor(out POINT pt))
                        {
                            x = pt.X;
                            y = pt.Y;
                        }
                    }
                    else if (TryGetCursor(out POINT current))
                    {
                        x = current.X;
                        y = current.Y;
                    }
                    Emit(kind, x, y);
                }
                return IntPtr.Zero;
            }
            if (msg == TrayUpdateMessage)
            {
                UpdateIconCore(hwnd);
                return IntPtr.Zero;
            }
            if (msg == TrayShutdownMessage)
            {
                RemoveIconCore(hwnd);
                DestroyWindow(hwnd);
                return IntPtr.Zero;
            }
            if (msg == WmTimer)
            {
                if (AddIconCore(hwnd))
                {
                    try { KillTimer(hwnd, new UIntPtr(TrayRetryTimerId)); } catch { }
                }
                return IntPtr.Zero;
            }
            if (_taskbarCreatedMessage != 0 && msg == _taskbarCreatedMessage)
            {
                _iconAdded = false;
                if (!AddIconCore(hwnd))
                {
                    try { SetTimer(hwnd, new UIntPtr(TrayRetryTimerId), RetryIntervalMs, IntPtr.Zero); } catch { }
                }
                return IntPtr.Zero;
            }
            if (msg == WmQueryEndSession)
            {
                return new IntPtr(1);
            }
            if (msg == WmEndSession)
            {
                if (lParam != IntPtr.Zero) RemoveIconCore(hwnd);
                return IntPtr.Zero;
            }
            if (msg == WmClose)
            {
                RemoveIconCore(hwnd);
                DestroyWindow(hwnd);
                return IntPtr.Zero;
            }
            if (msg == WmDestroy)
            {
                RemoveIconCore(hwnd);
                PostQuitMessage(0);
                return IntPtr.Zero;
            }
            return DefWindowProcW(hwnd, msg, wParam, lParam);
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    void Emit(TrayInvokeKind kind, int x, int y)
    {
        long now = Environment.TickCount64;
        if (kind == TrayInvokeKind.LeftClick)
        {
            if (now - _lastLeftTick < 180) return;
            _lastLeftTick = now;
        }
        else
        {
            if (now - _lastRightTick < 180) return;
            _lastRightTick = now;
        }
        try { Invoked?.Invoke(new TrayInvokeEvent(kind, x, y)); } catch { }
    }

    static bool TryGetCursor(out POINT point)
    {
        try { return GetCursorPos(out point) != 0; }
        catch
        {
            point = default;
            return false;
        }
    }

    delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U2)]
    static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr DispatchMessageW(ref MSG lpMsg);

    [DllImport("user32.dll", SetLastError = true)]
    static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr nIDEvent, uint uElapse, IntPtr lpTimerFunc);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool KillTimer(IntPtr hWnd, UIntPtr uIDEvent);

    [DllImport("user32.dll", SetLastError = true)]
    static extern int GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern uint ExtractIconExW(string lpszFile, int nIconIndex, out IntPtr phiconLarge, out IntPtr phiconSmall, uint nIcons);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);
}
