using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SoundMerge.Audio;

namespace SoundMerge.UI;

/// <summary>Das Brett wie auf der Skizze: links Input, Mitte Merge, rechts Output, dazwischen Leitungen mit runden Ecken.</summary>
public sealed class Board : Canvas
{
    public const double Top = 14, Pad = 34;
    public Graph Graph { get; private set; } = new();
    readonly Dictionary<string, NodeView> _views = new();
    readonly LineLayer _lines;
    readonly LineLayer _drag;
    /// <summary>Platinen-Raster im Hintergrund (nur eckige Stile).</summary>
    readonly LineLayer _grid;
    readonly List<(Edge E, Wire W, Geometry Geo)> _paths = [];
    readonly List<UIElement> _extras = [];
    readonly Dictionary<string, Brush> _color = new();
    /// <summary>Geräte ohne Leitung eingeklappt (links/rechts).</summary>
    public bool FoldIn { get; private set; } = true;
    public bool FoldOut { get; private set; } = true;
    string? _selNode, _selEdge, _hoverEdge;
    NodeView? _from, _press;
    Point _pressAt, _dragPos;
    bool _fromRight;
    /// <summary>Leitung, die gerade umgesteckt wird; _pressEnd = am Ende (Ziel) gepackt.</summary>
    Edge? _rewire, _pressEdge;
    bool _pressEnd;

    public event Action? SelectionChanged;
    public event Action<Node, Node>? ConnectRequested;
    /// <summary>Leitung umgesteckt: (Leitung, neues Von, neues Nach).</summary>
    public event Action<Edge, Node, Node>? RewireRequested;
    public event Action<string>? Message;
    public event Action<Node>? Activated;
    public event Action<Node, NodeView>? NodeMenu;
    public event Action<Edge>? EdgeMenu;
    public event Action<Node, double>? WheelGain;

    public string? SelectedNode => _selNode;
    public string? SelectedEdge => _selEdge;
    public IReadOnlyDictionary<string, NodeView> Views => _views;
    public bool Running { get; set; }
    public Func<Node, (bool Locked, string Text)> LockInfo = _ => (false, "");
    public Func<Node, string> BusSub = _ => "";
    public IReadOnlyDictionary<string, NodeStatus> Status = new Dictionary<string, NodeStatus>();

    public Board()
    {
        Background = Brushes.Transparent;   // klickbar
        Focusable = false;
        _lines = new LineLayer { IsHitTestVisible = false };
        _drag = new LineLayer { IsHitTestVisible = false };
        _grid = new LineLayer { IsHitTestVisible = false };
        Children.Add(_grid); Children.Add(_lines); Children.Add(_drag);
        SetZIndex(_grid, -1); SetZIndex(_lines, 0); SetZIndex(_drag, 5);
        SizeChanged += (_, e) => { if (e.WidthChanged) Layout(); };
    }

    public NodeView? View(string id) => _views.GetValueOrDefault(id);

    bool Conn(Node n) => Graph.Edges.Any(e => e.From == n.Id || e.To == n.Id);
    bool Free(Node n) => n.IsDevice && !Conn(n);
    bool Shown(Node n) => !n.Hidden && !(Free(n) && (n.IsInput ? FoldIn : FoldOut));
    int FreeCount(bool left) => Graph.Nodes.Count(n => !n.Hidden && Free(n) && (left ? n.IsInput : n.IsOutput));

    public void SetFold(bool? left, bool? right)
    {
        if (left is { } a) FoldIn = a;
        if (right is { } b) FoldOut = b;
        Load(Graph);
    }

    /// <summary>Gerät sichtbar machen, auch wenn es (noch) keine Leitung hat.</summary>
    public void Reveal(Node n) { if (n.IsDevice && !Conn(n)) SetFold(n.IsInput ? false : null, n.IsOutput ? false : null); }

    /// <summary>Farbe der Leitungen einer Quelle (Virtual Inputs: Akzent).</summary>
    public Brush ColorOf(string id) => _color.GetValueOrDefault(id) ?? R.B("LineStrong");

