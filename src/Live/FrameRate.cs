using System;

namespace MiniScreen.Live;

/// <summary>
/// Сколько кадров в секунду снимать. Выбор пользователя — верхняя граница; «авто» (0) не ограничивает,
/// пока процессор свободен. Вниз переключается с задержкой, обратно — после спокойного времени.
/// </summary>
public sealed class FrameRate
{
    public const int Auto = 0, Busy = 20;
    public static readonly int[] Choices = { Auto, 15, 30, 40 };
    private const float High = 85, Low = 70;
    private const double DownAfter = 3, UpAfter = 10;

    private double _since = -1;
    private bool _slow;

    /// <returns>Предел кадров; 0 — без предела.</returns>
    public int Limit(int chosen, float cpu, double seconds)
    {
        if (chosen != Auto) { _slow = false; _since = -1; return chosen; }
        var wantsChange = _slow ? cpu < Low : cpu > High;
        if (!wantsChange) _since = -1;
        else if (_since < 0) _since = seconds;
        else if (seconds - _since >= (_slow ? UpAfter : DownAfter)) { _slow = !_slow; _since = -1; }
        return _slow ? Busy : 0;
    }
}
