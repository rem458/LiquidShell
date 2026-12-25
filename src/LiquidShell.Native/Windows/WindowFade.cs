namespace LiquidShell.Native.Windows;

/// <summary>
/// Делает чужое окно невидимым, не скрывая его: Windows может показать такое окно когда угодно,
/// и оно не мелькнёт. Пометка о том, что прозрачность наша, хранится на самом окне, поэтому вернуть
/// его может любой процесс программы, в том числе сторож после сбоя.
/// </summary>
public static class WindowFade
{
    private const string Mark = "LiquidShell.Faded";

    /// <summary>Окно невидимо, прозрачным его сделали мы.</summary>
    private const nint Added = 1;

    /// <summary>Окно невидимо, прозрачность оно умело и само.</summary>
    private const nint WasThere = 2;

    /// <summary>Окно видно, но стиль прозрачности, который мы добавили, оставлен до следующего раза.</summary>
    private const nint Kept = 3;

    private const int ExtendedStyle = -20;
    private const nint Layered = 0x80000;
    private const uint ByAlpha = 2;
    private const int Patience = 300;

    private static readonly object Gate = new();

    /// <summary>Окна, которым стиль меняется прямо сейчас.</summary>
    private static readonly HashSet<nint> Working = [];

    /// <summary>Те из них, которые после этого должны остаться невидимыми.</summary>
    private static readonly HashSet<nint> Wanted = [];

    /// <summary>
    /// Делает окно невидимым. Не ждёт его программу: смена стиля — это сообщение окну, а зависшая или
    /// усыплённая программа ответит не сразу. Тогда окно станет невидимым, как только она очнётся.
    /// </summary>
    public static void Hide(nint window)
    {
        lock (Gate)
        {
            if (Working.Contains(window))
            {
                Wanted.Add(window);
                return;
            }

            if (IsLayered(window))
            {
                var mark = Win32.GetProp(window, Mark);
                if (mark is not (Added or WasThere))
                {
                    Win32.SetProp(window, Mark, mark == Kept ? Added : WasThere);
                }

                if (!IsHidden(window))
                {
                    Win32.SetLayeredWindowAttributes(window, 0, 0, ByAlpha);
                }

                return;
            }

            Working.Add(window);
            Wanted.Add(window);
        }

        ThreadPool.QueueUserWorkItem(_ =>
        {
            // Пометка раньше стиля: окно с новым стилем не рисуется, пока ему не задана прозрачность,
            // и после сбоя в этот миг его всё равно найдут и вернут
            Win32.SetProp(window, Mark, Added);
            Win32.SetWindowLongPtr(window, ExtendedStyle, Win32.GetWindowLongPtr(window, ExtendedStyle) | Layered);
            lock (Gate)
            {
                // Пока программа окна молчала, его могли попросить вернуть
                var hidden = Wanted.Remove(window);
                if (!hidden)
                {
                    Win32.SetProp(window, Mark, Kept);
                }

                Win32.SetLayeredWindowAttributes(window, 0, hidden ? (byte)0 : (byte)255, ByAlpha);
                Working.Remove(window);
                Monitor.PulseAll(Gate);
            }
        });
    }

    /// <summary>Возвращает окну обычный вид.</summary>
    /// <param name="removeStyle">
    /// Снять и стиль, который мы добавили. Это сообщение окну, поэтому вызов ждёт его программу.
    /// Без этого окно выглядит так же, а вызов ничего не ждёт.
    /// </param>
    public static void Show(nint window, bool removeStyle)
    {
        lock (Gate)
        {
            Wanted.Remove(window);
            var until = Environment.TickCount64 + Patience;
            while (Working.Contains(window) && until - Environment.TickCount64 is > 0 and var left)
            {
                Monitor.Wait(Gate, (int)left);
            }

            if (Working.Contains(window))
            {
                return; // программа окна не отвечает: когда очнётся, окно останется видимым
            }

            var mark = Win32.GetProp(window, Mark);
            if (mark == 0)
            {
                return;
            }

            if (mark != Kept)
            {
                Win32.SetLayeredWindowAttributes(window, 0, 255, ByAlpha);
            }

            if (mark != WasThere && !removeStyle)
            {
                Win32.SetProp(window, Mark, Kept);
                return;
            }

            Win32.RemoveProp(window, Mark);
            if (mark == WasThere)
            {
                return;
            }
        }

        Win32.SetWindowLongPtr(window, ExtendedStyle, Win32.GetWindowLongPtr(window, ExtendedStyle) & ~Layered);
    }

    /// <summary>Возвращает обычный вид всем окнам этого класса, которые скрыла программа.</summary>
    public static void ShowAll(string className, bool removeStyle)
    {
        nint window = 0;
        while ((window = Win32.FindWindowEx(0, window, className, null)) != 0)
        {
            Show(window, removeStyle);
        }
    }

    /// <summary>Окно сейчас невидимо из-за прозрачности.</summary>
    public static bool IsHidden(nint window) =>
        IsLayered(window) && Win32.GetLayeredWindowAttributes(window, out _, out var alpha, out var flags) && (flags & ByAlpha) != 0 && alpha == 0;

    /// <summary>У окна есть стиль, с которым его можно сделать прозрачным.</summary>
    public static bool IsLayered(nint window) => (Win32.GetWindowLongPtr(window, ExtendedStyle) & Layered) != 0;
}
