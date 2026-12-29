# take-out-player.ps1 - native Mantle's uninstaller runs this once, after the program folder is gone from its place
# (native/installer/mantle.nsi). Lane n-installrun.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File take-out-player.ps1 -InstallDir <dir>
#
# "Use Mantle Player for video and music" in Settings puts Mantle Player in Windows' lists (Open with, Default apps).
# With the program gone those entries open nothing, and Settings > Undo is gone too. This takes out the entries that are
# Mantle Player's own by name AND whose command starts a program in <dir>. Those of another copy are left alone.
# The names, the types and the rules are those of PlayerDefaults.cs (Own, Plan, MayWrite, MayRemoveKey); a Core test
# holds the two together. A key other apps use too goes only when nothing is left in it. The key Windows keeps the
# person's own choice in is never named. It is a script because the app may be the thing that does not start.
#
# Exit 0 = done, or nothing to do. Exit 1 = the ONE line it writes says what is left; the uninstaller shows it and goes on.
# -DryRun -Assume <file> plays it on a made-up registry, one "key|name|data" line per value: nothing real is read or
# changed, and each step is printed. -AssumeRefused <key> is a key there that Windows refuses to change.
#
# Windows PowerShell 5.1 only (no ternary, no &&).
param(
  [Parameter(Mandatory = $true)][string]$InstallDir,
  [switch]$DryRun,
  [string]$Assume = '',
  [string]$AssumeRefused = ''
)
$ErrorActionPreference = 'Stop'

$ids = @('MantlePlayer.Video', 'MantlePlayer.Audio')
$types = @('.mp4', '.m4v', '.mov', '.mkv', '.webm', '.mp3', '.m4a', '.aac', '.flac', '.wav', '.ogg', '.oga', '.opus', '.weba')
$appName = 'Mantle Player'
$classes = 'Software\Classes'
$registered = 'Software\RegisteredApplications'
$mantle = 'Software\Mantle'
$player = 'Software\Mantle\Player'

function Finish([string]$text, [int]$code) { Write-Output $text; exit $code }
if ([bool]$Assume -ne [bool]$DryRun) { Finish '-DryRun and -Assume go together: a dry run never reads this machine' 1 }

