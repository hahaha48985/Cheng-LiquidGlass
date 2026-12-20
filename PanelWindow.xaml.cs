using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using TopBar.Interop;

namespace TopBar;

public partial class PanelWindow : Window
{
    public PanelWindow()
    {
        InitializeComponent();
        // Controls such as the slider and the menu buttons must not pull keyboard focus onto the panel.
        PreviewGotKeyboardFocus += (_, e) => e.Handled = true;
        MouseLeave += (_, _) => MouseLeftPanel?.Invoke();
    }

    /// <summary>Raised when the pointer leaves the panel, so the owner can start its hover-out timer.</summary>
    public event Action? MouseLeftPanel;

    /// <summary>Screen rectangle of the window in device pixels.</summary>
    internal Win32.RECT PixelRect { get; private set; }

    internal Border RootBorder => Root;

    /// <summary>
    /// Shows the panel without activating it and pins it to the given screen position (device pixels).
    /// The window is created invisible, moved into place, then faded in, so it never flashes at the wrong spot.
    /// </summary>
    public void ShowAt(int anchorX, int anchorY, bool alignRight)
    {
        Opacity = 0;
        Show();
        UpdateLayout();

        var hwnd = new WindowInteropHelper(this).Handle;
        WindowHelper.MakePassiveToolWindow(hwnd);

        uint dpi = Win32.GetDpiForWindow(hwnd);
        if (dpi == 0) dpi = 96;
        int width = (int)Math.Round(ActualWidth * dpi / 96.0);
        int height = (int)Math.Round(ActualHeight * dpi / 96.0);

        int screenWidth = Win32.GetSystemMetrics(Win32.SM_CXSCREEN);
        int screenHeight = Win32.GetSystemMetrics(Win32.SM_CYSCREEN);
        int x = alignRight ? anchorX - width : anchorX;
        x = Math.Clamp(x, 0, Math.Max(0, screenWidth - width));
        int y = Math.Clamp(anchorY, 0, Math.Max(0, screenHeight - height));

        Win32.SetWindowPos(hwnd, Win32.HWND_TOPMOST, x, y, width, height,
            Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
        PixelRect = new Win32.RECT { left = x, top = y, right = x + width, bottom = y + height };

        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(110)));
    }
}
