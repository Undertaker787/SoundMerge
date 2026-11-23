using System.Runtime.InteropServices;

namespace SoundMerge.Audio;

public sealed record DeviceInfo(string Id, string Name, string Description, string Adapter, EDataFlow Flow, bool IsDefault, bool IsDefaultComm);

/// <summary>Audio-Geräte auflisten (nur aktive).</summary>
public static class Devices
{
    static readonly PropKey KFriendly = new("a45c254e-df1c-4efd-8020-67d146a850e0", 14);
    static readonly PropKey KDesc = new("a45c254e-df1c-4efd-8020-67d146a850e0", 2);
    static readonly PropKey KAdapter = new("b3f8fa53-0004-438e-9003-51a46e139bfc", 6);

    public static IMMDeviceEnumerator Enumerator() => (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();

    public static IMMDevice Open(string id)
    {
        Native.Check(Enumerator().GetDevice(id, out var d), "Gerät");
        return d;
    }

    public static List<DeviceInfo> List()
    {
        var e = Enumerator();
        var res = new List<DeviceInfo>();
        foreach (var flow in new[] { EDataFlow.Capture, EDataFlow.Render })
        {
            string? def = DefaultId(e, flow, ERole.Multimedia), comm = DefaultId(e, flow, ERole.Communications);
            if (e.EnumAudioEndpoints(flow, 1, out var col) < 0) continue;
            col.GetCount(out uint n);
            for (uint i = 0; i < n; i++)
            {
                if (col.Item(i, out var d) < 0 || d.GetId(out var id) < 0 || d.OpenPropertyStore(0, out var ps) < 0) continue;
                res.Add(new DeviceInfo(id, Str(ps, KFriendly) ?? id, Str(ps, KDesc) ?? "", Str(ps, KAdapter) ?? "", flow, id == def, id == comm));
            }
        }
        return res;
    }

    static string? DefaultId(IMMDeviceEnumerator e, EDataFlow f, ERole r)
        => e.GetDefaultAudioEndpoint(f, r, out var d) >= 0 && d.GetId(out var id) >= 0 ? id : null;

    static string? Str(IPropertyStore ps, PropKey k)
    {
        if (ps.GetValue(ref k, out var v) < 0) return null;
        string? s = v.Vt == 31 ? Marshal.PtrToStringUni(v.A) : null;
        Native.PropVariantClear(ref v);
        return s;
    }

    /// <summary>Virtuelle Kabel: Wiedergabe-Seite → passende Aufnahme-Seite (VB-CABLE, A/B/C/D, Voicemeeter, VAC …).</summary>
    public static DeviceInfo? CablePartner(DeviceInfo render, IEnumerable<DeviceInfo> all)
    {
        if (render.Flow != EDataFlow.Render || !IsVirtualCable(render)) return null;
        if (IsSecondInput(render)) return null;
        return all.FirstOrDefault(d => d.Flow == EDataFlow.Capture && d.Adapter == render.Adapter);
    }

    /// <summary>„CABLE In 16ch“ ist nur ein zweiter Eingang desselben Kabels.</summary>
    public static bool IsSecondInput(DeviceInfo d) => IsVirtualCable(d) && d.Description.Contains("16ch", StringComparison.OrdinalIgnoreCase);

    public static bool IsVirtualCable(DeviceInfo d)
        => Has(d, "VB-Audio") || Has(d, "Virtual Audio Cable") || Has(d, "Voicemeeter") || Has(d, "Virtual Audio Driver");

    public static bool IsVirtual(DeviceInfo d) => IsVirtualCable(d) || Has(d, "virtual");

    static bool Has(DeviceInfo d, string s) => d.Adapter.Contains(s, StringComparison.OrdinalIgnoreCase);
}
