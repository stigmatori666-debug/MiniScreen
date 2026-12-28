using System;

namespace MiniScreen.Core;

/// <summary>
/// Горячий воздух: расчёт течения на грубой сетке. Воздух поднимается от железа, закручивается
/// и обтекает препятствия (цифры температуры). Верх открыт, бока и дно закрыты.
/// </summary>
public sealed class HotAir
{
    public const int W = 256, H = 68;

    private float[] _u = new float[W * H], _v = new float[W * H];
    private float[] _nu = new float[W * H], _nv = new float[W * H], _ns = new float[W * H], _nh = new float[W * H];
    private readonly float[] _p = new float[W * H], _div = new float[W * H], _curl = new float[W * H];

    /// <summary>Густота дыма.</summary>
    public float[] Smoke { get; private set; } = new float[W * H];

    /// <summary>Густота, умноженная на температуру: так цвет переносится вместе с дымом.</summary>
    public float[] Heat { get; private set; } = new float[W * H];

    /// <summary>Клетки, через которые воздух не проходит.</summary>
    public readonly bool[] Solid = new bool[W * H];

    public void CopyFrom(HotAir other)
    {
        foreach (var (from, to) in new[] { (other._u, _u), (other._v, _v), (other._p, _p), (other.Smoke, Smoke), (other.Heat, Heat) })
            from.CopyTo(to, 0);
        other.Solid.CopyTo(Solid, 0);
    }

    public (float X, float Y) Speed(int x, int y) => (_u[y * W + x], _v[y * W + x]);

    /// <summary>Подмешивает дым с температурой degrees и толкает воздух в клетке.</summary>
    public void Add(int x, int y, float amount, float degrees, float side, float lift)
    {
        var i = y * W + x;
        Smoke[i] += amount;
        Heat[i] += amount * degrees;
        _u[i] += side;
        _v[i] -= lift;
    }

    public void Step(float dt)
    {
        Forces(dt);
        Project(18);
        Advect(dt);
    }

    private void Forces(float dt)
    {
        var (u, v, curl, smoke, heat) = (_u, _v, _curl, Smoke, Heat);
        for (var y = 1; y < H - 1; y++)
            for (int i = y * W + 1, end = y * W + W - 1; i < end; i++)
                curl[i] = (v[i + 1] - v[i - 1] - u[i + W] + u[i - W]) * 0.5f;
        for (var y = 2; y < H - 2; y++)
            for (int i = y * W + 2, end = y * W + W - 2; i < end; i++)
            {
                // Подкручиваем вихри, которые грубая сетка иначе гасит.
                var gx = MathF.Abs(curl[i + 1]) - MathF.Abs(curl[i - 1]);
                var gy = MathF.Abs(curl[i + W]) - MathF.Abs(curl[i - W]);
                var k = 7 * dt * curl[i] / (MathF.Sqrt(gx * gx + gy * gy) + 1e-3f);
                u[i] += gy * k;
                v[i] -= gx * k;
                var s = smoke[i];
                if (s > 0.002f) v[i] -= dt * (55 + 2.6f * MathF.Max(0, heat[i] / s - 35)) * MathF.Min(1.5f, s);
            }
        for (var i = 0; i < Solid.Length; i++) if (Solid[i]) u[i] = v[i] = 0;
    }

    /// <summary>Делает течение несжимаемым.</summary>
    private void Project(int rounds)
    {
        var (u, v, p, div, solid) = (_u, _v, _p, _div, Solid);
        for (var y = 1; y < H - 1; y++)
            for (int i = y * W + 1, end = y * W + W - 1; i < end; i++)
                div[i] = (u[i + 1] - u[i - 1] + v[i + W] - v[i - W]) * 0.5f;
        for (var n = 0; n < rounds; n++)
            for (var y = 1; y < H - 1; y++)
                for (var x = 1 + ((y + n) & 1); x < W - 1; x += 2)
                {
                    var i = y * W + x;
                    if (solid[i]) continue;
                    var c = p[i];
                    var sum = (solid[i - 1] || x == 1 ? c : p[i - 1]) + (solid[i + 1] || x == W - 2 ? c : p[i + 1])
                            + (solid[i - W] ? c : p[i - W]) + (solid[i + W] || y == H - 2 ? c : p[i + W]);
                    p[i] = c + 1.6f * ((sum - div[i]) * 0.25f - c);
                }
        for (var y = 1; y < H - 1; y++)
            for (int i = y * W + 1, end = y * W + W - 1; i < end; i++)
            {
                if (solid[i]) continue;
                u[i] -= (p[solid[i + 1] ? i : i + 1] - p[solid[i - 1] ? i : i - 1]) * 0.5f;
                v[i] -= (p[solid[i + W] ? i : i + W] - p[solid[i - W] ? i : i - W]) * 0.5f;
            }
    }

    /// <summary>Переносит всё по течению; дым понемногу рассеивается.</summary>
    private void Advect(float dt)
    {
        var (u, v, smoke, heat) = (_u, _v, Smoke, Heat);
        var (nu, nv, ns, nh) = (_nu, _nv, _ns, _nh);
        float slow = MathF.Exp(-0.35f * dt), fade = MathF.Exp(-0.5f * dt);
        for (var y = 1; y < H - 1; y++)
            for (var x = 1; x < W - 1; x++)
            {
                var i = y * W + x;
                if (Solid[i]) { nu[i] = nv[i] = ns[i] = nh[i] = 0; continue; }
                var px = Math.Clamp(x - dt * u[i], 0, W - 1.01f);
                var py = Math.Clamp(y - dt * v[i], 0, H - 1.01f);
                int x0 = (int)px, y0 = (int)py, a = y0 * W + x0, b = a + W;
                float fx = px - x0, fy = py - y0;
                float k0 = (1 - fx) * (1 - fy), k1 = fx * (1 - fy), k2 = (1 - fx) * fy, k3 = fx * fy;
                nu[i] = (u[a] * k0 + u[a + 1] * k1 + u[b] * k2 + u[b + 1] * k3) * slow;
                nv[i] = (v[a] * k0 + v[a + 1] * k1 + v[b] * k2 + v[b + 1] * k3) * slow;
                ns[i] = (smoke[a] * k0 + smoke[a + 1] * k1 + smoke[b] * k2 + smoke[b + 1] * k3) * fade;
                nh[i] = (heat[a] * k0 + heat[a + 1] * k1 + heat[b] * k2 + heat[b + 1] * k3) * fade;
            }
        (_nu, _nv, _ns, _nh) = (u, v, smoke, heat);
        (_u, _v, Smoke, Heat) = (nu, nv, ns, nh);
    }
}
