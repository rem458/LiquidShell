using System.Runtime.InteropServices;

namespace LiquidShell.Native.Windows;

/// <summary>Окно на рабочем столе.</summary>
/// <param name="Frame">Видимые границы.</param>
/// <param name="Opacity">Общая непрозрачность окна: в его отдельном снимке она не учтена.</param>
public readonly record struct StackedWindow(nint Handle, NativeRect Frame, float Opacity);

/// <summary>
/// Окна, лежащие под заданными областями экрана, и сообщения о том, что их расположение
/// могло измениться. Создаётся и закрывается в одном потоке с очередью сообщений.
/// </summary>
public sealed unsafe class WindowStack : IDisposable
{
    private const uint EventForeground = 0x0003;
    private const uint EventMinimizeStart = 0x0016;
    private const uint EventMinimizeEnd = 0x0017;
    private const uint EventDestroy = 0x8001;
    private const uint EventReorder = 0x8004;
    private const uint EventLocationChange = 0x800B;
    private const uint EventCloaked = 0x8017;
    private const uint EventUncloaked = 0x8018;
    private const int CornerSize = 10;

    [ThreadStatic]
    private static WindowStack? _current;

    private readonly nint[] _hooks;

    public WindowStack()
    {
        _current = this;
        _hooks =
        [
            Hook(EventForeground, EventForeground),
            Hook(EventMinimizeStart, EventMinimizeEnd),
            Hook(EventDestroy, EventReorder),
            Hook(EventLocationChange, EventLocationChange),
            Hook(EventCloaked, EventUncloaked),
        ];
    }

    /// <summary>Расположение окон могло измениться. Сбрасывает тот, кто его перечитал.</summary>
    public bool IsChanged { get; set; } = true;

    /// <summary>
    /// Перечисляет окна сверху вниз, последним идёт рабочий стол. Полностью закрытые
    /// другими окнами пропускаются: снимать их незачем.
    /// </summary>
    /// <param name="skip">Окна, которых в списке быть не должно.</param>
    public static List<StackedWindow> Read(IReadOnlyList<NativeRect> areas, Predicate<nint> skip)
    {
        var result = new List<StackedWindow>();
        var open = new List<NativeRect>(areas);
        foreach (var window in WindowInspector.TopLevelWindows())
        {
            if (open.Count == 0)
            {
                break;
            }

            if (!Win32.IsWindowVisible(window) || Win32.IsIconic(window) || skip(window)
                || !WindowInspector.TryGetFrame(window, out var frame) || frame.Width < 2 || frame.Height < 2
                || !open.Exists(area => Intersects(area, frame)))
            {
                continue;
            }

            // Прозрачные для мыши окна — это накладки поверх экрана, а не то, что под панелью
            var extended = (uint)Win32.GetWindowLongPtr(window, -20);
            if ((extended & Win32.WsExTransparent) != 0 || !WindowInspector.IsShown(window)
                || (Win32.GetWindowDisplayAffinity(window, out var affinity) && affinity != Win32.AffinityNone))
            {
                continue;
            }

            // Невидимые накладки во весь экран держат, например, программы записи: их снимок — сплошной белый лист
            var opacity = 1f;
            if ((extended & Win32.WsExLayered) != 0 && Win32.GetLayeredWindowAttributes(window, out _, out var alpha, out var flags))
            {
                const uint colorKey = 1;
                const uint useAlpha = 2;
                opacity = (flags & colorKey) != 0 ? 0f : (flags & useAlpha) != 0 ? alpha / 255f : 1f;
            }

            if (opacity < 0.02f)
            {
                continue;
            }

            result.Add(new StackedWindow(window, frame, opacity));
            if ((extended & (Win32.WsExLayered | Win32.WsExNoRedirectionBitmap)) == 0 || WindowInspector.IsDesktop(window))
            {
                var corner = Win32.IsZoomed(window) || WindowInspector.IsDesktop(window) ? 0 : CornerSize;
                open.RemoveAll(area => frame.Left + corner <= area.Left && frame.Top + corner <= area.Top
                    && frame.Right - corner >= area.Right && frame.Bottom - corner >= area.Bottom);
            }
        }

        return result;
    }

    public static bool Intersects(in NativeRect a, in NativeRect b) =>
        a.Left < b.Right && a.Right > b.Left && a.Top < b.Bottom && a.Bottom > b.Top;

    private static nint Hook(uint first, uint last) => Win32.SetWinEventHook(first, last, 0, &OnEvent, 0, 0, 0);

    [UnmanagedCallersOnly]
    private static void OnEvent(nint hook, uint id, nint window, int item, int child, uint thread, uint time)
    {
        // Порядок окон меняется у рабочего стола, остальное интересно только у самих окон
        if (_current is { } stack && window != 0 && child == 0
            && (item == 0 || id == EventReorder) && (id != EventLocationChange || Win32.GetAncestor(window, 2) == window))
        {
            stack.IsChanged = true;
        }
    }

    public void Dispose()
    {
        foreach (var hook in _hooks)
        {
            Win32.UnhookWinEvent(hook);
        }

        _current = null;
    }
}