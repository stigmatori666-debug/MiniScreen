# Ставит датчики: драйвер PawnIO и маленькую программу, которая запускается при входе в Windows.
# Убрать всё обратно: uninstall.ps1. Окно Windows попросит права администратора один раз.
$ErrorActionPreference = 'Stop'
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole('Administrators')) {
    Start-Process powershell -Verb RunAs -Wait -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    return
}
$log = Join-Path $PSScriptRoot '..\data\sensors-install.log'
New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null
Start-Transcript $log -Force | Out-Null
try {
    $driver = 'D:\Claude\installers\pawnio\PawnIO_setup.exe'
    $signature = Get-AuthenticodeSignature $driver
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'CN=namazso\.eu') { throw 'Подпись установщика PawnIO не та' }
    if (-not (Get-Service PawnIO -ErrorAction SilentlyContinue)) {
        $setup = Start-Process $driver -ArgumentList '-install', '-silent' -Wait -PassThru
        "PawnIO: код $($setup.ExitCode)"
    }

    # Программа с правами администратора лежит там, куда без прав ничего не подложить.
    $target = Join-Path $env:ProgramFiles 'MiniScreen\Sensors'
    Get-Process MiniScreen.Sensors -ErrorAction SilentlyContinue | Stop-Process -Force
    Get-Process PresentMon -ErrorAction SilentlyContinue | Where-Object Path -like "$target\*" | Stop-Process -Force
    New-Item -ItemType Directory -Force $target | Out-Null
    $frames = 'D:\Claude\installers\presentmon\PresentMon.exe'
    if (Test-Path $frames) {
        $signature = Get-AuthenticodeSignature $frames
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'CN=Intel Corporation') { throw 'Подпись PresentMon не та' }
        Start-Sleep 1
        Copy-Item $frames $target -Force
    }
    Copy-Item (Join-Path $PSScriptRoot 'bin\Release\net472\*') $target -Recurse -Force

    $action = New-ScheduledTaskAction -Execute (Join-Path $target 'MiniScreen.Sensors.exe')
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User "$env:USERDOMAIN\$env:USERNAME"
    $principal = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -LogonType Interactive -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit 0 -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)
    Register-ScheduledTask 'MiniScreen Sensors' -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null
    Start-ScheduledTask 'MiniScreen Sensors'
    'Готово'
}
catch { "Ошибка: $_" }
finally { Stop-Transcript | Out-Null }
