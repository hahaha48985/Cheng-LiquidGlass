using System.IO;
using System.Text.Json;

namespace TopBar.Services;

/// <summary>Look and visibility of every glass element. Saved as JSON under %AppData%\LiquidGlass.</summary>
internal sealed class GlassSettings
{
    public string Theme { get; set; } = "crystal";
    public sealed record Appearance(string Preset,double Alpha,double Blur,double Refraction,double Motion);
    public Dictionary<string,Appearance> Looks { get; set; } = new();
    public void ApplyTheme(string theme)
    {
        if (theme == Theme) return;
        Looks[Theme] = new(Preset,Alpha,Blur,Refraction,Motion);
        if (Looks.TryGetValue(theme,out var saved) && saved is not null)
        {
            Theme = theme;
            (Preset,Alpha,Blur,Refraction,Motion) = saved;
            Normalized();
            return;
        }
        Defaults(theme);
    }

    public void ResetAppearance()
    {
        Looks.Remove(Theme);
        Defaults(Theme);
        Motion=1;
    }

    private void Defaults(string theme)
    {
        Theme = theme;
        (Preset, Alpha, Blur, Refraction) = theme switch
        {
            "frost" => ("frosted", .35, 26d, .36),
            "night" => ("textured", .25, 20d, .42),
            "aurora" => ("textured", .70, 14d, .88),
            _ => ("natural", 1d, 0d, 1d)
        };
    }

    public string Preset { get; set; } = "natural";

    /// <summary>透明度：1 完全通透，0.1 最不透明。</summary>
    public double Alpha { get; set; } = 1.0;

    /// <summary>磨砂：0 到 60。系统的亚克力模糊半径不可调，这个值控制雾面覆盖层的浓度。</summary>
    public double Blur { get; set; } = 0;

    /// <summary>The city the weather is shown for; empty means wherever this machine is.</summary>
    public string City { get; set; } = string.Empty;

    /// <summary>Strength of pointer refraction, light and elastic response.</summary>
    public double Motion { get; set; } = 1;

    public static readonly string[] WidgetKinds = ["clock", "weather", "monitor", "todo"];
    public string[] WidgetOrder { get; set; } = [.. WidgetKinds];
    public string[] HiddenWidgets { get; set; } = [];
    public int WidgetWidth { get; set; } = 240;
    public bool ShowSeconds { get; set; }
    public string WidgetInk { get; set; } = "auto";
    public double Refraction { get; set; } = 1;

    public bool ShowBar { get; set; } = true;
    public bool ShowPanel { get; set; } = true;
    public bool ShowWidgets { get; set; } = true;

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LiquidGlass", "settings.json");

    public static GlassSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var loaded = JsonSerializer.Deserialize<GlassSettings>(File.ReadAllText(FilePath));
                if (loaded is not null) return loaded.Normalized();
            }
        }
        catch
        {
            // 读不到就用默认值。
        }
        return new GlassSettings();
    }

    public bool Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, FilePath, overwrite:true);
            return true;
        }
        catch (Exception ex)
        {
            App.Log(ex);
            return false;
        }
    }

    public GlassSettings Normalized()
    {
        Looks ??= new();
        if (Theme is not ("crystal" or "frost" or "night" or "aurora")) Theme = "crystal";
        Alpha = Math.Clamp(Alpha, 0.1, 1.0);
        Blur = Math.Clamp(Blur, 0, 60);
        Motion = Math.Clamp(Motion, 0, 1.5);
        WidgetWidth = Math.Clamp(WidgetWidth, 210, 300);
        Refraction = Math.Clamp(Refraction, 0, 1.5);
        if (WidgetInk is not ("white" or "dark" or "auto")) WidgetInk = "auto";
        WidgetOrder = (WidgetOrder ?? []).Concat(WidgetKinds).Where(k => WidgetKinds.Contains(k)).Distinct().ToArray();
        HiddenWidgets = (HiddenWidgets ?? []).Where(k => WidgetKinds.Contains(k)).Distinct().ToArray();
        if (Preset is not ("natural" or "textured" or "frosted" or "custom")) Preset = "natural";
        return this;
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsClear => Alpha >= 0.95 && Blur <= 1.2;

    public void ApplyPreset(string name)
    {
        Preset = name;
        switch (name)
        {
            case "natural": Alpha = 1.0; Blur = 0; break;
            case "textured": Alpha = 0.58; Blur = 20; break;
            case "frosted": Alpha = 0.34; Blur = 52; break;
        }
    }
}
