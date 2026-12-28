using System;
using System.Collections.Generic;
using System.Text.Json;
using Vosk;

namespace MiniScreen.Voice;

/// <summary>Распознавание на этом компьютере (Vosk, только процессор). Ищет лишь заданные фразы.</summary>
public sealed class Speech : IDisposable
{
    public const int Rate = 16000;
    private readonly VoskRecognizer _recognizer;

    public Speech(Model model, IReadOnlyList<string> phrases) =>
        _recognizer = new VoskRecognizer(model, Rate, JsonSerializer.Serialize(phrases, new JsonSerializerOptions
        { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));

    private static string Text(string json)
    {
        using var result = JsonDocument.Parse(json);
        return (result.RootElement.GetProperty("text").GetString() ?? "").Replace("[unk]", "").Trim();
    }

    /// <summary>Звук 16 кГц моно 16 бит; возвращает фразу, когда человек договорил, иначе null.</summary>
    public string? Feed(byte[] sound, int count) => _recognizer.AcceptWaveform(sound, count) ? Text(_recognizer.Result()) : null;

    /// <summary>Клавишу отпустили: что успели услышать.</summary>
    public string Finish() => Text(_recognizer.FinalResult());

    public void Dispose() => _recognizer.Dispose();
}
