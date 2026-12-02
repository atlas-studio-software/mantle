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
param([Parameter(Mandatory = $true)][string]$Logs)

if (-not (Test-Path -LiteralPath $Logs -PathType Container)) { 'QUIT-EXIT: skipped (no app logs at ' + $Logs + ')'; exit 0 }
$files = @(Get-ChildItem -LiteralPath $Logs -File | Where-Object { $_.Name -like '*.log' -or $_.Name -like '*.txt' } | Sort-Object Name)
if ($files.Count -eq 0) { 'QUIT-EXIT: skipped (no app logs in ' + $Logs + ')'; exit 0 }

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
  }
  if ($fileHad) { $withQuit++ }
}

if ($quits -eq 0) { 'QUIT-EXIT: skipped (none of the ' + $files.Count + ' app log(s) shut down)'; exit 0 }
if ($bad -gt 0) { 'QUIT-EXIT: FAILED (' + $bad + ' of ' + $quits + ' quit(s) did not end the app loop by itself; first: ' + $first + ')'; exit 1 }
'QUIT-EXIT: ok (' + $quits + ' quit(s) in ' + $withQuit + ' app log(s); each ended its app loop by itself)'
exit 0
