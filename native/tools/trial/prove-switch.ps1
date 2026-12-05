<#
  native/tools/trial/prove-switch.ps1 - the early trial's way in and out (docs/trial-early.md), proven on a CI
  runner. RUNNER ONLY: it refuses unless CI or GITHUB_ACTIONS is set, because it changes logon tasks, starts native
  Mantle with --live and puts the shell back. Never run it on a real desktop.
  It ends a live main with Stop-Process -Force (phase 2c), so it runs ONLY on the cloud runner through cloudtest,
  never locally, the same as ci-*.ps1.

    pwsh -NoProfile -File native/tools/trial/prove-switch.ps1 -Exe <MantleNative.exe> -Repo <repo root> [-Out <dir>]

  What stands in on the runner:
  - Electron Mantle's logon task "Mantle": a stand-in task whose action is "cmd.exe /c exit 0" (the runner has no
    Electron logon task). Electron itself is the repo clone the parity stages run (node_modules\electron); it is not
    running live, so switch-to-native's "electron . --quit" finds nothing to quit and its lockfile is not held.
  The checks, each printed as "  ok <what>" or "  FAIL <what>", then one line "SWITCH: ok (...)" or "SWITCH: FAILED (...)":
  1. before: no MantleNative.exe runs and Local\Mantle.LiveShell is not held
  2. switch-to-native.ps1 -Exe <exe> -ElectronClone <repo> -StartNative: exit 0 and its "done" line; "Mantle" is
     disabled, "Mantle Native" is enabled and runs that exe; native comes up live (MantleNative.exe runs and holds
     Local\Mantle.LiveShell) within 60 s
  2b. while live (r19 items 3, 4, 6), from the native log lines this run added: no "left for it" write refusal;
     supervisor-main.json in %APPDATA%\mantle names native's pid; "crash recovery on" and no "crash recovery is off";
     one Mantle.Sidecar.exe --supervise=<native pid>; the taskbar on auto-hide (ABM_GETSTATE) with no uncleared
     "auto-hide NOT in force" line. notif-banners.json is only noted (it is written only when the takeover has an app)
     The fixture: the runner's taskbar is made always visible first (put back at the end, whatever happens), and a
     shell-state.json (restored:false) owned by a running stand-in from native's own folder (a copy of System32's
     PING.EXE) is planted before the task starts native, so "native did not refuse its live start" is checked too
  2c. End task (lane endtask-restore): the live native main is ended with TerminateProcess (Stop-Process -Force, the
     way Task Manager's End task ends a process); its sidecar goes with it, so its own restore never runs. From the
     lines this run adds to supervisor.log: the supervisor ran the restore script BEFORE it started Mantle again
     ("left Windows changed ... ran before it is started again: done and verified"), and it started Mantle again;
     then native is live again (a new pid holds Local\Mantle.LiveShell) within 90 s. A quit hung past the 12 s hard
     stop is NOT proven here: the app has no test-only hook that makes its quit hang
  3. switch-back.ps1 -Exe <exe> -StartElectron: exit 0, a "| verified:" line from restore-windows.ps1 and its "done"
     line; "Mantle" is enabled again, "Mantle Native" is disabled; no MantleNative.exe from that path runs; the lock
     is gone (or free); Electron's lockfile is not held; no Mantle.Sidecar.exe --supervise is left
  Both tasks are deleted at the end (the runner is thrown away anyway).
#>
param(
  [Parameter(Mandatory = $true)][string]$Exe,
  [Parameter(Mandatory = $true)][string]$Repo,
  [string]$Out = '',
  # the trial zip (publish.ps1 -Zip): when given, it is unpacked OUTSIDE the repo and that copy is the one switched to,
  # so the proof runs the owner's layout (no checkout's sidecar\bin to fall back on)
  [string]$Zip = ''
)
$ErrorActionPreference = 'Stop'
if (-not ($env:CI -or $env:GITHUB_ACTIONS)) { Write-Host 'SWITCH: FAILED (refused: runner only; CI and GITHUB_ACTIONS are not set, and this changes logon tasks and the shell)'; exit 2 }
if ($Zip) {
  $base = $env:RUNNER_TEMP; if (-not $base) { $base = $env:TEMP }
  $unpack = Join-Path $base 'MantleNative-trial'
  if (Test-Path -LiteralPath $unpack) { Remove-Item -Recurse -Force -LiteralPath $unpack }
  Expand-Archive -LiteralPath $Zip -DestinationPath $unpack
  $Exe = Join-Path $unpack 'MantleNative.exe'
  Write-Host "  the trial zip is unpacked to $unpack (outside the repo); its MantleNative.exe is the one switched to"
}
$Exe = [System.IO.Path]::GetFullPath($Exe)
if (-not (Test-Path -LiteralPath $Exe -PathType Leaf)) { Write-Host "SWITCH: FAILED (no exe at $Exe)"; exit 1 }
$Repo = [System.IO.Path]::GetFullPath($Repo)
if ($Out) { New-Item -ItemType Directory -Force -Path $Out | Out-Null }
$fails = [System.Collections.Generic.List[string]]::new()
$notes = [System.Collections.Generic.List[string]]::new()
function Say([string]$s) { Write-Host $s }
function Check([bool]$ok, [string]$what) { if ($ok) { Say "  ok $what" } else { Say "  FAIL $what"; $fails.Add($what) } }
function Note([string]$what) { Say "  note $what"; $notes.Add($what) }

$toolsDir = Join-Path (Split-Path -Parent $Exe) 'tools'
$toNative = Join-Path $toolsDir 'switch-to-native.ps1'
$back = Join-Path $toolsDir 'switch-back.ps1'
if (-not (Test-Path -LiteralPath $toNative) -or -not (Test-Path -LiteralPath $back)) {
  # a folder published without -Zip has no switch scripts: use the repo's copies (the same files)
  $toNative = Join-Path $Repo 'native\tools\switch-to-native.ps1'
  $back = Join-Path $Repo 'native\tools\switch-back.ps1'
  Note "the published folder has no switch scripts (built without -Zip): the repo's copies run"
} else { Say "  the switch scripts next to the exe run (the zip's layout)" }
$lockFile = Join-Path (Join-Path $env:APPDATA 'mantle') 'lockfile'

function Task([string]$name) {
  # -> $null (absent) or @{ Enabled; Command }
  $xml = & schtasks.exe /Query /TN $name /XML 2>$null
  if ($LASTEXITCODE -ne 0 -or -not $xml) { return $null }
  [xml]$x = ($xml -join "`n")
  $ns = @{ t = 'http://schemas.microsoft.com/windows/2004/02/mit/task' }
  $en = Select-Xml -Xml $x -XPath '//t:Settings/t:Enabled' -Namespace $ns
  $cmd = Select-Xml -Xml $x -XPath '//t:Actions/t:Exec/t:Command' -Namespace $ns
  return @{ Enabled = (-not $en) -or ($en.Node.InnerText -eq 'true'); Command = $(if ($cmd) { $cmd.Node.InnerText.Trim('"') } else { '' }) }
}
function LiveLock() {
  # 'absent' (no such mutex), 'free' (it exists and nobody holds it), 'held', or 'abandoned'
  $m = $null
  if (-not [System.Threading.Mutex]::TryOpenExisting('Local\Mantle.LiveShell', [ref]$m)) { return 'absent' }
  try {
    if ($m.WaitOne(0)) { $m.ReleaseMutex(); return 'free' }
    return 'held'
  } catch [System.Threading.AbandonedMutexException] { try { $m.ReleaseMutex() } catch { }; return 'abandoned' }
  finally { $m.Dispose() }
}
function NativeProcs() { @(Get-Process -Name 'MantleNative' -ErrorAction SilentlyContinue | Where-Object { $_.Path -and ($_.Path -ieq $Exe) }) }
function LockHeld([string]$file) {
  if (-not (Test-Path -LiteralPath $file)) { return $false }
  try { $s = [System.IO.File]::Open($file, 'Open', 'Read', 'None'); $s.Dispose(); return $false } catch { return $true }
}
function Run51([string]$script, [string[]]$argv, [string]$tag) {
  # the switch scripts are Windows PowerShell 5.1 scripts: run them the way the trial doc does
  $all = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $script) + $argv
  # (not $out: PowerShell names are case-insensitive, and $Out is this script's output folder)
  $got = @(& powershell.exe @all 2>&1 | ForEach-Object { [string]$_ })
  $code = $LASTEXITCODE
  foreach ($l in $got) { Say "    $tag | $l" }
  if ($Out) { $got | Set-Content -Encoding utf8 (Join-Path $Out "$tag.txt") }
  return @{ Code = $code; Lines = $got }
}

