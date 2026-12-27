using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace MiniScreen.Live;

/// <summary>
/// Снимает монитор или окно (даже если его закрыли другие окна, но не свёрнутое). Источник: "monitor", "window:часть заголовка" или "hwnd:номер окна".
/// Создавать и использовать в одном потоке: настоящие пиксели включаются только для него.
/// </summary>
public sealed unsafe class DesktopCapture : IPicture
{
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int Size, Width, Height; public short Planes, Bits;
        public int Compression, ImageSize, XPels, YPels, Used, Important, Color;
    }
    private delegate bool EnumProc(IntPtr window, IntPtr value);

    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr value);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder text, int max);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int fx, int fy, uint mode);

    private readonly IntPtr _window, _desktop, _memory;
    private IntPtr _bitmap, _old, _bits;
    private int _width, _height;
    private Scaler? _scaler;
    private readonly bool _second; // виртуальный монитор

    [StructLayout(LayoutKind.Sequential)] private struct CursorInfo { public int Size, Flags; public IntPtr Cursor; public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct IconInfo { public int IsIcon, HotX, HotY; public IntPtr Mask, Color; }
    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr icon, out IconInfo info);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int w, int h, uint step, IntPtr brush, uint flags);
    private (int X, int Y, int W, int H) _area;
    private long _areaAt, _seenAt = Environment.TickCount64;

    public DesktopCapture(string source)
    {
        SetThreadDpiAwarenessContext(new IntPtr(-4));
        if (source.StartsWith("window:")) _window = Find(source[7..]);
        else if (source.StartsWith("hwnd:") && long.TryParse(source[5..], out var number)) _window = new IntPtr(number);
        else if (source == "screen2") _second = true;
        else if (source != "monitor") throw new ArgumentException("Неизвестный источник картинки");
        _desktop = GetDC(IntPtr.Zero);
        _memory = CreateCompatibleDC(_desktop);
    }

    private static IntPtr Find(string title)
    {
        if (title.Trim().Length == 0) throw new ArgumentException("Нужен заголовок окна");
        foreach (var (window, text) in Windows())
            if (text.Contains(title, StringComparison.OrdinalIgnoreCase)) return window;
        throw new ArgumentException($"Окно «{title}» не найдено");
    }

    public static bool Exists(string title) => Windows().Exists(w => w.Title == title);

    /// <summary>Видимые окна, как в панели задач.</summary>
    public static List<(IntPtr Window, string Title)> Windows()
    {
        var list = new List<(IntPtr, string)>();
        EnumWindows((window, _) =>
        {
            var text = new StringBuilder(512);
            if (!IsWindowVisible(window) || GetWindowText(window, text, 512) == 0) return true;
            if ((GetWindowLong(window, -20) & 0x80) != 0) return true; // служебные панели
            if (DwmGetWindowAttribute(window, 14, out var hidden, 4) == 0 && hidden != 0) return true;
            list.Add((window, text.ToString()));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>Страница внутри окна браузера; у прочих окон — само окно.</summary>
    public static IntPtr Page(IntPtr found)
    {
        // У браузера берём только страницу, без заголовка и вкладок.
        var page = found;
        long largest = 0;
        EnumChildWindows(found, (child, _) =>
        {
            var name = new StringBuilder(128);
            GetClassName(child, name, 128);
            if (name.ToString() != "Chrome_RenderWidgetHostHWND" || !IsWindowVisible(child) || !GetWindowRect(child, out var r)) return true;
            var area = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
            if (area > largest) { largest = area; page = child; }
            return true;
        }, IntPtr.Zero);
        return page;
    }

    /// <returns>false, если окно сейчас свёрнуто: остаётся прошлый кадр.</returns>
    public bool Grab(byte[] output)
    {
        if (_second)
        {
            // Положение монитора могли поменять в настройках Windows: проверяем раз в секунду.
            if (Environment.TickCount64 - _areaAt > 1000)
            {
                _areaAt = Environment.TickCount64;
                // Пока Windows перестраивает мониторы, его на мгновение не видно: ждём, остаётся прошлый кадр.
                if (VirtualMonitor.Bounds() is { } area) (_area, _seenAt) = (area, _areaAt);
                else if (_areaAt - _seenAt > 5000) throw new IOException("Второй монитор отключён");
            }
            if (_area.W == 0) return false;
            Resize(_area.W, _area.H, _area.W, _area.H);
            if (!BitBlt(_memory, 0, 0, _area.W, _area.H, _desktop, _area.X, _area.Y, 0x40CC0020)) return false; // вместе с окнами поверх
            Cursor();
            _scaler!.Fit((byte*)_bits, _area.W * 4, output);
            return true;
        }
        if (_window == IntPtr.Zero)
        {
            int w = GetSystemMetrics(0), h = GetSystemMetrics(1);
            Resize(w, h, w, h);
            if (!BitBlt(_memory, 0, 0, w, h, _desktop, 0, 0, 0x00CC0020)) return false;
            _scaler!.Fit((byte*)_bits, w * 4, output);
            return true;
        }
        if (!GetWindowRect(_window, out var all) || !GetWindowRect(Page(_window), out var page)) throw new IOException("Окно закрыто");
        if (IsIconic(_window) || !IsWindowVisible(_window)) return false;
        int width = all.Right - all.Left, height = all.Bottom - all.Top;
        int left = Math.Max(0, page.Left - all.Left), top = Math.Max(0, page.Top - all.Top);
        int right = Math.Min(width, page.Right - all.Left), bottom = Math.Min(height, page.Bottom - all.Top);
        if (right - left < 8 || bottom - top < 8) return false;
        Resize(width, height, right - left, bottom - top);
        if (!PrintWindow(_window, _memory, 2)) return false; // 2: вместе с тем, что рисует видеокарта
        _scaler!.Fit((byte*)_bits + ((long)top * width + left) * 4, width * 4, output);
        return true;
    }

    /// <summary>Снимок экрана не содержит указатель мыши: дорисовываем его сами.</summary>
    private void Cursor()
    {
        var info = new CursorInfo { Size = sizeof(CursorInfo) };
        if (!GetCursorInfo(ref info) || info.Flags != 1) return;
        int x = info.X - _area.X, y = info.Y - _area.Y;
        if (x < -64 || y < -64 || x >= _area.W || y >= _area.H) return;
        if (!GetIconInfo(info.Cursor, out var icon)) return;
        DrawIconEx(_memory, x - icon.HotX, y - icon.HotY, info.Cursor, 0, 0, 0, IntPtr.Zero, 3);
        DeleteObject(icon.Mask);
        if (icon.Color != IntPtr.Zero) DeleteObject(icon.Color);
    }

    private void Resize(int width, int height, int shownWidth, int shownHeight)
    {
        if (_scaler is null || _scaler.SourceWidth != shownWidth || _scaler.SourceHeight != shownHeight)
            _scaler = new Scaler(shownWidth, shownHeight);
        if (_bitmap != IntPtr.Zero && (_width, _height) == (width, height)) return;
        (_width, _height) = (width, height);
        FreeBitmap();
        var info = new BitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, Bits = 32 };
        _bitmap = CreateDIBSection(_desktop, ref info, 0, out _bits, IntPtr.Zero, 0);
        if (_bitmap == IntPtr.Zero) throw new IOException("Не хватило памяти для снимка экрана");
        _old = SelectObject(_memory, _bitmap);
    }

    private void FreeBitmap()
    {
        if (_bitmap == IntPtr.Zero) return;
        SelectObject(_memory, _old);
        DeleteObject(_bitmap);
        _bitmap = IntPtr.Zero;
    }

    public void Dispose()
    {
        FreeBitmap();
        DeleteDC(_memory);
        ReleaseDC(IntPtr.Zero, _desktop);
    }
}
