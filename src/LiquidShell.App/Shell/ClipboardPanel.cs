using System.IO;
using System.Windows.Media.Imaging;
using LiquidShell.Core.Search;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Shell;
using LiquidShell.Native.Windows;
using Vortice.DirectWrite;

namespace LiquidShell.App.Shell;

/// <summary>
/// Журнал буфера обмена. Открывается по Win+V: слева список, справа выбранная запись целиком и действия с ней.
/// Запись вставляется в программу щелчком или Enter, а ещё её можно вытащить мышью.
/// </summary>
internal sealed class ClipboardPanel : GlassPanel
{
    private const float PanelWidth = 740f;
    private const float PanelHeight = 480f;
    private const float FieldHeight = 54f;
    private const float FooterHeight = 38f;
    private const float ListWidth = 280f;
    private const float RowHeight = 50f;
    private const float HeadingHeight = 28f;
    private const float Side = 8f;
    private const float Inner = 18f;
    private const float InfoHeight = 82f;
    private const float PreviewWidth = PanelWidth - ListWidth - (2 * Inner);
    private const float PreviewHeight = PanelHeight - FieldHeight - FooterHeight - InfoHeight - (2 * Inner);
    private const float TextSize = 13.5f;
    private const int PreviewLength = 6000; // записи бывают в мегабайты, столько никто не прочтёт
    private const int Left = 0x25;
    private const int Up = 0x26;
    private const int Right = 0x27;
    private const int Down = 0x28;
    private const int Enter = 0x0D;
    private const int Escape = 0x1B;
    private const int Delete = 0x2E;

    private static readonly (string Title, ClipKind? Kind)[] Filters =
        [(Tr("Всё"), null), (Tr("Тексты"), ClipKind.Text), (Tr("Ссылки"), ClipKind.Link), (Tr("Картинки"), ClipKind.Picture)];

    private readonly ShellController _shell;
    private readonly ClipboardPins _pins = new(Path.Combine(AppPaths.Data, "clipboard"));
    private readonly TextInput _input;
    private readonly ScrollArea _scroll = new();
    private readonly ScrollArea _preview = new();
    private readonly ShellTimer _paste;
    private readonly ShellTimer _dwell;
    private IReadOnlyList<Item> _all = [];
    private IReadOnlyList<Item> _items = [];
    private IReadOnlyList<Row> _rows = [];
    private bool _loaded;
    private bool _enabled = true;
    private int _filter;
    private int _selected;
    private Item? _shown;
    private string _text = "";
    private float _textHeight;
    private nint _target;
    private int _attempts;
    private (float X, float Y)? _press;
    private bool _dragging;

    public ClipboardPanel(ShellController shell)
        : base(shell.Host, "LiquidShell.Clipboard", activatable: true)
    {
        _shell = shell;
        _input = new TextInput(Filter);
        _paste = Host.Every(0.03, PasteWhenReady);
        _paste.Enabled = false;

        // Курсор по дороге к кнопкам справа задевает соседние строки: выбор меняется, только если он задержался
        _dwell = Host.Every(0.09, SelectHovered);
        _dwell.Enabled = false;
    }

    private sealed record Item(string Id, string? Text, ClipKind Kind, string Title, string Details, Pixels? Image, bool Pinned, DateTimeOffset? Time);

    /// <summary>Строка списка: запись или заголовок раздела.</summary>
    private readonly record struct Row(int Index, string Heading, float Y, float Height);

    protected override GlassPreset Preset => Host.Settings.ControlCenter;

    protected override float OverlayStrength => Math.Min(1f, Host.Settings.GlassTint + 0.2f);

    protected override System.Numerics.Vector2 EntranceOrigin => new(0.5f, 0.5f);

    /// <summary>Сколько записей сейчас показано: нужно тестам.</summary>
    internal int Count => _items.Count;

    /// <summary>Текст, показанный справа: нужно тестам.</summary>
    internal string Preview => _text;

    private Item? Current => _selected < _items.Count ? _items[_selected] : null;

