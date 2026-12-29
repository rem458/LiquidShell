namespace LiquidShell.Native.Windows;

/// <summary>Сведения о чужих окнах. Ничего не меняет.</summary>
public static unsafe class WindowInspector
{
    private const int StyleIndex = -16;
    private const int ExtendedStyleIndex = -20;
    private const long WsChild = 0x40000000;
    private const long WsCaption = 0x00C00000;
    private const uint ExtendedFrameBounds = 9;
    private const uint Cloaked = 14;
    private const uint QueryLimitedInformation = 0x1000;

    /// <summary>Окна самой оболочки: рабочий стол, панель задач, Пуск, переключатель задач.</summary>
    private static readonly HashSet<string> ShellClasses =
    [
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
        "XamlExplorerHostIslandWindow", "ForegroundStaging", "MultitaskingViewFrame", "TaskSwitcherWnd",
        "TopLevelWindowForOverflowXamlIsland",
    ];

    /// <summary>Наложение поверх экрана: щелчки проходят сквозь него или не делают его активным.</summary>
    private const uint ClickThrough = Win32.WsExTransparent | Win32.WsExNoActivate;

    /// <summary>
    /// У окна могут быть прозрачные места: стекло под ним было бы видно целиком, даже если само окно не видно.
    /// Так же выглядит программа, у которой после сбоя видеокарты пропала картинка.
    /// </summary>
    public static bool CanBeTransparent(nint window) =>
        ((long)Win32.GetWindowLongPtr(window, ExtendedStyleIndex) & (Win32.WsExLayered | Win32.WsExNoRedirectionBitmap)) != 0;

    /// <summary>Обычное окно программы с заголовком, а не меню, подсказка, наложение или часть оболочки.</summary>
    public static bool IsApplicationWindow(nint window)
    {
        var style = (long)Win32.GetWindowLongPtr(window, StyleIndex);
        var extended = (long)Win32.GetWindowLongPtr(window, ExtendedStyleIndex);
        return (style & WsChild) == 0
            && (style & WsCaption) == WsCaption
            && (extended & (Win32.WsExToolWindow | ClickThrough)) == 0
            && !IsShell(window)
            && !IsOwn(window);
    }

    /// <summary>Окно показано на экране. Свёрнутые окна тоже считаются показанными.</summary>
    public static bool IsShown(nint window)
    {
        var cloaked = 0;
        return Win32.IsWindowVisible(window)
            && (Win32.DwmGetWindowAttribute(window, Cloaked, &cloaked, sizeof(int)) < 0 || cloaked == 0);
    }

    /// <summary>
    /// Окно закрывает монитор целиком: игра, видео, презентация. Развёрнутое
    /// окно с заголовком сюда не относится.
    /// </summary>
    public static bool IsFullscreen(nint window)
    {
        if (!IsShown(window) || Win32.IsIconic(window) || IsShell(window) || IsOwn(window) || !CoversMonitor(window))
        {
            return false;
        }

        var hasCaption = ((long)Win32.GetWindowLongPtr(window, StyleIndex) & WsCaption) == WsCaption;
        return !(hasCaption && Win32.IsZoomed(window));
    }

    /// <summary>Окно не меньше своего монитора.</summary>
    internal static bool CoversMonitor(nint window)
    {
        var info = new Win32.MonitorInfo { Size = (uint)sizeof(Win32.MonitorInfo) };
        if (!Win32.GetWindowRect(window, out var rect) || !Win32.GetMonitorInfo(Win32.MonitorFromWindow(window, Win32.MonitorDefaultToNearest), ref info))
        {
            return false;
        }

        return rect.Left <= info.Bounds.Left && rect.Top <= info.Bounds.Top
            && rect.Right >= info.Bounds.Right && rect.Bottom >= info.Bounds.Bottom;
    }

    /// <summary>Видимые границы окна без невидимых полей для изменения размера.</summary>
    public static bool TryGetFrame(nint window, out NativeRect frame)
    {
        fixed (NativeRect* pointer = &frame)
        {
            return Win32.DwmGetWindowAttribute(window, ExtendedFrameBounds, pointer, sizeof(NativeRect)) >= 0;
        }
    }

    /// <summary>
    /// Процесс самой программы. Окна приложений из Магазина держит общий процесс, а приложение находится внутри.
    /// </summary>
    /// <param name="exact">Не отдавать общий процесс вместо неизвестного: завершать его нельзя.</param>
    /// <returns>0, если процесс неизвестен.</returns>
    public static int ProcessOf(nint window, bool exact = false)
    {
        var isFrame = ClassName(window) == "ApplicationFrameWindow";
        var inner = isFrame ? Win32.FindWindowEx(window, 0, "Windows.UI.Core.CoreWindow", null) : 0;
        return isFrame && inner == 0 && exact || Win32.GetWindowThreadProcessId(inner != 0 ? inner : window, out var processId) == 0 ? 0 : processId;
    }

    /// <summary>Имя файла программы, которой принадлежит окно, или null.</summary>
    public static string? ProcessName(nint window)
    {
        if (ProcessOf(window) is not (not 0 and var processId))
        {
            return null;
        }

        var process = Win32.OpenProcess(QueryLimitedInformation, false, processId);
        if (process == 0)
        {
            return null;
        }

        try
        {
            const int capacity = 1024;
            var path = stackalloc char[capacity];
            uint length = capacity;
            return Win32.QueryFullProcessImageName(process, 0, path, ref length)
                ? Path.GetFileName(new string(path, 0, (int)length))
                : null;
        }
        finally
        {
            Win32.CloseHandle(process);
        }
    }

    /// <summary>Перечисляет окна верхнего уровня.</summary>
    public static IReadOnlyList<nint> TopLevelWindows()
    {
        var windows = new List<nint>();
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(windows);
        try
        {
            Win32.EnumWindows(&Collect, System.Runtime.InteropServices.GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        return windows;
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static int Collect(nint window, nint parameter)
    {
        ((List<nint>)System.Runtime.InteropServices.GCHandle.FromIntPtr(parameter).Target!).Add(window);
        return 1;
    }

    /// <summary>Окно проводника-оболочки или этой программы.</summary>
    public static bool IsShellOrOwn(nint window) => IsShell(window) || IsOwn(window);

    /// <summary>Стандартный переключатель программ или «Представление задач».</summary>
    internal static bool IsTaskSwitcher(nint window) => ClassName(window)
        is "XamlExplorerHostIslandWindow" or "MultitaskingViewFrame" or "TaskSwitcherWnd";

    /// <summary>Рабочий стол: обои и значки.</summary>
    public static bool IsDesktop(nint window) => ClassName(window) == "Progman";

    /// <summary>Панель задач и её всплывающие окна.</summary>
    internal static bool IsTaskbarPart(nint window) => ClassName(window)
        is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "TopLevelWindowForOverflowXamlIsland" or "NotifyIconOverflowWindow"
        or "XamlExplorerHostIslandWindow" or "Windows.UI.Core.CoreWindow" or "#32768" or "Xaml_WindowedPopupClass";

    private static bool IsShell(nint window) => ShellClasses.Contains(ClassName(window));

    private static bool IsOwn(nint window) =>
        Win32.GetWindowThreadProcessId(window, out var processId) != 0 && processId == Environment.ProcessId;

    private static string ClassName(nint window)
    {
        const int capacity = 256;
        var name = stackalloc char[capacity];
        return new string(name, 0, Win32.GetClassName(window, name, capacity));
    }
}
