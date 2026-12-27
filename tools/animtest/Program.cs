using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using MiniScreen.Device;
using MiniScreen.Live;

// Опыт из docs/EXPERIMENT-ANIM.md: сравнить «компьютер шлёт кадры» с «экран рисует фон сам».
// Запуск: animtest <папка с anim и cast>. Программу мини-экрана перед этим отключить.
// На карту экрана пишется только обычный файл команды /data/minipc.cmd, остальное в /tmp.
var here = args.Length > 0 ? args[0] : ".";
using var port = new ComPort(ComPort.FindScreen() ?? throw new IOException("Экран не найден"));
var incoming = new List<byte>();
var text = new StringBuilder();
var buffer = new byte[4096];
var self = Process.GetCurrentProcess();
var mode = args.Length > 1 ? args[1] : ""; // demo: только показ, layers: проба аппаратных слоёв
var demo = mode is "demo" or "layers";

void Receive()
{
    var n = port.Read(buffer);
    if (n == 0) return;
    incoming.AddRange(buffer.Take(n));
    text.Append(Encoding.ASCII.GetString(buffer, 0, n));
}
void Request(Command command, byte[] payload)
{
    port.Write(Protocol.Build(command, payload));
    for (var timer = Stopwatch.StartNew(); timer.ElapsedMilliseconds < 8000; Receive())
        while (Protocol.TryParse(incoming) is { } m)
            if (m.Direction == 2 && m.Command == command) return;
    throw new IOException("Экран не отвечает");
}
void Send(string path, byte[] file)
{
    port.Write(Protocol.AbortTransfer);
    Thread.Sleep(200);
    Request(Command.BeginUpload, Protocol.EncodeMap(new[] { (path, file.Length.ToString(CultureInfo.InvariantCulture)) }));
    for (var at = 0; at < file.Length; at += 4095) port.Write(file.AsSpan(at, Math.Min(4095, file.Length - at)).ToArray());
    Thread.Sleep(200);
    Request(Command.EndUpload, Protocol.EncodeMap(new[] { (path, Protocol.Crc32(file).ToString(CultureInfo.InvariantCulture)) }));
    port.Write(Protocol.AbortTransfer);
}
void WaitFor(string mark, int seconds)
{
    for (var timer = Stopwatch.StartNew(); !text.ToString().Contains(mark); Receive())
        if (timer.Elapsed.TotalSeconds > seconds) throw new IOException($"Нет «{mark}»: {text}");
}

