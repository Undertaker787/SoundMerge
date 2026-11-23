using System.Diagnostics;
using System.IO;
using SoundMerge.Audio;

namespace SoundMerge;

/// <summary>Selbsttest der Tonseite. Spielt NUR auf virtuelle Geräte – nichts ist hörbar, keine Programme werden umgeleitet.</summary>
public sealed class EngineTest
{
    readonly List<string> _lines = [];
    public int Ok, Bad;
    public IReadOnlyList<string> Lines => _lines;

    void Check(string name, bool ok, string detail = "")
    {
        if (ok) Ok++; else Bad++;
        Add($"{(ok ? "OK  " : "FEHL")}  {name}{(detail.Length > 0 ? "  – " + detail : "")}");
    }
    void Add(string s) => _lines.Add(s);

    /// <summary>Sammelt, was auf der Mikrofon-Seite des Kabels ankommt.</summary>
    static int RecGaps;
    static float[] Record(string deviceId, double seconds)
    {
        var link = new Link(1, 2) { Target = 480 };
        var src = Source.Mic("rec", deviceId);
        src.SetLinks([link]);
        if (!src.Start()) throw new Exception("Aufnahme: " + src.Error);
        int total = (int)(seconds * 48000);
        var res = new float[total * 2];
        var sw = Stopwatch.StartNew();
        int got = 0;
        while (got < total && sw.Elapsed.TotalSeconds < seconds + 2)
        {
            if (link.Available > 960) got += link.ReadRaw(res.AsSpan(got * 2), Math.Min(480, total - got));
            else Thread.Sleep(2);
        }
        src.Stop();
        RecGaps = src.Gaps;
        return res[..(got * 2)];
    }

    /// <summary>Amplitude um f (±1,5 Hz, weil der Taktausgleich die Tonhöhe um Bruchteile verschiebt).</summary>
    static double Goertzel(float[] x, double f, int start, int n)
    {
        double m = 0;
        for (double o = -1.5; o <= 1.5; o += 0.1) m = Math.Max(m, Bin(x, f + o, start, n));
        return m;
    }

