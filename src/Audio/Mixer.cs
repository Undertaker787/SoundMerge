using System.Collections.Concurrent;
using System.IO;

namespace SoundMerge.Audio;

public enum NodeState { Off, Ok, Waiting, Warn, Error }
public sealed record NodeStatus(NodeState State, string Text);

/// <summary>
/// Setzt den Graphen in laufende Ströme um. Alles Steuern passiert auf einem eigenen Thread (MTA);
/// die Oberfläche liest nur Schnappschüsse (Status, Pegel).
/// </summary>
public sealed class Mixer : IDisposable
{
    readonly BlockingCollection<Action> _q = new();
    readonly Thread _thread;
    readonly ConcurrentDictionary<string, Source> _sources = new();   // Knoten-ID
    readonly ConcurrentDictionary<string, Sink> _sinks = new();       // Geräte-ID
    readonly Dictionary<(string Src, string Dev), Link> _links = new();
    readonly Dictionary<string, DateTime> _retry = new();
    Dictionary<string, NodeStatus> _status = new();
    readonly RoutingGuard _routing;
    readonly VolumeGuard _volume = new();
    /// <summary>Ausgleich je Quelle: ihr Mitschnitt ist um die Programm-Lautstärke leiser (Direktleitung leiser/stumm).</summary>
    Dictionary<string, float> _comp = new();
    Graph? _g;
    bool _on;
    volatile bool _quit;
    List<DeviceInfo> _devs = [];
    string _devSig = "";
    int _tick;

    /// <summary>Im Selbsttest aus: keine Programme umleiten.</summary>
    public bool AllowRouting = true;
    /// <summary>Zusätzliche Quellen/Ziele für den Selbsttest (Knoten-ID → Quelle).</summary>
    public Func<Node, Source?>? SourceOverride;

    public event Action<IReadOnlyList<DeviceInfo>>? DevicesChanged;
    public event Action? StatusChanged;