    public override void Open()
    {
        if (IsOpen)
        {
            return;
        }

        var active = Win32.GetForegroundWindow();
        _target = WindowInspector.IsShellOrOwn(active) ? 0 : active;
        (_filter, _selected, _loaded) = (0, 0, false);
        _scroll.Reset();
        _input.Clear();
        SetArea(new Box(
            MathF.Round((Host.ScreenWidth - PanelWidth) / 2f), MathF.Round((Host.ScreenHeight - PanelHeight) / 2f), PanelWidth, PanelHeight));
        if (!Host.IsHeadless)
        {
            Load();
        }

        base.Open();
    }

    /// <summary>Выбирает запись по номеру: нужно тестам.</summary>
    internal void Choose(int index) => Select(index, reveal: true);

    /// <summary>Подставляет записи без обращения к буферу: нужно для снимков в тестах.</summary>
    internal void SetSample(IReadOnlyList<ClipboardEntry> pins, IReadOnlyList<ClipboardEntry> entries) => Show(true, pins, entries);

    private void Load()
    {
        var width = (int)(PreviewWidth * Host.Scale);
        var height = (int)(PreviewHeight * Host.Scale);
        Host.Background(
            () =>
            {
                var pins = _pins.Load().Select(pin => new ClipboardEntry(
                    pin.Id, pin.Text,
                    pin.Text is null && _pins.ReadImage(pin.Id) is { } png ? ClipboardHistory.Decode(png, width, height) : null)).ToList();
                var enabled = ClipboardHistory.IsEnabled;
                return (Enabled: enabled, Pins: pins, Entries: enabled ? ClipboardHistory.Read(width, height) : []);
            },
            result =>
            {
                if (IsOpen)
                {
                    Show(result.Enabled, result.Pins, result.Entries);
                }
            });
    }

    private void Show(bool enabled, IReadOnlyList<ClipboardEntry> pins, IReadOnlyList<ClipboardEntry> entries)
    {
        ForgetImages();
        (_enabled, _loaded) = (enabled, true);
        var pinned = pins.Select(pin => pin.Text).OfType<string>().ToHashSet();
        var all = pins.Select(entry => Create(entry, true)).ToList();
        all.AddRange(entries.Where(entry => entry.Text is null || !pinned.Contains(entry.Text)).Select(entry => Create(entry, false)));
        _all = all;
        Filter();
    }

    private static Item Create(ClipboardEntry entry, bool pinned)
    {
        var kind = ClipText.KindOf(entry.Text);
        var start = (entry.Text ?? "").AsSpan().Trim();
        var line = start[..Math.Min(start.Length, 160)].ToString().ReplaceLineEndings(" ");
        var link = kind == ClipKind.Link ? ClipText.LinkOf(entry.Text!) : null;
        var (title, details) = kind switch
        {
            ClipKind.Link => (ClipText.HostOf(link!), Tr("Ссылка")),
            ClipKind.Color => (line.ToUpperInvariant(), Tr("Цвет")),
            ClipKind.Picture => (Tr("Изображение"), Tr("Картинка")),
            _ => (line, Tr("Текст")),
        };
        return new Item(
            entry.Id, entry.Text, kind, title, details, entry.Image is { } source ? new Pixels(source.Width, source.Height, source.Pixels) : null,
            pinned, entry.Time);
    }

    private void Filter()
    {
        var query = _input.Text.Trim();
        var kind = Filters[_filter].Kind;
        var before = Current;
        _items = _all.Where(item =>
            (kind is null || item.Kind == kind || (kind == ClipKind.Text && item.Kind == ClipKind.Color))
            && (query.Length == 0 || item.Text?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true)).ToList();
        var known = before is null ? -1 : _items.ToList().IndexOf(before);
        _selected = known >= 0 ? known : Math.Clamp(_selected, 0, Math.Max(0, _items.Count - 1));

        var rows = new List<Row>();
        var (y, heading) = (4f, "");
        for (var i = 0; i < _items.Count; i++)
        {
            if (HeadingOf(_items[i]) is var next && next != heading)
            {
                heading = next;
                rows.Add(new Row(-1, next, y, HeadingHeight));
                y += HeadingHeight;
            }

            rows.Add(new Row(i, "", y, RowHeight));
            y += RowHeight;
        }

        _rows = rows;
        _scroll.Layout(new Box(0f, FieldHeight, ListWidth, PanelHeight - FieldHeight - FooterHeight), y + 6f);
        ShowSelected();
    }

