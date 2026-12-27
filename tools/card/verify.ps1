# Second read of the card (read-only), compared with the saved image.
$ErrorActionPreference = 'Stop'
$dir = 'D:\Claude\MiniScreen-backup'
$log = Join-Path $dir 'backup.log'
function Write-Log($text) { "$(Get-Date -Format HH:mm:ss) $text" | Out-File $log -Append -Encoding utf8 }
try {
    $disk = Get-Disk -Number 2
    if ($disk.BusType -ne 'USB' -or $disk.Size -ne 4026531840 -or $disk.IsBoot -or $disk.IsSystem) { throw 'Disk 2 is not the screen card' }
    $code = [regex]::Match((Get-Content "$PSScriptRoot\backup.ps1" -Raw -Encoding UTF8), "(?s)-TypeDefinition @'\r?\n(.*?)\r?\n'@").Groups[1].Value
    Add-Type -TypeDefinition $code
    Write-Log 'Verify: reading the card again'
    $second = [CardReader]::Copy('\\.\PhysicalDrive2', $disk.Size, [NullString]::Value)
    $first = (Get-FileHash (Join-Path $dir 'card-original.img') -Algorithm SHA256).Hash
    if ($first -ne $second) { throw "Mismatch: image $first card $second" }
    (Get-Item (Join-Path $dir 'card-original.img')).IsReadOnly = $true
    Write-Log "OK verified $first"
} catch { Write-Log "ERROR $_" }
