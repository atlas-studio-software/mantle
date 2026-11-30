# native/tools/parity/launcher/uia-set.ps1 - run-launcher.ps1's typing step, run by Windows PowerShell 5.1 (UIAutomationClient
# is always there): set the launcher's #q value, one text per step.
#   powershell.exe -NoProfile -ExecutionPolicy Bypass -File native/tools/parity/launcher/uia-set.ps1 -ProcId <pid> -Texts 'a|ab' -GapMs 350
# Checked in (it was a here-string run-launcher.ps1 wrote to <Out>/uia-set.ps1 at run time) so the script it runs is a
# literal path; the code below is that here-string unchanged.
param([int]$ProcId, [string]$Texts, [int]$GapMs)
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$A = [System.Windows.Automation.AutomationElement]
$c = New-Object System.Windows.Automation.AndCondition((New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $ProcId)), (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, 'Mantle launcher')))
$win = $A::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $c)
if (-not $win) { Write-Output 'UIA: no launcher window'; exit 3 }
$q = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::AutomationIdProperty, 'q')))
if (-not $q) { Write-Output 'UIA: no q'; exit 3 }
$vp = $q.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
foreach ($t in $Texts.Split('|')) { $vp.SetValue($t); Start-Sleep -Milliseconds $GapMs }
Write-Output ('UIA: set ' + $Texts)