    private static string HeadingOf(Item item) => item.Pinned ? Tr("Закреплённое")
        : item.Time?.LocalDateTime.Date is not { } day || day == DateTime.Today ? Tr("Сегодня")
        : day == DateTime.Today.AddDays(-1) ? Tr("Вчера")
        : Tr("Раньше");

    /// <summary>Готовит правую часть для выбранной записи.</summary>
    private void ShowSelected()
    {
        if (Current != _shown || _shown is null)
        {
            _shown = Current;
            _preview.Reset();
            var text = (_shown?.Text ?? "").AsSpan().Trim();
            _text = text[..Math.Min(text.Length, PreviewLength)].ToString().ReplaceLineEndings("\n") + (text.Length > PreviewLength ? "…" : "");
            _textHeight = _text.Length == 0 ? 0f : Host.Canvas.MeasureHeight(_text, TextSize, PreviewWidth, int.MaxValue);
        }

        _preview.Layout(new Box(ListWidth + Inner, FieldHeight + Inner, PreviewWidth + 12f, PreviewHeight), _textHeight);
        Invalidate();
    }

    private void Select(int index, bool reveal)
    {
        _selected = index;
        if (reveal && _rows.FirstOrDefault(row => row.Index == index) is { Height: > 0f } row)
        {
            // Вместе с первой записью раздела показываем и его заголовок
            var top = _rows.Any(item => item.Index < 0 && Math.Abs(item.Y + item.Height - row.Y) < 0.5f) ? row.Y - HeadingHeight : row.Y;
            _scroll.Reveal(top - 4f, row.Y + row.Height + 4f);
        }

        ShowSelected();
    }

    private void SelectHovered()
    {
        _dwell.Enabled = false;
        if (Hover is int index && index < _items.Count && index != _selected)
        {
            Select(index, reveal: false);
        }
    }

    protected override bool Step(double seconds) => _scroll.Step(seconds) | _preview.Step(seconds);

    // --- Рисование --------------------------------------------------------------

    protected override void Draw(Canvas canvas)
    {
        DrawHeader(canvas);
        var body = new Box(0f, FieldHeight, Area.Width, Area.Height - FieldHeight - FooterHeight);
        canvas.Fill(new Box(0f, body.Y - 1f, Area.Width, 1f), 0f, Theme.Separator);
        if (_items.Count == 0)
        {
            if (_loaded)
            {
                DrawEmpty(canvas, body);
            }
        }
        else
        {
            DrawList(canvas);
            canvas.Fill(new Box(ListWidth, body.Y, 1f, body.Height), 0f, Theme.Separator);
            DrawSelected(canvas, body);
        }

        DrawFooter(canvas);
    }

    private void DrawHeader(Canvas canvas)
    {
        var x = Area.Width - 14f;
        for (var i = Filters.Length - 1; i >= 0; i--)
        {
            var title = Filters[i].Title;
            var width = canvas.Measure(title, 12.5f, FontWeight.Medium) + 22f;
            var chip = Box.Centered(x - (width / 2f), FieldHeight / 2f, width, 26f);
            var active = i == _filter;
            var key = ("раздел", i);
            canvas.Fill(chip, 13f, active ? Theme.Accent : Equals(Hover, key) ? Theme.ControlStrong : Theme.Control);
            canvas.Text(title, chip, 12.5f, active ? Theme.OnAccent : Theme.Text, FontWeight.Medium, Align.Center);
            var index = i;
            Zone(chip, key, () => SetFilter(index));
            x = chip.X - 6f;
        }

        canvas.Glyph(Glyphs.Search, new Box(16f, 0f, 24f, FieldHeight), 16f, Theme.Secondary);
        _input.Draw(canvas, Theme, new Box(48f, 0f, x - 60f, FieldHeight), 16f, Tr("Поиск в буфере обмена"));
    }

