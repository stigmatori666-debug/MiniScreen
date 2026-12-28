using System;
using System.Drawing;
using System.Threading.Tasks;

namespace MiniScreen.Live.Watch;

/// <summary>Куда смотрит камера и как горит сигнал. X, Y — сдвиг от спокойного кадра, Zoom — приближение к точке Aim.</summary>
/// <param name="SignalX">Центр сигнала на экране.</param>
/// <param name="SignalSize">Половина размера сигнала, точек.</param>
/// <param name="Flood">0..1: свет сигнала заливает весь экран.</param>
public readonly record struct Shot(float X, float Y, float Zoom, float Signal, float SignalX, float SignalY, float SignalSize, float Flood = 0);

/// <summary>
/// Мир темы с дозорным: небо, дальние планы, герой в плаще, сигнал. Один и тот же мир рисует и заставку
/// (камера едет), и фон темы (камера стоит). Новый мир: наследник с небом, планами и героем.
/// Не потокобезопасен: вызывающий держит lock.
/// </summary>
public abstract class World
{
    public const int W = FrameCodec.Width, H = FrameCodec.Height;
    protected const int SkyW = W / 2 + 1, SkyH = H / 2 + 1; // небо размыто, считаем вдвое мельче

    public readonly float[] Px = new float[W * H * 3];
    protected readonly float[] Sky = new float[SkyW * SkyH * 3];
    private readonly float[] _back = new float[W * H * 4]; // дальние планы, сведённые вместе
    private Shot? _backFor;

    /// <summary>Дальние планы, от самого далёкого.</summary>
    protected abstract Plate[] Plates { get; }
    /// <summary>Кадр, на котором стоит тема.</summary>
    public abstract Shot Rest { get; }
    /// <summary>Точка героя, к которой приближается камера.</summary>
    protected abstract PointF Aim { get; }
    protected abstract void DrawSky(Shot s, float t, Light glow);
    protected abstract void DrawFront(Shot s, float t, Light glow);
    protected abstract Light Cold { get; }
    /// <summary>Сдвиг камеры вбок в заставке, чтобы герой стоял ближе к середине.</summary>
    public abstract float Side { get; }

    /// <param name="heat">0 — свет в цвет темы, 1 — красный.</param>
    public void Draw(Shot s, double time, float heat)
    {
        var t = (float)(time % 3600);
        var glow = Light.Mix(Cold, new Light(1.15f, 0.12f, 0.10f), heat);
        DrawSky(s, t, glow);
        Backs(s);
        Parallel.For(0, H, y =>
        {
            for (int x = 0, o = y * W * 3, b = y * W * 4; x < W; x++, o += 3, b += 4)
            {
                float r = _back[b], g = _back[b + 1], l = _back[b + 2], open = 1 - _back[b + 3];
                if (open > 0.003f)
                {
                    int i = ((y >> 1) * SkyW + (x >> 1)) * 3;
                    const int down = SkyW * 3;
                    float fx = (x & 1) * 0.5f, fy = (y & 1) * 0.5f;
                    float p = (1 - fx) * (1 - fy) * open, q = fx * (1 - fy) * open, u = (1 - fx) * fy * open, v = fx * fy * open;
                    r += Sky[i] * p + Sky[i + 3] * q + Sky[i + down] * u + Sky[i + down + 3] * v;
                    g += Sky[i + 1] * p + Sky[i + 4] * q + Sky[i + down + 1] * u + Sky[i + down + 4] * v;
                    l += Sky[i + 2] * p + Sky[i + 5] * q + Sky[i + down + 2] * u + Sky[i + down + 5] * v;
                }
                (Px[o], Px[o + 1], Px[o + 2]) = (r, g, l);
            }
        });
        DrawFront(s, t, glow);
        if (s.Flood <= 0) return;
        Parallel.For(0, H, y =>
        {
            for (int x = 0, o = y * W * 3; x < W; x++, o += 3)
            {
                float dx = (x - s.SignalX) / 700, dy = (y - s.SignalY) / 520;
                var v = s.Flood * s.Flood * (0.25f + 1.9f * MathF.Exp(-(dx * dx + dy * dy) * (2.2f - 2.1f * s.Flood)));
                Px[o] += v * (0.5f + 0.5f * glow.R); Px[o + 1] += v * (0.45f + 0.5f * glow.G); Px[o + 2] += v * (0.5f + 0.5f * glow.B);
            }
        });
    }

