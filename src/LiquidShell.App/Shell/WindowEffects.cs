using System.Numerics;
using LiquidShell.Core.Animation;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Windows;
using LiquidShell.Rendering.Capture;
using LiquidShell.Rendering.Composition;

namespace LiquidShell.App.Shell;

/// <summary>
/// Анимация чужих окон: сворачиваясь и закрываясь, они втягиваются в значок Dock, открываясь — вылетают из него,
/// а при Alt+Tab плавно выходят вперёд. Двигаются картинки поверх экрана: сами окна сворачивает, открывает
/// и закрывает Windows. Если картинку получить не удалось, действие выполняется сразу, без анимации.
/// </summary>
internal sealed class WindowEffects : IDisposable
{
    private const double LeaveTime = 0.55;
    private const double EnterTime = 0.45;
    private const double RiseTime = 0.28;
    private const int Patience = 160; // мс: дольше картинку окна не ждём, иначе Dock казался бы медленным
    private const int HoverTime = 3000;
    private const int LayTime = 400;  // мс после нажатия: дольше картинка мешала бы, если окно не закрылось
    private const int KeptLimit = 6;  // картинки свёрнутых окон занимают видеопамять

    private readonly ShellController _shell;
    private readonly WindowCover _cover;
    private readonly ShellTimer _tidy;
    private readonly HashSet<nint> _known;
    private readonly Dictionary<nint, long> _muted = [];
    private readonly List<(nint Window, WindowPicture Picture, NativeRect Frame)> _kept = [];
    private OverlayWindow? _window;
    private CompositionSurface? _surface;
    private GenieRenderer? _genie;
    private Shot? _waiting;
    private Shot? _expected;
    private NativePoint _cursor;
    private bool _isLaid;  // картинка уже лежит поверх ожидаемого окна
    private bool _isStale; // последний кадр Windows не приняла, его нужно повторить
    private Flight? _flight;
    private double? _rise;
    private long _usedAt;

    public WindowEffects(ShellController shell)
    {
        _shell = shell;
        _cover = new WindowCover(shell.Host, () => shell.Widgets.Panels.Select(panel => panel.Window));
        _known = shell.Host.IsHeadless ? [] : [.. WindowInspector.TopLevelWindows().Where(Win32.IsWindowVisible)];
        _tidy = shell.Host.Every(0.2, Tidy);
        _tidy.Enabled = false;
        if (!shell.Host.IsHeadless)
        {
            shell.Host.Every(0.05, WatchButtons);
            _cover.Prepare();
            _window = WindowCover.Create(shell.Host.Screen, "LiquidShell.Effects");
        }

        shell.Host.Motion = Advance;
        shell.Host.GraphicsReleasing += ReleaseGraphics;
    }

    /// <summary>Окно снимается: ждём кадр или того, что с окном произойдёт.</summary>
    private sealed record Shot(
        nint Window, LiveCapture Capture, NativeRect Frame, DockSpot Spot, Action<bool>? Ready = null)
    {
        /// <summary>Когда перестать ждать.</summary>
        public long Until { get; set; }

        /// <summary>Окно уже попросили закрыться или свернуться, а не просто навели курсор на кнопку.</summary>
        public bool IsLeaving { get; set; }

        /// <summary>Кнопка мыши ещё не отпущена.</summary>
        public bool IsHeld { get; set; }

        /// <summary>До какого времени картинка лежит поверх окна.</summary>
        public long LayUntil { get; set; }

        /// <summary>Какое окно было активным, когда всё началось.</summary>
        public nint Front { get; set; }
    }
    /// <summary>Летящая картинка.</summary>
    private sealed class Flight
    {
        public required nint Window { get; init; }

        public required NativeRect Frame { get; set; }

        public required DockSpot Spot { get; init; }

        public required bool Enters { get; set; }

        /// <summary>Живое окно; null, если осталась только картинка.</summary>
        public LiveCapture? Capture { get; set; }

        public WindowPicture? Picture { get; set; }

        /// <summary>Пригодится, когда окно развернут обратно.</summary>
        public bool IsKept { get; set; }

        /// <summary>Окно видно на экране раньше, чем долетит картинка: под ней лежит копия экрана.</summary>
        public bool IsCovered { get; init; }

