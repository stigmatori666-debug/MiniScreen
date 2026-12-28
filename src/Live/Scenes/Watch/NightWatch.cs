using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Threading.Tasks;
using MiniScreen.Widgets;

namespace MiniScreen.Live.Watch;

/// <summary>«Ночной страж»: сторож в широкополой шляпе с фонарём на посохе над старым городом. Знак в тучах — сова на месяце.</summary>
public sealed class NightWatch : World
{
    private static readonly Light Violet = new(0.80f, 0.66f, 1.25f), Moon = new(0.62f, 0.68f, 1.05f);
    private const float HeroX = 812, HeroY = 548, Scale = 1.12f, MoonX = 930, MoonY = 96;

    private static readonly Lazy<Plate[]> Town = new(MakeTown);
    private static readonly Lazy<Relief> Behind = new(MakeBehind), Over = new(MakeOver), Roof = new(MakeRoof);
    private static readonly Lazy<(Mask Big, Mask Small)> Owl = new(() => MakeOwl() is var big ? (big, big.Half().Half()) : default);
    private readonly Cloak _cloak = new() { Top = -268, Shoulder = 40, Length = 232, Hem = 84, Wind = 0.85f };

    protected override Plate[] Plates => Town.Value;
    protected override PointF Aim => new(HeroX, 330);
    protected override Light Cold => Violet;
    public override float Side => 215;
    public override Shot Rest => new(0, 0, 1, 0.8f, 560, 118, 78);

    protected override void DrawSky(Shot s, float t, Light glow)
    {
        var map = Clouds.Value;
        var owl = s.SignalSize < 130 ? Owl.Value.Small : Owl.Value.Big; // мелкий знак из большой картинки рябил бы
        var zoom = 1 + (s.Zoom - 1) * 0.2f;
        var shine = s.Signal * (0.94f + 0.06f * MathF.Sin(t * 7.3f) * MathF.Sin(t * 3.1f));
        var size = s.SignalSize;
        Parallel.For(0, SkyH, sy =>
        {
            for (var sx = 0; sx < SkyW; sx++)
            {
                float px = sx * 2, py = sy * 2, x = (px - 512) / zoom + 512 + s.X * 0.4f, y = (py - 300) / zoom + 300 + s.Y * 0.5f;
                var far = MathF.Exp(y / 620);
                var u = (x - 512) * far * 0.34f;
                var a = Noise(map, u + t * 5, y * far * 0.6f);
                var c = Noise(map, u * 1.9f + 170 + t * 9 + a * 34, y * far * 1.2f + 60);
                var thick = Smooth(0, 1, (a * 0.66f + c * 0.42f - 0.36f) * 2.7f);
                var relief = Math.Clamp((a - Noise(map, u + t * 5 + 5, y * far * 0.6f - 7)) * 5.5f + 0.5f, 0, 1);
                var low = Math.Clamp(y / 460, 0, 1);
                var light = 0.016f + thick * (0.026f + 0.075f * relief);
                float r = light * (0.72f + 0.6f * low), g = light * (0.70f + 0.25f * low), b = light * (1.5f + 0.4f * low);
                r += low * low * 0.085f; g += low * low * 0.050f; b += low * low * 0.120f;
                float mx = x - MoonX, my = y - MoonY, m = MathF.Sqrt(mx * mx + my * my);
                var disk = Math.Clamp((46 - m) / 2.5f + 0.5f, 0, 1) * (0.75f + 1.5f * Smooth(0.3f, 0.7f, Noise(map, mx * 1.6f + 90, my * 1.6f + 40))) * (1 - 0.72f * thick);
                var halo = MathF.Exp(-m / 95) * 0.30f * (0.4f + 1.4f * thick * relief);
                r += disk * 0.85f + halo * 0.75f; g += disk * 0.86f + halo * 0.78f; b += disk * 0.98f + halo * 1.15f;
                if (shine > 0.004f)
                {
                    float dx = px - s.SignalX, dy = py - s.SignalY, d = MathF.Sqrt(dx * dx + dy * dy) / size;
                    var cloud = 0.35f + thick * (0.45f + relief);
                    var spot = MathF.Exp(-d * d * 0.55f) * 0.24f * cloud + MathF.Exp(-d * 0.55f) * 0.06f * cloud;
                    // Свет лежит на клубах, поэтому края знака чуть плывут вместе с ними.
                    var wave = MathF.Min(size * 0.07f, 13);
                    var mw = owl.W / 2f;
                    if (owl.Read((dx + (c - 0.5f) * wave) / size * mw * 0.8f + mw, (dy + (a - 0.5f) * wave) / size * mw * 0.8f + mw, out var form, out var near, out var wide))
                        spot += form * (0.62f + 0.6f * thick * (0.3f + relief)) + near * 0.13f + wide * 0.20f;
                    spot *= shine;
                    r += spot * glow.R; g += spot * glow.G; b += spot * glow.B;
                }
                var o = (sy * SkyW + sx) * 3;
                (Sky[o], Sky[o + 1], Sky[o + 2]) = (r, g, b);
            }
        });
    }

