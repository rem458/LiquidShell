using System.Globalization;
using LiquidShell.Core.Imaging;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Devices;
using LiquidShell.Native.Shell;
using LiquidShell.Native.Windows;
using Vortice.DirectWrite;

namespace LiquidShell.App.Shell;

/// <summary>Общие для интерфейса языковые настройки.</summary>
internal static class Texts
{
    public static CultureInfo Culture => Lang.Culture;
}

/// <summary>Строка меню: слева активная программа, справа состояние компьютера и часы.</summary>
internal sealed class TopBar : GlassPanel
{
    /// <summary>Высота в логических пикселях.</summary>
    public const float Height = 30f;

    private const float TextSize = 13f;
    private const double RevealDelay = 0.35; // меньше — окна прятались бы и от случайного пролёта над углом

    private readonly ShellController _shell;
    private readonly ReservedEdge _edge;
    private readonly MenuPanel _menu;
    private readonly ShellTimer _reveal;
    private readonly List<(string Title, Func<IReadOnlyList<MenuEntry>> Entries, float X)> _menus = [];
    private nint _active;
    private string _appName = Tr("Рабочий стол");
    private string _clock = "";
    private string _layout = "";
    private BatteryState? _battery;
    private bool _hasPlayer;
    private bool _drawsRight;
    private float _freeLeft;
    private Box _tray;

    public TopBar(ShellController shell)
        : base(shell.Host, "LiquidShell.Bar")
    {
        _shell = shell;
        _edge = new ReservedEdge(Window.Input, ScreenEdge.Top);
        _menu = new MenuPanel(Host, shell.Popups);
        shell.Popups.Changed += Invalidate;
        Host.Every(0.5, Tick);
        _reveal = Host.Every(RevealDelay, RevealDesktop);
        _reveal.Enabled = false;
        Window.WatchDrag();
        Place();
    }

    /// <summary>Подложки нет: видны обои, а текст берёт цвет, который на них читается.</summary>
    private bool IsClear => Host.Settings.Shell.Lively.ClearMenuBar && Host.BarTones is not null;

    private BarTone Tone => _drawsRight ? Host.BarTones!.Value.Right : Host.BarTones!.Value.Left;

    protected override bool HasGlass => !IsClear;

    protected override Theme Theme => IsClear ? (Tone.IsLight ? Theme.Light : Theme.Dark) with { Accent = Host.Theme.Accent } : Host.Theme;

    protected override GlassPreset Preset => Host.Settings.TopBar;

    protected override float EntranceScale => 1f;

    protected override float RetreatDistance => -(Height + 2f);

    /// <summary>Занимает верх экрана. Вызывается при запуске, смене монитора и перезапуске проводника.</summary>
    public void Place(bool explorerRestarted = false)
    {
        SetArea(new Box(0f, 0f, Host.ScreenWidth, Height));
        if (explorerRestarted)
        {
            _edge.Forget();
        }

        if (_shell.OwnsDesktop)
        {
            _edge.Reserve(Host.Screen, (int)MathF.Round(Height * Host.Scale));
        }
    }

    /// <summary>Развёрнутые окна действительно начинаются под строкой меню.</summary>
    public unsafe bool HoldsEdge
    {
        get
        {
            var info = new Win32.MonitorInfo { Size = (uint)sizeof(Win32.MonitorInfo) };
            return !Win32.GetMonitorInfo(Win32.MonitorFromPoint(default, 1), ref info)
                || info.WorkArea.Top >= info.Bounds.Top + (int)MathF.Round(Height * Host.Scale);
        }
    }

    /// <summary>Место стрелки фоновых программ на экране, физические пиксели.</summary>
    public NativeRect TrayPlace => new()
    {
        Left = Window.Panel.Left + (int)MathF.Round(_tray.X * Host.Scale), Top = Window.Panel.Top,
        Right = Window.Panel.Left + (int)MathF.Round(_tray.Right * Host.Scale), Bottom = Window.Panel.Bottom,
    };

    /// <summary>Где кончаются меню слева.</summary>
    public float FreeLeft => _freeLeft;

