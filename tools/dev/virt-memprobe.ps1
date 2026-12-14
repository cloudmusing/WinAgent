# virt-memprobe.ps1 —— 消息列表虚拟化内存度量（P0 验收采样端）
# 用法：powershell -File tools\dev\virt-memprobe.ps1 [-ConvId 229] [-CsvOut 路径] [-Tag label]
# 协议（docs/plans/2026-10-08-msg-list-virtualization-p0.md §度量协议）：
#   - 启动 WinAgent.exe --memprobe <convId>（分阶段 marker + 应用侧强制 GC）
#   - CLR 计数器实例名经 ".NET CLR Memory\Process ID" 反查 PID 映射（#1 后缀归属不保证）
#   - 每 2s 采样 WS/Private/Heap/Gen2/LOH → CSV；阶段读数 = marker 后 3 次采样取最小值
param(
    [int]$ConvId = 229,
    [string]$CsvOut = "$env:TEMP\virt-memprobe-$ConvId.csv",
    [string]$Tag = "",
    [string]$ExePath = '<repo>\src\WinAgent\bin\Debug\WinAgent.exe'
)
$ErrorActionPreference = 'Stop'
$exe = $ExePath
if (-not (Test-Path $exe)) { Write-Output "FAIL: exe not found: $exe"; exit 1 }
$rpt = "$env:TEMP\winagent-memprobe-$ConvId$Tag.txt"

$p = Start-Process -FilePath $exe -ArgumentList '--memprobe', $ConvId, $rpt -PassThru
Write-Output ("probe PID={0}" -f $p.Id)

# CLR 计数器实例 → PID 映射（等 CLR 初始化后实例出现）
$inst = $null
$cat = New-Object System.Diagnostics.PerformanceCounterCategory('.NET CLR Memory')
for ($try = 0; $try -lt 15 -and -not $inst; $try++) {
    Start-Sleep -Milliseconds 500
    foreach ($i in $cat.GetInstanceNames()) {
        if ($i -notlike 'WinAgent*') { continue }
        $pidc = New-Object System.Diagnostics.PerformanceCounter('.NET CLR Memory', 'Process ID', $i)
        if ([int]$pidc.NextValue() -eq $p.Id) { $inst = $i; break }
    }
}
if (-not $inst) {
    Write-Output "FAIL: no CLR counter instance for PID $($p.Id)"
    Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    exit 1
}
Write-Output ("CLR instance={0}" -f $inst)

$ws  = New-Object System.Diagnostics.PerformanceCounter('.NET CLR Memory', '# Bytes in all Heaps', $inst)
$g2  = New-Object System.Diagnostics.PerformanceCounter('.NET CLR Memory', 'Gen 2 heap size', $inst)
$loh = New-Object System.Diagnostics.PerformanceCounter('.NET CLR Memory', 'Large Object Heap size', $inst)

$rows = @()
while (-not $p.HasExited) {
    $proc = Get-Process -Id $p.Id -ErrorAction SilentlyContinue
    if ($proc) {
        $rows += [pscustomobject]@{
            t    = Get-Date -Format 'HH:mm:ss.fff'
            WS   = [math]::Round($proc.WorkingSet64/1MB, 1)
            Priv = [math]::Round($proc.PrivateMemorySize64/1MB, 1)
            Heap = [math]::Round($ws.NextValue()/1MB, 1)
            Gen2 = [math]::Round($g2.NextValue()/1MB, 1)
            LOH  = [math]::Round($loh.NextValue()/1MB, 1)
        }
        Start-Sleep -Seconds 2
    }
}
$rows | Export-Csv -Path $CsvOut -NoTypeInformation -Encoding UTF8
Write-Output ("samples={0} csv={1}" -f $rows.Count, $CsvOut)
Write-Output "---- app report ----"
Get-Content $rpt
exit $p.ExitCode
