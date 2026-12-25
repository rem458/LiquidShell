using System.IO;
using System.Runtime.InteropServices;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Devices;
using LiquidShell.Native.Shell;

namespace LiquidShell.App.Shell;

/// <summary>
/// Замечает то, что показывает остров: раскладку, Caps Lock, буфер обмена, микрофон, загрузки, устройства и погоду.
/// Выключенное в настройках не опрашивается, а в игре не опрашивается ничего.
/// </summary>
internal sealed class IslandSources : IDisposable
{
    private const int LowBattery = 20;

    private readonly ShellController _shell;
    private readonly ShellTimer _layoutCheck;
    private readonly ShellTimer _layoutRead;
    private readonly ShellTimer _privacy;
    private readonly ShellTimer _downloads;
    private readonly ShellTimer _devices;
    private readonly HashSet<string> _warned = [];
    private DownloadWatcher? _watcher;
    private IReadOnlyList<WirelessDevice>? _known;
    private (nint Window, int Language) _layout;
    private string? _weather;
    private bool _clipboard;

    public IslandSources(ShellController shell)
    {
        _shell = shell;
        var host = shell.Host;
        _layoutCheck = host.Every(0.05, CheckLayout); // Windows меняет раскладку сразу после отпускания клавиш
        _layoutRead = host.Every(0.25, RememberLayout); // Windows передаёт раскладку новому окну не сразу
        _privacy = host.Every(1.5, new Poller<(IReadOnlyList<CapabilityUser> Users, bool Muted)>(
            host, () => (CapabilityUse.Read(), AudioService.IsMicrophoneMuted() == true), ShowListeners).Run);
        _downloads = host.Every(0.7, ReadDownloads);
        _devices = host.Every(6, new Poller<IReadOnlyList<WirelessDevice>>(host, WirelessDevices.Read, Compare).Run);
        _layoutCheck.Enabled = _layoutRead.Enabled = _privacy.Enabled = _downloads.Enabled = _devices.Enabled = false;
        shell.Island.Window.ClipboardChanged += () => host.Guard(OnClipboard);
        shell.WeatherNow.Changed += CheckWeather;
    }

    private IslandSettings Options => _shell.Host.Settings.Shell.Island;

    /// <summary>Включает нужное. Вызывается при запуске, смене настроек и входе в игру.</summary>
    public void Apply()
    {
        var works = Options.Enabled && _shell.OwnsDesktop && !_shell.Host.IsSuspended;
        _privacy.Enabled = works && Options.Privacy;
        _devices.Enabled = works && Options.Devices;
        if (!Options.Privacy)
        {
            _shell.Island.SetListeners([], false);
        }

        if (!_devices.Enabled)
        {
            _known = null; // за это время что-то могли подключить: сообщать об этом задним числом незачем
        }

        if (works && Options.Copied && !_clipboard)
        {
            _clipboard = true;
            _shell.Island.Window.WatchClipboard();
        }

        // Загрузка может идти и во время игры, поэтому за папкой следим, пока функция включена
        if (Options is { Enabled: true, Downloads: true } && _shell.OwnsDesktop)
        {
            StartDownloads();
        }
        else if (_watcher is not null)
        {
            _watcher.Dispose();
            _watcher = null;
            _downloads.Enabled = false;
            _shell.Island.SetDownloads([]);
        }

        _layout = Layout();
    }

    // --- Раскладка ----------------------------------------------------------------

    /// <summary>Отпущена клавиша, которой переключают раскладку. Можно вызывать из любого потока.</summary>
    public void ExpectLayout() => _shell.Host.Post(() =>
    {
        if (Options is { Enabled: true, Layout: true })
        {
            _layoutCheck.Restart();
        }
    });

    public void ExpectCapsLock()
    {
        if (Options is { Enabled: true, Layout: true })
        {
            _shell.Host.Background(Keyboard.IsCapsLockOn, on => _shell.Island.Show(
                new IslandNote("caps", Glyphs.Keyboard, on ? Tr("Caps Lock включён") : Tr("Caps Lock выключен"), 1.2)));
        }
    }

    /// <summary>У другого окна может быть своя раскладка: запоминаем её, чтобы заметить следующее переключение.</summary>
    public void OnWindowChanged() => _layoutRead.Restart();

    private void RememberLayout()
    {
        _layoutRead.Enabled = false;
        _layout = Layout();
    }

    private void CheckLayout()
    {
        _layoutCheck.Enabled = false;
        var now = Layout();
        var switched = now.Window == _layout.Window && now.Language != _layout.Language && now.Language != 0;
        _layout = now; // у каждого окна своя раскладка: переход между окнами переключением не считается
        if (switched)
        {
            ShowLayout(now.Language);
        }
    }

    internal void ShowLayout(int language)
    {
        _shell.Island.Show(new IslandNote("раскладка", "", TopBar.LayoutName(language), 1));
        _shell.TopBar.Tick();
    }