function Elevated() {
  $id = [System.Security.Principal.WindowsIdentity]::GetCurrent()
  return ([System.Security.Principal.WindowsPrincipal]::new($id)).IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)
}
function Run51Limited([string]$script, [string[]]$argv, [string]$tag) {
  # What a normal (not "Run as administrator") terminal does: the logon task starts native with a limited token
  # (RunLevel LeastPrivilege), and native's single-instance pipe accepts only the same user's token. So when this
  # job is elevated, the script runs through a one-shot LIMITED task, like the owner's own terminal would.
  $dir = $Out; if (-not $dir) { $dir = $env:TEMP }
  $txt = Join-Path $dir "$tag.txt"; $flag = Join-Path $dir "$tag.done"; $cmd = Join-Path $dir "$tag.cmd"
  Remove-Item -Force -ErrorAction SilentlyContinue $txt, $flag
  $q = ($argv | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }) -join ' '
  Set-Content -LiteralPath $cmd -Encoding ascii -Value @(
    '@echo off',
    ('powershell.exe -NoProfile -ExecutionPolicy Bypass -File "' + $script + '" ' + $q + ' > "' + $txt + '" 2>&1'),
    # the redirect goes FIRST: "echo exit 0>> file" would read "0>>" as a stdin redirect and lose the line (run 45786489804)
    ('>> "' + $txt + '" echo exit %ERRORLEVEL%'),
    ('> "' + $flag + '" echo done'))
  $null = & schtasks.exe /Create /TN 'MantleTrialStep' /TR ('"' + $cmd + '"') /SC ONCE /ST 23:59 /RL LIMITED /F 2>&1
  $null = & schtasks.exe /Run /TN 'MantleTrialStep' 2>&1
  for ($i = 0; $i -lt 240 -and -not (Test-Path -LiteralPath $flag); $i++) { Start-Sleep -Milliseconds 500 }
  & schtasks.exe /Delete /TN 'MantleTrialStep' /F 2>$null | Out-Null
  $got = @(); if (Test-Path -LiteralPath $txt) { $got = @(Get-Content -LiteralPath $txt) }
  $code = -1
  $last = @($got | Where-Object { $_ -match '^exit -?\d+' } | Select-Object -Last 1)
  if ($last) { $code = [int](($last[0] -replace '^exit ', '').Trim()) }
  $got = @($got | Where-Object { $_ -notmatch '^exit -?\d+' })
  foreach ($l in $got) { Say "    $tag | $l" }
  if (-not (Test-Path -LiteralPath $flag)) { Say "    $tag | (the limited task did not finish in 120 s)" }
  return @{ Code = $code; Lines = $got }
}

