using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using TopBar.Controls;
using TopBar.Services;

namespace TopBar.Windows;

internal sealed class WidgetWindow : GlassWindow
{
    private static readonly CultureInfo ZhCn = CultureInfo.GetCultureInfo("zh-CN");
    private static readonly Brush Dark = new SolidColorBrush(Color.FromRgb(12, 27, 50));
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Grid _root;
    private readonly GlassSettings _options;
    private readonly WeatherService? _weather;

    private bool? _dark;
    private bool _closed;
    private readonly string _kind;
    private readonly TextBlock _time = Label("", 48);
    private readonly TextBlock _date = Label("", 12.5, 0.94);
    private readonly TextBlock _city = Label("当前位置", 13);
    private readonly TextBlock _temperature = Label("—°", 32);
    private readonly TextBlock _condition = Label("获取中…", 12);
    private readonly TextBlock _details = Label("", 10.5, 0.92);
    private readonly TextBlock _updated = Label("", 10, 0.85);
    private readonly ContentControl _symbol = new() { Height = 44, Width = 44 };
    private readonly List<(TextBlock Day, ContentControl Icon, TextBlock Degrees)> _forecast = [];
    private string? _weatherKey;
    private readonly TextBlock _network = Label("", 11.5);
    private readonly List<(Ellipse Arc, TextBlock Value)> _gauges = [];
    private readonly List<Polyline> _lines = [];
    private readonly Queue<double?[]> _history = new();
    private readonly SystemMonitor _system = new();
    private readonly GpuMonitor? _gpu;
    private double? _gpuValue;
    private bool _sampling;
    private const double Size = 56, ThicknessDip = 4;
    private const double Length = Math.PI * (Size - ThicknessDip) / ThicknessDip;

    public static WidgetWindow Create(PhysRect rect, string kind, TodoStore todo, bool layered = true,
        WeatherService? weather = null, bool desktopLayer = false, GlassSettings? settings = null)
    {
        var root = new Grid { Width = 240, Height = 240.0 * rect.H / rect.W };
        return new WidgetWindow(rect, root, kind, todo, layered, weather, desktopLayer, settings ?? new GlassSettings());
    }

    private WidgetWindow(PhysRect rect, Grid root, string kind, TodoStore todo, bool layered,
        WeatherService? weather, bool desktopLayer, GlassSettings settings)
        : base(rect, new Viewbox { Child = root, Stretch = Stretch.Uniform }, layered, desktopLayer)
    {
        _root = root;
        _kind = kind;
        _options = settings;
        _weather = weather;
        _root.Resources["WidgetInk"] = Brushes.White;
        _root.SetResourceReference(TextBlock.ForegroundProperty, "WidgetInk");
        switch (kind)
        {
            case "clock": BuildClock(); break;
            case "weather": BuildWeather(); break;
            case "monitor": _gpu = new GpuMonitor(); BuildMonitor(); break;
            case "todo": root.Children.Add(new TodoView(todo, settings)); break;
        }
        _timer.Tick += (_, _) => { if (IsVisible && CurrentRect.X < TopBar.Interop.Win32.GetSystemMetrics(0)) Refresh(); };
        Loaded += (_, _) =>
        {
            if (_weather != null) _weather.Updated += OnWeatherUpdated;
            Refresh();
            if (kind != "todo") _timer.Start();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            if (_weather != null) _weather.Updated -= OnWeatherUpdated;
        };
    }

    public override void ApplyGlass(GlassSettings settings, Backdrop? backdrop)
    {

        base.ApplyGlass(settings, backdrop);
        SetInk();
        if (_kind == "clock" || _kind == "weather" && IsLoaded) Refresh();
    }

    public override void Redraw()
    {
        base.Redraw();
        SetInk();
    }

