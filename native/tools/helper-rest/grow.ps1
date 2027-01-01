<#
  grow.ps1 - does something the helper repeats all day grow, and what does one round of it cost? (PKG-046)

    powershell -NoProfile -ExecutionPolicy Bypass -File native/tools/helper-rest/grow.ps1 [-Looks 1000000] [-Live] [-Shared]

  Builds the helper's own files with Grow.cs's Main (same compiler, same native lines as the helper that ships) into
  native/out/helper-rest and runs it. Without -Live: only the look for new notifications, on a made-up database; no helper
  starts and no window opens. -Live: also the pieces that need Windows; on a throwaway cloud PC only.
  -Shared: sidecar/ as it is, without native's own lines (the "before" side, and what Electron runs).
#>
param([int]$Looks = 1000000, [switch]$Live, [switch]$Shared)
$ErrorActionPreference = 'Stop'
$native = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$repo = Split-Path -Parent $native
$kind = if ($Shared) { 'shared' } else { 'native' }
$dir = Join-Path $native "out\helper-rest\$kind"
$src = Join-Path $dir 'src'
if (Test-Path -LiteralPath $src) { Remove-Item -Recurse -Force -LiteralPath $src }
New-Item -ItemType Directory -Force -Path $src | Out-Null
Copy-Item -Path (Join-Path $repo 'sidecar\*.cs') -Destination $src
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Grow.cs') -Destination $src
if (-not $Shared) {
  & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $native 'src\Mantle.Sidecar\native-edits.ps1') -Out $src
  if ($LASTEXITCODE -ne 0) { Write-Output 'GROW: FAILED (native lines did not go in)'; exit 1 }
}
$build = [IO.File]::ReadAllText((Join-Path $repo 'sidecar\build.ps1'))
$was = "'/target:winexe',"
if (-not $build.Contains($was)) { Write-Output 'GROW: FAILED (sidecar/build.ps1 has moved on: no winexe line)'; exit 1 }
[IO.File]::WriteAllText((Join-Path $src 'build.ps1'), $build.Replace($was, "'/target:exe', '/main:Mantle.Grow',"))
$exe = Join-Path $dir 'Grow.exe'
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $src 'build.ps1') -Out $exe -NoUnion
if ($LASTEXITCODE -ne 0) { Write-Output 'GROW: FAILED (build)'; exit 1 }
& $exe look $Looks (Join-Path $dir 'db')
if ($LASTEXITCODE -ne 0) { Write-Output 'GROW: FAILED (look)'; exit 1 }
if ($Live) {
  $psi = New-Object Diagnostics.ProcessStartInfo $exe, ('live "' + (Join-Path $dir 'live.txt') + '"')
  $psi.UseShellExecute = $false; $psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true
  $p = [Diagnostics.Process]::Start($psi)
  $drain = $p.StandardOutput.ReadToEndAsync()            # the helper's own lines are not wanted; its pipe must not fill
  if (-not $p.WaitForExit(900000)) { $p.Kill(); Write-Output 'GROW: FAILED (live took over 15 min)' }
  Get-Content -LiteralPath (Join-Path $dir 'live.txt')
}
exit 0
