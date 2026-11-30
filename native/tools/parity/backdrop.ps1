<#
  native/tools/parity/backdrop.ps1 - the parity lanes' plain WinForms windows, run by Windows PowerShell 5.1:

    powershell.exe -NoProfile -ExecutionPolicy Bypass -File native/tools/parity/backdrop.ps1 -Kind backdrop -Lane <lane> -Red <r> -Green <g> -Blue <b>
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File native/tools/parity/backdrop.ps1 -Kind fixture
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File native/tools/parity/backdrop.ps1 -Kind preview

  backdrop  one borderless window over the whole primary screen in one solid colour, titled "<Lane> parity backdrop"
            (the lanes find it by that title); lanes osd, qs, cal, media, notifs, topbar, desk
  fixture   run-parity.ps1's "Parity fixture" window (40,40 420x300), so both bars have a running app
  preview   run-preview-parity.ps1's two windows "Preview fixture 0" (red) and "Preview fixture 1" (blue), one process
  Checked in (each lane used to build this code as a string and start it with -EncodedCommand) so the script a lane
  runs is a literal path; the window code is the old strings' code, unchanged. Runs until its window is closed or
  the process is stopped. The lane is a short key, not the title, so no argument holds a space.
#>
param(
  [ValidateSet('backdrop', 'fixture', 'preview')] [string]$Kind = 'backdrop',
  [ValidateSet('', 'osd', 'qs', 'cal', 'media', 'notifs', 'topbar', 'desk')] [string]$Lane = '',
  # not -R/-G/-B: PowerShell names are case-blind, and $B would be the screen bounds' $b below
  [int]$Red = 0, [int]$Green = 0, [int]$Blue = 0
)
Add-Type -AssemblyName System.Windows.Forms
if ($Kind -eq 'fixture') {
  $f = New-Object System.Windows.Forms.Form; $f.Text = 'Parity fixture'
  $f.StartPosition = 'Manual'; $f.Location = New-Object System.Drawing.Point(40, 40); $f.Size = New-Object System.Drawing.Size(420, 300)
  [System.Windows.Forms.Application]::Run($f)
  exit
}
if ($Kind -eq 'preview') {
  Add-Type -AssemblyName System.Drawing; $fs = @()
  foreach ($i in 0, 1) { $f = New-Object System.Windows.Forms.Form; $f.Text = "Preview fixture $i"; $f.StartPosition = 'Manual'
    $f.Location = New-Object System.Drawing.Point((40 + 60 * $i), (40 + 40 * $i)); $f.Size = New-Object System.Drawing.Size(420, 280)
    $f.BackColor = [System.Drawing.Color]::FromName(@('Red', 'Blue')[$i]); $fs += $f }; foreach ($x in $fs) { $x.Show() }; [System.Windows.Forms.Application]::Run($fs[0])
  exit
}
$titles = @{ osd = 'OSD parity backdrop'; qs = 'QS parity backdrop'; cal = 'Calendar parity backdrop'; media = 'Media parity backdrop'
  notifs = 'Notifs parity backdrop'; topbar = 'Top bar parity backdrop'; desk = 'Desktop parity backdrop' }
if (-not $Lane) { Write-Output 'backdrop: -Lane is needed with -Kind backdrop'; exit 2 }
$f = New-Object System.Windows.Forms.Form; $f.Text = $titles[$Lane]
$f.FormBorderStyle = 'None'; $f.StartPosition = 'Manual'; $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$f.Location = New-Object System.Drawing.Point($b.X, $b.Y); $f.Size = New-Object System.Drawing.Size($b.Width, $b.Height)
$f.BackColor = [System.Drawing.Color]::FromArgb($Red, $Green, $Blue); [System.Windows.Forms.Application]::Run($f)
