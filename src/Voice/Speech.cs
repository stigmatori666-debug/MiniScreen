using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace MiniScreen.Voice;

// Обращаемся к libvosk напрямую, а не через обёртку из пакета Vosk: обёртка передаёт строки
// в кодировке Windows, а библиотека ждёт UTF-8. Список русских фраз превращался в мусор,
// и распознаватель не находил ни одной команды.
internal static class VoskNative
{
    [DllImport("libvosk")] public static extern IntPtr vosk_model_new([MarshalAs(UnmanagedType.LPUTF8Str)] string path);
    [DllImport("libvosk")] public static extern void vosk_model_free(IntPtr model);
    [DllImport("libvosk")] public static extern int vosk_model_find_word(IntPtr model, [MarshalAs(UnmanagedType.LPUTF8Str)] string word);
    [DllImport("libvosk")] public static extern IntPtr vosk_recognizer_new_grm(IntPtr model, float rate, [MarshalAs(UnmanagedType.LPUTF8Str)] string grammar);
    [DllImport("libvosk")] public static extern void vosk_recognizer_free(IntPtr recognizer);
    [DllImport("libvosk")] public static extern int vosk_recognizer_accept_waveform(IntPtr recognizer, byte[] data, int length);
    [DllImport("libvosk")] public static extern IntPtr vosk_recognizer_result(IntPtr recognizer);
    [DllImport("libvosk")] public static extern IntPtr vosk_recognizer_final_result(IntPtr recognizer);
}

/// <summary>Модель распознавания: грузится долго, одна на всё время работы.</summary>
public sealed class SpeechModel : IDisposable
{
    internal IntPtr Handle { get; private set; }

    public SpeechModel(string folder)
    {
        Handle = VoskNative.vosk_model_new(folder);
        if (Handle == IntPtr.Zero) throw new InvalidOperationException("Модель распознавания не открылась: " + folder);
    }

    /// <summary>Есть ли слово в словаре модели: другие она услышать не может.</summary>
    public bool Knows(string word) => VoskNative.vosk_model_find_word(Handle, word) >= 0;

    public void Dispose()
    {
        if (Handle != IntPtr.Zero) VoskNative.vosk_model_free(Handle);
        Handle = IntPtr.Zero;
    }
}

/// <summary>Распознавание на этом компьютере (Vosk, только процессор). Ищет лишь заданные фразы.</summary>
public sealed class Speech : IDisposable
{
    public const int Rate = 16000;
    private IntPtr _recognizer;

    public Speech(SpeechModel model, IReadOnlyList<string> phrases)
    {
        _recognizer = VoskNative.vosk_recognizer_new_grm(model.Handle, Rate, JsonSerializer.Serialize(phrases, new JsonSerializerOptions
        { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        if (_recognizer == IntPtr.Zero) throw new InvalidOperationException("Распознаватель не создался");
    }

    private static string Text(IntPtr json)
    {
        using var result = JsonDocument.Parse(Marshal.PtrToStringUTF8(json) ?? "{}");
        return result.RootElement.TryGetProperty("text", out var text) ? (text.GetString() ?? "").Replace("[unk]", "").Trim() : "";
    }

    /// <summary>Звук 16 кГц моно 16 бит; возвращает фразу, когда человек договорил, иначе null.</summary>
    public string? Feed(byte[] sound, int count) =>
        VoskNative.vosk_recognizer_accept_waveform(_recognizer, sound, count) != 0 ? Text(VoskNative.vosk_recognizer_result(_recognizer)) : null;

    /// <summary>Клавишу отпустили: что успели услышать.</summary>
    public string Finish() => Text(VoskNative.vosk_recognizer_final_result(_recognizer));

    public void Dispose()
    {
        if (_recognizer != IntPtr.Zero) VoskNative.vosk_recognizer_free(_recognizer);
        _recognizer = IntPtr.Zero;
    }
}
