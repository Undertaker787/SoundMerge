using System.Globalization;
using System.Windows;
using SoundMerge.Audio;
using SoundMerge.UI;

namespace SoundMerge;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("Unbehandelt", e.ExceptionObject as Exception);
        if (args.Length >= 4 && args[0] == "--tone")
        {
            EngineTest.PlayTone(args[1], float.Parse(args[2], CultureInfo.InvariantCulture), double.Parse(args[3], CultureInfo.InvariantCulture),
                args.Length >= 5 ? float.Parse(args[4], CultureInfo.InvariantCulture) : 0.25f);
            return 0;
        }
        if (args.Contains("--volprobe"))
        {
            Paths.Sub = @"data\selftest";
            var t = new EngineTest();
            var th = new Thread(t.SessionVolumeProbe); th.SetApartmentState(ApartmentState.MTA); th.Start(); th.Join();
            System.IO.File.WriteAllLines(System.IO.Path.Combine(Paths.Data, "volprobe.txt"), t.Lines);
            return 0;
        }
        if (args.Contains("--pairs"))
        {
            Paths.Sub = @"data\selftest";
            var t = new EngineTest();
            var th = new Thread(t.PairProbe); th.SetApartmentState(ApartmentState.MTA); th.Start(); th.Join();
            System.IO.File.WriteAllLines(System.IO.Path.Combine(Paths.Data, "pairs.txt"), t.Lines);
            return 0;
        }
        if (args.Length >= 3 && args[0] == "--contains")
        {
            // Diagnose: steckt der Ton eines Programms (args[1], z. B. spotify.exe) in einem Aufnahmegerät (args[2])?
            // Beides 4 s gleichzeitig mitschneiden, Kreuzkorrelation über 0–400 ms Versatz.
            Paths.Sub = @"data\selftest";
            var lines = new List<string>();
            var th = new Thread(() =>
            {
                var dev = Devices.List().FirstOrDefault(d => d.Flow == EDataFlow.Capture && d.Name.Contains(args[2], StringComparison.OrdinalIgnoreCase));
                uint pid = Apps.FindRoot(args[1]);
                if (dev == null || pid == 0) { lines.Add($"nicht gefunden: Gerät {dev?.Name}, Programm-PID {pid}"); return; }
                // Gerät zweimal gleichzeitig öffnen: normal und wie ein Sprachchat (Kategorie Kommunikation → Windows
                // darf Echo-/Rauschunterdrückung dazuschalten). Unterschied = was Windows selbst wegfiltert.
                var la = new Link(1, 2); var lb = new Link(1, 2); var lc = new Link(1, 2);
                var a = Source.App("a", pid); a.SetLinks([la]);
                var b = Source.Mic("b", dev.Id); b.SetLinks([lb]);
                var c = Source.Mic("c", dev.Id); c.SetLinks([lc]); c.Category = 3;
                bool ok = a.Start() & b.Start();
                bool okc = c.Start();
                if (!okc) lines.Add("Kommunikations-Modus ließ sich nicht öffnen: " + c.Error);
                const int N = 48000 * 4;
                var xa = new float[N * 2]; var xb = new float[N * 2]; var xc = new float[N * 2]; int ga = 0, gb = 0, gc = 0;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (ok && (ga < N || gb < N || (okc && gc < N)) && sw.ElapsedMilliseconds < 8000)
                {
                    bool idle = true;
                    if (ga < N && la.Available >= 480) { ga += la.ReadRaw(xa.AsSpan(ga * 2), Math.Min(480, N - ga)); idle = false; }
                    if (gb < N && lb.Available >= 480) { gb += lb.ReadRaw(xb.AsSpan(gb * 2), Math.Min(480, N - gb)); idle = false; }
                    if (okc && gc < N && lc.Available >= 480) { gc += lc.ReadRaw(xc.AsSpan(gc * 2), Math.Min(480, N - gc)); idle = false; }
                    if (idle) Thread.Sleep(2);
                }
                a.Stop(); b.Stop(); c.Stop();
                // mono, auf 6 kHz heruntergemittelt
                float[] M(float[] x, int n) { var m = new float[n / 8]; for (int i = 0; i < m.Length; i++) { float s = 0; for (int k = 0; k < 8; k++) s += x[(i * 8 + k) * 2] + x[(i * 8 + k) * 2 + 1]; m[i] = s; } return m; }
                static double Db(float[] m) => 10 * Math.Log10(Math.Max(m.Sum(v => (double)v * v) / Math.Max(m.Length, 1) / 4, 1e-18));
                var ma = M(xa, ga);
                double ea = ma.Sum(v => (double)v * v);
                lines.Add($"{args[1]}: {ga} Frames, Pegel {Db(ma):0.0} dB");
                if (ea < 1e-6) { lines.Add("Programm spielt gerade nichts (still) – keine Aussage möglich."); return; }
                void Compare(string label, float[] x, int g)
                {
                    var mb = M(x, g);
                    double best = 0; int bestLag = 0;
                    for (int lag = 0; lag < 2400; lag++)   // 0–400 ms
                    {
                        double s = 0, eb = 0; int len = Math.Min(ma.Length, mb.Length - lag);
                        for (int i = 0; i < len; i++) { s += ma[i] * mb[i + lag]; eb += mb[i + lag] * mb[i + lag]; }
                        double r = s / Math.Sqrt(ea * Math.Max(eb, 1e-12));
                        if (r > best) { best = r; bestLag = lag; }
                    }
                    lines.Add($"{label,-28} {g} Frames, Pegel {Db(mb):0.0} dB · Ähnlichkeit {best:0.00} bei {bestLag / 6.0:0} ms  →  {(best > 0.3 ? "der Programmton IST drin" : best > 0.1 ? "schwach enthalten" : "der Programmton ist NICHT drin")}");
                }
                Compare(dev.Name + " normal", xb, gb);
                if (okc) Compare(dev.Name + " wie Sprachchat", xc, gc);
            });
            th.SetApartmentState(ApartmentState.MTA); th.Start(); th.Join();
            System.IO.File.WriteAllLines(System.IO.Path.Combine(Paths.Data, "contains.txt"), lines);
            return 0;
        }
        if (args.Length >= 3 && args[0] == "--record")
        {
            // Diagnose: einige Sekunden von einem Aufnahmegerät als WAV (z. B. „CABLE Output“ = genau das, was Fortnite hört)
            Paths.Sub = @"data\selftest";
            string? err = null;
            var th = new Thread(() =>
            {
                var dev = Devices.List().FirstOrDefault(d => d.Flow == EDataFlow.Capture && d.Name.Contains(args[1], StringComparison.OrdinalIgnoreCase));
                if (dev == null) { err = "Gerät nicht gefunden"; return; }
                int frames = 48000 * int.Parse(args[2]);
                var link = new Link(1, 2); var s = Source.Mic("rec", dev.Id); s.SetLinks([link]);
                if (!s.Start()) { err = s.Error; return; }
                var x = new float[frames * 2]; int got = 0; var sw = System.Diagnostics.Stopwatch.StartNew();
                while (got < frames && sw.ElapsedMilliseconds < frames / 48 + 3000)
                    if (link.Available >= 480) got += link.ReadRaw(x.AsSpan(got * 2), Math.Min(480, frames - got)); else Thread.Sleep(2);
                s.Stop();
                using var w = new System.IO.BinaryWriter(System.IO.File.Create(System.IO.Path.Combine(Paths.Data, "aufnahme.wav")));
                int bytes = got * 4;
                w.Write("RIFF"u8.ToArray()); w.Write(36 + bytes); w.Write("WAVEfmt "u8.ToArray()); w.Write(16); w.Write((short)1); w.Write((short)2);
                w.Write(48000); w.Write(48000 * 4); w.Write((short)4); w.Write((short)16); w.Write("data"u8.ToArray()); w.Write(bytes);
                for (int i = 0; i < got * 2; i++) w.Write((short)Math.Clamp(x[i] * 32767f, -32768f, 32767f));
            });
            th.SetApartmentState(ApartmentState.MTA); th.Start(); th.Join();
            if (err != null) System.IO.File.WriteAllText(System.IO.Path.Combine(Paths.Data, "aufnahme.txt"), err);
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--level")
        {
            // Diagnose: kurz mithören, was auf einem Aufnahmegerät ankommt (z. B. „CABLE Output“ = was Fortnite hört)
            Paths.Sub = @"data\selftest";
            var lines = new List<string>();
            var th = new Thread(() =>
            {
                var dev = Devices.List().FirstOrDefault(d => d.Flow == EDataFlow.Capture && d.Name.Contains(args[1], StringComparison.OrdinalIgnoreCase));
                if (dev == null) { lines.Add("Gerät nicht gefunden: " + args[1]); return; }
                var link = new Link(1, 2);
                var s = Source.Mic("lvl", dev.Id); s.SetLinks([link]);
                if (!s.Start()) { lines.Add("Öffnen fehlgeschlagen: " + s.Error); return; }
                var buf = new float[960];
                for (int sec = 0; sec < 6; sec++)
                {
                    double peak = 0, sum = 0; long n = 0; var sw = System.Diagnostics.Stopwatch.StartNew();
                    while (sw.ElapsedMilliseconds < 1000)
                    {
                        if (link.Available < 480) { Thread.Sleep(2); continue; }
                        int got = link.ReadRaw(buf, 480);
                        for (int i = 0; i < got * 2; i++) { double v = Math.Abs(buf[i]); peak = Math.Max(peak, v); sum += v * v; n++; }
                    }
                    lines.Add($"{dev.Name}  Sekunde {sec + 1}: Spitze {20 * Math.Log10(Math.Max(peak, 1e-9)):0.0} dB, RMS {10 * Math.Log10(Math.Max(sum / Math.Max(n, 1), 1e-18)):0.0} dB");
                }
                s.Stop();
            });
            th.SetApartmentState(ApartmentState.MTA); th.Start(); th.Join();
            System.IO.File.WriteAllLines(System.IO.Path.Combine(Paths.Data, "level.txt"), lines);
            return 0;
        }
        if (args.Contains("--sessions"))
        {
            // Wer spielt/nimmt gerade auf welchem Gerät (Diagnose, z. B. Discord: Klingeln vs. Gespräch)
            Paths.Sub = @"data\selftest";
            var lines = new List<string>();
            var th = new Thread(() =>
            {
                var devs = Devices.List(); var snap = Apps.Snapshot().ToDictionary(p => p.Pid);
                foreach (var s in Apps.Sessions().OrderBy(s => snap.GetValueOrDefault(s.Pid)?.Exe))
                    lines.Add($"{snap.GetValueOrDefault(s.Pid)?.Exe,-36} pid {s.Pid,6} (Eltern {snap.GetValueOrDefault(s.Pid)?.Parent,6})  {s.Flow,-7} {(s.State == 1 ? "aktiv" : "ruhig"),-6} {devs.FirstOrDefault(d => d.Id == s.DeviceId)?.Name}");
                foreach (var d in devs.Where(d => d.IsDefault || d.IsDefaultComm))
                    lines.Add($"Standard {d.Flow,-7} {(d.IsDefault ? "Standard" : "")} {(d.IsDefaultComm ? "Kommunikation" : "")}: {d.Name}");
            });
            th.SetApartmentState(ApartmentState.MTA); th.Start(); th.Join();
            System.IO.File.WriteAllLines(System.IO.Path.Combine(Paths.Data, "sessions.txt"), lines);
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--glitch")
        {
            Paths.Sub = @"data\selftest";
            var t = new EngineTest();
            var th = new Thread(() => t.GlitchHunt(int.Parse(args[1]))); th.SetApartmentState(ApartmentState.MTA); th.Start(); th.Join();
            System.IO.File.WriteAllLines(System.IO.Path.Combine(Paths.Data, "glitch.txt"), t.Lines);
            return 0;
        }
        bool full = args.Contains("--selftest"), ui = args.Contains("--uitest"), eng = args.Contains("--enginetest");
        if (full || ui || eng)
        {
            Paths.Sub = @"data\selftest";
            int bad = 0;
            if (!ui)
            {
                var t = new EngineTest();
                var th = new Thread(t.Run); th.SetApartmentState(ApartmentState.MTA); th.Start(); th.Join();
                EngineTest.Report(t);
                bad += t.Bad;
            }
            if (!eng) bad += UiTest.Run();
            return bad;
        }

        using var mutex = new Mutex(true, "SoundMerge.App.Single", out bool first);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, "SoundMerge.App.Show");
        if (!first) { show.Set(); return 0; }

        Native.SetCurrentProcessExplicitAppUserModelID("SoundMerge.App");
        System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;
        var set = Store.LoadSettings();
        var app = NewApp(set.Theme);
        app.DispatcherUnhandledException += (_, e) => { Log.Write("Oberfläche", e.Exception); e.Handled = true; (app.MainWindow as MainWindow)?.Toast("Fehler: " + e.Exception.Message); };
        using var mx = new Mixer();

        // Stil wechseln = Fenster neu bauen (alles im Code Gebaute holt sich die neuen Farben); der Mischer läuft weiter
        MainWindow Make()
        {
            var nw = new MainWindow(mx, set);
            nw.ThemeRequested += id =>
            {
                set.Theme = id; Store.Save(set);
                Themes.Apply(app, id);
                var old = (MainWindow)app.MainWindow;
                bool on = old.On; var rb = old.RestoreBounds; var state = old.WindowState;
                var fresh = Make();
                if (!rb.IsEmpty) { fresh.WindowStartupLocation = WindowStartupLocation.Manual; fresh.Left = rb.Left; fresh.Top = rb.Top; fresh.Width = rb.Width; fresh.Height = rb.Height; }
                fresh.WindowState = state == WindowState.Minimized ? WindowState.Normal : state;
                fresh.Loaded += (_, _) => { if (on) fresh.SetOn(true); };
                app.MainWindow = fresh;
                fresh.FadeIn();
                fresh.Show(); fresh.Activate();
                old.Close();
            };
            return nw;
        }
        var w = Make();
        app.MainWindow = w;
        var reg = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => app.Dispatcher.BeginInvoke(() =>
        {
            if (app.MainWindow is not { } cur) return;
            if (cur.WindowState == WindowState.Minimized) cur.WindowState = WindowState.Normal;
            cur.Activate();
        }), null, -1, false);
        w.Loaded += (_, _) => { if (set.On) w.SetOn(true); };
        int rc = app.Run(w);
        reg.Unregister(null);
        mx.Dispose();   // Umleitungen zurückstellen
        return rc;
    }

    public static Application NewApp(string theme = "standard")
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/SoundMerge;component/src/ui/theme.xaml") });
        Themes.Apply(app, theme);
        return app;
    }
}
