@echo off
rem Starts the program and opens it in the browser. If it is already running, only opens it.
title Mini-PC Monitor
cd /d "%~dp0"
set "URL=http://127.0.0.1:5599"
curl.exe -s -o nul --max-time 2 %URL%/api/live && (start "" %URL% & exit /b)
set "DOTNET=dotnet"
if exist "D:\Claude\dotnet\dotnet.exe" set "DOTNET=D:\Claude\dotnet\dotnet.exe" & set "DOTNET_ROOT=D:\Claude\dotnet"
"%DOTNET%" build -c Release --nologo -v q || (pause & exit /b 1)
start "" "%~dp0bin\Release\net8.0-windows\MiniScreen.exe"
