# quit-exit-check.ps1 (lane quit-exit): every app run in a folder of native app logs that SHUT DOWN must also have
# ended its app loop by itself. The ui stage (ci.ps1 Stage-ui) runs it on native/out/logs/ui-app after the tests.
#
# Why: two live --quit runs on the owner's PC (11-26 pid 17288, 11-30 pid 18472) logged "shut down (...); exit code 0"
# and never ended (no "exit: the app loop ended"; ended by hand), and CI run 46540066986's uitest-surfaces run ended
# without that line too. Every UI test that quits waits for the process to end (SurfaceHostTests, RestTests,
# QuitExitTests), so a "shut down" with no "exit: the app loop ended" after it is an app that died or hung on its way
# out, never a test that killed it early. The exit guard's own lines (Core ExitWatch) count as failures here: the guard
# is the user's safety net, not a pass.
#
# Usage: quit-exit-check.ps1 -Logs <folder>     (Windows PowerShell 5.1 or pwsh; reads only)
# Prints one "QUIT-EXIT: <file>: ..." line per run that did not end cleanly, then the summary line
#   QUIT-EXIT: ok (<n> quit(s) in <m> app log(s); each ended its app loop by itself)
#   QUIT-EXIT: FAILED (<k> of <n> quit(s) did not end the app loop by itself; first: <file>)
#   QUIT-EXIT: skipped (<why>)
# and exits 1 only on FAILED.
#
# Lane quit-capture (EM t_21d774): for each run that did not end cleanly it also prints the process's exit code (from
# <Logs>\exit-codes.csv, written by the UI tests' Host.CopyAppLogs, matched by the pid in the run's start header), the
# WER minidump of that pid in -Dumps if one exists (name and size), every "exit: last-chance" line of the run, and the
# run's real last lines. Usage with dumps: quit-exit-check.ps1 -Logs <folder> -Dumps <folder>
param([Parameter(Mandatory = $true)][string]$Logs, [string]$Dumps)

if (-not (Test-Path -LiteralPath $Logs -PathType Container)) { 'QUIT-EXIT: skipped (no app logs at ' + $Logs + ')'; exit 0 }
$files = @(Get-ChildItem -LiteralPath $Logs -File | Where-Object { $_.Name -like '*.log' -or $_.Name -like '*.txt' } | Sort-Object Name)
if ($files.Count -eq 0) { 'QUIT-EXIT: skipped (no app logs in ' + $Logs + ')'; exit 0 }
$codes = @{}
$codesFile = Join-Path $Logs 'exit-codes.csv'
if (Test-Path -LiteralPath $codesFile) { foreach ($row in @(Import-Csv -LiteralPath $codesFile)) { $codes[[string]$row.pid] = [string]$row.exit } }
$dumpFiles = @()
if ($Dumps -and (Test-Path -LiteralPath $Dumps -PathType Container)) { $dumpFiles = @(Get-ChildItem -LiteralPath $Dumps -File -Filter '*.dmp') }

