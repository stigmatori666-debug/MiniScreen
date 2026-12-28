using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;

namespace MiniScreen.Live.Watch;

/// <summary>«Северный дозор»: путник с фонарём на снежном хребте, сияние; в небе зажигается созвездие оленя.</summary>
public sealed class NorthWatch : World
{
    private static readonly Light Ice = new(0.55f, 1.0f, 1.05f), Moon = new(0.60f, 0.80f, 1.05f), Fire = new(1.25f, 0.62f, 0.22f);
    private const float HeroX = 196, HeroY = 512, Scale = 1.02f;

    private static readonly Lazy<Plate[]> Ridges = new(MakeRidges);
    private static readonly Lazy<Relief> Behind = new(MakeBehind), Over = new(MakeOver);
    private static readonly Lazy<float[]> Fur = new(MakeStagGlow);
    private readonly Cloak _cloak = new() { Top = -246, Shoulder = 44, Length = 196, Hem = 80, Wind = 0.72f, Torn = 0.09f, Cloth = new(0.95f, 0.75f, 0.7f), Lining = new(1.5f, 0.75f, 0.5f) };

    protected override Plate[] Plates => Ridges.Value;
    protected override PointF Aim => new(HeroX, 340);
    protected override Light Cold => Ice;
    public override float Side => -150;
    public override Shot Rest => new(0, 0, 1, 0.75f, 470, 150, 112);

    // Олень, −100..100: звёзды и линии между ними.
    private static readonly PointF[] Stars = Relief.P(
        -58, 14, -38, -8, 0, -3, 36, -10, 54, 4, 50, 28,        // 0–5 грудь, холка, спина, круп
        -20, 32, 16, 22,                                        // 6–7 живот
        -46, 34, -60, 58, -46, 78, -32, 34, -29, 66, -33, 98,   // 8–13 передние ноги
        32, 30, 42, 62, 34, 97, 53, 36, 68, 62, 64, 96,         // 14–19 задние ноги
        -78, -28, -66, -44, -100, -30,                           // 20–22 шея, затылок, нос
        -64, -58, -50, -74, -60, -98, -34, -88, -26, -66,       // 23–27 правый рог
        -84, -56, -96, -72, -88, -98, -74, -80);                // 28–31 левый рог
    private static readonly (int A, int B)[] Lines =
    {
        (0, 1), (1, 2), (2, 3), (3, 4), (4, 5), (5, 7), (7, 6), (6, 8), (0, 8), (8, 9), (9, 10), (6, 11), (11, 12), (12, 13), (5, 14), (14, 15), (15, 16),
        (5, 17), (17, 18), (18, 19), (0, 20), (1, 21), (20, 21), (20, 22), (22, 21), (21, 23), (23, 24), (24, 26), (24, 25), (24, 27), (21, 28), (28, 29), (29, 30), (28, 31),
    };

