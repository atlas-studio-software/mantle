# ci-installer.ps1 - build native Mantle's Mantle-Setup.exe and prove it on a throwaway GitHub runner, start to end.
# The one road for it: .github/workflows/native-installer.yml calls this and nothing else, and so does a cloudtest run:
#
#   pwsh -NoProfile -File native/installer/ci-installer.ps1
#
# It needs a Windows runner with the .NET SDK (native/global.json) and node; nothing else has to be set up. Steps:
#   nsis       the pinned NSIS, sha256 checked before it is started
#   electron   the published Electron Mantle-Setup.exe the native one is installed over, sha256 checked
#   build      native/installer/build-installer.ps1 (publish, icon, makensis), and the test's own setup with a short wait,
#              in native/out/install-test-only: never beside the real one, in the logs or in an artifact
#   desk       a quiet runner desktop: folder windows closed, nothing flashing, the taskbar NOT on auto-hide (the test's
#              first check asks for that, so not desk.ps1 -Reset, which turns auto-hide on); a failure is said and the run goes on
#   test       native/installer/ci-install-test.ps1 on the installer just built
# One line per step, "INSTALLER-CI: <step> ok|FAILED (...)", and as the LAST line "INSTALLER-CI: ok (...)" (exit 0) or
# "INSTALLER-CI: FAILED (<step>, <reason>)" (exit 1). Judge a run by that line.
#
# What a person needs to judge a failure is in native/out/install-test: the test's own logs, and build\ with the build's.
# The same files are copied to native/out/logs/install-test, which every cloud recipe brings back.
#
# It downloads and INSTALLS programs and changes the machine's desktop, so anywhere but a GitHub runner it refuses, exit 2.
param([string]$Out = '')

if ($env:GITHUB_ACTIONS -ne 'true') {
  Write-Output 'INSTALLER-CI: refused: this installs programs and takes over the desktop, so it runs on a throwaway GitHub runner only (GITHUB_ACTIONS is not true). Nothing was done.'
  exit 2
}

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

# The pins. A changed file at the other end fails the run instead of being started.
$NsisVersion = '3.12'
$NsisSha256 = '3bc2b06253a7e4957111be152ac6a536e0c7478a706e19da814038db5d706495'
$ElectronTag = 'v0.1.1'
$ElectronSha256 = '9f2c42693daf0978d1beb8522591c688806f81008652ef1819cd584862ceb5c6'

$native = Split-Path -Parent $PSScriptRoot
$repo = Split-Path -Parent $native
if (-not $Out) { $Out = Join-Path $native 'out' }
$Out = [System.IO.Path]::GetFullPath($Out)
$testOut = Join-Path $Out 'install-test'
$buildOut = Join-Path $Out 'installer'
$kept = Join-Path $testOut 'build'
$onlyOut = Join-Path $Out 'install-test-only'
$shortWait = Join-Path $onlyOut 'install-test-short-wait.exe'
$temp = $env:RUNNER_TEMP
if (-not $temp) { $temp = [System.IO.Path]::GetTempPath() }
$ps51 = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'

$summary = New-Object System.Collections.Generic.List[string]
$script:step = 'start'
$script:makensis = ''
$script:setup = Join-Path $buildOut 'Mantle-Setup.exe'
$script:electron = ''

function Tell([string]$text) { $summary.Add($text); Write-Host $text }

# One step: its line when it is done, or the reason thrown on to the end of the script.
function Invoke-Step([string]$name, [scriptblock]$body) {
  $script:step = $name
  Write-Host ''
  Write-Host "==== $name"
  $clock = [System.Diagnostics.Stopwatch]::StartNew()
  $note = [string](& $body | Select-Object -Last 1)
  Tell ('INSTALLER-CI: {0} ok ({1:0} s{2})' -f $name, $clock.Elapsed.TotalSeconds, $(if ($note) { "; $note" } else { '' }))
}

