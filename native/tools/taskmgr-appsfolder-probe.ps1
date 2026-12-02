# taskmgr-appsfolder-probe.ps1 (lane taskmgr-fallback): does the Windows Task Manager AppsFolder id that the first
# Ctrl+Shift+Esc fallback opened (6f678a84: TaskMgrFeature.WindowsTaskMgrApp through the sidecar's "launch" verb =
# ShellExecuteEx on "shell:AppsFolder\<id>", sidecar/Apps.cs:786-795) RESOLVE on this machine? A fact for the record:
# it did NOT on Windows 11 build 26300 (0x80070002), so the fallback now runs System32\Taskmgr.exe (31131cfd); the
# line also says whether that exe is on disk.
#
# It PARSES the id the way the sidecar's own read does (SHCreateItemFromParsingName + the item's display name,
# sidecar/Apps.cs:476-481) on an STA thread. It NEVER launches, opens or invokes anything.
#
# Usage: taskmgr-appsfolder-probe.ps1     (Windows PowerShell 5.1 or pwsh; reads only)
# Prints exactly one line and always exits 0 (a log line for the run, never a failure):
#   TASKMGR-APPSFOLDER: resolves (shell:AppsFolder\<id>; name '<display name>'; Taskmgr.exe on disk: yes|no)
#   TASKMGR-APPSFOLDER: does NOT resolve (shell:AppsFolder\<id>; <why>; Taskmgr.exe on disk: yes|no)
#   TASKMGR-APPSFOLDER: could not check (<why>)
$ErrorActionPreference = 'Stop'
$id = '{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\Taskmgr.exe'   # = 6f678a84's TaskMgrFeature.WindowsTaskMgrApp
$path = 'shell:AppsFolder\' + $id
try {
  $exe = Join-Path $env:SystemRoot 'System32\Taskmgr.exe'
  $onDisk = if (Test-Path -LiteralPath $exe) { 'yes' } else { 'no' }
  if (-not ('MantleTmProbe' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Threading;

public static class MantleTmProbe {
  [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  public interface IShellItem {
    void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
    void GetParent(out IShellItem ppsi);
    void GetDisplayName(uint sigdnName, out IntPtr ppszName);
    void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
    void Compare(IShellItem psi, uint hint, out int piOrder);
  }

  [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
  static extern int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, ref Guid riid,
    [MarshalAs(UnmanagedType.IUnknown)] out object ppv);

  // null = resolved (name set); otherwise why not. Runs on its own STA thread: the AppsFolder is apartment-threaded.
  public static string Resolve(string path, out string name) {
    string why = "timed out after 10 s", got = null;
    var t = new Thread(() => {
      object raw = null;
      try {
        Guid iid = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");
        int hr = SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out raw);
        if (hr != 0 || raw == null) { why = "SHCreateItemFromParsingName HRESULT 0x" + hr.ToString("X8"); return; }
        var item = raw as IShellItem;
        if (item == null) { why = "the shell returned something that is not a shell item"; return; }
        IntPtr p;
        item.GetDisplayName(0x00000000u, out p);   // SIGDN_NORMALDISPLAY
        try { got = Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); }
        why = null;
      } catch (Exception e) {
        why = e.GetType().Name + " 0x" + Marshal.GetHRForException(e).ToString("X8");
      } finally {
        if (raw != null && Marshal.IsComObject(raw)) Marshal.ReleaseComObject(raw);
      }
    });
    t.SetApartmentState(ApartmentState.STA);
    t.IsBackground = true;
    t.Start();
    if (!t.Join(10000)) { name = null; return "timed out after 10 s"; }
    name = got;
    return why;
  }
}
'@
  }
  $name = $null
  $why = [MantleTmProbe]::Resolve($path, [ref]$name)
  if ($null -eq $why) {
    Write-Output ("TASKMGR-APPSFOLDER: resolves ($path; name '$name'; Taskmgr.exe on disk: $onDisk)")
  } else {
    Write-Output ("TASKMGR-APPSFOLDER: does NOT resolve ($path; $why; Taskmgr.exe on disk: $onDisk)")
  }
} catch {
  Write-Output ("TASKMGR-APPSFOLDER: could not check (" + ($_.Exception.Message -replace '\s+', ' ') + ")")
}
exit 0
