using System.Diagnostics;
using System.Numerics;
using LiquidShell.Core.Animation;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Shell;
using LiquidShell.Native.Windows;
using Vortice.DirectWrite;

namespace LiquidShell.App.Shell;

/// <summary>
/// Переключатель программ по Alt+Tab: значки в порядке последнего использования,
/// под выбранным — живые миниатюры всех его окон, включая свёрнутые. Фокус панель не забирает,
/// нажатия приходят от <see cref="KeyboardHook"/>. Окна можно закрывать и сворачивать, не переходя к ним.
/// </summary>
internal sealed class WindowSwitcher : GlassPanel
{
    private const float Side = 14f;
    private const float Space = 24f;
    private const float LabelHeight = 32f;
    private const float MaxIcon = 96f;
    private const float MinWidth = 260f;
    private const int RevealDelay = 110; // мс: при быстром Alt+Tab панель не мелькает
    private const int AltKey = 0x12;
    private const int Answer = 2000; // мс: окно, которое за это время не закрылось, о чём-то спрашивает

    private readonly ShellController _shell;
    private readonly WindowPreviews _previews;
    private readonly ShellTimer _watch;
    private readonly Stopwatch _clock = new();
    private readonly Spring _place = new(0, response: 0.26, damping: 0.82);
    private IReadOnlyList<RunningApp> _apps = [];
    private NativePoint _cursor;
    private readonly Dictionary<nint, long> _closing = [];
    private readonly HashSet<nint> _minimized = [];
    private bool _staysDown;
    private int _app;
    private int _window;
    private float _icon = MaxIcon;

    public WindowSwitcher(ShellController shell)
        : base(shell.Host, "LiquidShell.Switcher")
    {
        _shell = shell;
        _previews = new WindowPreviews(shell, index =>
        {
            if (index >= 0 && HasCursorMoved())
            {
                SelectWindow(index);
            }
        }, index =>
        {
            SelectWindow(index);
            Finish(activate: true);
        }, window => CloseWindows([window]))
        {
            IsFaded = window => _closing.ContainsKey(window) || _minimized.Contains(window),
        };

        // Файл можно нести и через переключатель: наведение выбирает окно, отпускание Alt открывает его
        Window.WatchDrag();
        _previews.Window.WatchDrag();
        _watch = Host.Every(0.03, Watch);
        _watch.Enabled = false;
    }

    /// <summary>Идёт выбор: Alt удерживается, даже если панель ещё не показана.</summary>
    public bool IsActive { get; private set; }

    /// <summary>Выбранное окно или 0.</summary>
    public nint Selected => _app < _apps.Count && _window < _apps[_app].Windows.Count ? _apps[_app].Windows[_window].Handle : 0;

    internal IReadOnlyList<RunningApp> Items => _apps;

    internal WindowPreviews Previews => _previews;

    /// <summary>Окно ещё на экране. Тесты подставляют своё: их окна не настоящие.</summary>
    internal Func<nint, bool> IsAlive { get; set; } = window => Win32.IsWindow(window) && Win32.IsWindowVisible(window);

    protected override GlassPreset Preset => Host.Settings.ControlCenter;

    protected override float OverlayStrength => Math.Min(1f, Host.Settings.GlassTint + 0.08f);

    public override bool WorksInGames => true;

    protected override float EntranceScale => 0.92f;

    protected override Vector2 EntranceOrigin => new(0.5f, 0.5f);

    private float Cell => _icon + Space;

    private float Offset => (Area.Width - (Cell * _apps.Count)) / 2f;

    /// <summary>
    /// Располагает программы и их окна по давности использования. Окна, которых нет
    /// в списке недавних, остаются в порядке перекрытия.
    /// </summary>
    internal static IReadOnlyList<RunningApp> Arrange(IReadOnlyList<RunningApp> apps, IReadOnlyList<nint> recent, nint foreground)
    {
        return
        [
            .. apps
                .Select(app => app with { Windows = [.. app.Windows.OrderBy(window => Rank(window.Handle))] })
                .OrderBy(app => app.Windows.Min(window => Rank(window.Handle))),
        ];

        int Rank(nint window)
        {
            if (window == foreground)
            {
                return -1;
            }

            for (var i = 0; i < recent.Count; i++)
            {
                if (recent[i] == window)
                {
                    return i;
                }
            }

            return int.MaxValue;
        }
    }

