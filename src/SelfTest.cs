using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using MiniScreen.Core;
using MiniScreen.Device;
using MiniScreen.Live;

namespace MiniScreen;

/// <summary>Проверки без внешних пакетов: dotnet run -- --selftest. Экран не трогают.</summary>
public static class SelfTest
{
    public static int Run(string root)
    {
        var failed = 0;
        void Check(string name, Func<bool> test)
        {
            bool ok;
            try { ok = test(); }
            catch (Exception e) { ok = false; Console.WriteLine($"     {e.Message}"); }
            Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {name}");
            if (!ok) failed++;
        }

        using var engine = new Engine(root, poll: false);

        Check("незнакомое секретное слово заменяется похожими из словаря", () =>
        {
            var dictionary = new[] { "любовь", "любви", "монитор" };
            var (secret, note) = Voice.Spelling.Expand("любва", dictionary.Contains);
            return secret == "любва,любви,любовь" && note.Contains("любовь")
                   && Voice.Spelling.Expand("монитор", dictionary.Contains) == ("монитор", "");
        });
        Check("CRC32 совпадает с тем, что шлёт PC Monitor", () => Protocol.Crc32("28"u8) == 0x84ABFE10);
        Check("сообщение собирается и разбирается", () =>
        {
            var bytes = Protocol.Build(Command.Brightness, "28"u8.ToArray()).ToList();
            var message = Protocol.TryParse(bytes);
            return message is { Command: Command.Brightness } && message.Payload.Length == 2 && bytes.Count == 0;
        });
        Check("половина сообщения не разбирается", () =>
            Protocol.TryParse(Protocol.Build(Command.Data, new byte[50]).Take(60).ToList()) is null);
        Check("повреждённое сообщение отбрасывается", () =>
        {
            var bytes = Protocol.Build(Command.Data, new byte[] { 1, 2, 3 });
            bytes[^1] ^= 1;
            return Protocol.TryParse(bytes.ToList()) is null;
        });
        Check("словарь строк туда и обратно", () =>
            Protocol.DecodeMap(Protocol.EncodeMap(new[] { ("ключ", "48℃") }))["ключ"] == "48℃");

        var layout = engine.Layouts.Get(LayoutStore.Main);
        Check("основная тема не пустая", () => layout.Widgets.Count > 0);
        Check("все темы собираются, все элементы известны", () => engine.Layouts.All.All(l =>
            l.Layout.Widgets.All(w => engine.Widgets.ContainsKey(w.Type)) &&
            ScreenTheme.Build(engine, l.Layout, LayoutStore.ScreenName(l.Id), new byte[] { 1 }).Length > 1000));
        Check("«железо»: горячее краснее холодного, все показатели подписываются", () =>
        {
            var hardware = engine.Layouts.Get("hardware");
            double Red(float degrees)
            {
                var data = new Dictionary<string, object> { ["cpu.temp"] = degrees, ["gpu.temp"] = degrees, ["gpu.fan"] = 50f };
                using var picture = engine.Render(new Layout { Widgets = new() { new WidgetConfig { Type = "hardware", W = 1024, H = 600 } } }, true, data, 1);
                var p = picture.GetPixel(700, 268); // белая кромка видеокарты
                return p.R - (p.G + p.B) / 2.0;
            }
            return hardware.Widgets.Any(w => w.Type == "metric") && Red(85) > 100 && Red(35) < 0 &&
                DataCatalog.Items.All(i => Widgets.Metric.Text(i.Key, new Dictionary<string, object>()).Length > 0);
        });
        Check("автосмена: программа важнее часов, ночь через полночь", () =>
        {
            var themes = new List<(string, Layout)>
            {
                (LayoutStore.Main, new Layout()),
                ("night", new Layout { Auto = new AutoRule { From = "23:00", To = "07:00" } }),
                ("game", new Layout { Auto = new AutoRule { App = "game.exe" } }),
            };
            string? Pick(int hour, bool game) => AutoSwitch.Pick(themes, TimeSpan.FromHours(hour), _ => game);
            return Pick(2, false) == "night" && Pick(12, false) == LayoutStore.Main && Pick(2, true) == "game"
                   && AutoSwitch.Pick(themes.Take(1).ToList(), default, _ => true) is null;
        });
        Check("сцены: программа важнее часов, ночь через полночь", () =>
        {
            var scenes = new List<Scene> { new() { Name = "n", From = "23:00", To = "08:00" }, new() { Name = "g", App = "game.exe" } };
            string? At(int hour, bool game) => AutoSwitch.Current(scenes, TimeSpan.FromHours(hour), _ => game)?.Name;
            return At(2, false) == "n" && At(12, false) is null && At(2, true) == "g";
        });
        Check("каждый элемент рисуется с настройками по умолчанию", () => engine.Widgets.Values.All(w =>
        {
            var config = new WidgetConfig { Type = w.Type, W = w.DefaultSize.W, H = w.DefaultSize.H };
            using var bitmap = new System.Drawing.Bitmap(1024, 600);
            using var g = System.Drawing.Graphics.FromImage(bitmap);
            w.Draw(g, config, new Frame(new Dictionary<string, object>(), root));
            return true;
        }));
        Check("неподходящий макет отклоняется", () =>
        {
            try { Engine.Validate(new Layout { Widgets = { new WidgetConfig { W = 0 } } }); return false; }
            catch (ArgumentException) { return true; }
        });
        Check("файл темы собирается", () =>
        {
            var file = ScreenTheme.Build(engine, layout, "MiniPC", new byte[] { 1, 2, 3 });
            return Encoding.ASCII.GetString(file, 0, 10) == "Author:SYK" && file.Length > 1000;
        });
        Check("после полосок и колец нет поля вложения", () =>
            engine.Widgets.Values.OfType<ILiveWidget>().All(w =>
                w.ToScreen(new WidgetConfig { Type = w.Type }).All(e => e.HasResourceSlot == (w.Type == "value"))));
        Check("строка Claude отдельная и со временем", () =>
        {
            engine.SetMessage("проверка", claude: true);
            var data = engine.Data;
            return ((string)data["claude"]).StartsWith("Claude ") && (string)data["message"] == " ";
        });
        Check("игровой режим: начинается не сразу, копит статистику, помнит прошлый раз", () =>
        {
            var folder = Path.Combine(Path.GetTempPath(), "miniscreen-game-test");
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            var alive = true;
            GameStats? last = null, result = null;
            var game = new GameMode(folder, () => new GameInfo(1, "steam:1", "Игра"), _ => alive);
            game.Started += (_, before) => last = before;
            game.Ended += (_, stats, _, _) => result = stats;
            void Play(int seconds)
            {
                for (var i = 0; i < seconds; i++)
                {
                    game.Update(new Dictionary<string, object> { ["game.fps"] = i == 40 ? 60f : 120f, ["gpu.temp"] = 70f });
                    game.Flush();
                }
            }
            Play(GameMode.StartAfter - 1);
            if (game.Game is not null) return false;
            Play(100);
            (alive, var first) = (false, last);
            Play(1);
            var saved = result;
            alive = true;
            Play(GameMode.StartAfter);
            Directory.Delete(folder, true);
            return first is null && saved is { PeakGpu: 70, Low: 60 } && saved.Average is 119 or 120 && last == saved;
        });
        Check("игру узнаём по пути, браузер игрой не считаем", () =>
            GameLibrary.Find(1, @"D:\Games\Foo\foo.exe", "", "Foo™", 0)?.Title == "Foo"
            && GameLibrary.Find(1, @"C:\Program Files\Google\chrome.exe", "", "", 99) is null
            && GameLibrary.Find(1, @"C:\Tools\viewer.exe", "", "", 5) is null);
        Check("макет переживает сохранение в JSON", () =>
            JsonSerializer.Deserialize<Layout>(JsonSerializer.Serialize(layout, Engine.Json), Engine.Json)!
                .Widgets.Count == layout.Widgets.Count);

        Check("сжатие живой картинки почти не портит кадр", () =>
        {
            // Плавный переход с цветом и резкие белые буквы: самое трудное для этого сжатия.
            var source = new byte[FrameCodec.Width * FrameCodec.Height * 4];
            for (var i = 0; i < FrameCodec.Width * FrameCodec.Height; i++)
            {
                int x = i % FrameCodec.Width, y = i / FrameCodec.Width;
                var text = y > 400 && x / 3 % 5 == 0;
                source[i * 4] = (byte)(text ? 255 : x / 4);
                source[i * 4 + 1] = (byte)(text ? 255 : y / 3);
                source[i * 4 + 2] = (byte)(text ? 255 : 200 - x / 8);
            }
            var packed = new byte[FrameCodec.Size];
            new FrameCodec().Encode(source, packed);
            var result = FrameCodec.Decode(packed);
            double sum = 0;
            for (var i = 0; i < source.Length; i++) if (i % 4 != 3) sum += Math.Pow(source[i] - result[i], 2);
            var psnr = 10 * Math.Log10(255 * 255 / (sum / (source.Length * 0.75)));
            Console.WriteLine($"     качество {psnr:F1} дБ");
            return psnr > 32;
        });

        Check("видеокарта сжимает видео для экрана", () =>
        {
            var picture = new byte[FrameCodec.Width * FrameCodec.Height * 4];
            var output = new byte[1000];
            VideoEncoder encoder;
            try { encoder = new VideoEncoder(FrameCodec.Width, FrameCodec.Height, 60, 20_000_000); }
            catch (IOException e) { Console.WriteLine($"     {e.Message}: будет простое сжатие"); return true; }
            using (encoder)
            {
                long bytes = 0;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                for (var frame = 0; frame < 60; frame++)
                {
                    for (var i = 0; i < picture.Length; i++) picture[i] = (byte)(i / 4 % FrameCodec.Width / 4 + i / 4096 / 3 + frame * 2);
                    var size = encoder.Encode(picture, ref output, 8);
                    bytes += size;
                    if (size < 10 || output[8] != 0 || output[9] != 0) return false; // поток начинается с нулей
                }
                Console.WriteLine($"     кадр {clock.Elapsed.TotalMilliseconds / 60:F1} мс, {bytes / 60 / 1024} КБ");
            }
            return true;
        });

        Check("монитор вписывается в экран без искажений", () => Fits(2560, 1440, 12) && Fits(1024, 600, 0) && Fits(640, 360, 12));
        Check("снимок монитора получается", () =>
        {
            var picture = new byte[FrameCodec.Width * FrameCodec.Height * 4];
            using var desktop = new DesktopCapture("monitor");
            var codec = new FrameCodec();
            var packed = new byte[FrameCodec.Size];
            desktop.Grab(picture);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < 20; i++) { if (!desktop.Grab(picture)) return false; codec.Encode(picture, packed); }
            Console.WriteLine($"     снимок и сжатие {clock.Elapsed.TotalMilliseconds / 20:F1} мс");
            return picture.Any(b => b != 0);
        });

