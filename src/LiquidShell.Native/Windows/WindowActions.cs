namespace LiquidShell.Native.Windows;

/// <summary>Окно программы, которое показывала бы панель задач.</summary>
public sealed record TaskWindow(nint Handle, string Title, bool Minimized, int ProcessId);

/// <summary>Пункт классического меню чужой программы.</summary>
/// <param name="Text">Название без знака подчёркивания.</param>
/// <param name="Shortcut">Сочетание клавиш, если программа его указала.</param>
/// <param name="Command">Номер команды или 0.</param>
/// <param name="Submenu">Дескриптор вложенного меню или 0.</param>
/// <param name="Position">Номер по порядку.</param>
public sealed record ClassicMenuItem(
    string Text, string Shortcut, uint Command, nint Submenu, int Position, bool Enabled, bool Checked, bool Separator);

/// <summary>Действия с чужими окнами: те же, что доступны пользователю на панели задач.</summary>
public static unsafe class WindowActions
{
    private const int ExtendedStyleIndex = -20;
    private const uint OwnerRelation = 4;
    private const long WsExAppWindow = 0x00040000;
    private const int Restore = 9;
    private const int Minimize = 6;
    private const int Maximize = 3;

    /// <summary>Окна, которые показывает панель задач.</summary>
    public static IReadOnlyList<TaskWindow> TaskWindows()
    {
        var result = new List<TaskWindow>();
        foreach (var window in WindowInspector.TopLevelWindows())
        {
            if (!WindowInspector.IsShown(window) || WindowInspector.IsShellOrOwn(window))
            {
                continue;
            }

            var extended = (long)Win32.GetWindowLongPtr(window, ExtendedStyleIndex);
            var isApp = (extended & WsExAppWindow) != 0;
            var isTool = (extended & (Win32.WsExToolWindow | Win32.WsExNoActivate)) != 0;
            if (!isApp && (isTool || Win32.GetWindow(window, OwnerRelation) != 0))
            {
                continue;
            }

            var title = Title(window);
            if (title.Length > 0 && Win32.GetWindowThreadProcessId(window, out var processId) != 0)
            {
                result.Add(new TaskWindow(window, title, Win32.IsIconic(window), processId));
            }
        }

        return result;
    }

    public static string Title(nint window)
    {
        const int capacity = 512;
        var text = stackalloc char[capacity];
        return new string(text, 0, Win32.GetWindowText(window, text, capacity));
    }

    public static void Activate(nint window)
    {
        if (Win32.IsIconic(window) && !(IsReachable(window) && Win32.ShowWindowAsync(window, Restore)))
        {
            Shell.Keyboard.Press(0xE8);
            Win32.SwitchToThisWindow(window, true); // окно программы, запущенной от администратора, иначе не развернуть
            return;
        }

        TakeForeground(window);
    }

    /// <summary>Программа работает с теми же правами: Windows не даёт управлять окнами администратора.</summary>
    public static bool IsReachable(nint window)
    {
        const uint queryInformation = 0x0400;
        Win32.GetWindowThreadProcessId(window, out var processId);
        var process = Win32.OpenProcess(queryInformation, false, processId);
        return process != 0 && Win32.CloseHandle(process);
    }

    public static void TakeForeground(nint window)
    {
        // Безымянная клавиша разрешает фоновой программе передать фокус другому окну
        Shell.Keyboard.Press(0xE8);
        Win32.SetForegroundWindow(window);
    }

    public static void MinimizeWindow(nint window) => Win32.ShowWindowAsync(window, Minimize);

    public static void ToggleMaximize(nint window) => Win32.ShowWindowAsync(window, Win32.IsZoomed(window) ? Restore : Maximize);

    public static void MaximizeWindow(nint window) => Win32.ShowWindowAsync(window, Maximize);

    /// <summary>Возвращает развёрнутому окну обычный размер, иначе его нельзя поставить в часть экрана.</summary>
    public static void LeaveMaximized(nint window)
    {
        if (Win32.IsZoomed(window) || Win32.IsIconic(window))
        {
            Win32.ShowWindowAsync(window, Restore);
        }
    }

    public static void CloseWindow(nint window) => Win32.PostMessage(window, Win32.WmClose, 0, 0);

    /// <summary>Пункты меню окна или вложенного меню.</summary>
    public static IReadOnlyList<ClassicMenuItem> MenuItems(nint menu)
    {
        const uint byPosition = 0x400;
        const uint grayed = 0x3;
        const uint isChecked = 0x8;
        const uint isSeparator = 0x800;
        const int capacity = 256;
        var count = Win32.GetMenuItemCount(menu);
        var result = new List<ClassicMenuItem>();
        var buffer = stackalloc char[capacity];
        for (var i = 0; i < Math.Min(count, 60); i++)
        {
            var state = Win32.GetMenuState(menu, (uint)i, byPosition);
            var length = Win32.GetMenuString(menu, (uint)i, buffer, capacity, byPosition);
            var parts = new string(buffer, 0, Math.Max(length, 0)).Split('\t', 2);
            var submenu = Win32.GetSubMenu(menu, i);
            var text = parts[0].Replace("&&", "\0", StringComparison.Ordinal)
                .Replace("&", "", StringComparison.Ordinal).Replace('\0', '&');
            var separator = submenu == 0 && ((state & isSeparator) != 0 || text.Length == 0);
            result.Add(new ClassicMenuItem(
                text, parts.Length > 1 ? parts[1] : "", submenu == 0 ? Win32.GetMenuItemID(menu, i) : 0, submenu, i,
                (state & grayed) == 0, (state & isChecked) != 0 && submenu == 0, separator));
        }

        return result;
    }

    /// <summary>Просит программу обновить пункты вложенного меню перед показом.</summary>
    public static void PrepareMenu(nint window, nint submenu, int position)
    {
        const uint abortIfHung = 2;
        Win32.SendMessageTimeout(window, Win32.WmInitMenuPopup, submenu, position, abortIfHung, 200, out _);
    }

    public static void RunMenuCommand(nint window, uint command) => Win32.PostMessage(window, Win32.WmCommand, (nint)command, 0);
}
