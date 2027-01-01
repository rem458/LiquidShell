using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LiquidShell.Core.Desktop;
using LiquidShell.Native.Windows;

namespace LiquidShell.Native.Shell;

/// <summary>То, от чего Проводник переставляет значки: мониторы, свободное место на основном и само окно со значками.</summary>
public sealed record DesktopSetting(nint List, string Screens, NativeRect Work);

/// <summary>Как стоят значки.</summary>
/// <param name="AutoArrange">Значки выстраивает сам Проводник, переставлять их бесполезно.</param>
public sealed record IconSnapshot(DesktopSetting Setting, DesktopPlace Place, bool AutoArrange, IReadOnlyList<IconSpot> Icons);

public static unsafe partial class DesktopView
{
    /// <summary>Быстрая проверка: Проводник о ней не знает.</summary>
    /// <returns>null, если рабочего стола сейчас нет.</returns>
    public static DesktopSetting? Setting()
    {
        var list = IconList();
        return list == 0 ? null : new DesktopSetting(list, string.Join(' ', Monitors().Select(item => Text(item.Bounds)).Order(StringComparer.Ordinal)), Primary().WorkArea);
    }

    /// <summary>Места всех значков. Медленно, вызывать в фоне.</summary>
    /// <returns>null, если Проводник не отвечает или всё меняется прямо сейчас.</returns>
    public static IconSnapshot? ReadSpots()
    {
        try
        {
            return Setting() is { } setting && RunSta(() => ReadSpots(setting)) is var snapshot && setting == Setting() ? snapshot : null;
        }
        catch (Exception error) when (error is COMException or InvalidCastException)
        {
            return null;
        }
    }

    /// <summary>Переставляет значки. Остальные не трогает.</summary>
    public static void Place(IReadOnlyList<IconSpot> spots)
    {
        if (spots.Count == 0 || IconList() is var list && (list == 0 || !Win32.GetWindowRect(list, out _)))
        {
            return;
        }

        try
        {
            RunSta(() =>
            {
                Win32.GetWindowRect(list, out var origin);
                var places = spots.ToDictionary(spot => spot.Name, spot => new NativePoint { X = spot.X - origin.Left, Y = spot.Y - origin.Top });
                var view = (IFolderView2)Find();
                List<nint> items = [];
                List<NativePoint> points = [];
                for (var i = 0; i < view.ItemCount(allItems: 2); i++)
                {
                    if (NameOf(view, i) is { } name && places.TryGetValue(name, out var point))
                    {
                        items.Add(view.Item(i));
                        points.Add(point);
                    }
                }

                const uint position = 0x80; // выделение не меняется
                var result = view.SelectAndPositionItems((uint)items.Count, [.. items], [.. points], position);
                items.ForEach(Marshal.FreeCoTaskMem);
                Marshal.ReleaseComObject(view);
                Marshal.ThrowExceptionForHR(result);
                return true;
            });
        }
        catch (Exception error) when (error is COMException or InvalidCastException)
        {
            // Проводник перезапускается: вызывающий посмотрит на значки ещё раз
        }
    }

    private static IconSnapshot ReadSpots(DesktopSetting setting)
    {
        Win32.GetWindowRect(setting.List, out var origin);
        var primary = Primary().Bounds;
        var others = Monitors().Select(item => item.Bounds).Where(bounds => bounds.Left != primary.Left || bounds.Top != primary.Top).ToArray();
        var view = (IFolderView2)Find();
        view.GetSpacing(out var step);
        List<IconSpot> icons = [];
        for (int i = 0, count = view.ItemCount(allItems: 2); i < count; i++)
        {
            if (NameOf(view, i) is not { } name)
            {
                continue; // значок только что удалили
            }

            var item = view.Item(i);
            view.GetItemPosition(item, out var point);
            Marshal.FreeCoTaskMem(item);
            var (x, y) = (origin.Left + point.X, origin.Top + point.Y);
            var (middleX, middleY) = (x + (step.X / 2), y + (step.Y / 2));
            icons.Add(new IconSpot(name, x, y, others.Any(bounds =>
                middleX >= bounds.Left && middleX < bounds.Right && middleY >= bounds.Top && middleY < bounds.Bottom)));
        }

        var arranged = (view.GetCurrentFolderFlags() & AutoArrangeFlag) != 0;
        Marshal.ReleaseComObject(view);
        var work = setting.Work;
        return new IconSnapshot(
            setting, new DesktopPlace($"{setting.Screens} {step.X}x{step.Y}", work.Left, work.Top, work.Width, work.Height, step.X, step.Y), arranged, icons);
    }

    private static string? NameOf(IFolderView2 view, int index)
    {
        const int fullName = unchecked((int)0x80028000); // одинаковые названия бывают в личной и общей папках
        if (view.GetItem(index, typeof(ISelectedItem).GUID, out var item) < 0 || item is null)
        {
            return null;
        }

        var result = item.GetDisplayName(fullName, out var name);
        Marshal.ReleaseComObject(item);
        return result < 0 ? null : name;
    }

    private static string Text(NativeRect bounds) => $"{bounds.Left},{bounds.Top},{bounds.Width}x{bounds.Height}";

    private static Win32.MonitorInfo Primary()
    {
        const uint primary = 1;
        return Info(Win32.MonitorFromPoint(default, primary));
    }

    private static Win32.MonitorInfo Info(nint monitor)
    {
        var info = new Win32.MonitorInfo { Size = (uint)sizeof(Win32.MonitorInfo) };
        Win32.GetMonitorInfo(monitor, ref info);
        return info;
    }

    private static List<Win32.MonitorInfo> Monitors()
    {
        var found = new List<Win32.MonitorInfo>();
        var handle = GCHandle.Alloc(found);
        EnumDisplayMonitors(0, null, &Add, GCHandle.ToIntPtr(handle));
        handle.Free();
        return found;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int Add(nint monitor, nint context, NativeRect* bounds, nint parameter)
        {
            ((List<Win32.MonitorInfo>)GCHandle.FromIntPtr(parameter).Target!).Add(Info(monitor));
            return 1;
        }
    }

    [LibraryImport("user32.dll")]
    private static partial int EnumDisplayMonitors(nint context, NativeRect* clip, delegate* unmanaged[Stdcall]<nint, nint, NativeRect*, nint, int> callback, nint parameter);
}
