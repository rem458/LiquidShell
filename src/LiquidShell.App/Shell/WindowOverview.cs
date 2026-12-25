using System.Numerics;
using LiquidShell.Core.Animation;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Windows;
using Vortice.DirectWrite;

namespace LiquidShell.App.Shell;

/// <summary>
/// Обзор всех окон. Открытые окна разлетаются со своих мест живыми миниатюрами,
/// щелчок или Enter открывает выбранное, остальные возвращаются на место.
/// </summary>
internal sealed class WindowOverview : GlassPanel
{
    private const int Left = 0x25;
    private const int Up = 0x26;
    private const int Right = 0x27;
    private const int Down = 0x28;
    private const int Enter = 0x0D;
    private const int Escape = 0x1B;
    private const int Delete = 0x2E;
    private const int Limit = 40;
    private const float Gap = 34f;
    private const float Caption = 44f;

    private readonly ShellController _shell;
    private readonly List<Card> _cards = [];
    private Spring _spread = new(0, response: 0.36, damping: 0.9);
    private int _selected;
    private nint _returnTo;

    public WindowOverview(ShellController shell)
        : base(shell.Host, "LiquidShell.Overview", activatable: true)
    {
        _shell = shell;
        shell.Apps.Changed += Refresh;
    }

    /// <param name="From">Где окно находится на самом деле.</param>
    private sealed record Card(TaskWindow Window, InstalledAppName App, Box Place, Box From, WindowThumbnail? Picture);

    private sealed record InstalledAppName(Native.Shell.InstalledApp App);

    // Стекло без кромки и тени: панель занимает весь экран
    protected override GlassPreset Preset => GlassPresets.MenuBar with { Blur = 3f };

    protected override float OverlayStrength => Theme.IsDark ? 0.4f : 0.34f;

    // Миниатюры рисует Windows, за масштабом панели они бы не успевали
    protected override float EntranceScale => 1f;

    internal int Count => _cards.Count;

    internal int LiveCount => _cards.Count(card => card.Picture is not null);

    internal nint Selected => _selected < _cards.Count ? _cards[_selected].Window.Handle : 0;

    public override void Open()
    {
        if (!IsOpen)
        {
            _returnTo = Win32.GetForegroundWindow();
            Show(_shell.Apps.ReadNow());
        }
    }

    /// <summary>Закрывает обзор без выбора. Сама Windows отдала бы клавиатуру случайному окну.</summary>
    public void Dismiss()
    {
        Close();
        if (Win32.GetForegroundWindow() == Window.Input && Win32.IsWindow(_returnTo) && !Win32.IsIconic(_returnTo))
        {
            WindowActions.TakeForeground(_returnTo);
        }
    }

    /// <summary>Открывает обзор с указанными окнами.</summary>
    internal void Show(IReadOnlyList<RunningApp> apps)
    {
        SetArea(new Box(0f, 0f, Host.ScreenWidth, Host.ScreenHeight));
        Arrange(apps);
        _selected = 0;
        _spread = new Spring(0, response: 0.36, damping: 0.9) { Target = 1 };
        if (Host.IsHeadless)
        {
            _spread.Snap(1);
        }

        base.Open();
    }

    /// <summary>Пока обзор открыт, окно могло закрыться.</summary>
    private void Refresh()
    {
        if (!IsOpen || Host.IsHeadless)
        {
            return;
        }

        var open = _shell.Apps.Running.SelectMany(app => app.Windows).Select(window => window.Handle).ToHashSet();
        if (_cards.Exists(card => !open.Contains(card.Window.Handle)) || open.Count > _cards.Count)
        {
            Arrange(_shell.Apps.Running);
            _selected = Math.Clamp(_selected, 0, Math.Max(0, _cards.Count - 1));
            Invalidate();
        }
    }

