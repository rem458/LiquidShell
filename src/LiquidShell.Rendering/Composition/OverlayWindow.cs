using System.ComponentModel;
using System.Runtime.InteropServices;
using LiquidShell.Native;
using LiquidShell.Native.Shell;
using LiquidShell.Native.Windows;

namespace LiquidShell.Rendering.Composition;

/// <summary>Событие мыши над панелью.</summary>
/// <param name="Action">Что произошло.</param>
/// <param name="X">Положение относительно левого края видимого окна, px.</param>
/// <param name="Y">Положение относительно верхнего края видимого окна, px.</param>
/// <param name="Delta">Поворот колеса, 120 — один щелчок.</param>
public readonly record struct PointerEvent(PointerAction Action, int X, int Y, int Delta);

/// <summary>Событие мыши.</summary>
public enum PointerAction
{
    Move,
    Leave,
    Down,
    Up,
    SecondaryUp,

    /// <summary>Отпущено колёсико.</summary>
    MiddleUp,
    Wheel,

    /// <summary>Нажатие прервано, например окно спрятали.</summary>
    Cancel,
}

/// <summary>
/// Панель поверх рабочего стола. Состоит из двух окон: видимое рисует стекло с тенью
/// и пропускает мышь насквозь, а невидимое принимает нажатия.
/// Так тень не мешает щёлкать по тому, что находится под ней.
/// Создавать и использовать панель нужно в потоке с очередью сообщений.
/// </summary>
public sealed unsafe partial class OverlayWindow : IDisposable
{
    private const string ClassName = "LiquidShell.Overlay";
    private const nint Topmost = -1;
    private const nint ArrowCursor = 32512;
    private const uint WmSetCursor = 0x0020;

    private static readonly Dictionary<nint, OverlayWindow> Instances = [];
    private static bool _registered;

    private readonly nint _view;
    private readonly nint _input;
    private NativeRect _panel;
    private int _padding;
    private NativeRect? _inputArea;
    private bool _pressed;
    private bool _tracking;
    private readonly bool _activatable;
    private bool _disposed;
    private DropTarget? _drop;
    private NativePoint? _dragged;
    private uint _shellMessage;

    /// <param name="activatable">Может ли панель получать фокус клавиатуры.</param>
    public OverlayWindow(string title, NativeRect panel, int padding, bool activatable)
    {
        Register();
        _panel = panel;
        _padding = padding;
        _activatable = activatable;

        const uint common = Win32.WsExTopmost | Win32.WsExToolWindow | Win32.WsExNoRedirectionBitmap;
        _input = Create(title, common | (activatable ? 0 : Win32.WsExNoActivate), 0);
        try
        {
            _view = Create(
                null, common | Win32.WsExNoActivate | Win32.WsExTransparent | Win32.WsExLayered, _input);
            Win32.SetLayeredWindowAttributes(_view, 0, 255, 2);
            Instances.Add(_input, this);
        }
        catch
        {
            Win32.DestroyWindow(_input);
            throw;
        }

        Place();
    }

    /// <summary>Мышь над панелью.</summary>
    public event Action<PointerEvent>? Pointer;

    /// <summary>Нажата клавиша; аргумент — её виртуальный код.</summary>
    public event Action<int>? KeyPressed;

    /// <summary>Введён символ.</summary>
    public event Action<char>? CharacterTyped;

    /// <summary>Фокус ушёл в другое окно.</summary>
    public event Action? Deactivated;

    /// <summary>Изменились мониторы или их разрешение.</summary>
    public event Action? DisplayChanged;

    /// <summary>Окно закрывается системой или пользователем.</summary>
    public event Action? Closing;

    /// <summary>В буфере обмена новое содержимое. Приходит после <see cref="WatchClipboard"/>.</summary>
    public event Action? ClipboardChanged;

    /// <summary>Чужое окно мигает и просит внимания. Приходит после <see cref="WatchAttention"/>.</summary>
    public event Action<nint>? AttentionAsked;

    /// <summary>Изменился масштаб экрана.</summary>
    public event Action? DpiChanged;

    /// <summary>Окно, в которое выводится изображение.</summary>
    public nint View => _view;

    /// <summary>Окно, принимающее мышь и клавиатуру.</summary>
    public nint Input => _input;

    /// <summary>Положение панели без тени.</summary>
    public NativeRect Panel => _panel;

    /// <summary>Положение видимого окна вместе с полем для тени.</summary>
    public NativeRect Bounds => new()
    {
        Left = _panel.Left - _padding,
        Top = _panel.Top - _padding,
        Right = _panel.Right + _padding,
        Bottom = _panel.Bottom + _padding,
    };

    /// <summary>Над панелью несут файл. О его движении сообщает <see cref="Pointer"/>.</summary>
    public bool IsDragOver { get; private set; }

    /// <summary>Над панелью несут именно файлы, а не текст.</summary>
    public bool IsFileOver => IsDragOver && _drop?.HasFiles != false;

