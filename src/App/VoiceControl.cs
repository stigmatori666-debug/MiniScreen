using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MiniScreen.Core;
using MiniScreen.Voice;
using NAudio.Wave;

namespace MiniScreen.App;

/// <summary>Как слушать: режим off, key или always, клавиша, слово-обращение и фразы для поиска.</summary>
public sealed record VoiceSetup(string Mode, int Key, string Wake, IReadOnlyList<string> Phrases);

/// <summary>
/// Микрофон и распознавание. Звук никуда не сохраняется и не отправляется. В режиме «по клавише»
/// микрофон открыт, только пока клавиша зажата. Модель (около 45 МБ) скачивается по кнопке в настройках.
/// </summary>
public sealed class VoiceControl : IDisposable
{
    public const string ModelName = "vosk-model-small-ru-0.22";
    private const string ModelUrl = "https://alphacephei.com/vosk/models/" + ModelName + ".zip";

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("msvcrt.dll", CharSet = CharSet.Ansi)] private static extern int _putenv(string pair);

    // Библиотека вычислений внутри Vosk заводит память на каждый поток процессора: на 20 потоках
    // это больше гигабайта. Маленькой модели хватает одного. Задавать до первой загрузки libvosk.
    private static void OneThread()
    {
        foreach (var name in new[] { "OPENBLAS_NUM_THREADS", "OMP_NUM_THREADS" })
        {
            Environment.SetEnvironmentVariable(name, "1");
            _putenv(name + "=1");
        }
    }

    private readonly string _folder;
    private readonly Action<string> _heard;
    private readonly object _lock = new();
    private CancellationTokenSource? _stop;
    private Thread? _thread;
    private SpeechModel? _model;
    private VoiceSetup? _setup;
    private int _downloading;

    /// <summary>Что сейчас происходит, для настроек.</summary>
    public string State { get; private set; } = "";
    /// <summary>Последняя услышанная фраза.</summary>
    public string Last { get; private set; } = "";

    /// <param name="folder">Где лежит модель.</param>
    /// <param name="heard">Услышана команда (без слова-обращения).</param>
    public VoiceControl(string folder, Action<string> heard) => (_folder, _heard) = (folder, heard);

    private string ModelFolder => Path.Combine(_folder, ModelName);
    public bool HasModel => File.Exists(Path.Combine(ModelFolder, "am", "final.mdl"));

    private readonly object _modelLock = new();

    private SpeechModel Model()
    {
        lock (_modelLock)
        {
            OneThread();
            return _model ??= new SpeechModel(ModelFolder);
        }
    }

    /// <summary>Слова секрета с заменами для тех, что распознаватель не знает, и пояснение для настроек.</summary>
    public (string Secret, string Note) Secret(string secret)
    {
        if (!HasModel) return (secret, "");
        try
        {
            var model = Model();
            return Spelling.Expand(secret, model.Knows);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Голос: {e.Message}");
            return (secret, "");
        }
    }

    public void Apply(VoiceSetup setup)
    {
        lock (_lock)
        {
            _setup = setup;
            _stop?.Cancel();
            _thread?.Join(3000);
            (_stop, _thread) = (null, null);
            State = setup.Mode == "off" ? "" : HasModel ? "Запускается" : "Нужно скачать модель распознавания";
            if (setup.Mode == "off" || !HasModel) return;
            _stop = new CancellationTokenSource();
            var token = _stop.Token;
            _thread = new Thread(() => Listen(setup, token)) { IsBackground = true, Name = "voice" };
            _thread.Start();
        }
    }

    private void Listen(VoiceSetup setup, CancellationToken stop)
    {
        try
        {
            Model();
        }
        catch (Exception e)
        {
            // Повреждена модель и т.п.: программа работает дальше без голоса.
            State = "Голос не работает: " + e.Message;
            Console.Error.WriteLine($"Голос: {e}");
            return;
        }
        // Микрофон пропал (вынули наушники, обновили драйвер): не сдаёмся, а пробуем снова.
        while (!stop.IsCancellationRequested)
        {
            try { Hear(setup, stop); }
            catch (Exception e)
            {
                State = "Микрофон не отвечает, пробую снова: " + e.Message;
                Console.Error.WriteLine($"Голос: {e.Message}");
                stop.WaitHandle.WaitOne(3000);
            }
        }
    }

    // Микрофон каждый раз берётся заново: тот, что сейчас выбран в Windows.
    private static WaveInEvent Microphone(BlockingCollection<byte[]> sound)
    {
        var mic = new WaveInEvent { DeviceNumber = -1, WaveFormat = new WaveFormat(Speech.Rate, 16, 1), BufferMilliseconds = 100 };
        mic.DataAvailable += (_, e) => sound.TryAdd(e.Buffer.AsSpan(0, e.BytesRecorded).ToArray());
        try { mic.StartRecording(); }
        catch { mic.Dispose(); throw; }
        return mic;
    }

    private void Hear(VoiceSetup setup, CancellationToken stop)
    {
        using var sound = new BlockingCollection<byte[]>(100);
        var gate = new VoiceGate();
        bool Down() => GetAsyncKeyState(setup.Key) < 0;
        if (setup.Mode == "always")
        {
            var lost = false;
            using var mic = Microphone(sound);
            mic.RecordingStopped += (_, _) => lost = true;
            using var speech = new Speech(_model!, setup.Phrases);
            State = $"Слушаю. Скажите «{setup.Wake}» и команду";
            while (!stop.IsCancellationRequested)
            {
                if (lost) throw new InvalidOperationException("запись остановилась");
                if (!sound.TryTake(out var part, 200) || speech.Feed(part, part.Length) is not { Length: > 0 } phrase) continue;
                if (gate.Hear(phrase, setup.Wake, DateTime.UtcNow) is { Length: > 0 } command) Command(command);
            }
            return;
        }
        State = "Готово: зажмите клавишу и говорите";
        while (!stop.IsCancellationRequested)
        {
            if (!Down()) { stop.WaitHandle.WaitOne(40); continue; }
            while (sound.TryTake(out _)) { }
            // Ход каждого нажатия виден в data/log.txt: открылся ли микрофон, был ли звук, что понято.
            Console.Error.WriteLine("Голос: клавиша зажата");
            var held = System.Diagnostics.Stopwatch.StartNew();
            var peak = 0;
            var words = new List<string>();
            // Микрофон открываем первым: распознаватель готовится не мгновенно, а начало фразы терять нельзя.
            using var mic = Microphone(sound);
            mic.DataAvailable += (_, e) =>
            {
                for (var i = 0; i + 1 < e.BytesRecorded; i += 2) peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(e.Buffer, i)));
            };
            using var speech = new Speech(_model!, setup.Phrases);
            Console.Error.WriteLine($"Голос: микрофон открыт, распознаватель готов за {held.ElapsedMilliseconds} мс");
            while (Down() && !stop.IsCancellationRequested)
                if (sound.TryTake(out var part, 50) && speech.Feed(part, part.Length) is { Length: > 0 } phrase) words.Add(phrase);
            Thread.Sleep(250); // хвост последнего слова
            mic.StopRecording();
            while (sound.TryTake(out var part))
                if (speech.Feed(part, part.Length) is { Length: > 0 } phrase) words.Add(phrase);
            words.Add(speech.Finish());
            var said = string.Join(' ', words).Trim();
            Console.Error.WriteLine($"Голос: держали {held.Elapsed.TotalSeconds:F1} с, громкость {peak * 100 / 32768}%, услышано «{said}»");
            State = "Готово: зажмите клавишу и говорите";
            if (said.Length > 0) Command(said);
        }
    }

    private void Command(string command)
    {
        Last = command;
        _heard(command);
    }

    /// <summary>Скачивает модель в папку данных программы. Зовётся только кнопкой пользователя.</summary>
    public void Download()
    {
        if (HasModel || Interlocked.Exchange(ref _downloading, 1) == 1) return;
        State = "Скачиваю модель (около 45 МБ)…";
        Task.Run(async () =>
        {
            var zip = Path.Combine(_folder, "model.zip");
            try
            {
                Directory.CreateDirectory(_folder);
                using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
                await using (var from = await http.GetStreamAsync(ModelUrl))
                await using (var to = File.Create(zip))
                    await from.CopyToAsync(to);
                if (Directory.Exists(ModelFolder)) Directory.Delete(ModelFolder, true); // остаток прерванной распаковки
                ZipFile.ExtractToDirectory(zip, _folder);
                State = "Модель скачана";
                if (_setup is { } setup) Apply(setup);
            }
            catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or TaskCanceledException or UnauthorizedAccessException)
            {
                State = "Не скачалось: " + e.Message;
            }
            finally
            {
                File.Delete(zip);
                _downloading = 0;
            }
        });
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _stop?.Cancel();
            _thread?.Join(3000);
            _model?.Dispose();
        }
    }
}
