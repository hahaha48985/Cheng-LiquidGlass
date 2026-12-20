using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TopBar.Services;

namespace TopBar.Controls;

/// <summary>
/// Draws one piece of glass from the backdrop snapshot: a bevel that bends the picture towards the
/// inside of the shape, a slight lens over the whole surface, three-channel dispersion, then the
/// saturation and luminosity treatment of the chosen preset. Same model as the web demo.
/// </summary>
internal static class RefractRenderer
{
    // These small, memory-bound surfaces do not need one worker per logical processor.
    private static readonly ParallelOptions Workers = new() { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) };
    private static readonly double[] ChannelScale = { 1.0, 0.98, 0.96 };

    /// <summary>
    /// Where every pixel of one shape reads from. The bend depends on the shape alone and never on the
    /// picture behind it, so it is worked out once and every later frame only looks each pixel up.
    /// </summary>
    private sealed class Bend
    {
        /// <summary>Six shorts per pixel: the source x and y of the red, green and blue channel.</summary>
        public short[] Offsets = Array.Empty<short>();

        /// <summary>How opaque each pixel is, which only the clear preset varies.</summary>
        public byte[] Alpha = Array.Empty<byte>();
    }

    private static readonly Dictionary<string, Bend> Bends = new();
    private static string? _lastKey;
    private static Bend? _lastBend;

    /// <param name="step">
    /// How many screen pixels one rendered pixel covers. The refraction is smooth, so it is drawn at half
    /// resolution and stretched, which is also what the web demo does with its displacement map.
    /// </param>
    /// <param name="pixels">A buffer to draw into, reused between frames so no large array is allocated.</param>
    public static void Render(WriteableBitmap target, Backdrop backdrop, PhysRect rect, GlassSettings settings,
        int overscan, double radius, int step, byte[] pixels)
    {
        int w = (rect.W + 2 * overscan) / step;
        int h = (rect.H + 2 * overscan) / step;
        if (target.PixelWidth != w || target.PixelHeight != h) return;

        double o = 1 - settings.Alpha;
        double k = settings.Blur / 60.0;
        bool clear = settings.IsClear;
        double lens = (1 - 0.72 * k) * settings.Refraction;
        double sat = 1.10 - 0.08 * k;
        double slope = 1 - o;
        double inter = 0.27 * o * 255;

        double minSide = Math.Min(rect.W / 2.0, rect.H / 2.0);
        double bevel = Math.Clamp(minSide * 0.37, 9, 26);
        double maxDisp = Math.Clamp(minSide * 0.54, 9, 38) * lens;
        double lensCap = 4 * lens;

        int stride = w * 4;
        if (pixels.Length < stride * h) return;
        byte[] bg = backdrop.Pixels;
        int bgStride = backdrop.Stride;
        int originX = rect.X, originY = rect.Y;

        Bend bend = GetBend(w, h, rect, radius, overscan, step, lens, maxDisp, bevel, lensCap, clear);
        short[] offsets = bend.Offsets;
        byte[] alpha = bend.Alpha;

        Parallel.For(0, h, Workers, y =>
        {
            int row = y * w;
            int outRow = y * stride;
            for (int x = 0; x < w; x++)
            {
                int p = row + x;
                if (alpha[p] == 0)
                {
                    pixels[outRow + x * 4 + 3] = 0;
                    continue;
                }
                int s = p * 6;
                int red = (originY + offsets[s + 1]) * bgStride + (originX + offsets[s]) * 4;
                int green = (originY + offsets[s + 3]) * bgStride + (originX + offsets[s + 2]) * 4;
                int blue = (originY + offsets[s + 5]) * bgStride + (originX + offsets[s + 4]) * 4;

                double r = bg[red + 2];
                double g = bg[green + 1];
                double b = bg[blue];
                double lum = 0.299 * r + 0.587 * g + 0.114 * b;
                r = (lum + (r - lum) * sat) * slope + inter;
                g = (lum + (g - lum) * sat) * slope + inter;
                b = (lum + (b - lum) * sat) * slope + inter;

                int q = outRow + x * 4;
                pixels[q] = (byte)Math.Clamp(b + 20 * o, 0, 255);
                pixels[q + 1] = (byte)Math.Clamp(g + 7 * o, 0, 255);
                pixels[q + 2] = (byte)Math.Clamp(r, 0, 255);
                // At intermediate settings retain live transmission underneath
                // the blurred photograph, gradually approaching full frost.
                pixels[q + 3] = clear ? alpha[p] : (byte)(255 * Math.Clamp(0.14 + o + 0.58 * k, 0, 1));
            }
        });

        target.WritePixels(new Int32Rect(0, 0, w, h), pixels, stride, 0);
    }

    /// <summary>Forgets every cached bend, for when the glass they were worked out for is gone.</summary>
    public static void ClearCache()
    {
        Bends.Clear();
        _lastKey = null;
        _lastBend = null;
    }

    private static Bend GetBend(int w, int h, PhysRect rect, double radius, int overscan, int step,
        double lens, double maxDisp, double bevel, double lensCap, bool clear)
    {
        string key = string.Concat(w, 'x', h, ':', rect.W, 'x', rect.H, ':', radius.ToString("0.###"),
            ':', overscan, ':', step, ':', lens.ToString("0.0000"), ':', maxDisp.ToString("0.00"),
            ':', bevel.ToString("0.00"), ':', lensCap.ToString("0.00"), ':', clear);
        if (key == _lastKey && _lastBend is not null) return _lastBend;
        if (!Bends.TryGetValue(key, out Bend? bend))
        {
            bend = BuildBend(w, h, rect, radius, overscan, step, lens, maxDisp, bevel, lensCap, clear);
            // One entry per piece of glass, plus a few spare for a slide or a resize in flight.
            if (Bends.Count >= 24) Bends.Clear();
            Bends[key] = bend;
        }

        _lastKey = key;
        _lastBend = bend;
        return bend;
    }

    private static Bend BuildBend(int w, int h, PhysRect rect, double radius, int overscan, int step,
        double lens, double maxDisp, double bevel, double lensCap, bool clear)
    {
        double cx = rect.W / 2.0, cy = rect.H / 2.0;
        double hw = rect.W / 2.0, hh = rect.H / 2.0;
        var offsets = new short[w * h * 6];
        var alpha = new byte[w * h];

        Parallel.For(0, h, Workers, y =>
        {
            double py = (y + 0.5) * step - overscan;
            for (int x = 0; x < w; x++)
            {
                double px = (x + 0.5) * step - overscan;
                double d = -SdRoundRect(px - cx, py - cy, hw, hh, radius);
                double t = 1 - Math.Clamp(d / bevel, 0, 1);
                // A rounded shoulder meets the flat centre with zero slope.
                double profile = t * t * (1.5 - 0.5 * t);

                double dx = 0, dy = 0;
                if (profile > 0.0005)
                {
                    double gx = SdRoundRect(px - cx + 0.5, py - cy, hw, hh, radius) - SdRoundRect(px - cx - 0.5, py - cy, hw, hh, radius);
                    double gy = SdRoundRect(px - cx, py - cy + 0.5, hw, hh, radius) - SdRoundRect(px - cx, py - cy - 0.5, hw, hh, radius);
                    double gl = Math.Sqrt(gx * gx + gy * gy);
                    if (gl > 1e-6) { gx /= gl; gy /= gl; }
                    dx = -gx * maxDisp * profile;
                    dy = -gy * maxDisp * profile;
                }

                double lx = (px - cx) * 0.03 * lens, ly = (py - cy) * 0.03 * lens;
                double ll = Math.Sqrt(lx * lx + ly * ly);
                if (ll > lensCap && ll > 0) { lx *= lensCap / ll; ly *= lensCap / ll; }
                // The clear centre is live. Fade the entire displacement into it.
                dx -= lx * (clear ? profile : 1);
                dy -= ly * (clear ? profile : 1);

                int p = y * w + x;
                for (int c = 0; c < 3; c++)
                {
                    // Never read outside the glass: what lies beyond it on screen is not in the snapshot,
                    // and the middle of the glass shows the live screen, so the two would not meet.
                    offsets[p * 6 + c * 2] = (short)(int)Math.Clamp(px + dx * ChannelScale[c], 0, rect.W - 1);
                    offsets[p * 6 + c * 2 + 1] = (short)(int)Math.Clamp(py + dy * ChannelScale[c], 0, rect.H - 1);
                }

                // Clear glass shows the real backdrop in the middle and only bends it near the edge.
                alpha[p] = clear ? (byte)Math.Clamp(profile * 1.65 * 255, 0, 255) : (byte)255;
            }
        });

        return new Bend { Offsets = offsets, Alpha = alpha };
    }

    private static double SdRoundRect(double x, double y, double hw, double hh, double r)
    {
        double qx = Math.Abs(x) - hw + r;
        double qy = Math.Abs(y) - hh + r;
        double ox = Math.Max(qx, 0), oy = Math.Max(qy, 0);
        return Math.Min(Math.Max(qx, qy), 0) + Math.Sqrt(ox * ox + oy * oy) - r;
    }
}
