# put-windows-back-native.ps1 - run by native Mantle's Mantle-Setup.exe and by its uninstaller BEFORE they touch a
# single installed file (native/installer/mantle.nsi, function mantleBack). Lane n-install.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File put-windows-back-native.ps1 -InstallDir <dir> [-Why install|uninstall] [-Brief]
#
# <dir> may hold native Mantle (MantleNative.exe) or the Electron Mantle it replaces (Mantle.exe). Each is put away by
# its OWN road; nothing here ends a process.
#
# 1. If this copy's Mantle runs, ask it to put Windows back and quit (<its exe> --quit), the same clean road as Quit
#    Mantle in its menu. Never a kill first. Then wait for every process from <dir> to exit.
# 2. Run that copy's own restore script (native: tools\restore-windows-native.ps1; Electron:
#    resources\app\tools\restore-windows.ps1). It needs no Mantle. It stops what did not quit, puts Windows back and
#    reads it back. Only exit 0 AND a line that starts with "verified" count.
# 3. Check that nothing runs from <dir> any more (a file in use can be neither replaced nor removed).
#
# Exit 0 = Windows is back and nothing runs from <dir>. Exit 1 = it is not, and the LAST line says why: the installer
# shows that line and changes nothing. -Brief prints only that last line (the installer's box has room for no more);
# the whole transcript is always in %TEMP%\mantle-setup-<why>.log.
#
# -DryRun -Assume <file.json> plays the steps on made-up answers and touches nothing: no process is listed or started,
# no script runs, no log is written. The file: { "before": [ {"pid":1,"name":"","path":"","cmd":""} ], "afterQuit": [],
# "afterRestore": [], "restoreCode": 0, "restoreLines": ["verified: ..."] }. Files are looked for in <dir> for real.
#
# Windows PowerShell 5.1 only (no ternary, no &&): this runs on machines that have nothing else.
param(
  [Parameter(Mandatory = $true)][string]$InstallDir,
  [string]$Why = 'install',
  [int]$QuitWaitSeconds = 45,
  [switch]$Brief,
  [switch]$DryRun,
  [string]$Assume = ''
)
$ErrorActionPreference = 'Stop'

