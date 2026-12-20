using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using System.Windows.Media;
using TopBar.Services;

namespace TopBar.Windows;

/// <summary>
/// The control panel from the demo, as a real window: presets, transparency, frosting and what is shown.
/// Closing it only hides it; the program keeps running in the tray.
/// </summary>
internal sealed class SettingsWindow : Window
{
    private readonly SolidColorBrush Muted = new SolidColorBrush(Color.FromRgb(0xB8, 0xBE, 0xCC));
    private static readonly Brush Idle = new SolidColorBrush(Color.FromArgb(19, 255, 255, 255));
    private static readonly Brush Active = new SolidColorBrush(Color.FromRgb(47, 104, 147));

    private readonly SolidColorBrush _ink = new(Colors.White);
    private readonly Border _frame = new();
    private readonly Border _sample = new();
    private readonly Border _landscape = new();
    private readonly Backdrop _backdrop;
    private readonly Dictionary<string,Button> _themes = new();
    private WidgetOptions? _options;
    private readonly List<Button> _nav = new();
    private readonly List<FrameworkElement> _pages = new();
    private readonly TextBlock _heading = new() { FontSize=21, FontWeight=FontWeights.SemiBold };
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
    private readonly Slider _strength = new() { Minimum=0, Maximum=150, Width=300, TickFrequency=1, IsSnapToTickEnabled=true };
    private readonly TextBlock _number = new() { Width=50,TextAlignment=TextAlignment.Right,VerticalAlignment=VerticalAlignment.Center };

