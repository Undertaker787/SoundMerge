using System.Runtime.InteropServices;

namespace SoundMerge.Audio;

public enum SourceKind { Mic, Loopback, App, Tone }

/// <summary>Gemeinsames Gerüst: eigener Audio-Thread, sauberes Stoppen, Fehlertext.</summary>
public abstract class AudioStream
{
    Thread? _t;
    volatile bool _stop;
    readonly ManualResetEventSlim _started = new(false);
    volatile string? _error;
    volatile bool _running;

    public string Key { get; protected init; } = "";
    public string? Error => _error;
    public int ErrorCode { get; private set; }
    public bool Running => _running;
    protected bool Stopping => _stop;
    float _peak;

    protected void Meter(float p) { if (p > _peak) _peak = p; }
    /// <summary>Spitzenpegel seit der letzten Abfrage.</summary>
    public float TakePeak() { float p = _peak; _peak = 0; return p; }

    public bool Start(int waitMs = 3000)
    {
        _t = new Thread(Body) { IsBackground = true, Name = "audio " + Key, Priority = ThreadPriority.Highest };
        _t.SetApartmentState(ApartmentState.MTA);
        _t.Start();
        _started.Wait(waitMs);
        return _running;
    }

    public void Stop()
    {
        _stop = true;
        if (_t is { IsAlive: true }) _t.Join(1500);
        _running = false;
    }

    protected void Ready() { _running = true; _started.Set(); }

    void Body()
    {
        IntPtr mm = IntPtr.Zero;
        try
        {
            uint idx = 0;
            mm = Native.AvSetMmThreadCharacteristicsW("Pro Audio", ref idx);
            Run();
        }
        catch (Exception ex)
        {
            _error = ex.Message;
            ErrorCode = (ex as AudioError)?.Code ?? 0;
            if (ex is not AudioError) Log.Write("Audio-Thread " + Key, ex);
        }
        finally
        {
            if (mm != IntPtr.Zero) Native.AvRevertMmThreadCharacteristics(mm);
            _running = false;
            _started.Set();
        }
    }

    protected abstract void Run();

    protected static unsafe void Init(IAudioClient c, uint flags, long dur, string what)
    {
        var f = WaveFormatExtensible.Float48k2();
        Native.Check(c.Initialize(0, flags, dur, 0, (IntPtr)(&f), IntPtr.Zero), what);
    }

    protected static IAudioClient Activate(string deviceId)
    {
        var iid = typeof(IAudioClient).GUID;
        Native.Check(Devices.Open(deviceId).Activate(ref iid, 23, IntPtr.Zero, out var o), "Gerät öffnen");
        return (IAudioClient)o;
    }

    protected static T Service<T>(IAudioClient c)
    {
        var iid = typeof(T).GUID;
        Native.Check(c.GetService(ref iid, out var o), typeof(T).Name);
        return (T)o;
    }
}

/// <summary>Aufnahme: Mikrofon, Mitschnitt eines Wiedergabegeräts oder Ton eines einzelnen Programms.</summary>
public sealed class Source : AudioStream
{
    readonly SourceKind _kind;
    readonly string _deviceId;
    readonly uint _pid;
    readonly float _freq, _amp;
    volatile Link[] _links = [];

    Source(string key, SourceKind kind, string device, uint pid, float freq, float amp)
    { Key = key; _kind = kind; _deviceId = device; _pid = pid; _freq = freq; _amp = amp; }

    public static Source Mic(string key, string id) => new(key, SourceKind.Mic, id, 0, 0, 0);
    public static Source Loopback(string key, string id) => new(key, SourceKind.Loopback, id, 0, 0, 0);
    public static Source App(string key, uint pid) => new(key, SourceKind.App, "", pid, 0, 0);
    public static Source Tone(string key, float freq, float amp) => new(key, SourceKind.Tone, "", 0, freq, amp);

    public uint Pid => _pid;
    public long FramesIn;
    /// <summary>Lücken, die Windows selbst meldet (Aufnahme kam nicht hinterher).</summary>
    public int Gaps;

    public void SetLinks(Link[] links) => _links = links;

    /// <summary>Nur Diagnose: Stream-Kategorie (3 = Kommunikation) – so öffnen Sprachchats ihr Mikro, und Windows
    /// schaltet dann seine Sprachverarbeitung (Echo-/Rauschunterdrückung) dazu.</summary>
    public int Category;

