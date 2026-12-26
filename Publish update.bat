@echo off
title Publish an update
cd /d "%~dp0"
python publish.py
echo.
pause
