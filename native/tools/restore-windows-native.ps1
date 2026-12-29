# native/tools/restore-windows-native.ps1 - put Windows back when native Mantle hangs or cannot be asked.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File restore-windows-native.ps1 [-Exe <MantleNative.exe>]
#   ... -StateFile <path>       default: %APPDATA%\mantle\shell-state.json (a live run's data root)
#   ... -RestoreScript <path>   default: restore-windows.ps1 beside this file, else the repo's tools\
#   ... -RestartExplorer        passed on: bounce explorer.exe if the taskbar is still wrong at the end
#   ... -DryRun                 print what it would do; no process is listed or ended, nothing is restored
#   ... -DryRun -ProcessList <json>   a MADE-UP list to match instead of this PC's (what the tests use)
#
# The shared restore-windows.ps1 knows Electron Mantle's processes, not MantleNative.exe: with native still running,
# native would hide the taskbar again behind its back. So this one, needing nothing of Mantle either:
#   1. ends native's crash-recovery supervisors FIRST (they would read step 2 as a crash and start native again)
#   2. ends MantleNative.exe, matched by the FULL PATH of the exe, never by name: a second copy in another folder,
#      a --test instance (its command line says --test) and every other program are left alone
#   3. ends the Mantle.Sidecar.exe processes that belonged to it: its children, or those run from its own folder
#   4. runs restore-windows.ps1 -NoKill, whose verdict (its "verified:" line and exit code) is this script's own
# Each is ended only while it is still the listed one (name and start time): a pid that has gone to another program is left
# alone, and what cannot be checked is not ended and makes the verdict NOT VERIFIED, unless it ends by itself in 5 s
# (a sidecar does once its native is gone, and Windows does not tell the start time of a process that is just ending).
# Windows PowerShell 5.1 only, like the script it runs. Clean ways to stop native: its tray menu, --quit.
[CmdletBinding()]
param(
  [string]$Exe = '',
  [string]$StateFile = '',
  [string]$RestoreScript = '',
  [switch]$RestartExplorer,
  [switch]$DryRun,
  [string]$ProcessList = ''
)
$ErrorActionPreference = 'Stop'
function J([string]$a, [string]$b) { return [System.IO.Path]::Combine($a, $b) }
function Parent([string]$p) { return [System.IO.Path]::GetDirectoryName($p) }
function Say([string]$text) { Write-Output $text }
function Same([string]$a, [string]$b) { return [string]::Equals($a, $b, [System.StringComparison]::OrdinalIgnoreCase) }
$bad = New-Object System.Collections.ArrayList
function Problem([string]$text) { [void]$bad.Add($text); Write-Output "  PROBLEM  $text" }

if ($ProcessList -and -not $DryRun) { Say 'restore-windows-native: STOPPED: -ProcessList is a made-up list and works only with -DryRun'; exit 1 }
if (-not $Exe) { $Exe = J (Parent $PSScriptRoot) 'MantleNative.exe' }
$Exe = [System.IO.Path]::GetFullPath($Exe)
$folder = Parent $Exe
if (-not $StateFile) { $StateFile = J (J $env:APPDATA 'mantle') 'shell-state.json' }
if (-not $RestoreScript) {
  $RestoreScript = J $PSScriptRoot 'restore-windows.ps1'
  if (-not (Test-Path -LiteralPath $RestoreScript -PathType Leaf)) { $RestoreScript = J (J (Parent (Parent $PSScriptRoot)) 'tools') 'restore-windows.ps1' }
}
if ($DryRun) { Say 'restore-windows-native: DRY RUN, nothing is changed' }
if (-not (Test-Path -LiteralPath $RestoreScript -PathType Leaf)) { Say "restore-windows-native: STOPPED: no file at $RestoreScript, so nothing was ended either. Press Ctrl+Shift+Esc, select Windows Explorer, then Restart."; exit 1 }
# A missing exe is no reason to stop: Windows still has to be put back. There is only nothing of native to end.
if (-not (Test-Path -LiteralPath $Exe -PathType Leaf)) { Say "  note: no file at $Exe; say -Exe <MantleNative.exe> if native Mantle runs from another folder" }

