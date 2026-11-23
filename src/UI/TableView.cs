using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SoundMerge.UI;

/// <summary>
/// Zweite Ansicht: jede mögliche Verbindung ist ein Feld (Zeile = woher, Spalte = wohin).
/// Klick: aus → an → stumm → aus. Schloss = geht nicht (Grund als Hinweis). Rechts: was am Ende ankommt.
/// </summary>
public sealed class TableView : DockPanel
{
    const double HeadW = 210, CellW = 96, RowH = 46;

    /// <summary>Feld angeklickt: (von, nach).</summary>
    public event Action<Node, Node>? Cycle;
    public Func<string, Brush> ColorOf = _ => Brushes.Gray;
    public Func<Node, bool> IsCable = _ => false;
    Graph _g = new();

    public TableView() { LastChildFill = true; }

    public static IEnumerable<Node> RowsOf(Graph g) => g.Nodes.Where(n => !n.Hidden && (n.IsInput || n.Kind == NodeKind.Bus))
        .OrderBy(n => n.Kind switch { NodeKind.Mic => 0, NodeKind.App => 1, NodeKind.Loop => 2, _ => 3 });

    public IEnumerable<Node> ColsOf(Graph g) => g.Nodes.Where(n => !n.Hidden && (n.Kind == NodeKind.Bus || (n.IsOutput && !IsCable(n))))
        .OrderBy(n => n.Kind switch { NodeKind.Bus => 0, NodeKind.Out => 1, _ => 2 });