    protected override void DrawSky(Shot s, float t, Light glow)
    {
        var map = Clouds.Value;
        var fur = Fur.Value;
        var zoom = 1 + (s.Zoom - 1) * 0.2f;
        var red = Math.Clamp((glow.R - Ice.R) / 0.6f, 0, 1); // насколько горячо: сияние краснеет
        Parallel.For(0, SkyH, sy =>
        {
            for (var sx = 0; sx < SkyW; sx++)
            {
                float px = sx * 2, py = sy * 2, x = (px - 512) / zoom + 512 + s.X * 0.4f, y = (py - 300) / zoom + 300 + s.Y * 0.5f;
                var low = Math.Clamp((y + 300) / 760, 0, 1);
                float r = 0.006f + 0.030f * low * low, g = 0.011f + 0.062f * low * low, b = 0.030f + 0.105f * low * low;
                for (var k = 0; k < 3; k++)
                {   // занавеси сияния: нижний край яркий, вверх тянутся лучи
                    var wx = x * (0.16f + 0.05f * k) + k * 140 + t * (1.6f + k);
                    var n = Noise(map, wx, 20 + k * 60 + t * 0.9f);
                    var line = 268 - k * 190 + (n - 0.5f) * 330 + 40 * MathF.Sin(x * 0.006f + k * 2 + t * 0.12f);
                    var up = line - y;
                    if (up < -26) continue;
                    var ray = Noise(map, x * 0.9f + n * 160 + k * 77 + t * 3.5f, 130 + k * 31 + t * 1.6f);
                    ray = 0.10f + 1.9f * MathF.Pow(Smooth(0.30f, 0.74f, ray), 1.5f);
                    var tall = 120 + 130 * ray * 0.6f;
                    var v = (up < 0 ? Smooth(-26, 0, up) : MathF.Exp(-up / tall)) * ray * (0.30f - 0.05f * k) * Smooth(0.22f, 0.6f, Noise(map, x * 0.22f + 300 - t * 1.2f, 200 + k * 20));
                    var high = Math.Clamp(up / 260, 0, 1); // снизу зелёное, выше сиреневое
                    r += v * (0.10f + 0.62f * high + 0.95f * red * (1 - high)); g += v * (1.0f - 0.72f * high) * (1 - 0.75f * red); b += v * (0.50f + 0.55f * high) * (1 - 0.6f * red);
                }
                if (s.Signal > 0.004f)
                {
                    float dx = (px - s.SignalX) / s.SignalSize, dy = (py - s.SignalY) / s.SignalSize;
                    var spot = 0.05f * MathF.Exp(-(dx * dx + dy * dy) * 0.6f);
                    float fx = (dx + 1.25f) * 128 / 1.25f, fy = (dy + 1.25f) * 128 / 1.25f;
                    if (fx >= 0 && fy >= 0 && fx < 255 && fy < 255)
                    {
                        int ix = (int)fx, iy = (int)fy; fx -= ix; fy -= iy; var i = iy * 256 + ix;
                        var body = (fur[i] * (1 - fx) + fur[i + 1] * fx) * (1 - fy) + (fur[i + 256] * (1 - fx) + fur[i + 257] * fx) * fy;
                        spot += body * (0.05f + 0.42f * Noise(map, dx * 60 + 200 + t * 6, dy * 26 - t * 9)) * Smooth(0.45f, 1, s.Signal);
                    }
                    spot *= s.Signal;
                    r += spot * glow.R; g += spot * glow.G; b += spot * glow.B;
                }
                var o = (sy * SkyW + sx) * 3;
                (Sky[o], Sky[o + 1], Sky[o + 2]) = (r, g, b);
            }
        });
    }

    protected override void DrawFront(Shot s, float t, Light glow)
    {
        FarStars(s, t);
        Stag(s, t, glow);
        var at = Near(s, HeroX, HeroY);
        if (at.Y - 380 * s.Zoom <= H)
        {
            var zoom = s.Zoom * Scale;
            var flame = 0.88f + 0.08f * MathF.Sin(t * 10.3f) + 0.06f * MathF.Sin(t * 17.1f + 1);
            var swing = 3 * MathF.Sin(t * 1.7f);
            var lamp = new PointF(84 + swing, -160);
            var rig = new Rig(Moon * 0.9, 0.7f, new Light(0.35f, 0.85f, 0.75f) * (0.16 + 0.2 * s.Signal), Fire * (0.8 * flame), lamp);
            Behind.Value.Draw(Px, at, zoom, rig);
            _cloak.Draw(Px, at, zoom, t, rig);
            Over.Value.Draw(Px, at, zoom, rig);
            float lx = at.X + lamp.X * zoom, ly = at.Y + lamp.Y * zoom;
            Lantern(lx, ly, zoom);
            Glow(lx, ly, 5 * zoom, new Light(1.3f, 1f, 0.6f), 1.5f * flame);
            Glow(lx, ly, 19 * zoom, Fire, 0.45f * flame);
            Glow(lx, ly, 80 * zoom, Fire, 0.12f * flame);
        }
        Snow(s, t, 0, 170, 0.9f, 0.22f); Snow(s, t, 900, 46, 2.0f, 0.20f);
    }

    private void Lantern(float x, float y, float k)
    {
        void Bar(float x0, float y0, float x1, float y1)
        {
            for (var py = Math.Max(0, (int)(y + y0 * k)); py < Math.Min(H, y + y1 * k); py++)
                for (var px = Math.Max(0, (int)(x + x0 * k)); px < Math.Min(W, x + x1 * k); px++) Relief.Blend(Px, (py * W + px) * 3, 0.9f, 0.05f, 0.03f, 0.02f);
        }
        Bar(-9, -17, 9, -13); Bar(-10, 13, 10, 17); Bar(-9, -13, -7, 13); Bar(7, -13, 9, 13); Bar(-1, -30, 1, -17);
    }

