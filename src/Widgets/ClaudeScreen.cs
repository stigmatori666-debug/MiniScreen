using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

/// <summary>
/// Экран Claude, чтобы читалось с дивана. Кольцо из живых линий показывает настроение: работает, ждёт «Да», закончил,
/// отдыхает. Рядом крупно дело и шаги, внизу расход лимитов.
/// </summary>
public sealed class ClaudeScreen : IWidget, IAnimated
{
    public const string Name = "claude";

    private static readonly ConditionalWeakTable<WidgetConfig, ClaudeScene> Scenes = new();

    public string Type => Name;
    public string Title => "Чем занят Claude";
    public (int W, int H) DefaultSize => (1024, 600);
    public IReadOnlyList<Field> Fields { get; } = new Field[]
    {
        new("work", "Цвет работы", "color", "#f0875a"), new("ask", "Цвет вопроса", "color", "#ffb020"), new("done", "Цвет «Готово»", "color", "#4ade80"),
    };

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var scene = Scenes.GetValue(c, _ => new ClaudeScene());
        var state = g.Save();
        g.TranslateTransform(c.X, c.Y);
        g.ScaleTransform(c.W / 1024f, c.H / 600f);
        lock (scene) scene.Draw(g, frame, Paint.Parse(c.Str("work", "#f0875a")), Paint.Parse(c.Str("ask", "#ffb020")), Paint.Parse(c.Str("done", "#4ade80")));
        g.Restore(state);
    }
}

/// <summary>Один показ со своим ходом. Не потокобезопасен: вызывающий держит lock.</summary>
internal sealed class ClaudeScene
{
    private const int W = 512, H = 300, Strands = 7; // свет считается вдвое мельче экрана
    private static readonly string[] Modes = { "idle", "working", "waiting", "done" };
    private static readonly Color Rest = Color.FromArgb(150, 132, 190);

    private readonly float[] _weight = new float[4];
    private readonly Dictionary<string, object> _last = new(); // чем был занят режим: пока он гаснет, текст не пропадает
    private double _time, _spin;
    private float _step, _drop;

    public void Draw(Graphics g, Frame frame, Color work, Color ask, Color done)
    {
        var mode = Math.Max(0, Array.IndexOf(Modes, frame.Data.TryGetValue("claude.state", out var s) ? s as string : "idle"));
        foreach (var (key, value) in frame.Data) if (key.StartsWith("claude.")) _last[$"{mode}.{key}"] = value;
        if (!frame.Data.ContainsKey("claude.step")) { _last.Remove($"{mode}.claude.step"); _last.Remove($"{mode}.claude.total"); }
        var delta = frame.Time - _time;
        _time = frame.Time;
        var still = frame.Time <= 0 || delta is < 0 or > 3 || _weight.Sum() < 0.01f;
        var k = still ? 1 : 1 - MathF.Exp(-(float)delta * 4.2f);
        for (var i = 0; i < 4; i++) _weight[i] += ((i == mode ? 1 : 0) - _weight[i]) * k;
        _step += (Number(1, "claude.step") - _step) * k;
        _spin += still ? 0 : delta * (0.25 + 0.75 * _weight[1] + 1.1 * _weight[2]);

        // Лимиты Claude приносит не всегда: без них всё стоит по центру, а не в верхних двух третях.
        _drop = frame.Data.ContainsKey("claude.limit5") || frame.Data.ContainsKey("claude.limit7") ? 0 : 70 * (1 - _weight[2]);
        Light(g, new[] { Rest, work, ask, done });
        var lowered = g.Save();
        g.TranslateTransform(0, _drop);
        // Пока одна сцена уходит, другая ещё не вошла: надписи не смешиваются.
        for (var i = 0; i < 4; i++)
        {
            var show = (float)Sprites.Smooth(0.5, 0.95, _weight[i]);
            if (show <= 0.01f) continue;
            if (i == 1) Working(g, show, work);
            if (i == 2) Waiting(g, show, ask);
            if (i == 3) Done(g, show, done);
            if (i == 0) Idle(g, show);
        }
        g.Restore(lowered);
        Limits(g, frame.Data, 1 - (float)Sprites.Smooth(0.2, 0.6, _weight[2]));
    }

