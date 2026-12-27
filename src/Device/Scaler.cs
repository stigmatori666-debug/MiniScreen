using System;
using System.Threading.Tasks;

namespace MiniScreen.Device;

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
        Parallel.For(0, SourceHeight, y =>
        {
            fixed (byte* middle = _middle)
            {
                var to = middle + y * _width * 4;
                for (var x = 0; x < _width; x++, to += 4)
                {
                    var (start, weights) = _columns[x];
                    var from = source + (long)y * stride + start * 4;
                    int b = 128, g = 128, r = 128;
                    foreach (var w in weights) { b += from[0] * w; g += from[1] * w; r += from[2] * w; from += 4; }
                    to[0] = (byte)(b >> 8); to[1] = (byte)(g >> 8); to[2] = (byte)(r >> 8);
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
                var to = target + ((_top + y) * FrameCodec.Width + _left) * 4;
                for (var x = 0; x < _width; x++, to += 4)
                {
                    var from = middle + (start * _width + x) * 4;
                    int b = 128, g = 128, r = 128;
                    foreach (var w in weights) { b += from[0] * w; g += from[1] * w; r += from[2] * w; from += _width * 4; }
                    to[0] = (byte)(b >> 8); to[1] = (byte)(g >> 8); to[2] = (byte)(r >> 8);
                }
            }
        });
    }
}
