using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TopBar.Services;

namespace TopBar.Windows;

/// <summary>Only this small window takes focus. The desktop card itself stays passive.</summary>
internal sealed class TodoEditor : Window
{
    private readonly TextBox _input;
    private readonly TextBlock _status = new() { Foreground = Brushes.LightSteelBlue, FontSize = 11, TextWrapping = TextWrapping.Wrap };
    private readonly TodoStore _store;
    private readonly TodoItem? _item;
    private readonly Button _save, _delete;
    private bool _confirming;
    private readonly Brush _muted, _warning;

    public static void Open(FrameworkElement anchor, TodoStore store, TodoItem? item, string theme="crystal")
    {
        var current = Application.Current.Windows.OfType<TodoEditor>().FirstOrDefault();
        if (current != null)
        {
            current.Activate();
            current._input.Focus();
            return;
        }
        var editor = new TodoEditor(store, item, theme);
        var host = GetWindow(anchor);
        var work = SystemParameters.WorkArea;
        editor.Left = Math.Clamp(host.Left - editor.Width - 4, work.Left, Math.Max(work.Left, work.Right - editor.Width));
        editor.Top = Math.Clamp(host.Top, work.Top, Math.Max(work.Top, work.Bottom - 230));
        editor.Show();
        editor.Activate();
    }

    internal TodoEditor(TodoStore store, TodoItem? item, string theme="crystal")
    {
        _store = store;
        _item = item;
        Title = item == null ? "澄 · 新增待办" : "澄 · 编辑待办";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.Height;
        Width = 346;
        ShowInTaskbar = false;
        Topmost = true;
        UseLayoutRounding = true;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
        FontSize = 13;
        bool light=theme=="frost";
        Foreground = light ? new SolidColorBrush(Color.FromRgb(20,42,66)) : Brushes.White;
        _muted=light?Brushes.DarkSlateGray:Brushes.LightSteelBlue;
        _warning=light?Brushes.DarkRed:Brushes.LightPink;
        var body = new StackPanel();
        var frame = new Border
        {
            Margin = new Thickness(10), Padding = new Thickness(18, 15, 18, 16), CornerRadius = new CornerRadius(20),
            Background = SettingsWindow.Palette(theme),
            BorderBrush = new LinearGradientBrush(Color.FromArgb(182, 233, 247, 255), Color.FromArgb(54, 217, 236, 255), 70),
            BorderThickness = new Thickness(1)
        };
        var layers = new Grid();
        layers.Children.Add(frame);
        frame.Effect = new System.Windows.Media.Effects.DropShadowEffect { ShadowDepth = 3, BlurRadius = 14, Opacity = 0.36 };
        body.Margin = new Thickness(29,26,29,27);
        layers.Children.Add(body);
        Content = layers;
        var heading = new TextBlock { Text = item == null ? "新增待办" : "编辑待办", FontSize = 16,
            FontWeight = FontWeights.SemiBold, Cursor = Cursors.SizeAll };
        heading.MouseLeftButtonDown += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); };
        body.Children.Add(heading);
        _input = new TextBox
        {
            Text = item?.Text ?? "", Style = (Style)FindResource("GlassInput"),
            Foreground = this.Foreground, CaretBrush = this.Foreground, FontSize = 14,
            TextWrapping = TextWrapping.Wrap, MinHeight = 52, MaxHeight = 96, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(6, 6, 6, 6), Margin = new Thickness(0, 12, 0, 7)
        };
        AutomationProperties.SetName(_input, "待办内容");
        AutomationProperties.SetAutomationId(_input, "TodoInput");
        body.Children.Add(_input);
        body.Children.Add(_status);
        var buttons = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 14, 0, 0) };
        Button ActionButton(string name, string id, Dock side)
        {
            var b = new Button { Style = (Style)FindResource("GlassButton"), Content = name,
                Padding = new Thickness(13, 6, 13, 6), MinWidth = 60 };
            AutomationProperties.SetAutomationId(b, id);
            DockPanel.SetDock(b, side);
            buttons.Children.Add(b);
            return b;
        }
        _delete = ActionButton("删除", "DeleteTodo", Dock.Left);
        _delete.Visibility = item == null ? Visibility.Collapsed : Visibility.Visible;
        _delete.Foreground = new SolidColorBrush(Color.FromRgb(255, 186, 186));
        _save = ActionButton(item == null ? "添加" : "保存", "SaveTodo", Dock.Right);
        _save.Background = new SolidColorBrush(Color.FromRgb(44, 111, 165));
        _save.IsDefault = true;
        var cancel = ActionButton("取消", "CancelTodo", Dock.Right);
        cancel.Foreground=Foreground;
        if(light) _delete.Foreground=Brushes.DarkRed;
        cancel.Margin = new Thickness(0, 0, 8, 0);
        body.Children.Add(buttons);
        cancel.Click += (_, _) => Close();
        _save.Click += (_, _) => Save(false);
        _delete.Click += (_, _) =>
        {
            if (_confirming) { Save(true); return; }
            _confirming = true;
            _delete.Content = "确认删除";
            _status.Foreground = _warning;
            _status.Text = "再次点击确认删除，或点取消保留原条目。";
            _save.IsEnabled = false;
            _save.IsDefault = false;
            _input.Focus();
        };
        _input.TextChanged += (_, _) => Sync();
        _input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || !_save.IsEnabled) return;
            e.Handled = true;
            Save(false);
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Loaded += (_, _) => { _input.Focus(); _input.SelectAll(); };
        Sync();
    }

    private void Sync()
    {
        _confirming = false;
        _delete.Content = "删除";
        _save.IsDefault = true;
        _save.IsEnabled = !string.IsNullOrWhiteSpace(_input.Text);
        _status.Foreground = _muted;
        _status.Text = _save.IsEnabled ? "Enter 保存    ·    Esc 取消" : "请输入待办内容";
    }

    private void Save(bool delete)
    {
        try
        {
            if (delete) _store.Delete(_item!);
            else _store.SaveItem(_item, _input.Text);
            Close();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            _status.Foreground = _warning;
            _status.Text = ex.Message;
        }
    }
}