    private void SetInk()
    {
        bool dark = _options.WidgetInk == "dark" || (_options.WidgetInk == "auto" && _options.Theme == "frost");
        if (_dark == dark) return;
        _dark = dark;
        string[] colors = dark ? ["#006BA6","#98500E","#7546B0"] : ["#84DEFF","#FFD18E","#D1B2FF"];
        for (int i=0;i<_lines.Count;i++)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[i]));
            _lines[i].Stroke = _gauges[i].Item1.Stroke = brush;
        }
        _root.Resources["WidgetInk"] = dark ? Dark : Brushes.White;
        if (CardContent.Effect is DropShadowEffect shadow)
        {
            shadow.Color = dark ? Colors.White : Colors.Black;
            shadow.Opacity = dark ? 0.14 : 0.37;
        }
    }

    private static TextBlock Label(string text, double size, double opacity = 1)
    {
        var block = new TextBlock { Text = text, FontSize = size, Opacity = opacity, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis };
        block.SetResourceReference(TextBlock.ForegroundProperty, "WidgetInk");
        return block;
    }

    private static TextBlock Heading(string title)
    {
        var t = Label(title, 14);
        t.FontWeight = FontWeights.SemiBold;
        return t;
    }

    private void BuildClock()
    {
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,-6,0,0) };
        _time.FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI");
        _time.FontWeight = FontWeights.Light;
        _time.TextAlignment = _date.TextAlignment = TextAlignment.Center;
        _date.Margin = new Thickness(0, 1, 0, 0);
        stack.Children.Add(_time);
        stack.Children.Add(_date);
        _root.Children.Add(stack);
    }

    private void BuildWeather()
    {
        var stack = new StackPanel { Margin = new Thickness(16, 11, 16, 0) };
        var top = new DockPanel { Height = 60 };
        var right = new StackPanel { Width = 83, HorizontalAlignment = HorizontalAlignment.Right };
        _condition.TextAlignment = TextAlignment.Center;
        right.Children.Add(_symbol);
        right.Children.Add(_condition);
        DockPanel.SetDock(right, Dock.Right);
        top.Children.Add(right);
        _city.FontWeight = FontWeights.SemiBold;
        var left = new StackPanel();
        left.Children.Add(_city);
        left.Children.Add(_temperature);
        top.Children.Add(left);
        stack.Children.Add(top);
        var days = new UniformGrid { Columns = 3, Height = 61 };
        foreach (int i in Enumerable.Range(0,3))
        {
            var day = Label("", 10.5, 0.94);
            var icon = new ContentControl { Width = 20, Height = 20, Margin = new Thickness(0, 2, 0, 2) };
            var degrees = Label("", 11.5);
            day.TextAlignment = degrees.TextAlignment = TextAlignment.Center;
            var cell = new StackPanel();
            cell.Children.Add(day);
            cell.Children.Add(icon);
            cell.Children.Add(degrees);
            days.Children.Add(cell);
            _forecast.Add((day, icon, degrees));
        }
        stack.Children.Add(new Border { Child = days, BorderThickness = new Thickness(0, 1, 0, 0),
            BorderBrush = new SolidColorBrush(Color.FromArgb(55,255,255,255)),
            Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(0, 6, 0, 0) });
        _root.Children.Add(stack);
        var refresh = new Button { Content="\uE72C", FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=12,
            Style=(Style)FindResource("GlassButton"), Width=26,Height=24,Padding=new Thickness(0),
            HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Bottom,
            Margin=new Thickness(0,0,12,9),Focusable=false,ToolTip="刷新天气" };
        refresh.SetResourceReference(ForegroundProperty,"WidgetInk");
        System.Windows.Automation.AutomationProperties.SetName(refresh,"刷新天气");
        refresh.Click+=async (_,_)=>{
            if(_weather==null)return;
            refresh.IsEnabled=false;
            refresh.Content="…";
            try { await _weather.RefreshAsync(true); }
            finally { refresh.Content="\uE72C";refresh.IsEnabled=true; }
        };
        _updated.HorizontalAlignment = HorizontalAlignment.Center;
        _details.TextAlignment = TextAlignment.Center;
        _details.MaxWidth=170;
        AddDetails(_updated, _details);
        _root.Children.Add(refresh);
    }

    private void OnWeatherUpdated() => Dispatcher.InvokeAsync(() => { if (!_closed) RefreshWeather(); });

    private void RefreshWeather()
    {
        if (_weather == null) return;
        if (_weather.IsDue) _ = _weather.RefreshAsync();
        var snapshot = _weather.Snapshot;
        bool stale=snapshot!=null && DateTime.UtcNow-snapshot.FetchedAt>TimeSpan.FromMinutes(30);
        var key = $"{stale}:{snapshot?.FetchedAt.Ticks}:{snapshot?.Offline}:{_weather.Tried}:{DateTime.Today.Ticks}:{_options.Motion>0}";
        if (key == _weatherKey) return;
        _weatherKey = key;
        if (snapshot == null)
        {
            _city.Text = "当前位置";
            _temperature.Text = "—°";
            _symbol.Content = null;
            _condition.Text = _weather.Tried ? "暂无数据" : "获取中…";
            _details.Text = _updated.Text = "联网后自动更新";
        }
        else
        {
            _city.Text = string.IsNullOrWhiteSpace(snapshot.City) ? "当前位置" : snapshot.City;
            _city.ToolTip = _city.Text;
            _temperature.Text = $"{snapshot.Temperature:0.#}°";
            _temperature.FontSize=_temperature.Text.Length>5?23:30;
            var now = WeatherGlyph.Describe(snapshot.Code, snapshot.IsDay);
            _condition.Text = (snapshot.ForecastCondition?"预报 · ":"")+(snapshot.Condition??now.Text);
            _condition.ToolTip=_condition.Text;
            _symbol.Content = WeatherGlyph.Create(now.Kind, 42, _options.Motion > 0 && !stale && !snapshot.Offline);
            var parts=new List<string>();
            if(snapshot.Apparent is double feel)parts.Add($"体感 {feel:0.#}°");
            if(snapshot.Humidity is int rh)parts.Add($"湿度 {rh}%");
            if(snapshot.Wind is double speed)parts.Add($"风速 {speed:0.#} km/h");
            _details.Text=string.Join("  ",parts);
            var date=snapshot.ObservedUtc?.AddHours(8)??snapshot.FetchedAt.ToLocalTime();
            string stamp=(date.Date!=DateTime.Today?date.ToString("M/d "):"")+snapshot.ObservedAt;
            _updated.Text=(snapshot.Offline?"离线 · ":stale?"缓存 · ":"")+snapshot.Source+"  "+stamp;
            _city.ToolTip=$"{snapshot.City} · {snapshot.Source}  {stamp}";
            _details.ToolTip=_temperature.ToolTip = _details.Text;
        }
        var days=snapshot?.Days.Where(day=>!DateTime.TryParseExact(day.Date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date) || date>=DateTime.Today).ToList();
        for (int i = 0; i < _forecast.Count; i++)
        {
            var row = _forecast[i];
            if (days == null || i >= days.Count)
            {
                row.Day.Text = row.Degrees.Text = "—";
                row.Icon.Content = null;
                continue;
            }
            var d = days[i];
            row.Day.Text = d.NightOnly && DayLabel(d.Date)=="今天" ? "今晚" : DayLabel(d.Date);
            row.Degrees.Text = d.NightOnly ? $"最低 {d.Min:0}°" : $"{d.Max:0}° / {d.Min:0}°";
            row.Degrees.ToolTip = $"{d.Description??WeatherGlyph.Describe(d.Code).Text}  最高 {d.Max:0}°，最低 {d.Min:0}°";
            row.Icon.Content = WeatherGlyph.Create(WeatherGlyph.Describe(d.Code,!d.NightOnly).Kind, 18);
        }
    }

    private static string DayLabel(string date)
    {
        if (!DateTime.TryParseExact(date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var day)) return date;
        if (day == DateTime.Today) return "今天";
        if (day == DateTime.Today.AddDays(1)) return "明天";
        return "周" + "日一二三四五六"[(int)day.DayOfWeek];
    }

    private void BuildMonitor()
    {
        var stack = new StackPanel { Margin = new Thickness(14, 12, 14, 0) };
        var title = Heading("系统状态");
        title.Margin = new Thickness(2,0,0,0);
        var head = new DockPanel();
        var duration = Label("近 45 秒",10,.83);
        DockPanel.SetDock(duration,Dock.Right);
        head.Children.Add(duration);
        head.Children.Add(title);
        stack.Children.Add(head);
        var rings = new UniformGrid { Columns = 3, Margin = new Thickness(0, 13, 0, 0) };
        var graph = new Canvas { Width = 204, Height = 29, ClipToBounds = true, Background = Brushes.Transparent };
        foreach (var (name, start, end) in new[] {
            ("CPU", "#9DEAFF", "#539BFF"), ("内存", "#AAFCCC", "#40DBB4"), ("GPU", "#EBC1FF", "#A58BFF") })
        {
            Color a = (Color)ColorConverter.ConvertFromString(start);
            Color b = (Color)ColorConverter.ConvertFromString(end);
            var host = new Grid { Height = 78 };
            var track = new Ellipse { Width = Size, Height = Size, StrokeThickness = ThicknessDip,
                Stroke = new SolidColorBrush(Color.FromArgb(56,255,255,255)), VerticalAlignment = VerticalAlignment.Top };
            var arc = new Ellipse { Width = Size, Height = Size, StrokeThickness = ThicknessDip,
                Stroke = new LinearGradientBrush(a,b,35), StrokeDashArray = new DoubleCollection { Length, Length },
                StrokeDashOffset = Length, StrokeDashCap = PenLineCap.Round, Visibility = Visibility.Hidden,
                VerticalAlignment = VerticalAlignment.Top, RenderTransform = new RotateTransform(-90), RenderTransformOrigin = new Point(0.5,0.5) };
            var value = Label("—", 12.5);
            value.HorizontalAlignment = HorizontalAlignment.Center;
            value.FontWeight = FontWeights.SemiBold;
            value.Margin = new Thickness(0,0,0,22);
            var caption = Label(name,11);
            caption.VerticalAlignment = VerticalAlignment.Bottom;
            caption.HorizontalAlignment = HorizontalAlignment.Center;
            host.Children.Add(track); host.Children.Add(arc); host.Children.Add(value); host.Children.Add(caption);
            if (name == "GPU") host.ToolTip = "各显卡中最繁忙的 GPU 引擎，无法读取时显示 —";
            _gauges.Add((arc,value));
            rings.Children.Add(host);
            var line = new Polyline { Stroke = new SolidColorBrush(a), StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round };
            graph.Children.Add(line);
            _lines.Add(line);
        }
        stack.Children.Add(rings);
        _network.TextAlignment = TextAlignment.Center;
        _network.Margin = new Thickness(0, 7, 0, 0);
        stack.Children.Add(_network);
        _root.Children.Add(stack);
        graph.VerticalAlignment = VerticalAlignment.Bottom;
        graph.Margin = new Thickness(0,0,0,9);
        graph.ToolTip = "CPU、内存和 GPU 最近 45 秒的使用率";
        _root.Children.Add(graph);
    }

    // The details open inside the card, keeping neighbouring controls stationary.
    private void AddDetails(FrameworkElement idle, FrameworkElement detail)
    {
        var slot = new Grid { Height = 30, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(10,0,10,6), ClipToBounds = true };
        idle.HorizontalAlignment = HorizontalAlignment.Center;
        detail.Opacity = 0;
        var slide = new TranslateTransform();
        detail.RenderTransform = slide;
        slot.Children.Add(idle);
        slot.Children.Add(detail);
        _root.Children.Add(slot);
        void Reveal(bool show)
        {
            var duration = TimeSpan.FromMilliseconds(_options.Motion == 0 ? 0 : 190);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(show ? 9 : 0, show ? 0 : 9, duration) { EasingFunction = ease });
            idle.BeginAnimation(OpacityProperty, new DoubleAnimation(show ? 0 : 0.88, duration));
            detail.BeginAnimation(OpacityProperty, new DoubleAnimation(show ? 1 : 0, duration));
        }
        MouseEnter += (_, _) => Reveal(true);
        MouseLeave += (_, _) => Reveal(false);
    }

    private void Refresh()
    {
        if (_kind == "clock")
        {
            var now = DateTime.Now;
            string time = now.ToString(_options.ShowSeconds ? "HH:mm:ss" : "HH:mm");
            if (_time.Text != time)
            {
                if (!_options.ShowSeconds && _time.Text.Length != 0 && _options.Motion > 0)
                    _time.BeginAnimation(OpacityProperty, new DoubleAnimation(0.70, 1, TimeSpan.FromMilliseconds(200)));
                _time.FontSize = _options.ShowSeconds ? 41 : 49;
                _time.Text = time;
                _date.Text = now.ToString("M月d日   dddd", ZhCn);
            }
        }
        else if (_kind == "weather") RefreshWeather();
        else if (_kind == "monitor")
        {
            _system.Sample();
            SetRing(0,_system.CpuPercent);
            SetRing(1,_system.MemoryPercent);
            SetRing(2,_gpuValue);
            _network.Text = $"↓ {Rate(_system.NetDownBytesPerSecond)}     ↑ {Rate(_system.NetUpBytesPerSecond)}";
            _history.Enqueue([_system.CpuPercent, _system.MemoryPercent, _gpuValue]);
            if (_history.Count > 45) _history.Dequeue();
            for(int i = 0; i < 3; i++)
            {
                var points = new PointCollection();
                int x = 45 - _history.Count;
                foreach (var sample in _history)
                {
                    if (sample[i] is double value) points.Add(new Point(x * 203.0 / 44, 27 - value * 0.25));
                    x++;
                }
                _lines[i].Points = points;
            }
            if (IsLoaded && !_sampling) _ = SampleGpuAsync();
        }
    }

    private async Task SampleGpuAsync()
    {
        _sampling = true;
        try
        {
            _gpuValue = await Task.Run(_gpu!.Sample);
            if (!_closed) SetRing(2, _gpuValue);
        }
        finally { _sampling = false; }
    }

    private void SetRing(int index, double? value)
    {
        var (arc, label) = _gauges[index];
        double pct = Math.Clamp(value ?? 0, 0, 100);
        double to = Length * (1 - pct / 100);
        double from = arc.StrokeDashOffset;
        arc.Visibility = pct > 0.5 ? Visibility.Visible : Visibility.Hidden;
        arc.StrokeDashOffset = to;
        if (IsLoaded && _options.Motion > 0 && Math.Abs(from - to) > 0.05)
        {
            var animation = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(300))
                { FillBehavior = FillBehavior.Stop, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            Timeline.SetDesiredFrameRate(animation, 24);
            arc.BeginAnimation(Shape.StrokeDashOffsetProperty, animation);
        }
        label.Text = value.HasValue ? $"{pct:0}%" : "—";
    }

    private static string Rate(double bps) => bps < 1024 ? $"{bps:0} B/s" :
        bps < 1048576 ? $"{bps / 1024:0} KB/s" : $"{bps / 1048576:0.0} MB/s";
}
