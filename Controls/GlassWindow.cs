using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using TopBar.Interop;
using TopBar.Services;

namespace TopBar.Controls;

/// <summary>Rectangle in physical pixels, relative to the top-left corner of the primary monitor.</summary>
internal readonly record struct PhysRect(int X, int Y, int W, int H, int Radius);

/// <summary>
/// A passive topmost window that hosts one <see cref="GlassSurface"/>: no focus stealing, a rounded
/// region, and a slide for collapsing.
/// </summary>
internal class GlassWindow : Window
{
    private readonly PhysRect _rect;
    private readonly GlassSurface _surface;
    protected UIElement CardContent { get; }
    private readonly double _dpi;
    private IntPtr _hwnd;
    private bool _pressed;
    private bool _sliding;
    private double _offsetPx;

    /// <summary>How many glass windows are sliding right now. Background work stays out of their way.</summary>
    public static int SlidingCount { get; private set; }
    private GlassSettings? _pendingSettings;
    private Backdrop? _pendingBackdrop;
    private bool _haveBackdrop;
    private readonly bool _layered;
    private readonly bool _desktopLayer;
    private bool _bandHidden;
    private bool _liveWanted;
    private bool _acrylicApplied;
    private bool _acrylicOn;

    /// <summary>Set by the application in debug mode to trace when the system blur is switched.</summary>
    public static Action<string>? Debug { get; set; }

    /// <param name="layered">
    /// True for glass the user can see through, which needs a per-pixel alpha window. False for opaque
    /// glass: an ordinary window is far cheaper to update, which is what keeps the motion smooth.
    /// </param>
    /// <param name="desktopLayer">
    /// True for glass that sits on the desktop layer, below every ordinary window, so only the wallpaper
    /// is ever behind it. False for glass that floats above other windows.
    /// </param>
    public GlassWindow(PhysRect rect, UIElement content, bool layered = true, bool desktopLayer = false)
    {
        _layered = layered;
        _desktopLayer = desktopLayer;
        _rect = rect;
        _dpi = Win32.GetDpiForSystem();
        if (_dpi <= 0) _dpi = 96;
        double s = 96.0 / _dpi;

        Title = "澄";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = layered;
        Background = layered ? Brushes.Transparent : Brushes.Black;
        ShowInTaskbar = false;
        Topmost = !desktopLayer;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowActivated = false;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        Width = rect.W * s;
        Height = rect.H * s;
        Left = rect.X * s;
        Top = rect.Y * s;

        CardContent = content;
        content.Effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            BlurRadius = 4.5,
            ShadowDepth = 1,
            Opacity = 0.88,
            Color = Colors.Black,
        };
        _surface = new GlassSurface(rect, _dpi, content);
        Content = _surface.Root;

