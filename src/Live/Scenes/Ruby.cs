using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Numerics;
using System.Runtime.Intrinsics;
using System.Threading.Tasks;

namespace MiniScreen.Live;

public sealed class RubyScene : IScene
{
    public string Id => "ruby";
    public string Title => "Рубин";
    public string About => "На чёрном шёлке загорается рубиновое сердце в бриллиантах, под ним ваша надпись";
    public bool Farewell => false;
    public double Poster => 7.35;
    public Effect Make(string text, SceneFonts fonts, bool hold) => new RubyEffect(text, fonts.Serif) { Hold = hold };
}

/// <summary>
/// Огранённый камень в форме сердца. Свет считается по-настоящему: луч входит в камень, ломается,
/// отражается от граней изнутри и выходит к лампам. Поэтому при повороте грани сами вспыхивают.
/// </summary>
public sealed class Gem
{
    private const int Sides = 32; // точек по контуру, делится на 4
    private const float Bend = 1.76f; // преломление рубина

    // Треугольники граней: вершина, два ребра и нормаль; по восемь сразу.
    private readonly Vector256<float>[] _ax, _ay, _az, _ux, _uy, _uz, _vx, _vy, _vz;
    private readonly Vector3[] _normals;

    /// <summary>Контур сердца равными шагами, от выемки по кругу; центр — центр камня.</summary>
    public static Vector2[] Outline(int count, float gap = 0)
    {
        const int fine = 4000;
        var points = Enumerable.Range(0, fine + 1).Select(i => Mask.HeartPoint(i * 2 * Math.PI / fine)).Select(p => new Vector2((float)p.X, (float)p.Y - 0.1f)).ToArray();
        if (gap > 0)
        {   // линия вокруг сердца на расстоянии gap: у выемки соседние куски сходятся, лишнее отбрасываем
            var around = new List<Vector2>();
            for (var i = 0; i < fine; i++)
            {
                var way = points[(i + 1) % fine] - points[(i + fine - 1) % fine];
                if (way.LengthSquared() < 1e-12f) continue;
                var own = points[i] + Vector2.Normalize(new Vector2(way.Y, -way.X)) * gap;
                if (own.X > 0 != i < fine / 2) continue; // заехала на чужую половину
                if (points.Where((_, k) => k % 10 == 0).All(p => Vector2.Distance(p, own) > gap * 0.985f)) around.Add(own);
            }
            around.Add(around[0]);
            points = around.ToArray();
        }
        var along = new float[points.Length];
        for (var i = 1; i < points.Length; i++) along[i] = along[i - 1] + Vector2.Distance(points[i], points[i - 1]);
        var result = new Vector2[count];
        for (int n = 0, i = 1; n < count; n++)
        {
            var want = along[^1] * n / count;
            while (along[i] < want) i++;
            result[n] = Vector2.Lerp(points[i - 1], points[i], (want - along[i - 1]) / Math.Max(1e-9f, along[i] - along[i - 1]));
        }
        return result;
    }

