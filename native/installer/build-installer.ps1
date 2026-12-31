<#
  native/installer/build-installer.ps1 - build native Mantle's Mantle-Setup.exe. Lane n-install.

    pwsh -NoProfile -File native/installer/build-installer.ps1 [-MakeNsis <makensis.exe>] [-Out <dir>] [-Mode aot|sc]
    ... -DryRun     print the version and every command, build nothing
    ... -ShortWait <file.exe>   also build the install test's own setup there, outside -Out: the same, but an update waits
                    45 s and not 180 for the new copy. It is no release, and its properties say so.

  The ONE version number is native/VERSION. This script gives it to the program (publish.ps1 -Version, which passes
  -p:Version=) and to mantle.nsi (/DVERSION=: the setup's own properties and the entry in Settings > Apps). The release
  tag is "v" + the same number. Nothing here takes a version as a parameter, so the three cannot differ.

  Run on a throwaway runner by ci-installer.ps1, which gets NSIS from a pinned, checked file.
  Last line: "INSTALLER: ok (...)" or "INSTALLER: FAILED (<why>)"; exit 0 / 1.
#>
param(
  [string]$MakeNsis = 'C:\Program Files (x86)\NSIS\makensis.exe',
  [string]$Out = '',
  [ValidateSet('aot', 'sc')][string]$Mode = 'aot',
  [string]$ShortWait = '',
  [switch]$DryRun
)
$ErrorActionPreference = 'Stop'
$native = Split-Path -Parent $PSScriptRoot
$repo = Split-Path -Parent $native
function Fail([string]$why) { Write-Output "INSTALLER: FAILED ($why)"; exit 1 }

$version = ([System.IO.File]::ReadAllText((Join-Path $native 'VERSION'))).Trim()
if ($version -notmatch '^\d+\.\d+\.\d+$') { Fail "native/VERSION says '$version', which is not a version like 1.2.3" }
if (-not $Out) { $Out = Join-Path $native 'out\installer' }
$Out = [System.IO.Path]::GetFullPath($Out)
$app = Join-Path $Out 'app'
$icon = Join-Path $Out 'mantle.ico'
$setup = Join-Path $Out 'Mantle-Setup.exe'
$nsi = Join-Path $PSScriptRoot 'mantle.nsi'
$publish = Join-Path $native 'tools\publish.ps1'
if ($ShortWait) {
  $ShortWait = [System.IO.Path]::GetFullPath($ShortWait)
  if ($ShortWait.StartsWith($Out.TrimEnd('\') + '\', [System.StringComparison]::OrdinalIgnoreCase) -or (Split-Path -Leaf $ShortWait) -ieq 'Mantle-Setup.exe') { Fail "-ShortWait $ShortWait could be taken for the real setup" }
}

Write-Output "version $version (native/VERSION); the release tag is v$version"
if ($DryRun) {
  Write-Output 'would run: tools\build-helper.ps1 -NoUnion'
  Write-Output "would run: node installer\make-icon.js $icon"
  Write-Output "would run: publish.ps1 -Mode $Mode -Out $app -Version $version -Icon $icon -Zip"
  Write-Output "would run: makensis /DVERSION=$version /DAPPDIR=$app /DICON=$icon /DOUTFILE=$setup $nsi"
  if ($ShortWait) { Write-Output "would run: makensis /DUPDATE_WAIT=45 and the same, /DOUTFILE=$ShortWait" }
  exit 0
}

if (-not (Test-Path -LiteralPath $MakeNsis -PathType Leaf)) { Fail "no makensis.exe at $MakeNsis" }
New-Item -ItemType Directory -Force -Path $Out | Out-Null
if (Test-Path -LiteralPath $setup) { Remove-Item -Force -LiteralPath $setup }

# Built the way the Electron installer builds it (installer.yml): the same helper on every machine, and never one whose
# Bluetooth and media parts were left out. With native's own lines in it (src/Mantle.Sidecar/native-edits.xml).
$helper = @(& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $native 'tools\build-helper.ps1') -NoUnion)
$code = $LASTEXITCODE
$helper | ForEach-Object { Write-Output "$_" }
if ($code -ne 0) { Fail "tools\build-helper.ps1 ended with $code" }
if (-not ($helper -match 'bluetooth and media use in-process WinRT through the split winmds')) { Fail 'the helper was built without its Bluetooth and media parts (see tools\build-helper.ps1 above)' }
& node (Join-Path $repo 'installer\make-icon.js') $icon
if ($LASTEXITCODE -ne 0) { Fail 'the icon was not drawn (installer\make-icon.js)' }
& $publish -Mode $Mode -Out $app -Version $version -Icon $icon -Zip
if ($LASTEXITCODE -ne 0) { Fail 'the program was not published (see PUBLISH and ZIP above)' }

# The licence and the credits go with the program. .pdb files do not: nobody who installs Mantle can use them.
Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination (Join-Path $app 'LICENSE.txt') -Force
Copy-Item -LiteralPath (Join-Path $repo 'CREDITS.md') -Destination (Join-Path $app 'CREDITS.md') -Force
Get-ChildItem -LiteralPath $app -Recurse -File -Filter '*.pdb' | Remove-Item -Force

$carried = [System.Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $app 'MantleNative.exe')).ProductVersion
if (($carried -split '\+')[0] -ne $version) { Fail "MantleNative.exe carries version '$carried', not $version" }

& $MakeNsis /WX /V3 "/DVERSION=$version" "/DAPPDIR=$app" "/DICON=$icon" "/DOUTFILE=$setup" $nsi
if ($LASTEXITCODE -ne 0) { Fail "makensis ended with $LASTEXITCODE" }
if (-not (Test-Path -LiteralPath $setup -PathType Leaf)) { Fail 'makensis made no Mantle-Setup.exe' }
$is = "$([System.Diagnostics.FileVersionInfo]::GetVersionInfo($setup).FileDescription)".Trim()
if ($is -ne 'Mantle Setup') { Fail "Mantle-Setup.exe says it is '$is': it was built with the install test's own settings" }

if ($ShortWait) {
  New-Item -ItemType Directory -Force -Path (Split-Path -Parent $ShortWait) | Out-Null
  & $MakeNsis /WX /V2 '/DUPDATE_WAIT=45' "/DVERSION=$version" "/DAPPDIR=$app" "/DICON=$icon" "/DOUTFILE=$ShortWait" $nsi
  if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $ShortWait -PathType Leaf)) { Fail "makensis made no setup for the install test (it ended with $LASTEXITCODE)" }
  Write-Output "for the install test only: $ShortWait"
}
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $setup).Hash.ToLowerInvariant()
Set-Content -LiteralPath ($setup + '.sha256') -Encoding ascii -Value ($hash + '  Mantle-Setup.exe')
$mb = [math]::Round((Get-Item -LiteralPath $setup).Length / 1MB, 1)
Write-Output "INSTALLER: ok (Mantle-Setup.exe $version, $mb MB, unsigned, sha256 $hash)"
exit 0
