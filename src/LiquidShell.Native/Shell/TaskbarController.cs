using LiquidShell.Core.Safety;
using LiquidShell.Native.Windows;

namespace LiquidShell.Native.Shell;

/// <summary>
/// Прячет и возвращает стандартную панель задач. Перед скрытием её прежнее
/// состояние записывается в журнал, поэтому вернуть её может и сторож.
/// </summary>
public static unsafe class TaskbarController
{
    private const uint GetState = 0x04;
    private const uint SetState = 0x0A;
    private const int StateAutoHide = 0x01;
    private const int StateAlwaysOnTop = 0x02;

    /// <summary>Прячет панели задач на всех мониторах и освобождает занятое ими место.</summary>
    public static void Hide(SessionJournal journal)
    {
        var primary = Find();
        if (primary == 0)
        {
            return;
        }

        var data = new Win32.AppBarData { Size = (uint)sizeof(Win32.AppBarData), Window = primary };
        var autoHide = ((int)Win32.SHAppBarMessage(GetState, ref data) & StateAutoHide) != 0;
        journal.RecordTaskbar(new TaskbarBackup(autoHide));

        // Видимая панель держала бы место внизу экрана, а скрывающаяся не держит
        Change(primary, StateAutoHide | StateAlwaysOnTop);
        KeepHidden();
    }

    /// <summary>
    /// Включает скрывающийся режим, если Проводник его забыл: в первые секунды после входа
    /// он ещё не всё запоминает.
    /// </summary>
    public static void KeepAutoHide()
    {
        var data = new Win32.AppBarData { Size = (uint)sizeof(Win32.AppBarData), Window = Find() };
        if (data.Window != 0 && ((int)Win32.SHAppBarMessage(GetState, ref data) & StateAutoHide) == 0)
        {
            Change(data.Window, StateAutoHide | StateAlwaysOnTop);
        }
    }

    /// <summary>
    /// Прячет панель, если проводник показал её снова: он делает это после своего
    /// перезапуска, при уведомлениях, смене мониторов и когда закрывается активное окно.
    /// Панель к тому же прозрачна, поэтому за эти мгновения её не видно.
    /// </summary>
    public static void KeepHidden()
    {
        foreach (var window in All())
        {
            WindowFade.Hide(window);
            if (Win32.IsWindowVisible(window))
            {
                Win32.ShowWindowAsync(window, Win32.SwHide); // проводник может не отвечать
            }
        }
    }

    /// <summary>Временно показывает главную панель задач, не меняя её настроек.</summary>
    public static void Reveal()
    {
        var primary = Find();
        if (primary != 0)
        {
            WindowFade.Show(primary, removeStyle: false);
            Win32.ShowWindow(primary, Win32.SwShowNa);
            Windows.WindowActions.Activate(primary); // скрывающаяся панель выезжает, когда получает фокус
        }
    }

    /// <summary>Пользователь работает с панелью задач или с тем, что из неё открылось.</summary>
    public static bool IsInUse()
    {
        Win32.GetCursorPos(out var cursor);
        var under = Win32.GetAncestor(Win32.WindowFromPoint(cursor), 2);
        return Windows.WindowInspector.IsTaskbarPart(under) || Windows.WindowInspector.IsTaskbarPart(Win32.GetForegroundWindow());
    }

    /// <summary>Это окно — настоящая панель задач на одном из мониторов.</summary>
    public static bool IsTaskbar(nint window) => All().Contains(window);

    /// <summary>Главная панель задач. После перезапуска проводника дескриптор меняется.</summary>
    public static nint Find() => Next(0, "Shell_TrayWnd");

    /// <summary>
    /// Следующая настоящая панель задач. Окно <see cref="TrayHost"/> того же класса пропускается, даже если
    /// его держит другой процесс: сторож ищет панель, когда основная программа зависла.
    /// </summary>
    private static nint Next(nint after, string name)
    {
        while ((after = Win32.FindWindowEx(0, after, name, null)) != 0)
        {
            Win32.GetWindowThreadProcessId(after, out var process);
            if (process != Environment.ProcessId && Windows.WindowActions.Title(after) != TrayHost.Title)
            {
                break;
            }
        }

        return after;
    }

