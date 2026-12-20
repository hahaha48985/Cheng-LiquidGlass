using System.IO;
using System.Windows;
using System.Windows.Threading;
using TopBar.Controls;
using TopBar.Interop;
using TopBar.Services;
using TopBar.Windows;

namespace TopBar;

public partial class App : Application
{
    private static Mutex? _singleInstance;

    private readonly GlassSettings _settings = GlassSettings.Load();
    private readonly TodoStore _todo = new();
    private readonly WeatherService _weather;
    private readonly Backdrop _backdrop = new();
    private readonly List<WidgetWindow> _widgets = new();

    private TrayIcon? _tray;
    private MainWindow? _bar;
    private ShortcutPanelWindow? _panel;
    private const int Edge = 12;
    private const int HandleSpace = 36;
    private int _widgetWidth, _widgetTop;
    private string _widgetLayout = "";
    private string LayoutKey => $"{_settings.WidgetWidth}/{string.Join(',',_settings.WidgetOrder)}/{string.Join(',',_settings.HiddenWidgets)}";
    private int LeftHandleTravel => -_panelRect.W - 8;
    private int RightHandleTravel => _widgetWidth + 8;
    private HandleWindow? _handleLeft;
    private HandleWindow? _handleRight;
    private SettingsWindow? _settingsWindow;
    private DispatcherTimer? _fullScreenTimer;
    private DispatcherTimer? _backdropTimer;
    private DispatcherTimer? _foreignTimer;
    private DispatcherTimer? _restackTimer;
    private bool _suspended;
    private bool _capturing, _refreshPending;
    private PhysRect _panelRect;
    private int _rightX;
    private bool _acrylicAllowed = true;
    private bool _layered = true;
    private readonly Dictionary<IntPtr, bool> _foreign = new();

    private bool _userHidden;
    private bool _fullScreenHidden;
    private bool _leftCollapsed;
    private bool _rightCollapsed;
    /// <summary>Test switch: the handles stop answering, so a measurement cannot be undone by a click.</summary>
    private bool _pinOpen;
    private bool _lookOverridden;
    private (double Alpha, double Blur) _lookSaved;
    private int _fullScreenHits;
    private int _fullScreenMisses;

    public App()
    {
        _weather = new WeatherService(_settings.City);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = new Mutex(true, "LiquidGlass.SingleInstance", out bool isFirst);
        if (!isFirst)
        {
            MessageBox.Show("「澄」已经在运行了。请在右下角托盘图标里打开设置。", "澄",
                MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            Log(args.Exception);
            args.Handled = true;
        };

        var args = Environment.GetCommandLineArgs();
        bool noAcrylic = args.Contains("--no-acrylic");

        // --look=<alpha>,<blur> tries a look without touching the saved settings: the values are put
        // back before the settings are written on exit.
        foreach (string arg in args)
            if (arg.StartsWith("--look=", StringComparison.Ordinal))
            {
                string[] parts = arg["--look=".Length..].Split(',');
                if (parts.Length == 2 &&
                    double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double alpha) &&
                    double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double blur))
                {
                    _lookSaved = (_settings.Alpha, _settings.Blur);
                    _lookOverridden = true;
                    _settings.Alpha = alpha;
                    _settings.Blur = blur;
                }
            }
        // Measurement switches, see GlassSurface: each one disables a single per-frame effect.
        GlassSurface.NoLight = args.Contains("--no-light");
        GlassSurface.NoGlow = args.Contains("--no-glow");
        GlassSurface.NoClip = args.Contains("--no-clip");
        GlassSurface.RimCached = !args.Contains("--no-rim-cache");
        if (args.Contains("--debug"))
        {
            _tracePath = Path.Combine(AppContext.BaseDirectory, "liquid-glass-trace.log");
            File.WriteAllText(_tracePath, string.Empty);
            Backdrop.Debug = Trace;
            GlassSurface.Debug = Trace;
            GlassWindow.Debug = Trace;
            _pinOpen = args.Contains("--pin-open");
            if (_pinOpen) Trace("handles pinned open");
            WeatherService.Debug = Trace;
        }

