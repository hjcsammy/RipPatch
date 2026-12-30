@echo off
rem ===========================================================================
rem  RipPatch one-click launcher (double-click this file)
rem
rem  First run : installs deps and builds in the background (a few minutes)
rem  After that: opens the UI directly (a few seconds)
rem
rem  A plain double-click hands off to Start.vbs, which runs through the
rem  windowless WScript host, so no terminal window stays open. Build status
rem  is shown by a dialog if preparation is needed. Passing arguments keeps
rem  the console attached so command-line export output stays visible.
rem
rem  Why .cmd + .vbs: Windows does not execute .ps1 on double-click, and the
rem  default execution policy usually blocks it. Start.vbs starts the script
rem  through WScript without creating a console. -ExecutionPolicy Bypass is
rem  applied to that process only; it does not change any system setting.
rem
rem  This file is deliberately pure ASCII: a non-ASCII .cmd name or content gets
rem  mangled by cmd.exe under the OEM code page when handed to powershell -File.
rem  The launcher script is therefore located by wildcard, never by name.
rem ===========================================================================

setlocal enableextensions

cd /d "%~dp0"

rem Prefer PowerShell 7 (pwsh); fall back to the built-in 5.1.
set "PS=powershell"
where pwsh >nul 2>nul && set "PS=pwsh"

rem There is exactly one .ps1 in the repository root; find it instead of
rem hard-coding a non-ASCII file name.
set "LAUNCHER="
for %%F in ("%~dp0*.ps1") do (
    if not defined LAUNCHER set "LAUNCHER=%%~fF"
)

if not defined LAUNCHER (
    echo.
    echo [ERROR] Could not find the launcher script ^(*.ps1^) next to this file.
    echo         Keep the .cmd launcher and the .ps1 launcher in the repo root.
    echo.
    pause
    exit /b 1
)

if "%~1"=="" (
    start "" "%SystemRoot%\System32\wscript.exe" //nologo "%~dp0Start.vbs"
    exit /b 0
)

"%PS%" -NoProfile -ExecutionPolicy Bypass -File "%LAUNCHER%" %*

if errorlevel 1 (
    echo.
    echo Launcher exited with an error.
    pause
)

endlocal
