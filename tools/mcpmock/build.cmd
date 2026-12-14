@echo off
rem mcpmock build.cmd —— csc 独立构建（不入 sln）
setlocal
set CSC=%windir%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%windir%\Microsoft.NET\Framework\v4.0.30319\csc.exe
"%CSC%" -nologo -out:"%~dp0mcpmock.exe" "%~dp0mcpmock.cs"
if errorlevel 1 (
  echo MCPMOCK-BUILD-FAIL
  exit /b 1
)
echo MCPMOCK-BUILD-OK: %~dp0mcpmock.exe
endlocal