        public Action? Landed { get; set; }

        public double Elapsed { get; set; }

        public double? Waits { get; set; }
    }

    /// <summary>Тестам анимация нужна и тогда, когда оболочка не хозяйничает на рабочем столе.</summary>
    internal bool IsForced { get; init; }

    /// <summary>Что-то движется прямо сейчас.</summary>
    internal bool IsBusy => _waiting is not null || _flight is not null || _rise is not null;

    /// <summary>Сколько анимаций показано с запуска.</summary>
    internal int Count { get; private set; }

    private ShellHost Host => _shell.Host;

    private bool IsAllowed => Host.Settings.Shell.WindowEffects && (_shell.OwnsDesktop || IsForced)
        && !Host.IsSuspended && !Host.IsHeadless && !Host.IsSnapshot && System.Windows.SystemParameters.ClientAreaAnimation;

    // --- Действия оболочки --------------------------------------------------

    public void Minimize(nint window, Action act)
    {
        if (!CanFly(window, out var frame))
        {
            act();
            return;
        }

        if (Take(window) is { } ready)
        {
            Settle();
            Leave(ready, act);
            return;
        }

        Want(window, frame, shot => Leave(shot, act), act);
    }

    /// <summary>Выводит окно вперёд; свёрнутое сначала вылетает из Dock.</summary>
    public void Restore(nint window, Action act)
    {
        if (_flight is { Enters: false, IsKept: true } leaving && leaving.Window == window)
        {
            // Передумали на полпути: окно возвращается с того же места
            leaving.Elapsed = (1 - Math.Clamp(leaving.Elapsed / LeaveTime, 0, 1)) * EnterTime;
            (leaving.Enters, leaving.IsKept, leaving.Landed) = (true, false, act);
            return;
        }

        var index = _kept.FindIndex(item => item.Window == window);
        if (index < 0 || !IsAllowed || !Win32.IsIconic(window))
        {
            act();
            return;
        }

        var (_, picture, frame) = _kept[index];
        _kept.RemoveAt(index);
        Settle();
        Fly(new Flight
        {
            Window = window, Picture = picture, Frame = frame, Spot = _shell.Dock.SpotOf(window), Enters = true, Landed = act,
        });
    }

    /// <summary>Alt+Tab. Фокус переходит сразу, анимация его не задерживает.</summary>
    public void Switch(nint window, Action act)
    {
        if (Win32.IsIconic(window))
        {
            Restore(window, act);
            return;
        }

        if (window == Win32.GetForegroundWindow() || !CanFly(window, out var frame))
        {
            act();
            return;
        }

        Settle(keepCover: true);
        if (!_cover.Show(frame, hidden: 0, actor: window, below: _shell.Dock.Window.Input))
        {
            act();
            return;
        }

        _cover.Move(0.9f, 0f);
        _ = Win32.DwmFlush(); // копия должна оказаться на экране раньше, чем окно выйдет вперёд
        act();
        _rise = 0;
        Count++;
    }

    public void Close(nint window, Action act)
    {
        if (_expected?.Window == window || !CanFly(window, out var frame))
        {
            act();
            return;
        }

        Want(window, frame, shot =>
        {
            var closing = shot with { Until = Environment.TickCount64 + 3000, Ready = null };
            Expect(closing);
            BeginLeaving(closing, isHeld: false);
            _ = Win32.DwmFlush(); // картинка должна оказаться на экране раньше, чем окно исчезнет
            act();
        }, act);
    }

    /// <summary>Окно, вероятно, сейчас закроется: его картинка понадобится, а после будет поздно.</summary>
    public void Expect(nint window) => Expect(window, isHeld: false);

    /// <summary>Нажата левая кнопка мыши: если на кнопку закрытия или сворачивания, картинка окна сразу ложится поверх него.</summary>
    public void ExpectAt(NativePoint point)
    {
        if (ButtonAt(point) is var window and not 0)
        {
            Expect(window, isHeld: true);
        }
    }

    private void Expect(nint window, bool isHeld)
    {
        if (Prepare(window) is { } shot)
        {
            shot.Until = Environment.TickCount64 + 1500;
            BeginLeaving(shot, isHeld);
        }
    }

