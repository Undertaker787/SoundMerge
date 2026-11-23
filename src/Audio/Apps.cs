using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace SoundMerge.Audio;

public sealed record AppInfo(string Exe, string Title, string? Path, bool Playing, bool Recording, bool HasSession);

/// <summary>Programme: wer spielt gerade Ton, welcher Prozess ist die Wurzel (Spotify, Discord, Browser haben viele).</summary>
public static class Apps
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PE32
    {
        public uint Size, Usage, Pid; public IntPtr Heap; public uint Module, Threads, Parent; public int Pri; public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Exe;
    }
    [DllImport("kernel32.dll")] static extern IntPtr CreateToolhelp32Snapshot(uint f, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr h, ref PE32 e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr h, ref PE32 e);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint a, bool i, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(IntPtr h, uint f, [Out] char[] s, ref uint n);

    public sealed record Proc(uint Pid, uint Parent, string Exe);

    public static List<Proc> Snapshot()
    {
        var res = new List<Proc>();
        var h = CreateToolhelp32Snapshot(2, 0);
        if (h == -1) return res;
        var e = new PE32 { Size = (uint)Marshal.SizeOf<PE32>() };
        for (bool ok = Process32FirstW(h, ref e); ok; ok = Process32NextW(h, ref e)) res.Add(new Proc(e.Pid, e.Parent, e.Exe.ToLowerInvariant()));
        CloseHandle(h);
        return res;
    }

    public static string? ImagePath(uint pid)
    {
        var h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return null;
        var b = new char[1024]; uint n = 1024;
        bool ok = QueryFullProcessImageNameW(h, 0, b, ref n);
        CloseHandle(h);
        return ok ? new string(b, 0, (int)n) : null;
    }

    public static List<uint> Pids(string exe, List<Proc>? snap = null)
    {
        exe = exe.ToLowerInvariant();
        return (snap ?? Snapshot()).Where(p => p.Exe == exe).Select(p => p.Pid).ToList();
    }

    /// <summary>Oberster Prozess des Programms; bei mehreren der, in dessen Baum gerade Ton läuft.</summary>
    public static uint FindRoot(string exe, List<Proc>? snap = null)
    {
        exe = exe.ToLowerInvariant();
        snap ??= Snapshot();
        var mine = snap.Where(p => p.Exe == exe).ToDictionary(p => p.Pid);
        if (mine.Count == 0) return 0;
        var roots = mine.Values.Where(p => !mine.ContainsKey(p.Parent)).ToList();
        if (roots.Count == 1) return roots[0].Pid;
        uint RootOf(uint pid) { for (int i = 0; i < 32 && mine.TryGetValue(pid, out var p) && mine.ContainsKey(p.Parent); i++) pid = p.Parent; return pid; }
        var hit = Sessions().FirstOrDefault(s => s.Flow == EDataFlow.Render && mine.ContainsKey(s.Pid) && s.State == 1)
               ?? Sessions().FirstOrDefault(s => s.Flow == EDataFlow.Render && mine.ContainsKey(s.Pid));
        if (hit != null) return RootOf(hit.Pid);
        // sonst der Baum mit den meisten Prozessen
        return roots.OrderByDescending(r => mine.Keys.Count(k => RootOf(k) == r.Pid)).First().Pid;
    }

    public sealed record Session(uint Pid, int State, EDataFlow Flow, string DeviceId);

    public static List<Session> Sessions()
    {
        var res = new List<Session>();
        var e = Devices.Enumerator();
        foreach (var flow in new[] { EDataFlow.Render, EDataFlow.Capture })
        {
            if (e.EnumAudioEndpoints(flow, 1, out var col) < 0) continue;
            col.GetCount(out uint n);
            for (uint i = 0; i < n; i++)
            {
                if (col.Item(i, out var d) < 0) continue;
                d.GetId(out var id);
                var iid = typeof(IAudioSessionManager2).GUID;
                if (d.Activate(ref iid, 23, IntPtr.Zero, out var o) < 0 || ((IAudioSessionManager2)o).GetSessionEnumerator(out var se) < 0) continue;
                se.GetCount(out int c);
                for (int k = 0; k < c; k++)
                {
                    if (se.GetSession(k, out var so) < 0 || so is not IAudioSessionControl2 s) continue;
                    if (s.IsSystemSoundsSession() == 0) continue;
                    s.GetProcessId(out uint pid); s.GetState(out int st);
                    if (pid != 0 && st != 2) res.Add(new Session(pid, st, flow, id));
                }
            }
        }
        return res;
    }

    /// <summary>
    /// Lautstärke der Wiedergabe-Sitzungen dieser Prozesse (wie im Windows-Lautstärkemixer). Wirkt auf das, was das
    /// Programm selbst abspielt; gibt die Zahl der erreichten Sitzungen zurück.
    /// </summary>
    public static int SetSessionVolume(ICollection<uint> pids, float volume) => SessionVolume(pids, volume, out _);

    /// <summary>Aktuelle Programm-Lautstärke (erste Sitzung), null = keine Sitzung.</summary>
    public static float? GetSessionVolume(ICollection<uint> pids) { SessionVolume(pids, null, out var v); return v; }

    static int SessionVolume(ICollection<uint> pids, float? volume, out float? current)
    {
        int n = 0; current = null;
        var e = Devices.Enumerator();
        if (e.EnumAudioEndpoints(EDataFlow.Render, 1, out var col) < 0) return 0;
        col.GetCount(out uint cnt);
        var ctx = Guid.Empty;
        for (uint i = 0; i < cnt; i++)
        {
            if (col.Item(i, out var d) < 0) continue;
            var iid = typeof(IAudioSessionManager2).GUID;
            if (d.Activate(ref iid, 23, IntPtr.Zero, out var o) < 0 || ((IAudioSessionManager2)o).GetSessionEnumerator(out var se) < 0) continue;
            se.GetCount(out int c);
            for (int k = 0; k < c; k++)
            {
                if (se.GetSession(k, out var so) < 0 || so is not IAudioSessionControl2 s) continue;
                s.GetProcessId(out uint pid);
                if (!pids.Contains(pid) || so is not ISimpleAudioVolume v) continue;
                if (current == null && v.GetMasterVolume(out var cur) >= 0) current = cur;
                if (volume is { } vol && v.SetMasterVolume(Math.Clamp(vol, 0, 1), ref ctx) >= 0) n++;
            }
        }
        return n;
    }

    /// <summary>Auswahlliste für „+ Programm“: erst mit Ton, dann alle mit Fenster.</summary>
    public static List<AppInfo> Candidates()
    {
        var snap = Snapshot().ToDictionary(p => p.Pid);
        var list = new Dictionary<string, AppInfo>();
        uint me = (uint)Environment.ProcessId;
        foreach (var s in Sessions())
        {
            if (s.Pid == me || !snap.TryGetValue(s.Pid, out var p)) continue;
            list.TryGetValue(p.Exe, out var old);
            list[p.Exe] = new AppInfo(p.Exe, old?.Title ?? Title(p.Exe, s.Pid, out var path), old?.Path ?? ImagePath(s.Pid),
                (old?.Playing ?? false) || (s.Flow == EDataFlow.Render && s.State == 1), (old?.Recording ?? false) || (s.Flow == EDataFlow.Capture && s.State == 1), true);
        }
        foreach (var pr in Process.GetProcesses())
        {
            try
            {
                if (pr.MainWindowHandle == IntPtr.Zero || pr.Id == me || string.IsNullOrWhiteSpace(pr.MainWindowTitle)) continue;
                if (!snap.TryGetValue((uint)pr.Id, out var p) || list.ContainsKey(p.Exe)) continue;
                if (p.Exe is "explorer.exe" or "textinputhost.exe" or "applicationframehost.exe" or "systemsettings.exe") continue;
                list[p.Exe] = new AppInfo(p.Exe, Title(p.Exe, p.Pid, out var path), path, false, false, false);
            }
            catch { }
            finally { pr.Dispose(); }
        }
        return list.Values.OrderByDescending(a => a.Playing || a.Recording).ThenByDescending(a => a.HasSession).ThenBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Programme, deren Dateiname nichts sagt, und Vorschläge für welche, die gerade nicht laufen.</summary>
    public static readonly (string Exe, string Title)[] Known =
    [
        ("spotify.exe", "Spotify"), ("djayapp.exe", "djay Pro"), ("opera.exe", "Opera GX"), ("chrome.exe", "Chrome"), ("firefox.exe", "Firefox"), ("msedge.exe", "Edge"),
        ("discord.exe", "Discord"), ("fortniteclient-win64-shipping.exe", "Fortnite"), ("javaw.exe", "Minecraft Java"), ("minecraft.windows.exe", "Minecraft for Windows"),
        ("voicemod.exe", "Voicemod"), ("obs64.exe", "OBS Studio"), ("vlc.exe", "VLC"), ("steam.exe", "Steam"),
    ];

    static string Title(string exe, uint pid, out string? path)
    {
        path = ImagePath(pid);
        foreach (var k in Known) if (k.Exe == exe) return k.Title;
        try
        {
            if (path != null)
            {
                var v = FileVersionInfo.GetVersionInfo(path);
                if (!string.IsNullOrWhiteSpace(v.FileDescription) && v.FileDescription.Length < 40) return v.FileDescription.Trim();
                if (!string.IsNullOrWhiteSpace(v.ProductName) && v.ProductName.Length < 40) return v.ProductName.Trim();
            }
        }
        catch { }
        var n = Path.GetFileNameWithoutExtension(exe);
        return n.Length == 0 ? exe : char.ToUpper(n[0]) + n[1..];
    }
}

