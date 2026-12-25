using LiquidShell.Core.Animation;
using LiquidShell.Core.Search;
using LiquidShell.Core.Settings;
using LiquidShell.Native.Shell;
using Vortice.DirectWrite;

namespace LiquidShell.App.Shell;

/// <summary>Строка ввода внутри панели. Поддерживает набор, удаление и вставку.</summary>
internal sealed class TextInput(Action changed)
{
    public string Text { get; private set; } = "";

    public void Clear() => Text = "";

    public void Set(string text) => Text = text;

    public void Type(char symbol)
    {
        const char backspace = '\b';
        const char deleteWord = '\x7F'; // Ctrl+Backspace
        const char paste = '\x16'; // Ctrl+V
        var before = Text;
        Text = symbol switch
        {
            backspace => Text.Length > 0 ? Text[..^1] : "",
            deleteWord => Text.TrimEnd().LastIndexOf(' ') is var space && space >= 0 ? Text[..(space + 1)] : "",
            paste => Limit(Text + System.Windows.Clipboard.GetText().ReplaceLineEndings(" ")),
            _ => char.IsControl(symbol) ? Text : Limit(Text + symbol),
        };
        if (Text != before)
        {
            changed();
        }
    }

    /// <summary>Рисует текст с курсором или подсказку.</summary>
    public void Draw(Canvas canvas, Theme theme, Box box, float size, string hint)
    {
        var text = Text.Length > 0 ? box : box with { X = box.X + 4f, Width = box.Width - 4f };
        canvas.Text(Text.Length > 0 ? Text : hint, text, size, Text.Length > 0 ? theme.Text : theme.Tertiary);
        var caret = Math.Min(box.X + canvas.Measure(Text, size) + 1f, box.Right);
        canvas.Fill(new Box(caret, box.CenterY - (size * 0.62f), 1.5f, size * 1.24f), 0f, theme.Accent);
    }

    private static string Limit(string text) => text.Length > 200 ? text[..200] : text;
}

/// <summary>
/// Программы на весь экран. Заменяет меню «Пуск». Страницы листаются колесом, стрелками
/// и мышью с зажатой левой кнопкой. В режиме изменения щелчок убирает программу или возвращает её.
/// </summary>
internal sealed partial class Launchpad : GlassPanel
{
    private const int Columns = 7;
    private const int Rows = 5;
    private const int PageSize = Columns * Rows;
    private const int Left = 0x25;
    private const int Up = 0x26;
    private const int Right = 0x27;
    private const int Down = 0x28;
    private const int Enter = 0x0D;
    private const int Escape = 0x1B;

    private readonly ShellController _shell;
    private readonly TextInput _input;
    private readonly MenuPanel _menu;
    private readonly Spring _scroll = new(0, response: 0.4, damping: 1.0);
    private readonly Queue<(long Time, float Distance)> _track = [];
    private IReadOnlyList<Tile> _tiles = [];
    private int _page;
    private int _selected = -1;
    private int _wheel;
    private bool _editing;
    private bool _showsHidden;
    private (int Shown, int Hidden) _counts;
    private double _panFrom;

    public Launchpad(ShellController shell)
        : base(shell.Host, "LiquidShell.Launchpad", activatable: true)
    {
        _shell = shell;
        _input = new TextInput(Filter);
        _menu = new MenuPanel(Host, shell.Popups);
        _name = new TextInput(Invalidate);
        _holding = Host.Every(0.1, WatchHold);
        _holding.Enabled = false;
        shell.Apps.Changed += () =>
        {
            if (IsOpen)
            {
                Filter();
            }
        };
    }

    // Стекло без кромки и тени: панель занимает весь экран
    protected override GlassPreset Preset => GlassPresets.MenuBar with { Blur = 3f };

    protected override float OverlayStrength => Theme.IsDark ? 0.45f : 0.4f;

    protected override float EntranceScale => 1.05f;

    protected override System.Numerics.Vector2 EntranceOrigin => new(0.5f, 0.5f);

    /// <summary>Открытая страница, считая с нуля.</summary>
    internal int Page => _page;

    internal int PageCount => Math.Max(1, (_tiles.Count + PageSize - 1) / PageSize);

    public override void Open()
    {
        _input.Clear();
        _editing = false;
        _showsHidden = false;
        ForgetFolder();
        _selected = -1;
        _page = 0;
        _scroll.Snap(0);
        Filter();
        SetArea(new Box(0f, 0f, Host.ScreenWidth, Host.ScreenHeight));
        base.Open();
    }

    /// <summary>Открывает Launchpad сразу в режиме изменения.</summary>
    public void OpenEditor()
    {
        Open();
        Edit(true);
    }

