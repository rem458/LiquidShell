using System.Runtime.InteropServices;
using LiquidShell.Core.Safety;
using Microsoft.Win32;

namespace LiquidShell.Native.Shell;

/// <summary>Обои рабочего стола, отдельно на каждом мониторе. Методы медленные, вызывать в фоне.</summary>
public static class DesktopWallpaper
{
    /// <summary>
    /// Windows показывает обычную картинку, а не слайд-шоу, цвет или «Интересное»: их прежний вид
    /// мы вернуть не смогли бы.
    /// </summary>
    public static bool IsPicture => Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Wallpapers", "BackgroundType", 0) is 0 or null;

    /// <summary>Картинки по мониторам; пусто, если узнать их не удалось.</summary>
    public static IReadOnlyList<MonitorWallpaper> Read() => Run<IReadOnlyList<MonitorWallpaper>>(desktop =>
    {
        List<MonitorWallpaper> found = [];
        desktop.GetMonitorDevicePathCount(out var count);
        for (var i = 0u; i < count; i++)
        {
            desktop.GetMonitorDevicePathAt(i, out var monitor);
            if (monitor.Length > 0 && desktop.GetWallpaper(monitor, out var path) >= 0)
            {
                found.Add(new MonitorWallpaper(monitor, path ?? ""));
            }
        }

        return found;
    }, []);

    /// <summary>Ставит одну картинку на все мониторы.</summary>
    public static bool Set(string path) => Run(desktop => desktop.SetWallpaper(null, path) >= 0, false);

    /// <summary>Возвращает прежние картинки, если на рабочем столе всё ещё наша. Выбранную пользователем не трогает.</summary>
    /// <returns>false, если Windows не ответила: попробовать стоит ещё раз.</returns>
    public static bool Restore(WallpaperBackup backup) => Run(desktop =>
    {
        foreach (var (monitor, path) in PlanRestore(backup, monitor => desktop.GetWallpaper(monitor, out var current) >= 0 ? current ?? "" : null))
        {
            _ = desktop.SetWallpaper(monitor.Length > 0 ? monitor : null, path);
        }

        return true;
    }, false);

    /// <summary>
    /// Что и куда вернуть; пустой монитор — сразу все. Общую картинку нужно ставить на все разом: после
    /// установки на отдельный монитор Windows забывает её файл, а вместо него отдаёт программам прошлые обои.
    /// </summary>
    /// <param name="read">Обои монитора сейчас или null, если он отключён: его картинка вернётся вместе с остальными настройками Windows.</param>
    public static IReadOnlyList<MonitorWallpaper> PlanRestore(WallpaperBackup backup, Func<string, string?> read)
    {
        var connected = backup.Original.Select(item => (Item: item, Now: read(item.Monitor))).Where(item => item.Now is not null).ToList();
        var ours = connected.Where(item => Same(item.Now!, backup.Current)).Select(item => item.Item).ToList();
        return ours.Count > 0 && ours.Count == connected.Count && ours[0].Path.Length > 0 && backup.Original.All(item => Same(item.Path, ours[0].Path))
            ? [ours[0] with { Monitor = "" }]
            : ours;

        static bool Same(string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
    }

    private static T Run<T>(Func<IDesktopWallpaper, T> work, T failed)
    {
        try
        {
            return DesktopView.RunSta(() =>
            {
                var desktop = (IDesktopWallpaper)Activator.CreateInstance(
                    Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD"), throwOnError: true)!)!;
                try
                {
                    return work(desktop);
                }
                finally
                {
                    Marshal.FinalReleaseComObject(desktop);
                }
            });
        }
        catch (Exception error) when (error is COMException or InvalidCastException or FileNotFoundException)
        {
            return failed;
        }
    }

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        [PreserveSig]
        int SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor, [MarshalAs(UnmanagedType.LPWStr)] string path);

        [PreserveSig]
        int GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor, [MarshalAs(UnmanagedType.LPWStr)] out string? path);

        void GetMonitorDevicePathAt(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string monitor);

        void GetMonitorDevicePathCount(out uint count);
    }
}
