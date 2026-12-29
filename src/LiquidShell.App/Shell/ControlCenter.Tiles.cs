using LiquidShell.Core.Animation;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Devices;
using LiquidShell.Native.Shell;
using Vortice.DirectWrite;

namespace LiquidShell.App.Shell;

/// <summary>Плитки Пункта управления: раскладка, содержимое и перестановка.</summary>
internal sealed partial class ControlCenter
{
    private const float DoneHeight = 40f;
    private const float ChipHeight = 32f;

    private readonly Dictionary<ControlTile, (Spring X, Spring Y)> _moves = [];
    private IReadOnlyList<(ControlTile Tile, bool Shown)> _order = [];
    private string? _orderText; // настройка, из которой прочитан порядок
    private List<(ControlTile Tile, Box Box)> _places = [];
    private (ControlTile Tile, float X, float Y)? _lifted; // плитка и то, где её держат
    private ControlTile? _over;
    private bool _editing;

    /// <summary>Плитки можно двигать и убирать.</summary>
    internal bool IsEditing => _editing;

    internal IReadOnlyList<ControlTile> VisibleTiles => [.. _places.Select(place => place.Tile)];

    private List<ControlTile> Hidden => [.. _order.Where(item => !item.Shown).Select(item => item.Tile)];

    private bool Exists(ControlTile tile) => tile switch
    {
        ControlTile.Media => _media is not null,
        ControlTile.Display => _brightness is not null,
        ControlTile.Devices => _devices.Count > 0,
        _ => true,
    };

    private float HeightOf(ControlTile tile) => tile switch
    {
        ControlTile.Media => MediaHeight,
        ControlTile.Display => LevelHeight + 8f,
        ControlTile.Sound => LevelHeight + 14f + RowHeight + OutputsHeight + RowHeight + MixerHeight + 6f,
        ControlTile.Devices => 34f + (_devices.Count * DeviceHeight),
        ControlTile.Load => LoadHeight,
        _ => TileHeight,
    };

    /// <summary>Расставляет плитки слева направо; плитка, которой не хватило места, начинает новую строку.</summary>
    private void Place()
    {
        // Своё изменение доходит до настроек не сразу: до тех пор остаётся новый порядок, а не прежний
        if (!_editing && Host.Settings.Shell.Look.ControlTiles is var text && text != _orderText)
        {
            _orderText = text;
            _order = ControlTiles.Parse(text);
        }

        var unit = (PanelWidth + Gap) / ControlTiles.Columns;
        var (column, y, row) = (0, 0f, 0f);
        _places = [];
        foreach (var tile in _order.Where(item => item.Shown && Exists(item.Tile)).Select(item => item.Tile))
        {
            var columns = ControlTiles.WidthOf(tile);
            if (column + columns > ControlTiles.Columns)
            {
                (column, y, row) = (0, y + row + Gap, 0f);
            }

            var height = HeightOf(tile);
            _places.Add((tile, new Box(column * unit, y, (columns * unit) - Gap, height)));
            (column, row) = (column + columns, Math.Max(row, height));
        }

        var bottom = y + row;
        if (_editing)
        {
            bottom += Gap + DoneHeight + (Hidden.Count > 0 ? Gap + HiddenHeight : 0f);
            MovePlaces();
        }

        SetArea(new Box(Host.ScreenWidth - PanelWidth - 12f, TopBar.Height + 10f, PanelWidth, bottom));
    }

    /// <summary>Пока плитки двигают, они переезжают плавно, а взятая следует за курсором.</summary>
    private void MovePlaces()
    {
        for (var i = 0; i < _places.Count; i++)
        {
            var (tile, box) = _places[i];
            if (!_moves.TryGetValue(tile, out var move))
            {
                _moves[tile] = move = (new Spring(box.X, 0.3, 0.86), new Spring(box.Y, 0.3, 0.86));
            }

            (move.X.Target, move.Y.Target) = (box.X, box.Y);
            _places[i] = (tile, box with { X = (float)move.X.Value, Y = (float)move.Y.Value });
        }
    }

    protected override bool Step(double seconds)
    {
        if (!_editing)
        {
            return false;
        }

        var moving = false;
        foreach (var (tile, (x, y)) in _moves)
        {
            if (_lifted?.Tile != tile && (!x.IsSettled || !y.IsSettled))
            {
                x.Advance(seconds, 0.1);
                y.Advance(seconds, 0.1);
                moving = true;
            }
        }

        if (moving)
        {
            Place();
        }

        return moving;
    }

