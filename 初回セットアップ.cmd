@echo off
title PortableView Setup - .NET 8 Runtime Check
echo ============================================
echo  PortableView Setup  (.NET 8 Runtime Check)
echo ============================================
echo.
echo Checking for .NET 8 Desktop Runtime ...
echo.

where dotnet >nul 2>&1
if errorlevel 1 goto NOTFOUND
dotnet --list-runtimes 2>nul | findstr /C:"Microsoft.WindowsDesktop.App 8." >nul
if errorlevel 1 goto NOTFOUND

echo [OK] .NET 8 Desktop Runtime is already installed.
echo      You can run PortableView.exe now.
echo.
pause
exit /b

:NOTFOUND
echo [NOT FOUND] .NET 8 Desktop Runtime is not installed.
echo.
echo It can be installed automatically using winget
echo (the standard Windows package installer).
echo.
set /p ANS=Install now? (Y/N):
if /i not "%ANS%"=="Y" goto MANUAL

echo.
winget install --id Microsoft.DotNet.DesktopRuntime.8 -e --accept-source-agreements
if errorlevel 1 goto MANUAL
echo.
echo Done. You can run PortableView.exe now.
pause
exit /b

:MANUAL
echo.
echo Manual install: download ".NET Desktop Runtime 8.0" (Windows x64) from:
echo https://dotnet.microsoft.com/ja-jp/download/dotnet/8.0
start https://dotnet.microsoft.com/ja-jp/download/dotnet/8.0
pause