    /// <summary>Окно, к которому относится меню.</summary>
    public nint ActiveWindow => _active;

    /// <summary>Активным стало другое окно.</summary>
    public void SetActive(nint window, string name)
    {
        (_active, _appName) = (window, name);
        _menus.Clear();
        var classic = window == 0 ? 0 : Win32.GetMenu(window);
        var items = classic == 0 ? [] : WindowActions.MenuItems(classic);
        if (items.Count(item => item.Text.Length > 0) >= 2)
        {
            foreach (var item in items.Where(item => item.Text.Length > 0))
            {
                _menus.Add((item.Text, () => ClassicEntries(window, item), 0f));
            }
        }
        else if (window != 0)
        {
            _menus.Add((Tr("Правка"), EditEntries, 0f));
            _menus.Add((Tr("Вид"), ViewEntries, 0f));
        }

        if (window != 0)
        {
            _menus.Add((Tr("Окно"), WindowEntries, 0f));
        }

        Invalidate();
    }

    protected override void Draw(Canvas canvas)
    {
        // Щелчок по пустому месту закрывает открытое меню
        Zone(new Box(0f, 0f, Area.Width, Height), "фон", _shell.Popups.CloseAll);
        if (!IsClear)
        {
            canvas.Fill(new Box(0f, Height - 1f, Area.Width, 1f), 0f, Theme.Separator);
        }
        else
        {
            // Слева и справа обои бывают разные, поэтому и цвет текста у каждой стороны свой
            foreach (var right in (bool[])[true, false])
            {
                _drawsRight = right;
                if (Tone.Scrim is > 0f and var scrim)
                {
                    canvas.Shade(right ? Area.Width : 0f, 0f, Area.Width * 0.36f, Height * 1.15f, Theme.IsDark ? Theme.Black(scrim) : Theme.White(scrim));
                }
            }
        }

        var x = 12f;
        var logo = new Box(x - 4f, 3f, 30f, 24f);
        Highlight(canvas, logo, "система");
        canvas.Drop(logo.CenterX, logo.CenterY, Theme.Text);
        Zone(logo, "система", () => ShowMenu("система", SystemEntries(), logo.X));
        x = logo.Right + 6f;

        x = Title(canvas, _appName, x, "программа", FontWeight.Bold, AppEntries);
        for (var i = 0; i < _menus.Count; i++)
        {
            var (title, entries, _) = _menus[i];
            _menus[i] = (title, entries, x);
            x = Title(canvas, title, x, i, FontWeight.Normal, entries);
        }

        _drawsRight = true;
        DrawStatus(canvas, x);
        _drawsRight = false;
        if (Math.Abs(_freeLeft - x) > 0.5f)
        {
            _freeLeft = x;
            Host.Post(_shell.Island.Refresh); // остров уступает место длинным меню
        }
    }

    private float Title(Canvas canvas, string text, float x, object key, FontWeight weight, Func<IReadOnlyList<MenuEntry>> entries)
    {
        var width = Math.Min(canvas.Measure(text, TextSize, weight), 260f);
        var box = new Box(x, 3f, width + 20f, 24f);
        Highlight(canvas, box, key);
        canvas.Text(text, box.Inset(10f, 0f) with { Width = width + 2f }, TextSize, Theme.Text, weight);
        Zone(box, key, () => ShowMenu(key, entries(), box.X));
        return box.Right;
    }

