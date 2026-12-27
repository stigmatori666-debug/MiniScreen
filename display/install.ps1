# Ставит виртуальный монитор 1024x600 (Virtual Display Driver) и обновляет помощника датчиков,
# который отключает монитор, если программа закрыта. Убрать: uninstall.ps1.
$ErrorActionPreference = 'Stop'
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole('Administrators')) {
    Start-Process powershell -Verb RunAs -Wait -WindowStyle Hidden -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    return
}
$log = Join-Path $PSScriptRoot '..\data\display-install.log'
New-Item -ItemType Directory -Force (Split-Path $log) | Out-Null
Start-Transcript $log -Force | Out-Null
try {
    $driver = 'D:\Claude\installers\vdd\x64'
    foreach ($file in 'MttVDD.cat', 'MttVDD.dll') {
        $signature = Get-AuthenticodeSignature (Join-Path $driver $file)
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'CN=SignPath Foundation') { throw "Подпись $file не та" }
    }
    New-Item -ItemType Directory -Force C:\VirtualDisplayDriver | Out-Null
    Copy-Item (Join-Path $PSScriptRoot 'vdd_settings.xml') C:\VirtualDisplayDriver\vdd_settings.xml -Force

    Add-Type @'
using System; using System.ComponentModel; using System.Runtime.InteropServices;
public static class Root {
    [StructLayout(LayoutKind.Sequential)] public struct Info { public int cbSize; public Guid Class; public int DevInst; public IntPtr Reserved; }
    [DllImport("setupapi.dll", SetLastError=true)] static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid cls, IntPtr parent);
    [DllImport("setupapi.dll", SetLastError=true, CharSet=CharSet.Unicode)] static extern bool SetupDiCreateDeviceInfo(IntPtr set, string name, ref Guid cls, string description, IntPtr parent, int flags, ref Info info);
    [DllImport("setupapi.dll", SetLastError=true, CharSet=CharSet.Unicode)] static extern bool SetupDiSetDeviceRegistryProperty(IntPtr set, ref Info info, int property, byte[] value, int size);
    [DllImport("setupapi.dll", SetLastError=true)] static extern bool SetupDiCallClassInstaller(int function, IntPtr set, ref Info info);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("newdev.dll", SetLastError=true, CharSet=CharSet.Unicode)] static extern bool UpdateDriverForPlugAndPlayDevices(IntPtr window, string id, string inf, int flags, out bool reboot);
    static void Check(bool ok) { if (!ok) throw new Win32Exception(); }
    public static void Create(string id) {
        Guid display = new Guid("4d36e968-e325-11ce-bfc1-08002be10318");
        IntPtr set = SetupDiCreateDeviceInfoList(ref display, IntPtr.Zero);
        Check(set != new IntPtr(-1));
        try {
            Info info = new Info(); info.cbSize = Marshal.SizeOf(typeof(Info));
            Check(SetupDiCreateDeviceInfo(set, "Display", ref display, null, IntPtr.Zero, 1, ref info));
            byte[] ids = System.Text.Encoding.Unicode.GetBytes(id + "\0\0");
            Check(SetupDiSetDeviceRegistryProperty(set, ref info, 1, ids, ids.Length));
            Check(SetupDiCallClassInstaller(0x19, set, ref info));
        } finally { SetupDiDestroyDeviceInfoList(set); }
    }
    public static bool Update(string id, string inf) { bool reboot; Check(UpdateDriverForPlugAndPlayDevices(IntPtr.Zero, id, inf, 1, out reboot)); return reboot; }
}
'@
    # Остаток неудачной первой попытки: устройство с испорченным именем (по букве на строку).
    foreach ($bad in Get-PnpDevice -Class Display -ErrorAction SilentlyContinue | Where-Object InstanceId -like 'ROOT\DISPLAY\*') {
        $ids = (Get-PnpDeviceProperty -InstanceId $bad.InstanceId -KeyName DEVPKEY_Device_HardwareIds).Data -join ''
        if ($ids -eq 'Root\MttVDD' -and -not $bad.FriendlyName) { pnputil /remove-device $bad.InstanceId }
    }
    $exists = Get-PnpDevice -Class Display -ErrorAction SilentlyContinue | Where-Object FriendlyName -eq 'Virtual Display Driver'
    if (-not $exists) { [Root]::Create('Root\MttVDD') }
    "Перезагрузка нужна: $([Root]::Update('Root\MttVDD', (Join-Path $driver 'MttVDD.inf')))"

    # Помощник датчиков заодно следит, чтобы монитор не оставался без программы.
    $target = Join-Path $env:ProgramFiles 'MiniScreen\Sensors'
    Get-Process MiniScreen.Sensors -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep 1
    Copy-Item (Join-Path $PSScriptRoot '..\helper\bin\Release\net472\*') $target -Recurse -Force
    Start-ScheduledTask 'MiniScreen Sensors'
    'Готово'
}
catch { "Ошибка: $_" }
finally { Stop-Transcript | Out-Null }
