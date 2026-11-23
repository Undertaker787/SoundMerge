using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using SoundMerge.Audio;

namespace SoundMerge;

/// <summary>Mic/Loop/App = links (Input), Bus = Mitte (Merge), Out/Target = rechts (Output).</summary>
public enum NodeKind { Mic, Loop, App, Bus, Out, Target }

public sealed class Node
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public NodeKind Kind { get; set; }
    /// <summary>Geräte-ID oder Programmdatei (z. B. spotify.exe); bei Bus leer.</summary>
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Eigene Bezeichnung (Mic, Headset, Soundbar …).</summary>
    public string Alias { get; set; } = "";
    public string? Path { get; set; }
    public double GainDb { get; set; }
    public bool Mute { get; set; }
    public bool Hidden { get; set; }
    /// <summary>Bus: Wiedergabe-Seite des virtuellen Kabels, über das er als Mikrofon erscheint.</summary>
    public string? Cable { get; set; }
    /// <summary>Feste Leitungsfarbe einer Quelle (Platz in der Farbpalette), einmal vergeben.</summary>
    public int? Color { get; set; }

    [JsonIgnore] public bool IsInput => Kind is NodeKind.Mic or NodeKind.Loop or NodeKind.App;
    [JsonIgnore] public bool IsOutput => Kind is NodeKind.Out or NodeKind.Target;
    [JsonIgnore] public bool IsDevice => Kind is NodeKind.Mic or NodeKind.Loop or NodeKind.Out;
    [JsonIgnore] public string Label => Alias.Length > 0 ? Alias : Name;
}

public sealed class Edge
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public double GainDb { get; set; }
    public bool Mute { get; set; }
}

public sealed class Graph
{
    public string Name { get; set; } = "Standard";
    public List<Node> Nodes { get; set; } = [];
    public List<Edge> Edges { get; set; } = [];

    public Node? Find(string id) => Nodes.FirstOrDefault(n => n.Id == id);
    public IEnumerable<Edge> Outgoing(string id) => Edges.Where(e => e.From == id);
    public IEnumerable<Edge> Incoming(string id) => Edges.Where(e => e.To == id);

    /// <summary>
    /// App → Gerät: eine Leitung spielt das Programm selbst (ohne Verzögerung), weitere sind Kopien.
    /// Bevorzugt die erste nicht stumme – so hängt nichts an der Reihenfolge, in der Leitungen gezogen wurden.
    /// </summary>
    public Edge? NativeOf(string appId)
    {
        if (Find(appId)?.Kind != NodeKind.App) return null;
        var outs = Edges.Where(x => x.From == appId && Find(x.To)?.Kind == NodeKind.Out).ToList();
        return outs.FirstOrDefault(x => !x.Mute) ?? outs.FirstOrDefault();
    }

    public bool IsNative(Edge e) => Find(e.To)?.Kind == NodeKind.Out && NativeOf(e.From) == e;

    /// <summary>null = erlaubt, sonst Begründung für den Benutzer.</summary>
    public string? Why(Node from, Node to)
    {
        if (from == to || from.IsOutput || to.IsInput) return "Leitungen gehen von links nach rechts.";
        if (from.Kind == NodeKind.Bus && to.Kind == NodeKind.Bus) return "Virtual Inputs lassen sich nicht ineinander stecken.";
        if (Edges.Any(e => e.From == from.Id && e.To == to.Id)) return "Diese Leitung gibt es schon.";
        if (from.IsInput && to.Kind == NodeKind.Target) return $"Zu {to.Label} geht es über ein Virtual Input: Quelle → Virtual Input → {to.Label}.";
        if (to.Kind == NodeKind.Out && Nodes.Any(n => n.Kind == NodeKind.Bus && n.Cable != null && SameCable(n.Cable, to)))
            return $"{to.Label} ist das Kabel hinter einem Virtual Input.";
        if (to.Kind == NodeKind.Target && from.Cable == null) return "Dieses Virtual Input hat kein virtuelles Kabel – ohne Kabel sieht kein Programm es als Mikrofon.";
        if (to.Kind == NodeKind.Target && Edges.Any(e => e.To == to.Id)) return $"{to.Label} kann nur ein Mikrofon gleichzeitig haben.";

        // Rückkopplung / Echo über alle entstehenden Wege prüfen
        var ins = from.IsInput ? [from] : Incoming(from.Id).Select(e => Find(e.From)!).ToList();
        var outs = to.IsOutput ? [to] : Outgoing(to.Id).Select(e => Find(e.To)!).ToList();
        foreach (var i in ins)
            foreach (var o in outs)
            {
                if (i.Kind == NodeKind.Loop && o.Kind == NodeKind.Out && i.Key == o.Key) return $"Rückkopplung: {i.Label} würde sich selbst aufnehmen.";
                if (i.Kind == NodeKind.App && o.Kind == NodeKind.Target && i.Key == o.Key && i.Key.Length > 0) return $"Echo: In {o.Label} würden sich die anderen selbst hören.";
            }
        return null;
    }

