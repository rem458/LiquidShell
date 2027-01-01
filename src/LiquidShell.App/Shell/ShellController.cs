using System.IO;
using LiquidShell.App.Setup;
using LiquidShell.Core.Safety;
using LiquidShell.Core.Search;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Devices;
using LiquidShell.Native.Shell;
using LiquidShell.Native.Windows;
using LiquidShell.Rendering.Composition;
using Microsoft.Win32;
using StockNotifications = LiquidShell.Native.Shell.Notifications;

namespace LiquidShell.App.Shell;

/// <summary>
/// Собирает оболочку целиком: создаёт панели, опрашивает систему и связывает
/// их между собой. Всё, кроме конструктора, <see cref="Start"/>, <see cref="Update"/>
/// и <see cref="Dispose"/>, выполняется в потоке оболочки.
/// </summary>
internal sealed class ShellController : IDisposable
{
    private readonly SessionJournal _journal;
    private readonly Action<AppSettings> _save;
    private readonly Action<string> _log;
    private readonly Poller<AudioState> _audioPoller;
    private readonly Poller<NetworkState> _networkPoller;
    private readonly ValueSender _volumeSender;
    private readonly List<nint> _recent = [];
    private KeyboardHook? _keys;
    private DesktopMouseHook? _mouse;
    private DesktopSelection? _selection;
    private DaySchedule _darkness = null!;
    private DaySchedule _silence = null!;
    private ShellTimer? _cursorTimer;
    private bool _cursors;
    private DateTime _quietSettles;
    private ShellTimer? _saveTimer;
    private IReadOnlyList<string> _taskbarPins = [];
    private IReadOnlyList<string>? _defaultPins;
    private nint _activeWindow;
    private string _activeName = "";
    private nint _taskbar;
    private bool _taskbarHidden;
    private bool _taskbarRevealed;
    private double _taskbarIdle;
    private int _edgeAttempts;
    private DateTime _nextUpdateCheck;
    private Version? _toldVersion;
    private DateTime _volumeHeldUntil;
    private DateTime _copyQuietUntil;
    private volatile bool _disposed;
    private OverlayWindow? _launcher;
    private HotCorners _corners = null!;
    private string[]? _downloads;
    private ShellTimer? _launcherTimer;

    /// <param name="save">Сохраняет настройки на диск.</param>
    /// <param name="ownsDesktop">
    /// Занимать края экрана, прятать панель задач и перехватывать клавиши.
    /// Тесты передают false, чтобы не трогать рабочий стол.
    /// </param>
    /// <param name="headless">Не показывать окна панелей.</param>
    public ShellController(
        AppSettings settings, SessionJournal journal, Action<AppSettings> save, Action<string> log, bool ownsDesktop,
        bool headless = false)
    {
        _journal = journal;
        _save = save;
        _log = log;
        OwnsDesktop = ownsDesktop;
        Host = new ShellHost(settings, log) { IsHeadless = headless };
        Host.Failed += () => QuitRequested?.Invoke();
        Apps = new AppRegistry(Host);
        _audioPoller = new Poller<AudioState>(Host, AudioService.GetState, SetAudio);
        _networkPoller = new Poller<NetworkState>(Host, NetworkService.GetState, state =>
        {
            if (Network != state)
            {
                Network = state;
                StateChanged?.Invoke();
            }
        });
        _volumeSender = new ValueSender(Host, AudioService.SetVolume);
    }

    public ShellHost Host { get; }

    public bool OwnsDesktop { get; }

    public AppRegistry Apps { get; }

    public Popups Popups { get; private set; } = null!;

    public TopBar TopBar { get; private set; } = null!;

    public Dock Dock { get; private set; } = null!;

    public NotificationPanel Notifications { get; private set; } = null!;

    public ControlCenter ControlCenter { get; private set; } = null!;

    public Launchpad Launchpad { get; private set; } = null!;

    public SearchPanel Search { get; private set; } = null!;

    public ClipboardPanel Clipboard { get; private set; } = null!;

    public ToastPanel Toasts { get; private set; } = null!;

    public VolumeIndicator Volume { get; private set; } = null!;

    public DesktopMenu DesktopMenu { get; private set; } = null!;

    public WindowEffects Effects { get; private set; } = null!;

    public WindowSwitcher Switcher { get; private set; } = null!;

    public WindowOverview Overview { get; private set; } = null!;

    public SnapAssist Snap { get; private set; } = null!;

    public QuickLook Look { get; private set; } = null!;

    public MediaModel Media { get; private set; } = null!;

    public PlayerPanel Player { get; private set; } = null!;

    public FolderStack Stack { get; private set; } = null!;

    public TrayPanel TrayPanel { get; private set; } = null!;

    /// <summary>Значки фоновых программ; null, если ими занимается стандартная панель задач.</summary>
    public TrayHost? Tray { get; private set; }

    public Widgets Widgets { get; private set; } = null!;

    public WeatherModel WeatherNow { get; private set; } = null!;

    public WeatherPanel WeatherPanel { get; private set; } = null!;

    public SongLyrics Lyrics { get; private set; } = null!;

    public Island Island { get; private set; } = null!;

    public IslandSources Sources { get; private set; } = null!;

    public ColorPicker Picker { get; private set; } = null!;

    public Badges Badges { get; private set; } = null!;

    /// <summary>Скопированное сейчас уже показано, второго сообщения не нужно.</summary>
    public bool IsCopyQuiet => DateTime.UtcNow < _copyQuietUntil;


    public Countdowns Timers { get; private set; } = null!;

    public Agenda Agenda { get; private set; } = null!;

    public FocusMode Focus { get; private set; } = null!;

    /// <summary>Файл с делами. Без него они живут, пока работает программа.</summary>
    public string? AgendaFile { get; init; }

    /// <summary>Файл с наборами окон.</summary>
    public string? WindowSetsFile { get; init; }

    /// <summary>Файл с местами значков рабочего стола. Без него значки остаются, куда их поставит Windows.</summary>
    public string? IconsFile { get; init; }

    /// <summary>Программу запустили вручную, а не вместе с Windows.</summary>
    public bool StartedByUser { get; init; }

    public IconKeeper? Icons { get; private set; }

    /// <summary>Файл с заметками. Без него они живут, пока работает программа.</summary>
    public string? NotesFile { get; init; }

    /// <summary>Обновления программы; null, если их не бывает.</summary>
    public Updater? Updates { get; init; }

    public Screenshots Shots { get; private set; } = null!;

    /// <summary>Снег, гирлянда, отсчёт и салют.</summary>
    public Festive Festive { get; private set; } = null!;

    public Sounds Sounds { get; private set; } = null!;

    public NotesPanel Notes { get; private set; } = null!;

    public WindowSets WindowSets { get; private set; } = null!;

    public ClockScreen ClockScreen { get; private set; } = null!;

    public TimedWallpaper Wallpapers { get; private set; } = null!;

    private string _wallpaper = "";

    public Recording Recording { get; private set; } = null!;

    public SystemMenu SystemMenu { get; private set; } = null!;

    public AboutPanel About { get; private set; } = null!;

    /// <summary>Включён ли в Windows режим «Не беспокоить».</summary>
    public bool IsQuiet { get; private set; }