    /// <summary>Дальние планы едут за камерой медленнее ближних. Камера стоит — берём готовое.</summary>
    private void Backs(Shot s)
    {
        if (_backFor is { } ready && (ready.X, ready.Y, ready.Zoom) == (s.X, s.Y, s.Zoom)) return;
        _backFor = s;
        Array.Clear(_back);
        foreach (var plate in Plates)
        {
            var zoom = 1 + (s.Zoom - 1) * plate.Near;
            Parallel.For(0, H, y =>
            {
                var wy = (y - Aim.Y) / zoom + Aim.Y + s.Y * plate.Near - plate.Y;
                if (wy < 0 || wy >= plate.H - 1) return;
                var iy = (int)wy; var fy = wy - iy;
                for (int x = 0, o = y * W * 4; x < W; x++, o += 4)
                {
                    var wx = (x - Aim.X) / zoom + Aim.X + s.X * plate.Near - plate.X;
                    if (wx < 0 || wx >= plate.W - 1) continue;
                    var ix = (int)wx; var fx = wx - ix;
                    int i = (iy * plate.W + ix) * 4, j = i + plate.W * 4;
                    float a = (1 - fx) * (1 - fy), b = fx * (1 - fy), c = (1 - fx) * fy, d = fx * fy;
                    var cover = plate.Px[i + 3] * a + plate.Px[i + 7] * b + plate.Px[j + 3] * c + plate.Px[j + 7] * d;
                    if (cover < 0.002f) continue;
                    var keep = 1 - cover;
                    for (var k = 0; k < 3; k++)
                        _back[o + k] = _back[o + k] * keep + plate.Px[i + k] * a + plate.Px[i + 4 + k] * b + plate.Px[j + k] * c + plate.Px[j + 4 + k] * d;
                    _back[o + 3] = _back[o + 3] * keep + cover;
                }
            });
        }
    }

    /// <summary>Закрыто ли здесь небо дальними планами.</summary>
    protected bool Covered(int x, int y) => _back[(y * W + x) * 4 + 3] > 0.4f;

    /// <summary>Точка ближнего плана на экране.</summary>
    protected PointF Near(Shot s, float x, float y) => new((x - s.X - Aim.X) * s.Zoom + Aim.X, (y - s.Y - Aim.Y) * s.Zoom + Aim.Y);

    protected void Glow(float cx, float cy, float radius, Light c, float power)
    {
        int x0 = Math.Max(0, (int)(cx - radius * 3)), x1 = Math.Min(W - 1, (int)(cx + radius * 3) + 1);
        int y0 = Math.Max(0, (int)(cy - radius * 3)), y1 = Math.Min(H - 1, (int)(cy + radius * 3) + 1);
        var k = -1 / (2 * radius * radius);
        for (var y = y0; y <= y1; y++)
        {
            var row = MathF.Exp((y - cy) * (y - cy) * k) * power;
            for (int x = x0, o = (y * W + x0) * 3; x <= x1; x++, o += 3)
            {
                var v = row * MathF.Exp((x - cx) * (x - cx) * k) - 0.011f * power;
                if (v <= 0) continue;
                Px[o] += v * c.R; Px[o + 1] += v * c.G; Px[o + 2] += v * c.B;
            }
        }
    }

