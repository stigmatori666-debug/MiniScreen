using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;

namespace MiniScreen.App;

public sealed record Release(Version Version, string Url, string Sha256);
public sealed record UpdateState(string Current, string? Latest, bool CanRollBack, bool Installed);

/// <summary>
/// Обновление из открытого репозитория: скачивает установщик выпуска, сверяет контрольную сумму
/// и запускает его. Два последних установщика хранятся для отката.
/// </summary>
public sealed class Updater
{
    private const string Latest = "https://api.github.com/repos/stigmatori666-debug/MiniScreen/releases/latest";
    private const string Page = "https://github.com/stigmatori666-debug/MiniScreen/releases/latest";
    private const string Downloads = "https://github.com/stigmatori666-debug/MiniScreen/releases/download/";
    private const string Asset = "MiniScreenSetup.exe";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5), DefaultRequestHeaders = { { "User-Agent", "MiniScreen" } } };
    private readonly Folders _folders;
    private Release? _found;

    public static Version Current => typeof(Updater).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, v.Build) : new Version(0, 0, 0);

    public Updater(Folders folders) => _folders = folders;

    private string Store => Path.Combine(_folders.Data, "data", "updates");
    private string FileOf(Version version) => Path.Combine(Store, $"{version}.exe");

    private Version? Previous() => !Directory.Exists(Store) ? null : Directory.GetFiles(Store, "*.exe")
        .Select(f => Version.TryParse(Path.GetFileNameWithoutExtension(f), out var v) ? v : null)
        .Where(v => v is not null && v < Current).Max();

    public UpdateState State => new(Current.ToString(), _found is { } r && r.Version > Current ? r.Version.ToString() : null,
        Previous() is not null, _folders.Installed);

    /// <summary>
    /// Номер последней версии берём из адреса страницы выпуска, а сумму — из файла рядом с установщиком:
    /// так не расходуется лимит GitHub API (60 вопросов в час с одного адреса).
    /// </summary>
    public async Task Check()
    {
        using var page = await Http.GetAsync(Page, HttpCompletionOption.ResponseHeadersRead);
        if (page.StatusCode == HttpStatusCode.NotFound) { _found = null; return; } // выпусков ещё нет
        page.EnsureSuccessStatusCode();
        if (Tag(page.RequestMessage?.RequestUri) is not { } version || version <= Current) { _found = null; return; }
        var url = $"{Downloads}v{version}/{Asset}";
        using var sum = await Http.GetAsync(url + ".sha256");
        if (sum.IsSuccessStatusCode)
        {
            var text = (await sum.Content.ReadAsStringAsync()).Trim();
            if (text.Length >= 64) { _found = new Release(version, url, text[..64]); return; }
        }
        // У старых выпусков такого файла нет: спрашиваем по-старому.
        using var response = await Http.GetAsync(Latest);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            throw new ArgumentException($"Есть версия {version}, но GitHub временно ограничил запросы. Попробуйте через час");
        response.EnsureSuccessStatusCode();
        _found = Read(await response.Content.ReadAsStringAsync());
    }

    /// <summary>Версия из адреса вида .../releases/tag/v1.2.3.</summary>
    public static Version? Tag(Uri? address) =>
        address is not null && address.AbsolutePath.Contains("/releases/tag/v")
        && Version.TryParse(address.Segments[^1].TrimStart('v'), out var v) && v.Build >= 0 ? v : null;

    /// <summary>Разбирает ответ GitHub. Берёт только установщик из нашего репозитория и с контрольной суммой.</summary>
    public static Release? Read(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (!Version.TryParse(root.GetProperty("tag_name").GetString()?.TrimStart('v'), out var version) || version.Build < 0) return null;
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != Asset) continue;
            var url = asset.GetProperty("browser_download_url").GetString() ?? "";
            var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() ?? "" : "";
            if (url.StartsWith(Downloads, StringComparison.Ordinal) && digest.StartsWith("sha256:", StringComparison.Ordinal))
                return new Release(version, url, digest[7..]);
        }
        return null;
    }

    /// <summary>Скачивает и запускает установщик; после этого программу нужно закрыть.</summary>
    public async Task Install()
    {
        if (!_folders.Installed) throw new ArgumentException("Обновляется только установленная программа");
        if (_found is not { } release || release.Version <= Current) throw new ArgumentException("Обновлений нет");
        var bytes = await Http.GetByteArrayAsync(release.Url);
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Скачанный файл повреждён, обновление отменено");
        Directory.CreateDirectory(Store);
        await File.WriteAllBytesAsync(FileOf(release.Version), bytes);
        foreach (var old in Directory.GetFiles(Store, "*.exe").Where(f => f != FileOf(release.Version) && f != FileOf(Current)))
            File.Delete(old);
        Run(FileOf(release.Version));
    }

    public void RollBack()
    {
        if (!_folders.Installed || Previous() is not { } version) throw new ArgumentException("Прошлой версии нет");
        Run(FileOf(version));
    }

    private static void Run(string setup) =>
        Process.Start(new ProcessStartInfo(setup, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART") { UseShellExecute = false });
}
