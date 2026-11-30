# native/tools/probe.ps1 - the smoke stage's probe (ci.ps1 Stage-smoke), run by Windows PowerShell 5.1:
#   powershell.exe -NoProfile -ExecutionPolicy Bypass -File native/tools/probe.ps1 -Mode place|grab|diff|uia ...
# Checked in (it was a here-string ci.ps1 wrote to <Out>/smoke/probe.ps1 at run time) so the script it runs is a
# literal path; the code below is that here-string unchanged.
param([string]$Mode, [int]$TargetPid, [string]$Rect, [string]$Png, [string]$A, [string]$B, [int]$Row = -1)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -Namespace Probe -Name U32 -MemberDefinition '[DllImport("user32.dll")] public static extern bool MoveWindow(System.IntPtr h, int x, int y, int w, int hh, bool r);'
if ($Mode -eq 'place') {
  $p = Get-Process -Id $TargetPid; $h = $p.MainWindowHandle
  for ($i = 0; $i -lt 40 -and $h -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 250; $p.Refresh(); $h = $p.MainWindowHandle }
  if ($h -ne [IntPtr]::Zero) { [Probe.U32]::MoveWindow($h, 20, 20, 420, 300, $true) | Out-Null; 'placed' } else { 'no window' }
  exit
}
if ($Mode -eq 'grab') {
  $r = $Rect -split ',' | ForEach-Object { [int]$_ }
  $bmp = New-Object System.Drawing.Bitmap $r[2], $r[3]
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.CopyFromScreen($r[0], $r[1], 0, 0, (New-Object System.Drawing.Size $r[2], $r[3]))
  $g.Dispose(); $bmp.Save($Png, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose(); 'ok'
  exit
}
if ($Mode -eq 'diff') {
  # mean |a-b| over RGB: of one row (Row >= 0) or of every 3rd pixel of the whole picture
  # (not $a / $b: PowerShell names are case-blind, and the [string] params $A / $B would turn a bitmap into text)
  $ia = New-Object System.Drawing.Bitmap $A; $ib = New-Object System.Drawing.Bitmap $B
  $sum = 0.0; $n = 0
  $ys = if ($Row -ge 0) { @($Row) } else { 0..($ia.Height - 1) | Where-Object { $_ % 3 -eq 0 } }
  $step = if ($Row -ge 0) { 1 } else { 3 }
  foreach ($y in $ys) { for ($x = 0; $x -lt $ia.Width; $x += $step) {
    $p = $ia.GetPixel($x, $y); $q = $ib.GetPixel($x, $y)
    $sum += ([math]::Abs([int]$p.R - $q.R) + [math]::Abs([int]$p.G - $q.G) + [math]::Abs([int]$p.B - $q.B)) / 3.0; $n++ } }
  $ia.Dispose(); $ib.Dispose()
  [math]::Round($sum / [math]::Max($n, 1), 2)
  exit
}
if ($Mode -eq 'uia') {
  $AE = [System.Windows.Automation.AutomationElement]
  $cond = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $TargetPid)
  $win = $null
  # the bar's own window by name: the top bar (lane native-r7-topbar) is another top-level window of the same process
  $named = New-Object System.Windows.Automation.AndCondition($cond, (New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, 'Mantle bar')))
  for ($i = 0; $i -lt 20 -and $null -eq $win; $i++) { $win = $AE::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $named); if ($null -eq $win) { Start-Sleep -Milliseconds 250 } }
  if ($null -eq $win) { $win = $AE::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond) }
  if ($null -eq $win) { '{"error":"no top-level UI Automation element for the process"}'; exit }
  $items = @()
  foreach ($e in $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
    $id = $e.Current.AutomationId
    if ($id -like 'bar.*') {
      $r = $e.Current.BoundingRectangle
      $items += [pscustomobject]@{ id = $id; name = $e.Current.Name; help = $e.Current.HelpText; type = $e.Current.ControlType.ProgrammaticName -replace '^ControlType\.', ''
        x = [int]$r.X; y = [int]$r.Y; w = [int]$r.Width; h = [int]$r.Height }
    }
  }
  [pscustomobject]@{ title = $win.Current.Name; items = $items } | ConvertTo-Json -Depth 4 -Compress
  exit
}
'unknown mode'