    protected override void DrawFront(Shot s, float t, Light glow)
    {
        Beam(s, glow);
        var at = Near(s, HeroX, HeroY);
        if (at.Y - 420 * s.Zoom > H) return;
        var zoom = s.Zoom * Scale;
        var flame = 0.9f + 0.07f * MathF.Sin(t * 9.1f) + 0.05f * MathF.Sin(t * 14.7f + 1);
        var lamp = new PointF(-101, -296);
        var rig = new Rig(Moon * 1.0, 0.85f, glow * (0.28 * s.Signal), glow * (0.55 * flame), lamp);
        Roof.Value.Draw(Px, at, zoom, rig);
        Behind.Value.Draw(Px, at, zoom, rig);
        _cloak.Draw(Px, at, zoom, t, rig);
        Over.Value.Draw(Px, at, zoom, rig);
        float lx = at.X + lamp.X * zoom, ly = at.Y + lamp.Y * zoom;
        Glow(lx, ly, 5.5f * zoom, new Light(1, 0.95f, 1.1f), 1.3f * flame);
        Glow(lx, ly, 20 * zoom, glow, 0.42f * flame);
        Glow(lx, ly, 70 * zoom, glow, 0.10f * flame);
    }

    /// <summary>Луч с дальней крыши к тучам.</summary>
    private void Beam(Shot s, Light glow)
    {
        var power = s.Signal * (1 - Smooth(110, 420, s.SignalSize));
        if (power < 0.01f) return;
        float footX = (430 - Aim.X) + Aim.X - s.X * 0.6f, footY = 452 - s.Y * 0.6f;
        var from = s.SignalY + s.SignalSize * 0.3f;
        Parallel.For(Math.Max(0, (int)from), Math.Clamp((int)footY, 0, H), y =>
        {
            var along = (footY - y) / (footY - s.SignalY);
            var cx = footX + (s.SignalX - footX) * along;
            var half = 4 + s.SignalSize * 0.92f * along;
            var v = power * (0.20f * (1 - along) * (1 - along) + 0.045f) * Smooth(0, s.SignalSize * 1.2f, y - from);
            for (var x = Math.Max(0, (int)(cx - half * 1.3f)); x <= Math.Min(W - 1, cx + half * 1.3f); x++)
            {
                var o = (y * W + x) * 3;
                var d = MathF.Abs(x - cx) / half;
                var p = v * Smooth(1.3f, 0.5f, d);
                Px[o] += p * glow.R; Px[o + 1] += p * glow.G; Px[o + 2] += p * glow.B;
            }
        });
    }

    // ── старый город: острые крыши, трубы, башня с часами ──

    private static Plate[] MakeTown()
    {
        var random = new Random(41);
        return new[]
        {
            Row(random, 0.55f, 330, 420, 34, 70, new Light(0.050f, 0.046f, 0.092f), 0.16f, 4),
            Row(random, 0.72f, 390, 480, 56, 104, new Light(0.026f, 0.024f, 0.052f), 0.34f, 6),
            Row(random, 0.88f, 455, 545, 90, 156, new Light(0.010f, 0.010f, 0.022f), 0.55f, 9),
        };
    }