    public void Handle(SwitchCommand command)
    {
        switch (command)
        {
            case SwitchCommand.Next or SwitchCommand.Previous when !IsActive:
                Begin(forward: command == SwitchCommand.Next);
                break;

            case SwitchCommand.Next or SwitchCommand.Previous when _apps.Count > 0:
                Select((_app + (command == SwitchCommand.Next ? 1 : _apps.Count - 1)) % _apps.Count);
                break;

            case SwitchCommand.NextWindow or SwitchCommand.PreviousWindow when IsActive && _apps.Count > 0:
                var count = _apps[_app].Windows.Count;
                SelectWindow((_window + (command == SwitchCommand.NextWindow ? 1 : count - 1)) % count);
                break;

            case SwitchCommand.Close when Selected != 0:
                CloseWindows([Selected]);
                break;

            case SwitchCommand.CloseApp when IsActive && _apps.Count > 0:
                CloseWindows([.. _apps[_app].Windows.Select(window => window.Handle)]);
                break;

            case SwitchCommand.Minimize when IsActive && _apps.Count > 0:
                foreach (var window in _apps[_app].Windows)
                {
                    _minimized.Add(window.Handle);
                    if (!window.Minimized)
                    {
                        _shell.MinimizeWindow(window.Handle);
                    }
                }

                _staysDown = true; // отпускание Alt не должно развернуть её обратно
                Invalidate();
                break;

            case SwitchCommand.Commit:
                Finish(activate: true);
                break;

            case SwitchCommand.Cancel:
                Finish(activate: false);
                break;

            case >= SwitchCommand.FirstApp when IsActive && command - SwitchCommand.FirstApp < _apps.Count:
                Select(command - SwitchCommand.FirstApp);
                Finish(activate: true);
                break;
        }
    }

    public void Cancel() => Finish(activate: false);

    private void CloseWindows(IReadOnlyList<nint> windows)
    {
        foreach (var window in windows)
        {
            if (IsActive && _closing.TryAdd(window, Environment.TickCount64))
            {
                _shell.CloseWindow(window);
            }
        }

        Invalidate();
    }

    /// <summary>Убирает из списка закрывшиеся окна. Выбор остаётся на месте, чтобы закрыть можно было несколько подряд.</summary>
    internal void Sweep()
    {
        foreach (var (window, asked) in _closing.ToArray())
        {
            if (Environment.TickCount64 - asked > Answer)
            {
                _closing.Remove(window);
                Invalidate();
            }
        }

        if (_apps.All(app => app.Windows.All(window => IsAlive(window.Handle))))
        {
            return;
        }

        var (app, selected) = (_apps[_app].App, Selected);
        _apps =
        [
            .. _apps.Select(item => item with { Windows = [.. item.Windows.Where(window => IsAlive(window.Handle))] })
                .Where(item => item.Windows.Count > 0),
        ];
        if (_apps.Count == 0)
        {
            Finish(activate: false);
            return;
        }

        var index = _apps.ToList().FindIndex(item => item.App == app);
        if (index >= 0)
        {
            _app = index;
            var known = _apps[index].Windows.ToList().FindIndex(window => window.Handle == selected);
            _window = known >= 0 ? known : Math.Min(_window, _apps[index].Windows.Count - 1);
        }
        else
        {
            (_app, _window, _staysDown) = (Math.Min(_app, _apps.Count - 1), 0, false);
        }

        _place.Target = _app;
        if (IsOpen)
        {
            Arrange();
            Invalidate();
            ShowPreviews();
        }
    }

    private void Begin(bool forward)
    {
        _shell.Popups.CloseAll();
        _shell.CloseLaunchpad();
        _shell.Search.Close();

        // Свёрнутое окно Windows иногда продолжает считать активным, для выбора это не так
        var foreground = Win32.GetForegroundWindow();
        if (Win32.IsIconic(foreground))
        {
            foreground = 0;
        }

        Begin(Arrange(_shell.Apps.ReadNow(), _shell.RecentWindows, foreground), foreground, forward);
    }

    internal void Begin(IReadOnlyList<RunningApp> apps, nint foreground, bool forward)
    {
        IsActive = true;
        _apps = apps;
        (_app, _window) = (0, 0);
        var isInside = apps.Count > 0 && apps[0].Windows.Any(window => window.Handle == foreground);
        if (apps.Count == 1 && isInside)
        {
            _window = forward ? Math.Min(1, apps[0].Windows.Count - 1) : apps[0].Windows.Count - 1;
        }
        else if (apps.Count > 0)
        {
            _app = !forward ? apps.Count - 1 : isInside ? 1 : 0;
        }

        _closing.Clear();
        _minimized.Clear();
        _staysDown = false;
        _place.Snap(_app);
        _clock.Restart();
        _watch.Enabled = true;
    }

