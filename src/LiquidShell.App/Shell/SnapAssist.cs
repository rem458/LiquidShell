using LiquidShell.Core.Animation;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Windows;

namespace LiquidShell.App.Shell;

/// <summary>
/// Стеклянная подсказка при перетаскивании окна: показывает место, которое оно займёт у края экрана.
/// Лежит под самим окном, как в macOS.
/// </summary>
internal sealed class SnapAssist : GlassPanel
{
    private const float Margin = 8f;
    private const float Edge = 6f;
    private const int MaxRemembered = 100;

    private readonly ShellController _shell;
    private readonly ShellTimer _watch;
    private readonly Dictionary<nint, (NativeRect Snapped, NativeRect Before)> _snapped = [];
    private readonly Spring[] _sides = [new(0, 0.24, 1), new(0, 0.24, 1), new(0, 0.24, 1), new(0, 0.24, 1)];
    private nint _window;
    private NativeRect _before;
    private SnapZone? _zone;

    public SnapAssist(ShellController shell)
        : base(shell.Host, "LiquidShell.Snap")
    {
        _shell = shell;
        _watch = Host.Every(0.015, Watch);
        _watch.Enabled = false;
    }

    protected override GlassPreset Preset => Host.Settings.ControlCenter with { CornerRadius = 16f };

    protected override float OverlayStrength => Host.Settings.GlassTint * 0.5f;

    protected override float EntranceScale => 1f;

    internal SnapZone? Current => _zone;

    /// <summary>Пользователь взял окно за заголовок.</summary>
    public void Begin(nint window)
    {
        Win32.GetCursorPos(out var cursor);
        if (Host.IsSuspended || !Host.Settings.Shell.SnapLayouts || !WindowSnap.IsBeingMoved(window, cursor)
            || !WindowInspector.TryGetFrame(window, out _before))
        {
            return;
        }

        (_window, _zone) = (window, null);
        _watch.Enabled = true;
    }

    /// <summary>Пользователь отпустил окно.</summary>
    public void End(nint window)
    {
        if (_window == 0 || window != _window)
        {
            return;
        }

        Watch(); // курсор мог дойти до края уже после последней проверки
        var zone = _zone;
        Stop();

        // Кнопка ещё нажата: перетаскивание отменили клавишей Esc
        if ((Win32.GetAsyncKeyState(1) | Win32.GetAsyncKeyState(2)) < 0)
        {
            return;
        }

        if (zone is { } place)
        {
            Snap(window, place);
        }
        else if (_snapped.Remove(window, out var known) && known.Snapped.Width == _before.Width && known.Snapped.Height == _before.Height)
        {
            GiveSizeBack(window, known.Before);
        }
    }

    /// <summary>Ставит окно в зону. Прежний размер вернётся, когда окно оттащат от края.</summary>
    public void Snap(nint window, SnapZone zone)
    {
        Win32.GetCursorPos(out var cursor);
        if (_window == 0 && WindowInspector.TryGetFrame(window, out var current))
        {
            // Вызвано из меню: место выбирает монитор окна, а не курсор
            cursor = new NativePoint { X = (current.Left + current.Right) / 2, Y = (current.Top + current.Bottom) / 2 };
            _before = current;
        }

        if (zone == SnapZone.Fill)
        {
            WindowActions.MaximizeWindow(window);
            return;
        }

        var place = WindowSnap.Place(zone, WindowSnap.MonitorAt(cursor).WorkArea);
        if (_snapped.Count > MaxRemembered)
        {
            _snapped.Clear();
        }

        // Из одной зоны в другую: помним размер, который был до первой
        var before = _snapped.TryGetValue(window, out var known) && known.Snapped.Width == _before.Width ? known.Before : _before;
        _snapped[window] = (place, before);
        if (!Win32.IsZoomed(window) && !Win32.IsIconic(window))
        {
            WindowSnap.MoveTo(window, place);
            return;
        }

        WindowActions.LeaveMaximized(window);
        Host.Background(() =>
        {
            // Размер можно задать, только когда программа вернёт окну обычный вид
            for (var i = 0; i < 40 && Win32.IsZoomed(window); i++)
            {
                Thread.Sleep(15);
            }

            WindowSnap.MoveTo(window, place);
        });
    }

    private static void GiveSizeBack(nint window, NativeRect before)
    {
        if (!WindowInspector.TryGetFrame(window, out var frame))
        {
            return;
        }

        // Окно сжимается вокруг курсора, за который его держали
        Win32.GetCursorPos(out var cursor);
        var share = Math.Clamp((cursor.X - frame.Left) / (float)Math.Max(1, frame.Width), 0f, 1f);
        var left = cursor.X - (int)(before.Width * share);
        WindowSnap.MoveTo(window, new NativeRect
        {
            Left = left, Top = frame.Top, Right = left + before.Width, Bottom = frame.Top + before.Height,
        });
    }

    public void Stop()
    {
        (_window, _zone, _watch.Enabled) = (0, null, false);
        Close();
    }

    private void Watch()
    {
        Win32.GetCursorPos(out var cursor);
        var (screen, area) = WindowSnap.MonitorAt(cursor);
        var zone = WindowSnap.Find(cursor, screen, (int)MathF.Ceiling(Edge * Host.Scale));
        if (zone == _zone)
        {
            return;
        }

        _zone = zone;
        if (zone is { } known)
        {
            Preview(ToBox(WindowSnap.Place(known, area)).Inset(Margin, Margin));
        }
        else
        {
            Close();
        }
    }

    /// <summary>Показывает место. Между соседними зонами подсказка перетекает, а не перескакивает.</summary>
    internal void Preview(Box place)
    {
        float[] sides = [place.X, place.Y, place.Right, place.Bottom];
        Win32.GetCursorPos(out var cursor);
        var (x, y) = ((cursor.X - Host.Screen.Left) / Host.Scale, (cursor.Y - Host.Screen.Top) / Host.Scale);
        for (var i = 0; i < 4; i++)
        {
            if (!IsVisible)
            {
                // Вырастает от курсора
                _sides[i].Snap(float.Lerp(sides[i], i % 2 == 0 ? Math.Clamp(x, place.X, place.Right) : Math.Clamp(y, place.Y, place.Bottom), 0.3f));
            }

            _sides[i].Target = sides[i];
            if (Host.IsHeadless)
            {
                _sides[i].Snap(sides[i]);
            }
        }

        Place();
        Open();
        if (_window != 0)
        {
            Window.PlaceBelow(_window);
        }
    }

    private void Place() => SetArea(new Box(
        (float)_sides[0].Value, (float)_sides[1].Value, (float)(_sides[2].Value - _sides[0].Value), (float)(_sides[3].Value - _sides[1].Value)));

    protected override bool Step(double seconds)
    {
        if (Array.TrueForAll(_sides, side => side.IsSettled))
        {
            return false;
        }

        foreach (var side in _sides)
        {
            side.Advance(seconds, 0.3);
        }

        Place();
        return true;
    }

    protected override void Draw(Canvas canvas) =>
        canvas.Stroke(new Box(0f, 0f, Area.Width, Area.Height), 16f, Theme.White(Theme.IsDark ? 0.3f : 0.7f), 1.5f);

    private Box ToBox(NativeRect rect) => new(
        (rect.Left - Host.Screen.Left) / Host.Scale, (rect.Top - Host.Screen.Top) / Host.Scale, rect.Width / Host.Scale, rect.Height / Host.Scale);
}
