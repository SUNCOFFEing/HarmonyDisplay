@echo off
set "APP_EXE=%~dp0win-server\HarmonyDisplay.App\bin\Release\net8.0-windows\HarmonyDisplay.App.exe"
if not exist "%APP_EXE%" (
    echo [ERROR] HarmonyDisplay.App.exe not found:
    echo %APP_EXE%
    pause
    exit /b 1
)
start "" "%APP_EXE%"