    void AssignColors()
    {
        _color.Clear();
        // jede Quelle behält ihre Farbe; neue bekommen die erste freie
        foreach (var n in Graph.Nodes.Where(n => n.IsInput && n.Color == null && Graph.Edges.Any(e => e.From == n.Id)))
        {
            var used = Graph.Nodes.Where(x => x.IsInput && x.Color != null && !x.Hidden).Select(x => x.Color!.Value % 8).ToHashSet();
            n.Color = Enumerable.Range(0, 8).FirstOrDefault(i => !used.Contains(i), Graph.Nodes.Count(x => x.Color != null) % 8);
        }
        foreach (var n in Graph.Nodes.Where(n => n.IsInput && n.Color != null)) _color[n.Id] = R.B("Src" + n.Color!.Value % 8);
        foreach (var n in Graph.Nodes.Where(n => n.Kind == NodeKind.Bus)) _color[n.Id] = R.B("Accent");
    }

    public void Load(Graph g)
    {
        Graph = g;
        AssignColors();
        foreach (var id in _views.Keys.Where(id => g.Find(id) is not { } n || !Shown(n) || !ReferenceEquals(n, _views[id].Node)).ToList())
        { Children.Remove(_views[id]); _views.Remove(id); }
        foreach (var n in g.Nodes.Where(Shown))
            if (!_views.ContainsKey(n.Id))
            {
                var v = new NodeView(n);
                _views[n.Id] = v; Children.Add(v); SetZIndex(v, 2);
                Hook(v);
            }
        if (_selNode != null && !_views.ContainsKey(_selNode)) _selNode = null;
        if (_selEdge != null && g.Edges.All(e => e.Id != _selEdge)) _selEdge = null;
        Layout();
    }

    // ---------- Anordnung ----------

    static bool SameCable(Node a, Node b)
    {
        int i = a.Name.IndexOf('('), j = b.Name.IndexOf('(');
        return a.Kind == NodeKind.Out && b.Kind == NodeKind.Out && i > 0 && j > 0 && a.Name[i..] == b.Name[j..] && a.Name.Contains("VB-Audio");
    }

    /// <summary>0 = Gerät mit Leitung, 1 = Programm, 2 = Gerät ohne Leitung (unter „… ohne Leitung“).</summary>
    int Group(Node n) => Free(n) ? 2 : n.IsDevice ? 0 : 1;

    IEnumerable<Node> Column(bool left)
    {
        var l = Graph.Nodes.Where(n => _views.ContainsKey(n.Id) && (left ? n.IsInput : n.IsOutput));
        return l.OrderBy(Group).ThenBy(n => n.Kind == NodeKind.Mic ? 0 : 1)
            .ThenBy(n => n.Kind == NodeKind.Out ? n.Name[Math.Max(0, n.Name.IndexOf('('))..] : "").ThenBy(n => n.IsDevice ? n.Name : "");
    }

    public void Layout()
    {
        double w = Math.Max(ActualWidth, 860);
        foreach (var x in _extras) Children.Remove(x);
        _extras.Clear();
        double h1 = Place(Column(true).ToList(), Pad, 0, true);
        // Output so versetzen, dass keine Zeile auf gleicher Höhe mit einer Input-Zeile liegt – sonst sähen
        // zwei Leitungen, die sich nur auf gleicher Höhe treffen, wie eine einzige aus
        var left = Column(true).ToList(); var right = Column(false).ToList();
        var ly = left.Select(n => Mid(n.Id)).ToList();
        double bestOff = 0, bestGap = -1;
        for (double off = 0; off <= 40; off += 2)
        {
            Place(right, w - Pad - NodeView.DevW, off, false);
            double gap = ly.Count == 0 || right.Count == 0 ? 0 : right.Min(n => ly.Min(y => Math.Abs(y - Mid(n.Id))));
            if (gap > bestGap + 0.5) { bestGap = gap; bestOff = off; }
        }
        double h = Math.Max(h1, Place(right, w - Pad - NodeView.DevW, bestOff, false));

        // Virtual Inputs: nahe an ihren Leitungen, aber nie auf einer durchlaufenden Leitung
        var block = Graph.Edges.Where(e => Graph.Find(e.From)?.IsInput == true && Graph.Find(e.To)?.Kind == NodeKind.Out && Vis(e))
            .Select(e => Mid(e.To)).Distinct().ToList();
        double bx = (w - NodeView.BusW) / 2, cursor = Top;
        var taken = new List<double>();
        foreach (var b in Graph.Nodes.Where(n => n.Kind == NodeKind.Bus))
        {
            var ys = Graph.Incoming(b.Id).Select(e => e.From).Concat(Graph.Outgoing(b.Id).Select(e => e.To)).Where(_views.ContainsKey).Select(Mid).ToList();
            double want = ys.Count > 0 ? ys.Average() : taken.Count > 0 ? taken.Max() + NodeView.BusH + 30 : h / 2;
            double half = NodeView.BusH / 2 + 12;
            bool Free(double y) => y - half >= Top - 12 && block.All(f => Math.Abs(f - y) > half) && taken.All(t => Math.Abs(t - y) > NodeView.BusH + 26);
            double best = want;
            for (double d = 0; d < 2000; d += 4) { if (Free(want + d)) { best = want + d; break; } if (Free(want - d)) { best = want - d; break; } }
            taken.Add(best);
            if (_views.TryGetValue(b.Id, out var v)) { SetLeft(v, bx); SetTop(v, best - NodeView.BusH / 2); }
            cursor = Math.Max(cursor, best + NodeView.BusH / 2);
        }
        Height = Math.Max(h, cursor) + 24;
        _lines.Width = _drag.Width = _grid.Width = w; _lines.Height = _drag.Height = _grid.Height = Height;
        Refresh();
        BuildPaths(w, bx);
        PaintGrid(w, Height);
        Repaint();
    }