    /// <param name="left">Где кончаются меню: проигрыватель показывается, только если ему хватает места.</param>
    private void DrawStatus(Canvas canvas, float left)
    {
        // Угол экрана: сюда курсор попадает не целясь, как на стандартной панели задач
        const float corner = 14f;
        var desktop = new Box(Area.Width - corner, 0f, corner, Height);
        if (Equals(Hover, "рабочий стол"))
        {
            canvas.Fill(desktop, 0f, Theme.Hover);
        }

        canvas.Fill(new Box(desktop.X, 7f, 1f, Height - 14f), 0f, Theme.White(Theme.IsDark ? 0.28f : 0.6f));
        Zone(desktop, "рабочий стол", _shell.ToggleDesktop);

        var right = desktop.X - 4f;
        var clock = canvas.Measure(_clock, TextSize) + 20f;
        right = Status("часы", clock, box => canvas.Text(_clock, box, TextSize, Theme.Text, align: Align.Center),
            () => _shell.TogglePopup(_shell.Notifications, "часы"));
        right = Status("пункт", 32f, box => canvas.Glyph(Glyphs.Controls, box, 15f, Theme.Text),
            () => _shell.TogglePopup(_shell.ControlCenter, "пункт"));
        right = Status("поиск", 32f, box => canvas.Glyph(Glyphs.Search, box, 14f, Theme.Text), _shell.ToggleSearch);
        if (_battery is { } battery)
        {
            var text = Lang.Percent(battery.Percent / 100.0);
            var width = canvas.Measure(text, 12f) + 36f;
            right = Status("заряд", width, box =>
            {
                canvas.Text(text, box.Inset(8f, 0f), 12f, Theme.Text);
                canvas.Glyph(BatteryGlyph(battery), new Box(box.Right - 28f, box.Y, 24f, box.Height), 16f, Theme.Text);
            }, () => _shell.Launch("ms-settings:powersleep"));
        }

        right = Status("звук", 32f, box => canvas.Glyph(VolumeGlyph(_shell.Audio), box, 15f, Theme.Text),
            () => _shell.TogglePopup(_shell.ControlCenter, "звук"),
            delta =>
            {
                _shell.ChangeVolume(delta > 0 ? 0.02f : -0.02f);
                if (Host.Settings.Shell.Island.Volume)
                {
                    _shell.Island.ShowVolume();
                }
            });
        right = Status("сеть", 32f, box => canvas.Glyph(NetworkGlyph(_shell.Network), box, 15f, Theme.Text),
            () => _shell.TogglePopup(_shell.ControlCenter, "сеть"));
        right = Status("язык", 34f, box => canvas.Text(_layout, box, 12f, Theme.Text, FontWeight.SemiBold, Align.Center),
            _shell.SwitchLayout);
        if (_shell.IsQuiet)
        {
            var place = right - 30f;
            right = Status("тихо", 30f, box => canvas.Glyph(Glyphs.Moon, box, 13f, Theme.Text), () => ShowMenu("тихо", QuietEntries(), place));
        }

        if (Host.Settings.Shell.MenuBarWeather)
        {
            var model = _shell.WeatherNow;
            var symbol = model.Report is { } report ? Weather.Describe(report.Code, report.IsDay).Symbol : "";
            var text = model.Report is { } now ? Weather.Degrees(now.Temperature) : model.HasCity ? model.IsUnknownCity ? Tr("Город?") : "…" : Tr("Погода…");
            var width = canvas.Measure(text, TextSize) + (symbol.Length > 0 ? 38f : 18f);
            var middle = right - (width / 2f);
            right = Status("погода", width, box =>
            {
                canvas.Text(symbol, new Box(box.X + 7f, box.Y, 22f, box.Height), 13f, Theme.Text);
                canvas.Text(text, new Box(box.Right - 9f - canvas.Measure(text, TextSize), box.Y, box.Width, box.Height), TextSize, model.Report is null ? Theme.Secondary : Theme.Text);
            }, () =>
            {
                if (model.HasCity && !model.IsUnknownCity)
                {
                    _shell.WeatherPanel.Place(middle);
                    _shell.TogglePopup(_shell.WeatherPanel, "погода");
                }
                else
                {
                    _shell.OpenSettings(); // города ещё нет: ввести его можно только там
                }
            });
        }

        if (_shell.Recording is { IsOn: true } && !Host.Settings.Shell.Island.Enabled)
        {
            var time = _shell.Recording.Time;
            right = Status("запись", canvas.Measure(new string('0', time.Length), TextSize, FontWeight.SemiBold) + 34f, box =>
            {
                var red = Theme.Rgb(Theme.IsDark ? 0xFF453A : 0xD70015);
                canvas.Glyph(Glyphs.Stop, new Box(box.X + 7f, box.Y, 18f, box.Height), 12f, red);
                canvas.Text(time, new Box(box.X + 29f, box.Y, box.Width - 29f, box.Height), TextSize, red, FontWeight.SemiBold);
            }, _shell.Recording.Stop);
        }

        if (_shell.Timers.Any && !_shell.Island.TakesTimer)
        {
            var text = _shell.Timers.Label;
            var width = canvas.Measure(new string('0', text.Length), TextSize, FontWeight.SemiBold) + 34f;
            var place = right - width;
            right = Status("таймер", width, box =>
            {
                var color = Theme.Rgb(Theme.IsDark ? 0xFF9F0A : 0xB23C00);
                canvas.Glyph(Glyphs.Timer, new Box(box.X + 7f, box.Y, 18f, box.Height), 13f, color);
                canvas.Text(text, new Box(box.X + 29f, box.Y, box.Width - 29f, box.Height), TextSize, color, FontWeight.SemiBold);
            }, () => ShowMenu("таймер", _shell.Timers.Entries(), place));
        }

        var tray = right - 14f;
        right = Status("трей", 28f, box => canvas.Glyph(_shell.Tray is null ? Glyphs.Tray : Glyphs.ChevronDown, box, 10f, Theme.Secondary),
            () => _shell.ToggleTray(tray), secondary: _shell.ToggleTaskbar);
        if (_tray != new Box(right, 0f, 28f, Height))
        {
            _tray = new Box(right, 0f, 28f, Height);
            _shell.TrayPanel.ShowPlace();
        }

        _hasPlayer = ShowsPlayer;
        if (_hasPlayer && _shell.Media.Track is { } track)
        {
            const float cover = 18f;
            var width = Math.Min(canvas.Measure(track.Title, 12.5f), 170f) + cover + 24f;
            if (right - width > left + 24f)
            {
                right = Status("плеер", width, box =>
                {
                    PlayerView.DrawCover(canvas, Theme, _shell.Media.Cover, new Box(box.X + 7f, box.CenterY - (cover / 2f), cover, cover), 4.5f);
                    canvas.Text(
                        track.Title, new Box(box.X + cover + 14f, box.Y, box.Width - cover - 20f, box.Height), 12.5f,
                        track.IsPlaying ? Theme.Text : Theme.Secondary);
                }, () => TogglePlayer(right + (width / 2f)));
            }
        }

        float Status(string key, float width, Action<Box> draw, Action click, Action<int>? wheel = null, Action? secondary = null)
        {
            var box = new Box(right - width, 3f, width, 24f);
            Highlight(canvas, box, key);
            draw(box);
            Zone(box, key, click, secondary, wheel: wheel);
            return box.X;
        }
    }