    protected override void Draw(Canvas canvas)
    {
        // Взятая плитка лежит поверх остальных
        foreach (var (tile, box) in _places.OrderBy(place => place.Tile == _lifted?.Tile))
        {
            DrawTile(canvas, tile, box);
            if (_editing)
            {
                DrawHandle(canvas, tile, box);
            }
        }

        if (_editing)
        {
            DrawEditor(canvas);
        }
    }

    private void DrawTile(Canvas canvas, ControlTile tile, Box box)
    {
        switch (tile)
        {
            case ControlTile.Network:
                var network = _shell.Network;
                var isWired = network.Kind == NetworkKind.Ethernet || !_wifi.Exists;
                DrawSwitch(
                    canvas, box, isWired ? Tr("Сеть") : "Wi-Fi", network.Kind == NetworkKind.None && _wifi is { Exists: true, IsOn: false } ? Tr("Выключен") : network.Name,
                    TopBar.NetworkGlyph(network), isWired ? network.Kind != NetworkKind.None : _wifi.IsOn,
                    isWired ? null : () => SetRadio(bluetooth: false, !_wifi.IsOn), "ms-settings:network");
                break;

            case ControlTile.Bluetooth:
                DrawSwitch(
                    canvas, box, "Bluetooth", !_bluetooth.Exists ? Tr("Нет модуля") : _bluetooth.IsOn ? Tr("Включён") : Tr("Выключен"), Glyphs.Bluetooth, _bluetooth.IsOn,
                    _bluetooth.Exists ? () => SetRadio(bluetooth: true, !_bluetooth.IsOn) : null, "ms-settings:bluetooth");
                break;

            case ControlTile.Theme:
                DrawSwitch(canvas, box, Tr("Тёмная тема"), _dark ? Tr("Включена") : Tr("Выключена"), Glyphs.Moon, _dark, () =>
                {
                    _dark = !_dark;
                    var dark = _dark;
                    Host.Background(() => AppearanceService.SetDark(dark));
                }, "ms-settings:personalization-colors", whole: true);
                break;

            case ControlTile.Quiet:
                DrawSwitch(
                    canvas, box, Tr("Не беспокоить"), _shell.IsQuiet ? Tr("Включено") : Tr("Выключено"), Glyphs.Focus, _shell.IsQuiet,
                    () => _shell.SetQuiet(!_shell.IsQuiet), "ms-settings:notifications", whole: true);
                break;

            case ControlTile.Media when _media is { } media:
                DrawMedia(canvas, media, box);
                break;

            case ControlTile.Display:
                DrawDisplay(canvas, box);
                break;

            case ControlTile.Sound:
                DrawSound(canvas, box);
                break;

            case ControlTile.Devices:
                DrawDevices(canvas, box);
                break;

            case ControlTile.Load:
                DrawLoad(canvas, box);
                break;

            case ControlTile.Shot:
                DrawButton(canvas, box, Glyphs.Camera, Tr("Снимок"), () => Leave(() => Keyboard.Press(Keyboard.Windows, Keyboard.Shift, (byte)'S')));
                break;

            case ControlTile.Lock:
                DrawButton(canvas, box, Glyphs.Lock, Tr("Блокировка"), () => Leave(ShellController.LockScreen));
                break;

            case ControlTile.Power:
                // Панель остаётся: второй щелчок, уже в меню, служит подтверждением
                DrawButton(canvas, box, Glyphs.Power, Tr(PowerButton), () => ShowMenu(_shell.PowerEntries(), box));
                break;

            case ControlTile.More:
                DrawButton(canvas, box, Glyphs.More, Tr(MoreButton), () => ShowMenu(MoreEntries(), box));
                break;
        }

        void Leave(Action action)
        {
            _shell.Popups.CloseAll();
            action();
        }

        void ShowMenu(IReadOnlyList<MenuEntry> entries, Box from) =>
            PowerMenu.ToggleOver(entries, Area.X + from.X, Area.Y + from.Y - 6f, above: true);
    }

    private void Header(Canvas canvas, Box card, string text) =>
        canvas.Text(text, new Box(card.X + Inner, card.Y + 8f, card.Width - (2 * Inner), 18f), 12f, Theme.Text, FontWeight.SemiBold);