    /// <summary>Eckige Stile: das unsichtbare Leitungs-Raster als Lötpunkte sichtbar machen (Platinen-Look).</summary>
    void PaintGrid(double w, double h)
    {
        using var dc = _grid.Open();
        if (!R.Angular) return;
        var c = ((SolidColorBrush)R.B("Line")).Color;
        var dot = new SolidColorBrush(c) { Opacity = 0.55 }; dot.Freeze();
        for (double x = Router.Grid; x < w; x += Router.Grid)
            for (double y = Router.Grid / 2; y < h; y += Router.Grid / 2)
                dc.DrawRectangle(dot, null, new Rect(x - 1, y - 1, 2, 2));
    }

    double Place(List<Node> col, double x, double off, bool left)
    {
        foreach (var old in _extras.Where(r => Math.Abs(GetLeft(r) - x) < 1).ToList()) { Children.Remove(old); _extras.Remove(old); }
        double y = Top + off;
        int free = FreeCount(left);
        bool foldDone = false;
        for (int i = 0; i < col.Count; i++)
        {
            var n = col[i];
            if (Group(n) == 2 && !foldDone) { y = FoldRow(x, y, left, free); foldDone = true; }
            else if (i > 0 && Group(col[i - 1]) == 0 && Group(n) == 1)   // Trennstrich Geräte | Programme
            {
                var r = new System.Windows.Shapes.Rectangle { Width = NodeView.DevW, Height = 2, Fill = R.B("Line"), RadiusX = 1, RadiusY = 1 };
                SetLeft(r, x); SetTop(r, y + 6); Children.Add(r); _extras.Add(r);
                y += 24;
            }
            var v = _views[n.Id];
            SetLeft(v, x); SetTop(v, y);
            bool join = i + 1 < col.Count && SameCable(n, col[i + 1]);
            y += NodeView.DevH + (join ? -1.5 : 12);
        }
        if (!foldDone && free > 0) y = FoldRow(x, y, left, free);
        return y;
    }

