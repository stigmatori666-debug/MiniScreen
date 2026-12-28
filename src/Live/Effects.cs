using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace MiniScreen.Live;

/// <summary>Короткая сценка поверх темы: сердечки, прощание. Рисует целый кадр, пока идёт.</summary>
public abstract class Effect
{
    private readonly Stopwatch _clock = new();
    private readonly ManualResetEventSlim _done = new();

    /// <summary>После конца оставить последний кадр (компьютер выключается), а не возвращать тему.</summary>
    public bool Hold { get; init; }
    public abstract double Seconds { get; }
    /// <summary>С этой секунды тема под сценкой снова живая и рисуется каждый кадр; до неё это неподвижный снимок.</summary>
    public virtual double LiveFrom => double.MaxValue;

    /// <summary>Идёт с первого показанного кадра.</summary>
    public double Elapsed { get { _clock.Start(); return _clock.Elapsed.TotalSeconds; } }
    public void Finish() => _done.Set();
    public bool Wait(TimeSpan limit) => _done.Wait(limit);

    /// <param name="under">Кадр темы, с которого сценка началась (BGRA).</param>
    public abstract void Draw(byte[] under, byte[] output, double t);

    protected static double Smooth(double from, double to, double x)
    {
        x = Math.Clamp((x - from) / (to - from), 0, 1);
        return x * x * (3 - 2 * x);
    }

    protected static double Bell(double x, double width) => Math.Exp(-x * x / (2 * width * width));
}

/// <summary>
/// Сценка в разделе «Оформление». Новая сценка — новый класс с этим интерфейсом: карточка, превью
/// и выбор появятся сами (Modules.cs).
/// </summary>
public interface IScene
{
    string Id { get; }
    string Title { get; }
    string About { get; }
    /// <summary>true — прощание при выключении (выбирают одно), false — сценка по команде.</summary>
    bool Farewell { get; }
    /// <summary>true — заставка темы: её называет поле intro в файле темы, в списке сценок её нет.</summary>
    bool Intro => false;
    /// <summary>Самый красивый момент: по нему рисуется карточка.</summary>
    double Poster { get; }
    /// <param name="text">Надпись пользователя.</param>
    /// <param name="hold">Оставить последний кадр: компьютер выключается.</param>
    Effect Make(string text, SceneFonts fonts, bool hold);
}

public sealed class HeartsScene : IScene
{
    public string Id => "hearts";
    public string Title => "Сердечки";
    public string About => "Огоньки слетаются в бьющееся сердце, под ним пишется ваша надпись";
    public bool Farewell => false;
    public double Poster => 6.4;
    public Effect Make(string text, SceneFonts fonts, bool hold) => new HeartsEffect(text, fonts.Script) { Hold = hold };
}

public sealed class VortexScene : IScene
{
    public string Id => "vortex";
    public string Title => "Кольцо света";
    public string About => "Тема закручивается в светящееся кольцо, «До встречи», искра гаснет";
    public bool Farewell => true;
    public double Poster => 2.6;
    public Effect Make(string text, SceneFonts fonts, bool hold) => new FarewellEffect(fonts.Script) { Hold = hold };
}

/// <summary>Цвет света, доли от 1; больше 1 — пересвет, уходит в белый.</summary>
public readonly record struct Light(float R, float G, float B)
{
    public static Light operator *(Light c, double k) => new((float)(c.R * k), (float)(c.G * k), (float)(c.B * k));
    public static Light Mix(Light a, Light b, double k) => a * (1 - k) + b * k;
    public static Light operator +(Light a, Light b) => new(a.R + b.R, a.G + b.G, a.B + b.B);
}

/// <summary>Холст, где свет складывается: так свечение выглядит свечением, обычное рисование Windows этого не умеет.</summary>
public sealed class LightCanvas
{
    public const int W = FrameCodec.Width, H = FrameCodec.Height;
    public readonly float[] Px = new float[W * H * 3];

    /// <summary>Каждая точка холста считается отдельно, строки идут параллельно.</summary>
    public void Fill(Func<int, int, Light> color) => Parallel.For(0, H, y =>
    {
        var at = y * W * 3;
        for (var x = 0; x < W; x++, at += 3) (Px[at], Px[at + 1], Px[at + 2]) = color(x, y);
    });