    private readonly DispatcherTimer _saveDelay = new() { Interval=TimeSpan.FromMilliseconds(440) };
    private Button? _reset;
    private readonly TextBlock _status = new() { FontSize=12,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,0,0) };
    private readonly DispatcherTimer _preview = new() { Interval = TimeSpan.FromMilliseconds(75) };
    private readonly GlassSettings _settings;
    private readonly Action _changed;
    private readonly Dictionary<string, Button> _presetButtons = new();
    private readonly Slider _alpha = new() { Minimum = 10, Maximum = 100, Width = 300, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _motion = new() { Minimum = 0, Maximum = 150, Width = 300, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _motionText = new() { Width = 46, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _blur = new() { Minimum = 0, Maximum = 60, Width = 300, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _alphaText = new() { Width = 46, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _blurText = new() { Width = 46, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _showBar = new() { Content = "状态栏", Foreground = Brushes.White, Margin = new Thickness(0, 0, 14, 0) };
    private readonly CheckBox _showPanel = new() { Content = "左侧面板", Foreground = Brushes.White, Margin = new Thickness(0, 0, 14, 0) };
    private readonly CheckBox _showWidgets = new() { Content = "右侧挂件", Foreground = Brushes.White };
    private readonly TextBox _city = new()
    {
        Width = 196,
        Height = 32,
        Padding = new Thickness(6, 0, 6, 0),
        VerticalContentAlignment = VerticalAlignment.Center,
        Background = new SolidColorBrush(Color.FromRgb(0x11, 0x14, 0x1A)),
        Foreground = Brushes.White,
        BorderBrush = new SolidColorBrush(Color.FromRgb(0x44, 0x4A, 0x58)),
        BorderThickness = new Thickness(1),
    };
    private readonly TextBlock _cityStatus = new()
    {
        Text = "留空后点击应用，将按 IP 自动定位。",
        FontSize = 11.5,
        Margin = new Thickness(70, 6, 0, 0), TextWrapping = TextWrapping.Wrap,
    };
    private static readonly Brush Warn = new SolidColorBrush(Color.FromRgb(0xE0, 0x8A, 0x8A));
    private Button? _cityApply;
    private bool _syncing;

    /// <summary>Set by the program: takes the city, and answers with the name it is known by, or nothing.</summary>
    public Func<string, Task<string?>>? CityChosen { get; set; }

    public SettingsWindow(GlassSettings settings, Action changed, Backdrop backdrop)
    {
        _settings = settings;
        _changed = changed;
        _backdrop=backdrop;

        Title = "澄 · 设置";
        Icon = new System.Windows.Media.Imaging.BitmapImage(new System.Uri("pack://application:,,,/Assets/cheng.ico"));
        Width = Math.Min(794,SystemParameters.WorkArea.Width-16);
        Height = Math.Min(628,SystemParameters.WorkArea.Height-16);
        WindowStyle=WindowStyle.None;
        AllowsTransparency=true;
        PreviewKeyDown+=(_,e)=>{ if(e.Key==Key.Escape){e.Handled=true;Close();} };
        MaxHeight = SystemParameters.WorkArea.Height - 20;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background=Brushes.Transparent;
        Foreground=_ink;
        _cityStatus.Foreground=Muted;
        _showBar.Foreground=_showPanel.Foreground=_showWidgets.Foreground=_ink;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
        FontSize = 13;
        foreach (var toggle in new[] { _showBar, _showPanel, _showWidgets })
            toggle.Style = (Style)FindResource("GlassCheck");
        _city.Style = (Style)FindResource("GlassInput");
        _city.CaretBrush = _city.Foreground = _ink;
        _city.Text = _settings.City;
        _city.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _cityApply?.IsEnabled == true)
            {
                e.Handled = true;
                _ = ApplyCityAsync(_city.Text);
            }
        };
        foreach (var slider in new[] { _alpha, _blur, _motion })
        {
            slider.Style = (Style)FindResource("GlassSlider");
            slider.TickFrequency = 1;
            slider.IsSnapToTickEnabled = true;
        }
        _preview.Tick += (_, _) => { _preview.Stop(); Sync(); _changed(); };
        _saveDelay.Tick += (_,_) => SaveNow();
        _scroll.Resources[typeof(ScrollBar)] = FindResource("GlassScroll");
        Content = Build();

        _alpha.ValueChanged += (_, e) =>
        {
            if (_syncing) return;
            _settings.Alpha = e.NewValue / 100.0;
            PreviewChange();
        };
        _blur.ValueChanged += (_, e) =>
        {
            if (_syncing) return;
            _settings.Blur = e.NewValue;
            PreviewChange();
        };
        _motion.ValueChanged += (_, e) =>
        {
            if (_syncing) return;
            _settings.Motion = e.NewValue / 100.0;
            _motionText.Text = $"{e.NewValue:0}%";
            QueuePreview();
        };
        _showBar.Checked += (_, _) => SetShow(() => _settings.ShowBar = true);
        _showBar.Unchecked += (_, _) => SetShow(() => _settings.ShowBar = false);
        _showPanel.Checked += (_, _) => SetShow(() => _settings.ShowPanel = true);
        _showPanel.Unchecked += (_, _) => SetShow(() => _settings.ShowPanel = false);
        _showWidgets.Checked += (_, _) => SetShow(() => _settings.ShowWidgets = true);
        _showWidgets.Unchecked += (_, _) => SetShow(() => _settings.ShowWidgets = false);

        Closing += (_, e) =>
        {
            if (_preview.IsEnabled) Commit(); else if (_saveDelay.IsEnabled) SaveNow();
            if (AllowClose) return;
            e.Cancel = true;
            Hide();
        };

        Sync();
    }

    /// <summary>Set before the application shuts down, so the window really closes.</summary>
    public bool AllowClose { get; set; }

    public Action? ExitRequested { get; set; }

    private static LinearGradientBrush Paint(string start,string end) =>
        new((Color)ColorConverter.ConvertFromString(start),(Color)ColorConverter.ConvertFromString(end),55);

    internal static Brush Palette(string theme) => theme switch
    {
        "frost"=>Paint("#F7F9FCFF","#F2DCE9F6"),
        "night"=>Paint("#F9232939","#FB090F19"),
        "aurora"=>Paint("#F3604685","#F4183955"),
        _=>Paint("#F03F5F84","#F710243D")
    };

    internal void RefreshSample()
    {
        var pixels=_backdrop.Pixels;
        int w=_backdrop.Width,h=_backdrop.Height,stride=_backdrop.Stride;
        if(w<1 || h<1 || stride<w*4 || (long)stride*h>pixels.Length) return;
        const int sw=540, sh=110;
        var data=new byte[sw*sh*4];
        for(int y=0;y<sh;y++)
        for(int x=0;x<sw;x++)
        {
            int q=(y*sw+x)*4, p=((h*3/10)+y*h*4/(10*sh))*stride+(x*w/sw)*4;
            data[q]=pixels[p]; data[q+1]=pixels[p+1];data[q+2]=pixels[p+2];
        }
        var image=System.Windows.Media.Imaging.BitmapSource.Create(sw,sh,96,96,PixelFormats.Bgr32,null,data,sw*4);
        image.Freeze();
        ((TextBlock)_sample.Child).Text=DateTime.Now.ToString("HH:mm");
        _landscape.Background=new ImageBrush(image) { Stretch=Stretch.UniformToFill };
        foreach (var button in _themes.Values)
        {
            var chip=(Border)((StackPanel)button.Content).Children[0];
            chip.Background=_landscape.Background;
        }
    }

    private void Navigate(int index)
    {

        _heading.Text=(string)_nav[index].Tag;
        if (_reset!=null) _reset.Visibility=index==0 ? Visibility.Visible:Visibility.Collapsed;
        for(int i=0;i<_nav.Count;i++)
        {
            _pages[i].Visibility=i==index?Visibility.Visible:Visibility.Collapsed;
            _nav[i].Background=i==index?Active:Brushes.Transparent;
            _nav[i].Foreground=i==index?Brushes.White:_ink;
        }
        _scroll.ScrollToTop();
    }

    private UIElement Build()
    {
        var stack = new StackPanel();
        var shell=new DockPanel();
        _frame.Child=shell;
        _frame.CornerRadius=new CornerRadius(24);
        _frame.BorderThickness=new Thickness(1);
        _frame.BorderBrush=Paint("#ACFFFFFF","#4769A6DC");
        var side=new DockPanel { Width=172,Margin=new Thickness(12,22,12,20) };
        DockPanel.SetDock(side,Dock.Left); shell.Children.Add(side);
        var logo=new StackPanel { Orientation=Orientation.Horizontal,Margin=new Thickness(9,0,0,32) };
        logo.Children.Add(new Image { Source=Icon, Width=31,Height=31 });
        logo.Children.Add(new TextBlock {Text="澄 · 设置", FontWeight=FontWeights.SemiBold,FontSize=18,Margin=new Thickness(10,2,0,0)});
        logo.MouseLeftButtonDown+=(_,e)=>{if(e.LeftButton==MouseButtonState.Pressed) DragMove();};
        DockPanel.SetDock(logo,Dock.Top);side.Children.Add(logo);
        var quit=MakeButton("退出程序",()=>ExitRequested?.Invoke());
        DockPanel.SetDock(quit,Dock.Bottom);side.Children.Add(quit);
        var tabs=new StackPanel();side.Children.Add(tabs);
        foreach(var (name,glyph) in new[]{("主题与外观","\uE790"),("桌面组件","\uE7F4"),("右侧挂件","\uE8A9"),("天气与城市","\uE753")})
        {
            int index=_nav.Count;
            var button=MakeButton(name,()=>Navigate(index));
            button.Tag=name;
            System.Windows.Automation.AutomationProperties.SetName(button,name);
            var line=new StackPanel { Orientation=Orientation.Horizontal };
            line.Children.Add(new TextBlock { Text=glyph,FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=16,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,12,0) });
            line.Children.Add(new TextBlock { Text=name,FontSize=14 });
            button.Content=line; button.Height=43;button.Margin=new Thickness(0,0,4,6);
            button.BorderThickness=new Thickness(0);
            button.HorizontalContentAlignment=HorizontalAlignment.Left;
            _nav.Add(button);tabs.Children.Add(button);
        }
        var pane=new DockPanel {Margin=new Thickness(10,19,22,18)};
        shell.Children.Add(pane);
        var title=new DockPanel {Margin=new Thickness(0,0,0,16),Background=Brushes.Transparent};
        var close=MakeButton("×",Close);close.FontSize=17;close.Padding=new Thickness(11,2,11,4);
        DockPanel.SetDock(close,Dock.Right);title.Children.Add(close);
        title.Children.Add(_heading);
        title.MouseLeftButtonDown+=(_,e)=>{if(!e.Handled && e.LeftButton==MouseButtonState.Pressed)DragMove();};
        DockPanel.SetDock(title,Dock.Top);pane.Children.Add(title);
        var footer=new DockPanel {LastChildFill=false,Margin=new Thickness(0,12,0,0)};
        var done=MakeButton("完成", ()=>{if(_pages[2].IsVisible) _options?.ApplyChanges(); Close();});done.Background=Active;done.Foreground=Brushes.White;done.Padding=new Thickness(25,7,25,7);
        DockPanel.SetDock(done,Dock.Right);footer.Children.Add(done);
        var reset=MakeButton("重置当前主题",()=>{_settings.ResetAppearance();Commit();});
        reset.ToolTip="仅恢复当前主题的材质、折射和动效，其他主题和桌面布局不变";
        _reset=reset;
        footer.Children.Add(reset);
        _status.Foreground=Muted;
        footer.Children.Add(_status);
        DockPanel.SetDock(footer,Dock.Bottom);pane.Children.Add(footer);
        pane.Children.Add(_scroll);_scroll.Content=stack;
        StackPanel Section(string title)
        {
            var inner = new StackPanel();
            inner.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold });
            var card=new Border
            {
                Child = inner, Margin = new Thickness(0, 0, 0, 12),
                Padding = new Thickness(16, 14, 16, 16), CornerRadius = new CornerRadius(16),
                Background = new SolidColorBrush(Color.FromArgb(12, 212, 239, 255)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(33, 220, 240, 255)), BorderThickness = new Thickness(1)
            };
            stack.Children.Add(card);_pages.Add(card);
            return inner;
        }

        var glass = Section("桌面主题");
        _landscape.Height=91;_landscape.CornerRadius=new CornerRadius(15);
        _landscape.Margin=new Thickness(0,11,0,11);
        _landscape.Background=Paint("#567FA4","#0E3151");
        _sample.CornerRadius=new CornerRadius(16);_sample.BorderBrush=Brushes.White;
        _sample.HorizontalAlignment=HorizontalAlignment.Center;_sample.VerticalAlignment=VerticalAlignment.Center;
        _sample.Padding=new Thickness(23,6,23,9);
        _sample.Child=new TextBlock {Text=DateTime.Now.ToString("HH:mm"),FontSize=32,FontWeight=FontWeights.Light};
        _landscape.Child=_sample;glass.Children.Insert(0,_landscape);
        var themes=new UniformGrid {Columns=4, Margin=new Thickness(0,8,0,3)};
        foreach(var (id,name) in new[]{("crystal","澄澈"),("frost","霜白"),("night","曜夜"),("aurora","极光")})
        {
            var b=MakeButton(name,()=>{_settings.ApplyTheme(id);Commit();});
            var content=new StackPanel();
            var tint=Palette(id);
            tint.Opacity=id=="crystal"?.42:id=="aurora"?.73:.9;
            content.Children.Add(new Border {Width=86,Height=36,CornerRadius=new CornerRadius(8),Background=Palette(id),
                Child=new Border {Margin=new Thickness(12,6,12,6),CornerRadius=new CornerRadius(7),Background=tint,BorderThickness=new Thickness(1),BorderBrush=Brushes.AliceBlue},
                Margin=new Thickness(0,0,0,4)});
            content.Children.Add(new TextBlock {Text=name,TextAlignment=TextAlignment.Center});
            b.Content=content;
            System.Windows.Automation.AutomationProperties.SetName(b,name);
            _themes[id]=b;themes.Children.Add(b);
        }
        glass.Children.Add(themes);
        var presets = new UniformGrid { Columns = 3, Margin = new Thickness(0, 12, 0, 2) };
        foreach (var (key, text, hint) in new[] { ("natural", "液态", "通透 · 动态折射"), ("textured", "质感", "柔化背景"), ("frosted", "磨砂", "突出文字") })
        {
            string name = key;
            var button = MakeButton(text, () =>
            {
                _settings.ApplyPreset(name);
                Commit();
            });
            var label = new StackPanel();
            label.Children.Add(new TextBlock { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center });
            label.Children.Add(new TextBlock { Text = hint, FontSize = 11, Opacity = 0.84, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 3, 0, 0) });
            button.Content = label;
            button.Padding = new Thickness(3, 9, 3, 9);
            System.Windows.Automation.AutomationProperties.SetName(button, text);
            _presetButtons[key] = button;
            presets.Children.Add(button);
        }
        glass.Children.Add(presets);

        var alphaRow = new StackPanel { Orientation = Orientation.Horizontal };
        alphaRow.Children.Add(_alpha);
        alphaRow.Children.Add(_alphaText);
        glass.Children.Add(Row("透明度", alphaRow));

        var blurRow = new StackPanel { Orientation = Orientation.Horizontal };
        blurRow.Children.Add(_blur);
        blurRow.Children.Add(_blurText);
        glass.Children.Add(Row("模糊半径", blurRow));

        var refraction=_strength;
        refraction.Style=(Style)FindResource("GlassSlider");
        var number=_number;
        refraction.ValueChanged += (_, e) =>
        {
            if(_syncing)return;
            _settings.Refraction = e.NewValue / 100;
            number.Text = $"{e.NewValue:0}%";
            QueuePreview();
        };
        var strength = new StackPanel { Orientation = Orientation.Horizontal };
        strength.Children.Add(refraction);
        strength.Children.Add(number);
        glass.Children.Add(Row("折射强度", strength));

        var motionRow = new StackPanel { Orientation = Orientation.Horizontal };
        motionRow.Children.Add(_motion);
        motionRow.Children.Add(_motionText);
        _motion.ToolTip = "调节跟随高光、折射与按压回弹，设为 0 可关闭";
        glass.Children.Add(Row("动效强度", motionRow));

        var display = Section("桌面组件");

        var showRow = new StackPanel { Orientation = Orientation.Horizontal };
        showRow.Children.Add(_showBar);
        showRow.Children.Add(_showPanel);
        showRow.Children.Add(_showWidgets);
        display.Children.Add(Row("显示", showRow));
        var widgets=Section("挂件布局");
        _options=new WidgetOptions(_settings,Commit,_ink);
        widgets.Children.Add(_options);
        var weather = Section("天气");

        var cityRow = new StackPanel { Orientation = Orientation.Horizontal };
        cityRow.Children.Add(_city);
        _cityApply = MakeButton("应用", () => _ = ApplyCityAsync(_city.Text));
        _cityApply.Margin = new Thickness(8, 0, 0, 0);
        cityRow.Children.Add(_cityApply);
        weather.Children.Add(Row("城市", cityRow));
        weather.Children.Add(_cityStatus);

        var actions = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 2, 0, 0) };
        actions.Children.Add(MakeButton("全部显示", () =>
        {
            _settings.ShowBar = _settings.ShowPanel = _settings.ShowWidgets = true;
            Commit();
        }));
        actions.Children.Add(MakeButton("全部隐藏", () =>
        {
            _settings.ShowBar = _settings.ShowPanel = _settings.ShowWidgets = false;
            Commit();
        }));
        actions.Margin=new Thickness(66,22,0,0);
        display.Children.Add(actions);
        Navigate(0);
        return _frame;
    }

    private StackPanel Row(string label, UIElement content)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        row.Children.Add(new TextBlock
        {
            Text = label,
            Width = 70,
            Foreground = Muted,
            VerticalAlignment = VerticalAlignment.Center,
        });
        row.Children.Add(content);
        return row;
    }

    private Button MakeButton(string text, Action action)
    {
        var button = new Button
        {
            Style = (Style)Application.Current.FindResource("GlassButton"),
            Content = text,
            Padding = new Thickness(12, 5, 12, 5),
            Margin = new Thickness(0, 0, 6, 0),
            Background = Idle,
            Foreground = _ink,
            BorderBrush = new SolidColorBrush(Color.FromArgb(55,135,175,205)),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
        };
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>
    /// What the button next to the city does. The lookup takes a moment, so the button is held while
    /// it runs; a place that is not found leaves the setting as it was and says so.
    /// </summary>
    public async Task ApplyCityAsync(string text)
    {
        if (CityChosen is null || _cityApply is null) return;

        _cityApply.IsEnabled = false;
        _city.IsReadOnly = true;
        string? name;
        try
        {
            name = await CityChosen(text);
        }
        finally
        {
            _cityApply.IsEnabled = true;
            _city.IsReadOnly = false;
        }

        if (name is null)
        {
            _cityStatus.Text = "找不到这个城市，原来的设置没有改动";
            _cityStatus.Foreground = Warn;
            return;
        }

        _cityStatus.Foreground = Muted;
        _cityStatus.Text = name.Length == 0 ? "已改为按 IP 自动定位" : $"已设为 {name}";
        // The box shows the name the place is really known by, so what is saved is what is seen.
        _city.Text = name;
    }

    private void SetShow(Action apply)
    {
        if (_syncing) return;
        apply();
        Commit();
    }

    private void PreviewChange()
    {
        _settings.Preset = "custom";
        _alphaText.Text=$"{_alpha.Value:0}%";
        _blurText.Text=$"{_blur.Value:0}px";
        QueuePreview();
    }

    private void QueuePreview()
    {
        // Limit rendering independently of disk writes during a slider drag.
        if (!_preview.IsEnabled) _preview.Start();
        _saveDelay.Stop();
        _saveDelay.Start();
        _status.Text="预览中…";
    }

    private void SaveNow()
    {
        _saveDelay.Stop();
        _status.Text = _settings.Save() ? "已保存" : "保存失败，请检查目录权限";
    }

    private void Commit()
    {
        _preview.Stop();
        Sync();
        SaveNow();
        _changed();
    }

    private void Sync()
    {
        _syncing = true;
        try
        {
            bool light=_settings.Theme=="frost";
            _ink.Color=light?Color.FromRgb(19,42,65):Colors.White;
            Muted.Color=light?Color.FromRgb(56,77,99):Color.FromRgb(203,221,239);
            _frame.Background=Palette(_settings.Theme);
            _sample.Background=Palette(_settings.Theme);
            _sample.Background.Opacity=1-.48*_settings.Alpha;
            _sample.BorderThickness=new Thickness(.6+_settings.Refraction);
            _sample.Effect=new System.Windows.Media.Effects.DropShadowEffect {Opacity=.38,ShadowDepth=2,BlurRadius=4+_settings.Blur*.25};
            _strength.Value=Math.Round(_settings.Refraction*100);
            _number.Text=$"{_strength.Value:0}%";
            foreach(var (id,b) in _themes)
            {
                bool current=id==_settings.Theme;
                b.Background=current?Active:Idle;
                b.Foreground=current?Brushes.White:_ink;
                b.BorderBrush=current?Brushes.LightSkyBlue:Brushes.Transparent;
            }
            _alpha.Value = Math.Round(_settings.Alpha * 100);
            _blur.Value = Math.Round(_settings.Blur);
            _motion.Value = Math.Round(_settings.Motion * 100);
            _motionText.Text = $"{_motion.Value:0}%";
            _alphaText.Text = $"{Math.Round(_settings.Alpha * 100):0}%";
            _blurText.Text = $"{Math.Round(_settings.Blur):0}px";
            _showBar.IsChecked = _settings.ShowBar;
            _showPanel.IsChecked = _settings.ShowPanel;
            _showWidgets.IsChecked = _settings.ShowWidgets;
            foreach (var (key, button) in _presetButtons)
            {
                bool selected = key == _settings.Preset;
                button.Foreground=selected?Brushes.White:_ink;
                button.Background = selected ? Active : Idle;
                button.BorderBrush = selected ? Brushes.LightSkyBlue : new SolidColorBrush(Color.FromArgb(36, 232, 247, 255));
            }
        }
        finally
        {
            _syncing = false;
        }
    }
}