    /// <summary>Показывает панели задач на всех мониторах.</summary>
    /// <param name="backup">Прежнее состояние; null — автоматическое скрытие не меняется.</param>
    /// <returns>false, если проводник не запущен и показывать нечего.</returns>
    public static bool Restore(TaskbarBackup? backup)
    {
        var primary = Find();
        if (primary == 0)
        {
            return false;
        }

        foreach (var window in All())
        {
            WindowFade.Show(window, removeStyle: true);
            Win32.ShowWindow(window, Win32.SwShowNa);
        }

        if (backup is not null)
        {
            Change(primary, backup.AutoHide ? StateAutoHide | StateAlwaysOnTop : StateAlwaysOnTop);
        }

        return Win32.IsWindowVisible(primary);
    }

    private static void Change(nint window, int state)
    {
        var data = new Win32.AppBarData { Size = (uint)sizeof(Win32.AppBarData), Window = window, Parameter = state };
        Win32.SHAppBarMessage(SetState, ref data);
    }

    private static List<nint> All()
    {
        var windows = new List<nint>();
        foreach (var name in (string[])["Shell_TrayWnd", "Shell_SecondaryTrayWnd"])
        {
            nint window = 0;
            while ((window = Next(window, name)) != 0)
            {
                windows.Add(window);
            }
        }

        return windows;
    }
}

/// <summary>Края экрана; номера — те, что ждёт Windows.</summary>
public enum ScreenEdge
{
    Left,
    Top,
    Right,
    Bottom,
}

/// <summary>
/// Место у края экрана, которое не занимают развёрнутые окна. Windows освобождает
/// его сама, когда окно-владелец исчезает.
/// </summary>
public sealed unsafe class ReservedEdge(nint window, ScreenEdge edge) : IDisposable
{
    private const uint New = 0;
    private const uint Remove = 1;
    private const uint QueryPosition = 2;
    private const uint SetPosition = 3;
    private bool _registered;

    /// <summary>Край экрана. Новый начинает действовать со следующего <see cref="Reserve"/>.</summary>
    public ScreenEdge Edge { get; set; } = edge;

    /// <param name="screen">Границы монитора.</param>
    /// <param name="thickness">Толщина полосы, px; 0 — освободить место.</param>
    public void Reserve(NativeRect screen, int thickness)
    {
        if (thickness <= 0)
        {
            Dispose();
            return;
        }

        var data = Create();
        if (!_registered)
        {
            Win32.SHAppBarMessage(New, ref data);
            _registered = true;
        }

        data.Edge = (uint)Edge;
        data.Bounds = Strip(screen, thickness);
        Win32.SHAppBarMessage(QueryPosition, ref data);

        // Проводник мог сдвинуть полосу из-за других панелей: восстанавливаем толщину
        data.Bounds = Strip(data.Bounds, thickness);

        Win32.SHAppBarMessage(SetPosition, ref data);
    }

    /// <summary>Проводник перезапущен и забыл о полосе: регистрируем её заново.</summary>
    public void Forget() => _registered = false;

    private NativeRect Strip(NativeRect screen, int thickness) => new()
    {
        Left = Edge == ScreenEdge.Right ? screen.Right - thickness : screen.Left,
        Right = Edge == ScreenEdge.Left ? screen.Left + thickness : screen.Right,
        Top = Edge == ScreenEdge.Bottom ? screen.Bottom - thickness : screen.Top,
        Bottom = Edge == ScreenEdge.Top ? screen.Top + thickness : screen.Bottom,
    };

    private Win32.AppBarData Create() => new() { Size = (uint)sizeof(Win32.AppBarData), Window = window };

    public void Dispose()
    {
        if (_registered)
        {
            var data = Create();
            Win32.SHAppBarMessage(Remove, ref data);
            _registered = false;
        }
    }
}