    public void Load(byte[] bgra, Light tint) => Parallel.For(0, H, y =>
    {
        for (int i = y * W * 4, o = y * W * 3, end = i + W * 4; i < end; i += 4, o += 3)
            (Px[o], Px[o + 1], Px[o + 2]) = (bgra[i + 2] / 255f * tint.R, bgra[i + 1] / 255f * tint.G, bgra[i] / 255f * tint.B);
    });

    /// <summary>Мягкая светящаяся точка.</summary>
    public void Dot(double cx, double cy, double radius, Light color)
    {
        var reach = radius * 2.8;
        int x0 = Math.Max(0, (int)(cx - reach)), x1 = Math.Min(W - 1, (int)(cx + reach) + 1);
        int y0 = Math.Max(0, (int)(cy - reach)), y1 = Math.Min(H - 1, (int)(cy + reach) + 1);
        if (x0 > x1) return;
        var k = -1 / (2 * radius * radius);
        for (var y = y0; y <= y1; y++)
        {
            var row = Math.Exp((y - cy) * (y - cy) * k);
            for (int x = x0, at = (y * W + x0) * 3; x <= x1; x++, at += 3)
            {
                var v = (float)Math.Max(0, row * Math.Exp((x - cx) * (x - cx) * k) - 0.02);
                Px[at] += color.R * v; Px[at + 1] += color.G * v; Px[at + 2] += color.B * v;
            }
        }
    }

    /// <param name="open">Какая доля ширины уже открыта; без него видно всё.</param>
    /// <summary>Кладёт картинку-маску с поворотом и масштабом. color получает точку маски и отвечает цветом и непрозрачностью.</summary>
    public void Stamp(Mask mask, double cx, double cy, double scale, double angle, Func<float, float, float, (Light Color, float Over)> color, double open = double.MaxValue)
    {
        var (sin, cos) = Math.SinCos(angle);
        var reach = 0.5 * scale * (Math.Abs(cos) * mask.W + Math.Abs(sin) * mask.H) + 1;
        var tall = 0.5 * scale * (Math.Abs(sin) * mask.W + Math.Abs(cos) * mask.H) + 1;
        int x0 = Math.Max(0, (int)(cx - reach)), x1 = Math.Min(W - 1, (int)(cx + reach) + 1);
        int y0 = Math.Max(0, (int)(cy - tall)), y1 = Math.Min(H - 1, (int)(cy + tall) + 1);
        if (x0 > x1 || y0 > y1) return;
        void Row(int y)
        {
            for (int x = x0, at = (y * W + x0) * 3; x <= x1; x++, at += 3)
            {
                double dx = (x - cx) / scale, dy = (y - cy) / scale;
                if (!mask.Read(dx * cos + dy * sin + mask.W / 2.0, dy * cos - dx * sin + mask.H / 2.0, out var a, out var b, out var c)) continue;
                if (open < 2)
                {   // открывается слева направо мягким краем
                    var shown = (float)Math.Clamp((open - (dx / mask.W + 0.5)) / 0.12, 0, 1);
                    (a, b, c) = (a * shown, b * shown, c * shown);
                }
                var (light, over) = color(a, b, c);
                Px[at] = Px[at] * (1 - over) + light.R; Px[at + 1] = Px[at + 1] * (1 - over) + light.G; Px[at + 2] = Px[at + 2] * (1 - over) + light.B;
            }
        }
        if (y1 - y0 > 60) Parallel.For(y0, y1 + 1, Row); else for (var y = y0; y <= y1; y++) Row(y);
    }

    public void Save(byte[] bgra) => Parallel.For(0, H, y =>
    {
        for (int o = y * W * 4, i = y * W * 3, end = o + W * 4; o < end; o += 4, i += 3)
        {
            float r = Px[i], g = Px[i + 1], b = Px[i + 2];
            var extra = (Math.Max(0, r - 1) + Math.Max(0, g - 1) + Math.Max(0, b - 1)) * 0.35f;
            var dither = ((o * 7 >> 2 ^ y * 13) & 7) / 8f; // без него на тёмных переходах видны ступени
            bgra[o] = (byte)Math.Min(255, (b + extra) * 255 + dither);
            bgra[o + 1] = (byte)Math.Min(255, (g + extra) * 255 + dither);
            bgra[o + 2] = (byte)Math.Min(255, (r + extra) * 255 + dither);
            bgra[o + 3] = 255;
        }
    });
}

/// <summary>Заготовка из трёх слоёв (у сердца: форма, объём, блик; у надписи: буквы и свечение).</summary>
public sealed class Mask
{
    public readonly int W, H;
    private readonly float[] _a, _b, _c;