$dir = [System.IO.Path]::GetFullPath($InstallDir).TrimEnd('\')
$prefix = $dir.ToLowerInvariant() + '\'
$safeWhy = ($Why -replace '[^A-Za-z0-9_-]', '')
$logFile = ''
if (-not $DryRun) { $logFile = Join-Path $env:TEMP ('mantle-setup-' + $safeWhy + '.log') }

function Note([string]$text) {
  if (-not $logFile) { return }
  try { Add-Content -LiteralPath $logFile -Value ('{0:yyyy-MM-dd HH:mm:ss} {1}' -f (Get-Date), $text) -Encoding UTF8 } catch { }
}
function Say([string]$text) { Note $text; if (-not $Brief) { Write-Output $text } }
function Finish([string]$text, [int]$code) { Note $text; Write-Output $text; exit $code }
function Fail([string]$text) {
  $where = ''
  if ($logFile) { $where = " The full log is $logFile" }
  Finish "Windows is NOT confirmed back: $text.$where" 1
}

if ($Assume -and -not $DryRun) { Fail '-Assume is for -DryRun only (it makes the answers up)' }
if ($DryRun -and -not $Assume) { Fail '-DryRun needs -Assume <file.json>: it never looks at this machine' }
$made = $null
if ($DryRun) { $made = Get-Content -LiteralPath $Assume -Raw -Encoding UTF8 | ConvertFrom-Json }

# Every process whose own program file is in <dir>, except an uninstaller running in place (Uninstall Mantle.exe).
function Get-FromDir([string]$when) {
  if ($DryRun) {
    $all = @($made.$when | Where-Object { $_ } | ForEach-Object {
      New-Object psobject -Property @{ ProcessId = $_.pid; Name = $_.name; ExecutablePath = $_.path; CommandLine = $_.cmd }
    })
  } else {
    $all = @(Get-CimInstance Win32_Process -ErrorAction Stop)
  }
  foreach ($p in $all) {
    if (-not $p.ExecutablePath) { continue }
    if (-not $p.ExecutablePath.ToLowerInvariant().StartsWith($prefix)) { continue }
    if ([System.IO.Path]::GetFileName($p.ExecutablePath) -like 'Uninstall *') { continue }
    $p
  }
}
function Describe($procs) { (@($procs) | ForEach-Object { "$($_.Name) $($_.ProcessId)" }) -join ', ' }

# The two kinds of copy this folder can hold, each with its own exe and its own way back.
$kinds = @(
  @{ Name = 'MantleNative.exe'; Restore = 'tools\restore-windows-native.ps1'; Native = $true },
  @{ Name = 'Mantle.exe'; Restore = 'resources\app\tools\restore-windows.ps1'; Native = $false }
)

Note "---- ${Why}: $dir"
try { $running = @(Get-FromDir 'before') } catch { Fail "the list of running programs could not be read ($($_.Exception.Message))" }

# ---- 1. ask a running Mantle to put Windows back and quit
$asked = 0
foreach ($k in $kinds) {
  # Electron's helpers are the same exe with --type=; the window process is the one to ask.
  $mains = @($running | Where-Object { $_.Name -ieq $k.Name -and -not ($_.CommandLine -match '--type=') })
  if ($mains.Count -eq 0) { continue }
  $exe = Join-Path $dir $k.Name
  if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { Fail "Mantle is running from $dir, but $exe is missing, so it cannot be asked to quit" }
  $asked++
  Say "asking Mantle (pid $(($mains | ForEach-Object { $_.ProcessId }) -join ', ')) to put Windows back and quit"
  if ($DryRun) { Say "would run: `"$exe`" --quit"; continue }
  try {
    $q = Start-Process -FilePath $exe -ArgumentList '--quit' -WorkingDirectory $dir -WindowStyle Hidden -PassThru
    if (-not $q.WaitForExit(30000)) { Note "$($k.Name) --quit did not finish in 30 s" }
  } catch { Note "$($k.Name) --quit could not be run: $($_.Exception.Message)" }
}
if ($asked -gt 0) {
  $deadline = (Get-Date).AddSeconds($QuitWaitSeconds)
  do {
    if (-not $DryRun) { Start-Sleep -Milliseconds 500 }
    $read = $true
    try { $left = @(Get-FromDir 'afterQuit') } catch { $left = @(); $read = $false }
  } while (-not $DryRun -and ($left.Count -gt 0 -or -not $read) -and (Get-Date) -lt $deadline)
  if ($left.Count -gt 0) { Say "Mantle did not finish quitting in $QuitWaitSeconds s ($(Describe $left)); the restore script stops it" }
  elseif (-not $read) { Say 'whether Mantle quit could not be read; the restore script checks' }
  else { Say 'Mantle quit and put Windows back' }
} elseif ($running.Count -gt 0) {
  Say "no Mantle is running, but these are, from its folder: $(Describe $running); the restore script stops them"
} else {
  Say 'Mantle is not running'
}

# ---- 2. that copy's own restore script, which also checks
$restored = 0
foreach ($k in $kinds) {
  $script = Join-Path $dir $k.Restore
  $leaf = Split-Path -Leaf $script
  $exe = Join-Path $dir $k.Name
  if (-not (Test-Path -LiteralPath $script -PathType Leaf)) {
    # A copy that is there without its way back cannot be checked, running or not.
    if (Test-Path -LiteralPath $exe -PathType Leaf) { Fail "$script is missing, so Windows cannot be checked" }
    continue
  }
  $restored++
  if ($DryRun) {
    Say "would run: $script"
    $out = @($made.restoreLines); $code = [int]$made.restoreCode
  } else {
    $ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $more = @()
    if ($k.Native) { $more = @('-Exe', $exe) }
    # A script's error stream must not end this one before its answer was read.
    $ErrorActionPreference = 'Continue'
    $out = @(& $ps -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $script @more 2>&1)
    $code = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
  }
  $lines = @($out | ForEach-Object { "$_".Trim() } | Where-Object { $_ })
  foreach ($line in $lines) { Note "  restore: $line" }
  Note "  $leaf ended with $code"
  $verified = @($lines | Where-Object { $_ -match '^verified' }).Count -gt 0
  if ($code -ne 0 -or -not $verified) {
    $last = $lines | Select-Object -Last 1
    if (-not $last) { $last = 'it said nothing' }
    Fail "the restore script did not confirm it ($last)"
  }
  Say "${leaf}: verified"
}
if ($restored -eq 0) {
  if ($running.Count -gt 0) { Fail "programs run from $dir, but there is no restore script there, so Windows cannot be checked" }
  Say "nothing installed in $dir yet, so there is nothing to put back"
}

# ---- 3. nothing may still run from the folder
try { $left = @(Get-FromDir 'afterRestore') } catch { Fail "the list of running programs could not be read ($($_.Exception.Message))" }
if ($left.Count -gt 0) { Fail "these still run from $dir after the restore: $(Describe $left)" }
Finish "Windows is back, and nothing runs from $dir" 0