// Карточки и цифры, как в обычной теме; where == null — прозрачный фон.
byte[] Layer(Color? background)
{
    using var bitmap = new Bitmap(1024, 600, PixelFormat.Format32bppArgb);
    using (var g = Graphics.FromImage(bitmap))
    {
        g.Clear(background ?? Color.Transparent);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var card = new SolidBrush(Color.FromArgb(110, 0, 0, 0));
        using var title = new Font("Bahnschrift", 26, GraphicsUnit.Pixel);
        using var big = new Font("Bahnschrift", 110, FontStyle.Bold, GraphicsUnit.Pixel);
        using var clock = new Font("Bahnschrift", 150, FontStyle.Bold, GraphicsUnit.Pixel);
        g.DrawString(DateTime.Now.ToString("HH:mm:ss"), clock, Brushes.White, 20, 40);
        var names = new[] { "ПРОЦЕССОР", "ВИДЕОКАРТА", "ПАМЯТЬ" };
        for (var i = 0; i < 3; i++)
        {
            g.FillRectangle(card, 12 + i * 338, 290, 324, 298);
            g.DrawString(names[i], title, Brushes.White, 32 + i * 338, 308);
            g.DrawString($"{(DateTime.Now.Second * (i + 3)) % 100}%", big, Brushes.White, 40 + i * 338, 370);
        }
    }
    var data = bitmap.LockBits(new Rectangle(0, 0, 1024, 600), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
    var bytes = new byte[1024 * 600 * 4];
    Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
    bitmap.UnlockBits(data);
    return bytes;
}

port.Write(Protocol.AbortTransfer);
port.Write(Protocol.Build(Command.Ping));
Thread.Sleep(300);
Send("/tmp/cast", File.ReadAllBytes(Path.Combine(here, "cast")));
var program = mode == "layers" ? "layers" : "anim";
Send("/tmp/" + program, File.ReadAllBytes(Path.Combine(here, program)));
Send("/data/minipc.cmd", Encoding.ASCII.GetBytes("chmod +x /tmp/cast /tmp/" + program + "\np=$(pidof PCMonitorLinux)\n[ -n \"$p\" ] || { echo no program; exit; }\n" +
    "kill -STOP $p\n" + (mode == "layers" ? "/tmp/layers\necho exit $?\nkill -CONT $p\n" : demo ? "/tmp/anim demo\necho exit $?\nkill -CONT $p\n"
        : "/tmp/anim stat 60 > /tmp/stat.log &\n/tmp/cast\nwait\n/tmp/anim run\necho exit $?\nkill -CONT $p\ncat /tmp/stat.log\n") + "#MINIPC-READY\n"));
if (!demo) WaitFor("MINICAST-READY", 15);

if (!demo)
{
// Этап «как сейчас»: компьютер рисует и шлёт кадры 18 раз в секунду.
Console.WriteLine("этап: как сейчас (кадры с компьютера)");
var codec = new FrameCodec();
var frame = new byte[8 + FrameCodec.Size];
"MPCF"u8.CopyTo(frame);
BitConverter.TryWriteBytes(frame.AsSpan(4), FrameCodec.Size);
var cpu0 = self.TotalProcessorTime;
var clock0 = Stopwatch.StartNew();
var sent = 0;
long bytesNow = 0;
while (clock0.Elapsed.TotalSeconds < 62)
{
    codec.Encode(Layer(Color.FromArgb(4, 12, 20)), frame, 8);
    port.Write(frame);
    sent++; bytesNow += frame.Length;
    while (sent / 18.0 > clock0.Elapsed.TotalSeconds) Receive();
    Receive();
}
var nowCpu = (self.TotalProcessorTime - cpu0).TotalSeconds / clock0.Elapsed.TotalSeconds * 100;
port.Write(new byte[] { (byte)'M', (byte)'P', (byte)'C', (byte)'F', 0, 0, 0, 0 });
Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"ПК как сейчас: {sent / clock0.Elapsed.TotalSeconds:0.0} кадров/с, {bytesNow / clock0.Elapsed.TotalSeconds / 1e6:0.00} МБ/с по кабелю, {nowCpu:0}% ядра (без рисования темы с анимациями)"));

}
var printed = 0;
TimeSpan cpu;
var clockNow = new Stopwatch();
// Этап «фон рисует экран»: компьютер шлёт только передний слой раз в секунду.
WaitFor("ANIM-READY", 30);
Console.WriteLine("этап: фон рисует экран");
var message = new byte[8 + 1024 * 600 * 4];
"MPFG"u8.CopyTo(message);
BitConverter.TryWriteBytes(message.AsSpan(4), 1024 * 600 * 4);
void Stats()
{
    var lines = text.ToString().Split('\n');
    for (; printed < lines.Length - 1; printed++)
        if (lines[printed].TrimStart('K').StartsWith("S phase")) Console.WriteLine(lines[printed].TrimStart('K'));
}
cpu = self.TotalProcessorTime;
clockNow.Restart();
var layers = 0;
double transfer = 0;
while (!text.ToString().Contains("ANIM-END") && clockNow.Elapsed.TotalSeconds < 340)
{
    var next = layers + 1.0;
    Layer(null).CopyTo(message, 8);
    var t = clockNow.Elapsed.TotalMilliseconds;
    port.Write(message);
    transfer += clockNow.Elapsed.TotalMilliseconds - t;
    layers++;
    while (clockNow.Elapsed.TotalSeconds < next && !text.ToString().Contains("ANIM-END")) { Receive(); Stats(); }
}
var newCpu = (self.TotalProcessorTime - cpu).TotalSeconds / clockNow.Elapsed.TotalSeconds * 100;
Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"ПК по-новому: слой раз в секунду, передача {transfer / Math.Max(1, layers):0} мс, {message.Length / 1e6:0.0} МБ/с по кабелю, {newCpu:0}% ядра"));
WaitFor("MINIPC-END", 30);
Stats();
Console.WriteLine(text.ToString()[text.ToString().IndexOf("MINIPC-BEGIN", StringComparison.Ordinal)..]);