/// <summary>
/// Programm → Gerät zuordnen, wie in Windows unter „Lautstärkemixer“. Windows bietet dafür keine offizielle Schnittstelle;
/// genutzt wird dieselbe interne wie von den Windows-Einstellungen. Fehlt sie, meldet Available = false.
/// </summary>
public static unsafe class AppRouting
{
    static readonly Guid[] Iids = [new("ab3d4648-e242-459f-b02f-541c70306324"), new("2a59116d-6c4f-45e0-a74f-707e3fef9258")];
    const int SlotSet = 25, SlotGet = 26;  // 3 IUnknown + 3 IInspectable + 19
    static IntPtr _f;
    static bool _tried;

    static IntPtr Factory()
    {
        if (_tried) return _f;
        _tried = true;
        const string cls = "Windows.Media.Internal.AudioPolicyConfig";
        Native.WindowsCreateString(cls, cls.Length, out var h);
        foreach (var g in Iids) { var iid = g; if (Native.RoGetActivationFactory(h, ref iid, out _f) >= 0) break; _f = IntPtr.Zero; }
        Native.WindowsDeleteString(h);
        return _f;
    }

    public static bool Available => Factory() != IntPtr.Zero;

    static string Pack(string id, EDataFlow flow)
        => @"\\?\SWD#MMDEVAPI#" + id + (flow == EDataFlow.Render ? "#{e6327cad-dcec-4949-ae8a-991e976a79d2}" : "#{2eef81be-33fa-4800-9670-1cd474972c3f}");