    public Mixer()
    {
        _routing = new RoutingGuard();
        _thread = new Thread(Loop) { IsBackground = true, Name = "Mixer" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    public bool On => _on;
    public IReadOnlyDictionary<string, NodeStatus> Status => Volatile.Read(ref _status);
    public IReadOnlyList<DeviceInfo> CurrentDevices => Volatile.Read(ref _devs);

    public void Apply(Graph g, bool on) { var c = Store.Clone(g); Post(() => { _g = c; _on = on; Rebuild(); }); }
    public void RefreshDevices() => Post(CheckDevices);

    /// <summary>Nur für Tests/Beenden: wartet, bis alles Bisherige abgearbeitet ist.</summary>
    public void Flush(int ms = 8000) { using var e = new ManualResetEventSlim(); Post(e.Set); e.Wait(ms); }

    void Post(Action a) { if (!_quit) _q.Add(a); }

    void Loop()
    {
        Safe(CheckDevices);
        while (!_quit)
        {
            if (_q.TryTake(out var a, 1000)) { Safe(a); continue; }
            _tick++;
            if (_tick % 2 == 0) Safe(CheckDevices);
            if (_on) Safe(Maintain);
            if (_tick % 3 == 0) Safe(() => { _routing.RestorePending(); _volume.RestorePending(); });
        }
    }

    static void Safe(Action a) { try { a(); } catch (Exception ex) { Log.Write("Mixer", ex); } }

    void CheckDevices()
    {
        var l = Devices.List();
        var sig = string.Join("|", l.Select(d => d.Id + d.Name + d.IsDefault));
        if (sig == _devSig) return;
        _devSig = sig;
        Volatile.Write(ref _devs, l);
        DevicesChanged?.Invoke(l);
        if (_on) Rebuild();
    }

    // ---------- Pegel ----------

    public sealed class Levels { public readonly Dictionary<string, float> Node = new(); }

    /// <summary>Spitzenpegel je Knoten (linear). Nur vom UI-Thread aufrufen.</summary>
    public Dictionary<string, float> TakeLevels(Graph g)
    {
        var lv = new Dictionary<string, float>();
        if (!_on) return lv;
        foreach (var n in g.Nodes)
            if (n.IsInput && _sources.TryGetValue(n.Id, out var s)) lv[n.Id] = s.TakePeak() * NodeGain(n) * Volatile.Read(ref _comp).GetValueOrDefault(n.Id, 1f);
            else if (n.Kind == NodeKind.Out && _sinks.TryGetValue(n.Key, out var k)) lv[n.Id] = k.TakePeak();
        foreach (var b in g.Nodes.Where(n => n.Kind == NodeKind.Bus))
        {
            double sum = 0;
            foreach (var e in g.Incoming(b.Id)) if (lv.TryGetValue(e.From, out var v)) { double x = v * EdgeGain(e); sum += x * x; }
            lv[b.Id] = (float)Math.Sqrt(sum) * NodeGain(b);
        }
        foreach (var n in g.Nodes)
            if (n.Kind == NodeKind.Target) lv[n.Id] = g.Incoming(n.Id).Select(e => lv.GetValueOrDefault(e.From) * EdgeGain(e)).DefaultIfEmpty(0).Max();
            else if (n.Kind == NodeKind.Out)   // Programm spielt direkt: Pegel der Quelle zeigen
                foreach (var e in g.Incoming(n.Id)) if (g.IsNative(e)) lv[n.Id] = Math.Max(lv.GetValueOrDefault(n.Id), lv.GetValueOrDefault(e.From));
        return lv;
    }

    static float Lin(double db) => db <= -60 ? 0f : (float)Math.Pow(10, db / 20);
    static float NodeGain(Node n) => n.Mute ? 0 : Lin(n.GainDb);
    static float EdgeGain(Edge e) => e.Mute ? 0 : Lin(e.GainDb);

    public (double Ms, int Underruns, int Overruns) LinkStats()
    {
        lock (_links) return _links.Count == 0 ? (0, 0, 0)
            : (_links.Values.Max(l => l.FillMs + (l.Sink is Sink s ? s.BufferMs : 0)), _links.Values.Sum(l => l.Underruns), _links.Values.Sum(l => l.Overruns));
    }

    public string Diag() => string.Join("; ", _sinks.Values.Select(s => $"leer {s.Starved}, längste Pause {s.MaxWakeMs:0.0} ms")) + $"; Überläufe {LinkStats().Overruns}";

    // ---------- Aufbau ----------

    void Rebuild()
    {
        var g = _g;
        var st = new Dictionary<string, NodeStatus>();
        if (g == null || !_on)
        {
            foreach (var s in _sinks.Values) s.Stop();
            foreach (var s in _sources.Values) s.Stop();
            _sinks.Clear(); _sources.Clear(); _retry.Clear();
            lock (_links) _links.Clear();
            if (AllowRouting) { _routing.ReleaseAll(); _volume.ReleaseAll(); }
            Volatile.Write(ref _comp, new Dictionary<string, float>());
            Publish(st);
            return;
        }

        var devs = _devs;
        bool Has(string id) => devs.Any(d => d.Id == id);

        // Direktleitungen: Lautstärke/Stumm über die Programm-Lautstärke. Der Mitschnitt wird dadurch mit leiser
        // (gemessen) – darum bekommt diese Quelle überall sonst den Kehrwert als Ausgleich. Ganz 0 geht nur ohne
        // weitere Leitungen, sonst −80 dB (unhörbar, aber der Mitschnitt bleibt).
        var wantVol = new Dictionary<string, float>();
        var compBy = new Dictionary<string, float>();
        foreach (var src in g.Nodes.Where(n => n.Kind == NodeKind.App && n.Key.Length > 0))
            if (g.NativeOf(src.Id) is { } ne && g.Find(ne.To) is { } nt && Has(nt.Key))
            {
                float v = Math.Clamp(NodeGain(src) * EdgeGain(ne) * NodeGain(nt), 0f, 1f);
                bool others = g.Outgoing(src.Id).Any(x => x != ne);
                if (others) v = Math.Max(v, 1e-4f);
                if (v < 0.999f) wantVol[src.Key] = v;
            }
        if (AllowRouting)
        {
            var got = _volume.Apply(wantVol);
            foreach (var src in g.Nodes.Where(n => n.Kind == NodeKind.App && got.ContainsKey(n.Key) && got[n.Key] > 0)) compBy[src.Id] = 1f / got[src.Key];
        }
        Volatile.Write(ref _comp, compBy);

        var want = new Dictionary<(string Src, string Dev), float>();
        void Add(Node src, string dev, float gain)
        {
            var k = (src.Id, dev);
            want[k] = want.GetValueOrDefault(k) + gain;
        }

        foreach (var src in g.Nodes.Where(n => n.IsInput))
            foreach (var e in g.Outgoing(src.Id))
            {
                var to = g.Find(e.To);
                if (to == null) continue;
                float v = NodeGain(src) * EdgeGain(e) * compBy.GetValueOrDefault(src.Id, 1f);
                if (to.Kind == NodeKind.Out) { if (!g.IsNative(e)) Add(src, to.Key, v); }
                else if (to.Kind == NodeKind.Bus)
                {
                    v *= NodeGain(to);
                    if (to.Cable != null) Add(src, to.Cable, v);
                    foreach (var e2 in g.Outgoing(to.Id))
                        if (g.Find(e2.To) is { Kind: NodeKind.Out } o) Add(src, o.Key, v * EdgeGain(e2));
                }
            }

        // Quellen
        var needSrc = g.Nodes.Where(n => n.IsInput && g.Outgoing(n.Id).Any()).ToList();
        foreach (var id in _sources.Keys.Where(id => needSrc.All(n => n.Id != id)).ToList()) { _sources[id].Stop(); _sources.TryRemove(id, out _); }
        var snap = needSrc.Any(n => n.Kind == NodeKind.App) ? Apps.Snapshot() : [];
        foreach (var n in needSrc) st[n.Id] = EnsureSource(n, snap, Has);

        // Ziele
        var needDev = want.Keys.Select(k => k.Dev).Distinct().Where(Has).ToList();
        foreach (var id in _sinks.Keys.Where(id => !needDev.Contains(id)).ToList()) { _sinks[id].Stop(); _sinks.TryRemove(id, out _); }
        foreach (var id in needDev)
        {
            var k = EnsureSink(id);
            foreach (var o in g.Nodes.Where(n => n.Kind == NodeKind.Out && n.Key == id))
            {
                if (_sinks.TryGetValue(id, out var s)) s.Gain = NodeGain(o);
                if (g.Incoming(o.Id).Any()) st[o.Id] = k;
            }
            foreach (var b in g.Nodes.Where(n => n.Kind == NodeKind.Bus && n.Cable == id)) st[b.Id] = k;
        }
        foreach (var o in g.Nodes.Where(n => n.Kind == NodeKind.Out && g.Incoming(n.Id).Any()))
            if (!Has(o.Key)) st[o.Id] = new(NodeState.Error, "nicht angeschlossen");
            else if (!st.ContainsKey(o.Id)) st[o.Id] = new(NodeState.Ok, "direkt");
        foreach (var b in g.Nodes.Where(n => n.Kind == NodeKind.Bus))
            if (b.Cable == null) st[b.Id] = new(NodeState.Warn, "kein virtuelles Kabel frei");
            else if (!Has(b.Cable)) st[b.Id] = new(NodeState.Error, "virtuelles Kabel fehlt");
            else if (!st.ContainsKey(b.Id)) st[b.Id] = new(NodeState.Off, "nichts verbunden");

        // Leitungen
        lock (_links)
        {
            foreach (var k in _links.Keys.Where(k => !want.ContainsKey(k)
                         || !_sources.TryGetValue(k.Src, out var s) || !ReferenceEquals(s, _links[k].Source)
                         || !_sinks.TryGetValue(k.Dev, out var d) || !ReferenceEquals(d, _links[k].Sink)).ToList()) _links.Remove(k);
            foreach (var (k, gain) in want)
            {
                if (!_sources.TryGetValue(k.Src, out var s) || !_sinks.TryGetValue(k.Dev, out var d)) continue;
                if (!_links.TryGetValue(k, out var l)) _links[k] = l = new Link(s, d);
                l.TargetGain = gain;
            }
            foreach (var d in _sinks.Values) d.SetLinks(_links.Values.Where(l => ReferenceEquals(l.Sink, d)).ToArray());
            foreach (var s in _sources.Values) s.SetLinks(_links.Values.Where(l => ReferenceEquals(l.Source, s)).ToArray());
        }

        if (AllowRouting) Route(g, st);
        Publish(st);
    }

    NodeStatus EnsureSource(Node n, List<Apps.Proc> snap, Func<string, bool> has)
    {
        _sources.TryGetValue(n.Id, out var s);
        uint pid = 0;
        if (SourceOverride?.Invoke(n) is { } ov) { if (s == null) { _sources[n.Id] = ov; ov.Start(); } return new(NodeState.Ok, ""); }
        if (n.Kind == NodeKind.App)
        {
            if (n.Key.Length == 0) return new(NodeState.Waiting, "noch kein Programm gewählt");
            pid = Apps.FindRoot(n.Key, snap);
            if (s != null && (s.Pid != pid || !s.Running)) { s.Stop(); _sources.TryRemove(n.Id, out _); s = null; }
            if (pid == 0) return new(NodeState.Waiting, "läuft gerade nicht");
        }
        else
        {
            if (s is { Running: false }) { _sources.TryRemove(n.Id, out _); s.Stop(); s = null; }
            if (!has(n.Key)) { s?.Stop(); _sources.TryRemove(n.Id, out _); return new(NodeState.Error, "nicht angeschlossen"); }
        }
        if (s != null) return new(NodeState.Ok, "");
        if (_retry.TryGetValue(n.Id, out var t) && DateTime.UtcNow < t && Status.TryGetValue(n.Id, out var old)) return old;
        s = n.Kind switch
        {
            NodeKind.Mic => Source.Mic(n.Id, n.Key),
            NodeKind.Loop => Source.Loopback(n.Id, n.Key),
            _ => Source.App(n.Id, pid),
        };
        if (s.Start()) { _sources[n.Id] = s; _retry.Remove(n.Id); return new(NodeState.Ok, ""); }
        _retry[n.Id] = DateTime.UtcNow.AddSeconds(4);
        Log.Write($"Quelle {n.Label}: {s.Error}");
        return new(NodeState.Error, s.Error ?? "lässt sich nicht öffnen");
    }

    NodeStatus EnsureSink(string id)
    {
        if (_sinks.TryGetValue(id, out var s))
        {
            if (s.Running) return new(NodeState.Ok, "");
            _sinks.TryRemove(id, out _);
        }
        if (_retry.TryGetValue(id, out var t) && DateTime.UtcNow < t) return new(NodeState.Error, "lässt sich nicht öffnen");
        s = new Sink(id, id);
        if (s.Start()) { _sinks[id] = s; _retry.Remove(id); return new(NodeState.Ok, ""); }
        _retry[id] = DateTime.UtcNow.AddSeconds(4);
        Log.Write($"Ziel {id}: {s.Error}");
        return new(NodeState.Error, s.Error ?? "lässt sich nicht öffnen");
    }

    /// <summary>Programme auf ihre Geräte umstellen (Windows-Zuordnung je Programm).</summary>
    void Route(Graph g, Dictionary<string, NodeStatus> st)
    {
        var wantR = new Dictionary<(string Exe, EDataFlow Flow), string>();
        foreach (var a in g.Nodes.Where(n => n.Kind == NodeKind.App && n.Key.Length > 0))
            if (g.Outgoing(a.Id).FirstOrDefault(g.IsNative) is { } e && g.Find(e.To) is { } o && _devs.Any(d => d.Id == o.Key))
                wantR[(a.Key, EDataFlow.Render)] = o.Key;
        foreach (var t in g.Nodes.Where(n => n.Kind == NodeKind.Target && n.Key.Length > 0))
            if (g.Incoming(t.Id).Select(e => g.Find(e.From)).FirstOrDefault(b => b is { Kind: NodeKind.Bus, Cable: not null }) is { } bus
                && _devs.FirstOrDefault(d => d.Id == bus.Cable) is { } ren && Devices.CablePartner(ren, _devs) is { } cap)
                wantR[(t.Key, EDataFlow.Capture)] = cap.Id;

        var result = _routing.Apply(wantR);
        var sess = wantR.Count > 0 ? Apps.Sessions() : [];
        var snap = wantR.Count > 0 ? Apps.Snapshot() : [];
        foreach (var n in g.Nodes)
        {
            EDataFlow flow = n.Kind == NodeKind.Target ? EDataFlow.Capture : EDataFlow.Render;
            if (n.Kind is not (NodeKind.App or NodeKind.Target) || !wantR.TryGetValue((n.Key, flow), out var dev)) continue;
            var pids = Apps.Pids(n.Key, snap);
            if (pids.Count == 0) { st[n.Id] = new(NodeState.Waiting, "läuft gerade nicht"); continue; }
            if (!result.GetValueOrDefault((n.Key, flow))) { st[n.Id] = new(NodeState.Warn, "Windows-Umleitung fehlgeschlagen"); continue; }
            var act = sess.Where(s => s.Flow == flow && s.State == 1 && pids.Contains(s.Pid)).ToList();
            // Programme mit mehreren Tonwegen (Discord: Klingeln folgt Windows, Gespräch dem in Discord gewählten Gerät):
            // die Umleitung erfasst nur, was auf „Standard“ steht – fest eingestellte Wege melden
            var off = act.FirstOrDefault(s => s.DeviceId != dev);
            if (off != null)
            {
                string cur = _devs.FirstOrDefault(d => d.Id == off.DeviceId)?.Description ?? "einem anderen Gerät";
                string target = _devs.FirstOrDefault(d => d.Id == dev)?.Description ?? "";
                bool part = act.Any(s => s.DeviceId == dev);
                st[n.Id] = new(NodeState.Warn, n.Kind == NodeKind.Target
                    ? $"nimmt noch „{cur}“ – dort Eingabegerät auf Standard oder „{target}“ stellen"
                    : part ? $"spielt teils noch auf „{cur}“ (im Programm fest eingestellt) – dort Ausgabegerät auf Standard stellen"
                           : $"spielt noch auf „{cur}“ – dort Ausgabegerät auf Standard stellen");
            }
            else if (n.Kind == NodeKind.Target) st[n.Id] = new(NodeState.Ok, act.Count > 0 ? "hört zu" : "bereit");
        }
    }

    int _maint;
    void Maintain()
    {
        var g = _g;
        if (g == null) return;
        _maint++;
        bool dead = _sources.Values.Any(s => !s.Running) || _sinks.Values.Any(s => !s.Running);
        bool waiting = Status.Values.Any(s => s.State is NodeState.Error or NodeState.Waiting);
        bool appGone = _sources.Any(kv => kv.Value.Pid != 0 && !Alive(kv.Value.Pid));
        if (dead || appGone || (waiting && _maint % 2 == 0) || _maint % 4 == 0) Rebuild();
    }

    static bool Alive(uint pid) { try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); return !p.HasExited; } catch (ArgumentException) { return false; } catch { return true; } }

