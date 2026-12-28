using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace MiniScreen.Live;

/// <summary>Откуда живой режим берёт кадры. Методы вызываются из одного потока.</summary>
public interface IPicture : IDisposable
{
    /// <returns>false, если нового кадра нет.</returns>
    bool Grab(byte[] output);
}

/// <summary>
/// Поправка средних тонов. Экран показывает их светлее, чем нужно; какая у него гамма,
/// пользователь определяет по таблице (источник "calibrate"). Обычный монитор: 2,2.
/// </summary>
public sealed class ScreenColor
{
    public const double Normal = 2.2;
    private readonly string _file;
    private volatile byte[] _table = Curve(Normal);

    public double Gamma { get; private set; } = Normal;

    public ScreenColor(string file)
    {
        _file = file;
        if (File.Exists(file) && double.TryParse(File.ReadAllText(file), NumberStyles.Float, CultureInfo.InvariantCulture, out var gamma)
            && gamma is >= 0.4 and <= 4) Use(gamma);
    }

    public void Set(double gamma)
    {
        if (gamma is not (>= 0.4 and <= 4)) throw new ArgumentException("Гамма экрана бывает от 0,4 до 4");
        Use(gamma);
        File.WriteAllText(_file, gamma.ToString(CultureInfo.InvariantCulture));
    }

    private void Use(double gamma) { Gamma = gamma; _table = Curve(gamma); }

    public static byte[] Curve(double gamma)
    {
        var table = new byte[256];
        for (var i = 0; i < 256; i++) table[i] = (byte)Math.Round(255 * Math.Pow(i / 255.0, Normal / gamma));
        return table;
    }

    /// <summary>Таблица поправки: что слать экрану вместо каждого из 256 значений цвета.</summary>
    public byte[] Table => _table;

    /// <summary>Та же поправка для цветов фона, который рисует сам экран (байты 1..21 описания).</summary>
    public void Apply(Span<byte> colors)
    {
        if (Gamma == Normal) return;
        for (var i = 0; i < colors.Length; i++) colors[i] = _table[colors[i]];
    }

    public void Apply(byte[] picture)
    {
        if (Gamma == Normal) return;
        var table = _table;
        Parallel.For(0, FrameCodec.Height, y =>
        {
            var row = picture.AsSpan(y * FrameCodec.Width * 4, FrameCodec.Width * 4);
            for (var i = 0; i < row.Length; i += 4) // прозрачность не трогаем
                (row[i], row[i + 1], row[i + 2]) = (table[row[i]], table[row[i + 1]], table[row[i + 2]]);
        });
    }
}

/// <summary>
/// Таблица для глаз: полоски «чёрная, белая» светят ровно вполовину. В каком столбце
/// серый квадрат сливается с полосками, такая у экрана и гамма.
/// </summary>
public sealed class CalibrationPicture : IPicture
{
    public static readonly int[] Grays = { 60, 85, 110, 128, 145, 160, 175, 190 };
    public static double GammaOf(int column) => Math.Log(0.5) / Math.Log(Grays[column - 1] / 255.0);

    private readonly byte[] _picture = new byte[FrameCodec.Width * FrameCodec.Height * 4];

    public CalibrationPicture()
    {
        using var bitmap = new Bitmap(FrameCodec.Width, FrameCodec.Height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(bitmap))
        using (var font = new Font("Arial", 60, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var center = new StringFormat { Alignment = StringAlignment.Center })
        {
            g.Clear(Color.Black);
            for (var y = 0; y < 480; y += 2) g.FillRectangle(Brushes.White, 0, y, FrameCodec.Width, 1);
            for (var i = 0; i < Grays.Length; i++)
            {
                using var gray = new SolidBrush(Color.FromArgb(Grays[i], Grays[i], Grays[i]));
                g.FillRectangle(gray, i * 128 + 24, 160, 80, 160);
                g.DrawString((i + 1).ToString(), font, Brushes.White, new RectangleF(i * 128, 505, 128, 80), center);
            }
        }
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, bitmap.PixelFormat);
        Marshal.Copy(data.Scan0, _picture, 0, _picture.Length);
        bitmap.UnlockBits(data);
    }

    public bool Grab(byte[] output)
    {
        _picture.CopyTo(output, 0);
        System.Threading.Thread.Sleep(100); // картинка не меняется
        return true;
    }

    public void Dispose() { }
}
