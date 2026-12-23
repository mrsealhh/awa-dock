param(
    [string]$Exe = "src\AwaDock.Desktop\bin\Debug\net10.0\AwaDock.Desktop.exe",
    [string]$OutFile = "artifacts\drag-test.png"
)
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class UiTest {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int X, int Y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
    public static void Click(int x, int y) {
        SetCursorPos(x, y); System.Threading.Thread.Sleep(140);
        mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero); System.Threading.Thread.Sleep(70);
        mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero); System.Threading.Thread.Sleep(250);
    }
    public static void Drag(int x1, int y1, int x2, int y2, int steps, int delayMs) {
        SetCursorPos(x1, y1); System.Threading.Thread.Sleep(180);
        mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero); System.Threading.Thread.Sleep(90);
        for (int i = 1; i <= steps; i++) {
            int x = x1 + (x2 - x1) * i / steps;
            int y = y1 + (y2 - y1) * i / steps;
            SetCursorPos(x, y); System.Threading.Thread.Sleep(delayMs);
        }
        System.Threading.Thread.Sleep(350);
        mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero); System.Threading.Thread.Sleep(400);
    }
}
"@
[UiTest]::SetProcessDPIAware() | Out-Null
Get-Process -Name 'AwaDock*' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400
$p = Start-Process -FilePath $Exe -ArgumentList @('--fresh','--dark') -PassThru
Start-Sleep -Seconds 7
$p.Refresh()
$hwnd = $p.MainWindowHandle
[UiTest]::ShowWindow($hwnd, 9) | Out-Null
[UiTest]::SetWindowPos($hwnd, [IntPtr](-1), 20, 4, 0, 0, 0x41) | Out-Null
[UiTest]::SetForegroundWindow($hwnd) | Out-Null
Start-Sleep -Milliseconds 900
$r = New-Object UiTest+RECT
[UiTest]::GetWindowRect($hwnd, [ref]$r) | Out-Null
$w = $r.Right - $r.Left
$h = $r.Bottom - $r.Top
Write-Output "window $($r.Left),$($r.Top) ${w}x${h}"

# 1) 点「新建会话」按钮（顶栏右上）
[UiTest]::Click($r.Left + [int]($w * 0.885), $r.Top + [int]($h * 0.066))
Start-Sleep -Milliseconds 1300

# 2) 把新建浮窗的标题栏拖到舞台右下角 → 吸附为四宫格
$x1 = $r.Left + [int]($w * 0.32)
$y1 = $r.Top + [int]($h * 0.19)
$x2 = $r.Left + [int]($w * 0.70)
$y2 = $r.Top + [int]($h * 0.955)
Write-Output "drag $x1,$y1 -> $x2,$y2"
[UiTest]::Drag($x1, $y1, $x2, $y2, 30, 30)
Start-Sleep -Milliseconds 1000

$bmp = New-Object System.Drawing.Bitmap ($w), ($h)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($r.Left, $r.Top, 0, 0, (New-Object System.Drawing.Size ($w), ($h)))
$bmp.Save((Join-Path (Get-Location) $OutFile), [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()
Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
Write-Output "saved $OutFile"




