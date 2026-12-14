@echo off
setlocal
cd /d "%~dp0.." || exit /b 1
rem Prefer the SDK selected by global.json. The optional local SDK belongs to this checkout only.
dotnet --version >nul 2>&1 && goto :ready
if not exist ".tmp\ingestion-qa\dotnet\dotnet.exe" goto :missing
set "DOTNET_ROOT=%CD%\.tmp\ingestion-qa\dotnet"
set "DOTNET_CLI_HOME=%CD%\.tmp\ingestion-qa\cli"
set "PATH=%DOTNET_ROOT%;%PATH%"
dotnet --version >nul 2>&1 || goto :missing
:ready
if /i "%~1"=="--check" (
    dotnet --version
    exit /b 0
)
set "PS=powershell"
where pwsh >nul 2>&1 && set "PS=pwsh"
%PS% -NoProfile -ExecutionPolicy Bypass -File "tools\Launch-Library.ps1" %*
if "%errorlevel%"=="0" exit /b 0
echo Launch failed. Check the messages above.
pause
exit /b 1
:missing
echo Install the .NET 10 SDK required by global.json.
if /i not "%~1"=="--check" pause
exit /b 1
