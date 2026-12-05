@echo off
cd /d "%~dp0"
if not exist ".venv\Scripts\python.exe" (
  echo Run StartAI.cmd once to set up Python, then reopen this file.
  pause
  exit /b 1
)
".venv\Scripts\python.exe" -B -u sprite_lab.py
pause
