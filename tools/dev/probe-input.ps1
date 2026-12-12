$ErrorActionPreference = 'Continue'
$exe = '<repo>\src\WinAgent\bin\Debug\WinAgent.exe'
$p = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds 7
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$root = [System.Windows.Automation.AutomationElement]::RootElement
$pidCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $p.Id)
$main = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $pidCond)
if (-not $main) { Write-Output "FAIL"; exit 1 }
$mrect = $main.Current.BoundingRectangle
Write-Output ("MAIN rect L={0} T={1} R={2} B={3}" -f [int]$mrect.Left, [int]$mrect.Top, [int]$mrect.Right, [int]$mrect.Bottom)

# 找全部 Edit（WinForms 文本框会以独立 hwnd 暴露给 UIA）
$editCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit)
$edits = $main.FindAll([System.Windows.Automation.TreeScope]::Descendants, $editCond)
Write-Output ("EDITS count=" + $edits.Count)
foreach ($e in $edits) {
    $r = $e.Current.BoundingRectangle
    Write-Output ("EDIT name='" + $e.Current.Name + "' L={0} T={1} W={2} H={3}" -f [int]$r.Left, [int]$r.Top, [int]$r.Width, [int]$r.Height)
}
# 找全部 Pane/Custom（WinForms 容器）
$paneCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Pane)
$panes = $main.FindAll([System.Windows.Automation.TreeScope]::Descendants, $paneCond)
foreach ($pn in $panes) {
    $r = $pn.Current.BoundingRectangle
    if ($r.Width -gt 0 -or $r.Height -gt 0) { Write-Output ("PANE '" + $pn.Current.Name + "' class=" + $pn.Current.ClassName + " L={0} T={1} W={2} H={3}" -f [int]$r.Left, [int]$r.Top, [int]$r.Width, [int]$r.Height) }
}
Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
