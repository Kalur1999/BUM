<#
.SYNOPSIS
  Launch Unturned (or any Unity game) in the background without stealing keyboard focus.

.DESCRIPTION
  Starts the game, sends its window to the back, and for -GuardSeconds keeps handing focus back to whatever
  window you were using whenever the game grabs it on its own (Unity re-activates its window during startup
  and when graphics settings are applied). The game keeps rendering behind your windows, so in-game
  screenshots still work. Clicking the game window or Alt+Tabbing into it counts as "you want it" and stops
  the guard.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File tools\launch-background.ps1 -GameArgs "-BumDev -BumBackground"

.EXAMPLE
  # Second monitor, minimized, no guard
  powershell -ExecutionPolicy Bypass -File tools\launch-background.ps1 -Monitor 2 -Minimize -GuardSeconds 0
#>
param(
    [string]$Exe = "D:\steamgame\steamapps\common\Unturned\Unturned.exe",
    # Extra game arguments as one string, e.g. "-BumDev -BumBackground". Quote paths that contain spaces.
    [string]$GameArgs = "",
    [int]$GuardSeconds = 120,
    [int]$Width = 1600,
    [int]$Height = 900,
    [int]$Monitor = 0,
    # Cap FPS so the game doesn't eat your GPU while you work (0 = no cap).
    [int]$FrameRateLimit = 30,
    [switch]$Minimize
)

Add-Type @"
using System;
using System.Runtime.InteropServices;

public static class BumWin
{
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

    public static uint Pid(IntPtr h) { uint p; GetWindowThreadProcessId(h, out p); return p; }

    public static bool Down(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

    /// Mouse button or Alt held = the user is deliberately switching windows.
    public static bool UserSwitching() { return Down(0x01) || Down(0x02) || Down(0x12); }

    /// Give focus back to 'target'. Windows only lets the foreground thread move focus, so borrow its input queue.
    public static bool Restore(IntPtr target)
    {
        if (target == IntPtr.Zero || !IsWindow(target)) return false;
        IntPtr fg = GetForegroundWindow();
        uint dummy;
        uint fgThread = GetWindowThreadProcessId(fg, out dummy);
        uint me = GetCurrentThreadId();
        bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
        if (IsIconic(target)) ShowWindow(target, 9); // SW_RESTORE
        BringWindowToTop(target);
        bool ok = SetForegroundWindow(target);
        if (attached) AttachThreadInput(me, fgThread, false);
        return ok && GetForegroundWindow() == target;
    }

    /// Push a window to the bottom of the z-order without activating it.
    public static void SendToBack(IntPtr h)
    {
        SetWindowPos(h, new IntPtr(1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // HWND_BOTTOM, NOSIZE|NOMOVE|NOACTIVATE
    }
}
"@

$previous = [BumWin]::GetForegroundWindow()

# Unity's -screen-* flags set the first window; Unturned's own -fullscreenmode/-width/-height override its saved
# graphics settings, which it re-applies when the editor loads (otherwise it may switch to fullscreen).
$allArgs = "-window -screen-fullscreen 0 -screen-width $Width -screen-height $Height -fullscreenmode 3 -width $Width -height $Height"
if ($FrameRateLimit -gt 0) { $allArgs += " -FrameRateLimit $FrameRateLimit" }
if ($Monitor -gt 0) { $allArgs += " -monitor $Monitor" }
if ($GameArgs) { $allArgs += " " + $GameArgs }

$style = if ($Minimize) { "Minimized" } else { "Normal" }
$proc = Start-Process -FilePath $Exe -ArgumentList $allArgs -WorkingDirectory (Split-Path $Exe) -WindowStyle $style -PassThru
Write-Output "Started $(Split-Path $Exe -Leaf) pid=$($proc.Id)"

if ($GuardSeconds -le 0 -and -not $Minimize) { exit 0 }

$gamePid = [uint32]$proc.Id
$deadline = (Get-Date).AddSeconds([Math]::Max($GuardSeconds, 5))
$steals = 0
$lastUserSwitch = [DateTime]::MinValue

while ((Get-Date) -lt $deadline -and -not $proc.HasExited) {
    $fg = [BumWin]::GetForegroundWindow()
    if ([BumWin]::UserSwitching()) { $lastUserSwitch = Get-Date }

    if ($fg -ne [IntPtr]::Zero -and [BumWin]::Pid($fg) -eq $gamePid) {
        if (((Get-Date) - $lastUserSwitch).TotalMilliseconds -lt 400) {
            Write-Output "You switched to the game; stopping focus guard."
            break
        }
        if ($Minimize) { [void][BumWin]::ShowWindow($fg, 7) } # SW_SHOWMINNOACTIVE
        else { [BumWin]::SendToBack($fg) }
        if ([BumWin]::Restore($previous)) { $steals++ }
        elseif (-not $Minimize) {
            # Fallback: minimizing activates the next window in z-order (your app).
            [void][BumWin]::ShowWindow($fg, 6) # SW_MINIMIZE
            $steals++
        }
    }
    elseif ($fg -ne [IntPtr]::Zero) {
        # Follow you around: if you move to another app, that's where focus should go back to.
        $previous = $fg
    }
    Start-Sleep -Milliseconds 80
}

Write-Output "Focus guard done (gave focus back $steals time(s))."
