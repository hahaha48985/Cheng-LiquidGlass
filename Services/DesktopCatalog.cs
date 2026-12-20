using System.IO;
using System.Windows.Threading;
using TopBar.Interop;

namespace TopBar.Services;

internal sealed class DesktopCatalog : IDisposable
{
    private readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer delay = new() { Interval = TimeSpan.FromMilliseconds(850) };
    private readonly DispatcherTimer reconcile = new() { Interval = TimeSpan.FromMinutes(2) };
    private readonly List<FileSystemWatcher> watchers = [];
    private readonly List<(string Before,string After)> moves = [];
    private readonly string[] folders;
    private readonly string file;
    private bool busy, disposed, pending;
    // Only the single snapshot worker touches this cache. Only frozen icons cross threads.
    private sealed record Entry(long Stamp,DesktopItem Item,string Base,string? Detail);
    private Dictionary<string,Entry> cache=new(StringComparer.Ordinal);
    private List<DesktopItem>? systemItems;
    private List<(DesktopItem Item,string Base,string? Detail)> rows = [];
    public DesktopLayout Layout { get; }
    public List<DesktopItem> Items => rows.Select(x=>x.Item).ToList();
    public event Action<List<DesktopItem>>? Changed;

    public DesktopCatalog(string[]? dirs=null,string? statePath=null)
    {
        folders = dirs ?? new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory) }
            .Where(s=>!string.IsNullOrEmpty(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        file = statePath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"LiquidGlass","desktop-layout.json");
        Layout = DesktopLayout.Load(file);
        delay.Tick += (_,_)=>Refresh();
        reconcile.Tick += (_,_)=>Refresh();
    }

    public void Start()
    {
        foreach (string folder in folders)
        {
            try
            {
                if (!Directory.Exists(folder)) continue;
                var watcher = new FileSystemWatcher(folder)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Attributes
                };
                watcher.Created += Schedule;
                watcher.Deleted += Schedule;
                watcher.Changed += Schedule;
                watcher.Renamed += (s,e)=>Schedule(s,e);
                watcher.Error += (_,_)=>ui.InvokeAsync(Refresh);
                watchers.Add(watcher);
                watcher.EnableRaisingEvents = true;
            }
            catch(Exception e) { App.Log(e); }
        }
        reconcile.Start();
        Refresh();
    }

    private void Schedule(object sender,FileSystemEventArgs e) => ui.InvokeAsync(() =>
    {
        if (disposed) return;
        if (e is RenamedEventArgs r && !Ignore(Path.GetFileName(r.OldFullPath)) && !Ignore(Path.GetFileName(r.FullPath))) moves.Add((r.OldFullPath,r.FullPath));
        delay.Stop();
        delay.Start();
    });

    internal static bool Ignore(string name) =>
        name.Equals("desktop.ini",StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("~$") || name.StartsWith('.') ||
        Path.GetExtension(name).ToLowerInvariant() is ".tmp" or ".part" or ".crdownload" or ".download" or ".partial";

    private List<(DesktopItem Item,string Base,string? Detail)> Snapshot()
    {
        var fresh=new Dictionary<string,Entry>(StringComparer.Ordinal);
        systemItems ??= Shell.SystemItems().ToList();
        var result = systemItems.Select(i=>(Item:i,Base:"工具",Detail:(string?)null)).ToList();
        foreach (string folder in folders)
        {
            if (!Directory.Exists(folder)) continue;
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                if (Ignore(entry.Name) || (entry.Attributes & (FileAttributes.Hidden|FileAttributes.System)) != 0) continue;
                long stamp=entry.LastWriteTimeUtc.Ticks;
                if (cache.TryGetValue(entry.FullName,out var old) && old.Stamp==stamp)
                {
                    fresh[entry.FullName]=old;
                    result.Add((old.Item,old.Base,old.Detail));
                    continue;
                }
                var guess = DesktopClassifier.Read(entry.FullName,entry is DirectoryInfo);
                string name = entry.Extension.ToLowerInvariant() is ".url" or ".lnk" ? Path.GetFileNameWithoutExtension(entry.Name) : entry.Name;
                System.Windows.Media.ImageSource? image = null;
                try { image = Shell.TryGetIcon(entry.FullName); } catch (Exception e) { App.Log(e); }
                var item=new DesktopItem { Name=name, Path=entry.FullName, Icon=image };
                fresh[entry.FullName]=new Entry(stamp,item,guess.Base,guess.Detail);
                result.Add((item,guess.Base,guess.Detail));
            }
        }
        cache=fresh;
        return result;
    }

    public void Refresh()
    {
        delay.Stop();
        if (disposed) return;
        if (busy) { pending=true; return; }
        busy=true;
        var worker = new Thread(() =>
        {
            try
            {
                var next=Snapshot();
                ui.InvokeAsync(() =>
                {
                    if (disposed) return;
                    busy=false;
                    if (pending || delay.IsEnabled) { pending=false; delay.Start(); return; }
                    foreach (var move in moves) Layout.RenamePath(move.Before,move.After);
                    moves.Clear();
                    if (rows.Count==next.Count && rows.Select(r=>r.Item).SequenceEqual(next.Select(r=>r.Item))) return;
                    var added = Layout.Update(next.Select(x=>x.Item.Path));
                    rows=next;
                    Publish(added);
                });
            }
            catch (Exception e)
            {
                App.Log(e);
                ui.InvokeAsync(()=> { busy=false; if (!disposed && pending) { pending=false; delay.Start(); } });
            }
        }) { IsBackground=true };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    public void Publish(List<string>? added=null)
    {
        Layout.Arrange(rows);
        Layout.Save(file);
        Changed?.Invoke(added == null ? [] : Items.Where(i=>added.Contains(i.Path.ToUpperInvariant())).ToList());
    }

    public void Dispose()
    {
        disposed=true;
        delay.Stop();
        reconcile.Stop();
        foreach (var watcher in watchers) watcher.Dispose();
    }
}
