<# topmost.ps1 - one way to the always-on-top bit, as the FIRST thing tried in a fresh cloud session (../README.md, risk 1).
   pwsh -NoProfile -File native/spikes/windowing/topmost/topmost.ps1 -Way 0|1|2|3|4
   0 nothing but the plain call   1 the style at creation   2 one empty mouse input   3 AttachThreadInput
   4 as 2, in a process that Task Scheduler started (the task is made and removed here)
   CLOUD ONLY: it opens windows, sends input and makes a task. One run per way: any input changes what the next one finds. #>
param([ValidateRange(0, 4)][int]$Way = 0)
$ErrorActionPreference = 'Stop'
if (-not $env:GITHUB_ACTIONS) { Write-Host 'topmost.ps1 runs on a cloud PC only: it opens windows and sends input'; exit 2 }
$dir = Join-Path $env:RUNNER_TEMP "topmost-$Way"
New-Item -ItemType Directory -Force $dir | Out-Null
$exe = Join-Path $dir 'Topmost.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:x64 "/out:$exe" (Join-Path $PSScriptRoot 'Topmost.cs')
if ($LASTEXITCODE) { Write-Host 'TOPMOST: did not compile'; exit 1 }
& pwsh -NoProfile -File (Join-Path $PSScriptRoot '../../../tools/desk/desk.ps1') -Reset -Tag "way-$Way"
$task = 'Mantle topmost probe'
try {
  if ($Way -eq 4) {
    $who = [Security.Principal.WindowsIdentity]::GetCurrent().Name
    Register-ScheduledTask -TaskName $task -Force -Action (New-ScheduledTaskAction -Execute $exe -Argument "way 4 `"$dir`"") `
      -Principal (New-ScheduledTaskPrincipal -UserId $who -LogonType Interactive -RunLevel Limited) | Out-Null
    Start-ScheduledTask -TaskName $task
  } else { Start-Process $exe -ArgumentList 'way', $Way, "`"$dir`"" }
  function Wait-File($name, $sec) { $t = [Diagnostics.Stopwatch]::StartNew(); while (-not (Test-Path (Join-Path $dir $name))) { if ($t.Elapsed.TotalSeconds -gt $sec) { return $false }; Start-Sleep -Milliseconds 100 }; $true }
  if (-not (Wait-File 'ready' 30)) { Write-Host "TOPMOST way ${Way}: the probe never got ready"; exit 1 }
  Start-Process $exe -ArgumentList 'front', "`"$dir`""
  if (-not (Wait-File 'way.txt' 60)) { Write-Host "TOPMOST way ${Way}: the probe never ended"; exit 1 }
  if (Wait-File 'front.txt' 5) { Get-Content (Join-Path $dir 'front.txt') }
  Get-Content (Join-Path $dir 'way.txt')
} finally { if ($Way -eq 4) { Unregister-ScheduledTask -TaskName $task -Confirm:$false -ErrorAction SilentlyContinue } }
exit 0
