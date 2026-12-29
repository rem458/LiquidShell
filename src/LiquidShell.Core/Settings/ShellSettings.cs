namespace LiquidShell.Core.Settings;

/// <summary>Светлое или тёмное оформление панелей.</summary>
public enum AppearanceMode
{
    /// <summary>Как в Windows.</summary>
    Auto,
    Light,
    Dark,
}

/// <summary>Что делает угол экрана, когда в него упирается курсор.</summary>
public enum CornerAction
{
    None,
    Overview,
    Desktop,
    Launchpad,
    Notifications,
    LockScreen,
    ClockScreen,
}

/// <summary>Поведение строки меню, Dock и клавиш.</summary>
public sealed record ShellSettings
{
    /// <summary>Скрывать стандартную панель задач, пока работает программа.</summary>
    public bool HideTaskbar { get; init; } = true;

    /// <summary>Клавиша Windows открывает Launchpad вместо меню «Пуск».</summary>
    public bool ReplaceStart { get; init; } = true;

    /// <summary>Alt+Пробел открывает поиск.</summary>
    public bool SearchHotkey { get; init; } = true;

    /// <summary>Alt+Tab открывает стеклянный переключатель программ вместо стандартного.</summary>
    public bool AppSwitcher { get; init; } = true;

    /// <summary>Стеклянный переключатель работает и поверх полноэкранных игр.</summary>
    public bool SwitcherInGames { get; init; } = true;

    /// <summary>Стрелка в строке меню показывает фоновые программы на стекле, а не панель задач Windows.</summary>
    public bool TrayPanel { get; init; } = true;

    /// <summary>Win+A и значки в трее открывают Пункт управления вместо быстрых настроек Windows.</summary>
    public bool ReplaceQuickSettings { get; init; } = true;

    /// <summary>Win+V открывает стеклянный журнал буфера обмена.</summary>
    public bool ReplaceClipboard { get; init; } = true;

    /// <summary>Win+N и часы открывают панель с уведомлениями и календарём.</summary>
    public bool ReplaceNotifications { get; init; } = true;

    /// <summary>Всплывающие уведомления показываются на стекле вместо стандартных.</summary>
    public bool GlassToasts { get; init; } = true;

    /// <summary>Клавиши громкости показывают стеклянный индикатор вместо стандартного.</summary>
    public bool VolumeIndicator { get; init; } = true;

    /// <summary>Правый щелчок по свободному месту рабочего стола открывает стеклянное меню.</summary>
    public bool DesktopMenu { get; init; } = true;

    /// <summary>Win+Tab открывает обзор всех окон вместо «Представления задач».</summary>
    public bool Overview { get; init; } = true;

    /// <summary>Окно, поднесённое к краю экрана, занимает половину, четверть или треть.</summary>
    public bool SnapLayouts { get; init; } = true;

    /// <summary>Пробел в Проводнике показывает выбранный файл.</summary>
    public bool QuickLook { get; init; } = true;

    /// <summary>Название песни в строке меню.</summary>
    public bool MenuBarPlayer { get; init; } = true;

    /// <summary>Новый снимок экрана появляется миниатюрой в углу, щелчок открывает разметку.</summary>
    public bool ScreenshotThumbnail { get; init; } = true;

    /// <summary>Поиск находит и файлы.</summary>
    public bool SearchFiles { get; init; } = true;

    /// <summary>Курсоры мыши в стиле macOS.</summary>
    public bool MacCursor { get; init; } = true;

    /// <summary>Рамка выделения на рабочем столе в стиле macOS.</summary>
    public bool DesktopFrame { get; init; } = true;

    /// <summary>Миниатюры окон над значком программы в Dock.</summary>
    public bool DockPreviews { get; init; } = true;

    /// <summary>Окна втягиваются в Dock и вылетают из него, а при Alt+Tab плавно выходят вперёд.</summary>
    public bool WindowEffects { get; init; } = true;

    /// <summary>Днём светлая тема, вечером и ночью тёмная.</summary>
    public bool ThemeByTime { get; init; }

    /// <summary>Час, с которого тема светлая.</summary>
    public int LightFrom { get; init; } = 7;

    /// <summary>Час, с которого тема тёмная.</summary>
    public int DarkFrom { get; init; } = 20;

    /// <summary>Включать «Не беспокоить» по расписанию.</summary>
    public bool QuietByTime { get; init; }

    public int QuietFrom { get; init; } = 22;

    public int QuietTo { get; init; } = 8;