    private void Arrange(IReadOnlyList<RunningApp> apps)
    {
        Release();
        var rank = _shell.RecentWindows.Select((window, index) => (window, index)).ToDictionary(item => item.window, item => item.index);
        var windows = WindowSwitcher.Arrange(apps, _shell.RecentWindows, 0)
            .SelectMany(app => app.Windows.Select(window => (App: app.App, Window: window)))
            .OrderBy(item => rank.GetValueOrDefault(item.Window.Handle, int.MaxValue))
            .Take(Limit).ToList();
        var pictures = windows.ConvertAll(item => Host.IsHeadless ? null : WindowGrid.Picture(Window.View, item.Window.Handle));
        var top = TopBar.Height + 34f;
        var bottom = Host.Settings.Shell.DockIconSize + 60f;
        var room = new Vector2(Area.Width - 120f, Area.Height - top - bottom);
        var (places, size) = WindowGrid.Pack(pictures.ConvertAll(WindowGrid.Ratio), room.X, room.Y, Gap, Caption, Area.Height * 0.46f);
        var offset = new Vector2((Area.Width - size.X) / 2f, top + ((room.Y - size.Y) / 2f));
        for (var i = 0; i < windows.Count; i++)
        {
            var place = places[i] with { X = places[i].X + offset.X, Y = places[i].Y + offset.Y };
            if (pictures[i] is { } picture)
            {
                place = WindowGrid.Fit(place, picture.SourceSize);
            }

            _cards.Add(new Card(windows[i].Window, new InstalledAppName(windows[i].App), place, Origin(windows[i].Window, place), pictures[i]));
        }
    }

    /// <summary>Свёрнутому окну вылетать неоткуда: оно проявляется на своём месте.</summary>
    private Box Origin(TaskWindow window, Box place)
    {
        if (window.Minimized || !WindowInspector.TryGetFrame(window.Handle, out var frame))
        {
            return Box.Centered(place.CenterX, place.CenterY, place.Width * 0.7f, place.Height * 0.7f);
        }

        return new Box(
            (frame.Left - Host.Screen.Left) / Host.Scale, (frame.Top - Host.Screen.Top) / Host.Scale,
            frame.Width / Host.Scale, frame.Height / Host.Scale);
    }

    protected override bool Step(double seconds)
    {
        var animating = !_spread.IsSettled;
        if (animating)
        {
            _spread.Advance(seconds, 0.001);
        }

        var spread = (float)_spread.Value;
        foreach (var card in _cards)
        {
            var place = new Box(
                float.Lerp(card.From.X, card.Place.X, spread), float.Lerp(card.From.Y, card.Place.Y, spread),
                float.Lerp(card.From.Width, card.Place.Width, spread), float.Lerp(card.From.Height, card.Place.Height, spread));

            // Открытые окна видны с первого кадра: миниатюра лежит точно поверх настоящего
            card.Picture?.Show(ToWindow(place), card.Window.Minimized ? Presence * Math.Clamp(spread, 0f, 1f) : IsOpen || spread > 0.02f ? 1f : Presence);
        }

        return animating;
    }

    protected override void Draw(Canvas canvas)
    {
        Zone(new Box(0f, 0f, Area.Width, Area.Height), "фон", Dismiss);
        if (_cards.Count == 0)
        {
            canvas.Text(Tr("Открытых окон нет"), new Box(0f, 0f, Area.Width, Area.Height), 20f, Theme.Secondary, align: Align.Center);
            return;
        }

        var reveal = Math.Clamp((float)_spread.Value, 0f, 1f);
        for (var i = 0; i < _cards.Count; i++)
        {
            var (card, index) = (_cards[i], i);
            var place = card.Place;
            if (card.Picture is null)
            {
                canvas.Fill(place, 10f, Theme.Control);
                canvas.Stroke(place, 10f, Theme.Separator);
                var size = Math.Min(72f, place.Height * 0.5f);
                _shell.Apps.DrawIcon(canvas, card.App.App, Box.Centered(place.CenterX, place.CenterY, size, size));
            }

            var zone = new Box(place.X - 8f, place.Y - 8f, place.Width + 16f, place.Height + 8f + Caption);
            if (i == _selected && reveal > 0.9f)
            {
                canvas.Stroke(new Box(place.X - 5f, place.Y - 5f, place.Width + 10f, place.Height + 10f), 13f, Theme.Accent, 3f);
            }

            var line = new Box(place.X, place.Bottom + 9f, place.Width, 24f);
            Zone(zone, i, () => Choose(index));
            if (reveal > 0.9f)
            {
                DrawCaption(canvas, card, line, i);
            }
        }
    }