    private void SetFilter(int index)
    {
        _filter = index;
        _selected = 0;
        _scroll.Reset();
        Filter();
    }

    private void DrawList(Canvas canvas)
    {
        Zone(_scroll.View, "список", wheel: _scroll.Wheel);
        canvas.PushClip(_scroll.View);
        foreach (var row in _rows)
        {
            var box = new Box(Side, _scroll.Top + row.Y, ListWidth - (2 * Side), row.Height);
            if (!_scroll.IsVisible(box))
            {
                continue;
            }

            if (row.Index < 0)
            {
                Parts.Heading(canvas, Theme, row.Heading, box.Inset(8f, 0f) with { Y = box.Y + 4f });
            }
            else
            {
                DrawRow(canvas, _items[row.Index], row.Index, box);
            }
        }

        _scroll.DrawBar(canvas, Theme);
        canvas.PopClip();
    }

    private void DrawRow(Canvas canvas, Item item, int index, Box row)
    {
        var active = index == _selected;
        if (active || Equals(Hover, index))
        {
            canvas.Fill(row, 10f, active ? Theme.Accent : Theme.Hover);
        }

        var tile = Box.Centered(row.X + 25f, row.CenterY, 34f, 34f);
        if (item.Image is { } image)
        {
            canvas.RoundImage(image, tile, 8f);
        }
        else if (item.Kind == ClipKind.Color && ClipText.ColorOf(item.Text!) is { } color)
        {
            canvas.Fill(tile, 8f, Theme.Rgb(color));
            canvas.Stroke(tile, 8f, Theme.IsDark ? Theme.White(0.25f) : Theme.Black(0.15f));
        }
        else
        {
            canvas.Fill(tile, 8f, active ? Theme.White(0.22f) : Theme.Control);
            canvas.Glyph(item.Kind == ClipKind.Link ? Glyphs.Web : Glyphs.Document, tile, 15f, active ? Theme.OnAccent : Theme.Secondary);
        }

        var x = tile.Right + 10f;
        var details = item.Time is { } time ? $"{item.Details} · {NotificationPanel.When(time.LocalDateTime)}" : item.Details;
        canvas.Text(item.Title, new Box(x, row.Y + 8f, row.Right - x - 10f, 18f), 13f, active ? Theme.OnAccent : Theme.Text, FontWeight.Medium);
        canvas.Text(details, new Box(x, row.Y + 26f, row.Right - x - 10f, 16f), 11.5f, active ? Theme.Fade(Theme.OnAccent, 0.8f) : Theme.Secondary);
        Zone(_scroll.Clip(row), index, () => Paste(item), drag: (px, py) => Pull(item, px, py), released: () => _press = null);
    }

    private void DrawSelected(Canvas canvas, Box body)
    {
        if (_shown is not { } item)
        {
            return;
        }

        var place = _preview.View with { Width = PreviewWidth };
        if (item.Image is { } image)
        {
            var fitted = WindowGrid.Fit(place, (image.Width, image.Height));
            var scale = Math.Min(1f, image.Width / Host.Scale / fitted.Width); // маленькую картинку не растягиваем
            var frame = Box.Centered(place.CenterX, place.CenterY, fitted.Width * scale, fitted.Height * scale);
            canvas.RoundImage(image, frame, 8f);
            Zone(frame, "картинка", drag: (px, py) => Pull(item, px, py), released: () => _press = null);
        }
        else if (item.Kind == ClipKind.Color && ClipText.ColorOf(item.Text!) is { } color)
        {
            var swatch = Box.Centered(place.CenterX, place.CenterY - 16f, 132f, 132f);
            canvas.Fill(swatch, 28f, Theme.Rgb(color));
            canvas.Stroke(swatch, 28f, Theme.IsDark ? Theme.White(0.2f) : Theme.Black(0.12f));
            canvas.Text(item.Title, new Box(place.X, swatch.Bottom + 12f, place.Width, 26f), 17f, Theme.Text, FontWeight.SemiBold, Align.Center);
        }
        else
        {
            Zone(_preview.View, "просмотр", wheel: _preview.Wheel);
            canvas.PushClip(_preview.View);
            canvas.Text(_text, place with { Y = _preview.Top, Height = _textHeight + 4f }, TextSize, Theme.Text, wrap: true);
            _preview.DrawBar(canvas, Theme);
            canvas.PopClip();
        }

        var y = body.Bottom - InfoHeight;
        canvas.Text(Describe(item), new Box(place.X, y, place.Width, 20f), 12f, Theme.Secondary);
        DrawActions(canvas, item, new Box(place.X, y + 30f, place.Width, 32f));
    }

