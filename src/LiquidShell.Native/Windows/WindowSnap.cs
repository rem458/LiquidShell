using LiquidShell.Core.Safety;

namespace LiquidShell.Native.Windows;

/// <summary>Место на экране, которое займёт окно.</summary>
public enum SnapZone
{
    Fill,
    LeftHalf,
    RightHalf,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
    LeftThird,
    CenterThird,
    RightThird,
}

/// <summary>Раскладка окон у краёв экрана.</summary>
public static unsafe class WindowSnap
{
    private const uint GetDockMoving = 0x0090;
    private const uint SetDockMoving = 0x0091;
    private const uint Asynchronous = 0x4000;

    /// <summary>Зона для курсора, упёршегося в край: бока — половины, углы — четверти, верх — весь экран, низ — трети.</summary>
    public static SnapZone? Find(NativePoint cursor, NativeRect screen, int edge)
    {
        var corner = screen.Height / 5;
        var isTop = cursor.Y < screen.Top + corner;
        var isBottom = cursor.Y >= screen.Bottom - corner;
        if (cursor.X < screen.Left + edge)
        {
            return isTop ? SnapZone.TopLeft : isBottom ? SnapZone.BottomLeft : SnapZone.LeftHalf;
        }

        if (cursor.X >= screen.Right - edge)
        {
            return isTop ? SnapZone.TopRight : isBottom ? SnapZone.BottomRight : SnapZone.RightHalf;
        }

        if (cursor.Y < screen.Top + edge)
        {
            return SnapZone.Fill;
        }

        return cursor.Y < screen.Bottom - edge ? null
            : cursor.X < screen.Left + (screen.Width / 3) ? SnapZone.LeftThird
            : cursor.X < screen.Right - (screen.Width / 3) ? SnapZone.CenterThird
            : SnapZone.RightThird;
    }

    /// <summary>Границы зоны внутри рабочей области монитора. Соседние зоны стыкуются без щели.</summary>
    public static NativeRect Place(SnapZone zone, NativeRect area)
    {
        var (left, right) = zone switch
        {
            SnapZone.LeftHalf or SnapZone.TopLeft or SnapZone.BottomLeft => (0, 3),
            SnapZone.RightHalf or SnapZone.TopRight or SnapZone.BottomRight => (3, 6),
            SnapZone.LeftThird => (0, 2),
            SnapZone.CenterThird => (2, 4),
            SnapZone.RightThird => (4, 6),
            _ => (0, 6),
        };
        var (top, bottom) = zone switch
        {
            SnapZone.TopLeft or SnapZone.TopRight => (0, 1),
            SnapZone.BottomLeft or SnapZone.BottomRight => (1, 2),
            _ => (0, 2),
        };
        return new NativeRect
        {
            Left = area.Left + (area.Width * left / 6), Right = area.Left + (area.Width * right / 6),
            Top = area.Top + (area.Height * top / 2), Bottom = area.Top + (area.Height * bottom / 2),
        };
    }

    /// <summary>Монитор под точкой: весь и без занятых панелями краёв.</summary>
    public static (NativeRect Screen, NativeRect WorkArea) MonitorAt(NativePoint point)
    {
        var info = new Win32.MonitorInfo { Size = (uint)sizeof(Win32.MonitorInfo) };
        return Win32.GetMonitorInfo(Win32.MonitorFromPoint(point, Win32.MonitorDefaultToNearest), ref info)
            ? (info.Bounds, info.WorkArea)
            : default;
    }

    /// <summary>
    /// Окно перетаскивают за заголовок, а не меняют его размер. Окна администратора не подходят:
    /// двигать их Windows не даёт.
    /// </summary>
    public static bool IsBeingMoved(nint window, NativePoint cursor)
    {
        const uint hitTest = 0x0084;
        const uint abortIfHung = 2;
        var position = (nint)(((cursor.Y & 0xFFFF) << 16) | (cursor.X & 0xFFFF));
        return WindowInspector.IsApplicationWindow(window)
            && WindowActions.IsReachable(window)
            && Win32.SendMessageTimeout(window, hitTest, 0, position, abortIfHung, 60, out var part) != 0
            && part is not (4 or (>= 10 and <= 17)); // уголок и рамка
    }

    /// <summary>Ставит окно так, чтобы его видимые границы совпали с указанными.</summary>
    public static void MoveTo(nint window, NativeRect place)
    {
        if (!Win32.GetWindowRect(window, out var full) || !WindowInspector.TryGetFrame(window, out var frame))
        {
            return;
        }

        // Вокруг окна есть невидимое поле для изменения размера
        Win32.SetWindowPos(
            window, 0, place.Left - (frame.Left - full.Left), place.Top - (frame.Top - full.Top),
            place.Width + full.Width - frame.Width, place.Height + full.Height - frame.Height,
            Win32.SwpNoZOrder | Win32.SwpNoActivate | Asynchronous);
    }

    /// <summary>Отключена ли сейчас раскладка Windows при перетаскивании.</summary>
    public static bool IsReplaced
    {
        get
        {
            var enabled = 1;
            return Win32.SystemParametersInfo(GetDockMoving, 0, &enabled, 0) && enabled == 0;
        }
    }

    /// <summary>
    /// Отключает собственную раскладку Windows при перетаскивании: две подсказки сразу мешали бы друг другу.
    /// Действует до выхода из системы и записывается в журнал, чтобы вернуть при любом завершении.
    /// </summary>
    public static void Replace(SessionJournal journal)
    {
        var enabled = 0;
        if (Win32.SystemParametersInfo(GetDockMoving, 0, &enabled, 0) && enabled != 0)
        {
            journal.RecordSnap();
            Win32.SystemParametersInfo(SetDockMoving, 0, null, 0); // значение передаётся вторым параметром, а не указателем
        }
    }

    /// <summary>Возвращает раскладку Windows, если её отключала программа.</summary>
    public static void Restore() => Win32.SystemParametersInfo(SetDockMoving, 1, null, 0);
}
