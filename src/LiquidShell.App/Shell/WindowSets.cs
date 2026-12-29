using LiquidShell.Core.WindowSets;
using LiquidShell.Native;
using LiquidShell.Native.Windows;

namespace LiquidShell.App.Shell;

/// <summary>
/// Наборы окон: запоминает, какие программы открыты и где стоят, и возвращает всё одной командой.
/// Окна, которых в наборе нет, не трогает.
/// </summary>
internal sealed class WindowSets
{
    private static readonly TimeSpan Tail = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(25);

    private readonly ShellController _shell;
    private readonly ShellTimer _watch;
    private readonly HashSet<nint> _placed = [];
    private readonly HashSet<string> _opened = new(StringComparer.OrdinalIgnoreCase);
    private List<SavedWindow> _waiting = [];
    private WindowSet? _set;
    private DateTime _deadline;
    private bool _busy;

    public WindowSets(ShellController shell, string? path)
    {
        _shell = shell;
        Book = new WindowSetBook(path);
        _watch = shell.Host.Every(0.4, Watch);
        _watch.Enabled = false;
    }

    public WindowSetBook Book { get; }

    /// <summary>Сколько окон ещё не открылось.</summary>
    internal int Waiting => _waiting.Count;

    /// <summary>Действия с настоящими окнами: тесты подставляют свои.</summary>
    internal Func<IReadOnlyList<OpenWindow>>? ReadOpen { get; set; }

    internal Action<nint, NativeRect, bool, bool> Move { get; set; } = WindowPlacement.Apply;

    internal Action<string, string?>? Start { get; set; }

    private WindowPlace Screen => _shell.Host.Screen is var screen ? new(screen.Left, screen.Top, screen.Width, screen.Height) : default;

    /// <summary>Запоминает открытые окна под этим названием.</summary>
    public void Remember(string name)
    {
        var (lookup, recent, screen) = (_shell.Apps.ReadNow(), _shell.RecentWindows.ToList(), Screen);
        _shell.Host.Background(
            () =>
            {
                var folders = WindowPlacement.Folders();
                return (List<SavedWindow>)[.. lookup
                    .SelectMany(app => app.Windows.Select(window => (app.App, window.Handle)))
                    .Where(item => item.App.Id != ShellController.UnknownApp)
                    .OrderBy(item => recent.IndexOf(item.Handle) is var index && index < 0 ? int.MaxValue : index)
                    .Select(item =>
                    {
                        var place = WindowPlacement.Read(item.Handle);
                        return new SavedWindow(
                            item.App.Id, item.App.Name, new WindowPlace(place.Left, place.Top, place.Width, place.Height),
                            WindowPlacement.IsMaximized(item.Handle), Win32.IsIconic(item.Handle), folders.GetValueOrDefault(item.Handle));
                    })
                    .Where(window => window.Place is { Width: > 0, Height: > 0 })];
            },
            windows => Remember(new WindowSet(name, screen, windows)));
    }

    internal void Remember(WindowSet set)
    {
        if (set.Windows.Count == 0)
        {
            Tell(Tr("Открытых окон нет"), Glyphs.Warning);
            return;
        }

        Book.Set(set);
        Tell(Trf($"«{set.Name}»: {CountText(set.Windows.Count)}"), Glyphs.Check);
    }

    public void Remove(string name) => Book.Remove(name);

    /// <summary>«1 окно», «3 окна», «12 окон».</summary>
    internal static string CountText(int count) => $"{count} {Plural(count, "окно", "окна", "окон")}";

    /// <summary>Открывает недостающие программы и расставляет окна.</summary>
    public void Restore(WindowSet set)
    {
        _placed.Clear();
        _opened.Clear();
        _busy = false;
        (_set, _waiting, _deadline) = (set, [], DateTime.UtcNow + Patience);
        Read(open =>
        {
            if (_set != set)
            {
                return; // тем временем попросили другой набор
            }

            var plan = WindowPlan.Create(set.Windows, open);
            Put(plan);
            _waiting = [.. plan.Missing];
            foreach (var window in WindowPlan.Launches(plan.Missing, open))
            {
                Launch(window);
            }

            if (_waiting.Count == 0)
            {
                Finish();
                return;
            }

            Tell(Trf($"Открываю «{set.Name}»"), Glyphs.Layout, 6);
            _watch.Enabled = true;
        });
    }

