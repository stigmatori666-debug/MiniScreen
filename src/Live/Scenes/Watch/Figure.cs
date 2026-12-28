using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Threading.Tasks;
using MiniScreen.Widgets;

namespace MiniScreen.Live.Watch;

/// <summary>Свет на герое: контровой от луны, отсвет сигнала сверху, огонь фонаря.</summary>
public readonly record struct Rig(Light Moon, float MoonX, Light Signal, Light Lamp, PointF LampAt);

/// <summary>Неподвижные части героя: объём каждой считается один раз, свет — каждый кадр. Ноль — у ног, вверх минус.</summary>
public sealed class Relief
{
    private const float Fine = 2; // точек заготовки на единицу
    private readonly int _w, _h;
    private readonly float _x, _y;
    private readonly float[] _cover, _nx, _ny, _r, _g, _b;

    public Relief(float x, float y, float w, float h)
    {
        (_x, _y, _w, _h) = (x, y, (int)(w * Fine), (int)(h * Fine));
        float[] New() => new float[_w * _h];
        (_cover, _nx, _ny, _r, _g, _b) = (New(), New(), New(), New(), New(), New());
    }

    public static PointF[] P(params float[] v) => Enumerable.Range(0, v.Length / 2).Select(i => new PointF(v[2 * i], v[2 * i + 1])).ToArray();

    /// <param name="round">Ширина скругления краёв, единиц.</param>
    public Relief Part(float round, Light tone, Action<GraphicsPath> shape, float grain = 0)
    {
        using var bitmap = new Bitmap(_w, _h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        using (var path = new GraphicsPath())
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            shape(path);
            path.CloseFigure();
            using var place = new Matrix(Fine, 0, 0, Fine, -_x * Fine, -_y * Fine);
            path.Transform(place);
            g.FillPath(Brushes.White, path);
        }
        var form = Art.Pixels(bitmap, PixelFormat.Format32bppArgb).Select(p => (p >> 24 & 255) / 255f).ToArray();
        var soft = Mask.Blur(form, _w, _h, Math.Max(1, (int)(round * Fine / 2)));
        var height = new float[form.Length];
        for (var i = 0; i < form.Length; i++)
        {
            var v = Math.Clamp((soft[i] - 0.35f) / 0.65f, 0, 1);
            height[i] = MathF.Sqrt(1 - (1 - v) * (1 - v)) * round * Fine + grain * (World.Hash(i) + World.Hash(i / 3 + 77) - 1);
        }
        height = Mask.Blur(height, _w, _h, 1);
        for (var y = 1; y < _h - 1; y++)
            for (var x = 1; x < _w - 1; x++)
            {
                var i = y * _w + x;
                var a = form[i];
                if (a <= 0) continue;
                float dx = height[i - 1] - height[i + 1], dy = height[i - _w] - height[i + _w];
                var length = MathF.Sqrt(dx * dx + dy * dy + 1);
                _cover[i] = 1 - (1 - _cover[i]) * (1 - a);
                _nx[i] += (dx / length - _nx[i]) * a; _ny[i] += (dy / length - _ny[i]) * a;
                _r[i] += (tone.R - _r[i]) * a; _g[i] += (tone.G - _g[i]) * a; _b[i] += (tone.B - _b[i]) * a;
            }
        return this;
    }

    /// <param name="at">Где на экране ноль героя.</param>
    public void Draw(float[] px, PointF at, float zoom, Rig rig)
    {
        int x0 = Math.Max(0, (int)(at.X + _x * zoom)), x1 = Math.Min(World.W - 1, (int)(at.X + (_x + _w / Fine) * zoom));
        int y0 = Math.Max(0, (int)(at.Y + _y * zoom)), y1 = Math.Min(World.H - 1, (int)(at.Y + (_y + _h / Fine) * zoom));
        if (x0 > x1 || y0 > y1) return;
        Parallel.For(y0, y1 + 1, y =>
        {
            for (var x = x0; x <= x1; x++)
            {
                float hx = (x - at.X) / zoom, hy = (y - at.Y) / zoom, tx = (hx - _x) * Fine, ty = (hy - _y) * Fine;
                int ix = (int)tx, iy = (int)ty;
                if (ix < 0 || iy < 0 || ix >= _w - 1 || iy >= _h - 1) continue;
                float fx = tx - ix, fy = ty - iy, a = (1 - fx) * (1 - fy), b = fx * (1 - fy), c = (1 - fx) * fy, d = fx * fy;
                var i = iy * _w + ix;
                float Mix(float[] m) => m[i] * a + m[i + 1] * b + m[i + _w] * c + m[i + _w + 1] * d;
                var cover = Mix(_cover);
                if (cover < 0.004f) continue;
                float nx = Mix(_nx), ny = Mix(_ny);
                var light = Shade(nx, ny, MathF.Sqrt(MathF.Max(0, 1 - nx * nx - ny * ny)), hx, hy, rig);
                Blend(px, (y * World.W + x) * 3, cover, light.R * Mix(_r), light.G * Mix(_g), light.B * Mix(_b));
            }
        });
    }

