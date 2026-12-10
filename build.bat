@echo off
setlocal
set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" (
    echo [ERROR] csc.exe not found at %CSC%
    exit /b 1
)
set ICON_ARG=
if exist "%~dp0app.ico" (
    set ICON_ARG=/win32icon:"%~dp0app.ico"
)
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ %ICON_ARG% /out:"%~dp0taskkiller.exe" ^
    /reference:System.dll ^
    /reference:System.Drawing.dll ^
    /reference:System.Windows.Forms.dll ^
    "%~dp0Program.cs" "%~dp0MainForm.cs" "%~dp0ModernControls.cs" "%~dp0ProcessInspector.cs" "%~dp0HotkeySupport.cs"
if errorlevel 1 exit /b %errorlevel%
echo [OK] Built %~dp0taskkiller.exe
