@echo off
setlocal
if not defined TASKKILLER_ZIG set "TASKKILLER_ZIG=zig.exe"
if /I "%TASKKILLER_ZIG%"=="zig.exe" (
    where zig.exe >nul 2>nul
    if errorlevel 1 (
        echo [ERROR] Zig was not found. Add zig.exe to PATH or set TASKKILLER_ZIG.
        exit /b 1
    )
)
pushd "%~dp0"
if errorlevel 1 exit /b 1
set "TASKKILLER_RESOURCE=%TEMP%\taskkiller-%RANDOM%-%RANDOM%.res"
set "TASKKILLER_ICON="
if exist "app.ico" set "TASKKILLER_ICON=/d TASKKILLER_ICON"
"%TASKKILLER_ZIG%" rc /nologo %TASKKILLER_ICON% /fo "%TASKKILLER_RESOURCE%" NativeMain.rc
if errorlevel 1 (
    popd
    exit /b 1
)
set "TASKKILLER_FLAGS=-target x86-windows-gnu -std=c++17 -Os -s -fno-exceptions -fno-rtti -municode -Wl,--subsystem,windows"
"%TASKKILLER_ZIG%" c++ %TASKKILLER_FLAGS% ^
    NativeMain.cpp NativeMainSupport.cpp NativeTaskbar.cpp NativeHandoff.cpp "%TASKKILLER_RESOURCE%" -o taskkiller.exe ^
    -loleacc -loleaut32 -lole32 -luser32 -lshell32 -lpsapi -lgdi32 -lcomctl32 -luxtheme -ldwmapi -ladvapi32
set "TASKKILLER_RESULT=%ERRORLEVEL%"
del "%TASKKILLER_RESOURCE%"
popd
if not "%TASKKILLER_RESULT%"=="0" exit /b %TASKKILLER_RESULT%
pushd "%~dp0"
"%TASKKILLER_ZIG%" c++ %TASKKILLER_FLAGS% NativeTray.cpp NativeTaskbar.cpp NativeHandoff.cpp -o taskkiller-tray.exe ^
    -loleacc -loleaut32 -lole32 -luser32 -lshell32 -lpsapi
set "TASKKILLER_RESULT=%ERRORLEVEL%"
popd
if not "%TASKKILLER_RESULT%"=="0" exit /b %TASKKILLER_RESULT%
echo [OK] Built %~dp0taskkiller.exe
echo [OK] Built %~dp0taskkiller-tray.exe
