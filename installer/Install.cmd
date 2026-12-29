@echo off
rem Double-click to install NetScope for the current user. Options are passed to Install.ps1.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install.ps1" %*
pause
