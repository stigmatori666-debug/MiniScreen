using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace MiniScreen.Device;

/// <summary>COM-порт через Windows API, чтобы не тянуть внешние пакеты.</summary>
public sealed class ComPort : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Dcb
    {
        public uint Length, BaudRate, Flags;
        public ushort Reserved, XonLim, XoffLim;
        public byte ByteSize, Parity, StopBits;
        public byte XonChar, XoffChar, ErrorChar, EofChar, EvtChar;
        public ushort Reserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Timeouts { public uint ReadInterval, ReadMultiplier, ReadConstant, WriteMultiplier, WriteConstant; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetCommState(SafeFileHandle h, ref Dcb dcb);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetCommState(SafeFileHandle h, ref Dcb dcb);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetCommTimeouts(SafeFileHandle h, ref Timeouts t);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool ReadFile(SafeFileHandle h, byte[] buffer, int count, out int read, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool WriteFile(SafeFileHandle h, byte[] buffer, int count, out int written, IntPtr overlapped);

    private readonly SafeFileHandle _handle;

    public ComPort(string name)
    {
        SafeFileHandle Open() => CreateFile($@"\\.\{name}", 0xC0000000, 0, IntPtr.Zero, 3, 0, IntPtr.Zero);
        _handle = Open();
        // Порт занят заводской программой: двум сразу экран не отдать, закрываем её и пробуем ещё раз.
        if (_handle.IsInvalid && CloseFactoryProgram()) _handle = Open();
        if (_handle.IsInvalid) Fail($"Не открылся {name} (закройте PC Monitor)");
        var dcb = new Dcb { Length = (uint)Marshal.SizeOf<Dcb>() };
        if (!GetCommState(_handle, ref dcb)) Fail("Порт не настроился");
        dcb.BaudRate = 115200;
        dcb.ByteSize = 8;
        dcb.Parity = 0;
        dcb.StopBits = 0;
        dcb.Flags = 1 | (1u << 12); // binary, RTS включён, DTR выключен — как у PC Monitor
        if (!SetCommState(_handle, ref dcb)) Fail("Порт не настроился");
        var timeouts = new Timeouts { ReadInterval = uint.MaxValue, ReadMultiplier = uint.MaxValue, ReadConstant = 100, WriteConstant = 1000 };
        if (!SetCommTimeouts(_handle, ref timeouts)) Fail("Порт не настроился");
    }

    private static bool CloseFactoryProgram()
    {
        var closed = false;
        foreach (var process in System.Diagnostics.Process.GetProcesses())
            using (process)
            {
                if (!process.ProcessName.StartsWith("PCMonitor", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    process.Kill();
                    closed |= process.WaitForExit(3000);
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException)
                {
                    Console.Error.WriteLine($"Не удалось закрыть {process.ProcessName}: {e.Message}");
                }
            }
        return closed;
    }

    private void Fail(string message)
    {
        var error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
        _handle.Dispose();
        throw new IOException($"{message}: {error}");
    }

    public void Write(byte[] data) => Write(data, data.Length);

    public void Write(byte[] data, int count)
    {
        if (!WriteFile(_handle, data, count, out var written, IntPtr.Zero) || written != count)
            throw new IOException("Экран не принял данные");
    }

    public int Read(byte[] buffer)
    {
        if (!ReadFile(_handle, buffer, buffer.Length, out var read, IntPtr.Zero))
            throw new IOException("Связь с экраном прервалась");
        return read;
    }

    /// <summary>Номер порта экрана по его USB-идентификатору.</summary>
    public static string? FindScreen()
    {
        using var device = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB\VID_1234&PID_5678&MI_00");
        // В реестре остаются и старые номера, берём только тот, что есть сейчас.
        using var active = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
        var present = active?.GetValueNames().Select(n => active.GetValue(n) as string).ToHashSet() ?? new();
        foreach (var instance in device?.GetSubKeyNames() ?? Array.Empty<string>())
        {
            using var parameters = device!.OpenSubKey($@"{instance}\Device Parameters");
            if (parameters?.GetValue("PortName") is string port && present.Contains(port)) return port;
        }
        return null;
    }

    public void Dispose() => _handle.Dispose();
}