        try
        {
            BuildWindows(noAcrylic);
            _catalog.Changed+=CatalogChanged;
            _catalog.Start();
        }
        catch (Exception ex)
        {
            Log(ex);
            MessageBox.Show("启动失败：" + ex.Message, "澄", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        _tray = new TrayIcon("澄");
        _tray.ToggleRequested = ToggleAll;
        _tray.SettingsRequested = ShowSettings;
        _tray.RefreshRequested = RefreshBackdrop;
        _tray.ExitRequested = ExitApp;

        _backdrop.Update(TopRegions(), BottomRegions(), force: true);
        ApplyAll();
        UpdateVisibility();
        // Two switches for checking the settings window without the mouse: one opens it, the other
        // hands it a city the same way the button does.
        if (args.Contains("--settings")) ShowSettings();
        foreach (string arg in args)
            if (arg.StartsWith("--set-city=", StringComparison.Ordinal))
                _ = ShowSettingsAndApplyAsync(arg["--set-city=".Length..]);

        if (!args.Contains("--no-watch"))
        {
            StartFullScreenWatch();
            StartBackdropWatch();
        }
        StartPointerWatch();
        StartRestackWatch();
        _bench = Environment.GetCommandLineArgs().Contains("--bench");

        // --self-test collapses and expands the right-hand side on a timer, so the slide can be checked
        // from the trace without touching the mouse.
        if (Environment.GetCommandLineArgs().Contains("--self-test"))
        {
            var probe = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            int step = 0;
            probe.Tick += (_, _) =>
            {
                if (++step == 1) ToggleRight();
                else if (step == 2) ToggleRight();
                else probe.Stop();
            };
            probe.Start();
        }
    }

    private void BuildWindows(bool noAcrylic)
    {
        int screenWidth = Win32.GetSystemMetrics(Win32.SM_CXSCREEN);
        int screenHeight = Win32.GetSystemMetrics(Win32.SM_CYSCREEN);
        var work = new Win32.RECT();
        int workBottom = Win32.SystemParametersInfo(Win32.SPI_GETWORKAREA, 0, ref work, 0) && work.bottom > 0
            ? work.bottom
            : screenHeight;

        _bar = new MainWindow();
        _bar.SettingsRequested = ShowSettings;
        _bar.ExitRequested = ExitApp;
        _bar.Show();

        _widgetTop = _bar.CurrentRect.Y + _bar.CurrentRect.H + Edge;
        int available = Math.Max(320, workBottom - _widgetTop - Edge);
        double dpiScale = Math.Max(1, Win32.GetDpiForSystem() / 96.0);
        int panelWidth = Math.Min((int)Math.Round(400 * dpiScale), screenWidth * 2 / 5);
        _panelRect = new PhysRect(Edge, _widgetTop, panelWidth, available, 24);
        _acrylicAllowed = !noAcrylic;
        _layered = IsSeeThrough(_settings);
        BuildGlass();
    }

    /// <summary>
    /// Clear glass has to show the live screen through its middle, which needs a per-pixel alpha window.
    /// Every other preset paints an opaque picture, and an ordinary window presents that without the
    /// full-window bitmap and the layered update that a see-through one needs every frame.
    /// </summary>
    private static bool IsSeeThrough(GlassSettings settings)
    {
        // An ordinary window would present an opaque picture more cheaply in theory. Measured with the
        // cached layers in place it came out slower (9.7ms against 8.3ms a frame), so every window stays
        // layered whatever the preset.
        return true;
    }

    private void BuildGlass()
    {
        _panel = new ShortcutPanelWindow(_panelRect, _catalog, _layered, desktopLayer: true);
        _panel.Locate+=LocateIcon;
        _handleLeft = new HandleWindow(
            new PhysRect(_panelRect.X + _panelRect.W + 8, _panelRect.Y + _panelRect.H / 2 - 32, 28, 64, 14), false, _layered,
            desktopLayer: true);
        _handleLeft.Clicked = ToggleLeft;

        _widgetLayout = LayoutKey;
        var heights = new Dictionary<string, int>
        {
            ["clock"] = 108, ["weather"] = 180, ["monitor"] = 180, ["todo"] = 168
        };
        var visible = _settings.WidgetOrder.Except(_settings.HiddenWidgets).ToList();
        int total = Math.Max(1, visible.Sum(k => heights[k] + 10) - 10);
        int screenWidth = Win32.GetSystemMetrics(Win32.SM_CXSCREEN);
        double scale = Math.Min(Math.Max(1, Win32.GetDpiForSystem() / 96.0) * _settings.WidgetWidth / 240,
            Math.Min(_panelRect.H / (double)total, screenWidth / 720.0));
        int Px(int dip) => (int)Math.Round(dip * scale);
        _widgetWidth = Px(240);
        _rightX = screenWidth - Edge - _widgetWidth;
        int top = 0;
        foreach (string kind in visible)
        {
            var rect = new PhysRect(_rightX, _widgetTop + Px(top), _widgetWidth, Px(heights[kind]), Px(22));
            _widgets.Add(WidgetWindow.Create(rect, kind, _todo, _layered, kind == "weather" ? _weather : null,
                desktopLayer: true, settings: _settings));
            top += heights[kind] + 10;
        }
        _handleRight = new HandleWindow(new PhysRect(_rightX - HandleSpace, _widgetTop + Px(total / 2) - 32,
            28, 64, 14), true, _layered, desktopLayer: true);
        _handleRight.Clicked = ToggleRight;

        foreach (var window in GlassWindows())
            window.AcrylicAllowed = _acrylicAllowed;

        if (_leftCollapsed)
        {
            _panel.SetOffset(-_panelRect.W - Edge, animate: false);
            _handleLeft.SetOffset(LeftHandleTravel, animate: false);
            _handleLeft.SetPointsRight(true);
        }
        if (_rightCollapsed)
        {
            foreach (var widget in _widgets) widget.SetOffset(_widgetWidth + Edge, animate: false);
            _handleRight.SetOffset(RightHandleTravel, animate: false);
            _handleRight.SetPointsRight(false);
        }
    }

    /// <summary>
    /// Rebuilds the glass when the look crosses between see-through and opaque. Opaque glass uses an
    /// ordinary window, which costs a fraction of a layered one to update every frame.
    /// </summary>
    private void RebuildGlass(bool layered)
    {
        CloseGlass();
        _layered = layered;
        BuildGlass();
    }

    private void CloseGlass()
    {
        foreach (var window in GlassWindows()) window.Close();
        _panel = null;
        _handleLeft = null;
        _handleRight = null;
        _widgets.Clear();
        _dirty.Clear();
        _keepLive.Clear();
        _liveNow.Clear();
        _barKeepLive = false;
        _barLiveNow = false;
    }

    /// <summary>
    /// While another program has the whole screen there is nothing to draw and no reason to keep any of
    /// it alive: not the per-frame work, not the picture behind the glass, not the cached layers of
    /// eight windows. All of it is let go, and the program does nothing but watch for the screen to
    /// become free again. What is left is the runtime and the hidden bar, which cannot be unloaded
    /// without ending the program.
    /// </summary>
    private void Suspend()
    {
        if (_suspended) return;
        _suspended = true;
        Trace("suspend");

        StopPointerWatch();
        _backdropTimer?.Stop();
        UpdateVisibility();
        CloseGlass();
        _backdrop.Release();
        RefractRenderer.ClearCache();
        _bar?.SetSuspended(true);

        // The freed arrays are large ones; without a collection they would sit on the heap until the
        // next one, which during a game may be a long way off. Compacting puts the large object heap
        // back together, so the pages really go back to the system.
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);

        // What is left is the runtime and the hidden bar, which stay committed. Trimming the working set
        // moves the pages this process is not touching out of physical memory, which is what a game
        // running alongside actually feels.
        Win32.SetProcessWorkingSetSizeEx(Win32.GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1), 0);
        ReportMemory();
    }

    private void Resume()
    {
        if (!_suspended) return;
        _suspended = false;
        Trace("resume");

        RebuildGlass(_layered);
        _backdrop.Update(TopRegions(), BottomRegions(), force: true);
        ApplyAll();
        UpdateVisibility();
        _bar?.SetSuspended(false);
        _backdropTimer?.Start();
        WakePointer();
        ReportMemory();
    }

    private void ReportMemory()
    {
        if (_tracePath is null) return;
        var proc = System.Diagnostics.Process.GetCurrentProcess();
        Trace($"memory: private={proc.PrivateMemorySize64 / 1048576.0:0.0}MB workingSet={proc.WorkingSet64 / 1048576.0:0.0}MB " +
              $"managed={GC.GetTotalMemory(false) / 1048576.0:0.0}MB suspended={_suspended}");
    }

    private IEnumerable<GlassWindow> GlassWindows()
    {
        if (_panel is not null) yield return _panel;
        if (_handleLeft is not null) yield return _handleLeft;
        if (_handleRight is not null) yield return _handleRight;
        foreach (var widget in _widgets) yield return widget;
    }

    private void ApplyAll()
    {
        _settings.Normalized();
        bool layered = IsSeeThrough(_settings);
        if (!_suspended && (layered != _layered || _widgetLayout != LayoutKey)) RebuildGlass(layered);
        foreach (var window in GlassWindows()) window.ApplyGlass(_settings, _backdrop);
        _bar?.ApplyGlass(_settings, _backdrop);
        UpdateVisibility();
    }

    /// <summary>Takes a new snapshot of the desktop layer and redraws every piece of glass from it.</summary>
    private void RefreshBackdrop()
    {
        // Nothing is on screen while standing down for a full-screen app, so there is nothing to
        // refresh; taking a snapshot now would only bring the buffers back that were just let go.
        if (_suspended) return;
        if (_capturing) { _refreshPending = true; return; }
        _backdrop.Update(TopRegions(), BottomRegions(), force: true);
        ApplyAll();
    }

    /// <summary>
    /// The screen rectangles the glass that floats above other windows reads from, so windows elsewhere
    /// are not captured.
    /// </summary>
    private List<PhysRect> TopRegions()
    {
        var regions = new List<PhysRect>();
        if (_bar is not null) regions.Add(_bar.CurrentRect);
        return regions;
    }

    /// <summary>
    /// The screen rectangles of the glass that sits on the desktop layer. Only the wallpaper is ever
    /// behind it, so no window is captured or drawn there.
    /// </summary>
    private List<PhysRect> BottomRegions()
    {
        var regions = new List<PhysRect>();
        foreach (var window in BottomWindows()) regions.Add(window.CurrentRect);
        return regions;
    }

    /// <summary>The glass that sits on the desktop layer, below every ordinary window.</summary>
    private IEnumerable<GlassWindow> BottomWindows()
    {
        if (_panel is not null) yield return _panel;
        if (_handleLeft is not null) yield return _handleLeft;
        if (_handleRight is not null) yield return _handleRight;
        foreach (var widget in _widgets) yield return widget;
    }

    /// <summary>
    /// Rebuilds the picture behind the glass on a background thread and redraws only the pieces whose
    /// surroundings actually changed. The look itself is cheap when nothing has moved, so it runs often
    /// enough that a window leaving the glass shows up within a fraction of a second.
    /// </summary>
    /// <summary>
    /// Keeps the desktop-layer glass where it belongs. A click, a show-desktop or another program
    /// raising itself can leave a window above ordinary windows; putting it back is one cheap call.
    /// </summary>
    private void StartRestackWatch()
    {
        _restackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _restackTimer.Tick += (_, _) =>
        {
            if (_suspended) return;
            foreach (var window in BottomWindows()) window.Restack();
        };
        _restackTimer.Start();
    }

    private void StartBackdropWatch()
    {
        _backdropTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _backdropTimer.Tick += async (_, _) =>
        {
            // Rebuilding the backdrop costs a frame or two of CPU; a slide needs every frame.
            if (_capturing || GlassWindow.SlidingCount > 0) return;
            _capturing = true;
            var before = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                // The rectangles are read here, on the thread that owns the windows, not inside the task.
                var regions = TopRegions();
                var bottom = BottomRegions();
                double lookMs = before.Elapsed.TotalMilliseconds;

                bool active = System.Diagnostics.Stopwatch.GetTimestamp()-_lastInput < System.Diagnostics.Stopwatch.Frequency;
                bool interacting = active && _settings.IsClear && _settings.Motion > 0 &&
                    (_bar?.IsMouseOver == true || GlassWindows().Any(window => window.IsMouseOver));
                BackdropState state = await Task.Run(() => _backdrop.Update(regions, bottom, interacting: interacting, idle: !active));
                var after = System.Diagnostics.Stopwatch.StartNew();
                // While something is moving, look again almost at once: the picture then catches up a
                // fifth of a second after the window stops instead of well over a second later.
                _backdropTimer.Interval = TimeSpan.FromMilliseconds(state == BackdropState.Moving ? 120 : active ? 150 : 300);
                bool moving = state == BackdropState.Moving;
                foreach (var window in GlassWindows())
                {
                    // No band while something moves, and none where a window could not be captured:
                    // in both cases the picture behind the glass is not what the middle shows. The
                    // system blur takes over for the same two reasons, since it is live.
                    // Redrawing costs a whole window surface, so the work is queued and spread over frames.
                    if (state == BackdropState.Changed && window.NeedsRedraw(_backdrop) && !_dirty.Contains(window))
                    {
                        _dirty.Enqueue(window);
                        if (!window.DesktopLayer) _keepLive.Add(window);
                    }
                    // Glass on the desktop layer has only the wallpaper behind it: nothing can move
                    // there and nothing can fail to be captured, so it never needs the live blur.
                    if (window.DesktopLayer) continue;
                    bool stale = (moving && OverlapsAny(window.CurrentRect, _backdrop.MovingRects)) ||
                                 _backdrop.UncapturedBehind(window.CurrentRect) ||
                                 (_keepLive.Contains(window) && _liveNow.Contains(window));
                    if (stale) _liveNow.Add(window); else _liveNow.Remove(window);
                    window.SetBandHidden(stale);
                    window.SetBackdropLive(stale);
                }
                if (_bar is not null)
                {
                    if (state == BackdropState.Changed && _bar.NeedsRedraw(_backdrop))
                    {
                        _barDirty = true;
                        _barKeepLive = true;
                    }
                    bool stale = (moving && OverlapsAny(_bar.CurrentRect, _backdrop.MovingRects)) ||
                                 _backdrop.UncapturedBehind(_bar.CurrentRect) ||
                                 (_barKeepLive && _barLiveNow);
                    _barLiveNow = stale;
                    _bar.SetBandHidden(stale);
                    _bar.SetBackdropLive(stale);
                }

                // Only a look that really took time is worth blaming for a slow frame.
                if (lookMs > 1.0 || after.Elapsed.TotalMilliseconds > 1.0) _tickMark = "backdrop";
            }
            catch (Exception ex)
            {
                Log(ex);
            }
            finally
            {
                _capturing = false;
                if (_refreshPending)
                {
                    _refreshPending = false;
                    _ = Dispatcher.InvokeAsync(RefreshBackdrop);
                }
            }
        };
        _backdropTimer.Start();
    }

    /// <summary>True when any of the given screen rectangles touches the glass rectangle.</summary>
    private static bool OverlapsAny(PhysRect rect, IReadOnlyList<Win32.RECT> others)
    {
        foreach (var rc in others)
            if (rc.right > rect.X && rc.left < rect.X + rect.W && rc.bottom > rect.Y && rc.top < rect.Y + rect.H)
                return true;
        return false;
    }

    /// <summary>
    /// Watches what sits behind each piece of glass. A window there cannot be refracted, so clear glass
    /// drops its edge band while it is there.
    /// </summary>
    private void StartForeignWatch()
    {
        _foreignTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _foreignTimer.Tick += (_, _) =>
        {
            foreach (var window in GlassWindows()) UpdateForeign(window.Handle, window.CurrentRect, window.SetBandHidden);
            if (_bar is not null) UpdateForeign(_bar.Handle, _bar.CurrentRect, _bar.SetBandHidden);
        };
        _foreignTimer.Start();
    }

    private void UpdateForeign(IntPtr hwnd, PhysRect rect, Action<bool> apply)
    {
        if (hwnd == IntPtr.Zero) return;
        int hits = CountForeignPoints(hwnd, rect);
        bool was = _foreign.TryGetValue(hwnd, out bool current) && current;
        // Two points out of five to switch on, none to switch off: one point alone is not enough to flip.
        bool now = hits >= 2 || (hits == 1 && was);
        if (now == was) return;
        _foreign[hwnd] = now;
        apply(now);
    }

    private static int CountForeignPoints(IntPtr hwnd, PhysRect rect)
    {
        uint self = (uint)Environment.ProcessId;
        int[] xs = { rect.X + rect.W / 2, rect.X + rect.W / 4, rect.X + rect.W * 3 / 4, rect.X + rect.W / 4, rect.X + rect.W * 3 / 4 };
        int[] ys = { rect.Y + rect.H / 2, rect.Y + rect.H / 4, rect.Y + rect.H / 4, rect.Y + rect.H * 3 / 4, rect.Y + rect.H * 3 / 4 };
        int hits = 0;

        for (int i = 0; i < xs.Length; i++)
        {
            for (IntPtr next = Win32.GetWindow(hwnd, Win32.GW_HWNDNEXT); next != IntPtr.Zero; next = Win32.GetWindow(next, Win32.GW_HWNDNEXT))
            {
                if (!Win32.IsWindowVisible(next)) continue;
                if (!Win32.GetWindowRect(next, out var rc)) continue;
                if (xs[i] < rc.left || xs[i] >= rc.right || ys[i] < rc.top || ys[i] >= rc.bottom) continue;

                Win32.GetWindowThreadProcessId(next, out uint owner);
                if (owner == self) continue;
                if (Win32.DwmGetWindowAttribute(next, Win32.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) continue;

                var name = new System.Text.StringBuilder(64);
                Win32.GetClassName(next, name, name.Capacity);
                if (name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") break;

                hits++;
                break;
            }
        }
        return hits;
    }

    /// <summary>
    /// Feeds the pointer to every piece of glass about thirty times a second. That is what drives the
    /// stretch, the turning light and the glow that spills onto neighbouring glass.
    /// </summary>
    private void StartPointerWatch()
    {
        _idlePointer.Tick += OnFrame;
        WakePointer();
    }

    // A timer checks the cursor without forcing WPF to render the entire desktop at monitor speed.
    private readonly DispatcherTimer _idlePointer = new() { Interval = TimeSpan.FromMilliseconds(32) };
    private (int X, int Y, bool Down) _pointer;
    private long _motionAt, _lastInput;
    private bool _rendering;

    private void StopPointerWatch()
    {
        _idlePointer.Stop();
        if (_rendering) System.Windows.Media.CompositionTarget.Rendering -= OnFrame;
        _rendering = false;
    }

    private void WakePointer()
    {
        if (_rendering || _suspended) return;
        _idlePointer.Stop();
        _rendering = true;
        _lastFrame = 0;
        if (_motionAt == 0) _motionAt = System.Diagnostics.Stopwatch.GetTimestamp();
        System.Windows.Media.CompositionTarget.Rendering += OnFrame;
    }

    private bool NearGlass(int x,int y)
    {
        static bool Near(PhysRect r,int x,int y) =>
            x>=r.X-112 && x<=r.X+r.W+112 && y>=r.Y-112 && y<=r.Y+r.H+112;
        if (_bar is {IsVisible:true} && Near(_bar.CurrentRect,x,y)) return true;
        foreach (var w in GlassWindows())
            if (w.IsVisible && Near(w.CurrentRect,x,y)) return true;
        return false;
    }

    private bool _searchPressed;
    private long _lastFrame;
    private long _lastScan;
    /// <summary>How often the windows behind the glass are looked at, in stopwatch ticks.</summary>
    private static readonly long ScanInterval = System.Diagnostics.Stopwatch.Frequency * 30 / 1000;
    private string? _tracePath;
    private bool _bench;
    private long _benchStart;
    private int _frames;
    private long _updateTicks;
    private long _maxUpdateTicks;
    private long _lastReport;
    private int _reports;
    private readonly Dictionary<string, long> _windowTicks = new();
    private readonly List<double> _frameMs = new();
    private readonly List<string> _slowFrames = new();
    private string _tickMark = string.Empty;
    private bool _recording;
    private bool _benchDone;
    private readonly Queue<GlassWindow> _dirty = new();
    private bool _barDirty;
    // Glass whose new picture is on its way: the live blur stays on until it is drawn, so the old
    // picture never shows again for a frame. It only holds back glass that is live already; glass that
    // is showing its snapshot has no reason to switch because a redraw is queued.
    private readonly HashSet<GlassWindow> _keepLive = new();
    private readonly HashSet<GlassWindow> _liveNow = new();
    private bool _barKeepLive;
    private bool _barLiveNow;

    private void Trace(string message)
    {
        if (_tracePath is null) return;
        try { File.AppendAllText(_tracePath, $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}"); }
        catch { /* tracing must never take the program down */ }
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (_suspended || !Win32.GetCursorPos(out var cursor)) return;

        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_bench)
        {
            // A synthetic pointer sweeps across the panel and the widgets, so the motion can be measured
            // without moving the real mouse.
            if (_benchStart == 0) { _benchStart = now; _recording = true; }
            double seconds = (now - _benchStart) / (double)System.Diagnostics.Stopwatch.Frequency;
            if (seconds > 8)
            {
                _bench = false;
                _recording = false;
                _benchDone = true;
            }
            else
            {
                cursor.X = 960 + (int)(820 * Math.Sin(seconds * 2 * Math.PI));
                cursor.Y = 300;
            }
        }

        // Only take the shortcut on the desktop, never inside another application.
        bool search = Win32.GetAsyncKeyState(0x4B)<0 && Win32.GetAsyncKeyState(0x11)<0;
        if(search && !_searchPressed && _panel is { IsVisible:true } && !_leftCollapsed)
        {
            var cls=new System.Text.StringBuilder(64);
            Win32.GetClassName(Win32.GetForegroundWindow(),cls,cls.Capacity);
            if(cls.ToString() is "Progman" or "WorkerW") _panel.FocusSearch();
        }
        _searchPressed=search;
        var pointer = (cursor.X, cursor.Y, Win32.GetAsyncKeyState(1) < 0);
        bool changed = pointer != _pointer;
        _pointer = pointer;
        if (changed)
        {
            _lastInput=now;
            if (_backdropTimer is { IsEnabled:true } timer && timer.Interval.TotalMilliseconds>150)
                timer.Interval=TimeSpan.FromMilliseconds(150);
        }
        if ((changed && _settings.Motion>0 && NearGlass(cursor.X,cursor.Y)) || _bench || GlassWindow.SlidingCount > 0)
        {
            _motionAt = now;
            WakePointer();
        }
        else if (_barDirty || _dirty.Count != 0)
        {
            // Drain the redraw queue at display speed without extending the pointer spring timeout.
            WakePointer();
        }
        else if (_rendering && now - _motionAt > System.Diagnostics.Stopwatch.Frequency * 3 / 4)
        {
            StopPointerWatch();
            _idlePointer.Start();
        }

        double elapsed = _lastFrame == 0 ? 16 : (now - _lastFrame) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        _lastFrame = now;

        // The capture round runs every 150 ms and skips a window that is moving, so on its own the glass
        // would go on showing the old picture for a moment after a window comes to sit behind it or
        // starts to move. This scan is a handful of rectangle reads, cheap enough to run many times a
        // second. Only the glass the window is actually behind switches over; the rest keeps its own
        // picture.
        if (!_suspended && !_capturing && GlassWindow.SlidingCount == 0 && now - _lastScan >= ScanInterval * (now-_lastInput < System.Diagnostics.Stopwatch.Frequency ? 1 : 10))
        {
            _lastScan = now;
            if (_backdrop.ScanMoved(TopRegions()))
            {
                foreach (var window in GlassWindows())
                    if (!window.DesktopLayer && OverlapsAny(window.CurrentRect, _backdrop.Moved))
                    {
                        window.SetBandHidden(true);
                        window.SetBackdropLive(true);
                        _liveNow.Add(window);
                    }
                if (_bar is not null && OverlapsAny(_bar.CurrentRect, _backdrop.Moved))
                {
                    _bar.SetBandHidden(true);
                    _bar.SetBackdropLive(true);
                    _barLiveNow = true;
                }
            }
        }

        // One queued redraw per frame keeps a burst of them from landing in the same frame.
        if (_dirty.Count > 0)
        {
            GlassWindow redrawn = _dirty.Dequeue();
            redrawn.Redraw();
            _keepLive.Remove(redrawn);
        }
        else if (_barDirty) { _barDirty = false; _barKeepLive = false; _bar?.Redraw(); }

        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var window in GlassWindows())
        {
            if (!window.IsVisible) continue;
            if (_tracePath is null)
            {
                window.SetPointer(cursor.X, cursor.Y, elapsed);
                continue;
            }
            long before = System.Diagnostics.Stopwatch.GetTimestamp();
            window.SetPointer(cursor.X, cursor.Y, elapsed);
            long after = System.Diagnostics.Stopwatch.GetTimestamp();
            _windowTicks[window.Name] = _windowTicks.GetValueOrDefault(window.Name) + (after - before);
        }
        _bar?.SetPointer(cursor.X, cursor.Y, elapsed);
        long end = System.Diagnostics.Stopwatch.GetTimestamp();

        _frames++;
        _updateTicks += end - start;
        _maxUpdateTicks = Math.Max(_maxUpdateTicks, end - start);

        if (_recording)
        {
            _frameMs.Add(elapsed);
            // A slow frame is kept together with whatever else ran on the UI thread just before it, so
            // the tail can be traced to the watch timers instead of guessed at.
            if (elapsed > 11.0) _slowFrames.Add($"{elapsed:0.0}ms after {_tickMark}");
        }
        _tickMark = string.Empty;
        if (_benchDone)
        {
            _benchDone = false;
            ReportBench();
        }

        if (_tracePath is not null && now - _lastReport >= System.Diagnostics.Stopwatch.Frequency)
        {
            double span = (now - _lastReport) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            double toMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            Trace($"frames={_frames} interval={span / _frames:0.0}ms update={_updateTicks * toMs / _frames:0.00}ms max={_maxUpdateTicks * toMs:0.00}ms");
            foreach (var pair in _windowTicks.OrderByDescending(p => p.Value).Take(4))
                Trace($"   {pair.Key} {pair.Value * toMs / _frames:0.00}ms/frame");
            _frames = 0;
            _updateTicks = 0;
            _maxUpdateTicks = 0;
            _lastReport = now;
            _windowTicks.Clear();

            // Every few seconds, where the memory goes: the managed heap against everything the native
            // side holds (render surfaces, the snapshot bitmaps, thread stacks).
            if (++_reports % 5 == 0)
            {
                var proc = System.Diagnostics.Process.GetCurrentProcess();
                var info = GC.GetGCMemoryInfo();
                Trace($"memory: private={proc.PrivateMemorySize64 / 1048576.0:0.0}MB workingSet={proc.WorkingSet64 / 1048576.0:0.0}MB " +
                      $"managed={GC.GetTotalMemory(false) / 1048576.0:0.0}MB allocated={GC.GetTotalAllocatedBytes(false) / 1048576.0:0.0}MB " +
                      $"heap={info.HeapSizeBytes / 1048576.0:0.0}MB " +
                      $"gen2={info.GenerationInfo[2].SizeAfterBytes / 1048576.0:0.0}MB " +
                      $"loh={info.GenerationInfo[3].SizeAfterBytes / 1048576.0:0.0}MB " +
                      $"threads={proc.Threads.Count} handles={proc.HandleCount}");
            }
        }
    }

    /// <summary>
    /// The average frame rate hides stutter, so the sweep is reported as a distribution: the median and
    /// the slow tail, plus how many frames were slow enough to read as a dropped one.
    /// </summary>
    private void ReportBench()
    {
        if (_frameMs.Count < 10) return;
        var sorted = new List<double>(_frameMs);
        sorted.Sort();
        double avg = _frameMs.Average();
        double p50 = sorted[sorted.Count / 2];
        double p95 = sorted[Math.Min(sorted.Count - 1, (int)(sorted.Count * 0.95))];
        double p99 = sorted[Math.Min(sorted.Count - 1, (int)(sorted.Count * 0.99))];
        int over16 = _frameMs.Count(m => m > 16.7);
        int over25 = _frameMs.Count(m => m > 25.0);
        Trace($"bench frames={_frameMs.Count} avg={avg:0.00}ms p50={p50:0.00}ms p95={p95:0.00}ms p99={p99:0.00}ms " +
              $"max={sorted[^1]:0.00}ms over16.7={over16} over25={over25} " +
              $"light={!GlassSurface.NoLight} glow={!GlassSurface.NoGlow} clip={!GlassSurface.NoClip}");
        Trace($"slow frames: {_slowFrames.Count}");
        foreach (string slow in _slowFrames.Take(24)) Trace("   " + slow);
        _frameMs.Clear();
        _slowFrames.Clear();
    }

    private void UpdateVisibility()
    {
        bool hidden = _userHidden || _fullScreenHidden;
        if(hidden || !_settings.ShowPanel) _notice?.Close(); else ShowNewItems();
        _bar?.SetVisible(!hidden && _settings.ShowBar);
        _panel?.SetVisible(!hidden && _settings.ShowPanel);
        _handleLeft?.SetVisible(!hidden && _settings.ShowPanel);
        foreach (var widget in _widgets) widget.SetVisible(!hidden && _settings.ShowWidgets);
        _handleRight?.SetVisible(!hidden && _settings.ShowWidgets && _widgets.Count != 0);
    }

    private void ToggleAll()
    {
        _userHidden = !_userHidden;
        _tray?.SetToggleText(_userHidden ? "显示全部" : "隐藏全部");
        UpdateVisibility();
    }

    private void ToggleLeft()
    {
        if (_pinOpen) return;
        _leftCollapsed = !_leftCollapsed;
        Trace($"left collapsed = {_leftCollapsed}");
        _panel?.SetOffset(_leftCollapsed ? -_panelRect.W - Edge : 0);
        _handleLeft?.SetOffset(_leftCollapsed ? LeftHandleTravel : 0);
        _handleLeft?.SetPointsRight(_leftCollapsed);
    }

    private void ToggleRight()
    {
        if (_pinOpen) return;
        _rightCollapsed = !_rightCollapsed;
        Trace($"right collapsed = {_rightCollapsed}");
        foreach (var widget in _widgets) widget.SetOffset(_rightCollapsed ? _widgetWidth + Edge : 0);
        _handleRight?.SetOffset(_rightCollapsed ? RightHandleTravel : 0);
        _handleRight?.SetPointsRight(!_rightCollapsed);
    }

    private async Task ShowSettingsAndApplyAsync(string city)
    {
        ShowSettings();
        if (_settingsWindow is not null) await _settingsWindow.ApplyCityAsync(city);
    }

    /// <summary>
    /// Takes the city from the settings window: the weather service looks it up, and only a place
    /// that exists is written to the settings. The card is refreshed at once either way.
    /// </summary>
    private async Task<string?> ChooseCityAsync(string city)
    {
        string? name = await _weather.ChooseCityAsync(city);
        if (name is null) return null;

        _settings.City = city.Trim();
        _settings.Save();
        _ = _weather.RefreshAsync(force: true);
        return name;
    }

    private void ShowSettings()
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(_settings, ApplyAll, _backdrop);
            _settingsWindow.ExitRequested = ExitApp;
            _settingsWindow.CityChosen = ChooseCityAsync;
        }

        _settingsWindow.RefreshSample();
        _settingsWindow.Show();
        _settingsWindow.WindowState = WindowState.Normal;
        _settingsWindow.Activate();
    }

    private void ExitApp()
    {
        _fullScreenTimer?.Stop();
        StopPointerWatch();
        _backdropTimer?.Stop();
        _foreignTimer?.Stop();
        if (_lookOverridden)
        {
            _settings.Alpha = _lookSaved.Alpha;
            _settings.Blur = _lookSaved.Blur;
        }
        _settings.Save();
        if (_settingsWindow is not null) _settingsWindow.AllowClose = true;
        _catalog.Dispose();
        _notice?.Close();
        _tray?.Dispose();
        Shutdown();
    }

    /// <summary>Steps aside for full-screen apps: two readings in a row, so a one-off blip does not flicker.</summary>
    private void StartFullScreenWatch()
    {
        _fullScreenTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _fullScreenTimer.Tick += (_, _) =>
        {
            _tickMark = "fullscreen";
            if (FullScreenDetector.IsFullScreenActive(IntPtr.Zero, out _))
            {
                _fullScreenHits++;
                _fullScreenMisses = 0;
            }
            else
            {
                _fullScreenMisses++;
                _fullScreenHits = 0;
            }

            if (_fullScreenHits >= 2 && !_fullScreenHidden && !_capturing)
            {
                _fullScreenHidden = true;
                UpdateVisibility();
                Suspend();
            }
            else if (_fullScreenMisses >= 2 && _fullScreenHidden)
            {
                _fullScreenHidden = false;
                Resume();
                UpdateVisibility();
            }
        };
        _fullScreenTimer.Start();
    }

    internal static void Log(Exception ex)
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "liquid-glass-error.log");
            File.AppendAllText(path, $"[{DateTime.Now:HH:mm:ss}] {ex}{Environment.NewLine}");
        }
        catch
        {
            // logging must never take the program down
        }
    }
}

