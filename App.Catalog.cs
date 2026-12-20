using TopBar.Interop;
using TopBar.Services;
using TopBar.Windows;

namespace TopBar;

public partial class App
{
    private readonly DesktopCatalog _catalog = new();
    private DesktopNotice? _notice;
    private readonly HashSet<string> _pendingIcons = new(StringComparer.OrdinalIgnoreCase);
    private void CatalogChanged(List<DesktopItem> added)
    {
        _panel?.Refresh();
        foreach(var item in added) _pendingIcons.Add(item.Path);
        if(added.Count>0) ShowNewItems();
    }

    private void ShowNewItems()
    {
        if(_fullScreenHidden || _userHidden || !_settings.ShowPanel || _panel==null || _pendingIcons.Count==0) return;
        var batch=_catalog.Items.Where(i=>_pendingIcons.Contains(i.Path)).ToList();
        _pendingIcons.Clear();
        if(batch.Count==0) return;
        _notice?.Close();
        var notice=new DesktopNotice(batch,LocateIcon,item=> { LocateIcon(item); _panel?.ChangeGroup(item); });
        _notice=notice;
        notice.Closed+=(_,_)=> { if(ReferenceEquals(_notice,notice)) _notice=null; };
        notice.Show();
    }

    private void LocateIcon(DesktopItem item)
    {
        if(_panel==null || _fullScreenHidden || !_settings.ShowPanel || _userHidden) return;
        if(_leftCollapsed) ToggleLeft();
        _panel.Reveal(item);
    }
}
