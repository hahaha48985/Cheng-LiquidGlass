using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TopBar.Controls;

namespace TopBar.Windows;

/// <summary>The small pill that collapses or expands one side.</summary>
internal sealed class HandleWindow : GlassWindow
{
    private readonly Button _toggle;
    private readonly bool _left;
    private bool _expanded;

    public HandleWindow(PhysRect rect, bool pointsRight, bool layered = true, bool desktopLayer = false)
        : base(rect, Build(out var toggle), layered, desktopLayer)
    {
        _left = !pointsRight;
        _toggle = toggle;
        SetPointsRight(pointsRight);
        _toggle.Click += (_, _) => Clicked?.Invoke();
        if (!_left)
        {
            MouseEnter += (_, _) => Fade(1);
            MouseLeave += (_, _) => Fade(_expanded ? 0.38 : 0.9);
        }
    }

    private void Fade(double target) => BeginAnimation(OpacityProperty,
        new System.Windows.Media.Animation.DoubleAnimation(target, TimeSpan.FromMilliseconds(170)));

    public Action? Clicked { get; set; }

    public void SetPointsRight(bool right)
    {
        _toggle.Content = right ? "\uE76C" : "\uE76B";
        _expanded = right != _left;
        if (!_left) Fade(_expanded ? 0.38 : 0.9);
        string action = _expanded ? "收起" : "展开";
        string name = action + (_left ? "快捷方式" : "桌面挂件");
        _toggle.ToolTip = name;
        System.Windows.Automation.AutomationProperties.SetName(_toggle, name);
    }

    private static UIElement Build(out Button toggle)
    {
        toggle = new Button
        {
            Style = (Style)Application.Current.FindResource("GlassButton"),
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 12, Focusable = false,
            BorderThickness = new Thickness(0), Padding = new Thickness(0),
            Background = Brushes.Transparent
        };
        return toggle;
    }
}
