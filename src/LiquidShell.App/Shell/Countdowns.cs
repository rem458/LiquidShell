using System.IO;
using System.Media;
using LiquidShell.Core.Search;
using LiquidShell.Core.Settings;

namespace LiquidShell.App.Shell;

/// <summary>Запущенный таймер.</summary>
/// <param name="End">Когда прозвонит, всемирное время: перевод часов на него не влияет.</param>
/// <param name="Paused">Сколько оставалось, когда нажали паузу; null — таймер идёт.</param>
/// <param name="IsFocus">Это не просто таймер, а режим фокуса.</param>
internal sealed record Countdown(int Id, TimeSpan Length, DateTime End, TimeSpan? Paused = null, bool IsFocus = false)
{
    /// <summary>Сколько осталось; неполная секунда считается целой, чтобы отсчёт кончался нулём.</summary>
    public TimeSpan Left => TimeSpan.FromSeconds(Math.Max(0, Math.Ceiling((Paused ?? End - DateTime.UtcNow).TotalSeconds)));
}

/// <summary>Секундомер.</summary>
/// <param name="Start">Когда запущен, с поправкой на паузы.</param>
/// <param name="Paused">Сколько прошло к моменту паузы; null — идёт.</param>
internal sealed record Chronometer(DateTime Start, TimeSpan? Paused = null)
{
    public TimeSpan Elapsed => Paused ?? DateTime.UtcNow - Start;
}

/// <summary>Таймеры и секундомер из поиска. Ближайший виден в острове или строке меню, по окончании звучит сигнал и появляется сообщение.</summary>
internal sealed class Countdowns
{
    private readonly ShellController _shell;
    private readonly ShellTimer _timer;
    private int _last;
    private string _shown = "";

    public Countdowns(ShellController shell)
    {
        _shell = shell;
        _timer = shell.Host.Every(0.2, Tick);
        _timer.Enabled = false;
    }

    /// <summary>Таймеры, начиная с ближайшего.</summary>
    public IReadOnlyList<Countdown> Items { get; private set; } = [];

    /// <summary>Секундомер или null, если он не запущен.</summary>
    public Chronometer? Watch { get; private set; }

    public bool Any => Items.Count > 0 || Watch is not null;

    /// <summary>Время для показа одной строкой.</summary>
    public string Label => QuickLook.TimeText(Items.Count > 0 ? Items[0].Left : Watch?.Elapsed ?? default);

    /// <summary>То, что показано одной строкой, стоит на паузе.</summary>
    public bool IsPaused => Items.Count > 0 ? Items[0].Paused is not null : Watch?.Paused is not null;

    public event Action? Changed;

    /// <summary>В одной строке сейчас показан фокус.</summary>
    public bool IsFocusFirst => Items is [{ IsFocus: true }, ..];

    public void Start(TimeSpan length, bool isFocus = false) => Set([.. Items, new Countdown(++_last, length, DateTime.UtcNow + length, IsFocus: isFocus)]);

    public void Cancel(int id) => Set(Items.Where(item => item.Id != id));

    public void Extend(int id, TimeSpan by) =>
        Set(Items.Select(item => item.Id == id ? item with { Length = item.Length + by, End = item.End + by, Paused = item.Paused + by } : item));

    /// <summary>Останавливает таймер на время или продолжает.</summary>
    public void TogglePause(int id) => Set(Items.Select(item => item.Id != id ? item
        : item.Paused is { } left ? item with { End = DateTime.UtcNow + left, Paused = null }
        : item with { Paused = item.End - DateTime.UtcNow }));

    public void StartWatch() => SetWatch(new Chronometer(DateTime.UtcNow));

    public void ToggleWatch() => SetWatch(Watch is not { } watch ? null
        : watch.Paused is { } elapsed ? new Chronometer(DateTime.UtcNow - elapsed)
        : watch with { Paused = watch.Elapsed });

    public void StopWatch() => SetWatch(null);

    private void SetWatch(Chronometer? watch)
    {
        Watch = watch;
        Set(Items);
    }

    private void Set(IEnumerable<Countdown> items)
    {
        Items = [.. items.OrderBy(item => item.Paused is not null).ThenBy(item => item.End)];
        _timer.Enabled = Items.Any(item => item.Paused is null) || Watch is { Paused: null };
        Changed?.Invoke();
    }