    private static string Describe(Item item)
    {
        var size = item.Text is { } text ? $" · {text.Length.ToString("#,0", Texts.Culture)} {Signs(text.Length)}" : "";
        var time = item.Time is { } at ? $" · {(at.LocalDateTime.Date == DateTime.Today ? Tr("сегодня") : NotificationPanel.When(at.LocalDateTime))}, {Lang.Format(at.LocalDateTime, "H:mm")}" : "";
        return item.Details + size + time;
    }

    private static string Signs(int count) => Plural(count, "знак", "знака", "знаков");

    private void DrawActions(Canvas canvas, Item item, Box row)
    {
        var x = row.X;
        Button(Tr("Вставить"), main: true, () => Paste(item));
        Button(Tr("Скопировать"), main: false, () => Paste(item, only: true));
        if (item.Kind == ClipKind.Link)
        {
            Button(Tr("Открыть"), main: false, () =>
            {
                Close();
                _shell.Launch(ClipText.LinkOf(item.Text!)!);
            });
        }

        Icon(Glyphs.Trash, "удалить", row.Right - 16f, active: false, () => Remove(item));
        Icon(item.Pinned ? Glyphs.Unpin : Glyphs.Pin, "закрепить", row.Right - 54f, item.Pinned, () => TogglePin(item));

        void Button(string text, bool main, Action click)
        {
            var box = new Box(x, row.Y, canvas.Measure(text, 13f, FontWeight.Medium) + 30f, row.Height);
            canvas.Fill(box, 16f, main ? Theme.Accent : Equals(Hover, text) ? Theme.ControlStrong : Theme.Control);
            canvas.Text(text, box, 13f, main ? Theme.OnAccent : Theme.Text, FontWeight.Medium, Align.Center);
            Zone(box, text, click);
            x = box.Right + 8f;
        }

        void Icon(string glyph, string key, float centerX, bool active, Action click)
        {
            canvas.Circle(centerX, row.CenterY, 16f, Equals(Hover, key) ? Theme.ControlStrong : Theme.Control);
            var box = Box.Centered(centerX, row.CenterY, 32f, 32f);
            canvas.Glyph(glyph, box, 13f, active ? Theme.Accent : Theme.Text);
            Zone(box, key, click);
        }
    }

    private void DrawFooter(Canvas canvas)
    {
        var footer = new Box(0f, Area.Height - FooterHeight, Area.Width, FooterHeight);
        canvas.Fill(footer with { Height = 1f }, 0f, Theme.Separator);
        Parts.Keys(canvas, Theme, 16f, footer.CenterY, 520f, ("Enter", Tr("вставить")), ("Del", Tr("удалить")), ("← →", Tr("раздел")), (Tr("Мышь"), Tr("вытащить в окно")));
        if (_all.Any(item => !item.Pinned))
        {
            var text = Tr("Очистить всё");
            var width = canvas.Measure(text, 12f, FontWeight.Medium) + 4f;
            var button = new Box(footer.Right - 16f - width, footer.Y, width, footer.Height);
            canvas.Text(text, button, 12f, Equals(Hover, "очистить") ? Theme.Text : Theme.Secondary, FontWeight.Medium, Align.Center);
            Zone(button, "очистить", Clear);
        }
    }

