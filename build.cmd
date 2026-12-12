@echo off
rem ============================================================
rem  WinAgent 编译脚本
rem ------------------------------------------------------------
rem  在仓库根目录执行，或直接双击 build.cmd。
rem
rem    build.cmd            编 Debug 宿主（默认）
rem    build.cmd release    编 Release 宿主
rem    build.cmd test       编 Release 测试工程并跑全部单测
rem    build.cmd plugins    编 2 个插件并铺进宿主 bin\cfg\plugins\
rem    build.cmd all        Debug 宿主 + 插件 + 单测
rem    build.cmd deploy     只做「运行中产物让位 + 从 obj 补拷」
rem    build.cmd run        编 Debug 宿主并启动它
rem    build.cmd clean      清理编译产物

rem  任何模式后面加 -v（例如 build.cmd debug -v）可看到编译器警告；
rem  默认只打错误行，完整输出见 tmp\build\*.log。
rem
rem  两个关键点：
rem   1. 宿主 WinAgent.exe / 被加载的 dll 正在运行时无法被覆盖，脚本调用
rem      tools\dev\build-unlock.ps1 把它们改名为 *.prev 让位（Windows 允许
rem      重命名运行中的映像 / 已映射文件）。当前进程零影响，下次启动即是
rem      新版本 —— 不用关掉正在用的窗口。编译失败会自动把 *.prev 复原。
rem   2. 编译日志落在 tmp\build\ 下，控制台只打关键行。
rem ============================================================

set "OLDCP="
for /f "tokens=2 delims=:" %%c in ('chcp 2^>nul') do set "OLDCP=%%c"
set "OLDCP=%OLDCP: =%"
chcp 936 >nul 2>nul

setlocal EnableExtensions EnableDelayedExpansion
pushd "%~dp0"

set "HOSTPROJ=src\WinAgent\WinAgent.csproj"
set "TESTPROJ=src\WinAgent.Tests\WinAgent.Tests.csproj"
set "LOGDIR=tmp\build"
if not exist "%LOGDIR%" mkdir "%LOGDIR%" >nul 2>nul

set "MODE=%~1"
if "%MODE%"=="" set "MODE=debug"
rem 第二个参数给 -v 时显示编译器警告；默认只显示错误（完整日志始终在 tmp\build\）
set "MSGV=/v:q /clp:ErrorsOnly"
if /i "%~2"=="-v" set "MSGV=/v:m"
if /i "%~2"=="v"  set "MSGV=/v:m"
set "FAILED=0"

call :FindTools
if not defined MSBUILD (
    echo [build] 找不到 MSBuild.exe
    echo         需要 Visual Studio 2017 以上的 MSBuild ^(装了 .NET 桌面开发 即可^)，
    echo         或者独立安装 Build Tools for Visual Studio。
    goto :Fail
)
echo [build] MSBuild : !MSBUILD!
if defined VSTEST echo [build] vstest  : !VSTEST!
if not defined VSTEST echo [build] vstest  : 未找到，test 模式会跳过跑测试

if /i "%MODE%"=="debug"   goto :DoDebug
if /i "%MODE%"=="release" goto :DoRelease
if /i "%MODE%"=="test"    goto :DoTest
if /i "%MODE%"=="plugins" goto :DoPlugins
if /i "%MODE%"=="all"     goto :DoAll
if /i "%MODE%"=="deploy"  goto :DoDeploy
if /i "%MODE%"=="run"     goto :DoRun
if /i "%MODE%"=="clean"   goto :DoClean
goto :Usage

rem ============================================================
rem  模式分发
rem ============================================================
:DoDebug
call :BuildHost Debug
if errorlevel 1 set "FAILED=1"
goto :Done

:DoRelease
call :BuildHost Release
if errorlevel 1 set "FAILED=1"
goto :Done

