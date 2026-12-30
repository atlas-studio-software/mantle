# crash-events.ps1 (lane quit-stowed, EM t_65616e): what Windows Error Reporting saw of MantleNative.exe since -Since.
# The ui stage (ci.ps1 Stage-ui) runs it after the tests. Run 46723713771's QuitExitTests cycle 2 died 0xC000027B
# (STATUS_STOWED_EXCEPTION) with WER LocalDumps on and left no dump; this says what WER did instead, every time.
#
# Usage: crash-events.ps1 -Since <DateTime> -Dumps <folder> [-ProbePidFile <file>] [-AvProbePidFile <file>]
#                         [-ModesFile <file>] [-ExeDir <folder>] [-RequireDump] [-Filtered] [-Stacks <n>, default 3]
# Prints "CRASH: ..." lines only, never a path or a file's full name (module names are leaf names), and always exits 0:
#   CRASH: event 1000 HH:mm:ss.fff: pid <n>, code 0x..., module <name> <version>, offset 0x...
#   CRASH: event 1001 HH:mm:ss.fff: <event name>: P1..P8 (the WER bucket's own words)
#   CRASH: dump <name> (<KB> KB)      CRASH: probe pid <n>: dump yes|NO, event 1000 yes|NO
#   CRASH: stack of <dump>: <lines>   (only when cdb.exe is on the runner: !analyze -v, the stowed error, the stack)
#   CRASH: none (no MantleNative.exe crash event and no dump since the stage began)
# Lane crash-capture (EM t_750085; run g_1ade1a's probe pid 9684 left no dump, no 1000, no 1001):
#   CRASH: av probe pid <n>: dump yes|NO, event 1000 yes|NO   (the unhandled 0xC0000005 on a native thread)
#   CRASH: error modes: <line>         (crash-probe-modes.txt: the test host's own, then each probe's reading)
#   CRASH: WerSvc after the stage: <status>;   CRASH: the event log could not be read: <message> (only on an error)
#   CRASH-CAPTURE: ok|FAILED|not checked (...)  ONLY with -RequireDump: ok when every probe that ran has a dump of its pid
#   No probe at all is a failure, except with -Filtered (ci.ps1 -UiFilter: a part of the tests may leave the probes out).
# Windows PowerShell 5.1 on purpose (no ternary, no '&&', no '?.').
param(
  [Parameter(Mandatory = $true)][DateTime]$Since,
  [Parameter(Mandatory = $true)][string]$Dumps,
  [string]$ProbePidFile = '',
  [string]$AvProbePidFile = '',
  [string]$ModesFile = '',
  [switch]$RequireDump,
  [switch]$Filtered,
  [string]$ExeDir = '',
  [int]$Stacks = 3   # lane flake-explain: how many of the newest dumps cdb reads (0 = none; ci.ps1 -UiRepeat's passes)
)
$ErrorActionPreference = 'Continue'
function Leaf([string]$p) { if (-not $p) { return '' }; return ($p -split '[\\/]')[-1] }
function Prop($e, [int]$i) { if ($e.Properties.Count -gt $i) { return [string]$e.Properties[$i].Value }; return '' }

$crashPids = @{}
$events = @()
# "no events" is the only error that means none; any other is said (lane crash-capture: it used to read as "none")
try { $events = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Id = 1000, 1001; StartTime = $Since } -ErrorAction Stop) }
catch {
  $events = @()
  if ([string]$_.FullyQualifiedErrorId -notlike 'NoMatchingEventsFound*') { 'CRASH: the event log could not be read: ' + $_.Exception.Message }
}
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

# each probe that ran: did WER write its dump and its event 1000 (lane crash-capture: the av probe too)
$probes = @()
foreach ($pf in @(@('probe', $ProbePidFile, '0xC000027B'), @('av probe', $AvProbePidFile, '0xC0000005'))) {
  if (-not $pf[1] -or -not (Test-Path -LiteralPath $pf[1])) { continue }
  $probe = ([string](Get-Content -LiteralPath $pf[1] -TotalCount 1)).Trim()
  $hasDump = @($dumpFiles | Where-Object { $_.Name -like ('*.' + $probe + '.dmp') }).Count -gt 0
  $probes += ,@($pf[0], $probe, $hasDump)
  'CRASH: ' + $pf[0] + ' pid ' + $probe + ': dump ' + $(if ($hasDump) { 'yes' } else { 'NO' }) + ', event 1000 ' + $(if ($crashPids.ContainsKey($probe)) { 'yes' } else { 'NO' }) + ' (the capture ' + $(if ($hasDump) { 'works' } else { 'did NOT write a dump for a known ' + $pf[2] }) + ')'
}
if ($ModesFile -and (Test-Path -LiteralPath $ModesFile)) { foreach ($l in @(Get-Content -LiteralPath $ModesFile)) { if ($l.Trim()) { 'CRASH: error modes: ' + $l.Trim() } } }
$svcNow = (Get-Service -Name WerSvc -ErrorAction SilentlyContinue)
'CRASH: WerSvc after the stage: ' + $(if ($svcNow) { [string]$svcNow.Status } else { 'absent' })

