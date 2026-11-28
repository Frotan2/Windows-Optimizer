@echo off
powershell.exe -NoProfile -STA -File "%~dp0Guardian.ps1"
if errorlevel 1 pause