    private void Watch()
    {
        if (!IsActive)
        {
            _watch.Enabled = false;
            return;
        }

        if (_shell.OwnsDesktop && Win32.GetAsyncKeyState(AltKey) >= 0)
        {
            Finish(activate: true); // отпускание Alt прошло мимо перехватчика
            return;
        }

        Sweep();
        if (!IsOpen && _apps.Count > 0 && _clock.ElapsedMilliseconds >= RevealDelay)
        {
            Open();
        }
    }

    public override void Open()
    {
        Arrange();
        base.Open();
        ShowPreviews();
    }

    private void Arrange()
    {
        Win32.GetCursorPos(out _cursor);
        var limit = Host.ScreenWidth * 0.92f;
        _icon = Math.Clamp(((limit - (2f * Side)) / Math.Max(1, _apps.Count)) - Space, 20f, MaxIcon);
        var width = Math.Max(MinWidth, (2f * Side) + (Cell * _apps.Count));
        var height = Side + Cell + LabelHeight;
        SetArea(new Box(
            MathF.Round((Host.ScreenWidth - width) / 2f), MathF.Round((Host.ScreenHeight * 0.3f) - (height / 2f)), width, height));
    }

    private void Finish(bool activate)
    {
        if (!IsActive)
        {
            return;
        }

        var window = Selected;
        var closing = _closing.ContainsKey(window);
        IsActive = false;
        _watch.Enabled = false;
        _shell.EndSwitch();
        Close();
        _previews.Close();
        if (!activate || window == 0 || _staysDown || !Win32.IsWindow(window))
        {
            return;
        }

        if (!closing)
        {
            _shell.SwitchTo(window);
            return;
        }

        // Alt отпустили сразу после закрытия. Окно откроем, только если оно осталось: значит, спрашивает о сохранении
        Host.Background(
            () =>
            {
                Thread.Sleep(600);
                return IsAlive(window);
            },
            asks =>
            {
                if (asks && !IsActive)
                {
                    _shell.ActivateWindow(window);
                }
            });
    }

    private void Select(int app)
    {
        if (app != _app)
        {
            (_app, _window, _staysDown) = (app, 0, false);
            _place.Target = app;
            Invalidate();
            ShowPreviews();
        }
    }

    private void SelectWindow(int window)
    {
        if (window != _window)
        {
            (_window, _staysDown) = (window, false);
            ShowPreviews();
        }
    }

    private void ShowPreviews()
    {
        if (!IsOpen)
        {
            return;
        }

        if (_app < _apps.Count && _apps[_app].Windows.Count > 0)
        {
            _previews.Show(_apps[_app], _window, Area.X + Offset + ((_app + 0.5f) * Cell), Area.Bottom + 12f);
        }
        else
        {
            _previews.Close();
        }
    }

    /// <summary>Панель открылась под неподвижным курсором: это не выбор мышью.</summary>
    private bool HasCursorMoved()
    {
        Win32.GetCursorPos(out var cursor);
        return cursor.X != _cursor.X || cursor.Y != _cursor.Y;
    }

    protected override void OnHover(float x, float y, bool inside)
    {
        var index = (int)MathF.Floor((x - Offset) / Cell);
        if (inside && index >= 0 && index < _apps.Count && HasCursorMoved())
        {
            Select(index);
        }
    }

    protected override bool Step(double seconds)
    {
        if (_place.IsSettled)
        {
            return false;
        }

        _place.Advance(seconds, 0.002);
        return true;
    }