    public Gem()
    {
        var edge = Outline(Sides);
        Vector3 At(int i, float scale, float z) => new(edge[(i + Sides) % Sides] * scale, z);
        Vector3 Table(int j) => At(2 * j, 0.6f, 0.3f);
        Vector3 Crown(int j) => At(2 * j + 1, 0.83f, 0.2f);
        Vector3 Girdle(int i) => At(i, 1, 0.02f);
        Vector3 Low(int j) => At(2 * j, 0.5f, -0.42f);
        Vector3 top = new(0, 0, 0.3f), bottom = new(0, 0.04f, -0.78f);
        var faces = new List<(Vector3 A, Vector3 B, Vector3 C)>();
        for (var j = 0; j < Sides / 2; j++)
        {
            faces.Add((top, Table(j), Table(j + 1)));
            faces.Add((Table(j), Table(j + 1), Crown(j)));
            faces.Add((Table(j), Crown(j - 1), Girdle(2 * j)));
            faces.Add((Table(j), Girdle(2 * j), Crown(j)));
            faces.Add((Crown(j), Girdle(2 * j), Girdle(2 * j + 1)));
            faces.Add((Crown(j), Girdle(2 * j + 1), Girdle(2 * j + 2)));
            faces.Add((Low(j), Girdle(2 * j), Girdle(2 * j + 1)));
            faces.Add((Low(j + 1), Girdle(2 * j + 1), Girdle(2 * j + 2)));
            faces.Add((Low(j), Low(j + 1), Girdle(2 * j + 1)));
            faces.Add((bottom, Low(j), Low(j + 1)));
        }
        _normals = faces.Select(f =>
        {
            var n = Vector3.Normalize(Vector3.Cross(f.B - f.A, f.C - f.A));
            // Наружу: верх смотрит на зрителя, низ от него.
            return (n.Z > 0) == ((f.A.Z + f.B.Z + f.C.Z) / 3 > 0.015f) ? n : -n;
        }).ToArray();
        Vector256<float>[] Pack(Func<(Vector3 A, Vector3 B, Vector3 C), float> part) => faces.Select(part).Chunk(8)
            .Select(c => Vector256.Create(c.Concat(new float[8 - c.Length]).ToArray())).ToArray();
        (_ax, _ay, _az) = (Pack(f => f.A.X), Pack(f => f.A.Y), Pack(f => f.A.Z));
        (_ux, _uy, _uz) = (Pack(f => f.B.X - f.A.X), Pack(f => f.B.Y - f.A.Y), Pack(f => f.B.Z - f.A.Z));
        (_vx, _vy, _vz) = (Pack(f => f.C.X - f.A.X), Pack(f => f.C.Y - f.A.Y), Pack(f => f.C.Z - f.A.Z));
    }

    /// <summary>Ближайшая грань на пути луча, −1 — мимо.</summary>
    private int Hit(Vector3 from, Vector3 way, out float distance)
    {
        distance = float.MaxValue;
        var face = -1;
        Vector256<float> ox = Vector256.Create(from.X), oy = Vector256.Create(from.Y), oz = Vector256.Create(from.Z);
        Vector256<float> dx = Vector256.Create(way.X), dy = Vector256.Create(way.Y), dz = Vector256.Create(way.Z);
        var one = Vector256<float>.One;
        for (var n = 0; n < _ax.Length; n++)
        {
            Vector256<float> px = dy * _vz[n] - dz * _vy[n], py = dz * _vx[n] - dx * _vz[n], pz = dx * _vy[n] - dy * _vx[n];
            var scale = one / (_ux[n] * px + _uy[n] * py + _uz[n] * pz);
            Vector256<float> tx = ox - _ax[n], ty = oy - _ay[n], tz = oz - _az[n];
            var u = (tx * px + ty * py + tz * pz) * scale;
            Vector256<float> qx = ty * _uz[n] - tz * _uy[n], qy = tz * _ux[n] - tx * _uz[n], qz = tx * _uy[n] - ty * _ux[n];
            var v = (dx * qx + dy * qy + dz * qz) * scale;
            var t = (_vx[n] * qx + _vy[n] * qy + _vz[n] * qz) * scale;
            var slack = Vector256.Create(-1e-5f);
            var good = Vector256.GreaterThanOrEqual(u, slack) & Vector256.GreaterThanOrEqual(v, slack) & Vector256.LessThanOrEqual(u + v, one - slack)
                & Vector256.GreaterThan(t, Vector256.Create(1e-4f)) & Vector256.LessThan(t, Vector256.Create(distance));
            var bits = good.ExtractMostSignificantBits();
            while (bits != 0)
            {
                var i = BitOperations.TrailingZeroCount(bits);
                bits &= bits - 1;
                if (t.GetElement(i) < distance) (distance, face) = (t.GetElement(i), n * 8 + i);
            }
        }
        return face;
    }

