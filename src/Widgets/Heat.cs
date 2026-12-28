using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

/// <summary>Цвет по нагреву: холодно синий, дальше зелёный, жёлтый, оранжевый и красный.</summary>
public static class HeatColor
{
    private static readonly Color Blue = Color.FromArgb(59, 130, 246), Green = Color.FromArgb(34, 210, 100),
        Yellow = Color.FromArgb(250, 204, 21), Orange = Color.FromArgb(255, 122, 24), Red = Color.FromArgb(255, 45, 55);

    /// <summary>Пороги в настройках: до какой температуры зелёный и с какой красный.</summary>
    public static readonly Field GreenTo = new("green", "Зелёный до, ℃", "number", 45), RedFrom = new("red", "Красный с, ℃", "number", 80);

    public static readonly Field Source = new("source", "Следить за", "select", "max", new Choice[]
    {
        new("max", "Что горячее: процессор или видеокарта"), new("cpu.temp", "Процессор"), new("gpu.temp", "Видеокарта"),
    });

    public static float Temperature(WidgetConfig c, Frame frame)
    {
        var source = c.Str("source", "max");
        var keys = source == "max" ? new[] { "cpu.temp", "gpu.temp" } : new[] { source };
        return keys.Select(k => frame.Data.TryGetValue(k, out var v) && v is float f ? f : 0f).Max();
    }

    private static (float Green, float Red) Limits(WidgetConfig c)
    {
        var green = c.Num("green", 45);
        return (green, Math.Max(green + 5, c.Num("red", 80)));
    }

    public static Color For(WidgetConfig c, Frame frame)
    {
        var t = Temperature(c, frame);
        var (green, red) = Limits(c);
        var span = red - green;
        var stops = new[]
        {
            (At: green - 12, Color: Blue), (At: green - 5, Color: Green), (At: green, Color: Green),
            (At: green + span * 0.3f, Color: Yellow), (At: green + span * 0.65f, Color: Orange), (At: red, Color: Red),
        };
        if (t <= stops[0].At) return Blue;
        for (var i = 1; i < stops.Length; i++)
            if (t <= stops[i].At)
                return Mix(stops[i - 1].Color, stops[i].Color, (t - stops[i - 1].At) / (stops[i].At - stops[i - 1].At));
        return Red;
    }

    /// <summary>Насколько горячо: 0 — зелёная зона, 1 — красная.</summary>
    public static float Part(WidgetConfig c, Frame frame)
    {
        var (green, red) = Limits(c);
        return Math.Clamp((Temperature(c, frame) - green) / (red - green), 0, 1);
    }

    public static Color Mix(Color a, Color b, double k) => Color.FromArgb(
        (int)(a.R + (b.R - a.R) * k), (int)(a.G + (b.G - a.G) * k), (int)(a.B + (b.B - a.B) * k));
}

/// <summary>Заготовки картинок: считаются по точкам один раз, дальше только поворачиваются и красятся.
/// Так края и размытие гладкие, а каждый кадр стоит дёшево.</summary>
internal static class Sprites
{
    /// <param name="shade">Точка в долях радиуса от центра → яркость (0..1) и непрозрачность (0..1).</param>
    public static Bitmap Make(int width, int height, Func<double, double, (double Light, double Alpha)> shade)
    {
        var pixels = new int[width * height];
        System.Threading.Tasks.Parallel.For(0, height, y =>
        {
            for (var x = 0; x < width; x++)
            {
                var (light, alpha) = shade((x + 0.5) * 2 / width - 1, (y + 0.5) * 2 / height - 1);
                var a = (int)Math.Round(255 * Math.Clamp(alpha, 0, 1));
                var v = (int)Math.Round(a * Math.Clamp(light, 0, 1)); // яркость уже умножена на непрозрачность
                pixels[y * width + x] = a << 24 | v << 16 | v << 8 | v;
            }
        });
        return FromPixels(pixels, width, height);
    }