    void Publish(Dictionary<string, NodeStatus> st)
    {
        var old = Status;
        bool same = old.Count == st.Count && st.All(k => old.TryGetValue(k.Key, out var v) && v == k.Value);
        Volatile.Write(ref _status, st);
        if (!same) StatusChanged?.Invoke();
    }

    public void Dispose()
    {
        if (_quit) return;
        Post(() => { _on = false; Rebuild(); });
        Flush();
        _quit = true;
        _thread.Join(2000);
    }
}

/// <summary>
/// Programm-Lautstärke (Windows-Lautstärkemixer) für Direktleitungen, die leiser oder stumm sein sollen.
/// Merkt sich die alte Lautstärke (data\volume.json) und stellt sie zurück – auch nach einem Absturz.
/// Nur gesetzt, solange eine Direktleitung nicht auf 0 dB steht.
/// </summary>
public sealed class VolumeGuard
{
    public sealed class Entry { public string Exe { get; set; } = ""; public float Original { get; set; } = 1; public bool Pending { get; set; } }

    static string FilePath => Path.Combine(Paths.Data, "volume.json");
    readonly List<Entry> _saved;

    public VolumeGuard()
    {
        _saved = Store.Read<List<Entry>>(FilePath) ?? [];
        foreach (var e in _saved) e.Pending = true;
    }