    public Mask(int w, int h, float[] a, float[] b, float[] c) => (W, H, _a, _b, _c) = (w, h, a, b, c);

    public bool Read(double x, double y, out float a, out float b, out float c)
    {
        (a, b, c) = (0, 0, 0);
        x -= 0.5; y -= 0.5;
        int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
        if (ix < 0 || iy < 0 || ix >= W - 1 || iy >= H - 1) return false;
        float fx = (float)(x - ix), fy = (float)(y - iy);
        var at = iy * W + ix;
        float p = (1 - fx) * (1 - fy), q = fx * (1 - fy), r = (1 - fx) * fy, s = fx * fy;
        a = _a[at] * p + _a[at + 1] * q + _a[at + W] * r + _a[at + W + 1] * s;
        b = _b[at] * p + _b[at + 1] * q + _b[at + W] * r + _b[at + W + 1] * s;
        c = _c[at] * p + _c[at + 1] * q + _c[at + W] * r + _c[at + W + 1] * s;
        return a > 0.002f || b > 0.002f || c > 0.002f;
    }

    /// <summary>Уменьшенная вдвое копия: мелкие сердечки из большой картинки рябили бы.</summary>
    public Mask Half()
    {
        int w = W / 2, h = H / 2;
        float[] Shrink(float[] from)
        {
            var to = new float[w * h];
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    to[y * w + x] = (from[2 * y * W + 2 * x] + from[2 * y * W + 2 * x + 1] + from[(2 * y + 1) * W + 2 * x] + from[(2 * y + 1) * W + 2 * x + 1]) / 4;
            return to;
        }
        return new Mask(w, h, Shrink(_a), Shrink(_b), Shrink(_c));
    }

    public static float[] Blur(float[] from, int w, int h, int radius, int passes = 3)
    {
        var (a, b) = ((float[])from.Clone(), new float[from.Length]);
        for (var pass = 0; pass < passes; pass++)
        {
            Line(a, b, w, h, 1, w); (a, b) = (b, a);
            Line(a, b, h, w, w, 1); (a, b) = (b, a);
        }
        return a;

        void Line(float[] src, float[] dst, int length, int lines, int step, int next) => Parallel.For(0, lines, n =>
        {
            double sum = 0;
            var start = n * next;
            for (var i = 0; i < Math.Min(radius, length); i++) sum += src[start + i * step];
            for (var i = 0; i < length; i++)
            {
                if (i + radius < length) sum += src[start + (i + radius) * step];
                if (i - radius - 1 >= 0) sum -= src[start + (i - radius - 1) * step];
                dst[start + i * step] = (float)(sum / (2 * radius + 1));
            }
        });
    }

    /// <summary>Точка контура сердца, угол 0..2π; ширина сердца около 2.</summary>
    public static (double X, double Y) HeartPoint(double angle) => (Math.Pow(Math.Sin(angle), 3),
        -(13 * Math.Cos(angle) - 5 * Math.Cos(2 * angle) - 2 * Math.Cos(3 * angle) - Math.Cos(4 * angle)) / 16);

