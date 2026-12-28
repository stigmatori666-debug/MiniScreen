using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MiniScreen.Core;

namespace MiniScreen.Widgets;

/// <summary>
/// Белый кулер и видеокарта светятся изнутри по нагреву, вентиляторы крутятся со своей скоростью,
/// горячий воздух поднимается и обтекает цифры температуры. Рисуется по точкам в 1024x600 (HardwareScene).
/// </summary>
public sealed class Hardware : IWidget, IAnimated
{
    public const string Name = "hardware";

    /// <summary>Состояние движения. Предпросмотр рисуется на копиях макета: новая копия продолжает последнюю картинку.</summary>
    private static readonly ConditionalWeakTable<WidgetConfig, HardwareScene> Scenes = new();
    private static volatile HardwareScene? _latest;

    public string Type => Name;
    public string Title => "Железо и горячий воздух";
    public (int W, int H) DefaultSize => (HardwareScene.W, HardwareScene.H);
    public IReadOnlyList<Field> Fields { get; } = new Field[]
    {
        HeatColor.GreenTo, HeatColor.RedFrom,
        new("speed", "Вентилятор кулера", "select", "cpu.fan", new Choice[] { new("cpu.fan", "Процессор") }
            .Concat(Enumerable.Range(1, 8).Select(i => new Choice($"fan.{i}", $"Разъём {i} на плате"))).ToList()),
    };

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var scene = Scenes.GetValue(c, _ => new HardwareScene(_latest));
        lock (scene)
        {
            scene.Read(frame.Data, c.Num("green", 45), c.Num("red", 80), c.Str("speed", "cpu.fan"));
            scene.Advance(frame.Time);
            var picture = scene.Draw(frame.Time);
            var state = g.Save();
            if ((c.W, c.H) == (HardwareScene.W, HardwareScene.H))
            {
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
            }
            else g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.CompositingMode = CompositingMode.SourceCopy; // кадр непрозрачный: смешивать не с чем
            g.DrawImage(picture, new Rectangle(c.X, c.Y, c.W, c.H), 0, 0, HardwareScene.W, HardwareScene.H, GraphicsUnit.Pixel);
            g.Restore(state);
        }
        _latest = scene;
    }
}

/// <summary>Одна картинка «железа» со своим движением. Не потокобезопасна: вызывающий держит lock.</summary>
internal sealed class HardwareScene
{
    public const int W = 1024, H = 600;

    // Мягкие вещи (фон, свет, дым) считаются на сетке воздуха и растягиваются. По краям сетки 3 служебные клетки.
    private const int GridW = HotAir.W, GridH = 151, Edge = 3, Floor = 66;
    private const float StepX = (GridW - 2f * Edge) / W, StepY = 0.24f;

    private readonly record struct Tone(float R, float G, float B);
    private readonly record struct Spot(float X, float Y, float R);

    private readonly HotAir _air = new();
    private readonly Random _random = new(5);
    private readonly int[] _frame = new int[W * H];
    private readonly float[] _soft = new float[GridW * GridH * 3];
    private readonly List<Spark> _sparks = new();
    private readonly Digits _cpuDigits = new(13), _gpuDigits = new(392);
    private readonly double[] _angles = new double[2];
    private readonly Stopwatch _still = new();
    private bool _ready;
    private Bitmap? _picture;
    private double _time;

    // Показания: температура приведена к шкале, где 45 — конец зелёного, 80 — начало красного.
    private float _cpu, _gpu, _coolerSpeed, _cardSpeed;
    private float[] _threads = Array.Empty<float>();

    private sealed class Spark { public float X, Y, SpeedX, SpeedY = -40, Age, Life, Size, Hot; }

    public HardwareScene(HardwareScene? previous)
    {
        if (previous is null) return;
        lock (previous)
        {
            if (!previous._ready) return;
            _air.CopyFrom(previous._air);
            previous._angles.CopyTo(_angles, 0);
            _ready = true;
        }
    }

    // ---------- показания ----------

    private static float Number(IReadOnlyDictionary<string, object> data, string key, float fallback) =>
        data.TryGetValue(key, out var v) && v is float or int ? Convert.ToSingle(v) : fallback;

    public void Read(IReadOnlyDictionary<string, object> data, float green, float red, string cooler)
    {
        red = Math.Max(green + 5, red);
        float Scale(float t) => 45 + (t - green) * 35 / (red - green);
        _cpu = Scale(Number(data, "cpu.temp", 30));
        _gpu = Scale(Number(data, "gpu.temp", 30));
        _cpuDigits.Set(data.ContainsKey("cpu.temp") ? $"{Number(data, "cpu.temp", 0):0}°" : "–");
        _gpuDigits.Set(data.ContainsKey("gpu.temp") ? $"{Number(data, "gpu.temp", 0):0}°" : "–");
        _coolerSpeed = Fan.Speed(cooler, data);
        _cardSpeed = Fan.Speed("gpu.fan", data);
        var count = Math.Clamp((int)Number(data, "core.count", 20), 1, 32);
        if (_threads.Length != count) _threads = new float[count];
        for (var i = 0; i < count; i++) _threads[i] = Math.Clamp(Number(data, $"core.{i}", 0) / 100, 0, 1);
    }