        PreviewMouseLeftButtonDown += (_, _) => _pressed = true;
        PreviewMouseLeftButtonUp += (_, _) => _pressed = false;
        MouseLeave += (_, _) => _pressed = false;
        SourceInitialized += OnSourceInitialized;
    }

    public IntPtr Handle => _hwnd;

    /// <summary>True for glass that sits on the desktop layer: only the wallpaper is ever behind it.</summary>
    public bool DesktopLayer => _desktopLayer;

    /// <summary>Puts a desktop-layer window back above the desktop and below every ordinary window.</summary>
    public void Restack()
    {
        if (_desktopLayer && !Topmost) WindowHelper.SendToDesktopLayer(_hwnd);
    }

    public new string Name => $"{_rect.X},{_rect.Y} {_rect.W}x{_rect.H}";

    public PhysRect CurrentRect => new((int)Math.Round(_rect.X + _offsetPx), _rect.Y, _rect.W, _rect.H, _rect.Radius);

    public void SetBandHidden(bool hidden)
    {
        _bandHidden = hidden;
        _surface.SetBandHidden(hidden);
    }

    /// <summary>
    /// Told by the backdrop watch: the picture behind this glass cannot be trusted right now, because
    /// something behind it is moving or could not be captured. The system blur then takes over.
    /// </summary>
    public void SetBackdropLive(bool live)
    {
        if (live == _liveWanted) return;
        _liveWanted = live;
        ApplyAcrylic();
    }

    public bool NeedsRedraw(Backdrop backdrop) => _surface.RegionChanged(backdrop);

    public virtual void Redraw() => _surface.Render();

    /// <summary>False when the process was started with --no-acrylic.</summary>
    public bool AcrylicAllowed { get; set; } = true;

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        if (_desktopLayer) WindowHelper.MakePassiveDesktopWindow(_hwnd);
        else WindowHelper.MakePassiveToolWindow(_hwnd);
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        ApplyRegion();
        if (_pendingSettings is not null) ApplyGlass(_pendingSettings, _pendingBackdrop);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // A click must never take focus away from the user's window.
        if (msg == Win32.WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(Win32.MA_NOACTIVATE);
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// Clips the window to its rounded shape. The region is one pixel larger than the body, which keeps
    /// the anti-aliased edge of the rim.
    /// </summary>
    private void ApplyRegion()
    {
        if (_hwnd == IntPtr.Zero || _rect.Radius <= 0) return;
        if (!Win32.GetWindowRect(_hwnd, out var rc)) return;

        int w = rc.right - rc.left;
        int h = rc.bottom - rc.top;
        // A see-through window keeps one extra pixel so the anti-aliased rim survives; an opaque one must
        // match the glass exactly, or its background shows in the corners.
        int pad = _layered ? 1 : 0;
        int d = _rect.Radius * 2 + 2 * pad;
        IntPtr region = Win32.CreateRoundRectRgn(-pad, -pad, w + pad + 1, h + pad + 1, d, d);
        Win32.SetWindowRgn(_hwnd, region, true);
    }

    /// <summary>
    /// Applies the look. The refracted backdrop is drawn by the surface; the system acrylic is only a
    /// fallback for when there is no backdrop snapshot to refract.
    /// </summary>
    public virtual void ApplyGlass(GlassSettings settings, Backdrop? backdrop)
    {
        _pendingSettings = settings;
        _pendingBackdrop = backdrop;
        if (_hwnd == IntPtr.Zero) return;

        _haveBackdrop = backdrop is not null && backdrop.Valid;
        _surface.Apply(settings, backdrop);
        ApplyAcrylic();
    }

    /// <summary>
    /// The system backdrop blurs whatever is behind the window live. It stands in when there is nothing
    /// to refract, and for frosted glass whose picture cannot keep up with a window moving behind it:
    /// the snapshot is hidden and the live blur takes over until things settle. Clear glass needs
    /// none of it, since it shows the screen itself.
    /// </summary>
    private void ApplyAcrylic()
    {
        if (_hwnd == IntPtr.Zero || _pendingSettings is null) return;

        double o = 1 - _pendingSettings.Alpha;
        double k = _pendingSettings.Blur / 60.0;
        bool behind = _liveWanted && !_surface.ClearMode;
        bool want = (!_haveBackdrop || behind) && AcrylicAllowed && (o > 0.02 || k > 0.02);

        // The attribute is only written when the answer changes. Writing it on every look would re-clip
        // the window twice a second for nothing, and a window that is already clipped must stay clipped.
        bool on = _acrylicOn;
        if (!_acrylicApplied || want != _acrylicOn)
        {
            bool wasOn = _acrylicOn;
            bool had = _acrylicApplied;
            // The call is made both ways: switching the backdrop off has to reach the compositor too,
            // or it would stay on under the snapshot for the rest of the session.
            on = WindowHelper.SetSystemBackdrop(_hwnd, want) && want;
            _acrylicApplied = true;
            _acrylicOn = on;
            if (!had || on != wasOn)
            {
                Debug?.Invoke($"live blur {Name}: on={on} want={want} behind={behind} backdrop={_haveBackdrop} clear={_surface.ClearMode}");
                // The backdrop covers the whole window rectangle, so the rounded shape is applied again after it.
                ApplyRegion();
            }
        }

        // The surface only lets go of its picture once the system blur really answered.
        _surface.SetLiveBlur(on);
    }

    public void SetPointer(int screenX, int screenY, double elapsedMs)
    {
        // While the window slides, following the pointer would redraw the whole glass every frame.
        if (_sliding) return;
        _surface.SetPointer(screenX, screenY, _pressed, elapsedMs);
    }

    /// <summary>Moves the window by a physical-pixel offset, which is how the collapse works.</summary>
    public void SetOffset(double pixels, bool animate = true)
    {
        double s = 96.0 / _dpi;
        double targetLeft = (_rect.X + pixels) * s;
        double targetTop = _rect.Y * s;
        int originX = (int)Math.Round(_rect.X + pixels);
        _offsetPx = pixels;

        if (!animate || !IsLoaded)
        {
            BeginAnimation(LeftProperty, null);
            BeginAnimation(TopProperty, null);
            Left = targetLeft;
            Top = targetTop;
            _surface.SetOrigin(originX, _rect.Y);
            return;
        }

        // The snapshot was released off screen. Restore it before the first
        // visible frame so the card does not change material when it lands.
        if (pixels == 0) _surface.SetOrigin(originX, _rect.Y);
        _sliding = true;
        SlidingCount++;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        BeginAnimation(LeftProperty, new DoubleAnimation(Left, targetLeft, TimeSpan.FromMilliseconds(380)) { EasingFunction = ease });
        BeginAnimation(TopProperty, new DoubleAnimation(Top, targetTop, TimeSpan.FromMilliseconds(380)) { EasingFunction = ease });

        // The backdrop is read at the final position, so the refraction is redrawn once the slide is over.
        var settle = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(430) };
        settle.Tick += (_, _) =>
        {
            settle.Stop();
            SlidingCount--;
            if (_offsetPx != pixels) return;
            _sliding = false;
            _surface.SetOrigin(originX, _rect.Y);
            Restack();
        };
        settle.Start();
    }

    public void SetVisible(bool visible)
    {
        if (visible)
        {
            if (!IsVisible) Show();
            Restack();
        }
        else if (IsVisible)
        {
            Hide();
        }
    }
}

