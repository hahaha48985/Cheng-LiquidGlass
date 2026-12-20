using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Media.Animation;

namespace TopBar.Controls;

internal enum WeatherKind
{
    Sun, Moon, PartlyCloudy, Cloud, Fog, Drizzle, Rain, HeavyRain, Snow, Thunder,
}

/// <summary>
/// The weather as a word and a small drawing. Both come from the WMO code the forecast service uses,
/// and the drawing is built from shapes, so nothing has to be downloaded or shipped as a file.
/// </summary>
internal static class WeatherGlyph
{
    private static readonly Brush White = new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF));
    private static readonly Brush Sun = new SolidColorBrush(Color.FromRgb(0xFF, 0xD7, 0x5E));
    private static readonly Brush Moon = new SolidColorBrush(Color.FromRgb(0xFF, 0xE0, 0x8A));

    public static (string Text, WeatherKind Kind) Describe(int code, bool isDay = true) => code switch
    {
        0 => ("晴", isDay ? WeatherKind.Sun : WeatherKind.Moon),
        1 => ("少云", isDay ? WeatherKind.PartlyCloudy : WeatherKind.Moon),
        2 => ("多云", WeatherKind.PartlyCloudy),
        3 => ("阴", WeatherKind.Cloud),
        45 or 48 => ("雾", WeatherKind.Fog),
        51 or 53 or 55 => ("毛毛雨", WeatherKind.Drizzle),
        56 or 57 => ("冻毛毛雨", WeatherKind.Drizzle),
        61 => ("小雨", WeatherKind.Rain),
        63 => ("中雨", WeatherKind.Rain),
        65 => ("大雨", WeatherKind.HeavyRain),
        66 or 67 => ("冻雨", WeatherKind.Rain),
        71 => ("小雪", WeatherKind.Snow),
        73 => ("中雪", WeatherKind.Snow),
        75 or 77 => ("大雪", WeatherKind.Snow),
        80 => ("阵雨", WeatherKind.Rain),
        81 => ("强阵雨", WeatherKind.Rain),
        82 => ("暴雨", WeatherKind.HeavyRain),
        85 or 86 => ("阵雪", WeatherKind.Snow),
        95 => ("雷阵雨", WeatherKind.Thunder),
        96 or 99 => ("雷暴伴冰雹", WeatherKind.Thunder),
        _ => ("未知", WeatherKind.Cloud),
    };

    /// <summary>A picture of the weather, drawn inside a square of the given size.</summary>
    public static FrameworkElement Create(WeatherKind kind, double size, bool animate = false)
    {
        // Everything is laid out on a one by one square, which the view box then scales to the size asked for.
        var canvas = new Canvas { Width = 1, Height = 1, UseLayoutRounding = false, SnapsToDevicePixels = false };

        switch (kind)
        {
            case WeatherKind.Sun:
                AddSun(canvas, 0.5, 0.5, 0.22, 0.32, 0.44);
                break;
            case WeatherKind.Moon:
                AddMoon(canvas);
                break;
            case WeatherKind.PartlyCloudy:
                AddSun(canvas, 0.66, 0.32, 0.16, 0.24, 0.33);
                AddCloud(canvas, 0.80, 0.0, 0.18);
                break;
            case WeatherKind.Cloud:
                AddCloud(canvas, 1.0, 0.0, 0.10);
                break;
            case WeatherKind.Fog:
                AddLine(canvas, 0.14, 0.36, 0.86, 0.36, 0.09, White);
                AddLine(canvas, 0.22, 0.56, 0.78, 0.56, 0.09, White);
                AddLine(canvas, 0.14, 0.76, 0.86, 0.76, 0.09, White);
                break;
            case WeatherKind.Drizzle:
                AddCloud(canvas, 1.0, 0.0, 0.0);
                AddLine(canvas, 0.32, 0.80, 0.28, 0.88, 0.06, White);
                AddLine(canvas, 0.52, 0.80, 0.48, 0.88, 0.06, White);
                AddLine(canvas, 0.72, 0.80, 0.68, 0.88, 0.06, White);
                break;
            case WeatherKind.Rain:
                AddCloud(canvas, 1.0, 0.0, 0.0);
                AddLine(canvas, 0.32, 0.80, 0.25, 0.95, 0.07, White);
                AddLine(canvas, 0.52, 0.80, 0.45, 0.95, 0.07, White);
                AddLine(canvas, 0.72, 0.80, 0.65, 0.95, 0.07, White);
                break;
            case WeatherKind.HeavyRain:
                AddCloud(canvas, 1.0, 0.0, 0.0);
                AddLine(canvas, 0.26, 0.78, 0.17, 0.98, 0.08, White);
                AddLine(canvas, 0.44, 0.78, 0.35, 0.98, 0.08, White);
                AddLine(canvas, 0.62, 0.78, 0.53, 0.98, 0.08, White);
                AddLine(canvas, 0.80, 0.78, 0.71, 0.98, 0.08, White);
                break;
            case WeatherKind.Snow:
                AddCloud(canvas, 1.0, 0.0, 0.0);
                AddDot(canvas, 0.30, 0.88, 0.055);
                AddDot(canvas, 0.50, 0.92, 0.055);
                AddDot(canvas, 0.70, 0.88, 0.055);
                break;
            case WeatherKind.Thunder:
                AddCloud(canvas, 1.0, 0.0, 0.0);
                canvas.Children.Add(new Polygon
                {
                    Points = new PointCollection
                    {
                        new(0.56, 0.72), new(0.40, 0.90), new(0.51, 0.90),
                        new(0.44, 1.00), new(0.64, 0.83), new(0.53, 0.83), new(0.62, 0.72),
                    },
                    Fill = Sun,
                });
                break;
        }

        var view = new Viewbox { Width = size, Height = size, Child = canvas, Stretch = Stretch.Uniform };
        if (!animate) return view;
        static DoubleAnimation Loop(double from, double to, TimeSpan duration, TimeSpan delay = default, bool reverse = false)
        {
            var animation = new DoubleAnimation(from, to, duration)
            {
                BeginTime = delay, RepeatBehavior = RepeatBehavior.Forever, AutoReverse = reverse
            };
            if (reverse) animation.EasingFunction = new SineEase();
            Timeline.SetDesiredFrameRate(animation, duration.TotalSeconds < 2 ? 20 : 10);
            return animation;
        }
        if (kind == WeatherKind.Sun)
        {
            var spin = new RotateTransform();
            view.RenderTransform = spin;
            view.RenderTransformOrigin = new Point(0.5, 0.5);
            spin.BeginAnimation(RotateTransform.AngleProperty, Loop(0, 360, TimeSpan.FromSeconds(42)));
        }
        else if (kind is WeatherKind.Drizzle or WeatherKind.Rain or WeatherKind.HeavyRain or WeatherKind.Snow)
        {
            int i = 0;
            foreach (var drop in canvas.Children.OfType<Shape>().Where(s => s is Line or Ellipse))
            {
                var fall = new TranslateTransform();
                drop.RenderTransform = fall;
                var duration = TimeSpan.FromSeconds(kind == WeatherKind.Snow ? 1.8 : 0.9);
                var delay = TimeSpan.FromSeconds(0.18 * i++);
                fall.BeginAnimation(TranslateTransform.YProperty, Loop(-0.09, 0.06, duration, delay));
                drop.BeginAnimation(UIElement.OpacityProperty, Loop(0.95, 0.12, duration, delay));
            }
        }
        else
        {
            var drift = new TranslateTransform();
            view.RenderTransform = drift;
            drift.BeginAnimation(TranslateTransform.XProperty, Loop(-2.5, 2.5, TimeSpan.FromSeconds(3.2), reverse: true));
        }
        return view;
    }

    private static void AddCloud(Canvas canvas, double scale, double shiftX, double shiftY)
    {
        var puff = new EllipseGeometry(new Point(0.28, 0.56), 0.20, 0.20);
        var crown = new EllipseGeometry(new Point(0.59, 0.45), 0.25, 0.25);
        var baseLine = new RectangleGeometry(new Rect(0.08, 0.46, 0.76, 0.30), 0.15, 0.15);
        var shape = new CombinedGeometry(GeometryCombineMode.Union,
            new CombinedGeometry(GeometryCombineMode.Union, puff, crown), baseLine);

        var cloud = new Path
        {
            Data = shape,
            Fill = White,
            RenderTransform = new TransformGroup
            {
                Children = { new ScaleTransform(scale, scale), new TranslateTransform(shiftX, shiftY) },
            },
        };
        canvas.Children.Add(cloud);
    }

    private static void AddSun(Canvas canvas, double cx, double cy, double radius, double from, double to)
    {
        var disc = new Ellipse
        {
            Width = radius * 2,
            Height = radius * 2,
            Fill = Sun,
        };
        Canvas.SetLeft(disc, cx - radius);
        Canvas.SetTop(disc, cy - radius);
        canvas.Children.Add(disc);

        for (int i = 0; i < 8; i++)
        {
            double angle = i * Math.PI / 4;
            AddLine(canvas,
                cx + Math.Cos(angle) * from, cy + Math.Sin(angle) * from,
                cx + Math.Cos(angle) * to, cy + Math.Sin(angle) * to, 0.07, Sun);
        }
    }

    private static void AddMoon(Canvas canvas)
    {
        var whole = new EllipseGeometry(new Point(0.48, 0.52), 0.32, 0.32);
        var bite = new EllipseGeometry(new Point(0.62, 0.42), 0.27, 0.27);
        canvas.Children.Add(new Path
        {
            Data = new CombinedGeometry(GeometryCombineMode.Exclude, whole, bite),
            Fill = Moon,
        });
    }

    private static void AddLine(Canvas canvas, double x1, double y1, double x2, double y2, double thickness, Brush brush)
    {
        canvas.Children.Add(new Line
        {
            X1 = x1,
            Y1 = y1,
            X2 = x2,
            Y2 = y2,
            Stroke = brush,
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        });
    }

    private static void AddDot(Canvas canvas, double cx, double cy, double radius)
    {
        var dot = new Ellipse { Width = radius * 2, Height = radius * 2, Fill = White };
        Canvas.SetLeft(dot, cx - radius);
        Canvas.SetTop(dot, cy - radius);
        canvas.Children.Add(dot);
    }
}