function IsTest($p) { return "$($p.CommandLine)" -match '(^|\s)"?--test"?(\s|$)' }

# The list: pid, parent, name, path, command line, start time. A dry run never reads this PC's.
$all = @()
if ($ProcessList) { $all = @((Get-Content -Raw -Encoding UTF8 -LiteralPath $ProcessList | ConvertFrom-Json) | ForEach-Object { $_ }) }
elseif (-not $DryRun) {
  try { $all = @(Get-CimInstance Win32_Process -Filter "Name='MantleNative.exe' OR Name='Mantle.Sidecar.exe'" -ErrorAction Stop) }
  catch { Problem "could not list native Mantle's processes: $($_.Exception.Message)" }
}

$natives = @($all | Where-Object { (Same $_.Name 'MantleNative.exe') -and $_.ExecutablePath -and (Same $_.ExecutablePath $Exe) -and -not (IsTest $_) })
$pids = @($natives | ForEach-Object { [int]$_.ProcessId })
$helpers = @($all | Where-Object { Same $_.Name 'Mantle.Sidecar.exe' } | Where-Object { "$($_.CommandLine)" -notmatch '--supervise-test' })
$supervisors = @(); $sidecars = @()
foreach ($h in $helpers) {
  $line = "$($h.CommandLine)"
  $own = $h.ExecutablePath -and (Same (Parent $h.ExecutablePath) $folder)
  if ($line -match '--supervise=(\d+)') {
    # by the pid it watches, or (native already dead, a start still due) by the folder it runs from
    if ($own -or ($pids -contains [int]$Matches[1])) { $supervisors += $h }
  } elseif ($pids -contains [int]$h.ParentProcessId) { $sidecars += $h }
  elseif ($own) {
    # an orphan of a dead native; one that still has a live native parent we did not match is a test instance's
    $parentLives = @($all | Where-Object { [int]$_.ProcessId -eq [int]$h.ParentProcessId }).Count -gt 0
    if (-not $parentLives) { $sidecars += $h }
  }
}

# A pid can be given to another program between the list and the end: ending native ends its sidecar too. So right before
# a process is ended it must still be the listed one: the same name AND the same start time. Both paths ask this rule.
function Utc($when) {
  if ($null -eq $when -or "$when" -eq '') { return $null }
  if ($when -is [datetime]) { return $when.ToUniversalTime() }
  try { return [System.DateTimeOffset]::Parse("$when", [System.Globalization.CultureInfo]::InvariantCulture).UtcDateTime } catch { return $null }
}
function StillTheListed($listed, [string]$liveName, $liveStart) {
  if (-not (Same ($listed.Name -replace '\.exe$', '') ($liveName -replace '\.exe$', ''))) { return 'another' }
  $was = Utc $listed.CreationDate
  $is = Utc $liveStart
  if ($null -eq $was -or $null -eq $is) { return 'unknown' }
  # Windows keeps one start time per process; the two ways to read it only round differently
  if ([Math]::Abs(($is - $was).TotalMilliseconds) -le 100) { return 'same' }
  return 'another'
}
function Ended($live) { try { return $live.WaitForExit(5000) } catch { return $false } }
# One look at a process that could not be checked: 'ended', 'running' or 'unreadable' (Windows refuses one that is just
# ending). WaitForExit says true only for a process that has really ended. The made-up list's "Looks" answer in a dry run.
function Look($live, $made, [int]$n) {
  if ($DryRun) { return "$(@($made.Looks)[$n])" }
  try { if ($live.WaitForExit(250)) { return 'ended' } else { return 'running' } } catch { Start-Sleep -Milliseconds 250; return 'unreadable' }
}
function EndsByItself($live, $made, [int]$id) {
  for ($n = 0; $n -lt 20; $n++) {
    if ((Look $live $made $n) -eq 'ended') { return $true }
    if (-not $DryRun -and $null -eq (Get-Process -Id $id -ErrorAction SilentlyContinue)) { return $true }
  }
  return $false
}