# A child script, shown while it runs and kept in a file. Its lines and its exit code.
function Invoke-Child([string]$exe, [string[]]$arguments, [string]$log) {
  $lines = New-Object System.Collections.Generic.List[string]
  $old = $ErrorActionPreference
  $ErrorActionPreference = 'Continue'   # its error stream is part of its story, not the end of this script
  try {
    & $exe @arguments 2>&1 | ForEach-Object { $line = "$_"; $lines.Add($line); Write-Host $line }
    $code = $LASTEXITCODE
  } finally { $ErrorActionPreference = $old }
  Set-Content -LiteralPath $log -Value $lines -Encoding UTF8
  New-Object psobject -Property @{ Code = $code; Lines = $lines.ToArray() }
}

function Get-Checked([string]$url, [string]$file, [string]$sha256) {
  New-Item -ItemType Directory -Force -Path (Split-Path -Parent $file) | Out-Null
  for ($try = 1; $try -le 4; $try++) {
    if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file -Force }
    & curl.exe -fsSL --connect-timeout 30 --max-time 600 -o $file $url
    $code = $LASTEXITCODE
    if ($code -eq 0 -and (Test-Path -LiteralPath $file)) { break }
    Write-Host "download $try of 4 failed (curl $code)"
    if ($try -eq 4) { throw "$url could not be downloaded (curl $code)" }
    Start-Sleep -Seconds (5 * $try)
  }
  $got = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
  if ($got -ne $sha256) { throw "$url is not the pinned file: sha256 $got, expected $sha256" }
}

# The logs a person reads, where the recipes and the workflow pick them up. Never the installers or the app folder.
function Save-Logs {
  New-Item -ItemType Directory -Force -Path $kept | Out-Null
  if (Test-Path -LiteralPath $buildOut) {
    Get-ChildItem -LiteralPath $buildOut -File | Where-Object { $_.Extension -in '.log', '.txt', '.sha256' } |
      ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $kept -Force }
  }
  Set-Content -LiteralPath (Join-Path $testOut 'installer-ci.txt') -Value $summary -Encoding UTF8
  $again = Join-Path $Out 'logs\install-test'
  if (Test-Path -LiteralPath $again) { Remove-Item -LiteralPath $again -Recurse -Force }
  New-Item -ItemType Directory -Force -Path $again | Out-Null
  Copy-Item -Path (Join-Path $testOut '*') -Destination $again -Recurse -Force
}

