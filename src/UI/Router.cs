using System.Windows;
using System.Windows.Media;

namespace SoundMerge.UI;

/// <summary>Eine Leitung auf dem Brett: Anschluss P → waagerecht → senkrecht bei X → waagerecht → Anschluss Q.</summary>
public sealed class Wire
{
    public string Id = "", From = "", To = "";
    public Point P, Q;
    /// <summary>Versatz am Anfang/Ende, damit mehrere Leitungen am selben Anschluss nebeneinander laufen.</summary>
    public double Ds, De;
    public double X;
    public int Crossings;
    public double Ys => P.Y + Ds;
    public double Ye => Q.Y + De;
}

/// <summary>
/// Leitungen auf einem unsichtbaren Raster (Undertakers Idee): das senkrechte Stück liegt auf einer Rasterlinie.
/// Teilen sich Leitungen eine Linie, bekommen sie eigene Spuren daneben (bis 5, je 8 px), sonst die nächste Linie.
/// Enge Spalten (schmales Fenster) haben oft nur eine Rasterlinie – deshalb die Nachbarspuren und nur 6 px Abstand zur
/// Auffächerung am Anschluss; die Ecke wird dort entsprechend enger (Geometry).
/// Gewählt wird die Spur mit den wenigsten Kreuzungen; Überlappen ist verboten.
/// </summary>
public static class Router
{
    public const double Grid = 40, Fan = 24, Lane = 8;

    readonly record struct Seg(bool H, double C, double A, double B);

    static IEnumerable<Seg> Segs(Wire w, double x)
    {
        double fx = w.P.X + Fan, ex = w.Q.X - Fan;
        yield return new(true, w.Ys, Math.Min(fx, x), Math.Max(fx, x));
        yield return new(false, x, Math.Min(w.Ys, w.Ye), Math.Max(w.Ys, w.Ye));
        yield return new(true, w.Ye, Math.Min(x, ex), Math.Max(x, ex));
    }

    static double Cost(Seg s, Seg t)
    {
        if (s.H == t.H)
            // auf derselben Linie: nicht überlappen und Abstand halten, sonst sehen zwei Leitungen wie eine aus
            return Math.Abs(s.C - t.C) < 4 && Math.Min(s.B, t.B) - Math.Max(s.A, t.A) > -20 ? 1000 : 0;
        var (h, v) = s.H ? (s, t) : (t, s);
        return v.C > h.A + 1 && v.C < h.B - 1 && h.C > v.A + 1 && h.C < v.B - 1 ? 10 : 0;
    }

    /// <param name="zones">erlaubte Bereiche für das senkrechte Stück (zwischen den Spalten)</param>
    /// <param name="blocks">Kästen, durch die keine Leitung laufen darf (die eigenen Enden ausgenommen)</param>
    public static void Route(List<Wire> wires, IList<(double A, double B)> zones, IList<(string Id, Rect R)> blocks)
    {
        foreach (var g in wires.GroupBy(w => w.From))
        {
            var l = g.OrderBy(w => w.Q.Y).ThenBy(w => w.Q.X).ToList();
            for (int i = 0; i < l.Count; i++) l[i].Ds = (i - (l.Count - 1) / 2.0) * Lane;
        }
        foreach (var g in wires.GroupBy(w => w.To))
        {
            var l = g.OrderBy(w => w.Ys).ThenBy(w => w.P.X).ToList();
            for (int i = 0; i < l.Count; i++) l[i].De = (i - (l.Count - 1) / 2.0) * Lane;
        }
        var placed = new List<(Wire W, List<Seg> S)>();
        foreach (var w in wires.OrderByDescending(w => Math.Abs(w.Ye - w.Ys)).ThenBy(w => w.Id))
        {
            double best = double.MaxValue, bx = (w.P.X + w.Q.X) / 2;
            foreach (var (za, zb) in zones)
            {
                double lo = Math.Max(za, w.P.X + Fan + 6), hi = Math.Min(zb, w.Q.X - Fan - 6), mid = (za + zb) / 2;
                if (hi < lo) continue;
                for (double g = Math.Floor(lo / Grid) * Grid; g <= hi + Grid; g += Grid)
                    foreach (var off in new[] { 0, -Lane, Lane, -2 * Lane, 2 * Lane })
                    {
                        double x = g + off;
                        if (x < lo || x > hi) continue;
                        double c = Math.Abs(x - mid) * 0.02 + Math.Abs(off) / Lane * 0.5;
                        foreach (var s in Segs(w, x))
                        {
                            foreach (var (id, r) in blocks)
                                if (id != w.From && id != w.To && Hits(s, r)) c += 1000;
                            foreach (var p in placed) foreach (var t in p.S) c += Cost(s, t);
                        }
                        if (c < best) { best = c; bx = x; }
                    }
            }
            w.X = bx;
            w.Crossings = best == double.MaxValue ? 0 : (int)Math.Round(best % 1000 / 10);
            placed.Add((w, Segs(w, bx).ToList()));
        }
    }

