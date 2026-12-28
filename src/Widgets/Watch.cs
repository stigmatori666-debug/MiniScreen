using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.CompilerServices;
using MiniScreen.Core;
using MiniScreen.Live.Watch;

namespace MiniScreen.Widgets;

/// <summary>
/// Живой фон тем с дозорным: плащ на ветру, небо, сигнал. От нагрева свет сигнала и фонаря краснеет.
/// Новый герой: мир в src/Live/Scenes/Watch, строка в Worlds и заставка рядом с WatchIntro.
/// </summary>
public sealed class Watch : IWidget, IAnimated
{
    public const string Name = "watch";

    private static readonly Dictionary<string, (string Title, Func<World> Make)> Worlds = new()
    {
        ["night"] = ("Ночной страж", () => new NightWatch()),
        ["north"] = ("Северный дозор", () => new NorthWatch()),
    };

    private sealed class Show
    {
        public World? World;
        public string Kind = "";
        public double Time;
        public float Heat = -1;
        public readonly int[] Pixels = new int[World.W * World.H];
    }

    private static readonly ConditionalWeakTable<WidgetConfig, Show> Shows = new();

    public string Type => Name;
    public string Title => "Дозорный";
    public (int W, int H) DefaultSize => (World.W, World.H);
    public IReadOnlyList<Field> Fields { get; } = new Field[]
    {
        new("world", "Герой", "select", "night", new Choice[] { new("night", "Ночной страж"), new("north", "Северный дозор") }),
        HeatColor.Source, HeatColor.GreenTo, HeatColor.RedFrom,
        new("shade", "Затемнение под цифрами, %", "number", 45),
    };

    public void Draw(Graphics g, WidgetConfig c, Frame frame)
    {
        var show = Shows.GetValue(c, _ => new Show());
        lock (show)
        {
            var kind = c.Str("world", "night");
            if (!Worlds.TryGetValue(kind, out var world)) throw new ArgumentException($"нет героя «{kind}»");
            if (show.World is null || show.Kind != kind) (show.World, show.Kind) = (world.Make(), kind);
            // Показания приходят раз в секунду, а свет меняется плавно.
            var heat = HeatColor.Part(c, frame);
            var step = frame.Time - show.Time;
            show.Heat = show.Heat < 0 || frame.Time <= 0 || step is < 0 or > 5 ? heat : show.Heat + (heat - show.Heat) * (1 - MathF.Exp(-(float)step * 1.6f));
            show.Time = frame.Time;
            show.World.Draw(show.World.Rest, frame.Time + 40, show.Heat);
            show.World.Finish(show.Pixels, (kind == "north" ? 1 : -1, Math.Clamp(c.Num("shade", 45), 0, 90) / 100));
            using var picture = Sprites.FromPixels(show.Pixels, World.W, World.H);
            var state = g.Save();
            g.InterpolationMode = (c.W, c.H) == (World.W, World.H) ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(picture, new Rectangle(c.X, c.Y, c.W, c.H), 0, 0, World.W, World.H, GraphicsUnit.Pixel);
            g.Restore(state);
        }
    }
}