    void Save() => Store.Save(FilePath, _saved);

    /// <summary>want: Programm → gewünschte Lautstärke (0..1). Ergebnis: tatsächlich gesetzte Lautstärke je Programm.</summary>
    public Dictionary<string, float> Apply(Dictionary<string, float> want)
    {
        var res = new Dictionary<string, float>();
        foreach (var e in _saved.Where(e => !e.Pending && !want.ContainsKey(e.Exe)).ToList()) Release(e);
        foreach (var (exe, v) in want)
        {
            var pids = Apps.Pids(exe);
            if (pids.Count == 0) continue;
            var entry = _saved.FirstOrDefault(e => e.Exe == exe);
            if (entry == null)
            {
                _saved.Add(entry = new Entry { Exe = exe, Original = Apps.GetSessionVolume(pids) ?? 1 });
                Save();
            }
            else if (entry.Pending) { entry.Pending = false; Save(); }
            if (Apps.SetSessionVolume(pids, v) > 0) res[exe] = v;
        }
        return res;
    }

    void Release(Entry e)
    {
        var pids = Apps.Pids(e.Exe);
        if (pids.Count > 0 && Apps.SetSessionVolume(pids, e.Original) > 0) _saved.Remove(e); else e.Pending = true;
        Save();
    }

    public void ReleaseAll() { foreach (var e in _saved.Where(e => !e.Pending).ToList()) Release(e); }
    public void RestorePending() { foreach (var e in _saved.Where(e => e.Pending).ToList()) if (Apps.Pids(e.Exe).Count > 0) Release(e); }
}

