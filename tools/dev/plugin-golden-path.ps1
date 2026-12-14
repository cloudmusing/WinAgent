# 黄金路径：从模板到一个能对话的插件（可机读脚本 + 人读清单）

# 用途（Phase 4 §4.3）：任何人事或 LLM 代理照此走一遍即验证「第三方可从零走完全程」。
# 「无宿主源码树」= 不需要宿主源码/构建目录，只需装有宿主产品 + 模板副本 + VS 构建 tools。
# 用法：powershell -File tools\dev\plugin-golden-path.ps1 [-HostInstallDir <宿主安装目录>] [-SkipInstall]

param(
    [string]$HostInstallDir = "",
    [switch]$SkipInstall
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$templateSrc = Join-Path $repoRoot "docs\plugins\template"
$workDir = Join-Path $env:TEMP ("golden-path-" + [guid]::NewGuid().ToString("N").Substring(0,8))
$msbuild = "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe"
$vstest = "C:\Program Files\Microsoft Visual Studio\18\Community\Common7\IDE\Extensions\TestPlatform\vstest.console.exe"

function Step($msg) { Write-Host "`n=== $msg ===" -ForegroundColor Cyan }

Step "1. 克隆模板到工作目录（模拟第三方拿模板 zip）"
Copy-Item -Recurse $templateSrc $workDir
$pluginProj = Join-Path $workDir "WinAgent.PluginTemplate"
$testsProj = Join-Path $workDir "WinAgent.PluginTemplate.Tests"

Step "2. 改 Id：template-echo -> my-first-plugin（脚本自动做；人工等价=改三处+文件夹名）"
$newId = "my-first-plugin"
# plugin.json
$pluginJson = Join-Path $pluginProj "plugin.json"
(Get-Content $pluginJson -Raw -Encoding UTF8) `
    -replace '"id": "template-echo"', ('"id": "' + $newId + '"') `
    -replace 'WinAgent.PluginTemplate.dll', 'My.First.Plugin.dll' |
    Set-Content $pluginJson -Encoding UTF8 -NoNewline
# csproj（AssemblyName/RootNamespace/dist 子目录）
$csproj = Join-Path $pluginProj "WinAgent.PluginTemplate.csproj"
(Get-Content $csproj -Raw -Encoding UTF8) `
    -replace '<AssemblyName>WinAgent.PluginTemplate</AssemblyName>', '<AssemblyName>My.First.Plugin</AssemblyName>' `
    -replace '<RootNamespace>WinAgent.PluginTemplate</RootNamespace>', '<RootNamespace>My.First.Plugin</RootNamespace>' `
    -replace '<PluginId>template-echo</PluginId>', ('<PluginId>' + $newId + '</PluginId>') |
    Set-Content $csproj -Encoding UTF8 -NoNewline
Rename-Item $csproj "My.First.Plugin.csproj"
# 源文件 Id/类名/命名空间（保持简单：命名空间与 provider 字符串替换）
Get-ChildItem $pluginProj -Filter *.cs | ForEach-Object {
    (Get-Content $_.FullName -Raw -Encoding UTF8) `
        -replace 'namespace WinAgent.PluginTemplate', 'namespace My.First.Plugin' `
        -replace 'template-echo', $newId |
        Set-Content $_.FullName -Encoding UTF8 -NoNewline
}
Rename-Item (Join-Path $pluginProj "EchoPlugin.cs") "MyFirstPlugin.cs"
# 夹具包里的 provider 名同步改
Get-ChildItem (Join-Path $pluginProj "fixtures") -Recurse -Filter *.json | ForEach-Object {
    (Get-Content $_.FullName -Raw -Encoding UTF8) -replace 'template-echo', $newId |
        Set-Content $_.FullName -Encoding UTF8 -NoNewline
}
# 内嵌资源 LogicalName 前缀同步
(Get-Content (Join-Path $pluginProj "My.First.Plugin.csproj") -Raw -Encoding UTF8) `
    -replace 'WinAgent.PluginTemplate.data', 'My.First.Plugin.data' |
    Set-Content (Join-Path $pluginProj "My.First.Plugin.csproj") -Encoding UTF8 -NoNewline
# 测试工程引用的工程文件名/命名空间
$testsCsproj = Join-Path $testsProj "WinAgent.PluginTemplate.Tests.csproj"
(Get-Content $testsCsproj -Raw -Encoding UTF8) `
    -replace 'WinAgent.PluginTemplate\\WinAgent.PluginTemplate.csproj', 'WinAgent.PluginTemplate\My.First.Plugin.csproj' `
    -replace '<RootNamespace>WinAgent.PluginTemplate.Tests</RootNamespace>', '<RootNamespace>My.First.Plugin.Tests</RootNamespace>' `
    -replace '<AssemblyName>WinAgent.PluginTemplate.Tests</AssemblyName>', '<AssemblyName>My.First.Plugin.Tests</AssemblyName>' |
    Set-Content $testsCsproj -Encoding UTF8 -NoNewline
Get-ChildItem $testsProj -Filter *.cs | ForEach-Object {
    (Get-Content $_.FullName -Raw -Encoding UTF8) `
        -replace 'namespace WinAgent.PluginTemplate.Tests', 'namespace My.First.Plugin.Tests' `
        -replace 'new EchoPlugin\(\)', 'new EchoPlugin()' |
        Set-Content $_.FullName -Encoding UTF8 -NoNewline
}
Write-Host "Id 已改为 $newId"

Step "3. 构建插件（独立 msbuild，不需要宿主源码树）"
& $msbuild (Join-Path $pluginProj "My.First.Plugin.csproj") "/t:Restore;Build" "/p:Configuration=Release" "/v:m" "/nologo" |
    Select-String -Pattern "error|插件分发包" | ForEach-Object { Write-Host $_.Line }
if ($LASTEXITCODE -ne 0) { throw "插件构建失败" }
$dist = Join-Path $pluginProj "bin\Release\net472\dist\$newId"
if (-not (Test-Path (Join-Path $dist "plugin.json"))) { throw "分发包缺失: $dist" }
Write-Host "分发包 OK: $dist"

Step "4. 夹具自测（模板测试工程一行自测）"
& $msbuild $testsCsproj "/t:Restore;Build" "/p:Configuration=Debug" "/v:q" "/nologo" | Out-Null
& powershell -NoProfile -Command "icacls '$testsProj\bin\Debug\net472' /setintegritylevel Medium /t" | Out-Null
& $vstest (Join-Path $testsProj "bin\Debug\net472\My.First.Plugin.Tests.dll") "/Platform:x64" |
    Select-String -Pattern "总数|通过数|失败" | ForEach-Object { Write-Host $_.Line }
if ($LASTEXITCODE -ne 0) { throw "夹具自测未全绿" }

if (-not $SkipInstall) {
    if ([string]::IsNullOrEmpty($HostInstallDir)) {
        Step "5. 安装（跳过：未提供 -HostInstallDir）"
    } else {
        Step "5. 安装：拷入宿主 plugins\$newId\"
        $target = Join-Path $HostInstallDir "plugins\$newId"
        New-Item -ItemType Directory -Force -Path $target | Out-Null
        Copy-Item -Recurse -Force (Join-Path $dist "*") $target
        Write-Host "已安装到 $target"
    }
}

Write-Host ""
Write-Host "=========== 人工清单（预期输出，逐项核对） ===========" -ForegroundColor Yellow
Write-Host @"
[ ] 启动宿主（或已运行则打开 设置 → 插件 页）——列表出现「Echo 插件模板」状态=已安装·未启用
[ ] 点「启用」→ 确认页出现权限声明（Echo 无凭据声明则显示"无凭据声明"）→「确认并启用」
[ ] 状态变「已启用」；夹具校验行显示「1/1 夹具通过」（后台，稍等几秒）
[ ] 模型/供应商配置：供应商名填 $newId，模型 Id 填 echo-model（拉列表应出 1 个模型）
[ ] 发消息「hello」→ 收到回复「echo: hello」
[ ] 设置 → 插件 → 禁用 → 再发消息 → 不再走插件（报错或走其他通道）
[ ] 卸载 → 重启宿主 → plugins\$newId 目录被清理
=======================================================
"@
Write-Host "`n工作目录（可留检）: $workDir"
