using System.Diagnostics;
using System.IO;
using LiquidShell.Core.Agenda;
using LiquidShell.Core.Festive;
using LiquidShell.Core.Notes;
using LiquidShell.Core.WindowSets;
using LiquidShell.Core.Search;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Devices;
using LiquidShell.Native.Shell;
using Vortice.DirectWrite;

namespace LiquidShell.App.Shell;

/// <summary>Поиск в духе Spotlight: программы, файлы, параметры Windows, вычисления, таймеры и интернет.</summary>
internal sealed class SearchPanel : GlassPanel
{
    private const float PanelWidth = 640f;
    private const float FieldHeight = 56f;
    private const float RowHeight = 44f;
    private const float IconSize = 30f;
    private const int MaxFiles = 6;
    private const int Up = 0x26;
    private const int Down = 0x28;
    private const int Enter = 0x0D;
    private const int Escape = 0x1B;

    private static readonly (string Name, string Page)[] SystemPages =
    [
        (Tr("Дисплей"), "ms-settings:display"), (Tr("Звук"), "ms-settings:sound"), (Tr("Сеть и интернет"), "ms-settings:network"),
        (Tr("Bluetooth и устройства"), "ms-settings:bluetooth"), (Tr("Обои"), "ms-settings:personalization-background"),
        (Tr("Цвета и тема"), "ms-settings:personalization-colors"), (Tr("Установленные приложения"), "ms-settings:appsfeatures"),
        (Tr("Приложения по умолчанию"), "ms-settings:defaultapps"), (Tr("Автозагрузка"), "ms-settings:startupapps"),
        (Tr("Уведомления"), "ms-settings:notifications"), (Tr("Питание"), "ms-settings:powersleep"), (Tr("Память устройства"), "ms-settings:storagesense"),
        (Tr("Дата и время"), "ms-settings:dateandtime"), (Tr("Язык и раскладки"), "ms-settings:regionlanguage"),
        (Tr("Учётная запись"), "ms-settings:yourinfo"), (Tr("Центр обновления Windows"), "ms-settings:windowsupdate"),
        (Tr("О компьютере"), "ms-settings:about"), (Tr("Мышь"), "ms-settings:mousetouchpad"), (Tr("Принтеры"), "ms-settings:printers"),
    ];

    private readonly ShellController _shell;
    private readonly TextInput _input;
    private readonly MenuPanel _menu;
    private readonly (string Name, string Glyph, Action Run)[] _commands;
    private readonly (string Name, PowerAction Action)[] _power =
    [
        (Tr("Выключить"), PowerAction.ShutDown), (Tr("Перезагрузить"), PowerAction.Restart), (Tr("Сон"), PowerAction.Sleep), (Tr("Выйти из учётной записи"), PowerAction.SignOut),
    ];

    private readonly ShellTimer _delay;
    private readonly Dictionary<string, Pixels?> _icons = [];
    private IReadOnlyList<FoundFile> _files = [];
    private IReadOnlyList<Result> _results = [];
    private int _selected;
    private int _version;
    private bool _moved;

    public SearchPanel(ShellController shell)
        : base(shell.Host, "LiquidShell.Search", activatable: true)
    {
        _shell = shell;
        _input = new TextInput(Search);
        _menu = new MenuPanel(Host, shell.Popups);
        _commands =
        [
            (Tr("Заблокировать экран"), Glyphs.Lock, ShellController.LockScreen), (Tr("Не беспокоить"), Glyphs.Moon, () => shell.SetQuiet(!shell.IsQuiet)),
            (Tr("Тёмная тема"), Glyphs.Moon, () => SetDark(true)), (Tr("Светлая тема"), Glyphs.Brightness, () => SetDark(false)),
            (Tr("Записать экран"), Glyphs.Record, shell.Recording.Toggle), (Tr("Пипетка"), Glyphs.Pipette, shell.PickColor), (Tr("Буфер обмена"), Glyphs.Clipboard, shell.ToggleClipboard),
            (Tr("Показать рабочий стол"), Glyphs.Monitor, shell.ToggleDesktop), (Tr("Обзор окон"), Glyphs.Apps, shell.ToggleOverview),
            (Tr("Об этом компьютере"), Glyphs.Computer, shell.About.Show), (Tr("Новогоднее оформление"), Glyphs.Snowflake, shell.Festive.Toggle),
            (Tr("Заметки"), Glyphs.Note, shell.Notes.Open), (Tr("Новая заметка"), Glyphs.Note, shell.Notes.Create),
            (Tr("Настройки LiquidShell"), Glyphs.Settings, shell.OpenSettings),
        ];
        _delay = Host.Every(0.12, FindFiles);
        _delay.Enabled = false;
    }