        Check("поправка цвета не трогает чёрный и белый", () =>
        {
            byte[] same = ScreenColor.Curve(ScreenColor.Normal), curve = ScreenColor.Curve(1.2);
            return same[100] == 100 && curve[0] == 0 && curve[255] == 255 && curve[128] < 128
                   && Math.Abs(CalibrationPicture.GammaOf(4) - 1) < 0.02;
        });

        Check("ссылки YouTube распознаются, чужие отклоняются", () =>
        {
            string[] good = { "aqz-KE-bpKQ", "https://www.youtube.com/watch?v=aqz-KE-bpKQ&t=5s", "https://youtu.be/aqz-KE-bpKQ?si=1",
                "https://www.youtube.com/watch?list=PL1&v=aqz-KE-bpKQ", "youtube.com/shorts/aqz-KE-bpKQ" };
            string[] bad = { "", "https://example.com/watch?v=aqz-KE-bpKQ", "https://youtube.com.evil.ru/watch?v=aqz-KE-bpKQ", "привет" };
            return good.All(l => Player.VideoId(l) == "aqz-KE-bpKQ") && bad.All(l =>
            {
                try { Player.VideoId(l); return false; } catch (ArgumentException) { return true; }
            });
        });

        Check("сторож замечает зависание и рост памяти, но не тревожится зря", () =>
        {
            using var dog = new App.Watchdog(() => 0, _ => { });
            var calm = Enumerable.Range(1, 30).All(i => dog.Judge(i, 100) is null);
            var stuck = Enumerable.Range(0, 20).Select(_ => dog.Judge(1000, 100)).ToList().Any(r => r is not null);
            var heavy = Enumerable.Range(1, 10).Select(i => dog.Judge(2000 + i, MiniScreen.App.Watchdog.LimitMb + 100)).ToList().Any(r => r is not null);
            return calm && stuck && heavy;
        });
        Check("настройки сохраняются и читаются", () =>
        {
            var folder = Path.Combine(Path.GetTempPath(), "miniscreen-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var settings = App.Settings.Load(folder);
                if (!settings.AutoConnect || settings.StartInTray) return false;
                settings.StartInTray = true;
                settings.Save();
                return App.Settings.Load(folder).StartInTray;
            }
            finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        });
        Check("видеокарта читается напрямую, без nvidia-smi", () =>
        {
            if (!File.Exists(Path.Combine(Environment.SystemDirectory, "nvml.dll"))) return true;
            var data = new Dictionary<string, object>();
            new Sensors.NvidiaSensor().Read(data);
            Console.WriteLine($"     {data["gpu.temp"]}°C, память {data["gpu.vram.used"]:F1} из {data["gpu.vram.total"]:F0} ГБ");
            return (float)data["gpu.vram.total"] > 1;
        });