    private void DrawCaption(Canvas canvas, Card card, Box line, int index)
    {
        const float icon = 20f;
        var active = index == _selected;
        var close = active ? 26f : 0f;
        var width = Math.Min(canvas.Measure(card.Window.Title, 13f, FontWeight.Medium) + 2f, Math.Max(40f, line.Width - icon - 8f - close));
        var x = line.CenterX - ((icon + 8f + width) / 2f);
        _shell.Apps.DrawIcon(canvas, card.App.App, new Box(x, line.Y + 2f, icon, icon));
        canvas.Text(card.Window.Title, new Box(x + icon + 8f, line.Y, width, line.Height), 13f, Theme.Text, FontWeight.Medium);
        if (active)
        {
            var button = new Box(x + icon + 12f + width, line.Y + 1f, 22f, 22f);
            var key = ("закрыть", index);
            canvas.Circle(button.CenterX, button.CenterY, 9f, Equals(Hover, key) ? Theme.ControlStrong : Theme.Control);
            canvas.Glyph(Glyphs.Close, button, 8f, Theme.Text);
            Zone(button, key, () => _shell.CloseWindow(card.Window.Handle));
        }
    }

    protected override void OnHoverChanged(object? key)
    {
        if (key is int index)
        {
            _selected = index;
        }
    }

    protected override void OnKey(int key)
    {
        switch (key)
        {
            case Escape:
                Dismiss();
                break;
            case Enter when _selected < _cards.Count:
                Choose(_selected);
                break;
            case Delete when _selected < _cards.Count:
                _shell.CloseWindow(_cards[_selected].Window.Handle);
                break;
            case Left or Right or Up or Down when _cards.Count > 0:
                _selected = Neighbour(_cards.ConvertAll(card => card.Place), _selected, key is Left or Right, key is Right or Down);
                Invalidate();
                break;
        }
    }

    /// <summary>Ближайшая миниатюра в нужную сторону.</summary>
    internal static int Neighbour(IReadOnlyList<Box> places, int from, bool horizontal, bool forward)
    {
        var (best, distance) = (from, float.MaxValue);
        for (var i = 0; i < places.Count; i++)
        {
            var along = horizontal ? places[i].CenterX - places[from].CenterX : places[i].CenterY - places[from].CenterY;
            var across = horizontal ? places[i].CenterY - places[from].CenterY : places[i].CenterX - places[from].CenterX;
            along = forward ? along : -along;
            var length = along + (Math.Abs(across) * (horizontal ? 4f : 1f));
            if (i != from && along > 8f && length < distance)
            {
                (best, distance) = (i, length);
            }
        }

        return best;
    }

    private void Choose(int index)
    {
        var card = _cards[index];
        if (card.Picture is { } picture && !Host.IsHeadless)
        {
            // Созданная последней миниатюра лежит поверх остальных: выбранное окно летит на место первым планом
            picture.Dispose();
            _cards.RemoveAt(index);
            _cards.Add(card with { Picture = WindowGrid.Picture(Window.View, card.Window.Handle) });
        }

        Close();
        if (Win32.IsWindow(card.Window.Handle))
        {
            WindowActions.Activate(card.Window.Handle);
        }
    }

    protected override void OnDeactivated()
    {
        if (!Host.IsSnapshot)
        {
            Close();
        }
    }

    protected override void OnClosed() => _spread = new Spring(_spread.Value, response: 0.24, damping: 1.0) { Target = 0 };

    protected override void OnHidden() => Release();

    private void Release()
    {
        _cards.ForEach(card => card.Picture?.Dispose());
        _cards.Clear();
    }

    public override void Dispose()
    {
        Release();
        base.Dispose();
    }
}
