using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace MiniScreen.Device;

public enum Command : uint
{
    Ping = 0, Data = 1, SelectTheme = 2, ListThemes = 3, Brightness = 4,
    BeginUpload = 6, EndUpload = 7,
    Version = 8, CanvasSettings = 9, ScreenInfo = 10,
}

public sealed record Message(uint Direction, Command Command, byte[] Payload);

/// <summary>Формат сообщений экрана (см. docs/PROTOCOL.md).</summary>
public static class Protocol
{
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("AA551234 FIXEDCMDHEAD ");
    public static readonly byte[] AbortTransfer = Encoding.ASCII.GetBytes("AA551234 Abort file transfer 123455AA");
    private const int HeaderLength = 38;

    public static byte[] Build(Command command, byte[]? payload = null)
    {
        payload ??= Array.Empty<byte>();
        var message = new byte[HeaderLength + payload.Length];
        Magic.CopyTo(message, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(26), (uint)command);
        BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(30), (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(34), Crc32(payload));
        payload.CopyTo(message, HeaderLength);
        return message;
    }

    /// <summary>Достаёт первое целое сообщение из буфера и удаляет прочитанное.</summary>
    public static Message? TryParse(List<byte> buffer)
    {
        var bytes = buffer.ToArray();
        var start = bytes.AsSpan().IndexOf(Magic);
        if (start < 0 || bytes.Length - start < HeaderLength) return null;
        var head = bytes.AsSpan(start);
        var length = BinaryPrimitives.ReadUInt32LittleEndian(head[30..]);
        if (length > 1_000_000) { buffer.RemoveRange(0, start + Magic.Length); return null; }
        if (head.Length < HeaderLength + length) return null;
        var payload = head.Slice(HeaderLength, (int)length).ToArray();
        buffer.RemoveRange(0, start + HeaderLength + (int)length);
        if (Crc32(payload) != BinaryPrimitives.ReadUInt32LittleEndian(head[34..])) return null;
        return new Message(BinaryPrimitives.ReadUInt32LittleEndian(head[22..]),
            (Command)BinaryPrimitives.ReadUInt32LittleEndian(head[26..]), payload);
    }

    /// <summary>Словарь строк в формате Qt QDataStream.</summary>
    public static byte[] EncodeMap(IReadOnlyList<(string Key, string Value)> pairs)
    {
        var stream = new MemoryStream();
        void Number(uint n)
        {
            Span<byte> b = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(b, n);
            stream.Write(b);
        }
        Number((uint)pairs.Count);
        foreach (var text in pairs.SelectMany(p => new[] { p.Key, p.Value }))
        {
            var bytes = Encoding.BigEndianUnicode.GetBytes(text);
            Number((uint)bytes.Length);
            stream.Write(bytes);
        }
        return stream.ToArray();
    }

    public static Dictionary<string, string> DecodeMap(byte[] data)
    {
        var result = new Dictionary<string, string>();
        var at = 0;
        uint Number()
        {
            var n = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));
            at += 4;
            return n;
        }
        string Text()
        {
            var length = (int)Number();
            var s = Encoding.BigEndianUnicode.GetString(data, at, length);
            at += length;
            return s;
        }
        for (var count = Number(); count > 0; count--)
        {
            var key = Text();
            result[key] = Text();
        }
        return result;
    }

    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }
}