    /// <summary>Начинает снимать окно, если это ещё не сделано.</summary>
    private Shot? Prepare(nint window)
    {
        if (_expected is { } known && known.Window == window)
        {
            return known;
        }

        if (IsBusy || !CanFly(window, out var frame) || Host.Capture(window, frame) is not { } capture)
        {
            return null;
        }

        var shot = new Shot(window, capture, frame, _shell.Dock.SpotOf(window)) { Until = Environment.TickCount64 + HoverTime };
        Expect(shot);
        return shot;
    }

    /// <summary>
    /// Курсор подошёл к кнопкам окна: начинает снимать его заранее. От нажатия до закрытия проходит
    /// меньше времени, чем нужно Windows на первый кадр.
    /// </summary>
    private void WatchButtons()
    {
        Win32.GetCursorPos(out var cursor);
        if ((cursor.X == _cursor.X && cursor.Y == _cursor.Y) || _expected is { IsLeaving: true })
        {
            return; // неподвижный курсор не должен держать съёмку: через несколько секунд она прекратится сама
        }

        _cursor = cursor;
        if (ButtonAt(cursor) is var window and not 0)
        {
            Prepare(window)?.Until = Environment.TickCount64 + HoverTime;
        }
        else
        {
            DropExpected();
        }
    }

    /// <summary>
    /// Окно, на чью кнопку закрытия или сворачивания показывает курсор, или 0. Само окно спрашивать нельзя:
    /// пока кнопка мыши нажата, оно отвечает, только когда уже закрывается. Средняя кнопка разворачивает окно.
    /// </summary>
    private nint ButtonAt(NativePoint point)
    {
        const uint root = 2;
        const float button = 46f;
        const float bar = 40f;
        if (!IsAllowed)
        {
            return 0;
        }

        var window = Win32.GetAncestor(Win32.WindowFromPoint(point), root);
        if (window == 0 || !WindowInspector.TryGetFrame(window, out var frame) || WindowInspector.IsShellOrOwn(window))
        {
            return 0;
        }

        var (fromRight, fromTop) = ((frame.Right - point.X) / Host.Scale, (point.Y - frame.Top) / Host.Scale);
        return fromTop is >= 0 and < bar && fromRight is (>= 0 and < button) or (>= 2 * button and < 3 * button) ? window : 0;
    }
    /// <summary>Окно показалось, спряталось или закрылось.</summary>
    public void OnChanged(WindowChange change, nint window)
    {
        switch (change)
        {
            case WindowChange.Shown when WindowInspector.IsShown(window) && _known.Add(window):
                Open(window);
                break;

            case WindowChange.Hidden when Win32.IsIconic(window):
                if (Take(window) is { } minimized)
                {
                    Settle();
                    Leave(minimized, act: null);
                }

                break;

            case WindowChange.Hidden or WindowChange.Destroyed when !Win32.IsWindowVisible(window):
                _known.Remove(window);
                Forget(window);
                if (_flight is { Enters: true } entering && entering.Window == window)
                {
                    Settle(); // заставка закрылась раньше, чем вылетела
                }

                if (Take(window) is { } closed)
                {
                    Settle();
                    Leave(closed, act: null, isKept: false);
                }

                break;
        }
    }

    /// <summary>Прекращает всё немедленно и отдаёт видеопамять: началась игра.</summary>
    public void Stop()
    {
        Settle();
        DropExpected();
        _kept.ForEach(item => item.Picture.Dispose());
        _kept.Clear();
        ReleaseSurface();
        Unmute(all: true);
    }

    // --- Ход анимации -------------------------------------------------------

    /// <summary>Новое окно: пока его картинка летит из Dock, само оно закрыто копией экрана.</summary>
    private void Open(nint window)
    {
        const uint owner = 4;
        if (Win32.IsIconic(window) || !WindowInspector.IsApplicationWindow(window) || Win32.GetWindow(window, owner) != 0
            || _shell.Overview.IsOpen || !CanFly(window, out var frame) || frame.Width < 240 || frame.Height < 160)
        {
            return;
        }

        Settle(keepCover: true);
        if (!_cover.Show(frame, hidden: window, actor: 0, below: _shell.Dock.Window.Input))
        {
            return;
        }

        Want(window, frame, shot =>
        {
            Fly(new Flight
            {
                Window = window, Capture = shot.Capture, Frame = shot.Frame, Spot = shot.Spot, Enters = true, IsCovered = true,
            });
        }, _cover.Hide, keepCover: true);
    }

