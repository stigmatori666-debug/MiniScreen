using System.Collections.Generic;
using System.Linq;

namespace MiniScreen.Core;

/// <summary>Последние две минуты показаний для графиков: по значению в секунду.</summary>
public sealed class History
{
    public const int Length = 120;

    public static readonly IReadOnlyList<(string Key, string Title)> Keys = new[]
    {
        ("cpu.temp", "Температура процессора"), ("cpu.load", "Загрузка процессора"),
        ("gpu.temp", "Температура видеокарты"), ("gpu.load", "Загрузка видеокарты"),
        ("ram.load", "Загрузка памяти"), ("ram.temp", "Температура памяти"),
        ("net.down", "Сеть, загрузка"), ("game.fps", "Кадры в игре"),
    };

    private readonly Dictionary<string, Queue<float>> _values = new();

    public void Add(IReadOnlyDictionary<string, object> data)
    {
        lock (_values)
            foreach (var (key, _) in Keys)
            {
                // Нет показаний — кладём ноль, чтобы графики шли по одному времени; совсем без датчика пусто.
                var has = data.TryGetValue(key, out var v) && v is float;
                if (!_values.TryGetValue(key, out var queue))
                {
                    if (!has) continue;
                    _values[key] = queue = new Queue<float>();
                }
                queue.Enqueue(has ? (float)v! : 0);
                while (queue.Count > Length) queue.Dequeue();
            }
    }

    public IReadOnlyDictionary<string, float[]> Snapshot()
    {
        lock (_values) return _values.ToDictionary(p => p.Key, p => p.Value.ToArray());
    }
}
