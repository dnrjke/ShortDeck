@echo off
chcp 65001 >nul
cd /d "%~dp0"
title ShortDeck

where npm >nul 2>&1
if errorlevel 1 (
  echo Node.js가 필요합니다.
  pause
  exit /b 1
)

if not exist node_modules call npm install
call npm run build

call :port_open
if not errorlevel 1 (
  call :open_app
  exit /b 0
)

start "ShortDeck" /b cmd /c "node server\index.mjs"

for /L %%i in (1,1,40) do (
  call :port_open
  if not errorlevel 1 goto ready
  ping -n 2 127.0.0.1 >nul
)

echo 서버가 열리지 않았습니다.
pause
exit /b 1

:ready
call :open_app
echo.
echo 이 창을 닫으면 위젯도 멈춥니다.
:hold
ping -n 3 127.0.0.1 >nul
call :port_open
if errorlevel 1 exit /b 0
goto hold

:port_open
netstat -ano | findstr "LISTENING" | findstr /C:":4741 " >nul
exit /b

:open_app
set "HOST=%~dp0host\bin\ShortDeck.exe"
if not exist "%HOST%" goto publish_host
powershell -NoProfile -Command "if ((Get-Item '%~dp0host\Program.cs','%~dp0host\ShortDeck.csproj' | Sort-Object LastWriteTime -Descending | Select-Object -First 1).LastWriteTime -gt (Get-Item '%HOST%').LastWriteTime) { exit 1 } else { exit 0 }"
if errorlevel 1 goto publish_host
goto launch_host

:publish_host
dotnet publish "%~dp0host\ShortDeck.csproj" -c Release -r win-x64 --self-contained false -o "%~dp0host\bin"
if errorlevel 1 (
  echo 창 호스트를 빌드하지 못했습니다.
  pause
  exit /b 1
)

:launch_host
start "" "%HOST%"
exit /b 0