    private void Leave(Shot shot, Action? act, bool isKept = true)
    {
        Mute(shot.Window);
        var picture = shot.Capture.Detach();
        Fly(new Flight
        {
            Window = shot.Window, Picture = picture, Frame = shot.Frame, Spot = isKept ? _shell.Dock.SpotOf(shot.Window, minimizes: true) : shot.Spot, Enters = false, IsKept = isKept,
        });
        if (act is not null)
        {
            _ = Win32.DwmFlush(); // картинка уже лежит точно поверх окна, теперь его можно убрать
            act();
        }

        if (isKept && picture is not null)
        {
            _shell.Dock.Keep(shot.Window, picture); // к концу полёта картинка уже стоит в Dock
        }
    }

    /// <summary>Просит картинку окна и продолжает, когда она придёт.</summary>
    private void Want(nint window, NativeRect frame, Action<Shot> ready, Action otherwise, bool keepCover = false)
    {
        Settle(keepCover);
        if (Host.Capture(window, frame) is not { } capture)
        {
            otherwise();
            return;
        }

        Shot shot = null!;
        shot = new Shot(window, capture, frame, _shell.Dock.SpotOf(window), succeeded =>
        {
            if (succeeded)
            {
                ready(shot);
            }
            else
            {
                capture.Dispose();
                otherwise();
            }
        }) { Until = Environment.TickCount64 + Patience };
        _waiting = shot;
    }

    private void Expect(Shot shot)
    {
        DropExpected();
        _expected = shot;
        _tidy.Enabled = true;
    }

    private void DropExpected()
    {
        var dropped = _expected;
        _expected = null;
        TakeOff();
        dropped?.Capture.Dispose();
    }

    private void TakeOff()
    {
        if (_isLaid)
        {
            _isLaid = false;
            _window?.Hide();
        }
    }

    private void BeginLeaving(Shot shot, bool isHeld)
    {
        (shot.IsLeaving, shot.IsHeld, shot.Front) = (true, isHeld, Win32.GetForegroundWindow());
        shot.LayUntil = isHeld ? long.MaxValue : Environment.TickCount64 + LayTime;
        Lay(shot);
    }

    /// <summary>
    /// Держит живую картинку точно поверх окна, которое сейчас исчезнет. О закрытии мы узнаём, когда окна
    /// на экране уже нет: без картинки на его месте на миг показалось бы то, что за ним. Лежать под окном
    /// она не может: Windows тут же поднимает соседнее окно, и оно закрыло бы её.
    /// </summary>
    private void Lay(Shot shot)
    {
        if (!Win32.IsWindowVisible(shot.Window) || Win32.IsIconic(shot.Window))
        {
            return; // спрятанное окно прислало бы пустой кадр
        }

        if (!WindowInspector.TryGetFrame(shot.Window, out var frame) || !Equals(frame, shot.Frame))
        {
            DropExpected(); // окно не закрывают, а двигают
            return;
        }

        var isNew = shot.Capture.Update();
        if (!shot.IsLeaving || _flight is not null || shot.Capture.Picture is not { } picture)
        {
            return;
        }

        const int leftButton = 1;
        var now = Environment.TickCount64;
        if (shot.IsHeld && Win32.GetAsyncKeyState(leftButton) >= 0)
        {
            (shot.IsHeld, shot.LayUntil) = (false, now + LayTime);
        }

        // Окно осталось и спрашивает о сохранении: картинка не должна закрывать вопрос
        var front = Win32.GetForegroundWindow();
        if (now > shot.LayUntil || (front != 0 && front != shot.Window && front != shot.Front))
        {
            shot.LayUntil = 0;
            TakeOff();
            return;
        }

        if (_isLaid && !isNew && !_isStale)
        {
            return;
        }

        PrepareSurface();
        _isStale = !Draw(picture, shot.Frame, shot.Spot, 0);
        _usedAt = now;
        if (!_isLaid)
        {
            _isLaid = true;
            Mute(shot.Window);
            ShowWindow();
        }
    }