        Check("память Afterburner разбирается, мусор пропускается", () =>
        {
            const int header = 32, size = 1324;
            var memory = new byte[header + size * 2];
            void Put(int at, uint value) => BitConverter.GetBytes(value).CopyTo(memory, at);
            Put(0, 0x4D41484D); Put(8, header); Put(12, 2); Put(16, size);
            void Entry(int i, string name, float value)
            {
                Encoding.ASCII.GetBytes(name).CopyTo(memory, header + i * size);
                BitConverter.GetBytes(value).CopyTo(memory, header + i * size + 1300);
            }
            Entry(0, "CPU temperature", 61);
            Entry(1, "Framerate", float.MaxValue);
            var data = new Dictionary<string, object>();
            Sensors.AfterburnerSensor.Parse(new MemoryStream(memory), data);
            var broken = new Dictionary<string, object>();
            Sensors.AfterburnerSensor.Parse(new MemoryStream(memory, 0, 100), broken);
            return data.Count == 1 && (float)data["cpu.temp"] == 61 && broken.Count == 0;
        });

        Check("карусель идёт по кругу", () =>
        {
            string[] ids = { "main", "clock", "neon" };
            return App.ThemeSwitcher.Next(ids, null) == "main" && App.ThemeSwitcher.Next(ids, "neon") == "main"
                   && App.ThemeSwitcher.Next(ids, "main") == "clock" && App.ThemeSwitcher.Next(ids, "удалена") == "main"
                   && App.ThemeSwitcher.Next(new[] { "main" }, "main") is null
                   && App.ThemeSwitcher.Next(Array.Empty<string>(), null) is null;
        });