    protected override void Draw(Canvas canvas)
    {
        if (_apps.Count == 0)
        {
            return;
        }

        // Подсветка тянется за движением, как капля
        var place = (float)_place.Value;
        var stretch = Math.Min(MathF.Abs((float)_place.Velocity) * 0.018f, 0.32f) * Cell;
        var center = Offset + ((place + 0.5f) * Cell);
        var spot = Box.Centered(center, Side + (Cell / 2f), Cell + stretch - 4f, Cell - (stretch * 0.28f) - 4f);
        canvas.Fill(spot, Math.Min(24f, Cell * 0.22f), Theme.ControlStrong);
        canvas.Stroke(spot, Math.Min(24f, Cell * 0.22f), Theme.White(Theme.IsDark ? 0.14f : 0.5f));

        for (var i = 0; i < _apps.Count; i++)
        {
            var near = Math.Clamp(1f - MathF.Abs(place - i), 0f, 1f);
            var size = _icon * (0.94f + (0.06f * near));
            var cell = new Box(Offset + (i * Cell), Side, Cell, Cell);
            var faded = _apps[i].Windows.All(window => _previews.IsFaded(window.Handle));
            _shell.Apps.DrawIcon(canvas, _apps[i].App, Box.Centered(cell.CenterX, cell.CenterY, size, size), faded ? 0.35f : 1f);
            if (i < 9 && _icon >= 40f)
            {
                // Номер подсказывает цифру, которая сразу открывает эту программу
                canvas.Text($"{i + 1}", new Box(cell.X + 9f, cell.Y + 5f, 12f, 14f), 10.5f, near > 0.5f ? Theme.Secondary : Theme.Tertiary, FontWeight.SemiBold);
            }

            var index = i;
            Zone(cell, i, () =>
            {
                Select(index);
                Finish(activate: true);
            });
        }

        var name = _apps[_app].App.Name;
        var width = Math.Min(canvas.Measure(name, 13.5f, FontWeight.SemiBold) + 4f, Area.Width - 28f);
        var x = Math.Clamp(center - (width / 2f), 14f, Area.Width - 14f - width);
        canvas.Text(name, new Box(x, Side + Cell + 1f, width, 22f), 13.5f, Theme.Text, FontWeight.SemiBold, Align.Center);
    }
}

/// <summary>
/// Живые миниатюры окон одной программы: под переключателем и над Dock. Крестик стоит в строке заголовка:
/// сами миниатюры Windows рисует поверх панели, и на них он был бы не виден.
/// </summary>
internal sealed class WindowPreviews : GlassPanel
{
    private const float Side = 10f;
    private const float Inset = 7f;
    private const float TitleHeight = 26f;
    private const int Limit = 24;

    private readonly ShellController _shell;
    private readonly Action<int> _hovered;
    private readonly Action<int> _clicked;
    private readonly Action<nint> _closed;
    private readonly float _maxPicture;
    private readonly List<Card> _cards = [];
    private RunningApp? _app;
    private int _selected;

    /// <param name="hovered">Номер окна под курсором или -1.</param>
    /// <param name="closed">Пользователь закрывает окно крестиком или колёсиком.</param>
    public WindowPreviews(
        ShellController shell, Action<int> hovered, Action<int> clicked, Action<nint> closed, float maxPicture = 270f)
        : base(shell.Host, "LiquidShell.Previews")
    {
        (_shell, _hovered, _clicked, _closed, _maxPicture) = (shell, hovered, clicked, closed, maxPicture);
    }

    private sealed record Card(TaskWindow Window, Box Place, Box Picture, WindowThumbnail? Thumbnail);

    protected override GlassPreset Preset => Host.Settings.ControlCenter;

    protected override float OverlayStrength => Math.Min(1f, Host.Settings.GlassTint + 0.08f);

    public override bool WorksInGames => true;

    // Миниатюры рисует Windows, за масштабом панели они бы не успевали
    protected override float EntranceScale => 1f;

    /// <summary>Окна, которые закрываются или свёрнуты отсюда же: их миниатюры бледнеют.</summary>
    public Func<nint, bool> IsFaded { get; init; } = _ => false;

    /// <summary>Курсор над миниатюрами.</summary>
    public bool IsHovered { get; private set; }

    internal int LiveCount => _cards.Count(card => card.Thumbnail is not null);

    /// <summary>Показывает миниатюры под точкой.</summary>
    public void Show(RunningApp app, int selected, float center, float top) => Show(app, selected, new DockAnchor(center, top, DockSide.Bottom), under: true);

    /// <param name="under">Панель стоит под точкой, а не над ней.</param>
    public void Show(RunningApp app, int selected, DockAnchor anchor, bool under = false)
    {
        _selected = selected;
        var isSame = _app?.App == app.App
            && _cards.Select(card => card.Window.Handle).SequenceEqual(app.Windows.Take(Limit).Select(window => window.Handle));
        _app = app;
        if (isSame)
        {
            for (var i = 0; i < _cards.Count; i++)
            {
                _cards[i] = _cards[i] with { Window = app.Windows[i] }; // мог смениться заголовок
            }
        }
        else
        {
            Arrange(app, anchor, under);
        }

        Invalidate();
        Open();
    }

