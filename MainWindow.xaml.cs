using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TopBar.Controls;
using TopBar.Interop;
using TopBar.Services;

namespace TopBar;

public partial class MainWindow : Window
{
    private const double BarHeightDip = 32;
    /// <summary>How far the bar sits in from the left and right edges, and from the top of its strip.</summary>
    private const int BarInsetX = 12;
    private const int BarInsetTop = 6;
    /// <summary>The corner radius of the bar. All three are physical pixels, like the radii of the other glass.</summary>
    private const int BarRadius = 14;
    private static readonly CultureInfo ZhCn = CultureInfo.GetCultureInfo("zh-CN");

    private readonly SystemMonitor _monitor = new();
    private readonly AudioService _audio = new();
    private readonly MouseHook _mouseHook = new();
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _fullScreenTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _appBarFullScreenTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer _hoverCloseTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };

    private IntPtr _hwnd;
    private AppBarController? _appBar;
    private int _appBarCallbackMessage;
    private Win32.RECT _barRect;
    private bool _applyingPlacement;
    private bool _closing;
    private IntPtr _trayWindow;

    private PanelWindow? _panel;
    private FrameworkElement? _panelOwner;
    private bool _panelClosesOnHoverOut;

    private bool _useAppBar;
    private bool _acrylic;
    private double _alpha = 1.0;
    private double _blur;
    private GlassSettings? _settings;
    private Backdrop? _backdrop;
    private GlassSurface? _surface;
    private bool _bandHidden;
    private bool _liveWanted;
    private PhysRect _surfaceRect;
    private bool _barVisible = true;
    /// <summary>What the application asks for: the user has not hidden the bar and it is not standing down.</summary>
    private bool _appWantsVisible = true;
    private bool _suspended;
    private bool _appBarFullScreen;
    private int _fullScreenHits;
    private int _fullScreenMisses;
    /// <summary>True while something covers the whole screen, by the shell's word or by our own reading.</summary>
    private bool _shellFullScreen;
    private bool _detectorFullScreen;
    private bool _fullScreenHidden;
    /// <summary>True while a maximized window is up: the bar steps aside and stays away.</summary>
    private bool _autoHidden;
    /// <summary>True while a maximized window is up: the bar floats over it instead of reserving a strip.</summary>
    private bool _overlay;
    private bool _lastOverlay;
    private int _slideToken;
    private readonly DispatcherTimer _maximizeTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };

    private bool _debug;
    private string _debugLogPath = string.Empty;

    private VolumeGlyph? _barGlyph;
    private VolumeGlyph? _muteGlyph;
    private Slider? _volumeSlider;
    private TextBlock? _volumeValueText;
    private bool _updatingVolumeUi;

    private readonly SolidColorBrush _stripInk=new(Colors.White);
    public MainWindow()
    {
        InitializeComponent();

        Root.Resources["StripInk"]=_stripInk;
        Root.Resources["StripMuted"]=_stripInk;
        _barGlyph = new VolumeGlyph(_stripInk);
        VolItemPanel.Children.Insert(0, _barGlyph.Element);

        var args = Environment.GetCommandLineArgs();
        _useAppBar = !args.Contains("--overlay");
        _acrylic = !args.Contains("--no-acrylic");
        _debug = args.Contains("--debug");
        if (_debug)
        {
            _debugLogPath = Path.Combine(AppContext.BaseDirectory, "topbar-debug.log");
            File.WriteAllText(_debugLogPath, string.Empty);
        }

        _tick.Tick += OnTick;
        _fullScreenTimer.Tick += OnFullScreenTick;
        _appBarFullScreenTimer.Tick += OnAppBarFullScreenTick;
        _maximizeTimer.Tick += OnMaximizeTick;
        _hoverCloseTimer.Tick += OnHoverCloseTick;
        _mouseHook.MouseDown += OnGlobalMouseDown;
        _audio.VolumeChanged += OnAudioVolumeChanged;

        // A control must never pull keyboard focus onto the bar: that would take focus from the user's window.
        PreviewGotKeyboardFocus += (_, e) => e.Handled = true;

        Closing += OnClosing;
        Loaded += (_, _) =>
        {
            _tick.Start();
            _fullScreenTimer.Start();
            _maximizeTimer.Start();
        };
    }

    // ---------- window setup ----------

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _hwnd = new WindowInteropHelper(this).Handle;
        WindowHelper.MakePassiveToolWindow(_hwnd);
        _appBar = new AppBarController(_hwnd);
        _appBarCallbackMessage = _appBar.CallbackMessage;
        _appBar.Log = DebugLog;
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);

        ApplyPlacement();
        BuildSurface();
        ApplyBackdrop();
        _trayWindow = Win32.FindWindow("Shell_TrayWnd", null);

        _monitor.Sample();
        UpdateMetricsUi();
        UpdateClockUi();
        UpdateVolumeUi();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            // Clicking the bar must never move focus away from the user's window.
            case Win32.WM_MOUSEACTIVATE:
                handled = true;
                return new IntPtr(Win32.MA_NOACTIVATE);

            case Win32.WM_DISPLAYCHANGE:
            case Win32.WM_SETTINGCHANGE:
            case Win32.WM_DPICHANGED:
                ApplyPlacement();
                break;
        }

        if (msg == _appBarCallbackMessage && _appBarCallbackMessage != 0)
        {
            int notification = wParam.ToInt32();
            DebugLog($"appbar notification {notification} lParam={lParam}");
            if (notification == Win32.ABN_FULLSCREENAPP)
            {
                // The shell sometimes posts a true/false pair within a few milliseconds; let it settle.
                _appBarFullScreen = lParam != IntPtr.Zero;
                _appBarFullScreenTimer.Stop();
                _appBarFullScreenTimer.Start();
            }
            else if (notification == Win32.ABN_POSCHANGED)
            {
                ApplyPlacement();
            }
            handled = true;
        }

        return IntPtr.Zero;
    }

    /// <summary>
    /// Puts the bar on the top edge of the primary monitor. In AppBar mode the shell is asked for the strip first,
    /// so maximized windows stop below it; in overlay mode the bar simply sits on top of everything.
    /// </summary>
    private void ApplyPlacement()
    {
        // While hidden the strip stays reserved, so there is nothing to move or renegotiate. Over a
        // maximized window the bar floats instead, and ShowOverlay keeps its place.
        if (_hwnd == IntPtr.Zero || _applyingPlacement || !_barVisible || _closing || _overlay) return;
        _applyingPlacement = true;
        try
        {
            int screenWidth = Win32.GetSystemMetrics(Win32.SM_CXSCREEN);
            uint dpi = Win32.GetDpiForWindow(_hwnd);
            if (dpi == 0) dpi = 96;
            int barHeight = (int)Math.Round(BarHeightDip * dpi / 96.0);

            // The shell is asked for a strip taller than the bar, and the bar sits inside it with a margin,
            // so its rounded corners are not cut off by the edges of the screen.
            var strip = new Win32.RECT { left = 0, top = 0, right = screenWidth, bottom = barHeight + BarInsetTop };
            if (_useAppBar && _barVisible)
                strip = _appBar!.Register(strip);

            var target = new Win32.RECT
            {
                left = strip.left + BarInsetX,
                top = strip.top + BarInsetTop,
                right = strip.right - BarInsetX,
                bottom = strip.top + BarInsetTop + barHeight,
            };

            Width = (target.right - target.left) * 96.0 / dpi;
            Height = (target.bottom - target.top) * 96.0 / dpi;
            Left = target.left * 96.0 / dpi;
            Top = target.top * 96.0 / dpi;

            bool moved = target.left != _barRect.left || target.top != _barRect.top ||
                         target.right != _barRect.right || target.bottom != _barRect.bottom;
            if (moved)
            {
                Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST,
                    target.left, target.top, target.right - target.left, target.bottom - target.top,
                    Win32.SWP_NOACTIVATE | (_barVisible ? Win32.SWP_SHOWWINDOW : 0));
                _barRect = target;
            }
            DebugLog($"placement appBar={_useAppBar} visible={_barVisible} target=({target.left},{target.top},{target.right},{target.bottom}) workarea={WorkAreaText()}");
            _surface?.SetRect(new PhysRect(target.left, target.top, target.right - target.left, target.bottom - target.top, BarRadius));
        }
        finally
        {
            _applyingPlacement = false;
        }
    }

    /// <summary>Puts the bar's content inside the same glass surface the other elements use.</summary>
    private void BuildSurface()
    {
        if (_surface is not null || _hwnd == IntPtr.Zero) return;

        uint dpi = Win32.GetDpiForWindow(_hwnd);
        if (dpi == 0) dpi = 96;
        int barHeight = (int)Math.Round(BarHeightDip * dpi / 96.0);
        _surfaceRect = new PhysRect(BarInsetX, BarInsetTop,
            Win32.GetSystemMetrics(Win32.SM_CXSCREEN) - 2 * BarInsetX, barHeight, BarRadius);
        _surface = new GlassSurface(_surfaceRect, dpi, content: null);
        Host.Children.Clear();
        _surface.SetContent(Root);
        Host.Children.Add(_surface.Root);
    }

    private void ApplyBackdrop()
    {
        if (_hwnd == IntPtr.Zero) return;

        // The surface refracts the backdrop snapshot. The system acrylic is only a fallback for when
        // there is no snapshot to refract.
        bool haveBackdrop = _backdrop is not null && _backdrop.Valid;
        if (_settings is not null) _surface?.Apply(_settings, _backdrop);

        double o = 1 - _alpha, k = _blur / 60.0;
        // While a window moves behind the bar its snapshot cannot keep up, so the system's live blur
        // takes over until things settle, exactly as it does for the panel and the widgets.
        bool behind = _liveWanted && !(_surface?.ClearMode ?? false);
        bool wantBackdrop = (!haveBackdrop || behind) && _acrylic && (o > 0.02 || k > 0.02);
        // Both ways, so that switching the backdrop off really reaches the compositor.
        bool on = WindowHelper.SetSystemBackdrop(_hwnd, wantBackdrop) && wantBackdrop;
        _surface?.SetLiveBlur(on);
        // Over a maximized window the bar sits on top of that window's own title bar, so it is given a
        // base of its own to stay readable; with the strip to itself it keeps the glass look.
        if (_overlay)
            Root.Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x1F, 0x1F, 0x1F));
        else
            // The surface already carries its own faint base, so the bar adds none of its own.
            Root.Background = Brushes.Transparent;
    }

    /// <summary>Applies the look chosen in the settings window.</summary>
    internal void ApplyGlass(GlassSettings settings, Backdrop? backdrop)
    {
        _settings = settings;
        _backdrop = backdrop;
        bool light=settings.Theme=="frost";
        _stripInk.Color=light?Color.FromRgb(19,42,65):Colors.White;
        if(StripContent.Effect is System.Windows.Media.Effects.DropShadowEffect effect)
        {
            if(effect.IsFrozen) StripContent.Effect=effect=effect.Clone();
            effect.Opacity=light?0:.44;
        }
        _alpha = settings.Alpha;
        _blur = settings.Blur;
        ApplyBackdrop();
    }

    public void SetVisible(bool visible)
    {
        _appWantsVisible = visible;
        ApplyBarVisibility();
    }

    public void SetPointer(int screenX, int screenY, double elapsedMs) => _surface?.SetPointer(screenX, screenY, IsMouseOver && Mouse.LeftButton == MouseButtonState.Pressed, elapsedMs);

    public IntPtr Handle => _hwnd;

    internal PhysRect CurrentRect => new(_barRect.left, _barRect.top,
        _barRect.right - _barRect.left, _barRect.bottom - _barRect.top, BarRadius);

    public void SetBandHidden(bool hidden)
    {
        // The watch asks twice a second whether anything changed. Redrawing the refraction when nothing
        // did costs a whole window surface every time, so the answer is only acted on when it flips.
        if (hidden == _bandHidden) return;
        _bandHidden = hidden;
        _surface?.SetBandHidden(hidden);
    }

    /// <summary>Told by the backdrop watch that the picture behind the bar cannot be trusted right now.</summary>
    public void SetBackdropLive(bool live)
    {
        if (live == _liveWanted) return;
        _liveWanted = live;
        ApplyBackdrop();
    }

    internal bool NeedsRedraw(Backdrop backdrop) => _surface?.RegionChanged(backdrop) ?? false;

    internal void Redraw() => _surface?.Render();

    public Action? SettingsRequested { get; set; }

    public Action? ExitRequested { get; set; }

    private void DebugLog(string message)
    {
        if (!_debug) return;
        try
        {
            File.AppendAllText(_debugLogPath, $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}");
        }
        catch
        {
            // tracing must never take the bar down
        }
    }

    private static string WorkAreaText()
    {
        var rc = new Win32.RECT();
        return Win32.SystemParametersInfo(Win32.SPI_GETWORKAREA, 0, ref rc, 0)
            ? $"({rc.left},{rc.top},{rc.right},{rc.bottom})"
            : "?";
    }

    /// <summary>
    /// While another program has the whole screen the bar has nothing to show and nothing to measure,
    /// so its timers stop and it lets go of the picture behind its glass. The application drives this;
    /// the bar's own full-screen watch stays out of the way until it is told to resume.
    /// </summary>
    public void SetSuspended(bool suspended)
    {
        _suspended = suspended;
        if (suspended)
        {
            _tick.Stop();
            _fullScreenTimer.Stop();
            _appBarFullScreenTimer.Stop();
            _maximizeTimer.Stop();
            ClosePanel();
            _surface?.Release();
            ApplyBarVisibility();
            return;
        }

        _tick.Start();
        _fullScreenTimer.Start();
        _maximizeTimer.Start();
        ApplyBarVisibility();
    }

    /// <summary>
    /// Shows or hides the bar from everything that has a say: the application, a full-screen app, and a
    /// maximized window that wants the whole screen.
    /// </summary>
    private void ApplyBarVisibility()
    {
        bool show = _appWantsVisible && !_fullScreenHidden && !_autoHidden;
        // Nothing may bring the bar back while the whole program is standing down for a full-screen app.
        if (_suspended && show) return;

        bool overlayChanged = _overlay != _lastOverlay;
        _lastOverlay = _overlay;
        if (show == _barVisible)
        {
            // The bar is already up; only the strip it reserves may have to change. Going over a
            // maximized window the strip is given back at once, whether or not the pointer is at the top,
            // and whether or not the bar itself is showing.
            if (overlayChanged)
            {
                if (_overlay) _appBar?.Unregister();
                if (_barVisible) { ApplyPlacement(); ApplyBackdrop(); }
            }
            return;
        }

        _barVisible = show;
        ClosePanel();
        DebugLog($"bar visible={show} app={_appWantsVisible} full={_fullScreenHidden} auto={_autoHidden} overlay={_overlay}");

        if (show)
        {
            if (_overlay) ShowOverlay(animate: true);
            else { ApplyPlacement(); Show(); }
            ApplyBackdrop();
        }
        else
        {
            // A maximized window gets the whole screen back, so the strip is released while the bar is
            // away. For a full-screen app the strip stays reserved: unregistering and registering again
            // makes the shell replay its full-screen notification.
            if (_autoHidden) _appBar?.Unregister();
            HideBar(animate: _autoHidden);
        }
    }


    /// <summary>Puts the bar over the top edge without asking the shell for a strip, sliding it in.</summary>
    private void ShowOverlay(bool animate)
    {
        int screenWidth = Win32.GetSystemMetrics(Win32.SM_CXSCREEN);
        uint dpi = Win32.GetDpiForWindow(_hwnd);
        if (dpi == 0) dpi = 96;
        double s = 96.0 / dpi;
        int barHeight = (int)Math.Round(BarHeightDip * dpi / 96.0);

        double restTop = BarInsetTop * s;
        BeginAnimation(TopProperty, null);
        Left = BarInsetX * s;
        Width = (screenWidth - 2 * BarInsetX) * s;
        Height = BarHeightDip;
        Top = animate ? -BarHeightDip : restTop;
        _barRect = new Win32.RECT
        {
            left = BarInsetX,
            top = BarInsetTop,
            right = screenWidth - BarInsetX,
            bottom = BarInsetTop + barHeight,
        };
        _surface?.SetRect(new PhysRect(BarInsetX, BarInsetTop, screenWidth - 2 * BarInsetX, barHeight, BarRadius));
        Show();
        if (!animate) return;

        int token = ++_slideToken;
        var slide = new DoubleAnimation(-BarHeightDip, restTop, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        slide.Completed += (_, _) => { if (token == _slideToken) { BeginAnimation(TopProperty, null); Top = restTop; } };
        BeginAnimation(TopProperty, slide);
    }

    private void HideBar(bool animate)
    {
        if (!animate)
        {
            BeginAnimation(TopProperty, null);
            Hide();
            return;
        }

        int token = ++_slideToken;
        var slide = new DoubleAnimation(Top, -BarHeightDip, TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        };
        slide.Completed += (_, _) =>
        {
            if (token != _slideToken || _barVisible) return;
            BeginAnimation(TopProperty, null);
            Hide();
        };
        BeginAnimation(TopProperty, slide);
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        // The shell posts notifications while we let go of the strip; they must not register it again.
        _closing = true;
        _tick.Stop();
        _fullScreenTimer.Stop();
        _appBarFullScreenTimer.Stop();
        _maximizeTimer.Stop();
        ClosePanel();
        _appBar?.Unregister();
        _mouseHook.Dispose();
        _audio.Dispose();
    }

    // ---------- periodic updates ----------

    /// <summary>
    /// A restarted shell forgets our reservation, so register again when the taskbar window is a new one.
    /// </summary>
    private void EnsureShellAlive()
    {
        IntPtr tray = Win32.FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero || tray == _trayWindow) return;
        _trayWindow = tray;
        if (!_useAppBar || !_barVisible || _closing) return;

        DebugLog("shell restarted, registering the app bar again");
        _appBar?.Unregister();
        ApplyPlacement();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        EnsureShellAlive();
        _monitor.Sample();
        UpdateMetricsUi();
        UpdateClockUi();

        // Volume is event driven; poll only when the device would not notify us.
        if (!_audio.CallbackRegistered)
            UpdateVolumeUi();
    }

    private void OnFullScreenTick(object? sender, EventArgs e)
    {
        bool fullScreen = FullScreenDetector.IsFullScreenActive(_hwnd, out _);
        if (fullScreen)
        {
            _fullScreenHits++;
            _fullScreenMisses = 0;
        }
        else
        {
            _fullScreenMisses++;
            _fullScreenHits = 0;
        }

        // Two consecutive readings, so a one-off blip does not make the bar flicker.
        bool detected = _detectorFullScreen;
        if (_fullScreenHits >= 2) detected = true;
        else if (_fullScreenMisses >= 2) detected = false;
        if (detected == _detectorFullScreen) return;

        _detectorFullScreen = detected;
        SyncFullScreen();
    }

    private void OnAppBarFullScreenTick(object? sender, EventArgs e)
    {
        _appBarFullScreenTimer.Stop();
        if (_suspended) return;
        _shellFullScreen = _appBarFullScreen;
        SyncFullScreen();
    }

    private void SyncFullScreen()
    {
        bool hidden = _shellFullScreen || _detectorFullScreen;
        if (hidden == _fullScreenHidden) return;
        _fullScreenHidden = hidden;
        ApplyBarVisibility();
    }

    /// <summary>
    /// A maximized window wants the whole screen, so the bar steps aside and gives the strip back. It
    /// stays away for as long as the window is maximized: the pointer no longer brings it back.
    /// </summary>
    private void OnMaximizeTick(object? sender, EventArgs e)
    {
        if (_suspended || _closing) return;

        bool maximized = IsAnyMaximized();
        // A shell notification that still says full screen after the strip was given back is stale: the
        // shell replayed it. It is only dropped on the way out of the overlay, so a real full-screen app
        // is never second-guessed before our own reading confirms it.
        if (_lastOverlay && !maximized && !_detectorFullScreen && _shellFullScreen)
        {
            _shellFullScreen = false;
            SyncFullScreen();
        }

        // A maximized window keeps the whole screen for as long as it is up, so the bar steps aside and
        // stays away. It used to slide back in when the pointer reached the top edge; that is gone.
        bool auto = maximized;

        if (auto == _autoHidden && maximized == _overlay) return;
        _autoHidden = auto;
        _overlay = maximized;
        ApplyBarVisibility();
    }

    /// <summary>
    /// True when a window of another program fills the screen, short of a real full screen. Every
    /// visible window is looked at, not only the one in front: a maximized window that loses the focus
    /// is still on screen, and giving the strip back and taking it again would resize it twice.
    /// </summary>
    private static bool IsAnyMaximized()
    {
        bool found = false;
        Win32.EnumWindows((hwnd, _) =>
        {
            if (found) return false;
            if (!Win32.IsWindowVisible(hwnd) || Win32.IsIconic(hwnd)) return true;

            var name = new System.Text.StringBuilder(64);
            if (Win32.GetClassName(hwnd, name, name.Capacity) > 0)
            {
                string cls = name.ToString();
                if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;
                if (cls.StartsWith("HwndWrapper[LiquidGlass", StringComparison.Ordinal)) return true;
            }

            if (!Win32.IsZoomed(hwnd)) return true;
            found = true;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    private void UpdateMetricsUi()
    {
        CpuText.Text = $"CPU {_monitor.CpuPercent:0}%";
        MemText.Text = $"内存 {_monitor.MemoryPercent:0}%";
        NetText.Text = _monitor.NetworkAvailable
            ? $"↑ {FormatRate(_monitor.NetUpBytesPerSecond)}  ↓ {FormatRate(_monitor.NetDownBytesPerSecond)}"
            : "↑ —  ↓ —";
    }

    private static string FormatRate(double bytesPerSecond)
    {
        if (bytesPerSecond < 1024) return $"{bytesPerSecond:0} B/s";
        if (bytesPerSecond < 1024 * 1024) return $"{bytesPerSecond / 1024:0} KB/s";
        return $"{bytesPerSecond / (1024 * 1024):0.0} MB/s";
    }

    private void UpdateClockUi()
    {
        var now = DateTime.Now;
        ClockText.Text = now.ToString("HH:mm");
        DateText.Text = now.ToString("M月d日  ddd", ZhCn);
    }

    private void OnAudioVolumeChanged() => UpdateVolumeUi();

    private void UpdateVolumeUi()
    {
        VolText.Text = _audio.Available ? $"{Math.Round(_audio.Volume * 100):0}%" : "—";
        _barGlyph?.SetLevel(_audio.Available ? LevelOf(_audio.Volume, _audio.Muted) : 0);
        SyncVolumePanel();
    }

    /// <summary>0 = muted, 1 to 3 = how many sound waves the icon shows.</summary>
    private static int LevelOf(float volume, bool muted) =>
        muted || volume <= 0.001f ? 0
        : volume < 0.34f ? 1
        : volume < 0.67f ? 2
        : 3;

    // ---------- panels ----------

    private void OpenPanel(FrameworkElement content, int anchorX, int anchorY, bool alignRight,
        FrameworkElement? owner, bool closeOnHoverOut)
    {
        ClosePanel();

        var panel = new PanelWindow();
        panel.RootBorder.Child = content;
        panel.MouseLeftPanel += StartHoverClose;
        _panel = panel;
        _panelOwner = owner;
        _panelClosesOnHoverOut = closeOnHoverOut;
        panel.ShowAt(anchorX, anchorY, alignRight);
        _mouseHook.Start();
    }

    private void ClosePanel()
    {
        _hoverCloseTimer.Stop();
        _mouseHook.Stop();

        _volumeSlider = null;
        _volumeValueText = null;
        _muteGlyph = null;

        PanelWindow? panel = _panel;
        _panel = null;
        _panelOwner = null;
        _panelClosesOnHoverOut = false;
        panel?.Close();
    }

    /// <summary>A click outside both the panel and the bar dismisses the panel.</summary>
    private void OnGlobalMouseDown(int x, int y)
    {
        if (_panel is null) return;
        if (Contains(_panel.PixelRect, x, y) || Contains(_barRect, x, y)) return;
        ClosePanel();
    }

    private static bool Contains(Win32.RECT rect, int x, int y) =>
        x >= rect.left && x < rect.right && y >= rect.top && y < rect.bottom;

    private void StartHoverClose()
    {
        if (_panelClosesOnHoverOut)
            _hoverCloseTimer.Start();
    }

    private void OnHoverCloseTick(object? sender, EventArgs e)
    {
        _hoverCloseTimer.Stop();
        if (_panel is null || !_panelClosesOnHoverOut) return;
        if (!_panel.IsMouseOver && (_panelOwner is null || !_panelOwner.IsMouseOver))
            ClosePanel();
    }

    // ---------- volume panel ----------

    private void OpenSettings(object sender, RoutedEventArgs e)
    {
        ClosePanel();
        SettingsRequested?.Invoke();
    }

    private void VolItem_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_panel is not null && ReferenceEquals(_panelOwner, VolItem))
        {
            ClosePanel();
            return;
        }

        var anchor = VolItem.PointToScreen(new Point(VolItem.ActualWidth, VolItem.ActualHeight));
        OpenPanel(BuildVolumePanel(), (int)anchor.X, _barRect.bottom, alignRight: true,
            owner: VolItem, closeOnHoverOut: true);
    }

    private void VolItem_MouseLeave(object sender, MouseEventArgs e) => StartHoverClose();

    private FrameworkElement BuildVolumePanel()
    {
        var root = new StackPanel { Width = 260 };

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = new TextBlock
        {
            Text = "音量",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)FindResource("BarTextBrush"),
        };
        Grid.SetColumn(title, 0);

        _muteGlyph = new VolumeGlyph((Brush)FindResource("BarTextBrush"));
        _muteGlyph.Element.Cursor = Cursors.Hand;
        _muteGlyph.Element.ToolTip = "静音 / 取消静音";
        _muteGlyph.Element.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            _audio.SetMuted(!_audio.Muted);
            if (!_audio.CallbackRegistered) UpdateVolumeUi();
        };
        AutomationProperties.SetAutomationId(_muteGlyph.Element, "MuteIcon");
        Grid.SetColumn(_muteGlyph.Element, 1);

        header.Children.Add(title);
        header.Children.Add(_muteGlyph.Element);
        root.Children.Add(header);

        var row = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _volumeSlider = new Slider
        {
            Style = (Style)FindResource("GlassSlider"),
            Minimum = 0,
            Maximum = 100,
            VerticalAlignment = VerticalAlignment.Center,
            IsMoveToPointEnabled = true,
            IsSnapToTickEnabled = true,
            TickFrequency = 1,
        };
        _volumeSlider.ValueChanged += OnVolumeSliderChanged;
        AutomationProperties.SetAutomationId(_volumeSlider, "VolumeSlider");
        Grid.SetColumn(_volumeSlider, 0);

        _volumeValueText = new TextBlock
        {
            MinWidth = 40,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)FindResource("BarTextBrush"),
        };
        Grid.SetColumn(_volumeValueText, 1);

        row.Children.Add(_volumeSlider);
        row.Children.Add(_volumeValueText);
        root.Children.Add(row);

        var settings = new Button
        {
            Content = "打开声音设置",
            Style = (Style)FindResource("FlatButtonStyle"),
            Margin = new Thickness(-10, 10, -10, -6),
        };
        settings.Click += (_, _) =>
        {
            ClosePanel();
            OpenShell("ms-settings:sound");
        };
        root.Children.Add(settings);

        SyncVolumePanel();
        return root;
    }

    private void OnVolumeSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_volumeValueText is not null)
            _volumeValueText.Text = $"{(int)Math.Round(e.NewValue)}%";

        if (_updatingVolumeUi) return;
        _audio.SetVolume((float)(e.NewValue / 100.0));
        if (!_audio.CallbackRegistered) UpdateVolumeUi();
    }

    private void SyncVolumePanel()
    {
        if (_volumeSlider is null) return;

        _updatingVolumeUi = true;
        try
        {
            // Do not fight the user's drag with a value pushed from the device.
            if (!_volumeSlider.IsMouseCaptureWithin && _audio.Available)
                _volumeSlider.Value = Math.Round(_audio.Volume * 100);

            if (_volumeValueText is not null)
                _volumeValueText.Text = _audio.Available ? $"{Math.Round(_audio.Volume * 100):0}%" : "—";
            _muteGlyph?.SetLevel(_audio.Available ? LevelOf(_audio.Volume, _audio.Muted) : 0);
        }
        finally
        {
            _updatingVolumeUi = false;
        }
    }

    // ---------- right-click menu ----------

    private void Root_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_panel is not null && _panelOwner is null)
        {
            ClosePanel();
            return;
        }

        Win32.GetCursorPos(out var cursor);
        OpenPanel(BuildMenuPanel(), cursor.X, cursor.Y, alignRight: false,
            owner: null, closeOnHoverOut: false);
    }

    private FrameworkElement BuildMenuPanel()
    {
        var root = new StackPanel { Width = 230 };
        root.Children.Add(MenuButton("MenuPlacement", $"占位模式：{(_useAppBar ? "AppBar" : "覆盖式")}", "点击切换", TogglePlacementMode));
        root.Children.Add(MenuButton("MenuSettings", "设置…", null, () => SettingsRequested?.Invoke()));
        root.Children.Add(MenuButton("MenuFolder", "打开程序所在文件夹", null,
            () => OpenShell(AppContext.BaseDirectory)));
        root.Children.Add(MenuButton("MenuQuit", "退出", null, () => ExitRequested?.Invoke()));
        return root;
    }

    private Button MenuButton(string automationId, string text, string? hint, Action action)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new TextBlock
        {
            Text = text,
            Foreground = (Brush)FindResource("BarTextBrush"),
        });
        if (hint is not null)
        {
            content.Children.Add(new TextBlock
            {
                Text = hint,
                Margin = new Thickness(8, 0, 0, 0),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)FindResource("BarMutedTextBrush"),
            });
        }

        var button = new Button { Content = content, Style = (Style)FindResource("FlatButtonStyle") };
        AutomationProperties.SetAutomationId(button, automationId);
        button.Click += (_, _) =>
        {
            ClosePanel();
            action();
        };
        return button;
    }

    private void TogglePlacementMode()
    {
        _useAppBar = !_useAppBar;
        if (!_useAppBar)
            _appBar?.Unregister();
        if (_barVisible)
            ApplyPlacement();
    }

    private static void OpenShell(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
    }
}
