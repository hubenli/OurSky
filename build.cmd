@echo off
setlocal
cd /d "%~dp0"

set "CONFIG=Debug"
set "NORUN=0"
if /i "%~1"=="--no-run" set "NORUN=1"
if not "%~1"=="" if /i not "%~1"=="--no-run" set "CONFIG=%~1"
if /i "%~2"=="--no-run" set "NORUN=1"

where dotnet >nul 2>nul
if errorlevel 1 (
    echo [build.cmd] dotnet not found in PATH. Install .NET 10 SDK first.
    exit /b 9009
)

echo [build.cmd] Building OurSky.sln (configuration: %CONFIG%) ...
dotnet build OurSky.sln -c %CONFIG%
set "CODE=%ERRORLEVEL%"
if not "%CODE%"=="0" (
    echo [build.cmd] Build FAILED, exit code %CODE%.
    endlocal & exit /b %CODE%
)

set "EXE=src\bin\%CONFIG%\net10.0-windows10.0.19041.0\OurSky.exe"
if not exist "%EXE%" (
    echo [build.cmd] Build OK but exe not found: %EXE%
    endlocal & exit /b 1
)

if "%NORUN%"=="1" (
    echo [build.cmd] Build OK. Skipped launch.
    endlocal & exit /b 0
)

echo [build.cmd] Build OK. Starting %EXE%
start "" "%~dp0%EXE%"
endlocal & exit /b 0