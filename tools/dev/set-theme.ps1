$ErrorActionPreference = 'Stop'
$f = "$env:APPDATA\WinAgent\config.json"
$j = Get-Content $f -Raw | ConvertFrom-Json
if ($null -eq $j.Agent.PanelBg) { $j.Agent | Add-Member -NotePropertyName PanelBg -NotePropertyValue $null }
$j.Agent.PanelBg = $args[0]
$j | ConvertTo-Json -Depth 6 | Set-Content $f -Encoding UTF8
Write-Output ("PANELBG=" + $args[0])
