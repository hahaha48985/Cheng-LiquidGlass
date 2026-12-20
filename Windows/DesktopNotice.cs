using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TopBar.Interop;

namespace TopBar.Windows;

// Small non-activating notification. Wire Locate to the app's expand + scroll callback.
// For a batch, show every name and destination in a scrollable list.
internal sealed class DesktopNotice : Window
{
    private readonly DispatcherTimer timeout = new() { Interval=TimeSpan.FromSeconds(8) };
    public DesktopNotice(List<DesktopItem> items,Action<DesktopItem> locate,Action<DesktopItem> edit)
    {
        WindowStyle=WindowStyle.None;
        AllowsTransparency=true;
        Background=Brushes.Transparent;
        ShowInTaskbar=false;
        Topmost=true;
        ShowActivated=false;
        ResizeMode=ResizeMode.NoResize;
        SizeToContent=SizeToContent.Height;
        Width=Math.Min(360,SystemParameters.WorkArea.Width-24);
        WindowStartupLocation=WindowStartupLocation.Manual;
        Left=SystemParameters.WorkArea.Right-Width-14;
        Top=SystemParameters.WorkArea.Top+54;
        FontFamily=new FontFamily("Microsoft YaHei UI");
        var stack=new StackPanel();
        var header=new DockPanel { Margin=new Thickness(0,0,0,10) };
        var close=ActionButton("关闭",Close);
        DockPanel.SetDock(close,Dock.Right);
        header.Children.Add(close);
        header.Children.Add(new TextBlock { Text=$"澄    ·    新增 {items.Count} 项",Foreground=Brushes.White,FontSize=14,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center });
        stack.Children.Add(header);
        var list=new StackPanel();
        foreach (var item in items)
        {
            var row=new DockPanel { Margin=new Thickness(0,4,0,5) };
            if(item.Icon!=null)
            {
                var image=new Image { Width=32,Height=32,Source=item.Icon,Margin=new Thickness(0,0,10,0) };
                DockPanel.SetDock(image,Dock.Left);
                row.Children.Add(image);
            }
            var buttons=new StackPanel { Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center };
            buttons.Children.Add(ActionButton("定位",()=> { Close(); locate(item); }));
            buttons.Children.Add(ActionButton("改分类",()=> { Close(); edit(item); }));
            DockPanel.SetDock(buttons,Dock.Right);
            row.Children.Add(buttons);
            var label=new StackPanel { VerticalAlignment=VerticalAlignment.Center };
            label.Children.Add(new TextBlock { Text=item.Name,ToolTip=item.Name,TextTrimming=TextTrimming.CharacterEllipsis,Foreground=Brushes.White,FontSize=13 });
            label.Children.Add(new TextBlock { Text="已归入「"+item.Group+"」",Foreground=Brushes.LightBlue,TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=item.Group,FontSize=11 });
            row.Children.Add(label);
            list.Children.Add(row);
        }
        stack.Children.Add(new ScrollViewer { MaxHeight=Math.Min(270,SystemParameters.WorkArea.Height*0.5),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=list });
        Content=new Border
        {
            Padding=new Thickness(16,12,14,12), CornerRadius=new CornerRadius(18),
            Background=new LinearGradientBrush(Color.FromArgb(237,37,61,88),Color.FromArgb(241,18,29,49),70),
            BorderThickness=new Thickness(1),BorderBrush=new SolidColorBrush(Color.FromArgb(90,210,242,255)),Child=stack
        };
        MouseEnter+=(_,_)=>timeout.Stop();
        MouseLeave+=(_,_)=>timeout.Start();
        Loaded+=(_,_)=> { BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(180))); timeout.Start(); };
        timeout.Tick+=(_,_)=> { timeout.Stop(); var fade=new DoubleAnimation(1,0,TimeSpan.FromMilliseconds(240)); fade.Completed+=(_,_)=> { if(IsVisible) Close(); }; BeginAnimation(OpacityProperty,fade); };
        Closed+=(_,_)=>timeout.Stop();
    }
    private static Button ActionButton(string caption,Action action)
    {
        var b=new Button { Content=caption,Foreground=Brushes.White,Background=new SolidColorBrush(Color.FromArgb(36,181,222,255)),BorderThickness=new Thickness(0),Margin=new Thickness(4,0,0,0),Padding=new Thickness(7,5,7,5),Cursor=System.Windows.Input.Cursors.Hand };
        b.Click+=(_,_)=>action();
        return b;
    }
}