function EndThem([string]$what, $list) {
  foreach ($p in $list) {
    $id = $p.ProcessId
    $live = $null; $now = $null; $name = ''; $start = $null
    try {
      if ($DryRun) {
        # the made-up list's own "Live" says what has the pid by now: nothing (null) or a Name and a StartTime
        $now = $p
        if ($p.PSObject.Properties['Live']) { $now = $p.Live; if ($null -ne $now) { $start = $now.StartTime } } else { $start = $p.CreationDate }
        if ($null -eq $now) { Say "  $what pid $id is already gone"; continue }
        $name = $now.Name
      } else {
        $live = Get-Process -Id $id -ErrorAction SilentlyContinue
        if ($null -eq $live) { Say "  $what pid $id is already gone"; continue }
        $name = $live.ProcessName
        # While this handle is open Windows cannot give the pid to another program, so what is compared is what is ended.
        try { if ($null -ne $live.Handle) { $start = $live.StartTime } } catch { $start = $null }
      }
      $verdict = StillTheListed $p $name $start
      if ($verdict -eq 'another') { Say "  $what pid $id is already gone (another program has that number now; it is left alone)"; continue }
      if ($verdict -eq 'unknown' -and (EndsByItself $live $now $id)) { Say "  $what pid $id is already gone"; continue }
      if ($verdict -ne 'same') { Problem "$what pid $id was not ended: Windows does not say when it started, so it could be another program by now"; continue }
      if ($DryRun) { Say "  would end $what pid $id"; continue }
      try { $live.Kill() } catch { if (Ended $live) { Say "  $what pid $id is already gone"; continue }; throw }
      if (Ended $live) { Say "  ended $what pid $id" } else { Problem "$what pid $id was told to end and is still there after 5 s" }
    } catch { Problem "could not end $what pid ${id}: $($_.Exception.Message)" }
    finally { if ($null -ne $live) { $live.Dispose() } }
  }
}
function NotVerified {
  Say 'NOT VERIFIED - native Mantle may still be running and can change the taskbar again:'
  foreach ($b in $bad) { Say "  - $b" }
}
# Without its path a MantleNative.exe cannot be told from another copy: it is not ended, and it is not "not running" either.
foreach ($p in @($all | Where-Object { (Same $_.Name 'MantleNative.exe') -and -not $_.ExecutablePath -and -not (IsTest $_) })) {
  Problem "MantleNative.exe pid $($p.ProcessId) was not ended: Windows does not say which folder it runs from (it may run as administrator)"
}
Say "step 1: end native Mantle's crash-recovery supervisors, so nothing starts it again"
EndThem 'supervisor' $supervisors
Say "step 2: end MantleNative.exe run from $Exe, and no other program"
EndThem 'native Mantle' $natives
Say "step 3: end the sidecars that belonged to it"
EndThem 'sidecar' $sidecars
if ($DryRun -and -not $ProcessList) { Say '  (a dry run does not look at the running programs, so none is named here)' }
elseif ($bad.Count -eq 0 -and ($supervisors.Count + $natives.Count + $sidecars.Count) -eq 0) { Say '  native Mantle is not running: nothing to end' }

$argv = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $RestoreScript, '-StateFile', $StateFile, '-NoKill')
if ($RestartExplorer) { $argv += '-RestartExplorer' }
Say 'step 4: put Windows back'
if ($DryRun) {
  Say ('  would run: powershell.exe ' + (($argv | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }) -join ' '))
  if ($bad.Count -gt 0) { NotVerified }
  Say 'restore-windows-native: dry run done; nothing was changed'
  exit 0
}
& (J ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe') @argv
$code = $LASTEXITCODE
if ($bad.Count -gt 0) {
  NotVerified
  if ($code -eq 0) { $code = 1 }
}
exit $code
