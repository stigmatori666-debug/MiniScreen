# Reads the USB descriptors of VID 1234 devices straight from the hub (read-only).
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text; using Microsoft.Win32.SafeHandles;
public static class UsbDesc {
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string n, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr t);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] i, int il, byte[] o, int ol, out int ret, IntPtr ov);
    static byte[] Descriptor(SafeFileHandle h, int port, int type, int index, int lang, int len) {
        var b = new byte[12 + len];
        BitConverter.GetBytes(port).CopyTo(b, 0);
        b[4] = 0x80; b[5] = 6;
        b[6] = (byte)index; b[7] = (byte)type;
        BitConverter.GetBytes((ushort)lang).CopyTo(b, 8);
        BitConverter.GetBytes((ushort)len).CopyTo(b, 10);
        int ret;
        if (!DeviceIoControl(h, 0x220410, b, b.Length, b, b.Length, out ret, IntPtr.Zero)) return null;
        var d = new byte[Math.Max(0, ret - 12)]; Array.Copy(b, 12, d, 0, d.Length); return d;
    }
    public static string Read(string hub) {
        var sb = new StringBuilder();
        using (var h = CreateFile(hub, 0x40000000, 2, IntPtr.Zero, 3, 0, IntPtr.Zero)) {
            if (h.IsInvalid) return "";
            for (int port = 1; port <= 32; port++) {
                var info = new byte[512]; BitConverter.GetBytes(port).CopyTo(info, 0); int ret;
                if (!DeviceIoControl(h, 0x220448, info, info.Length, info, info.Length, out ret, IntPtr.Zero)) continue;
                if (BitConverter.ToUInt16(info, 4 + 8) != 0x1234) continue;
                sb.AppendLine("port " + port + " device descriptor: " + BitConverter.ToString(info, 4, 18) + " speed=" + info[23]);
                var head = Descriptor(h, port, 2, 0, 0, 9);
                if (head != null && head.Length >= 4) {
                    var cfg = Descriptor(h, port, 2, 0, 0, BitConverter.ToUInt16(head, 2));
                    sb.AppendLine("config: " + BitConverter.ToString(cfg));
                }
                for (int i = 1; i <= 3; i++) {
                    var s = Descriptor(h, port, 3, i, 0x409, 255);
                    sb.AppendLine("string " + i + ": " + (s == null || s.Length < 2 ? "(none)" : Encoding.Unicode.GetString(s, 2, s.Length - 2)));
                }
            }
        }
        return sb.ToString();
    }
}
'@
$guid = '{f18a0e88-c30c-11d0-8815-00a0c906bed8}'
Get-ChildItem "HKLM:\SYSTEM\CurrentControlSet\Control\DeviceClasses\$guid" | ForEach-Object {
    $path = '\\?\' + $_.PSChildName.Substring(4)
    [UsbDesc]::Read($path)
} | Where-Object { $_ }
