﻿﻿$ErrorActionPreference = 'Continue'
$log = '<repo>\tools\dev\trace-nav.log'
function L($m) { Add-Content -Path $log -Value ("{0} {1}" -f (Get-Date -Format HH:mm:ss), $m) }
Set-Content -Path $log -Value "START"

$exe = '<repo>\src\WinAgent\bin\Debug\WinAgent.exe'
$p = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds 7
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$root = [System.Windows.Automation.AutomationElement]::RootElement
$pidCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $p.Id)
$main = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $pidCond)
if (-not $main) { L "FAIL no main"; exit 1 }
L "main ok"

# 找「全部管理」按钮并点击
$btnCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
$btns = $main.FindAll([System.Windows.Automation.TreeScope]::Descendants, $btnCond)
$mgrBtn = $null
foreach ($b in $btns) { if ($b.Current.Name -like '*全部管理*') { $mgrBtn = $b; break } }
if (-not $mgrBtn) { L "FAIL mgr btn not found"; Stop-Process -Id $p.Id -Force; exit 2 }
$mgrBtn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
L "mgr invoked"
Start-Sleep -Seconds 9

# 枚举进程全部顶层窗口
$wins = $root.FindAll([System.Windows.Automation.TreeScope]::Children, $pidCond)
foreach ($w in $wins) { L ("WINDOW [" + $w.Current.Name + "]") }
$mgr = $wins | Where-Object { $_.Current.Name -match '会话管理|Session Manager' } | Select-Object -First 1
if (-not $mgr) { L "FAIL manager window not open"; Stop-Process -Id $p.Id -Force; exit 3 }

# 找会话行并选中（第一条会话）
$itemCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
$items = $mgr.FindAll([System.Windows.Automation.TreeScope]::Descendants, $itemCond)
foreach ($it in $items) { L ("ITEM '" + (($it.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name } | Where-Object { $_ }) -join '|') + "'") }
if ($items.Count -gt 0) {
    $items[0].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    L "session selected"
    Start-Sleep -Seconds 4
}

# 找 Tab 项（会话/轨迹）并切到轨迹
$tabCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::TabItem)
$tabs = $mgr.FindAll([System.Windows.Automation.TreeScope]::Descendants, $tabCond)
foreach ($t in $tabs) { L ("TAB '" + $t.Current.Name + "'") }
$traceTab = $null
foreach ($t in $tabs) { if ($t.Current.Name -match '轨迹') { $traceTab = $t; break } }
if ($traceTab) {
    $traceTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    L "trace tab selected"
    Start-Sleep -Seconds 3
    # 轨迹步骤列表（重新枚举，切 Tab 后树变了）
    $mgr2 = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $pidCond) | Where-Object { $_.Current.Name -match '会话管理|Session Manager' }
    if ($mgr2) {
        $steps = $mgr2.FindAll([System.Windows.Automation.TreeScope]::Descendants, $itemCond)
        foreach ($s in $steps) {
            $txt = ($s.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name } | Where-Object { $_ }) -join '|'
            L ("STEP '" + $txt + "'")
        }
    }
} else { L "FAIL trace tab not found" }

Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
L "DONE"
