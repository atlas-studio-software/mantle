# crash-events.ps1 (lane quit-stowed, EM t_65616e): what Windows Error Reporting saw of MantleNative.exe since -Since.
# The ui stage (ci.ps1 Stage-ui) runs it after the tests. Run 46723713771's QuitExitTests cycle 2 died 0xC000027B
# (STATUS_STOWED_EXCEPTION) with WER LocalDumps on and left no dump; this says what WER did instead, every time.
#
# Usage: crash-events.ps1 -Since <DateTime> -Dumps <folder> [-ProbePidFile <file>] [-ExeDir <folder>]
# Prints "CRASH: ..." lines only, never a path or a file's full name (module names are leaf names), and always exits 0:
#   CRASH: event 1000 HH:mm:ss.fff: pid <n>, code 0x..., module <name> <version>, offset 0x...
#   CRASH: event 1001 HH:mm:ss.fff: <event name>: P1..P8 (the WER bucket's own words)
#   CRASH: dump <name> (<KB> KB)      CRASH: probe pid <n>: dump yes|NO, event 1000 yes|NO
#   CRASH: stack of <dump>: <lines>   (only when cdb.exe is on the runner: !analyze -v, the stowed error, the stack)
#   CRASH: none (no MantleNative.exe crash event and no dump since the stage began)
# Windows PowerShell 5.1 on purpose (no ternary, no '&&', no '?.').
param(
  [Parameter(Mandatory = $true)][DateTime]$Since,
  [Parameter(Mandatory = $true)][string]$Dumps,
  [string]$ProbePidFile = '',
  [string]$ExeDir = ''
)
$ErrorActionPreference = 'Continue'
function Leaf([string]$p) { if (-not $p) { return '' }; return ($p -split '[\\/]')[-1] }
function Prop($e, [int]$i) { if ($e.Properties.Count -gt $i) { return [string]$e.Properties[$i].Value }; return '' }

$crashPids = @{}
$events = @()
try { $events = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Id = 1000, 1001; StartTime = $Since } -ErrorAction Stop) } catch { $events = @() }
$events = @($events | Sort-Object TimeCreated)
$n1000 = 0; $n1001 = 0
foreach ($e in $events) {
  $t = $e.TimeCreated.ToString('HH:mm:ss.fff')
  if ($e.Id -eq 1000) {
    if ((Prop $e 0) -ne 'MantleNative.exe') { continue }
    $n1000++
    $pidText = Prop $e 8
    $procId = $pidText
    try { if ($pidText -like '0x*') { $procId = [string][Convert]::ToInt32($pidText.Substring(2), 16) } } catch { }
    $crashPids[$procId] = $true
    'CRASH: event 1000 ' + $t + ': pid ' + $procId + ', code 0x' + ((Prop $e 6) -replace '^0x', '') + ', module ' + (Leaf (Prop $e 3)) + ' ' + (Prop $e 4) + ', offset 0x' + ((Prop $e 7) -replace '^0x', '')
  } elseif ($e.Id -eq 1001) {
    # P1..P10 are properties 5..14; P1 is the app's name for an app crash
    $ps = @(); for ($i = 5; $i -le 12; $i++) { $ps += (Leaf (Prop $e $i)) }
    if (-not (($ps -join ' ') -match 'MantleNative')) { continue }
    $n1001++
    'CRASH: event 1001 ' + $t + ': ' + (Prop $e 2) + ': ' + (($ps | Where-Object { $_ }) -join ' | ')
  }
}

$dumpFiles = @()
if (Test-Path -LiteralPath $Dumps -PathType Container) { $dumpFiles = @(Get-ChildItem -LiteralPath $Dumps -File -Filter '*.dmp' | Sort-Object LastWriteTime) }
foreach ($d in $dumpFiles) { 'CRASH: dump ' + $d.Name + ' (' + [Math]::Round($d.Length / 1KB) + ' KB)' }

