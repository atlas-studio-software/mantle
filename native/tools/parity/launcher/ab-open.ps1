<#
  Launcher open speed, this tree against an older commit, on ONE runner (two runs on two runners differ more than a change does).

    cloudtest --recipe mantle-native-public -- "pwsh -NoProfile -File native/tools/parity/launcher/ab-open.ps1 -Base <full sha, pushed>"

  Each build is published once, then both are started in turn (-Rounds times): -Opens plain opens and the query typed letter by
  letter. The numbers are the app's own log lines (first frame with rows, rows ready, typed ... on screen).
  -Without '<text>' adds a third build: this tree without the launcher source lines that hold that text (to price one step).
  RUNNER ONLY: it shows test windows. Summary line: AB-OPEN: ...
#>
param([Parameter(Mandatory)][string]$Base, [string]$Without = '', [int]$Rounds = 4, [int]$Opens = 12, [string]$Query = 'steam')
$ErrorActionPreference = 'Continue'
if (-not $env:CI -and -not $env:GITHUB_ACTIONS) { Write-Host 'AB-OPEN: FAILED (refused: not on a CI runner)'; exit 2 }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('ab-open-' + [guid]::NewGuid().ToString('N').Substring(0, 6))
New-Item -ItemType Directory -Force -Path $tmp | Out-Null
function Log-Text([string]$ud) { try { $fs = [IO.FileStream]::new((Join-Path $ud 'mantle-native.log'), 'Open', 'Read', 'ReadWrite,Delete'); $r = [IO.StreamReader]::new($fs); $t = $r.ReadToEnd(); $r.Dispose(); return $t } catch { return '' } }
function Until([scriptblock]$f, [int]$ms) { $end = (Get-Date).AddMilliseconds($ms); while ((Get-Date) -lt $end) { if (& $f) { return $true }; Start-Sleep -Milliseconds 100 }; return $false }
function Nums([string]$log, [string]$re) { @([regex]::Matches($log, $re) | ForEach-Object { [double]$_.Groups[1].Value }) }
function Med($v) { $s = @($v | Sort-Object); if (-not $s.Count) { return -1 }; if ($s.Count % 2) { return $s[($s.Count - 1) / 2] }; return ($s[$s.Count / 2 - 1] + $s[$s.Count / 2]) / 2 }

# ------------------------------------------------------------------ the builds
& git -C $root fetch --quiet --depth 1 origin $Base
& git -C $root worktree add --detach (Join-Path $tmp 'base') $Base 2>&1 | Out-Null
if (-not (Test-Path (Join-Path $tmp 'base\native'))) { Write-Host "AB-OPEN: FAILED (no tree for ${Base}: give the full sha of a pushed commit)"; exit 1 }
$trees = [ordered]@{ base = (Join-Path $tmp 'base'); head = $root }
if ($Without) {
  $w = Join-Path $tmp 'without'
  & git -C $root worktree add --detach $w HEAD 2>&1 | Out-Null
  $cut = 0
  foreach ($f in Get-ChildItem (Join-Path $w 'native\src\Mantle.App\Surfaces\Launcher\*.cs')) {
    $all = @(Get-Content $f.FullName); $keep = @($all | Where-Object { -not $_.Contains($Without) })
    if ($keep.Count -ne $all.Count) { $cut += $all.Count - $keep.Count; Set-Content $f.FullName $keep }
  }
  Write-Host "ab-open: without '$Without': $cut line(s) cut"
  $trees['without'] = $w
}
$exe = @{}
foreach ($k in $trees.Keys) {
  $out = Join-Path $tmp "bin-$k"
  $line = & pwsh -NoProfile -File (Join-Path $trees[$k] 'native\tools\publish.ps1') -Mode aot -Out $out 2>&1 | Where-Object { $_ -like 'PUBLISH *' } | Select-Object -Last 1
  Write-Host "ab-open: $k $line"
  $exe[$k] = Join-Path $out 'MantleNative.exe'
  if (-not (Test-Path $exe[$k])) { Write-Host "AB-OPEN: FAILED ($k did not build)"; exit 1 }
}

