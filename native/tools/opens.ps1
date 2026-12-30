# opens.ps1 (lane n-speed; PKG-040, PKG-041, PKG-049): how long each surface takes to open, from the trigger to the first
# drawn frame with real content, against Electron's limits (tools/perf-budget.js). The stage `opens` of ci.ps1 runs it.
#
# It starts --test copies of the published exe with profiles of their own, opens each surface through the road the UI tests
# use (--test-surface=show:<name>; the clipboard has only its chord; Task View its script file), and reads the app's own
# "opened (cold|warm) via ..." line, which counts from the trigger inside the app. Nothing here times a process start.
#   copy 1..Starts   "keep ready" off: every open of a window made anew is cold; the others are warm after their first
#   the last copy    "keep ready" on for Settings, Task Manager, Files and Task View: their warm opens
# Cold or warm is the app's own word on its line, never a guess made here. All content is made up.
#
# It prints one "OPENS <surface> <cold|warm>: ..." line each and ends with "OPENS: ok|FAILED (...)". Exit 0 / 1; 2 = it could
# not run. Only the ceiling of 1 s fails (or a surface that never came); a runner has no GPU, so the tighter limits are told.
# It stops early when it cannot work: a copy whose first two surfaces bring no open at all (or that ends before any open) ends
# the run, with the last 40 lines of that copy's log. Every copy's log is kept as app-<copy>.log beside opens.txt.
# Runner only: it shows test windows. It never ends a process it did not start.
param(
  [string]$Exe,
  [string]$Out,
  [ValidateRange(1, 10)][int]$Starts = 2,
  [ValidateRange(1, 50)][int]$Rounds = 5,
  [string]$Only = ''          # some surfaces only: settings,files
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if (-not $env:CI -and -not $env:GITHUB_ACTIONS) { Write-Host 'OPENS: NOT MEASURED (refused: not on a CI runner; it shows test windows)'; exit 2 }
if (-not $Exe) { $Exe = $env:MANTLE_NATIVE_EXE }
if (-not $Exe -or -not (Test-Path -LiteralPath $Exe)) { Write-Host 'OPENS: NOT MEASURED (no published exe: run the build stage first, or give -Exe)'; exit 2 }
if (-not $Out) { $Out = Join-Path $PSScriptRoot '..\out\opens' }
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$Out = (Resolve-Path -LiteralPath $Out).Path
Add-Type -Path (Join-Path $PSScriptRoot 'opens\OpenTimes.cs')

function Say([string]$m) { Write-Host ("opens {0}: {1}" -f (Get-Date -Format 'HH:mm:ss'), $m) }

$all = @('settings', 'taskmgr', 'files', 'notes', 'launcher', 'clipboard', 'clips', 'project', 'taskview')
$kept = @('settings', 'taskmgr', 'files', 'taskview')      # the ones "keep ready" is for
$asked = $all
if ($Only) {
  $asked = @($Only -split ',' | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ })
  $wrong = @($asked | Where-Object { $all -notcontains $_ })
  if ($wrong.Count -or -not $asked.Count) { Write-Host "OPENS: NOT MEASURED (unknown surface(s): $($wrong -join ', '); known: $($all -join ', '))"; exit 2 }
}
$LineWaitMs = 12000       # the app itself gives up on a frame after 5 s and says so
$opens = [System.Collections.Generic.List[OpenLine]]::new()