$quits = 0; $bad = 0; $first = $null; $withQuit = 0
foreach ($f in $files) {
  $lines = @(Get-Content -LiteralPath $f.FullName -Encoding UTF8)
  # one file can hold several runs of the same profile: each starts with its "===== mantle-native start" header
  $runs = New-Object System.Collections.Generic.List[object]
  $cur = New-Object System.Collections.Generic.List[string]
  foreach ($l in $lines) {
    if ($l -like '*===== mantle-native start*' -and $cur.Count -gt 0) { $runs.Add($cur); $cur = New-Object System.Collections.Generic.List[string] }
    $cur.Add($l)
  }
  if ($cur.Count -gt 0) { $runs.Add($cur) }
  $fileHad = $false
  foreach ($r in $runs) {
    $sd = -1
    for ($i = 0; $i -lt $r.Count; $i++) {
      if ($r[$i] -like '*mantle-native: shut down (*' -or $r[$i] -like '*the restore did not finish in*leaving anyway*') { $sd = $i }
    }
    if ($sd -lt 0) { continue }
    $quits++; $fileHad = $true
    $ended = $false; $guard = $null
    for ($i = $sd + 1; $i -lt $r.Count; $i++) {
      if ($r[$i] -like '*exit: the app loop ended*') { $ended = $true }
      if ($r[$i] -like '*exit: the app loop did not end*' -or $r[$i] -like '*exit: Main did not finish*') { $guard = $r[$i].Trim() }
    }
    if ($ended -and -not $guard) { continue }
    $bad++
    if (-not $first) { $first = $f.Name }
    $why = if ($guard) { 'the exit guard had to end it: ' + $guard } else { 'no "exit: the app loop ended" after it (the process died or hung on its way out)' }
    $after = @($r | Select-Object -Skip ($sd + 1) | Where-Object { $_.Trim() } | Select-Object -First 3)
    'QUIT-EXIT: ' + $f.Name + ': ' + $r[$sd].Trim() + ' -> ' + $why
    foreach ($a in $after) { 'QUIT-EXIT:   | ' + $a.Trim() }
    # lane quit-capture: the run's real end, its exit code, its dump and its last-chance lines
    $tail = @($r | Select-Object -Skip ($sd + 1 + $after.Count) | Where-Object { $_.Trim() } | Select-Object -Last 3)
    if ($tail.Count) { 'QUIT-EXIT:   | ...'; foreach ($a in $tail) { 'QUIT-EXIT:   | ' + $a.Trim() } }
    $procId = $null
    foreach ($l in $r) { if ($l -match '===== mantle-native start \S+ pid (\d+)') { $procId = $Matches[1]; break } }
    $exitWord = if (-not $procId) { 'unknown (no pid in the run header)' } elseif ($codes.ContainsKey($procId)) { $codes[$procId] } elseif (Test-Path -LiteralPath $codesFile) { 'not recorded for pid ' + $procId } else { 'unknown (no exit-codes.csv)' }
    'QUIT-EXIT:   exit code: ' + $exitWord + $(if ($procId) { ' (pid ' + $procId + ')' } else { '' })
    $dmp = @(if ($procId) { $dumpFiles | Where-Object { $_.Name -like ('*.' + $procId + '.dmp') } })
    if ($dmp.Count) { foreach ($d in $dmp) { 'QUIT-EXIT:   dump: ' + $d.Name + ' (' + [Math]::Round($d.Length / 1KB) + ' KB)' } }
    else { 'QUIT-EXIT:   dump: none' + $(if (-not $Dumps) { ' (no -Dumps folder given)' } elseif ($dumpFiles.Count) { ' for this pid (' + $dumpFiles.Count + ' other dump(s) in the folder)' } else { '' }) }
    $lc = @($r | Where-Object { $_ -like '*exit: last-chance*' })
    if ($lc.Count) { foreach ($a in $lc) { 'QUIT-EXIT:   last-chance: ' + $a.Trim() } } else { 'QUIT-EXIT:   last-chance: none' }
  }
  if ($fileHad) { $withQuit++ }
}

if ($dumpFiles.Count) { 'QUIT-EXIT: dumps: ' + $dumpFiles.Count + ' in the dumps folder: ' + (($dumpFiles | Select-Object -First 6 | ForEach-Object { $_.Name + ' (' + [Math]::Round($_.Length / 1KB) + ' KB)' }) -join ', ') }
if ($quits -eq 0) { 'QUIT-EXIT: skipped (none of the ' + $files.Count + ' app log(s) shut down)'; exit 0 }
if ($bad -gt 0) { 'QUIT-EXIT: FAILED (' + $bad + ' of ' + $quits + ' quit(s) did not end the app loop by itself; first: ' + $first + ')'; exit 1 }
'QUIT-EXIT: ok (' + $quits + ' quit(s) in ' + $withQuit + ' app log(s); each ended its app loop by itself)'
exit 0
