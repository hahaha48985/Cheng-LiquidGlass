using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using TopBar.Services;

namespace TopBar.Windows;

internal sealed class TodoView : DockPanel
{
    private readonly TodoStore _store;
    private readonly GlassSettings _settings;
    private readonly TextBlock _progress = new() { FontSize = 11.5, Opacity = 0.9, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _list = new();
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private int _lastCount;
    private readonly List<Grid> _marks = [];
    private static readonly Brush Mint = new SolidColorBrush(Color.FromRgb(120, 245, 204));

    public TodoView(TodoStore store, GlassSettings settings)
    {
        _store = store;
        _settings = settings;
        Margin = new Thickness(12, 10, 12, 10);
        var header = new DockPanel { Margin = new Thickness(4, 0, 1, 4) };
        var add = ButtonFor("新增待办", "AddTodo", new TextBlock { Text = "+", FontSize = 20, Margin = new Thickness(0,-3,0,0) });
        add.Width = add.Height = 25;
        add.Margin = new Thickness(8, 0, 0, 0);
        add.Background = new SolidColorBrush(Color.FromArgb(41, 218, 248, 255));
        add.Click += (_, _) => Edit(null);
        SetDock(add, Dock.Right);
        header.Children.Add(add);
        SetDock(_progress, Dock.Right);
        header.Children.Add(_progress);
        header.Children.Add(new TextBlock { Text = "今日待办", FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        SetDock(header, Dock.Top);
        Children.Add(header);
        _scroll.Content = _list;
        _scroll.Resources[typeof(ScrollBar)] = Application.Current.FindResource("GlassScroll");
        Children.Add(_scroll);
        RefreshList();
        Loaded += (_, _) => { _store.Changed += RefreshList; RefreshList(); };
        Unloaded += (_, _) => _store.Changed -= RefreshList;
    }

    private static Button ButtonFor(string name, string id, UIElement content)
    {
        var b = new Button
        {
            Style = (Style)Application.Current.FindResource("GlassButton"), ToolTip = name, Content = content,
            Focusable = false, Padding = new Thickness(0), BorderThickness = new Thickness(0),
            Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        b.SetResourceReference(Control.ForegroundProperty, "WidgetInk");
        AutomationProperties.SetName(b, name);
        AutomationProperties.SetAutomationId(b, id);
        return b;
    }

    private void Edit(TodoItem? item) => TodoEditor.Open(this, _store, item, _settings.Theme);

    private void RefreshList()
    {
        int count = _store.Items.Count;
        _progress.Text = $"{_store.Items.Count(t => t.Done)} / {count}";
        _list.Children.Clear();
        _marks.Clear();
        if (count == 0 || _store.Error != null)
        {
            var empty = ButtonFor("新增待办", "EmptyTodo", new TextBlock
            {
                Text = _store.Error ?? "添加第一条待办", TextAlignment = TextAlignment.Center,
                FontSize = 12, Opacity = 0.88, TextWrapping = TextWrapping.Wrap
            });
            empty.Height = 66;
            empty.Click += (_, _) => Edit(null);
            _list.Children.Add(empty);
        }
        for (int i = 0; i < count; i++)
        {
            var item = _store.Items[i];
            var row = new DockPanel { Height = 30, LastChildFill = true };
            var mark = new Grid { Width = 16, Height = 16 };
            _marks.Add(mark);
            var dot = new Ellipse { StrokeThickness = 1.35, Fill = item.Done ? Mint : Brushes.Transparent };
            if (item.Done) dot.Stroke = Mint;
            else dot.SetResourceReference(Shape.StrokeProperty, "WidgetInk");
            mark.Children.Add(dot);
            if (item.Done) mark.Children.Add(new Path
            {
                Data = Geometry.Parse("M 4.4,8.1 L 7.1,10.7 L 11.9,5.4"), Stroke = new SolidColorBrush(Color.FromRgb(12, 60, 55)),
                StrokeThickness = 1.8, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
            });
            var toggle = ButtonFor(item.Done ? "标为未完成" : "标为完成", $"ToggleTodo{i}", mark);
            toggle.Width = 26;
            int index = i;
            toggle.Click += (_, _) =>
            {
                if (Application.Current.Windows.OfType<TodoEditor>().FirstOrDefault() is { } editor) { editor.Activate(); return; }
                try
                {
                    _store.Toggle(item);
                    if (_settings.Motion <= 0 || index >= _list.Children.Count) return;
                    var newMark = _marks[index];
                    var bounce = new ScaleTransform();
                    newMark.RenderTransform = bounce;
                    newMark.RenderTransformOrigin = new Point(0.5, 0.5);
                    var pop = new DoubleAnimation(0.68, 1, TimeSpan.FromMilliseconds(285))
                        { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.55 } };
                    bounce.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
                    bounce.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
                }
                catch (InvalidOperationException ex) { MessageBox.Show(ex.Message, "今日待办"); }
            };
            row.Children.Add(toggle);
            var pen = new TextBlock { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 11,
                Text = "\uE70F", Opacity = 0.55 };
            var edit = ButtonFor("编辑待办", $"EditTodo{i}", pen);
            edit.Width = 24;
            edit.Click += (_, _) => Edit(item);
            SetDock(edit, Dock.Right);
            row.Children.Add(edit);
            var text = new TextBlock { Text = item.Text, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis,
                Opacity = item.Done ? 0.68 : 1, TextDecorations = item.Done ? TextDecorations.Strikethrough : null };
            var label = ButtonFor(item.Text, $"TodoTitle{i}", text);
            label.Style = (Style)Application.Current.FindResource("FlatButtonStyle");
            label.Padding = new Thickness(4, 0, 2, 0);
            label.ToolTip = item.Text + "\n点击编辑";
            label.Click += (_, _) => Edit(item);
            row.Children.Add(label);
            row.MouseEnter += (_, _) => pen.Opacity = 1;
            row.MouseLeave += (_, _) => pen.Opacity = 0.55;
            _list.Children.Add(row);
        }
        if (count > _lastCount && IsLoaded) _scroll.ScrollToEnd();
        _lastCount = count;
    }
}

