using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using TopBar.Services;

namespace TopBar.Controls;

/// <summary>
/// The look of one piece of glass: the refracted backdrop, the frosted veil, the light-side rim and the
/// inner glow, plus the motion that follows the pointer. A window only hosts it.
/// </summary>
internal sealed class GlassSurface
{
    /// <summary>How far the glow reaches, and how far away the pointer still turns the light.</summary>
    private const double Reach = 170;
    private int _overscan = 24;
    private readonly PointerLens _lens = new();
    private readonly MatrixTransform _deform = new();
    private readonly Border _spark = new() { IsHitTestVisible = false };
    private readonly RadialGradientBrush _sparkBrush = new()
    {
        MappingMode = BrushMappingMode.Absolute,
        GradientStops =
        {
            new GradientStop(Color.FromArgb(255, 255, 255, 255), 0),
            new GradientStop(Color.FromArgb(190, 226, 252, 255), 0.36),
            new GradientStop(Color.FromArgb(0, 164, 228, 255), 1)
        }
    };
    private double _x, _y, _vx, _vy, _pressure, _speed, _hover, _hoverSpeed;
    private bool _moving;
    private readonly Grid _optics = new() { IsHitTestVisible = false };

    private PhysRect _rect;
    private readonly double _scale;
    private readonly Border _body = new();
    private readonly Image _refract = new();
    private Brush _tint = Brushes.Transparent;
    private readonly Border _veil = new();
    private readonly Image _shade = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private WriteableBitmap? _shadeMap;
    private byte[] _shadePixels = [];
    private bool _hasPicture;
    private readonly Border _sheen = new();
    private readonly Border _glow = new();
    private readonly Border _rimLight = new();
    private readonly Border _rimsoft = new();
    private readonly Border _reflection = new() { IsHitTestVisible = false };
    private readonly Border _rimDark = new();
    private readonly RadialGradientBrush _glowBrush;
    private readonly TranslateTransform _glowMove = new();
    private double _glowW, _glowH;
    private readonly LinearGradientBrush _rimLightBrush = new();
    private readonly LinearGradientBrush _rimDarkBrush = new();

    private readonly Grid _host = new();
    private readonly Grid _glass = new();
    private readonly Grid _top = new();
    private readonly Grid _rimLayer = new();

    private WriteableBitmap? _bitmap;
    private byte[] _pixels = Array.Empty<byte>();
    private GlassSettings? _settings;
    private Backdrop? _backdrop;
    private int _originX, _originY;
    private double _rim = 1;
    private double _angle = 0;
    private bool _clearMode;
    private bool _bandHidden;
    private bool _liveBlur;

