@echo off
cd /d "%~dp0"
where pythonw >nul 2>nul
if %errorlevel%==0 (
    pythonw "%~dp0app.py" --stop
) else (
    python "%~dp0app.py" --stop
)