    /// <summary>„3 Geräte ohne Leitung“ – zum Auf- und Zuklappen.</summary>
    double FoldRow(double x, double y, bool left, int free)
    {
        bool folded = left ? FoldIn : FoldOut;
        var frame = new System.Windows.Shapes.Rectangle { RadiusX = R.Rad(10), RadiusY = R.Rad(10), Stroke = R.B("Line"), StrokeThickness = 1.5, StrokeDashArray = [3, 2.5] };
        var c = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        var ic = R.Icon(folded ? "" : "", 10, "Muted"); ic.Width = 14; ic.Margin = new Thickness(0, 1, 8, 0);
        c.Children.Add(ic); c.Children.Add(R.Text($"{free} {(free == 1 ? "Gerät" : "Geräte")} ohne Leitung", 12.5, "Muted"));
        var g = new Grid { Width = NodeView.DevW, Height = 36, Background = Brushes.Transparent, Cursor = Cursors.Hand, Focusable = true, FocusVisualStyle = R.S("Focus"), Tag = left ? "fold-in" : "fold-out" };
        g.Children.Add(frame); g.Children.Add(c);
        System.Windows.Automation.AutomationProperties.SetName(g, $"{free} {(free == 1 ? "Gerät" : "Geräte")} ohne Leitung {(folded ? "aufklappen" : "zuklappen")}");
        void Toggle() => SetFold(left ? !FoldIn : null, left ? null : !FoldOut);
        g.MouseLeftButtonDown += (_, e) => e.Handled = true;
        g.MouseLeftButtonUp += (_, e) => { Toggle(); e.Handled = true; };
        g.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { Toggle(); e.Handled = true; } };
        g.MouseEnter += (_, _) => frame.Stroke = R.B("LineStrong");
        g.MouseLeave += (_, _) => frame.Stroke = R.B("Line");
        SetLeft(g, x); SetTop(g, y); SetZIndex(g, 2); Children.Add(g); _extras.Add(g);
        return y + 36 + 12;
    }

    /// <summary>Klapp-Zeile unter dem Mauszeiger (beim Ziehen klappt sie von selbst auf).</summary>
    FrameworkElement? FoldAt(Point p) => _extras.OfType<FrameworkElement>().FirstOrDefault(f => f.Tag is string t && t.StartsWith("fold") && new Rect(GetLeft(f), GetTop(f), f.Width, f.Height).Contains(p));

    /// <summary>Texte/Zustände der Kästen neu setzen (ohne Anordnung).</summary>
    public void Refresh()
    {
        foreach (var left in new[] { true, false })
        {
            var col = Column(left).ToList();
            for (int i = 0; i < col.Count; i++)
            {
                var (lk, lt) = LockInfo(col[i]);
                _views[col[i].Id].Update(Graph, Status.GetValueOrDefault(col[i].Id), Running, lk, lt,
                    i > 0 && SameCable(col[i - 1], col[i]), i + 1 < col.Count && SameCable(col[i], col[i + 1]), "");
            }
        }
        foreach (var b in Graph.Nodes.Where(n => n.Kind == NodeKind.Bus))
            if (_views.TryGetValue(b.Id, out var v))
            {
                v.Update(Graph, Status.GetValueOrDefault(b.Id), Running, false, "", false, false, BusSub(b));
                v.SetMix(Graph.Incoming(b.Id).Select(e => (Graph.Find(e.From)!, e)).Select(x => (x.Item1.Label, ColorOf(x.Item1.Id), x.e.Mute || x.Item1.Mute)));
            }
        UpdateSelection();
    }

    bool Vis(Edge e) => _views.ContainsKey(e.From) && _views.ContainsKey(e.To);
    double Mid(string id) => GetTop(_views[id]) + _views[id].Height / 2;
    Point OutPort(NodeView v) => new(GetLeft(v) + v.Width, GetTop(v) + v.Height / 2);
    Point InPort(NodeView v) => new(GetLeft(v), GetTop(v) + v.Height / 2);

    void BuildPaths(double w, double bx)
    {
        _paths.Clear();
        // senkrechte Stücke nur zwischen den Spalten, nie in der Merge-Spalte
        var zones = new List<(double, double)> { (Pad + NodeView.DevW, bx - 22), (bx + NodeView.BusW + 22, w - Pad - NodeView.DevW) };
        var blocks = _views.Values.Select(v => (v.Node.Id, new Rect(GetLeft(v) - 6, GetTop(v) - 6, v.Width + 12, v.Height + 12))).ToList();
        var wires = Graph.Edges.Where(Vis).Select(e => new Wire { Id = e.Id, From = e.From, To = e.To, P = OutPort(_views[e.From]), Q = InPort(_views[e.To]) }).ToList();
        Router.Route(wires, zones, blocks);
        foreach (var wi in wires) _paths.Add((Graph.Edges.First(e => e.Id == wi.Id), wi, Router.Geometry(wi, R.Angular)));
    }

    /// <summary>Kreuzungen insgesamt (für den Selbsttest).</summary>
    public int Crossings => _paths.Sum(p => p.W.Crossings);

    // ---------- Zeichnen ----------

    public void Repaint()
    {
        using var dc = _lines.Open();
        // ✕ an unverbundenen Anschlüssen, wie auf der Skizze
        foreach (var v in _views.Values)
            if (v.Node.Kind != NodeKind.Bus && !v.Connected)
            {
                bool right = v.Node.IsInput;
                var p = right ? OutPort(v) : InPort(v); double s = right ? 1 : -1;
                var pen = new Pen(R.B("LineStrong"), 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                dc.DrawLine(pen, p, new(p.X + 13 * s, p.Y));
                var c = new Point(p.X + 17 * s, p.Y);
                dc.DrawLine(pen, new(c.X - 4, c.Y - 4), new(c.X + 4, c.Y + 4)); dc.DrawLine(pen, new(c.X - 4, c.Y + 4), new(c.X + 4, c.Y - 4));
            }
        var pills = new List<(Point P, Color C)>();
        var handles = new List<(Point P, Color C)>();
        Color gray = ((SolidColorBrush)R.B("LineStrong")).Color;
        foreach (var (e, wi, geo) in _paths.OrderBy(p => p.E.Id == _selEdge ? 2 : p.E.Id == _hoverEdge ? 1 : 0))
        {
            bool sel = e.Id == _selEdge, hov = e.Id == _hoverEdge;
            bool mute = e.Mute || Graph.Find(e.From)?.Mute == true || Graph.Find(e.To)?.Mute == true;
            var col = ((SolidColorBrush)ColorOf(e.From)).Color;
            // stumm = grau gepunktet; ausgewählt = heller, breiter, mit Schein (kein gestrichelter Rahmen mehr)
            if (mute) col = gray;
            if (sel) col = Lighten(col, 0.3); else if (hov) col = Lighten(col, 0.15);
            double alpha = 1;
            if (Running && !mute && !sel && !hov && _views.TryGetValue(e.From, out var v)) alpha = 0.35 + 0.65 * Math.Clamp((20 * Math.Log10(Math.Max(v.Level, 1e-4)) + 55) / 45, 0, 1);
            if (e.Id == _rewire?.Id) alpha = 0.2;
            if (sel) dc.DrawGeometry(null, new Pen(new SolidColorBrush(col) { Opacity = 0.18 }, 11) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, geo);
            else if (R.Angular && !mute) dc.DrawGeometry(null, new Pen(new SolidColorBrush(col) { Opacity = 0.16 * alpha }, 7) { LineJoin = PenLineJoin.Miter }, geo);   // Neon-Schein
            var pen = new Pen(new SolidColorBrush(col) { Opacity = alpha }, sel ? 4 : hov ? 3.4 : 2.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            if (mute) { pen.Thickness -= 0.3; pen.DashStyle = new DashStyle([0.5, 2.4], 0); pen.DashCap = PenLineCap.Round; }
            if (e.Mute && (sel || hov)) pills.Add((wi.X - (wi.P.X + Router.Fan) > 80 ? new Point((wi.P.X + Router.Fan + wi.X) / 2, wi.Ys) : PointOn(geo, 0.5), col));
            if ((sel || hov) && e.Id != _rewire?.Id) { handles.Add((Grip(wi, true), col)); handles.Add((Grip(wi, false), col)); }
            dc.DrawGeometry(null, pen, geo);
        }
        // Griffe zum Umstecken an Anfang und Ende der gewählten Leitung
        foreach (var (p, c) in handles) Dot(dc, R.B("Bg"), new Pen(new SolidColorBrush(c), 2), p, 4.5);
        // „stumm“ direkt auf der Leitung
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var (p, c) in pills)
        {
            var ft = new FormattedText("stumm", System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface((FontFamily)Application.Current.FindResource("Font"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 11, R.B("Muted"), dip);
            var r = new Rect(p.X - ft.Width / 2 - 8, p.Y - 9.5, ft.Width + 16, 19);
            dc.DrawRoundedRectangle(R.B("Bg"), new Pen(new SolidColorBrush(c), 1), r, R.Rad(9.5), R.Rad(9.5));
            dc.DrawText(ft, new Point(r.X + 8, r.Y + (19 - ft.Height) / 2));
        }
        // Anschlusspunkte; bei Quellen in deren Farbe
        foreach (var v in _views.Values)
        {
            if (v.Locked) continue;
            var k = v.Node.Kind;
            if (v.Node.IsInput || k == NodeKind.Bus)
            {
                bool src = v.Connected && Graph.Edges.Any(e => e.From == v.Node.Id);
                Dot(dc, src ? ColorOf(v.Node.Id) : R.B("Bg"), new Pen(src ? ColorOf(v.Node.Id) : k == NodeKind.Bus ? R.B("Muted") : R.B("LineStrong"), 2), OutPort(v), 5);
            }
            if (v.Node.IsOutput || k == NodeKind.Bus)
                Dot(dc, R.B("Bg"), new Pen(v.Connected || k == NodeKind.Bus ? R.B("Muted") : R.B("LineStrong"), 2), InPort(v), 5);
        }
    }

    /// <summary>Anschluss/Griff: rund, im eckigen Stil eine Raute (Lötpad).</summary>
    static void Dot(DrawingContext dc, Brush fill, Pen pen, Point p, double r)
    {
        if (!R.Angular) { dc.DrawEllipse(fill, pen, p, r, r); return; }
        var g = new StreamGeometry();
        using (var c = g.Open()) { c.BeginFigure(new(p.X, p.Y - r - 1), true, true); c.PolyLineTo([new(p.X + r + 1, p.Y), new(p.X, p.Y + r + 1), new(p.X - r - 1, p.Y)], true, true); }
        g.Freeze();
        dc.DrawGeometry(fill, pen, g);
    }

    static Point PointOn(Geometry g, double t) { PathGeometry.CreateFromGeometry(g).GetPointAtFractionLength(t, out var p, out _); return p; }
    static Color Lighten(Color c, double t) => Color.FromRgb((byte)(c.R + (255 - c.R) * t), (byte)(c.G + (255 - c.G) * t), (byte)(c.B + (255 - c.B) * t));

    /// <summary>Griff kurz hinter dem Anschluss (dort, wo die Leitung schon ihre eigene Spur hat).</summary>
    static Point Grip(Wire w, bool start) => start ? new(w.P.X + Router.Fan + 8, w.Ys) : new(w.Q.X - Router.Fan - 8, w.Ye);

    /// <summary>Linie beim Ziehen: weiche Kurve vom Anschluss zum Mauszeiger (keine Striche – die zerfielen zu Punkten).</summary>
    public static Geometry DragGeometry(Point a, Point b)
    {
        double dx = Math.Max(40, Math.Abs(b.X - a.X) / 2);
        var g = new StreamGeometry();
        using (var c = g.Open()) { c.BeginFigure(a, false, false); c.BezierTo(new(a.X + dx, a.Y), new(b.X - dx, b.Y), b, true, true); }
        g.Freeze();
        return g;
    }

    void PaintDrag()
    {
        using var dc = _drag.Open();
        if (_from == null) return;
        var p = _fromRight ? OutPort(_from) : InPort(_from);
        var (a, b) = _fromRight ? (p, _dragPos) : (_dragPos, p);
        var src = _rewire?.From ?? (_fromRight ? _from.Node.Id : null);
        var col = src != null && _color.TryGetValue(src, out var c) ? c : R.B("Select");
        dc.DrawGeometry(null, new Pen(col, 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, DragGeometry(a, b));
        dc.DrawEllipse(R.B("Bg"), new Pen(col, 2), _dragPos, 4.5, 4.5);
    }

    public void SetLevels(Dictionary<string, float> lv)
    {
        foreach (var (id, v) in _views) v.SetLevel(lv.GetValueOrDefault(id));
        if (Running) Repaint();
    }

    // ---------- Auswahl ----------

    public void SelectNode(string? id) { _selNode = id; _selEdge = null; UpdateSelection(); Repaint(); SelectionChanged?.Invoke(); }
    public void SelectEdge(string? id) { _selEdge = id; _selNode = null; UpdateSelection(); Repaint(); SelectionChanged?.Invoke(); }

    void UpdateSelection()
    {
        var e = Graph.Edges.FirstOrDefault(x => x.Id == _selEdge);
        foreach (var (id, v) in _views) v.Select(id == _selNode || (e != null && (e.From == id || e.To == id)));
    }

    public Edge? HitEdge(Point p)
    {
        // Spuren liegen 8 px auseinander: erst eng suchen, dann großzügiger
        foreach (var wd in new[] { 7.0, 13, 19 })
        {
            var pen = new Pen(Brushes.Black, wd);
            var hit = _paths.Where(x => x.Geo.StrokeContains(pen, p)).OrderByDescending(x => x.E.Id == _selEdge).Select(x => x.E).FirstOrDefault();
            if (hit != null) return hit;
        }
        return null;
    }
    public Point PathPoint(string edgeId, double t) => PointOn(_paths.First(p => p.E.Id == edgeId).Geo, t);
    public IEnumerable<Wire> Wires => _paths.Select(p => p.W);
    public Geometry PathOf(string edgeId) => _paths.First(p => p.E.Id == edgeId).Geo;

    // ---------- Maus ----------

    void Hook(NodeView v)
    {
        v.MouseLeftButtonDown += (_, e) =>
        {
            v.Focus();
            if (e.ClickCount == 2) { Activated?.Invoke(v.Node); e.Handled = true; return; }
            _press = v; _pressAt = e.GetPosition(this);
            CaptureMouse();
            e.Handled = true;
        };
        v.MouseRightButtonUp += (_, e) => { SelectNode(v.Node.Id); NodeMenu?.Invoke(v.Node, v); e.Handled = true; };
        v.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { SelectNode(v.Node.Id); e.Handled = true; } };
        v.GotKeyboardFocus += (_, _) => { if (InputManager.Current.MostRecentInputDevice is KeyboardDevice) SelectNode(v.Node.Id); };
        v.PreviewMouseWheel += (_, e) => { if (_selNode == v.Node.Id && Keyboard.Modifiers == ModifierKeys.None) { WheelGain?.Invoke(v.Node, e.Delta > 0 ? 1 : -1); e.Handled = true; } };
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        var port = PortAt(p);
        if (port != null) { _press = port; _pressAt = p; CaptureMouse(); e.Handled = true; return; }
        var hit = HitEdge(p);
        // kurz hinter einem Anschluss gepackt: Leitung umstecken (wie im Canvas von Obsidian)
        if (hit != null && GripSide(hit, p) is { } end) { _pressEdge = hit; _pressEnd = end; _pressAt = p; CaptureMouse(); e.Handled = true; return; }
        if (hit != null) SelectEdge(hit.Id); else SelectNode(null);
        e.Handled = true;
    }

    /// <summary>true = Ende (Ziel-Seite) gepackt, false = Anfang, null = Mitte der Leitung.</summary>
    bool? GripSide(Edge e, Point p)
    {
        var w = _paths.FirstOrDefault(x => x.E.Id == e.Id).W;
        if (w == null) return null;
        double dq = (p - w.Q).Length, dp = (p - w.P).Length;
        if (dq < 70 && dq <= dp) return true;
        if (dp < 70) return false;
        return null;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        var hit = HitEdge(e.GetPosition(this));
        if (hit == null) return;
        SelectEdge(hit.Id); EdgeMenu?.Invoke(hit); e.Handled = true;
    }

    NodeView? PortAt(Point p) => _views.Values.FirstOrDefault(v => !v.Locked && (
        ((v.Node.IsInput || v.Node.Kind == NodeKind.Bus) && (OutPort(v) - p).Length < 14) || ((v.Node.IsOutput || v.Node.Kind == NodeKind.Bus) && (InPort(v) - p).Length < 14)));

    NodeView? NodeAt(Point p) => _views.Values.FirstOrDefault(v => new Rect(GetLeft(v) - 16, GetTop(v) - 2, v.Width + 32, v.Height + 4).Contains(p));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_press != null && _from == null && (p - _pressAt).Length > 6 && !_press.Locked)
        {
            _from = _press;
            _fromRight = _from.Node.IsInput || (_from.Node.Kind == NodeKind.Bus && _pressAt.X > GetLeft(_from) + _from.Width / 2);
        }
        if (_pressEdge != null && _from == null && (p - _pressAt).Length > 6)
        {
            // umstecken: das andere Ende bleibt fest, gezogen wird das gepackte
            _rewire = _pressEdge;
            _fromRight = _pressEnd;
            _from = _views.GetValueOrDefault(_pressEnd ? _rewire.From : _rewire.To);
            if (_from == null) { _rewire = null; _pressEdge = null; }
            else { SelectEdge(_rewire.Id); }
        }
        if (_from != null)
        {
            _dragPos = p;
            // beim Ziehen über „… ohne Leitung“ klappen die Geräte auf
            if (FoldAt(p) is { Tag: string t } && (t == "fold-in" ? FoldIn : FoldOut)) SetFold(t == "fold-in" ? false : null, t == "fold-out" ? false : null);
            var over = NodeAt(p);
            foreach (var v in _views.Values)
            {
                if (v == _from) continue;
                var why = Why(_from, v);
                v.Opacity = why == null ? 1 : 0.4;
            }
            Cursor = over != null && over != _from && Why(_from, over) != null ? Cursors.No
                   : _rewire != null ? R.GrabClosed : over == null || over == _from ? Cursors.Cross : Cursors.Hand;
            PaintDrag();
            return;
        }
        var hEdge = HitEdge(p); var h = hEdge?.Id;
        Cursor = hEdge != null && GripSide(hEdge, p) != null ? R.GrabOpen : h != null || PortAt(p) != null ? Cursors.Hand : null;
        if (h != _hoverEdge) { _hoverEdge = h; Repaint(); }
    }

    string? Why(NodeView a, NodeView b)
    {
        var (x, y) = _fromRight ? (a.Node, b.Node) : (b.Node, a.Node);
        return _rewire != null ? WhyWithout(_rewire, x, y) : Graph.Why(x, y);
    }

    /// <summary>Regeln prüfen, als gäbe es die umzusteckende Leitung nicht.</summary>
    string? WhyWithout(Edge e, Node a, Node b)
    {
        if (a.Id == e.From && b.Id == e.To) return null;
        int i = Graph.Edges.IndexOf(e);
        if (i < 0) return Graph.Why(a, b);
        Graph.Edges.RemoveAt(i);
        try { return Graph.Why(a, b); } finally { Graph.Edges.Insert(i, e); }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        var press = _press; var from = _from; var rew = _rewire; var pe = _pressEdge;
        EndDrag();
        if (rew != null && from != null) RewireOn(rew, _fromRight, NodeAt(e.GetPosition(this)));
        else if (from != null) DropOn(from, _fromRight, NodeAt(e.GetPosition(this)));
        else if (pe != null) SelectEdge(pe.Id);
        else if (press != null) SelectNode(press.Node.Id);
    }

    /// <summary>Umgesteckte Leitung loslassen. fromRight = das Ende (Ziel) wurde gezogen.</summary>
    public void RewireOn(Edge e, bool fromRight, NodeView? to)
    {
        if (to == null) return;   // ins Leere: bleibt, wie sie war
        var fixedNode = Graph.Find(fromRight ? e.From : e.To);
        if (fixedNode == null || to.Node == fixedNode) return;
        var (a, b) = fromRight ? (fixedNode, to.Node) : (to.Node, fixedNode);
        if (a.Id == e.From && b.Id == e.To) return;
        if (WhyWithout(e, a, b) is { } why) Message?.Invoke(why); else RewireRequested?.Invoke(e, a, b);
    }

    /// <summary>Leitung loslassen (auch vom Selbsttest benutzt).</summary>
    public void DropOn(NodeView from, bool fromRight, NodeView? to)
    {
        if (to == null || to == from) return;
        var (a, b) = fromRight ? (from.Node, to.Node) : (to.Node, from.Node);
        if (Graph.Why(a, b) is { } why) Message?.Invoke(why); else ConnectRequested?.Invoke(a, b);
    }

    void EndDrag()
    {
        bool rew = _rewire != null;
        _press = null; _from = null; _rewire = null; _pressEdge = null;
        foreach (var v in _views.Values) v.Opacity = 1;
        Cursor = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        PaintDrag();
        if (rew) Repaint();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (_press == null && _from == null && _pressEdge == null) return;
        bool rew = _rewire != null;
        _press = null; _from = null; _rewire = null; _pressEdge = null;
        foreach (var v in _views.Values) v.Opacity = 1;
        PaintDrag();
        if (rew) Repaint();
    }
    protected override void OnMouseLeave(MouseEventArgs e) { if (_hoverEdge != null) { _hoverEdge = null; Repaint(); } }
}

/// <summary>Zeichenfläche, die bei Bedarf komplett neu bemalt wird.</summary>
public sealed class LineLayer : FrameworkElement
{
    readonly DrawingVisual _v = new();
    public LineLayer() { AddVisualChild(_v); }
    public DrawingContext Open() => _v.RenderOpen();
    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int i) => _v;
}