    private void FarStars(Shot s, float t)
    {
        for (var i = 0; i < 260; i++)
        {
            float x = Hash(i * 3 + 1) * 1200 - 90 - s.X * 0.1f, y = Hash(i * 3 + 2) * 1000 - 560 - s.Y * 0.5f;
            if (x < 1 || y < 1 || x >= W - 2 || y >= 400) continue;
            var size = Hash(i * 7 + 5); size *= size * size;
            if (Covered((int)x, (int)y)) continue; // за горами звёзд не видно
            Glow(x, y, 0.7f + 0.7f * size, new Light(0.85f, 0.95f, 1.15f), (0.14f + 0.7f * size) * (0.75f + 0.25f * MathF.Sin(t * (1 + 3 * Hash(i)) + i)));
        }
    }

    /// <summary>Звёзды зажигаются по одной, между ними бежит свет.</summary>
    private void Stag(Shot s, float t, Light glow)
    {
        if (s.Signal <= 0.01f || s.Flood > 0.98f) return;
        var lit = s.Signal;
        PointF At(int i) => new(s.SignalX + Stars[i].X / 100 * s.SignalSize, s.SignalY + Stars[i].Y / 100 * s.SignalSize);
        var thin = Math.Clamp(s.SignalSize / 190, 0.75f, 5);
        for (var n = 0; n < Lines.Length; n++)
        {
            var grow = Smooth(0, 1, (lit * 1.5f - n / (float)Lines.Length) * 3);
            if (grow <= 0) continue;
            PointF a = At(Lines[n].A), b = At(Lines[n].B);
            b = new PointF(a.X + (b.X - a.X) * grow, a.Y + (b.Y - a.Y) * grow);
            Segment(a, b, thin, glow, 0.34f * Math.Min(1, lit));
        }
        for (var i = 0; i < Stars.Length; i++)
        {
            var on = Smooth(0, 1, (lit * 1.6f - i / (float)Stars.Length) * 4);
            if (on <= 0) continue;
            var p = At(i);
            if (p.X < -60 || p.Y < -60 || p.X > W + 60 || p.Y > H + 60) continue;
            var beat = on * (0.85f + 0.15f * MathF.Sin(t * (1.5f + Hash(i)) + i * 2));
            var big = (i % 3 == 0 ? 1.35f : 1) * thin;
            Glow(p.X, p.Y, 1.5f * big, new Light(1, 1.05f, 1.1f), 1.3f * beat);
            Glow(p.X, p.Y, 6 * big, glow, 0.30f * beat);
        }
    }

