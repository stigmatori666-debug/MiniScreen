using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using MiniScreen.Core;

namespace MiniScreen.Live;

/// <summary>
/// Тема, у которой фон может рисовать сам экран: тогда <see cref="IPicture.Grab"/> отдаёт только
/// передний слой с прозрачностью.
/// </summary>
public interface ILayered : IPicture
{
    /// <summary>Описание фона для экрана (device/layers.h, struct scene); null — кадр целиком, как обычно.</summary>
    byte[]? Backdrop { get; }

    /// <summary>Полоски и графики, которые двигает сам экран (device/items.h).</summary>
    byte[] Items { get; }

    /// <summary>Пламя, вентиляторы и блики, которые рисует сам экран (device/effects.h); null — их нет.</summary>
    ScreenEffects? Effects { get; }

    /// <summary>Как это выглядит целиком, для предпросмотра в окне программы: слой этого не показывает.</summary>
    byte[]? Preview();

    /// <summary>Нужно ли перелистнуть к только что отданному слою. Спрашивать один раз.</summary>
    bool TakeTurn();
}

/// <summary>Передача переднего слоя: только изменившиеся куски, со сжатием повторов. См. device/layers.h.</summary>
public static class Overlay
{
    private const int W = FrameCodec.Width, H = FrameCodec.Height, Band = 40;

    /// <summary>Больше этого сообщение слоя не бывает.</summary>
    public const int Most = W * H * 4 + 4096;

    /// <summary>Пишет куски, которыми picture отличается от sent, и возвращает длину.</summary>
    /// <param name="full">Отдать кадр целиком: на экране ещё нет прошлого.</param>
    public static int Pack(byte[] picture, byte[] sent, bool full, bool turn, byte[] output, int start)
    {
        var now = MemoryMarshal.Cast<byte, uint>(picture.AsSpan(0, W * H * 4));
        var old = MemoryMarshal.Cast<byte, uint>(sent.AsSpan(0, W * H * 4));
        var at = start + 4;
        var count = 0;
        for (var band = 0; band < H; band += Band)
        {
            int left = W, right = -1, top = H, bottom = -1;
            for (var y = band; y < Math.Min(H, band + Band); y++)
            {
                var row = now.Slice(y * W, W);
                var before = old.Slice(y * W, W);
                if (!full && row.SequenceEqual(before)) continue;
                var first = full ? 0 : row.CommonPrefixLength(before);
                var last = W - 1;
                while (!full && row[last] == before[last]) last--;
                (left, right, top, bottom) = (Math.Min(left, first), Math.Max(right, last), Math.Min(top, y), y);
            }
            if (bottom < 0) continue;
            int w = right - left + 1, h = bottom - top + 1;
            Put(output, ref at, left); Put(output, ref at, top); Put(output, ref at, w); Put(output, ref at, h);
            Rle(now, left, top, w, h, output, ref at);
            count++;
        }
        var head = start;
        Put(output, ref head, turn ? 1 : 0);
        Put(output, ref head, count);
        return at - start;
    }

    private static void Put(byte[] output, ref int at, int value)
    {
        output[at++] = (byte)value;
        output[at++] = (byte)(value >> 8);
    }

    private static void Rle(ReadOnlySpan<uint> picture, int left, int top, int w, int h, byte[] output, ref int at)
    {
        var total = w * h;
        uint Pixel(ReadOnlySpan<uint> p, int i) => p[(top + i / w) * W + left + i % w];
        bool Repeats(ReadOnlySpan<uint> p, int i) => i + 2 < total && Pixel(p, i) == Pixel(p, i + 1) && Pixel(p, i) == Pixel(p, i + 2);
        for (var i = 0; i < total;)
        {
            var n = 1;
            if (Repeats(picture, i))
            {
                var value = Pixel(picture, i);
                while (n < 0x7fff && i + n < total && Pixel(picture, i + n) == value) n++;
                Put(output, ref at, n | 0x8000);
                BitConverter.TryWriteBytes(output.AsSpan(at), value);
                at += 4;
            }
            else
            {
                while (n < 0x7fff && i + n < total && !Repeats(picture, i + n)) n++;
                Put(output, ref at, n);
                for (var k = 0; k < n; k++, at += 4) BitConverter.TryWriteBytes(output.AsSpan(at), Pixel(picture, i + k));
            }
            i += n;
        }
    }

    /// <summary>Список для "MPIT". newPoint — в графиках с прошлого раза добавилась точка.</summary>
    public static byte[] Items(IReadOnlyList<ScreenItem> items, bool newPoint)
    {
        var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((ushort)items.Count);
        static ushort Part(float v) => (ushort)Math.Round(float.IsFinite(v) ? Math.Clamp(v, 0, 1) * 10000 : 0);
        foreach (var item in items)
        {
            writer.Write(item.Kind);
            writer.Write(item.Color.B); writer.Write(item.Color.G); writer.Write(item.Color.R);
            writer.Write((ushort)item.Area.X); writer.Write((ushort)item.Area.Y);
            writer.Write((ushort)item.Area.Width); writer.Write((ushort)item.Area.Height);
            if (item.Kind == 0) { writer.Write(Part(item.Values[0])); continue; }
            var points = item.Values.TakeLast(120).ToArray();
            writer.Write((byte)points.Length);
            writer.Write((byte)(newPoint ? 1 : 0));
            foreach (var point in points) writer.Write(Part(point));
        }
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>Подкладывает под слой переход цвета фона — для предпросмотра в окне программы.</summary>
    public static void Under(byte[] layer, byte[] backdrop)
    {
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++)
            {
                var at = (y * W + x) * 4;
                int a = layer[at + 3];
                for (var c = 0; c < 3; c++)
                {
                    var under = backdrop[1 + c] + (backdrop[4 + c] - backdrop[1 + c]) * y / H;
                    layer[at + c] = (byte)((layer[at + c] * a + under * (255 - a)) / 255);
                }
                layer[at + 3] = 255;
            }
    }
}