    private void Launch(SavedWindow window)
    {
        var (location, arguments) = window.Folder is { } folder
            ? ("explorer.exe", folder.StartsWith("::", StringComparison.Ordinal) ? "shell:" + folder : $"\"{folder}\"")
            : (_shell.Apps.Find(window.App)?.Location ?? window.App, (string?)null);
        if (Start is { } start)
        {
            start(location, arguments);
            return;
        }

        if (window.Folder is null)
        {
            _shell.Dock.Bounce(window.App);
        }

        _shell.Launch(location, arguments);
    }

    /// <summary>Программы открываются в разное время: каждое новое окно сразу встаёт на своё место.</summary>
    internal void Watch()
    {
        if (_busy)
        {
            return;
        }

        if (_waiting.Count == 0 || DateTime.UtcNow > _deadline || _shell.Host.IsSuspended)
        {
            Finish();
            return;
        }

        _busy = true;
        Read(open =>
        {
            _busy = false;
            var plan = WindowPlan.Create(_waiting, open.Where(window => !_placed.Contains(window.Handle)));
            Put(plan);
            _waiting = [.. plan.Missing];
            if (_waiting.TrueForAll(window => window.Folder is null && _opened.Contains(window.App)))
            {
                // Все программы уже здесь, не хватает только их вторых окон: долго ждать незачем
                var soon = DateTime.UtcNow + Tail;
                _deadline = soon < _deadline ? soon : _deadline;
            }
        });
    }

    private void Put(WindowPlan plan)
    {
        foreach (var (handle, window) in plan.Found)
        {
            _placed.Add(handle);
            _opened.Add(window.App);
            var place = WindowPlan.Fit(window.Place, _set!.Screen, Screen);
            Move(
                handle, new NativeRect { Left = place.Left, Top = place.Top, Right = place.Left + place.Width, Bottom = place.Top + place.Height },
                window.Maximized, window.Minimized);
        }
    }

    private void Read(Action<IReadOnlyList<OpenWindow>> done)
    {
        if (ReadOpen is { } read)
        {
            done(read());
            return;
        }

        var running = _shell.Apps.ReadNow();
        var windows = running.SelectMany(app => app.Windows.Select(window => new OpenWindow(window.Handle, app.App.Id))).ToList();
        if (_set!.Windows.All(window => window.Folder is null))
        {
            done(windows);
            return;
        }

        _shell.Host.Background(WindowPlacement.Folders, folders => done(
            [.. windows.Select(window => window with { Folder = folders.GetValueOrDefault(window.Handle) })]), () => _busy = false);
    }

    private void Finish()
    {
        _watch.Enabled = false;
        if (_set is not { } set)
        {
            return;
        }

        _set = null;
        // Программа могла открыть одно окно вместо двух: это не неудача
        var missing = _waiting.Where(window => window.Folder is not null || !_opened.Contains(window.App)).Select(window => window.Name).Distinct().ToList();
        _waiting = [];
        Tell(missing.Count == 0 ? Trf($"«{set.Name}» на месте") : Trf($"«{set.Name}»: не дождался {string.Join(", ", missing.Take(2))}"), missing.Count == 0 ? Glyphs.Check : Glyphs.Warning, missing.Count == 0 ? 2 : 5);
    }

    private void Tell(string text, string glyph, double seconds = 2.5)
    {
        if (_shell.Host.Settings.Shell.Island.Enabled)
        {
            _shell.Island.Show(new IslandNote("набор", glyph, text, seconds) { Tint = _shell.Host.Theme.Accent });
        }
        else
        {
            _shell.Notice.Show(Tr("Наборы окон"), text);
        }
    }

    /// <summary>Пункты меню капли.</summary>
    public IReadOnlyList<MenuEntry> Entries() =>
    [
        .. Book.Items.Select(set => new MenuEntry(set.Name)
        {
            Children = () =>
            [
                new(Tr("Открыть"), () => Restore(set)),
                new(Tr("Запомнить заново"), () => Remember(set.Name)),
                MenuEntry.Separator,
                new(Tr("Удалить набор"), () => Remove(set.Name)),
            ],
        }),
        .. Book.Items.Count > 0 ? (MenuEntry[])[MenuEntry.Separator] : [],
        new(Tr("Запомнить открытые окна…"), () => _shell.OpenSearch(Tr("запомнить окна как") + " ")),
    ];
}
