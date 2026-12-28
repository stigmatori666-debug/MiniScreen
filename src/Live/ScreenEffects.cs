using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace MiniScreen.Live;

/// <summary>
/// То, что экран рисует сам вместо компьютера: пламя с искрами, вентиляторы, блики на полосках.
/// Сообщение "MPFX" разбирает device/effects.h, меняете здесь — меняйте и там.
/// Новый такой элемент: метод здесь, его рисование в effects.h и <see cref="Core.IOnScreen"/> у элемента.
/// </summary>
public sealed class ScreenEffects
{
    public const int Fans = 4, Sheens = 8, MostSide = 640;

    public sealed record Spark(float X, float Period, float Start, float Size, float Wind);
    private sealed record Flame(float Part, Color Color, Color Hot, Color Ember, Rectangle Area, IReadOnlyList<Spark> Sparks);
    private sealed record Sheen(Rectangle Area, int Filled);

    /// <summary>Готовый слой вентилятора. Version растёт с каждой новой картинкой: по ней видно, что пересылать.</summary>
    public sealed record Sprite(int Side, byte[] Packed, int Version);
    private sealed record FanPlace(Point Center, float Speed, Sprite[] Layers);

    private Flame? _flame;
    private readonly List<Sheen> _sheens = new();
    private readonly List<FanPlace> _fans = new();

    public void AddFlame(float part, Color color, Color hot, Color ember, Rectangle area, IReadOnlyList<Spark> sparks) =>
        _flame = new Flame(part, color, hot, ember, area, sparks);

    public void AddSheen(Rectangle area, int filled)
    {
        if (_sheens.Count < Sheens && area.X >= 0 && area.Y >= 0 && area.Right <= FrameCodec.Width && area.Bottom <= FrameCodec.Height)
            _sheens.Add(new Sheen(area, Math.Clamp(filled, 0, area.Width)));
    }