:DoAll
call :BuildHost Debug
if errorlevel 1 set "FAILED=1"
call :BuildPlugins Debug
if errorlevel 1 set "FAILED=1"
call :RunTests
if errorlevel 1 set "FAILED=1"
goto :Done

:DoTest
call :RunTests
if errorlevel 1 set "FAILED=1"
goto :Done

:DoPlugins
call :BuildPlugins Debug
if errorlevel 1 set "FAILED=1"
goto :Done

:DoDeploy
call :FreeHostExe Debug
if errorlevel 1 (
    set "FAILED=1"
    goto :Done
)
call :EnsureHostExe Debug
echo [build] deploy 完成：bin\Debug\WinAgent.exe 就位
goto :Done

:DoRun
call :BuildHost Debug
if errorlevel 1 set "FAILED=1"
if "!FAILED!"=="0" (
    echo [build] 启动宿主：src\WinAgent\bin\Debug\WinAgent.exe
    start "" "%CD%\src\WinAgent\bin\Debug\WinAgent.exe"
)
goto :Done

:DoClean
echo.
echo [build] === 清理编译产物 Debug + Release ===
for %%C in (Debug Release) do (
    "!MSBUILD!" "%HOSTPROJ%" /t:Clean /p:Configuration=%%C /nologo /v:q /nodeReuse:false
    "!MSBUILD!" "%TESTPROJ%" /t:Clean /p:Configuration=%%C /nologo /v:q /nodeReuse:false
)
echo [build] 清理完成。注意：bin\cfg\plugins 下的插件不在清理范围。
goto :Done

:Usage
echo.
echo [build] 未知模式：%MODE%
echo         可用：debug ^| release ^| test ^| plugins ^| all ^| deploy ^| run ^| clean
set "FAILED=1"
goto :Done

rem ============================================================
rem  编译宿主
rem ============================================================
:BuildHost
set "HCFG=%~1"
call :FreeHostExe !HCFG!
if errorlevel 1 exit /b 1

echo.
echo [build] === 编译宿主 [%HCFG%] ===
"!MSBUILD!" "%HOSTPROJ%" /t:Build /p:Configuration=!HCFG! /nologo !MSGV! /m /nodeReuse:false "/flp:LogFile=%LOGDIR%\host-!HCFG!.log;Verbosity=normal"
if errorlevel 1 goto :BuildHostFail

call :EnsureHostExe !HCFG!
echo [build] 宿主编译成功
if exist "src\WinAgent\bin\!HCFG!\WinAgent.exe" (
    for %%F in ("src\WinAgent\bin\!HCFG!\WinAgent.exe") do echo [build] 产物 : %%~zF 字节  %%~tF
)
if "!HCFG!"=="Debug" echo [build] 路径 : %CD%\src\WinAgent\bin\Debug\WinAgent.exe
exit /b 0

:BuildHostFail
echo.
echo [build] 宿主编译失败 —— 日志：%LOGDIR%\host-!HCFG!.log
call :RestoreOldHostExe !HCFG!
exit /b 1

rem ============================================================
rem  跑单测
rem ============================================================
:RunTests
echo.
echo [build] === 编译测试工程 Release ===
"!MSBUILD!" "%TESTPROJ%" /t:Build /restore /p:Configuration=Release /nologo !MSGV! /m /nodeReuse:false "/flp:LogFile=%LOGDIR%\tests-build.log;Verbosity=normal"
if errorlevel 1 (
    echo [build] 测试工程编译失败 —— 日志：%LOGDIR%\tests-build.log
    exit /b 1
)
if not defined VSTEST (
    echo [build] 没有 vstest.console.exe，跳过跑测试
    exit /b 1
)
echo.
echo [build] === 跑单测 ===
"!VSTEST!" "src\WinAgent.Tests\bin\Release\net472\WinAgent.Tests.dll" /Platform:x64 /Logger:"console;verbosity=normal"
rem vstest 会把控制台代码页改成 UTF-8，跑完立刻改回来，否则后面的中文全是乱码
chcp 936 >nul 2>nul
if errorlevel 1 (
    echo.
    echo [build] 单测有失败项
    exit /b 1
)
echo.
echo [build] 单测全部通过
exit /b 0