    private string Word(int mode, string key) => _last.TryGetValue($"{mode}.{key}", out var v) && v is string s ? s : "";
    private float Number(int mode, string key) => _last.TryGetValue($"{mode}.{key}", out var v) && v is float f ? f : 0;

    // ── свет ──

    private const int Angles = 1024;
    // Нить по отдалению от неё: свечение и белая сердцевина, шаг 1/16 точки.
    private static readonly float[] Glow = Table(off => 0.75f / (1 + off * off * 1.7f) + 0.045f * MathF.Exp(-off / 11));
    private static readonly float[] Core = Table(off => 1 / (1 + off * off * 5));
    private static float[] Table(Func<float, float> f) => Enumerable.Range(0, 60 * 16).Select(i => f((i + 0.5f) / 16)).ToArray();

    private readonly float[] _radius = new float[Strands * Angles], _run = new float[Strands * Angles];
    private readonly float[] _radial = new float[4096], _ember = new float[W], _distance = new float[W * H];
    private readonly int[] _angle = new int[W * H], _pixels = new int[W * H];
    private (float X, float Y, float Wait) _shape = (float.NaN, 0, 0);

    /// <summary>Расстояние и угол каждой точки до центра кольца; меняются только при смене настроения.</summary>
    private void Shape(float cx, float cy, float wait)
    {
        if (MathF.Abs(cx - _shape.X) < 0.05f && MathF.Abs(cy - _shape.Y) < 0.05f && MathF.Abs(wait - _shape.Wait) < 0.001f) return;
        _shape = (cx, cy, wait);
        Parallel.For(0, H, y =>
        {
            for (var x = 0; x < W; x++)
            {
                float dx = (x - cx) / (1 + 0.75f * wait), dy = y - cy;
                _distance[y * W + x] = MathF.Sqrt(dx * dx + dy * dy);
                _angle[y * W + x] = (int)((MathF.Atan2(dy, dx) + MathF.PI) / MathF.Tau * Angles) & (Angles - 1);
            }
        });
    }

