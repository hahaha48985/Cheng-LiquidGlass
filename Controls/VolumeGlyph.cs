using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TopBar.Controls;

/// <summary>
/// Speaker icon drawn as vector paths. An icon font would be less code, but the glyphs are private-use
/// code points and rendered as a crossed box when the font is not matched, so the shape is drawn directly.
/// </summary>
internal sealed class VolumeGlyph
{
    private readonly Path _wave1;
    private readonly Path _wave2;
    private readonly Path _wave3;
    private readonly Path _mute;

    public VolumeGlyph(Brush brush)
    {
        var canvas = new Canvas
        {
            Width = 16,
            Height = 16,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var body = new Path
        {
            Data = Geometry.Parse("M 1.5,6 L 4.5,6 L 8.2,2.6 L 8.2,13.4 L 4.5,10 L 1.5,10 Z"),
            Fill = brush,
        };
        _wave1 = Stroke("M 10.13,5.70 A 3,3 0 0 1 10.13,10.30", brush);
        _wave2 = Stroke("M 11.41,4.17 A 5,5 0 0 1 11.41,11.83", brush);
        _wave3 = Stroke("M 12.70,2.64 A 7,7 0 0 1 12.70,13.36", brush);
        _mute = Stroke("M 10.5,6 L 14,10 M 14,6 L 10.5,10", brush);

        canvas.Children.Add(body);
        canvas.Children.Add(_wave1);
        canvas.Children.Add(_wave2);
        canvas.Children.Add(_wave3);
        canvas.Children.Add(_mute);

        Element = canvas;
        SetLevel(3);
    }

    public FrameworkElement Element { get; }

    /// <summary>0 shows the mute cross, 1 to 3 shows that many sound waves.</summary>
    public void SetLevel(int level)
    {
        _mute.Visibility = level <= 0 ? Visibility.Visible : Visibility.Collapsed;
        _wave1.Visibility = level >= 1 ? Visibility.Visible : Visibility.Collapsed;
        _wave2.Visibility = level >= 2 ? Visibility.Visible : Visibility.Collapsed;
        _wave3.Visibility = level >= 3 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Path Stroke(string data, Brush brush) => new()
    {
        Data = Geometry.Parse(data),
        Stroke = brush,
        StrokeThickness = 1.3,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
    };
}
