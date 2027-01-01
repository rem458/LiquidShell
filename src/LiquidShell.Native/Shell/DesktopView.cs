using System.Runtime.InteropServices;
using LiquidShell.Native.Windows;

namespace LiquidShell.Native.Shell;

/// <summary>Вид значков рабочего стола.</summary>
public sealed record DesktopState(int IconSize, bool AutoArrange, bool SnapToGrid, bool ShowsIcons);

/// <summary>Рабочий стол Проводника: значки и новые файлы. Методы медленные, вызывать в фоне.</summary>
public static unsafe partial class DesktopView
{
    private const uint AutoArrangeFlag = 0x1;
    private const uint SnapToGridFlag = 0x4;

    /// <returns>null, если Проводник не отвечает.</returns>
    public static DesktopState? Read()
    {
        try
        {
            return RunSta(() =>
            {
                var view = (IFolderView2)Find();
                view.GetViewModeAndIconSize(out _, out var size);
                var flags = view.GetCurrentFolderFlags();
                return new DesktopState(size, (flags & AutoArrangeFlag) != 0, (flags & SnapToGridFlag) != 0, Win32.IsWindowVisible(IconList()));
            });
        }
        catch (Exception error) when (error is COMException or InvalidCastException)
        {
            return null;
        }
    }

    public static void SetIconSize(int size) => RunSta(() =>
    {
        const int icons = 1;
        ((IFolderView2)Find()).SetViewModeAndIconSize(icons, size);
        return true;
    });

    public static void SetAutoArrange(bool on) => SetFlag(AutoArrangeFlag, on);

    public static void SetSnapToGrid(bool on) => SetFlag(SnapToGridFlag, on);

    /// <summary>Прячет значки или возвращает их: та же команда, что в меню Проводника.</summary>
    public static void ToggleIcons()
    {
        const int command = 0x7402;
        Win32.PostMessage(Win32.GetWindow(IconList(), 4) is var owner && owner != 0 ? owner : View(), Win32.WmCommand, command, 0);
    }

    public static void Refresh() => RunSta(() =>
    {
        ((IShellView)Find()).Refresh();
        return true;
    });

    /// <summary>Создаёт папку и предлагает сразу назвать её.</summary>
    public static void CreateFolder() => BeginRename(CreateFolder(DesktopFolder));

    /// <summary>Создаёт пустой текстовый файл и предлагает сразу назвать его.</summary>
    public static void CreateTextFile() => BeginRename(CreateTextFile(DesktopFolder));

    /// <returns>Путь к новой папке: существующие не затрагиваются.</returns>
    public static string CreateFolder(string parent)
    {
        var path = FreeName(parent, Tr("Новая папка"), "");
        Directory.CreateDirectory(path);
        return path;
    }

    /// <returns>Путь к новому файлу: существующие не затрагиваются.</returns>
    public static string CreateTextFile(string parent)
    {
        var path = FreeName(parent, Tr("Текстовый документ"), ".txt");
        using var file = new FileStream(path, FileMode.CreateNew);
        return path;
    }

    public static string DesktopFolder => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    /// <summary>Окно рабочего стола, которому можно передать фокус.</summary>
    public static nint Window => Win32.GetAncestor(View(), 2);

    /// <summary>
    /// Точка лежит на свободном месте рабочего стола. Вызывается перехватчиком мыши,
    /// поэтому ответа Проводника ждёт недолго.
    /// </summary>
    public static bool IsEmptyPlace(NativePoint point)
    {
        var window = Win32.WindowFromPoint(point);
        var name = ClassName(window);
        if (name is not ("SysListView32" or "SHELLDLL_DefView" or "Progman" or "WorkerW")
            || ClassName(Win32.GetAncestor(window, 2)) is not ("Progman" or "WorkerW"))
        {
            return false;
        }

        if (name != "SysListView32")
        {
            return true;
        }

        const uint getHotItem = 0x103D; // значок, подсвеченный под курсором
        const uint abortIfHung = 2;
        return Win32.SendMessageTimeout(window, getHotItem, 0, 0, abortIfHung, 40, out var item) != 0 && (int)item == -1;
    }

