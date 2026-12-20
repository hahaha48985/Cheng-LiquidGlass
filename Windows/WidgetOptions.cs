using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TopBar.Services;

namespace TopBar.Windows;

internal sealed class WidgetOptions : UserControl
{
    public Action ApplyChanges { get; }
    public WidgetOptions(GlassSettings settings, Action commit, Brush inkBrush)
    {
        Foreground = inkBrush;
        FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");
        FontSize = 13;
        var stack = new StackPanel { Margin = new Thickness(9,12,9,6) };
        Content = stack;
        var rows = new StackPanel { Margin = new Thickness(0,10,0,7) };
        var labels = new Dictionary<string,string> { ["clock"]="时钟", ["weather"]="天气", ["monitor"]="系统状态", ["todo"]="今日待办" };
        var order = settings.WidgetOrder.ToList();
        var hidden = settings.HiddenWidgets.ToHashSet();
        stack.Children.Add(new TextBlock { Text = "拖动调整顺序，勾选要显示的组件", FontWeight = FontWeights.SemiBold });
        stack.Children.Add(rows);
        Button MakeButton(string label, Action click)
        {
            var button = new Button { Style = (Style)FindResource("GlassButton"), Content = label, Foreground=inkBrush,
                Margin = new Thickness(4,0,0,0), Padding = new Thickness(9,4,9,4) };
            button.Click += (_, _) => click();
            return button;
        }
        void Move(string id,int index)
        {
            if (index < 0 || index >= order.Count || order[index] == id) return;
            order.Remove(id);
            order.Insert(index,id);
            RenderRows();
        }
        void RenderRows()
        {
            rows.Children.Clear();
            foreach (string id in order)
            {
                int index = order.IndexOf(id);
                var row = new DockPanel { Margin = new Thickness(0,3,0,3), Height = 40, AllowDrop = true, Background = Brushes.Transparent };
                var grip = new TextBlock { Text = "☰", Width = 28, Foreground = inkBrush, Cursor = Cursors.SizeNS,
                    VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent };
                grip.MouseMove += (_, e) =>
                {
                    if (e.LeftButton == MouseButtonState.Pressed)
                        DragDrop.DoDragDrop(grip, new DataObject("Cheng.Widget",id), DragDropEffects.Move);
                };
                row.DragOver += (_, e) =>
                {
                    if (e.Data.GetDataPresent("Cheng.Widget"))
                        row.Background = new SolidColorBrush(Color.FromArgb(42,166,225,255));
                };
                row.DragLeave += (_, _) => row.Background = Brushes.Transparent;
                row.Drop += (_, e) =>
                {
                    row.Background = Brushes.Transparent;
                    if (e.Data.GetData("Cheng.Widget") is string from && order.Contains(from)) Move(from,index);
                };
                row.Children.Add(grip);
                var down = MakeButton("↓", () => Move(id,index + 1));
                down.ToolTip = "下移"; down.IsEnabled = index < order.Count - 1;
                var up = MakeButton("↑", () => Move(id,index - 1));
                up.ToolTip = "上移"; up.IsEnabled = index > 0;
                DockPanel.SetDock(down,Dock.Right); DockPanel.SetDock(up,Dock.Right);
                row.Children.Add(down); row.Children.Add(up);
                var check = new CheckBox { Content = labels[id], Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center,
                    IsChecked = !hidden.Contains(id), Style = (Style)FindResource("GlassCheck") };
                check.Checked += (_, _) => hidden.Remove(id);
                check.Unchecked += (_, _) => hidden.Add(id);
                row.Children.Add(check);
                rows.Children.Add(row);
            }
        }
        RenderRows();
        var seconds = new CheckBox { Content = "时钟显示秒数", IsChecked = settings.ShowSeconds, Style = (Style)FindResource("GlassCheck"),
            Foreground = inkBrush, Margin = new Thickness(28,2,0,12) };
        stack.Children.Add(seconds);
        var width = new Slider { Minimum = 210, Maximum = 300, Value = settings.WidgetWidth,
            IsSnapToTickEnabled = true, TickFrequency = 5, Style = (Style)FindResource("GlassSlider") };
        var caption = new TextBlock { Text = $"组件宽度    {width.Value:0}", Margin = new Thickness(0,6,0,4) };
        width.ValueChanged += (_, _) => caption.Text = $"组件宽度    {width.Value:0}";
        stack.Children.Add(caption);
        stack.Children.Add(width);
        stack.Children.Add(new TextBlock { Text = "屏幕高度不足时会等比缩小", Foreground = inkBrush, FontSize = 11 });
        var text = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,18,0,0) };
        text.Children.Add(new TextBlock { Text = "文字颜色", Width = 80, VerticalAlignment = VerticalAlignment.Center });
        string ink = settings.WidgetInk;
        foreach (var (id,label) in new[] { ("auto","自动"), ("white","浅色"), ("dark","深色") })
        {
            var rb = new RadioButton { GroupName = "Ink", Content = label, Foreground = inkBrush, IsChecked = ink == id,
                Margin = new Thickness(0,0,13,0), VerticalContentAlignment = VerticalAlignment.Center };
            rb.Checked += (_, _) => ink = id;
            text.Children.Add(rb);
        }
        stack.Children.Add(text);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,24,0,0) };

        ApplyChanges = () =>
        {
            settings.WidgetOrder = order.ToArray(); settings.HiddenWidgets = hidden.ToArray();
            settings.WidgetWidth = (int)width.Value; settings.ShowSeconds = seconds.IsChecked == true;
            settings.WidgetInk = ink;
            commit();
        };
        var save=MakeButton("应用挂件设置",ApplyChanges);
        save.Foreground=Brushes.White;
        save.Background = new SolidColorBrush(Color.FromRgb(47,104,147));
        actions.Children.Add(save);
        stack.Children.Add(actions);
    }
}
