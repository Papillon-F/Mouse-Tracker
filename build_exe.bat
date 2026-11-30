@echo off
cd /d "%~dp0"
set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" (
    echo Could not find %CSC%
    exit /b 1
)

"%CSC%" /nologo /target:winexe /optimize+ ^
  /win32icon:"%~dp0data\tray_icon.ico" ^
  /out:"%~dp0MouseHeatmap_v3.exe" ^
  /reference:System.dll ^
  /reference:System.Core.dll ^
  /reference:System.Drawing.dll ^
  /reference:System.Windows.Forms.dll ^
  /reference:System.Web.Extensions.dll ^
  "%~dp0native\Program.cs" ^
  "%~dp0native\Models.cs" ^
  "%~dp0native\Win32Hook.cs" ^
  "%~dp0native\HeatmapRenderer.cs" ^
  "%~dp0native\MainForm.cs"

if %errorlevel% neq 0 exit /b %errorlevel%
echo Built %~dp0MouseHeatmap_v3.exe successfully.