# ---------------------------------------------------------------- one copy of the app
function Start-Copy([string]$tag, [bool]$keepReady) {
  $profileName = "opens-$tag-" + [guid]::NewGuid().ToString('N').Substring(0, 6)
  $base = Join-Path ([System.IO.Path]::GetTempPath()) "mantle-$profileName"
  $ud = Join-Path $base 'profile'; $bench = Join-Path $base 'bench'; $sandbox = Join-Path $base 'sandbox'
  foreach ($d in $ud, $bench, $sandbox) { New-Item -ItemType Directory -Force -Path $d | Out-Null }
  foreach ($n in 'Alpha', 'Beta', 'Gamma') { New-Item -ItemType Directory -Force -Path (Join-Path $sandbox $n) | Out-Null }
  if ($keepReady) {
    $keys = [ordered]@{}; foreach ($k in $kept) { $keys["keepReady.$k"] = $true }
    [System.IO.File]::WriteAllText((Join-Path $ud 'keep-ready.json'), ($keys | ConvertTo-Json))
  }
  $now = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
  $clips = @(1..12 | ForEach-Object { [ordered]@{ id = "c$_"; kind = 'text'; ts = $now - 60000 * $_; pinned = $false; bytes = 24; rich = $false; chars = 12; lines = 1; text = "Sample item $_" } })
  $clipFile = Join-Path $base 'clip.json'
  [System.IO.File]::WriteAllText($clipFile, (ConvertTo-Json -InputObject $clips -Depth 4))
  $c = @{
    Tag = $tag; Profile = $profileName; Ud = $ud; Log = (Join-Path $ud 'mantle-native.log'); Pos = 0L; Rest = ''; Script = (Join-Path $base 'taskview.json'); N = 0
    Env = @{
      MANTLE_TEST_VISIBLE = '1'; MANTLE_TEST_CLIP = $clipFile; MANTLE_FILES_SANDBOX = $sandbox
      MANTLE_TEST_TASKVIEW = (Join-Path $base 'taskview.json'); MANTLE_TEST_TASKVIEW_KEYS = '1'
      MANTLE_TEST_PROJECT = '{"current":"internal","available":["internal"],"unavailable":{"clone":"needs two displays","extend":"needs two displays","external":"needs two displays"},"connected":1}'
    }
  }
  $script:copy = $c      # from here on it is stopped and its log is kept, also when it never comes up
  $c.Proc = Start-App $c @("--bench-out=$bench", '--theme=dark')
  $end = [DateTime]::UtcNow.AddSeconds(45)
  while (-not (Test-Path -LiteralPath (Join-Path $bench 'ready.json'))) {
    if ($c.Proc.HasExited) { throw "the app ended before it was up (exit $($c.Proc.ExitCode))" }
    if ([DateTime]::UtcNow -gt $end) { throw 'the app was not up in 45 s' }
    Start-Sleep -Milliseconds 100
  }
  return $c
}
function Start-App($c, [string[]]$more) {
  $psi = [System.Diagnostics.ProcessStartInfo]::new($Exe)
  $psi.UseShellExecute = $false
  foreach ($a in @('--test', "--profile-name=$($c.Profile)", "--user-data=$($c.Ud)") + $more) { $psi.ArgumentList.Add($a) }
  foreach ($k in $c.Env.Keys) { $psi.Environment[$k] = $c.Env[$k] }
  return [System.Diagnostics.Process]::Start($psi)
}
function Ask-App($c, [string]$arg) {
  $p = Start-App $c @($arg)
  if (-not $p.WaitForExit(15000)) { try { $p.Kill() } catch { }; throw "the second start ($arg) did not end in 15 s" }
  $p.Dispose()
}
# the log's new whole lines
function Read-New($c) {
  if (-not (Test-Path -LiteralPath $c.Log)) { return @() }
  $fs = [System.IO.FileStream]::new($c.Log, 'Open', 'Read', ([System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete))
  try {
    if ($fs.Length -lt $c.Pos) { $c.Pos = 0L; $c.Rest = '' }     # the log was turned over
    [void]$fs.Seek($c.Pos, 'Begin')
    $buf = [byte[]]::new($fs.Length - $c.Pos); $n = 0
    while ($n -lt $buf.Length) { $k = $fs.Read($buf, $n, $buf.Length - $n); if ($k -le 0) { break }; $n += $k }
    $c.Pos += $n
  } finally { $fs.Dispose() }
  $text = $c.Rest + [System.Text.Encoding]::UTF8.GetString($buf, 0, $n)
  $cut = $text.LastIndexOf("`n")
  if ($cut -lt 0) { $c.Rest = $text; return @() }
  $c.Rest = $text.Substring($cut + 1)
  return @($text.Substring(0, $cut) -split "`r?`n")
}
# waits for a line; $find gets each new line and answers $null to go on
function Wait-Line($c, [int]$ms, [scriptblock]$find) {
  $end = [DateTime]::UtcNow.AddMilliseconds($ms)
  while ($true) {
    $got = $null
    foreach ($l in @(Read-New $c)) { if ($null -eq $got) { $got = & $find $l } }
    if ($null -ne $got) { return $got }
    if ([DateTime]::UtcNow -gt $end) { return $null }
    if ($c.Proc.HasExited) { return $null }
    Start-Sleep -Milliseconds 40
  }
}
# Task View: a visible test copy plays its Win+Tab from the script file; the same press closes it
function Press-TaskView($c) {
  $c.N++
  $id = '11111111-1111-1111-1111-111111111111'
  $wins = @(1..5 | ForEach-Object { [ordered]@{ hwnd = "700$_"; title = "Sample window $_"; minimized = $false; hung = $false; desktop = $id } })
  $o = [ordered]@{ n = $c.N; press = $true; list = [ordered]@{ list = $wins; others = @(); desktops = [ordered]@{ ok = $true; canWrite = $true; writeReason = $null; current = $id; list = @([ordered]@{ id = $id; name = 'Desktop 1'; named = $false }) } } }
  $tmp = $c.Script + '.tmp'
  [System.IO.File]::WriteAllText($tmp, (ConvertTo-Json -InputObject $o -Depth 8))
  for ($i = 0; ; $i++) {
    try { [System.IO.File]::Move($tmp, $c.Script, $true); return } catch [System.IO.IOException], [System.UnauthorizedAccessException] { if ($i -ge 50) { throw }; Start-Sleep -Milliseconds 20 }
  }
}
function Open-It($c, [string]$name) {
  switch ($name) {
    'clipboard' { Ask-App $c '--test-chord=Win+V' }
    'taskview'  { Press-TaskView $c }
    default     { Ask-App $c "--test-surface=show:$name" }
  }
}
function Close-It($c, [string]$name) {
  switch ($name) {
    'clipboard' { Ask-App $c '--test-chord=Win+V' }
    'taskview'  { Press-TaskView $c }
    default     { Ask-App $c "--test-surface=hide:$name" }
  }
}
function Stop-Copy($c) {
  if ($c.Proc -and -not $c.Proc.HasExited) {
    try { Ask-App $c '--quit' } catch { Say "quit: $($_.Exception.Message)" }
    if (-not $c.Proc.WaitForExit(15000)) { Say 'the copy did not end by itself; ending the one process this script started'; try { $c.Proc.Kill() } catch { } }
  }
  if (Test-Path -LiteralPath $c.Log) { Copy-Item -LiteralPath $c.Log -Destination (Join-Path $Out "app-$($c.Tag).log") -Force }
}
# the end of a copy's own log (the app took names and paths out as it wrote it); "log| " is what ci.ps1 looks for
function Show-LogEnd($c, [int]$lines) {
  $c.Pos = 0L; $c.Rest = ''
  $end = @(Read-New $c | Select-Object -Last $lines)
  Say "the last $($end.Count) lines of copy $($c.Tag)'s log:"
  $end | ForEach-Object { Write-Host "log| $_" }
}

# ---------------------------------------------------------------- the opens of one surface in one copy
$script:lineOf = $null
function Measure-Surface($c, [string]$name, [int]$rounds) {
  $find = {
    param($l)
    if ($l -like "*mantle: test-surface show:${name}: NOT ok:*") { return 'refused' }
    $o = [OpenTimes]::Parse($l); if ($null -ne $o -and $o.Surface -eq $name) { $script:lineOf = $l; return $o }
    return $null
  }
  $warm = $false; $tries = 0
  for ($i = 1; $i -le $rounds; $i++) {
    [void](Read-New $c)
    Open-It $c $name
    $o = Wait-Line $c $LineWaitMs $find
    # its feature may still be starting: only before its first open, and only so often
    if ($i -eq 1 -and $o -isnot [OpenLine] -and $tries -lt 4 -and -not $c.Proc.HasExited) { $tries++; Say "$name is not ready yet (try $tries)"; Start-Sleep -Seconds 2; $i--; continue }
    if ($o -isnot [OpenLine]) {
      $why = if ($c.Proc.HasExited) { 'the app ended' } elseif ($o -eq 'refused') { 'the app refused to open it' } else { "it wrote no open within $($LineWaitMs / 1000) s" }
      $opens.Add([OpenTimes]::Missing($name, $warm, $why))
      Say "$name #${i}: $why"
      if ($c.Proc.HasExited) { throw 'the app ended while it was measured' }
    } else {
      $warm = $o.Warm
      $script:came++
      $opens.Add($o)
      Say ("{0} #{1}: {2}" -f $name, $i, ($script:lineOf -replace '^.*? opened ', 'opened '))
    }
    Start-Sleep -Milliseconds 700      # its opening motion ends
    Close-It $c $name
    Start-Sleep -Milliseconds 1100     # and its closing one, so the next open is a whole one
  }
}

# ---------------------------------------------------------------- the run
$fatal = $null
$plan = @(1..$Starts | ForEach-Object { @{ Tag = "cold$_"; Keep = $false; Names = $asked } })
$ready = @($asked | Where-Object { $kept -contains $_ })
if ($ready.Count) { $plan += @{ Tag = 'ready'; Keep = $true; Names = $ready } }
foreach ($p in $plan) {
  $script:copy = $null; $script:came = 0      # came = the opens this copy wrote a line for
  $first = @($p.Names | Select-Object -First 2); $done = 0
  try {
    Say "copy $($p.Tag): $($p.Names -join ', ')"
    $c = Start-Copy $p.Tag $p.Keep
    # the start's own work ends first; with "keep ready" the windows are made ahead once the PC is quiet
    Start-Sleep -Seconds $(if ($p.Keep) { 30 } else { 8 })
    foreach ($n in $p.Names) {
      Measure-Surface $c $n $Rounds
      $done++
      if ($done -eq $first.Count -and $script:came -eq 0) { throw "no open at all of $($first -join ' and '), so the run stopped here" }
    }
  } catch {
    $fatal = "copy $($p.Tag): $($_.Exception.Message)"
    Say $fatal
    if ($script:copy -and $script:came -eq 0) { Show-LogEnd $script:copy 40 }      # before its quit adds lines of its own
  } finally { if ($script:copy) { Stop-Copy $script:copy } }
  # a copy that brought nothing: the next ones would take most of an hour to say the same
  if ($fatal -and $script:came -eq 0) { break }
}
if ($opens.Count -eq 0) { Write-Host "OPENS: NOT MEASURED ($(if ($fatal) { $fatal } else { 'no open was seen' }))"; exit 2 }
$report = [OpenTimes]::Report([string[]]$asked, $opens.ToArray())
[System.IO.File]::WriteAllLines((Join-Path $Out 'opens.txt'), $report)
$verdict = $report[-1]
if ($fatal) { $verdict = "OPENS: FAILED ($fatal; what was measured: $verdict)" }
$report | Select-Object -SkipLast 1 | ForEach-Object { Write-Host $_ }
Write-Host $verdict
exit $(if ($verdict -like 'OPENS: ok*') { 0 } else { 1 })
