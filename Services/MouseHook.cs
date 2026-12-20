using System.Runtime.InteropServices;
using TopBar.Interop;

namespace TopBar.Services;

/// <summary>
/// Global mouse-down notifications, used only while a panel is open so a click elsewhere can dismiss it.
/// The bar never takes focus, so it cannot rely on "lost focus" events.
/// </summary>
internal sealed class MouseHook : IDisposable
{
    private readonly Win32.LowLevelMouseProc _proc;
    private IntPtr _hook;

    public MouseHook() => _proc = HookProc;

    public event Action<int, int>? MouseDown;

    public void Start()
    {
        if (_hook != IntPtr.Zero) return;
        _hook = Win32.SetWindowsHookEx(Win32.WH_MOUSE_LL, _proc, Win32.GetModuleHandle(null), 0);
    }

    public void Stop()
    {
        if (_hook == IntPtr.Zero) return;
        Win32.UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int message = wParam.ToInt32();
            if (message is Win32.WM_LBUTTONDOWN or Win32.WM_RBUTTONDOWN or Win32.WM_MBUTTONDOWN)
            {
                var point = Marshal.PtrToStructure<Win32.POINT>(lParam);
                MouseDown?.Invoke(point.X, point.Y);
            }
        }
        return Win32.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose() => Stop();
}