    private sealed record Result(string Title, string Kind, string Glyph, InstalledApp? App, Action Run, FoundFile? File = null);

    protected override GlassPreset Preset => Host.Settings.ControlCenter;

    protected override float OverlayStrength => Math.Min(1f, Host.Settings.GlassTint + 0.15f);

    protected override System.Numerics.Vector2 EntranceOrigin => new(0.5f, 0.5f);

    /// <summary>Названия показанных строк: нужно тестам.</summary>
    internal IReadOnlyList<string> Titles => [.. _results.Select(result => result.Title)];

    internal int Selected => _selected;

    public override void Open()
    {
        _input.Clear();
        Search();
        base.Open();
    }

    /// <summary>Вводит текст целиком: нужно для снимков в тестах.</summary>
    internal void Type(string text)
    {
        foreach (var symbol in text)
        {
            _input.Type(symbol);
        }
    }

    /// <summary>Выбирает строку, как стрелками: нужно тестам.</summary>
    internal void Move(int steps)
    {
        for (var i = 0; i < steps; i++)
        {
            OnKey(Down);
        }
    }

    // --- Поиск ------------------------------------------------------------------

    private void Search()
    {
        _version++;
        _moved = false;
        _selected = 0;
        var query = _input.Text.Trim();
        var searches = Host.Settings.Shell.SearchFiles && query.Length >= 2 && !TimerQuery.IsTimer(query);

        // Прежние файлы остаются до ответа, если ещё подходят: список не мигает на каждой букве
        _files = searches ? _files.Where(file => file.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList() : [];
        _delay.Enabled = false;
        if (searches && !Host.IsHeadless)
        {
            _delay.Restart();
        }

        Arrange(query);
    }

    private void FindFiles()
    {
        _delay.Enabled = false;
        var (version, query) = (_version, _input.Text.Trim());
        Host.Background(() => FileIndex.Find(query, MaxFiles), files =>
        {
            if (version == _version)
            {
                SetFiles(files);
            }
        });
    }

    /// <summary>Показывает найденные файлы. Выбранная строка остаётся выбранной, если её успели выбрать.</summary>
    internal void SetFiles(IReadOnlyList<FoundFile> files)
    {
        var chosen = _moved && _selected < _results.Count ? _results[_selected] : null;
        _files = files;
        Arrange(_input.Text.Trim());
        _selected = chosen is null ? 0 : Math.Max(0, _results.ToList().FindIndex(result => result.Title == chosen.Title && result.Kind == chosen.Kind));
    }

    private void Arrange(string query)
    {
        var results = new List<Result>();
        if (query.Length > 0)
        {
            results.AddRange(AppSearch.Find(query, Host.Settings.Shell.Commands, command => command.Name).Take(3)
                .Select(command => new Result(command.Name, Tr("Своя команда"), Glyphs.Command, null, () => _shell.Run(command))));
            AddAnswers(results, query);
            results.AddRange(AppSearch.Find(query, _shell.Apps.Installed, app => app.Name).Take(5)
                .Select(app => new Result(app.Name, Tr("Программа"), "", app, () =>
                {
                    _shell.Dock.Bounce(app.Id);
                    _shell.Launch(app);
                })));
            if (query.Length >= 2)
            {
                results.AddRange(_shell.Notes.Book.Search(query).Take(3)
                    .Select(note => new Result(note.Title, Tr("Заметка"), Glyphs.Note, null, () => _shell.Notes.Show(note))));
            }

            if (!AgendaQuery.IsRequest(query) && !WindowSetQuery.IsRequest(query) && NoteQuery.Parse(query) is null && EventQuery.Rest(query) is null)
            {
                AddTask(results, query); // после программ: «python 3.12» — это программа, а не дело на 3 декабря
            }

            results.AddRange(AppSearch.Find(query, _commands, command => command.Name).Take(2)
                .Select(command => new Result(command.Name, Tr("Действие"), command.Glyph, null, command.Run)));
            results.AddRange(_power.Where(item => query.Length >= 3 && AppSearch.Score(query, item.Name) >= 100).Take(1)
                .Select(item => new Result(item.Name, Tr("Питание"), Glyphs.Power, null, () => Host.Background(() => _shell.RunPower(item.Action)))));
            results.AddRange(_files.Select(file => new Result(
                file.Name, FolderOf(file.Path), file.IsFolder ? Glyphs.Folder : Glyphs.Document, null, () => _shell.Launch(file.Path), file)));
            results.AddRange(AppSearch.Find(query, SystemPages, page => page.Name).Take(2)
                .Select(page => new Result(page.Name, Tr("Параметры Windows"), Glyphs.Settings, null, () => _shell.Launch(page.Page))));
            results.Add(new(Trf($"Найти «{query}»"), Tr("В интернете"), Glyphs.Web, null,
                () => _shell.Launch("https://www.google.com/search?q=" + Uri.EscapeDataString(query))));
        }

        _results = results;
        var height = FieldHeight + (results.Count == 0 ? 0f : (results.Count * RowHeight) + 14f + (_files.Count > 0 ? 26f : 0f));
        var top = Math.Min(Host.ScreenHeight * 0.22f, Host.ScreenHeight - height - 20f);
        SetArea(new Box((Host.ScreenWidth - PanelWidth) / 2f, MathF.Round(Math.Max(TopBar.Height + 8f, top)), PanelWidth, height));
    }

    /// <summary>Предлагает записать дело, если фраза на него похожа.</summary>
    private bool AddTask(List<Result> results, string query)
    {
        if (TimerQuery.IsTimer(query) || AgendaQuery.Parse(query, DateTime.Now) is not { } draft)
        {
            return false;
        }

        var when = draft.When is { } time ? AgendaQuery.Describe(time, draft.HasTime, DateTime.Now) : Tr("без срока");
        var repeat = draft.Repeat switch { AgendaRepeat.Daily => Tr(", каждый день"), AgendaRepeat.Weekly => Tr(", каждую неделю"), _ => "" };
        results.Add(new($"{draft.Text} — {when}{repeat}", draft.When is null ? Tr("Добавить дело") : Tr("Напомнить"), Glyphs.Bell, null, () => _shell.Agenda.Add(draft)));
        return true;
    }

    private void AddAnswers(List<Result> results, string query)
    {
        if (SiteSearch.Parse(query, out var text) is { } site)
        {
            results.Add(new(text.Length == 0 ? site.Name : $"{site.Name}: {text}", text.Length == 0 ? Tr("Открыть сайт") : Tr("Найти на сайте"), Glyphs.Web, null,
                () => _shell.Launch(SiteSearch.AddressOf(site, text))));
        }

        if (WindowSetQuery.Parse(query) is { } name)
        {
            results.Add(name.Length > 0
                ? new(name, Tr("Запомнить открытые окна"), Glyphs.Layout, null, () => _shell.WindowSets.Remember(name))
                : new(Tr("Напишите название: «запомнить окна как учёба»"), Tr("Набор окон"), Glyphs.Layout, null, () => { }));
        }

        results.AddRange(AppSearch.Find(query, _shell.WindowSets.Book.Items, set => set.Name).Take(2)
            .Select(set => new Result(set.Name, Trf($"Набор, {WindowSets.CountText(set.Windows.Count)}"), Glyphs.Layout, null, () => _shell.WindowSets.Restore(set))));

        if (NoteQuery.Parse(query) is { } note)
        {
            results.Add(new(note, Tr("Записать заметку"), Glyphs.Note, null, () => _shell.Notes.Add(note)));
        }

        if (Holidays.IsNewYearQuestion(query))
        {
            var left = Holidays.UntilNewYear(DateTime.Now);
            var days = (int)left.TotalDays;
            results.Add(new(
                days > 0 ? Trf($"До Нового года {days} {Plural(days, "день", "дня", "дней")}") : Trf($"До Нового года {QuickLook.TimeText(left)}"),
                Tr("Отсчёт"), Glyphs.Snowflake, null, () => { }));
        }

        if (EventQuery.Rest(query) is { } wish)
        {
            AddEvent(results, wish);
        }

        if (AgendaQuery.IsRequest(query))
        {
            if (!AddTask(results, query))
            {
                results.Add(new(Tr("Напишите, что и когда: «позвонить маме завтра в 18:00»"), Tr("Дело"), Glyphs.Bell, null, () => { }));
            }
        }

        if (TimerQuery.TryParse(query, out var length))
        {
            results.Add(new(Trf($"Таймер на {TimerQuery.Describe(length)}"), Tr("Запустить"), Glyphs.Timer, null, () => _shell.Timers.Start(length)));
        }
        else if (TimerQuery.IsTimer(query))
        {
            results.Add(new(Tr("Напишите время, например «таймер 10 мин»"), Tr("Таймер"), Glyphs.Timer, null, () => { }));
        }

        var isFocusStart = query.Length >= 3 && Tr("фокус").StartsWith(query, StringComparison.CurrentCultureIgnoreCase);
        if (FocusQuery.TryParse(query, _shell.Focus.Usual, out var focus) || isFocusStart)
        {
            var time = isFocusStart ? _shell.Focus.Usual : focus;
            results.Add(_shell.Focus.IsOn && (isFocusStart || time == _shell.Focus.Usual)
                ? new(Tr("Закончить фокус"), Tr("Фокус"), Glyphs.Focus, null, _shell.Focus.Stop)
                : new(Trf($"Фокус на {TimerQuery.Describe(time)}"), Tr("Запустить"), Glyphs.Focus, null, () => _shell.Focus.Start(time)));
        }

        if (TimerQuery.IsStopwatch(query))
        {
            results.Add(new(Tr("Секундомер"), Tr("Запустить"), Glyphs.Stopwatch, null, _shell.Timers.StartWatch));
        }

        if (Calculator.TryEvaluate(query, out var value))
        {
            results.Add(new(value.ToString("#,0.##########", Texts.Culture), Tr("Скопировать результат"), Glyphs.Calculator, null,
                () => System.Windows.Clipboard.SetText(value.ToString("0.##########", Texts.Culture))));
        }
    }

    /// <summary>«отсчёт экзамен 12 января»: остров будет показывать, сколько осталось дней.</summary>
    private void AddEvent(List<Result> results, string text)
    {
        var lively = _shell.Host.Settings.Shell.Lively;
        if (EventQuery.Parse(text, DateTime.Now) is { } found)
        {
            var days = Holidays.Describe(Holidays.DaysUntil(found.Date, DateTime.Now) ?? 0);
            results.Add(new($"{found.Name} — {days}", Tr("Начать отсчёт"), Glyphs.Calendar, null, () => _shell.Festive.SetEvent(found.Name, found.Date)));
        }
        else if (lively.EventName.Length > 0)
        {
            results.Add(new(lively.EventName, Tr("Убрать отсчёт"), Glyphs.Calendar, null, () => _shell.Festive.SetEvent("", null)));
        }
        else
        {
            results.Add(new(Tr("Напишите событие и день: «отсчёт экзамен 12 января»"), Tr("Отсчёт"), Glyphs.Calendar, null, () => { }));
        }
    }

    private static string FolderOf(string path) =>
        Path.GetDirectoryName(path) is not { } folder ? "" : Path.GetFileName(folder) is { Length: > 0 } name ? name : folder;

    // --- Рисование --------------------------------------------------------------

    protected override void Draw(Canvas canvas)
    {
        canvas.Glyph(Glyphs.Search, new Box(18f, 0f, 28f, FieldHeight), 20f, Theme.Secondary);
        _input.Draw(canvas, Theme, new Box(56f, 0f, Area.Width - 76f, FieldHeight), 21f, Tr("Программы, файлы, сайты, дела, вычисления"));
        if (_results.Count == 0)
        {
            return;
        }

        canvas.Fill(new Box(16f, FieldHeight - 0.5f, Area.Width - 32f, 1f), 0f, Theme.Separator);
        for (var i = 0; i < _results.Count; i++)
        {
            var result = _results[i];
            var row = new Box(8f, FieldHeight + 7f + (i * RowHeight), Area.Width - 16f, RowHeight);
            var active = i == _selected;
            if (active)
            {
                canvas.Fill(row, 12f, Theme.Accent);
            }

            var icon = Box.Centered(row.X + 26f, row.CenterY, IconSize, IconSize);
            if (result.App is not null)
            {
                _shell.Apps.DrawIcon(canvas, result.App, icon);
            }
            else if (result.File is { } file && Icon(file.Path) is { } picture)
            {
                canvas.Image(picture, WindowGrid.Fit(icon, (picture.Width, picture.Height)));
            }
            else
            {
                canvas.Glyph(result.Glyph, icon, 17f, active ? Theme.OnAccent : Theme.Secondary);
            }

            var kindWidth = Math.Min(canvas.Measure(result.Kind, 12f) + 2f, 200f);
            canvas.Text(
                result.Title, new Box(row.X + 50f, row.Y, row.Width - 78f - kindWidth, row.Height), 14f,
                active ? Theme.OnAccent : Theme.Text, FontWeight.Medium);
            canvas.Text(
                result.Kind, new Box(row.Right - 14f - kindWidth, row.Y, kindWidth, row.Height), 12f,
                active ? Theme.OnAccent : Theme.Tertiary, align: Align.Right);
            Zone(row, i, () => Run(result), secondary: () => ShowActions(result, row));
        }

        if (_files.Count > 0)
        {
            Parts.Keys(canvas, Theme, 18f, Area.Height - 19f, Area.Width - 36f, ("↑ ↓", Tr("выбрать")), (Tr("Пробел"), Tr("просмотр файла")), ("Ctrl Enter", Tr("показать в папке")));
        }
    }

    /// <summary>Значок файла: загружается, когда строка впервые показана.</summary>
    private Pixels? Icon(string path)
    {
        if (_icons.TryGetValue(path, out var known) || Host.IsHeadless)
        {
            return known;
        }

        _icons[path] = null;
        Host.Background(() => AppCatalog.LoadIcon(path, (int)MathF.Ceiling(IconSize * Host.Scale)), image =>
        {
            if (image is not null && _icons.ContainsKey(path))
            {
                _icons[path] = new Pixels(image.Width, image.Height, image.Pixels);
                Invalidate();
            }
        });
        return null;
    }

    protected override void OnHidden()
    {
        foreach (var icon in _icons.Values.OfType<Pixels>())
        {
            Host.Canvas.Forget(icon);
        }

        _icons.Clear();
        _files = [];
    }

    // --- Управление -------------------------------------------------------------

    protected override void OnHoverChanged(object? key)
    {
        if (key is int index)
        {
            _selected = index;
        }
    }

    private void Run(Result result)
    {
        if (Keyboard.IsHeld(Keyboard.Control) && result.File is not null)
        {
            Reveal(result);
            return;
        }

        _shell.Popups.CloseAll();
        Close();
        result.Run();
    }

    private void ShowActions(Result result, Box row)
    {
        if (result.App is not { } app)
        {
            Reveal(result);
            return;
        }

        var pinned = _shell.PinnedApps.Contains(app.Id, StringComparer.OrdinalIgnoreCase);
        _menu.ToggleOver(
            [
                new(Tr("Открыть"), () => Run(result)),
                new(pinned ? Tr("Убрать из Dock") : Tr("Оставить в Dock"), () => _shell.SetPinned(app.Id, !pinned)), MenuEntry.Separator, .. _shell.AppEntries(app, Close),
            ],
            Area.X + row.CenterX, Area.Y + row.CenterY, above: false);
    }

    private void SetDark(bool dark) => Host.Background(() => AppearanceService.SetDark(dark));

    private void Reveal(Result result)
    {
        if (result.File is { } file)
        {
            _shell.Popups.CloseAll();
            Close();
            _shell.ShowInFolder(file.Path);
        }
    }

    protected override void OnClosed()
    {
        _version++;
        _delay.Enabled = false;
    }

    protected override void OnKey(int key)
    {
        switch (key)
        {
            case Escape when _shell.Look.IsOpen:
                _shell.Popups.CloseAll();
                break;

            case Escape:
                Close();
                break;

            case Enter when _selected < _results.Count:
                Run(_results[_selected]);
                break;

            case Up or Down when _results.Count > 0:
                _selected = (_selected + (key == Down ? 1 : _results.Count - 1)) % _results.Count;
                _moved = true;
                if (_shell.Look.IsOpen && _results[_selected].File is { } file)
                {
                    _shell.Look.Show(file.Path); // просмотр идёт за выбором, как в Проводнике
                }

                Invalidate();
                break;
        }
    }

    protected override void OnCharacter(char character)
    {
        // Пробел в запросе нужен чаще, поэтому просмотр он открывает, только когда файл выбран стрелками
        if (character == ' ' && _moved && _selected < _results.Count && _results[_selected].File is { } file)
        {
            if (_shell.Look.IsOpen)
            {
                _shell.Popups.CloseAll();
            }
            else
            {
                _shell.Look.ShowOver(file.Path, Window.Input);
            }

            return;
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
}