    public static Bitmap FromPixels(int[] pixels, int width, int height)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
        bitmap.UnlockBits(data);
        return bitmap;
    }

    /// <summary>Рисует белую заготовку нужным цветом и с нужной силой.</summary>
    public static void Tinted(Graphics g, Bitmap sprite, RectangleF to, Color color, double alpha = 1)
    {
        using var paint = new ImageAttributes();
        paint.SetColorMatrix(new ColorMatrix
        {
            Matrix00 = color.R / 255f, Matrix11 = color.G / 255f, Matrix22 = color.B / 255f, Matrix33 = (float)Math.Clamp(alpha, 0, 1),
        });
        // Через сдвиг и масштаб: так место бывает и дробным, искры плывут без дрожи.
        var state = g.Save();
        g.TranslateTransform(to.X, to.Y);
        g.ScaleTransform(to.Width / sprite.Width, to.Height / sprite.Height);
        lock (sprite) // одну заготовку могут рисовать сразу экран и предпросмотр, а GDI+ этого не терпит
            g.DrawImage(sprite, new Rectangle(0, 0, sprite.Width, sprite.Height), 0, 0, sprite.Width, sprite.Height, GraphicsUnit.Pixel, paint);
        g.Restore(state);
    }

    public static double Smooth(double from, double to, double x)
    {
        x = Math.Clamp((x - from) / (to - from), 0, 1);
        return x * x * (3 - 2 * x);
    }

    public static double Bell(double x, double width) => Math.Exp(-x * x / (2 * width * width));
}

/// <summary>Пламя и искры снизу: цвет, сила и высота идут за нагревом.</summary>
public sealed class Heat : IWidget, IAnimated, IOnScreen
{
    public const string Name = "heat";
    private const int W = 160, H = 94, Sparks = 70;

    private static readonly Lazy<Bitmap> Ember = new(() => Sprites.Make(32, 32, (x, y) =>
    {
        var r = Math.Sqrt(x * x + y * y);
        return (1, (0.95 * Sprites.Bell(r, 0.13) + 0.38 * Sprites.Bell(r, 0.36)) * Sprites.Smooth(1, 0.75, r));
    }));

    public string Type => Name;
    public string Title => "Пламя нагрева";
    public (int W, int H) DefaultSize => (1024, 600);
    public IReadOnlyList<Field> Fields { get; } = new Field[] { HeatColor.Source, HeatColor.GreenTo, HeatColor.RedFrom };

    private static Color Core(Color color, float part) => HeatColor.Mix(color, Color.FromArgb(255, 170, 70), 0.3 * part); // сердцевина пламени светлее и желтее
    private static Color SparkColor(Color color) => HeatColor.Mix(color, Color.FromArgb(255, 225, 170), 0.5);

    /// <summary>То же пламя силами экрана: формулы повторены в device/effects.h.</summary>
    public bool OnScreen(WidgetConfig c, Frame frame, Live.ScreenEffects effects)
    {
        var part = HeatColor.Part(c, frame);
        var color = HeatColor.For(c, frame);
        effects.AddFlame(part, color, Core(color, part), SparkColor(color), new Rectangle(c.X, c.Y, c.W, c.H), SparkList.Value);
        return true;
    }