    private static Plate Row(Random random, float near, int high, int low, int narrow, int wide, Light wall, float lamp, int pane)
    {
        const int left = -260, width = 1560;
        var plate = new Plate(left, 120, width, 700, near);
        using var bitmap = new Bitmap(width, 700, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            // Красный — стены, зелёный — освещённые луной скаты, синий — окна.
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var number = 0;
            for (var x = -20; x < width; number++)
            {
                var w = random.Next(narrow, wide);
                var top = random.Next(high, low) - 120;
                var kind = random.Next(10);
                using var front = new SolidBrush(Color.FromArgb(255, 160 + random.Next(80), 0, 0));
                using var slope = new SolidBrush(Color.FromArgb(255, 150, 120, 0));
                using var edge = new Pen(Color.FromArgb(255, 160, 255, 0), 1.6f);
                g.FillRectangle(front, x, top, w, 700 - top);
                float mid = x + w * 0.5f, tall = w * (kind < 2 ? 1.5f : 0.55f);
                if (kind < 8)
                {   // двускатная крыша или шпиль
                    if (kind < 2) { mid = x + w * 0.3f; }
                    var over = w * 0.05f;
                    var span = kind < 2 ? w * 0.6f : w;
                    g.FillPolygon(front, new PointF[] { new(x - over, top + 1), new(mid, top - tall), new(x + span + over, top + 1) });
                    g.FillPolygon(slope, new PointF[] { new(mid, top - tall), new(x + span + over, top + 1), new(mid + span * 0.12f, top + 1) });
                    g.DrawLine(edge, mid, top - tall, x + span + over, top + 1);
                    if (kind < 2) g.DrawLine(edge, mid, top - tall - w * 0.25f, mid, top - tall);
                }
                else g.DrawLine(edge, x, top, x + w, top);
                if (random.Next(3) > 0)
                {   // труба
                    float cx = x + w * (0.62f + 0.2f * random.NextSingle()), cw = Math.Max(4, w * 0.09f);
                    g.FillRectangle(front, cx, top - w * 0.34f, cw, w * 0.36f);
                    g.DrawLine(edge, cx - 1, top - w * 0.34f, cx + cw + 1, top - w * 0.34f);
                }
                // Окна: высокие, с переплётом.
                int stepX = pane * 3, stepY = pane * 4;
                for (var wy = top + pane * 2; wy < 690; wy += stepY)
                    for (var wx = x + pane; wx + pane * 1.4f < x + w - pane * 0.6f; wx += stepX)
                    {
                        if (random.NextDouble() > 0.34) continue;
                        using var glass = new SolidBrush(Color.FromArgb(255, 160, 0, 90 + random.Next(165)));
                        g.FillRectangle(glass, wx, wy, pane * 1.4f, pane * 2.1f);
                        if (pane > 5) { g.FillRectangle(front, wx + pane * 0.62f, wy, 1.2f, pane * 2.1f); g.FillRectangle(front, wx, wy + pane * 0.8f, pane * 1.4f, 1.2f); }
                    }
                x += w - 2;
            }
        }
        var pixels = Art.Pixels(bitmap, PixelFormat.Format32bppArgb);
        for (var y = 0; y < plate.H; y++)
            for (var x = 0; x < width; x++)
            {
                var p = pixels[y * width + x];
                float a = (p >> 24 & 255) / 255f, r = (p >> 16 & 255) / 255f * a, g = (p >> 8 & 255) / 255f * a, b = (p & 255) / 255f * a;
                if (a <= 0) continue;
                var fog = 1 + 0.0035f * Math.Max(0, y - (high - 120)); // внизу туман улиц
                var i = (y * width + x) * 4;
                var moon = g * near * 0.075f;
                plate.Px[i] = wall.R * r * fog * 1.2f + moon * 0.8f + b * lamp * 1.0f;
                plate.Px[i + 1] = wall.G * r * fog * 1.2f + moon * 0.85f + b * lamp * 0.62f;
                plate.Px[i + 2] = wall.B * r * fog * 1.2f + moon * 1.35f + b * lamp * 0.30f;
                plate.Px[i + 3] = a;
            }
        return plate;
    }