    /// <summary>Готовая картинка окна, если его ждали.</summary>
    private Shot? Take(nint window)
    {
        if (_expected is not { } shot || shot.Window != window)
        {
            return null;
        }

        if (!shot.IsLeaving || shot.Capture.Latest is null)
        {
            DropExpected();
            return null;
        }

        _expected = null;
        return shot;
    }
    private void Fly(Flight flight)
    {
        _flight = flight;
        _isLaid = false;
        Count++;
        PrepareSurface();
        Draw(flight, flight.Enters ? 1 : 0);
        ShowWindow();
    }

    private void ShowWindow()
    {
        _window!.Show(activate: false);
        _window.BringToFront();
        _window.PlaceBelow(_shell.Dock.Window.Input);
    }

    private void PrepareSurface()
    {
        var screen = Host.Screen;
        _window ??= WindowCover.Create(screen, "LiquidShell.Effects");
        _window.SetPanel(screen, 0);
        _surface ??= new CompositionSurface(Host.Graphics, _window.View, (uint)screen.Width, (uint)screen.Height);
        _surface.Resize((uint)screen.Width, (uint)screen.Height);
        _genie ??= new GenieRenderer(Host.Graphics);
    }

    private void Draw(Flight flight, double progress)
    {
        if ((flight.Picture ?? flight.Capture?.Picture) is { } picture)
        {
            Draw(picture, flight.Frame, flight.Spot, progress);
        }
    }

    /// <returns>false, если Windows ещё не забрала прошлые кадры и этот пропал.</returns>
    private bool Draw(WindowPicture picture, NativeRect frame, DockSpot spot, double progress)
    {
        var (left, top) = (Host.Screen.Left, Host.Screen.Top);
        _genie!.Draw(
            _surface!, picture,
            new Vector4(frame.Left - left, frame.Top - top, frame.Right - left, frame.Bottom - top),
            spot.Side == DockSide.Bottom
                ? new Vector3(spot.From - left, spot.To - left, spot.Depth - top)
                : new Vector3(spot.From - top, spot.To - top, spot.Depth - left),
            progress, spot.Side switch { DockSide.Right => 1, DockSide.Left => 2, _ => 0 });
        return _surface!.TryPresent();
    }

    /// <returns>true, если нужен следующий кадр.</returns>
    private bool Advance(double seconds)
    {
        if (_expected is { } expected)
        {
            Lay(expected);
        }

        if (_waiting is { } waiting)
        {
            waiting.Capture.Update();
            if (waiting.Capture.Latest is not null || Environment.TickCount64 > waiting.Until)
            {
                _waiting = null;
                waiting.Ready!(waiting.Capture.Latest is not null);
            }

            return true;
        }

        if (_rise is { } rise)
        {
            rise += seconds / RiseTime;
            _rise = rise;
            var eased = 1 - Math.Pow(1 - Math.Clamp(rise, 0, 1), 3);
            _cover.Move((float)(0.9 + (0.1 * eased)), (float)Math.Clamp(rise * 2, 0, 1));
            if (rise > 1.1) // окно успевает появиться под копией
            {
                _rise = null;
                _cover.Hide();
            }

            return true;
        }

        if (_flight is not { } flight)
        {
            return _expected is { IsLeaving: true }; // следим за окном каждый кадр: если его сдвинут, картинку нужно сразу убрать
        }

        if (flight.Waits is { } waits)
        {
            flight.Waits = waits += seconds;
            if ((waits > 0.05 && !Win32.IsIconic(flight.Window)) || waits > 0.35)
            {
                Finish();
            }

            return true;
        }

        flight.Elapsed += seconds;
        var progress = Math.Clamp(flight.Elapsed / (flight.Enters ? EnterTime : LeaveTime), 0, 1);
        if (flight.Capture is { } capture)
        {
            capture.Update();
            Follow(flight);
        }

        Draw(flight, flight.Enters ? 1 - progress : progress);
        if (progress < 1)
        {
            return true;
        }

        if (flight.Landed is { } landed)
        {
            // Картинка остаётся на месте, пока под ней не появится настоящее окно
            (flight.Landed, flight.Waits) = (null, 0);
            Mute(flight.Window);
            landed();
        }
        else if (flight.IsCovered)
        {
            _cover.Hide();
            flight.Waits = 0;
        }
        else
        {
            Finish();
        }

        return true;
    }