rem ============================================================
rem  编译插件并铺进宿主
rem   commandcode 的 csproj 接了 DeployToHost 开关，直接铺；
rem   sql 没接，编完手工拷 dist。
rem   （2026-11-05 插件退场：zcode/opencode-free/opencode-zen/excel/doctest 已删除）
rem ============================================================
:BuildPlugins
set "PCFG=%~1"
set "PLUGFAIL=0"
set "HOSTPLUGDIR=src\WinAgent\bin\!PCFG!\plugins"
echo.
echo [build] === 编译插件 [%PCFG%] 铺进 bin\!PCFG!\plugins ===

for %%P in (
    src\plugins\commandcode\WinAgent.CommandCode.Plugin\WinAgent.CommandCode.Plugin.csproj
) do (
    echo   - %%~nP
    "!MSBUILD!" "%%P" /t:Build /restore /p:Configuration=!PCFG! /p:DeployToHost=true /nologo !MSGV! /m /nodeReuse:false "/flp:LogFile=%LOGDIR%\plugin-%%~nP.log;Verbosity=normal"
    if errorlevel 1 set "PLUGFAIL=1"
)

echo   - WinAgent.Sql.Plugin [右栏容器化 B 期迁出]
"!MSBUILD!" "src\plugins\sql\WinAgent.Sql.Plugin\WinAgent.Sql.Plugin.csproj" /t:Build /restore /p:Configuration=!PCFG! /nologo !MSGV! /m /nodeReuse:false "/flp:LogFile=%LOGDIR%\plugin-sql.log;Verbosity=normal"
if errorlevel 1 set "PLUGFAIL=1"
call :CopyDist sql

echo.
if "!PLUGFAIL!"=="1" (
    echo [build] 插件：有失败项，见 %LOGDIR%\plugin-*.log
    exit /b 1
)
echo [build] 插件：全部编好并铺到位
if exist "!HOSTPLUGDIR!" dir /b "!HOSTPLUGDIR!"
exit /b 0

:CopyDist
set "PID=%~1"
set "SRCDIST="
if /i "!PID!"=="sql"     set "SRCDIST=src\plugins\sql\WinAgent.Sql.Plugin\bin\!PCFG!\net472\dist\sql"
if not exist "!SRCDIST!" (
    echo     ! 没找到 !SRCDIST!
    set "PLUGFAIL=1"
    exit /b 1
)
if not exist "!HOSTPLUGDIR!\!PID!" mkdir "!HOSTPLUGDIR!\!PID!" >nul 2>nul
xcopy "!SRCDIST!\*" "!HOSTPLUGDIR!\!PID!\" /E /I /Q /Y >nul
if errorlevel 1 (
    echo     ! 拷 !PID! 失败
    set "PLUGFAIL=1"
    exit /b 1
)
echo     - !PID! 已铺好
exit /b 0

rem ============================================================
rem  运行中 exe 让位 / 产物补拷
rem ============================================================
:FreeHostExe
set "HCFG=%~1"
set "BINDIR=src\WinAgent\bin\!HCFG!"
set "UNLOCK=tools\dev\build-unlock.ps1"
if exist "!UNLOCK!" (
    powershell -NoProfile -ExecutionPolicy Bypass -File "!UNLOCK!" -BinDir "!BINDIR!"
    if errorlevel 1 (
        echo [build] 有二进制被独占且无法重命名，请关掉 WinAgent 后重试
        exit /b 1
    )
    exit /b 0
)
rem 兜底：没有 PowerShell 助手时只让 exe 让位（dll 被占用时仍可能报 MSB3021/3027）
set "BINEXE=!BINDIR!\WinAgent.exe"
if not exist "!BINEXE!" exit /b 0
tasklist /fi "imagename eq WinAgent.exe" /nh 2>nul | findstr /i "WinAgent.exe" >nul
if errorlevel 1 exit /b 0
echo [build] 宿主正在运行 —— 让它让位，不用关窗口
move /Y "!BINEXE!" "!BINDIR!\WinAgent.prev.exe" >nul
if errorlevel 1 (
    echo [build] 改名失败：权限不足或文件被独占，请手动关掉 WinAgent 后重试
    exit /b 1
)
echo [build] 已改名 bin\!HCFG!\WinAgent.exe 为 WinAgent.prev.exe，新产物会直接落到位
exit /b 0