    public bool SameCable(string cableId, Node outNode) => outNode.Key == cableId || (Nodes.FirstOrDefault(n => n.Kind == NodeKind.Out && n.Key == cableId) is { } c && Adapter(c.Name) is { Length: > 0 } a && a == Adapter(outNode.Name) && a.Contains("VB-Audio"));
    static string Adapter(string name) { int i = name.IndexOf('('); return i >= 0 ? name[i..] : ""; }

    /// <summary>Angeschlossene Geräte übernehmen; bekannte behalten Name/Leitungen, neue kommen dazu.</summary>
    public bool SyncDevices(IReadOnlyList<DeviceInfo> devs)
    {
        bool changed = false;
        foreach (var d in devs)
        {
            if (d.Flow == EDataFlow.Capture) changed |= Ensure(NodeKind.Mic, d, hidden: Devices.IsVirtual(d) && !d.Name.Contains("Voicemod", StringComparison.OrdinalIgnoreCase));
            else
            {
                changed |= Ensure(NodeKind.Loop, d, hidden: Devices.IsVirtual(d));
                changed |= Ensure(NodeKind.Out, d, hidden: false);
            }
        }
        // virtuelle Kabel vergeben
        foreach (var b in Nodes.Where(n => n.Kind == NodeKind.Bus && n.Cable == null))
            if (FreeCable(devs) is { } c) { b.Cable = c.Id; changed = true; }
        return changed;
    }

    public DeviceInfo? FreeCable(IReadOnlyList<DeviceInfo> devs)
        => devs.FirstOrDefault(d => Devices.CablePartner(d, devs) != null && Nodes.All(n => n.Cable != d.Id)
                                    && !Edges.Any(e => Find(e.To) is { Kind: NodeKind.Out } o && o.Key == d.Id));

    bool Ensure(NodeKind k, DeviceInfo d, bool hidden)
    {
        var n = Nodes.FirstOrDefault(x => x.Kind == k && x.Key == d.Id);
        if (n != null) { if (n.Name == d.Name) return false; n.Name = d.Name; return true; }
        // gleiches Gerät an anderem Anschluss bekommt eine neue ID
        n = Nodes.FirstOrDefault(x => x.Kind == k && x.Name == d.Name);
        if (n != null) { n.Key = d.Id; return true; }
        Nodes.Add(new Node { Kind = k, Key = d.Id, Name = d.Name, Alias = DefaultAlias(d.Name), Hidden = hidden });
        return true;
    }

    /// <summary>Bezeichnungen aus Undertakers Skizze.</summary>
    static string DefaultAlias(string name) =>
        name.StartsWith("Mikrofon (USB PnP") ? "Mic" :
        name.StartsWith("SMB2430L") ? "Soundbar" :
        name.StartsWith("Lautsprecher (High Definition") ? "Headset" :
        name.StartsWith("Virtual Speakers") ? "AR" :
        name.StartsWith("CABLE In") ? "VM" : "";