    /// <summary>Файлы отпустили над местом <see cref="DropTarget.Own"/>.</summary>
    public event Action<IReadOnlyList<string>>? FilesDropped;

    /// <summary>Файлы, которые несут над панелью.</summary>
    public IReadOnlyList<string> DraggedFiles { get; set; } = [];

    /// <summary>Папка под курсором, которая примет файл, если его отпустить.</summary>
    public string? DropPath { get; set; }

    public void WatchClipboard() => ClipboardWatch.Subscribe(_input);

    /// <summary>Замечать окна, которые просят внимания.</summary>
    public void WatchAttention()
    {
        _shellMessage = RegisterWindowMessage("SHELLHOOK");
        RegisterShellHookWindow(_input);
    }

    /// <summary>Замечать файлы, которые несут над панелью.</summary>
    public void WatchDrag()
    {
        if (_drop is null)
        {
            _drop = new DropTarget(_input, point =>
            {
                if (point is not null)
                {
                    DraggedFiles = _drop!.Files;
                }

                Drag(point);
                return DropPath;
            });
            _drop.Dropped += files => FilesDropped?.Invoke(files);
        }
    }

    /// <param name="point">Где курсор на экране; null — файл унесли или отпустили.</param>
    public void Drag(NativePoint? point)
    {
        if (point is { } place)
        {
            if (_dragged is { } last && last.X == place.X && last.Y == place.Y)
            {
                return; // Windows сообщает о файле и тогда, когда он не движется
            }

            _dragged = point;
            IsDragOver = true;
            Pointer?.Invoke(new PointerEvent(PointerAction.Move, place.X - Bounds.Left, place.Y - Bounds.Top, 0));
        }
        else
        {
            Pointer?.Invoke(new PointerEvent(PointerAction.Leave, 0, 0, 0));
            (_dragged, DropPath, IsDragOver, DraggedFiles) = (null, null, false, []);
        }
    }

    public float Scale => Win32.GetDpiForWindow(_input) / 96f;

    public void Show(bool activate)
    {
        Win32.ShowWindow(_input, activate ? Win32.SwShow : Win32.SwShowNoActivate);
        Win32.ShowWindow(_view, Win32.SwShowNoActivate);
        if (activate)
        {
            WindowActions.TakeForeground(_input);
        }
    }

    public void Hide()
    {
        Win32.ShowWindow(_view, Win32.SwHide);
        Win32.ShowWindow(_input, Win32.SwHide);
    }

    public void SetPanel(NativeRect panel, int padding)
    {
        if (Equals(_panel, panel) && _padding == padding)
        {
            return;
        }

        _panel = panel;
        _padding = padding;
        Place();
    }

    /// <summary>Область, принимающая мышь, если она не совпадает с панелью.</summary>
    public void SetInputArea(NativeRect? area)
    {
        if (!Equals(_inputArea, area))
        {
            _inputArea = area;
            Place();
        }
    }

    /// <summary>Над панелью курсор не виден.</summary>
    public bool HidesCursor { get; set; }

    /// <summary>Поднимает панель над остальными.</summary>
    public void BringToFront()
    {
        const uint flags = Win32.SwpNoActivate | Win32.SwpNoMove | Win32.SwpNoSize;
        Win32.SetWindowPos(_input, Topmost, 0, 0, 0, 0, flags);
        Win32.SetWindowPos(_view, Topmost, 0, 0, 0, 0, flags);
    }

    /// <summary>
    /// Поднимает панель со стола над поднятым рабочим столом. Окно-владелец Windows в это время
    /// не поднимает само по себе, поэтому оно встаёт вслед за видимым.
    /// </summary>
    public void RaiseFromDesktop()
    {
        const uint keepOwner = 0x0200;
        const uint flags = Win32.SwpNoActivate | Win32.SwpNoMove | Win32.SwpNoSize | keepOwner;
        Win32.SetWindowPos(_view, Topmost, 0, 0, 0, 0, flags);
        Win32.SetWindowPos(_input, _view, 0, 0, 0, 0, flags);
    }

    /// <summary>Опускает панель под все окна, на рабочий стол.</summary>
    public void SendToBack()
    {
        const nint notTopmost = -2;
        const nint bottom = 1;
        const uint flags = Win32.SwpNoActivate | Win32.SwpNoMove | Win32.SwpNoSize;
        foreach (var place in (nint[])[notTopmost, bottom])
        {
            Win32.SetWindowPos(_view, place, 0, 0, 0, 0, flags);
            Win32.SetWindowPos(_input, place, 0, 0, 0, 0, flags);
        }
    }

    /// <summary>Ставит панель сразу под чужим окном.</summary>
    public void PlaceBelow(nint window)
    {
        const uint flags = Win32.SwpNoActivate | Win32.SwpNoMove | Win32.SwpNoSize;
        Win32.SetWindowPos(_view, window, 0, 0, 0, 0, flags);
        Win32.SetWindowPos(_input, _view, 0, 0, 0, 0, flags);
    }