if ($ProbePidFile -and (Test-Path -LiteralPath $ProbePidFile)) {
  $probe = ([string](Get-Content -LiteralPath $ProbePidFile -TotalCount 1)).Trim()
  $hasDump = @($dumpFiles | Where-Object { $_.Name -like ('*.' + $probe + '.dmp') }).Count -gt 0
  'CRASH: probe pid ' + $probe + ': dump ' + $(if ($hasDump) { 'yes' } else { 'NO' }) + ', event 1000 ' + $(if ($crashPids.ContainsKey($probe)) { 'yes' } else { 'NO' }) + ' (the capture ' + $(if ($hasDump) { 'works' } else { 'did NOT write a dump for a known 0xC000027B' }) + ')'
}

# the stowed error and the stack, from each dump (at most 3), when the runner has the Windows debugger
$cdb = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\Debuggers\x64\cdb.exe'
if ($dumpFiles.Count -and -not (Test-Path -LiteralPath $cdb -PathType Leaf)) { 'CRASH: no cdb.exe on this runner, so the dumps are not read here (they are in the artifacts)' }
if ($dumpFiles.Count -and (Test-Path -LiteralPath $cdb -PathType Leaf)) {
  $cache = Join-Path $env:TEMP 'mantle-crash-sym'   # never in the dumps folder: the artifacts would carry the symbols
  New-Item -ItemType Directory -Force -Path $cache | Out-Null
  $symPath = 'srv*' + $cache + '*https://msdl.microsoft.com/download/symbols'
  if ($ExeDir) { $symPath = $ExeDir + ';' + $symPath }
  foreach ($d in @($dumpFiles | Select-Object -Last 3)) {
    $out = Join-Path $Dumps ($d.BaseName + '.analyze.txt')
    $argv = @('-z', ('"' + $d.FullName + '"'), '-y', ('"' + $symPath + '"'), '-logo', ('"' + $out + '"'), '-c', '"!analyze -v; .ecxr; kc 40; q"')
    $p = Start-Process -FilePath $cdb -ArgumentList $argv -PassThru -WindowStyle Hidden
    if (-not $p.WaitForExit(300000)) { try { $p.Kill() } catch { }; 'CRASH: stack of ' + $d.Name + ': cdb did not finish in 300 s'; continue }
    if (-not (Test-Path -LiteralPath $out)) { 'CRASH: stack of ' + $d.Name + ': cdb wrote nothing (exit ' + $p.ExitCode + ')'; continue }
    $lines = @(Get-Content -LiteralPath $out)
    $keep = @(); $inStack = $false
    foreach ($l in $lines) {
      if ($l -match '^(EXCEPTION_CODE_STR|EXCEPTION_CODE|ERROR_CODE|STOWED_EXCEPTION|SYMBOL_NAME|MODULE_NAME|FAILURE_BUCKET_ID|PROCESS_NAME|FAULTING_THREAD|EXCEPTION_MESSAGE|EXCEPTION_STR)') { $keep += $l.Trim() }
      if ($l -match '^(STACK_TEXT|STOWED_EXCEPTION_STACK|STACK_COMMAND)') { $inStack = $true; $keep += $l.Trim(); continue }
      if ($inStack) { if (-not $l.Trim()) { $inStack = $false } else { $keep += $l.Trim() } }
    }
    # no paths: a path-looking word is dropped to its leaf
    $keep = @($keep | Select-Object -First 80 | ForEach-Object { $_ -replace '(?:[A-Za-z]:\\|\\\\)[^\s]*\\', '' })
    'CRASH: stack of ' + $d.Name + ' (' + $keep.Count + ' line(s) of !analyze; the whole text is ' + (Split-Path -Leaf $out) + ' in the artifacts):'
    foreach ($k in $keep) { 'CRASH:   ' + $k }
  }
}

if ($n1000 -eq 0 -and $n1001 -eq 0 -and $dumpFiles.Count -eq 0) { 'CRASH: none (no MantleNative.exe crash event and no dump since the stage began)' }
else { 'CRASH: ' + $n1000 + ' crash event(s) (1000), ' + $n1001 + ' report event(s) (1001), ' + $dumpFiles.Count + ' dump(s)' }
exit 0
