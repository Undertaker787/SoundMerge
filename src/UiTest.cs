using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SoundMerge.Audio;
using SoundMerge.UI;

namespace SoundMerge;

/// <summary>Oberflächen-Selbsttest: Fenster außerhalb des Bildschirms, ohne Fokus, ohne Umleitung, ohne Ton auf echten Geräten.</summary>
public static class UiTest
{
    static readonly List<string> Lines = [];
    static int _bad, _ok;

    static void Check(string n, bool ok, string d = "") { if (ok) _ok++; else _bad++; Lines.Add($"{(ok ? "OK  " : "FEHL")}  {n}{(d.Length > 0 ? "  – " + d : "")}"); }

    static void Pump(int ms = 60)
    {
        var f = new DispatcherFrame();
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) => { t.Stop(); f.Continue = false; };
        t.Start();
        Dispatcher.PushFrame(f);
    }

    static IEnumerable<DependencyObject> Descendants(DependencyObject d)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            yield return c;
            foreach (var x in Descendants(c)) yield return x;
        }
    }

    static void Shot(MainWindow w, string name)
    {
        Pump();
        var el = w.RootElement;
        var bmp = new RenderTargetBitmap((int)el.ActualWidth, (int)el.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(el);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(Path.Combine(Paths.Data, name + ".png")); enc.Save(fs);
    }

    public static int Run()
    {
        try { foreach (var f in Directory.GetFiles(Path.Combine(Paths.Data, "profiles"))) File.Delete(f); } catch { }
        var app = Program.NewApp();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, e) => { Check("Ausnahme", false, e.Exception.ToString()); e.Handled = true; };
        try { Body(); } catch (Exception ex) { Check("Oberfläche", false, ex.ToString()); }
        File.WriteAllText(Path.Combine(Paths.Data, "ui.txt"), string.Join("\r\n", Lines) + $"\r\n\r\n{_ok} ok, {_bad} Fehler\r\n");
        return _bad;
    }

    static void Body()
    {
        using var mx = new Mixer { AllowRouting = false };
        var w = new MainWindow(mx, new Settings()) { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, Width = 1220, Height = 900 };
        w.Show(); Pump(200);
        var b = w.Board;
        Check("Aus beim ersten Start", !w.On);
        Check("Skizze aufgebaut", w.Graph.Edges.Count == 8, w.Graph.Edges.Count + " Leitungen");
        Shot(w, "01-start");

        Node By(NodeKind k, string label) => w.Graph.Nodes.First(n => n.Kind == k && n.Label == label);
        Edge Wire(Node a, Node c) => w.Graph.Edges.First(e => e.From == a.Id && e.To == c.Id);

        // Kästen überdecken sich nicht, keine Leitung läuft durch einen fremden Kasten
        bool Clean(out string why)
        {
            why = "";
            var rs = b.Views.Values.Select(v => (v, R: new Rect(System.Windows.Controls.Canvas.GetLeft(v), System.Windows.Controls.Canvas.GetTop(v), v.Width, v.Height))).ToList();
            for (int i = 0; i < rs.Count; i++)
                for (int k = i + 1; k < rs.Count; k++)
                {
                    var x = Rect.Intersect(rs[i].R, rs[k].R);
                    if (!x.IsEmpty && x.Height > 3 && x.Width > 3) { why = $"{rs[i].v.Node.Label} / {rs[k].v.Node.Label}"; return false; }
                }
            foreach (var e in w.Graph.Edges.Where(e => b.Views.ContainsKey(e.From) && b.Views.ContainsKey(e.To)))
                for (double t = 0.02; t < 0.98; t += 0.02)
                {
                    var p = b.PathPoint(e.Id, t);
                    foreach (var (v, r) in rs)
                        if (v.Node.Id != e.From && v.Node.Id != e.To && r.Contains(p)) { why = $"Leitung läuft durch {v.Node.Label}"; return false; }
                }
            return true;
        }
        Check("Prüfpunkte liegen auf den Leitungen", w.Graph.Edges.All(e => b.PathPoint(e.Id, 0.5).X > 250));
        Check("Geräte ohne Leitung eingeklappt", b.FoldIn && b.FoldOut && b.View(w.Graph.Nodes.First(n => n.Kind == NodeKind.Out && n.Name.StartsWith("CABLE Input")).Id) == null);

        // Raster: keine zwei Leitungen auf demselben Stück (außer direkt am gemeinsamen Anschluss)
        bool Apart(out string why)
        {
            why = "";
            var pen = new Pen(Brushes.Black, 3);
            var es = w.Graph.Edges.Where(e => b.Views.ContainsKey(e.From) && b.Views.ContainsKey(e.To)).ToList();
            foreach (var a in es)
            {
                Point s = b.PathPoint(a.Id, 0), z = b.PathPoint(a.Id, 1);
                // Kreuzen ist erlaubt (auch schräg: wenige Pixel), gemeinsames Stück nicht (ab 8 px am Stück).
                // In Pixeln messen, nicht in Proben – bei kurzen Leitungen liegen die Proben sonst unter 1 px auseinander.
                double len = 0; var q = s;
                for (double t = 0.01; t <= 1.0001; t += 0.01) { var r = b.PathPoint(a.Id, Math.Min(t, 1)); len += (r - q).Length; q = r; }
                double step = 1 / Math.Max(len, 1);
                foreach (var o in es.Where(o => o != a))
                {
                    double run = 0;
                    for (double t = step; t < 1; t += step)
                    {
                        var p = b.PathPoint(a.Id, t);
                        bool on = (p - s).Length > 30 && (p - z).Length > 30 && b.PathOf(o.Id).StrokeContains(pen, p);
                        run = on ? run + 1 : 0;
                        if (run >= 8) { why = $"{w.Graph.Find(a.From)!.Label}→{w.Graph.Find(a.To)!.Label} / {w.Graph.Find(o.From)!.Label}→{w.Graph.Find(o.To)!.Label} bei {p.X:0},{p.Y:0}"; return false; }
                    }
                }
            }
            return true;
        }
        Check("Leitungen teilen sich kein Stück", Apart(out var whyA), whyA);
        // Fall aus dem Alltag (Fenster 960 px, Soundbar dazugesteckt): zwischen Input-Spalte und Virtual Input passt nur eine
        // Rasterlinie, drei senkrechte Stücke müssen trotzdem nebeneinander – früher lag Spotify→VI genau unter Mic→VI
        {
            Rect Box(double x, double y, double wd = 236, double ht = 55) => new(x - 6, y - 6, wd + 12, ht + 12);
            var ws = new List<SoundMerge.UI.Wire>
            {
                new() { Id = "Mic→VI", From = "mic", To = "vi", P = new(272, 140), Q = new(360, 320) },
                new() { Id = "Spotify→VI", From = "spo", To = "vi", P = new(272, 232), Q = new(360, 320) },
                new() { Id = "Spotify→Soundbar", From = "spo", To = "bar", P = new(272, 232), Q = new(688, 248) },
                new() { Id = "Fortnite→Headset", From = "fn", To = "head", P = new(272, 435), Q = new(688, 180) },
                new() { Id = "VI→Discord", From = "vi", To = "dc", P = new(599, 320), Q = new(688, 340) },
                new() { Id = "VI→Fortnite", From = "vi", To = "fnt", P = new(599, 320), Q = new(688, 408) },
            };
            var blocks = new List<(string, Rect)> { ("mic", Box(35, 113)), ("spo", Box(35, 205)), ("dj", Box(35, 273)), ("op", Box(35, 341)), ("fn", Box(35, 409)),
                ("vi", Box(362, 265, 236, 112)), ("head", Box(690, 153)), ("bar", Box(690, 221)), ("dc", Box(690, 313)), ("fnt", Box(690, 381)) };
            SoundMerge.UI.Router.Route(ws, [(270, 340), (619, 690)], blocks);
            var ov = SoundMerge.UI.Router.Overlap(ws);
            Check("enge Spalte: Leitungen liegen nebeneinander", ov == null, ov ?? string.Join(", ", ws.Select(x => $"{x.Id} x={x.X:0}")));
        }
        Lines.Add($"INFO  Kreuzungen: {b.Crossings}");
        foreach (var (sw, sh) in new[] { (960, 560), (1220, 900), (1920, 1080) })
        {
            w.Width = sw; w.Height = sh; Pump(120);
            Check($"Anordnung sauber bei {sw} px", Clean(out var why), why);
            bool apart = Apart(out var whyB);
            Check($"kein gemeinsames Stück bei {sw} px", apart, whyB);
            if (!apart) foreach (var x in b.Wires) Lines.Add($"INFO    {w.Graph.Find(x.From)!.Label}→{w.Graph.Find(x.To)!.Label}: P {x.P.X:0},{x.P.Y:0} Q {x.Q.X:0},{x.Q.Y:0} Ys {x.Ys:0} Ye {x.Ye:0} X {x.X:0}");
            Shot(w, $"02-breite-{sw}");
        }
        w.Width = 1220; w.Height = 900; Pump(120);

        // Leitung wie auf der Skizze auswählen: Spotify → Soundbar
        var e1 = Wire(By(NodeKind.App, "Spotify"), By(NodeKind.Out, "Soundbar"));
        var pp = b.PathPoint(e1.Id, 0.8); var he = b.HitEdge(pp);
        Check("Leitung anklickbar", he?.Id == e1.Id, $"Punkt {pp.X:0},{pp.Y:0} → {(he == null ? "nichts" : w.Graph.Find(he.From)!.Label + " → " + w.Graph.Find(he.To)!.Label)}");
        Check("jede Leitung am Ende anklickbar", w.Graph.Edges.All(x => b.HitEdge(b.PathPoint(x.Id, 0.5)) != null));
        // keine Zeile links auf gleicher Höhe wie eine rechts
        double Y(Node n) => System.Windows.Controls.Canvas.GetTop(b.View(n.Id)!) + b.View(n.Id)!.Height / 2;
        var lft = w.Graph.Nodes.Where(n => n.IsInput && b.View(n.Id) != null).Select(Y).ToList();
        double gap = w.Graph.Nodes.Where(n => n.IsOutput && b.View(n.Id) != null).Min(n => lft.Min(y => Math.Abs(y - Y(n))));
        Check("Zeilen links/rechts versetzt", gap > 8, $"kleinster Abstand {gap:0} px");
        b.SelectEdge(e1.Id); Pump();
        Shot(w, "03-leitung-gewaehlt");

        int before = w.Graph.Edges.Count;
        b.DropOn(b.View(By(NodeKind.Mic, "Mic").Id)!, true, b.View(By(NodeKind.Out, "Headset").Id)); Pump();
        Check("Verbinden per Ziehen", w.Graph.Edges.Count == before + 1);
        b.DropOn(b.View(By(NodeKind.Out, "Headset").Id)!, false, b.View(By(NodeKind.Mic, "Mic").Id)); Pump();
        Check("doppelte Leitung abgelehnt", w.Graph.Edges.Count == before + 1);
        Shot(w, "04-hinweis");
        w.Undo(); Pump();
        Check("Rückgängig", w.Graph.Edges.Count == before);
        w.Redo(); Pump();
        Check("Wiederholen", w.Graph.Edges.Count == before + 1);
        w.Undo(); Pump();
        b.DropOn(b.View(By(NodeKind.Mic, "Mic").Id)!, true, b.View(By(NodeKind.Target, "Discord").Id)); Pump();
        Check("Mic → Discord direkt abgelehnt", w.Graph.Edges.Count == before);
        var cable = w.Graph.Nodes.First(n => n.Kind == NodeKind.Out && n.Name.StartsWith("CABLE Input"));
        b.SetFold(false, false); Pump();
        string whyF = "";
        Check("aufgeklappt: Geräte ohne Leitung sichtbar", b.View(cable.Id) != null && Clean(out whyF), whyF);
        Check("Kabel hinter Virtual Input gesperrt", b.View(cable.Id)!.Locked && w.Graph.Why(By(NodeKind.Mic, "Mic"), cable) != null);
        Shot(w, "04b-aufgeklappt");
        b.SetFold(true, true); Pump();

        b.SelectNode(w.Graph.Nodes.First(n => n.Kind == NodeKind.Bus).Id); Shot(w, "05-virtual-input");
        b.SelectNode(By(NodeKind.Mic, "Mic").Id); Shot(w, "06-mic");

        w.PickApp(NodeKind.App, null); Pump(1500);
        Check("Programmauswahl offen", w.DialogOpen);
        Shot(w, "07-programm");
        w.CloseDialog();
        Check("DJ Pro, Opera, Fortnite da", By(NodeKind.App, "DJ Pro").Key == "djayapp.exe" && By(NodeKind.App, "Opera").Key == "opera.exe" && Wire(w.Graph.Nodes.First(n => n.Kind == NodeKind.Bus), By(NodeKind.Target, "Fortnite")) != null);
        Check("Opera-Leitung anfangs stumm", Wire(By(NodeKind.App, "Opera"), w.Graph.Nodes.First(n => n.Kind == NodeKind.Bus)).Mute);

        var p2 = Store.Load(w.Graph.Name);
        Check("Profil automatisch gespeichert", p2 != null && p2.Edges.Count == w.Graph.Edges.Count);

        for (int i = 0; i < 2; i++) w.Graph.Nodes.Add(new Node { Kind = NodeKind.Bus, Name = "Virtual Input " + (i + 2) });
        var b2 = w.Graph.Nodes.Last();
        w.Graph.Edges.Add(new Edge { From = By(NodeKind.Loop, "Soundbar").Id, To = b2.Id });
        w.Graph.Edges.Add(new Edge { From = b2.Id, To = By(NodeKind.Out, "Headset").Id });
        w.Commit(); Pump(150);
        Check("drei Virtual Inputs überdecken nichts", Clean(out var why3), why3);
        Shot(w, "08-drei-virtual-inputs");
        w.Undo();

        // Umstecken: Ende bzw. Anfang einer Leitung packen und woanders ablegen
        var dj = Wire(By(NodeKind.App, "DJ Pro"), By(NodeKind.Out, "Headset"));
        string djId = dj.Id; int cnt = w.Graph.Edges.Count;
        b.RewireOn(dj, true, b.View(By(NodeKind.Out, "Soundbar").Id)); Pump();
        var dj2 = w.Graph.Edges.FirstOrDefault(x => x.Id == djId);
        Check("Ende umstecken", dj2 != null && dj2.To == By(NodeKind.Out, "Soundbar").Id && w.Graph.Edges.Count == cnt);
        b.RewireOn(dj2!, false, b.View(By(NodeKind.Mic, "Mic").Id)); Pump();
        dj2 = w.Graph.Edges.FirstOrDefault(x => x.Id == djId);
        Check("Anfang umstecken", dj2 != null && dj2.From == By(NodeKind.Mic, "Mic").Id);
        var sp = Wire(By(NodeKind.App, "Spotify"), By(NodeKind.Out, "Soundbar"));
        b.RewireOn(sp, true, b.View(By(NodeKind.Out, "Headset").Id)); Pump();
        Check("Umstecken auf vorhandene Leitung abgelehnt", sp.To == By(NodeKind.Out, "Soundbar").Id);
        w.Undo(); w.Undo(); Pump();
        Check("Umstecken rückgängig", Wire(By(NodeKind.App, "DJ Pro"), By(NodeKind.Out, "Headset")).Id == djId);
        var dg = Board.DragGeometry(new Point(300, 200), new Point(300, 200)).Bounds;
        var dg2 = Board.DragGeometry(new Point(300, 200), new Point(900, 200)).Bounds;
        Check("Ziehen-Linie ohne ungültige Punkte", !double.IsNaN(dg.X) && !double.IsNaN(dg2.Width) && dg2.Width > 590);

        // Leiste unten: nur Nötiges, Entfernen rot und nur durch Halten
        b.SelectNode(By(NodeKind.App, "Spotify").Id); Pump();
        var btns = Descendants(w.RootElement).OfType<System.Windows.Controls.Button>().Where(x => x.IsVisible).Select(x => x.Content as string ?? "").ToList();
        Check("Programm-Leiste ohne doppelte Knöpfe", !btns.Contains("Programm …") && !btns.Contains("Verbinden …"), string.Join(", ", btns.Where(s => s.Length > 0)));
        var hold = Descendants(w.RootElement).OfType<HoldButton>().FirstOrDefault(x => x.IsVisible);
        Check("Entfernen ist ein Halte-Knopf", hold != null);
        var sliders = Descendants(w.RootElement).OfType<System.Windows.Controls.Slider>().Where(x => x.IsVisible).ToList();
        Check("Regler: Klick irgendwo + Weiterziehen", sliders.Count > 0 && sliders.All(x => x.Tag as string == "drag-anywhere"));
        var spot = By(NodeKind.App, "Spotify");
        int spotEdges = w.Graph.Edges.Count(x => x.From == spot.Id || x.To == spot.Id);
        Check("Leiste zeigt nur Spotifys Verbindungen, je mit Regler", sliders.Count == 1 + spotEdges, $"{sliders.Count} Regler, {spotEdges} Verbindungen");
        var toVi = sliders.FirstOrDefault(x => System.Windows.Automation.AutomationProperties.GetName(x) == "Lautstärke Spotify nach Virtual Input");
        var viEdge = Wire(spot, w.Graph.Nodes.First(n => n.Kind == NodeKind.Bus));
        if (toVi != null) toVi.Value = 6;
        Check("Spotify nur fürs Virtual Input lauter", viEdge.GainDb == 6 && spot.GainDb == 0 && Wire(spot, By(NodeKind.Out, "Headset")).GainDb == 0, $"Leitung {viEdge.GainDb} dB");
        Shot(w, "04c-programm-leiste");
        if (toVi != null) toVi.Value = 0;
        var hsE = Wire(spot, By(NodeKind.Out, "Headset")); var sbE = Wire(spot, By(NodeKind.Out, "Soundbar"));
        bool hsNative = w.Graph.IsNative(hsE) || w.Graph.IsNative(sbE);
        var firstOut = w.Graph.NativeOf(spot.Id)!; firstOut.Mute = true;
        var nowNative = w.Graph.NativeOf(spot.Id);
        Check("Direktleitung ist die erste nicht stumme", hsNative && nowNative != null && nowNative != firstOut && !nowNative.Mute);
        firstOut.Mute = false;
        Check("Greif-Hand als Mauszeiger geladen", R.GrabOpen != System.Windows.Input.Cursors.Hand && R.GrabClosed != System.Windows.Input.Cursors.SizeAll);
        int ec = w.Graph.Edges.Count;
        b.SelectEdge(Wire(By(NodeKind.App, "Spotify"), By(NodeKind.Out, "Soundbar")).Id); Pump();
        Shot(w, "04d-leitung-gewaehlt");
        Descendants(w.RootElement).OfType<HoldButton>().First(x => x.IsVisible).ConfirmNow(); Pump();
        Check("Halten entfernt die Leitung", w.Graph.Edges.Count == ec - 1);
        w.Undo(); Pump();

        // Tabelle als zweite Ansicht
        w.SetView("table"); Pump(150);
        Check("Tabelle sichtbar, Brett aus", w.Table.IsVisible && !b.IsVisible);
        var cells = Descendants(w.Table).OfType<System.Windows.Controls.Button>().Count(x => System.Windows.Automation.AutomationProperties.GetName(x).Contains(" nach "));
        int nr = TableView.RowsOf(w.Graph).Count(), nc = w.Table.ColsOf(w.Graph).Count();
        Check("ein Feld je Verbindung", cells == nr * nc, $"{cells} Felder, {nr}×{nc}");
        Shot(w, "10-tabelle");
        var mic = By(NodeKind.Mic, "Mic"); var hs = By(NodeKind.Out, "Headset");
        int n0 = w.Graph.Edges.Count;
        w.CycleEdge(mic, hs); Pump();
        bool on1 = w.Graph.Edges.Count == n0 + 1 && !Wire(mic, hs).Mute;
        w.CycleEdge(mic, hs); Pump();
        bool mute1 = Wire(mic, hs).Mute;
        w.CycleEdge(mic, hs); Pump();
        Check("Feld: an → stumm → aus", on1 && mute1 && w.Graph.Edges.Count == n0);
        var lockBtn = Descendants(w.Table).OfType<System.Windows.Controls.Button>().FirstOrDefault(x => System.Windows.Automation.AutomationProperties.GetName(x) == "Mic nach Discord: geht nicht");
        Check("Mic → Discord in der Tabelle gesperrt", lockBtn is { IsEnabled: false });
        w.SetView("board"); Pump(150);
        Check("zurück zum Brett", b.IsVisible && !w.Table.IsVisible);

        // Betrieb: nur Testtöne auf das virtuelle Kabel; echte Geräte werden nicht geöffnet
        bool busy = Apps.Sessions().Any(s => s.State == 1 && mx.CurrentDevices.Any(d => d.Id == s.DeviceId && Devices.IsVirtualCable(d)));
        if (busy) Lines.Add("ÜBERSPRUNGEN  Betrieb: Kabel wird gerade benutzt");
        else
        {
            mx.SourceOverride = n => n.Kind == NodeKind.Mic ? Source.Tone(n.Id, 300, 0.25f) : Source.Tone(n.Id, 900, 0.06f);
            w.Graph.Edges.RemoveAll(e => w.Graph.Find(e.To)!.Kind == NodeKind.Out);
            w.Commit();
            w.SetOn(true); mx.Flush(); Pump(1200);
            Check("Pegel sichtbar", b.View(By(NodeKind.Mic, "Mic").Id)!.Level > 0.1 && b.View(w.Graph.Nodes.First(n => n.Kind == NodeKind.Bus).Id)!.Level > 0.1);
            Shot(w, "09-laeuft");
            w.SetOn(false); mx.Flush(); Pump();
            Check("Stoppen", !w.On && mx.Status.Count == 0);
        }
        // Stile: eckig (Neon Rot, Neon Gelb/Blau) – je ein eigenes Fenster wie beim Umschalten in der App
        foreach (var (id, accent) in new[] { ("neon-rot", "#FFFF2A44"), ("neon-gelb", "#FFFCEE0A") })
        {
            Themes.Apply(Application.Current, id);
            var tw = new MainWindow(mx, new Settings { Theme = id }) { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, Width = 1220, Height = 900 };
            tw.Show(); Pump(250);
            tw.Board.SelectNode(tw.Graph.Nodes.First(n => n.Kind == NodeKind.App && n.Label == "Spotify").Id); Pump();
            Check($"Stil {id}: eckig, eigene Farben", R.Angular && ((SolidColorBrush)R.B("Accent")).Color.ToString() == accent, ((SolidColorBrush)R.B("Accent")).Color.ToString());
            Shot(tw, $"11-{id}");
            tw.SetView("table"); Pump(150); Shot(tw, $"12-{id}-tabelle"); tw.SetView("board");
            tw.Close();
        }
        // Umschalten im laufenden Fenster: dasselbe Fenster, neue Oberfläche, Bedienung geht weiter
        var root0 = w.RootElement; var board0 = w.Board;
        Themes.Apply(Application.Current, "neon-gelb"); w.Restyle(); Pump(250);
        w.Board.SelectNode(w.Graph.Nodes.First(n => n.Kind == NodeKind.App && n.Label == "Spotify").Id); Pump();
        Check("Stilwechsel im selben Fenster", w.IsVisible && w.RootElement != root0 && w.Board != board0 && w.Board.IsLoaded && R.Angular
            && w.Board.SelectedNode != null && w.RootElement.Opacity >= 0);
        Shot(w, "13-umgeschaltet");
        Themes.Apply(Application.Current, "standard"); w.Restyle(); Pump(250);
        Check("zurück zum Standard-Stil", !R.Angular && w.IsVisible);
        w.Close();
    }
}
