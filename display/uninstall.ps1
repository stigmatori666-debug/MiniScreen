# Убирает виртуальный монитор: устройство, драйвер и его настройки.
$ErrorActionPreference = 'Stop'
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole('Administrators')) {
    Start-Process powershell -Verb RunAs -Wait -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    return
}
foreach ($device in Get-PnpDevice -Class Display -ErrorAction SilentlyContinue | Where-Object FriendlyName -eq 'Virtual Display Driver') {
    pnputil /remove-device $device.InstanceId
}
foreach ($driver in Get-WindowsDriver -Online | Where-Object OriginalFileName -like '*\mttvdd.inf') {
    pnputil /delete-driver $driver.Driver /uninstall /force
}
if (Test-Path C:\VirtualDisplayDriver) { Remove-Item C:\VirtualDisplayDriver -Recurse -Force }
