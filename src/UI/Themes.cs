using System.Windows;
using System.Windows.Media;

namespace SoundMerge.UI;

/// <summary>
/// Farbsets und Formen. „standard“ = Theme.xaml wie sie ist (rund, Koralle). Die Neon-Stile sind eckig wie Leiterbahnen
/// (45°-Leitungen, Platinen-Raster, abgeschnittene Ecken) – Undertakers Cyberpunk-Wunsch, eigene Farben, kein Spiel nachgebaut.
/// Theme.xaml greift auf Farben/Ecken per DynamicResource zu; hier wird ein Wörterbuch dahinter gelegt, das sie überschreibt.
/// </summary>
public static class Themes
{
    public sealed record Info(string Id, string Name, bool Angular, string? Font, Dictionary<string, string> Colors);

    static readonly string[] Roles = ["Bg", "Bar", "Surface", "Surface2", "Line", "LineStrong", "Text", "Muted", "Accent", "AccentText", "Select", "Warn", "Danger", "Hover",
                                      "Src0", "Src1", "Src2", "Src3", "Src4", "Src5", "Src6", "Src7"];

    static Dictionary<string, string> Map(params string[] hex) => Roles.Zip(hex).ToDictionary(x => x.First, x => x.Second);

    public static readonly Info[] All =
    [
        new("standard", "Standard", false, null, []),
        // Rot auf Rot: helles Rot auf dunklem Rot, Auswahl in Cyan als Gegenfarbe
        new("neon-rot", "Neon Rot", true, "Bahnschrift", Map(
            "#140608", "#1C080C", "#260B11", "#35101A", "#4D1824", "#7D2635", "#FF8C8C", "#C8646C", "#FF2A44", "#140608", "#3DF5FF", "#FFB800", "#FF4D4D", "#1AFF5A6A",
            "#3DF5FF", "#FFB800", "#FF5AD8", "#9DFF3D", "#B88CFF", "#FF8A3D", "#3DFFB4", "#FFE0E0")),
        // Gelb mit Blau: Neon-Gelb als Akzent auf tiefem Blau, Cyan für Auswahl
        new("neon-gelb", "Neon Gelb/Blau", true, "Bahnschrift", Map(
            "#070B12", "#0A1019", "#0E1724", "#142135", "#1B3550", "#2A5378", "#E6F3FF", "#86AACA", "#FCEE0A", "#070B12", "#00E1FF", "#FF9E1B", "#FF3D6E", "#1A00E1FF",
            "#00E1FF", "#FF3DA8", "#7CFF3D", "#9D7CFF", "#FF9E1B", "#3DFFB4", "#4D8DFF", "#FFFFFF")),
    ];

    public static Info Current { get; private set; } = All[0];

    public static Info Find(string? id) => All.FirstOrDefault(t => t.Id == id) ?? All[0];

    /// <summary>Farbset setzen; ändert Stile sofort, im Code gebaute Teile erst mit einem neuen Fenster.</summary>
    public static void Apply(Application app, string? id)
    {
        var t = Find(id);
        Current = t;
        R.Angular = t.Angular;
        var md = app.Resources.MergedDictionaries;
        foreach (var old in md.Where(d => d.Contains("ThemeId")).ToList()) md.Remove(old);
        if (t.Id == "standard") return;
        var d = new ResourceDictionary { ["ThemeId"] = t.Id };
        foreach (var (k, hex) in t.Colors) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); d[k] = b; }
        if (t.Font != null) d["Font"] = new FontFamily(t.Font + ", Segoe UI");
        if (t.Angular)
            foreach (var k in new[] { "Radius", "RadiusS", "RadiusL", "RadiusXS", "RadiusThumb" }) d[k] = new CornerRadius(k == "RadiusThumb" ? 1 : 0);
        md.Add(d);
    }
}
