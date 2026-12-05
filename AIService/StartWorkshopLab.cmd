@echo off
cd /d "%~dp0"
if not exist ".venv\Scripts\python.exe" (
  echo Run StartAI.cmd once to set up Python, then reopen this file.
  pause
  exit /b 1
)
start "" http://127.0.0.1:8768/workshop
".venv\Scripts\python.exe" -B -u server.py
pause
