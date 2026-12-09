@echo off
rem Origin: Highway, scripts/run.bat (spec 002 design § 7).
setlocal
set "SCRIPT_DIR=%~dp0"
set "ROOT_DIR=%SCRIPT_DIR%..\"

if exist "%ROOT_DIR%bin\stowdbs.exe" (
    "%ROOT_DIR%bin\stowdbs.exe" --config "%ROOT_DIR%config\stowdb.json" %*
) else (
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT_DIR%run.ps1" %*
)
exit /b %ERRORLEVEL%