$failed = ''
try {
  foreach ($d in $testOut, $buildOut, $onlyOut) { if (Test-Path -LiteralPath $d) { Remove-Item -LiteralPath $d -Recurse -Force } }
  New-Item -ItemType Directory -Force -Path $kept, $buildOut | Out-Null

  Invoke-Step 'nsis' {
    $exe = Join-Path $temp 'nsis-setup.exe'
    Get-Checked "https://sourceforge.net/projects/nsis/files/NSIS%203/$NsisVersion/nsis-$NsisVersion-setup.exe/download" $exe $NsisSha256
    # /D= is NSIS's own switch: last, unquoted, no spaces.
    $p = Start-Process -FilePath $exe -ArgumentList '/S', '/D=C:\nsis-pinned' -PassThru
    if (-not $p.WaitForExit(300000)) { throw 'the NSIS setup did not finish in 5 min' }
    $script:makensis = 'C:\nsis-pinned\makensis.exe'
    if (-not (Test-Path -LiteralPath $script:makensis)) { throw "NSIS was not installed (its setup ended with $($p.ExitCode))" }
    $is = "$(& $script:makensis /VERSION)".Trim()
    if ($is -ne "v$NsisVersion") { throw "makensis says $is, not v$NsisVersion" }
    $is
  }

  Invoke-Step 'electron' {
    $script:electron = Join-Path $temp 'electron-mantle\Mantle-Setup.exe'
    Get-Checked "https://github.com/atlas-studio-software/mantle/releases/download/$ElectronTag/Mantle-Setup.exe" $script:electron $ElectronSha256
    $ElectronTag
  }

  Invoke-Step 'build' {
    $r = Invoke-Child 'pwsh' @('-NoProfile', '-File', (Join-Path $PSScriptRoot 'build-installer.ps1'), '-MakeNsis', $script:makensis, '-Out', $buildOut, '-ShortWait', $shortWait) (Join-Path $kept 'build-installer.log')
    $last = [string]@($r.Lines | Where-Object { $_ -match '^INSTALLER: ' })[-1]
    if ($r.Code -ne 0 -or $last -notmatch '^INSTALLER: ok') { throw "build-installer.ps1 ended with $($r.Code): $(if ($last) { $last } else { 'it has no INSTALLER: line' })" }
    if (-not (Test-Path -LiteralPath $script:setup)) { throw "build-installer.ps1 said ok, but $script:setup is not there" }
    if (-not (Test-Path -LiteralPath $shortWait)) { throw 'build-installer.ps1 said ok, but the setup with the short wait is not there' }
    $last
  }

  # A runner's own desktop can hold a dialog, or a window that flashes. The test judges what it finds after this.
  $script:step = 'desk'
  try {
    # A program that crashes must end, and not wait behind a crash dialog nobody can close.
    $wer = 'HKCU:\Software\Microsoft\Windows\Windows Error Reporting'
    if (-not (Test-Path -LiteralPath $wer)) { New-Item -Path $wer -Force | Out-Null }
    Set-ItemProperty -LiteralPath $wer -Name DontShowUI -Value 1 -Type DWord
    Add-Type -Path (Join-Path $native 'tools\desk\Desk.cs')
    [void][Desk]::DpiAware()
    $closed = [Desk]::CloseFolderWindows() + [Desk]::CloseDialogs(@('System Properties'))
    $flashed = [Desk]::StopFlashing()
    [Desk]::TaskbarAutoHide($false)
    Start-Sleep -Seconds 2
    $state = [Desk]::TaskbarState()
    Set-Content -LiteralPath (Join-Path $kept 'desk.log') -Value ([Desk]::Snapshot()) -Encoding UTF8
    if ($state -band 1) { throw "the taskbar is still on auto-hide (state $state)" }
    Tell "INSTALLER-CI: desk ok ($closed windows closed, $flashed stopped flashing, taskbar state $state)"
  } catch { Tell "INSTALLER-CI: desk not made quiet ($("$($_.Exception.Message)" -replace '\s+', ' ')); going on" }

  Invoke-Step 'test' {
    $r = Invoke-Child $ps51 @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $PSScriptRoot 'ci-install-test.ps1'), '-Setup', $script:setup, '-ElectronSetup', $script:electron, '-ShortWaitSetup', $shortWait, '-Out', $testOut) (Join-Path $kept 'ci-install-test.log')
    $last = [string]@($r.Lines | Where-Object { $_ -match '^INSTALL TEST: ' })[-1]
    # No line, a failed check or no passed one: not proven.
    if ($r.Code -ne 0 -or $last -notmatch '^INSTALL TEST: [1-9]\d* passed, 0 failed') { throw "ci-install-test.ps1 ended with $($r.Code): $(if ($last) { $last } else { 'it has no INSTALL TEST: line' })" }
    $last
  }
} catch {
  $why = ("$($_.Exception.Message)" -replace '\s+', ' ').Trim()
  $failed = "$script:step, $why"
  Tell "INSTALLER-CI: $script:step FAILED ($why)"
}

$end = if ($failed) { "INSTALLER-CI: FAILED ($failed)" } else { 'INSTALLER-CI: ok (built, installed, used, updated and removed on this runner)' }
$summary.Add($end)
try { Save-Logs } catch { Write-Host "the logs could not all be kept: $($_.Exception.Message)" }
if ($env:GITHUB_STEP_SUMMARY) {
  try { Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value ($summary | ForEach-Object { "- $_" }) -Encoding UTF8 } catch { Write-Host "no job summary: $($_.Exception.Message)" }
}
Write-Host ''
Write-Host $end
if ($failed) { exit 1 }
exit 0