    /// <summary>Объёмное сердце: форма, рассеянный свет, блик.</summary>
    public static Mask Heart(int size)
    {
        const int sides = 160;
        var outline = Enumerable.Range(0, sides).Select(i => HeartPoint(i * 2 * Math.PI / sides)).ToArray();
        var form = new float[size * size];
        const int fine = 3;
        Parallel.For(0, size, y =>
        {
            for (var x = 0; x < size; x++)
            {
                var hits = 0;
                for (var s = 0; s < fine * fine; s++)
                {
                    var px = ((x + (s % fine + 0.5) / fine) / size * 2 - 1) * 1.12;
                    var py = ((y + (s / fine + 0.5) / fine) / size * 2 - 1) * 1.12 + 0.1;
                    var inside = false;
                    for (int i = 0, j = sides - 1; i < sides; j = i++)
                    {
                        var (a, b) = (outline[i], outline[j]);
                        if (a.Y > py != b.Y > py && px < (b.X - a.X) * (py - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
                    }
                    if (inside) hits++;
                }
                form[y * size + x] = hits / (float)(fine * fine);
            }
        });
        // Высота «подушки» — размытая форма: гладко, без складки посередине.
        var wide = Blur(form, size, size, size / 11);
        var height = Blur(wide.Select(v => (float)Math.Sqrt(Math.Clamp((v - 0.4) / 0.6, 0, 1))).ToArray(), size, size, Math.Max(1, size / 90));
        float[] soft = new float[form.Length], shine = new float[form.Length];
        for (var y = 1; y < size - 1; y++)
            for (var x = 1; x < size - 1; x++)
            {
                var at = y * size + x;
                double nx = (height[at - 1] - height[at + 1]) * size * 0.11, ny = (height[at - size] - height[at + size]) * size * 0.11;
                var length = Math.Sqrt(nx * nx + ny * ny + 1);
                var (lx, ly, lz) = (-0.45, -0.62, 0.64);
                var light = (nx * lx + ny * ly + lz) / length;
                var rim = Math.Pow(1 - 1 / length, 2);
                soft[at] = (float)(form[at] * (0.2 + 0.85 * Math.Max(0, light) + 0.5 * rim * Math.Max(0, ny / length)));
                var (hx, hy, hz) = (-0.25, -0.342, 0.906);
                shine[at] = (float)(form[at] * Math.Pow(Math.Max(0, (nx * hx + ny * hy + hz) / length), 46));
            }
        return new Mask(size, size, form, soft, shine);
    }

    /// <summary>Строка по одной букве с разрядкой; отвечает её размером.</summary>
    private static SizeF Spaced(Graphics measure, string text, Font font, float spacing, Action<string, float>? draw)
    {
        float x = 0, tall = 0;
        foreach (var letter in text.Select(c => c.ToString()))
        {
            var box = measure.MeasureString(letter, font, PointF.Empty, StringFormat.GenericTypographic);
            tall = Math.Max(tall, box.Height);
            if (letter == " ") { x += font.Size * 0.3f; continue; }
            draw?.Invoke(letter, x);
            x += box.Width + font.Size * spacing;
        }
        return new SizeF(x - font.Size * spacing, tall);
    }

    /// <summary>Надпись: буквы, близкое и дальнее свечение. Длинная ужимается по ширине.</summary>
    /// <param name="spacing">Разрядка между буквами, доля размера.</param>
    public static Mask Words(string text, FontFamily family, float size, int most, float spacing = 0)
    {
        using var probe = new Bitmap(1, 1);
        using var measure = Graphics.FromImage(probe);
        SizeF Box(float s) { using var f = new Font(family, s, GraphicsUnit.Pixel); return spacing > 0 ? Spaced(measure, text, f, spacing, null) : measure.MeasureString(text, f); }
        var box = Box(size);
        if (box.Width > most) { size *= most / box.Width; box = Box(size); }
        const int pad = 60;
        int w = (int)box.Width + pad * 2, h = (int)box.Height + pad * 2;
        using var bitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            using var font = new Font(family, size, GraphicsUnit.Pixel);
            if (spacing > 0) Spaced(measure, text, font, spacing, (letter, x) => g.DrawString(letter, font, Brushes.White, pad + x, pad, StringFormat.GenericTypographic));
            else g.DrawString(text, font, Brushes.White, pad, pad);
        }
        var pixels = new int[w * h];
        var bits = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(bits.Scan0, pixels, 0, pixels.Length);
        bitmap.UnlockBits(bits);
        var letters = pixels.Select(p => (p >> 24 & 255) / 255f).ToArray();
        return new Mask(w, h, letters, Blur(letters, w, h, 4), Blur(letters, w, h, 15));
    }
}

/// <summary>Шрифты надписей из папки программы; лицензии OFL лежат рядом с файлами.</summary>
public sealed class SceneFonts
{
    private static readonly PrivateFontCollection Loaded = new();
    private static readonly HashSet<string> Files = new();
    private readonly string _folder;

    public SceneFonts(string folder) => _folder = folder;

    /// <summary>Рукописный, на основе Marck Script.</summary>
    public FontFamily Script => Get("MiniScreen Script");
    /// <summary>Строгий с засечками, на основе Cormorant Garamond.</summary>
    public FontFamily Serif => Get("MiniScreen Serif");

    private FontFamily Get(string name)
    {
        lock (Files)
        {
            var file = Path.Combine(_folder, name.Replace(" ", "") + ".ttf");
            if (!Files.Contains(file) && File.Exists(file)) { Loaded.AddFontFile(file); Files.Add(file); }
            return Loaded.Families.Concat(FontFamily.Families).FirstOrDefault(f => f.Name == name) ?? new FontFamily("Segoe UI");
        }
    }
}

/// <summary>Огоньки слетаются в сердце, оно бьётся, рассыпая маленькие, и появляется надпись.</summary>
public sealed class HeartsEffect : Effect
{
    private const double CX = 512, CY = 232, Size = 150; // центр и половина ширины большого сердца
    private const double Born = 2.5, Beat = 1.12, Leave = 8.6;
    private const int Lights = 620;