    /// <summary>Места значков. Читаются один раз, когда рамку начинают тянуть. Вызывать в потоке STA.</summary>
    /// <returns>null, если значки скрыты.</returns>
    internal static IconMap? ReadIcons()
    {
        var list = IconList();
        if (!Win32.IsWindowVisible(list) || !Win32.GetWindowRect(list, out var origin))
        {
            return null;
        }

        var view = (IFolderView2)Find();
        ((IShellView)view).SelectItem(0, DeselectOthers);
        view.GetViewModeAndIconSize(out _, out var size);
        view.GetSpacing(out var spacing);
        var scale = Win32.GetDpiForWindow(list) / 96f;
        size = (int)(size * scale);
        var places = new NativeRect[view.ItemCount(allItems: 2)];
        for (var i = 0; i < places.Length; i++)
        {
            var item = view.Item(i);
            view.GetItemPosition(item, out var point);
            Marshal.FreeCoTaskMem(item);
            places[i] = IconPlace(point, origin, spacing, size, scale);
        }

        return new IconMap(view, places);
    }

    /// <summary>Значок вместе с подписью.</summary>
    internal static NativeRect IconPlace(NativePoint point, NativeRect origin, NativePoint spacing, int size, float scale)
    {
        var width = Math.Max(size, spacing.X - (int)(8 * scale));
        var left = origin.Left + point.X + ((size - width) / 2);
        var top = origin.Top + point.Y;
        return new NativeRect { Left = left, Top = top, Right = left + width, Bottom = top + size + (int)(34 * scale) };
    }

    private const uint DeselectOthers = 4;

    /// <summary>Выбирает значки, которых коснулась рамка.</summary>
    internal sealed class IconMap(IFolderView2 view, NativeRect[] places) : IDisposable
    {
        private readonly bool[] _selected = new bool[places.Length];

        public void Select(NativeRect frame)
        {
            for (var i = 0; i < places.Length; i++)
            {
                var place = places[i];
                var touched = place.Left < frame.Right && place.Right > frame.Left && place.Top < frame.Bottom && place.Bottom > frame.Top;
                if (touched != _selected[i])
                {
                    _selected[i] = touched;
                    view.SelectItem(i, touched ? 1u : 0u);
                }
            }
        }

        public void Dispose() => Marshal.ReleaseComObject(view);
    }

    private static string FreeName(string folder, string name, string extension)
    {
        for (var i = 1; ; i++)
        {
            var path = Path.Combine(folder, (i == 1 ? name : $"{name} ({i})") + extension);
            if (!Path.Exists(path))
            {
                return path;
            }
        }
    }

    private static void BeginRename(string path)
    {
        const uint selectAndEdit = 0x1 | 0x3 | 0x4 | 0x8 | 0x10; // выбрать, переименовать, снять прежний выбор, показать
        const int created = 0x2 | 0x8; // файл или папка
        const uint pathAndWait = 0x5 | 0x1000;
        SHChangeNotify(created, pathAndWait, path, 0); // иначе Проводник заметит новый файл не сразу
        WindowActions.TakeForeground(Window);
        RunSta(() =>
        {
            if (SHParseDisplayName(path, 0, out var item, 0, out _) >= 0)
            {
                var view = (IShellView)Find();

                // Об успехе Проводник сообщает сразу, но поле с именем показывает позже, а перестановка значков
                // может его закрыть: проверяем, что оно осталось
                for (var attempt = 0; attempt < 8 && !IsRenaming(); attempt++)
                {
                    view.SelectItem(ILFindLastID(item), selectAndEdit);
                    for (var wait = 0; wait < 10 && !IsRenaming(); wait++)
                    {
                        Thread.Sleep(30);
                    }

                    Thread.Sleep(120);
                }

                Marshal.FreeCoTaskMem(item);
            }

            return true;
        });
    }

    private static bool IsRenaming() => Win32.FindWindowEx(IconList(), 0, "Edit", null) != 0;

    private static void SetFlag(uint flag, bool on) => RunSta(() =>
    {
        ((IFolderView2)Find()).SetCurrentFolderFlags(flag, on ? flag : 0);
        return true;
    });

    private static nint View()
    {
        foreach (var name in (string[])["Progman", "WorkerW"])
        {
            for (nint window = 0; (window = Win32.FindWindowEx(0, window, name, null)) != 0;)
            {
                if (Win32.FindWindowEx(window, 0, "SHELLDLL_DefView", null) is not 0 and var view)
                {
                    return view;
                }
            }
        }

        return 0;
    }

    private static nint IconList() => Win32.FindWindowEx(View(), 0, "SysListView32", null);

    private static string ClassName(nint window)
    {
        const int capacity = 64;
        var name = stackalloc char[capacity];
        return new string(name, 0, Win32.GetClassName(window, name, capacity));
    }

    /// <summary>Вид рабочего стола в процессе Проводника.</summary>
    internal static object Find()
    {
        const int desktop = 8;
        const int needDispatch = 1;
        object location = 0;
        object root = null!;
        var found = Windows().FindWindowSW(ref location, ref root, desktop, out _, needDispatch)
            ?? throw new COMException(Tr("Проводник не показывает рабочий стол"));
        return BrowserOf((IServiceProvider)found).QueryActiveShellView();
    }

