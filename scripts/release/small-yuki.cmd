@echo off
setlocal
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0small-yuki.ps1"
exit /b %ERRORLEVEL%