    /// <summary>Послушалась ли Windows при замене курсоров.</summary>
    public bool AreCursorsApplied { get; private set; } = true;

    public NoticePanel Notice { get; private set; } = null!;

    public SelfCheck? Check { get; private set; }

    /// <summary>Где расписание темы помнит своё последнее вмешательство. Без файла оно срабатывает при каждом запуске.</summary>
    public string? ThemeMemory { get; init; }

    internal SessionJournal Journal => _journal;

    /// <summary>Панель задач спрятана или прятать её сейчас не нужно.</summary>
    public bool IsTaskbarHandled => !_taskbarHidden || _taskbarRevealed || TaskbarController.Find() is var bar && (bar == 0 || !Win32.IsWindowVisible(bar));

    /// <summary>Папки в Dock.</summary>
    public IReadOnlyList<string> DockFolders => Host.Settings.Shell.DockFolders ?? (_downloads ??= [AppCatalog.DownloadsFolder]);

    /// <summary>Окна в порядке последнего использования.</summary>
    public IReadOnlyList<nint> RecentWindows => _recent;

    public AudioState Audio { get; private set; } = new(false, 0f, true, "");

    public NetworkState Network { get; private set; } = new(NetworkKind.None, Tr("Нет подключения"), 0);

    /// <summary>Занято ли сочетание для поиска другой программой.</summary>
    public bool IsSearchHotkeyBusy { get; private set; }

    /// <summary>Закреплённые в Dock программы.</summary>
    public IReadOnlyList<string> PinnedApps => Host.Settings.Shell.Pinned ?? _defaultPins ?? [];

    /// <summary>Изменились звук или сеть.</summary>
    public event Action? StateChanged;

    /// <summary>Пользователь открывает настройки. Вызывается в потоке оболочки.</summary>
    public event Action? SettingsRequested;

    /// <summary>После закрытия программу нужно запустить снова.</summary>
    public bool RestartRequested { get; private set; }

    /// <summary>Программу нужно закрыть. Вызывается в потоке оболочки.</summary>
    public event Action? QuitRequested;

    /// <summary>Панель задач снова нужна пользователю. Вызывается в потоке оболочки.</summary>
    public event Action? TaskbarNeeded;

    /// <summary>Настройки применены. Вызывается в потоке оболочки.</summary>
    public event Action<AppSettings>? SettingsApplied;

    public void Start() => Host.Start(Build, Release);

    /// <summary>Меняет настройки. Можно вызывать из любого потока.</summary>
    public void Update(Func<AppSettings, AppSettings> change) => Host.Post(() =>
    {
        var before = Host.Settings;
        var settings = change(before).Normalized();
        if (settings == before)
        {
            return;
        }

        Host.Apply(settings);
        if (before.Shell != settings.Shell || before.Dock != settings.Dock || before.TopBar != settings.TopBar)
        {
            TopBar.Place();
            Dock.ApplySettings();
            Launchpad.Refresh();
        }

        ApplyKeys();
        ApplyTaskbar();
        Icons?.Apply();
        CheckSchedules();
        CheckPower();
        Focus.Refresh();
        SettingsApplied?.Invoke(settings);
        _saveTimer!.Restart(); // ползунок меняет значение десятки раз в секунду, на диск пишем последнее
    });

    /// <summary>Создаёт панели. Вызывается в потоке оболочки.</summary>
    public void Build()
    {
        Popups = new Popups(Host);
        Media = new MediaModel(Host);
        WeatherNow = new WeatherModel(Host);
        Badges = new Badges(this);
        Lyrics = new SongLyrics(this);
        Timers = new Countdowns(this);
        Agenda = new Agenda(this, AgendaFile);
        Sounds = new Sounds(this);
        Snap = new SnapAssist(this); // раньше остальных: подсказка лежит под всеми панелями
        Festive = new Festive(this);
        Wallpapers = new TimedWallpaper(this, _journal);
        if (!Host.IsHeadless)
        {
            _wallpaper = Wallpaper.Stamp();
            Host.Every(2, WatchWallpaper);
        }

        Notice = new NoticePanel(Host);
        TrayPanel = new TrayPanel(this);
        Notifications = new NotificationPanel(this);
        ControlCenter = new ControlCenter(this);
        TopBar = new TopBar(this);
        Dock = new Dock(this);
        Effects = new WindowEffects(this);
        Launchpad = new Launchpad(this);
        Notes = new NotesPanel(this, NotesFile);
        SystemMenu = new SystemMenu(this);
        About = new AboutPanel(this);
        Recording = new Recording(this);
        Recording.Changed += () =>
        {
            Island.Refresh();
            TopBar.Invalidate();
        };
        WindowSets = new WindowSets(this, WindowSetsFile);
        Search = new SearchPanel(this);
        Switcher = new WindowSwitcher(this);
        Clipboard = new ClipboardPanel(this);
        Volume = new VolumeIndicator(this);
        Toasts = new ToastPanel(this);
        DesktopMenu = new DesktopMenu(this);
        Overview = new WindowOverview(this);
        Look = new QuickLook(this);
        Player = new PlayerPanel(this);
        Stack = new FolderStack(this);
        Widgets = new Widgets(this);
        Shots = new Screenshots(this);
        WeatherPanel = new WeatherPanel(this);
        Picker = new ColorPicker(this);
        ClockScreen = new ClockScreen(this);
        Island = new Island(this);
        Sources = new IslandSources(this);
        Focus = new FocusMode(this);
        _corners = new HotCorners(Host, RunCorner);
        _darkness = new DaySchedule((dark, _) =>
        {
            if (AppearanceService.IsDark != dark)
            {
                Host.Background(() => AppearanceService.SetDark(dark));
            }
        }) { Memory = ThemeMemory };
        _silence = new DaySchedule((quiet, first) =>
        {
            if (quiet || !first)
            {
                SetQuiet(quiet, bySchedule: true); // при запуске днём чужой выбор не отменяем
            }
        });

        Apps.Changed += OnAppsChanged;
        Media.Changed += TopBar.Invalidate;
        Timers.Changed += TopBar.Invalidate;
        WeatherNow.Changed += TopBar.Invalidate;
        StateChanged += TopBar.Invalidate;
        StateChanged += ControlCenter.Refresh;
        Host.DisplayChanged += OnDisplayChanged;
        Host.SnapshotEnded += OnSnapshotEnded;
        Host.Calmed += () => Notice.Show(
            Tr("Сбой видеокарты"), Tr("Драйвер видеокарты несколько раз перезапустился. Чтобы меньше его нагружать, живое стекло выключено до следующего запуска LiquidShell."));
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;

        _saveTimer = Host.Every(0.8, SaveSettings);
        _saveTimer.Enabled = false;
        if (OwnsDesktop && IconsFile is not null)
        {
            Icons = new IconKeeper(this, IconsFile, StartedByUser, _log);
            Icons.Begin();
            Host.Every(1, Icons.Check);
        }

        ApplyTaskbar();
        TopBar.Open();
        Dock.Open();

        // Сначала закреплённое на панели задач: из него при первом запуске собирается Dock
        Host.Background(
            AppCatalog.TaskbarPins,
            pins =>
            {
                _taskbarPins = pins;
                Apps.Load();
            },
            Apps.Load);
        Host.Every(1, () => Poll(_audioPoller.Run));
        Host.Every(4, () => Poll(_networkPoller.Run));
        Host.Every(5, () => Poll(Apps.Refresh)); // подстраховка на случай пропущенного события
        Host.Every(0.25, WatchTaskbar);
        Host.Every(2, CheckDesktop);
        Host.Every(30, Host.ReleaseUnused);
        Host.Every(10, CheckSchedules);
        Host.Every(5, CheckPower);
        if (OwnsDesktop)
        {
            _keys = new KeyboardHook(new KeyboardActions(
                () => Host.Post(ToggleLaunchpad),
                BeginSnapshot,
                () => PostIfResponsive(() => TogglePopup(ControlCenter, "пункт")),
                command => PostIfResponsive(() => Switcher.Handle(command)),
                () => PostIfResponsive(ToggleClipboard),
                () => PostIfResponsive(() => TogglePopup(Notifications, "часы")),
                key => PostIfResponsive(() => ChangeVolumeBy(key)),
                () => PostIfResponsive(ToggleOverview),
                () => PostIfResponsive(Look.Peek),
                () => Host.Post(() => Effects.Expect(Win32.GetForegroundWindow())),
                () => Sources.ExpectCapsLock(), () => Sources.ExpectLayout(), () => PostIfResponsive(PickColor),
                number => PostIfResponsive(() => Dock.Press(number)), () => PostIfResponsive(ToggleSearch),
                () => PostIfResponsive(ToggleNotes), () => PostIfResponsive(Recording.Toggle)));
            _selection = new DesktopSelection(() => Host.Post(ClosePanels), _log);
            _mouse = new DesktopMouseHook(point => PostIfResponsive(() => DesktopMenu.Show(point)), _selection, point => Host.Post(() => Effects.ExpectAt(point)));
            _cursorTimer = Host.Every(1, ReplaceCursors);
            _cursorTimer.Enabled = false;
            Check = new SelfCheck(this, AppPaths.Health, _log);
            _nextUpdateCheck = DateTime.UtcNow.AddMinutes(2); // при входе в Windows и без того много работы
            Host.Every(30, CheckUpdates);
        }

        ApplyKeys();
        Host.ReadTint();
        _log("Оболочка запущена");
    }