    /// <summary>Für den Selbsttest: erstes Leitungspaar, das sich ein Stück teilt (gleiche Regel wie beim Verlegen), sonst null.</summary>
    public static string? Overlap(IReadOnlyList<Wire> ws)
    {
        for (int i = 0; i < ws.Count; i++)
            for (int k = i + 1; k < ws.Count; k++)
                foreach (var s in Segs(ws[i], ws[i].X))
                    foreach (var t in Segs(ws[k], ws[k].X))
                        if (Cost(s, t) >= 1000) return $"{ws[i].Id} / {ws[k].Id} ({(s.H ? "waagerecht" : "senkrecht")} bei {s.C:0})";
        return null;
    }

    static bool Hits(Seg s, Rect r) => s.H
        ? s.C > r.Top && s.C < r.Bottom && s.B > r.Left && s.A < r.Right
        : s.C > r.Left && s.C < r.Right && s.B > r.Top && s.A < r.Bottom;

    /// <summary>
    /// Verlauf mit runden Ecken und weichen S-Kurven an den Anschlüssen – oder eckig (Neon-Stile): 45°-Schrägen wie
    /// Leiterbahnen auf einer Platine, auch beim Auffächern am Anschluss.
    /// </summary>
    public static Geometry Geometry(Wire w, bool angular = false, double rad = 12)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            double x1 = w.P.X, y1 = w.P.Y, fx = x1 + Fan, ex = w.Q.X - Fan, ys = w.Ys, ye = w.Ye, x = w.X;
            c.BeginFigure(w.P, false, false);
            double ds = Math.Abs(ys - y1), de = Math.Abs(ye - w.Q.Y);
            if (ds > 0.5)
            {
                if (angular) { c.LineTo(new(Math.Max(x1, fx - ds - 4), y1), true, true); c.LineTo(new(fx - 4, ys), true, true); c.LineTo(new(fx, ys), true, true); }
                else c.BezierTo(new(x1 + 14, y1), new(fx - 10, ys), new(fx, ys), true, true);
            }
            else c.LineTo(new(fx, ys), true, true);
            double dy = ye - ys;
            if (Math.Abs(dy) < 1) c.LineTo(new(ex, ys), true, true);
            else
            {
                double s = Math.Sign(dy), r = Math.Min(angular ? 14 : rad, Math.Abs(dy) / 2);
                r = Math.Min(r, Math.Max(2, Math.Min(x - fx, ex - x)));   // enge Spalte: Ecke nicht hinter die Auffächerung
                c.LineTo(new(x - r, ys), true, true);
                if (angular) c.LineTo(new(x, ys + s * r), true, true); else c.QuadraticBezierTo(new(x, ys), new(x, ys + s * r), true, true);
                c.LineTo(new(x, ye - s * r), true, true);
                if (angular) c.LineTo(new(x + r, ye), true, true); else c.QuadraticBezierTo(new(x, ye), new(x + r, ye), true, true);
                c.LineTo(new(ex, ye), true, true);
            }
            if (de > 0.5)
            {
                if (angular) { c.LineTo(new(ex + 4, ye), true, true); c.LineTo(new(Math.Min(w.Q.X, ex + 4 + de), w.Q.Y), true, true); c.LineTo(w.Q, true, true); }
                else c.BezierTo(new(ex + 10, ye), new(w.Q.X - 14, w.Q.Y), w.Q, true, true);
            }
            else c.LineTo(w.Q, true, true);
        }
        g.Freeze();
        return g;
    }
}
