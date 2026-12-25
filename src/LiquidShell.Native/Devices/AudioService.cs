using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LiquidShell.Native.Devices;

/// <summary>Устройство вывода звука.</summary>
public sealed record AudioOutput(string Id, string Name, bool IsDefault);

/// <summary>Громкость одной программы.</summary>
public sealed record AudioSession(int ProcessId, string Name, string? Path, float Volume, bool Muted);

/// <summary>Общая громкость: уровень от 0 до 1.</summary>
public sealed record AudioState(bool Available, float Volume, bool Muted, string DeviceName);

/// <summary>
/// Громкость, программы со звуком и выбор устройства вывода (Core Audio).
/// Методы не привязаны к потоку, но обращаются к службе звука, поэтому
/// списки лучше запрашивать в фоне.
/// </summary>
public static class AudioService
{
    private const int Render = 0;
    private const int Capture = 1;
    private const int Multimedia = 1;
    private const int ActiveDevices = 1;
    private const int AllContexts = 23;

    private static readonly PropertyKey DeviceDescription = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 2);
    private static readonly PropertyKey InterfaceName = new(new Guid("026e516e-b814-414b-83cd-856d6fef4822"), 2);

    public static AudioState GetState()
    {
        if (DefaultDevice() is not { } device)
        {
            return new AudioState(false, 0f, true, Tr("Нет устройства"));
        }

        var volume = Activate<IAudioEndpointVolume>(device);
        volume.GetMasterVolumeLevelScalar(out var level);
        volume.GetMute(out var muted);
        return new AudioState(true, level, muted, DeviceName(device));
    }

    public static void SetVolume(float level)
    {
        if (DefaultDevice() is { } device)
        {
            var volume = Activate<IAudioEndpointVolume>(device);
            var context = Guid.Empty;
            volume.SetMasterVolumeLevelScalar(Math.Clamp(level, 0f, 1f), ref context);
            if (level > 0f)
            {
                volume.SetMute(false, ref context);
            }
        }
    }

    public static void SetMuted(bool muted)
    {
        if (DefaultDevice() is { } device)
        {
            var context = Guid.Empty;
            Activate<IAudioEndpointVolume>(device).SetMute(muted, ref context);
        }
    }

    /// <summary>Выключен ли микрофон по умолчанию; null, если микрофона нет.</summary>
    public static bool? IsMicrophoneMuted()
    {
        if (CreateEnumerator().GetDefaultAudioEndpoint(Capture, Multimedia, out var device) < 0)
        {
            return null;
        }

        Activate<IAudioEndpointVolume>(device).GetMute(out var muted);
        return muted;
    }

    /// <summary>Включает микрофон по умолчанию, если его выключила не эта программа.</summary>
    public static void UnmuteDefaultMicrophone()
    {
        if (CreateEnumerator().GetDefaultAudioEndpoint(Capture, Multimedia, out var device) >= 0)
        {
            var context = Guid.Empty;
            Activate<IAudioEndpointVolume>(device).SetMute(false, ref context);
        }
    }

    /// <summary>Включённые сейчас микрофоны.</summary>
    public static IReadOnlyList<string> LiveMicrophones() =>
        [.. Microphones().Where(item => !item.Muted).Select(item => item.Id)];

    /// <summary>Выключает микрофоны сразу для всех программ.</summary>
    public static void MuteMicrophones(IReadOnlyList<string> ids) => SetMicrophones(ids, true);

    public static void UnmuteMicrophones(IReadOnlyList<string> ids) => SetMicrophones(ids, false);

    private static void SetMicrophones(IReadOnlyList<string> ids, bool muted)
    {
        var context = Guid.Empty;
        foreach (var microphone in Microphones().Where(item => ids.Contains(item.Id)))
        {
            microphone.Volume.SetMute(muted, ref context);
        }
    }

    private static List<(string Id, bool Muted, IAudioEndpointVolume Volume)> Microphones()
    {
        var result = new List<(string, bool, IAudioEndpointVolume)>();
        CreateEnumerator().EnumAudioEndpoints(Capture, ActiveDevices, out var devices);
        devices.GetCount(out var count);
        for (var i = 0; i < count; i++)
        {
            devices.Item(i, out var device);
            device.GetId(out var id);
            var volume = Activate<IAudioEndpointVolume>(device);
            volume.GetMute(out var muted);
            result.Add((id, muted, volume));
        }

        return result;
    }

    public static IReadOnlyList<AudioOutput> GetOutputs()
    {
        var enumerator = CreateEnumerator();
        var current = DefaultDevice();
        var currentId = "";
        current?.GetId(out currentId);
        enumerator.EnumAudioEndpoints(Render, ActiveDevices, out var devices);
        devices.GetCount(out var count);
        var result = new List<AudioOutput>();
        for (var i = 0; i < count; i++)
        {
            devices.Item(i, out var device);
            device.GetId(out var id);
            result.Add(new AudioOutput(id, DeviceName(device), id == currentId));
        }

        return result;
    }

    /// <summary>
    /// Выбирает устройство вывода. Открытого способа Windows не даёт,
    /// используется тот же внутренний интерфейс, что и у самой панели звука.
    /// </summary>
    public static void SetOutput(string id)
    {
        var policy = (IPolicyConfig)new PolicyConfigClient();
        for (var role = 0; role < 3; role++)
        {
            Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(id, role));
        }
    }

    public static IReadOnlyList<AudioSession> GetSessions()
    {
        var result = new Dictionary<int, AudioSession>();
        foreach (var (control, processId) in Sessions())
        {
            var volume = (ISimpleAudioVolume)control;
            volume.GetMasterVolume(out var level);
            volume.GetMute(out var muted);
            try
            {
                using var process = Process.GetProcessById(processId);
                var path = ProcessPath.Get(processId);
                result[processId] = new AudioSession(processId, FriendlyName(process, path), path, level, muted);
            }
            catch (ArgumentException)
            {
                // Программа только что закрылась
            }
        }

        return [.. result.Values.OrderBy(session => session.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public static void SetSessionVolume(int processId, float level)
    {
        foreach (var (control, owner) in Sessions())
        {
            if (owner == processId)
            {
                var volume = (ISimpleAudioVolume)control;
                var context = Guid.Empty;
                volume.SetMasterVolume(Math.Clamp(level, 0f, 1f), ref context);
                volume.SetMute(false, ref context);
            }
        }
    }

    private static IEnumerable<(IAudioSessionControl2 Control, int ProcessId)> Sessions()
    {
        if (DefaultDevice() is not { } device)
        {
            yield break;
        }

        Activate<IAudioSessionManager2>(device).GetSessionEnumerator(out var sessions);
        sessions.GetCount(out var count);
        for (var i = 0; i < count; i++)
        {
            sessions.GetSession(i, out var control);
            control.GetState(out var state);
            control.GetProcessId(out var processId);
            const int expired = 2;
            if (state != expired && processId != 0 && control.IsSystemSoundsSession() != 0)
            {
                yield return (control, processId);
            }
        }
    }

    private static string FriendlyName(Process process, string? path)
    {
        try
        {
            if (path is not null && FileVersionInfo.GetVersionInfo(path).FileDescription is { Length: > 0 } description)
            {
                return description;
            }
        }
        catch (FileNotFoundException)
        {
            // Имени процесса достаточно
        }

        return process.ProcessName;
    }

    private static IMMDeviceEnumerator CreateEnumerator() => (IMMDeviceEnumerator)new MMDeviceEnumerator();

    private static IMMDevice? DefaultDevice() =>
        CreateEnumerator().GetDefaultAudioEndpoint(Render, Multimedia, out var device) >= 0 ? device : null;

    private static T Activate<T>(IMMDevice device)
    {
        var id = typeof(T).GUID;
        device.Activate(ref id, AllContexts, 0, out var instance);
        return (T)instance;
    }

    private static string DeviceName(IMMDevice device)
    {
        device.OpenPropertyStore(0, out var properties);
        var description = Read(properties, DeviceDescription);
        var adapter = Read(properties, InterfaceName);
        return adapter.Length > 0 && adapter != description ? $"{description} ({adapter})" : description;
    }

    private static string Read(IPropertyStore properties, PropertyKey key)
    {
        properties.GetValue(ref key, out var value);
        try
        {
            const ushort unicodeString = 31;
            return value.Type == unicodeString ? Marshal.PtrToStringUni(value.Pointer) ?? "" : "";
        }
        finally
        {
            _ = PropVariantClear(ref value);
        }
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropertyValue value);
}

/// <summary>Полный путь к программе по номеру процесса.</summary>
public static unsafe class ProcessPath
{
    private const uint QueryLimitedInformation = 0x1000;

    public static string? Get(int processId)
    {
        var process = Win32.OpenProcess(QueryLimitedInformation, false, processId);
        if (process == 0)
        {
            return null;
        }

        try
        {
            const int capacity = 1024;
            var path = stackalloc char[capacity];
            uint length = capacity;
            return Win32.QueryFullProcessImageName(process, 0, path, ref length) ? new string(path, 0, (int)length) : null;
        }
        finally
        {
            Win32.CloseHandle(process);
        }
    }

    /// <summary>Идентификатор приложения из пакета или null для обычной программы.</summary>
    public static string? GetPackagedId(int processId)
    {
        var process = Win32.OpenProcess(QueryLimitedInformation, false, processId);
        if (process == 0)
        {
            return null;
        }

        try
        {
            const int capacity = 256;
            var id = stackalloc char[capacity];
            uint length = capacity;
            return Win32.GetApplicationUserModelId(process, ref length, id) == 0 ? new string(id) : null;
        }
        finally
        {
            Win32.CloseHandle(process);
        }
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal struct PropertyKey(Guid format, int id)
{
    public Guid Format = format;
    public int Id = id;
}

[StructLayout(LayoutKind.Sequential)]
internal struct PropertyValue
{
    public ushort Type;
    public ushort Reserved1;
    public ushort Reserved2;
    public ushort Reserved3;
    public nint Pointer;
    public nint Extra;
}

[ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    void GetCount(out int count);

    void GetAt(int index, out PropertyKey key);

    void GetValue(ref PropertyKey key, out PropertyValue value);

    void SetValue(ref PropertyKey key, ref PropertyValue value);

    void Commit();
}

[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
internal class MMDeviceEnumerator;

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    void EnumAudioEndpoints(int flow, int states, out IMMDeviceCollection devices);

    [PreserveSig]
    int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
}

[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceCollection
{
    void GetCount(out int count);

    void Item(int index, out IMMDevice device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    void Activate(ref Guid id, int context, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object instance);

    void OpenPropertyStore(int access, out IPropertyStore properties);

    void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
}

[ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioEndpointVolume
{
    void RegisterControlChangeNotify(nint callback);

    void UnregisterControlChangeNotify(nint callback);

    void GetChannelCount(out int count);

    void SetMasterVolumeLevel(float decibels, ref Guid context);

    void SetMasterVolumeLevelScalar(float level, ref Guid context);

    void GetMasterVolumeLevel(out float decibels);

    void GetMasterVolumeLevelScalar(out float level);

    void SetChannelVolumeLevel(int channel, float decibels, ref Guid context);

    void SetChannelVolumeLevelScalar(int channel, float level, ref Guid context);

    void GetChannelVolumeLevel(int channel, out float decibels);

    void GetChannelVolumeLevelScalar(int channel, out float level);

    void SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid context);

    void GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
}

[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionManager2
{
    void GetAudioSessionControl(nint session, int flags, out nint control);

    void GetSimpleAudioVolume(nint session, int flags, out nint volume);

    void GetSessionEnumerator(out IAudioSessionEnumerator sessions);
}

[ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionEnumerator
{
    void GetCount(out int count);

    void GetSession(int index, out IAudioSessionControl2 control);
}

[ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionControl2
{
    void GetState(out int state);

    void GetDisplayName(out nint name);

    void SetDisplayName(nint name, ref Guid context);

    void GetIconPath(out nint path);

    void SetIconPath(nint path, ref Guid context);

    void GetGroupingParam(out Guid group);

    void SetGroupingParam(ref Guid group, ref Guid context);

    void RegisterAudioSessionNotification(nint callback);

    void UnregisterAudioSessionNotification(nint callback);

    void GetSessionIdentifier(out nint id);

    void GetSessionInstanceIdentifier(out nint id);

    [PreserveSig]
    int GetProcessId(out int processId);

    [PreserveSig]
    int IsSystemSoundsSession();
}

[ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISimpleAudioVolume
{
    void SetMasterVolume(float level, ref Guid context);

    void GetMasterVolume(out float level);

    void SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid context);

    void GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
}

[ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
internal class PolicyConfigClient;

[ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPolicyConfig
{
    void GetMixFormat();

    void GetDeviceFormat();

    void ResetDeviceFormat();

    void SetDeviceFormat();

    void GetProcessingPeriod();

    void SetProcessingPeriod();

    void GetShareMode();

    void SetShareMode();

    void GetPropertyValue();

    void SetPropertyValue();

    [PreserveSig]
    int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
}