    private static readonly Light Rose = new(1f, 0.13f, 0.33f), Pink = new(1f, 0.45f, 0.66f), Lilac = new(0.86f, 0.78f, 1f);
    private static readonly Lazy<Mask[]> Hearts = new(() =>
    {
        var list = new List<Mask> { Mask.Heart(384) };
        while (list.Count < 5) list.Add(list[^1].Half());
        return list.ToArray();
    });

    private readonly Mask? _words;
    private readonly LightCanvas _canvas = new();
    private readonly (double Angle, double Delay, double Travel, double Spin, double Far, double Off, double Size, double Tone)[] _lights;

    public HeartsEffect(string text, FontFamily family)
    {
        _words = string.IsNullOrWhiteSpace(text) ? null : Mask.Words(text.Trim(), family, 104, 900);
        _ = Hearts.Value;
        var random = new Random(14);
        _lights = Enumerable.Range(0, Lights).Select(i => (random.NextDouble() * 2 * Math.PI, random.NextDouble() * 0.8, 1.2 + random.NextDouble() * 0.5,
            random.NextDouble() * 2 * Math.PI, 420 + random.NextDouble() * 320, (random.NextDouble() - 0.5) * 2, 0.9 + 1.5 * Math.Pow(random.NextDouble(), 3), random.NextDouble())).ToArray();
    }

    public override double Seconds => 10.2;

    private static double Pulse(double t)
    {
        if (t < Born) return 0;
        var p = (t - Born) % Beat;
        return Bell(p - 0.09, 0.05) + 0.55 * Bell(p - 0.33, 0.06); // «тук-тук»
    }

    public override void Draw(byte[] under, byte[] output, double t)
    {
        var night = Smooth(0, 1.1, t) * Smooth(Seconds, Seconds - 1.1, t);
        var gone = Smooth(Leave, Leave + 0.9, t);
        var pulse = Pulse(t) * (1 - gone);
        _canvas.Load(under, Light.Mix(new Light(1, 1, 1), new Light(0.045f, 0.015f, 0.035f), night));

        // Дальние размытые огни.
        var random = new Random(3);
        for (var i = 0; i < 16; i++)
        {
            double x = random.NextDouble() * 1100 - 40, speed = 12 + random.NextDouble() * 22, start = random.NextDouble() * 760, r = 20 + random.NextDouble() * 52, tone = random.NextDouble();
            var y = 680 - (start + t * speed) % 760;
            _canvas.Dot(x + 16 * Math.Sin(t * 0.5 + i), y, r, Light.Mix(Rose, Lilac, tone) * (night * (0.05 + 0.06 * tone)));
        }

        var alive = Smooth(Born - 0.25, Born + 0.25, t) * (1 - gone);
        // Общее сияние за сердцем.
        _canvas.Dot(CX, CY, 170, Rose * ((0.1 + 0.42 * alive + 0.3 * pulse) * night * (1 - 0.6 * gone)));
        // Волна света от каждого удара.
        if (t > Born && t < Leave + 0.6)
        {
            var since = (t - Born) % Beat;
            var number = (int)((t - Born) / Beat);
            var ring = 130 + 520 * (1 - Math.Pow(1 - since / Beat, 2));
            var power = (number == 0 ? 0.9 : 0.34) * Math.Pow(1 - since / Beat, 1.8) * (1 - gone);
            Wave(ring, 12 + 26 * since / Beat, Light.Mix(Pink, Lilac, 0.4) * power);
        }

        Burst(t, behind: true);
        if (alive > 0.001)
        {
            var scale = (0.86 + 0.14 * Smooth(Born - 0.25, Born + 0.2, t) + 0.085 * pulse + 0.25 * gone) * Size * 2 * 1.12 / 384;
            var glow = 0.92 + 0.5 * pulse + 1.6 * Bell(t - Born, 0.16); // вспышка в момент рождения
            _canvas.Stamp(Hearts.Value[0], CX, CY, scale, 0.035 * Math.Sin(t * 1.3), (form, soft, shine) =>
            {
                var a = (float)(form * alive);
                return (Rose * (soft * glow * alive) + Lilac * (shine * 0.85 * alive), a);
            });
        }
        FlyingLights(t, gone);
        Burst(t, behind: false);

        if (_words is { } words)
        {
            var open = Smooth(Born + 0.7, Born + 2.7, t) * 1.25; // надпись пишется слева направо
            var fade = (1 - gone);
            if (open > 0 && fade > 0)
            {
                const double y = 492;
                _canvas.Stamp(words, CX, y, 1, 0, (letters, near, far) => (Light.Mix(new Light(1, 1, 1), Pink, 0.1) * (letters * fade) + Pink * (near * 0.5 * fade) + Rose * (far * (0.75 + 0.5 * pulse) * fade), (float)(letters * fade)),
                    open);
                var front = CX + (open / 1.25 * 1.16 - 0.58) * words.W;
                if (open < 1.24)
                    for (var i = 0; i < 9; i++)
                        _canvas.Dot(front - i * 9 + 3 * Math.Sin(t * 31 + i), y + 20 * Math.Sin(t * 13 + i * 0.8), 5.5 - i * 0.45, Lilac * (0.9 - i * 0.09));
            }
        }
        _canvas.Save(output);
    }

