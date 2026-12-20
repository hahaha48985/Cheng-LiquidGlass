using System.Runtime.InteropServices;

namespace TopBar.Interop;

/// <summary>Window-level behaviour that keeps the bar out of the user's way.</summary>
internal static class WindowHelper
{
    /// <summary>Topmost tool window that never becomes the foreground window.</summary>
    public static void MakePassiveToolWindow(IntPtr hwnd)
    {
        long exStyle = Win32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE).ToInt64();
        exStyle |= Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_TOPMOST;
        Win32.SetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE, new IntPtr(exStyle));
    }

    /// <summary>
    /// Tool window that never becomes the foreground window and does not float above other programs.
    /// </summary>
    public static void MakePassiveDesktopWindow(IntPtr hwnd)
    {
        long exStyle = Win32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE).ToInt64();
        exStyle |= Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW;
        exStyle &= ~Win32.WS_EX_TOPMOST;
        Win32.SetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE, new IntPtr(exStyle));
    }

    /// <summary>
    /// Puts a window directly above the desktop layer, so the desktop stays underneath it and every
    /// ordinary window stays above it. The anchor is whatever already sits above the highest desktop
    /// window, which may be another piece of desktop glass.
    /// </summary>
    public static void SendToDesktopLayer(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        // Show desktop minimises every window that does not float; ours has to come straight back.
        if (Win32.IsIconic(hwnd)) Win32.ShowWindow(hwnd, Win32.SW_SHOWNOACTIVATE);

        IntPtr desktop = TopmostDesktopWindow();
        if (desktop == IntPtr.Zero) return;
        IntPtr above = Win32.GetWindow(desktop, Win32.GW_HWNDPREV);
        if (above == IntPtr.Zero || above == hwnd) return;
        Win32.SetWindowPos(hwnd, above, 0, 0, 0, 0,
            Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER);
    }

    /// <summary>The highest desktop window in the Z order: Progman, or the WorkerW that hosts the wallpaper.</summary>
    private static IntPtr TopmostDesktopWindow()
    {
        IntPtr found = IntPtr.Zero;
        Win32.EnumWindows((hwnd, _) =>
        {
            if (found != IntPtr.Zero) return false;
            if (!Win32.IsWindowVisible(hwnd)) return true;
            var name = new System.Text.StringBuilder(32);
            if (Win32.GetClassName(hwnd, name, name.Capacity) <= 0) return true;
            string cls = name.ToString();
            if (cls == "Progman" || cls == "WorkerW") found = hwnd;
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>
    /// Turns the system backdrop on or off: the desktop compositor blurs whatever is behind the window,
    /// live, and the window's own pixels are drawn over it. Returns false when the system refuses.
    /// </summary>
    public static bool SetSystemBackdrop(IntPtr hwnd, bool enabled)
    {
        int value = enabled ? Win32.DWMSBT_TRANSIENTWINDOW : Win32.DWMSBT_NONE;
        return Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_SYSTEMBACKDROP_TYPE, ref value, sizeof(int)) == 0;
    }

    /// <summary>
    /// The old way, kept for reference only: on current Windows 11 builds this paints the window black
    /// instead of blurring what is behind it, on layered and ordinary windows alike. Use
    /// <see cref="SetSystemBackdrop"/>.
    /// </summary>
    public static bool SetAcrylic(IntPtr hwnd, bool enabled, uint gradientColor)
    {
        var policy = new Win32.AccentPolicy
        {
            AccentState = enabled ? Win32.ACCENT_ENABLE_ACRYLIC_BLURBEHIND : Win32.ACCENT_DISABLED,
            AccentFlags = 2,
            GradientColor = gradientColor,
            AnimationId = 0,
        };

        int size = Marshal.SizeOf<Win32.AccentPolicy>();
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(policy, buffer, false);
            var data = new Win32.WindowCompositionAttributeData
            {
                Attribute = Win32.WCA_ACCENT_POLICY,
                Data = buffer,
                SizeOfData = size,
            };
            return Win32.SetWindowCompositionAttribute(hwnd, ref data) != 0;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}

/// <summary>
/// Reserves a strip of the desktop for the bar (top edge) so maximized windows stop below it.
/// Unregistering gives the strip back.
/// </summary>
internal sealed class AppBarController
{
    private readonly IntPtr _hwnd;
    private readonly int _callbackMessage;
    private Win32.RECT _granted;
    private bool _hasGrant;

    public AppBarController(IntPtr hwnd)
    {
        _hwnd = hwnd;
        _callbackMessage = Win32.RegisterWindowMessage("TopBar.AppBar");
    }

    public bool IsRegistered { get; private set; }

    /// <summary>Message the shell posts to the bar for ABN_* notifications.</summary>
    public int CallbackMessage => _callbackMessage;

    /// <summary>Optional trace of every shell call, used to diagnose reservation problems.</summary>
    public Action<string>? Log { get; set; }

    /// <summary>Registers the bar if needed and returns the rectangle the shell granted.</summary>
    public Win32.RECT Register(Win32.RECT desired)
    {
        var data = NewData();
        if (!IsRegistered)
        {
            int created = Win32.SHAppBarMessage(Win32.ABM_NEW, ref data);
            IsRegistered = true;
            _hasGrant = false;
            Log?.Invoke($"ABM_NEW -> {created}");
        }

        data.uEdge = Win32.ABE_TOP;
        data.rc = desired;
        int queried = Win32.SHAppBarMessage(Win32.ABM_QUERYPOS, ref data);

        // Every ABM_SETPOS makes the shell post ABN_POSCHANGED, and answering that with another
        // ABM_SETPOS never settles. Only apply the position when the shell actually offers a new one.
        if (_hasGrant && SameRect(data.rc, _granted))
        {
            Log?.Invoke($"ABM_QUERYPOS -> {queried} {Describe(data.rc)} unchanged");
            return data.rc;
        }

        int placed = Win32.SHAppBarMessage(Win32.ABM_SETPOS, ref data);
        _granted = data.rc;
        _hasGrant = true;
        Log?.Invoke($"ABM_QUERYPOS -> {queried} / ABM_SETPOS -> {placed} {Describe(data.rc)}");
        return data.rc;
    }

    public void Unregister()
    {
        if (!IsRegistered) return;
        var data = NewData();
        int removed = Win32.SHAppBarMessage(Win32.ABM_REMOVE, ref data);
        IsRegistered = false;
        _hasGrant = false;
        Log?.Invoke($"ABM_REMOVE -> {removed}");
    }

    private static bool SameRect(Win32.RECT a, Win32.RECT b) =>
        a.left == b.left && a.top == b.top && a.right == b.right && a.bottom == b.bottom;

    private static string Describe(Win32.RECT r) => $"({r.left},{r.top},{r.right},{r.bottom})";

    private Win32.APPBARDATA NewData() => new()
    {
        cbSize = Marshal.SizeOf<Win32.APPBARDATA>(),
        hWnd = _hwnd,
        uCallbackMessage = _callbackMessage,
    };
}
