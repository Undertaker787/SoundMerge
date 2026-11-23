# Legt SoundMerge.lnk im Projektordner an (eigenes Symbol, gleiche AppUserModelID wie die App).
# Datei ist UTF-8 MIT BOM gespeichert. C# hier bewusst nur Version 5 (Add-Type).
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Definition)
$appId = 'SoundMerge.App'
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
namespace SoundMergeSetup {
  [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IShellLinkW {
    void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder f, int cch, IntPtr pfd, uint fl);
    void GetIDList(out IntPtr ppidl); void SetIDList(IntPtr pidl);
    void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int cch); void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string s);
    void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int cch); void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string s);
    void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int cch); void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string s);
    void GetHotkey(out short h); void SetHotkey(short h); void GetShowCmd(out int c); void SetShowCmd(int c);
    void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int cch, out int i); void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string s, int i);
    void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string s, uint r); void Resolve(IntPtr h, uint f); void SetPath([MarshalAs(UnmanagedType.LPWStr)] string s);
  }
  [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IPropertyStore {
    void GetCount(out uint c); void GetAt(uint i, out PropKey k); void GetValue(ref PropKey k, out PropVar v); void SetValue(ref PropKey k, ref PropVar v); void Commit();
  }
  [StructLayout(LayoutKind.Sequential, Pack = 4)] public struct PropKey { public Guid fmtid; public uint pid; }
  [StructLayout(LayoutKind.Explicit)] public struct PropVar { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public IntPtr p; }
  [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class CShellLink { }
  public static class Lnk {
    public static void Create(string lnk, string target, string args, string workdir, string icon, string appId, string desc) {
      IShellLinkW link = (IShellLinkW)new CShellLink();
      link.SetPath(target); link.SetArguments(args); link.SetWorkingDirectory(workdir); link.SetIconLocation(icon, 0); link.SetDescription(desc); link.SetShowCmd(1);
      IPropertyStore store = (IPropertyStore)link;
      PropKey key = new PropKey(); key.fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"); key.pid = 5;
      PropVar pv = new PropVar(); pv.vt = 31; pv.p = Marshal.StringToCoTaskMemUni(appId);
      store.SetValue(ref key, ref pv); store.Commit(); Marshal.FreeCoTaskMem(pv.p);
      ((IPersistFile)link).Save(lnk, true);
    }
  }
}
"@
$exe = Join-Path $root 'app\SoundMerge.exe'
if (-not (Test-Path $exe)) { throw "Erst veröffentlichen: dotnet publish -c Release -o app" }
$lnk = Join-Path $root 'SoundMerge.lnk'
[SoundMergeSetup.Lnk]::Create($lnk, $exe, '', $root, (Join-Path $root 'assets\icon.ico'), $appId, 'SoundMerge - Audio zusammenführen')
Write-Output ("Verknüpfung angelegt: " + $lnk)
