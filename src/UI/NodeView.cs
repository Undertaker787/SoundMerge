using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using SoundMerge.Audio;

namespace SoundMerge.UI;

public static class R
{
    /// <summary>Eckiger Stil (Neon): Leitungen mit 45°-Ecken, Kästen mit abgeschnittenen Ecken.</summary>
    public static bool Angular;
    /// <summary>Rundung je nach Stil (eckig = 0).</summary>
    public static CornerRadius CR(double r) => new(Angular ? 0 : r);
    public static double Rad(double r) => Angular ? 0 : r;

    public static Brush B(string k) => (Brush)Application.Current.FindResource(k);
    public static Style S(string k) => (Style)Application.Current.FindResource(k);
    public static FontFamily Icons => (FontFamily)Application.Current.FindResource("Icons");

    public static TextBlock Text(string t, double size = 13, string brush = "Text", bool bold = false) => new()
    { Text = t, FontSize = size, Foreground = B(brush), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };

    public static TextBlock Icon(string g, double size = 14, string brush = "Text") => new()
    { Text = g, FontFamily = Icons, FontSize = size, Foreground = B(brush), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };

    /// <summary>Zwei Leitungen werden eine – Symbol für Virtual Input und App.</summary>
    public static FrameworkElement Merge(double size) => new System.Windows.Shapes.Path
    {
        Data = Geometry.Parse("M2,5 C11,5 8,12 15,12 M2,19 C11,19 8,12 15,12 L22,12 M18,8 L22,12 L18,16"), Stroke = B("Accent"), StrokeThickness = 2.4,
        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, Width = size, Height = size, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
    };

    public static string Db(double v) => v <= -60 ? "−∞ dB" : v == 0 ? "0 dB" : (v > 0 ? "+" : "−") + Math.Abs(v).ToString(Math.Abs(v) % 1 < 0.05 ? "0" : "0.0") + " dB";

