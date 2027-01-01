# native/installer/ci-install-test.ps1 - the install test of native Mantle's Mantle-Setup.exe. Lane n-install.
#
# RUNS ON A THROWAWAY GITHUB RUNNER ONLY (native/installer/ci-installer.ps1 builds the installer and calls this). It installs Mantle, starts it live,
# quits, updates and removes it, and changes the machine's script policy. Anywhere else it refuses at once: the refusal
# below is the first thing that runs, before anything is read or changed, and a Core test plays it.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File native/installer/ci-install-test.ps1 -Setup <Mantle-Setup.exe>
#              -ElectronSetup <the published Electron Mantle-Setup.exe> -ShortWaitSetup <the same setup with a 45 s wait> [-Out <dir>]
#
# Every check prints "ok" or "FAIL" (one that this PC cannot answer: "NOT CHECKED", counted as neither).
# The last line is the summary: "INSTALL TEST: n passed, m failed" (exit 0 / 1), or
# "INSTALL TEST: REFUSED (<why>)" (exit 3). The taskbar's state is read before anything is installed and must read the
# same after every way out: quit, restore, refusal, update, uninstall.
#
# Windows PowerShell 5.1 (no ternary, no &&).
param(
  [string]$Setup = '',
  [string]$ElectronSetup = '',
  [string]$ShortWaitSetup = '',
  [string]$Out = 'native\out\install-test'
)
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
  Write-Output 'INSTALL TEST: REFUSED (this is not a throwaway GitHub runner. The test installs, starts and removes Mantle and changes the script policy, so it never runs on a PC someone uses. Nothing was read or changed.)'
  exit 3
}

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$Out = (Resolve-Path -LiteralPath $Out).Path
$script:passed = 0
$script:failed = New-Object System.Collections.ArrayList
# Write-Host everywhere: a function's own output is its answer, and a printed line must never become part of it.
function Say([string]$text) { Write-Host $text }
function Step([string]$text) { Say ''; Say "== $text" }
function Check([string]$name, $ok, [string]$detail = '') {
  if ($ok -is [bool] -and $ok) { $script:passed++; Say "ok   $name"; return }
  if ($ok -isnot [bool]) { $detail = "the check gave no yes or no; $detail" }
  [void]$script:failed.Add($name)
  Say "FAIL $name$(if ($detail) { " -- $detail" })"
}

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
public static class MantleCi {
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  [StructLayout(LayoutKind.Sequential)] public struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint msg; public uint edge; public RECT rc; public IntPtr lParam; }
  [DllImport("shell32.dll")] static extern UIntPtr SHAppBarMessage(uint msg, ref APPBARDATA d);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string c, string t);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] static extern bool GetClipCursor(out RECT r);
  [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint a, uint b, ref RECT r, uint c);
  [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
  public static bool AutoHide() { return (Abm() & 1) == 1; }
  static uint Abm() { APPBARDATA d = new APPBARDATA(); d.cbSize = Marshal.SizeOf(typeof(APPBARDATA)); return (uint)SHAppBarMessage(4, ref d); }   // ABM_GETSTATE
  public static string State() {
    IntPtr tray = FindWindow("Shell_TrayWnd", null);
    RECT clip; GetClipCursor(out clip);
    RECT wa = new RECT(); SystemParametersInfo(0x30, 0, ref wa, 0);   // SPI_GETWORKAREA
    return String.Format("tray={0} visible={1} abm={2} clip={3},{4},{5},{6} workarea={7},{8},{9},{10} screen={11}x{12}",
      tray != IntPtr.Zero, tray != IntPtr.Zero && IsWindowVisible(tray), Abm(), clip.L, clip.T, clip.R, clip.B,
      wa.L, wa.T, wa.R, wa.B, GetSystemMetrics(0), GetSystemMetrics(1));
  }

  // The buttons of Windows' own dialogs (Press-InDialog). Nothing here waits on the other program for longer than 2 s.
  [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
  delegate bool EachWindow(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
  [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint how);
  [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EachWindow each, IntPtr l);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder text, int size);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, StringBuilder l, uint how, uint ms, out UIntPtr result);
  [DllImport("user32.dll", SetLastError = true)] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int t, uint flags);
  [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
  [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] static extern void mouse_event(uint what, uint x, uint y, uint data, UIntPtr extra);
  public static IntPtr Top(IntPtr h) { return GetAncestor(h, 2); }                       // GA_ROOT
  public static bool Alive(IntPtr h) { return IsWindow(h) && IsWindowVisible(h); }
  static bool IsButton(IntPtr h) { StringBuilder c = new StringBuilder(64); GetClassName(h, c, c.Capacity); return c.ToString() == "Button"; }
  static string TextOf(IntPtr h) {
    StringBuilder t = new StringBuilder(256); UIntPtr r;
    SendMessageTimeout(h, 0x000D, new IntPtr(t.Capacity), t, 2, 2000, out r);             // WM_GETTEXT, SMTO_ABORTIFHUNG
    return t.ToString().Replace("&", "").Trim();
  }
  // The button's own window: the one given when it is a Button, else the visible Button with this text inside it.
  public static IntPtr ButtonIn(IntPtr h, string text) {
    if (h == IntPtr.Zero) return h;
    if (IsButton(h)) return h;
    IntPtr hit = IntPtr.Zero;
    EnumChildWindows(h, delegate(IntPtr c, IntPtr l) {
      if (!IsButton(c) || !IsWindowVisible(c) || TextOf(c) != text) return true;
      hit = c; return false;
    }, IntPtr.Zero);
    return hit;
  }
  public static void Front(IntPtr dialog) {
    SetWindowPos(dialog, new IntPtr(-1), 0, 0, 0, 0, 0x4003);                              // HWND_TOPMOST; no size, no move, async
    SetForegroundWindow(dialog);
    Thread.Sleep(300);
  }
  // Posted, not sent: a press that opens the next dialog must not hold this test.
  public static bool Click(IntPtr button) { return PostMessage(button, 0x00F5, IntPtr.Zero, IntPtr.Zero); }   // BM_CLICK
  // A real click, only when the dialog is what lies under that point. '' = clicked, else why not.
  public static string MouseClick(int x, int y, IntPtr dialog) {
    POINT p = new POINT(); p.X = x; p.Y = y;
    if (Top(WindowFromPoint(p)) != dialog) return "another window lies over it";
    if (!SetCursorPos(x, y)) return "the mouse could not be moved there";
    Thread.Sleep(100);
    mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero); Thread.Sleep(80); mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);   // left down, up
    return "";
  }
}
'@

$native = Split-Path -Parent $PSScriptRoot
$want = ([System.IO.File]::ReadAllText((Join-Path $native 'VERSION'))).Trim()
$electronWant = '0.1.1'                     # the release ci-installer.ps1 pins; a Core test holds the two together
$inst = Join-Path $env:LOCALAPPDATA 'Programs\Mantle'
$prefix = $inst.ToLowerInvariant() + '\'
$exe = Join-Path $inst 'MantleNative.exe'
$electronExe = Join-Path $inst 'Mantle.exe'
$uninstaller = Join-Path $inst 'Uninstall Mantle.exe'
$restoreScript = Join-Path $inst 'tools\restore-windows-native.ps1'
$menu = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Mantle'
$menuMantle = Join-Path $menu 'Mantle.lnk'
$menuRestore = Join-Path $menu 'Restore Windows taskbar.lnk'
$profileDir = Join-Path $env:APPDATA 'mantle'
$consent = Join-Path $profileDir 'installed-consent.json'
$log = Join-Path $profileDir 'mantle-native.log'
$electronLog = Join-Path $profileDir 'mantle.log'
$askLog = Join-Path $env:TEMP 'mantle-first-start\mantle-native.log'
$keep = Join-Path $profileDir 'ci-keep.txt'
$appGuid = '6b253e02-56ab-5d06-b1b5-edd7544af494'