    private bool ShowsPlayer => _shell.Media.IsVisible && Host.Settings.Shell.MenuBarPlayer && !_shell.Island.TakesMusic;

    private void TogglePlayer(float center)
    {
        _shell.Player.Place(center);
        _shell.TogglePopup(_shell.Player, "плеер");
    }

    /// <summary>Файл, который несут к середине верхнего края, ждёт полка острова.</summary>
    protected override void OnHover(float x, float y, bool inside)
    {
        const float reach = 190f;
        if (inside && Window.IsFileOver && Math.Abs(x - (Area.Width / 2f)) < reach)
        {
            _shell.Island.Offer();
        }
    }

    private void Highlight(Canvas canvas, Box box, object key)
    {
        if (Equals(_shell.Popups.Source, key))
        {
            canvas.Fill(box, 6f, Theme.ControlStrong);
        }
        else if (Equals(Hover, key))
        {
            canvas.Fill(box, 6f, Theme.Hover);
        }
    }

    private void RevealDesktop()
    {
        _reveal.Enabled = false;
        _shell.ToggleDesktop();
    }

    protected override void OnHoverChanged(object? key)
    {
        if (Window.IsDragOver)
        {
            // С файлом в руке щёлкнуть нельзя, поэтому кнопка срабатывает, когда над ней задержались.
            // Если отвести файл и навести снова, окна вернутся
            _reveal.Enabled = false;
            if (Equals(key, "рабочий стол"))
            {
                _reveal.Restart();
            }

            return;
        }

        // Пока одно меню открыто, остальные открываются наведением, как в macOS
        if (!_menu.IsOpen || key is null || Equals(_shell.Popups.Source, key))
        {
            return;
        }

        switch (key)
        {
            case "система":
                ShowMenu(key, SystemEntries(), 8f);
                break;
            case "программа":
                ShowMenu(key, AppEntries(), 44f);
                break;
            case int index when index < _menus.Count:
                ShowMenu(index, _menus[index].Entries(), _menus[index].X);
                break;
        }
    }