    /// <summary>Отключать замену, которая перестала работать после обновления Windows.</summary>
    public bool SelfCheck { get; init; } = true;

    /// <summary>Показывать виджеты на рабочем столе.</summary>
    public bool Widgets { get; init; }

    /// <summary>Остров в центре строки меню.</summary>
    public IslandSettings Island { get; init; } = new();

    /// <summary>Праздник, звуки, запись экрана и заметки.</summary>
    public LivelySettings Lively { get; init; } = new();

    public LookSettings Look { get; init; } = new();

    /// <summary>Стекло и подсветка слегка перенимают главный цвет обоев.</summary>
    public bool WallpaperTint { get; init; } = true;

    /// <summary>Число новых уведомлений на значках в Dock.</summary>
    public bool DockBadges { get; init; } = true;

    /// <summary>Погода в строке меню.</summary>
    public bool MenuBarWeather { get; init; } = true;

    /// <summary>Win+Shift+C открывает пипетку.</summary>
    public bool ColorPicker { get; init; } = true;

    /// <summary>Win+1…9 открывает программы из Dock по порядку.</summary>
    public bool DockKeys { get; init; } = true;

    /// <summary>Win+S и Win+Q открывают поиск оболочки вместо поиска Windows.</summary>
    public bool ReplaceSearch { get; init; } = true;

    /// <summary>Запускать программу снова, если она закрылась из-за ошибки.</summary>
    public bool RestartAfterCrash { get; init; } = true;

    /// <summary>Узнавать о новых версиях. Ставятся они только по кнопке.</summary>
    public bool CheckUpdates { get; init; } = true;

    /// <summary>Город для погоды; пустая строка — погоду не запрашивать.</summary>
    public string WeatherCity { get; init; } = "";

    public CornerAction TopLeftCorner { get; init; }

    public CornerAction TopRightCorner { get; init; }

    public CornerAction BottomLeftCorner { get; init; } = CornerAction.Overview;

    public CornerAction BottomRightCorner { get; init; } = CornerAction.Desktop;

    /// <summary>Папки в Dock; null — ещё не настраивались, тогда там «Загрузки».</summary>
    public IReadOnlyList<string>? DockFolders { get; init; }

    /// <summary>Размер значков в Dock.</summary>
    public float DockIconSize { get; init; } = 48f;

    /// <summary>Во сколько раз значок увеличивается под курсором; 1 — без увеличения.</summary>
    public float DockMagnification { get; init; } = 1.5f;

    /// <summary>Прятать Dock, пока курсор не у нижнего края.</summary>
    public bool DockAutoHide { get; init; }

    /// <summary>Развёрнутые окна занимают экран до низа, а Dock уезжает и появляется у нижнего края по касанию.</summary>
    public bool FullHeightWindows { get; init; } = true;

    /// <summary>Помещать значки на одинаковые скруглённые плитки.</summary>
    public bool UniformIcons { get; init; } = true;

    /// <summary>Показывать секунды в часах.</summary>
    public bool ClockSeconds { get; init; }

    /// <summary>Закреплённые в Dock программы; null — ещё не настраивались.</summary>
    public IReadOnlyList<string>? Pinned { get; init; }

    /// <summary>Программы, которые пользователь убрал из Launchpad.</summary>
    public IReadOnlyList<string> LaunchpadHidden { get; init; } = [];

    /// <summary>Служебные программы, которые пользователь вернул в Launchpad.</summary>
    public IReadOnlyList<string> LaunchpadShown { get; init; } = [];

    /// <summary>Файлы, добавленные в Launchpad вручную.</summary>
    public IReadOnlyList<string> LaunchpadAdded { get; init; } = [];

    /// <summary>Папки в Launchpad.</summary>
    public IReadOnlyList<AppFolder> LaunchpadFolders { get; init; } = [];

    /// <summary>Свои команды для поиска.</summary>
    public IReadOnlyList<UserCommand> Commands { get; init; } = [];

    /// <summary>Насколько сильно панели окрашены в цвет обоев: 0 — едва заметно, 1 — явно.</summary>
    public float WallpaperDepth { get; init; }

    /// <summary>Без зарядки рисовать живое стекло реже, а на последних процентах — только обои.</summary>
    public bool BatterySaver { get; init; } = true;

    /// <summary>Длительность фокуса в минутах.</summary>
    public int FocusMinutes { get; init; } = 25;

    /// <summary>В фокусе затемнять всё, кроме активного окна.</summary>
    public bool FocusDim { get; init; } = true;

