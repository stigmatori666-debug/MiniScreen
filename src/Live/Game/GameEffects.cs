using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using MiniScreen.Core;
using MiniScreen.Widgets;

namespace MiniScreen.Live;

/// <summary>
/// Заставка и итоги: фон с обложкой медленно плывёт, поверх всплывают готовые слои с надписями.
/// Всё рисуется один раз, в кадре только копирование и смешивание точек.
/// </summary>
public abstract class GameEffect : Effect
{
    private const int W = FrameCodec.Width, H = FrameCodec.Height, Wide = W + 96, Tall = H + 40;

    private readonly record struct Layer(int[] Pixels, int X, int Y, int Width, int Height, double From);

    private readonly string _hero;
    private readonly int _shade;
    private byte[]? _back;
    private readonly List<Layer> _layers = new();

    protected GameEffect(string hero, int shade) => (_hero, _shade) = (hero, shade);

    protected abstract void Build();

    /// <summary>Добавляет слой, который всплывает с секунды from.</summary>
    protected void Add(double from, Rectangle area, Action<Graphics> draw)
    {
        using var bitmap = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(-area.X, -area.Y);
            draw(g);
        }
        _layers.Add(new Layer(Art.Pixels(bitmap, PixelFormat.Format32bppPArgb), area.X, area.Y, area.Width, area.Height, from));
    }

    private void Prepare()
    {
        using var picture = GameArt.Cover(_hero, Wide, Tall);
        using (var g = Graphics.FromImage(picture))
        {
            using var dark = new SolidBrush(Color.FromArgb(_shade, 5, 4, 12));
            g.FillRectangle(dark, 0, 0, Wide, Tall);
            var bottom = new Rectangle(0, Tall / 3, Wide, Tall - Tall / 3);
            using var fade = new LinearGradientBrush(bottom, Color.FromArgb(0, 5, 4, 12), Color.FromArgb(225, 5, 4, 12), 90f);
            g.FillRectangle(fade, bottom.X, bottom.Y + 1, bottom.Width, bottom.Height - 1);
        }
        _back = new byte[Wide * Tall * 4];
        var bits = picture.LockBits(new Rectangle(0, 0, Wide, Tall), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(bits.Scan0, _back, 0, _back.Length);
        picture.UnlockBits(bits);
        Build();
    }

    public override void Draw(byte[] under, byte[] output, double t)
    {
        if (_back is null) Prepare();
        var move = Smooth(0, Seconds, t);
        int dx = (int)Math.Round(move * (Wide - W)), dy = (int)Math.Round((1 - move) * (Tall - H));
        for (var y = 0; y < H; y++) Buffer.BlockCopy(_back!, ((y + dy) * Wide + dx) * 4, output, y * W * 4, W * 4);
        foreach (var layer in _layers)
        {
            var shown = Smooth(layer.From, layer.From + 0.6, t);
            if (shown > 0) Blend(output, layer, (int)(shown * 256), (int)Math.Round((1 - shown) * 36));
        }
        // Начинаем с темы и к ней же возвращаемся мягким переходом.
        var mix = (int)(256 * Math.Max(1 - Smooth(0, 0.6, t), Smooth(Seconds - 0.9, Seconds, t)));
        if (mix > 0)
            for (var i = 0; i < output.Length; i++) output[i] = (byte)(output[i] + ((under[i] - output[i]) * mix >> 8));
    }

    private static void Blend(byte[] output, Layer layer, int opacity, int lower)
    {
        for (var y = Math.Max(0, -(layer.Y + lower)); y < layer.Height && y + layer.Y + lower < H; y++)
        {
            var to = ((y + layer.Y + lower) * W + layer.X) * 4;
            for (var x = 0; x < layer.Width; x++, to += 4)
            {
                var p = layer.Pixels[y * layer.Width + x];
                var a = (p >> 24 & 255) * opacity >> 8;
                if (a == 0 || layer.X + x >= W) continue;
                var keep = 255 - a;
                output[to] = (byte)Math.Min(255, output[to] * keep / 255 + ((p & 255) * opacity >> 8));
                output[to + 1] = (byte)Math.Min(255, output[to + 1] * keep / 255 + ((p >> 8 & 255) * opacity >> 8));
                output[to + 2] = (byte)Math.Min(255, output[to + 2] * keep / 255 + ((p >> 16 & 255) * opacity >> 8));
            }
        }
    }

    /// <summary>Крупное число с подписью на тёмной плитке.</summary>
    protected static void Tile(Graphics g, Rectangle r, string value, string label, Color color)
    {
        Paint.Card(g, r, Color.FromArgb(185, 20, 15, 38));
        var middle = r.X + r.Width / 2f;
        GameArt.Words(g, value, r.Height * 0.54f, middle, r.Y + r.Height * 0.62f, color, "Bold", 0.5f, r.Width - 24);
        GameArt.Words(g, label, 24, middle, r.Bottom - 18, GameArt.Dim, "Medium", 0.5f, r.Width - 16);
    }
}

/// <summary>Заставка при запуске игры: обложка, название и чем кончился прошлый раз.</summary>
public sealed class GameIntro : GameEffect
{
    private readonly GameInfo _game;
    private readonly GameStats? _last;

