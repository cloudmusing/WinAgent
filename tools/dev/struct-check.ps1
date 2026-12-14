$ErrorActionPreference = 'Continue'
$exe = '<repo>\src\WinAgent\bin\Debug\WinAgent.exe'
$p = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds 7
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$root = [System.Windows.Automation.AutomationElement]::RootElement
$pidCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $p.Id)
$main = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $pidCond)
if (-not $main) { Write-Output "FAIL no window"; exit 1 }
Write-Output ("MAIN [" + $main.Current.Name + "]")

# 侧栏列表项（项目组 + 会话）
$listCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
$items = $main.FindAll([System.Windows.Automation.TreeScope]::Descendants, $listCond)
foreach ($it in $items) {
    $texts = $it.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition) |
        ForEach-Object { $_.Current.Name } | Where-Object { $_ }
    Write-Output ("ITEM: " + ($texts -join ' | '))
}
# 底部按钮区（输入面板是 WinForms——UIA 应能看到其内控件）
$btnCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
$btns = $main.FindAll([System.Windows.Automation.TreeScope]::Descendants, $btnCond)
foreach ($b in $btns) {
    $n = $b.Current.Name
    $r = $b.Current.BoundingRectangle
    if ($r.Width -gt 0) { Write-Output ("BTN '" + $n + "' y=" + [int]$r.Top) }
}
Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
Write-Output "STRUCT-DONE"
