# take-over-autostart.ps1 - native Mantle's Mantle-Setup.exe runs this once, after it replaced an installed Electron
# Mantle in the same folder (native/installer/mantle.nsi). Lane n-install.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File take-over-autostart.ps1 -InstallDir <dir>
#
# Electron Mantle's "Mantle" logon task starts <dir>\Mantle.exe, which is gone now. If the task starts exactly that
# file it is removed, and if it was ON the same choice is kept for native: its own task is registered. A task that
# starts anything else (a clone) is left alone, and then nothing is registered: two shells must never both start.
# Both steps are done by install-autostart.ps1 in <dir>\tools, the one script that knows the tasks.
#
# Exit 0 = done, or nothing to do. Exit 1 = the LAST line says what is left to do; the installer shows it.
# -DryRun -Assume <on|off|other|none> plays it on a made-up task and passes -DryRun on: nothing is read or changed.
#
# Windows PowerShell 5.1 only (no ternary, no &&).
param(
  [Parameter(Mandatory = $true)][string]$InstallDir,
  [switch]$DryRun,
  [string]$Assume = '',
  [string]$AssumeRemoveCode = '0',
  [string]$AssumeRegisterCode = '0'
)
$ErrorActionPreference = 'Stop'
$dir = [System.IO.Path]::GetFullPath($InstallDir).TrimEnd('\')
$old = Join-Path $dir 'Mantle.exe'
$new = Join-Path $dir 'MantleNative.exe'
$auto = Join-Path $dir 'tools\install-autostart.ps1'

function Finish([string]$text, [int]$code) { Write-Output $text; exit $code }
if ([bool]$Assume -ne [bool]$DryRun) { Finish '-DryRun and -Assume go together: a dry run never reads this machine' 1 }

# Was it on? Read BEFORE it is removed.
$on = $false
if ($DryRun) { $found = ($Assume -ne 'none'); $on = ($Assume -eq 'on' -or $Assume -eq 'other') }
else {
  try {
    $svc = New-Object -ComObject Schedule.Service
    $svc.Connect()
    $all = @($svc.GetFolder('\').GetTasks(1))
  } catch { Finish "Whether Mantle starts at sign-in could not be read ($($_.Exception.Message)). Open Task Scheduler and delete the task named Mantle if it is there." 1 }
  $task = $all | Where-Object { $_.Name -eq 'Mantle' } | Select-Object -First 1
  $found = [bool]$task
  if ($found) { $on = [bool]$task.Enabled }
}
if (-not $found) { Finish 'the old Mantle did not start at sign-in' 0 }
if (-not (Test-Path -LiteralPath $auto -PathType Leaf)) { Finish "The old Mantle's start at sign-in could not be taken away (install-autostart.ps1 is missing from the new copy). Delete the task named Mantle in Task Scheduler." 1 }

function Run-Auto([string[]]$more, [string]$code) {
  $ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
  if ($DryRun) { $more += '-DryRun' }
  $ErrorActionPreference = 'Continue'
  $out = @(& $ps -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $auto @more 2>&1 | ForEach-Object { "$_".Trim() } | Where-Object { $_ })
  $script:ended = $LASTEXITCODE
  $ErrorActionPreference = 'Stop'
  if ($DryRun -and $code -ne '0') { $script:ended = [int]$code; $out = @('a made-up reason') }
  return $out
}

$pretend = @()
if ($DryRun) { $pretend = @('-AssumeTask', $(if ($Assume -eq 'other') { 'C:\elsewhere\electron.exe' } else { $old })) }
$said = @(Run-Auto (@('-Uninstall', '-TaskName', 'Mantle', '-OnlyIfExe', $old) + $pretend) $AssumeRemoveCode)
if ($ended -ne 0) { Finish "The old Mantle's start at sign-in could not be taken away ($($said | Select-Object -Last 1)). Delete the task named Mantle in Task Scheduler." 1 }
$last = "$($said | Select-Object -Last 1)"
if ($last -notmatch '^(removed|would have removed) ') { Finish $last 0 }
Write-Output $last
if (-not $on) { Finish 'it was turned off, so the new Mantle does not start at sign-in either' 0 }

$pretend = @()
if ($DryRun) { $pretend = @('-AssumeElectron', 'none') }
$said = @(Run-Auto (@('-Exe', $new) + $pretend) $AssumeRegisterCode)
if ($ended -ne 0) { Finish "The new Mantle will not start by itself: that could not be set up ($($said | Select-Object -Last 1)). Start it from the Start menu." 1 }
Finish 'the new Mantle starts at sign-in, as the old one did' 0
