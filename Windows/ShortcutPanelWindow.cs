using System.Windows.Media.Animation;
using System.Windows.Threading;
using TopBar.Services;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using TopBar.Controls;
using TopBar.Interop;

namespace TopBar.Windows;

/// <summary>The shortcut panel on the left: the real desktop items, grouped, with their real icons.</summary>
internal sealed class ShortcutPanelWindow : GlassWindow
{
    private readonly SolidColorBrush Ink = new(Colors.White);
    private readonly SolidColorBrush Muted = new(Color.FromArgb(208,255,255,255));
    private readonly HashSet<string> _folded = new();
    private readonly TextBox _search = new() { Background=Brushes.Transparent, BorderThickness=new Thickness(0),
        VerticalContentAlignment=VerticalAlignment.Center, FontSize=12 };
    public override void ApplyGlass(GlassSettings settings, Backdrop? backdrop)
    {
        base.ApplyGlass(settings,backdrop);
        var color = settings.Theme=="frost" ? Color.FromRgb(22,42,65) : Colors.White;
        Ink.Color=color;
        color.A=205;
        Muted.Color=color;
        if (CardContent.Effect is System.Windows.Media.Effects.DropShadowEffect shadow)
            shadow.Opacity = settings.Theme=="frost" ? 0 : .36;
    }
    private static readonly Brush Hover = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));

    // The name under each icon: the same family the bar uses, two lines at most.
    private static readonly FontFamily LabelFont = new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
    private const double LabelSize = 10.5;
    private const double LabelWidth = 70;
    private const int LabelLines = 2;

    private static Typeface? _labelFace;
    private static double _labelDip = 1.0;
    private static double _labelLine;

    private readonly DesktopCatalog _catalog;
    private DesktopLayout Layout => _catalog.Layout;
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility=ScrollBarVisibility.Auto, HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };
    private readonly Dictionary<string,Border> _cells = new(StringComparer.OrdinalIgnoreCase);
    private readonly Button _recent = SmallButton("最近添加");
    private readonly DispatcherTimer _return = new() { Interval=TimeSpan.FromSeconds(4) };
    private bool _closed;
    public event Action<DesktopItem>? Locate;

    public ShortcutPanelWindow(PhysRect rect,DesktopCatalog catalog,bool layered=true,bool desktopLayer=false)
        : this(rect,catalog,new DockPanel { Margin=new Thickness(13,13,10,12) },layered,desktopLayer) { }

    private ShortcutPanelWindow(PhysRect rect,DesktopCatalog catalog,DockPanel root,bool layered,bool desktopLayer)
        : base(rect,root,layered,desktopLayer)
    {
        _catalog=catalog;
        PrepareLabel();
        _scroll.Resources[typeof(ScrollBar)] = FindResource("GlassScroll");
        var header=new DockPanel { Margin=new Thickness(4,0,6,3) };
        var groups=SmallButton("分组");
        groups.Click+=(_,_)=>GroupsMenu(groups);
        DockPanel.SetDock(groups,Dock.Right);
        header.Children.Add(groups);
        _recent.Click+=(_,_)=>RecentMenu();
        DockPanel.SetDock(_recent,Dock.Right);
        header.Children.Add(_recent);
        header.Children.Add(new TextBlock { Text="快捷方式", FontSize=14, FontWeight=FontWeights.SemiBold, Foreground=Ink, VerticalAlignment=VerticalAlignment.Center });
        DockPanel.SetDock(header,Dock.Top);
        root.Children.Add(header);
        _recent.Foreground=groups.Foreground=Ink;
        var searchBox=new Border { Background=new SolidColorBrush(Color.FromArgb(36,128,162,193)),
            BorderBrush=new SolidColorBrush(Color.FromArgb(75,172,210,237)),BorderThickness=new Thickness(1),
            CornerRadius=new CornerRadius(16),Height=33,Margin=new Thickness(4,8,6,4),Padding=new Thickness(11,0,9,0) };
        var field=new DockPanel();
        field.Children.Add(new TextBlock { Text="\uE721",FontFamily=new FontFamily("Segoe MDL2 Assets"),Foreground=Muted,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,0) });
        var clear=SmallButton("×");
        clear.Padding=new Thickness(6,0,6,0);
        clear.Foreground=Ink;
        clear.Visibility=Visibility.Collapsed;
        clear.Click+=(_,_)=>_search.Clear();
        DockPanel.SetDock(clear,Dock.Right); field.Children.Add(clear);
        var holder=new Grid();
        var hint=new TextBlock { Text="搜索快捷方式     Ctrl + K",Foreground=Muted,VerticalAlignment=VerticalAlignment.Center,FontSize=12,IsHitTestVisible=false };
        holder.Children.Add(hint);
        _search.Foreground=_search.CaretBrush=Ink;
        System.Windows.Automation.AutomationProperties.SetName(_search,"搜索快捷方式");
        holder.Children.Add(_search);
        field.Children.Add(holder);searchBox.Child=field;
        DockPanel.SetDock(searchBox,Dock.Top);root.Children.Add(searchBox);
        searchBox.PreviewMouseLeftButtonDown+=(_,_)=>FocusSearch();
        PreviewKeyDown+=(_,e)=>{
            if (e.Key==Key.K && Keyboard.Modifiers==ModifierKeys.Control) { FocusSearch(); _search.SelectAll(); e.Handled=true; }
            if (e.Key==Key.Escape && _search.IsKeyboardFocusWithin) { _search.Clear(); Keyboard.ClearFocus(); e.Handled=true; }
        };
        _search.TextChanged+=(_,_)=>{
            bool empty=_search.Text.Length==0;
            hint.Visibility=empty?Visibility.Visible:Visibility.Collapsed;
            clear.Visibility=empty?Visibility.Collapsed:Visibility.Visible;
            Refresh();_scroll.ScrollToTop();
        };
        root.Children.Add(_scroll);
        (bool Above, bool Below) fades = default;
        _scroll.ScrollChanged += (_, _) =>
        {
            bool above = _scroll.VerticalOffset > 0.5;
            bool below = _scroll.VerticalOffset < _scroll.ScrollableHeight - 0.5;
            if (fades == (above, below)) return;
            fades = (above, below);
            _scroll.OpacityMask = above || below ? new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop(above ? Colors.Transparent : Colors.White, 0),
                    new GradientStop(Colors.White, 0.035),
                    new GradientStop(Colors.White, 0.96),
                    new GradientStop(below ? Colors.Transparent : Colors.White, 1)
                }
            } : null;
        };
        _return.Tick+=(_,_)=> { _return.Stop(); Topmost=false; Restack(); };
        Closed+=(_,_)=> { _closed=true; _return.Stop(); };
        Refresh();
    }

    internal void FocusSearch()
    {
        if (_closed || !IsVisible) return;
        Win32.SetForegroundWindow(Handle);
        Activate();
        Keyboard.Focus(_search);
    }

    private static Button SmallButton(string text) => new()
    {
        Content=text, FontSize=11, Style=(Style)Application.Current.FindResource("GlassButton"),
        Padding=new Thickness(10,4,10,4), Margin=new Thickness(6,0,0,0), Focusable=false
    };

    private bool IsNew(DesktopItem item) => Layout.Unseen.Contains(item.Path.ToUpperInvariant());
    private IEnumerable<string> Groups() => DesktopClassifier.Order.Concat(_catalog.Items.Select(i=>i.Group))
        .Concat(Layout.Custom).Select(Layout.Resolve).Distinct();

    public void Refresh()
    {
        if (_closed) return;
        double y=_scroll.VerticalOffset;
        _cells.Clear();
        var stack=new StackPanel { Margin=new Thickness(1,0,3,0) };
        var query=_search.Text.Trim();
        var items=_catalog.Items.Where(i=>i.Name.Contains(query,StringComparison.OrdinalIgnoreCase) || i.Group.Contains(query,StringComparison.OrdinalIgnoreCase)).ToList();
        _recent.Content=Layout.Unseen.Count==0 ? "最近添加" : $"最近添加  ·  {Layout.Unseen.Count}";
        _recent.ToolTip=$"共 {items.Count} 项，右键图标可调整分组";
        foreach (var group in Groups())
        {
            var list=items.Where(i=>i.Group==group).ToList();
            if (list.Count==0) continue;
            int count=list.Count(IsNew);
            var heading = new Grid
            {
                Margin = new Thickness(5, 11, 7, 6), Cursor = Cursors.Hand,
                ToolTip = "点击展开或收起，右键管理分组", Background = Brushes.Transparent
            };
            heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            heading.ColumnDefinitions.Add(new ColumnDefinition());
            var label = new TextBlock
            {
                Text = ((_folded.Contains(group) && query.Length==0) ? "▸  " : "▾  ")+group, FontSize = 12, FontWeight = FontWeights.SemiBold,
                Foreground = Ink, MaxWidth = Math.Max(80, Width - 155),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            label.Inlines.Add(new System.Windows.Documents.Run($"   {list.Count}") { Foreground = Muted, FontSize = 10.5 });
            if (count > 0) label.Inlines.Add(new System.Windows.Documents.Run($"    ● {count} 新增") { Foreground = Brushes.LightSkyBlue, FontSize = 10.5 });
            heading.Children.Add(label);
            var line = new Border { Height = 1, Margin = new Thickness(10, 0, 0, 0), Background = new SolidColorBrush(Color.FromArgb(42, 255, 255, 255)) };
            Grid.SetColumn(line, 1);
            heading.Children.Add(line);
            heading.MouseLeftButtonUp += (_,e) => { e.Handled=true; if(query.Length!=0)return;
                if(!_folded.Add(group)) _folded.Remove(group); Refresh(); };
            heading.MouseRightButtonUp += (_,e) => { e.Handled = true; GroupMenu(heading, group); };
            stack.Children.Add(heading);
            if(query.Length==0 && _folded.Contains(group)) continue;
            var grid=new UniformGrid { Columns=Math.Clamp((int)((Width - 39) / 71), 2, 6) };
            foreach(var item in list)
            {
                var cell=BuildItem(item);
                _cells[item.Path]=cell;
                grid.Children.Add(cell);
            }
            stack.Children.Add(grid);
        }
        if(items.Count==0 && query.Length!=0) stack.Children.Add(new TextBlock { Text="没有匹配的快捷方式",Foreground=Muted,Margin=new Thickness(12) });
        _scroll.Content=stack;
        _scroll.ScrollToVerticalOffset(y);
    }

    private static MenuItem Option(ItemsControl menu,string title,Action? run=null)
    {
        var entry=new MenuItem { Header=new TextBlock { Text=title,TextTrimming=TextTrimming.CharacterEllipsis,MaxWidth=350 } };
        if(run!=null) entry.Click+=(_,e)=> { e.Handled=true; run(); };
        menu.Items.Add(entry);
        return entry;
    }

    private static ContextMenu PopupAt(FrameworkElement owner) => new() { PlacementTarget=owner,Placement=PlacementMode.Bottom,MaxHeight=480 };
    private void RecentMenu()
    {
        var menu=PopupAt(_recent);
        var byPath=_catalog.Items.ToDictionary(i=>i.Path,StringComparer.OrdinalIgnoreCase);
        foreach(string path in Layout.Recent)
            if(byPath.TryGetValue(path,out var item))
                Option(menu,(IsNew(item)?"●   ":"")+item.Name+"    ·    "+item.Group,()=>Locate?.Invoke(item)).ToolTip=item.Path;
        if(menu.Items.Count==0) Option(menu,"暂无新增图标").IsEnabled=false;
        else if(Layout.Unseen.Count>0) Option(menu,"全部标为已读",()=> { Layout.Unseen.Clear(); _catalog.Publish(); });
        menu.IsOpen=true;
    }

    private void GroupsMenu(FrameworkElement owner)
    {
        var menu=PopupAt(owner);
        Option(menu,"新建分组…",()=>AskName(null,null));
        foreach(string group in Groups())
            AddManagement(Option(menu,group),group);
        if(Layout.Redirect.Count>0)
        {
            var undo=Option(menu,"恢复原分类");
            foreach(string key in Layout.Redirect.Keys.ToArray())
                Option(undo,key,()=> { Layout.Redirect.Remove(key); _catalog.Publish(); });
        }
        Option(menu,"重新扫描桌面",_catalog.Refresh);
        menu.IsOpen=true;
    }

    private void GroupMenu(FrameworkElement owner,string group)
    {
        var menu=PopupAt(owner);
        AddManagement(menu,group);
        menu.IsOpen=true;
    }

    private void AddManagement(ItemsControl parent,string group)
    {
        Option(parent,"重命名…",()=>AskName(null,group));
        var merge=Option(parent,"合并到");
        foreach(string other in Groups().Where(n=>n!=group))
            Option(merge,other,()=> { Layout.Merge(group,other); _catalog.Publish(); });
    }

    public void ChangeGroup(DesktopItem item)
    {
        var menu=PopupAt(_cells.TryGetValue(item.Path,out var cell) && cell.IsVisible ? cell : _recent);
        menu.Placement=PlacementMode.MousePoint;
        Option(menu,"恢复自动分类",()=>Assign(item,null));
        Option(menu,"新建分组并移入…",()=>AskName(item,null));
        foreach(var group in Groups())
            Option(menu,group,()=>Assign(item,group)).IsChecked=group==item.Group;
        menu.IsOpen=true;
    }

    private void Assign(DesktopItem item,string? name)
    {
        Layout.SetGroup(item.Path,name);
        _catalog.Publish();
        Locate?.Invoke(item);
    }

    private void AskName(DesktopItem? item,string? old)
    {
        var dialog=new Window { Title=old==null ? "澄 · 新建分组" : "澄 · 重命名分组",
            Width=328, SizeToContent=SizeToContent.Height, WindowStartupLocation=WindowStartupLocation.CenterScreen,
            ResizeMode=ResizeMode.NoResize, ShowInTaskbar=false, Topmost=true,Background=new SolidColorBrush(Color.FromRgb(29,44,61)) };
        var box=new StackPanel { Margin=new Thickness(20) };
        var entry=new TextBox { Text=old??"",MaxLength=20,Padding=new Thickness(8),FontSize=14 };
        var tip=new TextBlock { Text="分组名称，最多 20 个字",Foreground=Brushes.LightBlue, Margin=new Thickness(0,0,0,10) };
        var actions=new StackPanel { Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,14,0,0) };
        var ok=new Button { Content="确定",IsDefault=true,MinWidth=70,Padding=new Thickness(5) };
        ok.Click+=(_,_)=>{
            string n=entry.Text.Trim();
            if(n.Length==0 || Groups().Concat(Layout.Redirect.Keys).Contains(n,StringComparer.OrdinalIgnoreCase))
            { tip.Text="请换一个未使用的名称"; return; }
            Layout.Custom.Add(n);
            if(old!=null) Layout.Merge(old,n);
            dialog.DialogResult=true;
        };
        actions.Children.Add(new Button { Content="取消",IsCancel=true,MinWidth=70,Margin=new Thickness(0,0,8,0) });
        actions.Children.Add(ok);
        box.Children.Add(tip); box.Children.Add(entry); box.Children.Add(actions);
        dialog.Content=box;
        dialog.Loaded+=(_,_)=> { entry.Focus(); entry.SelectAll(); };
        if(dialog.ShowDialog()==true)
        {
            if(item!=null) Assign(item,entry.Text.Trim()); else _catalog.Publish();
        }
    }

    public void Reveal(DesktopItem item)
    {
        if (_closed) return;
        _search.Clear();
        if (_folded.Remove(item.Group)) Refresh();
        if (!_cells.ContainsKey(item.Path)) return;
        if(Layout.Unseen.Remove(item.Path.ToUpperInvariant())) _catalog.Publish();
        Topmost=true;
        _return.Stop(); _return.Start();
        Dispatcher.InvokeAsync(()=>
        {
            if(_closed || !_cells.TryGetValue(item.Path,out var tile)) return;
            _scroll.UpdateLayout();
            var content=(FrameworkElement)_scroll.Content;
            double position=tile.TranslatePoint(new Point(0,0),content).Y;
            double offset=Math.Max(0,position-(_scroll.ViewportHeight-tile.ActualHeight)/2);
            _scroll.ScrollToVerticalOffset(offset);
            _scroll.UpdateLayout();
            var glow=new SolidColorBrush(Colors.Transparent);
            tile.BorderBrush=glow;
            glow.BeginAnimation(SolidColorBrush.ColorProperty,new ColorAnimation(Colors.Transparent,Colors.LightSkyBlue,TimeSpan.FromMilliseconds(500))
            { AutoReverse=true,RepeatBehavior=new RepeatBehavior(3),FillBehavior=FillBehavior.Stop });
        },DispatcherPriority.Loaded);
    }

    private Border BuildItem(DesktopItem item)
    {
        var stack = new StackPanel();
        RenderOptions.SetBitmapScalingMode(stack, BitmapScalingMode.HighQuality);

        if (item.Icon is not null)
        {
            stack.Children.Add(new Image
            {
                Source = item.Icon,
                Width = 38,
                Height = 38,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 3, 0, 4),
            });
        }
        else
        {
            // No icon could be read: a flat tile in a colour derived from the name keeps the grid even.
            stack.Children.Add(new Border
            {
                Width = 38,
                Height = 38,
                CornerRadius = new CornerRadius(10),
                Margin = new Thickness(0, 3, 0, 4),
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = new SolidColorBrush(TileColor(item.Name)),
                Child = new TextBlock
                {
                    Text = string.IsNullOrEmpty(item.Name) ? "?" : StringInfo.GetNextTextElement(item.Name),
                    Foreground = Brushes.White, FontSize = 18, FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                },
            });
        }

        // The name is cut to what two lines hold before it is laid out. Letting the text block do it
        // does not work: handed a name that needs a third line, it falls back to a single line with a
        // tail of dots, which is what the old one-line version showed.
        stack.Children.Add(new TextBlock
        {
            Text = Fit(item.Name),
            FontFamily = LabelFont,
            FontSize = LabelSize,
            Foreground = Ink,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = LabelWidth,
            MaxHeight = LabelLines * _labelLine + 1,
            HorizontalAlignment = HorizontalAlignment.Center,
        });

        var cell = new Border
        {
            Child = stack, BorderThickness=new Thickness(1),
            Height = 3 + 38 + 4 + LabelLines * _labelLine + 7,
            CornerRadius = new CornerRadius(11),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = item.Name,
        };
        if(IsNew(item))
        {
            var layer=new Grid();
            cell.Child=null;
            layer.Children.Add(stack);
            layer.Children.Add(new Border { Width=8,Height=8,CornerRadius=new CornerRadius(4),Background=Brushes.LightSkyBlue,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,3,5,0) });
            cell.Child=layer;
        }
        cell.MouseRightButtonUp+=(_,e)=> { e.Handled=true; ChangeGroup(item); };
        cell.MouseEnter += (_, _) => cell.Background = Hover;
        cell.MouseLeave += (_, _) => cell.Background = Brushes.Transparent;
        cell.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Shell.Launch(item.Path);
            string key=item.Path.ToUpperInvariant();
            Layout.Unseen.Remove(key);
            Layout.Opens[key]=Layout.Opens.GetValueOrDefault(key)+1;
            _catalog.Publish();
        };
        return cell;
    }

    private static void PrepareLabel()
    {
        _labelDip = Win32.GetDpiForSystem() / 96.0;
        _labelFace = new Typeface(LabelFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        try
        {
            // One line of mixed text, so the height covers both the Latin and the Chinese glyphs. The
            // width has to be a real number: an endless one is refused by the text formatter.
            double measured = Measure("国Ag", 10000);
            _labelLine = measured is > 4 and < 40 ? measured : 13;
        }
        catch (Exception ex)
        {
            App.Log(ex);
            _labelLine = 13;
        }
    }

    private static double Measure(string text, double width)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            _labelFace!, LabelSize, Brushes.White, _labelDip)
        {
            MaxTextWidth = width,
            MaxTextHeight = 10000,
        };
        return formatted.Height;
    }

    /// <summary>
    /// The name as it fits two lines, with a tail of dots when it does not fit at all. The whole name
    /// stays in the hover tip. Measuring happens two pixels narrower than the real box, so a rounding
    /// difference cannot push the last word onto a third line.
    /// </summary>
    private static string Fit(string name)
    {
        double room = LabelLines * _labelLine + 0.5;
        try
        {
            if (Measure(name, LabelWidth - 2) <= room) return name;

            for (int length = name.Length - 1; length > 0; length--)
            {
                string candidate = name[..length].TrimEnd() + "…";
                if (Measure(candidate, LabelWidth - 2) <= room) return candidate;
            }
            return "…";
        }
        catch (Exception ex)
        {
            // A name that cannot be measured is still worth showing; the block below keeps it to the
            // two lines it has room for.
            App.Log(ex);
            return name;
        }
    }

    private static Color TileColor(string name)
    {
        int hash = name.Aggregate(17, (acc, ch) => acc * 31 + ch);
        double hue = Math.Abs(hash) % 360;
        return HsvToColor(hue, 0.55, 0.78);
    }

    private static Color HsvToColor(double hue, double sat, double val)
    {
        double c = val * sat;
        double x = c * (1 - Math.Abs((hue / 60.0) % 2 - 1));
        double m = val - c;
        (double r, double g, double b) = hue switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (x, 0.0, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }
}
