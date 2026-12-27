using System;
using System.Runtime.InteropServices;
using System.Text;

namespace MiniScreen.Live;

/// <summary>
/// Виртуальный монитор 1024x600 (драйвер Virtual Display Driver): подключает и отключает его от рабочего
/// стола. Права администратора не нужны. Этот файл собирает и помощник датчиков: он отключает монитор,
/// если программа закрылась или упала, чтобы окна не остались на невидимом экране.
/// </summary>
public static class VirtualMonitor
{
    private const int Attached = 1, Primary = 4;
    private const uint Position = 0x20, Width = 0x80000, Height = 0x100000;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevicesW(string? device, uint index, byte[] info, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettingsExW(string device, int mode, byte[] settings, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int ChangeDisplaySettingsExW(string? device, byte[]? settings, IntPtr window, uint flags, IntPtr value);

    /// <summary>Имя виртуального монитора в Windows и имя основного; null, если драйвера нет.</summary>
    private static (string Name, bool Attached, string Main)? Find()
    {
        string? name = null;
        var main = "";
        var on = false;
        var info = new byte[840]; // DISPLAY_DEVICEW
        for (uint i = 0; ; i++)
        {
            Array.Clear(info, 0, info.Length);
            BitConverter.GetBytes(info.Length).CopyTo(info, 0);
            if (!EnumDisplayDevicesW(null, i, info, 0)) break;
            var device = Text(info, 4, 64);
            var flags = BitConverter.ToInt32(info, 324);
            if ((flags & Primary) != 0) main = device;
            if (name is null && Text(info, 68, 256).IndexOf("Virtual Display", StringComparison.OrdinalIgnoreCase) >= 0)
                (name, on) = (device, (flags & Attached) != 0);
        }
        return name is null ? null : (name, on, main);
    }

    private static string Text(byte[] data, int at, int length) => Encoding.Unicode.GetString(data, at, length).Split('\0')[0];

    private static byte[] Mode()
    {
        var mode = new byte[220]; // DEVMODEW
        BitConverter.GetBytes((short)220).CopyTo(mode, 68);
        return mode;
    }

    public static bool Installed => Find() is not null;

    /// <summary>Где монитор на рабочем столе; null, если он не подключён.</summary>
    public static (int X, int Y, int W, int H)? Bounds()
    {
        if (Find() is not { Attached: true } found) return null;
        var mode = Mode();
        if (!EnumDisplaySettingsExW(found.Name, -1, mode, 0)) return null;
        return (BitConverter.ToInt32(mode, 76), BitConverter.ToInt32(mode, 80), BitConverter.ToInt32(mode, 172), BitConverter.ToInt32(mode, 176));
    }

    /// <summary>Ставит монитор правее основного в размере мини-экрана.</summary>
    public static bool Attach()
    {
        if (Find() is not { } found) return false;
        if (found.Attached && Bounds() is { W: 1024, H: 600 }) return true;
        var main = Mode();
        var right = EnumDisplaySettingsExW(found.Main, -1, main, 0) ? BitConverter.ToInt32(main, 172) : 1920;
        var mode = Mode();
        BitConverter.GetBytes(Position | Width | Height).CopyTo(mode, 72);
        BitConverter.GetBytes(right).CopyTo(mode, 76);
        BitConverter.GetBytes(1024).CopyTo(mode, 172);
        BitConverter.GetBytes(600).CopyTo(mode, 176);
        return Apply(found.Name, mode);
    }

    public static void Detach()
    {
        if (Find() is not { Attached: true } found) return;
        var mode = Mode();
        BitConverter.GetBytes(Position | Width | Height).CopyTo(mode, 72);
        Apply(found.Name, mode);
    }

    // Сначала записать (1 | NORESET), потом применить всё разом.
    private static bool Apply(string name, byte[] mode) =>
        ChangeDisplaySettingsExW(name, mode, IntPtr.Zero, 0x10000001, IntPtr.Zero) == 0
        && ChangeDisplaySettingsExW(null, null, IntPtr.Zero, 0, IntPtr.Zero) == 0;
}
