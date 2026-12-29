using System.Runtime.InteropServices;
using LiquidShell.Native.Shell;

namespace LiquidShell.Native.Windows;

/// <summary>Запоминает и возвращает положение чужих окон.</summary>
public static unsafe partial class WindowPlacement
{
    private const int Normal = 4; // показать, не отбирая фокус
    private const int Maximize = 3;
    private const int MinimizeQuietly = 7;

    /// <summary>Место окна: для свёрнутого — то, куда оно вернётся.</summary>
    public static NativeRect Read(nint window)
    {
        if (!Win32.IsIconic(window))
        {
            return Win32.GetWindowRect(window, out var rect) ? rect : default;
        }

        var placement = new Placement { Size = (uint)sizeof(Placement) };
        return GetWindowPlacement(window, ref placement) ? placement.Restored : default;
    }

    /// <summary>Свёрнутое окно до этого было развёрнутым.</summary>
    public static bool IsMaximized(nint window)
    {
        const uint restoresToMaximized = 2;
        var placement = new Placement { Size = (uint)sizeof(Placement) };
        return Win32.IsZoomed(window) || (Win32.IsIconic(window) && GetWindowPlacement(window, ref placement) && (placement.Flags & restoresToMaximized) != 0);
    }

    /// <summary>Ставит окно на место. Не ждёт его ответа: зависшая программа не задержит остальные.</summary>
    public static void Apply(nint window, NativeRect place, bool maximized, bool minimized)
    {
        const uint keepOrderAndFocusAsync = 0x4 | 0x10 | 0x4000;
        if (Win32.IsIconic(window) || (Win32.IsZoomed(window) && !maximized))
        {
            Win32.ShowWindowAsync(window, Normal);
        }

        if (!Win32.IsZoomed(window) && place is { Width: > 0, Height: > 0 })
        {
            Win32.SetWindowPos(window, 0, place.Left, place.Top, place.Width, place.Height, keepOrderAndFocusAsync);
        }

        if (maximized && !Win32.IsZoomed(window))
        {
            Win32.ShowWindowAsync(window, Maximize);
        }

        if (minimized)
        {
            Win32.ShowWindowAsync(window, MinimizeQuietly);
        }
    }

    /// <summary>Какие папки открыты в окнах Проводника. Медленно, вызывать в фоне.</summary>
    public static IReadOnlyDictionary<nint, string> Folders()
    {
        try
        {
            return DesktopView.RunSta(() =>
            {
                var found = new Dictionary<nint, string>();
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
                foreach (var window in shell.Windows())
                {
                    try
                    {
                        // Во вкладках одного окна может быть несколько папок: достаточно первой
                        string path = window.Document.Folder.Self.Path;
                        found.TryAdd((nint)(long)window.HWND, path);
                    }
                    catch (Exception error) when (error is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException)
                    {
                        // Окно закрывают или это не папка
                    }
                }

                return found;
            });
        }
        catch (Exception error) when (error is COMException or InvalidCastException)
        {
            return new Dictionary<nint, string>();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Placement
    {
        public uint Size;
        public uint Flags;
        public uint Command;
        public NativePoint Minimized;
        public NativePoint Maximized;
        public NativeRect Restored;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowPlacement(nint window, ref Placement placement);
}