# ---------------------------------------------------------------- what is running, and how it is ended
function From-Install { @(Get-CimInstance Win32_Process | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.ToLowerInvariant().StartsWith($prefix) }) }
function Running([string]$name) { @(From-Install | Where-Object { $_.Name -ieq $name }) }
function Wait-Until([int]$seconds, [scriptblock]$test) {
  $end = (Get-Date).AddSeconds($seconds)
  do { if (& $test) { return $true }; Start-Sleep -Milliseconds 500 } while ((Get-Date) -lt $end)
  return $false
}
function Wait-Gone([int]$seconds) { Wait-Until $seconds { @(From-Install).Count -eq 0 } }
# Only the clean-up after a failed check. Each through one open handle, after its program file was read from it.
function End-Leftovers {
  foreach ($found in From-Install) {
    $p = $null
    try {
      $p = [System.Diagnostics.Process]::GetProcessById([int]$found.ProcessId)
      $null = $p.Handle
      if ($p.MainModule.FileName.ToLowerInvariant().StartsWith($prefix)) { $p.Kill(); [void]$p.WaitForExit(10000) }
    } catch {
      # gone between the list and here (a program's own helpers end with it): that is what was wanted
      $why = $_.Exception.Message
      if (Get-Process -Id $found.ProcessId -ErrorAction SilentlyContinue) { Say "a leftover could not be ended: $($found.Name): $why" }
    }
    finally { if ($p) { $p.Dispose() } }
  }
}
# Runs a program and gives its exit code, or -999 when it did not end in time.
function Run-Program([string]$file, [string]$arguments, [int]$seconds) {
  $more = @{}
  if ($arguments) { $more.ArgumentList = $arguments }
  $p = Start-Process -FilePath $file -PassThru @more
  $null = $p.Handle                        # without it Windows PowerShell loses the exit code
  if (-not $p.WaitForExit($seconds * 1000)) { return -999 }
  return $p.ExitCode
}
function Wait-Baseline([string]$why) {
  $same = Wait-Until 45 { [MantleCi]::State() -eq $script:baseline }
  Check "Windows' taskbar and work area are as before Mantle ($why)" $same "now: $([MantleCi]::State()) | before: $script:baseline"
}
function Get-LogonTask([string]$name) {
  $s = New-Object -ComObject Schedule.Service
  $s.Connect()
  @($s.GetFolder('\').GetTasks(1) | Where-Object { $_.Name -eq $name }) | Select-Object -First 1
}
function Task-Starts($task) { if (-not $task) { return '' }; (@($task.Definition.Actions | ForEach-Object { "$($_.Path) $($_.Arguments)" }) -join '; ') }
function Apps-Entries {
  @(Get-ChildItem 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall' -ErrorAction SilentlyContinue | Where-Object { $_.GetValue('DisplayName') -like 'Mantle*' })
}
function Tail([string]$file, [string]$what) {
  if (Test-Path -LiteralPath $file) { Say "---- the end of $what"; Get-Content -LiteralPath $file -Tail 40 | ForEach-Object { Say "  $_" } }
  else { Say "---- there is no $what" }
}
function Length-Of([string]$file) { if (Test-Path -LiteralPath $file) { return [long](Get-Item -LiteralPath $file).Length }; return [long]0 }
function Text-From([string]$file, [long]$from) {
  if (-not (Test-Path -LiteralPath $file)) { return '' }
  $fs = [System.IO.File]::Open($file, 'Open', 'Read', 'ReadWrite, Delete')
  try {
    if ($fs.Length -lt $from) { $from = 0 }   # the log was rolled over
    [void]$fs.Seek($from, 'Begin')
    return (New-Object System.IO.StreamReader($fs)).ReadToEnd()
  } finally { $fs.Dispose() }
}
function Shell-Restored {
  # null = no record; else what shell-state.json says
  $f = Join-Path $profileDir 'shell-state.json'
  if (-not (Test-Path -LiteralPath $f)) { return $null }
  try { return (Get-Content -LiteralPath $f -Raw -Encoding UTF8 | ConvertFrom-Json).restored } catch { return $null }
}
function Hash-Folder([string]$folder) {
  $sum = @{}
  foreach ($f in Get-ChildItem -LiteralPath $folder -Recurse -File -Force) { $sum[$f.FullName.Substring($folder.Length + 1)] = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash }
  return $sum
}
function Same-Folder($a, $b) {
  if ($a.Count -lt 20 -or $a.Count -ne $b.Count) { return $false }   # two empty folders prove nothing
  foreach ($k in $a.Keys) { if ($a[$k] -ne $b[$k]) { return $false } }
  return $true
}

# ---------------------------------------------------------------- windows
$tree = [System.Windows.Automation.TreeScope]
$element = [System.Windows.Automation.AutomationElement]
function Prop($property, $value) { New-Object System.Windows.Automation.PropertyCondition($property, $value) }
# What an element must be able to do to be the one that is pressed or ticked.
$canPress = $element::IsInvokePatternAvailableProperty
$canTick = $element::IsTogglePatternAvailableProperty
# The element of process $procId that has this automation id (native) or this name (Electron), or $null. With $can, only
# one that can do that: in Windows' own message box something around a button can carry the button's name. Not for a
# button of a task dialog (what Electron's questions are): there the button itself is a pane that can do nothing, so it is
# looked for by name alone and pressed with Press-InDialog.
function Find-In([int]$procId, $property, [string]$value, [int]$seconds, $can = $null) {
  $wanted = Prop $property $value
  if ($can) { $wanted = [System.Windows.Automation.AndCondition]::new([System.Windows.Automation.Condition[]]@($wanted, (Prop $can $true))) }
  $end = (Get-Date).AddSeconds($seconds)
  do {
    try {
      foreach ($w in $element::RootElement.FindAll($tree::Children, (Prop $element::ProcessIdProperty $procId))) {
        $hit = $w.FindFirst($tree::Subtree, $wanted)
        if ($hit) { return $hit }
      }
    } catch { }                            # a window that closes while it is read
    Start-Sleep -Milliseconds 500
  } while ((Get-Date) -lt $end)
  return $null
}
function By-Id([int]$procId, [string]$id, [int]$seconds, $can = $null) { Find-In $procId $element::AutomationIdProperty $id $seconds $can }
function By-Name([int]$procId, [string]$name, [int]$seconds, $can = $null) { Find-In $procId $element::NameProperty $name $seconds $can }
function All-Text([int]$procId) {
  $said = @()
  try {
    foreach ($w in $element::RootElement.FindAll($tree::Children, (Prop $element::ProcessIdProperty $procId))) {
      $said += @($w.FindAll($tree::Subtree, [System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name })
    }
  } catch { }
  return ($said -join "`n")
}
# One element in words: its kind, its name and what can be done with it.
function What-Is($e) {
  try {
    $name = "$($e.Current.Name)" -replace '\s+', ' '
    if ($name.Length -gt 60) { $name = $name.Substring(0, 60) + '...' }
    $can = @($e.GetSupportedPatterns() | ForEach-Object { $_.ProgrammaticName -replace 'PatternIdentifiers\.Pattern$', '' }) -join ','
    return "$($e.Current.ControlType.ProgrammaticName -replace '^ControlType\.', '') '$name' [$can]"
  } catch { return 'something that is gone' }
}
# Everything the program shows, in words.
function What-Shows([int]$procId) {
  $seen = @()
  try {
    foreach ($w in $element::RootElement.FindAll($tree::Children, (Prop $element::ProcessIdProperty $procId))) {
      foreach ($x in $w.FindAll($tree::Subtree, [System.Windows.Automation.Condition]::TrueCondition)) { $seen += What-Is $x }
    }
  } catch { $seen += "the rest could not be read: $($_.Exception.Message)" }
  if (-not $seen.Count) { return 'the program shows no window' }
  return "it shows $($seen.Count): $(($seen | Select-Object -First 40) -join ' | ')"
}
# A question or a complaint of the program: Windows' own dialog, or $null. A live Mantle has windows of its own, whose words
# must not be taken for one, so only the dialog's window class counts.
function Box-Of([int]$procId) {
  $a = [System.Windows.Automation.AndCondition]::new([System.Windows.Automation.Condition[]]@((Prop $element::ProcessIdProperty $procId), (Prop $element::ClassNameProperty '#32770')))
  try { return $element::RootElement.FindFirst($tree::Children, $a) } catch { return $null }
}
# For the check of an element that should be there: nothing when it is, else what the program shows instead.
function Why-Not($e, [int]$procId) { if ($e) { return '' }; return "not found; $(What-Shows $procId)" }
# A press or a tick that does not work is a failed check or a state that says why. It never ends the whole test.
function Press($e, [string]$what) {
  $why = ''
  try { $e.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() } catch { $why = "$($_.Exception.Message) $(What-Is $e)" }
  Check "$what can be pressed" ($why -eq '') $why
}
# The top window an element is in, or zero.
function Window-Of($e) {
  $at = $e
  while ($at) {
    $h = $at.Current.NativeWindowHandle
    if ($h) { return [MantleCi]::Top([IntPtr]$h) }
    $at = [System.Windows.Automation.TreeWalker]::RawViewWalker.GetParent($at)
  }
  return [IntPtr]::Zero
}
# Presses a button of one of Windows' own dialogs, whatever kind of element it is, and gives $true when the dialog is gone.
# Three ways, the plainest first; the log names the one used. One the button does not have is said and passed over. One
# that was used and left the dialog standing is a failed check, and then the next is tried.
function Press-InDialog($e, [int]$procId, [string]$what) {
  $dialog = [IntPtr]::Zero; $name = ''; $why = ''; $tried = 0
  try { $name = "$($e.Current.Name)"; $dialog = Window-Of $e } catch { $why = $_.Exception.Message }
  if ($dialog -eq [IntPtr]::Zero) { Check "$what can be pressed" $false "the dialog's window was not found. $why $(What-Is $e)"; return $false }
  foreach ($way in 'Invoke', 'BM_CLICK on its own window', 'a mouse click') {
    if (-not [MantleCi]::Alive($dialog)) { Say "$what - the dialog went after all, before another way was needed"; return $true }
    $no = ''; $used = $false; $why = ''
    try {
      if ($way -eq 'Invoke') {
        $pattern = $null
        if ($e.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) { $used = $true; $pattern.Invoke() }
        else { $no = "it cannot do that: $(What-Is $e)" }
      } elseif ($way -like 'BM_CLICK*') {
        $button = [MantleCi]::ButtonIn([IntPtr]$e.Current.NativeWindowHandle, $name)
        if ($button -eq [IntPtr]::Zero) { $button = [MantleCi]::ButtonIn($dialog, $name) }
        if ($button -eq [IntPtr]::Zero) { $no = 'the dialog has no Button window with its name' }
        else {
          [MantleCi]::Front($dialog)
          if ([MantleCi]::Click($button)) { $used = $true } else { $no = 'Windows did not take the message' }
        }
      } else {
        $r = $e.Current.BoundingRectangle
        if ($r.IsEmpty -or $r.Width -lt 1 -or $r.Height -lt 1) { $no = 'it has no place on the screen' }
        else {
          [MantleCi]::Front($dialog)
          $no = [MantleCi]::MouseClick([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2), $dialog)
          $used = $no -eq ''
        }
      }
    } catch { $why = $_.Exception.Message; if (-not $used) { $no = $why } }   # used, then an error: the dialog tells
    if (-not $used) { Say "$what - not by ${way}: $no"; continue }
    $tried++
    $gone = Wait-Until 10 { -not [MantleCi]::Alive($dialog) }
    Check "$what - pressed by $way, and the dialog is gone" $gone "$why $(if (-not $gone) { What-Shows $procId })"
    if ($gone) { return $true }
  }
  if (-not $tried) { Check "$what can be pressed" $false "no way fits. $(What-Shows $procId)" }
  return $false
}
function Toggle-State($e) {
  if (-not $e) { return 'there is no box' }
  try { return "$($e.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState)" } catch { return "unknown: $($_.Exception.Message) $(What-Is $e)" }
}
function Toggle($e) {
  if (-not $e) { return }
  try { $e.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle() } catch { Say "could not be ticked: $($_.Exception.Message) $(What-Is $e)" }
}
# A file of ours in the settings folder, which must outlive every setup and removal from here on.
function Leave-Mark {
  if (Test-Path -LiteralPath $profileDir) { Set-Content -LiteralPath $keep -Value 'made by the install test: must still be here at the end' -Encoding ascii }
  else { Say 'there is no settings folder to leave a file in, so the checks that look for that file will fail' }
}
function Answer-Hash { if (Test-Path -LiteralPath $consent) { return (Get-FileHash -LiteralPath $consent -Algorithm SHA256).Hash }; return '' }

# ---------------------------------------------------------------- steps used more than once
# Opened the way a person does: the exe with no flags. The process comes back so its window can be found.
function Open-Mantle([string]$file) { $p = Start-Process -FilePath $file -WorkingDirectory $inst -PassThru; $null = $p.Handle; return $p }
# Live = the log says so, the shell record is open, and the installed helper runs.
function Wait-Live([long]$from) {
  $up = Wait-Until 150 { Is-Live $from }
  if (-not $up) { Tail $log 'mantle-native.log'; Tail $askLog "the first-start question's log"; Say "running: $((From-Install | ForEach-Object { "$($_.Name) $($_.ProcessId)" }) -join ', '); shell record restored: $(Shell-Restored)" }
  return $up
}
function Go-Live([string]$why) {
  if (-not (Test-Path -LiteralPath $exe)) { Check "live again ($why)" $false 'native Mantle is not installed'; return }
  $from = Length-Of $log
  [void](Open-Mantle $exe)
  Check "live again ($why)" (Wait-Live $from)
}
function Clear-SetupLogs { Remove-Item -Path (Join-Path $env:TEMP 'mantle-setup-*.log') -Force -ErrorAction SilentlyContinue }
function Setup-Log([string]$which) {
  $f = Join-Path $env:TEMP "mantle-setup-$which.log"
  if (Test-Path -LiteralPath $f) { return (Get-Content -LiteralPath $f -Raw -Encoding UTF8) }
  return ''
}
function Run-Setup([string]$file, [string]$why, [int]$expect) {
  Clear-SetupLogs
  $code = Run-Program $file '/S' 600
  Check "${why}: the silent setup ends with $expect" ($code -eq $expect) "it ended with $code"
  $said = Setup-Log 'install'
  if ($said) { $said | Set-Content -LiteralPath (Join-Path $Out ("setup-" + ($why -replace '[^a-z]', '-') + '.log')) -Encoding UTF8 }
  Say-Left $why
}
# What a setup or a removal told the person it could not do. It ends well all the same, so it is a line and not a check.
function Say-Left([string]$why) { $left = Setup-Log 'left'; if ($left) { Say "$why, said to be left: $($left.Trim())" } }
function Check-NoneRuns([string]$why) { Check "$why`: nothing runs from Mantle's folder" (Wait-Gone 60) ((From-Install | ForEach-Object { $_.Name }) -join ', ') }
function Remove-Mantle([string]$why) {
  Clear-SetupLogs
  # The uninstaller copies itself to a temporary folder and goes on there: the first process ends at once with 0. So the
  # proof is the folder and the log, not that code (the refusal step reads a real exit code).
  [void](Run-Program $uninstaller '/S' 300)
  $gone = Wait-Until 180 { -not (Test-Path -LiteralPath $inst) -and -not (Test-Path -LiteralPath $menu) -and @(Apps-Entries).Count -eq 0 }
  $said = Setup-Log 'uninstall'
  $said | Set-Content -LiteralPath (Join-Path $Out ("uninstall-" + ($why -replace '[^a-z]', '-') + '.log')) -Encoding UTF8
  Check "${why}: the program folder is gone" (-not (Test-Path -LiteralPath $inst))
  Check "${why}: nothing is left beside it" (-not (Test-Path -LiteralPath "$inst.old") -and -not (Test-Path -LiteralPath "$inst.new"))
  Check "${why}: the Start menu entries are gone" (-not (Test-Path -LiteralPath $menu))
  Check "${why}: Settings > Apps no longer lists Mantle" (@(Apps-Entries).Count -eq 0 -and -not (Test-Path -LiteralPath "HKCU:\Software\$appGuid"))
  Check "${why}: no start at sign-in is left" ($null -eq (Get-LogonTask 'Mantle Native') -and $null -eq (Get-LogonTask 'Mantle'))
  Check "${why}: Mantle was asked to quit and did, and Windows was confirmed back first" (($said -match 'Mantle quit and put Windows back') -and ($said -match 'Windows is back, and nothing runs from'))
  if (-not $gone) { Say $said }
  Say-Left $why
  Check-NoneRuns $why
  Wait-Baseline $why
}

# ---------------------------------------------------------------- Mantle updating itself: /S /UPDATE=<id>
$updates = Join-Path $env:LOCALAPPDATA 'Mantle Update'
$oldMark = 'ci-old-copy.txt'                # both copies are the same build: this file, a number and a word tell the old one
$oldVersion = '0.0.9'
$never = '99.0.0'                           # an update to this one: no Mantle of this build is it, so none gives the sign of life
$insideTask = 'Mantle CI Update'
$script:word = $null                        # the result, read as soon as it is there: a Mantle that starts may clear it
function Is-Live([long]$from) {
  $t = Text-From $log $from
  ($t -match 'live shell: holding') -and ($t -match 'first frame \d+') -and ((Shell-Restored) -eq $false) -and @(Running 'Mantle.Sidecar.exe').Count -ge 1
}
# The new copy is in Mantle's place and the marked old one is beside it.
function Is-Swapped { (Test-Path -LiteralPath $exe) -and (Test-Path -LiteralPath "$inst.old\$oldMark") -and -not (Test-Path -LiteralPath (Join-Path $inst $oldMark)) }
function Nothing-Beside { -not (Test-Path -LiteralPath "$inst.old") -and -not (Test-Path -LiteralPath "$inst.new") }
function Beside { @(Get-ChildItem -LiteralPath (Split-Path -Parent $inst) -Directory -Filter 'Mantle*' | ForEach-Object { $_.Name }) -join ', ' }
function Apps-Version { "$((@(Apps-Entries) | Select-Object -First 1 | ForEach-Object { $_.GetValue('DisplayVersion') }))" }
function Apps-Text { @(Apps-Entries | ForEach-Object { $e = $_; $e.PSChildName; $e.GetValueNames() | Sort-Object | ForEach-Object { "$_=$($e.GetValue($_))" } }) -join ' | ' }
# What the entries say, not their bytes: Windows itself may touch a shortcut that was opened.
function Menu-Text {
  $s = New-Object -ComObject WScript.Shell
  @(Get-ChildItem -LiteralPath $menu -ErrorAction SilentlyContinue | Sort-Object Name | ForEach-Object { $l = $s.CreateShortcut($_.FullName); "$($_.Name): $($l.TargetPath) $($l.Arguments) in $($l.WorkingDirectory), icon $($l.IconLocation), $($l.Description)" }) -join ' | '
}
function Same-Text([string]$a, [string]$b) { $a -ne '' -and $a -ceq $b }
# Makes the installed copy the old one: a file, its number in Settings > Apps, and a word on its Start menu entry.
function Mark-Old {
  Set-Content -LiteralPath (Join-Path $inst $oldMark) -Value 'the old copy of the install test' -Encoding ascii
  Set-ItemProperty -LiteralPath "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$appGuid" -Name DisplayVersion -Value $oldVersion
  $l = (New-Object -ComObject WScript.Shell).CreateShortcut($menuMantle)
  $l.Description = 'the old copy of the install test'
  $l.Save()
}
function Clear-Updates { if (Test-Path -LiteralPath $updates) { Remove-Item -LiteralPath $updates -Recurse -Force } }
# What Mantle does before it starts the setup: the file in its own folder, and what the update is about. The new copy knows
# itself by "to" and the old one by "from", and both are this build: so an update that works comes from the made-up old
# number, and one that fails goes to a number no copy has.
function Fill-Updates([string]$file, [string]$id, [string]$to) {
  Clear-Updates
  New-Item -ItemType Directory -Path $updates | Out-Null
  Copy-Item -LiteralPath $file -Destination (Join-Path $updates 'Mantle-Setup.exe')
  $was = if ($to -eq $want) { $oldVersion } else { $want }
  $at = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
  Set-Content -LiteralPath (Join-Path $updates 'pending.json') -Encoding ascii -Value "{`"id`":`"$id`",`"from`":`"$was`",`"to`":`"$to`",`"tag`":`"v$to`",`"at`":$at}"
  $script:word = $null
  Clear-SetupLogs
}
function Start-Update([string]$file, [string]$id, [string]$to, [switch]$atLevel) {
  Fill-Updates $file $id $to
  if ($atLevel) { return (Start-AtLevel (Join-Path $updates 'Mantle-Setup.exe') "/S /UPDATE=$id" $updates) }
  $p = Start-Process -FilePath (Join-Path $updates 'Mantle-Setup.exe') -ArgumentList '/S', "/UPDATE=$id" -WorkingDirectory $updates -PassThru
  $null = $p.Handle
  return $p
}
function Read-Word([string]$id) {
  $f = Join-Path $updates "result-$id.txt"
  if (-not $script:word -and (Test-Path -LiteralPath $f)) { try { $script:word = Text-From $f 0 } catch { } }   # being written: the next look reads it. Never in the way of Mantle, which deletes it
}
# The setup's exit code, or -999. Mantle deletes the result within 5 s, so the looks are close together. $each runs at every look. One that hangs is shown and ended, so the next step can begin.
function Wait-Update($p, [string]$id, [int]$seconds, $each) {
  $end = (Get-Date).AddSeconds($seconds)
  while (-not $p.WaitForExit(50)) {
    Read-Word $id
    if ($each) { [void](& $each) }
    if ((Get-Date) -gt $end) {
      Say "the setup did not end in $seconds s; $(What-Shows $p.Id)"
      try { $p.Kill(); [void]$p.WaitForExit(10000) } catch { Say "it could not be ended: $($_.Exception.Message)" }
      return -999
    }
  }
  Read-Word $id
  return $p.ExitCode
}
# The sign of life: only the updated Mantle writes it.
function Has-Sign([string]$id) { Test-Path -LiteralPath (Join-Path $updates "up-$id") }
# What Mantle itself says became of the update, in its own log.
function Check-Said([string]$name, [long]$from, [string]$line) {
  $ok = Wait-Until 30 { (Text-From $log $from).Contains($line) }
  Check $name $ok "not in the log: $line"
  if (-not $ok) { (Text-From $log $from) -split "`r?`n" | Where-Object { $_ -match 'updates: ' } | Select-Object -Last 10 | ForEach-Object { Say "  $_" } }
}
# Mantle empties the folder when it has read the result. A setup that has not quite ended then keeps its own file there:
# Mantle says so, and the file goes at its first look for a new version, 2 minutes after the start.
function Check-Emptied([string]$name, [long]$from) {
  $empty = { @(Get-ChildItem -LiteralPath $updates -Force -ErrorAction SilentlyContinue).Count -eq 0 }
  $ok = Wait-Until 30 $empty
  if (-not $ok -and (Text-From $log $from).Contains('a file of the last update is still in use, so it is deleted later')) {
    Say 'Mantle said that a file was still in use: its next look is waited for'
    $ok = Wait-Until 180 $empty
  }
  Check $name $ok (@(Get-ChildItem -LiteralPath $updates -Force -ErrorAction SilentlyContinue | ForEach-Object { $_.Name }) -join ', ')
}
function Keep-SetupLogs([string]$why) {
  foreach ($f in Get-ChildItem -Path (Join-Path $env:TEMP 'mantle-setup-*.log') -ErrorAction SilentlyContinue) { Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $Out "update-$why-$($f.Name)") -Force }
  Say-Left "the update ($why)"
}

# Windows' list of what keeps the PC awake: how often it has this update's setup (once for the PC, once for the screen).
function Awake-List { (& powercfg.exe /requests | ForEach-Object { "$_" }) -join "`n" }
function Keeps-Awake([string]$list) { [regex]::Matches($list, '(?i)\\Mantle Update\\Mantle-Setup\.exe').Count }
# One of each kind of file that updates leave there.
function Put-Leftovers {
  Clear-Updates
  New-Item -ItemType Directory -Path $updates | Out-Null
  foreach ($n in 'Mantle-Setup.exe', 'Mantle-Setup.exe.part', 'pending.json', 'result-00000000000000d4.txt', 'result-00000000000000d4.part', 'up-00000000000000d4') { Set-Content -LiteralPath (Join-Path $updates $n) -Value 'left by the install test' -Encoding ascii }
}

# ---------------------------------------------------------------- programs at the level Mantle has on a person's PC
# This test runs as administrator, and the start at sign-in starts Mantle at the normal level. Mantle takes a --quit only
# from its own level. On a PC all of it has one level, so what belongs to that Mantle is started by a task as well.
$levelTask = 'Mantle CI Level'
$levelDesk = Join-Path $env:TEMP 'ci-level-task'
# The level of the program that runs this, in one line: Windows' own mark (8192 normal, 12288 elevated), whether the
# administrators group counts for it, and who owns what it makes (that is what a --quit is let in or refused by).
$whoAmI = @'
$i = [System.Security.Principal.WindowsIdentity]::GetCurrent()
$mark = [regex]::Match(((& "$env:SystemRoot\System32\whoami.exe" /groups) -join ' '), 'S-1-16-(\d+)').Groups[1].Value
$admin = (New-Object System.Security.Principal.WindowsPrincipal($i)).IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)
"level $mark; administrators group: $admin; owner: $(if ($i.Owner -eq $i.User) { 'the person' } else { $i.Owner.Value })"
'@
# A task like the real one, that runs a script in Windows PowerShell instead.
function Add-CiTask([string]$name, [string]$folder, [string]$script, [string]$more) {
  $service = New-Object -ComObject Schedule.Service
  $service.Connect()
  $definition = (Get-LogonTask 'Mantle Native').Definition
  $definition.Triggers.Clear()
  $action = $definition.Actions.Item(1)
  $action.Path = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
  $action.Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$folder\$script`" $more"
  $action.WorkingDirectory = $folder
  # 6 = make or replace; 3 = as the person who is signed in
  [void]$service.GetFolder('\').RegisterTaskDefinition($name, $definition, 6, $null, $null, 3)
}
# 4 = it runs: one that is deleted before its end could take its programs with it.
function Remove-CiTask([string]$name) {
  if (-not (Get-LogonTask $name)) { return }
  if (-not (Wait-Until 30 { (Get-LogonTask $name).State -ne 4 })) { Say "the task $name still ran when it was deleted" }
  $service = New-Object -ComObject Schedule.Service
  $service.Connect()
  [void]$service.GetFolder('\').DeleteTask($name, 0)
}
# What to start comes from a file: -File takes a value that starts with - for a parameter's name.
function Ask-AtLevel([string]$file, [string]$arguments, [string]$folder) {
  Remove-CiTask $levelTask
  if (Test-Path -LiteralPath $levelDesk) { Remove-Item -LiteralPath $levelDesk -Recurse -Force }
  New-Item -ItemType Directory -Path $levelDesk | Out-Null
  Set-Content -LiteralPath (Join-Path $levelDesk 'ask.txt') -Encoding UTF8 -Value $file, $arguments, $folder
  Set-Content -LiteralPath (Join-Path $levelDesk 'who.ps1') -Encoding ascii -Value $whoAmI
  Set-Content -LiteralPath (Join-Path $levelDesk 'level.ps1') -Encoding ascii -Value @'
param([string]$Desk)
function Put([string]$name, [string]$text) {
  Set-Content -LiteralPath (Join-Path $Desk "$name.part") -Encoding ascii -Value $text
  Rename-Item -LiteralPath (Join-Path $Desk "$name.part") -NewName $name
}
try {
  Put 'level' (& (Join-Path $Desk 'who.ps1'))
  $ask = @(Get-Content -LiteralPath (Join-Path $Desk 'ask.txt') -Encoding UTF8)
  $more = @{}
  if ($ask[1]) { $more.ArgumentList = $ask[1] }
  $p = Start-Process -FilePath $ask[0] -WorkingDirectory $ask[2] -PassThru @more
  $null = $p.Handle
  Put 'pid' $p.Id
  $p.WaitForExit()
  Put 'code' $p.ExitCode
} catch { Put 'error' $_.Exception.Message }
'@
  Add-CiTask $levelTask $levelDesk 'level.ps1' "-Desk `"$levelDesk`""
  [void](Get-LogonTask $levelTask).Run($null)
}
function Level-Says([string]$name) { $f = Join-Path $levelDesk $name; if (Test-Path -LiteralPath $f) { return (Get-Content -LiteralPath $f -Raw).Trim() }; return '' }
# The process, to wait for and to read the exit code of. Then Remove-CiTask $levelTask.
function Start-AtLevel([string]$file, [string]$arguments, [string]$folder) {
  Ask-AtLevel $file $arguments $folder
  if (-not (Wait-Until 60 { (Level-Says 'pid') -or (Level-Says 'error') }) -or -not (Level-Says 'pid')) { throw "$(Split-Path -Leaf $file) did not start in the task: $(Level-Says 'error')" }
  $p = [System.Diagnostics.Process]::GetProcessById([int](Level-Says 'pid'))
  $null = $p.Handle
  return $p
}
# As Run-Program: the exit code, or -999.
function Run-AtLevel([string]$file, [string]$arguments, [int]$seconds) {
  Ask-AtLevel $file $arguments $env:TEMP
  [void](Wait-Until $seconds { (Level-Says 'code') -or (Level-Says 'error') })
  if (Level-Says 'error') { Say "$(Split-Path -Leaf $file) did not start in the task: $(Level-Says 'error')" }
  $code = Level-Says 'code'
  Remove-CiTask $levelTask
  if ($code) { return [int]$code }
  return -999
}

# The entries Settings > "Use Mantle Player for video and music" makes, for the installed copy, by the list in
# PlayerDefaults.cs (Plan), and another app's name beside Mantle Player's for one type. Written here because that button
# is the app's; what is tested is who takes them out.
$playerTypes = @{ 'MantlePlayer.Video' = @('.mp4', '.m4v', '.mov', '.mkv', '.webm'); 'MantlePlayer.Audio' = @('.mp3', '.m4a', '.aac', '.flac', '.wav', '.ogg', '.oga', '.opus', '.weba') }
$hkcu = [Microsoft.Win32.Registry]::CurrentUser
function Set-Reg([string]$key, [string]$name, [string]$data, [switch]$none) {
  $nothing = [byte[]]@()
  $k = $hkcu.CreateSubKey($key)            # never New-Item -Force: that empties a key that is there
  try { if ($none) { $k.SetValue($name, $nothing, 'None') } else { $k.SetValue($name, $data, 'String') } } finally { $k.Dispose() }
}
function Has-Reg([string]$key, [string]$name) {
  $k = $hkcu.OpenSubKey($key)
  if (-not $k) { return $false }
  try { return (@($k.GetValueNames()) -contains $name) } finally { $k.Dispose() }
}
function Add-Player {
  $caps = 'Software\Mantle\Player\Capabilities'
  foreach ($id in $playerTypes.Keys) {
    Set-Reg "Software\Classes\$id" '' 'Mantle Player'
    Set-Reg "Software\Classes\$id\DefaultIcon" '' "`"$exe`",0"
    Set-Reg "Software\Classes\$id\shell\open\command" '' "`"$exe`" --open=player `"--play=%1`""
    foreach ($t in $playerTypes[$id]) {
      Set-Reg "$caps\FileAssociations" $t $id
      Set-Reg "Software\Classes\$t\OpenWithProgids" $id '' -none
    }
  }
  Set-Reg $caps 'ApplicationName' 'Mantle Player'
  Set-Reg 'Software\RegisteredApplications' 'Mantle Player' $caps
  Set-Reg 'Software\Classes\.mp4\OpenWithProgids' 'CiOther.Video' '' -none
}
# Every entry that is there, by name. 14 types, two kinds, the name in the list and Mantle Player's own key = 18.
function Player-Entries {
  foreach ($id in $playerTypes.Keys) {
    if (Has-Reg "Software\Classes\$id\shell\open\command" '') { $id }
    foreach ($t in $playerTypes[$id]) { if (Has-Reg "Software\Classes\$t\OpenWithProgids" $id) { "$t $id" } }
  }
  if (Has-Reg 'Software\RegisteredApplications' 'Mantle Player') { 'RegisteredApplications' }
  if (Has-Reg 'Software\Mantle\Player\Capabilities' 'ApplicationName') { 'Capabilities' }
}

$script:baseline = [MantleCi]::State()
try {
  Say "taskbar before anything: $script:baseline"
  Check 'the runner has a Windows taskbar to protect, and it is not on auto-hide' (($script:baseline -match 'tray=True visible=True') -and -not [MantleCi]::AutoHide())
  Check 'no Mantle is on the runner yet' (-not (Test-Path -LiteralPath $inst) -and -not (Test-Path -LiteralPath $profileDir) -and @(Apps-Entries).Count -eq 0)
  foreach ($f in @($Setup, $ElectronSetup, $ShortWaitSetup)) { if (-not $f -or -not (Test-Path -LiteralPath $f -PathType Leaf)) { throw "there is no installer at '$f'" } }
  $Setup = (Resolve-Path -LiteralPath $Setup).Path
  $ElectronSetup = (Resolve-Path -LiteralPath $ElectronSetup).Path
  $ShortWaitSetup = (Resolve-Path -LiteralPath $ShortWaitSetup).Path
  $is = @($Setup, $ShortWaitSetup | ForEach-Object { "$((Get-Item -LiteralPath $_).VersionInfo.FileDescription)".Trim() })
  Check 'the real setup waits as long as it should, and only the one of this test is built with a short wait' ($is[0] -eq 'Mantle Setup' -and $is[1] -eq 'Mantle Setup for the install test only (waits 45 s)') ($is -join ' | ')

  # -------------------------------------------------------------- 1. a silent install on a clean machine
  Step 'a silent install on a clean machine'
  Run-Setup $Setup 'fresh install' 0
  $built = Join-Path (Split-Path -Parent $Setup) 'app'
  $published = @(Get-ChildItem -LiteralPath $built -Recurse -File -Force | ForEach-Object { $_.FullName.Substring($built.Length + 1) })
  $here = @(Get-ChildItem -LiteralPath $inst -Recurse -File -Force | ForEach-Object { $_.FullName.Substring($inst.Length + 1) })
  $differ = @(Compare-Object -ReferenceObject (@($published) + 'Uninstall Mantle.exe') -DifferenceObject $here | ForEach-Object { "$($_.SideIndicator) $($_.InputObject)" })
  Check "every published file is installed ($($published.Count)), and only the uninstaller beside them" ($published.Count -gt 20 -and $differ.Count -eq 0) (($differ | Select-Object -First 10) -join ' | ')
  foreach ($f in @('MantleNative.exe', 'LICENSE.txt', 'CREDITS.md', 'tools\restore-windows-native.ps1', 'tools\restore-windows-native.cmd', 'tools\install-autostart.ps1')) {
    Check "installed: $f" (Test-Path -LiteralPath (Join-Path $inst $f) -PathType Leaf)
  }
  Check 'the helper is installed' (@(Get-ChildItem -LiteralPath $inst -Recurse -File -Filter 'Mantle.Sidecar.exe').Count -eq 1)
  $shell = New-Object -ComObject WScript.Shell
  $target = ''; if (Test-Path -LiteralPath $menuMantle) { $target = $shell.CreateShortcut($menuMantle).TargetPath }
  Check 'Start menu: Mantle opens the installed program' ($target -ieq $exe) $target
  $target = ''; if (Test-Path -LiteralPath $menuRestore) { $target = $shell.CreateShortcut($menuRestore).TargetPath }
  Check 'Start menu: Restore Windows taskbar opens the .cmd' ($target -ieq (Join-Path $inst 'tools\restore-windows-native.cmd')) $target
  $menuNew = Menu-Text                     # what a setup writes, to compare with later
  $entries = @(Apps-Entries)
  Check 'Settings > Apps lists Mantle once, for this user' ($entries.Count -eq 1 -and $entries[0].PSChildName -eq $appGuid) (($entries | ForEach-Object { $_.PSChildName }) -join ', ')
  if ($entries.Count -ge 1) {
    $e = $entries[0]
    Check "Settings > Apps: version $want by Atlas Studio" ($e.GetValue('DisplayVersion') -eq $want -and $e.GetValue('Publisher') -eq 'Atlas Studio') "$($e.GetValue('DisplayVersion')) by $($e.GetValue('Publisher'))"
    Check 'Settings > Apps: it removes with the installed uninstaller' ($e.GetValue('UninstallString') -eq "`"$uninstaller`"") "$($e.GetValue('UninstallString'))"
    $kb = (Get-ChildItem -LiteralPath $inst -Recurse -File -Force | Measure-Object -Property Length -Sum).Sum / 1KB
    $says = [double]$e.GetValue('EstimatedSize')
    Check 'Settings > Apps: the size is the real one (within 5 %)' ([math]::Abs($says - $kb) -le $kb * 0.05) "it says $says KB, the folder holds $([math]::Round($kb)) KB"
  }
  foreach ($f in @($exe, $Setup, $uninstaller)) {
    $v = (Get-Item -LiteralPath $f).VersionInfo
    $leaf = Split-Path -Leaf $f
    Check "$leaf properties: Mantle $want, Atlas Studio" ($v.ProductName -eq 'Mantle' -and ("$($v.ProductVersion)" -split '\+')[0].Trim() -eq $want -and $v.CompanyName -eq 'Atlas Studio' -and $v.LegalCopyright -eq 'Copyright (C) 2026 Atlas Studio') "$($v.ProductName) | $($v.ProductVersion) | $($v.CompanyName) | $($v.LegalCopyright)"
  }
  Check 'a silent install starts nothing' (@(From-Install).Count -eq 0)
  Check 'installing makes no start at sign-in' ($null -eq (Get-LogonTask 'Mantle Native'))
  Check 'installing writes nothing in the settings folder' (-not (Test-Path -LiteralPath $profileDir))
  Wait-Baseline 'after the install'

  # -------------------------------------------------------------- 1b. the installed copy starts, in test mode (INST-033)
  # As the smoke stage of native/tools/ci.ps1 does with the published folder: a profile of its own, windows kept off the
  # screen, nothing of Windows changed. Here a helper that is not there is a failure too.
  Step 'the installed copy starts in test mode, and quits'
  $dir = Join-Path $Out 'test-start'
  $ud = Join-Path $dir 'profile'
  $bench = Join-Path $dir 'bench'
  New-Item -ItemType Directory -Force -Path $ud, $bench | Out-Null
  $common = "--test --profile-name=ci-install --user-data=`"$ud`""
  $testLog = Join-Path $ud 'mantle-native.log'
  $readyFile = Join-Path $bench 'ready.json'
  $script:ready = $null
  $p = Start-Process -FilePath $exe -ArgumentList "$common --bench-out=`"$bench`"" -WorkingDirectory $inst -PassThru
  $null = $p.Handle
  [void](Wait-Until 120 {
    if (Test-Path -LiteralPath $readyFile) { try { $script:ready = Get-Content -LiteralPath $readyFile -Raw -Encoding UTF8 | ConvertFrom-Json } catch { } }   # it may be half written
    $null -ne $script:ready -or $p.HasExited
  })
  Check 'test mode: the bar is drawn and ready.json is written' ($null -ne $script:ready -and $script:ready.title -eq 'Mantle bar') "title '$($script:ready.title)'; ended by itself: $($p.HasExited)"
  Check 'test mode: its window stays off the screen' ($null -ne $script:ready -and $script:ready.quiet -eq $true)
  [void](Wait-Until 90 { $t = Text-From $testLog 0; ($t -match 'mantle: the start job finished' -and $t -match ' sidecar ok: ') -or $p.HasExited })
  $lines = @((Text-From $testLog 0) -split '\r?\n')
  $end = "$($lines | Where-Object { $_ -match 'mantle: the start job finished' } | Select-Object -Last 1)"
  Check 'test mode: the start job reached its end and no part failed' ($end -ne '' -and $end -notmatch 'parts that failed') $(if ($end) { $end } else { 'the log has no such line' })
  $bad = @($lines | Where-Object { $_ -match 'a host-thread job failed' })
  Check 'test mode: no job on the host thread failed' ($lines.Count -gt 5 -and $bad.Count -eq 0) "$($lines.Count) log lines; $($bad | Select-Object -First 1)"
  Check 'test mode: the installed helper runs and answers' (@($lines | Where-Object { $_ -match ' sidecar ok: ' }).Count -ge 1 -and @(Running 'Mantle.Sidecar.exe').Count -ge 1) "$($lines | Where-Object { $_ -match 'sidecar' } | Select-Object -Last 1)"
  Check 'test mode: it is still running when it is asked to quit' (-not $p.HasExited)
  $code = Run-Program $exe "$common --quit" 120
  Check 'test mode: --quit reaches it' ($code -eq 0) "it ended with $code"
  Check 'test mode: it ends' $p.WaitForExit(60000)
  if ($script:failed.Count) { Tail $testLog 'the log of the test-mode start' }
  Check-NoneRuns 'after the test-mode start'
  End-Leftovers
  Check 'test mode: nothing is written in the settings folder' (-not (Test-Path -LiteralPath $profileDir))
  Wait-Baseline 'after the test-mode start'

  # -------------------------------------------------------------- 2. the question, Not now
  Step 'the first start asks, and Not now changes nothing'
  $p = Open-Mantle $exe
  $start = By-Id $p.Id 'first.start' 90 $canPress
  Check 'the first start shows the question' ($null -ne $start) (Why-Not $start $p.Id)
  if (-not $start) { Tail $askLog "the first-start question's log" }
  else {
    $text = All-Text $p.Id
    $text | Set-Content -LiteralPath (Join-Path $Out 'question.txt') -Encoding UTF8
    Check 'the question says at your own risk' ($text -match 'at your own risk')
    Check 'the question names the way back in the Start menu' ($text -match 'Restore Windows taskbar')
    $box = By-Id $p.Id 'first.autostart' 20 $canTick
    $is = Toggle-State $box
    Check 'start at sign-in is offered, and not ticked' ($is -eq 'Off') "$is $(Why-Not $box $p.Id)"
    Start-Sleep -Seconds 3
    Check 'while it asks: no helper runs' (@(Running 'Mantle.Sidecar.exe').Count -eq 0)
    Check 'while it asks: the taskbar is untouched' ([MantleCi]::State() -eq $script:baseline) ([MantleCi]::State())
    Check 'while it asks: nothing is written in the settings folder' (-not (Test-Path -LiteralPath $profileDir))
    $no = By-Id $p.Id 'first.notnow' 20 $canPress
    Check 'Not now is offered' ($null -ne $no) (Why-Not $no $p.Id)
    if ($no) { Press $no 'Not now' }
  }
  Check 'Not now: Mantle ends' $p.WaitForExit(60000)
  Check 'the question keeps a log (later it tells that nothing was asked)' ((Length-Of $askLog) -gt 0)
  End-Leftovers
  Check 'Not now: no answer is kept and no start at sign-in is made' (-not (Test-Path -LiteralPath $profileDir) -and $null -eq (Get-LogonTask 'Mantle Native'))
  Wait-Baseline 'after Not now'

  # -------------------------------------------------------------- 3. Start Mantle, with the box ticked
  Step 'Start Mantle, with start at sign-in ticked'
  $from = Length-Of $log
  $p = Open-Mantle $exe
  $start = By-Id $p.Id 'first.start' 90 $canPress
  Check 'it asks again, because nothing was kept' ($null -ne $start) (Why-Not $start $p.Id)
  if ($start) {
    $box = By-Id $p.Id 'first.autostart' 20 $canTick
    Toggle $box
    $is = Toggle-State $box
    Check 'the box can be ticked' ($is -eq 'On') "$is $(Why-Not $box $p.Id)"
    Press $start 'Start Mantle'
  }
  $ended = Wait-Until 90 { $p.HasExited -or $null -ne (By-Id $p.Id 'first.ok' 0) }
  if ($ended -and -not $p.HasExited) {
    Check 'the start at sign-in was made without a complaint' $false ((All-Text $p.Id) -replace "`n", ' | ')
    $ok = By-Id $p.Id 'first.ok' 1 $canPress
    if ($ok) { Press $ok 'OK' }
  }
  Check 'the question hands over and ends' $p.WaitForExit(60000)
  Check 'Mantle comes up live' (Wait-Live $from)
  Check 'live: one Mantle, started with --live' (@(Running 'MantleNative.exe' | Where-Object { $_.CommandLine -match '--live' }).Count -eq 1)
  Check "live: Windows' taskbar is on auto-hide (so putting it back proves something)" (Wait-Until 30 { [MantleCi]::AutoHide() }) ([MantleCi]::State())
  $yes = $null; if (Test-Path -LiteralPath $consent) { $yes = Get-Content -LiteralPath $consent -Raw -Encoding UTF8 | ConvertFrom-Json }
  Check "the answer is on record, with version $want" ($null -ne $yes -and $yes.accepted -eq $true -and $yes.version -eq $want -and $yes.autostart -eq $true) "$yes"
  $starts = Task-Starts (Get-LogonTask 'Mantle Native')
  Check 'the start at sign-in starts this copy, live' ($starts -match [regex]::Escape($exe) -and $starts -match '--live') $starts
  Leave-Mark

  Step 'Quit'
  $code = Run-Program $exe '--quit' 120
  Check 'MantleNative.exe --quit reaches the running Mantle' ($code -eq 0) "it ended with $code"
  Check-NoneRuns 'after Quit'
  Check 'after Quit: the shell record says restored' ((Shell-Restored) -eq $true)
  Wait-Baseline 'after Quit'

  Step 'Start menu > Mantle: straight to live'
  $from = Length-Of $log
  $asked = Length-Of $askLog
  Start-Process -FilePath $menuMantle | Out-Null
  Check 'the Start menu entry starts Mantle live' (Wait-Live $from)
  Check 'it did not ask again' ($asked -gt 0 -and (Length-Of $askLog) -eq $asked)

  # -------------------------------------------------------------- 4. the way back that needs no Mantle
  Step 'Start menu > Restore Windows taskbar, Mantle live, with scripts forbidden and marked as downloaded'
  $wasUser = Get-ExecutionPolicy -Scope CurrentUser
  $wasMachine = Get-ExecutionPolicy -Scope LocalMachine
  # Set-ExecutionPolicy calls "overridden by a more specific scope" (this script's own Bypass) an error although the
  # setting is written: the scopes are read back instead.
  try { Set-ExecutionPolicy -Scope CurrentUser -ExecutionPolicy Restricted -Force -ErrorAction Stop } catch { }
  try { Set-ExecutionPolicy -Scope LocalMachine -ExecutionPolicy AllSigned -Force -ErrorAction Stop } catch { }
  Check 'scripts are forbidden for this user' ("$(Get-ExecutionPolicy -Scope CurrentUser)" -eq 'Restricted')
  foreach ($f in Get-ChildItem -LiteralPath (Join-Path $inst 'tools') -File) { Set-Content -LiteralPath $f.FullName -Stream Zone.Identifier -Value "[ZoneTransfer]`r`nZoneId=3" }
  $cmd = $shell.CreateShortcut($menuRestore).TargetPath
  $ErrorActionPreference = 'Continue'
  $said = @(& cmd.exe /d /c "`"$cmd`" < NUL" 2>&1 | ForEach-Object { "$_" })
  $code = $LASTEXITCODE
  $ErrorActionPreference = 'Stop'
  $said | Set-Content -LiteralPath (Join-Path $Out 'restore-entry.txt') -Encoding UTF8
  Check 'the restore entry says verified and ends with 0' ($code -eq 0 -and @($said | Where-Object { $_ -match '^verified' }).Count -ge 1) "$code; $(($said | Select-Object -Last 3) -join ' | ')"
  Check-NoneRuns 'after the restore entry'
  Wait-Baseline 'after the restore entry'
  try { Set-ExecutionPolicy -Scope CurrentUser -ExecutionPolicy $wasUser -Force -ErrorAction Stop } catch { }
  try { Set-ExecutionPolicy -Scope LocalMachine -ExecutionPolicy $wasMachine -Force -ErrorAction Stop } catch { }

  # -------------------------------------------------------------- 5. the setup over a live copy
  Step 'the setup over a live Mantle, silent'
  Go-Live 'before the update'
  Add-Player
  Check "Mantle Player's entries are in Windows' lists (made by this test)" (@(Player-Entries).Count -eq 18) "$(@(Player-Entries).Count) of 18"
  Run-Setup $Setup 'update while live' 0
  Check 'update: Mantle was asked to quit and did' ((Setup-Log 'install') -match 'Mantle quit and put Windows back')
  Check 'update: Windows was confirmed back' ((Setup-Log 'install') -match 'Windows is back, and nothing runs from')
  Check-NoneRuns 'after a silent update'
  Wait-Baseline 'after the update'
  Check 'update: the answer, the settings and the start at sign-in are kept' ((Test-Path -LiteralPath $consent) -and (Test-Path -LiteralPath $keep) -and $null -ne (Get-LogonTask 'Mantle Native'))
  Check "update: Mantle Player's entries are kept" (@(Player-Entries).Count -eq 18) "$(@(Player-Entries).Count) of 18"
  Check 'update: one entry in Settings > Apps, nothing left beside the folder' (@(Apps-Entries).Count -eq 1 -and -not (Test-Path -LiteralPath "$inst.old") -and -not (Test-Path -LiteralPath "$inst.new"))

  Step 'the setup with its window: one click, no question, and Mantle starts'
  $from = Length-Of $log
  Clear-SetupLogs
  $code = Run-Program $Setup '' 300
  Check 'the setup with its window closes by itself' ($code -eq 0) "it ended with $code"
  Check 'Mantle starts after it' (Wait-Live $from)
  Setup-Log 'install' | Set-Content -LiteralPath (Join-Path $Out 'setup-with-its-window.log') -Encoding UTF8
  Say-Left 'the setup with its window'

  # -------------------------------------------------------------- 6. THE RULE: not confirmed back = nothing touched
  Step 'Windows is not confirmed back: nothing is replaced or removed'
  $code = Run-Program $exe '--quit' 120
  Check 'the Mantle the setup started can be asked to quit' ($code -eq 0) "it ended with $code"
  Check-NoneRuns 'before the refusals'
  $good = [System.IO.File]::ReadAllBytes($restoreScript)
  Set-Content -LiteralPath $restoreScript -Value "Write-Output 'NOT verified: the install test says no'", 'exit 1' -Encoding ascii
  $before = Hash-Folder $inst
  Run-Setup $Setup 'refused setup' 3
  Check 'refused setup: every installed file is as it was' (Same-Folder $before (Hash-Folder $inst))
  Check 'refused setup: nothing is left beside the folder' (-not (Test-Path -LiteralPath "$inst.old") -and -not (Test-Path -LiteralPath "$inst.new"))
  Check 'refused setup: the log has the reason' ((Setup-Log 'install') -match 'Windows is NOT confirmed back: .*the install test says no')
  # _?= keeps the uninstaller in its place, so its own exit code can be read.
  $code = Run-Program $uninstaller "/S _?=$inst" 300
  Check 'refused removal: the uninstaller ends with 3' ($code -eq 3) "it ended with $code"
  Check 'refused removal: every installed file is as it was' (Same-Folder $before (Hash-Folder $inst))
  Check 'refused removal: the Start menu, the Apps entry and the start at sign-in are still there' ((Test-Path -LiteralPath $menuRestore) -and @(Apps-Entries).Count -eq 1 -and $null -ne (Get-LogonTask 'Mantle Native'))
  Check "refused removal: Mantle Player's entries are still there" (@(Player-Entries).Count -eq 18) "$(@(Player-Entries).Count) of 18"
  [System.IO.File]::WriteAllBytes($restoreScript, $good)

  Step 'a file of Mantle is in use: the old copy stays whole'
  $before = Hash-Folder $inst
  $held = [System.IO.File]::Open((Join-Path $inst 'CREDITS.md'), 'Open', 'Read', 'Read')
  try { Run-Setup $Setup 'file in use' 3 } finally { $held.Dispose() }
  Check 'file in use: every installed file is as it was' (Same-Folder $before (Hash-Folder $inst))
  Check 'file in use: nothing is left beside the folder' (-not (Test-Path -LiteralPath "$inst.old") -and -not (Test-Path -LiteralPath "$inst.new"))
  Wait-Baseline 'after the refusals'

  # -------------------------------------------------------------- 6b. Mantle updates itself: /S /UPDATE=<id>
  Step 'an update works: over a live Mantle that the start at sign-in started'
  $from = Length-Of $log
  [void](Get-LogonTask 'Mantle Native').Run($null)
  Check 'the start at sign-in brings Mantle up live' (Wait-Live $from)
  Mark-Old
  $id = '00000000000000a1'
  $from = Length-Of $log
  $script:oldKept = $null
  $p = Start-Update $Setup $id $want -atLevel
  $here = & ([scriptblock]::Create($whoAmI))
  Say "in the task: $(Level-Says 'level')"
  Say "this test: $here"
  $level = Level-Says 'level'
  # A cloud PC gives a task the same level as this test. No level read at all is still a FAIL.
  if ($level -match '^level (?!8192;)\d+;') { Say "NOT CHECKED: the start at sign-in and this setup are at the normal level, and this test is not (this PC has no normal level) -- $level | $here" }
  else { Check 'the start at sign-in and this setup are at the normal level, and this test is not' ($level -match '^level 8192;' -and $here -match '^level 12288;') "$level | $here" }
  $code = Wait-Update $p $id 600 {
    # Mantle gives its sign 10 s after it is live at the earliest: what is read before that counts, and only that.
    if ($null -eq $script:oldKept -and -not (Has-Sign $id) -and (Is-Swapped) -and (Is-Live $from)) {
      $kept = (Apps-Version) -eq $oldVersion -and (Is-Swapped) -and -not $script:word
      if (-not (Has-Sign $id)) { $script:oldKept = $kept }
    }
  }
  Remove-CiTask $levelTask
  Keep-SetupLogs 'works'
  Check 'update by itself: it ends with 0' ($code -eq 0) "it ended with $code"
  Check 'update by itself: the result is ok' ($script:word -ceq 'ok') "$script:word"
  Check-Said 'update by itself: the new Mantle gave the sign of life itself' $from 'this Mantle is up, and the installer was told so'
  Check-Said 'update by itself: Mantle says what became of it' $from "Mantle was updated from $oldVersion to $want (update $id)"
  Check-Emptied 'update by itself: Mantle emptied the update folder' $from
  Check 'update by itself: until the sign of life the old copy is kept, and Settings > Apps still has its number' ($script:oldKept -eq $true) "$script:oldKept"
  Check 'update by itself: the new copy is in place and live' (-not (Test-Path -LiteralPath (Join-Path $inst $oldMark)) -and (Wait-Live $from))
  Check 'update by itself: nothing is left beside the folder' (Nothing-Beside) (Beside)
  Check "update by itself: one entry in Settings > Apps, version $want" (@(Apps-Entries).Count -eq 1 -and (Apps-Version) -eq $want) (Apps-Version)
  Check 'update by itself: the Start menu entries are written new' (Same-Text $menuNew (Menu-Text)) (Menu-Text)
  Check 'update by itself: Mantle was asked to quit and did, and Windows was confirmed back first' (((Setup-Log 'install') -match 'Mantle quit and put Windows back') -and ((Setup-Log 'install') -match 'Windows is back, and nothing runs from'))
  Check "update by itself: Windows' taskbar is on auto-hide, as with any live Mantle" (Wait-Until 30 { [MantleCi]::AutoHide() }) ([MantleCi]::State())
  Check 'update by itself: the answer, the settings and the start at sign-in are kept' ((Test-Path -LiteralPath $consent) -and (Test-Path -LiteralPath $keep) -and $null -ne (Get-LogonTask 'Mantle Native'))

  # People do run setups as administrator. That one cannot ask this Mantle to quit, so its restore script ends it.
  Step 'the setup, run as administrator, over a live Mantle at the normal level'
  $fresh = Hash-Folder $inst
  Mark-Old
  Check 'as administrator: Mantle is live before it' ((Shell-Restored) -eq $false -and @(Running 'MantleNative.exe').Count -ge 1)
  Run-Setup $Setup 'as administrator' 0
  $said = Setup-Log 'install'
  $said -split "`r?`n" | Where-Object { $_ } | ForEach-Object { Say "  $_" }
  Check 'as administrator: Windows was confirmed back' ($said -match 'Windows is back, and nothing runs from')
  Check 'as administrator: the new copy is in place, byte for byte' (Same-Folder $fresh (Hash-Folder $inst))
  Check 'as administrator: nothing of the old copy is left, in the folder or beside it' (-not (Test-Path -LiteralPath (Join-Path $inst $oldMark)) -and (Nothing-Beside)) (Beside)
  Check "as administrator: one entry in Settings > Apps, version $want" (@(Apps-Entries).Count -eq 1 -and (Apps-Version) -eq $want) (Apps-Version)
  Check-NoneRuns 'as administrator'
  Check 'as administrator: the shell record says restored' ((Shell-Restored) -eq $true)
  Wait-Baseline 'after the setup as administrator'
  Go-Live 'before the update with no sign of life'

  Step 'Smart App Control is on: an update is refused before Mantle is closed, and the setup by hand asks'
  # Only the value the setup reads: Windows itself reads it when it starts, so nothing else changes here.
  $policyKey = 'SYSTEM\CurrentControlSet\Control\CI\Policy'
  $policyName = 'VerifiedAndReputablePolicyState'
  $hklm = [Microsoft.Win32.Registry]::LocalMachine
  $hadKey = $false; $was = $null; $wasKind = 'DWord'
  $k = $hklm.OpenSubKey($policyKey)
  if ($k) { try { $hadKey = $true; $was = $k.GetValue($policyName); if ($null -ne $was) { $wasKind = $k.GetValueKind($policyName) } } finally { $k.Dispose() } }
  Say "the value before: $(if ($null -eq $was) { 'none' } else { "$was" }); the key was there: $hadKey"
  function Mantle-Ids { @('MantleNative.exe', 'Mantle.Sidecar.exe' | ForEach-Object { $name = $_; Running $name | ForEach-Object { "$name $($_.ProcessId)" } } | Sort-Object) -join ', ' }
  $before = Hash-Folder $inst
  $apps = Apps-Text
  $ids = Mantle-Ids
  $id = '00000000000000a7'
  try {
    $k = $hklm.CreateSubKey($policyKey)            # never New-Item -Force: that empties a key that is there
    try { $k.SetValue($policyName, 1, 'DWord') } finally { $k.Dispose() }
    Check 'Smart App Control: Mantle is live before it' ($ids -match 'MantleNative' -and $ids -match 'Sidecar' -and (Shell-Restored) -eq $false) $ids
    $p = Start-Update $Setup $id $never
    $code = Wait-Update $p $id 120 $null
    Keep-SetupLogs 'smart-control'
    Check 'Smart App Control, an update: it ends with 3' ($code -eq 3) "it ended with $code"
    Check 'Smart App Control, an update: the result says why' ($script:word -ceq 'refused: Smart App Control is on in Windows, and it could stop the new Mantle from starting') "$script:word"
    Check 'Smart App Control, an update: the same Mantle runs on, live' ((Mantle-Ids) -ceq $ids -and (Shell-Restored) -eq $false) "before: $ids; after: $(Mantle-Ids)"
    Check 'Smart App Control, an update: every installed file is as it was' (Same-Folder $before (Hash-Folder $inst))

    $p = Start-Process -FilePath $Setup -PassThru
    $null = $p.Handle
    $shown = Wait-Until 60 { $p.HasExited -or $null -ne (Box-Of $p.Id) }
    Check 'Smart App Control, by hand: the setup asks' ($shown -and -not $p.HasExited)
    if (-not $p.HasExited) {
      $said = All-Text $p.Id
      Check 'Smart App Control, by hand: the box says what can happen' ($said -match 'Smart App Control is on in Windows\. Mantle is not signed' -and $said -match 'nothing is changed') $said
      $no = By-Name $p.Id 'No' 10
      if ($no) { [void](Press-InDialog $no $p.Id 'Smart App Control, by hand: No') } else { Check 'Smart App Control, by hand: the box has a No' $false (What-Shows $p.Id) }
    }
    if ($p.WaitForExit(30000)) { Check 'Smart App Control, by hand, No: it ends with 3' ($p.ExitCode -eq 3) "it ended with $($p.ExitCode)" }
    else { Check 'Smart App Control, by hand, No: it ends' $false (What-Shows $p.Id); try { $p.Kill(); [void]$p.WaitForExit(10000) } catch { Say "it could not be ended: $($_.Exception.Message)" } }
    Check 'Smart App Control, by hand, No: the same Mantle runs on, live' ((Mantle-Ids) -ceq $ids -and (Shell-Restored) -eq $false) "before: $ids; after: $(Mantle-Ids)"
    Check 'Smart App Control, by hand, No: every installed file is as it was' (Same-Folder $before (Hash-Folder $inst))
    Check 'Smart App Control: nothing is beside the folder, and Settings > Apps is as before' ((Nothing-Beside) -and (Same-Text $apps (Apps-Text))) "$(Beside); $(Apps-Text)"
  } catch { Check 'Smart App Control: the step could be run to its end' $false $_.Exception.Message }
  finally {
    if (-not $hadKey) { $hklm.DeleteSubKey($policyKey, $false) }
    else {
      $k = $hklm.OpenSubKey($policyKey, $true)
      if ($k) { try { if ($null -eq $was) { $k.DeleteValue($policyName, $false) } else { $k.SetValue($policyName, $was, $wasKind) } } finally { $k.Dispose() } }
    }
  }
  $k = $hklm.OpenSubKey($policyKey)
  $now = if ($k) { try { $k.GetValue($policyName) } finally { $k.Dispose() } } else { $null }
  Check 'Smart App Control: the value is as it was' ($now -eq $was -and ($null -eq $now) -eq ($null -eq $was)) "before: $was; now: $now"
  Clear-Updates

  Step 'an update whose new copy gives no sign of life: the old one is put back'
  Mark-Old
  $before = Hash-Folder $inst
  $apps = Apps-Text
  $menuWas = Menu-Text
  $id = '00000000000000b2'
  $from = Length-Of $log
  $p = Start-Update $ShortWaitSetup $id $never
  Check 'no sign of life: the new copy gets its place' (Wait-Until 300 { $p.HasExited -or (Is-Swapped) })
  # The wait is on now, 45 looks long, so the three intruders come one right after the other.
  $awake = Awake-List
  $code = Run-Program $Setup '/S' 60
  Check 'during the wait: a second setup ends with 3' ($code -eq 3) "it ended with $code"
  $code = Run-Program $ShortWaitSetup "/S /UPDATE=$id" 60
  Check 'during the wait: the same update again ends with 3' ($code -eq 3) "it ended with $code"
  Check 'during the wait: neither wrote a result' (-not (Test-Path -LiteralPath (Join-Path $updates "result-$id.txt")))
  $up = Wait-Until 35 { Is-Live $from }
  Check 'during the wait: the new copy is live' $up
  Start-Process -FilePath $menuMantle | Out-Null
  Start-Sleep -Seconds 4
  Check 'during the wait: all of that came before its end' (-not $p.HasExited -and (Is-Swapped))
  Check 'during the wait: the new copy, which is not the version of this update, gives no sign of life' (-not (Has-Sign $id))
  Check 'during the wait: the setup keeps the PC and its screen awake' ((Keeps-Awake $awake) -eq 2) $awake
  $from = Length-Of $log
  $code = Wait-Update $p $id 400 $null
  Keep-SetupLogs 'no-sign'
  Check 'no sign of life: it ends with 4' ($code -eq 4) "it ended with $code"
  Check 'no sign of life: the result is rolled-back' ($script:word -ceq 'rolled-back') "$script:word"
  Check 'no sign of life: the old copy is back byte for byte' (Same-Folder $before (Hash-Folder $inst))
  Check 'no sign of life: the old copy is live again' (Wait-Live $from)
  Check-Said 'no sign of life: the old copy says so' $from "Mantle $never did not start, so $want was put back (update $id)"
  Check-Emptied 'no sign of life: Mantle emptied the update folder' $from
  Check 'no sign of life: nothing is left beside the folder' (Nothing-Beside) (Beside)
  Check 'no sign of life: Settings > Apps is as before' (Same-Text $apps (Apps-Text)) (Apps-Text)
  Check 'no sign of life: the Start menu entries are as before' (Same-Text $menuWas (Menu-Text)) (Menu-Text)
  Check 'no sign of life: Windows was confirmed back before the folders were changed again' ((Setup-Log 'rollback') -match 'Windows is back, and nothing runs from') (Setup-Log 'rollback')

  Step 'an update while a file of Mantle is in use: refused, and the old copy runs again'
  $before = Hash-Folder $inst
  $id = '00000000000000c3'
  $from = Length-Of $log
  $held = [System.IO.File]::Open((Join-Path $inst 'CREDITS.md'), 'Open', 'Read', 'Read')
  try { $p = Start-Update $Setup $id $never; $code = Wait-Update $p $id 600 $null } finally { $held.Dispose() }
  Keep-SetupLogs 'refused'
  Check 'refused update: it ends with 3' ($code -eq 3) "it ended with $code"
  Check 'refused update: the result has the reason in one line, and no path' ("$script:word" -cmatch '^refused: [^\\/:\r\n]*in use[^\\/:\r\n]*$') "$script:word"
  Check 'refused update: the old copy is live again' (Wait-Live $from)
  Check-Said 'refused update: the old copy says so' $from "the installer for $never stopped before it changed anything: "
  Check-Emptied 'refused update: Mantle emptied the update folder' $from
  Check 'refused update: every installed file is as it was' (Same-Folder $before (Hash-Folder $inst))
  Check 'refused update: nothing is left beside the folder' (Nothing-Beside) (Beside)
  Check 'refused update: Settings > Apps is as before' (Same-Text $apps (Apps-Text)) (Apps-Text)

  Step 'an id that is none: a plain silent setup'
  foreach ($bad in @(@{ Id = '0123456789abcde'; Is = '15 characters' }, @{ Id = '0123456789ABCDEF'; Is = 'capital letters' })) {
    Clear-Updates
    Mark-Old
    Clear-SetupLogs
    $code = Run-Program $Setup "/S /UPDATE=$($bad.Id)" 600
    Check "$($bad.Is): it ends with 0" ($code -eq 0) "it ended with $code"
    Check "$($bad.Is): the new copy is in place, and Settings > Apps says so" (-not (Test-Path -LiteralPath (Join-Path $inst $oldMark)) -and (Apps-Version) -eq $want -and (Nothing-Beside)) "$(Apps-Version); $(Beside)"
    Check "$($bad.Is): there is no result, nor a folder for one" (-not (Test-Path -LiteralPath $updates))
    Check-NoneRuns $bad.Is
  }
  Wait-Baseline 'after the setups with no real id'

  Step 'an update whose old copy cannot be put back: the box, and a plain setup puts it right'
  Go-Live 'before the update that breaks'
  Mark-Old
  $id = '00000000000000e5'
  $p = Start-Update $ShortWaitSetup $id $never
  $held = $null
  try {
    if (Wait-Until 300 { $p.HasExited -or (Is-Swapped) }) { $held = [System.IO.File]::Open("$inst.old\CREDITS.md", 'Open', 'Read', 'Read') }
    Check 'broken update: a file of the old copy is held after the swap' ($null -ne $held)
    $shown = Wait-Until 300 { Read-Word $id; $p.HasExited -or $null -ne (Box-Of $p.Id) }
    Check 'broken update: a box shows, silent or not' ($shown -and -not $p.HasExited)
    Check 'broken update: the result was written before the box' ("$script:word" -cmatch '^broken: [^\\/:\r\n]*in use[^\\/:\r\n]*$') "$script:word"
    $awake = Awake-List
    Check 'broken update: while the box waits, the PC may sleep again' ($shown -and $awake -and (Keeps-Awake $awake) -eq 0) $awake
    if (-not $p.HasExited) {
      $said = All-Text $p.Id
      Check 'broken update: the box says what happened and the way back' ($said -match 'the Mantle you had could not be put back: a file of the old one is in use' -and $said -match 'Restore Windows taskbar') $said
      $ok = By-Name $p.Id 'OK' 10
      if ($ok) { [void](Press-InDialog $ok $p.Id 'broken update: OK') } else { Check 'broken update: the box has an OK' $false (What-Shows $p.Id) }
    }
    $code = Wait-Update $p $id 60 $null
  } finally { if ($held) { $held.Dispose() } }
  Keep-SetupLogs 'broken'
  Check 'broken update: it ends with 5' ($code -eq 5) "it ended with $code"
  Check 'broken update: the way back in the Start menu is there' (Test-Path -LiteralPath (Join-Path $inst 'tools\restore-windows-native.cmd') -PathType Leaf)
  Check-NoneRuns 'after a broken update'
  Wait-Baseline 'after a broken update'
  Run-Setup $Setup 'the setup after a broken update' 0
  Check 'after a broken update: a plain setup leaves one whole Mantle' (-not (Test-Path -LiteralPath (Join-Path $inst $oldMark)) -and (Test-Path -LiteralPath $exe) -and (Nothing-Beside)) (Beside)
  Check "after a broken update: Settings > Apps says $want" (@(Apps-Entries).Count -eq 1 -and (Apps-Version) -eq $want) (Apps-Version)

  Step 'the setup is started from inside the task that runs Mantle: ending Mantle does not end it'
  # A second task, made from the real one: a small script in it starts Mantle live and then the setup, and ends when Mantle
  # does. So task, Mantle and setup are together as they are when Mantle itself starts the setup.
  Mark-Old
  $id = '00000000000000f6'
  $desk = Join-Path $env:TEMP 'ci-update-task'
  if (Test-Path -LiteralPath $desk) { Remove-Item -LiteralPath $desk -Recurse -Force }
  New-Item -ItemType Directory -Path $desk | Out-Null
  Set-Content -LiteralPath (Join-Path $desk 'inside.ps1') -Encoding ascii -Value @'
param([string]$Exe, [string]$Setup, [string]$Id, [string]$Desk)
$m = Start-Process -FilePath $Exe -ArgumentList '--live' -WorkingDirectory $Desk -PassThru
$null = $m.Handle
while (-not $m.HasExited -and -not (Test-Path -LiteralPath (Join-Path $Desk 'go'))) { Start-Sleep -Milliseconds 300 }
$s = Start-Process -FilePath $Setup -ArgumentList '/S', "/UPDATE=$Id" -WorkingDirectory (Split-Path -Parent $Setup) -PassThru
$null = $s.Handle
$m.WaitForExit()
Set-Content -LiteralPath (Join-Path $Desk 'mantle-ended') -Encoding ascii -Value "setup still runs: $(-not $s.HasExited)"
'@
  $from = Length-Of $log
  Add-CiTask $insideTask $desk 'inside.ps1' "-Exe `"$exe`" -Setup `"$updates\Mantle-Setup.exe`" -Id $id -Desk `"$desk`""
  try {
    [void](Get-LogonTask $insideTask).Run($null)
    Check 'inside the task: Mantle is live' (Wait-Live $from)
    # Now, as Mantle does it: one that starts with this file there takes itself for the new copy.
    Fill-Updates $Setup $id $want
    $from = Length-Of $log
    Set-Content -LiteralPath (Join-Path $desk 'go') -Value 'go' -Encoding ascii
    $end = (Get-Date).AddSeconds(600)
    while (-not $script:word -and (Get-Date) -lt $end) { Start-Sleep -Milliseconds 50; Read-Word $id }
    $note = ''; if (Test-Path -LiteralPath (Join-Path $desk 'mantle-ended')) { $note = (Get-Content -LiteralPath (Join-Path $desk 'mantle-ended') -Raw).Trim() }
    Check 'inside the task: the setup still runs when Mantle has ended' ($note -eq 'setup still runs: True') $note
    Check 'inside the task: the update is done, and the result is ok' ($script:word -ceq 'ok') "$script:word"
    Check 'inside the task: the setup ends' (Wait-Until 60 { @(Get-CimInstance Win32_Process | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith("$updates\", [System.StringComparison]::OrdinalIgnoreCase) }).Count -eq 0 })
    $task = Get-LogonTask $insideTask
    Check 'inside the task: the task is over, and the new copy lives on' ((Wait-Until 30 { $task.State -ne 4 }) -and (Is-Live $from) -and -not (Test-Path -LiteralPath (Join-Path $inst $oldMark))) "task state $($task.State)"
    Check-Said 'inside the task: the new Mantle gave the sign of life itself' $from 'this Mantle is up, and the installer was told so'
    Check-Said 'inside the task: Mantle says what became of it' $from "Mantle was updated from $oldVersion to $want (update $id)"
    Check-Emptied 'inside the task: Mantle emptied the update folder' $from
    Check 'inside the task: nothing is left beside the folder' (Nothing-Beside) (Beside)
  } finally { Remove-CiTask $insideTask }
  Keep-SetupLogs 'inside'

  $code = Run-AtLevel $exe '--quit' 120
  Check 'the updated Mantle can be asked to quit' ($code -eq 0) "it ended with $code"
  Check-NoneRuns 'after the updates'
  Wait-Baseline 'after the updates'
  Clear-Updates
  Remove-Item -LiteralPath $desk -Recurse -Force -ErrorAction SilentlyContinue

  # -------------------------------------------------------------- 7. removed while live
  Step 'removed while live'
  Go-Live 'before it is removed'
  Put-Leftovers
  Set-Content -LiteralPath (Join-Path $updates 'not-from-mantle.txt') -Value 'somebody else put this here' -Encoding ascii
  Remove-Mantle 'removed while live'
  $still = @(Get-ChildItem -LiteralPath $updates -Force -ErrorAction SilentlyContinue | ForEach-Object { $_.Name }) -join ', '
  Check "removed: of the update folder only the file that is not Mantle's is left" ($still -ceq 'not-from-mantle.txt') $still
  Clear-Updates
  # The last thing the uninstaller does, so it can come after the folder is gone.
  $clean = Wait-Until 60 { @(Player-Entries).Count -eq 0 }
  Check "removed: Mantle Player is out of Windows' lists of apps" $clean ((Player-Entries) -join ', ')
  $own = @('Software\Classes\MantlePlayer.Video', 'Software\Classes\MantlePlayer.Audio', 'Software\Mantle\Player' | Where-Object { Test-Path -LiteralPath "HKCU:\$_" })
  Check "removed: nothing is left of Mantle Player's own keys" ($own.Count -eq 0) ($own -join ', ')
  Check "removed: another app's entry beside them stays" (Has-Reg 'Software\Classes\.mp4\OpenWithProgids' 'CiOther.Video')
  Check 'the settings are kept' ((Test-Path -LiteralPath $keep) -and (Test-Path -LiteralPath $consent))

  # -------------------------------------------------------------- 8. over the published Electron Mantle
  Step 'the published Electron Mantle: installed, answered, live, started at sign-in'
  # Its own first start, on a machine that never had a Mantle: the answer it keeps must count for native.
  Remove-Item -LiteralPath $profileDir -Recurse -Force
  Check 'the Electron setup ends with 0' ((Run-Program $ElectronSetup '/S' 600) -eq 0)
  $entries = @(Apps-Entries)
  Check 'the Electron Mantle is in the same folder, under the same key in Settings > Apps' ((Test-Path -LiteralPath $electronExe) -and $entries.Count -eq 1 -and $entries[0].PSChildName -eq $appGuid) (($entries | ForEach-Object { $_.PSChildName }) -join ', ')
  $p = Open-Mantle $electronExe
  $start = By-Name $p.Id 'Start Mantle' 90   # by name alone: a task dialog's button is a pane that can do nothing
  Check 'the Electron Mantle asks its question' ($null -ne $start) (Why-Not $start $p.Id)
  if ($start) {
    $box = By-Name $p.Id 'Also start Mantle when I sign in' 20 $canTick
    Toggle $box
    [void](Wait-Until 5 { (Toggle-State $box) -eq 'On' })
    $is = Toggle-State $box
    Check 'the Electron Mantle: its start at sign-in can be ticked' ($is -eq 'On') "$is $(Why-Not $box $p.Id)"
    if (Press-InDialog $start $p.Id 'the Electron Mantle: Start Mantle') {
      # It makes its start at sign-in first (it gives that 60 s), then starts the live Mantle and ends. When something of
      # that fails it says so in a second dialog and waits for its OK, before it goes live.
      $script:second = $null
      [void](Wait-Until 90 { $p.HasExited -or ($script:second = By-Name $p.Id 'OK' 0) })
      if ($script:second) {
        Check 'the Electron Mantle has nothing to complain about after its question' $false (What-Shows $p.Id)
        [void](Press-InDialog $script:second $p.Id 'the Electron Mantle: OK')
      }
      $ended = Wait-Until 30 { $p.HasExited }
      Check 'the Electron Mantle: the question ends after its answer' $ended (What-Shows $p.Id)
    }
  }
  $live = Wait-Until 150 { (Text-From $electronLog 0) -match 'features: (started|none started)' }
  Check 'the Electron Mantle is live' $live
  if (-not $live) { Tail $electronLog 'mantle.log' }
  # A question nobody answered would stand in the way of the setup below, and hide what that one does.
  if (-not $live -and -not (Test-Path -LiteralPath $consent)) { Say 'its question got no answer: it is ended here'; End-Leftovers }
  $starts = Task-Starts (Get-LogonTask 'Mantle')
  Check 'the Electron Mantle starts at sign-in' ($starts -match [regex]::Escape($electronExe)) $starts
  Say "the installer electron-builder keeps: $(Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'mantle-updater\installer.exe'))"
  Leave-Mark
  $answer = Answer-Hash
  Check 'the Electron Mantle kept the answer' ($answer -ne '')

  Step 'native takes its place'
  Run-Setup $Setup 'over the electron mantle' 0
  $said = Setup-Log 'install'
  Check 'over Electron: it was asked to quit and did' ($said -match 'Mantle quit and put Windows back')
  Check 'over Electron: its own restore script said verified' ($said -match 'restore-windows\.ps1: verified')
  Check-NoneRuns 'over Electron'
  Wait-Baseline 'after native took its place'
  $here = @(Get-ChildItem -LiteralPath $inst -Recurse -File -Force | ForEach-Object { $_.FullName.Substring($inst.Length + 1) })
  $differ = @(Compare-Object -ReferenceObject (@($published) + 'Uninstall Mantle.exe') -DifferenceObject $here | ForEach-Object { "$($_.SideIndicator) $($_.InputObject)" })
  Check 'over Electron: only native files are in the folder' ($differ.Count -eq 0) (($differ | Select-Object -First 10) -join ' | ')
  $entries = @(Apps-Entries)
  Check "over Electron: one entry in Settings > Apps, version $want" ($entries.Count -eq 1 -and $entries[0].GetValue('DisplayVersion') -eq $want) (($entries | ForEach-Object { "$($_.PSChildName) $($_.GetValue('DisplayVersion'))" }) -join ', ')
  Check 'over Electron: its start at sign-in is gone' ($null -eq (Get-LogonTask 'Mantle'))
  $starts = Task-Starts (Get-LogonTask 'Mantle Native')
  Check 'over Electron: native starts at sign-in instead, because it was on' ($starts -match [regex]::Escape($exe)) $starts
  Check 'over Electron: the Start menu holds the two native entries only' ((@(Get-ChildItem -LiteralPath $menu -ErrorAction SilentlyContinue | ForEach-Object { $_.Name } | Sort-Object) -join '|') -eq 'Mantle.lnk|Restore Windows taskbar.lnk') ((Get-ChildItem -LiteralPath $menu -ErrorAction SilentlyContinue | ForEach-Object { $_.Name }) -join ', ')
  Check 'over Electron: the settings and the answer are untouched' ((Test-Path -LiteralPath $keep) -and $answer -ne '' -and (Answer-Hash) -eq $answer)
  Check 'over Electron: the kept copy of its installer is gone' (-not (Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'mantle-updater')))
  Say "other folders with its name: $((@(Get-ChildItem -LiteralPath $env:LOCALAPPDATA, $env:APPDATA -Directory -Filter '*mantle*' | ForEach-Object { $_.Name })) -join ', ')"
  $asked = Length-Of $askLog
  Go-Live 'the first native start after Electron'
  Check 'the answer given to the Electron Mantle counts: native did not ask' ($asked -gt 0 -and (Length-Of $askLog) -eq $asked)

  Step 'and removed again'
  Put-Leftovers
  Remove-Mantle 'removed after electron'
  Check "removed after electron: the update folder held only Mantle's files, and is gone" (-not (Test-Path -LiteralPath $updates))
  Check 'the settings are still kept' ((Test-Path -LiteralPath $keep) -and (Test-Path -LiteralPath $consent))

  # -------------------------------------------------------------- 9. back to the published Electron Mantle
  # Someone who tried native and wants the old one again: remove native, install the old setup, open it. It
  # starts on the settings and the shell record native left behind, and the answer in them is already given.
  Step 'going back: the published Electron Mantle installs and starts where native was removed'
  Check 'going back: native is gone before the old setup runs' (-not (Test-Path -LiteralPath $inst) -and @(Apps-Entries).Count -eq 0)
  $code = Run-Program $ElectronSetup '/S' 600
  Check 'going back: the Electron setup ends with 0' ($code -eq 0) "it ended with $code"
  Check 'going back: its Mantle.exe is in the program folder' (Test-Path -LiteralPath $electronExe -PathType Leaf)
  Check 'going back: no MantleNative.exe is beside it' (-not (Test-Path -LiteralPath $exe))
  $entries = @(Apps-Entries)
  Check "going back: one Mantle in Settings > Apps, version $electronWant" ($entries.Count -eq 1 -and $entries[0].GetValue('DisplayVersion') -eq $electronWant) (($entries | ForEach-Object { "$($_.PSChildName) $($_.GetValue('DisplayVersion'))" }) -join ', ')
  Check 'going back: the settings are still there' ((Test-Path -LiteralPath $keep) -and (Test-Path -LiteralPath $consent))
  $starts = Task-Starts (Get-LogonTask 'Mantle Native')
  Check 'going back: no start at sign-in of native is left' ($null -eq (Get-LogonTask 'Mantle Native')) $starts
  Check-NoneRuns 'going back'
  $from = Length-Of $electronLog
  $given = Answer-Hash
  $p = Open-Mantle $electronExe
  $isLive = { (Text-From $electronLog $from) -match 'features: (started|none started)' }
  [void](Wait-Until 150 { (& $isLive) -or $null -ne (Box-Of $p.Id) })
  $live = & $isLive
  Check 'going back: the Electron Mantle is live on the settings native left' $live
  if (-not $live) { Tail $electronLog 'mantle.log' }
  # a complaint may come a moment after it is live
  [void](Wait-Until 10 { $null -ne (Box-Of $p.Id) })
  $box = Box-Of $p.Id
  $asks = if ($box) { $box.FindFirst($tree::Subtree, (Prop $element::NameProperty 'Start Mantle')) } else { $null }
  Check 'going back: it did not ask again' ($null -eq $asks) $(if ($asks) { What-Shows $p.Id })
  Check 'going back: it has nothing to complain about' ($null -eq $box -or $null -ne $asks) $(if ($box) { What-Shows $p.Id })
  Check 'going back: the answer is as it was' ($given -ne '' -and (Answer-Hash) -eq $given)
  Remove-Mantle 'going back, removed'
  Check 'going back, removed: the settings are still kept' ((Test-Path -LiteralPath $keep) -and (Test-Path -LiteralPath $consent))
} catch {
  Check 'the test ran to its end' $false "$($_.Exception.Message) (line $($_.InvocationInfo.ScriptLineNumber))"
} finally {
  if (@(From-Install).Count) { End-Leftovers }
  # the last setup's or removal's own transcripts, as they are
  Copy-Item -Path (Join-Path $env:TEMP 'mantle-setup-*.log') -Destination $Out -Force -ErrorAction SilentlyContinue
  foreach ($f in @($log, $electronLog, $askLog)) {
    if (Test-Path -LiteralPath $f) { Copy-Item -LiteralPath $f -Destination (Join-Path $Out ((Split-Path -Leaf (Split-Path -Parent $f)) + '-' + (Split-Path -Leaf $f))) -Force -ErrorAction SilentlyContinue }
  }
}
Say ''
foreach ($f in $script:failed) { Say "FAIL $f" }
Write-Output "INSTALL TEST: $script:passed passed, $($script:failed.Count) failed"
if ($script:failed.Count) { exit 1 }
exit 0
