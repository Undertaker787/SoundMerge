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
