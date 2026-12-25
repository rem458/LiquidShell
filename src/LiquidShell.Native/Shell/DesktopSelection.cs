using System.ComponentModel;
using System.Runtime.InteropServices;
using LiquidShell.Native.Windows;

namespace LiquidShell.Native.Shell;

/// <summary>
/// Рамка выделения на рабочем столе в духе macOS. Стандартную перекрасить нельзя: её цвет общий
/// с выделением текста во всех программах. Поэтому рамку рисуем сами, а значки выбирает Проводник по нашей просьбе.
/// Рамка живёт в своём потоке и рисуется, только пока её тянут.
/// </summary>
public sealed unsafe class DesktopSelection : IDisposable
{
    private const string ClassName = "LiquidShell.Selection";
    private const uint UseAlpha = 2;
    private const uint Fill = 0x30303030; // белый с прозрачностью 19 %, цвет уже умножен
    private const uint Light = 0xB0B0B0B0;
    private const uint Shade = 0x30000000;

    private readonly Action _began;
    private readonly Action<string>? _log;
    private readonly Thread _thread;
    private readonly AutoResetEvent _changed = new(false);
    private readonly Lock _gate = new();
    private (NativePoint From, NativePoint To, bool Active) _request;
    private volatile bool _stopping;
    private volatile int _shown;

    // Дальше — только в потоке рамки
    private nint _window;
    private nint _context;
    private nint _bitmap;
    private nint _previous;
    private uint* _bits;
    private NativeRect _bounds;
    private DesktopView.IconMap? _icons;

