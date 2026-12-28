using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace MiniScreen.App;

/// <summary>Выход звука Windows по умолчанию: список и выбор (для переключения на телевизор и обратно).</summary>
public static class Sound
{
    public sealed record Output(string Id, string Name, bool Default);

    /// <summary>Название выхода, на который переключили бы; пусто — такого нет.</summary>
    /// <param name="tv">Часть названия телевизора; null — вернуться на прежний выход.</param>
    public static string Find(string? tv, Settings settings) => Pick(tv, settings)?.Name ?? "";

    public static string Use(string? tv, Settings settings)
    {
        var outputs = All();
        if (Pick(tv, settings) is not { } wanted) return "";
        if (tv is not null && outputs.FirstOrDefault(o => o.Default) is { } now && now.Id != wanted.Id) (settings.MainSound, settings.MainSoundId) = (now.Name, now.Id);
        try
        {
            var policy = (IPolicyConfig)new PolicyConfig();
            for (var role = 0; role < 3; role++) Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(wanted.Id, role));
            return wanted.Name;
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { Console.Error.WriteLine($"Звук: {e.Message}"); return ""; }
    }

    private static Output? Pick(string? tv, Settings settings)
    {
        var outputs = All();
        if (tv is not null) return outputs.FirstOrDefault(o => o.Name.Contains(tv, StringComparison.OrdinalIgnoreCase));
        // Прежний выход ищем по номеру устройства, потом по названию. После переустановки драйвера Windows
        // меняет номер и дописывает в название «2- »: такое название считаем тем же.
        return outputs.FirstOrDefault(o => o.Id == settings.MainSoundId)
            ?? outputs.FirstOrDefault(o => o.Name == settings.MainSound)
            ?? outputs.FirstOrDefault(o => Plain(o.Name) == Plain(settings.MainSound));
    }

    private static string Plain(string name) => System.Text.RegularExpressions.Regex.Replace(name, @"\(\d+- ", "(");

    public static List<Output> All()
    {
        var list = new List<Output>();
        try
        {
            var devices = (IDeviceEnumerator)new DeviceEnumerator();
            var chosen = devices.GetDefaultAudioEndpoint(0, 0, out var main) == 0 && main.GetId(out var id) == 0 ? id : "";
            Marshal.ThrowExceptionForHR(devices.EnumAudioEndpoints(0, 1, out var all)); // только включённые выходы
            all.GetCount(out var count);
            var key = new PropertyKey { Set = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 }; // полное название
            for (var i = 0; i < count; i++)
            {
                if (all.Item(i, out var device) != 0 || device.GetId(out var found) != 0 || device.OpenPropertyStore(0, out var store) != 0) continue;
                if (store.GetValue(ref key, out var value) != 0 || value.Type != 31) continue;
                list.Add(new Output(found, Marshal.PtrToStringUni(value.Pointer) ?? "", found == chosen));
                PropVariantClear(ref value);
            }
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { Console.Error.WriteLine($"Звук: {e.Message}"); }
        return list;
    }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);
    [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid Set; public int Id; }
    [StructLayout(LayoutKind.Sequential)] private struct PropVariant { public ushort Type, A, B, C; public IntPtr Pointer, Extra; }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class DeviceEnumerator { }
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] private class PolicyConfig { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int states, out IDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceCollection
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int Item(int index, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetAt(int index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    // Интерфейс Windows без документации, но неизменный с Windows 7: им пользуются все переключатели звука.
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        void GetMixFormat(); void GetDeviceFormat(); void ResetDeviceFormat(); void SetDeviceFormat(); void GetProcessingPeriod();
        void SetProcessingPeriod(); void GetShareMode(); void SetShareMode(); void GetPropertyValue(); void SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
    }
}
