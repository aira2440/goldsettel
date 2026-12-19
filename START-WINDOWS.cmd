@echo off
setlocal
cd /d "%~dp0"
chcp 65001 >nul
where dotnet >nul 2>&1
if errorlevel 1 (
  echo Install ASP.NET Core Runtime 10 before running.
  pause
  exit /b 1
)
if not exist "app\GoldSettle.dll" (
  echo Published app folder is missing.
  pause
  exit /b 1
)
if not exist "goldsettle.local.json" (
  if not exist "goldsettle.example.json" (
    echo Put goldsettle.example.json next to this launcher.
    pause
    exit /b 1
  )
  copy /y "goldsettle.example.json" "goldsettle.local.json" >nul
  if errorlevel 1 (
    echo Could not create goldsettle.local.json.
    pause
    exit /b 1
  )
  echo Enter your token in goldsettle.local.json, save it, and run this file again.
  echo For offline mode leave the token empty.
  start "" notepad.exe "%~dp0goldsettle.local.json"
  pause
  exit /b 0
)
set "GOLDSETTLE_CONFIG=%~dp0goldsettle.local.json"
cd app
dotnet GoldSettle.dll
set "GOLDSETTLE_EXIT=%ERRORLEVEL%"
pause
exit /b %GOLDSETTLE_EXIT%
