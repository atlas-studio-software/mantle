# TEMPORARY (small42), not for merging: reads the dumps of the start stall test on the runner and keeps only the threads' stacks.
$ErrorActionPreference = 'Continue'
$dir = Join-Path ([IO.Path]::GetTempPath()) 'small42-dumps'
$out = Join-Path $PSScriptRoot '..\out\ui'
$dumps = @(Get-ChildItem $dir -Filter *.dmp -ErrorAction SilentlyContinue)
"SMALL42: $($dumps.Count) dump(s): $(($dumps | ForEach-Object { "$($_.Name) $([int]($_.Length/1MB)) MB" }) -join ', ')"
if ($dumps.Count -eq 0) { return }
try {
    $cdb = 'C:\Program Files (x86)\Windows Kits\10\Debuggers\x64\cdb.exe'
    if (-not (Test-Path $cdb)) {
        $w = Join-Path $env:RUNNER_TEMP 'small42-windbg'; New-Item -ItemType Directory -Force $w | Out-Null
        Invoke-WebRequest 'https://aka.ms/windbg/download' -OutFile "$w\w.appinstaller"
        $uri = ([xml](Get-Content "$w\w.appinstaller" -Raw)).AppInstaller.MainBundle.Uri
        Invoke-WebRequest $uri -OutFile "$w\bundle.zip"
        Expand-Archive "$w\bundle.zip" "$w\bundle"
        $x64 = Get-ChildItem "$w\bundle" -Filter '*x64*.msix' | Select-Object -First 1
        Copy-Item $x64.FullName "$w\x64.zip"; Expand-Archive "$w\x64.zip" "$w\x64"
        $cdb = (Get-ChildItem "$w\x64" -Recurse -Filter cdb.exe | Where-Object FullName -match 'amd64' | Select-Object -First 1).FullName
    }
    "SMALL42: cdb: $([bool]$cdb)"
    $tools = Join-Path $env:RUNNER_TEMP 'small42-tools'
    dotnet tool install dotnet-dump --tool-path $tools | Select-Object -Last 1
    $sym = "srv*$env:RUNNER_TEMP\sym*https://msdl.microsoft.com/download/symbols"
    foreach ($d in $dumps) {
        $n = $d.BaseName
        & $cdb -z $d.FullName -y $sym -c '.lines -d; !runaway 7; ~*kc 60; !locks; q' *> "$out\$n-native.txt"
        & "$tools\dotnet-dump.exe" analyze $d.FullName -c 'clrthreads' -c 'clrstack -all' -c 'syncblk' -c 'exit' *> "$out\$n-managed.txt"
        "SMALL42: $n read: $((Get-Item "$out\$n-native.txt").Length) + $((Get-Item "$out\$n-managed.txt").Length) bytes"
    }
} finally { Remove-Item $dir -Recurse -Force }
