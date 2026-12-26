using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace MiniScreen.Core;

/// <summary>Опрашивает датчики раз в секунду и рисует кадры по текущей теме.</summary>
public sealed class Engine : IDisposable
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private const int HistoryLength = 120;

    private readonly List<ISensor> _sensors = Modules.Load<ISensor>();
    private readonly Dictionary<string, IWidget> _widgets = Modules.Load<IWidget>().ToDictionary(w => w.Type);
    private readonly List<IOutput> _outputs = Modules.Load<IOutput>();
    private readonly Dictionary<string, object> _data = new();
    private readonly Dictionary<string, Queue<float>> _history = new();
    private readonly object _lock = new();
    private readonly string _root;
    private readonly Timer _timer;
    private Theme _theme;
    private int _busy;

    public Engine(string root)
    {
        _root = root;
        _theme = LoadTheme();
        _timer = new Timer(_ => Tick(), null, 0, 1000);
    }

    private string ThemePath => Path.Combine(_root, "themes", "current.json");

    public T Output<T>() where T : IOutput => _outputs.OfType<T>().First();

    public IEnumerable<string> WidgetTypes => _widgets.Keys.OrderBy(k => k);

    public Theme Theme { get { lock (_lock) return _theme; } }

    public Dictionary<string, object> Data { get { lock (_lock) return new(_data); } }

    private Theme LoadTheme()
    {
        try
        {
            if (File.Exists(ThemePath))
                return Validate(JsonSerializer.Deserialize<Theme>(File.ReadAllText(ThemePath), Json)!);
        }
        catch (Exception e) { Console.Error.WriteLine($"Тема не прочиталась: {e.Message}"); }
        return new Theme();
    }

    private static Theme Validate(Theme t)
    {
        if (t.Width is < 100 or > 4096 || t.Height is < 100 or > 4096 || t.Widgets is null)
            throw new ArgumentException("Недопустимый размер темы");
        return t;
    }

    public void SaveTheme(Theme theme)
    {
        Validate(theme);
        lock (_lock)
        {
            _theme = theme;
            Directory.CreateDirectory(Path.GetDirectoryName(ThemePath)!);
            File.WriteAllText(ThemePath, JsonSerializer.Serialize(theme, Json));
        }
    }

    private void Tick()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return; // предыдущий опрос ещё идёт
        try
        {
            var fresh = new Dictionary<string, object>();
            foreach (var sensor in _sensors)
            {
                try { sensor.Read(fresh); }
                catch (Exception e) { Console.Error.WriteLine($"Датчик {sensor.GetType().Name}: {e.Message}"); }
            }
            lock (_lock)
            {
                _data.Clear();
                foreach (var (key, value) in fresh)
                {
                    _data[key] = value;
                    if (value is not float number) continue;
                    if (!_history.TryGetValue(key, out var queue)) _history[key] = queue = new();
                    queue.Enqueue(number);
                    while (queue.Count > HistoryLength) queue.Dequeue();
                }
            }
            var snapshot = Data;
            foreach (var output in _outputs)
            {
                try { output.Send(snapshot); }
                catch (Exception e) { Console.Error.WriteLine($"Вывод {output.Name}: {e.Message}"); }
            }
        }
        finally { _busy = 0; }
    }

    public Bitmap Render() => Render(Theme);

    public Bitmap Render(Theme theme)
    {
        lock (_lock)
        {
            var bitmap = new Bitmap(theme.Width, theme.Height, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bitmap);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            DrawBackground(g, theme);

            var frame = new Frame(_data, _history.ToDictionary(p => p.Key, p => p.Value.ToArray()));
            foreach (var config in theme.Widgets)
            {
                var state = g.Save();
                try
                {
                    if (!_widgets.TryGetValue(config.Type, out var widget))
                        throw new InvalidOperationException($"нет элемента «{config.Type}»");
                    g.SetClip(new Rectangle(config.X, config.Y, config.W, config.H));
                    widget.Draw(g, config, frame);
                }
                catch (Exception e)
                {
                    // Сломанный элемент показывает ошибку на своём месте и не роняет остальное.
                    using var pen = new Pen(Color.OrangeRed, 2);
                    using var font = new Font("Segoe UI", 14, GraphicsUnit.Pixel);
                    g.DrawRectangle(pen, config.X, config.Y, config.W, config.H);
                    g.DrawString(e.Message, font, Brushes.OrangeRed, config.X + 4, config.Y + 4);
                }
                finally { g.Restore(state); }
            }
            return bitmap;
        }
    }

    private void DrawBackground(Graphics g, Theme theme)
    {
        var area = new Rectangle(0, 0, theme.Width, theme.Height);
        using (var brush = new LinearGradientBrush(area,
                   Paint.Parse(theme.BackgroundTop), Paint.Parse(theme.BackgroundBottom), 90f))
            g.FillRectangle(brush, area);

        if (string.IsNullOrEmpty(theme.BackgroundImage)) return;
        var path = Path.Combine(_root, "assets", Path.GetFileName(theme.BackgroundImage));
        if (!File.Exists(path)) return;
        try
        {
            using var image = Image.FromFile(path);
            var scale = Math.Max((float)area.Width / image.Width, (float)area.Height / image.Height);
            var w = image.Width * scale;
            var h = image.Height * scale;
            g.DrawImage(image, (area.Width - w) / 2, (area.Height - h) / 2, w, h);
        }
        catch (Exception e) { Console.Error.WriteLine($"Фон: {e.Message}"); }
    }

    public void Dispose() => _timer.Dispose();
}