        Check("строка помощника датчиков разбирается, чужое отбрасывается", () =>
        {
            var values = Sensors.BoardSensor.Parse("cpu.temp=54.5;fan.1=900;gpu.temp=1;cpu.power=abc;cpu.clock=-5");
            return values.Count == 3 && values["cpu.temp"] == 54.5f && values["cpu.fan"] == 900;
        });

        Check("обновление берётся только из нашего репозитория и с суммой", () =>
        {
            static string Json(string url, string digest) => "{\"tag_name\":\"v1.2.3\",\"assets\":[{\"name\":\"MiniScreenSetup.exe\",\"browser_download_url\":\"" + url + "\",\"digest\":\"" + digest + "\"}]}";
            const string ours = "https://github.com/stigmatori666-debug/MiniScreen/releases/download/v1.2.3/MiniScreenSetup.exe";
            return App.Updater.Read(Json(ours, "sha256:ab"))?.Version == new Version(1, 2, 3)
                   && App.Updater.Read(Json("https://example.com/MiniScreenSetup.exe", "sha256:ab")) is null
                   && App.Updater.Read(Json(ours, "")) is null;
        });
        Check("номер версии читается из адреса выпуска", () =>
            App.Updater.Tag(new Uri("https://github.com/a/b/releases/tag/v1.2.3")) == new Version(1, 2, 3)
            && App.Updater.Tag(new Uri("https://github.com/a/b/releases")) is null);
        Check("тревога о перегреве только выше порога", () =>
        {
            var hot = new Dictionary<string, object> { ["cpu.temp"] = 91f, ["gpu.temp"] = 60f };
            return Engine.AlertText(hot, 90, 85).Contains("ПРОЦЕССОР 91") && !Engine.AlertText(hot, 90, 85).Contains("ВИДЕОКАРТА")
                   && Engine.AlertText(hot, 0, 85) == "" && Engine.AlertText(hot, 95, 85) == "";
        });
        Check("история хранит две минуты", () =>
        {
            var history = new History();
            for (var i = 0; i < History.Length + 5; i++) history.Add(new Dictionary<string, object> { ["cpu.temp"] = (float)i });
            var values = history.Snapshot();
            return values["cpu.temp"].Length == History.Length && values["cpu.temp"][^1] == History.Length + 4 && !values.ContainsKey("game.fps");
        });
        Check("название процессора сокращается", () =>
            Sensors.CpuNameSensor.Short("Intel(R) Core(TM) i5-14600KF") == "Core i5-14600KF"
            && Sensors.CpuNameSensor.Short("AMD Ryzen 7 7800X3D 8-Core Processor") == "Ryzen 7 7800X3D");
        Check("пульт: код одноразовый и сгорает после пяти промахов", () =>
        {
            var settings = new App.Settings();
            var pairing = new App.Pairing(settings, () => { });
            if (pairing.Pair("000000", "x") is not null) return false; // кода ещё нет
            var code = pairing.NewCode();
            var wrong = code == "111111" ? "222222" : "111111";
            for (var i = 0; i < 5; i++) pairing.Pair(wrong, "x");
            if (pairing.Pair(code, "x") is not null) return false;
            var token = pairing.Pair(pairing.NewCode(), "Телефон");
            if (token is null || !pairing.Allows(token) || pairing.Allows("") || pairing.Allows(token + "0")) return false;
            pairing.Remove(settings.Phones[0].Id);
            return !pairing.Allows(token);
        });
        Check("пульт пускает только из домашней сети", () =>
            new[] { "127.0.0.1", "192.168.1.5", "10.0.0.2", "172.20.1.1", "::ffff:192.168.0.2" }.All(a => App.Remote.IsHome(System.Net.IPAddress.Parse(a)))
            && new[] { "8.8.8.8", "172.32.0.1", "100.64.0.1", "2001:4860::1" }.All(a => !App.Remote.IsHome(System.Net.IPAddress.Parse(a))));
        Check("пульт отвечает привязанному телефону и выполняет команду", () =>
        {
            var pressed = 0;
            var pairing = new App.Pairing(new App.Settings(), () => { });
            using var remote = new App.Remote(new App.RemoteActions(() => new { shown = "main" }, (action, _) => { if (action == "next") pressed++; },
                (_, _, _) => null!, (_, _, _, _) => null!), pairing, "");
            remote.Start("127.0.0.1"); // только сам компьютер: брандмауэр не спрашивает
            using var http = new System.Net.Http.HttpClient();
            var url = $"http://127.0.0.1:{App.Remote.Port}";
            System.Net.Http.StringContent Json(string text) => new(text, System.Text.Encoding.UTF8, "application/json");
            var denied = http.PostAsync(url + "/api", Json("{\"action\":\"next\"}")).Result.StatusCode == System.Net.HttpStatusCode.Unauthorized;
            var reply = http.PostAsync(url + "/pair", Json($"{{\"code\":\"{pairing.NewCode()}\",\"name\":\"тест\"}}")).Result.Content.ReadAsStringAsync().Result;
            http.DefaultRequestHeaders.Add("X-Token", System.Text.Json.JsonDocument.Parse(reply).RootElement.GetProperty("token").GetString());
            var done = http.PostAsync(url + "/api", Json("{\"action\":\"next\"}")).Result.IsSuccessStatusCode;
            return denied && done && pressed == 1;
        });
        Check("первый запуск кладёт темы и не затирает свои", () =>
        {
            var temp = Path.Combine(Path.GetTempPath(), "miniscreen-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var source = Path.Combine(temp, "code", "themes", "layouts");
                Directory.CreateDirectory(source);
                File.WriteAllText(Path.Combine(source, "main.json"), "1");
                var copy = Path.Combine(temp, "data", "themes", "layouts", "main.json");
                App.Folders.Seed(Path.Combine(temp, "code"), Path.Combine(temp, "data"));
                File.WriteAllText(copy, "2");
                File.WriteAllText(Path.Combine(source, "fresh.json"), "3"); // тема из обновления приходит сама
                App.Folders.Seed(Path.Combine(temp, "code"), Path.Combine(temp, "data"));
                return File.ReadAllText(copy) == "2" && File.Exists(Path.Combine(temp, "data", "themes", "layouts", "fresh.json"));
            }
            finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
        });

