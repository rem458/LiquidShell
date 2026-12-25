using System.Numerics;
using LiquidShell.Core.Agenda;
using LiquidShell.Core.Settings;
using LiquidShell.Native.Shell;
using Vortice.DirectWrite;

namespace LiquidShell.App.Shell;

/// <summary>Уведомления и календарь на месяц. Открывается щелчком по часам или Win+N.</summary>
internal sealed class NotificationPanel : GlassPanel
{
    private const float PanelWidth = 340f;
    private const float Side = 14f;
    private const float Inner = 12f;
    private const float Gap = 6f;
    private const float Cell = (PanelWidth - (2 * Side)) / 7f;
    private const float CellHeight = 32f;
    private const float CalendarHeight = 312f;
    private const float HeaderHeight = 46f;
    private const float ModesHeight = 44f;
    private const float GroupHeight = 30f;
    private const float TextWidth = PanelWidth - (2 * Side) - (2 * Inner);
    private const int Collapsed = 2;
    private const float AgendaRow = 32f;
    private const int AgendaLimit = 5;

    private readonly ShellController _shell;
    private readonly ScrollArea _scroll = new();
    private readonly HashSet<string> _expanded = [];
    private readonly Poller<(bool Allowed, IReadOnlyList<SystemNotification> Items)> _poller;
    private readonly ShellTimer _refresh;
    private IReadOnlyList<SystemNotification> _items = [];
    private IReadOnlyList<Group> _groups = [];
    private bool _allowed = true;
    private DateTime _month = FirstDay(DateTime.Today);
    private DateTime? _day; // выбранный день; null — ближайшие дела

    public NotificationPanel(ShellController shell)
        : base(shell.Host, "LiquidShell.Notifications")
    {
        _shell = shell;
        _poller = new(Host, () =>
        {
            var allowed = Notifications.RequestAccess();
            return (allowed, allowed ? Notifications.Read() : []);
        }, state => Show(state.Allowed, state.Items));
        _refresh = Host.Every(1.5, _poller.Run);
        _refresh.Enabled = false;
        shell.Apps.Changed += Invalidate;
        shell.StateChanged += Invalidate;
        shell.Agenda.Changed += () =>
        {
            if (IsOpen)
            {
                Arrange();
            }
        };
    }

    private sealed record Card(SystemNotification Item, float TitleHeight, float TextHeight)
    {
        public float Height => 20f + TitleHeight + (TextHeight > 0f ? TextHeight + 2f : 0f);
    }

    private sealed record Group(string AppId, InstalledApp App, IReadOnlyList<Card> Cards);

    protected override GlassPreset Preset => Host.Settings.ControlCenter;

    protected override float OverlayStrength => Math.Min(1f, Host.Settings.GlassTint + 0.1f);

    protected override Vector2 EntranceOrigin => new(1f, 0f);

    /// <summary>Дела выбранного дня, а без выбора — ближайшие.</summary>
    private List<AgendaItem> Tasks => [.. (_day is { } day ? _shell.Agenda.On(day) : _shell.Agenda.Items).Take(AgendaLimit)];

    private float AgendaHeight => 44f + (Math.Max(1, Tasks.Count) * AgendaRow) + 8f;

    private bool HasNotifications => Host.Settings.Shell.ReplaceNotifications;

    public override void Open()
    {
        (_month, _day) = (FirstDay(DateTime.Today), null);
        _scroll.Reset();
        _expanded.Clear();
        Arrange();
        if (HasNotifications && !Host.IsHeadless)
        {
            _refresh.Enabled = true;
            _poller.Run();
        }

        base.Open();
    }

    protected override void OnClosed() => _refresh.Enabled = false;

    /// <summary>Подставляет уведомления без обращения к Windows: нужно для снимков в тестах.</summary>
    internal void SetSample(IReadOnlyList<SystemNotification> items) => Show(true, items);

