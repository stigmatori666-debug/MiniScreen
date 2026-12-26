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

/// <summary>Опрашивает датчики раз в секунду, хранит макет и рисует кадры.</summary>
public sealed class Engine : IDisposable
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly List<ISensor> _sensors = Modules.Load<ISensor>();
    private readonly List<IOutput> _outputs = Modules.Load<IOutput>();
    private readonly Dictionary<string, object> _data = new();
    private readonly object _lock = new();
    private readonly Timer? _timer;
    private Layout _layout;
    private string _message = "";
    private int _busy;

    public IReadOnlyDictionary<string, IWidget> Widgets { get; } =
        Modules.Load<IWidget>().ToDictionary(w => w.Type);

    public string Root { get; }

    public Engine(string root, bool poll = true)
    {
        Root = root;
        _layout = LoadLayout();
        if (poll) _timer = new Timer(_ => Tick(), null, 0, 1000);
    }

    private string LayoutPath => Path.Combine(Root, "themes", "layout.json");

    public T Output<T>() where T : IOutput => _outputs.OfType<T>().First();

    public Layout Layout { get { lock (_lock) return _layout; } }

    public Dictionary<string, object> Data { get { lock (_lock) return new(_data); } }

    /// <summary>Текст для элементов «Сообщение»; пустая строка убирает его.</summary>
    public void SetMessage(string text)
    {
        if (text.Length > 120) throw new ArgumentException("Сообщение длиннее 120 знаков");
        lock (_lock)
        {
            _message = text.ReplaceLineEndings(" ");
            _data["message"] = _message.Length == 0 ? " " : _message;
        }
    }

    private Layout LoadLayout()
    {
        if (!File.Exists(LayoutPath)) return new Layout();
        try { return Validate(JsonSerializer.Deserialize<Layout>(File.ReadAllText(LayoutPath), Json)!); }
        catch (Exception e)
        {
            // Испорченный файл не затираем: откладываем копию.
            Console.Error.WriteLine($"Макет не прочитался: {e.Message}");
            File.Copy(LayoutPath, LayoutPath + ".broken", true);
            return new Layout();
        }
    }

    public static Layout Validate(Layout layout)
    {
        if (layout.Width is < 100 or > 4096 || layout.Height is < 100 or > 4096)
            throw new ArgumentException("Недопустимый размер экрана");
        if (layout.Widgets is null || layout.Widgets.Count > 200)
            throw new ArgumentException("Слишком много элементов");
        if (layout.Widgets.Any(w => w is null || w.Options is null || w.W is < 1 or > 4096 || w.H is < 1 or > 4096
                                    || Math.Abs(w.X) > 4096 || Math.Abs(w.Y) > 4096))
            throw new ArgumentException("Недопустимый размер элемента");
        Paint.Parse(layout.BackgroundTop);
        Paint.Parse(layout.BackgroundBottom);
        return layout;
    }

    public void SaveLayout(Layout layout)
    {
        Validate(layout);
        lock (_lock)
        {
            _layout = layout;
            Directory.CreateDirectory(Path.GetDirectoryName(LayoutPath)!);
            File.WriteAllText(LayoutPath + ".tmp", JsonSerializer.Serialize(layout, Json));
            File.Move(LayoutPath + ".tmp", LayoutPath, true);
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
                foreach (var (key, value) in fresh) _data[key] = value;
                _data["message"] = _message.Length == 0 ? " " : _message;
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

    /// <param name="live">false — только неподвижный фон (для файла темы).</param>
    public Bitmap Render(Layout layout, bool live = true)
    {
        var bitmap = new Bitmap(layout.Width, layout.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        var area = new Rectangle(0, 0, layout.Width, layout.Height);
        using (var brush = new LinearGradientBrush(area,
                   Paint.Parse(layout.BackgroundTop), Paint.Parse(layout.BackgroundBottom), 90f))
            g.FillRectangle(brush, area);

        var frame = new Frame(Data, Root);
        // Как на экране: сначала весь фон, поверх него живые элементы.
        foreach (var config in layout.Widgets.OrderBy(c => Widgets.GetValueOrDefault(c.Type) is ILiveWidget ? 1 : 0))
        {
            var state = g.Save();
            try
            {
                if (!Widgets.TryGetValue(config.Type, out var widget))
                    throw new InvalidOperationException($"нет элемента «{config.Type}»");
                if (widget is ILiveWidget) { if (!live) continue; }
                else g.SetClip(new Rectangle(config.X, config.Y, config.W, config.H));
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

    public void Dispose() => _timer?.Dispose();
}
