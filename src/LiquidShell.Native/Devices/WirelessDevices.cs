using System.Runtime.InteropServices;

namespace LiquidShell.Native.Devices;

/// <summary>Вид беспроводного устройства.</summary>
public enum WirelessKind
{
    Other,
    Headphones,
    Speaker,
    Keyboard,
    Mouse,
    Gamepad,
}

/// <summary>Подключённое беспроводное устройство.</summary>
/// <param name="Battery">Заряд в процентах; null, если устройство его не сообщает.</param>
/// <param name="IsRough">Заряд известен только примерно, как у геймпадов Xbox.</param>
public sealed record WirelessDevice(string Id, string Name, WirelessKind Kind, int? Battery, bool IsRough = false);

/// <summary>
/// Беспроводные устройства и их заряд, как в параметрах Bluetooth. Мыши и наушники
/// со своим USB-приёмником Windows о заряде не сообщают, поэтому их здесь нет.
/// </summary>
public static unsafe partial class WirelessDevices
{
    private static readonly PropertyKey Battery = new(new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), 2);
    private static readonly PropertyKey Connected = new(new Guid("83DA6326-97A6-4088-9453-A1923F573B29"), 15);
    private static readonly PropertyKey FriendlyName = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
    private static readonly PropertyKey ClassOfDevice = new(new Guid("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A"), 10);
    private static readonly PropertyKey Appearance = new(new Guid("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A"), 1);

    /// <summary>Подключённые устройства. Вызывать в фоне.</summary>
    public static IReadOnlyList<WirelessDevice> Read()
    {
        var ids = List("BTHENUM").Concat(List("BTHLE")).ToList();
        var levels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var result = new List<WirelessDevice>();
        foreach (var id in ids)
        {
            if (Address(id) is { } address && Number(id, Battery) is { } level and >= 0 and <= 100)
            {
                levels[address] = (int)level; // у наушников заряд хранится не у самого устройства, а у его службы звонков
            }
        }

        foreach (var id in ids.Where(id => id.Contains(@"\DEV_", StringComparison.OrdinalIgnoreCase)))
        {
            if (Number(id, Connected) is null or 0 || Address(id) is not { } address || Text(id, FriendlyName) is not { Length: > 0 } name)
            {
                continue;
            }

            result.Add(new WirelessDevice(
                address, name, KindOf((uint)(Number(id, ClassOfDevice) ?? 0), (uint)(Number(id, Appearance) ?? 0), name),
                levels.TryGetValue(address, out var level) ? level : null));
        }

        for (var i = 0u; i < 4; i++)
        {
            // Проводной геймпад и неизвестный заряд не показываем
            if (XInputGetBatteryInformation(i, 0, out var battery) == 0 && battery.Type is 2 or 3)
            {
                result.Add(new WirelessDevice($"xinput{i}", Tr("Геймпад"), WirelessKind.Gamepad, battery.Level switch { 0 => 5, 1 => 30, 2 => 65, _ => 100 }, true));
            }
        }

        return [.. result.DistinctBy(device => device.Id).OrderBy(device => device.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Адрес Bluetooth из имени устройства: по нему сходятся устройство и его службы.</summary>
    internal static string? Address(string id)
    {
        var device = id.IndexOf(@"\DEV_", StringComparison.OrdinalIgnoreCase);
        if (device >= 0 && id.Length >= device + 17)
        {
            return id.Substring(device + 5, 12).ToUpperInvariant();
        }

        var last = id[(id.LastIndexOf('&') + 1)..];
        return last.Length >= 12 && last.AsSpan(0, 12).IndexOfAnyExcept("0123456789ABCDEFabcdef") < 0 ? last[..12].ToUpperInvariant() : null;
    }

    /// <summary>Вид устройства по его классу Bluetooth, а если класса нет — по названию.</summary>
    internal static WirelessKind KindOf(uint classOfDevice, uint appearance, string name)
    {
        var (major, minor) = ((classOfDevice >> 8) & 0x1F, (classOfDevice >> 2) & 0x3F);
        switch (major)
        {
            case 4:
                return minor is 5 or 7 or 8 ? WirelessKind.Speaker : WirelessKind.Headphones;
            case 5:
                return (minor & 0xF) is 1 or 2 ? WirelessKind.Gamepad : (minor & 0x10) != 0 ? WirelessKind.Keyboard : WirelessKind.Mouse;
        }

        return appearance switch
        {
            0x3C1 => WirelessKind.Keyboard,
            0x3C2 => WirelessKind.Mouse,
            0x3C3 or 0x3C4 => WirelessKind.Gamepad,
            _ when Has("buds", "ear", "head", "наушник") => WirelessKind.Headphones,
            _ when Has("kb", "keyboard", "клавиатур") => WirelessKind.Keyboard,
            _ when Has("mouse", "мышь") => WirelessKind.Mouse,
            _ when Has("controller", "gamepad") => WirelessKind.Gamepad,
            _ => WirelessKind.Other,
        };

        bool Has(params string[] words) => words.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    private static string[] List(string enumerator)
    {
        const uint byEnumerator = 1;
        const uint present = 0x100;
        const uint flags = byEnumerator | present;
        if (CM_Get_Device_ID_List_Size(out var length, enumerator, flags) != 0 || length < 2)
        {
            return [];
        }

        var buffer = new char[length];
        fixed (char* start = buffer)
        {
            return CM_Get_Device_ID_List(enumerator, start, length, flags) == 0
                ? new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries)
                : [];
        }
    }

    private static long? Number(string id, PropertyKey key)
    {
        var data = stackalloc byte[8];
        *(long*)data = 0;
        uint size = 8;
        return CM_Locate_DevNode(out var node, id, 0) == 0 && CM_Get_DevNode_Property(node, key, out _, data, ref size, 0) == 0 ? *(long*)data : null;
    }

    private static string? Text(string id, PropertyKey key)
    {
        const int capacity = 256;
        var data = stackalloc char[capacity];
        uint size = capacity * sizeof(char);
        return CM_Locate_DevNode(out var node, id, 0) == 0 && CM_Get_DevNode_Property(node, key, out _, (byte*)data, ref size, 0) == 0
            ? new string(data, 0, Math.Max(0, (int)(size / sizeof(char)) - 1))
            : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GamepadBattery
    {
        public byte Type;
        public byte Level;
    }

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_List_SizeW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint CM_Get_Device_ID_List_Size(out uint length, string filter, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_ID_ListW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint CM_Get_Device_ID_List(string filter, char* buffer, uint length, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Locate_DevNodeW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint CM_Locate_DevNode(out uint node, string id, uint flags);

    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_PropertyW")]
    private static partial uint CM_Get_DevNode_Property(uint node, in PropertyKey key, out uint type, byte* data, ref uint size, uint flags);

    [LibraryImport("xinput1_4.dll")]
    private static partial uint XInputGetBatteryInformation(uint user, byte device, out GamepadBattery battery);
}