using System.Diagnostics;
using Microsoft.Win32;

namespace LiquidShell.Native.Devices;

/// <summary>Программа, которая сейчас пользуется микрофоном или камерой.</summary>
/// <param name="Path">Файл программы; null для программы из Магазина.</param>
/// <param name="Package">Имя пакета программы из Магазина.</param>
public sealed record CapabilityUser(bool IsCamera, string? Path, string? Package);

/// <summary>Кто слушает и смотрит: по тем же записям, что и значок микрофона в самой Windows.</summary>
public static class CapabilityUse
{
    private const string Store = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";

    public static IReadOnlyList<CapabilityUser> Read()
    {
        var result = new List<CapabilityUser>();
        foreach (var (name, isCamera) in ((string, bool)[])[("microphone", false), ("webcam", true)])
        {
            using var store = Registry.CurrentUser.OpenSubKey(Store + name);
            using var desktop = store?.OpenSubKey("NonPackaged");
            result.AddRange(Active(desktop).Select(key => ToPath(key)).Where(IsRunning).Select(path => new CapabilityUser(isCamera, path, null)));
            result.AddRange(Active(store).Select(key => new CapabilityUser(isCamera, null, key)));
        }

        return result;
    }

    /// <summary>В имени раздела вместо обратной косой черты стоит решётка.</summary>
    internal static string ToPath(string key) => key.Replace('#', '\\');

    /// <summary>Пока программа пользуется устройством, время окончания равно нулю.</summary>
    private static IEnumerable<string> Active(RegistryKey? store)
    {
        foreach (var name in store?.GetSubKeyNames() ?? [])
        {
            using var key = store!.OpenSubKey(name);
            if (key?.GetValue("LastUsedTimeStart") is long and > 0 && key.GetValue("LastUsedTimeStop") is 0L)
            {
                yield return name;
            }
        }
    }

    /// <summary>Если программа упала, запись об окончании не появится никогда.</summary>
    private static bool IsRunning(string path)
    {
        var processes = Process.GetProcessesByName(System.IO.Path.GetFileNameWithoutExtension(path));
        Array.ForEach(processes, process => process.Dispose());
        return processes.Length > 0;
    }
}