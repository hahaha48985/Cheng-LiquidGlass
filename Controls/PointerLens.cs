using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TopBar.Services;

namespace TopBar.Controls;

/// <summary>A small moving patch of refracted light. Cost is independent of panel size.</summary>
internal sealed class PointerLens
{
    private const int Step = 2;
    private readonly TranslateTransform _move = new();
    private WriteableBitmap? _map;
    private byte[] _pixels = [];
    private int _lastX, _lastY, _lastPower;
    private bool _dirty = true;
    public Image View { get; } = new()
    {
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        Stretch = Stretch.Fill, IsHitTestVisible = false, Opacity = 0
    };

    public PointerLens() => View.RenderTransform = _move;

    public void Clear()
    {
        View.Source = null;
        View.Opacity = 0;
        _map = null;
        _pixels = [];
        _dirty = true;
    }

    public void Invalidate()
    {
        View.Opacity = 0;
        _dirty = true;
    }

    public void Update(Backdrop? backdrop, PhysRect rect, double scale, double localX, double localY,
        double strength, double pressure)
    {
        if (strength < 0.004 || backdrop is not { Valid: true })
        {
            if (View.Opacity != 0) View.Opacity = 0;
            return;
        }
        byte[] source = backdrop.Pixels;
        int stride = backdrop.Stride;
        if (rect.X < 0 || rect.Y < 0 || (rect.X + rect.W) * 4 > stride ||
            (long)(rect.Y + rect.H) * stride > source.Length || stride <= 0)
        {
            Invalidate();
            return;
        }

        // Work only in a small disk. Fade its displacement and opacity to zero at the boundary.
        double radius = Math.Clamp(Math.Min(rect.W, rect.H) * 0.68, 65, 122);
        int width = Math.Min((int)radius, rect.W / Step);
        int height = Math.Min((int)radius, rect.H / Step);
        if (width < 1 || height < 1) return;
        if (_map is null || _map.PixelWidth != width || _map.PixelHeight != height)
        {
            _map = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
            _pixels = new byte[width * height * 4];
            View.Width = width * Step * scale;
            View.Height = height * Step * scale;
            View.Source = _map;
            _dirty = true;
        }
        double opacity = Math.Min(0.94, strength * 0.82);
        if (View.Opacity != opacity) View.Opacity = opacity;
        int x0 = (int)Math.Round(localX), y0 = (int)Math.Round(localY);
        int power = (int)Math.Round(pressure * 30);
        if (!_dirty && x0 == _lastX && y0 == _lastY && power == _lastPower) return;
        _dirty = false;
        _lastX = x0;
        _lastY = y0;
        _lastPower = power;
        int left = Math.Clamp(x0 - width, 0, rect.W - width * Step);
        int top = Math.Clamp(y0 - height, 0, rect.H - height * Step);
        _move.X = left * scale;
        _move.Y = top * scale;
        double inverse = 1 / (radius * radius);
        double refraction = 0.32 + 0.14 * pressure;
        int q = 0;
        for (int y = 0; y < height; y++)
        {
            int py = top + y * Step + 1, dy = py - y0;
            for (int x = 0; x < width; x++, q += 4)
            {
                int px = left + x * Step + 1, dx = px - x0;
                double t = 1 - (dx * dx + dy * dy) * inverse;
                if (t <= 0) { _pixels[q + 3] = 0; continue; }

                // Near the rim the incident ray also bends along the normal of the
                // rounded rectangle. Its curvature moves with the finger pressure.
                double ux = px - rect.W * 0.5, uy = py - rect.H * 0.5;
                double ax = Math.Abs(ux) - rect.W * 0.5 + rect.Radius;
                double ay = Math.Abs(uy) - rect.H * 0.5 + rect.Radius;
                double nx = Math.Max(0, ax), ny = Math.Max(0, ay);
                double len = Math.Sqrt(nx * nx + ny * ny);
                double edge = rect.Radius - len - Math.Min(0, Math.Max(ax, ay));
                if (len > 0) { nx /= len; ny /= len; }
                else if (ax > ay) nx = 1; else ny = 1;
                double lip = Math.Clamp(1 - edge / Math.Min(27, rect.Radius), 0, 1);
                double bend = lip * lip * Math.Min(44, rect.Radius * 1.8) * (1 + 0.35 * pressure);
                double focus = t * t * refraction;
                double sx = px - dx * focus - Math.CopySign(nx * bend, ux);
                double sy = py - dy * focus - Math.CopySign(ny * bend, uy);
                int ix = Math.Clamp((int)sx, 0, rect.W - 2), iy = Math.Clamp((int)sy, 0, rect.H - 2);
                int p = (rect.Y + iy) * stride + (rect.X + ix) * 4;
                double fx = Math.Clamp(sx - ix, 0, 1), fy = Math.Clamp(sy - iy, 0, 1);
                // Bilinear sampling prevents small pointer movements from snapping to pixels.
                double caustic = lip * lip * t * 66;
                // A second, narrow reflection occupies the upper shoulder of the lens.
                double glint = Math.Max(0, 1 - 9 * Math.Abs(t - 0.67));
                caustic += glint * glint * Math.Max(0, -(dx + 1.8 * dy) / radius) * 23;
                for (int c = 0; c < 3; c++, p++)
                {
                    double a = source[p] + (source[p + 4] - source[p]) * fx;
                    double b = source[p + stride] + (source[p + stride + 4] - source[p + stride]) * fx;
                    _pixels[q + c] = (byte)Math.Min(255, a + (b - a) * fy + caustic);
                }
                _pixels[q + 3] = (byte)(255 * t * t * (3 - 2 * t));
            }
        }
        _map.WritePixels(new Int32Rect(0, 0, width, height), _pixels, width * 4, 0);
    }
}
