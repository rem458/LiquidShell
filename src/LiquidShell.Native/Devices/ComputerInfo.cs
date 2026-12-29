using Microsoft.Win32;

namespace LiquidShell.Native.Devices;

/// <summary>Что за компьютер. Серийных номеров и имён здесь нет: снимок этой панели не выдаст ничего личного.</summary>
/// <param name="Model">Модель или пустая строка, если производитель её не записал.</param>
/// <param name="Memory">Гигабайт памяти.</param>
/// <param name="DiskFree">Свободно на диске Windows, байт.</param>
public sealed record ComputerInfo(string Model, string Processor, double Memory, long DiskFree, long DiskSize, string Windows)
{
    /// <summary>Читает сведения. Вызывать в фоне: диск может просыпаться.</summary>
    public static ComputerInfo Read()
    {
        const string bios = @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS";
        const string version = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
        var build = Environment.OSVersion.Version.Build;
        return new ComputerInfo(
            Describe(Text(bios, "SystemManufacturer"), Text(bios, "SystemProductName")),
            Shorten(Text(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString")),
            new LoadMonitor().Read().MemoryTotal, drive.IsReady ? drive.AvailableFreeSpace : 0, drive.IsReady ? drive.TotalSize : 0,
            $"Windows {(build >= 22000 ? 11 : 10)} {Text(version, "DisplayVersion")} ({build})");
    }

    /// <summary>На собранных компьютерах вместо модели стоят заглушки.</summary>
    internal static string Describe(string maker, string model)
    {
        string[] stubs = ["System manufacturer", "System Product Name", "To Be Filled", "Default string", "Not Applicable", "O.E.M."];
        model = stubs.Any(stub => model.Contains(stub, StringComparison.OrdinalIgnoreCase)) ? "" : model;
        maker = stubs.Any(stub => maker.Contains(stub, StringComparison.OrdinalIgnoreCase)) ? "" : maker.Split(' ', ',')[0];
        return model.Length == 0 ? "" : model.StartsWith(maker, StringComparison.OrdinalIgnoreCase) ? model : $"{maker} {model}";
    }

    /// <summary>«12th Gen Intel(R) Core(TM) i5-12400F @ 2.50GHz» → «Intel Core i5-12400F».</summary>
    internal static string Shorten(string processor)
    {
        var text = processor.Replace("(R)", "", StringComparison.OrdinalIgnoreCase).Replace("(TM)", "", StringComparison.OrdinalIgnoreCase);
        text = System.Text.RegularExpressions.Regex.Replace(text, @"@.*$|\b\d+-Core Processor|\bCPU\b|\bProcessor\b|^\d+th Gen", "");
        return string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static string Text(string key, string name) => (Registry.GetValue(key, name, null) as string)?.Trim() ?? "";
}