    private void CheckUpdates()
    {
        if (Updates is not { IsEnabled: true } updates || !Host.Settings.Shell.CheckUpdates || Host.IsSuspended || DateTime.UtcNow < _nextUpdateCheck)
        {
            return;
        }

        _nextUpdateCheck = DateTime.UtcNow.AddHours(24);
        updates.DeleteInstalled();
        _ = CheckAsync();

        async Task CheckAsync()
        {
            await updates.CheckAsync(byUser: false).ConfigureAwait(false);
            if (updates.State is { Step: UpdateStep.Available, Release: { } release })
            {
                Host.Post(() =>
                {
                    if (_toldVersion != release.Version)
                    {
                        _toldVersion = release.Version;
                        Notice.Show(Tr("Обновление"), Trf($"Вышла версия {release.Version}. Поставить её можно в настройках, в разделе «О программе»."));
                    }
                });
            }
        }
    }

    private void Release()
    {
        SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
        Icons?.Finish();
        _keys?.Dispose();
        _mouse?.Dispose();
        _selection?.Dispose();
        Tray?.Dispose();
        _launcher?.Dispose();
        Media.Dispose();
        Sources.Dispose();
        Island.StopSound();
        ReturnMicrophones();
        Effects.Dispose();
        Festive.Dispose();
        Recording.Dispose();
        Focus.Dispose();
        ReturnSnap();
        ReturnCursors();
        if (_journal.QuietStarted && StockNotifications.SetDoNotDisturb(false))
        {
            _journal.ForgetQuiet();
        }

        if (_saveTimer is { Enabled: true })
        {
            SaveSettings();
        }
    }

    /// <summary>В игре панелей на экране нет, готовить к снимку нечего.</summary>
    private void BeginSnapshot()
    {
        if (!Host.IsSuspended)
        {
            Host.BeginSnapshot();
        }
    }

    /// <summary>Забирает нажатие у Windows, только если есть кому его обработать.</summary>
    private bool PostIfResponsive(Action action)
    {
        if (!Host.IsResponsive)
        {
            return false;
        }

        Host.Post(action);
        return true;
    }

    public void SetPreviewing(bool previewing) => _keys?.SetPreviewing(previewing);

    /// <summary>Выбор в переключателе закончен.</summary>
    public void EndSwitch() => _keys?.EndSwitch();

    private void Poll(Action action)
    {
        if (!Host.IsSuspended)
        {
            action();
        }
    }

    private void SaveSettings()
    {
        _saveTimer!.Enabled = false;
        _save(Host.Settings);
    }

    private void OnDisplayChanged()
    {
        ClosePanels();
        Switcher.Cancel();
        TopBar.Place();
        Dock.Place();
        Widgets.Place();
        Festive.Apply();
        Wallpapers.Apply();
        Notes.Place();
        Island.Refresh();
        if (_cursors)
        {
            _cursorTimer!.Restart(); // размер курсора зависит от масштаба экрана
        }
    }

    /// <summary>О картинке, поставленной через параметры или другой программой, Windows сообщает не всегда: смотрим сами.</summary>
    private void WatchWallpaper()
    {
        if (!Host.IsSuspended && Wallpaper.Stamp() is var stamp && stamp != _wallpaper)
        {
            RefreshWallpaper();
        }
    }

    private void RefreshWallpaper()
    {
        _wallpaper = Wallpaper.Stamp();
        Host.RefreshWallpaper();
        Host.ReadTint();
    }