Say "prove-switch: exe $Exe; Electron clone $Repo; session $([System.Diagnostics.Process]::GetCurrentProcess().SessionId); user $env:USERNAME; elevated $(Elevated)"

# ---- the stand-in Electron task
& schtasks.exe /Delete /TN 'Mantle Native' /F 2>$null | Out-Null
& schtasks.exe /Delete /TN 'Mantle' /F 2>$null | Out-Null
$made = & schtasks.exe /Create /TN 'Mantle' /TR 'cmd.exe /c exit 0' /SC ONLOGON /RL LIMITED /F 2>&1
if ($LASTEXITCODE -ne 0) {
  Note ("an ONLOGON stand-in could not be made (" + ($made -join ' ') + "): a ONCE task stands in")
  $made = & schtasks.exe /Create /TN 'Mantle' /TR 'cmd.exe /c exit 0' /SC ONCE /ST 23:59 /F 2>&1
}
$t = Task 'Mantle'
Check ($null -ne $t -and $t.Enabled) "the stand-in Electron task 'Mantle' exists and is enabled before the switch"

# ---- 1 before
Check ((NativeProcs).Count -eq 0) 'before: no MantleNative.exe runs'
$l0 = LiveLock
Check ($l0 -ne 'held') "before: Local\Mantle.LiveShell is not held ($l0)"

