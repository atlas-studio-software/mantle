<#
  native/tools/publish.ps1 - publish MantleNative.exe in one of three modes.

    pwsh -NoProfile -File native/tools/publish.ps1 -Mode sc|fd|aot -Out <dir> [-Configuration Release]

  sc   self-contained + ReadyToRun: .NET and the Windows App SDK runtime are in the folder, nothing
       to install (the spike's mode, the one the bench measured).
  fd   framework-dependent (+ ReadyToRun): the folder holds only the app; .NET 10 Desktop Runtime and
       the Windows App Runtime 1.7 (x64) must be installed on the machine.
  aot  Native AOT (trimmed): one native exe plus the Windows App SDK runtime files, no JIT.

  Prints the exact dotnet command, then one line: "PUBLISH <mode>: ok (<exe>, <MB> MB, <n> files)"
  or "PUBLISH <mode>: FAILED (<the first compiler/linker errors>)". Exit code 0 / 1.
  The full output goes to <Out>.publish.log beside the output folder.
  The folder also gets the administrator helper's set-up kit ($helperKit below), its exe built here first.
  The debug symbols (*.pdb) are moved to <Out>.symbols beside the folder: crash-events.ps1 reads them there, and the
  folder that is zipped or installed does not carry them. (sc and fd: a stack trace then has no line numbers.)
  After the PUBLISH line come "PUBLISHED-SIZE:" lines: the folder and the symbols apart, then its 15 largest files.
#>
param(
  [Parameter(Mandatory = $true)][ValidateSet('sc', 'fd', 'aot')][string]$Mode,
  [Parameter(Mandatory = $true)][string]$Out,
  [string]$Configuration = 'Release',
  # The version the program carries (1.2.3). None = a development build, which says so (Directory.Build.props). A
  # release never types it: installer\build-installer.ps1 passes native\VERSION.
  [ValidatePattern('^(\d+\.\d+\.\d+)?$')][string]$Version = '',
  # The program's own icon (.ico). None = the plain one; installer\build-installer.ps1 draws and passes it.
  [string]$Icon = '',
  # -Zip (the early trial, docs/trial-early.md): also put the switch scripts in tools\ next to the exe and pack the
  # folder as <Out>-win-x64.zip with a .sha256 beside it. Off by default: the published folder is then unchanged.
  [switch]$Zip
)
$ErrorActionPreference = 'Stop'
$native = Split-Path -Parent $PSScriptRoot
$proj = Join-Path $native 'src\Mantle.App\Mantle.App.csproj'
if (-not [System.IO.Path]::IsPathRooted($Out)) { $Out = Join-Path (Get-Location) $Out }
$Out = [System.IO.Path]::GetFullPath($Out)
$log = $Out.TrimEnd('\', '/') + '.publish.log'
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Out) | Out-Null
if (Test-Path $Out) { Remove-Item -Recurse -Force $Out }
$symbols = $Out.TrimEnd('\', '/') + '.symbols'
if (Test-Path -LiteralPath $symbols) { Remove-Item -Recurse -Force -LiteralPath $symbols }   # never an older build's

# A size as text with a point, whatever the machine's language
function Mb([long]$bytes) { return ([math]::Round($bytes / 1MB, 2)).ToString([Globalization.CultureInfo]::InvariantCulture) }
# Every .pdb under $from to the same place under $to; the bytes moved
function Move-Symbols([string]$from, [string]$to) {
  $sum = [long]0
  foreach ($p in @(Get-ChildItem -LiteralPath $from -Recurse -File -Filter '*.pdb')) {
    $dest = Join-Path $to $p.FullName.Substring($from.TrimEnd('\', '/').Length + 1)
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dest) | Out-Null
    $sum += $p.Length
    Move-Item -LiteralPath $p.FullName -Destination $dest -Force
  }
  return $sum
}
# What the folder weighs and its largest files, one line each (never starting with "PUBLISH ": callers take the last such line)
function Size-Lines([string]$dir, [long]$symbolBytes) {
  $all = @(Get-ChildItem -LiteralPath $dir -Recurse -File)
  $sum = [long]0; foreach ($f in $all) { $sum += $f.Length }
  "PUBLISHED-SIZE: $(Mb $sum) MB without symbols, $($all.Count) files; symbols beside it $(Mb $symbolBytes) MB"
  foreach ($f in @($all | Sort-Object Length -Descending | Select-Object -First 15)) {
    "PUBLISHED-SIZE:   $(Mb $f.Length) MB  $($f.FullName.Substring($dir.TrimEnd('\', '/').Length + 1))"
  }
}

# The administrator helper's set-up kit, at the places AdminHelperPaths looks for it beside MantleNative.exe (the same
# places as in this checkout; mantle-elevated-setup.ps1 finds the other two from its own folder). A folder without it
# would only say "this copy of Mantle came without the administrator helper", so no kit = no publish. The exe is always
# built here, from this checkout, and first: it takes seconds. Only the publish does this, never a build or a test run.
$helperKit = @('tools\mantle-elevated-setup.ps1', 'sidecar\elevated\VERSION', 'sidecar\elevated\bin\mantle.elevated.exe')
$repo = Split-Path -Parent $native
$helperExe = Join-Path $repo $helperKit[2]
$helperSays = @(); $helperOk = $false
try {
  if (Test-Path -LiteralPath $helperExe) { Remove-Item -Force -LiteralPath $helperExe }   # never an older one
  $global:LASTEXITCODE = 0
  $helperSays = @(& (Join-Path $repo 'sidecar\elevated\build.ps1') 2>&1)
  $helperOk = $LASTEXITCODE -eq 0 -and (Test-Path -LiteralPath $helperExe -PathType Leaf)
} catch { $helperSays += $_ }
if (-not $helperOk) {
  $short = (@($helperSays | ForEach-Object { "$_".Trim() } | Where-Object { $_ -match 'error|FAILED' -or $_ -eq "$($helperSays[-1])".Trim() } | Select-Object -First 8) -join ' | ').Replace($repo + '\', '')
  Write-Host "PUBLISH ${Mode}: FAILED (the administrator helper was not built: $short)"
  exit 1
}

$common = @('publish', $proj, '-c', $Configuration, '-r', 'win-x64', '-o', $Out, '-nologo')
switch ($Mode) {
  'sc'  { $flags = @('--self-contained', 'true', '-p:WindowsAppSDKSelfContained=true', '-p:PublishReadyToRun=true') }
  'fd'  { $flags = @('--self-contained', 'false', '-p:WindowsAppSDKSelfContained=false', '-p:PublishReadyToRun=true') }
  'aot' { $flags = @('--self-contained', 'true', '-p:WindowsAppSDKSelfContained=true', '-p:PublishAot=true', '-p:PublishReadyToRun=false') }
}
$cmd = $common + $flags
if ($Version) { $cmd += "-p:Version=$Version" }
if ($Icon) { $cmd += "-p:MantleIcon=$([System.IO.Path]::GetFullPath($Icon))" }
Write-Host ("publish ${Mode}: dotnet " + ($cmd -join ' '))

# global.json lives in native/: run from there so the pinned SDK line is the one used
Push-Location $native
$sw = [System.Diagnostics.Stopwatch]::StartNew()
try {
  & dotnet @cmd *> $log
  $code = $LASTEXITCODE
} finally { Pop-Location }
$secs = [math]::Round($sw.Elapsed.TotalSeconds)

$exe = Join-Path $Out 'MantleNative.exe'
if ($code -ne 0 -or -not (Test-Path $exe)) {
  $errs = @(Select-String -Path $log -Pattern ': error |error [A-Z]+[0-9]+:|Unhandled exception' | Select-Object -First 8 | ForEach-Object { $_.Line.Trim() })
  if ($errs.Count -eq 0) { $errs = @(Get-Content $log -Tail 8) }
  $short = ($errs | ForEach-Object { ($_ -replace [regex]::Escape($native), 'native') }) -join ' | '
  Write-Host "PUBLISH ${Mode}: FAILED (exit $code after ${secs}s; $short)"
  exit 1
}
# the way back without Mantle (Mantle.App.csproj MantleRestoreScript): a folder without it is not a build to run
$restoreSet = @('restore-windows.ps1', 'restore-windows.cmd', 'restore-banners.ps1', 'restore-osd.ps1', 'ramreclaim-undo.ps1', 'restore-windows-native.ps1', 'restore-windows-native.cmd')
$missing = @($restoreSet | Where-Object { -not (Test-Path -LiteralPath (Join-Path $Out "tools\$_") -PathType Leaf) })
if ($missing.Count -gt 0) {
  Write-Host "PUBLISH ${Mode}: FAILED (tools\ next to MantleNative.exe is missing $($missing -join ', '); see Mantle.App.csproj MantleRestoreScript)"
  exit 1
}
try {
  foreach ($k in $helperKit) {
    $to = Join-Path $Out $k
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $to) | Out-Null
    Copy-Item -LiteralPath (Join-Path $repo $k) -Destination $to -Force
  }
} catch {
  Write-Host "PUBLISH ${Mode}: FAILED (the administrator helper's $k was not put next to MantleNative.exe: $($_.Exception.Message))"
  exit 1
}
$symbolBytes = [long]0
try { $symbolBytes = Move-Symbols $Out $symbols } catch {
  Write-Host "PUBLISH ${Mode}: FAILED (the debug symbols were not moved out of the folder: $($_.Exception.GetType().Name))"
  exit 1
}
$files = @(Get-ChildItem -Recurse -File $Out)
$mb = [math]::Round((($files | Measure-Object -Sum Length).Sum) / 1MB, 1)
$exeMb = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host "PUBLISH ${Mode}: ok (MantleNative.exe $exeMb MB; folder $mb MB, $($files.Count) files; ${secs}s)"
Size-Lines $Out $symbolBytes | ForEach-Object { Write-Host $_ }
if ($Zip) {
  # the switch scripts look for MantleNative.exe one folder up and for install-autostart.ps1 beside themselves
  foreach ($s in @('switch-to-native.ps1', 'switch-back.ps1', 'install-autostart.ps1')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $s) -Destination (Join-Path $Out "tools\$s") -Force
  }
  # Platform/SidecarLocator: the Mantle.Sidecar.exe next to MantleNative.exe, else a checkout's sidecar\bin. An
  # unpacked zip is no checkout, so without this copy the platform calls and the crash supervisor have no exe.
  $sidecar = Join-Path (Split-Path -Parent $native) 'sidecar\bin\Mantle.Sidecar.exe'
  if (-not (Test-Path -LiteralPath $sidecar -PathType Leaf)) {
    Write-Host "ZIP: FAILED (no $sidecar to put next to MantleNative.exe: build it first, native/tools/build-helper.ps1 -NoUnion)"
    exit 1
  }
  # an exe from sidecar/build.ps1 is Electron's: it would leave Mantle's own windows out of Alt+Tab and the bar; one built
  # against the Windows SDK has no media. -Check refuses both
  $why = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'build-helper.ps1') -Check $sidecar
  if ($LASTEXITCODE -ne 0) {
    Write-Host "ZIP: FAILED ($why): run native/tools/build-helper.ps1 -NoUnion"
    exit 1
  }
  Copy-Item -LiteralPath $sidecar -Destination (Join-Path $Out 'Mantle.Sidecar.exe') -Force
  # sidecar/TopbarPing.cs reads the servers it pings from ping-targets.json beside (or one above) its own exe; without
  # it an unpacked zip's PING readout only says that the list is missing
  Copy-Item -LiteralPath (Join-Path (Split-Path -Parent $native) 'sidecar\ping-targets.json') -Destination (Join-Path $Out 'ping-targets.json') -Force
  $head = ''
  Push-Location $PSScriptRoot   # git with literal words only (Helm's guard): same tree, so the same HEAD as git -C $native
  try { $head = (& git rev-parse HEAD 2>$null) } catch { } finally { Pop-Location }
  $stamp = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ', [Globalization.CultureInfo]::InvariantCulture)
  Set-Content -LiteralPath (Join-Path $Out 'BUILD.txt') -Encoding utf8 -Value @("MantleNative win-x64 ($Mode), published $stamp", "git HEAD of the publishing tree: $head (a cloudtest run's snapshot commit; its run.json names the base)")
  $zipFile = $Out.TrimEnd('\', '/') + '-win-x64.zip'
  if (Test-Path -LiteralPath $zipFile) { Remove-Item -Force -LiteralPath $zipFile }
  Compress-Archive -Path (Join-Path $Out '*') -DestinationPath $zipFile -CompressionLevel Optimal
  $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $zipFile).Hash.ToLowerInvariant()
  Set-Content -LiteralPath ($zipFile + '.sha256') -Encoding ascii -Value ($hash + '  ' + (Split-Path -Leaf $zipFile))
  $zmb = [math]::Round((Get-Item -LiteralPath $zipFile).Length / 1MB, 1)
  Write-Host "ZIP: ok ($(Split-Path -Leaf $zipFile) $zmb MB, sha256 $hash)"
}
exit 0