    // Искры: у каждой своё место, срок, размер и ветер.
    private static readonly Lazy<Live.ScreenEffects.Spark[]> SparkList = new(() =>
    {
        var random = new Random(5);
        var list = new Live.ScreenEffects.Spark[Sparks];
        for (var i = 0; i < Sparks; i++)
        {
            double x = random.NextDouble(), period = 3.2 + random.NextDouble() * 4.5, start = random.NextDouble(),
                   size = 5 + 15 * Math.Pow(random.NextDouble(), 2.2), wind = random.NextDouble() * 6.28;
            list[i] = new((float)x, (float)period, (float)start, (float)size, (float)wind);
        }
        return list;
    });

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var part = HeatColor.Part(c, frame);
        var color = HeatColor.For(c, frame);
        var time = frame.Time;
        var hot = Core(color, part);
        // В красной зоне пламя медленно «дышит».
        var breath = 1 + 0.12 * Sprites.Smooth(0.75, 1, part) * Math.Sin(time * 2.4);
        var height = (0.62 + 0.45 * part) * breath;
        var power = 0.62 + 0.33 * part;
        var pixels = new int[W * H];
        System.Threading.Tasks.Parallel.For(0, H, y =>
        {
            var up = 1 - (y + 0.5) / H; // 0 внизу, 1 вверху
            for (var x = 0; x < W; x++)
            {
                var u = (x + 0.5) / W;
                // Несколько волн искажают друг друга и ползут вверх: получаются языки, а не полосы.
                var climb = up * 3.2 - time * (0.22 + 0.3 * part);
                var bend = 0.5 * Math.Sin(u * 5 + climb * 1.7 + time * 0.13) + 0.3 * Math.Sin(u * 11 - climb * 2.3 + 1.7);
                var noise = 0.5 + 0.28 * Math.Sin(u * 8.5 + bend * 2.6 + time * 0.21) + 0.22 * Math.Sin(climb * 3.1 + bend * 3.4 + u * 3);
                var edge = 0.8 + 0.2 * Math.Cos((u - 0.5) * Math.PI * 1.1);
                var level = 1 - up / (height * edge * (0.62 + 0.6 * noise));
                if (level <= 0) continue;
                var k = power * Math.Pow(level, 1.55) * (0.72 + 0.4 * noise);
                // Дрожание в полступени прячет полосы на плавных переходах.
                var dither = ((x * 73 ^ y * 151) & 15) / 16.0;
                var a = Math.Clamp(k, 0, 0.92);
                var core = Math.Pow(level, 4) * (0.3 + 0.5 * part);
                var tone = HeatColor.Mix(color, hot, core);
                pixels[y * W + x] = (int)(a * 255 + dither) << 24 | (int)(a * tone.R + dither) << 16 | (int)(a * tone.G + dither) << 8 | (int)(a * tone.B + dither);
            }
        });
        using (var small = Sprites.FromPixels(pixels, W, H))
            Motion.Stretch(g, small, new Rectangle(c.X - 6, c.Y - 6, c.W + 12, c.H + 12));
        Embers(g, c, SparkColor(color), part, time);
    }

    /// <summary>Чем горячее, тем больше искр и тем выше они поднимаются; каждая вьётся, мерцает и гаснет.</summary>
    private static void Embers(Graphics g, WidgetConfig c, Color color, float part, double time)
    {
        for (var i = 0; i < Sparks; i++)
        {
            var (x, period, start, size, wind) = SparkList.Value[i];
            var strength = Sprites.Smooth(0, 0.12, part - i / (double)Sparks * 0.85);
            if (strength <= 0) continue;
            var life = (start + time / period) % 1;
            var rise = c.H * (0.35 + 0.6 * part) * (1 - Math.Pow(1 - life, 1.5)); // вырывается быстро, потом тормозит
            var sway = 26 * life * Math.Sin(life * 7 + wind) + 9 * Math.Sin(life * 17 + wind * 2);
            var fade = Sprites.Smooth(0, 0.08, life) * Sprites.Smooth(1, 0.45, life) * (0.75 + 0.25 * Math.Sin(time * 9 + wind * 5));
            var d = (float)(size * (1.15 - 0.6 * life));
            Sprites.Tinted(g, Ember.Value, new RectangleF((float)(c.X + x * c.W + sway) - d / 2, (float)(c.Y + c.H + 6 - rise) - d / 2, d, d), color, strength * fade);
        }
    }
}

/// <summary>Вентилятор с подсветкой: крутится как настоящий, свет кольца идёт за нагревом.</summary>
public sealed class Fan : IWidget, IAnimated, IOnScreen
{
    private const int Blades = 9;
    private const double Pitch = 2 * Math.PI / Blades, Hub = 0.25, Tip = 0.83, RingAt = 0.895;
    private const double TopSpeed = 1.5;                  // оборотов в секунду: быстрее на 30 кадрах лопасти поехали бы назад
    private const double Shutter = 0.75, BlurStep = 1.5;  // выдержка в долях кадра; шаг заготовок смаза, градусы

