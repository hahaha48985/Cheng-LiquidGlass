using System.Windows.Interop;

namespace TopBar.Interop;

/// <summary>
/// Notification-area icon with a three-item menu, built on Shell_NotifyIcon and a message-only window.
/// Left click toggles, right click opens the menu.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const int CallbackMessage = 0x0400 + 1;
    private const int IdToggle = 1;
    private const int IdSettings = 2;
    private const int IdRefresh = 3;
    private const int IdExit = 4;

    private readonly HwndSource _source;
    private readonly IntPtr _hwnd;
    private IntPtr _icon;
    private bool _disposed;

    public TrayIcon(string tip)
    {
        _source = new HwndSource(new HwndSourceParameters("LiquidGlassTray")
        {
            ParentWindow = Win32.HWND_MESSAGE,
            WindowStyle = 0,
        });
        _hwnd = _source.Handle;
        _source.AddHook(Hook);

        string exe = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty;
        if (exe.Length > 0) _icon = Win32.ExtractIcon(IntPtr.Zero, exe, 0);
        if (_icon == new IntPtr(1)) _icon = IntPtr.Zero;

        var data = NewData(tip);
        Win32.Shell_NotifyIcon(Win32.NIM_ADD, ref data);
    }

    public Action? ToggleRequested { get; set; }
    public Action? SettingsRequested { get; set; }
    public Action? RefreshRequested { get; set; }
    public Action? ExitRequested { get; set; }

    public void SetToggleText(string text) => _toggleText = text;
    private string _toggleText = "隐藏全部";

    private Win32.NOTIFYICONDATA NewData(string tip)
    {
        var data = new Win32.NOTIFYICONDATA
        {
            cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Win32.NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = Win32.NIF_MESSAGE | Win32.NIF_ICON | Win32.NIF_TIP,
            uCallbackMessage = CallbackMessage,
            hIcon = _icon,
            szTip = tip,
        };
        return data;
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != CallbackMessage) return IntPtr.Zero;

        int mouse = lParam.ToInt32();
        if (mouse == Win32.WM_LBUTTONUP)
        {
            ToggleRequested?.Invoke();
        }
        else if (mouse == Win32.WM_RBUTTONUP)
        {
            ShowMenu();
        }

        handled = true;
        return IntPtr.Zero;
    }

    private void ShowMenu()
    {
        IntPtr menu = Win32.CreatePopupMenu();
        Win32.AppendMenu(menu, Win32.MF_STRING, new IntPtr(IdToggle), _toggleText);
        Win32.AppendMenu(menu, Win32.MF_STRING, new IntPtr(IdSettings), "设置…");
        Win32.AppendMenu(menu, Win32.MF_STRING, new IntPtr(IdRefresh), "刷新背景");
        Win32.AppendMenu(menu, Win32.MF_SEPARATOR, IntPtr.Zero, null);
        Win32.AppendMenu(menu, Win32.MF_STRING, new IntPtr(IdExit), "退出");

        Win32.GetCursorPos(out var cursor);
        Win32.SetForegroundWindow(_hwnd);
        int command = Win32.TrackPopupMenu(menu, Win32.TPM_RIGHTBUTTON | Win32.TPM_RETURNCMD,
            cursor.X, cursor.Y, 0, _hwnd, IntPtr.Zero);
        Win32.PostMessage(_hwnd, Win32.WM_NULL, IntPtr.Zero, IntPtr.Zero);
        Win32.DestroyMenu(menu);

        switch (command)
        {
            case IdToggle: ToggleRequested?.Invoke(); break;
            case IdSettings: SettingsRequested?.Invoke(); break;
            case IdRefresh: RefreshRequested?.Invoke(); break;
            case IdExit: ExitRequested?.Invoke(); break;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        var data = NewData(string.Empty);
        Win32.Shell_NotifyIcon(Win32.NIM_DELETE, ref data);
        if (_icon != IntPtr.Zero) Win32.DestroyIcon(_icon);
        _source.RemoveHook(Hook);
        _source.Dispose();
    }
}
