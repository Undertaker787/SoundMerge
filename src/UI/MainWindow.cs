using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using SoundMerge.Audio;

namespace SoundMerge.UI;

public sealed class MainWindow : Window
{
    readonly Mixer _mx;
    readonly Settings _set;
    Graph _g;
    bool _on;
    readonly Stack<string> _undo = new(), _redo = new();
    string _last = "";

    // Oberfläche: wird beim Stilwechsel im selben Fenster neu gebaut (BuildUi), daher nicht readonly
    public Board Board { get; private set; } = null!;
    public TableView Table { get; private set; } = null!;
    FrameworkElement _heads = null!, _boardScroll = null!;
    Button _power = null!, _profile = null!, _max = null!, _viewBoard = null!, _viewTable = null!;
    TextBlock _status = null!, _right = null!;
    Border _inspector = null!, _toast = null!, _overlay = null!;
    TextBlock _toastText = null!;
    readonly DispatcherTimer _levels, _toastTimer;
    Grid _root = null!;
    public Graph Graph => _g;
    public bool On => _on;
    public FrameworkElement RootElement => _root;

    public MainWindow(Mixer mx, Settings set)
    {
        _mx = mx; _set = set;
        Title = "SoundMerge"; Width = 1220; Height = 860; MinWidth = 960; MinHeight = 560;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        try { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/assets/icon.ico")); } catch { }
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 46, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0, 0, 0, 1), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
        if (set.Window is { Length: 4 } w && w[2] > 400 && SystemParameters.VirtualScreenLeft - 50 < w[0] && w[0] < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100
            && SystemParameters.VirtualScreenTop - 50 < w[1] && w[1] < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100)
        { WindowStartupLocation = WindowStartupLocation.Manual; Left = w[0]; Top = w[1]; Width = w[2]; Height = w[3]; }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (set.Maximized) WindowState = WindowState.Maximized;

        // ---- Profil laden ----
        _mx.Flush();
        var devs = _mx.CurrentDevices;
        _g = Store.Load(set.Profile) ?? Graph.FromSketch(devs);
        _g.SyncDevices(devs);
        FindIcons();
        set.Profile = _g.Name;
        Store.Save(_g);
        _last = Json();

        BuildUi();

        // ---- Verhalten (Fenster) ----
        _mx.DevicesChanged += l => Dispatcher.BeginInvoke(() => { if (_g.SyncDevices(l)) Commit(undo: false); else Reload(); });
        _mx.StatusChanged += () => Dispatcher.BeginInvoke(ShowStatus);
        // maximiert ragt ein Fenster mit eigener Titelleiste \u00FCber den Bildschirm hinaus \u2192 genau diesen \u00DCberstand als Rand;
        // auch beim Start schon maximiert (sonst fehlte der Rand: nach dem Stilwechsel war alles zu gro\u00DF und abgeschnitten)
        StateChanged += (_, _) => Dispatcher.BeginInvoke(FitMaximized, DispatcherPriority.Loaded);
        Loaded += (_, _) => FitMaximized();
        PreviewKeyDown += Keys;
        _levels = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(40) };
        _levels.Tick += (_, _) => { if (WindowState != WindowState.Minimized && IsVisible) { Board.SetLevels(_mx.TakeLevels(_g)); Stats(); } };
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); _toast.Visibility = Visibility.Collapsed; };
        Closing += (_, _) =>
        {
            _levels.Stop();
            _set.Maximized = WindowState == WindowState.Maximized;
            var rb = RestoreBounds; if (!rb.IsEmpty) _set.Window = [rb.Left, rb.Top, rb.Width, rb.Height];
            Store.Save(_set); Store.Save(_g);
        };
        SetView(_set.View);
        ShowPower();
    }

    /// <summary>Stil wechseln: Oberfläche im selben Fenster neu bauen (alles im Code Gebaute holt sich die neuen
    /// Farben/Formen) – kein neues Fenster, kein Zu-und-Aufgehen; Mischer, Profil und Rückgängig bleiben.</summary>
    public void Restyle()
    {
        string? sel = Board.SelectedNode;
        BuildUi();
        SetView(_set.View);
        ShowPower();
        FitMaximized();
        if (sel != null && _set.View == "board") Board.SelectNode(sel);
        FadeIn();
    }

    void BuildUi()
    {
        Background = R.B("Bg"); Foreground = R.B("Text");
        FontFamily = (FontFamily)Application.Current.FindResource("Font"); FontSize = 13;
        Board = new Board(); Table = new TableView();

        // ---- Aufbau ----
        _root = new Grid { Background = R.B("Bg") };
        foreach (var gl in new[] { new GridLength(46), new GridLength(52), new GridLength(1, GridUnitType.Star), GridLength.Auto, new GridLength(30) }) _root.RowDefinitions.Add(new RowDefinition { Height = gl });

        var bar = new DockPanel { Background = R.B("Bar"), LastChildFill = true };
        var caps = new StackPanel { Orientation = Orientation.Horizontal };
        Button Cap(string glyph, string name, Action a, string? tag = null) { var b = new Button { Content = glyph, Style = R.S("Caption"), Tag = tag, ToolTip = name }; AutomationProperties.SetName(b, name); WindowChrome.SetIsHitTestVisibleInChrome(b, true); b.Click += (_, _) => a(); caps.Children.Add(b); return b; }
        Cap("\uE921", "Minimieren", () => WindowState = WindowState.Minimized);
        _max = Cap("\uE922", "Maximieren", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
        Cap("\uE8BB", "Schließen (stellt alle Umleitungen zurück)", Close, "close");
        DockPanel.SetDock(caps, Dock.Right); bar.Children.Add(caps);
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 0, 18, 0) };
        brand.Children.Add(R.Merge(17));
        var bt = R.Text(R.Angular ? "SOUNDMERGE" : "SoundMerge", 14, bold: true); bt.Margin = new Thickness(9, 0, 0, 0); brand.Children.Add(bt);
        if (R.Angular) bt.Foreground = R.B("Accent");
        DockPanel.SetDock(brand, Dock.Left); bar.Children.Add(brand);
        _profile = Chrome(new Button { Style = R.S("Ghost"), ToolTip = "Profil wechseln, anlegen, umbenennen" });
        _profile.Click += (_, _) => ProfileMenu();
        DockPanel.SetDock(_profile, Dock.Left); bar.Children.Add(_profile);
        // Ansicht: Brett | Tabelle
        var seg = new Border { Background = R.B("Bg"), BorderBrush = R.B("Line"), BorderThickness = new Thickness(1), CornerRadius = R.CR(8), Padding = new Thickness(3), Margin = new Thickness(18, 0, 0, 0) };
        var segp = new StackPanel { Orientation = Orientation.Horizontal }; seg.Child = segp;
        Button Seg(string t, string view) { var b = Chrome(new Button { Content = t, Style = R.S("Ghost"), Padding = new Thickness(14, 3, 14, 3), MinHeight = 26 }); b.Click += (_, _) => SetView(view); segp.Children.Add(b); return b; }
        _viewBoard = Seg("Brett", "board"); _viewTable = Seg("Tabelle", "table");
        DockPanel.SetDock(seg, Dock.Left); bar.Children.Add(seg);
        _power = Chrome(new Button { Style = R.S("Primary"), MinWidth = 118, Margin = new Thickness(0, 0, 14, 0) });
        _power.Click += (_, _) => SetOn(!_on);
        DockPanel.SetDock(_power, Dock.Right); bar.Children.Add(_power);
        var undo = Chrome(IconButton("\uE7A7", "Rückgängig (Strg+Z)", Undo)); var redo = Chrome(IconButton("\uE7A6", "Wiederholen (Strg+Y)", Redo));
        Button style = null!; style = Chrome(IconButton("\uE790", "Stil wählen (Standard, Neon Rot, Neon Gelb/Blau)", () => ThemeMenu(style)));
        var ur = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 10, 0) }; ur.Children.Add(style); ur.Children.Add(undo); ur.Children.Add(redo);
        DockPanel.SetDock(ur, Dock.Right); bar.Children.Add(ur);
        bar.Children.Add(new Border());
        foreach (FrameworkElement f in bar.Children) f.VerticalAlignment = f == caps ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        Add(bar, 0);

        var heads = new Grid { Margin = new Thickness(Board.Pad, 0, Board.Pad, 0) };
        heads.Children.Add(Head("Input", HorizontalAlignment.Left, ("Programm", () => PickApp(NodeKind.App, null)), ("Gerät", () => DeviceMenu(true))));
        heads.Children.Add(Head("Merge", HorizontalAlignment.Center, ("Virtual Input", AddBus)));
        heads.Children.Add(Head("Output", HorizontalAlignment.Right, ("Programm", () => PickApp(NodeKind.Target, null)), ("Gerät", () => DeviceMenu(false))));
        Add(heads, 1); _heads = heads;

        var sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = Board, Focusable = false };
        Board.VerticalAlignment = VerticalAlignment.Top;
        sv.SizeChanged += (_, _) => Board.MinHeight = sv.ActualHeight;
        Add(sv, 2); _boardScroll = sv;

        Table.Margin = new Thickness(Board.Pad, 18, Board.Pad, 12);
        Table.ColorOf = Board.ColorOf;
        Table.IsCable = n => n.Kind == NodeKind.Out && _g.Nodes.Any(b => b.Kind == NodeKind.Bus && b.Cable != null && _g.SameCable(b.Cable, n));
        Table.Cycle += CycleEdge;
        Grid.SetRowSpan(Table, 2); Add(Table, 1);

        _inspector = new Border { Background = R.B("Bar"), BorderBrush = R.B("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Visibility = Visibility.Collapsed, Padding = new Thickness(20, 10, 20, 10) };
        Add(_inspector, 3);

        var sb = new DockPanel { Background = R.B("Bar") };
        _right = R.Text("", 12, "Muted"); _right.Margin = new Thickness(0, 0, 16, 0); DockPanel.SetDock(_right, Dock.Right); sb.Children.Add(_right);
        _status = R.Text("", 12, "Muted"); _status.Margin = new Thickness(16, 0, 16, 0); sb.Children.Add(_status);
        Add(new Border { Child = sb, BorderBrush = R.B("Line"), BorderThickness = new Thickness(0, 1, 0, 0) }, 4);

        _toastText = R.Text("", 13); _toastText.TextWrapping = TextWrapping.Wrap;
        _toast = new Border { Child = _toastText, Background = R.B("Surface2"), BorderBrush = R.B("Warn"), BorderThickness = new Thickness(1.5), CornerRadius = R.CR(8), Padding = new Thickness(14, 9, 14, 9), MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 16), Visibility = Visibility.Collapsed };
        Add(_toast, 2);
        _overlay = new Border { Background = new SolidColorBrush(Color.FromArgb(0xB0, 0x08, 0x09, 0x0D)), Visibility = Visibility.Collapsed };
        Grid.SetRowSpan(_overlay, 5); _root.Children.Add(_overlay);
        Content = _root;

        // ---- Verhalten ----
        Board.LockInfo = n => n.Kind == NodeKind.Out && _g.Nodes.FirstOrDefault(b => b.Kind == NodeKind.Bus && b.Cable != null && _g.SameCable(b.Cable, n)) is { } bus ? (true, bus.Label) : (false, "");
        Board.BusSub = BusSub;
        Board.SelectionChanged += BuildInspector;
        Board.Message += Toast;
        Board.ConnectRequested += Connect;
        Board.RewireRequested += (e, a, b) => { e.From = a.Id; e.To = b.Id; Commit(); Board.SelectEdge(e.Id); };
        Board.Activated += n => { if (n.Kind is NodeKind.App or NodeKind.Target) PickApp(n.Kind, n); else Board.SelectNode(n.Id); };
        Board.NodeMenu += NodeMenu;
        Board.EdgeMenu += e => { var m = new ContextMenu(); Item(m, e.Mute ? "Ton an" : "Stumm", () => { e.Mute = !e.Mute; Commit(); }); Item(m, "Leitung entfernen", () => RemoveEdge(e)); Red(m); Open(m, Board); };
        Board.WheelGain += (n, d) => { n.GainDb = Math.Clamp(n.GainDb + d, -60, 12); Commit(); };
    }

    public string View => _set.View;

    public void SetView(string view)
    {
        _set.View = view == "table" ? "table" : "board";
        bool t = _set.View == "table";
        Store.Save(_set);
        _heads.Visibility = _boardScroll.Visibility = t ? Visibility.Collapsed : Visibility.Visible;
        Table.Visibility = t ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (b, on) in new[] { (_viewBoard, !t), (_viewTable, t) })
        {
            b.Background = on ? R.B("Surface2") : Brushes.Transparent;
            b.Foreground = R.B(on ? "Text" : "Muted");
            b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            AutomationProperties.SetItemStatus(b, on ? "gewählt" : "");
        }
        if (t) Board.SelectNode(null);
        Reload();
    }

    /// <summary>Tabelle: aus → an → stumm → aus.</summary>
    public void CycleEdge(Node a, Node b)
    {
        var e = _g.Edges.FirstOrDefault(x => x.From == a.Id && x.To == b.Id);
        if (e == null) Connect(a, b);
        else if (!e.Mute) { e.Mute = true; Commit(); }
        else RemoveEdge(e);
    }

    /// <summary>Symbole der Programme, soweit sie laufen (bleiben danach gespeichert).</summary>
    bool FindIcons()
    {
        var miss = _g.Nodes.Where(n => n.Kind is NodeKind.App or NodeKind.Target && n.Path == null && n.Key.Length > 0).ToList();
        if (miss.Count == 0) return false;
        var snap = Apps.Snapshot(); bool any = false;
        foreach (var n in miss)
            if (Apps.Pids(n.Key, snap) is { Count: > 0 } pids && Apps.ImagePath(pids[0]) is { } path) { n.Path = path; any = true; }
        return any;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct RECT { public int L, T, Rt, B; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct MONITORINFO { public int Size; public RECT Monitor, Work; public uint Flags; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO mi);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);

    void FitMaximized()
    {
        bool m = WindowState == WindowState.Maximized;
        _max.Content = m ? "" : "";
        var th = new Thickness(0);
        if (m)
        {
            var h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var mi = new MONITORINFO { Size = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
            if (h != IntPtr.Zero && GetWindowRect(h, out var r) && GetMonitorInfo(MonitorFromWindow(h, 2), ref mi))
            {
                var d = VisualTreeHelper.GetDpi(this);
                th = new Thickness(Math.Max(0, mi.Work.L - r.L) / d.DpiScaleX, Math.Max(0, mi.Work.T - r.T) / d.DpiScaleY,
                                   Math.Max(0, r.Rt - mi.Work.Rt) / d.DpiScaleX, Math.Max(0, r.B - mi.Work.B) / d.DpiScaleY);
            }
            else th = new Thickness(7);
        }
        _root.Margin = th;
    }

    /// <summary>Nach dem Stilwechsel sanft einblenden statt hart umzuspringen.</summary>
    public void FadeIn()
    {
        _root.Opacity = 0;
        _root.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
    }

    T Chrome<T>(T el) where T : UIElement { WindowChrome.SetIsHitTestVisibleInChrome(el, true); return el; }
    void Add(UIElement e, int row) { Grid.SetRow(e, row); _root.Children.Add(e); }

    Button IconButton(string glyph, string name, Action a)
    {
        var b = new Button { Content = R.Icon(glyph, 14), Style = R.S("Ghost"), ToolTip = name, MinWidth = 32, Padding = new Thickness(6, 4, 6, 4) };
        AutomationProperties.SetName(b, name); b.Click += (_, _) => a(); return b;
    }

    FrameworkElement Head(string title, HorizontalAlignment al, params (string, Action)[] add)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = al, VerticalAlignment = VerticalAlignment.Center, Width = al == HorizontalAlignment.Center ? double.NaN : NodeView.DevW };
        var t = R.Text(R.Angular ? title.ToUpperInvariant() : title, 18, bold: true); t.Margin = new Thickness(2, 0, 10, 2); p.Children.Add(t);
        foreach (var (name, a) in add)
        {
            var c = new StackPanel { Orientation = Orientation.Horizontal };
            var ic = R.Icon("\uE710", 10, "Muted"); ic.Margin = new Thickness(0, 1, 5, 0); c.Children.Add(ic); c.Children.Add(R.Text(name, 12, "Muted"));
            var b = new Button { Content = c, Style = R.S("Ghost"), Padding = new Thickness(7, 3, 7, 3), MinHeight = 28 };
            AutomationProperties.SetName(b, $"{title}: {name} hinzufügen"); b.Click += (_, _) => { _menuAt = b; a(); };
            p.Children.Add(b);
        }
        return p;
    }
    UIElement? _menuAt;

    // ---------- Zustand ----------

    string Json() => System.Text.Json.JsonSerializer.Serialize(_g);

    public void Commit(bool undo = true)
    {
        if (undo) { _undo.Push(_last); _redo.Clear(); }
        _last = Json();
        Store.Save(_g);
        Reload();
        if (_on) _mx.Apply(_g, true);
    }

    void Reload()
    {
        Board.Running = _on; Board.Load(_g);
        if (Table.Visibility == Visibility.Visible) Table.Load(_g);
        BuildInspector(); ShowStatus(); _profile.Content = ProfileLabel();
    }

    object ProfileLabel()
    {
        var c = new StackPanel { Orientation = Orientation.Horizontal };
        c.Children.Add(R.Text("Profil  ", 13, "Muted")); c.Children.Add(R.Text(_g.Name, 13, bold: true));
        var ic = R.Icon("\uE70D", 9, "Muted"); ic.Margin = new Thickness(7, 2, 0, 0); c.Children.Add(ic);
        AutomationProperties.SetName(_profile, "Profil " + _g.Name);
        return c;
    }

    public void Undo() => Step(_undo, _redo);
    public void Redo() => Step(_redo, _undo);
    void Step(Stack<string> from, Stack<string> to)
    {
        if (from.Count == 0) return;
        to.Push(_last);
        _last = from.Pop();
        var name = _g.Name;
        _g = System.Text.Json.JsonSerializer.Deserialize<Graph>(_last)!;
        _g.Name = name;
        Store.Save(_g); Reload();
        if (_on) _mx.Apply(_g, true);
    }

    public void SetOn(bool on)
    {
        _on = on; _set.On = on; Store.Save(_set);
        _mx.Apply(_g, on);
        if (on) _levels.Start(); else { _levels.Stop(); Board.SetLevels(new()); }
        Board.Running = on; Board.Repaint();
        ShowPower(); ShowStatus();
    }

    void ShowPower()
    {
        var c = new StackPanel { Orientation = Orientation.Horizontal };
        var ic = R.Icon(_on ? "\uE71A" : "\uE768", 12); ic.Foreground = R.B(_on ? "Text" : "AccentText"); ic.Margin = new Thickness(0, 1, 8, 0); c.Children.Add(ic);
        var t = R.Text(_on ? "Stoppen" : "Starten", 13, bold: true); t.Foreground = ic.Foreground; c.Children.Add(t);
        _power.Content = c; _power.Style = _on ? R.S("Primary") : R.S("Primary");
        _power.Background = R.B(_on ? "Surface2" : "Accent"); _power.BorderBrush = R.B(_on ? "LineStrong" : "Accent");
        _power.ToolTip = _on ? "Mischen beenden und alle Umleitungen zurückstellen" : "Leitungen scharf schalten (Strg+Eingabe)";
        AutomationProperties.SetName(_power, _on ? "Stoppen" : "Starten");
    }

    void ShowStatus()
    {
        if (_on) FindIcons();
        Board.Status = _on ? _mx.Status : new Dictionary<string, NodeStatus>();
        Board.Refresh(); Board.Repaint();
        if (!_on) { _status.Text = _g.Edges.Count == 0 ? "Aus – vom Punkt rechts an einem Kasten zu einem anderen ziehen, um zu verbinden" : $"Aus – {_g.Edges.Count} Leitungen vorbereitet. Nichts ist umgeleitet."; _right.Text = ""; return; }
        var bad = _mx.Status.Where(s => s.Value.State is NodeState.Warn or NodeState.Error).Select(s => (_g.Find(s.Key)?.Label ?? "", s.Value)).FirstOrDefault();
        _status.Text = bad.Item1?.Length > 0 ? $"Läuft – {bad.Item1}: {bad.Item2.Text}" : "Läuft";
        _status.Foreground = R.B(bad.Item1?.Length > 0 ? "Warn" : "Muted");
    }

    int _statTick;
    void Stats()
    {
        if (++_statTick % 12 != 0 || !_on) return;
        var s = _mx.LinkStats();
        _right.Text = s.Ms > 0 ? $"Verzögerung ≈ {s.Ms:0} ms{(s.Underruns + s.Overruns > 0 ? $"   Aussetzer {s.Underruns + s.Overruns}" : "")}" : "";
    }

    public void Toast(string t)
    {
        _toastText.Text = t; _toast.Visibility = Visibility.Visible;
        _toastTimer.Stop(); _toastTimer.Start();
        AutomationProperties.SetLiveSetting(_toastText, AutomationLiveSetting.Polite);
    }

    string BusSub(Node b)
    {
        if (b.Cable == null) return "kein virtuelles Kabel frei – nur als Mischung nutzbar";
        var r = _mx.CurrentDevices.FirstOrDefault(d => d.Id == b.Cable);
        var p = r == null ? null : Devices.CablePartner(r, _mx.CurrentDevices);
        return p == null ? "virtuelles Kabel nicht gefunden" : $"als Mikrofon „{p.Description}“";
    }

    // ---------- Bearbeiten ----------

    public void Connect(Node a, Node b)
    {
        if (_g.Why(a, b) is { } why) { Toast(why); return; }
        var e = new Edge { From = a.Id, To = b.Id };
        _g.Edges.Add(e);
        Commit();
        Board.SelectEdge(e.Id);
    }

    void RemoveEdge(Edge e) { _g.Edges.RemoveAll(x => x.Id == e.Id); Commit(); }

    void RemoveNode(Node n)
    {
        if (n.IsDevice) { n.Hidden = true; _g.Edges.RemoveAll(e => e.From == n.Id || e.To == n.Id); }
        else { _g.Nodes.RemoveAll(x => x.Id == n.Id); _g.Edges.RemoveAll(e => e.From == n.Id || e.To == n.Id); }
        Commit();
    }

    void AddBus()
    {
        int i = _g.Nodes.Count(n => n.Kind == NodeKind.Bus);
        var b = new Node { Kind = NodeKind.Bus, Name = i == 0 ? "Virtual Input" : $"Virtual Input {i + 1}" };
        _g.Nodes.Add(b);
        _g.SyncDevices(_mx.CurrentDevices);
        Commit();
        Board.SelectNode(b.Id);
        if (b.Cable == null) Toast("Alle virtuellen Kabel sind vergeben. Dieses Virtual Input mischt, ist aber für andere Programme nicht als Mikrofon sichtbar.");
    }

    void DeviceMenu(bool left)
    {
        var m = new ContextMenu();
        var l = _g.Nodes.Where(n => n.IsDevice && n.Hidden && n.IsInput == left).ToList();
        if (l.Count == 0) { var mi = new MenuItem { Header = "Alle Geräte werden schon angezeigt", IsEnabled = false }; m.Items.Add(mi); }
        foreach (var n in l) Item(m, n.Label + (n.Kind == NodeKind.Loop ? "  (Mitschnitt)" : ""), () => { n.Hidden = false; Commit(); Board.Reveal(n); Board.SelectNode(n.Id); });
        Open(m, _menuAt ?? Board);
    }

    void NodeMenu(Node n, UIElement at)
    {
        var m = new ContextMenu();
        if (n.Kind is NodeKind.App or NodeKind.Target) Item(m, "Programm wählen …", () => PickApp(n.Kind, n));
        if (n.Kind == NodeKind.Bus) Item(m, "Virtuelles Kabel wählen …", () => CableMenu(n, at));
        if (!(n.Kind == NodeKind.Out && _g.Nodes.Any(b => b.Kind == NodeKind.Bus && b.Cable != null && _g.SameCable(b.Cable, n)))) Item(m, "Verbinden mit …", () => ConnectMenu(n, at));
        Item(m, n.Mute ? "Ton an" : "Stumm", () => { n.Mute = !n.Mute; Commit(); });
        Item(m, n.IsDevice ? "Ausblenden" : "Entfernen", () => RemoveNode(n));
        if (!n.IsDevice) Red(m);
        Open(m, at);
    }

    void ConnectMenu(Node n, UIElement at)
    {
        var m = new ContextMenu();
        foreach (var o in _g.Nodes.Where(x => !x.Hidden && x != n))
        {
            if (!n.IsOutput && _g.Why(n, o) == null) Item(m, "→ " + o.Label, () => Connect(n, o));
            else if (!n.IsInput && _g.Why(o, n) == null) Item(m, "← " + o.Label, () => Connect(o, n));
        }
        if (m.Items.Count == 0) m.Items.Add(new MenuItem { Header = "Nichts Passendes frei", IsEnabled = false });
        Open(m, at);
    }

    static void Item(ContextMenu m, string t, Action a, bool check = false) { var i = new MenuItem { Header = t.Replace("_", "__"), IsChecked = check }; i.Click += (_, _) => a(); m.Items.Add(i); }
    static void Red(ContextMenu m) { if (m.Items[^1] is MenuItem i) i.Foreground = R.B("Danger"); }
    static void Open(ContextMenu m, UIElement at) { m.PlacementTarget = at; m.IsOpen = true; }

    // ---------- Stil ----------

    /// <summary>Stil gewechselt: Program baut das Fenster neu (Ton läuft weiter).</summary>
    public event Action<string>? ThemeRequested;

    void ThemeMenu(UIElement at)
    {
        var m = new ContextMenu();
        foreach (var t in Themes.All) Item(m, t.Name, () => { if (t.Id != _set.Theme) ThemeRequested?.Invoke(t.Id); }, t.Id == Themes.Current.Id);
        Open(m, at);
    }

    // ---------- Profile ----------

    void ProfileMenu()
    {
        var m = new ContextMenu();
        foreach (var p in Store.Profiles()) Item(m, p, () => SwitchProfile(p), p == _g.Name);
        m.Items.Add(new Separator { Background = R.B("Line"), Height = 1, Margin = new Thickness(6, 4, 6, 4) });
        Item(m, "Kopie anlegen …", () => Ask("Neues Profil", Unique(_g.Name), n => { Store.Save(_g); var c = Store.Clone(_g); c.Name = Unique(n); Use(c); }));
        Item(m, "Umbenennen …", () => Ask("Profil umbenennen", _g.Name, n => { if (n == _g.Name) return; var old = _g.Name; _g.Name = Unique(n); Store.Save(_g); Store.Delete(old); Use(_g); }));
        if (Store.Profiles().Count > 1) Item(m, $"„{_g.Name}“ löschen …", () => Confirm($"Profil „{_g.Name}“ löschen?", "Löschen", () => { var old = _g.Name; var next = Store.Profiles().First(p => p != old); Use(Store.Load(next) ?? new Graph { Name = next }); Store.Delete(old); }));
        Open(m, _profile);
    }

    string Unique(string n) { n = n.Trim(); var all = Store.Profiles(); if (!all.Contains(n)) return n; for (int i = 2; ; i++) if (!all.Contains($"{n} {i}")) return $"{n} {i}"; }
    public void SwitchProfile(string p) { if (p == _g.Name) return; Store.Save(_g); if (Store.Load(p) is { } g) Use(g); else Toast("Profil lässt sich nicht lesen."); }

    void Use(Graph g)
    {
        _g = g; _g.SyncDevices(_mx.CurrentDevices);
        _set.Profile = g.Name; Store.Save(_set); Store.Save(g);
        _undo.Clear(); _redo.Clear(); _last = Json();
        Reload();
        if (_on) _mx.Apply(_g, true);
    }

    // ---------- Eigenschaften unten ----------

    void BuildInspector()
    {
        var n = Board.SelectedNode is { } id ? _g.Find(id) : null;
        var e = _g.Edges.FirstOrDefault(x => x.Id == Board.SelectedEdge);
        if (n == null && e == null) { _inspector.Visibility = Visibility.Collapsed; _inspector.Child = null; return; }
        if (_inspector.Child is FrameworkElement { IsKeyboardFocusWithin: true } && _inspector.Tag as string == (n?.Id ?? e!.Id) && Keyboard.FocusedElement is Slider or TextBox) return;
        _inspector.Tag = n?.Id ?? e!.Id;
        // Kasten mit Lautstärke: ein gemeinsames Raster für „Gesamt“ und die Verbindungen, damit alles bündig steht
        if (n != null && n.Kind != NodeKind.Target) { _inspector.Child = NodeGrid(n); _inspector.Visibility = Visibility.Visible; return; }
        var p = new DockPanel { LastChildFill = true, MinHeight = 40 };
        void Right(UIElement u) { DockPanel.SetDock(u, Dock.Right); p.Children.Add(u); }
        void Left(UIElement u) { DockPanel.SetDock(u, Dock.Left); p.Children.Add(u); }

        var title = new StackPanel { Width = 250, VerticalAlignment = VerticalAlignment.Center };
        if (n != null)
        {
            title = TitleBox(n);
            Right(Hold("Entfernen", () => RemoveNode(n)));
        }
        else
        {
            var f = _g.Find(e!.From)!; var t = _g.Find(e.To)!;
            title.Children.Add(R.Text("Leitung", 11.5, "Muted"));
            var tt = R.Text($"{f.Label}  →  {t.Label}", 14, bold: true); tt.Margin = new Thickness(0, 3, 0, 0); title.Children.Add(tt);
            Right(Hold("Entfernen", () => RemoveEdge(e)));
        }
        Left(title);

        bool isTarget = n?.Kind == NodeKind.Target || (e != null && _g.Find(e.To)!.Kind == NodeKind.Target);
        if (isTarget)
        {
            var info = R.Text("Windows gibt diesem Programm das Virtual Input als Standard-Mikrofon. Im Programm selbst muss das Eingabegerät auf „Standard“ stehen.", 12, "Muted");
            info.TextWrapping = TextWrapping.Wrap; info.Margin = new Thickness(24, 0, 24, 0); p.Children.Add(info);
        }
        else
        {
            var (mb, sl, val) = GainControls(() => n?.Mute ?? e!.Mute, m => { if (n != null) n.Mute = m; else e!.Mute = m; },
                () => n?.GainDb ?? e!.GainDb, v => { if (n != null) n.GainDb = v; else e!.GainDb = v; }, n != null ? "Lautstärke gesamt" : "Lautstärke dieser Leitung");
            mb.Margin = new Thickness(24, 0, 0, 0); Left(mb);
            if (n != null)
            {
                mb.ToolTip = "Ganz stumm – alle Verbindungen";
                var cap = R.Text("Gesamt", 12, "Muted"); cap.Margin = new Thickness(18, 0, 0, 0); cap.Width = 40; Left(cap);
            }
            else if (_g.IsNative(e!)) sl.ToolTip = "Direkt: Das Programm spielt selbst auf dieses Gerät (ohne Verzögerung). Lautstärke und Stumm wirken über die Windows-Lautstärke des Programms; alle anderen Wege bleiben gleich laut.";
            Right(val);
            p.Children.Add(sl);
        }
        _inspector.Child = p; _inspector.Visibility = Visibility.Visible;
    }

    /// <summary>Art des Kastens + Feld für die eigene Bezeichnung.</summary>
    StackPanel TitleBox(Node n)
    {
        var title = new StackPanel { Width = 250, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(R.Text(NodeView.Kind(n.Kind), 11.5, "Muted"));
        var tb = new TextBox { Text = n.Label, Margin = new Thickness(0, 3, 0, 0), ToolTip = "Eigene Bezeichnung, z. B. Headset. Leer = Name von Windows." };
        AutomationProperties.SetName(tb, "Bezeichnung");
        void Save() { var t = tb.Text.Trim(); if (t == n.Label) return; n.Alias = t == n.Name ? "" : t; Commit(); }
        tb.LostKeyboardFocus += (_, _) => Save();
        tb.KeyDown += (_, k) => { if (k.Key == Key.Enter) { Save(); Board.View(n.Id)?.Focus(); } };
        title.Children.Add(tb);
        return title;
    }

    /// <summary>
    /// Leiste für einen Kasten: oben „Gesamt“, darunter nur seine Verbindungen – alle in denselben Spalten
    /// (Name | Stumm | „Gesamt“ | Regler | dB | Entfernen), damit die Regler genau untereinander stehen.
    /// Verbinden geht per Ziehen, Programm/Kabel wählen per Doppel- oder Rechtsklick – hier nur, was sonst fehlt.
    /// </summary>
    FrameworkElement NodeGrid(Node n)
    {
        var g = new Grid();
        foreach (var w in new[] { new GridLength(250), GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        void Put(UIElement u, int r, int c, int span = 1) { Grid.SetRow(u, r); Grid.SetColumn(u, c); Grid.SetColumnSpan(u, span); g.Children.Add(u); }
        int Row() { g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); return g.RowDefinitions.Count - 1; }

        int r0 = Row();
        Put(TitleBox(n), r0, 0);
        var (mb, sl, val) = GainControls(() => n.Mute, m => n.Mute = m, () => n.GainDb, v => n.GainDb = v, "Lautstärke gesamt");
        mb.Margin = new Thickness(24, 0, 0, 0); mb.ToolTip = "Ganz stumm – alle Verbindungen"; Put(mb, r0, 1);
        var cap = R.Text("Gesamt", 12, "Muted"); cap.Margin = new Thickness(18, 0, 0, 0); Put(cap, r0, 2);
        Put(sl, r0, 3); Put(val, r0, 4);
        Put(n.IsDevice ? Btn("Ausblenden", () => RemoveNode(n)) : Hold("Entfernen", () => RemoveNode(n)), r0, 5);

        var es = _g.Edges.Where(x => (x.From == n.Id || x.To == n.Id) && _g.Find(x.To)?.Kind != NodeKind.Target).ToList();
        if (es.Count == 0) return g;
        var head = R.Text("Verbindungen – Lautstärke nur auf diesem Weg", 11.5, "Muted"); head.Margin = new Thickness(0, 12, 0, 0);
        Put(head, Row(), 0, 6);
        foreach (var x in es)
        {
            int r = Row();
            var other = _g.Find(x.From == n.Id ? x.To : x.From)!;
            var lab = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
            lab.Children.Add(new System.Windows.Shapes.Ellipse { Width = 9, Height = 9, Fill = x.Mute ? R.B("LineStrong") : Board.ColorOf(x.From), Margin = new Thickness(2, 1, 10, 0) });
            lab.Children.Add(R.Text((x.From == n.Id ? "→ " : "← ") + other.Label, 13));
            if (_g.IsNative(x)) { var d = R.Text("  direkt", 11.5, "Muted"); d.ToolTip = "Das Programm spielt selbst auf dieses Gerät (ohne Verzögerung)."; lab.Children.Add(d); }
            Put(lab, r, 0);
            var (emb, esl, evl) = GainControls(() => x.Mute, m => x.Mute = m, () => x.GainDb, v => x.GainDb = v, $"Lautstärke {n.Label} {(x.From == n.Id ? "nach" : "von")} {other.Label}");
            emb.Margin = new Thickness(24, 6, 0, 0); esl.Margin = new Thickness(20, 6, 0, 0); evl.Margin = new Thickness(12, 6, 12, 0);
            Put(emb, r, 1); Put(esl, r, 3); Put(evl, r, 4);
        }
        return g;
    }

    /// <summary>Stumm-Knopf, Regler (Klick irgendwo + Weiterziehen) und dB-Anzeige für einen Wert.</summary>
    (Button Mute, Slider Slider, TextBlock Val) GainControls(Func<bool> isMute, Action<bool> setMute, Func<double> get, Action<double> set, string name)
    {
        var mb = Btn(isMute() ? "Stumm ✓" : "Stumm", () => { setMute(!isMute()); Commit(); });
        mb.Width = 80;   // gleich breit mit und ohne Haken, damit die Regler untereinander stehen
        if (isMute()) { mb.Foreground = R.B("Danger"); mb.BorderBrush = R.B("Danger"); }
        AutomationProperties.SetName(mb, name.Replace("Lautstärke", "Stumm"));
        var val = R.Text(R.Db(get()), 13); val.Width = 64; val.Margin = new Thickness(12, 0, 12, 0); val.HorizontalAlignment = HorizontalAlignment.Left;
        var sl = new Slider { Minimum = -60, Maximum = 12, Value = get(), SmallChange = 1, LargeChange = 3, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 0, 0), ToolTip = "Lautstärke – Doppelklick: 0 dB" };
        AutomationProperties.SetName(sl, name);
        bool dirty = false;
        void Done() { if (!dirty) return; dirty = false; Commit(); }
        sl.ValueChanged += (_, a) =>
        {
            double v = Math.Round(a.NewValue * 2) / 2; if (Math.Abs(v) < 0.6) v = 0;
            set(v); val.Text = R.Db(v); dirty = true;
            if (_on) _mx.Apply(_g, true);
        };
        DragAnywhere(sl, Done);
        sl.LostKeyboardFocus += (_, _) => Done(); sl.KeyUp += (_, _) => Done();
        return (mb, sl, val);
    }

    /// <summary>
    /// Regler: Klick irgendwo auf die Leiste setzt den Wert dorthin, und solange die Taste gedrückt ist, zieht man weiter
    /// (WPF kann das von sich aus nicht: IsMoveToPointEnabled springt nur). Doppelklick = 0 dB.
    /// </summary>
    public static void DragAnywhere(Slider sl, Action done)
    {
        sl.Tag = "drag-anywhere";
        // Der Stil in Theme.xaml schaltet IsMoveToPointEnabled ein – dann verarbeitet der Slider den Klick selbst (nur
        // Sprung) und markiert ihn als erledigt, eigene Handler sahen ihn nie. Darum aus und mit handledEventsToo.
        sl.IsMoveToPointEnabled = false;
        bool drag = false;
        System.Windows.Controls.Primitives.Track? Tr() => sl.Template?.FindName("PART_Track", sl) as System.Windows.Controls.Primitives.Track;
        sl.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((_, a) =>
        {
            if (Tr() is not { } tr) return;
            sl.Focus();
            if (a.ClickCount >= 2) { sl.Value = 0; done(); a.Handled = true; return; }
            sl.Value = tr.ValueFromPoint(a.GetPosition(tr));
            drag = sl.CaptureMouse(); a.Handled = true;
        }), true);
        sl.PreviewMouseMove += (_, a) => { if (drag && Tr() is { } tr) sl.Value = tr.ValueFromPoint(a.GetPosition(tr)); };
        sl.PreviewMouseLeftButtonUp += (_, a) => { if (!drag) return; drag = false; sl.ReleaseMouseCapture(); a.Handled = true; done(); };
        sl.LostMouseCapture += (_, _) => { if (!drag) return; drag = false; done(); };
    }

    HoldButton Hold(string t, Action a) { var b = new HoldButton(t) { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }; b.Confirmed += a; return b; }
    Button Btn(string t, Action a) { var b = new Button { Content = t, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }; b.Click += (_, _) => a(); return b; }

    void CableMenu(Node bus, UIElement at)
    {
        var m = new ContextMenu();
        foreach (var d in _mx.CurrentDevices)
        {
            if (Devices.CablePartner(d, _mx.CurrentDevices) is not { } p) continue;
            var other = _g.Nodes.FirstOrDefault(x => x != bus && x.Cable == d.Id);
            if (other != null) m.Items.Add(new MenuItem { Header = $"{p.Description} – belegt von {other.Label}", IsEnabled = false });
            else Item(m, $"{p.Description}  ({p.Adapter})", () => { bus.Cable = d.Id; _g.Edges.RemoveAll(x => _g.Find(x.To) is { Kind: NodeKind.Out } o && o.Key == d.Id); Commit(); }, bus.Cable == d.Id);
        }
        if (m.Items.Count == 0) m.Items.Add(new MenuItem { Header = "Kein virtuelles Kabel installiert", IsEnabled = false });
        Open(m, at);
    }

    // ---------- Dialoge (im Fenster) ----------

    void Dialog(string title, FrameworkElement body, UIElement focus, params (string Text, Action? A, bool Primary)[] buttons)
    {
        var p = new DockPanel { Margin = new Thickness(22) };
        var t = R.Text(title, 16, bold: true); t.Margin = new Thickness(0, 0, 0, 12); DockPanel.SetDock(t, Dock.Top); p.Children.Add(t);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        foreach (var (text, a, prim) in buttons)
        {
            var b = new Button { Content = text, MinWidth = 90, Margin = new Thickness(8, 0, 0, 0), IsDefault = prim, IsCancel = a == null };
            if (prim) b.Style = R.S("Primary");
            b.Click += (_, _) => { CloseDialog(); a?.Invoke(); };
            row.Children.Add(b);
        }
        DockPanel.SetDock(row, Dock.Bottom); p.Children.Add(row);
        p.Children.Add(body);
        var box = new Border { Child = p, Background = R.B("Surface"), BorderBrush = R.B("LineStrong"), BorderThickness = new Thickness(1), CornerRadius = R.CR(12), Width = 460, MaxHeight = 620, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        KeyboardNavigation.SetTabNavigation(box, KeyboardNavigationMode.Cycle);
        box.PreviewKeyDown += (_, k) => { if (k.Key == Key.Escape) { CloseDialog(); k.Handled = true; } };
        _overlay.Child = box; _overlay.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() => { focus.Focus(); if (focus is TextBox tb) tb.SelectAll(); }, DispatcherPriority.Input);
    }
    public void CloseDialog() { _overlay.Visibility = Visibility.Collapsed; _overlay.Child = null; }
    public bool DialogOpen => _overlay.Visibility == Visibility.Visible;

    void Ask(string title, string value, Action<string> ok)
    {
        var tb = new TextBox { Text = value };
        Dialog(title, tb, tb, ("Abbrechen", null, false), ("OK", () => { if (tb.Text.Trim().Length > 0) ok(tb.Text.Trim()); }, true));
    }

    void Confirm(string text, string yes, Action a) { var b = R.Text("Das lässt sich nicht rückgängig machen.", 13, "Muted"); Dialog(text, b, b, ("Abbrechen", null, false), (yes, a, true)); }

    /// <summary>Programm wählen: was gerade Ton macht zuerst. node = vorhandenen Kasten umstellen.</summary>
    public void PickApp(NodeKind kind, Node? node)
    {
        var list = new StackPanel();
        var filter = new TextBox { ToolTip = "Suchen" }; AutomationProperties.SetName(filter, "Programm suchen");
        var body = new DockPanel();
        DockPanel.SetDock(filter, Dock.Top); body.Children.Add(filter);
        var hint = R.Text(kind == NodeKind.App ? "Dessen Ton wird zur Quelle." : "Bekommt ein Virtual Input als Mikrofon.", 12, "Muted"); hint.Margin = new Thickness(2, 8, 0, 8); DockPanel.SetDock(hint, Dock.Top); body.Children.Add(hint);
        body.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 360, Focusable = false });
        var busy = R.Text("Programme werden gesucht …", 13, "Muted"); list.Children.Add(busy);
        Dialog(node == null ? "Programm hinzufügen" : $"Programm für {node.Label}", body, filter, ("Datei …", () =>
        {
            var d = new Microsoft.Win32.OpenFileDialog { Filter = "Programme (*.exe)|*.exe", Title = "Programm wählen" };
            if (d.ShowDialog(this) != true) return;
            var exe = System.IO.Path.GetFileName(d.FileName).ToLowerInvariant();
            Chosen(kind, node, new AppInfo(exe, System.IO.Path.GetFileNameWithoutExtension(d.FileName), d.FileName, false, false, false));
        }, false), ("Abbrechen", null, false));
        List<AppInfo> all = []; var running = new HashSet<string>();
        void Fill()
        {
            list.Children.Clear();
            foreach (var a in all.Where(a => filter.Text.Length == 0 || a.Title.Contains(filter.Text, StringComparison.OrdinalIgnoreCase) || a.Exe.Contains(filter.Text, StringComparison.OrdinalIgnoreCase)))
            {
                var row = new DockPanel { Width = 380 };
                var img = R.AppIcon(a.Path);
                FrameworkElement ic = img != null ? new Image { Source = img, Width = 22, Height = 22 } : R.Icon("\uECAA", 18, "Muted");
                ic.Margin = new Thickness(0, 0, 10, 0); DockPanel.SetDock(ic, Dock.Left); row.Children.Add(ic);
                var st = R.Text(a.Path == null && !a.HasSession && !running.Contains(a.Exe) ? "läuft nicht" : a.Playing ? "spielt gerade" : a.Recording ? "nimmt gerade auf" : a.HasSession ? "bereit" : "", 12, a.Playing || a.Recording ? "Select" : "Muted"); DockPanel.SetDock(st, Dock.Right); row.Children.Add(st);
                var tx = new StackPanel(); tx.Children.Add(R.Text(a.Title, 13)); tx.Children.Add(R.Text(a.Exe, 11, "Muted")); row.Children.Add(tx);
                var b = new Button { Content = row, Style = R.S("Ghost"), HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 5, 10, 5) };
                AutomationProperties.SetName(b, a.Title);
                b.Click += (_, _) => { CloseDialog(); Chosen(kind, node, a); };
                list.Children.Add(b);
            }
            // eingetippter Dateiname (Store-Programme lassen sich nicht über „Datei“ auswählen)
            var typed = filter.Text.Trim().ToLowerInvariant();
            if (typed.EndsWith(".exe") && typed.Length > 4 && typed.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) < 0 && all.All(a => a.Exe != typed))
            {
                var b = new Button { Content = $"„{typed}“ verwenden", Margin = new Thickness(0, 6, 0, 0) };
                b.Click += (_, _) => { CloseDialog(); Chosen(kind, node, new AppInfo(typed, char.ToUpper(typed[0]) + typed[1..^4], null, false, false, false)); };
                list.Children.Add(b);
            }
            if (list.Children.Count == 0) list.Children.Add(R.Text("Nichts gefunden. Dateinamen eintippen (z. B. spiel.exe) oder „Datei …“.", 13, "Muted"));
        }
        filter.TextChanged += (_, _) => Fill();
        Task.Run(Apps.Candidates).ContinueWith(t => Dispatcher.BeginInvoke(() => { all = t.IsFaulted ? [] : t.Result; running = all.Select(a => a.Exe).ToHashSet(); all.AddRange(Apps.Known.Where(k => !running.Contains(k.Exe)).Select(k => new AppInfo(k.Exe, k.Title, null, false, false, false))); if (t.IsFaulted) Log.Write("Programme", t.Exception); Fill(); }));
    }

    void Chosen(NodeKind kind, Node? node, AppInfo a)
    {
        var dup = _g.Nodes.FirstOrDefault(n => n.Kind == kind && n.Key == a.Exe && n != node);
        if (dup != null) { Toast($"{dup.Label} gibt es hier schon."); Board.SelectNode(dup.Id); return; }
        if (node == null) { node = new Node { Kind = kind }; _g.Nodes.Add(node); node.Name = a.Title; }
        else
        {
            // eigener Name (z. B. „DS PRO“) bleibt als Bezeichnung erhalten
            if (node.Key.Length == 0 && node.Alias.Length == 0 && node.Name != a.Title) node.Alias = node.Name;
            node.Name = a.Title;
        }
        node.Key = a.Exe; node.Path = a.Path;
        // durch den Wechsel unzulässig gewordene Leitungen lösen
        foreach (var e in _g.Edges.Where(x => x.From == node.Id || x.To == node.Id).ToList())
        {
            _g.Edges.Remove(e);
            if (_g.Why(_g.Find(e.From)!, _g.Find(e.To)!) is { } why) Toast("Leitung gelöst. " + why); else _g.Edges.Add(e);
        }
        Commit();
        Board.SelectNode(node.Id);
    }

    void Keys(object s, KeyEventArgs e)
    {
        if (DialogOpen || Keyboard.FocusedElement is TextBox) return;
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        switch (e.Key)
        {
            case Key.Z when ctrl: Undo(); break;
            case Key.Y when ctrl: Redo(); break;
            case Key.Enter when ctrl: SetOn(!_on); break;
            case Key.Escape: Board.SelectNode(null); break;
            case Key.M when Board.SelectedNode != null && _g.Find(Board.SelectedNode) is { } m: m.Mute = !m.Mute; Commit(); break;
            case Key.M when _g.Edges.FirstOrDefault(x => x.Id == Board.SelectedEdge) is { } me: me.Mute = !me.Mute; Commit(); break;
            case Key.Delete when _g.Edges.FirstOrDefault(x => x.Id == Board.SelectedEdge) is { } de: RemoveEdge(de); break;
            case Key.Delete when Board.SelectedNode != null && _g.Find(Board.SelectedNode) is { } dn: RemoveNode(dn); break;
            default: return;
        }
        e.Handled = true;
    }
}