    /// <summary>Свет складывали линейно: мягкая плёночная кривая и гамма для экрана.</summary>
    /// <param name="shade">Затемнение под цифрами: сторона (−1 слева, 1 справа) и сила.</param>
    public void Finish(int[] argb, (int Side, float Power) shade = default) => Parallel.For(0, H, y =>
    {
        var ey = (y - 300) / 300f;
        for (int x = 0, i = y * W, o = i * 3; x < W; x++, i++, o += 3)
        {
            var ex = (x - 512) / 512f;
            var dim = 1 - 0.30f * ex * ex * ex * ex - 0.2f * ey * ey * ey * ey;
            if (shade.Power > 0) dim *= 1 - shade.Power * Math.Clamp(ex * shade.Side * 1.7f + 0.55f, 0, 1);
            var dither = ((x * 73 ^ y * 151) & 15) / 16f;
            argb[i] = 255 << 24 | (int)(Tone(Px[o] * dim) * 254 + dither) << 16 | (int)(Tone(Px[o + 1] * dim) * 254 + dither) << 8 | (int)(Tone(Px[o + 2] * dim) * 254 + dither);
        }
    });

    private static float Tone(float v)
    {
        v = MathF.Max(0, v) * 1.45f;
        v *= (v + 0.006f) / (v + 0.042f); // тени глубже: на чёрном свет виднее
        v = v * (1 + v * 0.2f) / (1 + v);
        return MathF.Sqrt(MathF.Min(1, v * 1.12f));
    }

    // ── шум ──

    public static float Hash(int n)
    {
        unchecked { var h = (uint)n * 2654435761u; h ^= h >> 15; h *= 2246822519u; h ^= h >> 13; return (h & 0xffffff) / 16777216f; }
    }

    /// <summary>Бесшовные клубы 512×256.</summary>
    protected static readonly Lazy<float[]> Clouds = new(() =>
    {
        const int w = 512, h = 256;
        var result = new float[w * h];
        Parallel.For(0, h, y =>
        {
            for (var x = 0; x < w; x++)
            {
                float sum = 0, size = 0.5f;
                for (int o = 0, cells = 4; o < 6; o++, cells *= 2, size *= 0.52f)
                {
                    float fx = x * cells / (float)w, fy = y * cells / (float)h;
                    int ix = (int)fx, iy = (int)fy;
                    fx -= ix; fy -= iy;
                    fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
                    float At(int a, int b) => Hash(o * 9176 + a % cells * 131 + b % cells * 7919);
                    sum += size * ((At(ix, iy) * (1 - fx) + At(ix + 1, iy) * fx) * (1 - fy) + (At(ix, iy + 1) * (1 - fx) + At(ix + 1, iy + 1) * fx) * fy);
                }
                result[y * w + x] = sum;
            }
        });
        return result;
    });

    protected static float Noise(float[] map, float x, float y)
    {
        int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
        float fx = x - ix, fy = y - iy;
        int x0 = ix & 511, x1 = ix + 1 & 511, y0 = (iy & 255) * 512, y1 = (iy + 1 & 255) * 512;
        return (map[y0 + x0] * (1 - fx) + map[y0 + x1] * fx) * (1 - fy) + (map[y1 + x0] * (1 - fx) + map[y1 + x1] * fx) * fy;
    }

    protected static float Smooth(float from, float to, float x)
    {
        x = Math.Clamp((x - from) / (to - from), 0, 1);
        return x * x * (3 - 2 * x);
    }
}

/// <summary>Готовый план: цвет, умноженный на непрозрачность. Near 1 — ближний, 0 — бесконечно далёкий.</summary>
public sealed class Plate
{
    public readonly int X, Y, W, H;
    public readonly float Near;
    public readonly float[] Px;
    public Plate(int x, int y, int w, int h, float near) => (X, Y, W, H, Near, Px) = (x, y, w, h, near, new float[w * h * 4]);

    public void Put(int x, int y, float r, float g, float b)
    {
        x -= X; y -= Y;
        if (x < 0 || y < 0 || x >= W || y >= H) return;
        var i = (y * W + x) * 4;
        (Px[i], Px[i + 1], Px[i + 2], Px[i + 3]) = (r, g, b, 1);
    }
}