    private void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (e.Category is UserPreferenceCategory.Mouse or UserPreferenceCategory.General or UserPreferenceCategory.Accessibility)
        {
            Host.Post(() =>
            {
                if (_cursors)
                {
                    _cursorTimer!.Restart(); // вместе с темой Windows могла вернуть свои курсоры
                }
            });
        }

        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Desktop)
        {
            Host.Post(() =>
            {
                RefreshWallpaper();
                Host.Apply(Host.Settings); // сменилась тема или обои
            });
        }
    }

    // --- Окна ---------------------------------------------------------------

    /// <summary>Активным стало другое окно.</summary>
    public void SetActiveWindow(nint window)
    {
        if (ScreenshotTools.Owns(window))
        {
            Host.BeginSnapshot();
            if (ScreenshotTools.IsOverlay(window))
            {
                return; // на снимке должно остаться название программы, а не «Ножницы»
            }
        }

        if (Host.IsSnapshot && WindowInspector.IsApplicationWindow(window))
        {
            CloseLaunchpad();
            Search.Close();
            Clipboard.Close();
            Overview.Close();
        }

        if (OwnsDesktop && Host.Settings.Shell.ReplaceQuickSettings && QuickSettings.Owns(window))
        {
            QuickSettings.Close();
            Popups.Open(ControlCenter, "пункт");
            return;
        }

        _activeWindow = window;
        Dock.Answer(window);
        Focus.Follow(window);
        Remember(window);
        Apps.Refresh();
        UpdateActive();
        Widgets.CheckLayer();
    }

    private void Remember(nint window)
    {
        const int limit = 100;
        if (window != 0 && !WindowInspector.IsShellOrOwn(window))
        {
            _recent.Remove(window);
            _recent.Insert(0, window);
            if (_recent.Count > limit)
            {
                _recent.RemoveAt(limit);
            }
        }
    }

    /// <summary>Launchpad и поиск на время снимка теряли фокус, но не закрывались.</summary>
    private void OnSnapshotEnded()
    {
        GlassPanel? panel = Launchpad.IsOpen ? Launchpad : Search.IsOpen ? Search : Clipboard.IsOpen ? Clipboard : Overview.IsOpen ? Overview : Shots.Editor.IsOpen ? Shots.Editor : null;
        if (panel is not null)
        {
            WindowActions.TakeForeground(panel.Window.Input);
        }
    }

    private void OnAppsChanged()
    {
        _defaultPins ??= Apps.Installed.Count > 0 ? CreateDefaultPins() : null;
        UpdateActive();
    }

    private void UpdateActive()
    {
        var window = WindowInspector.IsShellOrOwn(_activeWindow) || !WindowInspector.IsShown(_activeWindow) ? 0 : _activeWindow;
        var name = window == 0 ? Tr("Рабочий стол") : Apps.OwnerOf(window)?.Name ?? WindowActions.Title(window);
        if (name.Length == 0)
        {
            name = Tr("Программа");
        }

        if (name != _activeName || window != TopBar.ActiveWindow)
        {
            _activeName = name;
            TopBar.SetActive(window, name);
            Sources.OnWindowChanged();
        }
    }

    /// <summary>Сами действия: тесты подставляют свои, чтобы не трогать чужие окна.</summary>
    internal Action<nint> RunActivate { get; set; } = WindowActions.Activate;

    internal Action<nint> RunMinimize { get; set; } = WindowActions.MinimizeWindow;

    internal Action<nint> RunClose { get; set; } = WindowActions.CloseWindow;

    /// <summary>Выводит окно вперёд. Свёрнутое вылетает из Dock.</summary>
    public void ActivateWindow(nint window) => Effects.Restore(window, () => RunActivate(window));

    /// <summary>Переходит к окну по Alt+Tab: оно плавно выходит вперёд.</summary>
    public void SwitchTo(nint window) => Effects.Switch(window, () => RunActivate(window));

    public void MinimizeWindow(nint window) => Effects.Minimize(window, () => RunMinimize(window));

    /// <summary>Просит окно закрыться. Программа может отказаться или спросить о сохранении.</summary>
    public void CloseWindow(nint window) => Effects.Close(window, () => RunClose(window));

    public void MinimizeOthers(RunningApp? except)
    {
        foreach (var window in Apps.Running.Where(app => app != except).SelectMany(app => app.Windows))
        {
            WindowActions.MinimizeWindow(window.Handle);
        }
    }

    /// <summary>Полноэкранная программа заняла основной монитор или освободила его.</summary>
    public void SetFullscreen(bool fullscreen)
    {
        if (fullscreen)
        {
            Effects.Stop();
            ClosePanels();
            Volume.Close();
            Picker.Close();
            ClockScreen.Close();
            Switcher.Cancel();
            Snap.Stop();
            Shots.Thumbnail.Close();
        }

        Host.SetSuspended(fullscreen);
        Focus.Refresh();
        ApplyKeys();
        Island.Refresh();
    }

    // --- Панели -------------------------------------------------------------

    /// <summary>Закрывает всё, что открыто поверх окон.</summary>
    public void ClosePanels()
    {
        Dock.ClosePreviews();
        Popups.CloseAll();
        CloseLaunchpad();
        Search.Close();
        Clipboard.Close();
        Overview.Close();
    }

    /// <summary>Обзор всех открытых окон.</summary>
    public void ToggleOverview()
    {
        if (Overview.IsOpen)
        {
            Overview.Dismiss();
            return;
        }

        if (Host.IsSuspended)
        {
            return;
        }

        ClosePanels();
        Overview.Open();
        Dock.Window.BringToFront();
    }

    private void RunCorner(CornerAction action)
    {
        switch (action)
        {
            case CornerAction.Overview:
                ToggleOverview();
                break;
            case CornerAction.Desktop:
                ToggleDesktop();
                break;
            case CornerAction.Launchpad:
                ToggleLaunchpad();
                break;
            case CornerAction.Notifications:
                TogglePopup(Notifications, "часы");
                break;
            case CornerAction.LockScreen:
                LockScreen();
                break;
            case CornerAction.ClockScreen:
                ClockScreen.Open();
                break;
        }
    }

    public void TogglePopup(GlassPanel panel, object source)
    {
        if (panel.IsOpen)
        {
            Popups.CloseAll();
        }
        else
        {
            Popups.Open(panel, source);
        }
    }

    public void ToggleLaunchpad()
    {
        Popups.CloseAll();
        Search.Close();
        Overview.Close();
        Launchpad.Toggle();
        if (Launchpad.IsOpen)
        {
            Dock.Window.BringToFront(); // Dock остаётся поверх, как в macOS
        }
    }

    public void CloseLaunchpad(bool except = false)
    {
        if (!except)
        {
            Launchpad.Close();
        }
    }

    /// <summary>Открывает поиск с уже начатой фразой.</summary>
    public void OpenSearch(string text)
    {
        ClosePanels();
        Search.Open();
        Search.Type(text);
    }

    public void ToggleSearch()
    {
        Popups.CloseAll();
        CloseLaunchpad();
        Overview.Close();
        Search.Toggle();
    }

    public void ToggleNotes()
    {
        ClosePanels();
        Notes.Toggle();
    }

    public void ToggleClipboard()
    {
        if (Clipboard.IsOpen)
        {
            Clipboard.Close();
            return;
        }

        ClosePanels();
        Clipboard.Open();
    }

    /// <summary>Установленная программа или её заготовка, если она не из списка «Пуска».</summary>
    public InstalledApp AppOf(string? id, string name) =>
        (string.IsNullOrEmpty(id) ? null : Apps.Find(id))
        ?? Apps.Installed.FirstOrDefault(app => string.Equals(app.Name, name, StringComparison.CurrentCultureIgnoreCase))
        ?? new InstalledApp(string.IsNullOrEmpty(id) ? UnknownApp : id, name, null);

    /// <summary>Вместо имени программы, о которой известно только название: ни значка, ни запуска у неё нет.</summary>
    public const string UnknownApp = "LiquidShell.Unknown";

    public void OpenSettings()
    {
        CloseLaunchpad();
        SettingsRequested?.Invoke();
    }

    public void Quit() => QuitRequested?.Invoke();

    /// <summary>Просит закрыть программу и запустить её снова.</summary>
    public void Restart()
    {
        RestartRequested = true;
        Quit();
    }

    public void Launch(InstalledApp app) => Launch(app.Location);

    /// <summary>Открывает файл этой программой, а если её исполняемый файл неизвестен — той, что назначена в Windows.</summary>
    public void OpenWith(InstalledApp app, string file)
    {
        if (app.FilePath is { } program && program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !Directory.Exists(file))
        {
            Launch(program, $"\"{file}\"");
        }
        else
        {
            Launch(file);
        }
    }

    /// <summary>
    /// Запускает программу от имени активного окна, как панель задач. Панели фокус не получают,
    /// а без него Windows открывает запрос прав и сами программы позади остальных окон.
    /// </summary>
    public void Launch(string location, string? arguments = null, bool elevated = false)
    {
        nint owner = 0;
        if (OwnsDesktop)
        {
            _launcher ??= new OverlayWindow("LiquidShell.Launcher", new NativeRect { Right = 1, Bottom = 1 }, padding: 0, activatable: true);
            owner = _launcher.Input;
            _launcher.Show(activate: false);
            WindowActions.TakeForeground(owner);
            _launcherTimer ??= Host.Every(0.5, HideLauncher);
            _launcherTimer.Enabled = true;
        }

        Host.Background(() => AppCatalog.Launch(location, arguments, owner, elevated));
    }

    /// <summary>Невидимое окно запуска исчезает, как только фокус перешёл к другой программе.</summary>
    private void HideLauncher()
    {
        if (Win32.GetForegroundWindow() is not 0 and var active && active != _launcher!.Input)
        {
            _launcherTimer!.Enabled = false;
            _launcher.Hide();
        }
    }

    /// <summary>Открывает папку, в которой файл выбран.</summary>
    public void ShowInFolder(string path) => Launch("explorer.exe", $"/select,\"{path}\"");

    /// <summary>Действия с самой программой, одинаковые в Dock, Launchpad и поиске.</summary>
    /// <param name="before">Вызывается перед действием: например, закрывает Launchpad.</param>
    public IReadOnlyList<MenuEntry> AppEntries(InstalledApp app, Action? before = null)
    {
        List<MenuEntry> entries = [];
        if (app.FilePath is { } file)
        {
            if (Path.GetExtension(file).ToUpperInvariant() is ".EXE" or ".LNK" or ".BAT" or ".CMD" or ".MSC")
            {
                entries.Add(new(Tr("Запустить от имени администратора"), () => Run(() => Launch(file, elevated: true))));
            }

            entries.Add(new(Tr("Показать расположение файла"), () => Run(() => ShowInFolder(file))));
        }

        if (app.Id != UnknownApp && !IsPartOfWindows(app))
        {
            entries.Add(new(Tr("Удалить с компьютера")) { Children = () => RemovalEntries(app, Run) });
        }

        return entries;

        void Run(Action action)
        {
            before?.Invoke();
            action();
        }
    }

    /// <summary>Второй шаг перед удалением: один случайный щелчок ничего не должен удалить.</summary>
    private MenuEntry[] RemovalEntries(InstalledApp app, Action<Action> run) =>
    [
        .. AppRemoval.Find(app) is { } entry
            ? (MenuEntry[])[new(Trf($"Удалить «{entry.Name}»…"), () => run(() =>
            {
                var (file, arguments) = AppRemoval.CommandOf(entry);
                Launch(file, arguments);
            }))]
            : [],
        new(Tr("Открыть список программ Windows…"), () => run(() => Launch("ms-settings:appsfeatures"))),
    ];

    private static bool IsPartOfWindows(InstalledApp app) => app.Id.StartsWith("Microsoft.Windows.", StringComparison.OrdinalIgnoreCase)
        || app.Id.StartsWith("windows.", StringComparison.OrdinalIgnoreCase)
        || app.Target?.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\", StringComparison.OrdinalIgnoreCase) == true;

    // --- Питание, тишина и расписание -----------------------------------------

    /// <summary>Что делает выбранный пункт питания: тесты подставляют своё, чтобы не выключить компьютер.</summary>
    internal Action<PowerAction> RunPower { get; set; } = PowerActions.Run;

    /// <summary>То же, что под кнопкой питания в меню «Пуск».</summary>
    public IReadOnlyList<MenuEntry> PowerEntries()
    {
        List<MenuEntry> entries = [];
        if (PowerActions.CanSleep)
        {
            entries.Add(Entry(Tr("Сон"), PowerAction.Sleep));
        }

        entries.AddRange(
        [
            Entry(Tr("Перезагрузить"), PowerAction.Restart), Entry(Tr("Выключить"), PowerAction.ShutDown), MenuEntry.Separator,
            new(Tr("Заблокировать экран"), LockScreen) { Shortcut = "Win+L" }, Entry(Tr("Выйти из учётной записи"), PowerAction.SignOut), MenuEntry.Separator,
            new(Tr("Параметры питания…"), () => Launch("ms-settings:powersleep")),
        ]);
        return entries;

        MenuEntry Entry(string text, PowerAction action) => new(text, () => Host.Background(() => RunPower(action)));
    }

    /// <summary>Замечает, что режим сменили в самой Windows.</summary>
    public void ReadQuiet()
    {
        if (!OwnsDesktop || DateTime.UtcNow < _quietSettles || StockNotifications.IsDoNotDisturb is var quiet && quiet == IsQuiet)
        {
            return;
        }

        IsQuiet = quiet;
        if (!quiet)
        {
            _journal.ForgetQuiet();
        }

        StateChanged?.Invoke();
    }

    /// <summary>Включает или выключает «Не беспокоить» в самой Windows.</summary>
    public void SetQuiet(bool quiet, bool bySchedule = false)
    {
        if (!OwnsDesktop)
        {
            IsQuiet = quiet;
            StateChanged?.Invoke();
            return;
        }

        if (quiet && !StockNotifications.IsDoNotDisturb)
        {
            _journal.RecordQuiet(); // включённое пользователем раньше останется включённым и после выхода
        }

        // Windows сообщает о новом режиме не сразу: пока показываем выбранный
        IsQuiet = quiet;
        _quietSettles = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        StateChanged?.Invoke();
        Host.Background(() => StockNotifications.SetDoNotDisturb(quiet, _log), done =>
        {
            if (done)
            {
                return;
            }

            _quietSettles = default;
            ReadQuiet();

            _log("Windows не дала переключить «Не беспокоить»");
            if (!bySchedule)
            {
                Launch("ms-settings:notifications");
            }
        });
    }

    /// <summary>Заряд компьютера: тесты подставляют свой.</summary>
    internal Func<BatteryState?> ReadBattery { get; set; } = PowerService.GetBattery;

    /// <summary>Без зарядки живое стекло обновляется реже, а когда заряда почти нет, замирает.</summary>
    internal void CheckPower()
    {
        const int low = 20;
        var before = Host.Economy;
        Host.SetEconomy(!Host.Settings.Shell.BatterySaver || ReadBattery() is not { IsCharging: false } battery ? PowerEconomy.None
            : battery.IsSaving || battery.Percent <= low ? PowerEconomy.Still : PowerEconomy.Slow);
        if (before != Host.Economy)
        {
            Festive.Apply();
        }
    }

    private void CheckSchedules()
    {
        if (!OwnsDesktop)
        {
            return;
        }

        var options = Host.Settings.Shell;
        _silence.Check(options.QuietByTime, options.QuietFrom, options.QuietTo, DateTime.Now);
        if (!Host.IsSuspended)
        {
            // Смена темы перерисовывает все программы сразу: в игре это было бы заметно, поэтому ждём выхода из неё
            CheckTheme(options);
        }
    }

    private void CheckTheme(ShellSettings options)
    {
        if (options.ThemeByTime)
        {
            _darkness.Check(true, options.DarkFrom, options.LightFrom, DateTime.Now);
        }
        else
        {
            _darkness.Forget(); // тема остаётся такой, какая есть
        }
    }

    // --- Курсоры --------------------------------------------------------------

    private void ApplyCursors()
    {
        var wanted = OwnsDesktop && Host.Settings.Shell.MacCursor;
        if (wanted == _cursors)
        {
            return;
        }

        _cursors = wanted;
        if (wanted)
        {
            ReplaceCursors();
        }
        else
        {
            ReturnCursors();
        }
    }

    private void ReplaceCursors()
    {
        _cursorTimer!.Enabled = false;
        if (!_cursors)
        {
            return;
        }

        Host.Background(() => _disposed ? -1 : CursorTheme.Apply(AppPaths.Cursors, _journal), count =>
        {
            AreCursorsApplied = count != 0;
            if (!_cursors)
            {
                ReturnCursors(); // замену выключили, пока курсоры готовились
            }
        }, () => AreCursorsApplied = false);
    }

    private void ReturnCursors()
    {
        if (_journal.CursorsReplaced)
        {
            CursorTheme.Restore();
            _journal.ForgetCursors();
        }
    }

    // --- Launchpad ------------------------------------------------------------

    /// <summary>Все программы, которые можно показать в Launchpad, по алфавиту и без повторов.</summary>
    public IReadOnlyList<InstalledApp> LaunchpadCandidates =>
    [
        .. Apps.Installed
            .Concat(Host.Settings.Shell.LaunchpadAdded.Select(Apps.Find).OfType<InstalledApp>())
            .DistinctBy(app => (app.Name.Trim().ToUpperInvariant(), (string.IsNullOrEmpty(app.Target) ? app.Id : app.Target).ToUpperInvariant()))
            .OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase),
    ];

    public bool IsInLaunchpad(InstalledApp app)
    {
        var options = Host.Settings.Shell;
        return !Has(options.LaunchpadHidden, app.Id)
            && (Has(options.LaunchpadShown, app.Id) || Has(options.LaunchpadAdded, app.Id)
                || !AppClutter.IsClutter(app.Id, app.Name, app.Target, Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
    }

    public void SetInLaunchpad(InstalledApp app, bool shown) => Update(settings =>
    {
        var options = settings.Shell;
        var isAdded = Has(options.LaunchpadAdded, app.Id);
        return settings with
        {
            Shell = options with
            {
                LaunchpadHidden = shown || isAdded ? Without(options.LaunchpadHidden) : [.. Without(options.LaunchpadHidden), app.Id],
                LaunchpadShown = shown && !isAdded ? [.. Without(options.LaunchpadShown), app.Id] : Without(options.LaunchpadShown),
                LaunchpadAdded = shown ? options.LaunchpadAdded : Without(options.LaunchpadAdded),
            },
        };

        string[] Without(IReadOnlyList<string> ids) => [.. ids.Where(id => !string.Equals(id, app.Id, StringComparison.OrdinalIgnoreCase))];
    });

    public void AddToLaunchpad(IEnumerable<string> files) => Update(settings => settings with
    {
        Shell = settings.Shell with { LaunchpadAdded = [.. settings.Shell.LaunchpadAdded, .. files] },
    });

    /// <summary>Возвращает исходный набор программ.</summary>
    public void ResetLaunchpad() => Update(settings => settings with
    {
        Shell = settings.Shell with { LaunchpadHidden = [], LaunchpadShown = [], LaunchpadAdded = [] },
    });

    /// <summary>Предлагает выбрать файлы программ, а затем возвращает Launchpad на экран.</summary>
    public void ChooseForLaunchpad()
    {
        CloseLaunchpad();
        ChoosePrograms(Tr("Добавить в Launchpad"), files =>
        {
            AddToLaunchpad(files);
            Launchpad.OpenEditor();
            Dock.Window.BringToFront();
        });
    }

    /// <summary>Предлагает выбрать файлы программ и ставит их в Dock.</summary>
    public void ChooseForDock() => ChoosePrograms(Tr("Добавить в Dock"), files => AddToDock(files));

    private void ChoosePrograms(string title, Action<string[]> done)
    {
        var thread = new Thread(() =>
        {
            var dialog = new OpenFileDialog
            {
                Title = title, Multiselect = true, DereferenceLinks = false,
                Filter = Tr("Программы и ярлыки|*.exe;*.lnk;*.url;*.appref-ms;*.bat;*.cmd|Все файлы|*.*"),
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            };
            var files = dialog.ShowDialog() == true ? dialog.FileNames : [];
            Host.Post(() => done(files));
        }) { IsBackground = true, Name = "Выбор файлов" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private static bool Has(IReadOnlyList<string> ids, string id) => ids.Contains(id, StringComparer.OrdinalIgnoreCase);

    /// <summary>Прячет все окна, а при повторном вызове возвращает их: это делает сама Windows.</summary>
    public void ToggleDesktop()
    {
        ClosePanels();
        RunToggleDesktop();
    }

    /// <summary>Само нажатие: тесты подставляют своё, чтобы не трогать окна пользователя.</summary>
    internal Action RunToggleDesktop { get; set; } = () => Keyboard.Press(Keyboard.Windows, (byte)'D');

    public static void LockScreen() => Keyboard.LockScreen();

    public void SwitchLayout() => Keyboard.Press(Keyboard.Windows, 0x20);

    // --- Свои команды -----------------------------------------------------------

    /// <summary>Чем запускать строки команд: тесты подставляют своё.</summary>
    internal Action<string>? RunItem { get; set; }

    /// <summary>Открывает всё, что перечислено в команде.</summary>
    public void Run(UserCommand command)
    {
        foreach (var item in command.Items)
        {
            (RunItem ?? (location => Launch(location)))(Apps.Find(item)?.Location ?? item);
        }
    }

    // --- Dock ---------------------------------------------------------------

    public void SetPinned(string id, bool pinned)
    {
        var pins = PinnedApps.Where(known => !string.Equals(known, id, StringComparison.OrdinalIgnoreCase)).ToList();
        if (pinned)
        {
            pins.Add(id);
        }

        Update(settings => settings with { Shell = settings.Shell with { Pinned = pins } });
    }

    /// <summary>Можно ли поставить файл в Dock: программы, ярлыки и папки.</summary>
    public static bool CanDock(string path) => IsProgram(path) || Directory.Exists(path);

    private static bool IsProgram(string path) =>
        Path.GetExtension(path).ToUpperInvariant() is ".EXE" or ".LNK" or ".URL" or ".APPREF-MS" or ".BAT" or ".CMD";

    /// <summary>Ставит в Dock перенесённые программы, ярлыки и папки.</summary>
    /// <param name="before">Закреплённая программа, перед которой они встанут; null — в конец.</param>
    public void AddToDock(IReadOnlyList<string> files, string? before = null)
    {
        var pins = PinnedApps.ToList();
        var folders = DockFolders.ToList();
        var pinned = false;
        foreach (var file in files)
        {
            if (Directory.Exists(file))
            {
                if (!folders.Exists(known => Same(known, file)))
                {
                    folders.Add(file);
                }

                continue;
            }

            if (!IsProgram(file) || !File.Exists(file))
            {
                continue;
            }

            var id = Apps.IdOf(file);
            if (before is not null && Same(id, before))
            {
                continue; // значок отпустили на его же месте
            }

            pins.RemoveAll(known => Same(known, id));
            var place = before is null ? -1 : pins.FindIndex(known => Same(known, before));
            pins.Insert(place < 0 ? pins.Count : place, id);
            pinned = true;
        }

        var added = folders.Count != DockFolders.Count;
        if (pinned || added)
        {
            Update(settings => settings with
            {
                Shell = settings.Shell with
                {
                    Pinned = pinned ? pins : settings.Shell.Pinned,
                    DockFolders = added ? folders : settings.Shell.DockFolders,
                },
            });
        }
    }

    public void AddDockFolder(string path) => SetDockFolders([.. DockFolders.Where(known => !Same(known, path)), path]);

    public void RemoveDockFolder(string path) => SetDockFolders([.. DockFolders.Where(known => !Same(known, path))]);

    private void SetDockFolders(string[] folders) =>
        Update(settings => settings with { Shell = settings.Shell with { DockFolders = folders } });

    private static bool Same(string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    /// <summary>При первом запуске в Dock попадает то, что было закреплено на панели задач.</summary>
    private List<string> CreateDefaultPins()
    {
        var pins = new List<string> { "Microsoft.Windows.Explorer" };
        pins.AddRange(Apps.Installed
            .Where(app => app.Target is not null && _taskbarPins.Contains(app.Target, StringComparer.OrdinalIgnoreCase))
            .Select(app => app.Id));
        pins.AddRange(
        [
            "Microsoft.WindowsStore_8wekyb3d8bbwe!App",
            "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel",
        ]);
        return [.. pins.Where(id => Apps.Find(id) is not null).Distinct(StringComparer.OrdinalIgnoreCase).Take(12)];
    }

    // --- Остров ---------------------------------------------------------------

    public void Log(string text) => _log(text);

    /// <summary>Открывает программу, которая играет.</summary>
    public void OpenPlayer()
    {
        if (Media.Track?.Source is not { Length: > 0 } source)
        {
            return;
        }

        var name = System.IO.Path.GetFileNameWithoutExtension(source);
        var running = Apps.Running.FirstOrDefault(app => IsPlayer(app.App))
            ?? Apps.Running.FirstOrDefault(app => app.Windows.Any(window => string.Equals(WindowInspector.ProcessName(window.Handle), name + ".exe", StringComparison.OrdinalIgnoreCase)));
        if (running is not null)
        {
            ActivateWindow(running.Windows[0].Handle);
        }
        else if (Apps.Installed.FirstOrDefault(IsPlayer) is { } app)
        {
            Launch(app); // окна нет: проигрыватель спрятан в трей
        }

        bool IsPlayer(InstalledApp app) => Same(app.Id, source)
            || (app.Target is { } target && Same(System.IO.Path.GetFileNameWithoutExtension(target), name))
            || Same(app.Name, name);
    }

    private void ChangeVolumeBy(VolumeKey key)
    {
        if (Host.Settings.Shell.Island is not { Enabled: true, Volume: true })
        {
            Volume.Change(key);
            Sounds.Play(Core.Media.Sound.Tick);
            return;
        }

        if (key == VolumeKey.Mute)
        {
            ToggleMuted();
        }
        else
        {
            ChangeVolume(key == VolumeKey.Up ? 0.02f : -0.02f);
        }

        Sounds.Play(Core.Media.Sound.Tick);

        if (!ControlCenter.IsOpen) // там громкость и так видна
        {
            Island.ShowVolume();
        }
    }

    /// <summary>Выключает микрофон для всех программ или включает обратно.</summary>
    public void ToggleMicrophones()
    {
        var mute = !Island.IsMicrophoneMuted;
        Island.SetListeners(Island.Listeners, mute);
        Host.Background(() =>
        {
            if (mute)
            {
                var live = AudioService.LiveMicrophones();
                _journal.RecordMicrophones(live);
                AudioService.MuteMicrophones(live);
            }
            else if (_journal.MutedMicrophones is { Count: > 0 } ours)
            {
                AudioService.UnmuteMicrophones(ours);
                _journal.ForgetMicrophones();
            }
            else
            {
                AudioService.UnmuteDefaultMicrophone();
            }
        });
    }

    /// <summary>Выключенный нами микрофон после выхода из программы было бы нечем включить.</summary>
    private void ReturnMicrophones()
    {
        if (_journal.MutedMicrophones is { Count: > 0 } microphones)
        {
            AudioService.UnmuteMicrophones(microphones);
            _journal.ForgetMicrophones();
        }
    }

    /// <summary>Показывает заставку сразу; вызывается из окна настроек.</summary>
    public void ShowClockScreen() => Host.Post(ClockScreen.Open);

    public void PickColor()
    {
        ClosePanels();
        Picker.Open();
    }

    /// <summary>Копирует код входа из острова.</summary>
    public void CopyCode(string code)
    {
        _copyQuietUntil = DateTime.UtcNow.AddSeconds(0.6);
        try
        {
            System.Windows.Clipboard.SetText(code);
            Island.Show(new IslandNote("код", Glyphs.Check, Tr("Код скопирован"), 1.4) { Tint = Host.Theme.Accent });
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            Island.Show(new IslandNote("код", Glyphs.Warning, Tr("Буфер занят другой программой"), 2));
        }
    }

    public void CopyColor(string code, Vortice.Mathematics.Color4 color)
    {
        _copyQuietUntil = DateTime.UtcNow.AddSeconds(0.6);
        try
        {
            System.Windows.Clipboard.SetText(code);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            code = Tr("Буфер занят другой программой");
        }

        if (Host.Settings.Shell.Island.Enabled)
        {
            Island.Show(new IslandNote("цвет", "\uE91F", code + (code[0] == '#' ? Tr(" — скопировано") : ""), 2) { Tint = color });
        }
        else
        {
            Notice.Show(Tr("Пипетка"), code + (code[0] == '#' ? Tr(" — скопировано") : ""));
        }
    }

    // --- Звук ---------------------------------------------------------------

    public void ChangeVolume(float delta) => SetVolume(Audio.Volume + delta);

    public void SetVolume(float level)
    {
        level = Math.Clamp(level, 0f, 1f);
        _volumeHeldUntil = DateTime.UtcNow.AddSeconds(1);
        Audio = Audio with { Volume = level, Muted = level <= 0f && Audio.Muted };
        _volumeSender.Send(level);
        StateChanged?.Invoke();
    }

    public void ToggleMuted()
    {
        var muted = !Audio.Muted;
        _volumeHeldUntil = DateTime.UtcNow.AddSeconds(1);
        Audio = Audio with { Muted = muted };
        Host.Background(() => AudioService.SetMuted(muted));
        StateChanged?.Invoke();
    }

    private void SetAudio(AudioState state)
    {
        // Пока пользователь двигает ползунок, старое значение из опроса дёргало бы его назад
        if (state != Audio && DateTime.UtcNow > _volumeHeldUntil)
        {
            Audio = state;
            StateChanged?.Invoke();
        }
    }

    // --- Панель задач и клавиши ---------------------------------------------

    private void ApplyKeys()
    {
        var options = Host.Settings.Shell;
        var active = !Host.IsSuspended;
        _keys?.Enable(active
            ? new KeyboardOptions(
                options.ReplaceStart, options.ReplaceQuickSettings, options.AppSwitcher, options.ReplaceClipboard,
                options.ReplaceNotifications, options.VolumeIndicator || options.Island is { Enabled: true, Volume: true }, options.Overview, options.QuickLook,
                options.ColorPicker, options.DockKeys, options.ReplaceSearch, options.Lively.NotesKey, options.Lively.RecordKey)
            : options is { AppSwitcher: true, SwitcherInGames: true } ? new KeyboardOptions(Switcher: true) : null);
        ApplyTray();
        _corners.Enable(OwnsDesktop && active);
        Media.Enable((options.MenuBarPlayer || options.Island is { Enabled: true, Music: true }) && active && !Host.IsHeadless);
        WeatherNow.Apply();
        Lyrics.Update();
        Badges.Apply();
        Sources.Apply();
        Island.Refresh();
        TopBar.Invalidate();
        Widgets.Apply();
        if (OwnsDesktop && options.SnapLayouts)
        {
            WindowSnap.Replace(_journal);
        }
        else
        {
            ReturnSnap();
        }

        Festive.Apply();
        Wallpapers.Apply();
        _mouse?.Enable(active && options.DesktopMenu, active && options.DesktopFrame, active && options.WindowEffects);
        ApplyCursors();
        Toasts.Enable(OwnsDesktop && active && options.GlassToasts);

        if (OwnsDesktop)
        {
            // В игре Alt+Пробел должен доставаться игре
            Host.UnregisterHotkeys();
            const uint alt = 1;
            const uint space = 0x20;
            IsSearchHotkeyBusy = Host.Settings.Shell.SearchHotkey && !Host.IsSuspended
                && !Host.RegisterHotkey(alt, space, ToggleSearch);
        }
    }

    private void ApplyTray()
    {
        var wanted = OwnsDesktop && Host.Settings.Shell.TrayPanel;
        if (wanted == (Tray is not null))
        {
            return;
        }

        if (wanted)
        {
            Tray = new TrayHost(() => Host.Post(() => TrayPanel.Refresh()), _log);
            TrayPanel.ShowPlace();
        }
        else
        {
            Tray!.Dispose();
            Tray = null;
        }

        TopBar.Invalidate();
    }

    /// <summary>Показывает программы, работающие в фоне.</summary>
    public void ToggleTray(float center)
    {
        if (Tray is null)
        {
            ToggleTaskbar();
        }
        else
        {
            TrayPanel.Toggle(center);
        }
    }

    /// <summary>Возвращает раскладку Windows, если программа её отключала.</summary>
    private void ReturnSnap()
    {
        if (_journal.SnapReplaced)
        {
            WindowSnap.Restore();
            _journal.ForgetSnap();
        }
    }

    private void ApplyTaskbar()
    {
        if (!OwnsDesktop || _taskbarHidden == Host.Settings.Shell.HideTaskbar)
        {
            return;
        }

        _taskbarHidden = Host.Settings.Shell.HideTaskbar;
        _taskbarRevealed = false;
        _taskbar = TaskbarController.Find();
        if (_taskbarHidden)
        {
            TaskbarController.Hide(_journal);
        }
        else
        {
            TaskbarNeeded?.Invoke();
            if (TaskbarController.Restore(_journal.Taskbar))
            {
                _journal.ForgetTaskbar();
            }
        }
    }

    /// <summary>Ненадолго показывает стандартную панель задач: на ней остались значки в трее.</summary>
    public void ToggleTaskbar()
    {
        Popups.CloseAll();
        if (!_taskbarHidden)
        {
            Keyboard.Press(Keyboard.Windows, (byte)'B');
            return;
        }

        if (_taskbarRevealed)
        {
            ConcealTaskbar();
            return;
        }

        TaskbarNeeded?.Invoke();
        _taskbarRevealed = true;
        _taskbarIdle = -1; // запас времени, чтобы довести курсор до панели
        Dock.Close();
        TaskbarController.Reveal();
    }

    /// <summary>Проводник показал панель задач: прячем её сразу, а не при очередной проверке.</summary>
    public void OnWindowShown(nint window)
    {
        if (OwnsDesktop && _taskbarHidden && !_taskbarRevealed && TaskbarController.IsTaskbar(window))
        {
            TaskbarController.KeepHidden();
        }
    }

    private void ConcealTaskbar()
    {
        _taskbarRevealed = false;
        TaskbarController.KeepHidden();
        Dock.Open();
    }

    private void WatchTaskbar()
    {
        if (!OwnsDesktop)
        {
            return;
        }

        if (_taskbarRevealed)
        {
            _taskbarIdle = TaskbarController.IsInUse() ? Math.Min(_taskbarIdle, 0) : _taskbarIdle + 0.25;
            if (_taskbarIdle >= 1)
            {
                ConcealTaskbar();
            }

            return;
        }

        var current = TaskbarController.Find();
        if (current != 0 && current != _taskbar)
        {
            // Проводник перезапустился: новая панель задач видна, а занятые края забыты
            _taskbar = current;
            _log("Проводник перезапущен, занимаю экран заново");
            if (_taskbarHidden)
            {
                TaskbarController.Hide(_journal);
            }

            TopBar.Place(explorerRestarted: true);
            Dock.Place(explorerRestarted: true);
        }
        else if (_taskbarHidden)
        {
            TaskbarController.KeepHidden();
        }
    }

    /// <summary>Сразу после входа Проводник ещё не готов и может пропустить наши запросы: повторяем их.</summary>
    private void CheckDesktop()
    {
        if (!OwnsDesktop || _taskbar == 0 || _taskbarRevealed)
        {
            return;
        }

        if (_taskbarHidden)
        {
            TaskbarController.KeepAutoHide();
        }

        if (TopBar.HoldsEdge)
        {
            _edgeAttempts = 0;
        }
        else if (++_edgeAttempts <= 15)
        {
            TopBar.Place(explorerRestarted: true);
            Dock.Place(explorerRestarted: true);
        }
    }

    /// <summary>Запоминает, запустится ли программа при следующем входе сама.</summary>
    public void RecordAutostart(bool enabled) => _journal.RecordAutostart(enabled);

    public void Dispose()
    {
        _disposed = true;
        Host.Dispose();
    }
}

/// <summary>Опрашивает систему в фоне. Новый запрос не начинается, пока не закончен прежний.</summary>
internal sealed class Poller<T>(ShellHost host, Func<T> read, Action<T> done)
{
    private bool _busy;

    public void Run()
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        host.Background(
            read,
            result =>
            {
                _busy = false;
                done(result);
            },
            () => _busy = false);
    }
}

/// <summary>
/// Отправляет значение ползунка устройству. Если оно не успевает, промежуточные
/// значения пропускаются, а последнее доходит всегда.
/// </summary>
internal sealed class ValueSender(ShellHost host, Action<float> send)
{
    private float? _next;
    private bool _busy;

    public void Send(float value)
    {
        _next = value;
        if (!_busy)
        {
            SendNext();
        }
    }

    private void SendNext()
    {
        if (_next is not { } value)
        {
            _busy = false;
            return;
        }

        _busy = true;
        _next = null;
        host.Background(
            () =>
            {
                send(value);
                return true;
            },
            _ => SendNext(),
            SendNext);
    }
}