    private void Show(bool allowed, IReadOnlyList<SystemNotification> items)
    {
        if (!IsOpen || (allowed == _allowed && items.SequenceEqual(_items)))
        {
            return;
        }

        (_allowed, _items) = (allowed, items);
        Arrange();
    }

    /// <summary>Раскладывает уведомления по программам и подгоняет высоту панели.</summary>
    private void Arrange()
    {
        _groups = _items.GroupBy(item => (item.AppId, item.AppName))
            .Select(group => new Group(group.Key.AppId, _shell.AppOf(group.Key.AppId, group.Key.AppName), group.Select(Measure).ToList()))
            .ToList();
        var top = TopBar.Height + 8f;
        var list = 0f;
        if (HasNotifications)
        {
            var content = _groups.Count == 0 ? 44f : _groups.Sum(HeightOf);
            list = Math.Min(content, Math.Max(80f, Host.ScreenHeight - top - 12f - CalendarHeight - AgendaHeight - HeaderHeight - ModesHeight));
            _scroll.Layout(new Box(0f, HeaderHeight, PanelWidth, list), content);
            list += HeaderHeight + ModesHeight;
        }

        SetArea(new Box(Host.ScreenWidth - PanelWidth - 10f, top, PanelWidth, list + CalendarHeight + AgendaHeight));
    }

    private Card Measure(SystemNotification item) => new(
        item,
        Host.Canvas.MeasureHeight(item.Title, 13f, TextWidth - 44f, 2, FontWeight.SemiBold),
        item.Text.Length == 0 ? 0f : Host.Canvas.MeasureHeight(item.Text, 12.5f, TextWidth, 3));

    private IEnumerable<Card> Visible(Group group) => _expanded.Contains(group.AppId) ? group.Cards : group.Cards.Take(Collapsed);

    private float HeightOf(Group group) =>
        GroupHeight + Visible(group).Sum(card => card.Height + Gap) + (group.Cards.Count > Collapsed ? 24f : 0f) + Gap;

    protected override bool Step(double seconds) => _scroll.Step(seconds);

    protected override void Draw(Canvas canvas)
    {
        if (HasNotifications)
        {
            DrawNotifications(canvas);
        }

        DrawCalendar(canvas, Area.Height - CalendarHeight - AgendaHeight);
        DrawAgenda(canvas, Area.Height - AgendaHeight);
    }

    // --- Уведомления ------------------------------------------------------------

    private void DrawNotifications(Canvas canvas)
    {
        canvas.Text(Tr("Уведомления"), new Box(Side + 2f, 0f, 200f, HeaderHeight), 15f, Theme.Text, FontWeight.SemiBold);
        if (_items.Count > 0)
        {
            Link(canvas, Tr("Очистить всё"), Area.Width - Side, HeaderHeight / 2f, "очистить всё", () =>
            {
                _items = [];
                Arrange();
                Host.Background(Notifications.Clear);
            });
        }

        if (_groups.Count == 0)
        {
            canvas.Text(
                _allowed ? Tr("Новых уведомлений нет") : Tr("Windows не разрешает читать уведомления"), new Box(Side + 2f, HeaderHeight - 6f, Area.Width, 30f),
                12.5f, Theme.Secondary);
            if (!_allowed)
            {
                Link(canvas, Tr("Разрешить"), Area.Width - Side, HeaderHeight + 9f, "доступ", () => Launch("ms-settings:privacy-notifications"));
            }
        }

        Zone(_scroll.View, "список", wheel: _scroll.Wheel);
        canvas.PushClip(_scroll.View);
        var y = _scroll.Top;
        foreach (var group in _groups)
        {
            DrawGroup(canvas, group, y);
            y += HeightOf(group);
        }

        _scroll.DrawBar(canvas, Theme);
        canvas.PopClip();

        var width = (Area.Width - (2 * Side) - 8f) / 2f;
        var modes = _scroll.View.Bottom + 6f;
        Mode(canvas, Glyphs.Moon, Tr("Не беспокоить"), new Box(Side, modes, width, 30f), _shell.IsQuiet, () => _shell.SetQuiet(!_shell.IsQuiet));
        Mode(canvas, Glyphs.Focus, Tr("Фокусировка"), new Box(Side + width + 8f, modes, width, 30f), false, () => Launch("ms-settings:quiethours"));
        canvas.Fill(new Box(Side, _scroll.View.Bottom + ModesHeight, Area.Width - (2 * Side), 1f), 0f, Theme.Separator);
    }