    /// <summary>Цвет луча от глаза. from и way — в осях камня; lamps отвечает, сколько света приходит с направления.</summary>
    /// <returns>false — луч прошёл мимо камня.</returns>
    public bool Look(Vector3 from, Vector3 way, Func<Vector3, float> lamps, float inner, out Light color)
    {
        color = default;
        var face = Hit(from, way, out var distance);
        if (face < 0) return false;
        var normal = _normals[face];
        if (Vector3.Dot(way, normal) > 0) normal = -normal;
        var at = from + way * distance;
        var gloss = Fresnel(-Vector3.Dot(way, normal), 1 / Bend, out _);
        var white = lamps(Vector3.Reflect(way, normal)) * gloss * 1.25f;
        float red = 0, green = 0, blue = 0, left = 1 - gloss, path = 0;
        way = Refract(way, normal, 1 / Bend);
        for (var bounce = 0; bounce < 4 && left > 0.03f; bounce++)
        {
            face = Hit(at, way, out distance);
            if (face < 0) break;
            normal = -_normals[face];
            if (Vector3.Dot(way, normal) > 0) normal = -normal;
            at += way * distance;
            path += distance;
            var back = Fresnel(-Vector3.Dot(way, normal), Bend, out var passes);
            if (passes)
            {
                var light = lamps(Refract(way, normal, Bend)) * left * (1 - back);
                red += light * MathF.Exp(-0.16f * path); green += light * MathF.Exp(-2.5f * path); blue += light * MathF.Exp(-1.9f * path);
                left *= back;
            }
            way = Vector3.Reflect(way, normal);
        }
        // Что осталось внутри, светится само: рубин и правда горит красным.
        red += left * inner; blue += left * inner * 0.07f; green += left * inner * 0.012f;
        color = new Light(red * 1.15f + white, green * 0.8f + white * 0.94f, blue * 0.85f + white * 0.96f);
        return true;
    }

    private static float Fresnel(float cos, float ratio, out bool passes)
    {
        var sin2 = ratio * ratio * (1 - cos * cos);
        passes = sin2 < 1;
        if (!passes) return 1;
        const float flat = (Bend - 1) * (Bend - 1) / ((Bend + 1) * (Bend + 1));
        var slope = 1 - (ratio > 1 ? MathF.Sqrt(1 - sin2) : cos);
        return flat + (1 - flat) * slope * slope * slope * slope * slope;
    }

    private static Vector3 Refract(Vector3 way, Vector3 normal, float ratio)
    {
        var cos = -Vector3.Dot(way, normal);
        return Vector3.Normalize(way * ratio + normal * (ratio * cos - MathF.Sqrt(MathF.Max(0, 1 - ratio * ratio * (1 - cos * cos)))));
    }
}

/// <summary>Чёрный шёлк, рубиновое сердце в оправе из бриллиантов и белая надпись.</summary>
public sealed class RubyEffect : Effect
{
    private const int W = LightCanvas.W, H = LightCanvas.H, Stones = 52, Probes = 2;
    private const float CX = 512, CY = 232, Size = 158, Eye = 6; // центр, половина ширины камня, расстояние до глаза
    private const double Lit = 2.3, Leave = 9.5, Beat = 1.5;
    private static readonly Light White = new(1f, 0.985f, 0.97f), Red = new(1f, 0.05f, 0.09f);
    private static readonly Lazy<Gem> Stone = new(() => new Gem());
    private static readonly Vector2[] Setting = Gem.Outline(Stones, 0.066f);

    /// <summary>Лампы вокруг камня: направление, резкость (больше — меньше лампа), сила.</summary>
    private static readonly (Vector3 Way, float Sharp, float Power)[] Lamps = MakeLamps();
    private static readonly Vector256<float>[] LampX = Pack(l => l.Way.X), LampY = Pack(l => l.Way.Y), LampZ = Pack(l => l.Way.Z),
        LampSharp = Pack(l => l.Sharp), LampPower = Pack(l => l.Power);