    static readonly Dictionary<string, ImageSource?> IconCache = new();
    public static ImageSource? AppIcon(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (IconCache.TryGetValue(path, out var c)) return c;
        ImageSource? src = null;
        try
        {
            ExtractIconExW(path, 0, out var big, IntPtr.Zero, 1);
            if (big != IntPtr.Zero)
            {
                src = Imaging.CreateBitmapSourceFromHIcon(big, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                DestroyIcon(big);
            }
        }
        catch { }
        return IconCache[path] = src;
    }
    static Cursor? _grabOpen, _grabClosed;
    /// <summary>Greif-Hand (offen = hier packen, geschlossen = wird gezogen). Windows hat keine eigene, daher gezeichnet.</summary>
    public static Cursor GrabOpen => _grabOpen ??= HandCursor(false);
    public static Cursor GrabClosed => _grabClosed ??= HandCursor(true);

    static Cursor HandCursor(bool closed)
    {
        try
        {
            const int S = 32;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                var g = new GeometryGroup { FillRule = FillRule.Nonzero };
                // Handfläche
                g.Children.Add(new RectangleGeometry(new Rect(8, 14, 16, 13), 5, 5));
                // vier Finger (geschlossen = eingerollt, kurz)
                double[] xs = [8.5, 12.5, 16.5, 20.5]; double[] tops = closed ? [12, 11, 11, 12] : [6, 3.5, 4, 7];
                for (int i = 0; i < 4; i++) g.Children.Add(new RectangleGeometry(new Rect(xs[i], tops[i], 3.6, 16 - tops[i]), 1.8, 1.8));
                // Daumen
                g.Children.Add(closed ? new RectangleGeometry(new Rect(5.5, 15, 5, 4), 2, 2) : new RectangleGeometry(new Rect(3.5, 12.5, 7, 4), 2, 2, new RotateTransform(35, 7, 14.5)));
                var outline = g.GetOutlinedPathGeometry();
                dc.DrawGeometry(Brushes.White, new Pen(Brushes.Black, 1.4) { LineJoin = PenLineJoin.Round }, outline);
            }
            var bmp = new RenderTargetBitmap(S, S, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            var px = new byte[S * S * 4];
            bmp.CopyPixels(px, S * 4, 0);
            // .cur mit 32-Bit-DIB (von unten nach oben, gerade Alpha) + leere UND-Maske
            using var ms = new System.IO.MemoryStream();
            using (var w = new System.IO.BinaryWriter(ms, System.Text.Encoding.UTF8, true))
            {
                int mask = S * 4, img = 40 + S * S * 4 + mask;
                w.Write((short)0); w.Write((short)2); w.Write((short)1);
                w.Write((byte)S); w.Write((byte)S); w.Write((byte)0); w.Write((byte)0);
                w.Write((short)16); w.Write((short)(closed ? 15 : 16)); w.Write(img); w.Write(22);
                w.Write(40); w.Write(S); w.Write(S * 2); w.Write((short)1); w.Write((short)32); w.Write(0); w.Write(S * S * 4 + mask);
                w.Write(0); w.Write(0); w.Write(0); w.Write(0);
                for (int y = S - 1; y >= 0; y--)
                    for (int x = 0; x < S; x++)
                    {
                        int i = (y * S + x) * 4; byte a = px[i + 3];
                        byte Un(byte c) => a == 0 ? (byte)0 : (byte)Math.Min(255, c * 255 / a);
                        w.Write(Un(px[i])); w.Write(Un(px[i + 1])); w.Write(Un(px[i + 2])); w.Write(a);
                    }
                w.Write(new byte[mask]);
            }
            ms.Position = 0;
            return new Cursor(ms);
        }
        catch { return closed ? Cursors.SizeAll : Cursors.Hand; }
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern uint ExtractIconExW(string f, int i, out IntPtr big, IntPtr small, uint n);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
}

/// <summary>Ein Kasten auf dem Brett (Gerät, Programm oder Virtual Input).</summary>
public sealed class NodeView : UserControl
{
    public const double DevW = 236, DevH = 56, BusW = 236, BusH = 112;

    public Node Node { get; }
    public bool Connected { get; private set; }
    public bool Locked { get; private set; }
    readonly Border _box, _dash;
    readonly TextBlock _title, _sub, _gain, _muteIcon;
    readonly Rectangle _meter;
    readonly Grid _iconHost;
    readonly WrapPanel _mix;
    readonly List<(Path Fill, Line Cut)> _notches = [];
    readonly Path? _dashPath;
    bool _joinTop, _joinBottom;
    double _meterMax;
    float _shown;

    public NodeView(Node n)
    {
        Node = n;
        bool bus = n.Kind == NodeKind.Bus;
        Width = bus ? BusW : DevW; Height = bus ? BusH : DevH;
        Focusable = true; FocusVisualStyle = R.S("Focus"); Cursor = Cursors.Hand;

        _title = R.Text("", 13.5, bold: true);
        _sub = R.Text("", 11.5, "Muted");
        _gain = R.Text("", 11, "Muted"); _gain.Margin = new Thickness(6, 0, 0, 0);
        _muteIcon = R.Icon("\uE74F", 13, "Danger"); _muteIcon.Margin = new Thickness(6, 0, 0, 0);
        _iconHost = new Grid { Width = 24, Height = 24, Margin = new Thickness(0, 0, 10, 0) };
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(_title); texts.Children.Add(_sub);
        _mix = new WrapPanel { Margin = new Thickness(0, 5, 0, 0), Visibility = Visibility.Collapsed };
        texts.Children.Add(_mix);
        var row = new DockPanel { Margin = new Thickness(14, 0, 14, 3), LastChildFill = true };
        DockPanel.SetDock(_iconHost, Dock.Left); DockPanel.SetDock(_muteIcon, Dock.Right); DockPanel.SetDock(_gain, Dock.Right);
        row.Children.Add(_iconHost); row.Children.Add(_muteIcon); row.Children.Add(_gain); row.Children.Add(texts);
        _meter = new Rectangle { Height = 3, RadiusX = 1.5, RadiusY = 1.5, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Width = 0, Margin = new Thickness(12, 0, 12, 5) };
        _meterMax = Width - 26;
        var track = new Rectangle { Height = 3, RadiusX = 1.5, RadiusY = 1.5, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12, 0, 12, 5), Fill = R.B("Line") };
        var g = new Grid(); g.Children.Add(row); g.Children.Add(track); g.Children.Add(_meter);
        _box = new Border { CornerRadius = new CornerRadius(10), Background = R.B("Surface"), BorderThickness = new Thickness(1.5), Child = g };
        _dash = new Border { Margin = new Thickness(-5), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        if (R.Angular)
        {
            // eckiger Stil: der Auswahlrahmen folgt den abgeschnittenen Ecken
            _dashPath = new Path { Stroke = R.B("Select"), StrokeThickness = 2, StrokeDashArray = [3, 2.5], StrokeLineJoin = PenLineJoin.Miter };
            _dash.Child = _dashPath;
            _dash.SizeChanged += (_, _) => DashShape();
        }
        else _dash.Child = new Rectangle { RadiusX = R.Rad(13), RadiusY = R.Rad(13), Stroke = R.B("Select"), StrokeThickness = 2, StrokeDashArray = [3, 2.5] };
        var outer = new Grid(); outer.Children.Add(_box);
        // eckiger Stil: zwei abgeschnittene Ecken (oben rechts, unten links) wie bei Platinen-Bauteilen
        if (R.Angular)
            foreach (bool top in new[] { true, false })
            {
                var n2 = new Path
                {
                    Data = Geometry.Parse(top ? "M0,0 L12,0 L12,12 Z" : "M0,0 L12,12 L0,12 Z"), Fill = R.B("Bg"), IsHitTestVisible = false,
                    Width = 12, Height = 12, HorizontalAlignment = top ? HorizontalAlignment.Right : HorizontalAlignment.Left, VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom,
                };
                var cut = new Line { X1 = 0, Y1 = top ? 0 : 0, X2 = 12, Y2 = 12, StrokeThickness = 1.5, IsHitTestVisible = false, Width = 12, Height = 12,
                    HorizontalAlignment = n2.HorizontalAlignment, VerticalAlignment = n2.VerticalAlignment };
                outer.Children.Add(n2); outer.Children.Add(cut); _notches.Add((n2, cut));
            }
        outer.Children.Add(_dash);
        Content = outer;
        MouseEnter += (_, _) => _box.Background = R.B("Surface2");
        MouseLeave += (_, _) => _box.Background = R.B("Surface");
    }

    /// <summary>Umriss des Kastens, 5 px nach außen versetzt. Eine 12-px-Fase wird dabei länger:
    /// 12 + 5·(2 − √2) ≈ 15 px je Kante (parallel verschoben, bleibt 45°). Linie liegt 1 px innen (Strichbreite 2).</summary>
    void DashShape()
    {
        if (_dashPath == null) return;
        double w = _dash.ActualWidth, h = _dash.ActualHeight, i = 1;
        if (w <= 0 || h <= 0) return;
        double c = 12 + 5 * (2 - Math.Sqrt(2)) - i * (2 - Math.Sqrt(2));
        double ct = _joinTop ? 0 : c, cb = _joinBottom ? 0 : c;
        var f = new PathFigure { StartPoint = new Point(i, i), IsClosed = true };
        foreach (var p in new[] { new Point(w - i - ct, i), new Point(w - i, i + ct), new Point(w - i, h - i), new Point(i + cb, h - i), new Point(i, h - i - cb) })
            f.Segments.Add(new LineSegment(p, true));
        _dashPath.Data = new PathGeometry([f]);
    }

    static string Glyph(Node n) => n.Kind switch
    {
        NodeKind.Mic => "\uE720",
        NodeKind.App or NodeKind.Target => "\uECAA",
        _ => Has(n, "headset", "kopfh", "head") ? "\uE7F6" : Has(n, "soundbar", "lautsprecher", "speaker", "box") ? "\uE7F5" : Has(n, "cable", "virtual") ? "\uE88E" : "\uE7F4",
    };
    static bool Has(Node n, params string[] w) => w.Any(x => (n.Alias.Length > 0 ? n.Alias : n.Name).Contains(x, StringComparison.OrdinalIgnoreCase) || (n.Alias.Length == 0 && n.Name.Contains(x, StringComparison.OrdinalIgnoreCase)));

    public void Update(Graph g, NodeStatus? st, bool on, bool locked, string lockText, bool joinTop, bool joinBottom, string busSub)
    {
        Locked = locked;
        Connected = g.Edges.Any(e => e.From == Node.Id || e.To == Node.Id);
        _title.Text = Node.IsDevice && Node.Alias.Length == 0 ? Short(Node.Name) : Node.Label;
        string baseSub = Node.Kind switch
        {
            NodeKind.Loop => "alles, was hier läuft",
            NodeKind.App => Node.Key.Length == 0 ? "Doppelklick: Programm wählen" : Node.Alias.Length > 0 ? Node.Name : "Ton des Programms",
            NodeKind.Target => Node.Key.Length == 0 ? "Doppelklick: Programm wählen" : "bekommt Mikrofon",
            NodeKind.Bus => busSub,
            _ => Node.Alias.Length > 0 ? Short(Node.Name) : Adapter(Node.Name),
        };
        bool issue = on && st is { State: NodeState.Warn or NodeState.Error or NodeState.Waiting };
        _sub.Text = locked ? Short(Node.Name) + " · " + lockText : issue ? st!.Text : baseSub;
        _sub.Foreground = R.B(issue && !locked ? (st!.State == NodeState.Error ? "Danger" : st.State == NodeState.Warn ? "Warn" : "Muted") : "Muted");
        _sub.TextWrapping = Node.Kind == NodeKind.Bus ? TextWrapping.Wrap : TextWrapping.NoWrap;
        _gain.Text = Node.GainDb != 0 ? R.Db(Node.GainDb) : "";
        _muteIcon.Visibility = Node.Mute ? Visibility.Visible : Visibility.Collapsed;
        if (_joinTop != joinTop || _joinBottom != joinBottom) { _joinTop = joinTop; _joinBottom = joinBottom; DashShape(); }
        double tl = joinTop ? 0 : R.Rad(10), bl = joinBottom ? 0 : R.Rad(10);
        _box.CornerRadius = new CornerRadius(tl, tl, bl, bl);
        _box.BorderBrush = R.B(Node.Kind == NodeKind.Bus ? "Accent" : Connected ? "LineStrong" : "Line");
        _box.Opacity = locked ? 0.55 : Connected || Node.Kind == NodeKind.Bus ? 1 : 0.72;
        for (int i = 0; i < _notches.Count; i++)
        {
            var (f, c) = _notches[i];
            bool hide = i == 0 ? joinTop : joinBottom;   // zusammenhängende Kabel-Kästen: an der Fuge keine Ecke
            f.Visibility = c.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
            c.Stroke = _box.BorderBrush; c.Opacity = _box.Opacity;
        }
        _iconHost.Children.Clear();
        var img = Node.Kind is NodeKind.App or NodeKind.Target ? R.AppIcon(Node.Path) : null;
        if (img != null) _iconHost.Children.Add(new Image { Source = img, Width = 22, Height = 22 });
        else if (Node.Kind == NodeKind.Bus) _iconHost.Children.Add(R.Merge(22));
        else _iconHost.Children.Add(R.Icon(locked ? "\uE72E" : Glyph(Node), 18, "Muted"));
        ToolTip = $"{Node.Name}{(issue || (on && st is { Text.Length: > 0 }) ? "\n" + st!.Text : "")}";
        AutomationProperties.SetName(this, $"{Node.Label}, {Kind(Node.Kind)}");
        AutomationProperties.SetHelpText(this, _sub.Text);
    }

    public static string Kind(NodeKind k) => k switch
    { NodeKind.Mic => "Mikrofon", NodeKind.Loop => "Mitschnitt eines Geräts", NodeKind.App => "Programm", NodeKind.Bus => "Virtual Input", NodeKind.Out => "Ausgabegerät", _ => "Programm mit Mikrofon" };

    /// <summary>Anzeigename: eigene Bezeichnung, sonst Gerätename ohne Adapter in Klammern.</summary>
    public static string Title(Node n) => n.IsDevice && n.Alias.Length == 0 ? Short(n.Name) : n.Label;
    static string Short(string n) { int i = n.IndexOf(" ("); return i > 0 ? n[..i] : n; }
    static string Adapter(string n) { int i = n.IndexOf('('); return i > 0 ? n[(i + 1)..].TrimEnd(')') : ""; }

    /// <summary>Virtual Input: was drin ist, mit der Farbe der Leitung (hohl = stumm).</summary>
    public void SetMix(IEnumerable<(string Name, Brush Color, bool Mute)> parts)
    {
        _mix.Children.Clear();
        foreach (var (name, col, mute) in parts)
        {
            var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 1, 5, 0), Stroke = col, StrokeThickness = 2, Fill = mute ? Brushes.Transparent : col };
            if (mute) dot.StrokeDashArray = [0.6, 1.2];
            var it = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 10, 2) };
            it.Children.Add(dot); it.Children.Add(R.Text(mute ? name + " (stumm)" : name, 11.5, mute ? "Muted" : "Text"));
            _mix.Children.Add(it);
        }
        _mix.Visibility = _mix.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void Select(bool s) { _dash.Visibility = s ? Visibility.Visible : Visibility.Collapsed; }
    public void Highlight(bool ok, bool bad) { _box.BorderBrush = ok ? R.B("Select") : bad ? R.B("Danger") : _box.BorderBrush; }

    public float Level => _shown;
    public void SetLevel(float peak)
    {
        _shown = Math.Max(peak, _shown * 0.82f);
        if (_shown < 0.0005f) _shown = 0;
        double db = 20 * Math.Log10(Math.Max(_shown, 1e-5));
        _meter.Width = Math.Max(0, _meterMax * Math.Clamp((db + 60) / 60, 0, 1));
        _meter.Fill = R.B(db > -1 ? "Danger" : db > -8 ? "Warn" : "Select");
    }
}