    private void DrawGroup(Canvas canvas, Group group, float y)
    {
        var header = new Box(Side, y, Area.Width - (2 * Side), GroupHeight);
        _shell.Apps.DrawIcon(canvas, group.App, new Box(header.X + 2f, header.CenterY - 9f, 18f, 18f));
        canvas.Text(group.App.Name, header with { X = header.X + 27f, Width = header.Width - 100f }, 12f, Theme.Secondary, FontWeight.SemiBold);
        if (_scroll.Clip(header).Height > 12f)
        {
            Link(canvas, Tr("Очистить"), header.Right, header.CenterY, (group.AppId, "очистить"), () => Remove(group.Cards.Select(card => card.Item)));
        }

        y = header.Bottom;
        foreach (var card in Visible(group))
        {
            var box = new Box(Side, y, Area.Width - (2 * Side), card.Height);
            if (_scroll.IsVisible(box))
            {
                DrawCard(canvas, group, card, box);
            }

            y = box.Bottom + Gap;
        }

        if (group.Cards.Count > Collapsed)
        {
            var isOpen = _expanded.Contains(group.AppId);
            var text = isOpen ? Tr("Свернуть##список") : Trf($"Ещё {group.Cards.Count - Collapsed}");
            var row = new Box(Side, y, Area.Width - (2 * Side), 22f);
            var key = (group.AppId, "ещё");
            canvas.Text(text, row, 12f, Equals(Hover, key) ? Theme.Accent : Theme.Secondary, FontWeight.Medium, Align.Center);
            Zone(_scroll.Clip(row), key, () =>
            {
                if (!_expanded.Remove(group.AppId))
                {
                    _expanded.Add(group.AppId);
                }

                Arrange();
            });
        }
    }

    private void DrawCard(Canvas canvas, Group group, Card card, Box box)
    {
        var item = card.Item;
        var close = (item.Id, "удалить");
        var active = Equals(Hover, item.Id) || Equals(Hover, close);
        canvas.Fill(box, 12f, active ? Theme.ControlStrong : Theme.Control);
        Zone(_scroll.Clip(box), item.Id, () =>
        {
            _shell.Popups.CloseAll();
            if (group.App.Id != ShellController.UnknownApp)
            {
                _shell.Launch(group.App);
            }

            Remove([item]);
        });
        var content = box.Inset(Inner, 9f);
        canvas.Text(item.Title, content with { Width = content.Width - 44f, Height = card.TitleHeight }, 13f, Theme.Text, FontWeight.SemiBold, wrap: true);
        canvas.Text(item.Text, content with { Y = content.Y + card.TitleHeight + 2f, Height = card.TextHeight }, 12.5f, Theme.Text, wrap: true);
        if (active)
        {
            var button = new Box(box.Right - 30f, box.Y + 6f, 22f, 22f);
            canvas.Circle(button.CenterX, button.CenterY, 11f, Equals(Hover, close) ? Theme.ControlStrong : Theme.Control);
            canvas.Glyph(Glyphs.Close, button, 9f, Theme.Text);
            Zone(_scroll.Clip(button), close, () => Remove([item]));
        }
        else
        {
            canvas.Text(When(item.Time), content with { Height = 17f }, 11f, Theme.Tertiary, align: Align.Right);
        }
    }

    internal static string When(DateTime time) =>
        time.Date == DateTime.Today ? Lang.Format(time, "H:mm")
        : time.Date == DateTime.Today.AddDays(-1) ? Tr("вчера")
        : Lang.Format(time, "d MMM").TrimEnd('.');

