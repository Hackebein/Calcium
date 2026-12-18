@echo off
setlocal EnableExtensions DisableDelayedExpansion
set "action=install"
if /i "%~1"=="--uninstall" (
    set "action=uninstall"
    shift /1
)
call :setup "%~1"
set "result=%errorlevel%"
echo.
pause
exit /b %result%

:setup
set "vr=%~1"
if not defined vr for /f "tokens=2,*" %%a in ('reg query "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 250820" /v InstallLocation /reg:64 2^>nul') do if "%%a"=="REG_SZ" set "vr=%%b"
if not defined vr for /f "tokens=2,*" %%a in ('reg query "HKCU\Software\Valve\Steam" /v SteamPath 2^>nul') do if "%%a"=="REG_SZ" set "vr=%%b\steamapps\common\SteamVR"
if not defined vr for /f "tokens=2,*" %%a in ('reg query "HKLM\SOFTWARE\Valve\Steam" /v InstallPath /reg:32 2^>nul') do if "%%a"=="REG_SZ" set "vr=%%b\steamapps\common\SteamVR"
if not defined vr goto missing
if not exist "%vr%\bin\win64\vrserver.exe" goto missing

"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -Command "if (Get-Process vrserver -ErrorAction SilentlyContinue) {exit 1}"
if errorlevel 1 (
    echo Quit SteamVR before changing CalciumTray, then try again.
    exit /b 1
)

set "src=%~dp001calcium"
set "dest=%vr%\drivers\01calcium"
set "files=driver.vrdrivermanifest settings\default.vrsettings bin\win64\driver_01calcium.dll"
for %%f in (%files%) do if exist "%dest%\%%f\" goto failed
if "%action%"=="uninstall" goto remove
for %%f in (%files%) do if not exist "%src%\%%f" (
    echo Extract the entire CalciumTray ZIP before installing.
    exit /b 1
)
for %%d in (bin\win64 settings) do if not exist "%dest%\%%d\" (
    mkdir "%dest%\%%d" || goto failed
)
for %%f in (%files%) do (
    copy /b /y "%src%\%%f" "%dest%\%%f" >nul || goto failed
)
echo CalciumTray installed. Start SteamVR and look for the icon in the Windows tray.
exit /b 0

:remove
for %%f in (%files%) do if exist "%dest%\%%f" (
    del /q "%dest%\%%f"
    if exist "%dest%\%%f" goto failed
)
rem Non-recursive removal leaves folders containing other files alone.
for %%d in (bin\win64 bin settings) do rd "%dest%\%%d" 2>nul
rd "%dest%" 2>nul
echo CalciumTray removed. Your calibration and settings were kept.
exit /b 0

:missing
echo SteamVR was not found. Drag your SteamVR folder onto this script.
exit /b 1

:failed
echo Could not %action% CalciumTray. Check write access to "%dest%".
exit /b 1