    /// <param name="whole">
    /// У сети и Bluetooth кружок переключает, а подпись ведёт к выбору сети или устройства.
    /// Где выбирать нечего, переключает вся плитка, а параметры Windows открывает правая кнопка.
    /// </param>
    private void DrawSwitch(Canvas canvas, Box tile, string title, string state, string glyph, bool on, Action? toggle, string settings, bool whole = false)
    {
        var key = title + "…";
        if (!_editing && (Equals(Hover, key) || (whole && Equals(Hover, title))))
        {
            canvas.Fill(tile, CardRadius, Theme.Hover);
        }

        var icon = Box.Centered(tile.X + Inner + 16f, tile.CenterY, 32f, 32f);
        canvas.Circle(icon.CenterX, icon.CenterY, 16f, on ? Theme.Accent : Theme.ControlStrong);
        canvas.Glyph(glyph, icon, 14f, on ? Theme.OnAccent : Theme.Text);
        var x = icon.Right + 9f;
        canvas.Text(title, new Box(x, tile.Y + 12f, tile.Right - x - 6f, 18f), 12.5f, Theme.Text, FontWeight.SemiBold);
        canvas.Text(state, new Box(x, tile.Y + 29f, tile.Right - x - 6f, 16f), 11.5f, Theme.Secondary);
        Zone(tile, key, whole ? toggle : () => OpenSettings(settings), secondary: () => OpenSettings(settings));
        if (toggle is not null)
        {
            Zone(icon.Inset(-6f, -6f), title, toggle);
        }
    }

    /// <summary>Действия на каждый день — плитками, остальные — в меню «Ещё»: четыре подписи читаются с одного взгляда, восемь — нет.</summary>
    private void DrawButton(Canvas canvas, Box box, string glyph, string text, Action click)
    {
        if (!_editing && Equals(Hover, text))
        {
            canvas.Fill(box, CardRadius, Theme.Hover);
        }

        canvas.Glyph(glyph, box with { Height = 38f }, 17f, Theme.Text);
        canvas.Text(text, new Box(box.X, box.Y + 35f, box.Width, 16f), 11f, Theme.Text, align: Align.Center);
        Zone(box, text, click);
    }

    /// <summary>Начинает перестановку плиток.</summary>
    internal void Edit()
    {
        (_showOutputs, _showMixer) = (false, false);
        Place();
        _editing = true;
        _moves.Clear();
        Refresh();
    }

    private void EndEditing()
    {
        _editing = false;
        _lifted = null;
        _over = null;
        _moves.Clear();
    }

    private void Save(IReadOnlyList<(ControlTile Tile, bool Shown)> order)
    {
        _order = order;
        var text = ControlTiles.Format(order);
        _shell.Update(settings => settings with { Shell = settings.Shell with { Look = settings.Shell.Look with { ControlTiles = text } } });
        Refresh();
    }

    /// <summary>Поверх плитки: перенос вместо обычных действий и кнопка «убрать».</summary>
    private void DrawHandle(Canvas canvas, ControlTile tile, Box box)
    {
        canvas.Stroke(box.Inset(0.5f, 0.5f), CardRadius, _lifted?.Tile == tile ? Theme.Accent : Theme.Separator);
        Zone(box, tile, drag: (x, y) => Drag(tile, x, y), wheel: _ => { }, released: Drop);
        if (ControlTiles.CanHide(tile) && _lifted is null)
        {
            var button = Box.Centered(box.X + 7f, box.Y + 7f, 18f, 18f);
            canvas.Circle(button.CenterX, button.CenterY, 9f, Theme.Rgb(Theme.IsDark ? 0x636366 : 0x8E8E93));
            canvas.Fill(Box.Centered(button.CenterX, button.CenterY, 8f, 1.8f), 0.9f, Theme.White(1f));
            Zone(button.Inset(-3f, -3f), $"убрать {tile}", () => SetShown(tile, false));
        }
    }

    private void SetShown(ControlTile tile, bool shown)
    {
        _moves.Remove(tile);
        Save([.. _order.Select(item => item.Tile == tile ? (tile, shown) : item)]);
    }

