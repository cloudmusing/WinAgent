# WinAgent 编译辅助：二进制让位
# ---------------------------------------------------------------
# 宿主 WinAgent.exe 正在运行时，bin 目录里的 exe 以及进程已加载的 dll
# 都被锁住，MSBuild 复制产物会报 MSB3021 / MSB3027（"正由另一进程使用"）。
# Windows 允许对"正在运行的映像 / 已映射文件"重命名（不能删除、不能覆盖），
# 所以这里把它们挪进 bin\_prev\ 让位，编译就能正常落位；当前进程零影响，
# 下次启动加载的就是新产物。进程退出后，这些停放副本在下一次编译时被清掉。
#
#   build-unlock.ps1 -BinDir <目录>            让位
#   build-unlock.ps1 -BinDir <目录> -Restore   复原（编译失败时回滚，保住可运行副本）
param(
    [Parameter(Mandatory = $true)][string]$BinDir,
    [switch]$Restore
)

if (-not (Test-Path -LiteralPath $BinDir)) { exit 0 }
$BinDir  = (Resolve-Path -LiteralPath $BinDir).Path
$ParkDir = Join-Path $BinDir '_prev'

function Test-Locked([string]$path) {
    try {
        $fs = [System.IO.File]::Open($path,
            [System.IO.FileMode]::Open,
            [System.IO.FileAccess]::ReadWrite,
            [System.IO.FileShare]::None)
        $fs.Close()
        return $false
    } catch {
        return $true
    }
}

# ---------------------------------------------------------------
# 复原模式：编译失败时把停放的副本搬回原位（目标已存在则跳过）
# ---------------------------------------------------------------
if ($Restore) {
    if (-not (Test-Path -LiteralPath $ParkDir)) { exit 0 }
    $n = 0
    foreach ($f in @(Get-ChildItem -LiteralPath $ParkDir -File -ErrorAction SilentlyContinue)) {
        $orig = Join-Path $BinDir $f.Name
        if (Test-Path -LiteralPath $orig) { continue }
        try {
            Move-Item -LiteralPath $f.FullName -Destination $orig -Force -ErrorAction Stop
            Write-Host ("[build] 复原 " + $f.Name)
            $n++
        } catch { }
    }
    if ($n -gt 0) { Write-Host ("[build] 已复原 $n 个二进制（新产物没编出来，保住可运行的副本）") }
    exit 0
}

# ---------------------------------------------------------------
# 1) 清理上次停放的副本（还被运行中进程映射的删不掉，留着下次再清）
# ---------------------------------------------------------------
$purged   = 0
$stillBusy = 0
if (Test-Path -LiteralPath $ParkDir) {
    foreach ($f in @(Get-ChildItem -LiteralPath $ParkDir -File -ErrorAction SilentlyContinue)) {
        try {
            Remove-Item -LiteralPath $f.FullName -Force -ErrorAction Stop
            $purged++
        } catch { $stillBusy++ }
    }
}

# 1b) 兼容旧版脚本留在 bin 根下的 *.prev 垃圾
foreach ($f in @(Get-ChildItem -LiteralPath $BinDir -File -ErrorAction SilentlyContinue |
                 Where-Object { $_.Name -match '\.prev$' })) {
    try {
        Remove-Item -LiteralPath $f.FullName -Force -ErrorAction Stop
        $purged++
    } catch { }
}

# ---------------------------------------------------------------
# 2) 把当前被占用（无法独占打开）的 exe / dll / pdb 挪进 _prev 让位
#    （pdb：宿主进程加载符号后同样锁 bin 产物，MSBuild 复制报 MSB3021——
#      2026-10-22 实证 WinAgent.pdb 被运行中进程占用导致 Debug 编译失败）
# ---------------------------------------------------------------
$moved = 0
$stuck = @()
foreach ($f in @(Get-ChildItem -LiteralPath $BinDir -File -ErrorAction SilentlyContinue |
                 Where-Object { $_.Extension -eq '.exe' -or $_.Extension -eq '.dll' -or $_.Extension -eq '.pdb' })) {
    if (-not (Test-Locked $f.FullName)) { continue }
    if (-not (Test-Path -LiteralPath $ParkDir)) { New-Item -ItemType Directory -Path $ParkDir -Force | Out-Null }
    $dest = Join-Path $ParkDir $f.Name
    if (Test-Path -LiteralPath $dest) {
        $dest = Join-Path $ParkDir ($f.BaseName + '.' + (Get-Date -Format 'HHmmss') + $f.Extension)
    }
    try {
        Move-Item -LiteralPath $f.FullName -Destination $dest -Force -ErrorAction Stop
        Write-Host ("[build] 让位 " + $f.Name)
        $moved++
    } catch {
        $stuck += $f.Name
    }
}

if ($stuck.Count -gt 0) {
    Write-Host ("[build] 无法让位：" + ($stuck -join ', '))
    exit 1
}
if ($moved -gt 0) { Write-Host ("[build] 共让位 $moved 个被占用的二进制，新产物可以直接落位") }
if ($purged -gt 0) { Write-Host ("[build] 顺带清掉 $purged 个上次停放的旧副本") }
if ($stillBusy -gt 0) { Write-Host ("[build] 仍有 $stillBusy 个旧副本被运行中的进程映射，宿主退出后下次编译自动清理") }
exit 0