# ------------------------------------------------------------------ the rounds
$fx = Join-Path $tmp 'fixture'
& node (Join-Path $PSScriptRoot 'make-golden.cjs') "--fixture=$fx" | Select-Object -Last 1 | Write-Host
$env:MANTLE_TEST_VISIBLE = '1'; $env:MANTLE_TEST_LAUNCHER_DIR = $fx; $env:MANTLE_TEST_WALLPAPER = Join-Path $root 'assets\backgrounds\snow-peak.jpg'
$prefixes = (1..$Query.Length | ForEach-Object { $Query.Substring(0, $_) }) -join '|'
$frame = @{}; $ready = @{}; $keys = @{}; $first = @{}; $bad = 0
foreach ($k in $trees.Keys) { $frame[$k] = @(); $ready[$k] = @(); $keys[$k] = @(); $first[$k] = @() }
for ($r = 1; $r -le $Rounds; $r++) {
  $order = @($trees.Keys); if ($r % 2 -eq 0) { [array]::Reverse($order) }
  foreach ($k in $order) {
    $ud = Join-Path $tmp "ud-$k-$r"; New-Item -ItemType Directory -Force -Path $ud | Out-Null
    $common = @('--test', "--profile-name=ab-$k-$r", "--user-data=$ud", '--theme=dark')
    $p = Start-Process $exe[$k] -ArgumentList $common -PassThru
    if (-not (Until { (Log-Text $ud) -match 'launcher: index \d+ rows' } 45000)) { Write-Host "ab-open: $k round ${r}: no index"; $bad++ }
    else {
      for ($i = 0; $i -le $Opens; $i++) {
        $n = (Nums (Log-Text $ud) 'first frame with rows ([\d.]+) ms').Count
        & $exe[$k] @common '--test-surface=show:launcher' | Out-Null
        if (-not (Until { (Nums (Log-Text $ud) 'first frame with rows ([\d.]+) ms').Count -gt $n } 8000)) { Write-Host "ab-open: $k round ${r}: open $i drew no rows"; $bad++; break }
        Start-Sleep -Milliseconds 400
        if ($i -lt $Opens) { & $exe[$k] @common '--test-surface=hide:launcher' | Out-Null; Start-Sleep -Milliseconds 600 }
      }
      & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'uia-set.ps1') -ProcId $p.Id -Texts $prefixes -GapMs 350 2>&1 | Out-Null
      Start-Sleep -Milliseconds 800
      $log = Log-Text $ud
      $o = Nums $log 'first frame with rows ([\d.]+) ms'; $rd = Nums $log 'rows ready at ([\d.]+) ms'; $ks = Nums $log 'typed "[^"]*": \d+ row\(s\) on screen ([\d.]+) ms'
      Write-Host ("ab-open: {0} round {1}: opens {2}; ready {3}; keys {4}" -f $k, $r, ($o -join ','), ($rd -join ','), ($ks -join ','))
      $first[$k] += $o | Select-Object -First 1
      $frame[$k] += $o | Select-Object -Skip 1; $ready[$k] += $rd | Select-Object -Skip 1; $keys[$k] += $ks
    }
    Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 1
  }
}
$parts = foreach ($k in $trees.Keys) {
  "{0}: first frame median {1:N1} ms (first open {2:N1}), rows ready {3:N1} ms, key to rows {4:N1} ms, {5} opens" -f $k, (Med $frame[$k]), (Med $first[$k]), (Med $ready[$k]), (Med $keys[$k]), $frame[$k].Count
}
Write-Host ("AB-OPEN: {0} ({1})" -f $(if ($bad) { "FAILED ($bad problem(s))" } else { 'ok' }), ($parts -join ' | '))
foreach ($k in $trees.Keys | Where-Object { $_ -ne 'head' }) { & git -C $root worktree remove --force $trees[$k] 2>&1 | Out-Null }
exit [int]($bad -gt 0)