    private void DrawEmpty(Canvas canvas, Box body)
    {
        var center = body.CenterY;
        canvas.Glyph(Glyphs.Clipboard, Box.Centered(Area.Width / 2f, center - 44f, 48f, 48f), 32f, Theme.Tertiary);
        var text = !_enabled ? Tr("Журнал буфера обмена выключен в Windows")
            : _input.Text.Length > 0 || (_filter > 0 && _all.Count > 0) ? Tr("Ничего не найдено")
            : Tr("Скопированное появится здесь");
        canvas.Text(text, new Box(0f, center - 10f, Area.Width, 24f), 13.5f, Theme.Secondary, align: Align.Center);
        if (!_enabled)
        {
            var button = Box.Centered(Area.Width / 2f, center + 38f, 190f, 32f);
            canvas.Fill(button, 16f, Theme.Accent);
            canvas.Text(Tr("Открыть параметры"), button, 13f, Theme.OnAccent, FontWeight.Medium, Align.Center);
            Zone(button, "параметры", () =>
            {
                Close();
                _shell.Launch("ms-settings:clipboard");
            });
        }
    }

    // --- Управление -------------------------------------------------------------

    protected override void OnHoverChanged(object? key)
    {
        if (key is int)
        {
            _dwell.Restart();
        }
    }

    protected override void OnKey(int key)
    {
        switch (key)
        {
            case Escape:
                Close();
                break;

            case Enter when Current is { } item:
                Paste(item);
                break;

            case Delete when Current is { } item:
                Remove(item);
                break;

            case Left or Right:
                SetFilter((_filter + (key == Right ? 1 : Filters.Length - 1)) % Filters.Length);
                break;

            case Up or Down when _items.Count > 0:
                Select(Math.Clamp(_selected + (key == Down ? 1 : -1), 0, _items.Count - 1), reveal: true);
                break;
        }
    }

    protected override void OnCharacter(char character) => _input.Type(character);

    protected override void OnDeactivated()
    {
        if (!Host.IsSnapshot && !_dragging)
        {
            Close();
        }
    }

    protected override void OnClosed()
    {
        _dwell.Enabled = false;
        _press = null;
    }

    protected override void OnHidden()
    {
        // Скопированное не держим в памяти дольше, чем оно на экране
        ForgetImages();
        (_all, _items, _rows, _shown, _text, _loaded) = ([], [], [], null, "", false);
    }

    /// <summary>
    /// Вытаскивает запись мышью: текст — как текст, картинку — как файл. Панель при этом уходит, иначе она
    /// закрывала бы окно, в которое запись несут.
    /// </summary>
    private void Pull(Item item, float x, float y)
    {
        _press ??= (x, y);
        if (_dragging || (Math.Abs(x - _press.Value.X) < 7f && Math.Abs(y - _press.Value.Y) < 7f))
        {
            return;
        }

        _dragging = true;
        var (id, text, pinned) = (item.Id, item.Text, item.Pinned);
        if (text is not null)
        {
            Host.Post(() => Carry(() => FileDrag.DragText(Window.Input, text)));
            return;
        }

        // Картинку сначала нужно прочитать целиком: в списке лежит уменьшенная
        Host.Background(() => (pinned ? _pins.ReadImage(id) : ClipboardHistory.ReadPng(id)) is { } png ? DragFolder.Save(png) : null, file =>
        {
            if (file is not null && Keyboard.IsHeld(1)) // кнопку могли уже отпустить
            {
                Carry(() => FileDrag.Drag(Window.Input, [file]));
            }
            else
            {
                _dragging = false;
            }
        }, () => _dragging = false);
    }

    private void Carry(Action drag)
    {
        try
        {
            Close();
            Host.RunModal(drag);
        }
        finally
        {
            _dragging = false;
        }
    }

    // --- Действия -------------------------------------------------------------