    private void Wave(double radius, double width, Light color) => Parallel.For(0, LightCanvas.H, y =>
    {
        for (var x = 0; x < LightCanvas.W; x++)
        {
            double dx = x - CX, dy = y - CY;
            var d = Math.Sqrt(dx * dx + dy * dy) - radius;
            if (Math.Abs(d) > width * 3) continue;
            var v = (float)Bell(d, width);
            var at = (y * LightCanvas.W + x) * 3;
            _canvas.Px[at] += color.R * v; _canvas.Px[at + 1] += color.G * v; _canvas.Px[at + 2] += color.B * v;
        }
    });

    /// <summary>Огоньки летят по спирали к контуру, живут на нём и в конце разлетаются.</summary>
    private void FlyingLights(double t, double gone)
    {
        foreach (var l in _lights)
        {
            var u = Math.Clamp((t - 0.15 - l.Delay) / l.Travel, 0, 1);
            if (u <= 0) continue;
            u = 1 - Math.Pow(1 - u, 3);
            var beat = 1 + 0.085 * Pulse(t) * (u >= 1 ? 1 : 0);
            // На контуре огоньки медленно текут по кругу.
            var (hx, hy) = Mask.HeartPoint(l.Angle + Math.Max(0, t - Born) * 0.22);
            var away = 1 + Math.Pow(gone, 1.4) * (1.5 + 1.6 * l.Tone);
            var toX = CX + hx * Size * 1.005 * beat * away + l.Off * 3;
            var toY = CY + (hy - 0.1) * Size * 1.005 * beat * away + l.Off * 3 - gone * 90 * l.Tone;
            var turn = l.Spin + (1 - u) * 3.4;
            var fromX = CX + Math.Cos(turn) * l.Far * 1.25; var fromY = CY + Math.Sin(turn) * l.Far;
            var (x, y) = (fromX + (toX - fromX) * u, fromY + (toY - fromY) * u);
            var twinkle = 0.65 + 0.35 * Math.Sin(t * (4 + 5 * l.Tone) + l.Spin * 9);
            var rest = u >= 1 ? 0.42 : 0.8; // пока летит, ярче
            var power = Smooth(0, 0.2, u) * twinkle * rest * (1 - Smooth(0.35, 1, gone));
            if (power <= 0.01) continue;
            var color = Light.Mix(Pink, Lilac, l.Tone);
            _canvas.Dot(x, y, l.Size, color * (power * 1.5));
            _canvas.Dot(x, y, l.Size * 3.6, color * (power * 0.16));
            if (u < 0.97)
            {   // след в полёте
                var before = 1 - Math.Pow(1 - Math.Clamp((t - 0.19 - l.Delay) / l.Travel, 0, 1), 3);
                var past = l.Spin + (1 - before) * 3.4;
                double px = CX + Math.Cos(past) * l.Far * 1.25, py = CY + Math.Sin(past) * l.Far;
                (px, py) = (px + (toX - px) * before, py + (toY - py) * before);
                for (var i = 1; i <= 3; i++)
                    _canvas.Dot(x + (px - x) * i / 3, y + (py - y) * i / 3, l.Size * 0.9, color * (power * 0.55 / i));
            }
        }
    }