    static unsafe void SetCategory(IAudioClient c, int category)
    {
        var props = stackalloc uint[4] { 16, 0, (uint)category, 0 };   // cbSize, bIsOffload, eCategory, Options (nicht RAW)
        Native.Check(((IAudioClient2)c).SetClientProperties((IntPtr)props), "Kategorie");
    }

    protected override void Run()
    {
        if (_kind == SourceKind.Tone) { RunTone(); return; }
        var client = _kind == SourceKind.App ? ProcessLoopback.Activate(_pid) : Activate(_deviceId);
        if (Category != 0 && _kind == SourceKind.Mic) SetCategory(client, Category);
        uint flags = Native.EVENT | Native.AUTOCONVERT | Native.SRC_QUALITY;
        if (_kind != SourceKind.Mic) flags |= Native.LOOPBACK;
        Init(client, flags, 400_000, "Aufnahme");
        var cap = Service<IAudioCaptureClient>(client);
        using var evt = new AutoResetEvent(false);
        Native.Check(client.SetEventHandle(evt.SafeWaitHandle.DangerousGetHandle()), "Ereignis");
        Native.Check(client.Start(), "Aufnahme starten");
        Ready();
        try { while (!Stopping) { evt.WaitOne(100); Drain(cap); } }
        finally { client.Stop(); Marshal.FinalReleaseComObject(cap); Marshal.FinalReleaseComObject(client); }
    }

    unsafe void Drain(IAudioCaptureClient cap)
    {
        while (!Stopping)
        {
            int hr = cap.GetNextPacketSize(out uint n);
            Native.Check(hr, "Aufnahme");
            if (n == 0) return;
            Native.Check(cap.GetBuffer(out var data, out n, out uint flags, out _, out _), "Aufnahme");
            if (n > 0)
            {
                var links = _links;
                if ((flags & 1) != 0 && FramesIn > 0) Gaps++;
                FramesIn += n;
                if ((flags & 2) != 0) { foreach (var l in links) l.WriteSilence((int)n); }
                else
                {
                    float* p = (float*)data;
                    float pk = 0;
                    for (int i = 0; i < n * 2; i++) { float a = Math.Abs(p[i]); if (a > pk) pk = a; }
                    Meter(pk);
                    foreach (var l in links) l.Write(p, (int)n);
                }
            }
            cap.ReleaseBuffer(n);
        }
    }

    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);

    unsafe void RunTone()   // nur für den Selbsttest
    {
        timeBeginPeriod(1);   // sonst kommt der Testton in 15-ms-Schüben
        Ready();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long done = 0; double ph = 0;
        float* b = stackalloc float[960];
        while (!Stopping)
        {
            while (done < sw.ElapsedTicks * 48000.0 / System.Diagnostics.Stopwatch.Frequency)
            {
                for (int i = 0; i < 480; i++) { b[i * 2] = b[i * 2 + 1] = _amp * (float)Math.Sin(ph); ph += 2 * Math.PI * _freq / 48000; }
                Meter(_amp);
                foreach (var l in _links) l.Write(b, 480);
                done += 480; FramesIn += 480;
            }
            Thread.Sleep(1);
        }
    }
}

/// <summary>Wiedergabe auf ein Gerät (auch auf ein virtuelles Kabel): mischt alle ankommenden Leitungen.</summary>
public sealed class Sink : AudioStream
{
    readonly string _deviceId;
    volatile Link[] _links = [];
    float _lim = 1f;
    float _gain = 1f;
    long _lastFill;
    public volatile float Gain = 1f;
    public double BufferMs { get; private set; }
    /// <summary>Wiedergabepuffer war leer, bevor nachgefüllt wurde.</summary>
    public int Starved;
    public double MaxWakeMs;

    public Sink(string key, string deviceId) { Key = key; _deviceId = deviceId; }

    public void SetLinks(Link[] links) => _links = links;

    /// <summary>Nur Messung: erzeugt den Ton direkt im Wiedergabe-Thread (ohne Leitung und Mischer).</summary>
    public Action<float[], int>? Generator;
    readonly float[] _gen = new float[9600];