    /// <param name="only">Только сделать запись текущей, никуда не вставляя.</param>
    private void Paste(Item item, bool only = false)
    {
        Close();
        if (only)
        {
            _target = 0;
        }

        if (!item.Pinned)
        {
            Host.Background(() => ClipboardHistory.Select(item.Id), done =>
            {
                if (done)
                {
                    ReturnFocus();
                }
            });
        }
        else if (item.Text is not null)
        {
            System.Windows.Clipboard.SetText(item.Text);
            ReturnFocus();
        }
        else
        {
            Host.Background(() => _pins.ReadImage(item.Id), PasteImage);
        }
    }

    private void PasteImage(byte[]? png)
    {
        if (png is not null)
        {
            using var stream = new MemoryStream(png);
            System.Windows.Clipboard.SetImage(BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad));
            ReturnFocus();
        }
    }

    private void ReturnFocus()
    {
        if (_target != 0)
        {
            WindowActions.TakeForeground(_target);
            _attempts = 0;
            _paste.Restart();
        }
    }

    /// <summary>
    /// Нажимает Ctrl+V, когда программа действительно получила фокус, а клавиши отпущены: иначе вставка ушла бы
    /// в другое окно, а удержанный Shift или Enter превратил бы её в другое сочетание.
    /// </summary>
    private void PasteWhenReady()
    {
        if (Win32.GetForegroundWindow() == _target && !IsAnyKeyHeld())
        {
            _paste.Enabled = false;
            Keyboard.Press(Keyboard.Control, (byte)'V');
        }
        else if (++_attempts > 50)
        {
            _paste.Enabled = false;
        }
    }

    private static bool IsAnyKeyHeld() =>
        ((int[])[Enter, Keyboard.Shift, Keyboard.Control, Keyboard.Alt, Keyboard.Windows, 0x5C]).Any(Keyboard.IsHeld);

    private void Remove(Item item)
    {
        Drop([item]);
        Host.Background(() =>
        {
            if (item.Pinned)
            {
                _pins.Remove(item.Id);
            }
            else
            {
                ClipboardHistory.Delete(item.Id);
            }
        });
    }

    private void TogglePin(Item item) => Host.Background(
        () =>
        {
            if (item.Pinned)
            {
                _pins.Remove(item.Id);
            }
            else
            {
                _pins.Add(item.Text, item.Text is null ? ClipboardHistory.ReadPng(item.Id) : null);
            }

            return true;
        },
        _ => Load());

    private void Clear()
    {
        Drop(_all.Where(item => !item.Pinned).ToList());
        Host.Background(ClipboardHistory.Clear);
    }

    private void Drop(IReadOnlyList<Item> items)
    {
        foreach (var image in items.Select(item => item.Image).OfType<Pixels>())
        {
            Host.Canvas.Forget(image);
        }

        _all = _all.Except(items).ToList();
        Filter();
    }

    private void ForgetImages()
    {
        foreach (var image in _all.Select(item => item.Image).OfType<Pixels>())
        {
            Host.Canvas.Forget(image);
        }
    }
}

/// <summary>Временные файлы картинок, которые вытаскивают мышью: другим программам нужен именно файл.</summary>
internal static class DragFolder
{
    private static string Root => Path.Combine(Path.GetTempPath(), "LiquidShell");

    public static string Save(byte[] png)
    {
        Clean();
        Directory.CreateDirectory(Root);
        var name = Path.Combine(Root, Trf($"Картинка {DateTime.Now:yyyy-MM-dd HHmmss}"));
        var path = name + ".png";
        for (var i = 2; File.Exists(path); i++)
        {
            path = $"{name} ({i}).png";
        }

        File.WriteAllBytes(path, png);
        return path;
    }

    /// <summary>Вчерашние файлы уже никому не нужны: их содержимое давно прочитано.</summary>
    private static void Clean()
    {
        foreach (var file in Directory.Exists(Root) ? Directory.GetFiles(Root, "*.png") : [])
        {
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < TimeSpan.FromDays(1))
            {
                continue;
            }

            try
            {
                File.Delete(file);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Файл ещё открыт в другой программе: удалится в следующий раз
            }
        }
    }
}