    private void Drag(ControlTile tile, float x, float y)
    {
        var place = _places.Find(item => item.Tile == tile).Box;
        if (_lifted is not { } lifted)
        {
            _lifted = lifted = (tile, x - place.X, y - place.Y);
            _over = tile;
        }

        var (moveX, moveY) = _moves[tile];
        moveX.Snap(x - lifted.X);
        moveY.Snap(y - lifted.Y);

        // Меняемся местами, когда курсор пришёл на другую плитку. Пока он на той же, порядок не трогаем:
        // иначе плитки разной ширины перескакивали бы туда и обратно
        ControlTile? over = _places.FindIndex(item => item.Tile != tile && item.Box.Contains(x, y)) is var index and >= 0 ? _places[index].Tile : null;
        if (over is { } other && other != _over)
        {
            _order = ControlTiles.Move(_order, tile, other);
        }

        _over = over;
        Refresh();
    }

    private void Drop()
    {
        if (_lifted is not null)
        {
            _lifted = null;
            _over = null;
            Save(_order);
        }
    }

    private float HiddenHeight => 32f + (MathF.Ceiling(Hidden.Count / 2f) * (ChipHeight + 6f)) + 4f;

    private Box DoneTile => new(0f, Area.Height - DoneHeight, PanelWidth, DoneHeight);

    private Box HiddenTile => new(0f, Area.Height - DoneHeight - Gap - HiddenHeight, PanelWidth, HiddenHeight);

    private IEnumerable<Box> EditorTiles() => !_editing ? [] : Hidden.Count > 0 ? [HiddenTile, DoneTile] : [DoneTile];

    /// <summary>Внизу лежат убранные плитки и кнопки, которые заканчивают перестановку.</summary>
    private void DrawEditor(Canvas canvas)
    {
        var hidden = Hidden;
        if (hidden.Count > 0)
        {
            var tile = HiddenTile;
            Header(canvas, tile, Tr("Можно вернуть"));
            var width = (tile.Width - (2 * Inner) - 6f) / 2f;
            for (var i = 0; i < hidden.Count; i++)
            {
                var item = hidden[i];
                var chip = new Box(tile.X + Inner + (i % 2 * (width + 6f)), tile.Y + 32f + (i / 2 * (ChipHeight + 6f)), width, ChipHeight);
                canvas.Fill(chip, 10f, Equals(Hover, $"вернуть {item}") ? Theme.ControlStrong : Theme.Control);
                canvas.Circle(chip.X + 16f, chip.CenterY, 8f, Theme.Rgb(0x30D158));
                canvas.Fill(Box.Centered(chip.X + 16f, chip.CenterY, 8f, 1.8f), 0.9f, Theme.White(1f));
                canvas.Fill(Box.Centered(chip.X + 16f, chip.CenterY, 1.8f, 8f), 0.9f, Theme.White(1f));
                canvas.Text(NameOf(item), new Box(chip.X + 31f, chip.Y, chip.Width - 36f, chip.Height), 12f, Theme.Text);
                Zone(chip, $"вернуть {item}", () => SetShown(item, true));
            }
        }

        var bar = DoneTile;
        var half = bar.Width / 2f;
        Button("как было", Tr("Вернуть как было"), bar with { Width = half }, Theme.Text, () =>
        {
            _moves.Clear();
            Save(ControlTiles.Parse(""));
        });
        canvas.Fill(new Box(bar.CenterX - 0.5f, bar.Y + 10f, 1f, bar.Height - 20f), 0f, Theme.Separator);
        Button("готово", Tr("Готово"), bar with { X = bar.X + half, Width = half }, Theme.Accent, () =>
        {
            EndEditing();
            Refresh();
        });

        void Button(string key, string text, Box box, Vortice.Mathematics.Color4 color, Action click)
        {
            Highlight(canvas, box.Inset(4f, 4f), key, CardRadius - 4f);
            canvas.Text(text, box, 12.5f, color, FontWeight.SemiBold, Align.Center);
            Zone(box, key, click);
        }
    }

    private static string NameOf(ControlTile tile) => tile switch
    {
        ControlTile.Network => Tr("Сеть"),
        ControlTile.Bluetooth => "Bluetooth",
        ControlTile.Theme => Tr("Тёмная тема"),
        ControlTile.Quiet => Tr("Не беспокоить"),
        ControlTile.Media => Tr("Проигрыватель"),
        ControlTile.Display => Tr("Дисплей"),
        ControlTile.Sound => Tr("Звук"),
        ControlTile.Devices => Tr("Заряд устройств"),
        ControlTile.Load => Tr("Нагрузка"),
        ControlTile.Shot => Tr("Снимок"),
        ControlTile.Lock => Tr("Блокировка"),
        ControlTile.Power => Tr(PowerButton),
        _ => Tr(MoreButton),
    };
}
