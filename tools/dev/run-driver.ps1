# run-driver.ps1 —— csc 驱动编译运行器（P1，审核 D 固化口径）
# 用法: powershell -ExecutionPolicy Bypass -File tools\dev\run-driver.ps1 <driver.cs> [driver2.cs ...]
# 布局（评审 D BLOCKER）：驱动 exe 输出到 bin\Debug（与全部依赖同目录，CLR 只探测 exe
# 所在目录——放 tmp 会 FileNotFoundException），并复制 WinAgent.exe.config 为驱动侧
# bindingRedirect 保险。驱动源码必须 C# 5 语法（Framework csc 封顶 C#5：禁 $""、?.、
# out var、表达式体成员）。
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSCommandPath))
$bin = Join-Path $root 'src\WinAgent\bin\Debug'
$exe = Join-Path $bin 'WinAgent.exe'
$csc = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $exe)) { Write-Output "DRIVER-FAIL: $exe not found (build first)"; exit 1 }
if (-not (Test-Path $csc)) { Write-Output "DRIVER-FAIL: csc not found: $csc"; exit 1 }

$anyFail = 0
foreach ($srcRel in $args) {
    $src = if ([System.IO.Path]::IsPathRooted($srcRel)) { $srcRel } else { Join-Path (Get-Location).Path $srcRel }
    if (-not (Test-Path $src)) { Write-Output "DRIVER-FAIL: source not found: $src"; $anyFail = 1; continue }
    $name = [System.IO.Path]::GetFileNameWithoutExtension($src)
    $outExe = Join-Path $bin ($name + '.exe')

    # 引用：主 exe + System.Text.Json 门面链（驱动直接用 STJ 类型时需要；排除 netstandard/
    # Pipelines/Numerics facade——实测它们才与 mscorlib 产生 Action<> 二义性 CS1593/CS1685，
    # 下面六个与 mscorlib 无冲突）。传递依赖运行期由同目录解析（bin\Debug 布局本就为此）。
    $refs = @(('/r:' + $exe))
    foreach ($facade in @('System.Text.Json','System.Memory','System.Buffers',
                          'System.Runtime.CompilerServices.Unsafe','System.Text.Encodings.Web',
                          'System.Threading.Tasks.Extensions','Microsoft.Bcl.AsyncInterfaces',
                          'Microsoft.Extensions.AI.Abstractions') ) {
        $f = Join-Path $bin ($facade + '.dll')
        if (Test-Path $f) { $refs += ('/r:' + $f) }
    }
    # WPF 引用程序集（2026-10-05）：composer-check 反射 MainWindow（WPF Window 子类）时
    # csc 要求传递闭包；其余驱动多引无副作用。取 v4.7.2 参考程序集目录，缺失则跳过。
    $ra = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.7.2'
    foreach ($wpf in @('PresentationFramework','PresentationCore','WindowsBase','System.Xaml')) {
        $f = Join-Path $ra ($wpf + '.dll')
        if (Test-Path $f) { $refs += ('/r:' + $f) }
    }
    # SQL 插件（2026-10-23 容器化 B 期迁出）：sqlpane-check 直测插件类型（闸/预览构造器）。
    # ScriptDom（C1 语义层）：ScopeAnalyzer 直测需要，拷 bin 解析（与插件 dist 相同的 dll）。
    $sqlPlug = Join-Path $bin 'plugins\sql\WinAgent.Sql.Plugin.dll'
    if (Test-Path $sqlPlug) { $refs += ('/r:' + $sqlPlug); Copy-Item $sqlPlug $bin -Force }
    $scriptDom = Join-Path $bin 'plugins\sql\Microsoft.SqlServer.TransactSql.ScriptDom.dll'
    if (Test-Path $scriptDom) { $refs += ('/r:' + $scriptDom); Copy-Item $scriptDom $bin -Force }
    # 容错解析通道（路线 B，2026-10-25）：驱动运行期 app-base 解析需要（缺它=插件 dll 依赖
    # 解析失败整体 FNF——实测 sqlpane-check 0xE0434352 崩溃案）
    $tolerant = Join-Path $bin 'plugins\sql\Microsoft.SqlServer.Management.SqlParser.dll'
    if (Test-Path $tolerant) { Copy-Item $tolerant $bin -Force }
    $absDll = Join-Path $bin 'WinAgent.Plugins.Abstractions.dll'
    if (Test-Path $absDll) { $refs += ('/r:' + $absDll) }

    # WinForms 互操作（2026-10-07）：驱动复刻 WindowsFormsHost 输入面板（codejump-check）时需要。
    # System.Windows.Forms 已在 csc 默认响应文件（csc.rsp）里，重复引用会 CS1703，只补 Integration。
    foreach ($winf in @('WindowsFormsIntegration')) {
        $f = Join-Path $ra ($winf + '.dll')
        if (Test-Path $f) { $refs += ('/r:' + $f) }
    }

    & $csc -nologo ('/out:' + $outExe) @refs $src
    if ($LASTEXITCODE -ne 0) { Write-Output "DRIVER-FAIL: compile $src"; $anyFail = 1; continue }

    # 沙箱（DSH/Codex 等）标过的工作区里，新建 exe 会继承目录的 Low 完整性标签 → 进程
    # 写不了 %AppData%（SQLite 报 "unable to open database file"，InitCommon 注释同款事故）。
    # 与主工程 csproj 的 ResetExeIntegrityLabel Target 同一修法。
    try { & icacls $outExe /setintegritylevel Medium | Out-Null } catch { }

    $cfg = Join-Path $bin 'WinAgent.exe.config'
    if (Test-Path $cfg) { Copy-Item $cfg (Join-Path $bin ($name + '.exe.config')) -Force }

    Push-Location $bin
    try { & ('.\' + $name + '.exe') } finally { Pop-Location }
    $code = $LASTEXITCODE
    if ($code -ne 0) { Write-Output "DRIVER-FAIL: $name exit=$code"; $anyFail = 1 }
    # 驱动期拷进 bin 的 ScriptDom / SqlParser / 插件 dll 副本跑完自清——宿主 --plugpaneprobe 走
    # app-base 优先探测，bin 根的旧副本会抢先（实测两案：ScriptDom Location=bin；插件 dll 整体加载旧版）。
    $sdBin = Join-Path $bin 'Microsoft.SqlServer.TransactSql.ScriptDom.dll'
    if (Test-Path $sdBin) { Remove-Item $sdBin -Force }
    $tolBin = Join-Path $bin 'Microsoft.SqlServer.Management.SqlParser.dll'
    if (Test-Path $tolBin) { Remove-Item $tolBin -Force }
    $sqlBin = Join-Path $bin 'WinAgent.Sql.Plugin.dll'
    if (Test-Path $sqlBin) { Remove-Item $sqlBin -Force }
    else { Write-Output "DRIVER-OK: $name" }
}
exit $anyFail