    /// <summary>Инерция: обороты и огни набираются и спадают плавно.</summary>
    private sealed class Spin { public double Angle, Light, Speed = -1, Time; }
    private static readonly ConditionalWeakTable<WidgetConfig, Spin> Spins = new();
    private static readonly Dictionary<(string Part, int Size, int Blur), Bitmap> Ready = new();

    public string Type => "fan";
    public string Title => "Вентилятор (крутится)";
    public (int W, int H) DefaultSize => (260, 260);
    public IReadOnlyList<Field> Fields { get; } = new Field[]
    {
        new("speed", "Чей вентилятор", "select", "gpu.fan", new Choice[] { new("gpu.fan", "Видеокарта"), new("cpu.fan", "Процессор") }
            .Concat(Enumerable.Range(1, 8).Select(i => new Choice($"fan.{i}", $"Разъём {i} на плате"))).ToList()),
        HeatColor.Source, HeatColor.GreenTo, HeatColor.RedFrom,
        new("color", "Цвет лопастей", "color", "#f4f6ff"),
    };

    /// <summary>Скорость в долях от полной: видеокарта отдаёт проценты, плата — обороты.</summary>
    public static float Speed(string key, IReadOnlyDictionary<string, object> data) =>
        data.TryGetValue(key, out var v) && v is float f ? Math.Clamp(f / (key == "gpu.fan" ? 100 : 2000), 0, 1) : 0;

    // Готовые слои в цвет нагрева. Рисовать их каждый кадр по отдельности и перекрашивать на ходу — это 4–5 мс на вентилятор.
    private static readonly Dictionary<(string Part, int Size, int Color, int Extra), Bitmap> Layers = new();

    private static Bitmap Layer(string part, int size, Color color, int extra, int side, Action<Graphics> paint)
    {
        var key = (part, size, color.ToArgb(), extra);
        if (!Layers.TryGetValue(key, out var bitmap))
        {
            if (Layers.Count > 80) { foreach (var old in Layers.Values) old.Dispose(); Layers.Clear(); }
            Layers[key] = bitmap = new Bitmap(side, side, PixelFormat.Format32bppPArgb);
            using var canvas = Graphics.FromImage(bitmap);
            canvas.InterpolationMode = InterpolationMode.HighQualityBilinear;
            canvas.PixelOffsetMode = PixelOffsetMode.HighQuality;
            canvas.TranslateTransform(side / 2f, side / 2f);
            paint(canvas);
        }
        return bitmap;
    }

    /// <summary>Соседние оттенки неотличимы: берём один, чтобы не перекрашивать слои на каждой десятой градуса.</summary>
    private static Color Rounded(Color c) => Color.FromArgb(c.R & 0xF8 | 4, c.G & 0xF8 | 4, c.B & 0xF8 | 4);

    private static Bitmap Cached(string part, int size, int blur, Func<Bitmap> make)
    {
        if (!Ready.TryGetValue((part, size, blur), out var bitmap))
        {
            // Размер меняют мышью в редакторе: старые заготовки не копим.
            if (Ready.Count > 60) { foreach (var old in Ready.Values) old.Dispose(); Ready.Clear(); }
            Ready[(part, size, blur)] = bitmap = make();
        }
        return bitmap;
    }

