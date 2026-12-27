# Снимает полную копию карты экрана. Карта открывается только на чтение.
$ErrorActionPreference = 'Stop'
$dir = 'D:\Claude\MiniScreen-backup'
New-Item -ItemType Directory -Force $dir | Out-Null
$log = Join-Path $dir 'backup.log'
function Write-Log($text) { "$(Get-Date -Format HH:mm:ss) $text" | Out-File $log -Append -Encoding utf8 }
try {
    $disk = Get-Disk -Number 2
    if ($disk.BusType -ne 'USB' -or $disk.Size -ne 4026531840 -or $disk.IsBoot -or $disk.IsSystem) { throw "Диск 2 не похож на карту экрана" }
    Add-Type -TypeDefinition @'
using System; using System.IO; using System.Runtime.InteropServices; using Microsoft.Win32.SafeHandles; using System.Security.Cryptography;
public static class CardReader {
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string n, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr t);
    static FileStream Open(string path) {
        var h = CreateFile(path, 0x80000000 /* только чтение */, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid) throw new IOException("Не открылась карта, код " + Marshal.GetLastWin32Error());
        return new FileStream(h, FileAccess.Read, 1);
    }
    // Читает size байт карты; пишет в target (если задан) и возвращает SHA-256.
    public static string Copy(string path, long size, string target) {
        var buffer = new byte[4 * 1024 * 1024];
        using (var sha = SHA256.Create())
        using (var source = Open(path))
        using (var output = target == null ? null : new FileStream(target, FileMode.Create, FileAccess.Write)) {
            long left = size;
            while (left > 0) {
                int read = source.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                if (read <= 0) throw new IOException("Чтение оборвалось, осталось " + left);
                if (output != null) output.Write(buffer, 0, read);
                sha.TransformBlock(buffer, 0, read, null, 0);
                left -= read;
            }
            sha.TransformFinalBlock(buffer, 0, 0);
            return BitConverter.ToString(sha.Hash).Replace("-", "");
        }
    }
}
'@
    $image = Join-Path $dir 'card-original.img'
    if (Test-Path $image) { throw "Копия уже есть: $image (не затираю)" }
    Write-Log "Копирую $($disk.Size) байт"
    $first = [CardReader]::Copy('\\.\PhysicalDrive2', $disk.Size, $image)
    Write-Log "Копия готова, SHA256 $first. Перечитываю карту для проверки"
    $second = [CardReader]::Copy('\\.\PhysicalDrive2', $disk.Size, $null)
    if ($first -ne $second) { throw "Второе чтение не совпало: $second" }
    (Get-Item $image).IsReadOnly = $true
    Write-Log "OK проверено"
} catch { Write-Log "ОШИБКА $_" }