    static string Unpack(string s)
    {
        const string pre = @"\\?\SWD#MMDEVAPI#";
        if (s.StartsWith(pre, StringComparison.OrdinalIgnoreCase)) s = s[pre.Length..];
        int i = s.LastIndexOf("#{", StringComparison.Ordinal);
        return i > 0 ? s[..i] : s;
    }

    /// <summary>deviceId = null/"" setzt auf „Standard“ zurück.</summary>
    public static int Set(uint pid, EDataFlow flow, string? deviceId)
    {
        var f = Factory();
        if (f == IntPtr.Zero) return unchecked((int)0x80004002);
        IntPtr h = IntPtr.Zero;
        if (!string.IsNullOrEmpty(deviceId)) { var s = Pack(deviceId, flow); Native.WindowsCreateString(s, s.Length, out h); }
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, int, int, IntPtr, int>)(*(void***)f)[SlotSet];
        int hr = fn(f, pid, (int)flow, (int)ERole.Multimedia, h);
        int hr2 = fn(f, pid, (int)flow, (int)ERole.Console, h);
        fn(f, pid, (int)flow, (int)ERole.Communications, h);
        if (h != IntPtr.Zero) Native.WindowsDeleteString(h);
        return hr < 0 ? hr : hr2;
    }

    /// <summary>Aktuelle Zuordnung; "" = Standard, null = nicht abfragbar.</summary>
    public static string? Get(uint pid, EDataFlow flow)
    {
        var f = Factory();
        if (f == IntPtr.Zero) return null;
        IntPtr h;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, int, int, IntPtr*, int>)(*(void***)f)[SlotGet];
        int hr = fn(f, pid, (int)flow, (int)ERole.Multimedia, &h);
        if (hr < 0) return null;
        if (h == IntPtr.Zero) return "";
        var p = Native.WindowsGetStringRawBuffer(h, out uint n);
        var s = Marshal.PtrToStringUni(p, (int)n);
        Native.WindowsDeleteString(h);
        return Unpack(s);
    }
}