    private void Light(Graphics g, Color[] colors)
    {
        float r = 0, gr = 0, b = 0, sum = 0;
        for (var i = 0; i < 4; i++) { var w = _weight[i]; sum += w; r += colors[i].R * w; gr += colors[i].G * w; b += colors[i].B * w; }
        (r, gr, b) = (r / sum / 255, gr / sum / 255, b / sum / 255);
        (r, gr, b) = (r * r, gr * gr, b * b); // складываем свет, поэтому линейно
        var wait = _weight[2] / sum;
        var rest = _weight[0] / sum;
        // У вопроса кольцо во весь экран, в остальных случаях слева.
        var cx = 108 + 148 * wait; var cy = 110 + 7 * wait - 4 * rest + _drop / 2;
        var size = 68 + 26 * wait;
        var t = (float)_spin;
        var beat = wait * (0.5f + 0.5f * MathF.Sin((float)_time * 3.2f));
        var rough = 0.045f + 0.075f * _weight[1] / sum + 0.05f * wait - 0.02f * rest;
        // Всё, что зависит только от угла или только от расстояния, считаем один раз на кадр в таблицы:
        // по формуле на каждую точку этот экран занимал больше целого ядра.
        Shape(cx, cy, wait);
        for (var n = 0; n < Strands; n++)
            for (var i = 0; i < Angles; i++)
            {
                var a = i * MathF.Tau / Angles - MathF.PI;
                _radius[n * Angles + i] = size * (1 + rough * (MathF.Sin(a * 3 + t * (1.1f + n * 0.13f) + n * 0.9f) + 0.7f * MathF.Sin(a * 5 - t * (1.7f - n * 0.11f) + n * 1.7f)) + 0.012f * (n - 3));
                _run[n * Angles + i] = 0.55f + 0.45f * MathF.Sin(a * 2 - t * 2.1f + n * 0.8f); // яркость бежит по кольцу
            }
        var gain = 0.95f + 0.35f * beat - 0.35f * rest;
        for (var i = 0; i < _radial.Length; i++)
        {
            var d = i / 4f;
            var waves = 0f; // волны от вопроса расходятся до краёв
            if (wait > 0.02f)
                for (var n = 0; n < 3; n++)
                {
                    var part = ((float)_time * 0.42f + n / 3f) % 1;
                    var off = d - size - part * 190;
                    waves += wait * 0.20f * (1 - part) * (1 - part) * MathF.Exp(-off * off / (30 + 240 * part));
                }
            _radial[i] = waves * gain + (0.085f - 0.03f * wait) * MathF.Exp(-d / (80 + 50 * wait)) * (1 + 0.9f * beat) + 0.004f;
        }
        for (var x = 0; x < W; x++) _ember[x] = 0.7f + 0.3f * MathF.Sin(x * 0.013f + t * 0.5f);
        Parallel.For(0, H, y =>
        {
            var low = 0.028f * MathF.Exp(-(H - y) / 70f);
            for (var x = 0; x < W; x++)
            {
                var at = y * W + x;
                var d = _distance[at];
                var angle = _angle[at];
                float light = 0, white = 0;
                if (d < size * 1.3f + 62) // дальше нитей не видно
                    for (var n = 0; n < Strands; n++)
                    {
                        var off = MathF.Abs(d - _radius[n * Angles + angle]);
                        if (off >= 60) continue;
                        var k = (int)(off * 16);
                        var run = _run[n * Angles + angle];
                        light += run * Glow[k];
                        white += run * Core[k];
                    }
                light = light * gain + _radial[Math.Min(_radial.Length - 1, (int)(d * 4))] + low * _ember[x];
                white *= 0.42f;
                var dither = ((x * 73 ^ y * 151) & 15) / 16f;
                int Channel(float c, float floor) => Math.Min(255, (int)(255 * MathF.Sqrt(Math.Clamp(c * light + white + floor, 0, 1)) + dither));
                _pixels[at] = 255 << 24 | Channel(r, 0.0024f) << 16 | Channel(gr, 0.0018f) << 8 | Channel(b, 0.0032f);
            }
        });
        using var picture = Sprites.FromPixels(_pixels, W, H);
        Motion.Stretch(g, picture, new Rectangle(-4, -4, 1032, 608));
    }

    // ── сцены ──

    private void Working(Graphics g, float show, Color color)
    {
        var (step, total) = (Number(1, "claude.step"), Number(1, "claude.total"));
        if (total > 0)
        {
            Text(g, $"{step:0}", "Bold", 124, 216, 258, show, Color.White, centre: true);
            Text(g, $"из {total:0}", "SemiBold", 36, 216, 306, show * 0.85f, Color.White, centre: true);
        }
        else
            for (var i = 0; i < 3; i++) // шагов нет: просто три дышащие точки
                Dot(g, 178 + i * 38, 220, 11, Color.White, show * (0.35f + 0.65f * MathF.Pow(0.5f + 0.5f * MathF.Sin((float)_time * 4 - i * 0.9f), 2)));
        var since = Number(1, "claude.since");
        var task = Word(1, "claude.task");
        var lines = Wrap(task.Length > 0 ? task : "Думает", "Bold", 70, 590, 2);
        var detail = Wrap(Word(1, "claude.detail"), "Medium", 38, 590, 1);
        // Надписи стоят вровень с серединой кольца, сколько бы строк в них ни было.
        var bottom = detail.Count > 0 ? 182 + lines.Count * 80 - 14 : 182 + (lines.Count - 1) * 80 + 16;
        var shift = Math.Max(0, 220 - (62 + bottom) / 2);
        Text(g, "Claude работает" + (since >= 60 ? $" · {Span(since / 60)}" : ""), "SemiBold", 40, 410, 90 + shift, show, HeatColor.Mix(color, Color.White, 0.25));
        for (var i = 0; i < lines.Count; i++) Text(g, lines[i], "Bold", 70, 408, 182 + i * 80 + shift, show, Color.White);
        if (detail.Count > 0) Text(g, detail[0], "Medium", 38, 410, 182 + lines.Count * 80 - 14 + shift, show, Color.FromArgb(214, 204, 216));
        if (total > 0) Steps(g, show, color, total);
    }