    /// <summary>Набор программ изменился.</summary>
    public void Refresh()
    {
        if (IsOpen)
        {
            Filter();
        }
    }

    private void Edit(bool editing, bool hidden = false)
    {
        (_editing, _showsHidden) = (editing, hidden);
        ForgetFolder();
        _page = 0;
        _scroll.Snap(0);
        Filter();
    }

    /// <summary>Вводит текст в поле поиска.</summary>
    public void Type(string text)
    {
        foreach (var symbol in text)
        {
            _input.Type(symbol);
        }
    }

    private void Filter()
    {
        var all = _shell.LaunchpadCandidates;
        var shown = all.Where(_shell.IsInLaunchpad).ToList();
        _counts = (shown.Count, all.Count - shown.Count);
        var isSearch = _input.Text.Trim().Length > 0;

        // Обычный поиск находит и скрытые программы, кроме деинсталляторов
        IEnumerable<InstalledApp> source = _editing
            ? _showsHidden ? all.Except(shown) : shown
            : isSearch ? all.Where(app => shown.Contains(app) || !AppClutter.IsUninstaller(app.Name, app.Target)) : shown;
        _tiles = isSearch || _showsHidden
            ? [.. (isSearch ? AppSearch.Find(_input.Text, source, app => app.Name) : source).Select(app => new Tile(app, null))]
            : Arrange(shown);
        _selected = _input.Text.Length > 0 && _tiles.Count > 0 ? 0 : -1;
        GoTo(Math.Min(_page, PageCount - 1));
        if (_input.Text.Length > 0 || !IsOpen)
        {
            GoTo(0);
            _scroll.Snap(0);
        }

        Invalidate();
    }


    private void GoTo(int page)
    {
        _page = Math.Clamp(page, 0, PageCount - 1);
        _scroll.Target = _page;
        Invalidate();
    }

    protected override bool Step(double seconds)
    {
        var animating = !_scroll.IsSettled || !_unfold.IsSettled;
        _scroll.Advance(seconds, 0.001);
        _unfold.Advance(seconds, 0.004);
        if (_unfold is { IsSettled: true, Value: 0 })
        {
            _folder = null;
        }

        return animating;
    }

    protected override void Draw(Canvas canvas)
    {
        var full = new Box(0f, 0f, Area.Width, Area.Height);
        Zone(full, "фон", _editing ? () => { } : Close, wheel: OnWheel);

        var field = Box.Centered(Area.Width / 2f, 66f, 260f, 30f);
        canvas.Fill(field, 8f, Theme.Control);
        canvas.Stroke(field, 8f, Theme.Separator);
        canvas.Glyph(Glyphs.Search, new Box(field.X + 6f, field.Y, 22f, field.Height), 12f, Theme.Secondary);
        _input.Draw(canvas, Theme, new Box(field.X + 32f, field.Y, field.Width - 42f, field.Height), 13f, Tr("Поиск"));
        Zone(field, "поле", () => { });

        var side = Area.Width * 0.1f;
        DrawToolbar(canvas, side, field);
        if (_tiles.Count == 0)
        {
            canvas.Text(
                _shell.Apps.Installed.Count == 0 ? Tr("Загружаю список программ…")
                    : _input.Text.Length > 0 ? Tr("Ничего не найдено")
                    : _showsHidden ? Tr("Скрытых программ нет") : Tr("Здесь пока пусто"),
                full, 20f, Theme.Secondary, align: Align.Center);
            return;
        }

        // Внизу остаётся место для Dock и точек со страницами
        var top = _editing ? 142f : 110f;
        var bottom = Area.Height - 150f;
        var cellWidth = (Area.Width - (2 * side)) / Columns;
        var cellHeight = (bottom - top) / Rows;
        var icon = MathF.Min(cellHeight - 56f, 92f);
        _cells.Clear();
        for (var page = 0; page < PageCount; page++)
        {
            var offset = (page - (float)_scroll.Value) * Area.Width;
            if (Math.Abs(offset) >= Area.Width)
            {
                continue;
            }

            foreach (var (index, tile) in _tiles.Index().Skip(page * PageSize).Take(PageSize))
            {
                var place = index % PageSize;
                var cell = new Box(
                    side + (place % Columns * cellWidth) + offset, top + (place / Columns * cellHeight), cellWidth, cellHeight);
                DrawTile(canvas, tile, index, cell, icon);
            }
        }

        for (var page = 0; PageCount > 1 && page < PageCount; page++)
        {
            var x = (Area.Width / 2f) + ((page - ((PageCount - 1) / 2f)) * 18f);
            var target = page;
            canvas.Circle(x, bottom + 22f, 3.5f, page == _page ? Theme.Text : Theme.Tertiary);
            Zone(Box.Centered(x, bottom + 22f, 18f, 22f), "страница" + page, () => GoTo(target));
        }

        DrawFolder(canvas, full, icon);
        DrawLifted(canvas, icon);
    }

