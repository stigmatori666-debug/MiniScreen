@echo off
rem Starts the program and opens it in the browser. If it is already running, only opens it.
title Mini-PC Monitor
cd /d "%~dp0"
set "URL=http://127.0.0.1:5599"
curl.exe -s -o nul --max-time 2 %URL%/api/live && (start "" %URL% & exit /b)
set "DOTNET=dotnet"
if exist "D:\Claude\dotnet\dotnet.exe" set "DOTNET=D:\Claude\dotnet\dotnet.exe"
start "" /b powershell -NoProfile -WindowStyle Hidden -Command "for($i=0;$i -lt 60;$i++){try{[void](Invoke-WebRequest -UseBasicParsing %URL%/api/live -TimeoutSec 2);Start-Process %URL%;break}catch{Start-Sleep 1}}"
"%DOTNET%" run -c Release
pause