    public void Select(int index)
    {
        if (_selected != index)
        {
            _selected = index;
            Invalidate();
        }
    }

    private void Arrange(RunningApp app, DockAnchor anchor, bool under)
    {
        Release();
        var windows = app.Windows.Take(Limit).ToList();
        var thumbnails = windows.ConvertAll(window => Host.IsHeadless ? null : WindowGrid.Picture(Window.View, window.Handle));
        var (places, size) = WindowGrid.Pack(
            thumbnails.ConvertAll(WindowGrid.Ratio),
            (anchor.Side switch { DockSide.Left => Host.ScreenWidth - anchor.X, DockSide.Right => anchor.X, _ => Host.ScreenWidth } * 0.92f) - (2f * Side),
            (under ? Host.ScreenHeight - anchor.Y : (anchor.Side == DockSide.Bottom ? anchor.Y : Host.ScreenHeight) - TopBar.Height) - (2f * Side) - 12f, 2f * Inset, Inset + TitleHeight, _maxPicture);
        for (var i = 0; i < windows.Count; i++)
        {
            var picture = places[i] with { X = places[i].X + Side, Y = places[i].Y + Side + TitleHeight };
            var card = new Box(picture.X - Inset, picture.Y - TitleHeight, picture.Width + (2f * Inset), picture.Height + Inset + TitleHeight);
            _cards.Add(new Card(windows[i], card, picture, thumbnails[i]));
        }

        var width = Math.Max(size.X + (2f * Side), 180f);
        var height = size.Y + (2f * Side);
        var place = anchor.Place(width, height, Host.ScreenWidth, Host.ScreenHeight);
        SetArea(under ? place with { Y = MathF.Round(anchor.Y) } : place);
    }

    protected override void Draw(Canvas canvas)
    {
        for (var i = 0; i < _cards.Count; i++)
        {
            var card = _cards[i];
            var active = i == _selected;
            if (active)
            {
                canvas.Fill(card.Place, 13f, Theme.ControlStrong);
                canvas.Stroke(card.Place, 13f, Theme.White(Theme.IsDark ? 0.14f : 0.5f));
            }

            if (card.Thumbnail is null)
            {
                canvas.Fill(card.Picture, 8f, Theme.Control);
                var size = Math.Min(48f, card.Picture.Height * 0.5f);
                _shell.Apps.DrawIcon(canvas, _app!.App, Box.Centered(card.Picture.CenterX, card.Picture.CenterY, size, size), 0.85f);
            }

            var (index, window) = (i, card.Window.Handle);
            canvas.Text(
                card.Window.Title,
                new Box(card.Picture.X + 2f, card.Place.Y + 3f, card.Picture.Width - (active ? 26f : 4f), TitleHeight - 6f), 11.5f,
                active ? Theme.Text : Theme.Secondary);
            Zone(card.Place, i, () => _clicked(index), middle: () => _closed(window));
            if (active)
            {
                var button = Box.Centered(card.Picture.Right - 9f, card.Place.Y + (TitleHeight / 2f), 20f, 20f);
                var key = ("закрыть", i);
                var isHot = Equals(Hover, key);
                canvas.Circle(button.CenterX, button.CenterY, 9f, isHot ? Theme.Rgb(0xFF453A) : Theme.Control);
                canvas.Glyph(Glyphs.Close, button, 8f, isHot ? Theme.Rgb(0xFFFFFF) : Theme.Text);
                Zone(button, key, () => _closed(window), middle: () => _closed(window));
            }
        }
    }

    protected override void OnHover(float x, float y, bool inside)
    {
        IsHovered = inside;
        _hovered(inside ? _cards.FindIndex(card => card.Place.Contains(x, y)) : -1);
    }

    protected override bool Step(double seconds)
    {
        foreach (var card in _cards)
        {
            if (card.Thumbnail is { } thumbnail)
            {
                thumbnail.Show(ToWindow(WindowGrid.Fit(card.Picture, thumbnail.SourceSize)), Presence * (IsFaded(card.Window.Handle) ? 0.35f : 1f));
            }
        }

        return false;
    }

    protected override void OnHidden()
    {
        Release();
        IsHovered = false;
        _app = null;
    }

    private void Release()
    {
        _cards.ForEach(card => card.Thumbnail?.Dispose());
        _cards.Clear();
    }

    public override void Dispose()
    {
        Release();
        base.Dispose();
    }
}