    private void ShowMenu(object key, IReadOnlyList<MenuEntry> entries, float x)
    {
        if (Equals(_shell.Popups.Source, key))
        {
            _shell.Popups.CloseAll();
        }
        else
        {
            _menu.Show(entries, x, Height + 3f, above: false, key);
        }
    }

    /// <summary>Обновляет часы, раскладку и заряд.</summary>
    internal void Tick()
    {
        var now = DateTime.Now;
        var format = Host.Settings.Shell.ClockSeconds ? "ddd d MMM  HH:mm:ss" : "ddd d MMM  HH:mm";
        var clock = Lang.Format(now, format).Replace(".", "", StringComparison.Ordinal);
        clock = char.ToUpper(clock[0], Texts.Culture) + clock[1..];
        var thread = Win32.GetWindowThreadProcessId(Win32.GetForegroundWindow(), out _);
        var language = (int)Win32.GetKeyboardLayout(thread) & 0xFFFF;
        var layout = language == 0 ? _layout : LayoutName(language);
        var battery = PowerService.GetBattery();
        _shell.ReadQuiet();
        if (clock != _clock || layout != _layout || battery != _battery || _hasPlayer != ShowsPlayer)
        {
            (_clock, _layout, _battery) = (clock, layout, battery);
            Invalidate();
        }
    }

    internal static string LayoutName(int language)
    {
        try
        {
            return CultureInfo.GetCultureInfo(language).TwoLetterISOLanguageName switch
            {
                "ru" when Lang.IsRussian => "РУ",
                var name => name.ToUpperInvariant(),
            };
        }
        catch (CultureNotFoundException)
        {
            return "??";
        }
    }

    public static string VolumeGlyph(AudioState audio) =>
        !audio.Available || audio.Muted || audio.Volume <= 0f ? Glyphs.VolumeMuted
        : audio.Volume < 0.34f ? Glyphs.VolumeLow
        : audio.Volume < 0.67f ? Glyphs.VolumeMedium
        : Glyphs.VolumeHigh;

    private static string BatteryGlyph(BatteryState battery)
    {
        // Знаки заряда идут в шрифте подряд: от пустой батареи к почти полной
        var level = Math.Clamp(battery.Percent / 10, 0, 10);
        return battery.IsCharging
            ? level >= 9 ? "\uE83E" : ((char)(0xE85A + level)).ToString()
            : level == 10 ? "\uE83F" : ((char)(0xE850 + level)).ToString();
    }

    public static string NetworkGlyph(NetworkState network) => network.Kind switch
    {
        NetworkKind.None => Glyphs.Offline,
        NetworkKind.Ethernet => Glyphs.Ethernet,
        _ => Glyphs.Wifi,
    };