    internal static Light Shade(float nx, float ny, float nz, float x, float y, Rig rig)
    {
        var rim = 1 - MathF.Abs(nz); rim *= rim;
        var back = MathF.Max(0, nx * rig.MoonX * 0.8f - ny * 0.6f) * (rim * 2.6f + 0.05f);
        var top = MathF.Max(0, -ny * 0.9f + 0.1f) * (0.10f + 0.7f * rim);
        float lx = rig.LampAt.X - x, ly = rig.LampAt.Y - y;
        var far = MathF.Sqrt(lx * lx + ly * ly + 400);
        var lamp = MathF.Max(0, (nx * lx + ny * ly) / far + 0.35f * nz) * 1500 / (far * far + 500);
        return new Light(0.016f, 0.017f, 0.030f) + rig.Moon * back + rig.Signal * top + rig.Lamp * lamp;
    }

    internal static void Blend(float[] px, int o, float cover, float r, float g, float b)
    {
        px[o] = px[o] * (1 - cover) + r * cover;
        px[o + 1] = px[o + 1] * (1 - cover) + g * cover;
        px[o + 2] = px[o + 2] * (1 - cover) + b * cover;
    }
}

/// <summary>Плащ на ветру: сетка ткани со складками, рисуется треугольниками со своим светом на каждой точке.</summary>
public sealed class Cloak
{
    private const int Across = 72, Down = 56, Fine = 2, Bands = 12;
    private readonly (float X, float Y, float Z, float NX, float NY, float NZ)[] _mesh = new (float, float, float, float, float, float)[(Across + 1) * (Down + 1)];
    private float[] _deep = Array.Empty<float>(), _nx = Array.Empty<float>(), _ny = Array.Empty<float>(), _nz = Array.Empty<float>();

    /// <summary>Плечи: высота, половина ширины; длина ткани; половина ширины подола; сила ветра (знак — сторона); рваность края.</summary>
    public float Top { get; init; } = -262;
    public float Shoulder { get; init; } = 42;
    public float Length { get; init; } = 236;
    public float Hem { get; init; } = 86;
    public float Wind { get; init; } = 0.8f;
    public float Torn { get; init; } = 0.05f;
    public Light Cloth { get; init; } = new(0.8f, 0.8f, 1f);
    public Light Lining { get; init; } = new(1f, 0.6f, 1.4f);

    private (float X, float Y, float Z) At(float u, float v, float t)
    {
        var side = u * 2 - 1;                      // −1..1 вокруг спины
        var free = 0.5f + 0.5f * side * MathF.Sign(Wind); // край, который треплет сильнее
        var gust = MathF.Abs(Wind) * (1 + 0.22f * MathF.Sin(t * 0.9f) + 0.12f * MathF.Sin(t * 2.3f + 1));
        v *= 1 + Torn * (MathF.Sin(u * 41) * 0.6f + MathF.Sin(u * 97 + 2) * 0.4f) * v;
        var loose = v * v;
        var angle = side * 1.5f;
        var radius = Shoulder + (Hem - Shoulder) * MathF.Pow(v, 0.8f);
        var top = 1 - 0.30f * MathF.Exp(-v * 14); // у шеи собран
        // Складки расходятся от плеч и медленно ползут по ветру.
        var fold = (4.2f * MathF.Sin(u * 38 + 0.8f * MathF.Sin(v * 3 + t * 0.9f)) + 2.4f * MathF.Sin(u * 71 - v * 2 + 1)) * MathF.Min(1, v * 2.2f) * (0.5f + 0.7f * v);
        var ripple = MathF.Sin(v * 5.6f + side * 1.6f - t * 5.2f) * 15 + MathF.Sin(v * 10.4f - side * 2.7f - t * 8.1f + 2) * 6;
        ripple *= loose * gust * (0.25f + 0.95f * free);
        var x = MathF.Sin(angle) * (radius + fold) * top;
        var z = MathF.Cos(angle) * (radius * 0.62f + fold * 1.5f) + ripple * 1.7f;
        var y = Top + 13 * side * side * (1 - v) + v * Length;
        // Ветер уносит низ вбок и приподнимает.
        var carry = loose * gust * (52 + 118 * free * free);
        x += MathF.Sign(Wind) * (carry + ripple * 0.8f);
        y -= carry * (0.16f + 0.30f * free) + ripple * 0.55f;
        return (x, y, z);
    }