    public GameIntro(GameInfo game, GameStats? last) : base(game.Hero, 20) => (_game, _last) = (game, last);

    public override double Seconds => 7;

    protected override void Build()
    {
        Add(0.5, new Rectangle(48, 130, 928, 220), g => GameArt.Title(g, _game.Title, _game.Logo, new RectangleF(56, 140, 780, 200)));
        Add(1.3, new Rectangle(48, 356, 928, 40), g => GameArt.Words(g, _last is null ? "Первый запуск: соберу статистику" : "В прошлый раз",
            30, 58, 386, GameArt.Accent));
        if (_last is not { } last) return;
        var tiles = new (string Value, string Label)[]
        {
            ($"{last.Average}", "средний FPS"), ($"{last.Low}", "минимум FPS"),
            ($"{last.PeakGpu}°", "пик видеокарты"), ($"{last.PeakCpu}°", "пик процессора"),
        };
        for (var i = 0; i < tiles.Length; i++)
        {
            var (tile, at) = (tiles[i], new Rectangle(56 + i * 232, 404, 216, 156));
            Add(1.6 + i * 0.25, at, g => Tile(g, at, tile.Value, tile.Label, Color.White));
        }
    }
}

/// <summary>Итоги после выхода из игры.</summary>
public sealed class GameSummary : GameEffect
{
    private readonly GameInfo _game;
    private readonly GameStats _stats;
    private readonly GameStats? _before;
    private readonly float[] _fps;

    public GameSummary(GameInfo game, GameStats stats, GameStats? before, float[] fps) : base(game.Hero, 165) =>
        (_game, _stats, _before, _fps) = (game, stats, before, fps);

    public override double Seconds => 12;

    protected override void Build()
    {
        Add(0.4, new Rectangle(40, 20, 944, 110), g => GameArt.Title(g, _game.Title, _game.Logo, new RectangleF(48, 28, 600, 92)));
        Add(0.4, new Rectangle(660, 60, 320, 50), g => GameArt.Words(g, "Итоги", 42, 976, 102, GameArt.Accent, "Bold", 1));
        var tiles = new (string Value, string Label, Color Color)[]
        {
            ($"{_stats.Average}", "средний FPS", Color.White), ($"{_stats.Low}", "минимум FPS", Color.White),
            ($"{_stats.PeakGpu}°", $"видеокарта, загрузка {_stats.GpuLoad}%", Heat(_stats.PeakGpu)),
            ($"{_stats.PeakCpu}°", $"процессор, загрузка {_stats.CpuLoad}%", Heat(_stats.PeakCpu)),
        };
        for (var i = 0; i < tiles.Length; i++)
        {
            var (tile, at) = (tiles[i], new Rectangle(40 + i * 240, 148, 224, 170));
            Add(0.8 + i * 0.25, at, g => Tile(g, at, tile.Value, tile.Label, tile.Color));
        }
        var graph = new Rectangle(40, 340, 944, 232);
        Add(2.2, graph, g => Graph(g, graph));
    }

    private static Color Heat(int t) => t >= 80 ? Color.FromArgb(255, 110, 110) : t > 65 ? Color.FromArgb(255, 209, 80) : Color.FromArgb(120, 235, 160);

    private void Graph(Graphics g, Rectangle r)
    {
        Paint.Card(g, r, Color.FromArgb(185, 20, 15, 38));
        GameArt.Words(g, "Кадры за всю игру", 24, r.X + 20, r.Y + 36, GameArt.Dim, "Medium");
        if (_before is { } before)
        {
            var more = _stats.Average - before.Average;
            var text = more > 0 ? $"на {more} FPS быстрее прошлого раза" : more < 0 ? $"на {-more} FPS медленнее прошлого раза" : "так же, как в прошлый раз";
            GameArt.Words(g, text, 24, r.Right - 20, r.Y + 36, more < 0 ? Color.FromArgb(255, 209, 80) : Color.FromArgb(120, 235, 160), align: 1);
        }
        if (_fps.Length < 2) return;
        var columns = Math.Min(_fps.Length, 220);
        var values = Enumerable.Range(0, columns).Select(i =>
            _fps.Skip(i * _fps.Length / columns).Take(Math.Max(1, (i + 1) * _fps.Length / columns - i * _fps.Length / columns)).Average()).ToArray();
        var top = values.Max() * 1.1f;
        var area = new RectangleF(r.X + 20, r.Y + 56, r.Width - 40, r.Height - 74);
        var points = values.Select((v, i) => new PointF(area.X + area.Width * i / (columns - 1), area.Bottom - area.Height * v / top)).ToArray();
        using var fill = new SolidBrush(Color.FromArgb(60, GameArt.Accent));
        g.FillPolygon(fill, points.Append(new PointF(area.Right, area.Bottom)).Append(new PointF(area.X, area.Bottom)).ToArray());
        using var line = new Pen(GameArt.Accent, 3) { LineJoin = LineJoin.Round };
        g.DrawLines(line, points);
        var average = area.Bottom - area.Height * _stats.Average / top;
        using var dash = new Pen(Color.FromArgb(150, 255, 255, 255), 2) { DashStyle = DashStyle.Dash };
        g.DrawLine(dash, area.X, average, area.Right, average);
    }
}
