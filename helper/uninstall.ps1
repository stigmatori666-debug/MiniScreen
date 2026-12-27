# Убирает датчики целиком: задачу, программу и драйвер PawnIO.
$ErrorActionPreference = 'Stop'
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole('Administrators')) {
    Start-Process powershell -Verb RunAs -Wait -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    return
}
Unregister-ScheduledTask 'MiniScreen Sensors' -Confirm:$false -ErrorAction SilentlyContinue
Get-Process MiniScreen.Sensors, PresentMon -ErrorAction SilentlyContinue | Stop-Process -Force
$folder = Join-Path $env:ProgramFiles 'MiniScreen'
if (Test-Path $folder) { Remove-Item $folder -Recurse -Force }
$driver = 'D:\Claude\installers\pawnio\PawnIO_setup.exe'
if ((Get-Service PawnIO -ErrorAction SilentlyContinue) -and (Test-Path $driver)) {
    Start-Process $driver -ArgumentList '-uninstall', '-silent' -Wait
}