    private readonly Mask? _words;
    private readonly LightCanvas _canvas = new();
    private const int Step = 4, SilkW = W / Step + 2, SilkH = H / Step + 2;
    private readonly float[] _silk = new float[SilkW * SilkH];

    public RubyEffect(string text, FontFamily serif)
    {
        _words = string.IsNullOrWhiteSpace(text) ? null : Mask.Words(text.Trim().ToUpperInvariant(), serif, 74, 860, spacing: 0.16f);
        _ = Stone.Value;
    }

    public override double Seconds => 11;

    private static (Vector3, float, float)[] MakeLamps()
    {
        var random = new Random(8);
        var list = new List<(Vector3, float, float)>
        {
            (Vector3.Normalize(new(-0.5f, -0.75f, 0.55f)), 16, 1.5f), // главная, слева сверху
            (Vector3.Normalize(new(0.95f, -0.2f, 0.25f)), 30, 1.2f),
        };
        for (var i = 0; i < 20; i++)
        {
            var z = 1 - (i + 0.5f) / 10; var a = i * 2.4f;
            var r = MathF.Sqrt(1 - z * z);
            list.Add((new Vector3(r * MathF.Cos(a), r * MathF.Sin(a), z), 40 + 160 * random.NextSingle(), 1.1f + 2.5f * random.NextSingle()));
        }
        return list.ToArray();
    }

    private static Vector256<float>[] Pack(Func<(Vector3 Way, float Sharp, float Power), float> part) => Lamps.Select(part).Chunk(8)
        .Select(c => Vector256.Create(c.Concat(new float[8 - c.Length]).ToArray())).ToArray();

    private static float Shine(Vector3 way)
    {
        var sum = Vector256<float>.Zero;
        Vector256<float> x = Vector256.Create(way.X), y = Vector256.Create(way.Y), z = Vector256.Create(way.Z), one = Vector256<float>.One;
        for (var n = 0; n < LampX.Length; n++)
        {   // ровный свет с мягким краем
            var off = (one - x * LampX[n] - y * LampY[n] - z * LampZ[n]) * LampSharp[n];
            sum += LampPower[n] * Vector256.Max(Vector256<float>.Zero, Vector256.Min(one, (Vector256.Create(1.6f) - off) * Vector256.Create(1 / 0.6f)));
        }
        return 0.04f + Vector256.Sum(sum);
    }

    private static double Pulse(double t)
    {
        if (t < Lit + 0.6) return 0;
        var p = (t - Lit - 0.6) % Beat;
        return Bell(p - 0.12, 0.07) + 0.5 * Bell(p - 0.42, 0.08);
    }

    /// <summary>Когда зажигается камень оправы: огни бегут от выемки по обеим сторонам к острию.</summary>
    private static double Wake(int i) => 0.55 + 1.5 * Math.Min(i, Stones - i) / (Stones / 2.0);

