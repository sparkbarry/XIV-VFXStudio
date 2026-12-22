@echo off
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0make.ps1" -Round 2 %*
pause