/// <summary>
/// Merkt sich vor jeder Umleitung die vorherige Einstellung (data\routing.json) und stellt sie beim Ausschalten wieder her –
/// auch nach einem Absturz und auch, wenn das Programm beim Beenden gerade nicht lief.
/// </summary>
public sealed class RoutingGuard
{
    public sealed class Entry { public string Exe { get; set; } = ""; public EDataFlow Flow { get; set; } public string Original { get; set; } = ""; public bool Pending { get; set; } }

    static string FilePath => Path.Combine(Paths.Data, "routing.json");
    readonly List<Entry> _saved;
    readonly Dictionary<(string, EDataFlow), (uint Pid, string Dev)> _applied = new();

    public RoutingGuard()
    {
        _saved = Store.Read<List<Entry>>(FilePath) ?? [];
        foreach (var e in _saved) e.Pending = true;   // Rest vom letzten Mal
    }

    void Save() => Store.Save(FilePath, _saved);

    static List<uint> Targets(string exe)
    {
        var snap = Apps.Snapshot();
        var pids = Apps.Pids(exe, snap);
        if (pids.Count == 0) return [];
        var set = Apps.Sessions().Where(s => pids.Contains(s.Pid)).Select(s => s.Pid).Distinct().ToList();
        uint root = Apps.FindRoot(exe, snap);
        if (root != 0 && !set.Contains(root)) set.Add(root);
        return set;
    }

