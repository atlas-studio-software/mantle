<#
  native/tools/ci.ps1 - build and check the native (C# + WinUI 3) Mantle. Windows only; for a CI
  runner or cloudtest (it launches the app in the smoke, ui, bench and parity stages).

    pwsh -NoProfile -File native/tools/ci.ps1 [-Stages build,unit,smoke,ui,bench,parity,sidecar] [-Out native/out]
                                              [-BuildMode aot|sc]

  Stages (default: all, in this order):
    build    tools/build-helper.ps1 -NoUnion (Mantle.Sidecar.exe with native's own lines, to sidecar\bin), publish.ps1 -Mode
             <BuildMode> to <Out>/bin/MantleNative, then dotnet build of native/Mantle.Native.sln
             and of tests/Mantle.Sidecar.Tests and tests/Mantle.UiTests (not in the solution): the stage
             fails when any of the four does not compile, and names it.
             BuildMode aot (Native AOT, what ships; the default) or sc (self-contained + ReadyToRun: the
             fallback if AOT breaks something; also env NATIVE_CI_BUILD_MODE=sc). Every later stage tests
             that one exe.
    unit     dotnet test tests/Mantle.Core.Tests (trx in <Out>/test)
    smoke    the published exe on this desktop: ready.json, the log, the start job (its "finished" line with no
             failed part, no failed host-thread job, the sidecar ready when there is one), the UI Automation ids
             (src/Mantle.App/AUTOMATION.md), a live theme.json change, the single-instance hand-off,
             --quit, a quiet (--test without MANTLE_TEST_VISIBLE) window drawing nothing, the
             1 px frame-line measurement, the bar above an app window (z-order), and the five Electron
             data files read from the synthetic profile tests/Mantle.Core.Tests/Fixtures/profile.
             Needs an interactive desktop.
    ui       if tests/Mantle.UiTests/*.csproj exists: dotnet test it (MANTLE_NATIVE_EXE, MANTLE_TEST_VISIBLE=1)
             -RequireDump (ON by default since gate g_667a40; lane crash-capture): the stage also FAILS unless every
             crash probe that ran (CrashProbeTests) left a WER dump of its pid ("CRASH-CAPTURE: ok|FAILED|not checked" line; "not checked" = -UiFilter left them out).
             -RequireDump:$false turns it off: that line is not printed and the result does not depend on dumps.
             -UiRepeat <n> (1-50, default 1; lane flake-explain): the tests (with -UiFilter, the filtered ones) run n
             times in this one stage, each pass with its own trx (logs\ui-passes\ui-pass-NN.trx, so the artifacts'
             native/out/logs/** keep every pass; ui\ui.trx is the last pass's), its own crash check and QUIT-EXIT
             scan; one "UI-PASS k/n:" line per pass and one "UI-REPEAT:" line. The stage passes only if every pass does.
             Inconclusive tests (lane flake-explain step 2; MSTest writes them as NotExecuted): one "INCONCLUSIVE: <test>:
             <reason>" line each, and their count APPENDED to the result ("; <n> inconclusive" at its end; a 4th number,
             total/passed/failed/inconclusive, in UI-PASS). An Inconclusive does not turn the stage red.
    bench    if bench/run-bench.ps1 exists: -Mode smoke -Out <Out>/bench
    parity   if tools/parity/run-parity.ps1 exists: -Out <Out>/parity
    launcher tools/parity/launcher/run-launcher.ps1 (Electron's launcher vs native, light and dark), gated on its floors
    osd      tools/parity/osd-toasts/run-osd-parity.ps1 (the volume pop-up's states, light and dark), gated on its floor
    strip    tools/parity/bar-tasks/run-strip-parity.ps1 (the bar's apps strip, light and dark), gated on its floor
    qs       tools/parity/quick-settings/run-qs-parity.ps1 (the quick-settings pop-up, light and dark), gated on
             "QS-PARITY summary: 2 scored of 2" and its floors
    previews tools/parity/bar-tasks/run-preview-parity.ps1 (the bar's window flyout with live previews, light and dark),
             gated on its floors
             (the floors and why: tools/parity/README.md "CI floors"; the lanes' scripts are called, never edited here)
    unit     also runs node tools/parity/launcher/make-golden.cjs --check (Electron's ranking vs the checked-in golden)
    media    tools/parity/media/run-media-parity.ps1 (the now-playing card, light and dark), gated on
             "MEDIA-PARITY summary: 4 scored of 4" (card + game mode row) and its floors (set in the stage block)
    notifs   tools/parity/notifications/run-notifs-parity.ps1 (lane native-r7-notif: the notification centre and the
             tray strip, light and dark), gated on "NOTIFS-PARITY summary: 4 scored of 4" and its floors
    sidecar  if src/Mantle.Sidecar/*.csproj exists: its check.ps1 (3 linked build variants + its tests), else dotnet build it
    topbar   tools/parity/topbar/run-topbar-parity.ps1 (the top bar strip, light and dark at 100 % and 150 %), gated on
             "TOPBAR-PARITY summary: 4 scored of 4" and its floors (lane native-r7-topbar)
    switch   NOT in the default list; runner only (lane r16-trial, docs/trial-early.md): tools/trial/prove-switch.ps1 runs
             switch-to-native.ps1 then switch-back.ps1 against the published exe with a stand-in "Mantle" logon task,
             gated on "SWITCH: ok". -Zip (with build): publish.ps1 -Zip also packs <Out>/bin/MantleNative-win-x64.zip.
  A stage whose project or script does not exist is skipped, not failed.

  The runner desktop between the GUI stages (smoke, ui, bench, parity): tools/desk/desk.ps1 -Reset runs
  before each one (leftover test apps closed, taskbar on auto-hide and out of the way, app windows
  minimized, foreground on the desktop, cursor mid-screen) and prints DESK <stage> before/reset/after
  lines; a watcher (desk.ps1 -Watch, log <Out>/desk-watch.log) logs every taskbar attention request and
  taskbar move, summarized after each GUI stage as "DESK <stage> during: ...". Only on a runner (CI set).

  Prints "STAGE <name>: ok|FAILED|skipped (<reason>)" per stage and ends with exactly one line,
  "NATIVE-CI: ok (...)" or "NATIVE-CI: FAILED (...)". Exit code 0 / 1. Each stage's full output is
  in <Out>/logs/<stage>.log.
#>
param(
  [string[]]$Stages = @('build', 'unit', 'smoke', 'ui', 'bench', 'parity', 'launcher', 'osd', 'strip', 'qs', 'previews', 'sidecar', 'cal', 'notifs', 'media', 'topbar', 'desktop'),
  [string]$Out = 'native/out',
  [ValidateSet('aot', 'sc', '')] [string]$BuildMode = '',
  [string]$UiFilter = '',   # the ui stage runs only the tests this dotnet test --filter picks, several joined with | (one part of the suite, or a flake loop)
  [int]$QuitCycles = 0,     # QuitExitTests' cycles per test (MANTLE_QUIT_CYCLES, 1-60; 0 = the tests' own 3): a crash-rate run
  [switch]$RequireDump = $true,   # the ui stage fails unless every crash probe that ran left a WER dump (on by default; -RequireDump:$false)
  [ValidateRange(1, 50)][int]$UiRepeat = 1,   # the ui stage's tests run this many times; it passes only if every pass does
  [switch]$Zip              # the build stage also packs the trial zip (publish.ps1 -Zip); off by default
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$native = Split-Path -Parent $PSScriptRoot
$repo = Split-Path -Parent $native
# "-Stages build,unit" through pwsh -File arrives as one string: split on commas either way
$Stages = @($Stages | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ })
$known = @('build', 'unit', 'smoke', 'ui', 'bench', 'parity', 'launcher', 'osd', 'strip', 'qs', 'previews', 'sidecar', 'cal', 'notifs', 'media', 'topbar', 'desktop', 'switch', 'opens')   # 'switch', 'opens': asked for only (not in the default -Stages)
$bad = @($Stages | Where-Object { $known -notcontains $_ })
if ($bad.Count -gt 0) { Write-Host "NATIVE-CI: FAILED (unknown stage(s): $($bad -join ', '); known: $($known -join ', '))"; exit 1 }
$Stages = @($known | Where-Object { $Stages -contains $_ })   # always in the documented order

if (-not [System.IO.Path]::IsPathRooted($Out)) { $Out = Join-Path $repo $Out }
$Out = [System.IO.Path]::GetFullPath($Out)
$logs = Join-Path $Out 'logs'
New-Item -ItemType Directory -Force -Path $logs | Out-Null
$exe = Join-Path $Out 'bin\MantleNative\MantleNative.exe'
if (-not $BuildMode) { $BuildMode = if ($env:NATIVE_CI_BUILD_MODE -in 'aot', 'sc') { $env:NATIVE_CI_BUILD_MODE } else { 'aot' } }
$env:DOTNET_NOLOGO = '1'; $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'

$results = [ordered]@{}
function Say([string]$s) { Write-Host $s }
function Short([string]$s) { ($s -replace [regex]::Escape($repo), '<repo>') }

# Run a command, its output to <logs>/<name>.log. On failure, print the error lines and the tail.
# -Show: lines that match it are printed as they come too, so a run that is cut off still says how far it got.
function Run([string]$name, [string]$file, [string[]]$argv, [string]$Show = '') {
  $log = Join-Path $logs "$name.log"
  # a script path written from $PSScriptRoot with '..' (bench, sidecar: outside tools\) is shown and passed in full,
  # as the old Join-Path $native form gave it (no argument held '\..\' before, so nothing else changes)
  $argv = @($argv | ForEach-Object { if ("$_" -like '*\..\*' -and [System.IO.Path]::IsPathRooted("$_")) { [System.IO.Path]::GetFullPath("$_") } else { $_ } })
  Say ("  > $file " + (Short ($argv -join ' ')))
  Push-Location $native   # native/global.json pins the SDK line
  try {
    if ($Show) {
      $w = New-Object System.IO.StreamWriter($log, $true); $w.AutoFlush = $true
      try { & $file @argv 2>&1 | ForEach-Object { $w.WriteLine([string]$_); if ([string]$_ -match $Show) { Say ('    ' + (Short ([string]$_).Trim())) } }; $code = $LASTEXITCODE } finally { $w.Dispose() }
    } else { & $file @argv *>> $log; $code = $LASTEXITCODE }
  } finally { Pop-Location }
  if ($code -ne 0) {
    $errs = @(Select-String -Path $log -Pattern ': error |error [A-Z]+[0-9]+:|\[FAIL\]|Failed [A-Za-z]' -ErrorAction SilentlyContinue | Select-Object -First 15 | ForEach-Object { '    ' + (Short $_.Line.Trim()) })
    if ($errs.Count) { $errs | ForEach-Object { Say $_ } } else { Get-Content $log -Tail 25 | ForEach-Object { Say ('    ' + (Short $_)) } }
  }
  return $code
}

function Trx([string]$path) {
  if (-not (Test-Path $path)) { return $null }
  [xml]$x = Get-Content $path -Raw
  $c = $x.TestRun.ResultSummary.Counters
  $fails = @($x.TestRun.Results.UnitTestResult | Where-Object { $_.outcome -eq 'Failed' } | ForEach-Object {
      [pscustomobject]@{ Name = [string]$_.testName; Why = [string]$_.Output.ErrorInfo.Message; Stack = [string]$_.Output.ErrorInfo.StackTrace } })
  $failed = @($fails | ForEach-Object { $_.Name })
  # lane flake-explain (step 2): MSTest writes an Assert.Inconclusive as outcome NotExecuted (counters: executed < total,
  # inconclusive 0), its reason in the result's Message. Kept with the reason, so an Inconclusive is never a silent pass.
  $inc = @($x.TestRun.Results.UnitTestResult | Where-Object { $_.outcome -eq 'NotExecuted' -or $_.outcome -eq 'Inconclusive' } | ForEach-Object {
      [pscustomobject]@{ Name = [string]$_.testName; Why = ([string]$_.Output.ErrorInfo.Message -replace '\s+', ' ').Trim() } })
  return [pscustomobject]@{ Total = [int]$c.total; Passed = [int]$c.passed; Failed = [int]$c.failed; Names = $failed; Fails = $fails; Inconclusive = $inc.Count; Inc = $inc }
}

function Cut([string]$s, [int]$n) { if ($s.Length -gt $n) { $s.Substring(0, $n) + '...' } else { $s } }

# Why each failed test of a trx failed, so a red run says it by itself: the name, the message on one line, and the first
# two stack lines in Mantle's own code. About 400 characters a test; 25 tests in full, the rest by name only.
function Say-Failed($t) {
  if ($null -eq $t) { return }
  foreach ($f in @($t.Fails | Select-Object -First 25)) {
    $own = @($f.Stack -split '\r?\n' | ForEach-Object { $_.Trim() } | Where-Object { $_ -match '^at (async )?Mantle\.' } | Select-Object -First 2 |
      ForEach-Object { Cut ((Short $_) -replace '\(.*?\)( in |$)', '()$1') 160 })
    $why = (Short ($f.Why -replace '\s+', ' ')).Trim()
    if (-not $why) { $why = '(no message in the trx)' }
    Say ('    FAILED TEST: ' + (Short $f.Name))
    Say ('      ' + (Cut $why ([math]::Max(120, 400 - ($own -join '').Length))))
    foreach ($l in $own) { Say ('      ' + $l) }
  }
  $more = @($t.Fails | Select-Object -Skip 25)
  if ($more.Count) { Say ("    and $($more.Count) more: " + (Cut (@($more | ForEach-Object { $_.Name }) -join ', ') 2000)) }
}

# lane flake-explain (step 2): one "INCONCLUSIVE: <test>: <reason>" line per Inconclusive test of a trx
function Say-Inconclusive($t) {
  if ($null -eq $t) { return }
  foreach ($i in $t.Inc) { Say ('    INCONCLUSIVE: ' + $i.Name + ': ' + $(if ($i.Why) { $i.Why } else { '(no reason in the trx)' })) }
}

# The ui tests: one line per test as it ends (dotnet test's console logger), then the totals and every failed and
# Inconclusive test by name, printed before the crash and quit checks, which can take minutes.
$uiLines = '^\s+(Passed|Failed|Skipped) \S.*\[[^\]]*\]\s*$'
$uiLogger = @('--logger', 'console;verbosity=normal')
function Say-Tests($t) {
  if ($null -eq $t) { Say '    UI-TESTS: no results file'; return }
  Say "    UI-TESTS: $($t.Total) total, $($t.Passed) passed, $($t.Failed) failed, $($t.Inconclusive) inconclusive"
  Say-Failed $t
  Say-Inconclusive $t
}

# ---------------------------------------------------------------------------------------------- build
# How many different lines of <logs>/<name>.log hold a compiler or MSBuild code of this kind (the summary repeats a line).
function Coded([string]$name, [string]$kind) {
  @(Select-String -Path (Join-Path $logs "$name.log") -Pattern "$kind [A-Z]+[0-9]+" -ErrorAction SilentlyContinue | ForEach-Object { $_.Line.Trim() } | Select-Object -Unique).Count
}

function Stage-build {
  # The helper every later stage runs, and the one -Zip packs. A set-up step may have put sidecar/build.ps1's exe there:
  # that one is Electron's, without native's own lines (src/Mantle.Sidecar/native-edits.xml). -NoUnion is the kind that ships:
  # a runner has the Windows SDK, and a helper built against that has no media. One without its media part ends with exit 1.
  $helperCode = Run 'build-helper' 'powershell.exe' @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $PSScriptRoot 'build-helper.ps1'), '-NoUnion')
  $bin = Join-Path $Out 'bin\MantleNative'
  $pub = Join-Path $logs "publish-$BuildMode.txt"
  $zipArg = @(); if ($Zip) { $zipArg = @('-Zip') }
  & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'publish.ps1') -Mode $BuildMode -Out $bin @zipArg *> $pub
  $zipLine = (Get-Content $pub | Where-Object { $_ -like 'ZIP: *' } | Select-Object -Last 1)
  if ($zipLine) { Say ("  " + $zipLine) }
  $pubCode = $LASTEXITCODE
  $pubLine = (Get-Content $pub | Where-Object { $_ -like 'PUBLISH *' } | Select-Object -Last 1)
  Say ("  " + (Short $pubLine))
  Get-Content $pub | Where-Object { $_ -like 'PUBLISHED-SIZE:*' } | ForEach-Object { Say ("  " + $_) }
  if (Test-Path "$bin.publish.log") { Move-Item -Force "$bin.publish.log" (Join-Path $logs "publish-$BuildMode.log") }
  $code = Run 'build' 'dotnet' @('build', (Join-Path $native 'Mantle.Native.sln'), '-c', 'Release', '-p:Platform=x64', '-nologo', '-clp:Summary;ErrorsOnly')
  $warn = Coded 'build' 'warning'
  # every project is built even when an earlier one failed: one run then names all that do not compile
  $bad = @()
  if ($helperCode -ne 0) { $bad += "tools/build-helper.ps1, exit $helperCode`: $(Short (Get-Content (Join-Path $logs 'build-helper.log') -Tail 1))" }
  if ($pubCode -ne 0) { $bad += "publish ${BuildMode}: $(Short $pubLine)" }
  if ($code -ne 0) { $bad += "dotnet build of Mantle.Native.sln, exit $code, $(Coded 'build' 'error') error line(s)" }
  # Not in the solution, so nothing else here compiles them; the sidecar stage builds and runs them.
  $code = Run 'build-sidecar-tests' 'dotnet' @('build', (Join-Path $native 'tests\Mantle.Sidecar.Tests\Mantle.Sidecar.Tests.csproj'), '-c', 'Release', '-nologo', '-clp:Summary;ErrorsOnly')
  if ($code -ne 0) { $bad += "dotnet build of Mantle.Sidecar.Tests, exit $code, $(Coded 'build-sidecar-tests' 'error') error line(s)" }
  # Not in the solution either. Built with the ui stage's own settings (Release, no platform), so its dotnet test finds this
  # output and builds nothing a second time.
  $uiBuilt = 'no ui tests here'
  $uiProj = Get-ChildItem (Join-Path $native 'tests\Mantle.UiTests') -Filter *.csproj -ErrorAction SilentlyContinue | Select-Object -First 1
  if ($uiProj) {
    $code = Run 'build-ui-tests' 'dotnet' @('build', $uiProj.FullName, '-c', 'Release', '-nologo', '-clp:Summary;ErrorsOnly')
    if ($code -ne 0) { $bad += "dotnet build of Mantle.UiTests, exit $code, $(Coded 'build-ui-tests' 'error') error line(s)" }
    $warn += Coded 'build-ui-tests' 'warning'
    $uiBuilt = 'ui tests built'
  }
  if ($bad.Count) { return "FAILED ($($bad -join '; '); $warn warning line(s))" }
  return "ok ($BuildMode`: published $(($pubLine -replace '^PUBLISH \w+: ok \(', '' -replace '\)$', '')); solution built, $uiBuilt, 0 errors, $warn warning line(s))"
}

# ---------------------------------------------------------------------------------------------- unit
function Stage-unit {
  $dir = Join-Path $Out 'test'
  New-Item -ItemType Directory -Force -Path $dir | Out-Null
  $trx = Join-Path $dir 'core.trx'
  if (Test-Path $trx) { Remove-Item $trx }
  $code = Run 'unit' 'dotnet' @('test', (Join-Path $native 'tests\Mantle.Core.Tests\Mantle.Core.Tests.csproj'), '-c', 'Release', '-nologo',
    '--logger', 'trx;LogFileName=core.trx', '--results-directory', $dir)
  $t = Trx $trx
  Say-Failed $t
  # the launcher lane's golden: Electron's own ranking (lib/launcher-index.js, plain node, ~2 s) vs the checked-in table
  $golden = Join-Path $native 'tools\parity\launcher\make-golden.cjs'
  $gold = 'launcher golden skipped (no make-golden.cjs)'; $goldBad = $false
  if (Test-Path $golden) {
    $gLog = Join-Path $logs 'unit-golden.log'
    Push-Location $repo
    try { & node (Join-Path $PSScriptRoot 'parity\launcher\make-golden.cjs') --check *> $gLog; $gCode = $LASTEXITCODE } catch { $gCode = -1; "node did not run: $($_.Exception.Message)" | Out-File -Append $gLog } finally { Pop-Location }
    $gLine = @(Get-Content $gLog -ErrorAction SilentlyContinue | Where-Object { $_ -like 'GOLDEN*' })
    Get-Content $gLog -ErrorAction SilentlyContinue | Where-Object { $_ -like 'GOLDEN DRIFT*' } | Select-Object -First 6 | ForEach-Object { Say ('    ' + (Short $_)) }
    $gold = if ($gLine.Count) { "launcher " + (Short $gLine[-1]) } else { "launcher GOLDEN: no line (node exit $gCode)" }
    Say ("  " + $gold)
    $goldBad = $gCode -ne 0
  }
  if ($null -eq $t) { return "FAILED (no test results; dotnet test exit $code; $gold)" }
  if ($t.Failed -gt 0 -or $code -ne 0) { return "FAILED ($($t.Failed) of $($t.Total) failed: $(($t.Names | Select-Object -First 6) -join ', '); $gold)" }
  if ($goldBad) { return "FAILED ($($t.Passed) of $($t.Total) passed, but the $gold)" }
  return "ok ($($t.Passed) of $($t.Total) passed; $gold)"
}

# ---------------------------------------------------------------------------------------------- smoke
# the probe (place a window, grab a band, diff two pictures, read the UI Automation tree) is the checked-in
# tools/probe.ps1, run by Windows PowerShell 5.1 by its literal path (Stage-smoke, function P)

function Wait-For([scriptblock]$cond, [int]$seconds) {
  $until = (Get-Date).AddSeconds($seconds)
  while ((Get-Date) -lt $until) { if (& $cond) { return $true }; Start-Sleep -Milliseconds 250 }
  return [bool](& $cond)
}

# lane n-startfix: did the app's start job reach its end? A part that threw used to take every surface down while the bar
# was drawn and this stage passed. Words for each fault (none = good). What it reads in the run's own log:
#   "a host-thread job failed"                        a job on the host thread threw
#   "mantle: the start job finished[; parts that failed: a, b]"   App.HostStart's last line (Core/Features/StartParts.cs)
#   "sidecar ok: ..."                                 the platform's ready line (App, OnStatus). A --test run starts its
#     sidecar too, a passive one, so it is asked for unless the app itself logged that there is no exe to start.
function Start-Faults([string]$log, [string]$who) {
  $done = 'mantle: the start job finished'
  $noExe = '(not there: the platform will say so)'
  $text = { if (Test-Path -LiteralPath $log) { [string](Get-Content -LiteralPath $log -Raw) } else { '' } }
  [void](Wait-For { $x = & $text; $x.Contains($done) -and ($x.Contains($noExe) -or $x -match ' sidecar ok: ') } 20)
  $x = & $text
  $lines = @($x -split '\r?\n')
  $failed = @($lines | Where-Object { $_.Contains('a host-thread job failed') })
  if ($failed.Count) { "${who}: $($failed.Count) host-thread job(s) failed; the first: $($failed[0])" }
  $end = @($lines | Where-Object { $_.Contains($done) }) | Select-Object -Last 1
  if (-not $end) { "${who}: the log has no '$done' (the start job stopped part way)" }
  elseif ($end.Contains('parts that failed')) { "${who}: $($end.Substring($end.IndexOf($done)))" }
  if (-not $x.Contains($noExe) -and $x -notmatch ' sidecar ok: ') {
    $last = @($lines | Where-Object { $_ -match ' sidecar (starting|down): ' }) | Select-Object -Last 1
    "${who}: the sidecar never became ready ($(if ($last) { $last } else { 'the log has no word from it' }))"
  }
}
function Start-Note([string]$log, [string]$who) {
  $x = if (Test-Path -LiteralPath $log) { [string](Get-Content -LiteralPath $log -Raw) } else { '' }
  if ($x.Contains('(not there: the platform will say so)')) { return "${who}: no Mantle.Sidecar.exe in this checkout, so 'sidecar ready' was not checked" }
  if ($x -match ' sidecar ok: ') { return "${who}: sidecar ready" }
  return "${who}: sidecar not ready"
}

function Stage-smoke {
  if (-not (Test-Path $exe)) { return 'FAILED (the published exe is missing; the build stage makes it)' }
  if (-not ('Desk' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'desk\Desk.cs') }
  $dir = Join-Path $Out 'smoke'
  if (Test-Path $dir) { Remove-Item -Recurse -Force $dir }
  New-Item -ItemType Directory -Force -Path $dir | Out-Null
  Copy-Item -Path (Join-Path $PSScriptRoot 'probe.ps1') -Destination (Join-Path $dir 'probe.ps1')   # kept with the smoke files, as before (a copy; it is not the one run)
  function P([string[]]$a) { (& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'probe.ps1') @a) -join "`n" }

  $fails = New-Object System.Collections.Generic.List[string]
  $notes = New-Object System.Collections.Generic.List[string]
  $started = New-Object System.Collections.Generic.List[System.Diagnostics.Process]
  $ud = Join-Path $dir 'profile'; $bench = Join-Path $dir 'bench'
  New-Item -ItemType Directory -Force -Path $ud, $bench | Out-Null
  # Electron's data files, synthetic (the unit tests' fixtures): the published exe reads all five at start.
  $fixtures = Join-Path $native 'tests\Mantle.Core.Tests\Fixtures\profile'
  $dataFiles = @('theme.json', 'look-sync.json', 'look-sync\look.json', 'features.json', 'features\jumplist.json')
  if (Test-Path $fixtures) { Copy-Item -Recurse -Force (Join-Path $fixtures '*') $ud }
  Set-Content -Path (Join-Path $ud 'theme.json') -Value '{ "mode": "dark" }' -Encoding utf8NoBOM
  $nativeLog = Join-Path $ud 'mantle-native.log'
  $common = @('--test', '--profile-name=ci-smoke', "--user-data=`"$ud`"")
  $oldVisible = $env:MANTLE_TEST_VISIBLE
  try {
    # an app for the dock, out of the bar's way
    $np = $null
    try { $np = Start-Process notepad.exe -PassThru; $started.Add($np); $notes.Add('notepad ' + (P @('-Mode', 'place', '-TargetPid', $np.Id))) } catch { $notes.Add("notepad could not start ($($_.Exception.Message))") }
    Start-Sleep -Seconds 1

    Add-Type -AssemblyName System.Windows.Forms
    $scr = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $notes.Add("screen $($scr.Width)x$($scr.Height)")

    # ---- the visible test instance
    $env:MANTLE_TEST_VISIBLE = '1'
    $bandY = [math]::Max(0, $scr.Height - 200); $band = "0,$bandY,$($scr.Width),$($scr.Height - $bandY)"
    P @('-Mode', 'grab', '-Rect', $band, '-Png', (Join-Path $dir 'band-before.png')) | Out-Null
    $p = Start-Process -FilePath $exe -ArgumentList ($common + "--bench-out=`"$bench`"") -PassThru
    $started.Add($p)
    $readyFile = Join-Path $bench 'ready.json'
    if (-not (Wait-For { Test-Path $readyFile } 30)) {
      throw ('no ready.json within 30 s (exited: ' + $p.HasExited + $(if ($p.HasExited) { ", code $($p.ExitCode)" }) + ')')
    }
    Start-Sleep -Milliseconds 1500
    $ready = Get-Content $readyFile -Raw | ConvertFrom-Json
    $ff = $ready.firstFrameUnixMs - $ready.processStartUnixMs
    $notes.Add("first frame ${ff} ms after process start; theme $($ready.theme); $($ready.backdrop); frame: $($ready.frame)")
    if ($ready.theme -ne 'dark') { $fails.Add("theme.json said dark, the bar showed $($ready.theme)") }
    if ($ready.title -ne 'Mantle bar') { $fails.Add("window title is '$($ready.title)', not 'Mantle bar'") }
    if ($ready.quiet) { $fails.Add('MANTLE_TEST_VISIBLE=1 but the window was made quiet') }
    P @('-Mode', 'grab', '-Rect', $band, '-Png', (Join-Path $dir 'band-after.png')) | Out-Null

    # the 1 px frame line: the window's top row against the same row before launch (measured, not judged)
    $top = $ready.window.y - $bandY
    if ($top -ge 1 -and $top -lt ($scr.Height - $bandY - 1)) {
      $d0 = P @('-Mode', 'diff', '-A', (Join-Path $dir 'band-before.png'), '-B', (Join-Path $dir 'band-after.png'), '-Row', ($top - 1))
      $d1 = P @('-Mode', 'diff', '-A', (Join-Path $dir 'band-before.png'), '-B', (Join-Path $dir 'band-after.png'), '-Row', $top)
      $d2 = P @('-Mode', 'diff', '-A', (Join-Path $dir 'band-before.png'), '-B', (Join-Path $dir 'band-after.png'), '-Row', ($top + 1))
      $notes.Add("frame line: mean RGB change on the window's top row $d1 (row above $d0, row inside $d2; 0 = untouched)")
      if (($d1 -as [double]) -gt 8) { $fails.Add("frame line: the window's top row changed by $d1 (the area above the pill must be see-through)") }
    } else { $notes.Add('frame line: the top row is outside the captured band, not measured') }

    # the log
    if (-not (Test-Path $nativeLog)) { $fails.Add('no mantle-native.log in the profile') }
    else {
      $txt = Get-Content $nativeLog -Raw
      foreach ($want in @('===== mantle-native start', 'mark main', 'mark first-frame', 'data: theme.json: ok', 'single instance: claimed')) {
        if ($txt -notlike "*$want*") { $fails.Add("the log has no '$want'") }
      }
      if (Test-Path $fixtures) {
        $read = @(Get-Content $nativeLog | Where-Object { $_ -match ' data: (theme\.json|look-sync\.json|look-sync\\look\.json|features\.json|features\\jumplist\.json): ' })
        $notes.Add('data files: ' + (($read | ForEach-Object { ($_ -replace '^.*? data: ', '') -replace '^(.{90}).+$', '$1...' }) -join ' | '))
        foreach ($f in $dataFiles) {
          if (-not ($read | Where-Object { $_ -like "* data: ${f}: ok*" })) { $fails.Add("data file $f was not read as ok from the fixture profile ($(@($read | Where-Object { $_ -like "* data: ${f}:*" })[0]))") }
        }
      } else { $fails.Add('the fixture profile tests/Mantle.Core.Tests/Fixtures/profile is missing') }
      $unstamped = @(Get-Content $nativeLog | Where-Object { $_ -ne '' -and $_ -notmatch '^(\d{4}-\d{2}-\d{2} )?\d{2}:\d{2}:\d{2}\.\d{3} ' })
      if ($unstamped.Count) { $fails.Add("$($unstamped.Count) log line(s) without the time stamp") }
      foreach ($w in @(Start-Faults $nativeLog 'start')) { $fails.Add($w) }
      $notes.Add((Start-Note $nativeLog 'start'))
    }

    # UI Automation contract (AUTOMATION.md)
    $uiaText = P @('-Mode', 'uia', '-TargetPid', $p.Id)
    Set-Content -Path (Join-Path $dir 'uia.json') -Value $uiaText -Encoding utf8
    try { $uia = $uiaText | ConvertFrom-Json } catch { $uia = $null }
    if ($null -eq $uia -or $uia.error) { $fails.Add('UI Automation: ' + $(if ($uia) { $uia.error } else { 'probe output unreadable: ' + $uiaText.Substring(0, [math]::Min(200, $uiaText.Length)) })) }
    else {
      if ($uia.title -ne 'Mantle bar') { $fails.Add("UI Automation: the window's Name is '$($uia.title)'") }
      $ids = @($uia.items | ForEach-Object { $_.id })
      $missing = @('bar.window', 'bar.pill', 'bar.start', 'bar.apps', 'bar.clock', 'bar.clock.time', 'bar.clock.date', 'bar.downloads', 'bar.volume', 'bar.network', 'bar.notifications', 'bar.more' | Where-Object { $ids -notcontains $_ })
      if ($missing.Count) { $fails.Add('UI Automation ids missing: ' + ($missing -join ', ')) }
      $pill = @($uia.items | Where-Object { $_.id -eq 'bar.pill' })[0]
      if ($pill) {
        $notes.Add("UI Automation: bar.pill at $($pill.x),$($pill.y) $($pill.w)x$($pill.h); ready.json pill $($ready.pill.x),$($ready.pill.y) $($ready.pill.w)x$($ready.pill.h)")
        if ([math]::Abs($pill.x - $ready.pill.x) -gt 1 -or [math]::Abs($pill.y - $ready.pill.y) -gt 1) { $fails.Add("UI Automation: bar.pill is at $($pill.x),$($pill.y), the code placed it at $($ready.pill.x),$($ready.pill.y) (a window frame insets the content)") }
      }
      $apps = @($uia.items | Where-Object { $_.id -like 'bar.app.*' })
      $notes.Add("UI Automation: $($ids.Count) bar.* elements; apps: " + (($apps | ForEach-Object { "$($_.id)='$($_.name)' ($($_.help)) at $($_.x),$($_.y) $($_.w)x$($_.h)" }) -join '; '))
      if ($np -and -not $np.HasExited -and $apps.Count -eq 0) { $fails.Add('UI Automation: notepad is running but there is no bar.app.* element') }
      foreach ($a in $apps) {
        if ($a.w -le 0 -or $a.h -le 0 -or $a.x -lt $ready.window.x -or $a.y -lt $ready.window.y) { $fails.Add("UI Automation: $($a.id) bounds $($a.x),$($a.y) $($a.w)x$($a.h) are not on the bar") }
      }
      for ($i = 0; $i -lt $apps.Count; $i++) { if (-not ($apps | Where-Object { $_.id -eq "bar.app.$i" })) { $fails.Add("UI Automation: bar.app.$i missing (the ids are not 0..n-1)") } }
    }

    # z-order: the bar is above an ordinary app window (notepad, started before it)
    $barH = [Desk]::WindowOf($p.Id, 'Mantle bar')
    $npH = if ($np -and -not $np.HasExited) { [Desk]::WindowOf($np.Id, '') } else { [IntPtr]::Zero }
    if ($barH -eq [IntPtr]::Zero) { $fails.Add('z-order: no visible top-level window titled Mantle bar') }
    elseif ($npH -eq [IntPtr]::Zero) { $notes.Add('z-order: notepad has no window; not checked') }
    else {
      $above = [Desk]::IsAbove($barH, $npH)
      $notes.Add("z-order: bar above notepad $above (bar topmost $([Desk]::IsTopmost($barH)))")
      if (-not $above) { $fails.Add('z-order: the bar is below notepad') }
    }

    # Electron's theme.json changes live (tmp + rename, as lib/theme.js writes it)
    $tj = Join-Path $ud 'theme.json'
    Set-Content -Path "$tj.tmp" -Value '{ "mode": "light" }' -Encoding utf8NoBOM
    Move-Item -Force "$tj.tmp" $tj
    if (-not (Wait-For { (Get-Content $nativeLog -Raw) -like '*the bar now shows light*' } 10)) { $fails.Add('theme.json changed to light, the bar did not follow within 10 s') }

    # a second launch on the same profile hands off and exits
    $second = Start-Process -FilePath $exe -ArgumentList ($common + '--theme=dark') -PassThru
    $started.Add($second)
    if (-not $second.WaitForExit(15000)) { $fails.Add('a second launch on the same profile was still running after 15 s') }
    elseif ($second.ExitCode -ne 0) { $fails.Add("the second launch exited with $($second.ExitCode)") }
    if (-not (Wait-For { (Get-Content $nativeLog -Raw) -like '*a second launch handed off*' } 5)) { $fails.Add('the running instance never logged the hand-off') }
    if ($p.HasExited) { $fails.Add('the first instance exited when the second launched') }

    # --quit through the hand-off
    $quit = Start-Process -FilePath $exe -ArgumentList ($common + '--quit') -PassThru
    $started.Add($quit)
    $quit.WaitForExit(15000) | Out-Null
    if (-not $p.WaitForExit(10000)) { $fails.Add('--quit did not close the running instance within 10 s') }
    else {
      $qc = $p.ExitCode
      $notes.Add("--quit: closed (exit $qc$(if ($qc -ne 0) { ' = 0x{0:X8}: the app crashed on the way out (App.OnSecondLaunch: Close then Exit), not a CI problem' -f $qc }))")
    }

    # a quiet test window draws nothing (no MANTLE_TEST_VISIBLE)
    $env:MANTLE_TEST_VISIBLE = $null
    $ud2 = Join-Path $dir 'profile-quiet'; $bench2 = Join-Path $dir 'bench-quiet'
    New-Item -ItemType Directory -Force -Path $ud2, $bench2 | Out-Null
    P @('-Mode', 'grab', '-Rect', $band, '-Png', (Join-Path $dir 'quiet-before.png')) | Out-Null
    $q = Start-Process -FilePath $exe -ArgumentList @('--test', '--profile-name=ci-quiet', "--user-data=`"$ud2`"", "--bench-out=`"$bench2`"") -PassThru
    $started.Add($q)
    if (-not (Wait-For { Test-Path (Join-Path $bench2 'ready.json') } 30)) { $fails.Add('quiet: no ready.json within 30 s') }
    else {
      Start-Sleep -Milliseconds 1500
      $r2 = Get-Content (Join-Path $bench2 'ready.json') -Raw | ConvertFrom-Json
      if (-not $r2.quiet) { $fails.Add('quiet: a --test run without MANTLE_TEST_VISIBLE was not made quiet') }
      P @('-Mode', 'grab', '-Rect', $band, '-Png', (Join-Path $dir 'quiet-after.png')) | Out-Null
      $dq = P @('-Mode', 'diff', '-A', (Join-Path $dir 'quiet-before.png'), '-B', (Join-Path $dir 'quiet-after.png'))
      $dv = P @('-Mode', 'diff', '-A', (Join-Path $dir 'band-before.png'), '-B', (Join-Path $dir 'band-after.png'))
      $notes.Add("quiet: mean RGB change over the bar's band $dq (the visible bar changed it by $dv)")
      $dqn = 0.0
      if (-not [double]::TryParse(($dq -as [string]).Trim(), [System.Globalization.NumberStyles]::Float, [System.Globalization.CultureInfo]::InvariantCulture, [ref]$dqn)) { $fails.Add("quiet: the pixel comparison gave no number ('$dq')") }
      elseif ($dqn -gt 1.0) { $fails.Add("quiet: the quiet window changed the screen (mean $dq)") }
    }
    $quietLog = Join-Path $ud2 'mantle-native.log'
    foreach ($w in @(Start-Faults $quietLog 'quiet start')) { $fails.Add($w) }
    $notes.Add((Start-Note $quietLog 'quiet start'))
    & $exe '--test' '--profile-name=ci-quiet' "--user-data=$ud2" '--quit' | Out-Null
    if (-not $q.WaitForExit(10000)) { $fails.Add('quiet: --quit did not close it') }
  } finally {
    $env:MANTLE_TEST_VISIBLE = $oldVisible
    foreach ($x in $started) { try { if (-not $x.HasExited) { Stop-Process -Id $x.Id -Force -ErrorAction SilentlyContinue } } catch { } }
    $notes | ForEach-Object { Say ('    ' + (Short $_)) }
    $notes | Set-Content -Path (Join-Path $dir 'notes.txt') -Encoding utf8
    foreach ($f in @('profile\mantle-native.log', 'profile-quiet\mantle-native.log')) { $src = Join-Path $dir $f; if (Test-Path $src) { Copy-Item $src (Join-Path $logs ('smoke-' + ($f -replace '\\', '-'))) } }
  }
  if ($fails.Count) { $fails | ForEach-Object { Say ('    FAIL ' + $_) }; return "FAILED ($($fails.Count) check(s): $($fails[0]))" }
  return "ok ($BuildMode exe: ready, log, start job finished, data files, UI Automation ids, z-order, live theme, hand-off, --quit, quiet window)"
}

# lane quit-capture: WER LocalDumps (a minidump) for MantleNative.exe, on a CI runner only. HKCU always, HKLM too when
# this job may write it (the runner's job is elevated). Returns the keys it made, for Wer-Dumps-Off.
function Wer-Dumps-On([string]$folder) {
  if ($env:GITHUB_ACTIONS -ne 'true') { Say '    WER: dumps not turned on (not a CI runner)'; return @() }
  New-Item -ItemType Directory -Force -Path $folder | Out-Null
  $made = @()
  foreach ($hive in @('HKCU:', 'HKLM:')) {
    $k = $hive + '\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\MantleNative.exe'
    try {
      New-Item -Path $k -Force -ErrorAction Stop | Out-Null
      New-ItemProperty -Path $k -Name DumpFolder -PropertyType ExpandString -Value $folder -Force -ErrorAction Stop | Out-Null
      # lane quit-stowed (EM t_65616e): a custom dump that keeps the heap a stowed error's record and stack live in
      # (DataSegs, HandleData, UnloadedModules, IndirectlyReferencedMemory, ProcessThreadData, PrivateReadWriteMemory,
      # ThreadInfo = 0x1365); a plain minidump (type 1) has the crash's thread but not the stowed error's own stack
      New-ItemProperty -Path $k -Name DumpType -PropertyType DWord -Value 0 -Force -ErrorAction Stop | Out-Null
      New-ItemProperty -Path $k -Name CustomDumpFlags -PropertyType DWord -Value 0x1365 -Force -ErrorAction Stop | Out-Null
      New-ItemProperty -Path $k -Name DumpCount -PropertyType DWord -Value 5 -Force -ErrorAction Stop | Out-Null
      $made += $k
    } catch { Say ('    WER: ' + $hive + ' LocalDumps not set (' + $_.Exception.Message + ')') }
  }
  $off = (Get-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting' -Name Disabled -ErrorAction SilentlyContinue).Disabled
  $svc = (Get-Service -Name WerSvc -ErrorAction SilentlyContinue).StartType
  Say ('    WER: minidumps of MantleNative.exe on for this stage (' + (($made | ForEach-Object { $_.Split(':')[0] }) -join '+') + ') -> ' + (Short $folder) + '; WER Disabled=' + $(if ($null -eq $off) { 'unset' } else { $off }) + '; WerSvc ' + $(if ($svc) { $svc } else { 'absent' }))
  # lane quit-stowed: run 46723713771's 0xC000027B left no dump; say every switch that can stop WER from writing one
  $why = @()
  # lane crash-capture (EM t_750085): HKLM's own (non-policy) key and ForceQueue too; run g_1ade1a read neither
  foreach ($p in @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\Windows Error Reporting', 'HKCU:\SOFTWARE\Policies\Microsoft\Windows\Windows Error Reporting', 'HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting', 'HKCU:\SOFTWARE\Microsoft\Windows\Windows Error Reporting')) {
    $v = Get-ItemProperty -Path $p -ErrorAction SilentlyContinue
    foreach ($n in @('Disabled', 'DontShowUI', 'LoggingDisabled', 'DisableArchive', 'ForceQueue')) { if ($v -and $null -ne $v.$n) { $why += ($p.Split(':')[0] + ' ' + ($p -replace '^.*\\SOFTWARE\\', '') + ' ' + $n + '=' + $v.$n) } }
  }
  $state = (Get-Service -Name WerSvc -ErrorAction SilentlyContinue).Status
  Say ('    WER: dump type 0 + custom flags 0x1365, at most 5; WerSvc now ' + $(if ($state) { $state } else { 'absent' }) + '; other WER switches: ' + $(if ($why.Count) { $why -join '; ' } else { 'none set' }))
  # lane crash-capture: the global LocalDumps key (the defaults every app's own key falls back to); names only, no paths
  $glob = @()
  foreach ($hive in @('HKLM:', 'HKCU:')) {
    $g = Get-ItemProperty -Path ($hive + '\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps') -ErrorAction SilentlyContinue
    if ($null -eq $g) { $glob += ($hive.TrimEnd(':') + ' none'); continue }
    $vals = @(foreach ($n in @('DumpFolder', 'DumpType', 'DumpCount', 'CustomDumpFlags')) { if ($null -ne $g.$n) { $n + '=' + $(if ($n -eq 'DumpFolder') { 'set' } else { $g.$n }) } })
    $glob += ($hive.TrimEnd(':') + ' ' + $(if ($vals.Count) { $vals -join ',' } else { 'key, no values' }))
  }
  Say ('    WER: global LocalDumps key: ' + ($glob -join '; '))
  # lane crash-capture: this pwsh's own error mode (SEM_NOGPFAULTERRORBOX is inherited by every process it starts unless
  # CREATE_DEFAULT_ERROR_MODE); the test host's and each probe's are printed after the stage (crash-events.ps1)
  try {
    ErrMode-Type
    $m = [MantleCi.ErrMode]::GetErrorMode()
    Say ('    WER: ci.ps1 (pwsh pid ' + $PID + ') error mode 0x' + $m.ToString('X4') + ' (NOGPFAULTERRORBOX ' + $(if ($m -band 2) { 'set' } else { 'clear' }) + ')')
  } catch { Say ('    WER: ci.ps1 error mode unreadable (' + $_.Exception.Message + ')') }
  return $made
}
function Wer-Dumps-Off($keys) {
  foreach ($k in @($keys)) { if ($k) { Remove-Item -Path $k -Recurse -Force -ErrorAction SilentlyContinue } }
}
function ErrMode-Type {
  if (-not ('MantleCi.ErrMode' -as [type])) {
    Add-Type -Namespace MantleCi -Name ErrMode -MemberDefinition ('[System.Runtime.InteropServices.DllImport("kernel32.dll")] public static extern uint GetErrorMode();' +
      '[System.Runtime.InteropServices.DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);')
  }
}
# lane crash-capture (EM t_2b1ccc): run g_3c2378 read error mode 0x0003 in this pwsh, the test host and both probes:
# SEM_NOGPFAULTERRORBOX (0x0002) comes from above ci.ps1 and makes Windows skip WER for every process the stage starts,
# so no crash left a dump or an event 1000. On a CI runner only (as Wer-Dumps-On), clear just that bit for the ui
# stage (every process it starts inherits the mode; the other bits are kept) and put the old mode back in its finally.
# Returns the old mode, or $null when nothing was changed. DontShowUI=1 is set in both hives there, so no dialog waits.
function Wer-ErrorMode-On {
  if ($env:GITHUB_ACTIONS -ne 'true') { return $null }
  try {
    ErrMode-Type
    $old = [MantleCi.ErrMode]::GetErrorMode()
    if (-not ($old -band 2)) { Say ('    WER: error mode 0x' + $old.ToString('X4') + ' (NOGPFAULTERRORBOX already clear) for this stage'); return $null }
    [void][MantleCi.ErrMode]::SetErrorMode([uint32]($old - 2))
    $now = [MantleCi.ErrMode]::GetErrorMode()
    Say ('    WER: error mode 0x' + $old.ToString('X4') + ' -> 0x' + $now.ToString('X4') + ' for this stage')
    return $old
  } catch { Say ('    WER: error mode not changed (' + $_.Exception.Message + ')'); return $null }
}
function Wer-ErrorMode-Off($old) {
  if ($null -eq $old) { return }
  try { [void][MantleCi.ErrMode]::SetErrorMode([uint32]$old); Say ('    WER: error mode back to 0x' + ([MantleCi.ErrMode]::GetErrorMode()).ToString('X4')) }
  catch { Say ('    WER: error mode not put back (' + $_.Exception.Message + ')') }
}

# ---------------------------------------------------------------------------------------------- the optional stages
function Stage-ui {
  $proj = @(Get-ChildItem -Path (Join-Path $native 'tests\Mantle.UiTests') -Filter *.csproj -ErrorAction SilentlyContinue)
  if ($proj.Count -eq 0) { return 'skipped (no tests/Mantle.UiTests/*.csproj)' }
  if (-not (Test-Path $exe)) { return 'FAILED (the published exe is missing; the build stage makes it)' }
  $dir = Join-Path $Out 'ui'
  New-Item -ItemType Directory -Force -Path $dir | Out-Null
  # an earlier run's probes are not this run's
  Remove-Item -Force -ErrorAction SilentlyContinue -LiteralPath (Join-Path $dir 'crash-probe-pid.txt'), (Join-Path $dir 'crash-probe-av-pid.txt'), (Join-Path $dir 'crash-probe-modes.txt')
  $env:MANTLE_NATIVE_EXE = $exe; $env:MANTLE_TEST_VISIBLE = '1'
  if ($UiRepeat -gt 1) { return (Stage-ui-repeat $proj[0].FullName $dir) }
  # lane quit-capture (EM t_21d774): a MantleNative.exe that dies during the ui stage leaves a WER minidump in
  # logs\dumps (the artifacts take native/out/logs/**). CI runner only (GITHUB_ACTIONS), for this stage only: the keys
  # are removed again in the finally. Never on a person's PC.
  $werKeys = Wer-Dumps-On (Join-Path $logs 'dumps')
  $oldErrMode = Wer-ErrorMode-On
  $uiStart = Get-Date
  if ($QuitCycles -gt 0) { $env:MANTLE_QUIT_CYCLES = [string]$QuitCycles; Say ('    QUIT-RATE: QuitExitTests run ' + $QuitCycles + ' cycle(s) per test (MANTLE_QUIT_CYCLES)') }
  try {
    $code = Run 'ui' 'dotnet' (@('test', $proj[0].FullName, '-c', 'Release', '-nologo', '--logger', 'trx;LogFileName=ui.trx', '--results-directory', $dir) + $uiLogger + $(if ($UiFilter) { @('--filter', $UiFilter) } else { @() })) -Show $uiLines
    $t = Trx (Join-Path $dir 'ui.trx')
    Say-Tests $t
  } finally { $env:MANTLE_TEST_VISIBLE = $null; $env:MANTLE_QUIT_CYCLES = $null; Wer-Dumps-Off $werKeys; Wer-ErrorMode-Off $oldErrMode }
  # lane quit-stowed (EM t_65616e): what Windows Error Reporting saw of MantleNative.exe during this stage (events 1000
  # and 1001, dumps, the crash probe's pid) and, when a debugger is on the runner, each dump's stowed error and stack
  # lane crash-capture (EM t_750085): plus the av probe's pid, the error modes down the chain, and with -RequireDump one
  # "CRASH-CAPTURE: ok|FAILED|not checked" line that this stage turns into its result
  $ce = @(& "$PSScriptRoot\crash-events.ps1" -Since $uiStart -Dumps (Join-Path $logs 'dumps') -ProbePidFile (Join-Path $dir 'crash-probe-pid.txt') -AvProbePidFile (Join-Path $dir 'crash-probe-av-pid.txt') -ModesFile (Join-Path $dir 'crash-probe-modes.txt') -ExeDir (Split-Path -Parent $exe) -RequireDump:$RequireDump -Filtered:([bool]$UiFilter))
  $ce | ForEach-Object { Say ('    ' + (Short $_)) }
  $capture = @($ce | Where-Object { ([string]$_).StartsWith('CRASH-CAPTURE: ') }) | Select-Object -Last 1
  if ($null -eq $t) { return "FAILED (no test results; dotnet test exit $code)" }
  if ($t.Total -eq 0) { return 'FAILED (no test ran' + $(if ($UiFilter) { ': the filter picks none' } else { '' }) + ')' }
  # lane quit-exit: every app run the tests shut down must also have ended its app loop by itself (the tests copied the
  # app logs to logs\ui-app at their assembly cleanup); a literal script path, as every script this file runs
  $qe = @(& "$PSScriptRoot\quit-exit-check.ps1" -Logs (Join-Path $logs 'ui-app') -Dumps (Join-Path $logs 'dumps'))
  $qeCode = $LASTEXITCODE
  $qe | ForEach-Object { Say ('    ' + (Short $_)) }
  # lane taskmgr-fallback: does Windows' Task Manager's {FOLDERID_System}\Taskmgr.exe Apps-folder id resolve on this
  # runner? Parsed, never launched; one log line, never a failure (the probe always exits 0)
  @(& "$PSScriptRoot\taskmgr-appsfolder-probe.ps1") | ForEach-Object { Say ('    ' + (Short $_)) }
  $qeLast = if ($qe.Count) { [string]$qe[-1] } else { 'QUIT-EXIT: no output' }
  # lane flake-explain (step 2): the count of the Inconclusive tests (Say-Tests named them) is APPENDED at the end of
  # the result (never inserted); an Inconclusive does not turn the stage red
  $incN = "; $($t.Inconclusive) inconclusive"
  if ($t.Failed -gt 0 -or $code -ne 0) { return "FAILED ($($t.Failed) of $($t.Total) failed: $(($t.Names | Select-Object -First 6) -join ', '); $qeLast$incN)" }
  if ($qeCode -ne 0) { return "FAILED ($($t.Passed) of $($t.Total) passed, but $qeLast$incN)" }
  if ($RequireDump) {
    if (-not $capture) { $capture = 'CRASH-CAPTURE: FAILED (crash-events.ps1 printed no CRASH-CAPTURE line)' }
    if (([string]$capture) -notmatch '^CRASH-CAPTURE: (ok|not checked)') { return "FAILED ($($t.Passed) of $($t.Total) passed, but $capture; $qeLast$incN)" }
    return "ok ($($t.Passed) of $($t.Total) passed; $capture; $qeLast$incN)"
  }
  return "ok ($($t.Passed) of $($t.Total) passed; $qeLast$incN)"
}

# lane flake-explain (CEO option (a), EM t_7d3371): -UiRepeat <n>, the ui stage's tests n times in one stage. A pass is
# judged as the single run is (no failed test, dotnet test exit 0, QUIT-EXIT ok, and with -RequireDump its own
# CRASH-CAPTURE ok, checked from the pass's own start), and the stage passes only if every pass does. Each pass keeps
# its trx (ui\ui-pass-NN.trx, copied to logs\ui-passes\ for the artifacts) and its log (logs\ui-pass-NN.log). The
# crash check reads dump stacks (cdb) only for a failed pass and the last one, so n passes do not re-read old dumps
# n times. QUIT-EXIT scans logs\ui-app, which keeps every pass's app logs, so an earlier pass's bad quit fails each
# later pass too (it was already failed). Same WER and error-mode set-up as the single run, for the whole loop.
function Stage-ui-repeat([string]$projFile, [string]$dir) {
  $passDir = Join-Path $logs 'ui-passes'
  New-Item -ItemType Directory -Force -Path $passDir | Out-Null
  Say ('    UI-REPEAT: ' + $UiRepeat + ' passes' + $(if ($UiFilter) { ' of the filter ' + $UiFilter } else { ' of every ui test' }))
  $werKeys = Wer-Dumps-On (Join-Path $logs 'dumps')
  $oldErrMode = Wer-ErrorMode-On
  if ($QuitCycles -gt 0) { $env:MANTLE_QUIT_CYCLES = [string]$QuitCycles; Say ('    QUIT-RATE: QuitExitTests run ' + $QuitCycles + ' cycle(s) per test (MANTLE_QUIT_CYCLES)') }
  $good = 0; $badPasses = @(); $counts = @(); $qeWords = @(); $incAll = 0
  try {
    for ($k = 1; $k -le $UiRepeat; $k++) {
      $nn = $k.ToString('00')
      $trxName = 'ui-pass-' + $nn + '.trx'
      $passStart = Get-Date
      $code = Run ('ui-pass-' + $nn) 'dotnet' (@('test', $projFile, '-c', 'Release', '-nologo', '--logger', ('trx;LogFileName=' + $trxName), '--results-directory', $dir) + $uiLogger + $(if ($UiFilter) { @('--filter', $UiFilter) } else { @() })) -Show $uiLines
      $trx = Join-Path $dir $trxName
      if (Test-Path $trx) { Copy-Item $trx (Join-Path $passDir $trxName) -Force; Copy-Item $trx (Join-Path $dir 'ui.trx') -Force }
      $t = Trx $trx
      Say-Tests $t
      $testsBad = ($null -eq $t) -or ($t.Total -eq 0) -or ($t.Failed -gt 0) -or ($code -ne 0)
      $stacks = if ($testsBad -or $k -eq $UiRepeat) { 3 } else { 0 }
      $ce = @(& "$PSScriptRoot\crash-events.ps1" -Since $passStart -Dumps (Join-Path $logs 'dumps') -ProbePidFile (Join-Path $dir 'crash-probe-pid.txt') -AvProbePidFile (Join-Path $dir 'crash-probe-av-pid.txt') -ModesFile (Join-Path $dir 'crash-probe-modes.txt') -ExeDir (Split-Path -Parent $exe) -RequireDump:$RequireDump -Filtered:([bool]$UiFilter) -Stacks $stacks)
      $ce | ForEach-Object { Say ('    ' + (Short $_)) }
      $capture = @($ce | Where-Object { ([string]$_).StartsWith('CRASH-CAPTURE: ') }) | Select-Object -Last 1
      $qe = @(& "$PSScriptRoot\quit-exit-check.ps1" -Logs (Join-Path $logs 'ui-app') -Dumps (Join-Path $logs 'dumps'))
      $qeCode = $LASTEXITCODE
      $qe | Where-Object { -not ([string]$_).StartsWith('QUIT-EXIT: ok') } | ForEach-Object { Say ('    ' + (Short $_)) }
      $qeLast = if ($qe.Count) { [string]$qe[-1] } else { 'QUIT-EXIT: no output' }
      $qeWord = (($qeLast -replace '^QUIT-EXIT: ', '') -split '[ (]')[0]   # ok | skipped | FAILED: said as it is, never rounded to ok
      $qeWords += $qeWord
      $why = @()
      if ($null -eq $t) { $why += "no test results; dotnet test exit $code" }
      elseif ($t.Total -eq 0) { $why += 'no test ran' }
      elseif ($t.Failed -gt 0 -or $code -ne 0) { $why += "$($t.Failed) of $($t.Total) failed: $(($t.Names | Select-Object -First 6) -join ', ')" }
      if ($qeCode -ne 0) { $why += $qeLast }
      if ($RequireDump) {
        if (-not $capture) { $capture = 'CRASH-CAPTURE: FAILED (crash-events.ps1 printed no CRASH-CAPTURE line)' }
        if (([string]$capture) -notmatch '^CRASH-CAPTURE: (ok|not checked)') { $why += [string]$capture }
      }
      # lane flake-explain (step 2): the 4th count, inconclusive, is APPENDED (total/passed/failed/inconclusive)
      $tc = if ($null -eq $t) { 'no trx' } else { "$($t.Total)/$($t.Passed)/$($t.Failed)/$($t.Inconclusive)" }
      if ($null -ne $t) { $incAll += $t.Inconclusive }
      $counts += $tc
      if ($why.Count -eq 0) {
        $good++
        Say ("    UI-PASS $k/${UiRepeat}: ok ($tc total/passed/failed/inconclusive" + $(if ($RequireDump) { '; ' + (([string]$capture) -replace '^CRASH-CAPTURE: (ok|not checked).*$', 'CRASH-CAPTURE $1') } else { '' }) + '; QUIT-EXIT ' + $qeWord + ')')
      } else {
        $badPasses += $k
        Say ("    UI-PASS $k/${UiRepeat}: FAILED ($tc total/passed/failed/inconclusive; " + ($why -join '; ') + ')')
      }
    }
  } finally { $env:MANTLE_TEST_VISIBLE = $null; $env:MANTLE_QUIT_CYCLES = $null; Wer-Dumps-Off $werKeys; Wer-ErrorMode-Off $oldErrMode }
  @(& "$PSScriptRoot\taskmgr-appsfolder-probe.ps1") | ForEach-Object { Say ('    ' + (Short $_)) }
  $sum = "$good of $UiRepeat passes ok; per pass total/passed/failed/inconclusive: " + ($counts -join ', ')
  $incN = "; $incAll inconclusive in all passes"
  if ($badPasses.Count -gt 0) { Say ('    UI-REPEAT: FAILED (' + $sum + '; failed: pass ' + ($badPasses -join ', ') + $incN + ')'); return "FAILED ($sum; failed: pass $($badPasses -join ', ')$incN)" }
  Say ('    UI-REPEAT: ok (' + $sum + $incN + ')')
  $qeSum = @($qeWords | Sort-Object -Unique) -join '/'
  return "ok ($sum" + $(if ($RequireDump) { '; ' + (([string]$capture) -replace '^CRASH-CAPTURE: (ok|not checked).*$', 'CRASH-CAPTURE $1') + ' in every pass' } else { '' }) + '; QUIT-EXIT ' + $qeSum + ' in every pass' + $incN + ')'
}

# bench and parity: each stage calls its script by a literal path (Helm's guard reads what a run runs); Stage-tail
# is the old Stage-script's ending, unchanged
function Stage-bench {
  $script = Join-Path $native 'bench\run-bench.ps1'
  if (-not (Test-Path $script)) { return "skipped (no $(Short $script))" }
  $env:MANTLE_NATIVE_EXE = $exe
  $code = Run 'bench' 'pwsh' @('-NoProfile', '-File', (Join-Path $PSScriptRoot '..\bench\run-bench.ps1'), '-Mode', 'smoke', '-Out', (Join-Path $Out 'bench'))
  return (Stage-tail 'bench' $code)
}
function Stage-parity {
  $script = Join-Path $native 'tools\parity\run-parity.ps1'
  if (-not (Test-Path $script)) { return "skipped (no $(Short $script))" }
  $env:MANTLE_NATIVE_EXE = $exe
  $code = Run 'parity' 'pwsh' @('-NoProfile', '-File', (Join-Path $PSScriptRoot 'parity\run-parity.ps1'), '-Out', (Join-Path $Out 'parity'))
  return (Stage-tail 'parity' $code)
}
function Stage-tail([string]$name, $code) {
  $last = Get-Content (Join-Path $logs "$name.log") -Tail 1
  # parity's per-theme score and known-gap lines, so a known gap is named in the CI log, not only in parity.log
  Select-String -Path (Join-Path $logs "$name.log") -Pattern '^PARITY (bar|known-gap) ' -ErrorAction SilentlyContinue | ForEach-Object { Say ('    ' + (Short $_.Line)) }
  if ($code -ne 0) { return "FAILED (exit $code; $(Short $last))" }
  return "ok ($(Short $last))"
}

# ---------------------------------------------------------------------------------------------- the surface lanes' pairs
# Each stage calls a surface lane's own script (never edited here), prints its score lines, and gates on a FLOOR: the
# number the build must not fall under. The floors sit just under the scores those lanes measured (known gaps they are
# still closing are printed, never failed on); tools/parity/README.md "CI floors" says where each number comes from.
# A floor only moves up, in the same commit as the fix that earns it.
$Floors = [ordered]@{
  'launcher light' = 0.84   # 0.8586, 0.8581 (runs 42786941393, 42789738354; also 0.8581-0.8586 in 4 runs before)
  'launcher dark'  = 0.80   # 0.8175, 0.8170 (same runs); the --test Electron launcher is a framed window (docs/lanes/launcher.md)
  'osd'            = 0.55   # lowest state: vol-dead (unavailable) 0.58, the why line wraps differently (docs/lanes/osd-toasts.md)
  'strip'          = 0.90   # dark 0.9091 / 0.9091, light 0.9258 / 0.9580 (runs 42786941393, 42789738354)
  # qs: content-sized like Electron's .pop, Chromium's line boxes and range look, powermode.js words (lane notes,
  # part 3); the rest is text rasterisation and Chromium's own track colours
  'qs light'       = 0.89   # 0.9094 (run 42805925467; was 0.3872 before part 3)
  'qs dark'        = 0.84   # 0.8636 (same run; was 0.4519)
  'previews light' = 0.92   # 0.9545 / 0.9545 / 0.9418 (runs 42786941393, 42789738354, 42792223889; live DWM pictures)
  'previews dark'  = 0.94   # 0.9746 / 0.9746 / 0.9599 (same runs)
  # notifs (lane native-r7-notif): the notification centre and the tray strip
  'notifs tray'    = 0.73   # light 0.9656, dark 0.7564 (run 43022192453, the tray really captured: lane native-r7-harness; dark 0.7564 in 4 runs)
  'notifs centre'  = 0.66   # light 0.7078 / 0.7078, dark 0.6999 / 0.6998 (runs 43003921718, 43011546830)
}

function Scores([string]$log, [string]$pattern) {
  @(Select-String -Path $log -Pattern $pattern -ErrorAction SilentlyContinue | ForEach-Object {
    [pscustomobject]@{ Tag = $_.Matches[0].Groups[1].Value; Ssim = [double]::Parse($_.Matches[0].Groups[2].Value, [Globalization.CultureInfo]::InvariantCulture); Line = $_.Line }
  })
}

# Lane-Ready is the old Lane-Script's checks: $null (no such script: the stage is skipped), a FAILED string (no exe),
# or $true (go: MANTLE_NATIVE_EXE is set). The stage itself then runs its script by a literal path (Helm's guard reads
# what a run runs), with Run exactly as Lane-Script called it.
function Lane-Ready([string]$rel) {
  $script = Join-Path $native $rel
  if (-not (Test-Path $script)) { return $null }
  if (-not (Test-Path $exe)) { return 'FAILED (the published exe is missing; the build stage makes it)' }
  $env:MANTLE_NATIVE_EXE = $exe
  return $true
}

function Stage-launcher {
  $go = Lane-Ready 'tools\parity\launcher\run-launcher.ps1'
  if ($null -eq $go) { return 'skipped (no tools/parity/launcher/run-launcher.ps1)' }
  if ($go -is [string]) { return $go }
  $code = Run 'launcher' 'pwsh' @('-NoProfile', '-File', (Join-Path $PSScriptRoot 'parity\launcher\run-launcher.ps1'), '-Exe', $exe)
  $log = Join-Path $logs 'launcher.log'
  $rows = Scores $log '^LAUNCHER-PARITY (\w+): ssim=([\d.]+)'
  Select-String -Path $log -Pattern '^LAUNCHER-(PARITY|LATENCY) |^LAUNCHER: |launcher PROBLEM: ' -ErrorAction SilentlyContinue | ForEach-Object { Say ('    ' + (Short $_.Line)) }
  $sum = @(Select-String -Path $log -Pattern '^LAUNCHER: ' -ErrorAction SilentlyContinue | Select-Object -Last 1)
  $bad = @(); $got = @()
  # the script's image verdict first (lane r16-parity-surfaces): a references.psd1 refusal, or (native-golden) "launcher
  # golden pending review: ..."; the behaviour checks below still run and still fail the stage on their own
  $verdict = @(Select-String -Path $log -Pattern '^LAUNCHER-PARITY: FAILED \((.*)\)\s*$' -ErrorAction SilentlyContinue | Select-Object -Last 1)
  if ($verdict.Count) { $bad += (Short $verdict[0].Matches[0].Groups[1].Value) }
  if (-not $sum.Count) { $bad += "no LAUNCHER: line (exit $code)" }
  foreach ($t in 'light', 'dark') {
    $r = @($rows | Where-Object { $_.Tag -eq $t } | Select-Object -Last 1); $f = $Floors["launcher $t"]
    if (-not $r.Count) { if (-not $verdict.Count) { $bad += "$t not scored" } }
    elseif ($r[0].Ssim -lt $f) { $bad += ("{0} ssim {1:N4} under its floor {2}" -f $t, $r[0].Ssim, $f) }
    else { $got += ("{0} {1:N4} >= {2}" -f $t, $r[0].Ssim, $f) }
  }
  # a launcher that does not work is a failure whatever the score; the known gaps (window sizes, the framed Electron) are printed
  $broken = @(Select-String -Path $log -Pattern 'launcher PROBLEM: .*(drew no rows|no launcher window|never stood still|no native exe|did not open|threw)' -ErrorAction SilentlyContinue)
  if ($broken.Count) { $bad += "$($broken.Count) launcher(s) did not work: $((Short $broken[0].Line) -replace '^launcher PROBLEM: ', '')" }
  $known = @(Select-String -Path $log -Pattern 'launcher PROBLEM: ' -ErrorAction SilentlyContinue).Count - $broken.Count
  if ($bad.Count) { return "FAILED ($($bad -join '; '))" }
  return "ok (ssim $($got -join ', '); $known known gap(s) printed above)"
}

function Stage-osd {
  $out = Join-Path $Out 'parity\osd'
  $go = Lane-Ready 'tools\parity\osd-toasts\run-osd-parity.ps1'
  if ($null -eq $go) { return 'skipped (no tools/parity/osd-toasts/run-osd-parity.ps1)' }
  if ($go -is [string]) { return $go }
  $code = Run 'osd' 'pwsh' @('-NoProfile', '-File', (Join-Path $PSScriptRoot 'parity\osd-toasts\run-osd-parity.ps1'), '-Exe', $exe, '-Out', $out)
  $log = Join-Path $logs 'osd.log'
  $rows = Scores $log '^OSD-PARITY (\S+): ssim=([\d.]+)'
  Select-String -Path $log -Pattern '^OSD-PARITY ' -ErrorAction SilentlyContinue | ForEach-Object { Say ('    ' + (Short $_.Line)) }
  $sum = @(Select-String -Path $log -Pattern '^OSD-PARITY summary: (\d+) scored of (\d+)' -ErrorAction SilentlyContinue | Select-Object -Last 1)
  $f = $Floors['osd']
  if (-not $sum.Count) { return "FAILED (no OSD-PARITY summary line; exit $code)" }
  $scored = [int]$sum[0].Matches[0].Groups[1].Value; $of = [int]$sum[0].Matches[0].Groups[2].Value
  $low = @($rows | Sort-Object Ssim | Select-Object -First 1)
  $bad = @()
  if ($scored -lt $of -or $of -eq 0) { $bad += "$scored of $of pairs scored" }
  $under = @($rows | Where-Object { $_.Ssim -lt $f })
  if ($under.Count) { $bad += ("{0} under the floor {1}: {2}" -f $under.Count, $f, (($under | ForEach-Object { "{0} {1:N4}" -f $_.Tag, $_.Ssim }) -join ', ')) }
  if ($bad.Count) { return "FAILED ($($bad -join '; '))" }
  return ("ok ({0} of {1} scored, lowest {2} {3:N4} >= {4})" -f $scored, $of, $low[0].Tag, $low[0].Ssim, $f)
}

function Stage-strip {
  $out = Join-Path $Out 'parity\bar-tasks'
  $go = Lane-Ready 'tools\parity\bar-tasks\run-strip-parity.ps1'
  if ($null -eq $go) { return 'skipped (no tools/parity/bar-tasks/run-strip-parity.ps1)' }
  if ($go -is [string]) { return $go }
  $code = Run 'strip' 'pwsh' @('-NoProfile', '-File', (Join-Path $PSScriptRoot 'parity\bar-tasks\run-strip-parity.ps1'), '-Theme', 'both', '-Out', $out)
  $log = Join-Path $logs 'strip.log'
  $rows = Scores $log '^STRIP-PARITY (\S+): ssim=([\d.]+)'
  Select-String -Path $log -Pattern '^STRIP-PARITY ' -ErrorAction SilentlyContinue | ForEach-Object { Say ('    ' + (Short $_.Line)) }
  $f = $Floors['strip']
  $bad = @()
  # the script's own verdict first: a references.psd1 refusal, or (native-golden) "strip golden pending review: ..."
  $verdict = @(Select-String -Path $log -Pattern '^STRIP-PARITY: FAILED \((.*)\)\s*$' -ErrorAction SilentlyContinue | Select-Object -Last 1)
  if ($verdict.Count) { $bad += (Short $verdict[0].Matches[0].Groups[1].Value) }
  if ($rows.Count -lt 2) { $bad += "$($rows.Count) of 2 strips scored (exit $code)" }
  $under = @($rows | Where-Object { $_.Ssim -lt $f })
  if ($under.Count) { $bad += ("{0} under the floor {1}: {2}" -f $under.Count, $f, (($under | ForEach-Object { "{0} {1:N4}" -f $_.Tag, $_.Ssim }) -join ', ')) }
  if ($bad.Count) { return "FAILED ($($bad -join '; '))" }
  return ("ok (ssim {0}; floor {1})" -f (($rows | ForEach-Object { "{0} {1:N4}" -f $_.Tag, $_.Ssim }) -join ', '), $f)
}

function Stage-qs {
  $out = Join-Path $Out 'parity\qs'
  $go = Lane-Ready 'tools\parity\quick-settings\run-qs-parity.ps1'
  if ($null -eq $go) { return 'skipped (no tools/parity/quick-settings/run-qs-parity.ps1)' }
  if ($go -is [string]) { return $go }
  $code = Run 'qs' 'pwsh' @('-NoProfile', '-File', (Join-Path $PSScriptRoot 'parity\quick-settings\run-qs-parity.ps1'), '-Exe', $exe, '-Out', $out)
  $log = Join-Path $logs 'qs.log'
  $rows = Scores $log '^QS-PARITY qs-(\w+) \(\w+\): ssim=([\d.]+)'
  Select-String -Path $log -Pattern '^QS-PARITY ' -ErrorAction SilentlyContinue | ForEach-Object { Say ('    ' + (Short $_.Line)) }
  # the script's own verdict first (lane r16-parity-surfaces): a references.psd1 refusal, or (native-golden)
  # "qs golden pending review: ...", as the strip stage does; the floors below stay for the golden scores
  $verdict = @(Select-String -Path $log -Pattern '^QS-PARITY: FAILED \((.*)\)\s*$' -ErrorAction SilentlyContinue | Select-Object -Last 1)
  if ($verdict.Count) {
    $vs = @(Select-String -Path $log -Pattern '^QS-PARITY summary: (\d+) scored of (\d+)' -ErrorAction SilentlyContinue | Select-Object -Last 1)
    $n = if ($vs.Count) { "$($vs[0].Matches[0].Groups[1].Value) of $($vs[0].Matches[0].Groups[2].Value) pop-ups scored" } else { 'none scored' }
    return "FAILED ($(Short $verdict[0].Matches[0].Groups[1].Value); $n (exit $code))"
  }
  $sum = @(Select-String -Path $log -Pattern '^QS-PARITY summary: (\d+) scored of (\d+)' -ErrorAction SilentlyContinue | Select-Object -Last 1)
  if (-not $sum.Count) { return "FAILED (no QS-PARITY summary line; exit $code; $(Short (Get-Content $log -Tail 1)))" }
  $bad = @(); $got = @()
  $scored = [int]$sum[0].Matches[0].Groups[1].Value; $of = [int]$sum[0].Matches[0].Groups[2].Value
  if ($scored -lt 2 -or $of -ne 2) { $bad += "$scored of $of pop-ups scored" }
  foreach ($t in 'light', 'dark') {
    $r = @($rows | Where-Object { $_.Tag -eq $t } | Select-Object -Last 1); $f = $Floors["qs $t"]
    if (-not $r.Count) { $bad += "$t not scored" }
    elseif ($r[0].Ssim -lt $f) { $bad += ("{0} ssim {1:N4} under its floor {2}" -f $t, $r[0].Ssim, $f) }
    else { $got += ("{0} {1:N4} >= {2}" -f $t, $r[0].Ssim, $f) }
  }
  if ($code -ne 0) { $bad += "exit $code" }
  if ($bad.Count) { return "FAILED ($($bad -join '; '))" }
  return "ok ($scored of $of scored, ssim $($got -join ', '))"
}

function Stage-previews {
  $out = Join-Path $Out 'parity\previews'
  $go = Lane-Ready 'tools\parity\bar-tasks\run-preview-parity.ps1'
  if ($null -eq $go) { return 'skipped (no tools/parity/bar-tasks/run-preview-parity.ps1)' }
  if ($go -is [string]) { return $go }
  $code = Run 'previews' 'pwsh' @('-NoProfile', '-File', (Join-Path $PSScriptRoot 'parity\bar-tasks\run-preview-parity.ps1'), '-Exe', $exe, '-Theme', 'both', '-Out', $out)
  $log = Join-Path $logs 'previews.log'
  $rows = Scores $log '^PREVIEW-PARITY (\w+): ssim ([\d.]+)'
  Select-String -Path $log -Pattern '^PREVIEW-PARITY ' -ErrorAction SilentlyContinue | ForEach-Object { Say ('    ' + (Short $_.Line)) }
  $bad = @(); $got = @()
  foreach ($t in 'light', 'dark') {
    $r = @($rows | Where-Object { $_.Tag -eq $t } | Select-Object -Last 1); $f = $Floors["previews $t"]
    if (-not $r.Count) { $bad += "$t not scored" }
    elseif ($r[0].Ssim -lt $f) { $bad += ("{0} ssim {1:N4} under its floor {2}" -f $t, $r[0].Ssim, $f) }
    else { $got += ("{0} {1:N4} >= {2}" -f $t, $r[0].Ssim, $f) }
  }
  $fail = @(Select-String -Path $log -Pattern '^PREVIEW-PARITY: FAILED (.*)' -ErrorAction SilentlyContinue | Select-Object -Last 1)
  if ($fail.Count) { $bad += (Short $fail[0].Matches[0].Groups[1].Value) }
  elseif ($code -ne 0) { $bad += "exit $code" }
  if ($bad.Count) { return "FAILED ($($bad -join '; '))" }
  return "ok (ssim $($got -join ', '))"
}

# ---- stage notifs (lane native-r7-notif): the notification centre and the tray strip, light and dark
function Stage-notifs {
  $out = Join-Path $Out 'parity\notifs'
  $go = Lane-Ready 'tools\parity\notifications\run-notifs-parity.ps1'
  if ($null -eq $go) { return 'skipped (no tools/parity/notifications/run-notifs-parity.ps1)' }
  if ($go -is [string]) { return $go }
  $code = Run 'notifs' 'pwsh' @('-NoProfile', '-File', (Join-Path $PSScriptRoot 'parity\notifications\run-notifs-parity.ps1'), '-Exe', $exe, '-Out', $out)
  $log = Join-Path $logs 'notifs.log'
  $rows = Scores $log '^NOTIFS-PARITY (\w+-\w+): ssim=([\d.]+)'
  Select-String -Path $log -Pattern '^NOTIFS-PARITY ' -ErrorAction SilentlyContinue | ForEach-Object { Say ('    ' + (Short $_.Line)) }
  $sum = @(Select-String -Path $log -Pattern '^NOTIFS-PARITY summary: (\d+) scored of (\d+)' -ErrorAction SilentlyContinue | Select-Object -Last 1)
  if (-not $sum.Count) { return "FAILED (no NOTIFS-PARITY summary line; exit $code; $(Short (Get-Content $log -Tail 1)))" }
  $bad = @(); $got = @()
  $scored = [int]$sum[0].Matches[0].Groups[1].Value; $of = [int]$sum[0].Matches[0].Groups[2].Value
  if ($scored -lt 4 -or $of -ne 4) { $bad += "$scored of $of scored" }
  foreach ($part in 'tray', 'centre') {
    foreach ($t in 'light', 'dark') {
      $r = @($rows | Where-Object { $_.Tag -eq "$part-$t" } | Select-Object -Last 1); $f = $Floors["notifs $part"]
      if (-not $r.Count) { $bad += "$part-$t not scored" }
      elseif ($r[0].Ssim -lt $f) { $bad += ("{0}-{1} ssim {2:N4} under its floor {3}" -f $part, $t, $r[0].Ssim, $f) }
      else { $got += ("{0}-{1} {2:N4} >= {3}" -f $part, $t, $r[0].Ssim, $f) }
    }
  }
  if ($code -ne 0) { $bad += "exit $code" }
  if ($bad.Count) { return "FAILED ($($bad -join '; '))" }
  return "ok ($scored of $of scored, ssim $($got -join ', '))"
}
# ---- end stage notifs

function Stage-sidecar {
  $proj = @(Get-ChildItem -Path (Join-Path $native 'src\Mantle.Sidecar') -Filter *.csproj -ErrorAction SilentlyContinue)
  if ($proj.Count -eq 0) { return 'skipped (no src/Mantle.Sidecar/*.csproj)' }
  # The sidecar lane's own check: the 3 build variants of the linked sidecar + its in-process tests,
  # ending with one SIDECAR-LINK line (output in <Out>/sidecar). Plain build if the script is gone.
  $check = Join-Path $native 'src\Mantle.Sidecar\check.ps1'
  if (Test-Path $check) {
    $began = Get-Date
    $code = Run 'sidecar' 'pwsh' @('-NoProfile', '-File', (Join-Path $PSScriptRoot '..\src\Mantle.Sidecar\check.ps1'))
    $last = Get-Content (Join-Path $logs 'sidecar.log') -Tail 1
    # check.ps1 always writes under native\out\sidecar, whatever -Out says; only this run's results
    Get-ChildItem (Join-Path $native 'out\sidecar') -Recurse -Filter '*.trx' -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -ge $began } |
      ForEach-Object { Say-Failed (Trx $_.FullName) }
    if ($code -ne 0) { return "FAILED (exit $code; $(Short $last))" }
    return "ok ($(Short $last))"
  }
  $code = Run 'sidecar' 'dotnet' @('build', $proj[0].FullName, '-c', 'Release', '-nologo', '-clp:Summary;ErrorsOnly')
  if ($code -ne 0) { return "FAILED (dotnet build of $($proj[0].Name), exit $code)" }
  return "ok ($($proj[0].Name) built)"
}

# ---- lane native-r7-calendar: stage cal, the clock's calendar flyout (tools/parity/calendar/run-cal-parity.ps1, Electron's
# ?gcal=events page vs native at one frozen instant, light and dark), gated on "CAL-PARITY summary: 2 scored of 2" and
# these floors (a little under what it reached; docs/lanes/calendar.md says what the rest of the difference is)
$CalFloors = @{ 'light' = 0.57; 'dark' = 0.55 }   # 0.5947 / 0.5793 (run 43001365502); the gap: the native pop-up is 4 px wider and 12-13 px taller (268x520 vs 264x507), so the bottom-aligned crops drift (docs/lanes/calendar.md)
function Stage-cal {
  $out = Join-Path $Out 'parity\cal'
  $go = Lane-Ready 'tools\parity\calendar\run-cal-parity.ps1'
  if ($null -eq $go) { return 'skipped (no tools/parity/calendar/run-cal-parity.ps1)' }
  if ($go -is [string]) { return $go }
  $code = Run 'cal' 'pwsh' @('-NoProfile', '-File', (Join-Path $PSScriptRoot 'parity\calendar\run-cal-parity.ps1'), '-Exe', $exe, '-Out', $out)
  $log = Join-Path $logs 'cal.log'
  $rows = Scores $log '^CAL-PARITY cal-(\w+): ssim=([\d.]+)'
  Select-String -Path $log -Pattern '^CAL-PARITY ' -ErrorAction SilentlyContinue | ForEach-Object { Say ('    ' + (Short $_.Line)) }
  $sum = @(Select-String -Path $log -Pattern '^CAL-PARITY summary: (\d+) scored of (\d+)' -ErrorAction SilentlyContinue | Select-Object -Last 1)
  if (-not $sum.Count) { return "FAILED (no CAL-PARITY summary line; exit $code; $(Short (Get-Content $log -Tail 1)))" }
  $bad = @(); $got = @()
  $scored = [int]$sum[0].Matches[0].Groups[1].Value; $of = [int]$sum[0].Matches[0].Groups[2].Value
  if ($scored -lt 2 -or $of -ne 2) { $bad += "$scored of $of calendars scored" }
  foreach ($t in 'light', 'dark') {
    $r = @($rows | Where-Object { $_.Tag -eq $t } | Select-Object -Last 1); $f = $CalFloors[$t]
    if (-not $r.Count) { $bad += "$t not scored" }
    elseif ($r[0].Ssim -lt $f) { $bad += ("{0} ssim {1:N4} under its floor {2}" -f $t, $r[0].Ssim, $f) }
    else { $got += ("{0} {1:N4} >= {2}" -f $t, $r[0].Ssim, $f) }
  }
  if ($code -ne 0) { $bad += "exit $code" }
  if ($bad.Count) { return "FAILED ($($bad -join '; '))" }
  return "ok ($scored of $of scored, ssim $($got -join ', '))"
}
# ---- end lane native-r7-calendar
# ---- stage media (lane native-r7-media): the now-playing card pair, Electron vs native, light and dark
# (tools/parity/media/run-media-parity.ps1). Floors a little under the lowest ssim seen; they only move up.
$Floors['media light'] = 0.74   # 0.7717 (run 43014608940, after the text sizes matched bar.css; 0.5596 before)
$Floors['media dark']  = 0.69   # 0.7190 (same run; 0.6158 before)
function Stage-media {
  $out = Join-Path $Out 'parity\media'
  $go = Lane-Ready 'tools\parity\media\run-media-parity.ps1'
  if ($null -eq $go) { return 'skipped (no tools/parity/media/run-media-parity.ps1)' }
  if ($go -is [string]) { return $go }
  $code = Run 'media' 'pwsh' @('-NoProfile', '-File', (Join-Path $PSScriptRoot 'parity\media\run-media-parity.ps1'), '-Exe', $exe, '-Out', $out)
  $log = Join-Path $logs 'media.log'
  $rows = Scores $log '^MEDIA-PARITY media-(\w+): ssim=([\d.]+)'
  Select-String -Path $log -Pattern '^MEDIA-PARITY ' -ErrorAction SilentlyContinue | ForEach-Object { Say ('    ' + (Short $_.Line)) }
  $sum = @(Select-String -Path $log -Pattern '^MEDIA-PARITY summary: (\d+) scored of (\d+)' -ErrorAction SilentlyContinue | Select-Object -Last 1)
  if (-not $sum.Count) { return "FAILED (no MEDIA-PARITY summary line; exit $code; $(Short (Get-Content $log -Tail 1)))" }
  $bad = @(); $got = @()
  $scored = [int]$sum[0].Matches[0].Groups[1].Value; $of = [int]$sum[0].Matches[0].Groups[2].Value
  if ($scored -lt 2 -or $of -ne 2) { $bad += "$scored of $of pairs scored" }
  foreach ($t in 'light', 'dark') {
    $k = 'media'
    $r = @($rows | Where-Object { $_.Tag -eq $t } | Select-Object -Last 1); $f = $Floors["$k $t"]
    if (-not $r.Count) { $bad += "$k $t not scored" }
    elseif ($r[0].Ssim -lt $f) { $bad += ("{0} {1} ssim {2:N4} under its floor {3}" -f $k, $t, $r[0].Ssim, $f) }
    else { $got += ("{0} {1} {2:N4} >= {3}" -f $k, $t, $r[0].Ssim, $f) }
  }
  if ($code -ne 0) { $bad += "exit $code" }
  if ($bad.Count) { return "FAILED ($($bad -join '; '))" }
  return "ok ($scored of $of scored, ssim $($got -join ', '))"
}
# ---- end stage media
# lane native-r7-topbar: stage topbar (the top bar strip's pairs, light and dark at 100 % and 150 %), its floors with it
$Floors['topbar light'] = 0.59   # run 43030945612 (5ef12f86): light 0.6139 at 100 %, 0.6337 at 150 %
$Floors['topbar dark']  = 0.67   # run 43030945612 (5ef12f86): dark 0.7344 at 100 %, 0.6989 at 150 %
function Stage-topbar {
  $out = Join-Path $Out 'parity\topbar'
  $go = Lane-Ready 'tools\parity\topbar\run-topbar-parity.ps1'
  if ($null -eq $go) { return 'skipped (no tools/parity/topbar/run-topbar-parity.ps1)' }
  if ($go -is [string]) { return $go }
  $code = Run 'topbar' 'pwsh' @('-NoProfile', '-File', (Join-Path $PSScriptRoot 'parity\topbar\run-topbar-parity.ps1'), '-Exe', $exe, '-Out', $out)
  $log = Join-Path $logs 'topbar.log'
  $rows = Scores $log '^TOPBAR-PARITY (\w+)-\d+: ssim=([\d.]+)'
  Select-String -Path $log -Pattern '^TOPBAR-PARITY ' -ErrorAction SilentlyContinue | ForEach-Object { Say ('    ' + (Short $_.Line)) }
  $sum = @(Select-String -Path $log -Pattern '^TOPBAR-PARITY summary: (\d+) scored of (\d+)' -ErrorAction SilentlyContinue | Select-Object -Last 1)
  if (-not $sum.Count) { return "FAILED (no TOPBAR-PARITY summary line; exit $code; $(Short (Get-Content $log -Tail 1)))" }
  $bad = @(); $got = @()
  $scored = [int]$sum[0].Matches[0].Groups[1].Value; $of = [int]$sum[0].Matches[0].Groups[2].Value
  if ($scored -lt 4 -or $of -ne 4) { $bad += "$scored of $of strips scored" }
  foreach ($t in 'light', 'dark') {
    $r = @($rows | Where-Object { $_.Tag -eq $t }); $f = $Floors["topbar $t"]
    if (-not $r.Count) { $bad += "$t not scored"; continue }
    $lo = ($r | Measure-Object -Property Ssim -Minimum).Minimum
    if ($lo -lt $f) { $bad += ("{0} lowest ssim {1:N4} under its floor {2}" -f $t, $lo, $f) } else { $got += ("{0} {1:N4} >= {2}" -f $t, $lo, $f) }
  }
  if ($code -ne 0) { $bad += "exit $code" }
  if ($bad.Count) { return "FAILED ($($bad -join '; '))" }
  return "ok ($scored of $of scored, lowest ssim $($got -join ', '))"
}

# ---- lane native-r7-desktop-2: stage desktop, the desktop layer's System widget, Needs attention strip and right-click
# menu (tools/parity/desktop/run-desk-parity.ps1, Electron's ui/desktop page over a fake bridge vs native, one fixture,
# light and dark), gated on "DESK-PARITY summary: 6 scored of 6" and these floors (a little under what it reached;
# docs/lanes/desktop.md says what the rest of the difference is)
$DeskFloors = @{ 'light-stats' = 0.83; 'light-strip' = 0.60; 'light-menu' = 0.93; 'dark-stats' = 0.81; 'dark-strip' = 0.65; 'dark-menu' = 0.92 }   # 0.8572 / 0.6240 / 0.9526 / 0.8346 / 0.6796 / 0.9496 (run 43042794903, lane native-r7-desktop-3: pane heights as Electron's, the menu's Bahnschrift, padding and shadow); was 0.7171 / 0.5438 / 0.7285 / 0.7136 / 0.4635 / 0.7055 (run 43025045944)
function Stage-desktop {
  $out = Join-Path $Out 'parity\desk'
  $go = Lane-Ready 'tools\parity\desktop\run-desk-parity.ps1'
  if ($null -eq $go) { return 'skipped (no tools/parity/desktop/run-desk-parity.ps1)' }
  if ($go -is [string]) { return $go }
  $code = Run 'desktop' 'pwsh' @('-NoProfile', '-File', (Join-Path $PSScriptRoot 'parity\desktop\run-desk-parity.ps1'), '-Exe', $exe, '-Out', $out)
  $log = Join-Path $logs 'desktop.log'
  $rows = Scores $log '^DESK-PARITY desk-([\w-]+): ssim=([\d.]+)'
  Select-String -Path $log -Pattern '^DESK-PARITY ' -ErrorAction SilentlyContinue | ForEach-Object { Say ('    ' + (Short $_.Line)) }
  $sum = @(Select-String -Path $log -Pattern '^DESK-PARITY summary: (\d+) scored of (\d+)' -ErrorAction SilentlyContinue | Select-Object -Last 1)
  if (-not $sum.Count) { return "FAILED (no DESK-PARITY summary line; exit $code; $(Short (Get-Content $log -Tail 1)))" }
  $bad = @(); $got = @()
  $scored = [int]$sum[0].Matches[0].Groups[1].Value; $of = [int]$sum[0].Matches[0].Groups[2].Value
  if ($scored -lt 6 -or $of -ne 6) { $bad += "$scored of $of desktop shots scored" }
  foreach ($t in @($DeskFloors.Keys | Sort-Object)) {
    $r = @($rows | Where-Object { $_.Tag -eq $t } | Select-Object -Last 1); $f = $DeskFloors[$t]
    if (-not $r.Count) { $bad += "$t not scored" }
    elseif ($r[0].Ssim -lt $f) { $bad += ("{0} ssim {1:N4} under its floor {2}" -f $t, $r[0].Ssim, $f) }
    else { $got += ("{0} {1:N4} >= {2}" -f $t, $r[0].Ssim, $f) }
  }
  if ($code -ne 0) { $bad += "exit $code" }
  if ($bad.Count) { return "FAILED ($($bad -join '; '))" }
  return "ok ($scored of $of scored, ssim $($got -join ', '))"
}
# ---- end lane native-r7-desktop-2

# ---------------------------------------------------------------------------------------------- switch (lane r16-trial)
# The early trial's way in and out, proven on the runner: tools/trial/prove-switch.ps1 (runner only; it refuses
# elsewhere) registers a stand-in "Mantle" logon task, runs switch-to-native.ps1 -StartNative against the published
# exe (Electron is the repo clone the parity stages use), then switch-back.ps1 -StartElectron, and checks the tasks,
# the processes, restore-windows' "verified:" line, the one-shell lock and Electron's lockfile.
function Stage-switch {
  if (-not $onRunner) { return 'skipped (runner only: it changes logon tasks and starts native --live)' }
  if (-not (Test-Path $exe)) { return 'FAILED (the published exe is missing; the build stage makes it)' }
  $log = Join-Path $logs 'switch.log'
  $zipFile = Join-Path $Out 'bin\MantleNative-win-x64.zip'
  $zipArg = @(); if (Test-Path $zipFile) { $zipArg = @('-Zip', $zipFile) }   # built with -Zip: prove the unpacked zip
  & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'trial\prove-switch.ps1') -Exe $exe -Repo $repo -Out (Join-Path $Out 'switch') @zipArg *> $log
  $code = $LASTEXITCODE
  Get-Content $log | Where-Object { $_ -match '^(SWITCH:|  (ok|FAIL|note) )' } | ForEach-Object { Say ('  ' + (Short $_)) }
  $line = (Get-Content $log | Where-Object { $_ -like 'SWITCH: *' } | Select-Object -Last 1)
  if (-not $line) { return "FAILED (exit $code; no SWITCH line, see logs/switch.log)" }
  if ($code -ne 0 -or $line -notlike 'SWITCH: ok*') { return "FAILED (exit $code; $(Short $line))" }
  return "ok ($(Short $line))"
}

# ---------------------------------------------------------------------------------------------- opens (lane n-speed)
# Open times. The copies' own logs and the opens' lines go to the logs folder whatever the stage's end (a cloud run saves
# only that folder); "log| " lines are the end of a copy's log, printed when it brought no open at all.
function Stage-opens {
  $env:MANTLE_NATIVE_EXE = $exe
  $dir = Join-Path $Out 'opens'
  try {
    $code = Run 'opens' 'pwsh' @('-NoProfile', '-File', (Join-Path $PSScriptRoot 'opens.ps1'), '-Out', $dir)
    Select-String -Path (Join-Path $logs 'opens.log') -Pattern '^(OPENS |log\| )' | ForEach-Object { Say ('    ' + (Short $_.Line)) }
    return (Stage-tail 'opens' $code)
  } finally {
    foreach ($f in @(Get-ChildItem -Path (Join-Path $dir 'app-*.log') -File -ErrorAction SilentlyContinue)) { Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $logs ('opens-' + $f.Name)) -Force }
    $lines = Join-Path $dir 'opens.txt'
    if (Test-Path -LiteralPath $lines) { Copy-Item -LiteralPath $lines -Destination (Join-Path $logs 'opens.txt') -Force }
  }
}

# ---------------------------------------------------------------------------------------------- the runner desktop
# Before each GUI stage the desktop is put back (desk.ps1 -Reset); a watcher logs taskbar attention requests
# and taskbar moves for the whole run, summarized per stage. Runner only (desk.ps1 refuses elsewhere).
$guiStages = @('smoke', 'ui', 'bench', 'parity', 'launcher', 'osd', 'strip', 'qs', 'previews', 'cal', 'notifs', 'media', 'topbar', 'desktop', 'switch', 'opens')
$deskPs = Join-Path $PSScriptRoot 'desk\desk.ps1'
$onRunner = [bool]($env:CI -or $env:GITHUB_ACTIONS)
$watchLog = Join-Path $Out 'desk-watch.log'
$watcher = $null
function Desk-Reset([string]$tag) {
  if (-not $onRunner -or -not (Test-Path $deskPs)) { return }
  $lines = @(& pwsh -NoProfile -File (Join-Path $PSScriptRoot 'desk\desk.ps1') -Reset -Tag $tag 2>&1 | ForEach-Object { "$_" })
  $lines | ForEach-Object { Say ('  ' + (Short $_)) }
}
function Desk-During([string]$tag, [int]$from) {
  if (-not $watcher -or -not (Test-Path $watchLog)) { return }
  $new = @(Get-Content $watchLog | Select-Object -Skip $from)
  $flash = @($new | Where-Object { $_ -match ' FLASH ' })
  $shown = @($new | Where-Object { $_ -match ' taskbar shown ' })
  $last = @($new | Where-Object { $_ -match ' taskbar (shown|hidden)' } | Select-Object -Last 1)
  $who = @($flash | ForEach-Object { ($_ -replace '^\S+ FLASH ', '') -replace " \d+ '", " '" } | Group-Object | ForEach-Object { "$($_.Name) x$($_.Count)" })
  Say ("  DESK $tag during: taskbar shown $($shown.Count)x" + $(if ($last) { ", ends $((($last[0] -split ' ')[2]).TrimEnd(';'))" } else { '' }) +
    "; $($flash.Count) attention request(s)" + $(if ($who.Count) { ': ' + ($who -join '; ') } else { '' }))
  foreach ($l in @($new | Where-Object { $_ -match ' (FLASH|taskbar shown) ' } | Select-Object -First 6)) { Say ('    ' + (Short $l)) }
}

# ---------------------------------------------------------------------------------------------- run
Say "native-ci: stages $($Stages -join ', '); build mode $BuildMode; out $(Short $Out)"
if ($onRunner -and (Test-Path $deskPs) -and @($Stages | Where-Object { $guiStages -contains $_ }).Count) {
  Remove-Item -Force -ErrorAction SilentlyContinue $watchLog
  $watcher = Start-Process pwsh -ArgumentList '-NoProfile', '-File', (Join-Path $PSScriptRoot 'desk\desk.ps1'), '-Watch', '-Log', $watchLog -PassThru -WindowStyle Hidden
}
$dotnetVer = (& dotnet --version 2>$null)
Say "native-ci: dotnet SDK (from native/) $(Push-Location $native; & dotnet --version 2>$null; Pop-Location) ; default $dotnetVer"
foreach ($s in $Stages) {
  $t0 = Get-Date
  Say "STAGE ${s}: running"
  $gui = $guiStages -contains $s
  if ($gui) { Desk-Reset $s }
  $watchFrom = if ($watcher -and (Test-Path $watchLog)) { @(Get-Content $watchLog).Count } else { 0 }
  try {
    $r = switch ($s) {
      'build'   { Stage-build }
      'unit'    { Stage-unit }
      'smoke'   { Stage-smoke }
      'ui'      { Stage-ui }
      'bench'   { Stage-bench }
      'parity'  { Stage-parity }
      'launcher' { Stage-launcher }
      'osd'     { Stage-osd }
      'strip'   { Stage-strip }
      'qs'      { Stage-qs }
      'previews' { Stage-previews }
      'sidecar' { Stage-sidecar }
      'cal'     { Stage-cal }       # lane native-r7-calendar
      'notifs'  { Stage-notifs }   # lane native-r7-notif
      'media'   { Stage-media }    # lane native-r7-media
      'topbar'  { Stage-topbar }   # lane native-r7-topbar
      'desktop' { Stage-desktop }   # lane native-r7-desktop-2
      'switch'  { Stage-switch }    # lane r16-trial: switch-to-native then switch-back, runner only
      'opens'   { Stage-opens }     # lane n-speed: open times
    }
    $r = @($r)[-1]   # a stage's own stray output never becomes its result
  } catch {
    $r = "FAILED (the stage threw: $(Short $_.Exception.Message))"
  }
  if ($gui) { Desk-During $s $watchFrom }
  $secs = [math]::Round(((Get-Date) - $t0).TotalSeconds)
  $results[$s] = $r
  Say "STAGE ${s}: $r [${secs}s]"
}
if ($watcher -and -not $watcher.HasExited) { Stop-Process -Id $watcher.Id -Force -ErrorAction SilentlyContinue }
$failed = @($results.Keys | Where-Object { $results[$_] -like 'FAILED*' })
$okN = @($results.Keys | Where-Object { $results[$_] -like 'ok*' }).Count
$skipN = @($results.Keys | Where-Object { $results[$_] -like 'skipped*' }).Count
if ($failed.Count) { Say "NATIVE-CI: FAILED ($($failed -join ', ') failed; $okN ok, $skipN skipped)"; exit 1 }
Say "NATIVE-CI: ok ($okN ok, $skipN skipped: $((@($results.Keys | Where-Object { $results[$_] -like 'skipped*' })) -join ', '))"
exit 0