    /// <summary>Маленькие сердечки вылетают с каждым ударом и поднимаются, покачиваясь.</summary>
    private void Burst(double t, bool behind)
    {
        for (var beat = 0; Born + beat * Beat < Math.Min(t, Leave); beat++)
        {
            var age = t - Born - beat * Beat;
            if (age > 4.2) continue;
            var random = new Random(100 + beat);
            for (var i = 0; i < (beat == 0 ? 20 : 9); i++)
            {
                double direction = random.NextDouble() * 2 * Math.PI, push = 120 + random.NextDouble() * 330, size = 13 + 34 * Math.Pow(random.NextDouble(), 1.7),
                       life = 2.4 + random.NextDouble() * 1.7, sway = random.NextDouble() * 6.28, tone = random.NextDouble();
                if (i % 2 == 0 != behind || age > life) continue;
                var slow = 1 - Math.Exp(-age * 2.1);
                var x = CX + Math.Cos(direction) * (70 + push * slow) * 1.2 + 14 * Math.Sin(age * 2.2 + sway) * slow;
                var y = CY + Math.Sin(direction) * (50 + push * slow) * 0.8 - 26 * age * age;
                var show = Smooth(0, 0.15, age) * Smooth(life, life * 0.6, age);
                var grown = size * 2 * (0.5 + 0.5 * Smooth(0, 0.35, age));
                var masks = Hearts.Value;
                var level = 0;
                while (level < masks.Length - 1 && masks[level + 1].W >= grown) level++;
                var color = Light.Mix(Rose, Pink, tone * 0.8);
                _canvas.Dot(x, y, size * 0.9, color * (0.22 * show));
                _canvas.Stamp(masks[level], x, y, grown / masks[level].W, 0.35 * Math.Sin(age * 1.8 + sway), (form, soft, shine) =>
                    (color * (soft * show) + Lilac * (shine * 0.8 * show), (float)(form * show)));
            }
        }
    }
}

/// <summary>Прощание: тема воронкой уходит в кольцо света, кольцо сжимается в искру и гаснет.</summary>
public sealed class FarewellEffect : Effect
{
    private const double CX = 512, CY = 262, Ring = 128; // то же кольцо, что в анимации включения
    private static readonly Light Violet = new(0.69f, 0.63f, 0.93f), White = new(0.99f, 0.97f, 1f), Ice = new(0.85f, 0.81f, 1f);

    private readonly Mask _words;
    private readonly LightCanvas _canvas = new();
    private readonly (double Angle, double Far, double Delay, double Size, double Tone, double Off)[] _lights;

    public FarewellEffect(FontFamily family, string text = "До встречи")
    {
        _words = Mask.Words(text, family, 92, 900);
        var random = new Random(21);
        _lights = Enumerable.Range(0, 420).Select(_ => (random.NextDouble() * 2 * Math.PI, 250 + random.NextDouble() * 420, random.NextDouble() * 0.7,
            0.9 + 1.4 * Math.Pow(random.NextDouble(), 3), random.NextDouble(), (random.NextDouble() - 0.5) * 2)).ToArray();
    }

    /// <summary>Windows даёт программе на прощание около пяти секунд, поэтому укладываемся в четыре.</summary>
    public override double Seconds => 4.0;