    /// <summary>Лопасти, смазанные вращением на blur градусов.</summary>
    private static Bitmap Rotor(int size, double blur)
    {
        var samples = Math.Max(4, (int)Math.Ceiling(blur * 2.5));
        var pixel = 2.0 / size;
        return Sprites.Make(size, size, (x, y) =>
        {
            var r = Math.Sqrt(x * x + y * y);
            if (r < Hub * 0.8 || r > Tip + 0.02) return (0, 0);
            var part = (r - Hub) / (Tip - Hub);
            var sweep = 0.95 * Math.Pow(Math.Max(0, part), 1.25); // лопасть загибается к краю
            var width = 0.86 - 0.12 * part;                         // доля шага, занятая лопастью
            var soft = pixel / (r * Pitch) * 1.2;
            var phi = Math.Atan2(y, x) + sweep;
            double light = 0, alpha = 0;
            for (var i = 0; i < samples; i++)
            {
                var turned = phi + ((i + 0.5) / samples - 0.5) * (blur * Math.PI / 180);
                var at = turned / Pitch; at -= Math.Floor(at);
                var a = Sprites.Smooth(0, soft, at) * Sprites.Smooth(width, width - soft, at);
                if (a <= 0) continue;
                var across = at / width;
                // Выпуклая лопасть: светлая передняя кромка, мягкая тень к задней.
                var tone = 0.98 - 0.5 * Math.Pow(across, 1.6) + 0.12 * Sprites.Bell(across - 0.07, 0.05) - 0.14 * Sprites.Bell(part, 0.12);
                light += tone * a; alpha += a;
            }
            if (alpha <= 0) return (0, 0);
            return (light / alpha, alpha / samples * Sprites.Smooth(Tip, Tip - pixel * 1.5, r));
        });
    }

    /// <summary>Оборотов в секунду при такой доле от полной скорости.</summary>
    private static double Turns(double speed) => speed < 0.01 ? 0 : 0.12 + (TopSpeed - 0.12) * speed;

    /// <summary>Смаз лопастей за кадр, в шагах заготовок.</summary>
    private static int Blur(double speed) => (int)Math.Round(Turns(speed) * 360 / 30 * Shutter / BlurStep);

    private static (int Size, Color Color, float Part) Look(WidgetConfig c, Frame frame) =>
        (Math.Clamp(Math.Min(c.W, c.H), 24, 800), Rounded(HeatColor.For(c, frame)), MathF.Round(HeatColor.Part(c, frame) * 20) / 20);

    /// <summary>Экран крутит вентилятор сам: ему нужны только четыре готовых слоя и скорость.</summary>
    public bool OnScreen(WidgetConfig c, Frame frame, Live.ScreenEffects effects)
    {
        var target = Speed(c.Str("speed", "gpu.fan"), frame.Data);
        var (size, color, part) = Look(c, frame);
        lock (Ready)
            return effects.AddFan(new Point(c.X + c.W / 2, c.Y + c.H / 2), target, new[]
            {
                Under(size, color, part), Turning(size, Paint.Parse(c.Str("color", "#f4f6ff")), Blur(target)), Over(size, color), Lights(size, color),
            });
    }

    private static RectangleF Box(int size) => new(-size / 2f, -size / 2f, size, size);

    private static Bitmap Spill(int size) => Cached("spill", size, 0, () => Sprites.Make(size, size, (x, y) =>
    {
        var r = Math.Sqrt(x * x + y * y);
        return (1, 0.75 * Math.Pow(Math.Clamp((r - 0.35) / (RingAt - 0.35), 0, 1), 3) * Sprites.Smooth(RingAt + 0.01, RingAt - 0.02, r));
    }));

    /// <summary>Свет от кольца на всё вокруг, тёмная чаша и свет на ней.</summary>
    private static Bitmap Under(int size, Color color, float part)
    {
        var half = size / 2f;
        return Layer("under", size, color, (int)(part * 20), (int)Math.Ceiling(size * 1.4f) + 2, under =>
        {
            Sprites.Tinted(under, Cached("halo", 128, 0, () => Sprites.Make(128, 128, (x, y) =>
            {
                var r = Math.Sqrt(x * x + y * y);
                return (1, 0.75 * Sprites.Bell(r - 0.64, 0.115) * Sprites.Smooth(1, 0.85, r));
            })), new RectangleF(-half * 1.4f, -half * 1.4f, size * 1.4f, size * 1.4f), color, 0.55 + 0.45 * part);
            under.DrawImage(Cached("bowl", size, 0, () => Sprites.Make(size, size, (x, y) =>
            {
                var r = Math.Sqrt(x * x + y * y);
                return (0.035 + 0.05 * r * r, 0.94 * Sprites.Smooth(RingAt + 0.045, RingAt + 0.045 - 3.0 / size, r));
            })), Box(size));
            Sprites.Tinted(under, Spill(size), Box(size), color, 0.6);
        });
    }

