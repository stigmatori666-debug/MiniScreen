using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace MiniScreen.App;

/// <summary>
/// Клавиши нампада на действия. Обычные глобальные горячие клавиши Windows: без перехвата всей
/// клавиатуры и без нагрузки; занимаем только назначенные.
/// </summary>
public sealed class Hotkeys : NativeWindow
{
    private const int Message = 0x0312, NoRepeat = 0x4000;

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, int modifiers, int key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);

    /// <summary>Коды клавиш нампада при включённом NumLock.</summary>
    public static readonly IReadOnlyDictionary<string, int> Codes = Enumerable.Range(0, 10)
        .Select(i => ($"Num{i}", 0x60 + i))
        .Concat(new[] { ("Multiply", 0x6A), ("Add", 0x6B), ("Subtract", 0x6D), ("Decimal", 0x6E), ("Divide", 0x6F) })
        .ToDictionary(p => p.Item1, p => p.Item2);

    private readonly Action<string> _run;
    private readonly Dictionary<int, string> _actions = new();

    public Hotkeys(Action<string> run)
    {
        _run = run;
        CreateHandle(new CreateParams());
    }

    /// <summary>Назначает клавиши заново; возвращает те, что уже заняты другой программой.</summary>
    public IReadOnlyList<string> Set(IReadOnlyDictionary<string, string> keys)
    {
        foreach (var id in _actions.Keys) UnregisterHotKey(Handle, id);
        _actions.Clear();
        var busy = new List<string>();
        foreach (var (name, action) in keys)
        {
            if (!Codes.TryGetValue(name, out var code)) continue;
            if (RegisterHotKey(Handle, code, NoRepeat, code)) _actions[code] = action;
            else busy.Add(name);
        }
        return busy;
    }

    protected override void WndProc(ref System.Windows.Forms.Message m)
    {
        if (m.Msg == Message && _actions.TryGetValue((int)m.WParam, out var action))
            ThreadPool.QueueUserWorkItem(_ => _run(action));
        base.WndProc(ref m);
    }
}