    /// <summary>Открытые окна Проводника.</summary>
    internal static IShellWindows Windows() => (IShellWindows)Activator.CreateInstance(
        Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"), throwOnError: true)!)!;

    internal static IShellBrowser BrowserOf(IServiceProvider window) => (IShellBrowser)window.QueryService(
        new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837"), typeof(IShellBrowser).GUID);

    internal static T RunSta<T>(Func<T> work)
    {
        T result = default!;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception error)
            {
                failure = error;
            }
        }) { IsBackground = true, Name = "Рабочий стол" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }

        return result;
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHParseDisplayName(string name, nint context, out nint item, uint attributes, out uint found);

    [LibraryImport("shell32.dll")]
    private static partial nint ILFindLastID(nint item);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial void SHChangeNotify(int change, uint flags, string path, nint second);

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    internal interface IShellWindows
    {
        int Count();

        [return: MarshalAs(UnmanagedType.IDispatch)]
        object? Item([MarshalAs(UnmanagedType.Struct)] object index);

        void NewEnum();
        void Register();
        void RegisterPending();
        void Revoke();
        void OnNavigate();
        void OnActivated();

        [return: MarshalAs(UnmanagedType.IDispatch)]
        object? FindWindowSW(ref object location, ref object root, int kind, out int window, int options);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IServiceProvider
    {
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object QueryService(in Guid service, in Guid id);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellBrowser
    {
        void GetWindow(out nint window);
        void ContextSensitiveHelp();
        void InsertMenus();
        void SetMenu();
        void RemoveMenus();
        void SetStatusText();
        void EnableModeless();
        void TranslateAccelerator();
        void BrowseObject();
        void GetViewStateStream();
        void GetControlWindow();
        void SendControlMsg();

        [return: MarshalAs(UnmanagedType.IUnknown)]
        object QueryActiveShellView();
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellView
    {
        void GetWindow();
        void ContextSensitiveHelp();
        void TranslateAccelerator();
        void EnableModeless();
        void UIActivate();
        void Refresh();
        void CreateViewWindow();
        void DestroyViewWindow();
        void GetCurrentInfo();
        void AddPropertySheetPages();
        void SaveViewState();

        [PreserveSig]
        int SelectItem(nint item, uint flags);
    }

    [ComImport, Guid("1AF3A467-214F-4298-908E-06B03E0B39F9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IFolderView2
    {
        void GetCurrentViewMode();
        void SetCurrentViewMode();
        void GetFolder();
        nint Item(int index);
        int ItemCount(uint allItems);
        void Items();
        void GetSelectionMarkedItem();

        [PreserveSig]
        int GetFocusedItem(out int index);

        void GetItemPosition(nint item, out NativePoint point);
        void GetSpacing(out NativePoint spacing);
        void GetDefaultSpacing();
        void GetAutoArrange();

        [PreserveSig]
        int SelectItem(int index, uint flags);

        [PreserveSig]
        int SelectAndPositionItems(uint count, [MarshalAs(UnmanagedType.LPArray)] nint[] items, [MarshalAs(UnmanagedType.LPArray)] NativePoint[] points, uint flags);

        void SetGroupBy();
        void GetGroupBy();
        void SetViewProperty();
        void GetViewProperty();
        void SetTileViewProperties();
        void SetExtendedTileViewProperties();
        void SetText();
        void SetCurrentFolderFlags(uint mask, uint flags);
        uint GetCurrentFolderFlags();
        void GetSortColumnCount();
        void SetSortColumns();
        void GetSortColumns();

        [PreserveSig]
        int GetItem(int index, in Guid type, out ISelectedItem? item);

        void GetVisibleItem();
        void GetSelectedItem();

        [PreserveSig]
        int GetSelection([MarshalAs(UnmanagedType.Bool)] bool folderIfNone, out IShellItemArray? items);

        void GetSelectionState();
        void InvokeVerbOnSelection();
        void SetViewModeAndIconSize(int mode, int size);
        void GetViewModeAndIconSize(out int mode, out int size);
    }

    [ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItemArray
    {
        void BindToHandler();
        void GetPropertyStore();
        void GetPropertyDescriptionList();
        void GetAttributes();
        int GetCount();
        ISelectedItem GetItemAt(int index);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ISelectedItem
    {
        void BindToHandler();
        void GetParent();

        [PreserveSig]
        int GetDisplayName(int kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }
}