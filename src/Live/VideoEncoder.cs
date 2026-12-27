using System;
using System.IO;
using System.Runtime.InteropServices;

namespace MiniScreen.Live;

/// <summary>
/// Сжимает кадры в H.264 на видеокарте NVIDIA (nvEncodeAPI64.dll ставится вместе с драйвером).
/// Структуры NVENC большие и почти пустые, поэтому это просто память, а поля пишутся по смещениям
/// из официального nvEncodeAPI.h версии 12.0.
/// </summary>
public sealed unsafe class VideoEncoder : IDisposable
{
    private const uint Api = 12, V1 = 0x7001000C;

    [DllImport("nvEncodeAPI64.dll")] private static extern int NvEncodeAPICreateInstance(byte* list);
    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software, uint flags, IntPtr levels, uint count, uint sdk, out IntPtr device, IntPtr level, IntPtr context);
    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(in Guid id, out IntPtr factory);

    private readonly byte* _api = Zero(2552);
    private readonly byte* _picture = Zero(3360), _lockIn = Zero(1544), _lockOut = Zero(1544);
    private readonly int _width, _height;
    private IntPtr _device, _session, _input, _output;
    private uint _frame;

    /// <exception cref="IOException">Видеокарта не умеет: нужен другой способ сжатия.</exception>
    public VideoEncoder(int width, int height, int fps, int bitsPerSecond)
    {
        (_width, _height) = (width, height);
        try { Open(fps, bitsPerSecond); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or IOException)
        {
            Dispose();
            throw new IOException("Видеокарта не сжимает видео: " + e.Message);
        }
    }

    private void Open(int fps, int bits)
    {
        _device = NvidiaDevice();
        *(uint*)_api = 0x7002000C;
        Check(NvEncodeAPICreateInstance(_api), "вход");

        byte* open = stackalloc byte[1552];
        new Span<byte>(open, 1552).Clear();
        *(uint*)open = V1;
        *(IntPtr*)(open + 8) = _device; // тип устройства 0 — DirectX
        *(uint*)(open + 24) = Api;
        fixed (IntPtr* session = &_session)
            Check(((delegate* unmanaged<byte*, IntPtr*, int>)Function(240))(open, session), "сеанс");

        Guid h264 = new("6BC82762-4E63-4CA4-AA85-1E50F321F6BF"), preset = new("90A7B826-DF06-4862-B9D2-CD6D73A08681");
        const int lowest = 3; // настройка «наименьшая задержка»
        var chosen = new byte[5128];
        fixed (byte* p = chosen)
        {
            var config = p + 8;
            *(uint*)p = 0xF004000C;
            *(uint*)config = 0xF008000C;
            Check(((delegate* unmanaged<IntPtr, Guid, Guid, int, byte*, int>)Function(320))(_session, h264, preset, lowest, p), "настройки");
            *(Guid*)(config + 4) = new Guid("E7CBC309-4F7A-4B89-AF2A-D537C92BE310"); // High
            *(uint*)(config + 20) = uint.MaxValue; // опорный кадр только первый: связь по кабелю без потерь
            *(int*)(config + 24) = 1;              // без B-кадров
            *(uint*)(config + 44) = 2;             // постоянный поток
            *(int*)(config + 60) = *(int*)(config + 64) = bits;
            *(int*)(config + 68) = *(int*)(config + 72) = bits / fps * 3;
            *(uint*)(config + 168) |= 0x1040;      // граница кадра и параметры в самом потоке
            *(uint*)(config + 176) = uint.MaxValue;
            // Ссылаться только на прошлый кадр и сказать об этом в потоке: иначе декодер экрана придерживает лишний кадр.
            *(uint*)(config + 228) = 1;
            *(uint*)(config + 240 + 48) = 1;

            byte* init = stackalloc byte[1808];
            new Span<byte>(init, 1808).Clear();
            *(uint*)init = 0xF005000C;
            *(Guid*)(init + 4) = h264;
            *(Guid*)(init + 20) = preset;
            *(int*)(init + 36) = *(int*)(init + 44) = _width;
            *(int*)(init + 40) = *(int*)(init + 48) = _height;
            *(int*)(init + 52) = fps;
            *(int*)(init + 56) = 1;
            *(int*)(init + 64) = 1;
            *(byte**)(init + 88) = config;
            *(int*)(init + 136) = lowest;
            Check(((delegate* unmanaged<IntPtr, byte*, int>)Function(96))(_session, init), "запуск");
        }

        byte* input = stackalloc byte[776];
        new Span<byte>(input, 776).Clear();
        *(uint*)input = V1;
        *(int*)(input + 4) = _width;
        *(int*)(input + 8) = _height;
        *(uint*)(input + 16) = 0x01000000; // байты B, G, R, A
        Check(Call(104, input), "память кадра");
        _input = *(IntPtr*)(input + 24);

        byte* output = stackalloc byte[776];
        new Span<byte>(output, 776).Clear();
        *(uint*)output = V1;
        Check(Call(120, output), "память потока");
        _output = *(IntPtr*)(output + 16);
    }

    /// <summary>Сжимает один кадр BGRA. Возвращает, сколько байт записано в output начиная с at.</summary>
    public int Encode(byte[] picture, ref byte[] output, int at)
    {
        *(uint*)_lockIn = V1;
        *(IntPtr*)(_lockIn + 8) = _input;
        Check(Call(160, _lockIn), "запись кадра");
        var to = *(byte**)(_lockIn + 16);
        var pitch = *(int*)(_lockIn + 24);
        for (var y = 0; y < _height; y++)
            picture.AsSpan(y * _width * 4, _width * 4).CopyTo(new Span<byte>(to + (long)y * pitch, _width * 4));
        Check(Free(168, _input), "запись кадра");

        *(uint*)_picture = 0xF006000C;
        *(int*)(_picture + 4) = _width;
        *(int*)(_picture + 8) = _height;
        *(int*)(_picture + 12) = pitch;
        *(uint*)(_picture + 16) = _frame == 0 ? 2u : 0; // первый кадр опорный
        *(uint*)(_picture + 20) = _frame;
        *(ulong*)(_picture + 24) = _frame++;
        *(IntPtr*)(_picture + 40) = _input;
        *(IntPtr*)(_picture + 48) = _output;
        *(uint*)(_picture + 64) = 0x01000000;
        *(uint*)(_picture + 68) = 1;
        Check(Call(136, _picture), "сжатие");

        *(uint*)_lockOut = 0x7002000C;
        *(IntPtr*)(_lockOut + 8) = _output;
        Check(Call(144, _lockOut), "чтение потока");
        var size = *(int*)(_lockOut + 36);
        if (output.Length < at + size) Array.Resize(ref output, at + size * 2);
        new Span<byte>(*(byte**)(_lockOut + 56), size).CopyTo(output.AsSpan(at));
        Check(Free(152, _output), "чтение потока");
        return size;
    }

    public void Dispose()
    {
        if (_session != IntPtr.Zero)
        {
            if (_input != IntPtr.Zero) Free(112, _input);
            if (_output != IntPtr.Zero) Free(128, _output);
            ((delegate* unmanaged<IntPtr, int>)Function(224))(_session);
            _session = IntPtr.Zero;
        }
        if (_device != IntPtr.Zero) Marshal.Release(_device);
        _device = IntPtr.Zero;
        foreach (var memory in new[] { (IntPtr)_api, (IntPtr)_picture, (IntPtr)_lockIn, (IntPtr)_lockOut })
            if (!_freed) NativeMemory.Free((void*)memory);
        _freed = true;
    }
    private bool _freed;

    private static byte* Zero(int size) => (byte*)NativeMemory.AllocZeroed((nuint)size);
    private void* Function(int offset) => *(void**)(_api + offset);
    private int Call(int offset, byte* args) => ((delegate* unmanaged<IntPtr, byte*, int>)Function(offset))(_session, args);
    private int Free(int offset, IntPtr item) => ((delegate* unmanaged<IntPtr, IntPtr, int>)Function(offset))(_session, item);

    private static void Check(int result, string step)
    {
        if (result != 0) throw new IOException($"{step}, ошибка {result}");
    }

    // Монитор может висеть на встроенной графике, поэтому карту NVIDIA ищем сами.
    private static IntPtr NvidiaDevice()
    {
        Check(CreateDXGIFactory1(new Guid("770aae78-f26f-4dba-a829-253c83d1b387"), out var factory), "видеокарта");
        try
        {
            var next = (delegate* unmanaged<IntPtr, uint, IntPtr*, int>)(*(void***)factory)[7]; // EnumAdapters
            byte* about = stackalloc byte[304];
            for (uint i = 0; ; i++)
            {
                IntPtr adapter;
                if (next(factory, i, &adapter) != 0) throw new IOException("нет карты NVIDIA");
                try
                {
                    ((delegate* unmanaged<IntPtr, byte*, int>)(*(void***)adapter)[8])(adapter, about); // GetDesc
                    if (*(uint*)(about + 256) != 0x10DE) continue;
                    Check(D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0, IntPtr.Zero, 0, 7, out var device, IntPtr.Zero, IntPtr.Zero), "видеокарта");
                    return device;
                }
                finally { Marshal.Release(adapter); }
            }
        }
        finally { Marshal.Release(factory); }
    }
}