    /// <summary>Дорожка шагов: пройденные закрашены, текущий заполняется и светится.</summary>
    private void Steps(Graphics g, float show, Color color, float total)
    {
        var count = (int)Math.Min(total, 24);
        const float left = 60, wide = 904, y = 408, tall = 26;
        var gap = count > 12 ? 5 : 10;
        var one = (wide - gap * (count - 1)) / count;
        for (var i = 0; i < count; i++)
        {
            var x = left + i * (one + gap);
            Pill(g, x, y, one, tall, Color.FromArgb((int)(38 * show), 255, 255, 255));
            // Дорожка тянется к следующему шагу плавно.
            var part = Math.Clamp(_step * count / total - i, 0, 1);
            if (part <= 0.02f) continue;
            var current = i == (int)MathF.Ceiling(_step * count / total) - 1;
            var pulse = current ? 0.72f + 0.28f * MathF.Sin((float)_time * 3.4f) : 1;
            Pill(g, x, y, Math.Max(tall, one * part), tall, Color.FromArgb((int)(255 * show * pulse), HeatColor.Mix(color, Color.White, current ? 0.35 : 0)));
        }
    }

    private void Waiting(Graphics g, float show, Color color)
    {
        var breath = 1 + 0.018f * MathF.Sin((float)_time * 3.2f);
        Text(g, "Нужно ваше", "Bold", 80, 512, 158, show, Color.White, centre: true);
        Text(g, "«Да»", "Bold", 198 * breath, 512, 338, show, HeatColor.Mix(color, Color.White, 0.55), centre: true);
        var lines = Wrap(Word(2, "claude.task"), "SemiBold", 52, 930, 2);
        for (var i = 0; i < lines.Count; i++) Text(g, lines[i], "SemiBold", 52, 512, (lines.Count > 1 ? 494 : 522) + i * 62, show, Color.White, centre: true);
        var since = Number(2, "claude.since");
        if (since >= 60 && lines.Count < 2) Text(g, $"ждёт {Span(since / 60)}", "SemiBold", 34, 512, 576, show * 0.9f, HeatColor.Mix(color, Color.White, 0.3), centre: true);
    }

    private void Done(Graphics g, float show, Color color)
    {
        using (var pen = new Pen(Color.FromArgb((int)(255 * show), Color.White), 17) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            g.DrawLines(pen, new PointF[] { new(166, 222), new(202, 258), new(268, 184) });
        Text(g, "Готово", "Bold", 156, 406, 222, show, Color.White);
        var lines = Wrap(Word(3, "claude.task"), "SemiBold", 52, 590, 2);
        for (var i = 0; i < lines.Count; i++) Text(g, lines[i], "SemiBold", 52, 410, 310 + i * 62, show, HeatColor.Mix(color, Color.White, 0.7));
    }

    private void Idle(Graphics g, float show)
    {
        Text(g, DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture), "Bold", 224, 402, 270, show, Color.White);
        Text(g, "Claude отдыхает", "SemiBold", 52, 410, 356, show, Color.FromArgb(206, 196, 226));
    }

    private void Limits(Graphics g, IReadOnlyDictionary<string, object> data, float show)
    {
        if (show <= 0.01f) return;
        One("claude.limit5", "claude.reset5", "Лимит на 5 часов", 60);
        One("claude.limit7", "claude.reset7", "Лимит на неделю", 532);

        void One(string key, string reset, string title, float x)
        {
            if (!data.TryGetValue(key, out var v) || v is not float used) return;
            const float wide = 432;
            var color = used < 70 ? Color.FromArgb(236, 230, 244) : used < 90 ? Color.FromArgb(255, 190, 70) : Color.FromArgb(255, 84, 74);
            Text(g, title, "Medium", 24, x, 492, show, Color.FromArgb(206, 196, 212));
            Text(g, $"{used:0}%", "Bold", 46, x + wide, 496, show, color, right: true);
            Pill(g, x, 512, wide, 12, Color.FromArgb((int)(38 * show), 255, 255, 255));
            if (used >= 1) Pill(g, x, 512, Math.Max(12, wide * used / 100), 12, Color.FromArgb((int)(255 * show), color));
            if (data.TryGetValue(reset, out var r) && r is float minutes)
                Text(g, "обновится через " + Span(minutes), "Medium", 22, x, 556, show * 0.9f, Color.FromArgb(180, 170, 190));
        }
    }