        Check("авто-частота снижается не сразу и возвращается не сразу", () =>
        {
            var rate = new FrameRate();
            return rate.Limit(30, 100, 0) == 30
                   && rate.Limit(0, 95, 1) == 0 && rate.Limit(0, 95, 5) == FrameRate.Busy
                   && rate.Limit(0, 10, 6) == FrameRate.Busy && rate.Limit(0, 10, 17) == 0;
        });

        Check("экран Claude: вопрос важнее работы, а молчащий сеанс забывается", () =>
        {
            var now = DateTime.UtcNow;
            Dictionary<string, object> At(DateTime when) { var d = new Dictionary<string, object>(); ClaudeState.Read(d, when); return d; }
            ClaudeState.Accept(new("test1", "working", "собираю", null, 2, 5, 40, null, null, null), now);
            ClaudeState.Accept(new("test2", "waiting", "ставить?", null, null, null, null, null, null, null), now);
            ClaudeState.Accept(new("test1", "working", null, null, 3, null, null, null, null, null), now.AddSeconds(1));
            var asks = At(now.AddSeconds(2));
            ClaudeState.Accept(new("test2", "gone", null, null, null, null, null, null, null, null), now.AddSeconds(3));
            var works = At(now.AddSeconds(4));
            var later = At(now.AddHours(6));
            return asks["claude.state"] is "waiting" && works["claude.task"] is "собираю" && works["claude.step"] is 3f && works["claude.total"] is 5f
                   && works["claude.limit5"] is 40f && !later.ContainsKey("claude.state") && !later.ContainsKey("claude.limit5");
        });
        Check("сигналы Claude превращаются в «работаю», «нужно Да» и «готово»", () =>
        {
            static ClaudeState.Report? Tell(string json) => ClaudeHooks.Translate(System.Text.Json.JsonDocument.Parse(json).RootElement);
            var start = Tell("""{"hook_event_name":"UserPromptSubmit","session_id":"h","prompt":"Почини кнопку\nподробности"}""");
            Tell("""{"hook_event_name":"TaskCreated","session_id":"h","task_id":"1","task_subject":"Читаю код"}""");
            Tell("""{"hook_event_name":"TaskCreated","session_id":"h","task_id":"2","task_subject":"Правлю"}""");
            var step = Tell("""{"hook_event_name":"TaskCompleted","session_id":"h","task_id":"1","task_subject":"Читаю код"}""");
            var ask = Tell("""{"hook_event_name":"PermissionRequest","session_id":"h","tool_name":"Bash","tool_input":{"command":"x","description":"Собрать программу"}}""");
            var after = Tell("""{"hook_event_name":"PostToolUse","session_id":"h","tool_name":"Bash"}""");
            var end = Tell("""{"hook_event_name":"Stop","session_id":"h","last_assistant_message":"**Готово.** Кнопка работает"}""");
            var helper = Tell("""{"hook_event_name":"PreToolUse","session_id":"h","agent_id":"a","tool_name":"Read","tool_input":{}}""");
            var gone = Tell("""{"hook_event_name":"SessionEnd","session_id":"h"}""");
            var (limits, line) = ClaudeHooks.Limits(System.Text.Json.JsonDocument.Parse("""{"rate_limits":{"five_hour":{"used_percentage":42,"resets_at":2000000000}}}""").RootElement);
            var service = Tell("""{"hook_event_name":"UserPromptSubmit","session_id":"w","prompt":"<wake reason=\"x\">служебное"}""");
            return service is { Task: "" } && start is { State: "working", Task: "Почини кнопку" } && step is { Task: "Правлю", Step: 2, Total: 2 }
                   && ask is { State: "waiting", Task: "Разрешить: Собрать программу" } && after is { State: "working", Task: "Правлю" }
                   && end is { State: "done", Task: "Готово. Кнопка работает" } && helper is null && gone is { State: "gone" }
                   && limits is { Limit5: 42 } && line == "5 ч 42%";
        });
        Check("подключение Claude не трогает чужие настройки и снимается целиком", () =>
        {
            var file = Path.Combine(Path.GetTempPath(), "miniscreen-claude-" + Guid.NewGuid().ToString("N") + ".json");
            const string own = """{ "model": "x", "hooks": { "Stop": [ { "hooks": [ { "type": "command", "command": "my" } ] } ] } }""";
            try
            {
                File.WriteAllText(file, own);
                var limits = App.ClaudeLink.Connect(file);
                App.ClaudeLink.Connect(file); // повторно: без двойных записей
                var on = File.ReadAllText(file);
                var connected = App.ClaudeLink.Connected(file);
                App.ClaudeLink.Disconnect(file);
                var off = File.ReadAllText(file);
                return limits && connected && !App.ClaudeLink.Connected(file) && on.Split("api/claude/hook").Length == 12
                       && on.Contains("\"my\"") && off.Contains("\"my\"") && off.Contains("\"model\"") && !off.Contains("claude/")
                       && File.ReadAllText(file + ".miniscreen-backup") == own;
            }
            finally { File.Delete(file); File.Delete(file + ".miniscreen-backup"); }
        });
        Check("загрузка Steam: проценты, скорость, остаток и «Готово»", () =>
        {
            const string manifest = "\"AppState\" { \"appid\" \"7\" \"name\" \"Игра\" \"StateFlags\" \"1026\" \"BytesToDownload\" \"10737418240\" \"BytesDownloaded\" \"1073741824\" }";
            var first = SteamDownloads.Parse(manifest)!;
            var steam = new SteamDownloads();
            var now = DateTime.UtcNow;
            Dictionary<string, object> At(int second, long done)
            {
                var d = new Dictionary<string, object>();
                steam.Read(new[] { first with { Done = done } }, now.AddSeconds(second), d);
                return d;
            }
            var still = At(0, first.Done); // не растёт и Steam не говорит, что качает
            At(2, first.Done + (100L << 20));
            var going = At(12, first.Done + (600L << 20));
            var done = At(14, first.Total);
            var later = At(100, first.Total);
            var reset = new Dictionary<string, object>();
            steam.Read(new[] { first with { Id = "8" } }, now.AddSeconds(200), new Dictionary<string, object>());
            steam.Read(new[] { first with { Id = "8", Done = first.Done + 5 } }, now.AddSeconds(202), new Dictionary<string, object>());
            steam.Read(new[] { first with { Id = "8", Done = 0, Total = 0, Flags = 4 } }, now.AddSeconds(204), reset);
            return first is { Name: "Игра", Total: 10737418240 } && still.Count == 0 && going["steam.state"] is "loading"
                   && going["steam.speed"] is float v && Math.Abs(v - 50) < 0.1f && going.ContainsKey("steam.eta")
                   && done["steam.state"] is "done" && later.Count == 0 && reset["steam.state"] is "done" && reset["steam.total"] is 10f;
        });
        Check("голосовые фразы превращаются в действия", () =>
        {
            var themes = new[] { ("main", "Основная"), ("cpu", "Процессор"), ("all", "Процессор и видеокарта") };
            var keys = new Dictionary<string, string> { ["Num2"] = "theme:all" };
            var gate = new VoiceGate();
            var now = DateTime.UtcNow;
            var woken = gate.Hear("экран два", "экран", now) == "два" && gate.Hear("покажи клод", "экран", now) is null
                        && gate.Hear("привет экран", "привет экран", now) == "" && gate.Hear("дальше", "привет экран", now.AddSeconds(2)) == "дальше"
                        && gate.Hear("дальше", "привет экран", now.AddSeconds(3)) is null;
            return woken && VoiceCommands.Parse("экран номер два", themes, keys: keys) == "theme:all"
                   && VoiceCommands.Parse("третий экран", themes, keys: keys) == "theme:all"
                   && VoiceCommands.Parse("один", themes) == "theme:main"
                   && VoiceCommands.Parse("что там у клода", themes) == "claude"
                   && VoiceCommands.Parse("сколько осталось до конца загрузки", themes) == "left"
                   && VoiceCommands.Parse("покажи загрузку", themes) == "steam"
                   && VoiceCommands.Parse("любовь", themes, "любва, любовь") == "secret"
                   && VoiceCommands.Parse("экран двадцать", themes) is null
                   && VoiceCommands.Parse("Следующая тема", themes) == "next"
                   && VoiceCommands.Parse("покажи процессор", themes) == "theme:cpu"
                   && VoiceCommands.Parse("процессор и видеокарта", themes) == "theme:all"
                   && VoiceCommands.Parse("выключи подсветку", themes) == "light"
                   && VoiceCommands.Parse("ну абракадабра", themes, "абракадабра") == "secret"
                   && VoiceCommands.Parse("привет", themes) is null;
        });
        Check("голосовые команды компьютеру: только полные фразы и программы из списка", () =>
        {
            var themes = new[] { ("main", "Основная") };
            var programs = App.PcControl.Programs("Блокнот = C:\\Windows\\notepad.exe\nмусор без знака\n");
            string? Say(string phrase) => VoiceCommands.Parse(phrase, themes, programs: programs.Keys);
            return programs.Count == 1 && Say("открой блокнот") == "open:блокнот" && Say("открой калькулятор") is null && Say("блокнот") is null
                   && Say("сделай тише") == "vol:down" && Say("выключи звук") == "vol:mute"
                   && Say("выключи компьютер через пятнадцать минут") == "off:15" && Say("выключи компьютер") is null
                   && Say("отмени выключение") == "off:cancel" && Say("выключи подсветку") == "light"
                   && Say("переключи на телевизор") == "tv" && Say("экран на монитор") == "monitor";
        });
        Check("в «Оформлении» у каждой сценки своё имя, а прощание и сценка по умолчанию существуют", () =>
        {
            var stages = Modules.Load<IScene>();
            return stages.Count > 0 && stages.Select(s => s.Id).Distinct().Count() == stages.Count
                   && stages.Any(s => s.Farewell && s.Id == new App.Settings().Farewell) && stages.Any(s => !s.Farewell && s.Id == new App.Settings().SecretScene);
        });
        Check("рамка часов идёт по цифрам, а не по всему элементу", () =>
        {
            var clock = new WidgetConfig { Type = "value", X = 11, Y = 0, W = 546, H = 228 };
            clock.Options["data"] = JsonSerializer.SerializeToElement("time");
            clock.Options["size"] = JsonSerializer.SerializeToElement(120); // с настоящим шрифтом 157 уже шире самого элемента
            var box = engine.Ink(new Layout { Widgets = new() { clock } })[0];
            return box is { } r && r.Height < clock.H && r.Width < clock.W;
        });

        Console.WriteLine(failed == 0 ? "Все проверки прошли" : $"Не прошло: {failed}");
        return failed == 0 ? 0 : 1;
    }

    // Ровный цвет должен остаться ровным, а поля сверху и снизу чёрными.
    private static unsafe bool Fits(int width, int height, int bar)
    {
        var source = new byte[width * height * 4];
        for (var i = 0; i < source.Length; i++) source[i] = (byte)(50 + i % 4 * 60);
        var result = new byte[FrameCodec.Width * FrameCodec.Height * 4];
        fixed (byte* p = source) new Scaler(width, height).Fit(p, width * 4, result);
        for (var i = 0; i < FrameCodec.Width * FrameCodec.Height; i++)
        {
            var y = i / FrameCodec.Width;
            var inside = y >= bar && y < FrameCodec.Height - bar;
            for (var c = 0; c < 3; c++) if (result[i * 4 + c] != (inside ? 50 + c * 60 : 0)) return false;
        }
        return true;
    }
}