    public Dictionary<(string Exe, EDataFlow Flow), bool> Apply(Dictionary<(string Exe, EDataFlow Flow), string> want)
    {
        var res = new Dictionary<(string, EDataFlow), bool>();
        foreach (var e in _saved.Where(e => !e.Pending && !want.ContainsKey((e.Exe, e.Flow))).ToList()) Release(e);
        foreach (var (k, dev) in want)
        {
            uint root = Apps.FindRoot(k.Exe);
            if (root == 0) { res[k] = false; _applied.Remove(k); continue; }
            if (_applied.TryGetValue(k, out var a) && a.Pid == root && a.Dev == dev) { res[k] = true; continue; }
            var pids = Targets(k.Exe);
            var entry = _saved.FirstOrDefault(e => e.Exe == k.Exe && e.Flow == k.Flow);
            if (entry == null)
            {
                string orig = pids.Select(p => AppRouting.Get(p, k.Flow)).FirstOrDefault(s => !string.IsNullOrEmpty(s)) ?? "";
                _saved.Add(new Entry { Exe = k.Exe, Flow = k.Flow, Original = orig });
                Save();
            }
            else if (entry.Pending) { entry.Pending = false; }
            bool ok = false;
            foreach (var p in pids) ok |= AppRouting.Set(p, k.Flow, dev) >= 0;
            if (ok) _applied[k] = (root, dev);
            res[k] = ok;
        }
        return res;
    }

    void Release(Entry e)
    {
        _applied.Remove((e.Exe, e.Flow));
        var pids = Targets(e.Exe);
        bool ok = false;
        foreach (var p in pids) ok |= AppRouting.Set(p, e.Flow, e.Original) >= 0;
        if (ok) _saved.Remove(e); else e.Pending = true;
        Save();
    }

    public void ReleaseAll() { foreach (var e in _saved.Where(e => !e.Pending).ToList()) Release(e); }

    public void RestorePending()
    {
        foreach (var e in _saved.Where(e => e.Pending).ToList())
            if (Apps.Pids(e.Exe).Count > 0) Release(e);
    }
}