    /// <summary>Erster Start: Aufbau wie auf der Skizze.</summary>
    public static Graph FromSketch(IReadOnlyList<DeviceInfo> devs)
    {
        var g = new Graph { Name = "Skizze" };
        g.SyncDevices(devs);
        var bus = new Node { Kind = NodeKind.Bus, Name = "Virtual Input" };
        var spotify = new Node { Kind = NodeKind.App, Key = "spotify.exe", Name = "Spotify" };
        var discord = new Node { Kind = NodeKind.Target, Key = "discord.exe", Name = "Discord" };
        var dj = new Node { Kind = NodeKind.App, Key = "djayapp.exe", Name = "djay Pro", Alias = "DJ Pro" };
        var opera = new Node { Kind = NodeKind.App, Key = "opera.exe", Name = "Opera GX", Alias = "Opera" };
        var fortnite = new Node { Kind = NodeKind.Target, Key = "fortniteclient-win64-shipping.exe", Name = "Fortnite" };
        g.Nodes.AddRange([spotify, dj, opera, bus, discord, fortnite]);
        g.SyncDevices(devs);
        void Wire(Node? a, Node? b) { if (a != null && b != null) g.Edges.Add(new Edge { From = a.Id, To = b.Id }); }
        Node? By(NodeKind k, string alias) => g.Nodes.FirstOrDefault(n => n.Kind == k && n.Alias == alias);
        Wire(By(NodeKind.Mic, "Mic"), bus);
        Wire(spotify, bus);
        Wire(spotify, By(NodeKind.Out, "Headset"));
        Wire(spotify, By(NodeKind.Out, "Soundbar"));
        Wire(dj, By(NodeKind.Out, "Headset"));
        // Browser vorbereitet, aber stumm: sonst hören alle jeden Tab und jede Benachrichtigung mit
        Wire(opera, bus); g.Edges[^1].Mute = true;
        if (bus.Cable != null) { Wire(bus, discord); Wire(bus, fortnite); }
        return g;
    }
}

public sealed class Settings
{
    public string Profile { get; set; } = "Skizze";
    public double[]? Window { get; set; }
    public bool Maximized { get; set; }
    /// <summary>War beim letzten Mal an → beim Start wieder einschalten.</summary>
    public bool On { get; set; }
    /// <summary>"board" oder "table".</summary>
    public string View { get; set; } = "board";
    /// <summary>Stil: "standard", "neon-rot", "neon-gelb".</summary>
    public string Theme { get; set; } = "standard";
}

public static class Store
{
    static readonly JsonSerializerOptions Opt = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    static string Dir => Directory.CreateDirectory(Path.Combine(Paths.Data, "profiles")).FullName;
    static string FileOf(string name) => Path.Combine(Dir, string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)) + ".json");

    public static List<string> Profiles() => Directory.GetFiles(Dir, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)!).OrderBy(x => x).ToList();

    public static Graph? Load(string name) => Read<Graph>(FileOf(name));
    public static void Save(Graph g) => Save(FileOf(g.Name), g);
    public static void Delete(string name) { try { File.Delete(FileOf(name)); } catch { } }
    public static Settings LoadSettings() => Read<Settings>(Path.Combine(Paths.Data, "settings.json")) ?? new();
    public static void Save(Settings s) => Save(Path.Combine(Paths.Data, "settings.json"), s);

    public static T? Read<T>(string f) where T : class
    {
        foreach (var p in new[] { f, f + ".bak" })
            try { if (File.Exists(p)) return JsonSerializer.Deserialize<T>(File.ReadAllText(p), Opt); }
            catch (Exception ex) { Log.Write("Lesen " + p, ex); }
        return null;
    }

    public static void Save<T>(string f, T o)
    {
        try
        {
            var tmp = f + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(o, Opt));
            if (File.Exists(f)) File.Replace(tmp, f, f + ".bak"); else File.Move(tmp, f);
        }
        catch (Exception ex) { Log.Write("Speichern " + f, ex); }
    }

    public static Graph Clone(Graph g) => JsonSerializer.Deserialize<Graph>(JsonSerializer.Serialize(g, Opt), Opt)!;
}
