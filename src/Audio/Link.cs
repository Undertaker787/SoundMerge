using System.Runtime.CompilerServices;

namespace SoundMerge.Audio;

/// <summary>
/// Leitung Quelle → Ziel: Ringpuffer (ein Schreiber, ein Leser) mit gleitender Abtastrate.
/// Jedes Gerät hat seinen eigenen Takt; ohne Ausgleich läuft der Puffer nach Minuten über oder leer (Knackser).
/// </summary>
public sealed class Link(object source, object sink)
{
    const int Cap = 1 << 16, Mask = Cap - 1; // Frames (1,37 s)
    readonly float[] _buf = new float[Cap * 2];
    long _w;              // geschriebene Frames
    double _r;            // Leseposition in Frames (mit Bruchteil)
    bool _primed;
    double _avg;
    float _fade, _gain;
    bool _gainInit;
    long _lastW;
    int _dry = 1 << 20;   // Frames seit dem letzten Leerlaufen

    public volatile float TargetGain = 1f;
    public int Target = 1200;               // Füllstand vor dem Lesen: 10 ms Schreibblock + 10 ms Leseblock + 5 ms Reserve
    public int Underruns, Overruns;
    public double Ratio = 1;
    public double FillMs => Math.Max(0, _avg) / 48.0;
    public object Source { get; } = source;
    public object Sink { get; } = sink;

    public unsafe void Write(float* p, int frames)
    {
        long w = _w;
        for (int i = 0; i < frames; i++)
        {
            int k = (int)((w + i) & Mask) * 2;
            _buf[k] = p[i * 2]; _buf[k + 1] = p[i * 2 + 1];
        }
        Volatile.Write(ref _w, w + frames);
    }

    public void WriteSilence(int frames)
    {
        long w = _w;
        for (int i = 0; i < frames; i++) { int k = (int)((w + i) & Mask) * 2; _buf[k] = 0; _buf[k + 1] = 0; }
        Volatile.Write(ref _w, w + frames);
    }

    /// <summary>Nur Test: lesbare Frames / rohes Lesen ohne Taktausgleich.</summary>
    public int Available => (int)(Volatile.Read(ref _w) - (long)_r);
    public int ReadRaw(Span<float> dst, int frames)
    {
        frames = Math.Min(frames, dst.Length / 2);
        long b = (long)_r;
        for (int i = 0; i < frames; i++) { int k = (int)((b + i) & Mask) * 2; dst[i * 2] = _buf[k]; dst[i * 2 + 1] = _buf[k + 1]; }
        _r = b + frames;
        return frames;
    }

    /// <summary>Mischt frames Stereo-Frames zu dst dazu. Gibt false zurück, wenn gerade nichts kommt.</summary>
    public bool MixInto(Span<float> dst, int frames)
    {
        long w = Volatile.Read(ref _w);
        double fill = w - _r;
        float gTarget = TargetGain;
        if (!_gainInit) { _gain = gTarget; _gainInit = true; }

        if (_primed && fill > Target + 9600)   // zu weit hinterher (Aussetzer im System) → aufschließen
        {
            Overruns++;
            _r = w - Target; fill = Target; _avg = Target; _fade = 0;
        }
        if (!_primed)
        {
            if (fill < Target || w == _lastW) { _lastW = w; if (_dry < 1 << 20) _dry += frames; return false; }
            // kam gleich wieder etwas, war die Quelle nur zu spät (kein Stopp) → mehr Reserve
            if (_dry < 4800) { Underruns++; if (Target < 4800) Target += 240; }
            _primed = true; _r = w - Target; fill = Target; _avg = fill; _fade = 0;
        }
        _avg += (fill - _avg) * 0.01;
        double ratio = 1 + Math.Clamp(0.005 * (_avg - Target) / Target, -0.005, 0.005);
        Ratio = ratio;

        if (fill < frames * ratio + 3)
        {
            // Quelle liefert nichts mehr (App pausiert) oder zu spät
            int avail = Math.Min(frames, Math.Max(0, (int)((fill - 3) / ratio)));
            if (avail > 0) Render(dst, avail, ratio, gTarget, true);
            _primed = false; _r = w; _lastW = w; _dry = 0;
            return avail > 0;
        }
        _lastW = w;
        Render(dst, frames, ratio, gTarget, false);
        return true;
    }

    void Render(Span<float> dst, int frames, double ratio, float gTarget, bool fadeOut)
    {
        double r = _r;
        float g = _gain, gs = (gTarget - _gain) / Math.Max(1, frames), f = _fade;
        float fo = 1f, fos = fadeOut ? 1f / frames : 0f;
        for (int i = 0; i < frames; i++)
        {
            long b = (long)r; float t = (float)(r - b);
            int i0 = (int)((b - 1) & Mask) * 2, i1 = (int)(b & Mask) * 2, i2 = (int)((b + 1) & Mask) * 2, i3 = (int)((b + 2) & Mask) * 2;
            float m = g * f * fo;
            dst[i * 2] += Herm(_buf[i0], _buf[i1], _buf[i2], _buf[i3], t) * m;
            dst[i * 2 + 1] += Herm(_buf[i0 + 1], _buf[i1 + 1], _buf[i2 + 1], _buf[i3 + 1], t) * m;
            r += ratio; g += gs; fo -= fos;
            if (f < 1f) f = Math.Min(1f, f + 1f / 192f);
        }
        _r = r; _gain = gTarget; _fade = fadeOut ? 0 : f;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static float Herm(float a, float b, float c, float d, float t)
    {
        float c1 = 0.5f * (c - a), c2 = a - 2.5f * b + 2f * c - 0.5f * d, c3 = 0.5f * (d - a) + 1.5f * (b - c);
        return ((c3 * t + c2) * t + c1) * t + b;
    }
}
