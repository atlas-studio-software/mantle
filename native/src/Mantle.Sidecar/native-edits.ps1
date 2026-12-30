<#
  native-edits.ps1 - write native Mantle's copies of the sidecar files native-edits.xml names.

    powershell -NoProfile -ExecutionPolicy Bypass -File native-edits.ps1 -Out <dir> [-Sidecar <dir>] [-List <xml>] [-Expect <a.cs;b.cs>]

  Reads sidecar\<file>, puts each replacement in, and writes <Out>\<file>. The original is only read. A copy starts with a
  #line naming the original, so an error or a stack trace still points at the real file and line. A copy that is already
  right is left alone. Exit 0, or 1 with one "error MANTLEEDIT" line per edit that does not fit (MSBuild shows it as an error).
  -Expect: the files the caller compiles as copies; the list must name those and no others.
  Plain .NET calls only: MSBuild may start this under Windows PowerShell with PowerShell 7's module path.
#>
param([string]$Out = '', [string]$Sidecar = '', [string]$List = '', [string]$Expect = '')
$ErrorActionPreference = 'Stop'
function Say([string]$s) { [Console]::Out.WriteLine($s) }
if (-not $List) { $List = [IO.Path]::Combine($PSScriptRoot, 'native-edits.xml') }
if (-not $Sidecar) { $Sidecar = [IO.Path]::Combine($PSScriptRoot, '..\..\..\sidecar') }
$Sidecar = [IO.Path]::GetFullPath($Sidecar)
if (-not $Out) { Say "$List : error MANTLEEDIT: no -Out folder was given"; exit 1 }
$Out = [IO.Path]::GetFullPath($Out)

$bad = 0
$texts = [ordered]@{}
$doc = [xml][IO.File]::ReadAllText($List)
foreach ($e in $doc.SelectNodes('/edits/edit')) {
  $file = $e.GetAttribute('file'); $find = $e.SelectSingleNode('find').InnerText; $replace = $e.SelectSingleNode('replace').InnerText
  $path = [IO.Path]::Combine($Sidecar, $file)
  if (-not $texts.Contains($file)) {
    if (-not [IO.File]::Exists($path)) { Say "$List : error MANTLEEDIT: sidecar\$file is not there, so native's line cannot be put into it"; $bad++; continue }
    $texts[$file] = [IO.File]::ReadAllText($path)
  }
  $text = $texts[$file]; $times = 0; $at = -1
  while ($find.Length -gt 0 -and ($at = $text.IndexOf($find, $at + 1, [StringComparison]::Ordinal)) -ge 0) { $times++ }
  if ($times -ne 1 -or $find.Contains("`n")) {
    Say "$List : error MANTLEEDIT: sidecar\$file must have this text exactly once, on one line, and has it $times times: $find"; $bad++; continue
  }
  $texts[$file] = $text.Replace($find, $replace)
}
if ($Expect -and ($texts.Keys -join ';') -cne $Expect) {
  Say "$List : error MANTLEEDIT: it names $($texts.Keys -join ';') and Mantle.Sidecar.csproj compiles copies of $Expect (NativeEditedFiles): make them the same, in the same order"; $bad++
}
if ($bad) { exit 1 }

[void][IO.Directory]::CreateDirectory($Out)
foreach ($file in $texts.Keys) {
  $copy = [IO.Path]::Combine($Out, $file)
  $want = '#line 1 "' + [IO.Path]::Combine($Sidecar, $file) + '"' + "`r`n" + $texts[$file]
  if (-not ([IO.File]::Exists($copy) -and [IO.File]::ReadAllText($copy) -ceq $want)) {
    [IO.File]::WriteAllText($copy, $want, [Text.UTF8Encoding]::new($true))
  }
}
Say "native edits: $($doc.SelectNodes('/edits/edit').Count) in $($texts.Count) files, written to $Out"
exit 0
