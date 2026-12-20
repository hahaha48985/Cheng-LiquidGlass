using System.IO;
using System.Text.Json;
using TopBar.Interop;

namespace TopBar.Services;

internal sealed class DesktopLayout
{
    public bool Initialized { get; set; }
    public List<string> Known { get; set; } = [];
    public List<string> Recent { get; set; } = [];
    public List<string> Unseen { get; set; } = [];
    public List<string> Custom { get; set; } = [];
    public Dictionary<string,string> Manual { get; set; } = new();
    public Dictionary<string,string> Redirect { get; set; } = new();
    public Dictionary<string,int> Opens { get; set; } = new();
    private static string Id(string path) => path.ToUpperInvariant();

    public string Resolve(string name)
    {
        HashSet<string> seen = new();
        while (seen.Add(name) && Redirect.TryGetValue(name,out var next)) name = next;
        return name;
    }

    public void Merge(string from,string into)
    {
        from = Resolve(from);
        into = Resolve(into);
        if (from == into) return;
        Redirect[from] = into;
        Custom.Remove(from);
        foreach (var key in Manual.Keys.ToArray()) Manual[key] = Resolve(Manual[key]);
    }

    public void SetGroup(string path,string? name)
    {
        if (name == null) Manual.Remove(Id(path));
        else Manual[Id(path)] = Resolve(name);
    }

    public void RenamePath(string before,string after)
    {
        string src = Id(before), dst = Id(after);
        if (src == dst) return;
        foreach (var names in new[] { Known, Recent, Unseen })
        {
            int i = names.IndexOf(src);
            if (i >= 0) names[i] = dst;
        }
        if (Manual.Remove(src,out var manual)) Manual[dst] = manual;
        if (Opens.Remove(src,out var count)) Opens[dst] = count;
    }

    public List<string> Update(IEnumerable<string> paths)
    {
        var current = paths.Select(Id).ToHashSet();
        var added = Initialized ? current.Except(Known).ToList() : new List<string>();
        Initialized = true;
        Known = current.ToList();
        Unseen.RemoveAll(p => !current.Contains(p));
        Recent.RemoveAll(p => !current.Contains(p));
        Unseen.InsertRange(0,added);
        Recent.InsertRange(0,added);
        Recent = Recent.Take(Math.Max(50,Unseen.Count)).Union(Unseen).ToList();
        return added;
    }

    public void Arrange(List<(DesktopItem Item,string Base,string? Detail)> rows)
    {
        var counts = rows.Where(r => r.Detail != null && !Manual.ContainsKey(Id(r.Item.Path)))
            .GroupBy(r=>r.Detail!).ToDictionary(g=>g.Key,g=>g.Count());
        foreach (var row in rows)
        {
            string key = Id(row.Item.Path);
            string group = row.Detail != null && counts.GetValueOrDefault(row.Detail) >= 3 ? row.Detail : row.Base;
            if (Opens.GetValueOrDefault(key) >= 5) group = "常用";
            row.Item.Group = Resolve(Manual.GetValueOrDefault(key,group));
        }
    }

    public static DesktopLayout Load(string file)
    {
        try { if (File.Exists(file)) return JsonSerializer.Deserialize<DesktopLayout>(File.ReadAllText(file)) ?? new(); }
        catch (Exception e) { App.Log(e); }
        return new();
    }

    public void Save(string file)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file+".tmp",JsonSerializer.Serialize(this));
            File.Move(file+".tmp",file,true);
        }
        catch (Exception e) { App.Log(e); }
    }
}