    /// <summary>Открываясь, программы ещё двигают окно и меняют его размер.</summary>
    private void Follow(Flight flight)
    {
        if (!WindowInspector.TryGetFrame(flight.Window, out var frame) || Equals(frame, flight.Frame) || frame.Width < 1 || frame.Height < 1)
        {
            return;
        }

        flight.Frame = frame;
        if (!_cover.Covers(frame))
        {
            _cover.Show(frame, hidden: flight.Window, actor: 0, below: _shell.Dock.Window.Input);
            _window!.PlaceBelow(_shell.Dock.Window.Input);
        }
    }

    /// <summary>Доводит до конца всё начатое: действия, которых ждёт пользователь, не должны пропасть.</summary>
    private void Settle(bool keepCover = false)
    {
        if (_waiting is { } waiting)
        {
            _waiting = null;
            waiting.Ready!(false);
        }

        _rise = null;
        if (_flight is { } flight)
        {
            var landed = flight.Landed;
            flight.Landed = null;
            Finish();
            landed?.Invoke();
        }

        if (!keepCover)
        {
            _cover.Hide();
        }
    }

    private void Finish()
    {
        if (_flight is not { } flight)
        {
            return;
        }

        _flight = null;
        _window?.Hide();
        flight.Capture?.Dispose();
        if (flight is { IsKept: true, Picture: { } picture } && Win32.IsWindow(flight.Window))
        {
            Forget(flight.Window);
            _kept.Add((flight.Window, picture, flight.Frame));
            if (_kept.Count > KeptLimit)
            {
                _kept[0].Picture.Dispose();
                _kept.RemoveAt(0);
            }
        }
        else
        {
            flight.Picture?.Dispose();
        }

        _usedAt = Environment.TickCount64;
        _tidy.Enabled = true;
    }

    private void Forget(nint window)
    {
        var index = _kept.FindIndex(item => item.Window == window);
        if (index >= 0)
        {
            _kept[index].Picture.Dispose();
            _kept.RemoveAt(index);
        }
    }

    private bool CanFly(nint window, out NativeRect frame)
    {
        frame = default;
        const uint primary = 1;
        return window != 0 && IsAllowed && !Win32.IsIconic(window) && WindowInspector.IsShown(window) && !WindowInspector.IsShellOrOwn(window)
            && !WindowInspector.IsFullscreen(window) && WindowInspector.TryGetFrame(window, out frame)
            && frame.Width >= 100 && frame.Height >= 80
            && Win32.MonitorFromWindow(window, Win32.MonitorDefaultToNearest) == Win32.MonitorFromPoint(default, primary);
    }

    // --- Уборка -------------------------------------------------------------

    /// <summary>На время отключает у окна анимацию самой Windows.</summary>
    private void Mute(nint window)
    {
        if (DwmStyler.SetTransitions(window, enabled: false))
        {
            _muted[window] = Environment.TickCount64 + 1500;
            _tidy.Enabled = true;
        }
    }

    private void Unmute(bool all)
    {
        foreach (var (window, until) in _muted.ToArray())
        {
            if (all || Environment.TickCount64 > until)
            {
                _muted.Remove(window);
                DwmStyler.SetTransitions(window, enabled: true);
            }
        }
    }

    private void Tidy()
    {
        const int idle = 5000;
        if (_expected is { } shot && Environment.TickCount64 > shot.Until)
        {
            DropExpected(); // окно осталось открытым
        }

        Unmute(all: false);
        if (!IsBusy && _surface is not null && Environment.TickCount64 - _usedAt > idle)
        {
            ReleaseSurface();
        }

        _tidy.Enabled = _expected is not null || _muted.Count > 0 || _surface is not null;
    }

    private void ReleaseSurface()
    {
        _genie?.Dispose();
        _genie = null;
        _surface?.Dispose();
        _surface = null;
    }

    /// <summary>Видеокарта перезапущена. Сначала убираем картинки с экрана: освобождение остального может не удаться.</summary>
    private void ReleaseGraphics()
    {
        _window?.Hide();
        _cover.Hide();
        Stop();
    }

    public void Dispose()
    {
        Stop();
        _cover.Dispose();
        _window?.Dispose();
        _window = null;
    }
}