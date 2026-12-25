using System.Diagnostics;
using LiquidShell.Core.Rules;
using LiquidShell.Native.Shell;
using Microsoft.Win32;

namespace LiquidShell.Native.Devices;

/// <summary>Ночной свет Windows: включается сразу, без окна параметров.</summary>
public static class NightLight
{
    private const string Store = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current";
    private const string Name = "windows.data.bluelightreduction.bluelightreductionstate";

    /// <returns>null, если ночной свет на этом компьютере ни разу не настраивали или Windows хранит его иначе.</returns>
    public static bool? IsOn => Records().Select(path => NightLightState.Read(Load(path))).OfType<NightLightState>().MaxBy(state => state.Time)?.IsOn;

    /// <returns>false, если переключить не удалось.</returns>
    public static bool Set(bool on)
    {
        // Новые Windows хранят состояние и общее, и своё для каждого монитора: менять нужно вместе
        var done = false;
        foreach (var path in Records())
        {
            if (NightLightState.Change(Load(path), on, DateTimeOffset.UtcNow.ToUnixTimeSeconds()) is { } data)
            {
                using var key = Registry.CurrentUser.OpenSubKey(path, writable: true);
                key?.SetValue("Data", data, RegistryValueKind.Binary);
                done |= key is not null;
            }
        }

        return done;
    }

    private static byte[] Load(string path)
    {
        using var key = Registry.CurrentUser.OpenSubKey(path);
        return key?.GetValue("Data") as byte[] ?? [];
    }

    private static List<string> Records()
    {
        using var store = Registry.CurrentUser.OpenSubKey(Store);
        return [.. (store?.GetSubKeyNames() ?? [])
            .Where(name => name.EndsWith('$' + Name, StringComparison.OrdinalIgnoreCase) || name.EndsWith('$' + Name + "perdevice", StringComparison.OrdinalIgnoreCase))
            .Select(name => $@"{Store}\{name}\{name[(name.IndexOf('$') + 1)..]}")];
    }
}

/// <summary>Помощник из состава Windows: лупа, диктор, экранная клавиатура, субтитры.</summary>
/// <param name="File">Программа в папке System32.</param>
/// <param name="StopKeys">Сочетание, которым её закрывает сама Windows. Пусто — достаточно попросить окно закрыться.</param>
public sealed record SystemHelper(string Title, string File, params byte[] StopKeys)
{
    public static SystemHelper Captions { get; } = new(Tr("Живые субтитры"), "LiveCaptions.exe"); // Win+Ctrl+L их открывает, но не закрывает

    public static SystemHelper Magnifier { get; } = new(Tr("Лупа"), "Magnify.exe", Keyboard.Windows, 0x1B);

    public static SystemHelper Narrator { get; } = new(Tr("Экранный диктор"), "Narrator.exe", Keyboard.Windows, Keyboard.Control, 0x0D);

    public static SystemHelper ScreenKeyboard { get; } = new(Tr("Экранная клавиатура"), "osk.exe", Keyboard.Windows, Keyboard.Control, (byte)'O');

    private string FullPath => Path.Combine(Environment.SystemDirectory, File);

    public bool Exists => System.IO.File.Exists(FullPath);

    public bool IsRunning => Find(_ => { }) > 0;

    /// <summary>Запускает помощника, а работающего закрывает.</summary>
    public void Toggle()
    {
        if (StopKeys.Length > 0 && IsRunning)
        {
            Keyboard.Press(StopKeys);
        }
        else if (StopKeys.Length > 0 || Find(process => process.CloseMainWindow()) == 0)
        {
            Process.Start(new ProcessStartInfo(FullPath) { UseShellExecute = true })?.Dispose();
        }
    }

    /// <returns>Сколько копий работает.</returns>
    private int Find(Action<Process> act)
    {
        var found = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(File));
        foreach (var process in found)
        {
            using (process)
            {
                act(process);
            }
        }

        return found.Length;
    }
}