    protected override void Run()
    {
        var client = Activate(_deviceId);
        Init(client, Native.EVENT | Native.AUTOCONVERT | Native.SRC_QUALITY, 320_000, "Wiedergabe");
        Native.Check(client.GetBufferSize(out uint size), "Puffer");
        BufferMs = size / 48.0;
        var ren = Service<IAudioRenderClient>(client);
        using var evt = new AutoResetEvent(false);
        Native.Check(client.SetEventHandle(evt.SafeWaitHandle.DangerousGetHandle()), "Ereignis");
        Native.Check(ren.GetBuffer(size, out _), "Puffer");
        ren.ReleaseBuffer(size, 2);
        Native.Check(client.Start(), "Wiedergabe starten");
        Ready();
        try
        {
            while (!Stopping)
            {
                if (!evt.WaitOne(200)) { Native.Check(client.GetCurrentPadding(out _), "Wiedergabe"); continue; }
                Fill(client, ren, size);
            }
        }
        finally { client.Stop(); Marshal.FinalReleaseComObject(ren); Marshal.FinalReleaseComObject(client); }
    }

    unsafe void Fill(IAudioClient client, IAudioRenderClient ren, uint size)
    {
        Native.Check(client.GetCurrentPadding(out uint pad), "Wiedergabe");
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_lastFill != 0) { double ms = (now - _lastFill) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; if (ms > MaxWakeMs) MaxWakeMs = ms; if (pad == 0) Starved++; }
        _lastFill = now;
        int n = (int)(size - pad);
        if (n <= 0) return;
        Native.Check(ren.GetBuffer((uint)n, out var data), "Wiedergabe");
        var dst = new Span<float>((void*)data, n * 2);
        dst.Clear();
        bool any = false;
        foreach (var l in _links) any |= l.MixInto(dst, n);
        if (Generator is { } gen) { gen(_gen, n); _gen.AsSpan(0, n * 2).CopyTo(dst); any = true; }
        if (any) Limit(dst, n);
        ren.ReleaseBuffer((uint)n, any ? 0u : 2u);
    }

    /// <summary>Begrenzer: mehrere Quellen zusammen dürfen nicht übersteuern (Decke −0,5 dB).</summary>
    void Limit(Span<float> d, int n)
    {
        const float ceil = 0.944f;
        float g = _lim, pk = 0, gain = _gain, gs = (Gain - _gain) / n;
        for (int i = 0; i < n; i++)
        {
            float l = d[i * 2] * gain, r = d[i * 2 + 1] * gain;
            gain += gs;
            float a = Math.Max(Math.Abs(l), Math.Abs(r));
            float want = a > ceil ? ceil / a : 1f;
            g = want < g ? want : g + (1f - g) * 0.0004f;   // sofort runter, ~50 ms wieder hoch
            if (g > want) g = want;
            d[i * 2] = l * g; d[i * 2 + 1] = r * g;
            a *= g; if (a > pk) pk = a;
        }
        _lim = g; _gain = Gain;
        Meter(pk);
    }
}

/// <summary>Ton eines Programms samt Unterprozessen mitschneiden (Windows 10 2004+), ohne Treiber.</summary>
public static class ProcessLoopback
{
    [StructLayout(LayoutKind.Sequential)]
    struct Params { public int Type; public uint Pid; public int Mode; }

    sealed class Handler : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        public readonly ManualResetEventSlim Done = new(false);
        public object? Result; public int Code;
        public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation op)
        {
            try { int hr = op.GetActivateResult(out int code, out var o); Code = hr < 0 ? hr : code; Result = o; }
            catch (Exception ex) { Code = ex.HResult; }
            finally { Done.Set(); }
        }
    }

    public static unsafe IAudioClient Activate(uint pid)
    {
        var p = new Params { Type = 1, Pid = pid, Mode = 0 };
        var pv = new PropVar { Vt = 65, A = sizeof(Params), B = (IntPtr)(&p) };   // VT_BLOB
        var iid = typeof(IAudioClient).GUID;
        var h = new Handler();
        Native.Check(Native.ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref iid, (IntPtr)(&pv), h, out var op), "Programm-Mitschnitt");
        if (!h.Done.Wait(4000)) throw new AudioError(0, "Programm-Mitschnitt: keine Antwort von Windows");
        Marshal.FinalReleaseComObject(op);   // hält sonst den Mitschnitt bis zur nächsten Speicherbereinigung offen
        Native.Check(h.Code, "Programm-Mitschnitt");
        return (IAudioClient)h.Result!;
    }
}
