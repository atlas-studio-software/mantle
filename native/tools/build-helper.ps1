<#
  build-helper.ps1 - build the Mantle.Sidecar.exe native Mantle runs and ships.

    powershell -NoProfile -ExecutionPolicy Bypass -File native/tools/build-helper.ps1 [-Out <exe>] [-NoUnion]
    ... -Check <exe>     build nothing: exit 0 when that exe has native's own lines in it, else 1

  sidecar/build.ps1 is Electron's build: an exe from it leaves Mantle's own windows (Settings, Files, Task Manager, Player)
  out of Alt+Tab, Task View and the bar. This one compiles the same files with the lines of
  src/Mantle.Sidecar/native-edits.xml put in, through a copy in native/out/helper; sidecar/ itself is never written, except
  for the exe: like sidecar/build.ps1 it goes to sidecar\bin, where a checkout looks for it, unless -Out says where.
  Prints what sidecar/build.ps1 prints. A line that no longer fits stops the build and is named.
#>
param([string]$Out = '', [switch]$NoUnion, [string]$Check = '')
$ErrorActionPreference = 'Stop'
$native = Split-Path -Parent $PSScriptRoot
$repo = Split-Path -Parent $native
$edits = Join-Path $native 'src\Mantle.Sidecar\native-edits.ps1'
$proof = ([xml][System.IO.File]::ReadAllText((Join-Path $native 'src\Mantle.Sidecar\native-edits.xml'))).edits.proof

# A C# string is stored in the exe as UTF-16, so both byte offsets are read.
function Has-Edits([string]$exe) {
  $bytes = [System.IO.File]::ReadAllBytes($exe)
  foreach ($skip in 0, 1) {
    if ([System.Text.Encoding]::Unicode.GetString($bytes, $skip, $bytes.Length - $skip).Contains($proof)) { return $true }
  }
  return $false
}
if ($Check) {
  if (-not (Test-Path -LiteralPath $Check -PathType Leaf)) { Write-Output "no helper at $Check"; exit 1 }
  if (-not (Has-Edits $Check)) { Write-Output "$Check was not built by native/tools/build-helper.ps1, so Mantle's own windows would be missing from Alt+Tab and the bar"; exit 1 }
  exit 0
}

if ($Out) { $Out = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine((Get-Location).Path, $Out)) }
else { $Out = Join-Path $repo 'sidecar\bin\Mantle.Sidecar.exe' }
$src = Join-Path $native 'out\helper\sidecar'
if (Test-Path -LiteralPath $src) { Remove-Item -Recurse -Force -LiteralPath $src }
New-Item -ItemType Directory -Force -Path $src | Out-Null
Copy-Item -Path (Join-Path $repo 'sidecar\*.cs') -Destination $src
Copy-Item -LiteralPath (Join-Path $repo 'sidecar\build.ps1') -Destination $src
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File $edits -Out $src
if ($LASTEXITCODE -ne 0) { Write-Output "helper build FAILED: native's own lines did not go in (see above)"; exit 1 }

$more = @(); if ($NoUnion) { $more = @('-NoUnion') }
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $src 'build.ps1') -Out $Out @more
$code = $LASTEXITCODE
if ($code -ne 0) { exit $code }
if (-not (Has-Edits $Out)) { Write-Output "helper build FAILED: $Out does not have native's own lines in it"; exit 1 }
exit 0