    // ── сторож ──

    private static readonly Light Felt = new(0.75f, 0.75f, 0.95f), Leather = new(0.6f, 0.55f, 0.65f), Wood = new(0.9f, 0.7f, 0.6f), Brass = new(1.5f, 1.2f, 0.9f), Feather = new(1.35f, 1.25f, 1.3f);

    private static Relief MakeRoof() => new Relief(-150, -14, 520, 420)
        .Part(4, new(0.8f, 0.8f, 0.95f), p => p.AddLines(Relief.P(-120, 0, 360, 0, 360, 14, -128, 14)))
        .Part(5, new(0.6f, 0.6f, 0.75f), p => p.AddLines(Relief.P(-108, 13, 360, 13, 360, 34, -104, 34)))
        .Part(4, new(0.45f, 0.45f, 0.6f), p => p.AddLines(Relief.P(-96, 33, 360, 33, 360, 400, -96, 400)), 0.6f);

    private static Relief MakeBehind() => new Relief(-140, -380, 280, 384)
        // сапоги
        .Part(8, Leather, p => { p.AddLines(Relief.P(-33, -90, -8, -90, -8, -12)); p.AddBezier(-8, -12, -6, 1, -8, 2, -14, 2); p.AddLines(Relief.P(-40, 2, -44, -4, -33, -14)); })
        .Part(8, Leather, p => { p.AddLines(Relief.P(8, -90, 33, -90, 33, -14, 45, -4, 41, 2, 14, 2)); p.AddBezier(14, 2, 7, 2, 6, 1, 8, -12); })
        // посох и крюк фонаря
        .Part(3, Wood, p => p.AddLines(Relief.P(-79, 1, -74, 1, -72, -352, -76, -352)))
        .Part(2, Brass, p => p.AddLines(Relief.P(-104, -334, -74, -350, -73, -346, -100, -331, -100, -322, -104, -322)))
        .Part(3, Brass, p => p.AddLines(Relief.P(-108, -314, -101, -325, -94, -314)))
        .Part(2, Brass, p => p.AddLines(Relief.P(-110, -314, -92, -314, -92, -311, -110, -311)))
        .Part(2, Brass, p => p.AddLines(Relief.P(-110, -282, -92, -282, -90, -277, -112, -277)))
        .Part(1, Brass, p => p.AddLines(Relief.P(-109, -311, -107, -311, -107, -282, -109, -282)))
        .Part(1, Brass, p => p.AddLines(Relief.P(-95, -311, -93, -311, -93, -282, -95, -282)));

    private static Relief MakeOver() => new Relief(-140, -380, 280, 384)
        // рука держит посох
        .Part(9, Felt, p => { p.AddBezier(-34, -246, -50, -236, -64, -214, -84, -206); p.AddLines(Relief.P(-82, -190)); p.AddBezier(-82, -190, -60, -190, -40, -200, -28, -216); })
        .Part(5, Leather, p => p.AddEllipse(-87, -209, 17, 21))
        // высокий ворот, шляпа
        .Part(9, Felt, p => { p.AddBezier(-40, -256, -30, -292, 30, -292, 40, -256); p.AddBezier(40, -256, 20, -244, -20, -244, -40, -256); })
        .Part(9, Felt, p => { p.AddBezier(-21, -300, -25, -346, -16, -356, -2, -350); p.AddBezier(-2, -350, 12, -358, 25, -348, 21, -300); })
        .Part(3, new(1.1f, 0.8f, 1.5f), p => { p.AddBezier(-22, -309, -8, -303, 8, -303, 22, -309); p.AddLine(22, -300, 22, -300); p.AddBezier(22, -300, 8, -294, -8, -294, -22, -300); })
        .Part(5, Felt, p => { p.AddBezier(-66, -292, -40, -308, 40, -310, 68, -298); p.AddBezier(68, -298, 44, -282, -40, -278, -66, -292); })
        // сова на плече
        .Part(9, Feather, p => { p.AddBezier(28, -264, 22, -298, 34, -306, 43, -306); p.AddBezier(43, -306, 56, -304, 62, -284, 54, -258); p.AddLines(Relief.P(50, -240, 44, -240, 40, -256)); }, 1.6f)
        .Part(7, Feather, p => p.AddEllipse(31, -322, 27, 25), 1.2f);

