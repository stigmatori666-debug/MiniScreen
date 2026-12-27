using System;
using System.Threading.Tasks;

namespace MiniScreen.Live;

/// <summary>
/// Сжатие кадра для живой картинки. Должно совпадать с device/cast.c:
/// плоскости Y, U, V (4:2:0), блоки 4x4 по 8 байт (min, max, 16 индексов по 3 бита).
/// Сжимает в 5 раз и распаковывается слабым процессором экрана за единицы миллисекунд.
/// </summary>
public sealed class FrameCodec
{
    public const int Width = 1024, Height = 600;
    private const int LumaSize = Width / 4 * (Height / 4) * 8, ChromaSize = Width / 8 * (Height / 8) * 8;
    public const int Size = LumaSize + 2 * ChromaSize;
    private static readonly int[] Steps = { 0, 37, 73, 110, 146, 183, 219, 255 };

    private readonly byte[] _y = new byte[Width * Height];
    private readonly byte[] _u = new byte[Width * Height / 4], _v = new byte[Width * Height / 4];

    /// <param name="bgra">1024x600, 4 байта на пиксель, без отступов между строками.</param>
    /// <param name="start">С какого байта писать в output.</param>
    public void Encode(byte[] bgra, byte[] output, int start = 0)
    {
        if (bgra.Length < Width * Height * 4 || output.Length < start + Size) throw new ArgumentException("Неверный размер кадра");
        Parallel.For(0, Height / 8, strip =>
        {
            ToYuv(bgra, strip * 8);
            for (var row = strip * 2; row < strip * 2 + 2; row++) PackRow(_y, Width, row, output, start);
            PackRow(_u, Width / 2, strip, output, start + LumaSize);
            PackRow(_v, Width / 2, strip, output, start + LumaSize + ChromaSize);
        });
    }

    private void ToYuv(byte[] p, int top)
    {
        for (var y = top; y < top + 8; y += 2)
            for (var x = 0; x < Width; x += 2)
            {
                int r = 0, g = 0, b = 0;
                for (var k = 0; k < 4; k++)
                {
                    var at = (y + (k >> 1)) * Width + x + (k & 1);
                    int pb = p[at * 4], pg = p[at * 4 + 1], pr = p[at * 4 + 2];
                    _y[at] = (byte)((19595 * pr + 38470 * pg + 7471 * pb + 32768) >> 16);
                    r += pr; g += pg; b += pb;
                }
                var c = y / 2 * (Width / 2) + x / 2;
                _u[c] = Clamp(128 + ((-11059 * r - 21709 * g + 32768 * b) >> 18));
                _v[c] = Clamp(128 + ((32768 * r - 27439 * g - 5329 * b) >> 18));
            }
    }

    private static byte Clamp(int v) => (byte)Math.Clamp(v, 0, 255);

    private static void PackRow(byte[] plane, int width, int row, byte[] output, int start)
    {
        var to = start + row * (width / 4) * 8;
        for (var x = 0; x < width; x += 4, to += 8)
        {
            int min = 255, max = 0;
            for (var r = 0; r < 4; r++)
                for (var c = 0; c < 4; c++)
                {
                    int v = plane[(row * 4 + r) * width + x + c];
                    if (v < min) min = v;
                    if (v > max) max = v;
                }
            ulong bits = 0;
            var range = max - min;
            if (range > 0)
                for (var i = 0; i < 16; i++)
                {
                    int v = plane[(row * 4 + (i >> 2)) * width + x + (i & 3)];
                    bits |= (ulong)(((v - min) * 7 + range / 2) / range) << (3 * i);
                }
            output[to] = (byte)min;
            output[to + 1] = (byte)max;
            for (var i = 0; i < 6; i++) output[to + 2 + i] = (byte)(bits >> (8 * i));
        }
    }

    /// <summary>То же, что делает экран. Нужно для проверки качества без экрана.</summary>
    public static byte[] Decode(byte[] data)
    {
        byte[] y = Unpack(data, 0, Width, Height), u = Unpack(data, LumaSize, Width / 2, Height / 2),
            v = Unpack(data, LumaSize + ChromaSize, Width / 2, Height / 2);
        var result = new byte[Width * Height * 4];
        for (var i = 0; i < Width * Height; i++)
        {
            var c = i / Width / 2 * (Width / 2) + i % Width / 2;
            int cb = u[c] - 128, cr = v[c] - 128;
            result[i * 4] = Clamp(y[i] + ((113 * cb + 32) >> 6));
            result[i * 4 + 1] = Clamp(y[i] - ((22 * cb + 46 * cr + 32) >> 6));
            result[i * 4 + 2] = Clamp(y[i] + ((90 * cr + 32) >> 6));
            result[i * 4 + 3] = 255;
        }
        return result;
    }

    private static byte[] Unpack(byte[] data, int start, int width, int height)
    {
        var plane = new byte[width * height];
        for (var block = 0; block < width / 4 * (height / 4); block++)
        {
            var at = start + block * 8;
            var bits = BitConverter.ToUInt64(data, at) >> 16;
            int min = data[at], range = data[at + 1] - min;
            int left = block % (width / 4) * 4, top = block / (width / 4) * 4;
            for (var i = 0; i < 16; i++)
                plane[(top + (i >> 2)) * width + left + (i & 3)] =
                    (byte)(min + ((range * Steps[(int)(bits >> (3 * i)) & 7] + 128) >> 8));
        }
        return plane;
    }
}
