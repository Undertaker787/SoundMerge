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
    readonly List<(Edge E, List<Point> Pts, Geometry Geo)> _paths = [];
    readonly List<UIElement> _extras = [];
    string? _selNode, _selEdge, _hoverEdge;
    NodeView? _from, _press;
    Point _pressAt, _dragPos;
    Geometry? _outlineOf, _outline;
    bool _fromRight;

    public event Action? SelectionChanged;
    public event Action<Node, Node>? ConnectRequested;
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
        Children.Add(_lines); Children.Add(_drag);
        SetZIndex(_lines, 0); SetZIndex(_drag, 5);
        SizeChanged += (_, e) => { if (e.WidthChanged) Layout(); };
    }

    public NodeView? View(string id) => _views.GetValueOrDefault(id);

    public void Load(Graph g)
    {
        Graph = g;
        foreach (var id in _views.Keys.Where(id => g.Find(id) is not { Hidden: false } n || !ReferenceEquals(n, _views[id].Node)).ToList())
        { Children.Remove(_views[id]); _views.Remove(id); }
        foreach (var n in g.Nodes.Where(n => !n.Hidden))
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

    IEnumerable<Node> Column(bool left)
    {
        var l = Graph.Nodes.Where(n => !n.Hidden && (left ? n.IsInput : n.IsOutput));
        return l.OrderBy(n => n.IsDevice ? 0 : 1).ThenBy(n => n.Kind == NodeKind.Mic ? 0 : 1)
            .ThenBy(n => n.Kind == NodeKind.Out ? n.Name[Math.Max(0, n.Name.IndexOf('('))..] : "").ThenBy(n => n.IsDevice ? n.Name : "");
    }

    public void Layout()
    {
        double w = Math.Max(ActualWidth, 860);
        foreach (var x in _extras) Children.Remove(x);
        _extras.Clear();
        double h1 = Place(Column(true).ToList(), Pad, 0);
        // Output so versetzen, dass keine Zeile auf gleicher Höhe mit einer Input-Zeile liegt – sonst sähen
        // zwei Leitungen, die sich nur auf gleicher Höhe treffen, wie eine einzige aus
        var left = Column(true).ToList(); var right = Column(false).ToList();
        var ly = left.Select(n => Mid(n.Id)).ToList();
        double bestOff = 0, bestGap = -1;
        for (double off = 0; off <= 40; off += 2)
        {
            Place(right, w - Pad - NodeView.DevW, off);
            double gap = ly.Count == 0 || right.Count == 0 ? 0 : right.Min(n => ly.Min(y => Math.Abs(y - Mid(n.Id))));
            if (gap > bestGap + 0.5) { bestGap = gap; bestOff = off; }
        }
        double h = Math.Max(h1, Place(right, w - Pad - NodeView.DevW, bestOff));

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
        _lines.Width = _drag.Width = w; _lines.Height = _drag.Height = Height;
        Refresh();
        BuildPaths(w, bx);
        Repaint();
    }

    double Place(List<Node> col, double x, double off)
    {
        foreach (var old in _extras.Where(r => Math.Abs(GetLeft(r) - x) < 1).ToList()) { Children.Remove(old); _extras.Remove(old); }
        double y = Top + off;
        for (int i = 0; i < col.Count; i++)
        {
            var n = col[i];
            if (i > 0 && col[i - 1].IsDevice != n.IsDevice)   // Trennstrich Geräte | Programme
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
        return y;
    }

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
            if (_views.TryGetValue(b.Id, out var v)) v.Update(Graph, Status.GetValueOrDefault(b.Id), Running, false, "", false, false, BusSub(b));
        UpdateSelection();
    }

    bool Vis(Edge e) => _views.ContainsKey(e.From) && _views.ContainsKey(e.To);
    double Mid(string id) => GetTop(_views[id]) + _views[id].Height / 2;
    Point OutPort(NodeView v) => new(GetLeft(v) + v.Width, GetTop(v) + v.Height / 2);
    Point InPort(NodeView v) => new(GetLeft(v), GetTop(v) + v.Height / 2);

    void BuildPaths(double w, double bx)
    {
        _paths.Clear();
        double a0 = Pad + NodeView.DevW + 12, a1 = bx - 10, b0 = bx + NodeView.BusW + 10, b1 = w - Pad - NodeView.DevW - 12;
        // je Quelle eine Spur → gemeinsamer Stamm, der sich verzweigt
        var srcA = Graph.Edges.Where(Vis).Select(e => e.From).Where(id => Graph.Find(id)!.IsInput).Distinct().OrderByDescending(Mid).ToList();
        var srcB = Graph.Edges.Where(Vis).Select(e => e.From).Where(id => Graph.Find(id)!.Kind == NodeKind.Bus).Distinct().OrderByDescending(Mid).ToList();
        double Lane(List<string> l, string id, double lo, double hi) => lo + (hi - lo) * (l.IndexOf(id) + 1) / (l.Count + 1);
        foreach (var e in Graph.Edges.Where(Vis))
        {
            var p = OutPort(_views[e.From]); var q = InPort(_views[e.To]);
            bool fromBus = Graph.Find(e.From)!.Kind == NodeKind.Bus;
            double lx = fromBus ? Lane(srcB, e.From, b0, b1) : Lane(srcA, e.From, a0, a1);
            List<Point> pts = Math.Abs(p.Y - q.Y) < 0.5 ? [p, q] : [p, new(lx, p.Y), new(lx, q.Y), q];
            _paths.Add((e, pts, Round(pts)));
        }
    }

    static Geometry Round(List<Point> pts, double rad = 16)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(pts[0], false, false);
            for (int i = 1; i < pts.Count; i++)
            {
                if (i + 1 == pts.Count) { c.LineTo(pts[i], true, true); break; }
                Vector v1 = pts[i - 1] - pts[i], v2 = pts[i + 1] - pts[i];
                double r = Math.Min(rad, Math.Min(v1.Length, v2.Length) / 2);
                v1.Normalize(); v2.Normalize();
                c.LineTo(pts[i] + v1 * r, true, true);
                c.QuadraticBezierTo(pts[i], pts[i] + v2 * r, true, true);
            }
        }
        g.Freeze();
        return g;
    }

    // ---------- Zeichnen ----------

    static Color Mix(Color a, Color b, double t) => Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    public void Repaint()
    {
        using var dc = _lines.Open();
        Color quiet = ((SolidColorBrush)R.B("LineStrong")).Color, loud = ((SolidColorBrush)R.B("Accent")).Color, txt = ((SolidColorBrush)R.B("Muted")).Color;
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
        foreach (var (e, pts, geo) in _paths.OrderBy(p => p.E.Id == _selEdge ? 1 : 0))
        {
            bool sel = e.Id == _selEdge, hov = e.Id == _hoverEdge;
            bool mute = e.Mute || Graph.Find(e.From)?.Mute == true || Graph.Find(e.To)?.Mute == true;
            double lv = 0;
            if (Running && !mute && _views.TryGetValue(e.From, out var v)) lv = Math.Clamp((20 * Math.Log10(Math.Max(v.Level, 1e-4)) + 55) / 45, 0, 1);
            var col = mute ? quiet : Mix(hov ? txt : quiet, loud, lv);
            var pen = new Pen(new SolidColorBrush(col), hov || sel ? 4.5 : 3.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            if (mute) { pen.Thickness = 2.5; pen.DashStyle = new DashStyle([0.5, 3], 0); }
            if (sel)
            {
                if (!ReferenceEquals(_outlineOf, geo))   // teuer, daher nur einmal je Verlauf
                {
                    _outlineOf = geo;
                    _outline = geo.GetWidenedPathGeometry(new Pen(Brushes.White, 15) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat }).GetOutlinedPathGeometry();
                    _outline.Freeze();
                }
                dc.DrawGeometry(null, new Pen(R.B("Select"), 2) { DashStyle = new DashStyle([3, 2.5], 0) }, _outline);
            }
            dc.DrawGeometry(null, pen, geo);
        }
        // Anschlusspunkte
        foreach (var v in _views.Values)
        {
            if (v.Locked) continue;
            var k = v.Node.Kind;
            void Dot(Point p) { dc.DrawEllipse(R.B("Bg"), new Pen(v.Connected || k == NodeKind.Bus ? R.B("Muted") : R.B("LineStrong"), 2), p, 5, 5); }
            if (v.Node.IsInput || k == NodeKind.Bus) Dot(OutPort(v));
            if (v.Node.IsOutput || k == NodeKind.Bus) Dot(InPort(v));
        }
    }

    void PaintDrag()
    {
        using var dc = _drag.Open();
        if (_from == null) return;
        var p = _fromRight ? OutPort(_from) : InPort(_from);
        double lx = (p.X + _dragPos.X) / 2;
        var geo = Round([p, new(lx, p.Y), new(lx, _dragPos.Y), _dragPos]);
        dc.DrawGeometry(null, new Pen(R.B("Select"), 3.5) { DashStyle = new DashStyle([2.5, 2], 0), StartLineCap = PenLineCap.Round }, geo);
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
        var pen = new Pen(Brushes.Black, 16);
        // letzte zuerst; bei gemeinsamem Stamm gewinnt die Leitung, deren Ziel näher liegt
        return _paths.Where(x => x.Geo.StrokeContains(pen, p)).OrderBy(x => Dist(p, x.Pts)).Select(x => x.E).FirstOrDefault();
    }
    static double Dist(Point p, List<Point> pts) => (pts[^1] - p).Length;
    public Point PathPoint(string edgeId, double t) { var x = _paths.First(p => p.E.Id == edgeId); var pg = PathGeometry.CreateFromGeometry(x.Geo); pg.GetPointAtFractionLength(t, out var pt, out _); return pt; }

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
        if (hit != null) SelectEdge(hit.Id); else SelectNode(null);
        e.Handled = true;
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
        if (_from != null)
        {
            _dragPos = p;
            var over = NodeAt(p);
            foreach (var v in _views.Values)
            {
                if (v == _from) continue;
                var why = Why(_from, v);
                v.Opacity = why == null ? 1 : 0.4;
            }
            Cursor = over == null || over == _from ? Cursors.Cross : Why(_from, over) == null ? Cursors.Hand : Cursors.No;
            PaintDrag();
            return;
        }
        var h = HitEdge(p)?.Id;
        Cursor = h != null || PortAt(p) != null ? Cursors.Hand : null;
        if (h != _hoverEdge) { _hoverEdge = h; Repaint(); }
    }

    string? Why(NodeView a, NodeView b) => _fromRight ? Graph.Why(a.Node, b.Node) : Graph.Why(b.Node, a.Node);

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        var press = _press; var from = _from;
        EndDrag();
        if (from != null) DropOn(from, _fromRight, NodeAt(e.GetPosition(this)));
        else if (press != null) SelectNode(press.Node.Id);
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
        _press = null; _from = null;
        foreach (var v in _views.Values) v.Opacity = 1;
        Cursor = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        PaintDrag();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) { if (_press != null || _from != null) { _press = null; _from = null; foreach (var v in _views.Values) v.Opacity = 1; PaintDrag(); } }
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
