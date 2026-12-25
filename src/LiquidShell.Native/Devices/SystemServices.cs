using System.Runtime.InteropServices;
using Microsoft.Win32;
using Windows.Devices.Radios;
using Windows.Media.Control;
using Windows.Networking.Connectivity;

namespace LiquidShell.Native.Devices;

/// <summary>Вид подключения к сети.</summary>
public enum NetworkKind
{
    None,
    Ethernet,
    Wifi,
    Cellular,
}

/// <summary>Состояние сети. <paramref name="Bars"/> — уровень сигнала от 0 до 5.</summary>
public sealed record NetworkState(NetworkKind Kind, string Name, int Bars);

/// <summary>Беспроводной модуль; <paramref name="Exists"/> — есть ли он в компьютере.</summary>
public sealed record RadioStatus(bool Exists, bool IsOn);

/// <summary>Что сейчас играет.</summary>
public sealed record MediaState(string Title, string Artist, bool IsPlaying);

/// <summary>Загрузка компьютера в долях от 0 до 1.</summary>
public sealed record LoadState(float Processor, float Memory, double MemoryUsed, double MemoryTotal);

/// <summary>Сеть и беспроводные модули.</summary>
public static class NetworkService
{
    public static NetworkState GetState()
    {
        var profile = NetworkInformation.GetInternetConnectionProfile();
        if (profile is null)
        {
            return new NetworkState(NetworkKind.None, Tr("Нет подключения"), 0);
        }

        const uint ethernet = 6;
        var kind = profile.IsWlanConnectionProfile ? NetworkKind.Wifi
            : profile.IsWwanConnectionProfile ? NetworkKind.Cellular
            : profile.NetworkAdapter?.IanaInterfaceType == ethernet ? NetworkKind.Ethernet
            : NetworkKind.Ethernet;
        return new NetworkState(kind, profile.ProfileName, profile.GetSignalBars() ?? 0);
    }

    public static (RadioStatus Wifi, RadioStatus Bluetooth) GetRadios()
    {
        var radios = Radio.GetRadiosAsync().AsTask().GetAwaiter().GetResult();
        return (Status(RadioKind.WiFi), Status(RadioKind.Bluetooth));

        RadioStatus Status(RadioKind kind) =>
            radios.FirstOrDefault(radio => radio.Kind == kind) is { } found
                ? new RadioStatus(true, found.State == RadioState.On)
                : new RadioStatus(false, false);
    }

    /// <summary>Включает или выключает модуль, как переключатель в параметрах Windows.</summary>
    public static void SetRadio(bool bluetooth, bool on)
    {
        var kind = bluetooth ? RadioKind.Bluetooth : RadioKind.WiFi;
        Radio.RequestAccessAsync().AsTask().GetAwaiter().GetResult();
        foreach (var radio in Radio.GetRadiosAsync().AsTask().GetAwaiter().GetResult())
        {
            if (radio.Kind == kind)
            {
                radio.SetStateAsync(on ? RadioState.On : RadioState.Off).AsTask().GetAwaiter().GetResult();
            }
        }
    }
}

/// <summary>Проигрыватели, которые сообщают Windows о себе: браузеры, Spotify и другие.</summary>
public static class MediaService
{
    public static MediaState? GetState()
    {
        if (Session() is not { } session)
        {
            return null;
        }

        var properties = session.TryGetMediaPropertiesAsync().AsTask().GetAwaiter().GetResult();
        return string.IsNullOrWhiteSpace(properties?.Title)
            ? null
            : new MediaState(
                properties.Title, properties.Artist ?? "",
                session.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing);
    }

    public static void TogglePlay() => Session()?.TryTogglePlayPauseAsync().AsTask().GetAwaiter().GetResult();

    public static void Next() => Session()?.TrySkipNextAsync().AsTask().GetAwaiter().GetResult();

    public static void Previous() => Session()?.TrySkipPreviousAsync().AsTask().GetAwaiter().GetResult();

    private static GlobalSystemMediaTransportControlsSession? Session() =>
        GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().GetAwaiter().GetResult()?.GetCurrentSession();
}

/// <summary>Заряд аккумулятора.</summary>
/// <param name="IsSaving">В Windows включена экономия заряда.</param>
public sealed record BatteryState(int Percent, bool IsCharging, bool IsSaving = false);

