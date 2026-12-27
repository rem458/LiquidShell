using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace LiquidShell.Native.Windows;

/// <summary>Что произошло с окном.</summary>
public enum WindowChange
{
    Shown,
    Hidden,
    Destroyed,

    /// <summary>Окно стало активным.</summary>
    Activated,

    /// <summary>Изменилось положение или размер. Приходит только для окна из <see cref="WindowTracker.Follow"/>.</summary>
    Moved,

    /// <summary>Пользователь начал перетаскивать окно или менять его размер.</summary>
    DragStarted,
    DragEnded,
}

/// <summary>
/// Следит за окнами всех программ снаружи, без внедрения кода в чужие процессы.
/// Все обработчики выполняются в собственном потоке с очередью сообщений.
/// </summary>
public sealed unsafe class WindowTracker : IDisposable
{
    private const uint EventForeground = 0x0003;
    private const uint EventMoveSizeStart = 0x000A;
    private const uint EventMoveSizeEnd = 0x000B;
    private const uint EventMinimizeStart = 0x0016;
    private const uint EventMinimizeEnd = 0x0017;
    private const uint EventDestroy = 0x8001;
    private const uint EventShow = 0x8002;
    private const uint EventHide = 0x8003;
    private const uint EventLocationChange = 0x800B;
    private const uint EventCloaked = 0x8017;
    private const uint EventUncloaked = 0x8018;
    private const uint SkipOwnProcess = 0x0002;
    private const uint AllInput = 0x04FF;
    private const uint InputAvailable = 0x0004;

    [ThreadStatic]
    private static WindowTracker? _current;

    private readonly Action<WindowChange, nint> _changed;
    private readonly Action<Exception> _failed;
    private readonly ConcurrentQueue<Action> _actions = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly List<(WindowChange Change, nint Window)> _pending = [];
    private readonly PriorityQueue<Action, long> _later = new();
    private readonly Thread _thread;
    private nint _followed;
    private nint _followHook;
    private volatile bool _stopping;

    /// <param name="started">Выполняется первым, когда события уже отслеживаются.</param>
    /// <param name="stopped">Выполняется последним.</param>
    public WindowTracker(
        Action started, Action stopped, Action<WindowChange, nint> changed, Action<Exception> failed)
    {
        _changed = changed;
        _failed = failed;
        _thread = new Thread(() => Run(started, stopped)) { IsBackground = true, Name = "Отслеживание окон" };
        _thread.SetApartmentState(ApartmentState.STA);
    }

    /// <summary>Начинает слежение. Отдельно от создания: обработчикам уже нужна ссылка на этот объект.</summary>
    public void Start() => _thread.Start();

    /// <summary>Выполняет действие в потоке отслеживания.</summary>
    public void Post(Action action)
    {
        _actions.Enqueue(action);
        _wake.Set();
    }

    /// <summary>То же, но через указанное время. Вызывать из обработчиков.</summary>
    public void PostLater(Action action, int milliseconds) => _later.Enqueue(action, Environment.TickCount64 + milliseconds);

    /// <summary>
    /// Следит за движением одного окна. Подписка на все окна сразу
    /// получала бы событие на каждое движение курсора. Вызывать из обработчиков.
    /// </summary>
    public void Follow(nint window)
    {
        if (window == _followed)
        {
            return;
        }

        if (_followHook != 0)
        {
            Win32.UnhookWinEvent(_followHook);
            _followHook = 0;
        }

        _followed = window;
        var thread = window == 0 ? 0 : Win32.GetWindowThreadProcessId(window, out _);
        if (thread != 0)
        {
            _followHook = Win32.SetWinEventHook(
                EventLocationChange, EventLocationChange, 0, &OnEvent, 0, thread, SkipOwnProcess);
        }
    }

    private void Run(Action started, Action stopped)
    {
        _current = this;
        nint[] hooks =
        [
            Hook(EventForeground, EventForeground),
            Hook(EventMoveSizeStart, EventMoveSizeEnd),
            Hook(EventMinimizeStart, EventMinimizeEnd),
            Hook(EventDestroy, EventHide),
            Hook(EventCloaked, EventUncloaked),
        ];

        Guard(started);
        var wake = _wake.SafeWaitHandle.DangerousGetHandle();
        while (!_stopping)
        {
            var wait = _later.TryPeek(out _, out var next) ? (uint)Math.Max(0, next - Environment.TickCount64) : uint.MaxValue;
            Win32.MsgWaitForMultipleObjectsEx(1, &wake, wait, AllInput, InputAvailable);
            while (Win32.PeekMessage(out var message, 0, 0, 0, 1))
            {
                Win32.DispatchMessage(message);
            }

            while (_actions.TryDequeue(out var action))
            {
                Guard(action);
            }

            while (_later.TryPeek(out _, out var due) && due <= Environment.TickCount64)
            {
                Guard(_later.Dequeue());
            }

            // Обработчик может получить новые события, они попадут в следующий проход
            var changes = _pending.ToArray();
            _pending.Clear();
            foreach (var (change, window) in changes)
            {
                Guard(() => _changed(change, window));
            }
        }

        Follow(0);
        foreach (var hook in hooks)
        {
            Win32.UnhookWinEvent(hook);
        }

        Guard(stopped);
        _current = null;
    }

    private static nint Hook(uint first, uint last) => Win32.SetWinEventHook(first, last, 0, &OnEvent, 0, 0, SkipOwnProcess);

    private void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception error)
        {
            _failed(error); // одно неудачное окно не должно останавливать слежение
        }
    }

    [UnmanagedCallersOnly]
    private static void OnEvent(nint hook, uint id, nint window, int item, int child, uint thread, uint time)
    {
        // Интересны только сами окна, а не их части, курсор и каретка
        if (_current is not { } tracker || window == 0 || item != 0 || child != 0)
        {
            return;
        }

        WindowChange? change = id switch
        {
            EventForeground => WindowChange.Activated,
            EventMoveSizeStart => WindowChange.DragStarted,
            EventMoveSizeEnd => WindowChange.DragEnded,
            EventMinimizeStart or EventHide or EventCloaked => WindowChange.Hidden,
            EventMinimizeEnd or EventShow or EventUncloaked => WindowChange.Shown,
            EventDestroy => WindowChange.Destroyed,
            EventLocationChange when window == tracker._followed => WindowChange.Moved,
            _ => null,
        };

        // Подряд идущие перемещения сливаются в одно
        if (change is { } value && (tracker._pending.Count == 0 || tracker._pending[^1] != (value, window)))
        {
            tracker._pending.Add((value, window));
        }
    }

    public void Dispose()
    {
        _stopping = true;
        _wake.Set();
        _thread.Join();
        _wake.Dispose();
    }
}
