using System.Runtime.InteropServices;

namespace LiquidShell.Native.Shell;

/// <summary>
/// Забирает правый щелчок по свободному месту рабочего стола и рамку выделения. Щелчки по значкам и окнам
/// и щелчок с Shift остаются Windows. Перехват стоит, только пока он нужен: в полноэкранных
/// программах его нет совсем, поэтому на игры он не влияет.
/// </summary>
public sealed unsafe partial class DesktopMouseHook : IDisposable
{
    private const int MouseLowLevel = 14;
    private const uint Apply = 0x8001;

    private static DesktopMouseHook? _current;

    private readonly Func<NativePoint, bool> _clicked;
    private readonly DesktopSelection? _selection;
    private readonly Action<NativePoint>? _pressedAnywhere;
    private readonly Thread _thread;
    private uint _threadId;
    private bool _swallowed;
    private NativePoint _pressedAt;
    private bool _pressed;
    private bool _dragging;
    private volatile bool _menu;
    private volatile bool _frame;
    private volatile bool _buttons;

    /// <param name="clicked">Вызывается в потоке перехвата и должно вернуться сразу; false — оставить щелчок Windows.</param>
    /// <param name="selection">Рамка выделения; null — остаётся стандартная.</param>
    /// <param name="pressed">Нажата левая кнопка в любом месте. Вызывается в потоке перехвата и должно вернуться сразу.</param>
    public DesktopMouseHook(Func<NativePoint, bool> clicked, DesktopSelection? selection = null, Action<NativePoint>? pressed = null)
    {
        (_clicked, _selection, _pressedAnywhere) = (clicked, selection, pressed);
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "Перехват мыши", Priority = ThreadPriority.Highest };
        _thread.Start();
        ready.Wait();
    }

    /// <param name="menu">Забирать правый щелчок.</param>
    /// <param name="frame">Забирать рамку выделения.</param>
    /// <param name="buttons">Сообщать о каждом нажатии левой кнопки: по нему видно, что окно сейчас свернут или закроют.</param>
    public void Enable(bool menu, bool frame = false, bool buttons = false)
    {
        if (_menu != menu || _frame != frame || _buttons != buttons)
        {
            (_menu, _frame, _buttons) = (menu, frame, buttons);
            PostThreadMessage(_threadId, Apply, 0, 0);
        }
    }

    /// <summary>Повторяет щелчок в той же точке, но уже для Windows.</summary>
    public static void Replay(NativePoint point)
    {
        const uint down = 0x0008;
        const uint up = 0x0010;
        SetCursorPos(point.X, point.Y);
        SendMouse(down, 0, 0, 0, Keyboard.Signature);
        SendMouse(up, 0, 0, 0, Keyboard.Signature);
    }

    private void Run(ManualResetEventSlim ready)
    {
        _threadId = GetCurrentThreadId();
        _current = this;
        Win32.PeekMessage(out _, 0, 0, 0, 0); // создаёт очередь сообщений
        ready.Set();
        nint hook = 0;
        while (GetMessage(out var message, 0, 0, 0) > 0)
        {
            if (message.Id != Apply)
            {
                continue;
            }

            if ((_menu || _frame || _buttons) && hook == 0)
            {
                _swallowed = _pressed = _dragging = false;
                hook = SetWindowsHookEx(MouseLowLevel, &OnMouse, 0, 0);
            }
            else if (!_menu && !_frame && !_buttons && hook != 0)
            {
                UnhookWindowsHookEx(hook);
                hook = 0;
                if (_dragging)
                {
                    _selection!.End();
                }
            }
        }

        if (hook != 0)
        {
            UnhookWindowsHookEx(hook);
        }

        _current = null;
    }

    [UnmanagedCallersOnly]
    private static nint OnMouse(int code, nuint message, MouseInfo* info)
    {
        const uint rightDown = 0x0204;
        const uint rightUp = 0x0205;
        if (code != 0 || info->Extra == Keyboard.Signature || _current is not { } hook)
        {
            return CallNextHookEx(0, code, message, (nint)info);
        }

        if (hook.HandleLeft(message, info->Point))
        {
            return 1;
        }

        if (message is rightDown or rightUp)
        {
            if (message == rightDown)
            {
                hook._swallowed = hook._menu && Win32.GetAsyncKeyState(Keyboard.Shift) >= 0 && DesktopView.IsEmptyPlace(info->Point);
                if (hook._swallowed)
                {
                    return 1;
                }
            }
            else if (hook._swallowed)
            {
                hook._swallowed = false;
                if (!hook._clicked(info->Point))
                {
                    var point = info->Point;
                    ThreadPool.QueueUserWorkItem(_ => Replay(point));
                }

                return 1;
            }
        }

        return CallNextHookEx(0, code, message, (nint)info);
    }

    /// <summary>
    /// Нажатие на пустом месте придерживаем до отпускания. Если мышь не сдвинулась, Проводник получает обычный щелчок,
    /// а если сдвинулась — рамку рисуем мы, и он о нажатии не узнаёт.
    /// </summary>
    /// <returns>true, если событие не должно дойти до Windows.</returns>
    private bool HandleLeft(nuint message, NativePoint point)
    {
        const uint move = 0x0200;
        const uint leftDown = 0x0201;
        const uint leftUp = 0x0202;
        const int slack = 4;
        switch (message)
        {
            case leftDown:
                if (_buttons)
                {
                    _pressedAnywhere?.Invoke(point);
                }

                _pressed = _frame && _selection is not null && !IsHeld(Keyboard.Shift) && !IsHeld(Keyboard.Control) && !IsHeld(Keyboard.Alt)
                    && DesktopView.IsEmptyPlace(point);
                _dragging = false;
                _pressedAt = point;
                return _pressed;

            case move when _pressed:
                _dragging |= Math.Abs(point.X - _pressedAt.X) > slack || Math.Abs(point.Y - _pressedAt.Y) > slack;
                if (_dragging)
                {
                    _selection!.Drag(_pressedAt, point);
                }

                return false;

            case leftUp when _pressed:
                _pressed = false;
                if (_dragging)
                {
                    _dragging = false;
                    _selection!.End();
                }
                else
                {
                    ThreadPool.QueueUserWorkItem(_ => Click());
                }

                return true;
        }

        return false;
    }

    private static bool IsHeld(int key) => Win32.GetAsyncKeyState(key) < 0;

    private static void Click()
    {
        SendMouse(0x0002, 0, 0, 0, Keyboard.Signature);
        SendMouse(0x0004, 0, 0, 0, Keyboard.Signature);
    }

    public void Dispose()
    {
        PostThreadMessage(_threadId, Win32.WmQuit, 0, 0);
        _thread.Join();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInfo
    {
        public NativePoint Point;
        public uint Data;
        public uint Flags;
        public uint Time;
        public nuint Extra;
    }

    [LibraryImport("user32.dll", EntryPoint = "SetWindowsHookExW")]
    private static partial nint SetWindowsHookEx(int kind, delegate* unmanaged<int, nuint, MouseInfo*, nint> callback, nint module, uint thread);

    [LibraryImport("user32.dll")]
    private static partial nint CallNextHookEx(nint hook, int code, nuint message, nint info);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWindowsHookEx(nint hook);

    [LibraryImport("user32.dll", EntryPoint = "GetMessageW")]
    private static partial int GetMessage(out NativeMessage message, nint window, uint min, uint max);

    [LibraryImport("user32.dll", EntryPoint = "PostThreadMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostThreadMessage(uint thread, uint message, nuint wParam, nint lParam);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetCursorPos(int x, int y);

    [LibraryImport("user32.dll", EntryPoint = "mouse_event")]
    private static partial void SendMouse(uint flags, uint x, uint y, uint data, nuint extra);
}