    public override void Draw(byte[] under, byte[] output, double t)
    {
        var night = Smooth(0, 0.9, t) * Smooth(Seconds, Seconds - 0.8, t);
        var gone = Smooth(Leave, Leave + 0.7, t);
        var lit = Smooth(Lit - 0.5, Lit + 0.6, t) * (1 - gone);
        var pulse = Pulse(t) * (1 - gone);
        Silk(t);
        var glow = (0.3 * lit + 0.18 * pulse) * night;
        _canvas.Load(under, new Light(1, 1, 1) * (1 - night));
        Parallel.For(0, H, y =>
        {
            for (int x = 0, at = y * W * 3; x < W; x++, at += 3)
            {
                int ix = x / Step, iy = y / Step, s = iy * SilkW + ix;
                float fx = x % Step / (float)Step, fy = y % Step / (float)Step;
                var v = (_silk[s] * (1 - fx) + _silk[s + 1] * fx) * (1 - fy) + (_silk[s + SilkW] * (1 - fx) + _silk[s + SilkW + 1] * fx) * fy;
                float dx = (x - CX) / 330, dy = (y - CY) / 250;
                var near = 1 / (1 + 2.2f * (dx * dx + dy * dy));
                var shade = 1 - 0.75f * MathF.Exp(-(dx * dx * 4.2f + (dy - 0.12f) * (dy - 0.12f) * 4.2f)) * (float)night; // тень под камнем
                var silk = v * shade * (float)night;
                var warm = (float)glow * near * near * (0.12f + 2.6f * v); // отсвет рубина на складках
                _canvas.Px[at] += silk + warm; _canvas.Px[at + 1] += silk * 0.97f + warm * 0.03f; _canvas.Px[at + 2] += silk + warm * 0.07f;
            }
        });

        // Камень покачивается, свет в гранях бежит.
        var yaw = (float)(0.42 * Math.Sin((t - Lit) * 0.95 - 0.5)); var pitch = (float)(0.13 * Math.Sin(t * 0.7 + 1) - 0.05);
        var turn = Matrix4x4.CreateRotationX(pitch) * Matrix4x4.CreateRotationY(yaw);
        Matrix4x4.Invert(turn, out var undo);
        var size = Size * (float)(0.985 + 0.028 * pulse);
        var shown = Smooth(Lit - 0.9, Lit - 0.1, t) * (1 - Smooth(Leave + 0.2, Leave + 0.9, t));
        if (shown > 0) DrawStone(turn, undo, size, (float)shown, (float)lit, (float)(0.42 + 0.6 * pulse + 1.5 * Bell(t - Lit - 0.25, 0.2)));
        DrawSetting(turn, size, t, gone);
        if (_words is { } words) DrawWords(words, t, 1 - Smooth(Leave - 0.1, Leave + 0.6, t));
        _canvas.Save(output);
    }

    /// <summary>Складки шёлка: высота из плавных волн, блеск там, где складка повёрнута к свету.</summary>
    private void Silk(double time)
    {
        var t = (float)time * 0.22f;
        Parallel.For(0, SilkH, iy =>
        {
            float Fold(float x, float y)
            {
                var u = x * 0.62f + y * 1.05f + 0.34f * MathF.Sin(y * 2.3f - x * 0.9f + t) + 0.16f * MathF.Sin(x * 3.1f + y * 1.4f - t * 1.4f);
                return MathF.Sin(u * 3.4f + 1.1f * MathF.Sin(x * 1.3f - t)) + 0.42f * MathF.Sin(u * 7.7f + 1.7f * MathF.Sin(x * 1.9f + t));
            }
            for (var ix = 0; ix < SilkW; ix++)
            {
                float x = ix * Step / 300f, y = iy * Step / 300f;
                var here = Fold(x, y);
                float gx = (Fold(x + 0.01f, y) - here) * 100 * 0.3f, gy = (Fold(x, y + 0.01f) - here) * 100 * 0.3f;
                var facing = (1 + gx * 0.45f + gy * 0.75f) / (MathF.Sqrt(1 + gx * gx + gy * gy) * 1.33f);
                facing = MathF.Max(0, facing);
                var f2 = facing * facing; var f8 = f2 * f2 * f2 * f2;
                _silk[iy * SilkW + ix] = 0.004f + 0.022f * f2 + 0.15f * f8 * f8;
            }
        });
    }

