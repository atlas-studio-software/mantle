<#
  Clipboard panel open speed (Win+V to its window up), this tree against an older commit, on ONE runner.

    cloudtest --recipe mantle-native-public -- "pwsh -NoProfile -File native/tools/parity/clipboard/ab-open.ps1 -Base <full sha, pushed>"

  Each build is published once, then both are started in turn (-Rounds times), with the same made-up history. One number per
  open: from the app's own log line written right before it fires the chord, to the moment this script (a 1 ms watch from
  outside, so it is the same measure for every build) sees the panel's window visible, on the screen and not cloaked.
  The app's own account of each open (its phases) is printed under each round.
  The panel is closed with a second Win+V. RUNNER ONLY: it shows test windows. Summary line: CLIP-OPEN: ...
#>
param([Parameter(Mandatory)][string]$Base, [int]$Rounds = 4, [int]$Opens = 12)
$ErrorActionPreference = 'Continue'
if (-not $env:CI -and -not $env:GITHUB_ACTIONS) { Write-Host 'CLIP-OPEN: FAILED (refused: not on a CI runner)'; exit 2 }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('clip-open-' + [guid]::NewGuid().ToString('N').Substring(0, 6))
New-Item -ItemType Directory -Force -Path $tmp | Out-Null
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text; using System.Threading;
public static class PanelWatch {
  delegate bool Each(IntPtr h, IntPtr p);
  [StructLayout(LayoutKind.Sequential)] struct RC { public int L, T, R, B; }
  [DllImport("user32.dll")] static extern bool EnumWindows(Each f, IntPtr p);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RC r);
  [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int n);
  [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
  [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
  static readonly List<DateTime> ups = new List<DateTime>();
  static volatile int pid; static volatile bool isUp;
  static IntPtr Find() {
    IntPtr hit = IntPtr.Zero; var sb = new StringBuilder(64);
    EnumWindows((h, p) => { uint q; GetWindowThreadProcessId(h, out q); if (q != pid) return true; sb.Clear(); GetWindowTextW(h, sb, 64); if (sb.ToString() != "Mantle clipboard") return true; hit = h; return false; }, IntPtr.Zero);
    return hit;
  }
  static bool Seen(IntPtr h) {
    RC r; int cloak;
    if (h == IntPtr.Zero || !IsWindowVisible(h) || !GetWindowRect(h, out r) || r.R <= r.L) return false;
    if (r.R <= 0 || r.B <= 0 || r.L >= GetSystemMetrics(0) || r.T >= GetSystemMetrics(1)) return false;
    return DwmGetWindowAttribute(h, 14, out cloak, 4) != 0 || cloak == 0;
  }
  public static void Start() {
    timeBeginPeriod(1);
    var t = new Thread(() => { IntPtr h = IntPtr.Zero; int of = 0;
      while (true) {
        if (pid != of) { of = pid; h = IntPtr.Zero; isUp = false; }
        if (of != 0) { if (h == IntPtr.Zero) h = Find(); bool s = Seen(h); if (s && !isUp) lock (ups) ups.Add(DateTime.Now); isUp = s; }
        Thread.Sleep(1);
      } });
    t.IsBackground = true; t.Priority = ThreadPriority.AboveNormal; t.Start();
  }
  public static void Of(int p) { pid = p; }
  public static bool Up { get { return isUp; } }
  public static int Count { get { lock (ups) return ups.Count; } }
  public static DateTime Last { get { lock (ups) return ups[ups.Count - 1]; } }
}
'@
function Log-Text([string]$ud) { try { $fs = [IO.FileStream]::new((Join-Path $ud 'mantle-native.log'), 'Open', 'Read', 'ReadWrite,Delete'); $r = [IO.StreamReader]::new($fs); $t = $r.ReadToEnd(); $r.Dispose(); return $t } catch { return '' } }
function Until([scriptblock]$f, [int]$ms) { $end = (Get-Date).AddMilliseconds($ms); while ((Get-Date) -lt $end) { if (& $f) { return $true }; Start-Sleep -Milliseconds 50 }; return $false }
function Pct($v, [double]$q) { $s = @($v | Sort-Object); if (-not $s.Count) { return -1 }; return $s[[Math]::Min($s.Count - 1, [Math]::Floor($q * $s.Count))] }

# ------------------------------------------------------------------ the builds
& git -C $root fetch --quiet --depth 1 origin $Base
& git -C $root worktree add --detach (Join-Path $tmp 'base') $Base 2>&1 | Out-Null
if (-not (Test-Path (Join-Path $tmp 'base\native'))) { Write-Host "CLIP-OPEN: FAILED (no tree for ${Base}: give the full sha of a pushed commit)"; exit 1 }
$trees = [ordered]@{ base = (Join-Path $tmp 'base'); head = $root }
$exe = @{}
foreach ($k in $trees.Keys) {
  $out = Join-Path $tmp "bin-$k"
  $line = & pwsh -NoProfile -File (Join-Path $trees[$k] 'native\tools\publish.ps1') -Mode aot -Out $out 2>&1 | Where-Object { $_ -like 'PUBLISH *' } | Select-Object -Last 1
  Write-Host "clip-open: $k $line"
  $exe[$k] = Join-Path $out 'MantleNative.exe'
  if (-not (Test-Path $exe[$k])) { Write-Host "CLIP-OPEN: FAILED ($k did not build)"; exit 1 }
}

# ------------------------------------------------------------------ the rounds
$now = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
$items = 1..25 | ForEach-Object { $s = "Sample line $_`nand a second line for it"; [ordered]@{ id = "c$(100 - $_)"; kind = 'text'; ts = $now - $_ * 60000; pinned = ($_ -eq 5); bytes = $s.Length * 2; rich = $false; chars = $s.Length; lines = 2; text = $s } }
$fx = Join-Path $tmp 'clip.json'
[IO.File]::WriteAllText($fx, (ConvertTo-Json @($items) -Depth 5))
$env:MANTLE_TEST_VISIBLE = '1'; $env:MANTLE_TEST_CLIP = $fx; $env:MANTLE_TEST_WALLPAPER = Join-Path $root 'assets\backgrounds\snow-peak.jpg'
[PanelWatch]::Start()
$warm = @{ base = @(); head = @() }; $first = @{ base = @(); head = @() }; $bad = 0
$fired = '(?m)^(?:[\d-]{10} )?(\d\d:\d\d:\d\d\.\d{3}) .*--test-chord=Win\+V: waited'
for ($r = 1; $r -le $Rounds; $r++) {
  $order = @($trees.Keys); if ($r % 2 -eq 0) { [array]::Reverse($order) }
  foreach ($k in $order) {
    $ud = Join-Path $tmp "ud-$k-$r"; New-Item -ItemType Directory -Force -Path $ud | Out-Null
    $common = @('--test', "--profile-name=clip-$k-$r", "--user-data=$ud", '--theme=dark')
    $p = Start-Process $exe[$k] -ArgumentList $common -PassThru
    [PanelWatch]::Of($p.Id)
    if (-not (Until { (Log-Text $ud) -match 'warm-up: clip\.arm' } 45000)) { Write-Host "clip-open: $k round ${r}: no warm-up" }
    Start-Sleep -Seconds 2
    $got = @()
    for ($i = 0; $i -le $Opens; $i++) {
      $n = [PanelWatch]::Count
      & $exe[$k] @common '--test-chord=Win+V' | Out-Null
      if (-not (Until { [PanelWatch]::Count -gt $n } 8000)) { Write-Host "clip-open: $k round ${r}: open $i never came up"; $bad++; break }
      $up = [PanelWatch]::Last
      Start-Sleep -Milliseconds 500
      $m = [regex]::Matches((Log-Text $ud), $fired)
      if (-not $m.Count) { Write-Host "clip-open: $k round ${r}: no chord line in the log"; $bad++; break }
      $got += [Math]::Round(($up.TimeOfDay - [TimeSpan]::Parse($m[$m.Count - 1].Groups[1].Value)).TotalMilliseconds, 1)
      & $exe[$k] @common '--test-chord=Win+V' | Out-Null
      if (-not (Until { -not [PanelWatch]::Up } 8000)) { Write-Host "clip-open: $k round ${r}: close $i did not close it"; $bad++; break }
      Start-Sleep -Milliseconds 400
    }
    Write-Host ("clip-open: {0} round {1}: {2}" -f $k, $r, ($got -join ', '))
    foreach ($m in [regex]::Matches((Log-Text $ud), '(?m)(up in \d+ ms .*|opened by .*? in \d+ ms.*|\d+ more rows? .*)$')) { Write-Host "clip-open:   $k $($m.Value.Trim())" }   # where the time went
    $first[$k] += $got | Select-Object -First 1
    $warm[$k] += $got | Select-Object -Skip 1
    Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 1
  }
}
$parts = foreach ($k in $trees.Keys) {
  "{0}: Win+V to visible median {1:N1} ms, p95 {2:N1} ms, first open median {3:N1} ms, {4} warm opens" -f $k, (Pct $warm[$k] 0.5), (Pct $warm[$k] 0.95), (Pct $first[$k] 0.5), $warm[$k].Count
}
Write-Host ("CLIP-OPEN: {0} ({1})" -f $(if ($bad) { "FAILED ($bad problem(s))" } else { 'ok' }), ($parts -join ' | '))
& git -C $root worktree remove --force $trees['base'] 2>&1 | Out-Null
exit [int]($bad -gt 0)
