# Writes one 4096-byte block to the screen card, only if the card holds the expected bytes.
# -Restore puts the original block back.
param([switch]$Restore)
$ErrorActionPreference = 'Stop'
$dir = 'D:\Claude\MiniScreen-backup'
$log = Join-Path $dir 'patch\write.log'
function Write-Log($text) { "$(Get-Date -Format HH:mm:ss) $text" | Out-File $log -Append -Encoding utf8 }
try {
    if (-not (Select-String -Path (Join-Path $dir 'backup.log') -Pattern 'OK verified' -Quiet)) { throw 'Backup is not verified' }
    $disk = Get-Disk -Number 2
    if ($disk.BusType -ne 'USB' -or $disk.Size -ne 4026531840 -or $disk.IsBoot -or $disk.IsSystem) { throw 'Disk 2 is not the screen card' }
    $offset = 150974464
    $original = [IO.File]::ReadAllBytes("$dir\patch\block.original")
    $patched = [IO.File]::ReadAllBytes("$dir\patch\block.patched")
    if ($original.Length -ne 4096 -or $patched.Length -ne 4096) { throw 'Bad block file' }
    $expect = $original; $new = $patched
    if ($Restore) { $expect = $patched; $new = $original }
    Add-Type -TypeDefinition @'
using System; using System.IO; using System.Runtime.InteropServices; using Microsoft.Win32.SafeHandles;
public static class CardBlock {
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string n, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr t);
    public static FileStream Open(bool write) {
        var h = CreateFile(@"\\.\PhysicalDrive2", write ? 0xC0000000 : 0x80000000, 3, IntPtr.Zero, 3, write ? 0x80000000u : 0u, IntPtr.Zero);
        if (h.IsInvalid) throw new IOException("open failed " + Marshal.GetLastWin32Error());
        return new FileStream(h, write ? FileAccess.ReadWrite : FileAccess.Read, 1);
    }
}
'@
    function Read-Block($stream) {
        $buffer = New-Object byte[] 4096
        $null = $stream.Seek($offset, 'Begin')
        if ($stream.Read($buffer, 0, 4096) -ne 4096) { throw 'Short read' }
        , $buffer
    }
    $s = [CardBlock]::Open($true)
    try {
        $now = Read-Block $s
        if ([Convert]::ToBase64String($now) -ne [Convert]::ToBase64String($expect)) { throw 'Card block differs from the expected bytes, nothing written' }
        $null = $s.Seek($offset, 'Begin'); $s.Write($new, 0, 4096); $s.Flush()
    } finally { $s.Close() }
    $r = [CardBlock]::Open($false)
    try { $after = Read-Block $r } finally { $r.Close() }
    if ([Convert]::ToBase64String($after) -ne [Convert]::ToBase64String($new)) { throw 'Read back does not match' }
    Write-Log "OK written (restore=$Restore)"
} catch { Write-Log "ERROR $_" }
