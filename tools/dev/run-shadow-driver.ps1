# run-shadow-driver.ps1 —— 在影子目录编译运行驱动（bin\Debug\WinAgent.exe 被运行中的
# 程序锁定、MSBuild 拷不进去时的绿验收通道）：复刻 run-driver.ps1 的编译/运行步骤，
# 但基目录换成影子目录（已用 obj\Debug 新 exe 覆盖）。用法同 run-driver.ps1。
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSCommandPath))
$bin = Join-Path $root 'tmp\codejump-green'
$exe = Join-Path $bin 'WinAgent.exe'
$csc = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $exe)) { Write-Output "DRIVER-FAIL: $exe not found"; exit 1 }

$anyFail = 0
foreach ($srcRel in $args) {
    $src = if ([System.IO.Path]::IsPathRooted($srcRel)) { $srcRel } else { Join-Path (Get-Location).Path $srcRel }
    if (-not (Test-Path $src)) { Write-Output "DRIVER-FAIL: source not found: $src"; $anyFail = 1; continue }
    $name = [System.IO.Path]::GetFileNameWithoutExtension($src)
    $outExe = Join-Path $bin ($name + '.exe')

    $refs = @(('/r:' + $exe))
    foreach ($facade in @('System.Text.Json','System.Memory','System.Buffers',
                          'System.Runtime.CompilerServices.Unsafe','System.Text.Encodings.Web',
                          'System.Threading.Tasks.Extensions','Microsoft.Bcl.AsyncInterfaces',
                          'Microsoft.Extensions.AI.Abstractions') ) {
        $f = Join-Path $bin ($facade + '.dll')
        if (Test-Path $f) { $refs += ('/r:' + $f) }
    }
    $ra = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.7.2'
    foreach ($wpf in @('PresentationFramework','PresentationCore','WindowsBase','System.Xaml','WindowsFormsIntegration')) {
        $f = Join-Path $ra ($wpf + '.dll')
        if (Test-Path $f) { $refs += ('/r:' + $f) }
    }

    & $csc -nologo ('/out:' + $outExe) @refs $src
    if ($LASTEXITCODE -ne 0) { Write-Output "DRIVER-FAIL: compile $src"; $anyFail = 1; continue }

    try { & icacls $outExe /setintegritylevel Medium | Out-Null } catch { }

    $cfg = Join-Path $bin 'WinAgent.exe.config'
    if (Test-Path $cfg) { Copy-Item $cfg (Join-Path $bin ($name + '.exe.config')) -Force }

    Push-Location $bin
    try { & ('.\' + $name + '.exe') } finally { Pop-Location }
    $code = $LASTEXITCODE
    if ($code -ne 0) { Write-Output "DRIVER-FAIL: $name exit=$code"; $anyFail = 1 }
    else { Write-Output "DRIVER-OK: $name" }
}
exit $anyFail
