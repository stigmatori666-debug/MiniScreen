// Связь с экраном напрямую, без программы (сначала нажмите в ней «Отключить экран»).
// Запускать из PowerShell: Git Bash портит пути вида /data/...
//   devfile <файл> <путь на экране>   записать файл и сверить контрольную сумму
//   devfile --run <сценарий.sh>       выполнить команды внутри экрана и напечатать ответ
//   devfile --list                    что записывалось на экран, с контрольными суммами
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using MiniScreen.Device;

const string CommandFile = "/data/minipc.cmd", LastLine = "#MINIPC-READY";
if (args.Length == 0 || (args[0] != "--list" && args.Length < 2)) { Console.WriteLine("Нужны параметры, см. начало Program.cs"); return 1; }
var run = args[0] == "--run";
var path = run ? CommandFile : args[0] == "--list" ? "" : args[1];
if (path.Length > 0 && !path.StartsWith('/') || path.Contains(':')) { Console.WriteLine($"Путь на экране должен начинаться с /, а пришёл {path}"); return 1; }

using var port = new ComPort(ComPort.FindScreen() ?? throw new IOException("Экран не найден"));
var incoming = new List<byte>();
port.Write(Protocol.AbortTransfer);
Thread.Sleep(1000);
if (args[0] == "--list")
{
    foreach (var (name, sum) in Written()) Console.WriteLine($"{sum,10}  {name}");
    return 0;
}

var file = File.ReadAllBytes(run ? args[1] : args[0]);
if (run) file = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(file).Replace("\r", "").Replace(LastLine, "").TrimEnd() + $"\n{LastLine}\n");
Request(Command.BeginUpload, Protocol.EncodeMap(new[] { (path, file.Length.ToString(CultureInfo.InvariantCulture)) }));
for (var at = 0; at < file.Length; at += 4095) port.Write(file.AsSpan(at, Math.Min(4095, file.Length - at)).ToArray());
Thread.Sleep(1000);
var crc = Protocol.Crc32(file).ToString(CultureInfo.InvariantCulture);
Request(Command.EndUpload, Protocol.EncodeMap(new[] { (path, crc) }));
port.Write(Protocol.AbortTransfer); // без этого экран пропускает следующий файл
if (!run)
{
    Thread.Sleep(1000);
    var ok = Written().GetValueOrDefault(path) == crc; // экран отвечает «принято» даже на испорченный файл
    Console.WriteLine(ok ? $"Записано и сверено: {path}, {file.Length} байт. Не отключайте кабель минуту" : "Контрольная сумма не совпала");
    return ok ? 0 : 1;
}

var buffer = new byte[65536];
for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < 20000;)
{
    var count = port.Read(buffer);
    incoming.AddRange(buffer.Take(count));
    // Конец ищем только в хвосте: разбор всего ответа на каждом куске не успевает за портом, и он теряет данные.
    var tail = Math.Min(incoming.Count, count + 32);
    if (!Encoding.ASCII.GetString(incoming.GetRange(incoming.Count - tail, tail).ToArray()).Contains("MINIPC-END")) continue;
    var text = Encoding.UTF8.GetString(incoming.ToArray());
    int from = text.IndexOf("MINIPC-BEGIN"), to = text.IndexOf("MINIPC-END");
    if (from < 0 || to < from) continue;
    Console.WriteLine(text[(from + 12)..to].Trim());
    return 0;
}
Console.WriteLine("Помощник на экране не ответил");
return 4;

Dictionary<string, string> Written() => Protocol.DecodeMap(Request(Command.ListThemes, null).Payload);

Message Request(Command command, byte[]? payload)
{
    port.Write(Protocol.Build(command, payload));
    var chunk = new byte[4096];
    for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < 8000;)
    {
        while (Protocol.TryParse(incoming) is { } message)
            if (message.Direction == 2 && message.Command == command) return message;
        incoming.AddRange(chunk.Take(port.Read(chunk)));
    }
    throw new IOException("Экран не отвечает");
}