    /// <summary>Кнопки по краям и, в режиме изменения, переключатель списков.</summary>
    private void DrawToolbar(Canvas canvas, float side, Box field)
    {
        var width = canvas.Measure(_editing ? Tr("Готово") : Tr("Изменить"), 13f, FontWeight.Medium) + 32f;
        DrawButton(canvas, _editing ? Tr("Готово") : Tr("Изменить"), new Box(Area.Width - side - width, field.Y, width, field.Height), _editing, () => Edit(!_editing));
        if (!_editing)
        {
            return;
        }

        var add = Tr("Добавить программу…");
        DrawButton(canvas, add, new Box(side, field.Y, canvas.Measure(add, 13f, FontWeight.Medium) + 32f, field.Height), false, _shell.ChooseForLaunchpad);

        var tabs = Box.Centered(Area.Width / 2f, 110f, 380f, 30f);
        canvas.Fill(tabs, 8f, Theme.Control);
        for (var i = 0; i < 2; i++)
        {
            var hidden = i == 1;
            var tab = new Box(tabs.X + 2f + (i * (tabs.Width - 4f) / 2f), tabs.Y + 2f, (tabs.Width - 4f) / 2f, tabs.Height - 4f);
            if (hidden == _showsHidden)
            {
                canvas.Fill(tab, 6f, Theme.ControlStrong);
            }

            canvas.Text(hidden ? Trf($"Скрытые: {_counts.Hidden}") : Trf($"В Launchpad: {_counts.Shown}"), tab, 13f, Theme.Text, FontWeight.Medium, Align.Center);
            Zone(tab, "список" + i, () => Edit(true, hidden));
        }
    }

    private void DrawButton(Canvas canvas, string text, Box box, bool accent, Action click)
    {
        canvas.Fill(box, 8f, accent ? Theme.Accent : Equals(Hover, text) ? Theme.ControlStrong : Theme.Control);
        canvas.Text(text, box, 13f, accent ? Theme.OnAccent : Theme.Text, FontWeight.Medium, Align.Center);
        Zone(box, text, click);
    }

    private void DrawTile(Canvas canvas, Tile tile, int index, Box cell, float size)
    {
        var box = Box.Centered(cell.CenterX, cell.Y + 10f + (size / 2f), size, size);
        _cells.Add((tile, box));
        if (index == _selected || (_lifted && tile == _target))
        {
            canvas.Fill(box.Inset(-8f, -8f) with { Height = size + 40f }, 14f, _lifted ? Theme.ControlStrong : Theme.Control);
        }

        if (tile.App is { } app)
        {
            DrawApp(canvas, app, index, box, cell.Width - 12f);
        }
        else
        {
            DrawFolderTile(canvas, tile.Folder!, index, box, cell.Width - 12f);
        }
    }

    private void DrawApp(Canvas canvas, InstalledApp app, object index, Box box, float width)
    {
        var size = box.Width;
        _shell.Apps.DrawIcon(canvas, app, Equals(Pressed, index) ? box.Inset(size * 0.03f, size * 0.03f) : box, _lifted && app == _held ? 0.25f : 1f);
        canvas.Text(app.Name, new Box(box.CenterX - (width / 2f), box.Bottom + 5f, width, 18f), 12.5f, Theme.Text, FontWeight.Medium, Align.Center);
        var zone = box.Inset(-6f, -6f) with { Height = size + 34f };
        if (!_editing)
        {
            Zone(zone, index, () => Click(() => Launch(app)), () => ShowMenu(app, box), (x, y) => Hold(app, x, y), released: Drop);
            return;
        }

        // Знак в углу показывает, что сделает щелчок: уберёт программу или вернёт
        var (x, y) = (box.X + (size * 0.07f), box.Y + (size * 0.07f));
        canvas.Circle(x, y, 12f, Theme.Rgb(_showsHidden ? 0x30D158 : 0xFF453A));
        canvas.Fill(Box.Centered(x, y, 11f, 2f), 1f, Theme.White(1f));
        if (_showsHidden)
        {
            canvas.Fill(Box.Centered(x, y, 2f, 11f), 1f, Theme.White(1f));
        }

        Zone(zone, index, () => Click(() => _shell.SetInLaunchpad(app, _showsHidden)), drag: (x, y) => Hold(app, x, y), released: Drop);
    }

