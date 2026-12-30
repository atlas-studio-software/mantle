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
#
# Lane lastchance-end (CEO ruling, option A): every "exit: the UI gate is closed" line must have ExitTrace's arm line
# "exit: tracing every error thrown from here on" just above it (App.xaml.cs LeaveLoop arms the trace, then closes the
# gate). LastChance writes that line with its own handle; MantleLog used to write its next line over it (run g_3caba1:
# 0 of 11 logs kept it). "Just above" = within the 5 non-blank lines above the gate line, "exit: thrown #" lines not
# counted, so a line another thread logs in between does not fail it. A gate line without it prints
#   QUIT-EXIT: <file>: "exit: the UI gate is closed" with no "exit: tracing every error thrown from here on" just above it
# and turns the summary into FAILED.
#
# One other clean end: Windows Explorer took the desktop layer's window along, and WinUI cannot take such a window down, so
# the app ends its process itself (App.xaml.cs ExitOnUi). It counts only when that whole line, with exit code 0, is the
# run's last "exit:" line after "shut down", and the layer said before "shut down" that its window was gone. The summary
# names the count of those runs. The --quit process writes its own header into the same file, so the layer's line is
# looked for in the runs before it too, back to the one that did not hand off.
param([Parameter(Mandatory = $true)][string]$Logs, [string]$Dumps)

if (-not (Test-Path -LiteralPath $Logs -PathType Container)) { 'QUIT-EXIT: skipped (no app logs at ' + $Logs + ')'; exit 0 }
$files = @(Get-ChildItem -LiteralPath $Logs -File | Where-Object { $_.Name -like '*.log' -or $_.Name -like '*.txt' } | Sort-Object Name)
if ($files.Count -eq 0) { 'QUIT-EXIT: skipped (no app logs in ' + $Logs + ')'; exit 0 }
$codes = @{}
$codesFile = Join-Path $Logs 'exit-codes.csv'
if (Test-Path -LiteralPath $codesFile) { foreach ($row in @(Import-Csv -LiteralPath $codesFile)) { $codes[[string]$row.pid] = [string]$row.exit } }
$dumpFiles = @()
if ($Dumps -and (Test-Path -LiteralPath $Dumps -PathType Container)) { $dumpFiles = @(Get-ChildItem -LiteralPath $Dumps -File -Filter '*.dmp') }

$stamp = '^(\d{4}-\d\d-\d\d )?\d\d:\d\d:\d\d\.\d{3} mantle-native: '
$tornLine = $stamp + [regex]::Escape("exit: Windows Explorer took the desktop layer's window along, and WinUI cannot take such a window down; everything is put back, so the process ends here with exit code 0") + '$'
$goneLine = $stamp + 'desktop: it closed while Mantle runs \((Explorer took it along|it was gone when the display changed|it was gone at a look at its place)\): \S'   # the words of DesktopSurface's Vanished
$torn = 0
$quits = 0; $bad = 0; $first = $null; $withQuit = 0; $gates = 0; $noTrace = 0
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
  for ($n = 0; $n -lt $runs.Count; $n++) {
    $r = $runs[$n]
    # lane lastchance-end: the exit trace's arm line just above every UI gate closing
    for ($i = 0; $i -lt $r.Count; $i++) {
      if ($r[$i] -notlike '*exit: the UI gate is closed*') { continue }
      $gates++
      $found = $false; $seen = 0; $above = $null
      for ($j = $i - 1; $j -ge 0 -and $seen -lt 5; $j--) {
        if (-not $r[$j].Trim()) { continue }
        if (-not $above) { $above = $r[$j].Trim() }
        if ($r[$j] -like '*exit: tracing every error thrown from here on*') { $found = $true; break }
        if ($r[$j] -like '*exit: thrown #*') { continue }
        $seen++
      }
      if ($found) { continue }
      $noTrace++
      if (-not $first) { $first = $f.Name }
      'QUIT-EXIT: ' + $f.Name + ': "exit: the UI gate is closed" with no "exit: tracing every error thrown from here on" just above it (the exit trace''s arm line was lost)'
      'QUIT-EXIT:   | above: ' + $(if ($above) { $above } else { '(nothing)' })
    }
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
    if (-not $ended -and -not $guard) {
      $last = @($r | Select-Object -Skip ($sd + 1) | Where-Object { $_ -match ($stamp + 'exit: ') }) | Select-Object -Last 1
      if ($last -cmatch $tornLine) {
        $before = @($r | Select-Object -First $sd)
        for ($k = $n; $k -gt 0 -and @($runs[$k] | Where-Object { $_ -match ($stamp + 'single instance: another MantleNative .*; this one exits$') }).Count; $k--) { $before += $runs[$k - 1] }
        if (@($before | Where-Object { $_ -cmatch $goneLine }).Count) { $torn++; continue }
      }
    }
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
if ($quits -eq 0 -and $noTrace -eq 0) { 'QUIT-EXIT: skipped (none of the ' + $files.Count + ' app log(s) shut down)'; exit 0 }
if ($bad -gt 0 -or $noTrace -gt 0) {
  $what = @()
  if ($bad -gt 0) { $what += ([string]$bad + ' of ' + $quits + ' quit(s) did not end the app loop by itself') }
  if ($noTrace -gt 0) { $what += ([string]$noTrace + ' of ' + $gates + ' UI gate closing(s) without the exit trace''s arm line just above') }
  'QUIT-EXIT: FAILED (' + ($what -join '; ') + '; first: ' + $first + ')'; exit 1
}
'QUIT-EXIT: ok (' + $quits + ' quit(s) in ' + $withQuit + ' app log(s); each ended its app loop by itself' + $(if ($torn) { ', but for ' + $torn + ' that ended its process after Windows Explorer took the desktop layer along' } else { '' }) + '; ' + $gates + ' UI gate closing(s), each with the exit trace''s arm line just above)'
exit 0