    /// <param name="layers">Свет под, лопасти, всё сверху и бегущие огни.</param>
    public bool AddFan(Point center, float speed, Bitmap[] layers)
    {
        if (_fans.Count >= Fans || layers.Any(l => l.Width != l.Height || l.Width > MostSide)) return false;
        _fans.Add(new FanPlace(center, speed, layers.Select(Packed).ToArray()));
        return true;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Bitmap, Sprite> Done = new();
    private static int _version;

    private static Sprite Packed(Bitmap bitmap)
    {
        lock (Done)
        {
            if (Done.TryGetValue(bitmap, out var ready)) return ready;
            var side = bitmap.Width;
            var pixels = new int[side * side];
            var data = bitmap.LockBits(new Rectangle(0, 0, side, side), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try { Marshal.Copy(data.Scan0, pixels, 0, pixels.Length); }
            finally { bitmap.UnlockBits(data); }
            var sprite = new Sprite(side, Pack(pixels), ++_version);
            Done.Add(bitmap, sprite);
            return sprite;
        }
    }

    /// <summary>Сжатие повторов, как у переднего слоя (Overlay).</summary>
    private static byte[] Pack(int[] pixels)
    {
        var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        for (var i = 0; i < pixels.Length;)
        {
            var n = 1;
            if (Repeats(pixels, i))
            {
                while (n < 0x7fff && i + n < pixels.Length && pixels[i + n] == pixels[i]) n++;
                writer.Write((ushort)(n | 0x8000));
                writer.Write(pixels[i]);
            }
            else
            {
                while (n < 0x7fff && i + n < pixels.Length && !Repeats(pixels, i + n)) n++;
                writer.Write((ushort)n);
                writer.Write(MemoryMarshal.AsBytes(pixels.AsSpan(i, n)));
            }
            i += n;
        }
        writer.Flush();
        return stream.ToArray();

        static bool Repeats(int[] p, int i) => i + 2 < p.Length && p[i] == p[i + 1] && p[i] == p[i + 2];
    }

    /// <summary>Что лежит на экране: какие картинки вентиляторов уже переданы.</summary>
    public sealed class Sent
    {
        internal readonly int[] Versions = new int[Fans * 4];
        internal byte[] Head = Array.Empty<byte>();

        public void Forget() { Array.Clear(Versions); Head = Array.Empty<byte>(); }
    }

    /// <summary>Сообщение "MPFX" без первых восьми байт или null, если на экране уже всё такое.</summary>
    /// <param name="effects">null — выключить всё на экране.</param>
    /// <param name="color">Поправка цвета экрана: таблица на 256 значений.</param>
    public static byte[]? Message(ScreenEffects? effects, Sent sent, byte[] color)
    {
        effects ??= new ScreenEffects();
        var head = effects.Head(color);
        var changed = !head.AsSpan().SequenceEqual(sent.Head);
        for (var i = 0; i < effects._fans.Count; i++)
            for (var k = 0; k < 4; k++)
                changed |= sent.Versions[i * 4 + k] != effects._fans[i].Layers[k].Version;
        if (!changed) return null;
        sent.Head = head;

        var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var flame = effects._flame;
        writer.Write((byte)(flame is null ? 0 : 1));
        writer.Write((byte)(flame?.Sparks.Count ?? 0));
        writer.Write((byte)effects._sheens.Count);
        writer.Write((byte)effects._fans.Count);
        writer.Write(flame?.Part ?? 0f);
        foreach (var c in new[] { flame?.Color ?? Color.Black, flame?.Hot ?? Color.Black, flame?.Ember ?? Color.Black })
        {
            writer.Write(color[c.B]); writer.Write(color[c.G]); writer.Write(color[c.R]);
        }
        var area = flame?.Area ?? Rectangle.Empty;
        writer.Write((short)area.X); writer.Write((short)area.Y); writer.Write((short)area.Width); writer.Write((short)area.Height);
        foreach (var s in flame?.Sparks ?? Array.Empty<Spark>())
        {
            writer.Write(s.X); writer.Write(s.Period); writer.Write(s.Start); writer.Write(s.Size); writer.Write(s.Wind);
        }
        foreach (var s in effects._sheens)
        {
            writer.Write((ushort)s.Area.X); writer.Write((ushort)s.Area.Y);
            writer.Write((ushort)s.Area.Width); writer.Write((ushort)s.Area.Height);
            writer.Write((ushort)s.Filled);
        }
        for (var i = 0; i < effects._fans.Count; i++)
        {
            var fan = effects._fans[i];
            var fresh = Enumerable.Range(0, 4).Where(k => sent.Versions[i * 4 + k] != fan.Layers[k].Version).ToArray();
            writer.Write((short)fan.Center.X); writer.Write((short)fan.Center.Y);
            writer.Write(fan.Speed);
            writer.Write((byte)fresh.Length);
            foreach (var k in fresh)
            {
                var sprite = fan.Layers[k];
                var packed = color.Length == 256 && color[128] != 128 ? Tinted(sprite, color) : sprite.Packed;
                writer.Write((byte)k);
                writer.Write((ushort)sprite.Side);
                writer.Write(packed.Length);
                writer.Write(packed);
                sent.Versions[i * 4 + k] = sprite.Version;
            }
        }
        writer.Flush();
        return stream.ToArray();
    }

    // Всё, кроме картинок: чтобы понять, изменилось ли что-нибудь.
    private byte[] Head(byte[] color)
    {
        var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(color[128]);
        if (_flame is { } f)
        {
            writer.Write(f.Part); writer.Write(f.Color.ToArgb()); writer.Write(f.Hot.ToArgb()); writer.Write(f.Ember.ToArgb());
            writer.Write(f.Area.X); writer.Write(f.Area.Y); writer.Write(f.Area.Width); writer.Write(f.Area.Height);
        }
        writer.Write(_sheens.Count);
        foreach (var s in _sheens) { writer.Write(s.Area.X); writer.Write(s.Area.Y); writer.Write(s.Area.Width); writer.Write(s.Area.Height); writer.Write(s.Filled); }
        writer.Write(_fans.Count);
        foreach (var fan in _fans) { writer.Write(fan.Center.X); writer.Write(fan.Center.Y); writer.Write(fan.Speed); }
        writer.Flush();
        return stream.ToArray();
    }

    // Поправка цвета для картинки: распаковываем не нужно, правим цвета внутри сжатой записи.
    private static byte[] Tinted(Sprite sprite, byte[] color)
    {
        var packed = (byte[])sprite.Packed.Clone();
        for (var at = 0; at < packed.Length;)
        {
            var n = packed[at] | packed[at + 1] << 8;
            at += 2;
            var count = (n & 0x8000) != 0 ? 1 : n & 0x7fff;
            for (var i = 0; i < count; i++, at += 4)
                (packed[at], packed[at + 1], packed[at + 2]) = (color[packed[at]], color[packed[at + 1]], color[packed[at + 2]]);
        }
        return packed;
    }
}