:EnsureHostExe
set "HCFG=%~1"
set "BINDIR=src\WinAgent\bin\!HCFG!"
set "OBJEXE=src\WinAgent\obj\!HCFG!\WinAgent.exe"
if exist "!BINDIR!\WinAgent.exe" exit /b 0
if exist "!OBJEXE!" (
    copy /Y "!OBJEXE!" "!BINDIR!\WinAgent.exe" >nul
    echo [build] 增量编译跳过了拷贝，已从 obj 补拷 exe
    exit /b 0
)
exit /b 0

:RestoreOldHostExe
set "HCFG=%~1"
set "BINDIR=src\WinAgent\bin\!HCFG!"
if exist "!BINDIR!\WinAgent.exe" exit /b 0
if not exist "!BINDIR!\*.prev" exit /b 0
if exist "tools\dev\build-unlock.ps1" (
    powershell -NoProfile -ExecutionPolicy Bypass -File "tools\dev\build-unlock.ps1" -BinDir "!BINDIR!" -Restore
) else (
    copy /Y "!BINDIR!\WinAgent.prev.exe" "!BINDIR!\WinAgent.exe" >nul
)
echo [build] 已把旧产物恢复回去（新版本没编出来，别丢可运行的副本）
exit /b 0

rem ============================================================
rem  工具定位
rem ============================================================
:FindTools
set "MSBUILD="
set "VSTEST="
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if exist "!VSWHERE!" (
    for /f "usebackq delims=" %%i in (`""!VSWHERE!" -latest -products * -requires Microsoft.Component.MSBuild -find MSBuild\**\Bin\MSBuild.exe"`) do if not defined MSBUILD set "MSBUILD=%%i"
    for /f "usebackq delims=" %%i in (`""!VSWHERE!" -latest -products * -find **\TestPlatform\vstest.console.exe"`) do if not defined VSTEST set "VSTEST=%%i"
)
if not defined MSBUILD (
    for /d %%a in ("%ProgramFiles%\Microsoft Visual Studio\*") do (
        for /d %%b in ("%%a\*") do (
            if not defined MSBUILD if exist "%%b\MSBuild\Current\Bin\MSBuild.exe" set "MSBUILD=%%b\MSBuild\Current\Bin\MSBuild.exe"
        )
    )
)
if not defined MSBUILD (
    for /d %%a in ("%ProgramFiles(x86)%\Microsoft Visual Studio\*") do (
        for /d %%b in ("%%a\*") do (
            if not defined MSBUILD if exist "%%b\MSBuild\Current\Bin\MSBuild.exe" set "MSBUILD=%%b\MSBuild\Current\Bin\MSBuild.exe"
        )
    )
)
exit /b 0

rem ============================================================
rem  收尾
rem ============================================================
:Fail
set "FAILED=1"

:Done
echo.
if "!FAILED!"=="1" (
    echo [build] 结果：失败
) else (
    echo [build] 结果：成功
    echo [build] 日志：%LOGDIR%
)
popd
if "%~1"=="" pause
if defined OLDCP chcp !OLDCP! >nul 2>nul
endlocal & exit /b !FAILED!