    private void DrawStone(Matrix4x4 turn, Matrix4x4 undo, float size, float shown, float lit, float inner)
    {
        var gem = Stone.Value;
        var eye = Vector3.Transform(new Vector3(0, 0, Eye), undo);
        float Lamp(Vector3 way) => Shine(Vector3.TransformNormal(way, turn));
        // Пока свет не зажжён, видны только тусклые грани.
        var power = 0.10f + 0.90f * lit;
        int x0 = (int)(CX - size * 1.12f), x1 = (int)(CX + size * 1.12f), y0 = (int)(CY - size * 1.0f), y1 = (int)(CY + size * 1.14f);
        Parallel.For(y0, y1 + 1, y =>
        {
            for (var x = x0; x <= x1; x++)
            {
                float r = 0, g = 0, b = 0, cover = 0;
                for (var s = 0; s < Probes; s++)
                {
                    // Две точки на пиксель наискосок, в шахматном порядке: рёбра граней ровные.
                    var side = (x + y) % 2 == 0 ? 1 : -1;
                    var sx = x + (s - 0.5f) * 0.5f; var sy = y + (s - 0.5f) * 0.5f * side;
                    var way = Vector3.Normalize(new Vector3((sx - CX) / size, (sy - CY) / size, -Eye));
                    if (!gem.Look(eye, Vector3.TransformNormal(way, undo), Lamp, inner * lit, out var c)) continue;
                    // Каждая проба ограничена: одна яркая искра не должна мерцать на весь пиксель.
                    r += Math.Min(c.R, 2.4f); g += Math.Min(c.G, 2.4f); b += Math.Min(c.B, 2.4f); cover++;
                }
                if (cover == 0) continue;
                var over = cover / Probes * shown;
                var k = power * shown / Probes;
                var at = (y * W + x) * 3;
                _canvas.Px[at] = _canvas.Px[at] * (1 - over) + r * k;
                _canvas.Px[at + 1] = _canvas.Px[at + 1] * (1 - over) + g * k;
                _canvas.Px[at + 2] = _canvas.Px[at + 2] * (1 - over) + b * k;
            }
        });
    }

    private static Vector2 Place(Vector3 point, Matrix4x4 turn, float size)
    {
        var p = Vector3.Transform(point, turn);
        return new Vector2(CX, CY) + new Vector2(p.X, p.Y) * size * Eye / (Eye - p.Z);
    }

    /// <summary>Оправа: круглые бриллианты по контуру, каждый сверкает по-своему.</summary>
    private void DrawSetting(Matrix4x4 turn, float size, double t, double gone)
    {
        var tilt = Vector3.TransformNormal(Vector3.UnitZ, turn);
        for (var i = 0; i < Stones; i++)
        {
            var wake = Wake(i);
            var on = Smooth(wake, wake + 0.16, t) * (1 - Smooth(Leave + 0.25 + 0.55 * (1 - Math.Min(i, Stones - i) / (Stones / 2.0)), Leave + 0.5 + 0.55 * (1 - Math.Min(i, Stones - i) / (Stones / 2.0)), t));
            if (on <= 0) continue;
            var p = Place(new Vector3(Setting[i], 0.03f), turn, size);
            var radius = size * 0.056f;
            var fire = Diamond(p, radius, i, tilt, on, t);
            var flash = Bell(t - wake - 0.08, 0.07) * 1.3;
            _canvas.Dot(p.X, p.Y, radius * 1.1, White * ((0.05 + flash * 0.7) * on));
            var star = Math.Max(flash, fire);
            if (star > 0.05) Star(p.X - radius * 0.2, p.Y - radius * 0.25, 9 + 30 * star, star * on);
        }
    }