    private static Bitmap Turning(int size, Color blades, int level) => Layer("rotor", size, blades, level, size, canvas =>
        Sprites.Tinted(canvas, Cached("rotor", size, level, () => Rotor(size, level * BlurStep)), Box(size), blades));

    /// <summary>Всё неподвижное сверху одним слоем: свет на лопастях, блик, кольцо и ступица.</summary>
    private static Bitmap Over(int size, Color color) => Layer("over", size, color, 0, size, over =>
    {
        var box = Box(size);
        Sprites.Tinted(over, Spill(size), box, color, 0.5);
        // Блик и тень стоят на месте, пока лопасти бегут под ними: отсюда объём.
        over.DrawImage(Cached("gloss", size, 0, () => Sprites.Make(size, size, (x, y) =>
        {
            var r = Math.Sqrt(x * x + y * y);
            if (r > Tip) return (0, 0);
            var side = (-x * 0.5 - y * 0.86) * Sprites.Smooth(0.15, 0.7, r);
            return side > 0 ? (1, 0.16 * side) : (0, -0.42 * side);
        })), box);
        // Кольцо: ровная светящаяся трубка.
        Sprites.Tinted(over, Cached("ring", size, 0, () => Sprites.Make(size, size, (x, y) =>
        {
            var d = Math.Sqrt(x * x + y * y) - RingAt;
            return (1, 0.85 * Sprites.Bell(d, 0.014) + 0.4 * Sprites.Bell(d, 0.036));
        })), box, color, 0.95);
        // Ступица: тёмный металл и ободок в цвет.
        over.DrawImage(Cached("hub", size, 0, () => Sprites.Make(size, size, (x, y) =>
        {
            var r = Math.Sqrt(x * x + y * y);
            var tone = 0.11 - 0.09 * (y / Hub) - 0.05 * (x / Hub) + 0.1 * Sprites.Bell(r - Hub * 0.72, 0.01);
            return (tone, Sprites.Smooth(Hub + 0.01, Hub + 0.01 - 3.0 / size, r));
        })), box);
        Sprites.Tinted(over, Cached("rim", size, 0, () => Sprites.Make(size, size, (x, y) =>
        {
            var r = Math.Sqrt(x * x + y * y);
            return (1, 0.9 * Sprites.Bell(r - Hub, 0.011) + 0.35 * Sprites.Bell(r - Hub, 0.035) + 0.8 * Sprites.Bell(r, 0.035) + 0.25 * Sprites.Bell(r, 0.1));
        })), box, color);
    });