    private IReadOnlyList<MenuEntry> SystemEntries()
    {
        _shell.SystemMenu.Recent.Refresh();
        return
        [
            new(Tr("Об этом компьютере"), _shell.About.Show),
            MenuEntry.Separator,
            new(Tr("Настройки LiquidShell…"), _shell.OpenSettings),
            new(Tr("Параметры Windows…"), () => _shell.Launch("ms-settings:")),
            MenuEntry.Separator,
            new(Tr("Диспетчер задач"), () => _shell.Launch("taskmgr.exe")) { Shortcut = "Ctrl+Shift+Esc" },
            new(Tr("Завершить принудительно")) { Children = _shell.SystemMenu.QuitEntries },
            new(Tr("Проводник"), () => _shell.Launch("explorer.exe")),
            new(Tr("Недавние файлы")) { Children = _shell.SystemMenu.RecentEntries },
            MenuEntry.Separator,
            new(_shell.Recording.IsOn ? Tr("Закончить запись") : Tr("Записать экран"), _shell.Recording.Toggle) { Shortcut = Host.Settings.Shell.Lively.RecordKey ? "Win+Shift+R" : "" },
            new(Tr("Пипетка"), _shell.PickColor) { Shortcut = Host.Settings.Shell.ColorPicker ? "Win+Shift+C" : "" },
            new(Tr("Заметки"), _shell.Notes.Open) { Shortcut = Host.Settings.Shell.Lively.NotesKey ? "Win+Shift+N" : "" },
            new(Tr("Наборы окон")) { Children = _shell.WindowSets.Entries },
            .. HolidayEntries(),
            MenuEntry.Separator,
            new(Tr("Показать заставку"), _shell.ClockScreen.Open),
            new(Tr("Заблокировать экран"), ShellController.LockScreen) { Shortcut = "Win+L" },
            new(Tr("Выключение")) { Children = _shell.PowerEntries },
            MenuEntry.Separator,
            new(Tr("Вернуть обычный вид Windows и выйти"), _shell.Quit) { Shortcut = "Ctrl+Alt+Shift+R" },
        ];
    }

    /// <summary>Кнопка оформления нужна в праздники или пока оно включено.</summary>
    private MenuEntry[] HolidayEntries() => _shell.Festive.IsOn || Core.Festive.Holidays.IsSeason(DateTime.Now)
        ? [new(Tr("Новогоднее оформление"), _shell.Festive.Toggle) { Checked = _shell.Festive.IsOn }]
        : [];

    private IReadOnlyList<MenuEntry> QuietEntries() =>
    [
        new(Tr("Не беспокоить"), () => _shell.SetQuiet(false)) { Checked = true },
        _shell.Focus.Entry(),
        MenuEntry.Separator,
        new(Tr("Расписание…"), _shell.OpenSettings),
        new(Tr("Параметры Windows…"), () => _shell.Launch("ms-settings:notifications")),
    ];

    private IReadOnlyList<MenuEntry> AppEntries()
    {
        var window = _active;
        if (window == 0)
        {
            return [new(Tr("Проводник"), () => _shell.Launch("explorer.exe"))];
        }

        var app = _shell.Apps.Running.FirstOrDefault(item => item.Windows.Any(open => open.Handle == window));
        return
        [
            new(Tr("Новое окно"), app is null ? null : () => _shell.Launch(app.App)),
            MenuEntry.Separator,
            new(Trf($"Скрыть «{_appName}»"), () => app?.Windows.ToList().ForEach(open => _shell.MinimizeWindow(open.Handle))),
            new(Tr("Скрыть остальные"), () => _shell.MinimizeOthers(app)),
            MenuEntry.Separator,
            new(Trf($"Завершить «{_appName}»"), () => app?.Windows.ToList().ForEach(open => _shell.CloseWindow(open.Handle))),
        ];
    }

    private IReadOnlyList<MenuEntry> EditEntries() =>
    [
        Keys(Tr("Отменить"), "Ctrl+Z", Keyboard.Control, (byte)'Z'),
        Keys(Tr("Повторить"), "Ctrl+Y", Keyboard.Control, (byte)'Y'),
        MenuEntry.Separator,
        Keys(Tr("Вырезать"), "Ctrl+X", Keyboard.Control, (byte)'X'),
        Keys(Tr("Копировать"), "Ctrl+C", Keyboard.Control, (byte)'C'),
        Keys(Tr("Вставить"), "Ctrl+V", Keyboard.Control, (byte)'V'),
        Keys(Tr("Выбрать всё"), "Ctrl+A", Keyboard.Control, (byte)'A'),
        MenuEntry.Separator,
        Keys(Tr("Найти"), "Ctrl+F", Keyboard.Control, (byte)'F'),
        Keys(Tr("Эмодзи и символы"), "Win+.", Keyboard.Windows, 0xBE),
    ];