    public ShellSettings Normalized() => this with
    {
        LaunchpadFolders = AppFolder.Clean(LaunchpadFolders),
        Commands = UserCommand.Clean(Commands),
        WallpaperDepth = float.IsFinite(WallpaperDepth) ? Math.Clamp(WallpaperDepth, 0f, 1f) : 0f,
        FocusMinutes = Math.Clamp(FocusMinutes, 1, 600),
        LaunchpadHidden = Clean(LaunchpadHidden),
        LaunchpadShown = Clean(LaunchpadShown),
        LaunchpadAdded = Clean(LaunchpadAdded),
        DockIconSize = float.IsFinite(DockIconSize) ? Math.Clamp(DockIconSize, 28f, 96f) : 48f,
        DockMagnification = float.IsFinite(DockMagnification) ? Math.Clamp(DockMagnification, 1f, 2.2f) : 1.5f,
        LightFrom = Hour(LightFrom),
        DarkFrom = Hour(DarkFrom),
        QuietFrom = Hour(QuietFrom),
        QuietTo = Hour(QuietTo),
        WeatherCity = (WeatherCity ?? "").Trim(),
        Island = Island ?? new IslandSettings(),
        Lively = (Lively ?? new LivelySettings()).Normalized(),
        Look = (Look ?? new LookSettings()).Normalized(),
        TopLeftCorner = Known(TopLeftCorner),
        TopRightCorner = Known(TopRightCorner),
        BottomLeftCorner = Known(BottomLeftCorner),
        BottomRightCorner = Known(BottomRightCorner),
        DockFolders = DockFolders is null ? null : Clean(DockFolders),
        Pinned = Pinned?.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToArray(),
    };

    public bool Equals(ShellSettings? other) =>
        other is not null && Key == other.Key && Extras == other.Extras && Additions == other.Additions && Island == other.Island && Lively == other.Lively && Look == other.Look
        && (DockFolders ?? []).SequenceEqual(other.DockFolders ?? []) && (Pinned ?? []).SequenceEqual(other.Pinned ?? [])
        && LaunchpadHidden.SequenceEqual(other.LaunchpadHidden) && LaunchpadShown.SequenceEqual(other.LaunchpadShown)
        && LaunchpadAdded.SequenceEqual(other.LaunchpadAdded) && LaunchpadFolders.SequenceEqual(other.LaunchpadFolders) && Commands.SequenceEqual(other.Commands)
        && (WallpaperDepth, BatterySaver, FocusMinutes, FocusDim) == (other.WallpaperDepth, other.BatterySaver, other.FocusMinutes, other.FocusDim);

    public override int GetHashCode() => Key.GetHashCode();

    private static int Hour(int hour) => Math.Clamp(hour, 0, 23);

    private static CornerAction Known(CornerAction action) => Enum.IsDefined(action) ? action : CornerAction.None;

    private static string[] Clean(IReadOnlyList<string>? ids) =>
        [.. (ids ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase)];

    private (bool, bool, bool, bool, bool, (bool, bool, bool, bool, bool), float, float, bool, bool, bool, bool, bool) Key =>
        (HideTaskbar, ReplaceStart, SearchHotkey, AppSwitcher, ReplaceQuickSettings,
            (ReplaceClipboard, ReplaceNotifications, GlassToasts, VolumeIndicator, DesktopMenu), DockIconSize, DockMagnification, DockAutoHide, FullHeightWindows, UniformIcons, ClockSeconds,
            Pinned is null);

    private (bool, bool, bool, bool, bool, bool, bool, bool, (int, int, int, int), (bool, bool, bool, bool, bool, bool, bool, bool)) Additions =>
        (ScreenshotThumbnail, SearchFiles, MacCursor, DesktopFrame, DockPreviews, WindowEffects, ThemeByTime, QuietByTime, (LightFrom, DarkFrom, QuietFrom, QuietTo), (WallpaperTint, DockBadges, ColorPicker, MenuBarWeather, DockKeys, RestartAfterCrash, CheckUpdates, ReplaceSearch));

    private (bool, bool, bool, bool, bool, bool, string, (bool, bool, bool), (CornerAction, CornerAction, CornerAction, CornerAction)) Extras =>
        (Overview, SnapLayouts, QuickLook, MenuBarPlayer, SelfCheck, Widgets, WeatherCity, (DockFolders is null, SwitcherInGames, TrayPanel),
            (TopLeftCorner, TopRightCorner, BottomLeftCorner, BottomRightCorner));
}
