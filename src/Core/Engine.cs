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
    private string _message = "";
    private string _claude = "";
    private int _busy;
    private readonly History _history = new();

    /// <summary>С какой температуры показывать тревогу; 0 — не показывать.</summary>
    public int CpuAlert { get; set; }
    public int GpuAlert { get; set; }

    public IReadOnlyDictionary<string, IWidget> Widgets { get; } =
        Modules.Load<IWidget>().ToDictionary(w => w.Type);

    public string Root { get; }

    public Engine(string root, bool poll = true)
    {
        Root = root;
        Layouts = new LayoutStore(root);
        if (poll) _timer = new Timer(_ => Tick(), null, 0, 1000);
    }

    public LayoutStore Layouts { get; }

    private readonly Dictionary<string, (Layout From, Layout Copy)> _copies = new();

    /// <summary>Копия темы для живых превью: ход анимаций у неё свой и показу на экране не мешает.</summary>
    public Layout PreviewCopy(string id)
    {
        var from = Layouts.Get(id);
        lock (_copies)
        {
            if (!_copies.TryGetValue(id, out var pair) || pair.From != from)
                _copies[id] = pair = (from, JsonSerializer.Deserialize<Layout>(JsonSerializer.Serialize(from, Json), Json)!);
            return pair.Copy;
        }
    }

    /// <summary>Сценка поверх темы (сердечки, прощание); null — обычный показ.</summary>
    public MiniScreen.Live.Effect? Effect { get => _effect; set => _effect = value; }
    private volatile MiniScreen.Live.Effect? _effect;

    /// <summary>Дописывает в свежие показания своё (игровой режим).</summary>
    public Action<IDictionary<string, object>>? Enrich { get; set; }
    /// <summary>Свежие показания уже на месте.</summary>
    public Action? Enriched { get; set; }

    /// <summary>Растёт с каждым законченным опросом: по нему сторож видит, что программа жива.</summary>
    public long Beat => Interlocked.Read(ref _beat);
    private long _beat;

    public T Output<T>() where T : IOutput => _outputs.OfType<T>().First();

    public Dictionary<string, object> Data
    {
        get
        {
            Dictionary<string, object> data;
            lock (_lock) data = new(_data);
            if (_demo is { IsRunning: true } demo) Warm(data, demo.Elapsed.TotalSeconds);
            return data;
        }
    }

    // ── показ прогрева: ненастоящие температуры, чтобы посмотреть темы от холодной до горячей ──
    private volatile System.Diagnostics.Stopwatch? _demo;
    private double _demoSeconds;

    /// <summary>Запускает показ на столько секунд; 0 останавливает. Железо не нагружается.</summary>
    public void Demo(int seconds)
    {
        _demoSeconds = Math.Clamp(seconds, 0, 600);
        _demo = seconds > 0 ? System.Diagnostics.Stopwatch.StartNew() : null;
    }

    // Начало холодное, потом ровный подъём и немного на самом горячем. Выше 84 градусов не идём:
    // это ниже порога тревоги о перегреве.
    private void Warm(Dictionary<string, object> data, double at)
    {
        if (at >= _demoSeconds) { _demo = null; return; }
        var heat = (float)Math.Clamp((at / _demoSeconds - 0.1) / 0.7, 0, 1);
        data["cpu.temp"] = 34 + 50 * heat;
        data["gpu.temp"] = 32 + 50 * heat;
        data["cpu.load"] = 4 + 94 * heat;
        data["gpu.load"] = 3 + 96 * heat;
        data["cpu.fan"] = 600 + 1300 * heat;
        data["gpu.fan"] = 20 + 75 * heat;
    }


    /// <summary>Следующая смена темы — шаг назад: перелистывать в другую сторону.</summary>
    public volatile bool Back;
    public bool TakeBack() { var back = Back; Back = false; return back; }

    /// <summary>Текст для элементов «Сообщение» и «Строка Claude»; пустой убирает его.</summary>
    public void SetMessage(string text, bool claude = false)
    {
        if (text.Length > (claude ? 90 : 120)) throw new ArgumentException("Слишком длинное сообщение");
        text = text.ReplaceLineEndings(" ");
        lock (_lock)
        {
            // У строки Claude есть время записи, чтобы было видно, насколько она свежая.
            if (claude) _claude = text.Length == 0 ? "" : $"Claude {DateTime.Now:HH:mm}: {text}";
            else _message = text;
            PutMessages();
        }
    }

    private void PutMessages()
    {
        _data["message"] = _message.Length == 0 ? " " : _message;
        _data["claude"] = _claude.Length == 0 ? " " : _claude;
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
        layout.About ??= "";
        if (layout.About.Length > 160) throw new ArgumentException("Слишком длинное описание темы");
        if (layout.Auto is null || layout.Title is null || layout.Title.Length > 60)
            throw new ArgumentException("Недопустимое название или правило темы");
        Paint.Parse(layout.BackgroundTop);
        Paint.Parse(layout.BackgroundBottom);
        return layout;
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
            try { Enrich?.Invoke(fresh); }
            catch (Exception e) { Console.Error.WriteLine($"Игровой режим: {e.Message}"); }
            lock (_lock)
            {
                _data.Clear();
                foreach (var (key, value) in fresh) _data[key] = value;
                PutMessages();
            }
            try { Enriched?.Invoke(); }
            catch (Exception e) { Console.Error.WriteLine($"Игровой режим: {e.Message}"); }
            var snapshot = Data;
            _history.Add(snapshot);
            foreach (var output in _outputs)
            {
                try { output.Send(snapshot); }
                catch (Exception e) { Console.Error.WriteLine($"Вывод {output.Name}: {e.Message}"); }
            }
        }
        finally { Interlocked.Increment(ref _beat); _busy = 0; }
    }

    /// <param name="live">false — только неподвижный фон (для файла темы).</param>
    /// <param name="overlay">Только передний слой с прозрачностью: фон и сияние рисует сам экран.</param>
    public Bitmap Render(Layout layout, bool live = true, IReadOnlyDictionary<string, object>? data = null, double time = 0, bool overlay = false, bool screenMoves = false, Live.ScreenEffects? effects = null)
    {
        var bitmap = new Bitmap(layout.Width, layout.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        var area = new Rectangle(0, 0, layout.Width, layout.Height);
        if (!overlay)
        using (var brush = new LinearGradientBrush(area,
                   Paint.Parse(layout.BackgroundTop), Paint.Parse(layout.BackgroundBottom), 90f))
            g.FillRectangle(brush, area);

        var frame = new Frame(data ?? Data, Root, _history.Snapshot(), time, screenMoves);
        // Как на экране: сначала весь фон, поверх него живые элементы.
        // Живой фон — поверх карточек (иначе их затемнение почти гасит его), но под цифрами.
        // У «пламени», «железа» и экрана Claude свой живой фон: пятна в цвет темы легли бы поверх него.
        var moving = time > 0 && layout.Widgets.All(w => w.Type is not (MiniScreen.Widgets.Heat.Name or MiniScreen.Widgets.Hardware.Name or MiniScreen.Widgets.ClaudeScreen.Name or MiniScreen.Widgets.SteamScreen.Name or MiniScreen.Widgets.Vertical.Name));
        foreach (var config in layout.Widgets.OrderBy(c => Widgets.GetValueOrDefault(c.Type) is ILiveWidget ? 1 : 0))
        {
            if (moving && Widgets.GetValueOrDefault(config.Type) is ILiveWidget) { Motion.Background(g, layout, time); moving = false; }
            if (overlay && config.Type == "aurora") continue;
            var state = g.Save();
            try
            {
                if (!Widgets.TryGetValue(config.Type, out var widget))
                    throw new InvalidOperationException($"нет элемента «{config.Type}»");
                if (effects is not null && widget is IOnScreen own && own.OnScreen(config, frame, effects)) continue;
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
        if (live && layout.Widgets.All(w => w.Type != MiniScreen.Widgets.ClaudeScreen.Name)) ClaudeBadge(g, layout.Width, frame.Data);
        if (live) Alert(g, layout.Width, frame.Data);
        return bitmap;
    }

    /// <summary>Где на самом деле виден текст элемента (цифры, надписи): по этому редактор рисует рамку.
    /// null — у элемента рамка по его прямоугольнику.</summary>
    public IReadOnlyList<Rectangle?> Ink(Layout layout)
    {
        var data = Data;
        var history = _history.Snapshot();
        return layout.Widgets.Select(config =>
        {
            if (config.Type is not ("value" or "text") || !Widgets.TryGetValue(config.Type, out var widget)) return null;
            using var bitmap = new Bitmap(layout.Width, layout.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                try { widget.Draw(g, config, new Frame(data, Root, history, 0, false)); }
                catch (Exception e) when (e is ArgumentException or FormatException) { return (Rectangle?)null; }
            }
            return Opaque(bitmap);
        }).ToList();
    }

    private static Rectangle? Opaque(Bitmap bitmap)
    {
        var bits = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new int[bitmap.Width];
            var (left, top, right, bottom) = (bitmap.Width, bitmap.Height, -1, -1);
            for (var y = 0; y < bitmap.Height; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(bits.Scan0 + y * bits.Stride, row, 0, row.Length);
                for (var x = 0; x < row.Length; x++)
                {
                    if ((uint)row[x] >> 24 < 24) continue;
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
                }
            }
            // Небольшое поле, чтобы рамка не касалась букв.
            return right < 0 ? null : Rectangle.FromLTRB(left - 4, top - 4, right + 5, bottom + 5);
        }
        finally { bitmap.UnlockBits(bits); }
    }

    /// <summary>Полоски и графики темы, которые двигает сам экран. null — во время тревоги всё рисует компьютер:
    /// плашка должна лежать поверх.</summary>
    public IReadOnlyList<ScreenItem>? Moving(Layout layout)
    {
        var data = Data;
        if (AlertText(data, CpuAlert, GpuAlert).Length > 0) return null;
        var frame = new Frame(data, Root, _history.Snapshot(), 0, true);
        var list = new List<ScreenItem>();
        foreach (var config in layout.Widgets)
        {
            if (!Widgets.TryGetValue(config.Type, out var widget) || widget is not IScreenMoving moving) continue;
            try
            {
                list.AddRange(moving.Moving(config, frame).Where(i => i.Area.X >= 0 && i.Area.Y >= 0 && i.Area.Width > 0 && i.Area.Height > 0
                    && i.Area.Right <= layout.Width && i.Area.Bottom <= layout.Height));
            }
            catch (Exception e) when (e is ArgumentException or FormatException) { } // сломанный элемент покажет ошибку сам
        }
        return list.Count <= 96 ? list : null;
    }

    /// <summary>Текст тревоги о перегреве; пусто, когда всё в порядке.</summary>
    public static string AlertText(IReadOnlyDictionary<string, object> data, int cpuLimit, int gpuLimit)
    {
        var hot = new List<string>();
        if (cpuLimit > 0 && data.GetValueOrDefault("cpu.temp") is float c && c >= cpuLimit) hot.Add($"ПРОЦЕССОР {c:0}℃");
        if (gpuLimit > 0 && data.GetValueOrDefault("gpu.temp") is float v && v >= gpuLimit) hot.Add($"ВИДЕОКАРТА {v:0}℃");
        return hot.Count == 0 ? "" : "ПЕРЕГРЕВ: " + string.Join(", ", hot);
    }

    /// <summary>Значок в правом верхнем углу поверх любой темы: Claude занят (три точки) или ждёт «Да» (знак вопроса).</summary>
    private static void ClaudeBadge(Graphics g, int width, IReadOnlyDictionary<string, object> data)
    {
        var state = data.GetValueOrDefault("claude.state") as string;
        if (state is not ("working" or "waiting")) return;
        var color = state == "waiting" ? Color.FromArgb(255, 176, 32) : Color.FromArgb(240, 135, 90);
        float x = width - 38, y = 38;
        using var back = new SolidBrush(Color.FromArgb(215, 14, 10, 18));
        g.FillEllipse(back, x - 26, y - 26, 52, 52);
        using var ring = new Pen(color, 4);
        g.DrawEllipse(ring, x - 24, y - 24, 48, 48);
        if (state == "working")
            using (var dot = new SolidBrush(Color.White))
                for (var i = -1; i <= 1; i++) g.FillEllipse(dot, x + i * 11 - 4, y - 4, 8, 8);
        else
        {
            using var font = new Font("Bahnschrift", 34, FontStyle.Bold, GraphicsUnit.Pixel);
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("?", font, Brushes.White, new RectangleF(x - 26, y - 25, 52, 52), format);
        }
    }

    private void Alert(Graphics g, int width, IReadOnlyDictionary<string, object> data)
    {
        var text = AlertText(data, CpuAlert, GpuAlert);
        if (text.Length == 0) return;
        var on = DateTime.Now.Second % 2 == 0;
        using var back = new SolidBrush(on ? Color.FromArgb(235, 220, 38, 38) : Color.FromArgb(235, 127, 29, 29));
        g.FillRectangle(back, 0, 0, width, 76);
        using var font = new Font("Bahnschrift", 44, FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, font, Brushes.White, new RectangleF(0, 0, width, 76), format);
    }

    public void Dispose() => _timer?.Dispose();
}