    /// <param name="began">Рамку начали тянуть. Вызывается в потоке рамки.</param>
    /// <param name="log">Записывает неудачи.</param>
    public DesktopSelection(Action began, Action<string>? log = null)
    {
        (_began, _log) = (began, log);
        _thread = new Thread(Run) { IsBackground = true, Name = "Рамка выделения" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    /// <summary>Сколько раз рамка нарисована: нужно тестам.</summary>
    public int Shown => _shown;

    /// <summary>Рамка от точки нажатия до курсора. Вызывается перехватчиком мыши и сразу возвращается.</summary>
    public void Drag(NativePoint from, NativePoint to) => Request((from, to, true));

    /// <summary>Кнопку отпустили: рамка растворяется, выбранные значки остаются выбранными.</summary>
    public void End() => Request(default);

    private void Request((NativePoint, NativePoint, bool) request)
    {
        lock (_gate)
        {
            _request = request;
        }

        _changed.Set();
    }

    private void Run()
    {
        Win32.PeekMessage(out _, 0, 0, 0, 0);
        var dragging = false;
        NativeRect frame = default;
        while (!_stopping)
        {
            _changed.WaitOne();
            (NativePoint From, NativePoint To, bool Active) request;
            lock (_gate)
            {
                request = _request;
            }

            try
            {
                if (request.Active && !dragging)
                {
                    dragging = true;
                    Prepare();
                    _began();
                }

                if (request.Active)
                {
                    frame = Between(request.From, request.To);
                    Show(frame);
                    _icons?.Select(frame);
                }
                else if (dragging)
                {
                    dragging = false;
                    FadeOut(frame);
                    Release();
                }
            }
            catch (Exception error) when (error is COMException or Win32Exception or InvalidCastException)
            {
                // Проводник перезапускается: рамка подождёт следующего раза
                _icons = null;
                _log?.Invoke($"Рамка выделения: {error.Message}");
            }

            while (Win32.PeekMessage(out var message, 0, 0, 0, 1))
            {
                Win32.DispatchMessage(message);
            }
        }

        Release();
        if (_window != 0)
        {
            Win32.DestroyWindow(_window);
        }
    }

    internal static NativeRect Between(NativePoint first, NativePoint second) => new()
    {
        Left = Math.Min(first.X, second.X), Top = Math.Min(first.Y, second.Y),
        Right = Math.Max(first.X, second.X) + 1, Bottom = Math.Max(first.Y, second.Y) + 1,
    };

    private void Prepare()
    {
        const int left = 76;
        const int top = 77;
        const int width = 78;
        const int height = 79;
        _bounds = new NativeRect { Left = Win32.GetSystemMetrics(left), Top = Win32.GetSystemMetrics(top) };
        _bounds.Right = _bounds.Left + Win32.GetSystemMetrics(width);
        _bounds.Bottom = _bounds.Top + Win32.GetSystemMetrics(height);
        if (_window == 0)
        {
            Register();
            _window = Win32.CreateWindowEx(
                Win32.WsExLayered | Win32.WsExTransparent | Win32.WsExToolWindow | Win32.WsExNoActivate,
                ClassName, ClassName, Win32.WsPopup, 0, 0, 1, 1, 0, 0, 0, 0);
            if (_window == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }

        _context = Win32.CreateCompatibleDC(0);
        var header = new Win32.BitmapHeader
        {
            Size = (uint)sizeof(Win32.BitmapHeader), Width = _bounds.Width, Height = -_bounds.Height, Planes = 1, BitCount = 32,
        };
        _bitmap = Win32.CreateDIBSection(_context, header, 0, out var bits, 0, 0);
        if (_bitmap == 0)
        {
            Release();
            throw new Win32Exception(Tr("Не хватило памяти для рамки выделения"));
        }

        _previous = Win32.SelectObject(_context, _bitmap);
        _bits = (uint*)bits;

        WindowActions.TakeForeground(DesktopView.Window); // рабочий стол становится активным, как при обычном щелчке
        const uint previousWindow = 3;
        const uint flags = Win32.SwpNoActivate | Win32.SwpNoMove | Win32.SwpNoSize;
        var above = Win32.GetWindow(DesktopView.Window, previousWindow);
        if (above != _window)
        {
            Win32.SetWindowPos(_window, above, 0, 0, 0, 0, flags); // сразу над рабочим столом, но под окнами программ
        }

        _icons = DesktopView.ReadIcons();
    }

    private void Show(NativeRect frame)
    {
        if (_bits is null)
        {
            return;
        }

        frame.Left = Math.Max(frame.Left, _bounds.Left);
        frame.Top = Math.Max(frame.Top, _bounds.Top);
        frame.Right = Math.Min(frame.Right, _bounds.Right);
        frame.Bottom = Math.Min(frame.Bottom, _bounds.Bottom);
        if (frame.Width <= 0 || frame.Height <= 0)
        {
            return;
        }

        Paint(_bits, _bounds.Width, frame.Width, frame.Height);
        Update(frame, 255);
        Win32.ShowWindow(_window, Win32.SwShowNa);
        _shown++;
    }

    /// <summary>Тонкая светлая рамка, снаружи едва заметная тёмная: видно и на белых обоях.</summary>
    internal static void Paint(uint* bits, int stride, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var row = new Span<uint>(bits + ((long)y * stride), width);
            var edge = Math.Min(y, height - 1 - y);
            row.Fill(edge == 0 ? Shade : edge == 1 ? Light : Fill);
            if (edge > 0 && width > 3)
            {
                row[1] = row[^2] = Light;
            }

            row[0] = row[^1] = Shade;
        }
    }

    private void Update(NativeRect frame, byte alpha)
    {
        var position = new NativePoint { X = frame.Left, Y = frame.Top };
        var size = new NativePoint { X = frame.Width, Y = frame.Height };
        Win32.UpdateLayeredWindow(_window, 0, position, size, _context, default, 0, 0x01000000u | ((uint)alpha << 16), UseAlpha);
    }

    private void FadeOut(NativeRect frame)
    {
        for (var alpha = 224; alpha > 0; alpha -= 32)
        {
            Update(frame, (byte)alpha);
            _ = Win32.DwmFlush();
            lock (_gate)
            {
                if (_request.Active)
                {
                    break; // уже тянут следующую
                }
            }
        }

        Win32.ShowWindow(_window, Win32.SwHide);
    }

    private void Release()
    {
        _icons?.Dispose();
        _icons = null;
        if (_context != 0)
        {
            Win32.SelectObject(_context, _previous);
            Win32.DeleteObject(_bitmap);
            Win32.DeleteDC(_context);
        }

        (_context, _bitmap, _previous) = (0, 0, 0);
        _bits = null;
    }

    private static void Register()
    {
        fixed (char* name = ClassName)
        {
            var description = new Win32.WindowClass
            {
                Size = (uint)sizeof(Win32.WindowClass), Procedure = &Procedure, ClassName = name,
            };
            const int alreadyExists = 1410;
            if (Win32.RegisterClassEx(description) == 0 && Marshal.GetLastPInvokeError() is var error && error != alreadyExists)
            {
                throw new Win32Exception(error);
            }
        }
    }

    [UnmanagedCallersOnly]
    private static nint Procedure(nint window, uint message, nuint wParam, nint lParam) =>
        Win32.DefWindowProc(window, message, wParam, lParam);

    public void Dispose()
    {
        _stopping = true;
        _changed.Set();
        _thread.Join(2000); // Проводник мог зависнуть посреди вызова: поток фоновый и программу не держит
        _changed.Dispose();
    }
}