/// <summary>Питание компьютера.</summary>
public static partial class PowerService
{
    /// <returns>null, если аккумулятора нет.</returns>
    public static BatteryState? GetBattery()
    {
        const byte noBattery = 128;
        const byte unknown = 255;
        return GetSystemPowerStatus(out var status) && status.Flag < noBattery && status.Percent != unknown
            ? new BatteryState(status.Percent, status.PluggedIn == 1, status.Saver == 1)
            : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte PluggedIn;
        public byte Flag;
        public byte Percent;
        public byte Saver;
        public int Lifetime;
        public int FullLifetime;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out PowerStatus status);
}

/// <summary>Загрузка процессора и памяти. Процессор считается между двумя вызовами.</summary>
public sealed unsafe partial class LoadMonitor
{
    private ulong _idle;
    private ulong _total;

    public LoadState Read()
    {
        GetSystemTimes(out var idle, out var kernel, out var user);
        var total = kernel + user; // время ядра уже включает простой
        var span = total - _total;
        var processor = _total == 0 || span == 0 ? 0f : 1f - ((idle - _idle) / (float)span);
        (_idle, _total) = (idle, total);

        var memory = new MemoryStatus { Size = (uint)sizeof(MemoryStatus) };
        GlobalMemoryStatusEx(ref memory);
        const double gigabyte = 1024d * 1024 * 1024;
        return new LoadState(
            Math.Clamp(processor, 0f, 1f), memory.Load / 100f,
            (memory.TotalPhysical - memory.AvailablePhysical) / gigabyte, memory.TotalPhysical / gigabyte);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Size;
        public uint Load;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtended;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatus status);
}

/// <summary>
/// Яркость монитора по кабелю (DDC/CI). Обмен медленный, до десятых долей секунды,
/// поэтому вызывать только в фоне. Не каждый монитор это поддерживает.
/// </summary>
public static unsafe partial class BrightnessService
{
    private static readonly Lock Gate = new();

    /// <returns>Яркость от 0 до 1 или null, если монитор не отвечает.</returns>
    public static float? Get() => WithMonitor<float?>(monitor =>
        GetMonitorBrightness(monitor, out var min, out var current, out var max) && max > min
            ? (current - min) / (float)(max - min)
            : null);

    public static void Set(float level) => WithMonitor(monitor =>
    {
        if (GetMonitorBrightness(monitor, out var min, out _, out var max) && max > min)
        {
            SetMonitorBrightness(monitor, min + (uint)MathF.Round(Math.Clamp(level, 0f, 1f) * (max - min)));
        }

        return true;
    });

    private static T? WithMonitor<T>(Func<nint, T> action)
    {
        lock (Gate)
        {
            var monitor = Win32.MonitorFromPoint(default, 1);
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out var count) || count == 0)
            {
                return default;
            }

            var monitors = new PhysicalMonitor[count];
            fixed (PhysicalMonitor* pointer = monitors)
            {
                if (!GetPhysicalMonitorsFromHMONITOR(monitor, count, pointer))
                {
                    return default;
                }

                try
                {
                    return action(monitors[0].Handle);
                }
                finally
                {
                    DestroyPhysicalMonitors(count, pointer);
                }
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct PhysicalMonitor
    {
        public nint Handle;
        public fixed char Description[128];
    }

    [LibraryImport("dxva2.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint monitor, out uint count);

    [LibraryImport("dxva2.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetPhysicalMonitorsFromHMONITOR(nint monitor, uint count, PhysicalMonitor* monitors);

    [LibraryImport("dxva2.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyPhysicalMonitors(uint count, PhysicalMonitor* monitors);

    [LibraryImport("dxva2.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorBrightness(nint monitor, out uint min, out uint current, out uint max);

    [LibraryImport("dxva2.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetMonitorBrightness(nint monitor, uint value);
}

/// <summary>Тёмная и светлая тема Windows.</summary>
public static unsafe class AppearanceService
{
    private const string Key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static bool IsDark => Registry.GetValue(Key, "AppsUseLightTheme", 1) is 0;

    public static void SetDark(bool dark)
    {
        Registry.SetValue(Key, "AppsUseLightTheme", dark ? 0 : 1);
        Registry.SetValue(Key, "SystemUsesLightTheme", dark ? 0 : 1);
        fixed (char* name = "ImmersiveColorSet")
        {
            const uint settingChange = 0x001A;
            const nint everyone = 0xFFFF;
            Win32.SendMessageTimeout(everyone, settingChange, 0, (nint)name, 2, 200, out _);
        }
    }
}