    private static float Part(float v, float from, float to) => Math.Clamp((v - from) / (to - from), 0, 1);

    // До 45 зелёный, с 80 красный.
    private static readonly (float At, Tone Tone)[] Stops =
    {
        (45, new(38, 226, 112)), (52, new(176, 232, 60)), (58, new(255, 208, 48)), (64, new(255, 172, 36)), (72, new(255, 116, 24)), (80, new(255, 38, 30)),
    };

    private static Tone Colour(float t)
    {
        if (t <= Stops[0].At) return Stops[0].Tone;
        for (var i = 1; i < Stops.Length; i++)
        {
            if (t > Stops[i].At) continue;
            var (a, b, k) = (Stops[i - 1].Tone, Stops[i].Tone, Part(t, Stops[i - 1].At, Stops[i].At));
            return new(a.R + (b.R - a.R) * k, a.G + (b.G - a.G) * k, a.B + (b.B - a.B) * k);
        }
        return Stops[^1].Tone;
    }

    private static readonly Tone[] Palette = Enumerable.Range(0, 121).Select(t => Colour(t)).ToArray();

    // ---------- движение ----------

    /// <param name="time">Секунды анимации; 0 — неподвижный кадр.</param>
    public void Advance(double time)
    {
        if (_cpuDigits.Changed | _gpuDigits.Changed) Obstacles();
        const float step = 1 / 30f;
        if (!_ready)
        {
            for (var i = 0; i < 45; i++) Move(step, i * step); // дым успевает подняться до первого кадра
            _ready = true;
        }
        if (time > 0)
        {
            var passed = (float)Math.Clamp(time - _time, 0, 0.1);
            _time = time;
            if (passed > 0) Move(passed, time);
        }
        else if (_still.ElapsedMilliseconds > 500)
            for (var i = 0; i < 3; i++) Move(step, _still.Elapsed.TotalSeconds + i * step); // раз в секунду дым всё же меняется
        if (time > 0 || !_still.IsRunning || _still.ElapsedMilliseconds > 500) _still.Restart();
    }

    /// <summary>Цифры — препятствие для воздуха; ниже пола стоит железо.</summary>
    private void Obstacles()
    {
        for (var y = 0; y < HotAir.H; y++)
            for (var x = 0; x < HotAir.W; x++)
            {
                int px = (int)((x - Edge) / StepX), py = (int)((y - Edge) / StepY);
                _air.Solid[y * HotAir.W + x] = y >= Floor || _cpuDigits.Covers(px, py) || _gpuDigits.Covers(px, py);
            }
        _cpuDigits.Changed = _gpuDigits.Changed = false;
    }

    private void Move(float dt, double time)
    {
        Blow(Unit.Cooler, _cpu, _coolerSpeed, dt, time);
        Blow(Unit.Card, _gpu, _cardSpeed, dt, time);
        _air.Step(dt);
        Ignite(Unit.Cooler, _cpu, dt);
        Ignite(Unit.Card, _gpu, dt);
        Ignite(Unit.Card, _gpu, dt);
        var follow = 1 - MathF.Exp(-dt * 5);
        foreach (var s in _sparks)
        {
            var (u, v) = _air.Speed(Math.Clamp((int)(Edge + s.X * StepX), 0, HotAir.W - 1), Math.Clamp((int)(Edge + s.Y * StepY), 0, HotAir.H - 1));
            s.SpeedX += (u * 5 - s.SpeedX) * follow + (_random.NextSingle() - 0.5f) * 14;
            s.SpeedY += (v * 5 - 30 - s.SpeedY) * follow;
            s.X += s.SpeedX * dt; s.Y += s.SpeedY * dt; s.Age += dt;
        }
        _sparks.RemoveAll(s => s.Age >= s.Life || s.Y < -10);
        _angles[0] = (_angles[0] + _coolerSpeed * Unit.Cooler.TopSpeed * dt) % (2 * Math.PI);
        _angles[1] = (_angles[1] + _cardSpeed * Unit.Card.TopSpeed * dt) % (2 * Math.PI);
    }

    private void Blow(Unit unit, float degrees, float wind, float dt, double time)
    {
        var hot = Part(degrees, 32, 85);
        var strength = 0.35f + 8.5f * MathF.Pow(hot, 1.3f);
        const int y = Floor - 2;
        int from = (int)(Edge + unit.X * StepX) + 4, to = (int)(Edge + (unit.X + unit.Width) * StepX) - 4;
        for (var x = from; x < to; x++)
        {
            var wave = 0.5f + 0.5f * (float)(Math.Sin(x * 0.31 + time * 1.1) * Math.Sin(x * 0.13 - time * 1.7 + unit.X));
            var amount = dt * strength * (0.25f + wave) * (0.7f + 0.6f * _random.NextSingle()) * 1.5f;
            var lift = dt * (190 + 420 * hot + 260 * wind) * wave;
            var side = (_random.NextSingle() - 0.5f) * dt * 160;
            for (var row = 0; row < 7; row++) // язычки разной высоты, без ровной полки
                _air.Add(x, y - row, amount * Math.Clamp(0.4f + 5 * wave - row, 0, 1) / (1 + row * 0.5f), degrees, row == 0 ? side : 0, lift);
        }
    }

