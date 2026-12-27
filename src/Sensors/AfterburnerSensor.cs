using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;
using MiniScreen.Core;

namespace MiniScreen.Sensors;

/// <summary>
/// Показания MSI Afterburner (температура процессора, FPS) из его общей памяти: только чтение,
/// без прав администратора и своих драйверов. Если Afterburner не запущен, значений просто нет.
/// Формат описан в SDK\Include\MAHMSharedMemory.h из папки Afterburner.
/// </summary>
public sealed class AfterburnerSensor : ISensor
{
    private const uint Signature = 0x4D41484D; // 'MAHM'
    private const int NameSize = 260, ValueAt = NameSize * 5, MaxEntries = 512;

    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CPU temperature"] = "cpu.temp",
        ["CPU clock"] = "cpu.clock",
        ["CPU power"] = "cpu.power",
        ["Framerate"] = "game.fps",
        ["Frametime"] = "game.frametime",
    };

    public void Read(IDictionary<string, object> data)
    {
        try
        {
            using var file = MemoryMappedFile.OpenExisting("MAHMSharedMemory", MemoryMappedFileRights.Read);
            using var view = file.CreateViewStream(0, 0, MemoryMappedFileAccess.Read);
            Parse(view, data);
        }
        catch (FileNotFoundException) { /* не запущен */ }
        catch (UnauthorizedAccessException) { /* запущен с другими правами: читать нельзя */ }
    }

    public static void Parse(Stream memory, IDictionary<string, object> data)
    {
        using var reader = new BinaryReader(memory, Encoding.ASCII, leaveOpen: true);
        if (memory.Length < 20 || reader.ReadUInt32() != Signature) return;
        reader.ReadUInt32(); // версия
        long header = reader.ReadUInt32(), count = reader.ReadUInt32(), size = reader.ReadUInt32();
        if (size < ValueAt + 4 || count > MaxEntries || header + count * size > memory.Length) return;
        for (var i = 0; i < count; i++)
        {
            memory.Position = header + i * size;
            var bytes = reader.ReadBytes(NameSize);
            var end = Array.IndexOf(bytes, (byte)0);
            if (!Names.TryGetValue(Encoding.ASCII.GetString(bytes, 0, end < 0 ? bytes.Length : end), out var key)) continue;
            memory.Position = header + i * size + ValueAt;
            var value = reader.ReadSingle();
            if (float.IsFinite(value) && value >= 0 && value < 1e6f) data[key] = value; // FLT_MAX = нет данных
        }
    }
}
