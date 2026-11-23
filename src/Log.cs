using System.IO;

namespace SoundMerge;

/// <summary>Alles liegt portabel neben dem Projekt in data\ (nicht in AppData).</summary>
public static class Paths
{
    public static readonly string Root = FindRoot();
    /// <summary>Im Selbsttest eigener Ordner, damit Undertakers Profile unberührt bleiben.</summary>
    public static string Sub = "data";
    public static string Data => Directory.CreateDirectory(Path.Combine(Root, Sub)).FullName;

    static string FindRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "SoundMerge.csproj"))) return d.FullName;
        return AppContext.BaseDirectory;
    }
}

public static class Log
{
    static readonly object Gate = new();
    public static void Write(string what, Exception? ex = null)
    {
        try { lock (Gate) File.AppendAllText(Path.Combine(Paths.Data, "log.txt"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {what}{(ex == null ? "" : ": " + ex)}\r\n"); }
        catch { }
    }
}