# the stowed error and the stack, from each dump (at most 3), when the runner has the Windows debugger
$cdb = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\Debuggers\x64\cdb.exe'
if ($dumpFiles.Count -and $Stacks -le 0) { 'CRASH: the dumps are not read in this pass (-Stacks 0; they are in the artifacts)' }
if ($dumpFiles.Count -and $Stacks -gt 0 -and -not (Test-Path -LiteralPath $cdb -PathType Leaf)) { 'CRASH: no cdb.exe on this runner, so the dumps are not read here (they are in the artifacts)' }
if ($dumpFiles.Count -and $Stacks -gt 0 -and (Test-Path -LiteralPath $cdb -PathType Leaf)) {
  $cache = Join-Path $env:TEMP 'mantle-crash-sym'   # never in the dumps folder: the artifacts would carry the symbols
  New-Item -ItemType Directory -Force -Path $cache | Out-Null
  $symPath = 'srv*' + $cache + '*https://msdl.microsoft.com/download/symbols'
  if ($ExeDir) {
    $symPath = $ExeDir + ';' + $symPath
    $pdbDir = $ExeDir.TrimEnd('\', '/') + '.symbols'   # publish.ps1 puts the .pdb files there, beside the folder
    if (Test-Path -LiteralPath $pdbDir -PathType Container) { $symPath = $pdbDir + ';' + $symPath }
  }
  foreach ($d in @($dumpFiles | Select-Object -Last $Stacks)) {
    $out = Join-Path $Dumps ($d.BaseName + '.analyze.txt')
    $ask = Join-Path $cache 'ask.txt'   # a line each: one that fails does not stop the rest
    Set-Content -LiteralPath $ask -Encoding ascii -Value @('!analyze -v', '.ecxr', 'kc 40', '.ecxr', 'kn 12', '.echo FREED-BEGIN', '.frame /c 3', '.cxr @rsp', 'r', 'kn 12', 'dps @rcx L8', 'db @rcx L80', 'ln @rax', 'dps @rax L4', '!address @rcx', '!address @rax', '.frame /c 1', 'r', 'dps @rbx L6', '.frame /c 2', 'r', '.frame /c 3', 'r', 'dps @rbx L40', '.echo FREED-END', 'q')
    $argv = @('-z', ('"' + $d.FullName + '"'), '-y', ('"' + $symPath + '"'), '-logo', ('"' + $out + '"'), '-cf', ('"' + $ask + '"'))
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
    $on = $false; foreach ($l in $lines) { if ($l -match '^FREED-END') { $on = $false }; if ($on -and $l.Trim()) { 'CRASH: FREED ' + ($l.Trim() -replace '(?:[A-Za-z]:\\|\\\\)[^\s]*\\', '') }; if ($l -match '^FREED-BEGIN') { $on = $true } }
  }
}

if ($n1000 -eq 0 -and $n1001 -eq 0 -and $dumpFiles.Count -eq 0) { 'CRASH: none (no MantleNative.exe crash event and no dump since the stage began)' }
else { 'CRASH: ' + $n1000 + ' crash event(s) (1000), ' + $n1001 + ' report event(s) (1001), ' + $dumpFiles.Count + ' dump(s)' }
# lane crash-capture: only with -RequireDump (ci.ps1 -RequireDump), so no other run gains a FAILED line
if ($RequireDump) {
  $missing = @($probes | Where-Object { -not $_[2] } | ForEach-Object { $_[0] + ' pid ' + $_[1] })
  if ($probes.Count -eq 0 -and $Filtered) { 'CRASH-CAPTURE: not checked (the filter left the crash probes out)' }
  elseif ($probes.Count -eq 0) { 'CRASH-CAPTURE: FAILED (no crash probe ran: no crash-probe pid file)' }
  elseif ($missing.Count) { 'CRASH-CAPTURE: FAILED (' + $missing.Count + ' of ' + $probes.Count + ' probe(s) left no dump: ' + ($missing -join ', ') + ')' }
  else { 'CRASH-CAPTURE: ok (' + $probes.Count + ' of ' + $probes.Count + ' probe(s) left a dump)' }
}
exit 0