# ---- the registry, or the made-up one: key -> its values. Names are compared the way Windows does, without case.
$hkcu = [Microsoft.Win32.Registry]::CurrentUser
$made = @{}
if ($DryRun) {
  foreach ($line in [System.IO.File]::ReadAllLines($Assume)) {
    if (-not $line) { continue }
    $key, $name, $data = $line.Split([char[]]'|', 3)
    $parts = $key.Split('\')
    for ($n = 1; $n -le $parts.Count; $n++) {
      $k = $parts[0..($n - 1)] -join '\'
      if (-not $made.ContainsKey($k)) { $made[$k] = @{} }
    }
    $made[$key][$name] = $data
  }
}
function Has-Value([string]$key, [string]$name) {
  if ($DryRun) { return ($made.ContainsKey($key) -and $made[$key].ContainsKey($name)) }
  $k = $hkcu.OpenSubKey($key, $false)
  if (-not $k) { return $false }
  try { return (@($k.GetValueNames() | Where-Object { $_ -eq $name }).Count -gt 0) } finally { $k.Dispose() }
}
function Get-Text([string]$key, [string]$name) {
  if ($DryRun) { if (Has-Value $key $name) { return [string]$made[$key][$name] }; return '' }
  $k = $hkcu.OpenSubKey($key, $false)
  if (-not $k) { return '' }
  try { return [string]$k.GetValue($name, '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) } finally { $k.Dispose() }
}
function Has-Key([string]$key) {
  if ($DryRun) { return $made.ContainsKey($key) }
  $k = $hkcu.OpenSubKey($key, $false)
  if (-not $k) { return $false }
  $k.Dispose()
  return $true
}
function Is-Empty([string]$key) {
  if ($DryRun) { return ($made[$key].Count -eq 0 -and @($made.Keys | Where-Object { $_.StartsWith("$key\", 'OrdinalIgnoreCase') }).Count -eq 0) }
  $k = $hkcu.OpenSubKey($key, $false)
  if (-not $k) { return $false }
  try { return ($k.ValueCount -eq 0 -and $k.SubKeyCount -eq 0) } finally { $k.Dispose() }
}

$script:left = 0
$script:why = ''
# One change. A refusal is counted and the rest goes on.
function Change([string]$what, [string]$key, [scriptblock]$do) {
  try {
    if ($DryRun) {
      if ($AssumeRefused -and $key -eq $AssumeRefused) { throw 'a made-up reason' }
      Write-Output "would take out $what"
    }
    & $do
  } catch {
    $script:left++
    $e = $_.Exception
    if ($e.InnerException) { $e = $e.InnerException }
    $script:why = $e.Message.Trim().TrimEnd('.')
  }
}
function Drop-Value([string]$key, [string]$name) {
  if (-not (Has-Value $key $name)) { return }
  Change "the value $name in $key" $key {
    if ($DryRun) { $made[$key].Remove($name); return }
    $k = $hkcu.OpenSubKey($key, $true)
    try { $k.DeleteValue($name, $false) } finally { $k.Dispose() }
  }
}
function Drop-Own([string]$key) {
  if (-not (Has-Key $key)) { return }
  Change "the key $key and all in it" $key {
    if ($DryRun) { foreach ($k in @($made.Keys | Where-Object { $_ -eq $key -or $_.StartsWith("$key\", 'OrdinalIgnoreCase') })) { $made.Remove($k) }; return }
    $hkcu.DeleteSubKeyTree($key, $false)
  }
}
# A key other apps use too. DeleteSubKey itself refuses one with keys in it.
function Drop-Empty([string]$key) {
  if (-not (Has-Key $key) -or -not (Is-Empty $key)) { return }
  Change "the empty key $key" $key {
    if ($DryRun) { $made.Remove($key); return }
    $hkcu.DeleteSubKey($key, $false)
  }
}

# The program a command starts: the quoted part, or up to the first space.
function Starts-Here([string]$command) {
  $program = ''
  if ($command -match '^\s*"([^"]+)"') { $program = $Matches[1] } elseif ($command -match '^\s*(\S+)') { $program = $Matches[1] }
  if (-not $program) { return $false }
  try { $program = [System.IO.Path]::GetFullPath($program) } catch { return $false }
  return $program.StartsWith("$dir\", [System.StringComparison]::OrdinalIgnoreCase)
}

try {
  $dir = [System.IO.Path]::GetFullPath($InstallDir).TrimEnd('\')
  $mine = 0
  $others = 0
  foreach ($id in $ids) {
    $command = Get-Text "$classes\$id\shell\open\command" ''
    if (-not $command) { continue }
    if (-not (Starts-Here $command)) { $others++; continue }
    $mine++
    foreach ($type in $types) {
      $list = "$classes\$type\OpenWithProgids"
      if (-not (Has-Value $list $id)) { continue }
      Drop-Value $list $id
      Drop-Empty $list
      Drop-Empty "$classes\$type"
    }
    Drop-Own "$classes\$id"
  }
  # One name and one list of types for both: they stay while another copy's entries need them.
  if ($mine -and -not $others) {
    if (Has-Value $registered $appName) { Drop-Value $registered $appName; Drop-Empty $registered }
    if (Has-Key $player) { Drop-Own $player; Drop-Empty $mantle }
  }
} catch {
  Finish "Mantle was removed. Whether Mantle Player is still in Windows' Open with list could not be read ($($_.Exception.Message.Trim().TrimEnd('.'))). If it is there, it opens nothing." 1
}
if ($left) { Finish "Mantle was removed. Mantle Player could not be taken out of Windows' Open with list everywhere: $left of its registry entries stayed ($why). What is still there opens nothing." 1 }
if ($mine) { Finish "Mantle Player was taken out of Windows' lists of apps" 0 }
if ($others) { Finish "Mantle Player in Windows' lists of apps starts another copy of Mantle, so it was left alone" 0 }
Finish "Mantle Player was not in Windows' lists of apps" 0