    private void Ignite(Unit unit, float degrees, float dt)
    {
        if (_random.NextSingle() >= 55 * MathF.Pow(Part(degrees, 58, 84), 1.5f) * dt || _sparks.Count > 200) return;
        _sparks.Add(new Spark
        {
            X = unit.X + 14 + _random.NextSingle() * (unit.Width - 28), Y = unit.Y, Life = 1.1f + _random.NextSingle() * 1.6f,
            Size = 0.8f + _random.NextSingle() * 1.5f, Hot = Part(degrees, 60, 85),
        });
    }

    // ---------- рисование ----------

    public Bitmap Draw(double time)
    {
        Soft();
        Stretch();
        foreach (var s in _sparks)
        {
            var life = MathF.Sin(MathF.PI * MathF.Pow(Math.Clamp(s.Age / s.Life, 0, 1), 0.6f));
            Line(s.X, s.Y, s.X - s.SpeedX * 0.045f, s.Y - s.SpeedY * 0.045f, s.Size / 2, new(255 * life, (190 - 40 * s.Hot) * life, 90 * life));
        }
        Unit.Cooler.Draw(_frame, _cpu, _coolerSpeed, _angles[0], time);
        Unit.Card.Draw(_frame, _gpu, _cardSpeed, _angles[1], time);
        Threads();
        _cpuDigits.Draw(_frame, Colour(_cpu), Part(_cpu, 40, 85));
        _gpuDigits.Draw(_frame, Colour(_gpu), Part(_gpu, 40, 85));
        // Один и тот же кадр на все разы: новый на 2,4 МБ тридцать раз в секунду стоил лишние миллисекунды.
        var bitmap = _picture ??= new Bitmap(W, H, PixelFormat.Format32bppRgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        Marshal.Copy(_frame, 0, data.Scan0, _frame.Length);
        bitmap.UnlockBits(data);
        return bitmap;
    }

    /// <summary>Яркость света от середины (0) к краю (1).</summary>
    private static float Fall(float k) => k >= 1 ? 0 : k < 0.45f ? 1 - k * (0.62f / 0.45f) : 0.38f * (1 - k) / 0.55f;

    /// <summary>Неподвижная часть мягкого слоя: фон с сиреневой подсветкой, тень железа, приглушение под показателями.</summary>
    private static readonly (float[] Back, float[] CpuGlow, float[] GpuGlow, float[] Shade, float[] Veil) Still = MakeStill();

    private static (float[], float[], float[], float[], float[]) MakeStill()
    {
        const int size = GridW * GridH;
        var (back, cpu, gpu, shade, veil) = (new float[size * 3], new float[size], new float[size], new float[size], new float[size]);
        var quiet = new[] { (288, 72, 380, 214, 0.62f), (704, 72, 800, 214, 0.62f), (860, 72, 1000, 214, 0.62f), (0, 0, W, 52, 0.6f) };
        for (var i = 0; i < size; i++)
        {
            float x = (i % GridW - Edge + 0.5f) / StepX, y = (i / GridW - Edge + 0.5f) / StepY, down = Math.Clamp(y / H, 0, 1);
            var tone = new[] { 12 + 22 * down, 6 + 10 * down, 7 + 14 * down }; // синий, зелёный, красный
            foreach (var (cx, r) in new[] { (150, 330), (700, 480) })
            {
                var a = 0.42f * Math.Max(0, 1 - MathF.Sqrt((x - cx) * (x - cx) + (y - 470) * (y - 470)) / r);
                (tone[0], tone[1], tone[2]) = (tone[0] + (255 - tone[0]) * a, tone[1] + (120 - tone[1]) * a, tone[2] + (150 - tone[2]) * a);
            }
            tone.CopyTo(back, i * 3);
            float Light(float cx, float r, float squash) => Fall(MathF.Sqrt((x - cx) * (x - cx) + (y - 262) / squash * ((y - 262) / squash)) / r);
            (cpu[i], gpu[i]) = (Light(150, 300, 0.6f), Light(700, 470, 0.45f));
            shade[i] = 1;
            foreach (var unit in new[] { Unit.Cooler, Unit.Card })
            {
                var away = Math.Max(Math.Max(unit.X + 6 - x, x - unit.X - unit.Width + 6), Math.Max(unit.Y + 14 - y, y - unit.Y - unit.Height + 10));
                shade[i] *= 1 - 0.6f * (float)Sprites.Smooth(22, -14, away);
            }
            veil[i] = 1;
            foreach (var (l, t, r, b, power) in quiet)
            {
                float dx = Math.Max(Math.Max(l - x, 0), x - r), dy = Math.Max(Math.Max(t - y, 0), y - b);
                veil[i] *= 1 - power * Math.Clamp(1 - MathF.Sqrt(dx * dx + dy * dy) / 34, 0, 1);
            }
        }
        return (back, cpu, gpu, shade, veil);
    }

    // Непрозрачность дыма по густоте: 0..8 с шагом 1/64.
    private static readonly float[] Opacity = Enumerable.Range(0, 513).Select(i => 225 / 255f * MathF.Pow(1 - MathF.Exp(-i / 64f * 1.1f), 1.35f)).ToArray();

    private void Soft()
    {
        var (smoke, heat, soft) = (_air.Smoke, _air.Heat, _soft);
        var (cpu, gpu) = (Colour(_cpu), Colour(_gpu));
        float cpuPower = 0.1f + 0.4f * Part(_cpu, 45, 85), gpuPower = 0.1f + 0.4f * Part(_gpu, 45, 85);
        for (var i = 0; i < GridW * GridH; i++)
        {
            float a = Still.CpuGlow[i] * cpuPower, c = Still.GpuGlow[i] * gpuPower, shade = Still.Shade[i], left = (1 - a) * (1 - c) * shade;
            a *= (1 - c) * shade;
            c *= shade;
            var b = Still.Back[i * 3] * left + cpu.B * a + gpu.B * c;
            var g = Still.Back[i * 3 + 1] * left + cpu.G * a + gpu.G * c;
            var r = Still.Back[i * 3 + 2] * left + cpu.R * a + gpu.R * c;
            if (i < Floor * GridW && smoke[i] is > 0.004f and var d)
            {
                var t = heat[i] / d;
                var tone = Palette[Math.Clamp((int)t, 0, 120)];
                var core = Math.Clamp((d - 0.5f) * 0.45f, 0, 1) * Part(t, 45, 80) * 0.8f; // самый плотный горячий воздух раскаляется
                var alpha = Opacity[Math.Min(512, (int)(d * 64))] * Still.Veil[i];
                r += (tone.R + (255 - tone.R) * core) * alpha;
                g += (tone.G + (176 - tone.G) * core) * alpha;
                b += (tone.B + (70 - tone.B) * core) * alpha;
            }
            (soft[i * 3], soft[i * 3 + 1], soft[i * 3 + 2]) = (b, g, r);
        }
    }

    /// <summary>Растягивает мягкий слой на весь кадр; лёгкое дрожание прячет полосы на плавных переходах.</summary>
    private void Stretch()
    {
        var row = new int[GridW * 3];
        for (var y = 0; y < H; y++)
        {
            var gy = Edge + (y + 0.5f) * StepY - 0.5f;
            int top = (int)gy * GridW * 3, low = top + GridW * 3;
            var k = gy - (int)gy;
            for (var i = 0; i < row.Length; i++) row[i] = (int)(Math.Min(255, _soft[top + i] + (_soft[low + i] - _soft[top + i]) * k) * 256);
            var at = (int)((Edge + 0.5f * StepX - 0.5f) * 65536);
            const int step = (int)(StepX * 65536);
            for (int x = 0, o = y * W; x < W; x++, o++, at += step)
            {
                int i = (at >> 16) * 3, f = at >> 8 & 255, e = 256 - f, noise = ((x * 73 ^ y * 151) & 15) << 12;
                int b = Math.Min(65280, row[i] * e + row[i + 3] * f + noise >> 8), g = Math.Min(65280, row[i + 1] * e + row[i + 4] * f + noise >> 8),
                    r = Math.Min(65280, row[i + 2] * e + row[i + 5] * f + noise >> 8);
                _frame[o] = (r & 0xff00) << 8 | g & 0xff00 | b >> 8;
            }
        }
    }

    private static int Over(int pixel, float r, float g, float b, float a)
    {
        var keep = 1 - a;
        return (int)Math.Min(255, (pixel >> 16 & 255) * keep + r * a + 0.5f) << 16 | (int)Math.Min(255, (pixel >> 8 & 255) * keep + g * a + 0.5f) << 8
            | (int)Math.Min(255, (pixel & 255) * keep + b * a + 0.5f);
    }

    /// <summary>Светящийся штрих: прибавляется к тому, что под ним.</summary>
    private void Line(float x0, float y0, float x1, float y1, float radius, Tone light)
    {
        float dx = x1 - x0, dy = y1 - y0, length = Math.Max(0.01f, dx * dx + dy * dy);
        int left = Math.Max(0, (int)(Math.Min(x0, x1) - radius - 1)), right = Math.Min(W - 1, (int)(Math.Max(x0, x1) + radius + 1));
        int top = Math.Max(0, (int)(Math.Min(y0, y1) - radius - 1)), bottom = Math.Min(H - 1, (int)(Math.Max(y0, y1) + radius + 1));
        for (var y = top; y <= bottom; y++)
            for (var x = left; x <= right; x++)
            {
                float px = x + 0.5f - x0, py = y + 0.5f - y0, k = Math.Clamp((px * dx + py * dy) / length, 0, 1);
                float ex = px - k * dx, ey = py - k * dy, cover = Math.Clamp(radius + 0.5f - MathF.Sqrt(ex * ex + ey * ey), 0, 1);
                if (cover <= 0) continue;
                ref var p = ref _frame[y * W + x];
                p = Math.Min(255, (p >> 16 & 255) + (int)(light.R * cover)) << 16 | Math.Min(255, (p >> 8 & 255) + (int)(light.G * cover)) << 8
                    | Math.Min(255, (p & 255) + (int)(light.B * cover));
            }
    }

    /// <summary>Потоки процессора стоят стопкой, как рёбра радиатора: чем больше загрузка, тем длиннее и ярче.</summary>
    private void Threads()
    {
        const float x = 294, y = 262, w = 76, h = 260;
        var tone = Colour(_cpu);
        var step = h / _threads.Length;
        for (var i = 0; i < _threads.Length; i++)
        {
            Pill(x, y + i * step + 2, w, step - 4, new(200, 188, 240), 0.13f);
            Pill(x, y + i * step + 2, Math.Max(6, w * _threads[i]), step - 4, tone, 0.55f + 0.45f * _threads[i]);
        }
    }

    private void Pill(float x, float y, float w, float h, Tone tone, float alpha)
    {
        var r = Math.Min(3, h / 2);
        for (var py = (int)y; py < y + h; py++)
            for (var px = (int)x; px < x + w; px++)
            {
                float dx = Math.Max(Math.Max(x + r - px - 0.5f, px + 0.5f - x - w + r), 0), dy = Math.Max(Math.Max(y + r - py - 0.5f, py + 0.5f - y - h + r), 0);
                var cover = Math.Clamp(r + 0.5f - MathF.Sqrt(dx * dx + dy * dy), 0, 1);
                if (cover > 0) _frame[py * W + px] = Over(_frame[py * W + px], tone.R, tone.G, tone.B, alpha * cover);
            }
    }

    /// <summary>Крупная температура: белая, а снизу накаляется от воздуха под ней.</summary>
    private sealed class Digits
    {
        private const int Width = 320, Height = 176, Top = 52, Base = 206;
        private readonly int _x, _left;
        private string _text = "";
        private byte[] _ink = new byte[Width * Height], _shade = new byte[Width * Height];
        public bool Changed = true;

        public Digits(int x) => (_x, _left) = (x, Math.Max(0, x - 24));

        public void Set(string text)
        {
            if (text == _text) return;
            _text = text;
            using var path = Art.Outline(text, "Bold", 162, _x - _left, Base - Top, -7);
            _ink = Art.Mask(Width, Height, path);
            _shade = Art.Blur(_ink, Width, Height, 6);
            Changed = true;
        }

        public bool Covers(int x, int y) => x >= _left && x < _left + Width && y >= Top && y < Top + Height && _ink[(y - Top) * Width + x - _left] > 120;

        public void Draw(int[] frame, Tone tone, float hot)
        {
            float power = 0.35f + 0.65f * hot, rise = 125 * (0.25f + 0.4f * hot);
            for (var y = 0; y < Height; y++)
            {
                var k = power * Math.Clamp(1 - (Base - Top - y) / rise, 0, 1);
                float r = 255 + (tone.R - 255) * k, g = 255 + (tone.G - 255) * k, b = 255 + (tone.B - 255) * k;
                for (int x = 0, i = y * Width, o = (Top + y) * W + _left; x < Width; x++, i++, o++)
                {
                    if (_shade[i] == 0 && _ink[i] == 0) continue;
                    if (_ink[i] < 255) frame[o] = Over(frame[o], 5, 3, 10, _shade[i] * (0.8f / 255));
                    if (_ink[i] > 0) frame[o] = Over(frame[o], r, g, b, _ink[i] / 255f);
                }
            }
        }
    }

    /// <summary>Кулер или видеокарта: белый корпус, под ним рёбра радиатора и вентиляторы.</summary>
    private sealed class Unit
    {
        public static readonly Unit Cooler = new("cooler", 20, new Spot[] { new(130, 130, 114) }, 7, 7, 160, 2.3);
        public static readonly Unit Card = new("card", 396, new Spot[] { new(104, 130, 88), new(304, 130, 88), new(504, 130, 88) }, 9, 6, 128, 2.9);

        public readonly int X, Y = 262, Width, Height;
        public readonly double TopSpeed; // радиан в секунду на полной скорости

        private const int Coarse = 4, Ticks = 40;
        private const byte None = 255;
        private readonly Spot[] _fans;
        private readonly int _blades, _angles, _rings;
        private readonly float[] _polar;   // один шаг лопастей в развёртке: синий, зелёный, красный, непрозрачность
        private readonly float[] _wear;    // та же развёртка со смазом от вращения
        private readonly float[] _inside;  // свет внутри корпуса, крупная сетка
        private readonly int[] _body, _hub;
        private readonly int _hubSize;
        private readonly byte[] _fan, _tick;                                      // чей вентилятор в точке, номер штриха шкалы
        private readonly float[] _radius, _angle, _cover, _finDark, _halo;        // для каждой точки корпуса
        private readonly int[] _painted; // корпус в цвет нагрева
        private readonly bool[] _window;
        private (int, int) _look = (-1, -1);
        private double _worn = -1;

        private Unit(string name, int x, Spot[] fans, int blades, int gap, int angles, double turns)
        {
            (X, _fans, _blades, _angles, TopSpeed) = (x, fans, blades, angles, turns * 2 * Math.PI);
            (_body, Width, Height) = Art.Picture(name + "-shell");
            (_hub, _hubSize, _) = Art.Picture(name + "-hub");
            var (sprite, size, _) = Art.Picture(name + "-blades");
            _rings = size / 2 + 2;
            _polar = Unroll(sprite, size);
            _wear = new float[_polar.Length];
            _inside = new float[(Width / Coarse + 2) * (Height / Coarse + 2) * 3];
            var count = Width * Height;
            _painted = new int[count];
            _window = Enumerable.Range(0, count).Select(i => Window(i % Width, i / Width)).ToArray();
            (_fan, _tick) = (new byte[count], new byte[count]);
            (_radius, _angle, _cover, _halo) = (new float[count], new float[count], new float[count], new float[count]);
            _finDark = Enumerable.Range(0, Width).Select(i => Math.Clamp(gap * 0.5f - i % gap, 0, 1) * 0.72f).ToArray();
            for (var i = 0; i < count; i++)
            {
                float px = i % Width + 0.5f, py = i / Width + 0.5f;
                (_fan[i], _tick[i]) = (None, None);
                for (var n = 0; n < fans.Length; n++)
                {
                    float dx = px - fans[n].X, dy = py - fans[n].Y, r = MathF.Sqrt(dx * dx + dy * dy);
                    _halo[i] = 1 - (1 - _halo[i]) * (1 - Fall(r / (fans[n].R * 1.55f)));
                    var turn = MathF.Atan2(dy, dx) / (2 * MathF.PI);
                    if (r < size / 2f) (_fan[i], _radius[i], _angle[i]) = ((byte)n, r, (turn + 1) * blades * angles);
                    // Шкала оборотов: дуга в три четверти круга с разрывом снизу.
                    var along = (turn - 0.375f + 2) % 1 / 0.75f * (Ticks - 1);
                    var tick = (int)MathF.Round(along);
                    if (tick >= Ticks || r < fans[n].R + 2 || r > fans[n].R + 13) continue;
                    var a = MathF.PI * (0.75f + 1.5f * tick / (Ticks - 1));
                    float ax = MathF.Cos(a), ay = MathF.Sin(a), k = Math.Clamp(dx * ax + dy * ay, fans[n].R + 5, fans[n].R + 10);
                    var cover = Math.Clamp(2 - MathF.Sqrt((dx - k * ax) * (dx - k * ax) + (dy - k * ay) * (dy - k * ay)), 0, 1);
                    if (cover > 0) (_tick[i], _cover[i]) = ((byte)tick, cover);
                }
            }
        }

        private float[] Unroll(int[] sprite, int size)
        {
            var polar = new float[_rings * _angles * 4];
            for (var ring = 0; ring < _rings; ring++)
                for (var n = 0; n < _angles; n++)
                {
                    var a = 2 * MathF.PI / _blades * n / _angles;
                    float x = size / 2f + MathF.Cos(a) * ring - 0.5f, y = size / 2f + MathF.Sin(a) * ring - 0.5f;
                    int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
                    for (var corner = 0; corner < 4; corner++)
                    {
                        int cx = x0 + (corner & 1), cy = y0 + (corner >> 1);
                        if (cx < 0 || cy < 0 || cx >= size || cy >= size) continue;
                        var k = (1 - MathF.Abs(x - cx)) * (1 - MathF.Abs(y - cy));
                        for (var c = 0; c < 4; c++) polar[(ring * _angles + n) * 4 + c] += (sprite[cy * size + cx] >> c * 8 & 255) * k;
                    }
                }
            return polar;
        }

        /// <summary>Смаз от вращения: среднее по дуге, которую лопасть проходит за кадр.</summary>
        private void Wear(double speed)
        {
            var width = Math.Max(1, (float)(speed * TopSpeed / 30 * 0.8 / (2 * Math.PI / _blades) * _angles));
            if (Math.Abs(width - _worn) < 0.2) return;
            _worn = width;
            var half = Math.Min(_angles / 2, (int)(width / 2));
            for (var ring = 0; ring < _rings; ring++)
                for (var c = 0; c < 4; c++)
                {
                    var start = ring * _angles;
                    float sum = 0;
                    for (var k = -half; k <= half; k++) sum += _polar[(start + (k + _angles) % _angles) * 4 + c];
                    for (var n = 0; n < _angles; n++)
                    {
                        _wear[(start + n) * 4 + c] = sum / (2 * half + 1);
                        sum += _polar[(start + (n + half + 1) % _angles) * 4 + c] - _polar[(start + (n - half + _angles) % _angles) * 4 + c];
                    }
                }
        }

        /// <summary>Раскалённые рёбра: свет чуть гуляет, у красного дышит.</summary>
        private void Glow(Tone tone, float hot, float beat, double time)
        {
            int w = Width / Coarse + 2, h = Height / Coarse + 2;
            var lights = _fans.Select((f, n) => (X: f.X + (float)Math.Sin(time * 0.7 + n * 2) * 10, Y: f.Y + (float)Math.Cos(time * 0.9 + n) * 8, f.R, Big: true)).ToList();
            for (var n = 1; n < _fans.Length; n++) // прорези между вентиляторами
                foreach (var y in new[] { 36, 216 })
                    lights.Add(((_fans[n - 1].X + _fans[n].X) / 2, y, 62, false));
            for (var i = 0; i < w * h; i++)
            {
                float x = i % w * Coarse, y = i / w * Coarse, r = 11, g = 9, b = 19;
                void Add(float cr, float cg, float cb, float a) => (r, g, b) = (r + (cr - r) * a, g + (cg - g) * a, b + (cb - b) * a);
                foreach (var l in lights)
                {
                    var away = MathF.Sqrt((x - l.X) * (x - l.X) + (y - l.Y) * (y - l.Y));
                    if (away > l.R * 1.75f) continue;
                    if (l.Big)
                    {
                        Add(tone.R, tone.G, tone.B, Fall(away / (l.R * 1.75f)) * (0.75f + 0.25f * hot) * beat);
                        Add(tone.R, tone.G, tone.B, Fall(away / (l.R * 1.1f)) * (0.6f + 0.4f * hot) * beat);
                        if (hot > 0.4f) Add(255, 230, 175, Math.Clamp(1 - away / (l.R * 0.9f), 0, 1) * (hot - 0.4f) * 1.3f * beat);
                    }
                    else
                    {
                        Add(tone.R, tone.G, tone.B, Fall(away / l.R) * beat);
                        Add(tone.R, tone.G, tone.B, Fall(away / 40) * (0.3f + 0.7f * hot) * beat);
                    }
                }
                (_inside[i * 3], _inside[i * 3 + 1], _inside[i * 3 + 2]) = (b, g, r);
            }
        }

        public void Draw(int[] frame, float degrees, float speed, double angle, double time)
        {
            lock (this) // детали общие, а экран и предпросмотр рисуют сразу
            {
                var tone = Colour(degrees);
                float hot = Part(degrees, 30, 85), warm = Part(degrees, 40, 85);
                var beat = degrees >= 78 ? 0.9f + 0.1f * (float)Math.Sin(time * 5) : 1;
                Wear(speed);
                Glow(tone, hot, beat, time);
                var turns = new float[_fans.Length];
                for (var n = 0; n < turns.Length; n++) // средний вентилятор карты крутится навстречу
                {
                    var at = (n * 0.3 + (n == 1 ? -angle : angle)) / (2 * Math.PI) % 1;
                    turns[n] = (float)((at + 1) % 1 * _blades * _angles);
                }
                Paint(tone, degrees, speed, hot);
                var haze = 0.75f * Part(degrees, 55, 86) * beat;
                for (var y = 0; y < Height; y++)
                    for (int x = 0, i = y * Width, o = (Y + y) * W + X; x < Width; x++, i++, o++)
                    {
                        var shell = _painted[i];
                        var cover = shell >> 24 & 255;
                        if (cover == 255) { frame[o] = shell & 0xffffff; continue; }
                        if (_window[i]) frame[o] = Inside(x, y, i, tone, warm, haze, turns);
                        if (cover == 0) continue;
                        var (under, keep) = (frame[o], 255 - cover);
                        frame[o] = (shell & 0xffffff) + ((under >> 16 & 255) * keep / 255 << 16 | (under >> 8 & 255) * keep / 255 << 8 | (under & 255) * keep / 255);
                    }
            }
        }

        /// <summary>Белый корпус с отсветом жара (вокруг окон и сверху, где выходит горячий воздух) и шкалой оборотов.
        /// Перекрашивается, только когда нагрев или обороты заметно сменились.</summary>
        private void Paint(Tone tone, float degrees, float speed, float hot)
        {
            var look = ((int)MathF.Round(Math.Clamp(degrees, 0, 120) * 2), (int)MathF.Round(speed * Ticks * 4));
            if (look == _look) return;
            _look = look;
            float body = 0.1f + 0.6f * hot, lid = 0.2f + 0.7f * hot, lit = speed * Ticks;
            float cr = 1 - tone.R / 255, cg = 1 - tone.G / 255, cb = 1 - tone.B / 255;
            for (var i = 0; i < _body.Length; i++)
            {
                var shell = _body[i];
                if (shell == 0) continue;
                float a = body * _halo[i], top = lid * Math.Max(0, 1 - i / Width / 60f);
                var p = (int)((shell >> 16 & 255) * (1 - a * cr) * (1 - top * cr)) << 16 | (int)((shell >> 8 & 255) * (1 - a * cg) * (1 - top * cg)) << 8
                    | (int)((shell & 255) * (1 - a * cb) * (1 - top * cb));
                if (_tick[i] != None)
                {
                    var on = Math.Clamp(lit - _tick[i], 0, 1);
                    p = on > 0 ? Over(p, 118, 72, 255, _cover[i] * (0.25f + 0.75f * on)) : Over(p, 80, 72, 110, _cover[i] * 0.22f);
                }
                _painted[i] = p | shell & ~0xffffff;
            }
        }

        /// <summary>Точка внутри окна корпуса: круг вентилятора с полем или прорезь.</summary>
        private bool Window(int x, int y)
        {
            foreach (var f in _fans)
                if ((x - f.X) * (x - f.X) + (y - f.Y) * (y - f.Y) < (f.R + 2) * (f.R + 2)) return true;
            for (var n = 1; n < _fans.Length; n++)
                if (Math.Abs(x - (_fans[n - 1].X + _fans[n].X) / 2) < 32 && y is > 12 and < 234) return true;
            return false;
        }

        private int Inside(int x, int y, int i, Tone tone, float warm, float haze, float[] turns)
        {
            int w = (Width / Coarse + 2) * 3, cell = y / Coarse * w + x / Coarse * 3;
            float fx = x % Coarse / (float)Coarse, fy = y % Coarse / (float)Coarse;
            float k0 = (1 - fx) * (1 - fy), k1 = fx * (1 - fy), k2 = (1 - fx) * fy, k3 = fx * fy, dark = _finDark[x], light = 1 - dark;
            var s = _inside;
            var b = (s[cell] * k0 + s[cell + 3] * k1 + s[cell + w] * k2 + s[cell + w + 3] * k3) * light + 12 * dark;
            var g = (s[cell + 1] * k0 + s[cell + 4] * k1 + s[cell + w + 1] * k2 + s[cell + w + 4] * k3) * light + 5 * dark;
            var r = (s[cell + 2] * k0 + s[cell + 5] * k1 + s[cell + w + 2] * k2 + s[cell + w + 5] * k3) * light + 6 * dark;
            if (_fan[i] == None) return (int)r << 16 | (int)g << 8 | (int)b;

            var n = _fan[i];
            var fan = _fans[n];
            var radius = _radius[i];
            var turned = _angle[i] - turns[n];
            if (turned < 0) turned += _blades * _angles;
            int ring = (int)radius, step = (int)turned, near = ring * _angles;
            float kr = radius - ring, ka = turned - step;
            int a0 = (near + step % _angles) * 4, a1 = (near + (step + 1) % _angles) * 4, next = _angles * 4;
            float w0 = (1 - kr) * (1 - ka), w1 = (1 - kr) * ka, w2 = kr * (1 - ka), w3 = kr * ka;
            var p = _wear;
            float Blade(int c) => p[a0 + c] * w0 + p[a1 + c] * w1 + p[a0 + next + c] * w2 + p[a1 + next + c] * w3;
            float cover = Blade(3) / 255, keep = 1 - cover;
            // Свет рёбер на лопастях, сильнее у центра.
            var part = Math.Clamp((radius / (fan.R - 3) - 0.2f) / 0.8f, 0, 1);
            var tint = (0.1f + 0.34f * warm) * (1 - part) + 0.02f * part;
            b = b * keep + Blade(0) * (1 - tint) + tone.B * cover * tint;
            g = g * keep + Blade(1) * (1 - tint) + tone.G * cover * tint;
            r = r * keep + Blade(2) * (1 - tint) + tone.R * cover * tint;
            // При сильном нагреве жар пробивается сквозь вентилятор.
            var fire = haze * Fall(radius / fan.R);
            if (fire > 0)
            {
                b += (Hard(b, tone.B) - b) * fire;
                g += (Hard(g, tone.G) - g) * fire;
                r += (Hard(r, tone.R) - r) * fire;
            }
            int hx = (int)(x - fan.X + _hubSize / 2f), hy = (int)(y - fan.Y + _hubSize / 2f);
            if (hx >= 0 && hy >= 0 && hx < _hubSize && hy < _hubSize && _hub[hy * _hubSize + hx] is var hub && hub != 0)
            {
                keep = 1 - (hub >> 24 & 255) / 255f;
                (r, g, b) = (r * keep + (hub >> 16 & 255), g * keep + (hub >> 8 & 255), b * keep + (hub & 255));
            }
            return (int)Math.Min(255, r) << 16 | (int)Math.Min(255, g) << 8 | (int)Math.Min(255, b);
        }

        private static float Hard(float under, float light) =>
            light <= 127.5f ? 2 * under * light / 255 : 255 - 2 * (255 - under) * (255 - light) / 255;
    }
}
