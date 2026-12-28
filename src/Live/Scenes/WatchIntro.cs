using System;
using System.Drawing;
using System.Runtime.InteropServices;
using MiniScreen.Live.Watch;

namespace MiniScreen.Live;

public sealed class NightWatchIntro : IScene
{
    public string Id => "nightwatch";
    public string Title => "Ночной страж: заставка";
    public string About => "Сторож на крыше, камера поднимается, в тучах загорается сова и заливает экран светом";
    public bool Farewell => false;
    public bool Intro => true;
    public double Poster => 6.6;
    public Effect Make(string text, SceneFonts fonts, bool hold) => new WatchIntro(new NightWatch()) { Hold = hold };
}

public sealed class NorthWatchIntro : IScene
{
    public string Id => "northwatch";
    public string Title => "Северный дозор: заставка";
    public string About => "Путник с фонарём, камера поднимается к сиянию, звёзды складываются в оленя";
    public bool Farewell => false;
    public bool Intro => true;
    public double Poster => 6.6;
    public Effect Make(string text, SceneFonts fonts, bool hold) => new WatchIntro(new NorthWatch()) { Hold = hold };
}

/// <summary>Герой → камера вверх → сигнал загорается → растёт на весь экран → из света появляется тема.</summary>
public sealed class WatchIntro : Effect
{
    private const double Rise = 2.7, Up = 5.4, Lit = 5.2, Grow = 7.3, Full = 8.7;
    private readonly World _world;
    private readonly int[] _frame = new int[World.W * World.H];

    public WatchIntro(World world) => _world = world;

    public override double Seconds => 10.2;
    public override double LiveFrom => Full - 0.1;

    /// <summary>Как стоит камера и горит сигнал на секунде t.</summary>
    public static Shot At(double t, float side)
    {
        var push = 1.62 + 0.10 * Smooth(0, Rise + 1, t);         // медленный наезд на героя
        var up = Smooth(Rise, Up, t); up = up * up * (3 - 2 * up) * 0.5 + up * 0.5; // мягкий разгон и остановка
        var zoom = push + (1.12 - push) * up;
        // Лампа разгорается с двумя сбоями, потом горит ровно.
        var lit = Smooth(Lit, Lit + 0.25, t) * 0.45 - 0.35 * Bell(t - Lit - 0.38, 0.06) + 0.55 * Smooth(Lit + 0.45, Lit + 1.3, t) + 0.5 * Bell(t - Lit - 1.2, 0.22);
        var grow = Math.Clamp((t - Grow) / (Full - Grow), 0, 1);
        var size = 172 * (1 + 0.05 * Smooth(Lit, Grow, t)) * Math.Exp(2.5 * grow * grow * grow + 0.35 * grow * grow);
        var y = -760 * up;
        return new Shot(side, (float)y, (float)zoom, (float)Math.Max(0, lit + 0.7 * grow), 512, (float)(292 + 8 * Math.Sin(t * 0.6)), (float)size, (float)Smooth(Grow + 0.35, Full, t));
    }

    public override void Draw(byte[] under, byte[] output, double t)
    {
        var show = Smooth(Full, Seconds - 0.15, t);
        if (show >= 1) { under.CopyTo(output, 0); return; }
        _world.Draw(At(Math.Min(t, Full), _world.Side), t + 40, 0);
        _world.Finish(_frame);
        var dark = Smooth(0, 0.7, t);
        var bytes = MemoryMarshal.AsBytes(_frame.AsSpan());
        if (dark >= 1 && show <= 0) { bytes.CopyTo(output); return; }
        // Свет гаснет от краёв к сигналу, тема проступает сквозь него.
        System.Threading.Tasks.Parallel.For(0, World.H, y =>
        {
            for (var x = 0; x < World.W; x++)
            {
                var i = y * World.W + x;
                double dx = (x - 512) / 600.0, dy = (y - 300) / 600.0;
                var k = Smooth(0, 1, show * 1.9 - 0.9 + 0.9 * Math.Sqrt(dx * dx + dy * dy));
                var p = _frame[i];
                for (var c = 0; c < 3; c++)
                    output[i * 4 + c] = (byte)((p >> c * 8 & 255) * dark * (1 - k) + under[i * 4 + c] * k);
                output[i * 4 + 3] = 255;
            }
        });
    }
}
