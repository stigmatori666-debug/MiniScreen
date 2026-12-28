using System;
using System.IO;
using System.Text.Json;
using MiniScreen.Core;

namespace MiniScreen.App;

/// <summary>Настройки самой программы, отдельно от тем и кода: data/settings.json.</summary>
public sealed class Settings
{
    /// <summary>При запуске не открывать окно в браузере, только значок в трее.</summary>
    public bool StartInTray { get; set; }

    /// <summary>Подключать экран самой и переподключать после обрыва.</summary>
    public bool AutoConnect { get; set; } = true;

    /// <summary>Менять темы по кругу каждые столько секунд; 0 — не менять.</summary>
    public int CarouselSeconds { get; set; }

    /// <summary>Темы, которые в карусель не входят (новые входят сами).</summary>
    public System.Collections.Generic.List<string> CarouselSkip { get; set; } = new();
    /// <summary>Темы, убранные из перебора и из «Оформления». Файлы тем остаются; вернуть: убрать из этого списка.</summary>
    public System.Collections.Generic.List<string> HiddenThemes { get; set; } = new();

    /// <summary>Предел кадров живой картинки; 0 — авто.</summary>
    public int LiveFps { get; set; }

    /// <summary>Темы рисует компьютер: переключаются без чёрной паузы.</summary>
    public bool PcThemes { get; set; } = true;

    /// <summary>Перелистывать темы вбок при смене (когда их рисует компьютер).</summary>
    public bool Slide { get; set; } = true;

    /// <summary>Живой фон и плавные цифры (когда темы рисует компьютер); в игре по GameFrames.</summary>
    public bool Animate { get; set; } = true;
    /// <summary>Пламя, вентиляторы и блики рисует сам мини-экран. false — по-старому, полными кадрами с компьютера.</summary>
    public bool ScreenEffects { get; set; } = true;

    /// <summary>Кадров в секунду у анимированных тем, пока идёт игра: 15 — экономно, 30 — полностью, 0 — стоят.</summary>
    public int GameFrames { get; set; } = 15;

    /// <summary>Игра сама включает игровой экран с заставкой и итогами.</summary>
    public bool GameMode { get; set; } = true;

    /// <summary>Пока Claude занят или ждёт ответа, на экране «Экран Claude» (вне игры).</summary>
    public bool ClaudeAuto { get; set; } = true;

    /// <summary>Пока Steam качает игру, на экране «Загрузка игры» (вне игры).</summary>
    public bool SteamAuto { get; set; } = true;

    /// <summary>Как стоит экран: 0 — лежит, 180 — вверх ногами, 90 и 270 — боком (тогда макеты «стоя»).</summary>
    public int Rotation { get; set; }

    /// <summary>Город для погоды; пусто — погоду не запрашиваем.</summary>
    public string City { get; set; } = "";

    /// <summary>Тревога на экране: с какой температуры; 0 — выключена.</summary>
    public int CpuAlert { get; set; } = 90;
    public int GpuAlert { get; set; } = 85;

    public System.Collections.Generic.List<Scene> Scenes { get; set; } = new();

    /// <summary>Обычная яркость: к ней возвращаемся после сцены.</summary>
    public int Brightness { get; set; } = 30;

    /// <summary>Пульт с телефона по домашней сети.</summary>
    public bool Remote { get; set; }
    /// <summary>Телефоны, привязанные к пульту по коду.</summary>
    public System.Collections.Generic.List<Phone> Phones { get; set; } = new();

    /// <summary>Мини-экран работает вторым монитором.</summary>
    public bool SecondScreen { get; set; }

    /// <summary>Какую тему рисовать.</summary>
    public string ThemeShown { get; set; } = "main";

    /// <summary>Когда сторож перезапускал программу в последний раз.</summary>
    public DateTime LastRestart { get; set; }

    /// <summary>Клавиши нампада: имя клавиши → что сделать (next, light, theme:имя).</summary>
    public bool KeysOn { get; set; }
    public System.Collections.Generic.Dictionary<string, string> Keys { get; set; } = new();

    /// <summary>Голос: off, key (пока зажата клавиша), always.</summary>
    public string VoiceMode { get; set; } = "off";
    public string VoiceKey { get; set; } = "RightCtrl";
    /// <summary>Слово-обращение для режима «постоянно».</summary>
    public string WakeWord { get; set; } = "экран";

    /// <summary>Секретное слово и что по нему показать; задаются только у пользователя, не в коде.</summary>
    public string SecretWord { get; set; } = "";
    public string SecretText { get; set; } = "";
    /// <summary>Часть названия телевизора в Windows: команды «на телевизор» и «на монитор».</summary>
    public string TvName { get; set; } = "SONY";
    /// <summary>Телевизор Sony в сети: общий ключ (вписывает пользователь), найденные адрес и модель, вход HDMI с компьютером (0 — не менять).</summary>
    public string TvKey { get; set; } = "";
    public string TvHost { get; set; } = "";
    public string TvModel { get; set; } = "";
    public int TvHdmi { get; set; }
    /// <summary>Откуда переключились на телевизор: туда же возвращаем экран и звук.</summary>
    public string MainMonitor { get; set; } = "";
    public string MainSound { get; set; } = "";
    public string MainSoundId { get; set; } = "";

    /// <summary>Что можно открыть голосом: строки «название = путь или ссылка».</summary>
    public string VoicePrograms { get; set; } = "";
    /// <summary>Какая сценка идёт по секретному слову.</summary>
    public string SecretScene { get; set; } = "hearts";

    /// <summary>Какая прощальная анимация идёт при выключении компьютера; пусто — экран просто гаснет.</summary>
    public string Farewell { get; set; } = "vortex";

    private string _path = "";
    private readonly object _lock = new();

    public static Settings Load(string root)
    {
        var path = Path.Combine(root, "data", "settings.json");
        // Файл испорчен (сбой при выключении): берём копию прошлого сохранения, settings.json.bak.
        var settings = Read(path);
        if (settings is null && Read(path + ".bak") is { } spare)
        {
            settings = spare;
            Console.Error.WriteLine("Настройки восстановлены из копии");
            try { File.Copy(path + ".bak", path, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"Настройки: {e.Message}"); }
        }
        settings ??= new Settings();
        settings._path = path;
        return settings;
    }

    private static Settings? Read(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Engine.Json) : null;
        }
        catch (Exception e) when (e is JsonException or IOException) { Console.Error.WriteLine($"Настройки не прочитались: {e.Message}"); return null; }
    }

    public void Save()
    {
        lock (_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(this, Engine.Json));
            if (File.Exists(_path)) File.Replace(_path + ".tmp", _path, _path + ".bak");
            else File.Move(_path + ".tmp", _path);
        }
    }
}