    /// <returns>Сила вспышки этого бриллианта сейчас.</returns>
    private double Diamond(Vector2 p, float radius, int number, Vector3 tilt, double on, double t)
    {
        var seed = number * 2.399f;
        int x0 = (int)(p.X - radius - 1), x1 = (int)(p.X + radius + 2), y0 = (int)(p.Y - radius - 1), y1 = (int)(p.Y + radius + 2);
        var phase = tilt.X * 16 + tilt.Y * 13 + (float)t * 0.7f;
        for (var y = y0; y <= y1; y++)
            for (var x = x0; x <= x1; x++)
            {
                float all = 0, face = 0;
                for (var s = 0; s < 4; s++) Facet(x + (s % 2 - 0.5f) / 2, y + (s / 2 - 0.5f) / 2, ref all, ref face);
                if (all <= 0) continue;
                var cover = all / 4 * (float)on;
                var bright = face / all;
                var at = (y * W + x) * 3;
                _canvas.Px[at] = _canvas.Px[at] * (1 - cover) + bright * cover;
                _canvas.Px[at + 1] = _canvas.Px[at + 1] * (1 - cover) + bright * 0.985f * cover;
                _canvas.Px[at + 2] = _canvas.Px[at + 2] * (1 - cover) + bright * 1.02f * cover;
            }
        void Facet(float x, float y, ref float all, ref float face)
        {
            float dx = (x - p.X) / radius, dy = (y - p.Y) / radius, r = MathF.Sqrt(dx * dx + dy * dy);
            if (r > 1) return;
            // Площадка в середине и восемь граней вокруг: у каждой своя яркость.
            var part = (int)MathF.Floor((MathF.Atan2(dy, dx) + seed) / (MathF.PI / 4));
            var facet = r < 0.45f ? 0.78f + 0.24f * MathF.Sin(phase * 0.6f + seed) - 0.25f * (dx + dy)
                : 0.62f + 0.36f * MathF.Sin(part * 2.6f + seed * 3 + phase);
            all++;
            face += (0.16f + 0.95f * facet * facet) * (1 - 0.5f * MathF.Max(0, r - 0.8f) / 0.2f);
        }
        return Math.Pow(Math.Max(0, Math.Sin(phase * 0.8 + seed * 5)), 60) * 0.9;
    }

    /// <summary>Искра с четырьмя тонкими лучами.</summary>
    private void Star(double cx, double cy, double reach, double power)
    {
        for (var d = (int)-reach; d <= reach; d++)
        {
            var v = Math.Pow(1 - Math.Abs(d) / (reach + 1), 2.6) * power;
            _canvas.Dot(cx + d, cy, 0.7, White * (v * 0.5));
            _canvas.Dot(cx, cy + d, 0.7, White * (v * 0.5));
        }
        _canvas.Dot(cx, cy, 2.2, White * power);
    }

    private void DrawWords(Mask words, double t, double fade)
    {
        const double y = 502;
        if (t < Lit + 0.9 || fade <= 0) return;
        double left = CX - words.W / 2.0, top = y - words.H / 2.0;
        var sweep = (t - Lit - 1.2) / 1.5; // блик проходит вслед за надписью, потом ещё раз
        var again = (t - Lit - 4.3) / 1.5;
        Parallel.For(Math.Max(0, (int)top), Math.Min(H, (int)top + words.H), py =>
        {
            for (var px = Math.Max(0, (int)left); px < Math.Min(W, (int)left + words.W); px++)
            {
                if (!words.Read(px - left + 0.5, py - top + 0.5, out var ink, out var near, out var far)) continue;
                var across = (px - left) / words.W;
                var open = Smooth(across * 1.3, across * 1.3 + 0.55, t - Lit - 0.9) * fade;
                if (open <= 0) continue;
                var slant = across - (py - y) * 0.0006;
                var gleam = Bell(slant - sweep, 0.045) + Bell(slant - again, 0.045);
                // Буквы белые, книзу чуть темнее, как полированная платина.
                var body = 0.95 - 0.28 * Smooth(y - 20, y + 26, py);
                var light = White * (ink * (body + 0.9 * gleam) * open) + White * (near * 0.35 * gleam * open) + Red * (far * 0.34 * open);
                var over = (float)(ink * open);
                var at = (py * W + px) * 3;
                _canvas.Px[at] = _canvas.Px[at] * (1 - over) + light.R;
                _canvas.Px[at + 1] = _canvas.Px[at + 1] * (1 - over) + light.G;
                _canvas.Px[at + 2] = _canvas.Px[at + 2] * (1 - over) + light.B;
            }
        });
        // Тонкая красная линия расходится от середины.
        var half = 210 * Smooth(Lit + 1.6, Lit + 3, t) * fade;
        if (half < 1) return;
        for (var x = -half; x <= half; x++) _canvas.Dot(CX + x, 556, 0.8, Red * (0.75 * (1 - Math.Abs(x) / (half + 1))));
    }
}
