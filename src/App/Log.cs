using System;
using System.IO;
using System.Text;

namespace MiniScreen.App;

/// <summary>Ошибки в data/log.txt: у программы в трее нет чёрного окна. Повторы подряд не пишутся.</summary>
public sealed class Log : TextWriter
{
    private const long Limit = 512 * 1024;
    private readonly string _path;
    private readonly TextWriter _console;
    private readonly object _lock = new();
    private string _last = "";

    public Log(string root, TextWriter console)
    {
        _path = Path.Combine(root, "data", "log.txt");
        _console = console;
    }

    public override Encoding Encoding => Encoding.UTF8;

    public override void WriteLine(string? value)
    {
        lock (_lock)
        {
            _console.WriteLine(value);
            if (value is null || value == _last) return;
            _last = value;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                // Старый журнал хранится один: папка не растёт.
                if (File.Exists(_path) && new FileInfo(_path).Length > Limit) File.Move(_path, _path + ".old", true);
                File.AppendAllText(_path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {value}{Environment.NewLine}");
            }
            catch (IOException) { /* журнал не должен ронять программу */ }
            catch (UnauthorizedAccessException) { }
        }
    }
}