    public void Draw(float[] px, PointF at, float zoom, float t, Rig rig)
    {
        const int row = Across + 1;
        Parallel.For(0, Down + 1, j =>
        {
            for (var i = 0; i <= Across; i++)
            {
                float u = i / (float)Across, v = j / (float)Down;
                var p = At(u, v, t); var a = At(u + 0.004f, v, t); var b = At(u, v + 0.006f, t);
                float ax = a.X - p.X, ay = a.Y - p.Y, az = a.Z - p.Z, bx = b.X - p.X, by = b.Y - p.Y, bz = b.Z - p.Z;
                float nx = ay * bz - az * by, ny = az * bx - ax * bz, nz = ax * by - ay * bx;
                var l = 1 / MathF.Sqrt(nx * nx + ny * ny + nz * nz + 1e-9f);
                _mesh[j * row + i] = (p.X, p.Y, p.Z, nx * l, ny * l, nz * l);
            }
        });
        float left = 1e9f, right = -1e9f, high = 1e9f, low = -1e9f;
        foreach (var p in _mesh) { left = MathF.Min(left, p.X); right = MathF.Max(right, p.X); high = MathF.Min(high, p.Y); low = MathF.Max(low, p.Y); }
        int x0 = Math.Max(0, (int)(at.X + left * zoom) - 1), x1 = Math.Min(World.W, (int)(at.X + right * zoom) + 2);
        int y0 = Math.Max(0, (int)(at.Y + high * zoom) - 1), y1 = Math.Min(World.H, (int)(at.Y + low * zoom) + 2);
        if (x0 >= x1 || y0 >= y1) return;
        int w = (x1 - x0) * Fine, h = (y1 - y0) * Fine;
        if (_deep.Length < w * h) (_deep, _nx, _ny, _nz) = (new float[w * h], new float[w * h], new float[w * h], new float[w * h]);
        Array.Fill(_deep, float.MinValue, 0, w * h);
        Parallel.For(0, Bands, band =>
        {
            int from = h * band / Bands, to = h * (band + 1) / Bands;
            for (var j = 0; j < Down; j++)
                for (var i = 0; i < Across; i++)
                {
                    int p = j * row + i;
                    Triangle(p, p + 1, p + row, from, to); Triangle(p + 1, p + row + 1, p + row, from, to);
                }
        });
        void Triangle(int a, int b, int c, int from, int to)
        {
            var (p, q, r) = (_mesh[a], _mesh[b], _mesh[c]);
            float X(float v) => (at.X + v * zoom - x0) * Fine; float Y(float v) => (at.Y + v * zoom - y0) * Fine;
            float ax = X(p.X), ay = Y(p.Y), bx = X(q.X), by = Y(q.Y), cx = X(r.X), cy = Y(r.Y);
            int top = Math.Max(from, (int)MathF.Ceiling(MathF.Min(ay, MathF.Min(by, cy)))), end = Math.Min(to - 1, (int)MathF.Max(ay, MathF.Max(by, cy)));
            if (top > end) return;
            var area = (bx - ax) * (cy - ay) - (cx - ax) * (by - ay);
            if (MathF.Abs(area) < 1e-4f) return;
            int start = Math.Max(0, (int)MathF.Ceiling(MathF.Min(ax, MathF.Min(bx, cx)))), stop = Math.Min(w - 1, (int)MathF.Max(ax, MathF.Max(bx, cx)));
            for (var y = top; y <= end; y++)
                for (var x = start; x <= stop; x++)
                {
                    var k = ((x - ax) * (cy - ay) - (cx - ax) * (y - ay)) / area;
                    var m = ((bx - ax) * (y - ay) - (x - ax) * (by - ay)) / area;
                    if (k < -0.001f || m < -0.001f || k + m > 1.001f) continue;
                    var n = 1 - k - m;
                    var z = p.Z * n + q.Z * k + r.Z * m;
                    var o = y * w + x;
                    if (z <= _deep[o]) continue;
                    _deep[o] = z;
                    (_nx[o], _ny[o], _nz[o]) = (p.NX * n + q.NX * k + r.NX * m, p.NY * n + q.NY * k + r.NY * m, p.NZ * n + q.NZ * k + r.NZ * m);
                }
        }
        Parallel.For(y0, y1, y =>
        {
            for (var x = x0; x < x1; x++)
            {
                float r = 0, g = 0, b = 0; var hits = 0;
                for (var s = 0; s < Fine * Fine; s++)
                {
                    var o = ((y - y0) * Fine + s / Fine) * w + (x - x0) * Fine + s % Fine;
                    if (_deep[o] == float.MinValue) continue;
                    hits++;
                    var inside = _nz[o] < -0.12f; // видна подкладка; на самом сгибе остаётся сукно, иначе край искрит
                    var k = inside ? -1 : 1;
                    var c = Relief.Shade(_nx[o] * k, _ny[o] * k, MathF.Abs(_nz[o]) < 0.12f ? 0.75f : _nz[o] * k, (x - at.X) / zoom, (y - at.Y) / zoom, rig);
                    var tone = inside ? Lining : Cloth;
                    var hollow = 0.55f + 0.45f * Math.Clamp(_deep[o] / 60 + 0.5f, 0, 1); // в глубине складок темнее
                    r += c.R * tone.R * hollow; g += c.G * tone.G * hollow; b += c.B * tone.B * hollow;
                }
                if (hits > 0) Relief.Blend(px, (y * World.W + x) * 3, hits / (float)(Fine * Fine), r / hits, g / hits, b / hits);
            }
        });
    }
}