    public GlassSurface(PhysRect rect, double dpi, UIElement? content)
    {
        _rect = rect;
        _scale = 96.0 / dpi;
        _originX = rect.X;
        _originY = rect.Y;

        var corner = new CornerRadius(rect.Radius * _scale);
        foreach (var layer in new[] { _body, _veil, _sheen, _glow, _rimLight, _rimDark })
            layer.CornerRadius = corner;

        _glowBrush = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.40, 0.32),
            Center = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5,
        };
        _glowBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x47, 0xF3, 0xFD, 0xFF), 0));
        _glowBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x16, 0xCD, 0xEF, 0xFF), 0.45));
        _glowBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x05, 0xC4, 0xDF, 0xFF), 0.65));
        _glowBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1));
        // The glow is a fixed picture that is moved and faded, never redrawn: its gradient never changes,
        // so the only work per frame is placing a cached bitmap.
        _glow.Background = _glowBrush;
        _glow.Opacity = 0;
        _glow.CacheMode = new BitmapCache { EnableClearType = false };
        _glow.RenderTransform = _glowMove;
        _glow.HorizontalAlignment = HorizontalAlignment.Left;
        _glow.VerticalAlignment = VerticalAlignment.Top;
        SizeGlow();

        // The specular reflection follows the contour, including the lower lip.
        _sheen.Background = new LinearGradientBrush
        {
            StartPoint = new Point(0.25, 0), EndPoint = new Point(0.42, 1),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(47, 224, 245, 255), 0),
                new GradientStop(Color.FromArgb(15, 216, 237, 255), 0.16),
                new GradientStop(Color.FromArgb(3, 187, 218, 255), 0.42),
                new GradientStop(Color.FromArgb(6, 140, 191, 244), 0.84),
                new GradientStop(Color.FromArgb(27, 184, 221, 255), 1)
            }
        };
        _rimsoft.BorderThickness = new Thickness(2);
        _rimsoft.BorderBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(0.35, 1),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(70, 235, 251, 255), 0),
                new GradientStop(Color.FromArgb(12, 220, 233, 255), 0.32),
                new GradientStop(Color.FromArgb(8, 198, 217, 255), 0.68),
                new GradientStop(Color.FromArgb(55, 175, 213, 255), 1)
            }
        };
        // The inner reflection stays sharpest at opposite corners, even when
        // the photograph underneath is heavily frosted.
        _reflection.BorderBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(1, 1),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(112, 232, 251, 255), 0),
                new GradientStop(Color.FromArgb(24, 168, 215, 255), 0.19),
                new GradientStop(Color.FromArgb(3, 125, 198, 255), 0.35),
                new GradientStop(Color.FromArgb(22, 148, 211, 255), 0.64),
                new GradientStop(Color.FromArgb(4, 214, 241, 255), 0.77),
                new GradientStop(Color.FromArgb(94, 184, 229, 255), 1)
            }
        };
        SizeLip();

        _rimLight.BorderThickness = new Thickness(1);
        _rimLight.BorderBrush = _rimLightBrush;
        _rimDark.BorderThickness = new Thickness(1);
        _rimDark.BorderBrush = _rimDarkBrush;

        _refract.HorizontalAlignment = HorizontalAlignment.Left;
        _refract.VerticalAlignment = VerticalAlignment.Top;
        _refract.Stretch = Stretch.Fill;
        SizeRefract();

        // Keep text at native resolution. Only the optical layers move on hover.
        _glass.CacheMode = new BitmapCache { EnableClearType = false };
        _rimLayer.CacheMode = RimCached ? new BitmapCache { EnableClearType = false } : null;
        _glass.Children.Add(_body);
        _glass.Children.Add(_refract);
        _glass.Children.Add(_shade);
        _glass.Children.Add(_veil);
        _glass.Children.Add(_sheen);
        _glass.Children.Add(_reflection);
        _glass.Children.Add(_rimsoft);
        _rimLayer.IsHitTestVisible = _glow.IsHitTestVisible = false;
        _rimLayer.Children.Add(_rimLight);
        _rimLayer.Children.Add(_rimDark);
        if (content is not null) _top.Children.Insert(0, content);
        _spark.BorderBrush = _sparkBrush;
        _spark.Opacity = 0;
        _optics.Children.Add(_glass);
        _optics.Children.Add(_lens.View);
        _optics.Children.Add(_glow);
        _optics.Children.Add(_spark);
        _optics.RenderTransform = _rimLayer.RenderTransform = _deform;
        // A stable transparent hit target keeps the text and controls stationary.
        _host.Background = Brushes.Transparent;
        _host.Children.Add(_optics);
        _host.Children.Add(_top);
        _host.Children.Add(_rimLayer);
        ClipToShape();

        UpdateRimStops();
        SetLight(135);
    }

    /// <summary>Set by the application in debug mode to trace how long each refraction takes.</summary>
    public static Action<string>? Debug { get; set; }

    /// <summary>
    /// Measurement switches: each turns off one per-frame effect on its own, so the cost of that one
    /// effect can be read from the frame times without any other change.
    /// </summary>
    public static bool NoLight { get; set; }
    public static bool NoGlow { get; set; }
    public static bool NoClip { get; set; }

    /// <summary>
    /// Whether the rim keeps a cached picture of itself. Measured both ways: caching it was never
    /// slower and usually a little faster, so it stays on unless a run asks for the other way.
    /// </summary>
    public static bool RimCached { get; set; } = true;

    public Grid Root => _host;

    public void SetContent(UIElement content) => _top.Children.Insert(0, content);

    public void SetRect(PhysRect rect)
    {
        _rect = rect;
        _originX = rect.X;
        _originY = rect.Y;
        var corner = new CornerRadius(rect.Radius * _scale);
        foreach (var layer in new[] { _body, _veil, _sheen, _glow, _rimLight, _rimDark })
            layer.CornerRadius = corner;
        SizeLip();
        SizeRefract();
        SizeGlow();
        ClipToShape();
        Render();
    }

    /// <summary>Where the glass currently sits on screen, which is where it reads the backdrop from.</summary>
    public void SetOrigin(int x, int y)
    {
        if (x == _originX && y == _originY) return;
        _originX = x;
        _originY = y;
        Render();
    }

    public void Apply(GlassSettings settings, Backdrop? backdrop)
    {
        _settings = settings;
        _backdrop = backdrop;

        double k = settings.Blur / 60.0;
        // Anything from 95% transparency up counts as clear glass: a small nudge of the slider should not
        // turn the whole surface into a different material.
        _clearMode = settings.IsClear;
        bool handle = _rect.W < 50;
        byte opacity = (byte)(120 + 85 * (1 - settings.Alpha));
        _tint = settings.Theme switch
        {
            "frost" when !handle => new SolidColorBrush(Color.FromArgb((byte)(182 + 60 * (1-settings.Alpha)),239,246,255)),
            "night" => new SolidColorBrush(Color.FromArgb((byte)(172 + 65 * (1-settings.Alpha)),9,15,28)),
            "aurora" => new LinearGradientBrush(Color.FromArgb((byte)(opacity+25),76,54,131),Color.FromArgb((byte)(opacity+25),9,68,89),55),
            _ => new LinearGradientBrush(Color.FromArgb(opacity,29,56,86),Color.FromArgb((byte)(opacity+27),6,24,44),65)
        };
        _tint.Freeze();
        _body.Background = new SolidColorBrush(Color.FromArgb(_clearMode ? (byte)5 : (byte)24, 12, 20, 34));
        _sheen.Opacity = _clearMode ? 0.74 : 0.95 - 0.35 * k;
        _rim = 1 - 0.26 * k;
        UpdateRimStops();

        // A blur of a pixel or two is not worth an intermediate surface per window.
        double blur = (settings.Blur + 1.5) * _scale;
        _refract.Effect = blur > 2.0 ? new BlurEffect { Radius = blur, KernelType = KernelType.Gaussian } : null;

        // The blur fades the picture towards its own edges, so the picture has to reach further past the
        // glass than the blur reaches in.
        _overscan = Math.Clamp((int)Math.Ceiling(settings.Blur) + 10, 24, 96);
        SizeRefract();

        UpdateRefractOpacity();
        Render();
    }

    /// <summary>
    /// While a window is being dragged or resized the snapshot cannot keep up with it, so clear glass
    /// lets go of its edge band and shows the live screen everywhere. The band comes back once things
    /// settle. Frosted glass hands over to the system blur instead, which is live as well; it only
    /// keeps its own picture while nothing behind it is moving.
    /// </summary>
    public bool ClearMode => _clearMode;

    /// <summary>
    /// Told by the window: the system blur behind this glass is on. The snapshot is then hidden, or
    /// it would sit on top of a live picture and lag behind it.
    /// </summary>
    public void SetLiveBlur(bool on)
    {
        if (on == _liveBlur) return;
        _liveBlur = on;
        UpdateRefractOpacity();
        UpdateHiddenLook();
    }

    public void SetBandHidden(bool hidden)
    {
        if (hidden == _bandHidden) return;
        _bandHidden = hidden;
        Debug?.Invoke($"band hidden = {hidden}, clear = {_clearMode}");
        UpdateRefractOpacity();
        UpdateHiddenLook();
    }

    private double _opacityTarget = 1;
    private void UpdateRefractOpacity()
    {
        // The snapshot is hidden whenever it cannot be trusted: clear glass shows the screen itself,
        // frosted glass shows the system's live blur. The two reasons are independent: the live blur
        // is asked for by the backdrop watch, while the band is also dropped by the watch that looks
        // for windows behind the glass.
        double target = (_bandHidden && _clearMode) || _liveBlur ? 0 : 1;
        // Letting go of a picture that is already wrong has to be quick: the window behind the glass is
        // somewhere else by now, and a slow fade would keep the old picture on screen for most of a
        // second. Clear glass hands over to the live screen for the same reason frosted glass hands
        // over to the system blur.
        if (_opacityTarget == target) return;
        _opacityTarget=target;
        double fadeMs = target == 0 ? 30 : 220;
        _refract.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(
            target, TimeSpan.FromMilliseconds(fadeMs))
        {
            EasingFunction = new System.Windows.Media.Animation.CubicEase
            {
                EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut,
            },
        });
    }

    /// <summary>True when the backdrop behind this glass looks different from the last capture.</summary>
    public bool RegionChanged(Backdrop backdrop) =>
        backdrop.RegionChanged(_originX - _overscan, _originY - _overscan,
            _rect.W + 2 * _overscan, _rect.H + 2 * _overscan);

    public void Render()
    {
        if (_settings is null) return;
        // Collapsed panels are wholly outside the captured desktop. Do not index
        // their off-screen coordinates or keep displaying stale pixels.
        _hasPicture = _backdrop is { Valid: true } bg &&
            _originX >= 0 && _originY >= 0 && _originX + _rect.W <= bg.Width &&
            _originY + _rect.H <= bg.Height && bg.Stride >= bg.Width * 4 &&
            (long)bg.Stride * bg.Height <= bg.Pixels.Length;
        UpdateHiddenLook();
        if (!_hasPicture || _backdrop is null)
        {
            _refract.Source = null;
            return;
        }
        if (!_clearMode) UpdateShade(_backdrop);

        const int step = 2;
        int w = (_rect.W + 2 * _overscan) / step;
        int h = (_rect.H + 2 * _overscan) / step;
        if (_bitmap is null || _bitmap.PixelWidth != w || _bitmap.PixelHeight != h)
        {
            _bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
        }
        if (_refract.Source != _bitmap) _refract.Source = _bitmap;

        // The pixels are drawn into a buffer that is kept, so a redraw allocates nothing large.
        int needed = w * h * 4;
        if (_pixels.Length < needed) _pixels = new byte[needed];

        var current = new PhysRect(_originX, _originY, _rect.W, _rect.H, _rect.Radius);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        RefractRenderer.Render(_bitmap, _backdrop, current, _settings, _overscan, _rect.Radius, step, _pixels);
        Debug?.Invoke($"refract {w}x{h} {watch.Elapsed.TotalMilliseconds:0.0}ms");
    }

    /// <summary>
    /// Lets go of the refraction picture and its buffers, for when this glass is not on screen at all.
    /// The next <see cref="Apply"/> or <see cref="Render"/> builds what it needs again.
    /// </summary>
    public void Release()
    {
        _lens.Clear();
        _refract.Source = null;
        _bitmap = null;
        _shade.Source = null;
        _shadeMap = null;
        _shadePixels = [];
        _pixels = Array.Empty<byte>();
        _backdrop = null;
    }

    /// <summary>
    /// Follows the pointer: the light turns with it, and the glow
    /// lights up under it and spills onto nearby glass.
    /// </summary>
    public void SetPointer(int screenX, int screenY, bool pressed, double elapsedMs)
    {
        var amount = _settings?.Motion ?? 1;
        double w = _rect.W, h = _rect.H;
        double targetX = Math.Clamp(screenX - _originX, 0, w);
        double targetY = Math.Clamp(screenY - _originY, 0, h);
        double dx = screenX - _originX - targetX, dy = screenY - _originY - targetY;
        double distance = Math.Sqrt(dx * dx + dy * dy);
        double near = Math.Clamp(1 - distance / 112, 0, 1);
        double hover = amount * near * near * (3 - 2 * near);
        if (hover == 0 && !_moving) return;
        if (!_moving)
        {
            _x = targetX;
            _y = targetY;
            _moving = true;
        }

        // Damped springs, substepped for the same response on slow and fast displays.
        double dt = Math.Clamp(elapsedMs, 1, 64) / 1000;
        static void Follow(ref double x, ref double v, double goal, double frequency, double damping, double dt)
        {
            if (Math.Abs(goal - x) < 0.001 && Math.Abs(v) < 0.02) { x = goal; v = 0; return; }
            int steps = (int)Math.Ceiling(dt * 180);
            double h = dt / steps;
            for (int i = 0; i < steps; i++)
            {
                v += (frequency * frequency * (goal - x) - 2 * damping * frequency * v) * h;
                x += v * h;
            }
        }
        Follow(ref _hover, ref _hoverSpeed, hover, 24, 0.76, dt);
        Follow(ref _pressure, ref _speed, pressed && hover > 0 ? Math.Min(1, amount) : 0, 30, 0.53, dt);
        Follow(ref _x, ref _vx, targetX, 43, 0.80, dt);
        Follow(ref _y, ref _vy, targetY, 43, 0.80, dt);
        double x = Math.Clamp(_x, 0, w), y = Math.Clamp(_y, 0, h);
        double nx = x / w * 2 - 1, ny = y / h * 2 - 1;
        double power = Math.Clamp(_hover, 0, 1.5);
        double pressure = Math.Max(0, _pressure);

        // Draw the far side in towards the pointer, leaving the near lip anchored.
        // Position and scale are bounded in pixels even on an ultrawide status bar.
        double pullX = power * Math.Min(5, w * 0.035) * nx;
        double pullY = power * Math.Min(4, h * 0.038) * ny;
        double squeeze = Math.Min(5.5, Math.Min(w, h) * 0.045) * _pressure;
        double insetX = Math.Max(0, Math.Abs(pullX) + squeeze);
        double insetY = Math.Max(0, Math.Abs(pullY) + squeeze);
        var matrix = new Matrix(1 - 2 * insetX / w, 0, 0, 1 - 2 * insetY / h,
            (insetX + pullX) * _scale, (insetY + pullY) * _scale);
        if (_deform.Matrix != matrix) _deform.Matrix = matrix;

        if (!NoLight)
        {
            double angle = 135 + power * (48 * nx - 26 * ny);
            if (Math.Abs(angle - _angle) > 0.1 || power == 0) SetLight(angle);
            Point centre = new(x * _scale, y * _scale);
            if (_sparkBrush.Center != centre) _sparkBrush.Center = _sparkBrush.GradientOrigin = centre;
            double shine = Math.Min(1, power * 0.92 + pressure * 0.18);
            if (_spark.Opacity != shine) _spark.Opacity = shine;
        }
        if (!NoGlow)
        {
            double glow = Math.Min(1, power * 0.82 + pressure * 0.35);
            if (_glow.Opacity != glow) _glow.Opacity = glow;
            double gx = (x - _glowW / 2) * _scale, gy = (y - _glowH / 2) * _scale;
            if (_glowMove.X != gx) _glowMove.X = gx;
            if (_glowMove.Y != gy) _glowMove.Y = gy;
        }
        // Fade the lens through light frosting instead of losing it at the clear-mode boundary.
        if (_hasPicture && !_bandHidden && !_liveBlur && _settings != null)
        {
            var rect = _rect with { X = _originX, Y = _originY };
            _lens.Update(_backdrop, rect, _scale, x, y, power * _settings.Refraction * _settings.Alpha * Math.Clamp((12-_settings.Blur)/10,0,1), pressure);
        }
        if (hover == 0 && _hover == 0 && _pressure == 0)
        {
            _moving = false;
            _vx = _vy = 0;
        }
    }

    private void SizeLip()
    {
        // The host already clips the outside of the rim.
        _rimsoft.CornerRadius = _spark.CornerRadius = new CornerRadius(_rect.Radius * _scale);
        _spark.BorderThickness = new Thickness(2.4);
        _sparkBrush.RadiusX = _sparkBrush.RadiusY = 138 * _scale;
        _reflection.CornerRadius = _rimsoft.CornerRadius;
        double width = Math.Min(4, Math.Min(_rect.W, _rect.H) * _scale * 0.075);
        _reflection.BorderThickness = new Thickness(width);
        _reflection.Effect = new BlurEffect { Radius = width * 1.65 };
    }

    private void UpdateHiddenLook()
    {
        if (_settings is null) return;
        bool fallback = !_hasPicture || _liveBlur || (_bandHidden && _clearMode);
        _rimsoft.Opacity = fallback ? 0.92 : 0.66;
        _lens.Invalidate();
        _shade.Visibility = fallback || _clearMode ? Visibility.Hidden : Visibility.Visible;
        // Keep the palette independent of the photograph and the live-blur fallback.
        _veil.Background = _tint;

    }

    // One sample tile per ~24 physical pixels. WPF interpolates this very small
    // opacity mask so a bright patch can be toned down without dimming dark areas.
    private void UpdateShade(Backdrop bg)
    {
        int w = (_rect.W + 23) / 24, h = (_rect.H + 23) / 24;
        if (_shadeMap is null || _shadeMap.PixelWidth != w || _shadeMap.PixelHeight != h)
        {
            _shadeMap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
            _shadePixels = new byte[w * h * 4];
            _shade.Source = _shadeMap;
        }
        byte[] data = bg.Pixels;
        int stride = bg.Stride;
        double transmission = _settings!.Alpha;
        for (int j = 0; j < h; j++)
        for (int i = 0; i < w; i++)
        {
            int sum = 0, peak = 0;
            for (int v = 0; v < 4; v++)
            for (int u = 0; u < 4; u++)
            {
                int x = _originX + (8 * i + 2 * u + 1) * _rect.W / (8 * w);
                int y = _originY + (8 * j + 2 * v + 1) * _rect.H / (8 * h);
                int p = y * stride + x * 4;
                int light = (54 * data[p + 2] + 183 * data[p + 1] + 19 * data[p]) >> 8;
                sum += light;
                peak = Math.Max(peak, light);
            }
            double brightness = (sum / 16.0 * 0.72 + peak * 0.28) * transmission + 74 * (1 - transmission);
            int q = (j * w + i) * 4;
            _shadePixels[q] = 41;
            _shadePixels[q + 1] = 21;
            _shadePixels[q + 2] = 9;
            _shadePixels[q + 3] = (byte)Math.Clamp((brightness - 76) * 0.96, 0, 147);
        }
        _shadeMap.WritePixels(new Int32Rect(0, 0, w, h), _shadePixels, w * 4, 0);
    }

    /// <summary>
    /// The glow is an ellipse inscribed in a box no larger than the glass, so it never reaches past the
    /// glass and the box stays small enough to move cheaply.
    /// </summary>
    private void SizeGlow()
    {
        _glowW = Math.Min(1.55 * Reach, _rect.W);
        _glowH = Math.Min(1.13 * Reach, _rect.H);
        _glow.Width = _glowW * _scale;
        _glow.Height = _glowH * _scale;
    }

    private void SizeRefract()
    {
        _refract.Width = (_rect.W + 2 * _overscan) * _scale;
        _refract.Height = (_rect.H + 2 * _overscan) * _scale;
        _refract.Margin = new Thickness(-_overscan * _scale, -_overscan * _scale, 0, 0);
    }

    /// <summary>
    /// Clips everything to the rounded shape inside the window, so the square corners stay empty even
    /// when the window region is lost.
    /// </summary>
    private void ClipToShape()
    {
        if (NoClip)
        {
            _host.Clip = _optics.Clip = null;
            return;
        }

        double radius = _rect.Radius * _scale;
        _host.Clip = _optics.Clip = new System.Windows.Media.RectangleGeometry(
            new Rect(0, 0, _rect.W * _scale, _rect.H * _scale), radius, radius);
    }

    private void SetLight(double degrees)
    {
        if (degrees == _angle) return;
        _angle = degrees;
        double rad = degrees * Math.PI / 180.0;
        double vx = Math.Sin(rad), vy = -Math.Cos(rad);
        var start = new Point(0.5 - vx * 0.5, 0.5 - vy * 0.5);
        var end = new Point(0.5 + vx * 0.5, 0.5 + vy * 0.5);
        _rimLightBrush.StartPoint = start;
        _rimLightBrush.EndPoint = end;
        _rimDarkBrush.StartPoint = start;
        _rimDarkBrush.EndPoint = end;
    }

    private void UpdateRimStops()
    {
        _rimLightBrush.GradientStops.Clear();
        double[] light = { 0.98 * _rim, 0.65 * _rim, 0.18 * _rim, 0.12 * _rim, 0.76 * _rim };
        double[] lightAt = { 0, 0.2, 0.46, 0.68, 1 };
        for (int i = 0; i < light.Length; i++)
            _rimLightBrush.GradientStops.Add(new GradientStop(
                Color.FromArgb((byte)Math.Clamp(light[i] * 255, 0, 255), 0xFF, 0xFF, 0xFF), lightAt[i]));

        _rimDarkBrush.GradientStops.Clear();
        double[] dark = { 0, 0.03, 0.15, 0.02 };
        double[] darkAt = { 0, 0.4, 0.74, 1 };
        for (int i = 0; i < dark.Length; i++)
            _rimDarkBrush.GradientStops.Add(new GradientStop(
                Color.FromArgb((byte)Math.Clamp(dark[i] * 255, 0, 255), 0, 0, 0), darkAt[i]));
    }
}