    public void Load(Graph g)
    {
        _g = g;
        Children.Clear();
        var rows = RowsOf(g).ToList();
        var cols = ColsOf(g).ToList();

        // ---- rechts: was am Ende ankommt ----
        var side = new StackPanel();
        var st = R.Text("Was am Ende ankommt", 14, bold: true); st.Margin = new Thickness(0, 0, 0, 12); side.Children.Add(st);
        foreach (var o in cols.Where(c => c.IsOutput))
        {
            var box = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(Glyph(o, 14)); var ht = R.Text(NodeView.Title(o), 13, bold: true); ht.Margin = new Thickness(8, 0, 0, 0); head.Children.Add(ht);
            box.Children.Add(head);
            var wrap = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
            var from = Hears(o).ToList();
            foreach (var s in from) wrap.Children.Add(Chip(NodeView.Title(s), ColorOf(s.Id), false));
            if (from.Count == 0) wrap.Children.Add(R.Text("nichts", 12, "Muted"));
            box.Children.Add(wrap);
            box.Children.Add(new Rectangle { Height = 1, Fill = R.B("Surface2"), Margin = new Thickness(0, 10, 0, 0) });
            side.Children.Add(box);
        }
        var sidePanel = new Border
        {
            Width = 260, Margin = new Thickness(18, 0, 0, 0), Padding = new Thickness(18, 16, 18, 8), Background = R.B("Bar"),
            BorderBrush = R.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Top,
            Child = side,
        };
        SetDock(sidePanel, Dock.Right); Children.Add(sidePanel);

        // ---- Tabelle ----
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(HeadW) });
        foreach (var _ in cols) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(CellW) });
        void Row(double h) => grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(h) });
        Row(20); Row(58);

        // Spalte des Virtual Inputs hinterlegt
        foreach (var (c, i) in cols.Select((c, i) => (c, i)).Where(x => x.c.Kind == NodeKind.Bus))
        {
            var bg = new Border { Background = R.B("Surface"), CornerRadius = new CornerRadius(8) };
            Grid.SetColumn(bg, i + 1); Grid.SetRow(bg, 1); Grid.SetRowSpan(bg, 200); grid.Children.Add(bg);
        }
        // Gruppen über den Spalten
        foreach (var (text, kinds, brush) in new[] { ("MERGE", new[] { NodeKind.Bus }, "Accent"), ("GERÄTE", new[] { NodeKind.Out }, "Muted"), ("PROGRAMME", new[] { NodeKind.Target }, "Muted") })
        {
            int first = cols.FindIndex(c => kinds.Contains(c.Kind)), n = cols.Count(c => kinds.Contains(c.Kind));
            if (n == 0) continue;
            var t = R.Text(text, 11, brush); t.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(t, first + 1); Grid.SetColumnSpan(t, n); grid.Children.Add(t);
        }
        for (int i = 0; i < cols.Count; i++)
        {
            var c = cols[i];
            var p = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            var ic = Glyph(c, 18); ic.HorizontalAlignment = HorizontalAlignment.Center; p.Children.Add(ic);
            var t = R.Text(NodeView.Title(c), 12, bold: true); t.HorizontalAlignment = HorizontalAlignment.Center; t.MaxWidth = CellW - 6; t.Margin = new Thickness(0, 4, 0, 0); p.Children.Add(t);
            p.ToolTip = c.Name;
            Grid.SetColumn(p, i + 1); Grid.SetRow(p, 1); grid.Children.Add(p);
        }

        string? group = null;
        foreach (var r in rows)
        {
            string gname = r.Kind switch { NodeKind.Mic or NodeKind.App => "MIKRO & PROGRAMME", NodeKind.Loop => "GERÄTE – ALLES, WAS DORT LÄUFT", _ => "AUS DER MISCHUNG" };
            if (gname != group)
            {
                group = gname; Row(30);
                var gl = R.Text(gname, 11, "Muted"); gl.VerticalAlignment = VerticalAlignment.Bottom; gl.Margin = new Thickness(4, 0, 0, 6);
                Grid.SetRow(gl, grid.RowDefinitions.Count - 1); grid.Children.Add(gl);
            }
            Row(RowH);
            int ri = grid.RowDefinitions.Count - 1;
            var line = new Rectangle { Height = 1, Fill = R.B("Surface2"), VerticalAlignment = VerticalAlignment.Top };
            Grid.SetRow(line, ri); Grid.SetColumnSpan(line, cols.Count + 1); grid.Children.Add(line);

            var hp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0), Opacity = r.Kind == NodeKind.Loop ? 0.8 : 1 };
            var dot = new Ellipse { Width = 10, Height = 10, Fill = g.Edges.Any(e => e.From == r.Id) ? ColorOf(r.Id) : R.B("Line"), Margin = new Thickness(0, 0, 10, 0) };
            hp.Children.Add(dot);
            var tx = new StackPanel();
            var tt = R.Text(NodeView.Title(r), 13.5, r.Kind == NodeKind.Bus ? "Accent" : "Text", true); tx.Children.Add(tt);
            tx.Children.Add(R.Text(NodeView.Kind(r.Kind), 11, "Muted"));
            hp.Children.Add(tx);
            Grid.SetRow(hp, ri); grid.Children.Add(hp);

            for (int i = 0; i < cols.Count; i++)
            {
                var cell = Cell(r, cols[i]);
                Grid.SetRow(cell, ri); Grid.SetColumn(cell, i + 1); grid.Children.Add(cell);
            }
        }

        var hint = R.Text("Zeile = woher, Spalte = wohin. Feld anklicken: an → stumm → aus. Schloss = geht nicht (Grund beim Drüberfahren).", 12, "Muted");
        hint.Margin = new Thickness(4, 0, 0, 10); hint.TextWrapping = TextWrapping.Wrap;
        var left = new DockPanel(); SetDock(hint, Dock.Top); left.Children.Add(hint); left.Children.Add(grid);
        Children.Add(new ScrollViewer { Content = left, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
    }

    /// <summary>Quellen, die bei o ankommen (direkt oder über ein Virtual Input, ohne Stummes).</summary>
    IEnumerable<Node> Hears(Node o)
    {
        bool Live(Edge e) => !e.Mute && _g.Find(e.From) is { Mute: false } && _g.Find(e.To) is { Mute: false };
        var res = new List<Node>();
        foreach (var e in _g.Incoming(o.Id).Where(Live))
        {
            var f = _g.Find(e.From)!;
            if (f.Kind == NodeKind.Bus) res.AddRange(_g.Incoming(f.Id).Where(Live).Select(x => _g.Find(x.From)!));
            else res.Add(f);
        }
        return res.Distinct();
    }

    FrameworkElement Cell(Node r, Node c)
    {
        var e = _g.Edges.FirstOrDefault(x => x.From == r.Id && x.To == c.Id);
        string? why = r == c ? "Das Virtual Input selbst" : e == null ? _g.Why(r, c) : null;
        var b = new Button { Width = CellW - 12, Height = 34, Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center };
        var p = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        string state;
        if (e != null)
        {
            p.Children.Add(Chip(e.Mute ? "stumm" : R.Db(e.GainDb), ColorOf(r.Id), e.Mute));
            b.Background = e.Mute ? Brushes.Transparent : R.B("Surface2"); b.BorderBrush = R.B("LineStrong");
            state = e.Mute ? "stumm" : "an";
            b.ToolTip = $"{r.Label} → {c.Label}\nKlick: {(e.Mute ? "Leitung entfernen" : "stumm schalten")}";
        }
        else if (why != null)
        {
            p.Children.Add(R.Icon("", 12, "LineStrong"));
            b.IsEnabled = false; b.Background = Brushes.Transparent; b.BorderBrush = Brushes.Transparent;
            ToolTipService.SetShowOnDisabled(b, true); b.ToolTip = why;
            state = "geht nicht";
        }
        else
        {
            p.Children.Add(R.Icon("", 11, "LineStrong"));
            b.Background = Brushes.Transparent; b.BorderBrush = R.B("Surface2");
            b.ToolTip = $"{r.Label} → {c.Label} verbinden";
            state = "aus";
        }
        b.Content = p;
        AutomationProperties.SetName(b, $"{r.Label} nach {c.Label}: {state}");
        b.Click += (_, _) => Cycle?.Invoke(r, c);
        return b;
    }

    static FrameworkElement Chip(string text, Brush color, bool mute)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 10, 3) };
        var dot = new Ellipse { Width = 10, Height = 10, Stroke = color, StrokeThickness = 2, Fill = mute ? Brushes.Transparent : color, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        if (mute) dot.StrokeDashArray = [0.6, 1.2];
        p.Children.Add(dot); p.Children.Add(R.Text(text, 12, mute ? "Muted" : "Text"));
        return p;
    }

    static FrameworkElement Glyph(Node n, double size)
    {
        if (n.Kind == NodeKind.Bus) return R.Merge(size);
        if (n.Kind is NodeKind.App or NodeKind.Target && R.AppIcon(n.Path) is { } img) return new Image { Source = img, Width = size, Height = size };
        var name = (n.Label + " " + n.Name).ToLowerInvariant();
        return R.Icon(n.Kind == NodeKind.Mic ? "" : n.Kind is NodeKind.App or NodeKind.Target ? "" : name.Contains("head") ? "" : name.Contains("soundbar") || name.Contains("lautsprecher") ? "" : "", size - 2, "Muted");
    }
}
