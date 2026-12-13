@echo off
rem Spec 020 R4.1: writes StowDB.Client's package; see pack.ps1.
setlocal
set "SCRIPT_DIR=%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT_DIR%pack.ps1" %*
exit /b %ERRORLEVEL%
