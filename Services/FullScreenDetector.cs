using System.Runtime.InteropServices;
using System.Text;
using TopBar.Interop;

namespace TopBar.Services;

/// <summary>
/// Decides whether something is occupying a whole screen, so the bar can step aside.
/// Two signals: the shell's own notification state, and a foreground window that covers its monitor exactly.
/// </summary>
internal static class FullScreenDetector
{
    private static readonly string[] ShellWindowClasses =
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
    };

    public static bool IsFullScreenActive(IntPtr selfHwnd, out string reason)
    {
        reason = string.Empty;

        // Screen saver, locked workstation, full-screen app, presentation mode.
        if (Win32.SHQueryUserNotificationState(out int state) == 0 &&
            state is Win32.QUNS_BUSY or Win32.QUNS_RUNNING_D3D_FULL_SCREEN or Win32.QUNS_PRESENTATION_MODE)
        {
            reason = $"notification-state:{state}";
            return true;
        }

        // Borderless full screen and F11 windows: the window rectangle equals the monitor rectangle.
        // A maximized window is larger than the monitor by its invisible resize border, so it does not match.
        IntPtr foreground = Win32.GetForegroundWindow();
        if (foreground == IntPtr.Zero || foreground == selfHwnd) return false;
        if (Win32.IsIconic(foreground) || IsShellWindow(foreground)) return false;
        if (!Win32.GetWindowRect(foreground, out var windowRect)) return false;

        IntPtr monitor = Win32.MonitorFromWindow(foreground, Win32.MONITOR_DEFAULTTONEAREST);
        var info = new Win32.MONITORINFO { cbSize = Marshal.SizeOf<Win32.MONITORINFO>() };
        if (!Win32.GetMonitorInfo(monitor, ref info)) return false;

        var screen = info.rcMonitor;
        if (windowRect.left == screen.left && windowRect.top == screen.top &&
            windowRect.right == screen.right && windowRect.bottom == screen.bottom)
        {
            reason = "foreground-covers-monitor";
            return true;
        }

        return false;
    }

    private static bool IsShellWindow(IntPtr hwnd)
    {
        var name = new StringBuilder(64);
        if (Win32.GetClassName(hwnd, name, name.Capacity) <= 0) return false;
        return Array.IndexOf(ShellWindowClasses, name.ToString()) >= 0;
    }
}