    private static string Span(float minutes)
    {
        var m = (int)MathF.Max(1, minutes);
        return m < 60 ? $"{m} мин" : m < 1440 ? m % 60 == 0 || m >= 600 ? $"{m / 60} ч" : $"{m / 60} ч {m % 60} мин" : m % 1440 < 60 ? $"{m / 1440} дн" : $"{m / 1440} дн {m % 1440 / 60} ч";
    }

    // ── рисование ──

    private static readonly Dictionary<(string, string, int), GraphicsPath> Ready = new();

    /// <summary>Контур надписи размером size от точки (0, 0) на линии букв; считается один раз.</summary>
    private static GraphicsPath Outline(string text, string weight, float size)
    {
        var key = (text, weight, (int)(size * 10));
        if (Ready.TryGetValue(key, out var path)) return path;
        if (Ready.Count > 400) { foreach (var old in Ready.Values) old.Dispose(); Ready.Clear(); }
        return Ready[key] = Art.Outline(text, weight, size, 0, 0, size * -0.012f);
    }

    private static float Width(string text, string weight, float size) => text.Length == 0 ? 0 : Outline(text, weight, size).GetBounds().Right;

    private static void Text(Graphics g, string text, string weight, float size, float x, float y, float show, Color color, bool centre = false, bool right = false)
    {
        if (text.Length == 0) return;
        lock (Ready)
        {
            var path = Outline(text, weight, size);
            var box = path.GetBounds();
            if (centre) x -= box.X + box.Width / 2;
            if (right) x -= box.Right;
            var state = g.Save();
            g.TranslateTransform(x, y);
            using (var shade = new Pen(Color.FromArgb((int)(70 * show), 0, 0, 0), size * 0.07f + 3) { LineJoin = LineJoin.Round }) g.DrawPath(shade, path);
            using (var brush = new SolidBrush(Color.FromArgb((int)(255 * Math.Clamp(show, 0, 1)), color))) g.FillPath(brush, path);
            g.Restore(state);
        }
    }

    /// <summary>Делит надпись по словам на строки не шире wide; что не влезло, заменяет многоточием.</summary>
    private static List<string> Wrap(string text, string weight, float size, float wide, int most)
    {
        var lines = new List<string>();
        lock (Ready)
        {
            var line = "";
            foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var longer = line.Length == 0 ? word : line + " " + word;
                if (Width(longer, weight, size) <= wide || line.Length == 0) { line = longer; continue; }
                lines.Add(line);
                line = word;
            }
            if (line.Length > 0) lines.Add(line);
            var cut = lines.Count > most;
            if (cut) lines.RemoveRange(most, lines.Count - most);
            for (var i = 0; i < lines.Count; i++)
            {
                var end = cut && i == most - 1 ? "…" : "";
                var fit = lines[i];
                while (fit.Length > 1 && Width(fit + end, weight, size) > wide) { fit = fit[..^1].TrimEnd(); end = "…"; }
                lines[i] = fit + end;
            }
        }
        return lines;
    }

    private static void Pill(Graphics g, float x, float y, float w, float h, Color color)
    {
        using var brush = new SolidBrush(color);
        using var path = new GraphicsPath();
        path.AddArc(x, y, h, h, 90, 180);
        path.AddArc(x + Math.Max(0, w - h), y, h, h, 270, 180);
        path.CloseFigure();
        g.FillPath(brush, path);
    }

    private static void Dot(Graphics g, float x, float y, float r, Color color, float show)
    {
        using var brush = new SolidBrush(Color.FromArgb((int)(255 * Math.Clamp(show, 0, 1)), color));
        g.FillEllipse(brush, x - r, y - r, 2 * r, 2 * r);
    }
}