# the taskbar's auto-hide flag, as Windows reports and sets it (ABM_GETSTATE 4 / ABM_SETSTATE 10, ABS_AUTOHIDE 1)
Add-Type -Namespace ProveSwitch -Name AppBar -MemberDefinition @'
[StructLayout(LayoutKind.Sequential)] public struct APPBARDATA { public uint cbSize; public IntPtr hWnd; public uint uCallbackMessage; public uint uEdge; public int left, top, right, bottom; public IntPtr lParam; }
[DllImport("shell32.dll")] static extern UIntPtr SHAppBarMessage(uint msg, ref APPBARDATA d);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string name);
public static uint State() { var d = new APPBARDATA(); d.cbSize = (uint)Marshal.SizeOf(typeof(APPBARDATA)); return (uint)SHAppBarMessage(4, ref d); }
public static void Set(uint state) { var d = new APPBARDATA(); d.cbSize = (uint)Marshal.SizeOf(typeof(APPBARDATA)); d.hWnd = FindWindowW("Shell_TrayWnd", null); d.lParam = (IntPtr)state; SHAppBarMessage(10, ref d); }
'@
$abm0 = [ProveSwitch.AppBar]::State()
$standIn = $null; $standInExe = ''
try {
# item 6 must be able to fail: the runner's taskbar starts always visible, so native has to hide it (the runner's own
# state is put back in the finally below, whatever happens)
[ProveSwitch.AppBar]::Set(0)
Start-Sleep -Milliseconds 500
$abmBefore = [ProveSwitch.AppBar]::State()
Check (($abmBefore -band 1) -eq 0) "before: the runner's taskbar is always visible, so native has to hide it (ABM_GETSTATE $abmBefore; the runner had $abm0)"

# ---- 2 switch to native
# the live checks read only what this run adds to the native log
$nlog = Join-Path (Join-Path $env:APPDATA 'mantle') 'mantle-native.log'
$nlogFrom = 0L; if (Test-Path -LiteralPath $nlog) { $nlogFrom = (Get-Item -LiteralPath $nlog).Length }
function NewLogLines() {
  # the native log lines written since the switch started (the whole file if it was rotated or made since)
  if (-not (Test-Path -LiteralPath $nlog)) { return @() }
  $fs = [System.IO.File]::Open($nlog, 'Open', 'Read', 'ReadWrite, Delete')
  try {
    $from = $nlogFrom; if ($fs.Length -lt $from) { $from = 0L }
    $null = $fs.Seek($from, 'Begin')
    $text = [System.IO.StreamReader]::new($fs, [System.Text.Encoding]::UTF8).ReadToEnd()
  } finally { $fs.Dispose() }
  return @($text -split "`r?`n" | Where-Object { $_ })
}
Say 'switch-to-native:'
# without -StartNative: the shell state below is planted AFTER its restore (which would mark it restored), then the task runs
$r = Run51 $toNative @('-Exe', $Exe, '-ElectronClone', $Repo) 'to-native'
Check ($r.Code -eq 0) "switch-to-native.ps1 exit 0 (was $($r.Code))"
Check (@($r.Lines | Where-Object { $_ -like 'switch-to-native: done:*' }).Count -gt 0) 'switch-to-native printed its done line'
Check (@($r.Lines | Where-Object { $_ -cmatch '^\s*\| verified:' }).Count -gt 0) "switch-to-native: Electron's restore-windows.ps1 printed verified:"
$te = Task 'Mantle'; $tn = Task 'Mantle Native'
Check ($null -ne $te -and -not $te.Enabled) "after switch-to-native: 'Mantle' is disabled"
Check ($null -ne $tn -and $tn.Enabled) "after switch-to-native: 'Mantle Native' is enabled"
Check ($null -ne $tn -and $tn.Command -ieq $Exe) "after switch-to-native: 'Mantle Native' runs $Exe (it runs '$(if ($tn) { $tn.Command })')"

# r19 item 3 (TwoShells StatePidOurs): plant the shell state a live native's own helper leaves, a session that has not put
# Windows back (restored:false) owned by a RUNNING process whose exe sits in native's own folder. The stand-in is a copy
# of Windows' own PING.EXE (System32), copied only into this runner's unpack folder and pinging 127.0.0.1. Native must
# take it as its own helper: start live and write the user's files. Without StatePidOurs it refuses its live start.
$standInExe = Join-Path (Split-Path -Parent $Exe) 'standin-ping.exe'
Copy-Item -LiteralPath (Join-Path $env:SystemRoot 'System32\PING.EXE') -Destination $standInExe -Force
$standIn = Start-Process -FilePath $standInExe -ArgumentList @('-n', '600', '127.0.0.1') -WindowStyle Hidden -PassThru
$stateFile = Join-Path (Join-Path $env:APPDATA 'mantle') 'shell-state.json'
Set-Content -LiteralPath $stateFile -Encoding ascii -Value ('{"pid":' + $standIn.Id + ',"restored":false}')
Say "  planted $stateFile (restored:false, pid $($standIn.Id) = $standInExe, running)"
$null = & schtasks.exe /Run /TN 'Mantle Native' 2>&1
Say "  started 'Mantle Native' through the Task Scheduler"

# the planted restored:false also makes native's dirty-start restore run first (up to 30 s), so up to 90 s here
$up = $false; $lk = 'absent'
for ($i = 0; $i -lt 180; $i++) {
  if ((NativeProcs).Count -gt 0) { $lk = LiveLock; if ($lk -eq 'held') { $up = $true; break } }
  Start-Sleep -Milliseconds 500
}
$np = NativeProcs
Check ($np.Count -gt 0) "native started through the task within 90 s ($($np.Count) process(es)$(if ($np.Count) { ', session ' + $np[0].SessionId }))"
Check $up "native holds Local\Mantle.LiveShell (it is the live shell; the lock reads $lk)"
# TwoShells.Verdict's refusal (Program.cs): "... so this native Mantle did not start: only one of them may own the taskbar"
$refused = @(NewLogLines | Where-Object { $_ -match 'did not start: only one of them may own the taskbar' })
foreach ($l in @($refused | Select-Object -First 2)) { Say "    native-log | $l" }
Check ($refused.Count -eq 0) "native did not refuse its live start (the planted state is its own helper's; $($refused.Count) refusal line(s))"
if (Test-Path -LiteralPath $nlog) {
  $tail = @(Get-Content -LiteralPath $nlog -Tail 400)
  foreach ($l in @($tail | Where-Object { $_ -match 'live shell: holding|two shells|mantle: |restore|refus' } | Select-Object -Last 12)) { Say "    native-log | $l" }
} else { Note "no native log at $nlog yet" }
Start-Sleep -Seconds 8   # let the live start settle (the taskbar, the app bar, the supervisor)

# ---- 2b while live: native keeps its own data and its crash recovery (r19 items 3, 4 and 6)
$live = NewLogLines
$nativePid = $(if ($np.Count) { $np[0].Id } else { -1 })
# item 3: the write gate lets a live native write the user's files (TwoShells StatePidOurs); a refusal logs "... is left for
# it (native writes only as the only shell)" (WriteGate.cs Refusal, RefuseFolder)
$leftFor = @($live | Where-Object { $_ -match 'left for it \(native writes only as the only shell\)' })
foreach ($l in @($leftFor | Select-Object -First 6)) { Say "    native-log | $l" }
Check ($leftFor.Count -eq 0) "while live: native refused none of the user's files (no 'left for it' line; $($leftFor.Count) found)"
# items 3 and 4: the crash-recovery record is written in the user's data folder and names this live process
$supMain = Join-Path (Join-Path $env:APPDATA 'mantle') 'supervisor-main.json'
$rec = $null; try { if (Test-Path -LiteralPath $supMain) { $rec = Get-Content -Raw -LiteralPath $supMain | ConvertFrom-Json } } catch { }
Check ($null -ne $rec -and $rec.native -eq $true -and [int]$rec.pid -eq $nativePid) "while live: $supMain is written by native for pid $nativePid (it reads $(if ($rec) { 'pid ' + $rec.pid + ', native ' + $rec.native } else { 'nothing' }))"
# item 4: crash recovery is armed while live (Supervisor.Wanted live=on; Start/OnLine log "crash recovery on: ...")
$crOn = @($live | Where-Object { $_ -match 'crash recovery on: supervisor pid' })
$crOff = @($live | Where-Object { $_ -match 'crash recovery is off|crash recovery is OFF' })
foreach ($l in @($crOff | Select-Object -First 3)) { Say "    native-log | $l" }
Check ($crOn.Count -gt 0 -and $crOff.Count -eq 0) "while live: the native log says crash recovery is on ($($crOn.Count) 'on' line(s), $($crOff.Count) 'off' line(s))"
$supLive = @(Get-CimInstance Win32_Process -Filter "Name='Mantle.Sidecar.exe'" -ErrorAction SilentlyContinue | Where-Object { $_.CommandLine -match ('--supervise=' + $nativePid + '(\s|"|$)') })
Check ($supLive.Count -eq 1) "while live: one Mantle.Sidecar.exe --supervise=$nativePid watches native ($($supLive.Count))"
# item 6: the taskbar is on auto-hide while live, so the bar's "Windows taskbar showing" pip (TaskbarProblem.Showing) is
# not up: the flag as Windows reports it, and no "auto-hide NOT in force" line that a later "in force" line did not clear
# (the runner's taskbar was made always visible before the switch, so this flag is native's doing)
$abs = [ProveSwitch.AppBar]::State()
$hide = @($live | Where-Object { $_ -match 'mantle: taskbar auto-hide (NOT in force|in force on attempt)' } | Select-Object -Last 1)
$hideLast = $(if ($hide.Count) { $hide[0] } else { '' })
if ($hideLast) { Say "    native-log | $hideLast" }
Check ((($abs -band 1) -eq 1) -and ($hideLast -notmatch 'NOT in force')) "while live: the Windows taskbar is on auto-hide, so no 'Windows taskbar showing' pip (ABM_GETSTATE $abs)"
# not a check: the banner record is written only when the takeover finds an app to turn off; a refusal is the check above
$banners = Join-Path (Join-Path $env:APPDATA 'mantle') 'notif-banners.json'
Note ("notif-banners.json while live: " + $(if (Test-Path -LiteralPath $banners) { 'written' } else { 'not written (no app to take over, or the takeover is off)' }))

# ---- 2c End task (lane endtask-restore, CrashLoop.LeftChanged): a main ended by TerminateProcess takes its sidecar with
# it (the kill-on-close job), so shell-state.json still says restored:false. The supervisor must run the restore script
# before it starts Mantle again. Stop-Process -Force ends it with exit code 0xFFFFFFFF, not 1, so the supervisor reads a
# crash and takes the restart road (exit code 1 with the helper ended too is a tree kill, which already restored).
Say 'end task:'
$supLog = Join-Path (Join-Path $env:APPDATA 'mantle') 'supervisor.log'
$supFrom = 0L; if (Test-Path -LiteralPath $supLog) { $supFrom = (Get-Item -LiteralPath $supLog).Length }
function SupLines() {
  # the supervisor.log lines written since the End task (the whole file if it was rotated or made since); no paths in them
  if (-not (Test-Path -LiteralPath $supLog)) { return @() }
  $fs = [System.IO.File]::Open($supLog, 'Open', 'Read', 'ReadWrite, Delete')
  try {
    $from = $supFrom; if ($fs.Length -lt $from) { $from = 0L }
    $null = $fs.Seek($from, 'Begin')
    $text = [System.IO.StreamReader]::new($fs, [System.Text.Encoding]::UTF8).ReadToEnd()
  } finally { $fs.Dispose() }
  return @($text -split "`r?`n" | Where-Object { $_ })
}
$st = $null; try { if (Test-Path -LiteralPath $stateFile) { $st = Get-Content -Raw -LiteralPath $stateFile | ConvertFrom-Json } } catch { }
Note ("before the End task, shell-state.json reads " + $(if ($st) { 'pid ' + $st.pid + ', restored ' + $st.restored } else { 'nothing' }))
$killed = $false
if ($nativePid -gt 0) {
  try { Stop-Process -Id $nativePid -Force -ErrorAction Stop; $killed = $true } catch { Say ("    end task | Stop-Process: " + $_.Exception.Message) }
}
Check $killed "end task: the live native (pid $nativePid) was ended with TerminateProcess"
# up to 90 s: the supervisor waits up to 10 s for the dead main's helpers, runs the restore script, then starts it again
$again = @()
for ($i = 0; $killed -and $i -lt 180; $i++) {
  $again = @(SupLines | Where-Object { $_ -match 'supervisor: started Mantle again as pid \d+' })
  if ($again.Count) { break }
  Start-Sleep -Milliseconds 500
}
$sl = SupLines
foreach ($l in @($sl | Select-Object -Last 12)) { Say "    supervisor | $l" }
$leftLine = @($sl | Where-Object { $_ -match ('Mantle ' + $nativePid + ' left Windows changed') } | Select-Object -Last 1)
Check ($leftLine.Count -gt 0 -and $leftLine[0] -match 'the restore script ran before it is started again: done and verified') "end task: the supervisor ran the restore script before it started Mantle again, done and verified ($(@($sl | Where-Object { $_ -match 'left Windows changed' }).Count) 'left Windows changed' line(s))"
Check ($again.Count -gt 0) "end task: the supervisor started Mantle again ($($again.Count) 'started Mantle again' line(s))"
$up2 = $false; $lk2 = 'absent'; $np2 = @()
for ($i = 0; $again.Count -and $i -lt 180; $i++) {
  $np2 = @(NativeProcs | Where-Object { $_.Id -ne $nativePid })
  if ($np2.Count -gt 0) { $lk2 = LiveLock; if ($lk2 -eq 'held') { $up2 = $true; break } }
  Start-Sleep -Milliseconds 500
}
Check $up2 "end task: native is live again within 90 s (a new pid $(if ($np2.Count) { $np2[0].Id } else { 'none' }) holds Local\Mantle.LiveShell; the lock reads $lk2)"
if ($up2) { Start-Sleep -Seconds 8 }   # let the restarted live start settle before switch-back

# ---- 3 switch back
Say 'switch-back:'
if (Elevated) {
  Note 'this job is elevated, so switch-back runs through a one-shot LIMITED task (a normal terminal, the token the logon task gives native)'
  $b = Run51Limited $back @('-Exe', $Exe, '-StartElectron') 'back'
} else { $b = Run51 $back @('-Exe', $Exe, '-StartElectron') 'back' }
if (Test-Path -LiteralPath $nlog) {
  foreach ($l in @(Get-Content -LiteralPath $nlog -Tail 400 | Where-Object { $_ -match 'single instance|quit|stand|restore|exit:' } | Select-Object -Last 14)) { Say "    native-log | $l" }
}
Check ($b.Code -eq 0) "switch-back.ps1 exit 0 (was $($b.Code))"
Check (@($b.Lines | Where-Object { $_ -cmatch '^\s*\| verified:' }).Count -gt 0) "switch-back: restore-windows.ps1 printed verified: after the native run"
Check (@($b.Lines | Where-Object { $_ -like 'switch-back: done*' }).Count -gt 0) 'switch-back printed its done line'
$te = Task 'Mantle'; $tn = Task 'Mantle Native'
Check ($null -ne $te -and $te.Enabled) "after switch-back: 'Mantle' is enabled again"
Check ($null -eq $tn -or -not $tn.Enabled) "after switch-back: 'Mantle Native' is disabled"
Check ((NativeProcs).Count -eq 0) 'after switch-back: no MantleNative.exe from that path runs'
$l1 = LiveLock
Check ($l1 -eq 'absent' -or $l1 -eq 'free') "after switch-back: nothing holds Local\Mantle.LiveShell ($l1)"
Check (-not (LockHeld $lockFile)) "after switch-back: Electron's lockfile is not held ($lockFile)"
$sup = @(Get-CimInstance Win32_Process -Filter "Name='Mantle.Sidecar.exe'" -ErrorAction SilentlyContinue | Where-Object { $_.CommandLine -match '--supervise' })
Check ($sup.Count -eq 0) "after switch-back: no Mantle.Sidecar.exe --supervise is left ($($sup.Count))"

# ---- clean up (the runner is thrown away; the next stage still gets a plain desktop)
& schtasks.exe /Delete /TN 'Mantle Native' /F 2>$null | Out-Null
& schtasks.exe /Delete /TN 'Mantle' /F 2>$null | Out-Null
} catch {
  Check $false ("the proof stopped on an error: " + $_.Exception.Message)
} finally {
  # whatever happened: the stand-in stops and goes, and the runner's taskbar gets its own auto-hide flag back
  if ($standIn) { try { if (-not $standIn.HasExited) { $standIn.Kill() } } catch { } }
  if ($standInExe) { Start-Sleep -Milliseconds 300; Remove-Item -LiteralPath $standInExe -Force -ErrorAction SilentlyContinue }
  try { [ProveSwitch.AppBar]::Set($abm0) } catch { }
  Say "  the runner's taskbar flag is back to $abm0 (it reads $([ProveSwitch.AppBar]::State()))"
}

$n = $fails.Count
if ($n -gt 0) { Say "SWITCH: FAILED ($n check(s) failed: $($fails -join '; '))"; exit 1 }
Say ("SWITCH: ok (to native and back: tasks swapped and swapped back, native live then stopped, verified twice, lock and lockfile free" + $(if ($notes.Count) { '; notes: ' + ($notes -join '; ') } else { '' }) + ')')
exit 0