    private void Segment(PointF a, PointF b, float thin, Light c, float power)
    {
        var reach = thin * 5;
        int x0 = Math.Max(0, (int)(MathF.Min(a.X, b.X) - reach)), x1 = Math.Min(W - 1, (int)(MathF.Max(a.X, b.X) + reach));
        int y0 = Math.Max(0, (int)(MathF.Min(a.Y, b.Y) - reach)), y1 = Math.Min(H - 1, (int)(MathF.Max(a.Y, b.Y) + reach));
        float dx = b.X - a.X, dy = b.Y - a.Y, long2 = dx * dx + dy * dy + 1e-6f;
        void Row(int y)
        {
            for (var x = x0; x <= x1; x++)
            {
                var k = Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / long2, 0, 1);
                float ex = x - a.X - dx * k, ey = y - a.Y - dy * k, d = MathF.Sqrt(ex * ex + ey * ey) / thin;
                if (d > 5) continue;
                var v = power * (MathF.Exp(-d * d * 1.2f) + 0.16f * MathF.Exp(-d * 0.8f) - 0.003f);
                var o = (y * W + x) * 3;
                Px[o] += v * c.R; Px[o + 1] += v * c.G; Px[o + 2] += v * c.B;
            }
        }
        if ((x1 - x0) * (y1 - y0) > 20000) Parallel.For(y0, y1 + 1, Row); else for (var y = y0; y <= y1; y++) Row(y);
    }

    private void Snow(Shot s, float t, int seed, int count, float size, float power)
    {
        for (var i = 0; i < count; i++)
        {
            float speed = (26 + 34 * Hash(seed + i * 5)) * (0.6f + size * 0.7f), way = t * speed + Hash(seed + i * 5 + 1) * 4000 - s.Y * (0.5f + 0.4f * size);
            var round = (int)MathF.Floor(way / (H + 40));
            var y = way - round * (H + 40) - 20;
            var x = (Hash(seed + i * 5 + 2 + round * 977) * (W + 300) + y * 0.42f + 14 * MathF.Sin(t * 0.8f + i)) % (W + 60) - 30;
            Glow(x, y, size * (0.7f + 0.6f * Hash(seed + i * 5 + 3)), new Light(0.8f, 0.92f, 1.05f), power * (0.5f + Hash(seed + i * 5 + 4)));
        }
    }

    private static float[] MakeStagGlow()
    {
        const int size = 256;
        var form = new float[size * size];
        // Тело: туловище, шея с головой; ноги и рога остаются линиями.
        var parts = new[] { new[] { 0, 1, 2, 3, 4, 5, 7, 6, 8 }, new[] { 0, 1, 21, 22, 20 } };
        foreach (var part in parts)
            for (var y = 0; y < size; y++)
                for (var x = 0; x < size; x++)
                {
                    float px = (x / 128f - 1) * 125, py = (y / 128f - 1) * 125;
                    var inside = false;
                    for (int i = 0, j = part.Length - 1; i < part.Length; j = i++)
                    {
                        var (a, b) = (Stars[part[i]], Stars[part[j]]);
                        if (a.Y > py != b.Y > py && px < (b.X - a.X) * (py - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
                    }
                    if (inside) form[y * size + x] = 1;
                }
        return Mask.Blur(form, size, size, 6);
    }

    // ── хребты ──

    private static Plate[] MakeRidges() => new[]
    {
        Ridge(3, 0.45f, 372, 150, 0.0042f, new Light(0.040f, 0.062f, 0.105f), 0.30f, null),
        Ridge(8, 0.68f, 452, 120, 0.0058f, new Light(0.020f, 0.034f, 0.064f), 0.42f, null),
        Ridge(15, 1f, 574, 26, 0.0075f, new Light(0.030f, 0.044f, 0.074f), 0.34f, x => 74 * MathF.Exp(-(x - HeroX) * (x - HeroX) / 30000)),
    };

    /// <param name="lift">Подъём склона в нужном месте (холм под героем).</param>
    private static Plate Ridge(int seed, float near, float level, float tall, float wide, Light shade, float snow, Func<float, float>? lift)
    {
        const int left = -300, width = 1640;
        var plate = new Plate(left, 100, width, 720, near);
        var map = Clouds.Value;
        var high = new float[width];
        for (var x = 0; x < width; x++)
        {   // складки «домиком» дают острые гребни
            float sum = 0, size = 1, step = wide;
            for (var o = 0; o < (lift is null ? 6 : 3); o++, size *= 0.48f, step *= 2.1f)
            {
                var at = (x + seed * 331) * step; var i = (int)at; var f = at - i;
                f = f * f * (3 - 2 * f);
                var n = Hash(seed * 100 + o * 1000 + i) * (1 - f) + Hash(seed * 100 + o * 1000 + i + 1) * f;
                sum += size * (lift is null ? 1 - MathF.Abs(2 * n - 1) : n);
            }
            high[x] = level - tall * (sum - 0.7f) - (lift?.Invoke(x + left) ?? 0) - 100;
        }
        Parallel.For(0, width, x =>
        {
            var slope = (high[Math.Min(width - 1, x + 26)] - high[Math.Max(0, x - 26)]) * 0.12f;
            for (var y = Math.Max(0, (int)high[x] - 1); y < plate.H; y++)
            {
                var deep = y - high[x];
                var cover = Math.Clamp(deep + 1, 0, 1);
                if (cover <= 0) continue;
                // Рёбра склонов: освещён тот бок, что смотрит на луну справа.
                float u = x * 0.55f + seed * 40, v = y * 0.40f;
                var bend = Noise(map, u * 0.5f, v * 0.5f + seed) * 60 + v * 0.7f * MathF.Sign(Noise(map, u * 0.4f, 30) - 0.5f);
                var face = (Noise(map, u + bend, v) - Noise(map, u + bend + 5, v + 2)) * 7 + slope * 0.05f;
                var lit = lift is null ? Smooth(-0.25f, 0.9f, face) : 0.42f + 0.25f * face;
                var rock = lift is null ? Smooth(0.44f, 0.60f, Noise(map, u * 1.7f + v * 0.6f, v * 1.2f + 90) + deep * 0.0007f) : 0;
                var bright = snow * (0.10f + 0.9f * MathF.Max(0, lit)) * (1 - 0.75f * rock) * MathF.Exp(-deep / (lift is null ? 170f : 260f));
                var crest = 0.10f * MathF.Exp(-deep / 2.2f);
                var fog = lift is null ? Math.Clamp(deep / 420, 0, 0.6f) : 0;
                var i = (y * width + x) * 4;
                plate.Px[i] = cover * (shade.R * (1 + fog) + bright * 0.40f + crest * 0.7f);
                plate.Px[i + 1] = cover * (shade.G * (1 + fog) + bright * 0.60f + crest);
                plate.Px[i + 2] = cover * (shade.B * (1 + fog) + bright * 0.92f + crest * 1.3f);
                plate.Px[i + 3] = cover;
            }
        });
        return plate;
    }

    // ── путник ──

    private static readonly Light Hide = new(0.85f, 0.7f, 0.65f), Wool = new(1.5f, 1.4f, 1.35f), Wood = new(1.0f, 0.75f, 0.6f), Horn = new(1.5f, 1.3f, 1.1f);

    private static Relief MakeBehind() => new Relief(-130, -360, 280, 372)
        .Part(8, Hide, p => p.AddLines(Relief.P(-34, -80, -7, -80, -8, 6, -40, 6, -35, -14)))
        .Part(8, Hide, p => p.AddLines(Relief.P(7, -80, 34, -80, 36, -14, 41, 6, 8, 6)))
        .Part(6, Wool, p => p.AddLines(Relief.P(-38, -56, -4, -56, -5, -42, -39, -42)), 2.4f)
        .Part(6, Wool, p => p.AddLines(Relief.P(4, -56, 38, -56, 39, -42, 5, -42)), 2.4f)
        // посох с навершием из рога
        .Part(3, Wood, p => p.AddLines(Relief.P(-86, 8, -80, 8, -74, -290, -79, -290)))
        .Part(3, Horn, p => { p.AddBezier(-80, -286, -82, -312, -72, -334, -46, -350); p.AddBezier(-46, -350, -62, -332, -72, -312, -73, -286); })
        .Part(2, Horn, p => { p.AddBezier(-79, -300, -92, -306, -98, -318, -99, -332); p.AddBezier(-99, -332, -92, -318, -86, -312, -76, -310); })
        .Part(2, Horn, p => { p.AddBezier(-75, -318, -78, -330, -76, -342, -70, -354); p.AddBezier(-70, -354, -71, -340, -70, -332, -67, -326); })
        .Part(3, Wool, p => p.AddLines(Relief.P(-81, -288, -72, -288, -72, -272, -80, -272)), 1.5f);

    private static Relief MakeOver() => new Relief(-130, -360, 280, 372)
        // левая рука на посохе, правая несёт фонарь
        .Part(9, Hide, p => { p.AddBezier(-36, -228, -54, -214, -66, -196, -88, -188); p.AddLine(-84, -170, -84, -170); p.AddBezier(-84, -170, -60, -172, -40, -184, -28, -200); })
        .Part(5, Wool, p => p.AddEllipse(-91, -192, 19, 23), 1.6f)
        .Part(9, Hide, p => { p.AddBezier(34, -228, 54, -222, 68, -212, 88, -206); p.AddLine(86, -190, 86, -190); p.AddBezier(86, -190, 64, -192, 44, -196, 28, -202); })
        .Part(5, Wool, p => p.AddEllipse(76, -209, 19, 21), 1.6f)
        // меховая накидка на плечах и круглая шапка с хвостом меха
        .Part(12, Wool, p => { p.AddBezier(-54, -222, -58, -254, -26, -268, 0, -268); p.AddBezier(0, -268, 26, -268, 58, -254, 54, -222); p.AddBezier(54, -222, 34, -206, 18, -214, 0, -204); p.AddBezier(0, -204, -18, -214, -34, -206, -54, -222); }, 3f)
        .Part(12, Hide, p => { p.AddBezier(-25, -268, -32, -322, 32, -322, 25, -268); p.AddBezier(25, -268, 12, -258, -12, -258, -25, -268); }, 0.5f)
        .Part(7, Wool, p => { p.AddBezier(-31, -270, -34, -290, 34, -290, 31, -270); p.AddBezier(31, -270, 14, -260, -14, -260, -31, -270); }, 3f);
}