    private IReadOnlyList<MenuEntry> ViewEntries() =>
    [
        Keys(Tr("Крупнее"), "Ctrl++", Keyboard.Control, 0xBB),
        Keys(Tr("Мельче"), "Ctrl+−", Keyboard.Control, 0xBD),
        Keys(Tr("Обычный размер"), "Ctrl+0", Keyboard.Control, (byte)'0'),
        MenuEntry.Separator,
        Keys(Tr("Во весь экран"), "F11", 0x7A),
    ];

    private IReadOnlyList<MenuEntry> WindowEntries()
    {
        var window = _active;
        List<MenuEntry> entries =
        [
            new(Tr("Свернуть"), () => _shell.MinimizeWindow(window)),
            new(Win32.IsZoomed(window) ? Tr("Вернуть размер") : Tr("Развернуть"), () => WindowActions.ToggleMaximize(window)),
            new(Tr("Расположить")) { Children = () => PlaceEntries(window) },
            MenuEntry.Separator,
            new(Tr("Все окна"), _shell.ToggleOverview) { Shortcut = Host.Settings.Shell.Overview ? "Win+Tab" : "" },
            new(Tr("Закрыть окно"), () => _shell.CloseWindow(window)) { Shortcut = "Alt+F4" },
        ];
        var app = _shell.Apps.Running.FirstOrDefault(item => item.Windows.Any(open => open.Handle == window));
        if (app is { Windows.Count: > 1 })
        {
            entries.Add(MenuEntry.Separator);
            entries.AddRange(app.Windows.Take(12).Select(open =>
                new MenuEntry(open.Title, () => _shell.ActivateWindow(open.Handle)) { Checked = open.Handle == window }));
        }

        return entries;
    }

    private IReadOnlyList<MenuEntry> PlaceEntries(nint window)
    {
        return
        [
            Zone(Tr("Левая половина"), SnapZone.LeftHalf), Zone(Tr("Правая половина"), SnapZone.RightHalf), MenuEntry.Separator,
            Zone(Tr("Левая верхняя четверть"), SnapZone.TopLeft), Zone(Tr("Правая верхняя четверть"), SnapZone.TopRight),
            Zone(Tr("Левая нижняя четверть"), SnapZone.BottomLeft), Zone(Tr("Правая нижняя четверть"), SnapZone.BottomRight), MenuEntry.Separator,
            Zone(Tr("Левая треть"), SnapZone.LeftThird), Zone(Tr("Средняя треть"), SnapZone.CenterThird), Zone(Tr("Правая треть"), SnapZone.RightThird),
        ];

        MenuEntry Zone(string text, SnapZone zone) => new(text, () => _shell.Snap.Snap(window, zone));
    }

    /// <summary>Пункт, который нажимает сочетание клавиш в активной программе.</summary>
    private MenuEntry Keys(string text, string shortcut, params byte[] keys)
    {
        var window = _active;
        return new MenuEntry(text, () =>
        {
            if (Win32.GetForegroundWindow() != window)
            {
                WindowActions.Activate(window);
            }

            Keyboard.Press(keys);
        })
        {
            Shortcut = shortcut,
        };
    }

    private static List<MenuEntry> ClassicEntries(nint window, ClassicMenuItem parent)
    {
        if (parent.Submenu == 0)
        {
            return [new MenuEntry(parent.Text, () => WindowActions.RunMenuCommand(window, parent.Command))];
        }

        WindowActions.PrepareMenu(window, parent.Submenu, parent.Position);
        return [.. WindowActions.MenuItems(parent.Submenu).Select(item => item switch
        {
            { Separator: true } => MenuEntry.Separator,
            { Submenu: not 0 } => new MenuEntry(item.Text) { Children = () => ClassicEntries(window, item) },
            _ => new MenuEntry(item.Text, item.Enabled ? () => WindowActions.RunMenuCommand(window, item.Command) : null)
            {
                Shortcut = item.Shortcut, Checked = item.Checked,
            },
        })];
    }

    public override void Dispose()
    {
        _edge.Dispose();
        base.Dispose();
    }
}