    internal void Tick()
    {
        var finished = Items.Where(item => item.Paused is null && item.End <= DateTime.UtcNow).ToList();
        if (finished.Count > 0)
        {
            Set(Items.Except(finished));

            // Поверх игры сообщение не появится, его видно после выхода из неё, а сигнал слышен сразу
            var usual = finished.Where(item => !item.IsFocus).ToList();
            if (finished.Find(item => item.IsFocus) is { } focus)
            {
                _shell.Notice.Show(Tr("Фокус закончен"), Trf($"{TimerQuery.Describe(focus.Length)} позади. Самое время отдохнуть."));
                _shell.Island.Show(new IslandNote("фокус", Glyphs.Focus, Tr("Фокус закончен"), Seconds: 20)
                {
                    Button = Tr("Перерыв 5 мин"), Click = () => Start(TimeSpan.FromMinutes(5)),
                });
            }

            if (usual.Count > 0)
            {
                _shell.Notice.Show(Tr("Таймер"), Trf($"Прошло {string.Join(Tr(" и "), usual.Select(item => TimerQuery.Describe(item.Length)))}."));
            }

            if (!_shell.Host.IsHeadless)
            {
                _shell.Host.Background(Ring);
            }
        }
        else if (string.Join(' ', Items.Select(item => item.Left).Append(TimeSpan.FromSeconds(Math.Floor(Watch?.Elapsed.TotalSeconds ?? 0)))) is var shown && shown != _shown)
        {
            _shown = shown;
            Changed?.Invoke();
        }
    }

    private static void Ring()
    {
        var sound = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media", "Alarm01.wav");
        if (!File.Exists(sound))
        {
            SystemSounds.Exclamation.Play();
            return;
        }

        using var player = new SoundPlayer(sound);
        player.PlaySync();
    }

    public IReadOnlyList<MenuEntry> Entries() => Items.Count == 1 && Watch is null
        ? Actions(Items[0])
        :
        [
            .. Watch is { } watch
                ? (MenuEntry[])[new(watch.Paused is null ? Tr("Остановить секундомер") : Tr("Продолжить секундомер"), ToggleWatch), new(Tr("Сбросить секундомер"), StopWatch)]
                : [],
            .. Items.Select(item => new MenuEntry(Trf($"{TimerQuery.Describe(item.Length)} — осталось {QuickLook.TimeText(item.Left)}"))
            {
                Children = () => Actions(item),
            }),
        ];

    private IReadOnlyList<MenuEntry> Actions(Countdown item) =>
    [
        new(item.Paused is null ? Tr("Пауза") : Tr("Продолжить"), () => TogglePause(item.Id)),
        new(Tr("Добавить минуту"), () => Extend(item.Id, TimeSpan.FromMinutes(1))),
        new(Tr("Добавить 5 минут"), () => Extend(item.Id, TimeSpan.FromMinutes(5))),
        MenuEntry.Separator,
        new(item.IsFocus ? Tr("Закончить фокус") : Trf($"Остановить таймер на {TimerQuery.Describe(item.Length)}"), () => Cancel(item.Id)),
    ];
}

/// <summary>Включает что-нибудь на часть суток. Вмешивается только на границах: между ними решает пользователь.</summary>
/// <param name="apply">Идёт ли сейчас эта часть суток и первая ли это проверка.</param>
internal sealed class DaySchedule(Action<bool, bool> apply)
{
    private (int From, int To) _hours;
    private bool? _inside;
    private bool _forgotten;

    /// <summary>
    /// Файл со временем последнего вмешательства. С ним расписание после перезапуска программы не отменяет то,
    /// что пользователь выбрал сам уже после последней границы.
    /// </summary>
    public string? Memory { get; init; }

    /// <summary>Расписание выключили, менять ничего не нужно.</summary>
    public void Forget()
    {
        _inside = null;
        if (!_forgotten)
        {
            _forgotten = true;
            Remember(DateTime.MinValue); // когда включат снова, оно сработает сразу
        }
    }

    private DateTime? Recall()
    {
        try
        {
            return long.TryParse(File.ReadAllText(Memory!), out var ticks) ? new DateTime(ticks) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private void Remember(DateTime time)
    {
        if (Memory is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Memory)!);
            File.WriteAllText(Memory, time.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Без записи расписание после перезапуска просто сработает ещё раз
        }
    }

    public void Check(bool enabled, int from, int to, DateTime now)
    {
        if (!enabled)
        {
            if (_inside == true)
            {
                apply(false, false);
            }

            _inside = null;
            return;
        }

        var inside = DayPeriod.Contains(now, from, to);
        if (inside == _inside && _hours == (from, to))
        {
            return;
        }

        var first = _inside is null;
        (_inside, _hours, _forgotten) = (inside, (from, to), false);

        // Нет записи — программа обновилась и раньше её не вела: считаем, что расписание уже сработало
        if (first && Memory is not null && (Recall() ?? DateTime.MaxValue) >= DayPeriod.LastChange(now, from, to))
        {
            if (!File.Exists(Memory))
            {
                Remember(now);
            }

            return;
        }

        Remember(now);
        apply(inside, first);
    }
}
