@echo off
cd /d "%~dp0"
if exist "D:\Claude\dotnet\dotnet.exe" (
  "D:\Claude\dotnet\dotnet.exe" run -c Release
) else (
  dotnet run -c Release
)
pause
