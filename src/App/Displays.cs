using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace MiniScreen.App;

/// <summary>
/// «Экран на телевизор» и обратно: картинка остаётся только на выбранном экране (как «Win+P → только этот»),
/// и туда же уходит звук. Проверка без изменений: MiniScreen.exe --displays.
/// Названия берутся из Windows; телевизор ищется по части названия (настройка TvName).
/// </summary>
public static class Displays
{
    private sealed record Monitor(string Name, bool Active, bool Virtual, Path Path);

    /// <param name="toTv">true — на телевизор, false — обратно на монитор.</param>
    /// <param name="check">Только спросить у Windows, получится ли; ничего не менять.</param>
    /// <returns>Что сказать пользователю.</returns>
    public static string Switch(bool toTv, Settings settings, Action save, bool check = false)
    {
        var monitors = Monitors();
        bool IsTv(Monitor m) => m.Name.Contains(settings.TvName, StringComparison.OrdinalIgnoreCase);
        var wanted = toTv ? monitors.FirstOrDefault(IsTv)
            : monitors.FirstOrDefault(m => !IsTv(m) && m.Name == settings.MainMonitor)
              ?? monitors.FirstOrDefault(m => !IsTv(m) && !m.Virtual);
        if (wanted is null) return toTv ? "Телевизор не найден: проверьте, что он включён" : "Монитор не найден";

        var current = monitors.FirstOrDefault(m => m.Active && !m.Virtual && !IsTv(m));
        if (!check && toTv && current is not null) settings.MainMonitor = current.Name;

        if (!wanted.Active || monitors.Count(m => m.Active) > 1)
        {
            // Одна связка «источник → экран» без режимов: разрешение и частоту Windows берёт из своей памяти.
            var path = wanted.Path;
            path.Flags = 1;
            path.Source.Mode = path.Target.Mode = NoMode;
            path.Target.Rotation = 1;
            path.Target.Scaling = 128;
            path.Target.RefreshTop = path.Target.RefreshBottom = path.Target.Scanline = 0;
            var error = SetDisplayConfig(1, new[] { path }, 0, null, (check ? Validate : Apply | Save) | Supplied | AllowChanges);
            if (error != 0) return $"Windows не дала переключить экран (код {error})";
        }
        var tv = toTv ? settings.TvName : null;
        var sound = check ? Sound.Find(tv, settings) : Sound.Use(tv, settings);
        // Звук телевизора появляется в Windows через несколько секунд после картинки.
        for (var i = 0; !check && sound.Length == 0 && i < 10; i++) { Thread.Sleep(700); sound = Sound.Use(tv, settings); }
        if (!check) save();
        var where = toTv ? "на телевизоре" : "на мониторе";
        return (check ? $"Можно переключить: {wanted.Name}. " : $"Экран {where}. ") +
               (sound.Length > 0 ? (check ? "Звук: " : "Звук там же: ") + sound
                   : check ? "Звук появится после переключения" : "Звук не переключён: такого выхода нет");
    }

    /// <summary>Отчёт для проверки: что видит Windows, без изменений.</summary>
    public static string Report(Settings settings) =>
        string.Join('\n', Monitors().Select(m => $"экран: {m.Name}{(m.Active ? " (включён)" : "")}{(m.Virtual ? " (виртуальный)" : "")}"))
        + "\n" + string.Join('\n', Sound.All().Select(s => $"звук: {s.Name}{(s.Default ? " (выбран)" : "")}"))
        + "\nна телевизор: " + Switch(true, settings, () => { }, check: true)
        + "\nна монитор: " + Switch(false, settings, () => { }, check: true);

    // ── мониторы ──

    private const uint Supplied = 0x20, Validate = 0x40, Apply = 0x80, Save = 0x200, AllowChanges = 0x400, NoMode = 0xFFFFFFFF;

    [StructLayout(LayoutKind.Sequential)] private struct Luid { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential)] private struct PathSource { public Luid Adapter; public uint Id, Mode, Status; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PathTarget
    {
        public Luid Adapter; public uint Id, Mode, Technology, Rotation, Scaling, RefreshTop, RefreshBottom, Scanline; public int Available; public uint Status;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Path { public PathSource Source; public PathTarget Target; public uint Flags; }
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct Mode { public uint Type, Id; public Luid Adapter; public uint Width, Height, Format; public int X, Y; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TargetName
    {
        public uint Type, Size; public Luid Adapter; public uint Id;
        public uint Flags, Technology; public ushort Maker, Product; public uint Connector;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Friendly;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Device;
    }

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint paths, [Out] Path[] path, ref uint modes, [Out] Mode[] mode, IntPtr topology);
    [DllImport("user32.dll")] private static extern int SetDisplayConfig(uint paths, Path[]? path, uint modes, Mode[]? mode, uint flags);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref TargetName name);

    /// <summary>Все подключённые экраны, и включённые, и нет.</summary>
    private static List<Monitor> Monitors()
    {
        const uint all = 1;
        var error = GetDisplayConfigBufferSizes(all, out var p, out var m);
        var paths = new Path[p];
        var modes = new Mode[m];
        if (error == 0) error = QueryDisplayConfig(all, ref p, paths, ref m, modes, IntPtr.Zero);
        if (error != 0) throw new InvalidOperationException($"Windows не отдала список экранов (код {error})");
        // На каждый экран Windows даёт много связок: берём включённую, иначе первую.
        return paths.Take((int)p).Where(x => x.Target.Available != 0)
            .GroupBy(x => (x.Target.Adapter.Low, x.Target.Adapter.High, x.Target.Id))
            .Select(g =>
            {
                var path = g.OrderByDescending(x => x.Flags & 1).ThenBy(x => x.Source.Id).First();
                var name = new TargetName { Type = 2, Size = (uint)Marshal.SizeOf<TargetName>(), Adapter = path.Target.Adapter, Id = path.Target.Id };
                var title = DisplayConfigGetDeviceInfo(ref name) == 0 ? name.Friendly : "";
                // «Виртуальный»: программный монитор (для трансляций), на него не переключаем.
                var fake = title.StartsWith("VDD", StringComparison.OrdinalIgnoreCase) || path.Target.Technology is 15 or 16 or 17;
                return new Monitor(title, (path.Flags & 1) != 0, fake, path);
            }).ToList();
    }
}