    private static (nint Window, int Language) Layout()
    {
        var window = Win32.GetForegroundWindow();
        return (window, (int)Win32.GetKeyboardLayout(Win32.GetWindowThreadProcessId(window, out _)) & 0xFFFF);
    }

    // --- Буфер, микрофон, загрузки ------------------------------------------------

    private void OnClipboard()
    {
        if (!Options.Copied || _shell.Host.IsSnapshot || _shell.IsCopyQuiet)
        {
            return; // снимок экрана и цвет из пипетки показываются по-своему
        }

        var text = ClipboardWatch.Kind switch
        {
            ClipboardKind.Empty => null,
            ClipboardKind.Files => Tr("Файлы скопированы"),
            ClipboardKind.Picture => Tr("Картинка скопирована"),
            _ => Tr("Скопировано"),
        };
        if (text is not null)
        {
            _shell.Island.Show(new IslandNote("буфер", Glyphs.Check, text, 1.2) { Tint = _shell.Host.Theme.Accent });
        }
    }

    private void ShowListeners((IReadOnlyList<CapabilityUser> Users, bool Muted) state)
    {
        if (_privacy.Enabled)
        {
            _shell.Island.SetListeners(state.Users, state.Muted);
        }
    }

    private void StartDownloads()
    {
        var folder = AppCatalog.DownloadsFolder;
        if (_watcher is not null || !Directory.Exists(folder))
        {
            return;
        }

        _watcher = new DownloadWatcher(
            folder, () => _shell.Host.Post(() => _downloads.Enabled = true), done => _shell.Host.Post(() => Finish(done)));
    }

    private void ReadDownloads()
    {
        if (_watcher is null || _shell.Host.IsSuspended)
        {
            return;
        }

        _shell.Island.SetDownloads(_watcher.Read(out var any));
        _downloads.Enabled = any;
    }

    internal void Finish(Download done)
    {
        ReadDownloads();
        _shell.Island.Show(new IslandNote("загрузка", Glyphs.Download, done.Name, 7)
        {
            Tint = _shell.Host.Theme.Accent, Button = Tr("Открыть"), Click = () => _shell.Launch(done.Path),
        });
    }

    // --- Устройства и погода ----------------------------------------------------------

    /// <summary>Сравнивает устройства с прошлым разом.</summary>
    internal void Compare(IReadOnlyList<WirelessDevice> now)
    {
        var before = _known;
        _known = now;
        foreach (var device in now)
        {
            // Клавиатура и мышь засыпают и просыпаются сами: об этом сообщать незачем
            if (before is not null && device.Kind is not (WirelessKind.Keyboard or WirelessKind.Mouse) && before.All(item => item.Id != device.Id))
            {
                var charge = device is { Battery: { } level, IsRough: false } ? $", {Lang.Percent(level / 100.0)}" : "";
                _shell.Island.Show(new IslandNote("устройство", GlyphOf(device.Kind), Trf($"{device.Name} — подключено{charge}"), 3));
            }

            if (device.Battery > LowBattery + 10)
            {
                _warned.Remove(device.Id);
            }
            else if (device.Battery is { } low and <= LowBattery && _warned.Add(device.Id))
            {
                _shell.Island.Show(new IslandNote("заряд", GlyphOf(device.Kind), device.IsRough ? Trf($"{device.Name}: заряд кончается") : Trf($"{device.Name}: заряд {low} %"), 5)
                {
                    Tint = Theme.Rgb(0xFF453A),
                });
            }
        }

        foreach (var device in (before ?? []).Where(item => item.Kind is not (WirelessKind.Keyboard or WirelessKind.Mouse) && now.All(other => other.Id != item.Id)))
        {
            _shell.Island.Show(new IslandNote("устройство", GlyphOf(device.Kind), Trf($"{device.Name} — отключено"), 2));
        }
    }

    public static string GlyphOf(WirelessKind kind) => kind switch
    {
        WirelessKind.Headphones => Glyphs.Headphones,
        WirelessKind.Speaker => Glyphs.Speaker,
        WirelessKind.Keyboard => Glyphs.Keyboard,
        WirelessKind.Mouse => Glyphs.Mouse,
        WirelessKind.Gamepad => Glyphs.Gamepad,
        _ => Glyphs.Bluetooth,
    };

    /// <summary>Сообщает, когда погода сменилась, например начался дождь.</summary>
    private void CheckWeather()
    {
        if (_shell.WeatherNow.Report is not { } report)
        {
            _weather = null;
            return;
        }

        var (symbol, text) = Weather.Describe(report.Code, report.IsDay);
        var changed = _weather is not null && _weather != text;
        _weather = text;
        if (changed && Options.Weather)
        {
            _shell.Island.Show(new IslandNote("погода", symbol, $"{text}, {Weather.Degrees(report.Temperature)}", 5));
        }
    }

    public void Dispose() => _watcher?.Dispose();
}