    private void Remove(IEnumerable<SystemNotification> items)
    {
        var ids = items.Select(item => item.Id).ToList();
        _items = _items.Where(item => !ids.Contains(item.Id)).ToList();
        Arrange();
        Host.Background(() => Notifications.Remove(ids));
    }

    private void Launch(string location)
    {
        _shell.Popups.CloseAll();
        _shell.Launch(location);
    }

    private void Mode(Canvas canvas, string glyph, string text, Box box, bool on, Action click)
    {
        var hover = Equals(Hover, text);
        canvas.Fill(box, 15f, on ? Theme.Accent : hover ? Theme.ControlStrong : Theme.Control);
        var color = on ? Theme.OnAccent : Theme.Text;
        canvas.Glyph(glyph, new Box(box.X + 9f, box.Y, 20f, box.Height), 13f, color);
        canvas.Text(text, new Box(box.X + 34f, box.Y, box.Width - 40f, box.Height), 12.5f, color, FontWeight.Medium);
        Zone(box, text, click, secondary: () => Launch("ms-settings:notifications"));
    }

    private void Link(Canvas canvas, string text, float right, float y, object key, Action click)
    {
        var width = canvas.Measure(text, 12f) + 4f;
        var box = new Box(right - width - 4f, y - 11f, width + 4f, 22f);
        canvas.Text(text, box, 12f, Equals(Hover, key) ? Theme.Accent : Theme.Secondary, align: Align.Center);
        Zone(box, key, click);
    }

    // --- Календарь ----------------------------------------------------------------

    private void DrawCalendar(Canvas canvas, float top)
    {
        var today = DateTime.Today;
        var width = Area.Width - (2 * Side);
        canvas.Text(
            Capitalize(Lang.Format(today, "dddd, d MMMM")), new Box(Side + 2f, top + 12f, width, 26f), 17f, Theme.Text, FontWeight.SemiBold);
        canvas.Text(
            Capitalize(_month.ToString("MMMM yyyy", Texts.Culture)), new Box(Side + 2f, top + 46f, width, 24f), 13f, Theme.Secondary, FontWeight.SemiBold);
        Arrow(canvas, Glyphs.ChevronLeft, Area.Width - Side - 52f, top + 46f, -1);
        Arrow(canvas, Glyphs.ChevronRight, Area.Width - Side - 24f, top + 46f, 1);

        string[] days = [Tr("Пн"), Tr("Вт"), Tr("Ср"), Tr("Чт"), Tr("Пт"), Tr("Сб"), Tr("Вс")];
        for (var i = 0; i < 7; i++)
        {
            canvas.Text(days[i], new Box(Side + (i * Cell), top + 76f, Cell, 20f), 11f, Theme.Tertiary, align: Align.Center);
        }

        var start = _month.AddDays(-(((int)_month.DayOfWeek + 6) % 7));
        for (var i = 0; i < 42; i++)
        {
            var day = start.AddDays(i);
            var box = new Box(Side + (i % 7 * Cell), top + 98f + (i / 7 * CellHeight), Cell, CellHeight);
            var isToday = day == today;
            var key = ("день", day);
            if (isToday)
            {
                canvas.Circle(box.CenterX, box.CenterY, 14f, Theme.Accent);
            }
            else if (day == _day || Equals(Hover, key))
            {
                canvas.Circle(box.CenterX, box.CenterY, 14f, day == _day ? Theme.ControlStrong : Theme.Hover);
            }

            if (_shell.Agenda.On(day).Any())
            {
                canvas.Circle(box.CenterX, box.CenterY + 10.5f, 1.8f, isToday ? Theme.OnAccent : Theme.Accent);
            }

            Zone(box, key, () =>
            {
                _day = _day == day ? null : day;
                Arrange();
            });

            var color = isToday ? Theme.OnAccent
                : day.Month != _month.Month ? Theme.Tertiary
                : i % 7 >= 5 ? Theme.Secondary
                : Theme.Text;
            canvas.Text(day.Day.ToString(Texts.Culture), box, 13f, color, align: Align.Center);
        }
    }