    private void Place()
    {
        const uint flags = Win32.SwpNoActivate | Win32.SwpNoZOrder;
        var bounds = Bounds;
        var input = _inputArea ?? _panel;
        Win32.SetWindowPos(_view, 0, bounds.Left, bounds.Top, bounds.Width, bounds.Height, flags);
        Win32.SetWindowPos(_input, 0, input.Left, input.Top, input.Width, input.Height, flags);
    }

    private nint Handle(uint message, nuint wParam, nint lParam)
    {
        const nuint flash = 0x8006;
        if (message == _shellMessage && message != 0)
        {
            if (wParam == flash)
            {
                AttentionAsked?.Invoke(lParam);
            }

            return 0;
        }

        switch (message)
        {
            case Win32.WmLButtonDown:
                _pressed = true;
                Win32.SetCapture(_input);
                Raise(PointerAction.Down, lParam);
                return 0;

            case Win32.WmMouseMove:
                if (!_tracking)
                {
                    var request = new Win32.TrackMouse { Size = (uint)sizeof(Win32.TrackMouse), Flags = 2, Window = _input };
                    _tracking = Win32.TrackMouseEvent(ref request);
                }

                Raise(PointerAction.Move, lParam);
                return 0;

            case Win32.WmMouseLeave:
                _tracking = false;
                Raise(PointerAction.Leave, 0);
                return 0;

            case Win32.WmLButtonUp when _pressed:
                _pressed = false;
                Win32.ReleaseCapture();
                Raise(PointerAction.Up, lParam);
                return 0;

            case Win32.WmCaptureChanged when _pressed:
                _pressed = false;
                Raise(PointerAction.Cancel, 0);
                return 0;

            case Win32.WmRButtonUp:
                Raise(PointerAction.SecondaryUp, lParam);
                return 0;

            case Win32.WmMButtonUp:
                Raise(PointerAction.MiddleUp, lParam);
                return 0;

            case Win32.WmMouseWheel:
                Win32.GetCursorPos(out var cursor);
                var bounds = Bounds;
                Pointer?.Invoke(new PointerEvent(
                    PointerAction.Wheel, cursor.X - bounds.Left, cursor.Y - bounds.Top, (short)((nint)wParam >> 16)));
                return 0;

            case WmSetCursor when HidesCursor:
                Win32.SetCursor(0);
                return 1;

            case Win32.WmMouseActivate when !_activatable:
                return Win32.MouseNoActivate;

            case Win32.WmActivate when ((nint)wParam & 0xFFFF) == 0:
                Deactivated?.Invoke();
                return 0;

            case Win32.WmChar:
                CharacterTyped?.Invoke((char)wParam);
                return 0;

            case Win32.WmDisplayChange:
                DisplayChanged?.Invoke();
                return 0;

            case ClipboardWatch.Message:
                ClipboardChanged?.Invoke();
                return 0;

            case Win32.WmKeyDown:
                KeyPressed?.Invoke((int)wParam);
                return 0;

            case Win32.WmDpiChanged:
                DpiChanged?.Invoke();
                return 0;

            case Win32.WmClose:
                Closing?.Invoke();
                return 0;
        }

        return Win32.DefWindowProc(_input, message, wParam, lParam);
    }

    /// <summary>Переводит координаты принимающего окна в координаты видимого.</summary>
    private void Raise(PointerAction action, nint position)
    {
        var input = _inputArea ?? _panel;
        var bounds = Bounds;
        Pointer?.Invoke(new PointerEvent(
            action, (short)position + input.Left - bounds.Left, (short)(position >> 16) + input.Top - bounds.Top, 0));
    }

    private static nint Create(string? title, uint extendedStyle, nint owner)
    {
        var window = Win32.CreateWindowEx(extendedStyle, ClassName, title, Win32.WsPopup, 0, 0, 1, 1, owner, 0, 0, 0);
        return window != 0 ? window : throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    private static void Register()
    {
        if (_registered)
        {
            return;
        }

        fixed (char* name = ClassName)
        {
            var description = new Win32.WindowClass
            {
                Size = (uint)sizeof(Win32.WindowClass),
                Procedure = &Procedure,
                Cursor = Win32.LoadCursor(0, ArrowCursor),
                ClassName = name,
            };
            if (Win32.RegisterClassEx(description) == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }

        _registered = true;
    }

    [UnmanagedCallersOnly]
    private static nint Procedure(nint window, uint message, nuint wParam, nint lParam) =>
        Instances.TryGetValue(window, out var overlay)
            ? overlay.Handle(message, wParam, lParam)
            : Win32.DefWindowProc(window, message, wParam, lParam);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_shellMessage != 0)
        {
            DeregisterShellHookWindow(_input);
        }

        _drop?.Dispose();
        Instances.Remove(_input);
        Win32.DestroyWindow(_view);
        Win32.DestroyWindow(_input);
    }

    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessage(string name);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterShellHookWindow(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeregisterShellHookWindow(nint window);
}
