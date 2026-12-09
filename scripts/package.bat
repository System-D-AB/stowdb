@echo off
rem Origin: Highway, scripts/package.bat (spec 002 design § 7).
setlocal
set "SCRIPT_DIR=%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT_DIR%package.ps1" %*
exit /b %ERRORLEVEL%