    /// <summary>Два бегущих огня с длинным хвостом.</summary>
    private static Bitmap Lights(int size, Color color) => Layer("lights", size, color, 0, size, canvas =>
        Sprites.Tinted(canvas, Cached("lights", size, 0, () => Sprites.Make(size, size, (x, y) =>
        {
            var d = Math.Sqrt(x * x + y * y) - RingAt;
            var back = -Math.Atan2(y, x) / Math.PI; back -= Math.Floor(back); // 0 у огня, 1 в конце хвоста
            var tail = Math.Pow(1 - back, 3.2) * Sprites.Smooth(0, 0.012, back);
            return (1, tail * (Sprites.Bell(d, 0.013) + 0.35 * Sprites.Bell(d, 0.034)));
        })), Box(size), HeatColor.Mix(color, Color.White, 0.8)));

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var target = Speed(c.Str("speed", "gpu.fan"), frame.Data);
        var (size, color, part) = Look(c, frame);
        double angle, lights, degrees;
        lock (Ready)
        {
            var spin = Spins.GetOrCreateValue(c);
            // Время 0 — неподвижный предпросмотр: ход вентилятора он не трогает.
            if (frame.Time > 0)
            {
                var passed = Math.Clamp(frame.Time - spin.Time, 0, 0.1);
                spin.Time = frame.Time;
                spin.Speed = spin.Speed < 0 ? target : spin.Speed + (target - spin.Speed) * (1 - Math.Exp(-passed / 0.9));
                var turn = spin.Speed < 0.01 ? 0 : 0.12 + (TopSpeed - 0.12) * spin.Speed;
                spin.Angle = (spin.Angle + passed * 360 * turn) % 360;
                spin.Light = (spin.Light + passed * (40 + 150 * spin.Speed)) % 360;
            }
            (angle, lights) = (spin.Angle, spin.Light);
            degrees = frame.Time > 0 && spin.Speed >= 0.01 ? Turns(spin.Speed) * 360 / 30 * Shutter : 0;

            var state = g.Save();
            g.ResetClip(); // свет кольца выходит за рамку элемента
            g.TranslateTransform(c.X + c.W / 2f, c.Y + c.H / 2f);
            g.InterpolationMode = InterpolationMode.Bilinear;
            void Put(Bitmap layer) => g.DrawImage(layer, new RectangleF(-layer.Width / 2f, -layer.Height / 2f, layer.Width, layer.Height));
            void Turned(Bitmap layer, double by)
            {
                var before = g.Save();
                g.RotateTransform((float)by);
                Put(layer);
                g.Restore(before);
            }

            Put(Under(size, color, part));
            Turned(Turning(size, Paint.Parse(c.Str("color", "#f4f6ff")), (int)Math.Round(degrees / BlurStep)), angle);
            Put(Over(size, color));
            Turned(Lights(size, color), lights);
            g.Restore(state);
        }
    }
}

/// <summary>Полоска загрузки в цвет нагрева: скруглённая, со свечением и пробегающим бликом.</summary>
public sealed class GlowBar : IWidget, IOnScreen
{
    private static readonly Lazy<Bitmap> Soft = new(() => Sprites.Make(64, 64, (x, y) => (1, Sprites.Smooth(1, 0, Math.Sqrt(x * x + y * y)))));

    public string Type => "glowbar";
    public string Title => "Светящаяся полоска";
    public (int W, int H) DefaultSize => (300, 12);
    public IReadOnlyList<Field> Fields { get; } = new Field[] { Percent.Source, HeatColor.Source, HeatColor.GreenTo, HeatColor.RedFrom };

    /// <summary>Саму полоску рисует компьютер раз в секунду, а блик по ней пускает экран.</summary>
    public bool OnScreen(WidgetConfig c, Frame frame, Live.ScreenEffects effects)
    {
        effects.AddSheen(new Rectangle(c.X, c.Y, c.W, c.H), (int)Math.Max(c.H, c.W * Percent.Exact(c, frame)));
        return false;
    }

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var part = Percent.Exact(c, frame);
        var color = HeatColor.For(c, frame);
        using var track = Pill(c.X, c.Y, c.W, c.H);
        using (var back = new SolidBrush(Color.FromArgb(38, 255, 255, 255))) g.FillPath(back, track);
        var width = Math.Max(c.H, c.W * part);
        using var filled = Pill(c.X, c.Y, width, c.H);
        using (var fill = new LinearGradientBrush(new RectangleF(c.X - 1, c.Y, width + 2, c.H), HeatColor.Mix(color, Color.Black, 0.45), HeatColor.Mix(color, Color.White, 0.12), 0f))
            g.FillPath(fill, filled);
        var state = g.Save();
        g.SetClip(filled, CombineMode.Intersect);
        if (frame.Time > 0)
        {
            var at = (float)(frame.Time * 0.35 % 1) * (c.W + 160) - 80;
            Sprites.Tinted(g, Soft.Value, new RectangleF(c.X + at - 70, c.Y - c.H, 140, c.H * 3), Color.White, 0.55);
        }
        g.Restore(state);
    }

    private static GraphicsPath Pill(float x, float y, float w, float h)
    {
        var path = new GraphicsPath();
        path.AddArc(x, y, h, h, 90, 180);
        path.AddArc(x + w - h, y, h, h, 270, 180);
        path.CloseFigure();
        return path;
    }
}
