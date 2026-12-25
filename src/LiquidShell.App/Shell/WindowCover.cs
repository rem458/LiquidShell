using LiquidShell.Native;
using LiquidShell.Native.Windows;
using LiquidShell.Rendering.Composition;

namespace LiquidShell.App.Shell;

/// <summary>
/// Копия участка экрана из живых миниатюр: рабочий стол и окна в том же порядке. Лежит поверх настоящих окон,
/// пока под ней одно из них открывается или выходит вперёд, поэтому виден не скачок, а наша анимация.
/// Чужие окна при этом не меняются, и нажатия проходят насквозь к ним.
/// </summary>
internal sealed class WindowCover(ShellHost host, Func<IEnumerable<OverlayWindow>> widgets) : IDisposable
{
    private const int Margin = 48; // тень окна тоже должна быть накрыта
    private readonly List<WindowThumbnail> _parts = [];
    private OverlayWindow? _window;
    private WindowThumbnail? _actor;
    private NativeRect _frame;
    private NativeRect _area;

    public bool IsShown { get; private set; }

    public nint Window => _window?.Input ?? 0;

    /// <summary>Заранее создаёт своё окно: первое открытие не должно ждать.</summary>
    public void Prepare() => _window ??= Create(host.Screen, "LiquidShell.Cover");

    /// <param name="frame">Место окна, вокруг которого всё происходит.</param>
    /// <param name="hidden">Окно, которого на копии быть не должно; 0 — все на месте.</param>
    /// <param name="actor">Окно, которое двигается поверх копии; 0 — никакое.</param>
    /// <param name="below">Панель, под которой нужно встать.</param>
    /// <returns>false, если собрать копию не получилось.</returns>
    public bool Show(NativeRect frame, nint hidden, nint actor, nint below)
    {
        _frame = frame;
        _area = new NativeRect
        {
            Left = Math.Max(host.Screen.Left, frame.Left - Margin),
            Top = Math.Max(host.Screen.Top + (int)MathF.Round(TopBar.Height * host.Scale), frame.Top - Margin),
            Right = Math.Min(host.Screen.Right, frame.Right + Margin),
            Bottom = Math.Min(host.Screen.Bottom, frame.Bottom + Margin),
        };
        Prepare();
        _window!.SetPanel(host.Screen, 0);

        var old = _parts.ToArray();
        _parts.Clear();
        var oldActor = _actor;
        _actor = null;
        var order = WindowStack.Read([_area], window => window == hidden || host.IsPanel(window));
        order.Reverse();
        foreach (var item in order.Where(item => !IsTopmost(item.Handle)))
        {
            Add(item.Handle, item.Frame, item.Opacity);
            if (WindowInspector.IsDesktop(item.Handle))
            {
                foreach (var widget in widgets())
                {
                    Add(widget.View, widget.Bounds, 1f);
                }
            }
        }

        if (actor != 0)
        {
            _actor = WindowThumbnail.Create(_window.View, actor);
        }

        foreach (var item in order.Where(item => IsTopmost(item.Handle) && item.Handle != actor))
        {
            Add(item.Handle, item.Frame, item.Opacity);
        }

        Array.ForEach(old, part => part.Dispose());
        oldActor?.Dispose();
        if (_parts.Count == 0 || (actor != 0 && _actor is null))
        {
            Hide();
            return false;
        }

        if (!IsShown)
        {
            IsShown = true;
            _window.Show(activate: false);
            _window.BringToFront();
        }

        _window.PlaceBelow(below);
        return true;
    }

    /// <summary>Накрыто ли всё окно вместе с тенью.</summary>
    public bool Covers(NativeRect frame) => IsShown && frame.Left >= _frame.Left && frame.Top >= _frame.Top
        && frame.Right <= _frame.Right && frame.Bottom <= _frame.Bottom;

    /// <summary>Ставит двигающееся окно. При масштабе 1 оно лежит точно поверх настоящего.</summary>
    public void Move(float scale, float opacity)
    {
        var (width, height) = (_frame.Width * scale, _frame.Height * scale);
        var (x, y) = ((_frame.Left + _frame.Right) / 2f, (_frame.Top + _frame.Bottom) / 2f);
        _actor?.Show(
            OnWindow(new NativeRect
            {
                Left = (int)MathF.Round(x - (width / 2f)), Top = (int)MathF.Round(y - (height / 2f)),
                Right = (int)MathF.Round(x + (width / 2f)), Bottom = (int)MathF.Round(y + (height / 2f)),
            }),
            opacity);
    }

    public void Hide()
    {
        IsShown = false;
        _window?.Hide();
        _parts.ForEach(part => part.Dispose());
        _parts.Clear();
        _actor?.Dispose();
        _actor = null;
    }

    private void Add(nint window, NativeRect frame, float opacity)
    {
        var place = new NativeRect
        {
            Left = Math.Max(frame.Left, _area.Left), Top = Math.Max(frame.Top, _area.Top),
            Right = Math.Min(frame.Right, _area.Right), Bottom = Math.Min(frame.Bottom, _area.Bottom),
        };
        if (place.Right <= place.Left || place.Bottom <= place.Top || WindowThumbnail.Create(_window!.View, window) is not { } part)
        {
            return;
        }

        var (width, height) = part.SourceSize;
        var (x, y) = (width / (float)frame.Width, height / (float)frame.Height);

        // Вырезка отсчитывается от угла окна вместе с невидимой рамкой, за которую меняют размер
        var (left, top) = Win32.GetWindowRect(window, out var whole)
            ? ((frame.Left - whole.Left) * x, (frame.Top - whole.Top) * y)
            : (0f, 0f);
        part.Show(OnWindow(place), opacity, new NativeRect
        {
            Left = (int)MathF.Round(((place.Left - frame.Left) * x) + left), Top = (int)MathF.Round(((place.Top - frame.Top) * y) + top),
            Right = (int)MathF.Round(((place.Right - frame.Left) * x) + left), Bottom = (int)MathF.Round(((place.Bottom - frame.Top) * y) + top),
        });
        _parts.Add(part);
    }

    private NativeRect OnWindow(NativeRect place) => new()
    {
        Left = place.Left - host.Screen.Left, Top = place.Top - host.Screen.Top,
        Right = place.Right - host.Screen.Left, Bottom = place.Bottom - host.Screen.Top,
    };

    private static bool IsTopmost(nint window) => ((uint)Win32.GetWindowLongPtr(window, -20) & Win32.WsExTopmost) != 0;

    /// <summary>Окно во весь экран, которое пропускает мышь: принимающая часть стоит за краем.</summary>
    internal static OverlayWindow Create(NativeRect screen, string title)
    {
        var window = new OverlayWindow(title, screen, padding: 0, activatable: false);
        window.SetInputArea(new NativeRect { Left = -32000, Top = -32000, Right = -31999, Bottom = -31999 });
        return window;
    }

    public void Dispose()
    {
        Hide();
        _window?.Dispose();
        _window = null;
    }
}