    static double Bin(float[] x, double f, int start, int n)
    {
        double w = 2 * Math.PI * f / 48000, re = 0, im = 0;
        for (int i = 0; i < n; i++)
        {
            double win = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n), v = x[(start + i) * 2] * win;
            re += v * Math.Cos(w * i); im += v * Math.Sin(w * i);
        }
        return 4 * Math.Sqrt(re * re + im * im) / n;   // Amplitude (Hann-Korrektur)
    }

    /// <summary>Anteil, der nicht zu den erwarteten Tönen gehört (Knackser, Aussetzer) in dB.</summary>
    static int CableGaps;
    static int Clicks(float[] x, double maxStep)
    {
        int c = 0;
        CableGaps = 0;
        for (int i = 2; i < x.Length / 2; i++)
        {
            // Sprung auf/von exakter Stille = Lücke im virtuellen Kabel (tritt auch ohne Mischer auf, siehe --glitch)
            bool zero = x[i * 2] == 0 && x[(i - 1) * 2] == 0 || x[(i - 1) * 2] == 0 && x[(i - 2) * 2] == 0 || x[i * 2] == 0 || x[(i - 1) * 2] == 0;
            if (zero && Math.Abs(x[i * 2] - 2 * x[(i - 1) * 2] + x[(i - 2) * 2]) > maxStep) { CableGaps++; i += 200; continue; }
            if (Math.Abs(x[i * 2] - 2 * x[(i - 1) * 2] + x[(i - 2) * 2]) > maxStep) { c++; i += 200; }
        }
        return c;
    }

    public void Run()
    {
        try { LinkTest(); } catch (Exception ex) { Check("Leitung", false, ex.Message); }
        try { GraphTest(); } catch (Exception ex) { Check("Graph", false, ex.ToString()); }
        try { DeviceTest(); } catch (Exception ex) { Check("Geräte", false, ex.ToString()); }
        try { CableTest(); } catch (Exception ex) { Check("Kabel", false, ex.ToString()); }
        try { AppTest(); } catch (Exception ex) { Check("Programm-Mitschnitt", false, ex.ToString()); }
        try { GuardTest(); } catch (Exception ex) { Check("Umleitung im Ablauf", false, ex.ToString()); }
        try { RoutingTest(); } catch (Exception ex) { Check("Umleitung", false, ex.ToString()); }
        try { SessionVolumeProbe(); } catch (Exception ex) { Check("Programm-Lautstärke", false, ex.ToString()); }
    }

    /// <summary>Taktabweichung nachstellen: Schreiber läuft 300 ppm schneller, 60 s lang.</summary>
    unsafe void LinkTest()
    {
        float* b = stackalloc float[960];
        foreach (double ppm in new[] { 300.0, -300.0, 0 })
        {
            var l = new Link(1, 2);
            double writeAt = 0, readAt = 0; double ph = 0; var d = new float[960];
            int silent = 0; float last = 0, jump = 0; int blocks = 0;
            while (readAt < 60)
            {
                if (writeAt <= readAt)
                {
                    for (int i = 0; i < 480; i++) { b[i * 2] = b[i * 2 + 1] = 0.5f * (float)Math.Sin(ph); ph += 2 * Math.PI * 440 / 48000; }
                    l.Write(b, 480); writeAt += 0.01 / (1 + ppm * 1e-6);
                }
                else
                {
                    Array.Clear(d);
                    bool any = l.MixInto(d, 480); readAt += 0.01; blocks++;
                    if (readAt > 1) { if (!any) silent++; for (int i = 0; i < 480; i++) { jump = Math.Max(jump, Math.Abs(d[i * 2] - last)); last = d[i * 2]; } }
                    else last = d[958];
                }
            }
            Check($"Taktausgleich {ppm:+0;-0;0} ppm über 60 s", silent == 0 && l.Overruns == 0 && l.Underruns <= 2 && jump < 0.032, $"Aussetzer {silent}, Unterläufe {l.Underruns}, größter Sprung {jump:0.000}, Füllstand {l.FillMs:0.0} ms");
        }
    }

    void GraphTest()
    {
        var g = new Graph();
        var mic = new Node { Kind = NodeKind.Mic, Key = "m", Name = "Mic" };
        var loop = new Node { Kind = NodeKind.Loop, Key = "hp", Name = "Headset" };
        var hp = new Node { Kind = NodeKind.Out, Key = "hp", Name = "Headset" };
        var sb = new Node { Kind = NodeKind.Out, Key = "sb", Name = "Soundbar" };
        var dc = new Node { Kind = NodeKind.App, Key = "discord.exe", Name = "Discord" };
        var dcT = new Node { Kind = NodeKind.Target, Key = "discord.exe", Name = "Discord" };
        var game = new Node { Kind = NodeKind.Target, Key = "spiel.exe", Name = "Spiel" };
        var bus = new Node { Kind = NodeKind.Bus, Name = "VI", Cable = "cab" };
        g.Nodes.AddRange([mic, loop, hp, sb, dc, dcT, game, bus]);
        void Wire(Node a, Node b) => g.Edges.Add(new Edge { From = a.Id, To = b.Id });
        Check("Mic → Virtual Input erlaubt", g.Why(mic, bus) == null);
        Check("Mic → Discord direkt abgelehnt", g.Why(mic, dcT) != null);
        Check("Rückkopplung direkt abgelehnt", g.Why(loop, hp) != null);
        Check("Mitschnitt auf anderes Gerät erlaubt", g.Why(loop, sb) == null);
        Wire(bus, dcT);
        Check("Echo Discord → VI → Discord abgelehnt", g.Why(dc, bus) != null);
        g.Edges.Clear(); Wire(bus, game);
        Check("Discord-Freund → VI → Spiel erlaubt", g.Why(dc, bus) == null);
        Wire(loop, bus);
        Check("Rückkopplung über VI abgelehnt", g.Why(bus, hp) != null);
        Check("zweites Mikro für ein Spiel abgelehnt", g.Why(new Node { Kind = NodeKind.Bus, Cable = "x" }, game) != null);
        g.Edges.Clear(); Wire(dc, sb); Wire(dc, hp);
        Check("erste Leitung App → Gerät ist direkt, zweite Kopie", g.IsNative(g.Edges[0]) && !g.IsNative(g.Edges[1]));
        var c = Store.Clone(g);
        Check("Profil speichern/laden verlustfrei", c.Nodes.Count == g.Nodes.Count && c.Edges.Count == 2 && c.Nodes[7].Cable == "cab");
    }

    void DeviceTest()
    {
        var l = Devices.List();
        foreach (var d in l) Add($"      {(d.Flow == EDataFlow.Capture ? "Ein" : "Aus")}  {d.Name}  [{d.Description} | {d.Adapter}]{(d.IsDefault ? " ★" : "")}{(d.IsDefaultComm ? " ☎" : "")}{(Devices.CablePartner(d, l) is { } p ? "  ⇄ " + p.Name : "")}");
        Check("Geräte gefunden", l.Any(d => d.Flow == EDataFlow.Capture) && l.Any(d => d.Flow == EDataFlow.Render), $"{l.Count}");
        Check("virtuelles Kabel erkannt", l.Any(d => Devices.CablePartner(d, l) != null));
        var g = Graph.FromSketch(l);
        Check("Skizze: 8 Leitungen + Kabel belegt", g.Edges.Count == 8 && g.Nodes.First(n => n.Kind == NodeKind.Bus).Cable != null, $"{g.Edges.Count} Leitungen");
        foreach (var d in l.Where(d => d.Flow == EDataFlow.Capture && !Devices.IsVirtual(d)))
        {
            var s = Source.Mic("t", d.Id);
            bool ok = s.Start(); Thread.Sleep(400); float pk = s.TakePeak(); long n = s.FramesIn; s.Stop();
            Check($"Mikrofon lässt sich öffnen: {d.Description}", ok && n > 9600, $"{n} Frames in 0,4 s, Spitze {20 * Math.Log10(Math.Max(pk, 1e-6)):0} dB {s.Error}");
        }
        foreach (var d in l.Where(d => d.Flow == EDataFlow.Render && !Devices.IsVirtual(d)))
        {
            var s = Source.Loopback("t", d.Id);
            bool ok = s.Start(); Thread.Sleep(150); s.Stop();
            Check($"Mitschnitt lässt sich öffnen: {d.Description}", ok, s.Error ?? "");
        }
    }

    /// <summary>Kabel nur benutzen, wenn gerade kein anderes Programm daran hängt.</summary>
    static DeviceInfo? QuietCable(List<DeviceInfo> l, out string why)
    {
        for (int i = 0; ; i++)   // ein gerade beendeter Hilfsprozess hält die Sitzung noch kurz
        {
            var c = QuietCableNow(l, out why);
            if (c != null || i >= 15) return c;
            Thread.Sleep(400);
        }
    }

    static DeviceInfo? QuietCableNow(List<DeviceInfo> l, out string why)
    {
        why = "";
        foreach (var d in l)
        {
            if (Devices.CablePartner(d, l) is not { } p) continue;
            var user = Apps.Sessions().FirstOrDefault(s => s.State == 1 && (s.DeviceId == d.Id || s.DeviceId == p.Id));
            if (user != null) { why = $"{(user.DeviceId == d.Id ? d.Name : p.Name)} wird gerade benutzt von {Path.GetFileName(Apps.ImagePath(user.Pid) ?? "PID")} {user.Pid} (selbst: {user.Pid == Environment.ProcessId}, lebt: {Apps.Snapshot().Any(x => x.Pid == user.Pid)})"; continue; }
            return d;
        }
        return null;
    }

    void CableTest()
    {
        var l = Devices.List();
        var cab = QuietCable(l, out var why);
        if (cab == null) { Add("ÜBERSPRUNGEN  Kabel-Test: " + why); return; }
        var partner = Devices.CablePartner(cab, l)!;
        using var mx = new Mixer { AllowRouting = false };
        mx.SourceOverride = n => n.Alias switch { "T1" => Source.Tone(n.Id, 440, 0.3f), "T2" => Source.Tone(n.Id, 1000, 0.3f), _ => null };
        var g = new Graph();
        var t1 = new Node { Kind = NodeKind.Mic, Key = "t1", Alias = "T1" };
        var t2 = new Node { Kind = NodeKind.Mic, Key = "t2", Alias = "T2" };
        var bus = new Node { Kind = NodeKind.Bus, Name = "VI", Cable = cab.Id };
        g.Nodes.AddRange([t1, t2, bus]);
        var e1 = new Edge { From = t1.Id, To = bus.Id }; var e2 = new Edge { From = t2.Id, To = bus.Id, GainDb = -6 };
        g.Edges.AddRange([e1, e2]);
        mx.Apply(g, true); mx.Flush();
        Check("Virtual Input läuft", mx.Status.TryGetValue(bus.Id, out var st) && st.State == NodeState.Ok, st?.Text ?? "");
        Thread.Sleep(1500);
        var rec = Record(partner.Id, 6);
        int n = rec.Length / 2;
        double a = Goertzel(rec, 440, n / 2, 48000), b = Goertzel(rec, 1000, n / 2, 48000), z = Goertzel(rec, 700, n / 2, 48000);
        Check("Merge: beide Quellen kommen am virtuellen Mikro an", a > 0.15 && b > 0.07, $"440 Hz {a:0.000}, 1 kHz {b:0.000}, Rest {z:0.0000}");
        Check("Leitungs-Lautstärke stimmt (−6 dB)", Math.Abs(20 * Math.Log10(b / a) + 6) < 0.3, $"{20 * Math.Log10(b / a):0.00} dB");
        // zweite Ableitung: 440 Hz×0,3 + 1 kHz×0,15 ≈ 0,0036 → alles deutlich darüber ist ein Knackser
        int clicks = Clicks(rec[9600..], 0.012);
        var stats = mx.LinkStats();
        if (CableGaps > 0) Add($"HINWEIS  virtuelles Kabel: {(CableGaps + 1) / 2} kurze Lücke(n) unter Systemlast, nicht vom Mischer");
        Check("Mischer 6 s ohne Knackser", clicks == 0 && stats.Underruns == 0 && n > 5.5 * 48000, $"{clicks} Sprünge, {n / 48000.0:0.0} s, Unterläufe {stats.Underruns}, Puffer ≈ {stats.Ms:0} ms, Lücken in der Testaufnahme {RecGaps}; {mx.Diag()}");

        e1.Mute = true; mx.Apply(g, true); mx.Flush(); Thread.Sleep(600);
        rec = Record(partner.Id, 1.5); n = rec.Length / 2;
        a = Goertzel(rec, 440, n - 48000, 48000); b = Goertzel(rec, 1000, n - 48000, 48000);
        Check("Leitung stumm: nur diese Quelle weg", a < 0.001 && b > 0.07, $"440 Hz {a:0.0000}, 1 kHz {b:0.000}");

        e1.Mute = false; e1.GainDb = 12; e2.GainDb = 12; mx.Apply(g, true); mx.Flush(); Thread.Sleep(600);
        rec = Record(partner.Id, 1.5);
        float pk = rec.Skip(rec.Length / 2).Max(Math.Abs);
        Check("Begrenzer: 2× +12 dB übersteuert nicht", pk is > 0.4f and < 0.99f, $"Spitze {pk:0.000}");

        // Verzögerung: Ton einschalten, Zeit bis zur Ankunft (einmal über den Mischer, einmal das Kabel allein)
        e1.GainDb = 0; e2.GainDb = 0; e1.Mute = e2.Mute = true; mx.Apply(g, true); mx.Flush(); Thread.Sleep(500);
        var link = new Link(1, 2); var src = Source.Mic("lat", partner.Id); src.SetLinks([link]); src.Start(); Thread.Sleep(300);
        double Wait(Action go)
        {
            src.TakePeak(); var sw = Stopwatch.StartNew(); go();
            while (src.TakePeak() < 0.02f && sw.ElapsedMilliseconds < 1000) Thread.SpinWait(200);
            return sw.Elapsed.TotalMilliseconds;
        }
        double total = Wait(() => { e1.Mute = false; mx.Apply(g, true); });
        double own = mx.LinkStats().Ms;
        mx.Apply(g, false); mx.Flush(); Thread.Sleep(300);
        // Kabel allein: Ton direkt in ein Ziel mit kleinster Leitung
        var sk = new Sink("k", cab.Id); var tone = Source.Tone("k", 440, 0.3f); var ln = new Link(tone, sk) { TargetGain = 0 };
        sk.SetLinks([ln]); tone.SetLinks([ln]); tone.Start(); sk.Start(); Thread.Sleep(500);
        double cabOnly = Wait(() => ln.TargetGain = 1) ; double skMs = sk.BufferMs; sk.Stop(); tone.Stop(); src.Stop();
        Check("Verzögerung: eigener Anteil unter 75 ms", own < 75, $"eigener Anteil {own:0} ms (Leitung + Puffer)");
        Check("Verzögerung insgesamt unter 150 ms", total < 150, $"{total:0} ms ab Umschalten; Wiedergabepuffer {skMs:0} ms + Kabel + Aufnahme allein {cabOnly:0} ms");

        mx.Apply(g, false); mx.Flush();
        Check("Ausschalten beendet alle Ströme", mx.Status.Count == 0 && Apps.Sessions().All(s => s.Pid != Environment.ProcessId || s.State != 1));
    }

    /// <summary>Zweiter eigener Prozess spielt einen Ton auf ein virtuelles Gerät; nur dieser Prozess wird mitgeschnitten.</summary>
    void AppTest()
    {
        var l = Devices.List();
        var cab = QuietCable(l, out var why);
        if (cab == null) { Add("ÜBERSPRUNGEN  Programm-Mitschnitt: " + why); return; }
        using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["--tone", cab.Id, "660", "9"]) { UseShellExecute = false })!;
        try
        {
            Thread.Sleep(1500);
            var link = new Link(1, 2);
            var s = Source.App("a", (uint)p.Id); s.SetLinks([link]);
            bool ok = s.Start();
            var res = new float[48000 * 2 * 2]; int got = 0; var sw = Stopwatch.StartNew();
            while (ok && got < 48000 * 2 && sw.ElapsedMilliseconds < 5000)
                if (link.Available > 960) got += link.ReadRaw(res.AsSpan(got * 2), 480); else Thread.Sleep(2);
            s.Stop();
            Thread.Sleep(300);
            Check("Mitschnitt beenden gibt alles frei", Apps.Sessions().All(x => x.Pid != Environment.ProcessId || x.State != 1), string.Join(", ", Apps.Sessions().Where(x => x.Pid == Environment.ProcessId).Select(x => $"{x.Flow} {x.State}")));
            double a = got >= 96000 ? Goertzel(res, 660, 40000, 48000) : 0;
            Check("Ton eines einzelnen Programms mitschneiden", ok && a > 0.1, $"660 Hz {a:0.000}, {got} Frames {s.Error}");
            Check("Programm in der Auswahlliste", Apps.Sessions().Any(x => x.Pid == p.Id));
            // Umleitung an diesem Testprozess prüfen: hat er eine eigene Windows-Zuordnung, und lässt sie sich zurücksetzen?
            if (AppRouting.Available)
            {
                int hr = AppRouting.Set((uint)p.Id, EDataFlow.Render, cab.Id);
                var now = AppRouting.Get((uint)p.Id, EDataFlow.Render);
                int hr2 = AppRouting.Set((uint)p.Id, EDataFlow.Render, null);
                var back = AppRouting.Get((uint)p.Id, EDataFlow.Render);
                Check("Programm auf Gerät umleiten (Wiedergabe)", hr >= 0 && string.Equals(now, cab.Id, StringComparison.OrdinalIgnoreCase), $"0x{hr:X8} {now}");
                Check("Umleitung zurücksetzen", hr2 >= 0 && back == "", $"0x{hr2:X8} „{back}“");
                var cap = Devices.CablePartner(cab, l)!;
                hr = AppRouting.Set((uint)p.Id, EDataFlow.Capture, cap.Id); now = AppRouting.Get((uint)p.Id, EDataFlow.Capture);
                AppRouting.Set((uint)p.Id, EDataFlow.Capture, null); back = AppRouting.Get((uint)p.Id, EDataFlow.Capture);
                Check("Mikrofon eines Programms umleiten und zurück", hr >= 0 && string.Equals(now, cap.Id, StringComparison.OrdinalIgnoreCase) && back == "", $"0x{hr:X8} {now}");
            }
        }
        finally { try { p.Kill(); } catch { } }
    }

    void RoutingTest()
    {
        Check("Windows-Schnittstelle zum Umleiten vorhanden", AppRouting.Available);
        foreach (var a in Apps.Candidates().Where(a => a.HasSession))
            Add($"      Programm  {a.Title} ({a.Exe}){(a.Playing ? " ♪" : "")}{(a.Recording ? " ●" : "")}  Wurzel {Apps.FindRoot(a.Exe)}");
    }

    /// <summary>Gesamtablauf mit echter Windows-Umleitung – an einem eigenen, lautlosen Hilfsprozess mit eigenem Programmnamen.</summary>
    void GuardTest()
    {
        var l = Devices.List();
        var cab = QuietCable(l, out var why);
        if (cab == null || !AppRouting.Available) { Add("ÜBERSPRUNGEN  Umleitung im Ablauf: " + why); return; }
        var cap = Devices.CablePartner(cab, l)!;
        var exe = Path.Combine(AppContext.BaseDirectory, "SmTestTon.exe");
        File.Copy(Environment.ProcessPath!, exe, true);
        Process Helper() { var p = Process.Start(new ProcessStartInfo(exe, ["--tone", cab.Id, "0", "40"]) { UseShellExecute = false })!; Thread.Sleep(1200); return p; }
        var p = Helper();
        try
        {
            var g = new Graph();
            var app = new Node { Kind = NodeKind.App, Key = "smtestton.exe", Name = "Test" };
            var o = new Node { Kind = NodeKind.Out, Key = cab.Id, Name = "Kabel" };
            var bus = new Node { Kind = NodeKind.Bus, Name = "VI", Cable = cab.Id };
            var t = new Node { Kind = NodeKind.Target, Key = "smtestton.exe", Name = "Test" };
            g.Nodes.AddRange([app, o, bus, t]);
            g.Edges.AddRange([new Edge { From = app.Id, To = o.Id }, new Edge { From = bus.Id, To = t.Id }]);
            string? R() => AppRouting.Get((uint)p.Id, EDataFlow.Render); string? C() => AppRouting.Get((uint)p.Id, EDataFlow.Capture);
            using (var mx = new Mixer())
            {
                mx.Apply(g, true); mx.Flush();
                Check("Starten leitet Wiedergabe und Mikrofon um", R()!.Equals(cab.Id, StringComparison.OrdinalIgnoreCase) && C()!.Equals(cap.Id, StringComparison.OrdinalIgnoreCase), $"{R()} / {C()}");
                g.Edges.RemoveAt(1); mx.Apply(g, true); mx.Flush();
                Check("Leitung löschen stellt das Mikrofon zurück, Wiedergabe bleibt", C() == "" && R() != "");
                mx.Apply(g, false); mx.Flush();
                Check("Stoppen stellt alles zurück", R() == "" && C() == "");
                mx.Apply(g, true); mx.Flush();
                Check("erneut starten", R() != "");
                p.Kill(); p.WaitForExit(); Thread.Sleep(300);
                mx.Apply(g, false); mx.Flush();   // Programm läuft nicht → kann erst später zurückgestellt werden
            }
            p.Dispose(); p = Helper();
            bool stuck = R() != "";
            using (var mx = new Mixer()) { for (int i = 0; i < 80 && R() != ""; i++) Thread.Sleep(100); Check("Programm war beim Stoppen zu: wird beim nächsten Mal nachgeholt", R() == "", stuck ? "war noch umgeleitet, jetzt zurück" : "Windows hatte schon zurückgestellt"); }
            var rest = Store.Read<List<RoutingGuard.Entry>>(Path.Combine(Paths.Data, "routing.json"));
            Check("Merkliste danach leer", rest == null || rest.Count == 0);
        }
        finally
        {
            if (AppRouting.Available) { AppRouting.Set((uint)p.Id, EDataFlow.Render, null); AppRouting.Set((uint)p.Id, EDataFlow.Capture, null); }
            try { p.Kill(); p.WaitForExit(); } catch { }
            p.Dispose();
            for (int i = 0; i < 20; i++) try { File.Delete(exe); break; } catch { Thread.Sleep(100); }
        }
    }

    /// <summary>Hilfsprozess: spielt einen Sinuston auf ein bestimmtes Gerät (0 Hz = lautlos).</summary>
    /// <summary>
    /// Kann man eine Direktleitung (Programm spielt selbst) leiser/stumm machen, ohne dass der Mitschnitt fürs
    /// Virtual Input leiser wird? Hilfsprozess spielt unhörbar leise (−80 dB); gemessen wird der Mitschnitt.
    /// </summary>
    public void SessionVolumeProbe()
    {
        var l = Devices.List();
        var dev = l.FirstOrDefault(d => d.Flow == EDataFlow.Render && Devices.IsVirtual(d) && !Devices.IsVirtualCable(d)) ?? QuietCable(l, out _);
        if (dev == null) { Add("ÜBERSPRUNGEN  Lautstärke der Direktleitung: kein freies virtuelles Gerät"); return; }
        using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["--tone", dev.Id, "660", "10", "0.02"]) { UseShellExecute = false })!;
        try
        {
            Thread.Sleep(1500);
            double Measure()
            {
                var link = new Link(1, 2);
                var s = Source.App("v", (uint)p.Id); s.SetLinks([link]);
                bool ok = s.Start();
                var res = new float[48000 * 2]; int got = 0; var sw = Stopwatch.StartNew();
                while (ok && got < 24000 && sw.ElapsedMilliseconds < 3000)
                    if (link.Available > 960) got += link.ReadRaw(res.AsSpan(got * 2), 480); else Thread.Sleep(2);
                s.Stop();
                return got >= 20000 ? Goertzel(res, 660, 2000, 16000) : -1;
            }
            // Der Mitschnitt kommt NACH der Programm-Lautstärke (gemessen 23.11.2026). Damit die Direktleitung leiser/stumm
            // sein kann, ohne das Virtual Input leiser zu machen, gleicht der Mischer aus: Mitschnitt × 1/Lautstärke.
            double before = Measure();
            int n = Apps.SetSessionVolume([(uint)p.Id], 0.01f);
            Thread.Sleep(300);
            double low = Measure();
            Apps.SetSessionVolume([(uint)p.Id], 0.0001f);
            Thread.Sleep(300);
            double tiny = Measure();
            Apps.SetSessionVolume([(uint)p.Id], 1f);
            double r1 = low / before / 0.01, r2 = tiny / before / 0.0001;
            Check("Programm-Lautstärke wirkt genau (Ausgleich möglich)", n > 0 && before > 0 && Math.Abs(r1 - 1) < 0.05 && Math.Abs(r2 - 1) < 0.1,
                $"{dev.Name}: vorher {before:0.000000}, bei 1 %: ×{r1:0.000}, bei 0,01 %: ×{r2:0.000}");
        }
        finally { try { p.Kill(); } catch { } }
    }

    public static void PlayTone(string deviceId, float freq, double seconds, float amp = 0.25f)
    {
        var sink = new Sink("t", deviceId); var src = Source.Tone("t", freq, amp); var link = new Link(src, sink);
        sink.SetLinks([link]); src.SetLinks([link]); src.Start(); sink.Start();
        Thread.Sleep((int)(seconds * 1000));
        sink.Stop(); src.Stop();
    }

    /// <summary>Langzeit-Gegenprobe: Kabel allein (direkt) gegen Mischer (Tongenerator → Leitung → Kabel).</summary>
    public void GlitchHunt(int rounds)
    {
        var l = Devices.List(); var cab = QuietCable(l, out var why);
        if (cab == null) { Add(why); return; }
        var partner = Devices.CablePartner(cab, l)!;
        for (int i = 0; i < rounds; i++)
            foreach (bool direct in new[] { true, false })
            {
                var sk = new Sink("k", cab.Id); Source? tone = null; double ph = 0;
                if (direct) sk.Generator = (b, n) => { for (int k = 0; k < n; k++) { b[k * 2] = b[k * 2 + 1] = 0.3f * (float)Math.Sin(ph); ph += 2 * Math.PI * 440 / 48000; } };
                else { tone = Source.Tone("k", 440, 0.3f); var ln = new Link(tone, sk); sk.SetLinks([ln]); tone.SetLinks([ln]); tone.Start(); }
                sk.Start(); Thread.Sleep(800);
                var rec = Record(partner.Id, 8);
                var body = rec[9600..]; int c = Clicks(body, 0.006) + CableGaps;
                string where = "";
                for (int k = 2; k < body.Length / 2 && c > 0; k++)
                    if (Math.Abs(body[k * 2] - 2 * body[(k - 1) * 2] + body[(k - 2) * 2]) > 0.006) where += $" {k}:{body[(k - 1) * 2]:0.000}→{body[k * 2]:0.000}";
                Add($"{i} {(direct ? "direkt  " : "Mischer ")} Knackser {c}  Pause {sk.MaxWakeMs:0.0} ms leer {sk.Starved} Lücken {RecGaps}{where}");
                sk.Stop(); tone?.Stop();
                Thread.Sleep(200);
            }
    }

    /// <summary>Gehören andere virtuelle Geräte zusammen? Sehr leiser, kurzer Ton; nur wenn niemand davon aufnimmt.</summary>
    public void PairProbe()
    {
        var l = Devices.List();
        foreach (var r in l.Where(d => d.Flow == EDataFlow.Render && Devices.IsVirtual(d) && !Devices.IsVirtualCable(d)))
            foreach (var c in l.Where(d => d.Flow == EDataFlow.Capture && Devices.IsVirtual(d) && !Devices.IsVirtualCable(d)))
            {
                var u = Apps.Sessions().FirstOrDefault(s => s.State == 1 && (s.DeviceId == r.Id || s.DeviceId == c.Id));
                if (u != null) { Add($"{r.Name} / {c.Name}: benutzt von {Apps.ImagePath(u.Pid)}"); continue; }
                var src = Source.Mic("p", c.Id); src.Start(); Thread.Sleep(300); float before = src.TakePeak();
                var sk = new Sink("p", r.Id); double ph = 0;
                sk.Generator = (b, n) => { for (int k = 0; k < n; k++) { b[k * 2] = b[k * 2 + 1] = 0.02f * (float)Math.Sin(ph); ph += 2 * Math.PI * 440 / 48000; } };
                sk.Start(); Thread.Sleep(900); float after = src.TakePeak(); sk.Stop(); src.Stop();
                Add($"{r.Name} → {c.Name}: vorher {before:0.0000}, mit Ton {after:0.0000} {src.Error}{sk.Error}");
            }
    }

    public static string Report(EngineTest t)
    {
        var dir = Paths.Data;
        var s = string.Join("\r\n", t.Lines) + $"\r\n\r\n{t.Ok} ok, {t.Bad} Fehler\r\n";
        File.WriteAllText(Path.Combine(dir, "engine.txt"), s);
        return s;
    }
}
