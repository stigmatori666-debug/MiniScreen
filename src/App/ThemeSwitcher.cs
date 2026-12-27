using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using MiniScreen.Core;
using MiniScreen.Device;
using MiniScreen.Live;

namespace MiniScreen.App;

/// <summary>
/// Сам переключает темы на экране: сначала по правилам тем (программа, часы), а когда ни одно
/// правило не подходит — по кругу (карусель). Переключаются только уже отправленные темы.
/// </summary>
public sealed class ThemeSwitcher : IDisposable
{
    /// <summary>Чаще менять не даём: экран не успевает.</summary>
    public const int MinSeconds = 10;

    private readonly LayoutStore _layouts;
    private readonly ScreenLink _screen;
    private readonly Settings _settings;
    private string _shown;

    /// <summary>Тема, которую сейчас рисует компьютер.</summary>
    public string Shown => _shown;

    /// <summary>Чаще нельзя: сам экран грузит тему долго, а картинку с компьютера меняет сразу.</summary>
    public int Fastest => _settings.PcThemes ? 5 : MinSeconds;
    private readonly Timer _timer;
    private readonly object _lock = new();
    private readonly Stopwatch _shownFor = Stopwatch.StartNew();
    private string? _ruled;  // тема, включённая правилом
    private string? _turn;   // где сейчас карусель

    public ThemeSwitcher(LayoutStore layouts, ScreenLink screen, Settings settings)
    {
        (_layouts, _screen, _settings) = (layouts, screen, settings);
        _shown = layouts.All.Any(l => l.Id == settings.ThemeShown) ? settings.ThemeShown : LayoutStore.Main;
        _timer = new Timer(_ => Check(), null, 3000, 1000);
    }

    /// <summary>Следующая по порядку после current; null, если переключать не на что.</summary>
    public static string? Next(IReadOnlyList<string> ids, string? current)
    {
        if (ids.Count == 0) return null;
        var at = current is null ? -1 : ids.ToList().IndexOf(current);
        var next = ids[(at + 1) % ids.Count];
        return next == current ? null : next;
    }

    /// <summary>Следующая тема по кругу прямо сейчас (меню значка и кнопка в редакторе).</summary>
    public void Skip() { lock (_lock) Turn(); }

    /// <summary>Тема, выбранная пользователем, когда рисует компьютер.</summary>
    public void Show(string id)
    {
        lock (_lock)
        {
            (_shown, _turn) = (id, id);
            _settings.ThemeShown = id;
            _settings.Save();
            _shownFor.Restart();
        }
    }

    /// <summary>Пользователь выбрал тему сам: отсчёт начинается заново.</summary>
    public void Chosen(string path)
    {
        lock (_lock)
        {
            _turn = Ready().FirstOrDefault(t => t.Path == path).Id ?? _turn;
            _shownFor.Restart();
        }
    }

    private List<(string Id, string Path)> Ready()
    {
        var themes = _screen.Themes;
        var ready = new List<(string, string)>();
        if (_settings.PcThemes) return _layouts.All.Select(l => (l.Id, l.Id)).ToList();
        foreach (var (id, _) in _layouts.All)
        {
            var suffix = $"/{ScreenLink.Slot(LayoutStore.ScreenName(id))}.Theme";
            if (themes.FirstOrDefault(t => t.EndsWith(suffix)) is { } path) ready.Add((id, path));
        }
        return ready;
    }

    private void Turn()
    {
        var ready = Ready().Where(t => !_settings.CarouselSkip.Contains(t.Id)).ToList();
        _shownFor.Restart();
        if (Next(ready.Select(t => t.Id).ToList(), _turn) is not { } id) return;
        Put(id, ready.First(t => t.Id == id).Path);
        _turn = id;
    }

    private void Put(string id, string path)
    {
        if (_settings.PcThemes) _shown = id;
        else _screen.SelectTheme(path);
    }

    private void Check()
    {
        if (!Monitor.TryEnter(_lock)) return;
        try
        {
            // Ролик или монитор на экране: темы не трогаем.
            if (!_screen.Connected || _screen.Live is { Source: not ThemePicture.Source }) { _ruled = null; return; }
            var all = _layouts.All;
            var pick = AutoSwitch.Pick(all, DateTime.Now.TimeOfDay,
                app => Process.GetProcessesByName(Path.GetFileNameWithoutExtension(app)).Length > 0);
            var matched = pick is not null && all.Any(l => l.Id == pick && !l.Layout.Auto.Empty);
            if (!matched && _settings.CarouselSeconds > 0)
            {
                _ruled = null;
                if (_shownFor.Elapsed.TotalSeconds >= Math.Max(Fastest, _settings.CarouselSeconds)) Turn();
                return;
            }
            // Переключаем только когда правило стало указывать на другую тему,
            // чтобы не перебивать ручной выбор.
            if (pick is null || pick == _ruled) return;
            if (Ready().FirstOrDefault(t => t.Id == pick).Path is not { } found) return; // ещё не отправлена
            Put(pick, found);
            (_ruled, _turn) = (pick, pick);
            _shownFor.Restart();
        }
        catch (Exception e) { Console.Error.WriteLine($"Смена темы: {e.Message}"); }
        finally { Monitor.Exit(_lock); }
    }

    public void Dispose() => _timer.Dispose();
}