    /// <summary>Знак: сова сидит на рогатом месяце, крылья сложены.</summary>
    private static Mask MakeOwl()
    {
        const int size = 640, fine = 2;
        using var big = new Bitmap(size * fine, size * fine, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(big))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(size * fine / 2f, size * fine / 2f);
            g.ScaleTransform(size * fine / 250f, size * fine / 250f); // знак помещается в −100..100
            using var none = new SolidBrush(Color.Transparent);
            void Fill(Brush b, Action<GraphicsPath> make) { using var p = new GraphicsPath(); make(p); p.CloseFigure(); g.FillPath(b, p); }
            // Месяц рогами вверх.
            Fill(Brushes.White, p => { p.AddArc(-92, -92, 184, 184, -8, 196); p.AddBezier(-91, -13, -70, 74, 70, 74, 91, -13); });
            g.CompositingMode = CompositingMode.SourceCopy;
            Fill(none, p => { p.AddBezier(-39, 54, -53, 6, -52, -86, 0, -88); p.AddBezier(0, -88, 52, -86, 53, 6, 39, 54); p.AddBezier(39, 54, 17, 73, -17, 73, -39, 54); });
            // Тело и сложенные крылья.
            Fill(Brushes.White, p => { p.AddBezier(-33, 50, -46, 6, -46, -80, 0, -82); p.AddBezier(0, -82, 46, -80, 46, 6, 33, 50); p.AddBezier(33, 50, 14, 66, -14, 66, -33, 50); });
            foreach (var k in new[] { -1f, 1f })
            {
                Fill(none, p => { p.AddBezier(k * 1.5f, -58, k * 8, -76, k * 34, -74, k * 32, -48); p.AddBezier(k * 32, -48, k * 30, -30, k * 12, -22, k * 1.5f, -16); }); // лицо сердцем
                g.FillEllipse(Brushes.White, k * 17 - 11.5f, -61, 23, 23);
                g.FillEllipse(none, k * 17 - 7, -56.5f, 14, 14);
                g.FillEllipse(Brushes.White, k * 17 - 3, -52.5f, 6, 6);
                Fill(none, p => { p.AddBezier(k * 34, -16, k * 30, 10, k * 26, 34, k * 20, 52); p.AddBezier(k * 23, 53, k * 31, 32, k * 35, 10, k * 38, -14); }); // край крыла
            }
            Fill(Brushes.White, p => p.AddLines(Relief.P(-5, -42, 5, -42, 0, -27))); // клюв
            for (var row = 0; row < 4; row++) // перья на груди
                for (var i = -1; i <= 1; i++)
                {
                    var x = i * 13f + (row % 2) * 6.5f - 3.2f; var y = -4 + row * 12f;
                    if (MathF.Abs(x) > 17) continue;
                    Fill(none, p => { p.AddBezier(x - 4.5f, y, x - 3, y + 6, x + 3, y + 6, x + 4.5f, y); p.AddBezier(x + 4.5f, y, x + 2, y + 3, x - 2, y + 3, x - 4.5f, y); });
                }
        }
        var pixels = Art.Pixels(big, PixelFormat.Format32bppArgb);
        var form = new float[size * size];
        for (var i = 0; i < form.Length; i++)
        {
            int x = i % size * fine, y = i / size * fine;
            form[i] = ((pixels[y * size * fine + x] >> 24 & 255) + (pixels[y * size * fine + x + 1] >> 24 & 255) + (pixels[(y + 1) * size * fine + x] >> 24 & 255) + (pixels[(y + 1) * size * fine + x + 1] >> 24 & 255)) / 1020f;
        }
        return new Mask(size, size, form, Mask.Blur(form, size, size, 9), Mask.Blur(form, size, size, 34));
    }
}
