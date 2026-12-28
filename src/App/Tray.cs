using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace MiniScreen.App;

/// <summary>Действия программы, доступные из значка у часов.</summary>
public sealed record TrayActions(
    string Url, string UserData, Func<bool> Connected, Action ToggleScreen, Action NextTheme,
    Func<bool> StartInTray, Action<bool> SetStartInTray, Action Exit, Action Ending);

public sealed class Tray : IDisposable
{
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private ApplicationContext? _context;
    private SynchronizationContext? _ui;
    private Action? _open;
    private Action<string>? _openAt;

    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int process);

    public static void AllowForeground() => AllowSetForegroundWindow(-1);

    /// <summary>Открывает окно программы; можно звать из любого потока.</summary>
    public void Open() => _ui?.Post(_ => _open?.Invoke(), null);
    /// <summary>То же, но сразу на нужном месте окна (имя из web/ui.js, например «tv»).</summary>
    public void Open(string section) => _ui?.Post(_ => _openAt?.Invoke(section), null);

    private Hotkeys? _hotkeys;

    /// <summary>Назначает клавиши нампада; возвращает занятые другой программой. Можно звать из любого потока.</summary>
    public IReadOnlyList<string> SetHotkeys(IReadOnlyDictionary<string, string> keys, Action<string> run)
    {
        IReadOnlyList<string> busy = Array.Empty<string>();
        // Горячие клавиши принадлежат потоку, который их назначил: это поток значка с очередью сообщений.
        _ui?.Send(_ => busy = (_hotkeys ??= new Hotkeys(run)).Set(keys), null);
        return busy;
    }

    public Tray(string root, TrayActions actions)
    {
        _thread = new Thread(() => Run(root, actions)) { IsBackground = true, Name = "tray" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait(5000);
    }

    private void Run(string root, TrayActions actions)
    {
        SetThreadDpiAwarenessContext(new IntPtr(-4)); // иначе окно размыто при увеличенном масштабе
        var iconPath = Path.Combine(root, "web", "favicon.ico");
        using var icon = File.Exists(iconPath) ? new Icon(iconPath, SystemInformation.SmallIconSize) : (Icon)SystemIcons.Application.Clone();
        using var big = File.Exists(iconPath) ? new Icon(iconPath, 48, 48) : (Icon)SystemIcons.Application.Clone();
        _open = () => Safe(() => EditorWindow.Open(actions.Url, actions.UserData, big));
        _openAt = section => Safe(() => EditorWindow.Open(actions.Url.TrimEnd('/') + "/#" + section, actions.UserData, big));
        using var menu = new ContextMenuStrip();
        var open = new ToolStripMenuItem("Открыть", null, (_, _) => _open());
        var screen = new ToolStripMenuItem("Подключить экран", null, (_, _) => ThreadPool.QueueUserWorkItem(_ => Safe(actions.ToggleScreen)));
        var next = new ToolStripMenuItem("Следующая тема", null, (_, _) => ThreadPool.QueueUserWorkItem(_ => Safe(actions.NextTheme)));
        var autostart = new ToolStripMenuItem("Запускать с Windows");
        autostart.Click += (_, _) => Safe(() => Autostart.Set(!autostart.Checked));
        var hidden = new ToolStripMenuItem("Запускаться в трее, без окна");
        hidden.Click += (_, _) => Safe(() => actions.SetStartInTray(!hidden.Checked));
        var exit = new ToolStripMenuItem("Выход", null, (_, _) => Safe(actions.Exit));
        menu.Items.AddRange(new ToolStripItem[] { open, screen, next, new ToolStripSeparator(), autostart, hidden, new ToolStripSeparator(), exit });
        menu.Opening += (_, _) => Safe(() =>
        {
            screen.Text = actions.Connected() ? "Отключить экран" : "Подключить экран";
            autostart.Checked = Autostart.Enabled;
            hidden.Checked = actions.StartInTray();
        });

        using var notify = new NotifyIcon { Icon = icon, Text = "Мини-PC Монитор", ContextMenuStrip = menu, Visible = true };
        notify.DoubleClick += (_, _) => _open();

        _ui = new WindowsFormsSynchronizationContext();
        _context = new ApplicationContext();
        var watch = new ShutdownWatch(actions.Ending);
        _ready.Set();
        Application.Run(_context);
        watch.DestroyHandle();
        notify.Visible = false; // иначе значок висит, пока на него не навести мышь
    }

    private static void Safe(Action action)
    {
        try { action(); }
        catch (Exception e) { Console.Error.WriteLine($"Значок в трее: {e.Message}"); }
    }

    public void Dispose()
    {
        _ui?.Post(_ => _context?.ExitThread(), null);
        _thread.Join(3000);
    }
}