    private void ShowMenu(InstalledApp app, Box box)
    {
        var pinned = _shell.PinnedApps.Contains(app.Id, StringComparer.OrdinalIgnoreCase);
        _menu.Show(
            [
                new(Tr("Открыть"), () => Launch(app)),
                new(pinned ? Tr("Убрать из Dock") : Tr("Оставить в Dock"), () => _shell.SetPinned(app.Id, !pinned)),
                MenuEntry.Separator,
                _shell.IsInLaunchpad(app)
                    ? new(Tr("Убрать из Launchpad"), () => _shell.SetInLaunchpad(app, false))
                    : new(Tr("Вернуть в Launchpad"), () => _shell.SetInLaunchpad(app, true)),
                FolderEntry(app),
                new(Tr("Изменить Launchpad…"), () => Edit(true)),
                MenuEntry.Separator,
                .. _shell.AppEntries(app, Close),
            ],
            box.CenterX, box.CenterY, above: false, app);
    }

    private void Launch(InstalledApp app)
    {
        Close();
        _shell.Dock.Bounce(app.Id);
        _shell.Launch(app);
    }

    // --- Листание мышью -------------------------------------------------------

    protected override bool CanPan => PageCount > 1 && !IsFolderOpen;

    protected override void OnPan(float distance)
    {
        if (_track.Count == 0)
        {
            _panFrom = _scroll.Value; // страница могла ещё двигаться: подхватываем её на ходу
            _shell.Popups.CloseAll();
        }

        _track.Enqueue((Environment.TickCount64, distance));
        while (_track.Count > 1 && Environment.TickCount64 - _track.Peek().Time > 90)
        {
            _track.Dequeue();
        }

        // За крайними страницами движение вязнет
        var value = _panFrom - (distance / Area.Width);
        var last = PageCount - 1;
        _scroll.Snap(value < 0 ? value * 0.3 : value > last ? last + ((value - last) * 0.3) : value);
    }

    protected override void OnPanEnd()
    {
        var velocity = 0d; // страниц в секунду
        if (_track.Count > 1 && Environment.TickCount64 - _track.Last().Time < 90)
        {
            var (first, last) = (_track.Peek(), _track.Last());
            velocity = (first.Distance - last.Distance) / Area.Width * 1000d / Math.Max(8, last.Time - first.Time);
        }

        _track.Clear();
        var start = (int)Math.Round(_panFrom);
        var target = Math.Abs(velocity) > 0.35
            ? (velocity > 0 ? Math.Floor(_scroll.Value) + 1 : Math.Ceiling(_scroll.Value) - 1) // короткого броска хватает
            : Math.Round(_scroll.Value + (Math.Sign(_scroll.Value - _panFrom) * 0.2));
        GoTo((int)Math.Clamp(target, start - 1, start + 1));
        _scroll.Release(_page, Math.Clamp(velocity, -6, 6));
    }

    private void OnWheel(int delta)
    {
        if (IsFolderOpen)
        {
            return;
        }

        // Сенсорная панель присылает много мелких шагов
        _wheel += delta;
        if (Math.Abs(_wheel) >= 120)
        {
            GoTo(_page - Math.Sign(_wheel));
            _wheel = 0;
        }
    }

    protected override void OnKey(int key)
    {
        switch (key)
        {
            case Enter or Escape when _naming:
                EndNaming(save: key == Enter);
                break;

            case Escape when IsFolderOpen:
                CloseFolder();
                break;

            case not Escape when IsFolderOpen:
                break;

            case Escape when _input.Text.Length > 0:
                _input.Clear();
                Filter();
                break;

            case Escape when _editing:
                Edit(false);
                break;

            case Escape:
                Close();
                break;

            case Enter when _selected >= 0 && _selected < _tiles.Count:
                if (_tiles[_selected].App is not { } app)
                {
                    OpenFolder(_tiles[_selected].Folder!);
                }
                else if (_editing)
                {
                    _shell.SetInLaunchpad(app, _showsHidden);
                }
                else
                {
                    Launch(app);
                }

                break;

            case Left or Right or Up or Down when _tiles.Count > 0:
                var step = key switch { Left => -1, Right => 1, Up => -Columns, _ => Columns };
                _selected = _selected < 0 ? _page * PageSize : Math.Clamp(_selected + step, 0, _tiles.Count - 1);
                GoTo(_selected / PageSize);
                break;
        }
    }

    protected override void OnCharacter(char character)
    {
        if (_naming)
        {
            _name.Type(character);
            return;
        }

        if (!char.IsControl(character))
        {
            CloseFolder(); // набор текста — это всегда поиск
        }

        _input.Type(character);
    }

    protected override void OnDeactivated()
    {
        if (!Host.IsSnapshot)
        {
            Close();
        }
    }

    protected override void OnClosed()
    {
        _track.Clear();
        ForgetFolder();
        _shell.Popups.CloseAll();
    }
}