    // --- Дела ----------------------------------------------------------------------

    private void DrawAgenda(Canvas canvas, float top)
    {
        var width = Area.Width - (2 * Side);
        var now = DateTime.Now;
        canvas.Fill(new Box(Side, top, width, 1f), 0f, Theme.Separator);
        var title = _day is not { } day ? Tr("Дела") : Trf($"Дела · {Lang.Format(day, "d MMMM")}");
        canvas.Text(title, new Box(Side + 2f, top + 10f, width - 90f, 26f), 13f, Theme.Text, FontWeight.SemiBold);
        Link(canvas, Tr("Добавить"), Area.Width - Side, top + 23f, "добавить", () =>
            _shell.OpenSearch(_day is { } date ? Trf($"напомни {date:dd.MM} ##день") : Tr("напомни ")));

        var tasks = Tasks;
        var y = top + 40f;
        if (tasks.Count == 0)
        {
            canvas.Text(Tr("Дел нет. В поиске: «стоматолог завтра в 15:00»"), new Box(Side + 2f, y, width, AgendaRow), 12f, Theme.Secondary);
            return;
        }

        foreach (var task in tasks)
        {
            var row = new Box(Side - 4f, y, width + 8f, AgendaRow);
            var (check, remove) = (("сделано", task.Id), ("убрать", task.Id));
            var active = Equals(Hover, task.Id) || Equals(Hover, check) || Equals(Hover, remove);
            if (active)
            {
                canvas.Fill(row, 9f, Theme.Hover);
            }

            Zone(row, task.Id, () => { });
            var circle = Box.Centered(row.X + 17f, row.CenterY, 17f, 17f);
            var hovered = Equals(Hover, check);
            canvas.Stroke(circle, 8.5f, hovered ? Theme.Accent : Theme.Secondary, 1.4f);
            if (hovered)
            {
                canvas.Glyph(Glyphs.Check, circle, 9f, Theme.Accent);
            }

            Zone(circle.Inset(-6f, -7f), check, () => _shell.Agenda.Complete(task.Id));
            var when = task.When is not { } time ? ""
                : _day is null ? AgendaQuery.Describe(time, task.HasTime, now)
                : task.HasTime ? Lang.Format(time, "H:mm") : Tr("весь день");
            var label = active ? 24f : canvas.Measure(when, 11.5f) + 4f;
            canvas.Text(task.Text, new Box(row.X + 34f, row.Y, row.Width - 44f - label, row.Height), 13f, Theme.Text);
            if (active)
            {
                var cross = Box.Centered(row.Right - 17f, row.CenterY, 22f, 22f);
                canvas.Glyph(Glyphs.Close, cross, 9f, Equals(Hover, remove) ? Theme.Text : Theme.Secondary);
                Zone(cross, remove, () => _shell.Agenda.Remove(task.Id));
            }
            else
            {
                canvas.Text(when, new Box(row.Right - label - 6f, row.Y, label, row.Height), 11.5f,
                    task.IsLate(now) ? Theme.Rgb(Theme.IsDark ? 0xFF6961 : 0xD70015) : Theme.Secondary, align: Align.Right);
            }

            y += AgendaRow;
        }
    }

    private void Arrow(Canvas canvas, string glyph, float x, float y, int months)
    {
        var box = new Box(x, y, 24f, 24f);
        var key = ("месяц", months);
        if (Equals(Hover, key))
        {
            canvas.Circle(box.CenterX, box.CenterY, 12f, Theme.Hover);
        }

        canvas.Glyph(glyph, box, 10f, Theme.Secondary);
        Zone(box, key, () =>
        {
            _month = _month.AddMonths(months);
            Invalidate();
        });
    }

    private static DateTime FirstDay(DateTime date) => new(date.Year, date.Month, 1);

    internal static string Capitalize(string text) => char.ToUpper(text[0], Texts.Culture) + text[1..];
}
