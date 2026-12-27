using System.Runtime.InteropServices;
using LiquidShell.Core.Safety;

namespace LiquidShell.Native.Windows;

/// <summary>Оформление, которое DWM разрешает задать чужому окну.</summary>
/// <param name="BorderColor">Цвет рамки в формате 0x00BBGGRR.</param>
/// <param name="Backdrop">Полупрозрачный фон заголовка; null — оставить тот, что выбрала сама программа.</param>
public sealed record WindowStyle(int BorderColor, bool? Backdrop);

/// <summary>Меняет оформление чужих окон средствами DWM, без внедрения в процессы.</summary>
public static unsafe class DwmStyler
{
    private const uint CornerPreference = 33;
    private const uint BorderColorAttribute = 34;
    private const uint SystemBackdropType = 38;

    private const int CornerDefault = 0;
    private const int CornerRound = 2;
    private const int BackdropAuto = 0;
    private const int BackdropAcrylic = 3;
    private const int ColorDefault = unchecked((int)0xFFFFFFFF);

    /// <summary>
    /// Применяет оформление. Окно сначала попадает в журнал, и только потом меняется.
    /// </summary>
    /// <returns>false, если окно закрыто или недоступно (например, запущено от администратора).</returns>
    public static bool Apply(nint window, WindowStyle style, SessionJournal journal)
    {
        if (Win32.GetWindowThreadProcessId(window, out var processId) == 0)
        {
            return false;
        }

        journal.RecordWindow(new StyledWindow(
            window, processId, Get(window, CornerPreference, CornerDefault), Get(window, SystemBackdropType, BackdropAuto)));

        var corner = Set(window, CornerPreference, CornerRound);
        var border = Set(window, BorderColorAttribute, style.BorderColor);
        var backdrop = Set(window, SystemBackdropType, style.Backdrop switch
        {
            true => BackdropAcrylic,
            false => BackdropAuto,
            null => journal.FindWindow(window)?.Backdrop ?? BackdropAuto,
        });
        if (corner && border && backdrop)
        {
            return true;
        }

        if (!corner && !border && !backdrop)
        {
            journal.ForgetWindow(window); // Windows отказала во всём, окно осталось прежним
        }
        else
        {
            Restore(window, journal);
        }

        return false;
    }

    /// <summary>
    /// Включает и выключает собственную анимацию Windows у окна: пока его двигаем мы, вторая поверх не нужна.
    /// Если программа оборвётся, окно всего лишь останется без анимации до закрытия.
    /// </summary>
    public static bool SetTransitions(nint window, bool enabled)
    {
        const uint forceDisabled = 3;
        return Set(window, forceDisabled, enabled ? 0 : 1);
    }

    /// <summary>Возвращает окну прежний вид и убирает его из журнала.</summary>
    public static void Restore(nint window, SessionJournal journal)
    {
        if (journal.FindWindow(window) is { } original && Reset(original))
        {
            journal.ForgetWindow(window);
        }
    }

    /// <summary>
    /// Прочитать прежний цвет рамки DWM не даёт, поэтому для него
    /// восстанавливается значение по умолчанию.
    /// </summary>
    private static bool Reset(nint window, int corner, int backdrop) =>
        Set(window, CornerPreference, corner)
        & Set(window, BorderColorAttribute, ColorDefault)
        & Set(window, SystemBackdropType, backdrop);

    /// <summary>Возвращает оформление окна из журнала, если это всё ещё то же самое окно.</summary>
    /// <returns>false, если окно существует, но сбросить его не удалось.</returns>
    public static bool Reset(StyledWindow window)
    {
        var handle = (nint)window.Handle;
        if (Win32.GetWindowThreadProcessId(handle, out var processId) == 0 || processId != window.ProcessId)
        {
            return true; // окно закрыто, возвращать нечего
        }

        return Reset(handle, window.Corner, window.Backdrop) || !Win32.IsWindow(handle);
    }

    /// <summary>
    /// Запасной путь, когда журнал повреждён: сбрасывает видимые окна с принудительным
    /// скруглением, то есть похожие на оформленные нами.
    /// </summary>
    public static void ResetAll() => Win32.EnumWindows(&ResetVisible, 0);

    [UnmanagedCallersOnly]
    private static int ResetVisible(nint window, nint parameter)
    {
        if (Win32.IsWindowVisible(window) && Get(window, CornerPreference, CornerDefault) == CornerRound)
        {
            Reset(window, CornerDefault, BackdropAuto);
        }

        return 1;
    }

    private static int Get(nint window, uint attribute, int fallback)
    {
        int value;
        return Win32.DwmGetWindowAttribute(window, attribute, &value, sizeof(int)) >= 0 ? value : fallback;
    }

    private static bool Set(nint window, uint attribute, int value) =>
        Win32.DwmSetWindowAttribute(window, attribute, value, sizeof(int)) >= 0;
}
