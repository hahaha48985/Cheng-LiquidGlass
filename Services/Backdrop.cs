using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using TopBar.Controls;
using TopBar.Interop;

namespace TopBar.Services;

/// <summary>What one look at the screen found.</summary>
internal enum BackdropState
{
    /// <summary>Nothing moved and the wallpaper is fresh: the picture was left alone.</summary>
    Unchanged,

    /// <summary>The picture was rebuilt.</summary>
    Changed,

    /// <summary>A window is being dragged or resized: capturing it now would stutter and could come back half black.</summary>
    Moving,
}

/// <summary>
/// What sits behind the glass: the desktop layer with every other window drawn on top of it, in BGRA.
/// The desktop is captured with PrintWindow on the shell's desktop window; the other windows are captured
/// the same way, so nothing has to be hidden and nothing flickers. Our own glass is left out.
///
/// Everything is reused between captures. Allocating a fresh full-screen bitmap and pixel array every
/// half second would fill the large object heap and cost far more memory than the picture itself.
/// </summary>
internal sealed class Backdrop
{
    private static readonly string[] ShellClasses =
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
    };

    private readonly List<IntPtr> _windows = new();
    private readonly StringBuilder _setSignature = new();
    private readonly StringBuilder _rectSignature = new();
    private bool _hasPrevious;
    private Bitmap? _scratch;
    private DateTime _desktopTaken;
    private string _lastSet = string.Empty;
    private string _lastRects = string.Empty;

    /// <summary>The windows that touch the glass in this look, and where they were in the one before.</summary>
    private Dictionary<IntPtr, Win32.RECT> _touching = new();
    private Dictionary<IntPtr, Win32.RECT> _previousTouching = new();
    private Win32.RECT[] _uncaptured = Array.Empty<Win32.RECT>();
    private int _stablePolls;
    private double _desktopInterval = 1.2;
    private uint _desktopHash;

    // Two pixel buffers swap: the newest is read by the glass, and the next capture writes into the
    // older one, which nothing is reading at that moment.
    private byte[] _front = Array.Empty<byte>();
    private byte[] _previous = Array.Empty<byte>();

    /// <summary>Set by the application in debug mode to trace what each capture saw.</summary>
    public static Action<string>? Debug { get; set; }

    public int Width { get; private set; }
    public int Height { get; private set; }
    public int Stride { get; private set; }
    public byte[] Pixels => _front;
    public bool Valid => _front.Length > 0;

    /// <summary>
    /// Looks at what is on screen and rebuilds the picture when that is useful. Only windows that touch
    /// one of the given rectangles are captured. Safe to call from a background thread.
    /// </summary>
    public BackdropState Update(IReadOnlyList<PhysRect> regions, IReadOnlyList<PhysRect>? desktopOnly = null,
        bool force = false, bool interacting = false, bool idle = false)
    {
        Collect(regions);
        string set = _setSignature.ToString();
        string rects = _rectSignature.ToString();

        // Compare with the previous look, not with the last capture: a window that moved once and then
        // stopped must not look as if it were moving for ever.
        bool appeared = false, shifted = false, left = false;
        _movingRects.Clear();
        foreach (var pair in _touching)
        {
            if (!_previousTouching.TryGetValue(pair.Key, out Win32.RECT before))
            {
                appeared = true;
                _movingRects.Add(pair.Value);
            }
            else if (before.left != pair.Value.left || before.top != pair.Value.top ||
                     before.right != pair.Value.right || before.bottom != pair.Value.bottom)
            {
                shifted = true;
                _movingRects.Add(pair.Value);
            }
        }
        foreach (IntPtr hwnd in _previousTouching.Keys)
            if (!_touching.ContainsKey(hwnd)) left = true;

        (_previousTouching, _touching) = (_touching, _previousTouching);
        _touching.Clear();

        if (!force && _front.Length > 0)
        {
            // A window that is being dragged or resized prints half black, and capturing it costs a
            // frame, so wait until what sits behind the glass has held still for two looks. A window
            // that has moved off the glass altogether is not a reason to wait: nothing behind the
            // glass is moving any more, and the picture there is already out of date.
            if (appeared || shifted) { _stablePolls = 0; return BackdropState.Moving; }
            if (left) _stablePolls = 1;
            if (++_stablePolls < 2) return BackdropState.Moving;
        }

        // While the lens is moving on an animated wallpaper, use the next
        // polling tick. Static desktops keep their backoff even on hover.
        double interval = interacting && _desktopInterval < 1 ? 0.14 : _desktopInterval;
        // Stable pointer: only slow the wallpaper snapshot, never window moves or forced refreshes.
        if (idle) interval=Math.Max(interval,1.15);
        bool desktopStale = _front.Length == 0 || (DateTime.UtcNow - _desktopTaken).TotalSeconds > interval;
        if (!force && !desktopStale && _front.Length > 0 && set == _lastSet && rects == _lastRects)
            return BackdropState.Unchanged;

        _lastSet = set;
        _lastRects = rects;

        IntPtr progman = Win32.FindWindow("Progman", null);
        if (progman == IntPtr.Zero || !Win32.GetWindowRect(progman, out var dr)) return BackdropState.Unchanged;
        int width = dr.right - dr.left, height = dr.bottom - dr.top;
        if (width <= 0 || height <= 0) return BackdropState.Unchanged;
        int stride = checked(width * 4);
        int bytes = checked(stride * height);
        // The GDI+ bitmap borrows the pinned back buffer only for this capture.
        // Keep the displayed frame untouched until all graphics have been flushed.
        if (_previous.Length != bytes)
            _previous = GC.AllocateArray<byte>(bytes, pinned: true);
        using var canvas = new Bitmap(width, height, stride, PixelFormat.Format32bppArgb,
            Marshal.UnsafeAddrOfPinnedArrayElement(_previous, 0));
        if (!Print(canvas, progman, width, height)) return BackdropState.Unchanged;
        _desktopTaken = DateTime.UtcNow;
        uint hash = Hash(_previous, stride, height);
        _desktopInterval = hash == _desktopHash ? Math.Min(_desktopInterval * 2, 4.0) : 0.56;
        _desktopHash = hash;

        var missed = new List<Win32.RECT>();
        using (var graphics = Graphics.FromImage(canvas))
        {
            // Glass on the desktop layer can only ever have the wallpaper behind it, so no window is
            // drawn there: those rectangles are clipped out and keep the desktop pixels.
            if (desktopOnly is not null)
                foreach (var region in desktopOnly)
                    graphics.ExcludeClip(new Rectangle(region.X, region.Y, region.W, region.H));

            // Anything below the desktop layer is a wallpaper renderer or a helper of the shell and is
            // already part of the snapshot; painting it again would cover the real desktop.
            bool aboveDesktop = false;
            foreach (IntPtr hwnd in _windows)
            {
                if (IsDesktop(hwnd)) { aboveDesktop = true; continue; }
                if (!aboveDesktop || !IsForeign(hwnd)) continue;
                if (!Win32.GetWindowRect(hwnd, out var rc)) continue;
                if (!Touches(rc, regions)) continue;
                int w = rc.right - rc.left;
                int h = rc.bottom - rc.top;
                if (w < 60 || h < 40) continue;

                _scratch = Fit(_scratch, w, h);
                // A window that prints as pure black is an overlay or one that refuses to render.
                bool printed = Print(_scratch, hwnd, w, h);
                bool black = printed && IsBlack(_scratch, w, h);
                if (!printed || black)
                {
                    // An overlay that is see-through on screen prints as black but hides nothing, so the
                    // glass behind it is still over the desktop and may keep its band.
                    bool overlay = IsSeeThrough(hwnd);
                    Debug?.Invoke($"window {ClassOf(hwnd)} ({rc.left},{rc.top})-({rc.right},{rc.bottom}) printed={printed} black={black} overlay={overlay}");
                    if (!overlay) missed.Add(rc);
                    continue;
                }
                Debug?.Invoke($"window {ClassOf(hwnd)} ({rc.left},{rc.top})-({rc.right},{rc.bottom}) drawn");
                graphics.DrawImage(_scratch, new Rectangle(rc.left, rc.top, w, h),
                    new Rectangle(0, 0, w, h), GraphicsUnit.Pixel);
            }
        }

        if (_scratch is not null && _previousTouching.Count == 0)
        {
            _scratch.Dispose();
            _scratch = null;
        }
        _uncaptured = missed.ToArray();
        Debug?.Invoke($"composite rebuilt: {_windows.Count} candidates, {missed.Count} missed");
        _hasPrevious = Width == width && Height == height && _front.Length == bytes;
        (_front, _previous) = (_previous, _front);
        Width = width;
        Height = height;
        Stride = stride;
        return BackdropState.Changed;
    }

    // The windows that sat behind the glass at the last scan, kept so that a cheap check can run
    // between captures. The capture runs on a background thread and the scan on the UI thread, so the
    // two share this through a lock.
    private readonly object _watchLock = new();
    private Dictionary<IntPtr, Win32.RECT> _scanned = new(), _nextScan = new();
    private readonly List<Win32.RECT> _moved = new();
    private readonly List<Win32.RECT> _movingRects = new();

    /// <summary>Where the windows that appeared, moved or left are; valid right after <see cref="ScanMoved"/>.</summary>
    public IReadOnlyList<Win32.RECT> Moved => _moved;

    /// <summary>
    /// Where the windows are that appeared or moved behind the glass at the last capture look. Glass
    /// that none of them touches has nothing to catch up with and keeps its own picture.
    /// </summary>
    public IReadOnlyList<Win32.RECT> MovingRects => _movingRects;

    /// <summary>
    /// True when something behind the glass has changed since the last scan: a window came to sit
    /// behind it, moved, or left. It costs one rectangle read per visible window, so it can run many
    /// times a second; the capture itself is far too slow for that and waits for the window to hold
    /// still. A window that has only just arrived is the case that matters most: nothing was watching
    /// it, so the picture behind the glass is wrong from the first moment it appears.
    /// </summary>
    public bool ScanMoved(IReadOnlyList<PhysRect> regions)
    {
        lock (_watchLock)
        {
            _moved.Clear();
            var now = _nextScan;
            now.Clear();
            Win32.EnumWindows((hwnd, _) =>
            {
                if (!Win32.IsWindowVisible(hwnd)) return true;
                if (Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                    return true;
                if (!Win32.GetWindowRect(hwnd, out var rc)) return true;
                if (!Touches(rc, regions) || !IsForeign(hwnd)) return true;

                now[hwnd] = rc;
                if (!_scanned.TryGetValue(hwnd, out Win32.RECT before) || !SameRect(before, rc))
                    _moved.Add(rc);
                return true;
            }, IntPtr.Zero);

            // A window that has left the glass leaves a picture behind that is wrong in the other
            // direction, so it counts as well.
            foreach (var pair in _scanned)
                if (!now.ContainsKey(pair.Key)) _moved.Add(pair.Value);

            (_scanned, _nextScan) = (now, _scanned);
            return _moved.Count > 0;
        }
    }

    private static bool SameRect(Win32.RECT a, Win32.RECT b) =>
        a.left == b.left && a.top == b.top && a.right == b.right && a.bottom == b.bottom;

    /// <summary>
    /// Lets go of the picture and of every buffer behind it. For when nothing is on screen to refract:
    /// two full-screen pixel arrays are not worth keeping alive for that.
    /// </summary>
    public void Release()
    {
        _hasPrevious = false;
        _scratch?.Dispose();
        _scratch = null;
        _front = Array.Empty<byte>();
        _previous = Array.Empty<byte>();
        _uncaptured = Array.Empty<Win32.RECT>();
        _touching.Clear();
        _previousTouching.Clear();
        _windows.Clear();
        lock (_watchLock)
        {
            _scanned.Clear();
            _moved.Clear();
        }
        _lastSet = string.Empty;
        _lastRects = string.Empty;
        _stablePolls = 0;
        _desktopTaken = default;
        Width = 0;
        Height = 0;
        Stride = 0;
    }

    /// <summary>
    /// True when a window that could not be captured covers part of the given rectangle. Such a window
    /// is missing from the picture, so the glass must not refract it.
    /// </summary>
    public bool UncapturedBehind(PhysRect rect)
    {
        foreach (var rc in _uncaptured)
            if (rc.right > rect.X && rc.left < rect.X + rect.W && rc.bottom > rect.Y && rc.top < rect.Y + rect.H)
                return true;
        return false;
    }

    /// <summary>True when the given screen rectangle looks different from the previous capture.</summary>
    public bool RegionChanged(int x, int y, int w, int h)
    {
        if (!_hasPrevious || _previous.Length != _front.Length) return true;

        int x0 = Math.Max(0, x), y0 = Math.Max(0, y);
        int x1 = Math.Min(Width, x + w), y1 = Math.Min(Height, y + h);
        for (int row = y0; row < y1; row += 3)
        {
            int start = row * Stride + x0 * 4;
            int end = row * Stride + x1 * 4;
            for (int i = start; i < end; i += 12)
                if (Math.Abs(_front[i] - _previous[i]) > 6 ||
                    Math.Abs(_front[i + 1] - _previous[i + 1]) > 6 ||
                    Math.Abs(_front[i + 2] - _previous[i + 2]) > 6)
                    return true;
        }
        return false;
    }

    private void Collect(IReadOnlyList<PhysRect> regions)
    {
        _windows.Clear();
        _touching.Clear();
        _setSignature.Clear();
        _rectSignature.Clear();
        // Every visible window goes into the list, the desktop included: the drawing loop needs to see
        // where the desktop layer sits. Only the ones that matter to the glass go into the signatures.
        Win32.EnumWindows((hwnd, _) =>
        {
            if (!Win32.IsWindowVisible(hwnd)) return true;
            if (Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;
            if (!Win32.GetWindowRect(hwnd, out var rc)) return true;

            _windows.Add(hwnd);
            if (!Touches(rc, regions) || !IsForeign(hwnd)) return true;
            _setSignature.Append(hwnd.ToInt64()).Append(';');
            _rectSignature.Append(hwnd.ToInt64()).Append(':')
                .Append(rc.left).Append(',').Append(rc.top).Append(',')
                .Append(rc.right).Append(',').Append(rc.bottom).Append(';');
            _touching[hwnd] = rc;
            return true;
        }, IntPtr.Zero);
        _windows.Reverse();
    }

    private static bool Touches(Win32.RECT rc, IReadOnlyList<PhysRect> regions)
    {
        for (int i = 0; i < regions.Count; i++)
        {
            var region = regions[i];
            if (rc.right <= region.X - 60 || rc.left >= region.X + region.W + 60) continue;
            if (rc.bottom <= region.Y - 60 || rc.top >= region.Y + region.H + 60) continue;
            return true;
        }
        return false;
    }

    private static bool IsCandidate(IntPtr hwnd)
    {
        if (!Win32.IsWindowVisible(hwnd)) return false;
        if (Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            return false;
        return IsForeign(hwnd);
    }

    /// <summary>True for windows the user looks through: layered with an alpha or a colour key, or click-through.</summary>
    private static bool IsSeeThrough(IntPtr hwnd)
    {
        long style = Win32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE).ToInt64();
        if ((style & Win32.WS_EX_TRANSPARENT) != 0) return true;
        if ((style & Win32.WS_EX_LAYERED) == 0) return false;

        // A layered window without attributes is drawn with per-pixel alpha, so it cannot be judged by a print.
        if (!Win32.GetLayeredWindowAttributes(hwnd, out _, out byte alpha, out uint flags)) return true;
        if ((flags & Win32.LWA_COLORKEY) != 0) return true;
        return (flags & Win32.LWA_ALPHA) != 0 && alpha < 250;
    }

    private static string ClassOf(IntPtr hwnd)
    {
        var name = new StringBuilder(64);
        return Win32.GetClassName(hwnd, name, name.Capacity) > 0 ? name.ToString() : "?";
    }

    private static bool IsDesktop(IntPtr hwnd)
    {
        var name = new StringBuilder(64);
        if (Win32.GetClassName(hwnd, name, name.Capacity) <= 0) return false;
        string cls = name.ToString();
        return cls == "Progman" || cls == "WorkerW";
    }

    private static bool IsForeign(IntPtr hwnd)
    {
        var name = new StringBuilder(64);
        if (Win32.GetClassName(hwnd, name, name.Capacity) <= 0) return false;
        string cls = name.ToString();
        if (Array.IndexOf(ShellClasses, cls) >= 0) return false;

        // Our own glass must never appear in the picture it refracts.
        if (cls.StartsWith("HwndWrapper[LiquidGlass", StringComparison.Ordinal)) return false;

        Win32.GetWindowThreadProcessId(hwnd, out uint owner);
        return owner != (uint)Environment.ProcessId;
    }

    private static Bitmap Fit(Bitmap? current, int width, int height)
    {
        if (current is not null && current.Width == width && current.Height == height) return current;
        current?.Dispose();
        return new Bitmap(width, height, PixelFormat.Format32bppArgb);
    }

    private static bool Print(Bitmap target, IntPtr hwnd, int width, int height)
    {
        using var graphics = Graphics.FromImage(target);
        graphics.Clear(Color.Transparent);
        IntPtr hdc = graphics.GetHdc();
        bool printed = Win32.PrintWindow(hwnd, hdc, 2);
        graphics.ReleaseHdc(hdc);
        return printed;
    }

    private static bool IsBlack(Bitmap bitmap, int width, int height)
    {
        int samples = 0, black = 0;
        for (int y = 0; y < height; y += Math.Max(1, height / 12))
            for (int x = 0; x < width; x += Math.Max(1, width / 12))
            {
                Color c = bitmap.GetPixel(x, y);
                samples++;
                if (c.R <= 3 && c.G <= 3 && c.B <= 3) black++;
            }
        // Mostly black means the window did not really print; a dark theme is not pure black and passes.
        return samples > 0 && black * 5 > samples * 4;
    }

    /// <summary>A cheap fingerprint of a bitmap, sampled sparsely.</summary>
    private static uint Hash(byte[] pixels, int stride, int height)
    {
        uint hash = 2166136261;
        for (int y = 0; y < height; y += 97)
            for (int i = 0; i < stride; i += 97)
                hash = (hash ^ pixels[y * stride + i]) * 16777619;
        return hash;
    }
}
