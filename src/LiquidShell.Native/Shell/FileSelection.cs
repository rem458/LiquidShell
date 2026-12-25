using System.Runtime.InteropServices;
using LiquidShell.Native.Windows;

namespace LiquidShell.Native.Shell;

/// <summary>Файл, выбранный в Проводнике или на рабочем столе.</summary>
public static unsafe partial class FileSelection
{
    /// <summary>
    /// Клавиатура сейчас у списка файлов, а не у строки адреса, поиска или поля с именем.
    /// Вызывается перехватчиком клавиш, поэтому обходится без обращений к Проводнику.
    /// </summary>
    public static bool IsListFocused()
    {
        var window = Win32.GetForegroundWindow();
        if (ClassName(window) is not ("CabinetWClass" or "Progman" or "WorkerW"))
        {
            return false;
        }

        const uint inMenu = 0x4 | 0x10;
        var info = new ThreadInfo { Size = (uint)sizeof(ThreadInfo) };
        return GetGUIThreadInfo(Win32.GetWindowThreadProcessId(window, out _), ref info)
            && (info.Flags & inMenu) == 0 && info.Caret == 0
            && ClassName(info.Focus) is "DirectUIHWND" or "SysListView32" or "SHELLDLL_DefView";
    }

    /// <summary>Отвечает ли Проводник на вопросы о своих окнах.</summary>
    public static bool IsAvailable => DesktopView.RunSta(() => DesktopView.Windows().Count() >= 0);

    /// <summary>Первый выбранный или обведённый рамкой файл активного окна Проводника. Медленно, вызывать в фоне.</summary>
    /// <returns>null, если ничего не выбрано или у выбранного нет пути на диске.</returns>
    public static string? Read(nint window)
    {
        try
        {
            return DesktopView.RunSta(() =>
            {
                var view = ClassName(window) switch
                {
                    "Progman" or "WorkerW" => DesktopView.Find(),
                    "CabinetWClass" => FindView(window),
                    _ => null,
                };
                if (view is not DesktopView.IFolderView2 folder)
                {
                    return null;
                }

                DesktopView.ISelectedItem? item = null;
                if (folder.GetSelection(false, out var items) == 0 && items?.GetCount() > 0)
                {
                    item = items.GetItemAt(0);
                }
                else if (folder.GetFocusedItem(out var index) == 0 && index >= 0)
                {
                    // Файл ещё не выбран, а только обведён рамкой: так бывает после перехода клавишей Home
                    folder.GetItem(index, typeof(DesktopView.ISelectedItem).GUID, out item);
                }

                const int fileSystemPath = unchecked((int)0x80058000);
                return item is not null && item.GetDisplayName(fileSystemPath, out var name) >= 0 ? name : null;
            });
        }
        catch (Exception error) when (error is COMException or InvalidCastException or ArgumentException)
        {
            return null; // окно закрывают прямо сейчас
        }
    }

    /// <summary>Содержимое открытой вкладки окна.</summary>
    private static object? FindView(nint window)
    {
        // Первая в порядке перекрытия вкладка и есть открытая
        var tab = Win32.FindWindowEx(window, 0, "ShellTabWindowClass", null);
        var windows = DesktopView.Windows();
        for (var i = 0; i < windows.Count(); i++)
        {
            if (windows.Item(i) is not DesktopView.IServiceProvider provider)
            {
                continue;
            }

            var browser = DesktopView.BrowserOf(provider);
            browser.GetWindow(out var handle);
            if (handle == (tab != 0 ? tab : window))
            {
                return browser.QueryActiveShellView();
            }
        }

        return null;
    }

    private static string ClassName(nint window)
    {
        const int capacity = 64;
        var name = stackalloc char[capacity];
        return new string(name, 0, Win32.GetClassName(window, name, capacity));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ThreadInfo
    {
        public uint Size;
        public uint Flags;
        public nint Active;
        public nint Focus;
        public nint Capture;
        public nint MenuOwner;
        public nint MoveSize;
        public nint Caret;
        public NativeRect CaretPlace;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetGUIThreadInfo(uint thread, ref ThreadInfo info);
}
