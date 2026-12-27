using System;
using System.Runtime.Intrinsics;
using System.Threading.Tasks;

namespace MiniScreen.Live;

/// <summary>Вписывает картинку любого размера в кадр экрана, сохраняя пропорции. Поля чёрные.</summary>
public sealed unsafe class Scaler
{
    private readonly int _width, _height, _left, _top;
    private readonly (int Start, int[] Weights)[] _columns, _rows;
    private readonly byte[] _middle; // уже сжато по ширине, ещё не сжато по высоте

    public int SourceWidth { get; }
    public int SourceHeight { get; }

    public Scaler(int sourceWidth, int sourceHeight)
    {
        SourceWidth = sourceWidth;
        SourceHeight = sourceHeight;
        var scale = Math.Min((double)FrameCodec.Width / sourceWidth, (double)FrameCodec.Height / sourceHeight);
        _width = Math.Clamp((int)Math.Round(sourceWidth * scale), 1, FrameCodec.Width);
        _height = Math.Clamp((int)Math.Round(sourceHeight * scale), 1, FrameCodec.Height);
        _left = (FrameCodec.Width - _width) / 2;
        _top = (FrameCodec.Height - _height) / 2;
        _columns = Table(sourceWidth, _width);
        _rows = Table(sourceHeight, _height);
        _middle = new byte[_width * sourceHeight * 4];
    }

    private static (int, int[])[] Table(int from, int to)
    {
        var table = new (int, int[])[to];
        var step = (double)from / to;
        var radius = Math.Max(1, step);
        for (var i = 0; i < to; i++)
        {
            var center = (i + 0.5) * step - 0.5;
            var first = Math.Max(0, (int)Math.Ceiling(center - radius));
            var last = Math.Min(from - 1, (int)Math.Floor(center + radius));
            var raw = new double[last - first + 1];
            double sum = 0;
            for (var k = 0; k < raw.Length; k++) sum += raw[k] = Math.Max(0, 1 - Math.Abs(first + k - center) / radius);
            var weights = new int[raw.Length];
            int total = 0, best = 0;
            for (var k = 0; k < raw.Length; k++)
            {
                total += weights[k] = (int)Math.Round(raw[k] / sum * 256);
                if (weights[k] > weights[best]) best = k;
            }
            weights[best] += 256 - total;
            table[i] = (first, weights);
        }
        return table;
    }

    public void Fit(byte* source, int stride, byte[] output)
    {
        if (output.Length < FrameCodec.Width * FrameCodec.Height * 4) throw new ArgumentException("Неверный размер кадра");
        if ((SourceWidth, SourceHeight) == (FrameCodec.Width, FrameCodec.Height))
        {
            for (var y = 0; y < _height; y++) new Span<byte>(source + (long)y * stride, _width * 4).CopyTo(output.AsSpan(y * _width * 4));
            return;
        }
        Parallel.For(0, SourceHeight, y =>
        {
            var line = source + (long)y * stride;
            fixed (byte* middle = _middle)
            {
                var to = (uint*)(middle + y * _width * 4);
                if (SourceWidth == _width) { new Span<byte>(line, _width * 4).CopyTo(new Span<byte>(to, _width * 4)); return; }
                for (var x = 0; x < _width; x++)
                {
                    var (start, weights) = _columns[x];
                    var from = (uint*)line + start;
                    var sum = Vector128.Create((ushort)128);
                    foreach (var w in weights)
                        sum += Vector128.WidenLower(Vector128.CreateScalarUnsafe(*from++).AsByte()) * (ushort)w;
                    sum = Vector128.ShiftRightLogical(sum, 8);
                    to[x] = Vector128.Narrow(sum, sum).AsUInt32().ToScalar();
                }
            }
        });
        Array.Clear(output);
        Parallel.For(0, _height, y =>
        {
            var (start, weights) = _rows[y];
            fixed (byte* middle = _middle)
            fixed (byte* target = output)
            {
                // Сумма весов 256, поэтому 16 бит хватает без переполнения.
                var to = target + ((_top + y) * FrameCodec.Width + _left) * 4;
                var from = middle + start * _width * 4;
                int count = _width * 4, x = 0;
                for (; x <= count - 16; x += 16)
                {
                    Vector128<ushort> low = Vector128.Create((ushort)128), high = low;
                    var row = from + x;
                    foreach (var w in weights)
                    {
                        var pixels = Vector128.Load(row);
                        low += Vector128.WidenLower(pixels) * (ushort)w;
                        high += Vector128.WidenUpper(pixels) * (ushort)w;
                        row += count;
                    }
                    Vector128.Narrow(Vector128.ShiftRightLogical(low, 8), Vector128.ShiftRightLogical(high, 8)).Store(to + x);
                }
                for (; x < count; x++)
                {
                    var sum = 128;
                    for (var k = 0; k < weights.Length; k++) sum += from[k * count + x] * weights[k];
                    to[x] = (byte)(sum >> 8);
                }
            }
        });
    }
}
