@echo off
setlocal
powershell.exe -NoLogo -NoProfile -File "%~dp0Runtime-Setup.ps1" -Action Uninstall
set "GIS_AGENT_EXIT=%errorlevel%"
pause
exit /b %GIS_AGENT_EXIT%