    public override void Draw(byte[] under, byte[] output, double t)
    {
        var pull = Smooth(0, 1.55, t);
        var fall = Math.Pow(pull, 1.6);
        var end = Smooth(3.0, 3.55, t);
        var ringSize = Ring * (1 - Math.Pow(end, 2)) + 1;
        var lit = Smooth(0.7, 1.5, t) * Smooth(3.62, 3.4, t);
        _canvas.Fill((x, y) =>
        {
            double dx = x - CX, dy = y - CY;
            var r = Math.Sqrt(dx * dx + dy * dy);
            Light color = default;
            if (pull < 1)
            {
                // Откуда берётся точка: чем ближе к центру, тем сильнее закрутка и сжатие.
                var scale = 1 / Math.Max(0.02, 1 - fall);
                var twist = fall * 5.5 * Math.Exp(-r / 330);
                var (sin, cos) = Math.SinCos(twist);
                var stretch = 1 + (scale - 1) * (0.55 + 0.45 * Math.Exp(-r / 260));
                double sx = CX + (dx * cos + dy * sin) * stretch, sy = CY + (dy * cos - dx * sin) * stretch;
                int ix = (int)Math.Floor(sx), iy = (int)Math.Floor(sy);
                if (ix >= 0 && iy >= 0 && ix < LightCanvas.W - 1 && iy < LightCanvas.H - 1)
                {
                    float fx = (float)(sx - ix), fy = (float)(sy - iy);
                    var at = (iy * LightCanvas.W + ix) * 4;
                    float Mix(int c) => ((under[at + c] * (1 - fx) + under[at + 4 + c] * fx) * (1 - fy) + (under[at + LightCanvas.W * 4 + c] * (1 - fx) + under[at + LightCanvas.W * 4 + 4 + c] * fx) * fy) / 255f;
                    // К концу изображение светлеет в цвет кольца и гаснет.
                    var picture = new Light(Mix(2), Mix(1), Mix(0));
                    var gray = picture.R * 0.3 + picture.G * 0.59 + picture.B * 0.11;
                    var border = Math.Min(Math.Min(sx, LightCanvas.W - sx), Math.Min(sy, LightCanvas.H - sy));
                    var edge = 1 - Smooth(0, 0.35, pull) * (1 - Smooth(0, 90, border)); // край растворяется, а не режется
                    color = Light.Mix(picture, Ice * (gray * 1.5), pull) * (edge * (1 - Smooth(0.72, 1, pull)));
                }
            }
            if (lit <= 0) return color;
            var d = r - ringSize;
            var width = 1 + end;
            var a = Math.Atan2(dy, dx);
            // Кольцо переливается, по нему бегут три огня с хвостами.
            var shade = 0.6 + 0.4 * Math.Cos(a * 1 - t * 2.6) * Math.Cos(a - t * 2.6);
            var run = (a / (2 * Math.PI) * 3 - t * 1.35) % 1; if (run < 0) run += 1;
            var tail = Math.Pow(run, 5) * Smooth(1, 0.985, run);
            var core = Bell(d, 2.1 * width) * (0.75 * shade + 1.5 * tail);
            var near = Math.Exp(-Math.Abs(d) / 9) * (0.4 * shade + 0.6 * tail);
            var wide = Math.Exp(-Math.Abs(d) / 48) * 0.17;
            return color + Light.Mix(Violet, White, 0.35 + 0.65 * tail) * (core * lit) + Violet * ((near + wide) * lit);
        });

        foreach (var l in _lights)
        {
            var u = Math.Clamp((t - 0.1 - l.Delay) / 1.25, 0, 1);
            if (u <= 0) continue;
            var eased = u * u * (3 - 2 * u);
            var angle = l.Angle + eased * 3.6 + Math.Max(0, t - 1.4) * (1.1 + 0.5 * l.Tone);
            var r = l.Far + (ringSize + l.Off * 7 * ringSize / Ring - l.Far) * eased;
            var power = Smooth(0, 0.15, u) * (0.45 + 0.55 * Math.Sin(t * (5 + 4 * l.Tone) + l.Angle * 7) * 0.5 + 0.2) * Smooth(3.6, 3.35, t);
            if (power <= 0.01) continue;
            var color = Light.Mix(Violet, White, l.Tone);
            _canvas.Dot(CX + Math.Cos(angle) * r, CY + Math.Sin(angle) * r, l.Size, color * (power * 1.2));
            if (u < 1) _canvas.Dot(CX + Math.Cos(angle - 0.05) * (r + 7), CY + Math.Sin(angle - 0.05) * (r + 7), l.Size * 1.2, color * (power * 0.5));
        }

        // Последняя искра с лучом.
        var spark = Bell(t - 3.58, 0.13);
        if (spark > 0.01)
        {
            _canvas.Dot(CX, CY, 4 + 9 * spark, White * (2.2 * spark));
            _canvas.Dot(CX, CY, 90, Violet * (0.5 * spark));
            for (var x = -330; x <= 330; x += 3) _canvas.Dot(CX + x * spark, CY, 1.6, Ice * (0.55 * spark * Math.Pow(1 - Math.Abs(x) / 330.0, 2)));
        }

        var open = Smooth(1.25, 2.2, t) * 1.25;
        var fade = Smooth(3.35, 2.95, t);
        if (open > 0 && fade > 0)
            _canvas.Stamp(_words, CX, 488, 1, 0, (letters, near, far) => (White * (letters * fade) + Ice * (near * 0.4 * fade) + Violet * (far * 0.75 * fade), (float)(letters * fade)), open);
        _canvas.Save(output);
    }
}
