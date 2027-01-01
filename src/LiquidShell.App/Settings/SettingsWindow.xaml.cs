using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiquidShell.App.Safety;
using LiquidShell.App.Setup;
using LiquidShell.App.Shell;
using LiquidShell.Core.Rules;
using LiquidShell.Core.Search;
using LiquidShell.Core.Settings;
using LiquidShell.Native.Shell;
using LiquidShell.Native.Windows;
using Microsoft.Win32;
using static LiquidShell.App.Settings.Look;

namespace LiquidShell.App.Settings;

/// <summary>
/// Окно настроек. Каждое изменение сразу уходит в оболочку, поэтому результат
/// виден на панелях, пока двигается ползунок.
/// </summary>
public sealed partial class SettingsWindow : Window
{

    private readonly ShellController _shell;
    private readonly Action _quit;
    private AppSettings _settings;
    private TextBox? _city;
    private TextBlock? _cityState;
    private GlassTarget _target = GlassTarget.ControlCenter;
    private Action _show;

    internal SettingsWindow(ShellController shell, Action quit)
    {
        _shell = shell;
        _quit = quit;
        _settings = shell.Host.Settings;
        _show = ShowAppearance;
        InitializeComponent();
        ApplyTheme();
        AddSection(Tr("Внешний вид"), "\uE790", 0x5E5CE6, ShowAppearance);
        AddSection(Tr("Стекло"), "\uE81E", 0x0A84FF, ShowGlass);
        AddSection(Tr("Dock и строка меню"), "\uE90E", 0x3A3A3C, ShowDock);
        AddSection(Tr("Остров"), "\uE8D6", 0xBF5AF2, ShowIsland);
        AddSection(Tr("Рабочий стол"), "\uE7F4", 0xFF9F0A, ShowDesktop);
        AddSection(Tr("Праздник и обои"), "\uE706", 0xFF453A, ShowLively);
        AddSection(Tr("Окна программ"), "\uE737", 0x30B0C7, ShowWindows);
        AddSection(Tr("Поиск"), "\uE721", 0xFF375F, ShowSearch);
        AddSection(Tr("Клавиши и запуск"), "\uE765", 0x8E8E93, ShowKeys);
        AddSection(Tr("О программе"), "\uE946", 0x34C759, ShowAbout);
        ((RadioButton)Sections.Children[0]).IsChecked = true;
        shell.SettingsApplied += OnSettingsApplied;
        shell.WeatherNow.Changed += OnWeather;
        if (shell.Updates is { } updates)
        {
            updates.Changed += OnUpdate;
            Closed += (_, _) => updates.Changed -= OnUpdate;
        }

        Closing += (_, _) => SaveCity();
        Closed += (_, _) =>
        {
            shell.SettingsApplied -= OnSettingsApplied;
            shell.WeatherNow.Changed -= OnWeather;
        };
    }

    private enum GlassTarget
    {
        TopBar,
        Dock,
        ControlCenter,
    }

    // --- Разделы --------------------------------------------------------------

    /// <summary>Открывает раздел по номеру: нужно для снимков в тестах.</summary>
    internal void OpenSection(int index) => ((RadioButton)Sections.Children[index]).IsChecked = true;

    private void ShowAppearance()
    {
        Card(Row(Tr("Язык"), Tr("После выбора программа перезапустится"), Segments(
            [(Tr("Как в Windows"), AppLanguage.Auto), ("Русский", AppLanguage.Russian), ("English", AppLanguage.English)],
            _settings.Language, ChangeLanguage)));
        Card(Row(Tr("Готовые стили"), Tr("Меняют стекло и цвета, остальное остаётся как есть"), new TextBlock()), StyleTiles());
        Card(
            Row(Tr("Оформление"), Tr("Панели и это окно"), Segments(
                [(Tr("Как в Windows"), AppearanceMode.Auto), (Tr("Светлое"), AppearanceMode.Light), (Tr("Тёмное"), AppearanceMode.Dark)],
                _settings.Appearance, value => Change(settings => settings with { Appearance = value }))),
            Row(Tr("Шрифт"), Tr("Inter похож на шрифт macOS. В систему он не ставится"), Segments(
                [("Inter", PanelFont.Inter), ("Windows", PanelFont.Windows)], _settings.Shell.Look.Font, value =>
                {
                    ChangeLook(look => look with { Font = value });
                    FontFamily = AppFont.Family(value);
                })),
            SliderRow(Tr("Плотность панелей"), Tr("Чем выше, тем легче читать текст и тем слабее видно фон"), 0, 1, _settings.GlassTint,
                Percent, value => Change(settings => settings with { GlassTint = value })));
        Card(
            Row(Tr("Живое стекло"), Tr("Преломляет окна и рабочий стол под панелью"), Switch(
                _settings.LiveGlass, value => Change(settings => settings with { LiveGlass = value }))),
            Row(Tr("Цвет от обоев"), Tr("Стекло и подсветка слегка перенимают главный цвет обоев"), Switch(
                _settings.Shell.WallpaperTint, value => ChangeShell(shell => shell with { WallpaperTint = value }))),
            SliderRow(Tr("Сила цвета от обоев"), null, 0, 1, _settings.Shell.WallpaperDepth, Percent, value => ChangeShell(shell => shell with { WallpaperDepth = value })),
            Row(Tr("Беречь заряд"), Tr("Без зарядки живое стекло обновляется реже, а когда осталось 20 % — замирает"), Switch(
                _settings.Shell.BatterySaver, value => ChangeShell(shell => shell with { BatterySaver = value }))));
        var options = _settings.Shell;
        Card(
            Row(Tr("Тема по времени суток"), Tr("Днём светлая, вечером и ночью тёмная. Меняется вся Windows"), Switch(options.ThemeByTime, value => ChangeShell(shell => shell with { ThemeByTime = value }))),
            Row(Tr("Светлая с"), null, Hour(options.LightFrom, value => ChangeShell(shell => shell with { LightFrom = value }))),
            Row(Tr("Тёмная с"), null, Hour(options.DarkFrom, value => ChangeShell(shell => shell with { DarkFrom = value }))));
        Card(
            Row(Tr("Курсор в стиле macOS"), Tr("Чёрная стрелка с белой каймой. При выходе из программы вернётся ваш"), Switch(options.MacCursor, value => ChangeShell(shell => shell with { MacCursor = value }))),
            Row(Tr("Рамка выделения в стиле macOS"), Tr("На рабочем столе. В окнах Проводника Windows рисует свою"), Switch(options.DesktopFrame, value => ChangeShell(shell => shell with { DesktopFrame = value }))));
        Note(Tr("Если выключить живое стекло, панели отражают только обои, зато нагрузка на видеокарту ниже. На снимках, в записях и трансляциях панели видны в любом случае."));
    }

    private static Button Hour(int current, Action<int> changed) =>
        Choice([.. Enumerable.Range(0, 24).Select(hour => (Lang.Format(new TimeOnly(hour, 0), "H:mm"), hour))], current, changed);

    private void ShowGlass()
    {
        Card(Row(Tr("Что настраивать"), null, Segments(
            [(Tr("Строка меню"), GlassTarget.TopBar), ("Dock", GlassTarget.Dock), (Tr("Меню и панели"), GlassTarget.ControlCenter)],
            _target, value =>
            {
                _target = value;
                Refresh();
            })));

        var preset = Preset;
        Card(
            SliderRow(Tr("Размытие"), null, 0, 3, preset.Blur, Percent, value => ChangeGlass(glass => glass with { Blur = value })),
            SliderRow(Tr("Преломление"), null, 0, 2, preset.Refraction, Percent, value => ChangeGlass(glass => glass with { Refraction = value })),
            SliderRow(Tr("Свечение границ"), null, 0, 1, preset.EdgeHighlight, Percent, value => ChangeGlass(glass => glass with { EdgeHighlight = value })),
            SliderRow(Tr("Блики"), null, 0, 1, preset.Specular, Percent, value => ChangeGlass(glass => glass with { Specular = value })),
            SliderRow(Tr("Непрозрачность"), null, 0, 1, preset.Opacity, Percent, value => ChangeGlass(glass => glass with { Opacity = value })),
            SliderRow(Tr("Радиус углов"), null, 0, 60, preset.CornerRadius, Pixels, value => ChangeGlass(glass => glass with { CornerRadius = value })));
        Card(
            SliderRow(Tr("Глубина фаски"), null, 1, 60, preset.BevelDepth, Pixels, value => ChangeGlass(glass => glass with { BevelDepth = value })),
            SliderRow(Tr("Цветная кайма"), null, 0, 0.5, preset.ChromaticAberration, Percent, value => ChangeGlass(glass => glass with { ChromaticAberration = value })),
            SliderRow(Tr("Насыщенность"), null, -1, 1, preset.Saturation, Percent, value => ChangeGlass(glass => glass with { Saturation = value })),
            SliderRow(Tr("Яркость"), null, -0.5, 0.5, preset.Brightness, Percent, value => ChangeGlass(glass => glass with { Brightness = value })),
            SliderRow(Tr("Тень"), null, 0, 1, preset.ShadowOpacity, Percent, value => ChangeGlass(glass => glass with { ShadowOpacity = value })));
        Actions(Button(Tr("Вернуть исходные значения"), () =>
        {
            ChangeGlass(_ => _target switch
            {
                GlassTarget.TopBar => GlassPresets.MenuBar,
                GlassTarget.Dock => GlassPresets.DockPlate,
                _ => GlassPresets.Sheet,
            });
            Refresh();
        }));
    }

    private void ShowDock()
    {
        var options = _settings.Shell;
        Card(
            Row(Tr("Место Dock"), null, Segments(
                [(Tr("Слева"), DockSide.Left), (Tr("Снизу"), DockSide.Bottom), (Tr("Справа"), DockSide.Right)],
                options.Look.DockSide, value => ChangeLook(look => look with { DockSide = value }))),
            SliderRow(Tr("Размер значков"), null, 28, 96, options.DockIconSize, Pixels, value => ChangeShell(shell => shell with { DockIconSize = value })),
            SliderRow(Tr("Увеличение под курсором"), null, 1, 2.2, options.DockMagnification, value => "×" + value.ToString("0.0", Lang.Culture), value => ChangeShell(shell => shell with { DockMagnification = value })),
            Row(Tr("Миниатюры окон над значком"), Tr("Наведите курсор на открытую программу: окно можно выбрать или закрыть"), Switch(options.DockPreviews, value => ChangeShell(shell => shell with { DockPreviews = value }))),
            Row(Tr("Свёрнутые окна в Dock"), Tr("Каждое свёрнутое окно стоит отдельной картинкой рядом с корзиной"), Switch(options.Look.DockWindows, value => ChangeLook(look => look with { DockWindows = value }))),
            Row(Tr("Недавние файлы программы"), Tr("Правый щелчок по значку показывает файлы, которые она открывала"), Switch(options.Look.DockRecents, value => ChangeLook(look => look with { DockRecents = value }))),
            Row(Tr("Анимация окон"), Tr("Окна втягиваются в Dock и вылетают из него, а при Alt + Tab плавно выходят вперёд"), Switch(options.WindowEffects, value => ChangeShell(shell => shell with { WindowEffects = value }))),
            Row(Tr("Скрывать Dock автоматически"), Tr("Появляется, когда курсор касается края экрана"), Switch(options.DockAutoHide, value => ChangeShell(shell => shell with { DockAutoHide = value }))),
            Row(Tr("Развёрнутые окна до края экрана"), Tr("Dock уезжает и возвращается, когда курсор касается края"), Switch(options.FullHeightWindows, value => ChangeShell(shell => shell with { FullHeightWindows = value }))),
            Row(Tr("Значок подпрыгивает, когда программа зовёт"), Tr("Например, пришло сообщение или закончилась работа"), Switch(options.Lively.DockAttention, value => ChangeLively(lively => lively with { DockAttention = value }))),
            Row(Tr("Число уведомлений на значках"), Tr("Пропадает, когда вы открываете программу"), Switch(options.DockBadges, value => ChangeShell(shell => shell with { DockBadges = value }))));
        List<UIElement> icons =
        [
            Row(Tr("Одинаковая форма значков"), Tr("Ставит значки программ на скруглённые плитки"), Switch(options.UniformIcons, value =>
            {
                ChangeShell(shell => shell with { UniformIcons = value });
                Refresh();
            })),
        ];
        if (options.UniformIcons)
        {
            icons.Add(Row(Tr("Стиль значков"), null, Segments(
                [(Tr("Цветные"), IconStyle.Color), (Tr("Тёмные"), IconStyle.Dark), (Tr("Прозрачные"), IconStyle.Clear), (Tr("В тон"), IconStyle.Tinted)],
                options.Look.IconStyle, value => ChangeLook(look => look with { IconStyle = value }))));
            icons.Add(Row(Tr("Свои значки у программ Windows"), Tr("Проводник, Калькулятор, Блокнот и другие нарисованы в одном стиле"), Switch(options.Look.SystemIcons, value => ChangeLook(look => look with { SystemIcons = value }))));
        }

        Card([.. icons]);
        Card(
            Row(Tr("Скрывать панель задач Windows"), Tr("Возвращается при выходе и при сбое программы"), Switch(options.HideTaskbar, value => ChangeShell(shell => shell with { HideTaskbar = value }))),
            Row(Tr("Прозрачная строка меню"), Tr("Без подложки: текст сам становится светлым или тёмным под обои"), Switch(options.Lively.ClearMenuBar, value => ChangeLively(lively => lively with { ClearMenuBar = value }))),
            Row(Tr("Секунды в часах"), null, Switch(options.ClockSeconds, value => ChangeShell(shell => shell with { ClockSeconds = value }))),
            Row(Tr("Фоновые программы на стекле"), Tr("Стрелка в строке меню показывает значки из трея. Выключено — открывает панель Windows"), Switch(options.TrayPanel, value => ChangeShell(shell => shell with { TrayPanel = value }))),
            Row(Tr("Проигрыватель в строке меню"), Tr("Когда песню не показывает остров"), Switch(options.MenuBarPlayer, value => ChangeShell(shell => shell with { MenuBarPlayer = value }))));
        var folders = options.DockFolders ?? _shell.DockFolders;
        Card(
        [
            .. folders.Select(path => Row(AppCatalog.DisplayName(path), path, Button(Tr("Убрать"), () => SetFolders(folders.Where(item => item != path))))),
            Row(Tr("Папки в Dock"), Tr("Щелчок показывает последние файлы"), Button(Tr("Добавить…"), () =>
            {
                var dialog = new OpenFolderDialog { Title = Tr("Папка для Dock"), Multiselect = true };
                if (dialog.ShowDialog(this) == true)
                {
                    SetFolders(folders.Concat(dialog.FolderNames));
                }
            })),
        ]);
        Card(Row(Tr("Программы в Launchpad"), Tr("Меняются в самом Launchpad кнопкой «Изменить». Папка: перетащите значок на значок"), Button(Tr("Вернуть исходный набор"), _shell.ResetLaunchpad)));
        Note(Tr("Закрепить программу или убрать её из Dock можно правой кнопкой мыши. Правый щелчок по стрелке в строке меню показывает панель задач Windows."));

        void SetFolders(IEnumerable<string> changed)
        {
            string[] list = [.. changed];
            ChangeShell(shell => shell with { DockFolders = list });
            Refresh();
        }
    }

    private void ShowDesktop()
    {
        var options = _settings.Shell;
        Card(
            Row(Tr("Значки остаются на своих местах"), Tr("Windows переставляет их, когда меняется место на экране. LiquidShell возвращает"), Switch(options.Look.KeepIcons, value => ChangeShell(shell => shell with { Look = shell.Look with { KeepIcons = value } }))),
            Row(Tr("Обзор всех окон"), Tr("Win + Tab: окна разлетаются живыми миниатюрами"), Switch(options.Overview, value => ChangeShell(shell => shell with { Overview = value }))),
            Row(Tr("Раскладка окон у краёв"), Tr("Бока — половины, углы — четверти, верх — весь экран, низ — трети"), Switch(options.SnapLayouts, value => ChangeShell(shell => shell with { SnapLayouts = value }))),
            Row(Tr("Быстрый просмотр"), Tr("Пробел в Проводнике показывает картинку, видео, PDF или текст"), Switch(options.QuickLook, value => ChangeShell(shell => shell with { QuickLook = value }))));
        Card(
            Corner(Tr("Левый верхний угол"), options.TopLeftCorner, (shell, value) => shell with { TopLeftCorner = value }),
            Corner(Tr("Правый верхний угол"), options.TopRightCorner, (shell, value) => shell with { TopRightCorner = value }),
            Corner(Tr("Левый нижний угол"), options.BottomLeftCorner, (shell, value) => shell with { BottomLeftCorner = value }),
            Corner(Tr("Правый нижний угол"), options.BottomRightCorner, (shell, value) => shell with { BottomRightCorner = value }));

        _city = new TextBox { Width = 190, Margin = new Thickness(0, 0, 8, 0), Text = options.WeatherCity };
        _city.LostFocus += (_, _) => SaveCity();
        _city.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                SaveCity();
            }
        };
        _cityState = new TextBlock { FontSize = 11.5, Margin = new Thickness(0, 4, 8, 0) };
        _cityState.SetResourceReference(TextBlock.ForegroundProperty, "Secondary");
        ShowCityState();
        var field = new StackPanel { Orientation = Orientation.Horizontal };
        field.Children.Add(_city);
        field.Children.Add(Button(Tr("Сохранить"), SaveCity));
        var place = new StackPanel();
        place.Children.Add(field);
        place.Children.Add(_cityState);
        Card(
            Row(Tr("Город для погоды"), Tr("Запоминается сам, когда вы закончили писать"), place),
            Row(Tr("Погода в строке меню"), Tr("Щелчок показывает прогноз на пять дней"), Switch(options.MenuBarWeather, value => ChangeShell(shell => shell with { MenuBarWeather = value }))),
            Row(Tr("Виджеты на рабочем столе"), Tr("Погода, календарь и загрузка компьютера"), Switch(options.Widgets, value => ChangeShell(shell => shell with { Widgets = value }))));
        Note(Tr("Действие угла срабатывает, когда курсор упирается в него. Погоду показывает open-meteo.com: туда отправляется только название города. Если город не указан, запросов нет."));

        Grid Corner(string title, CornerAction current, Func<ShellSettings, CornerAction, ShellSettings> change) => Row(title, null, Choice(
        [
            (Tr("Ничего"), CornerAction.None), (Tr("Обзор окон"), CornerAction.Overview), (Tr("Рабочий стол"), CornerAction.Desktop),
            ("Launchpad", CornerAction.Launchpad), (Tr("Уведомления"), CornerAction.Notifications), (Tr("Заблокировать экран"), CornerAction.LockScreen), (Tr("Заставка с часами"), CornerAction.ClockScreen),
        ], current, value => ChangeShell(shell => change(shell, value))));
    }

    internal TextBox? CityField => _city;

    /// <summary>Город запоминается по Enter, при переходе к другому полю и при закрытии окна.</summary>
    private void SaveCity()
    {
        if (_city is { } field && field.Text.Trim() is var name && name != _settings.Shell.WeatherCity)
        {
            ChangeShell(shell => shell with { WeatherCity = name });
        }
    }

    private void OnWeather() => Dispatcher.BeginInvoke(ShowCityState);

    private void ShowCityState()
    {
        if (_cityState is { } label)
        {
            var model = _shell.WeatherNow;
            label.Text = model.Report is { } report
                ? Trf($"Найден: {report.City}, {Weather.Degrees(report.Temperature)}")
                : model.HasCity ? model.Hint : Tr("Город не указан");
        }
    }

    private void ShowIsland()
    {
        var options = _settings.Shell.Island;
        Card(
            Row(Tr("Остров в строке меню"), Tr("Капсула в центре: появляется, когда что-то происходит, и раскрывается под курсором"), Switch(options.Enabled, value => ChangeIsland(island => island with { Enabled = value }))),
            Row(Tr("Вид##остров"), null, Segments([(Tr("Стекло"), false), (Tr("Чёрный"), true)], options.Black, value => ChangeIsland(island => island with { Black = value }))));
        Card(
            Row(Tr("Музыка"), Tr("Обложка и название, под курсором — перемотка и кнопки"), Switch(options.Music, value => ChangeIsland(island => island with { Music = value }))),
            Row(Tr("Полоски под музыку"), Tr("Басы, середина и верха отдельно. Берётся звук проигрывателя, микрофон не нужен"), Switch(options.Beat, value => ChangeIsland(island => island with { Beat = value }))),
            Row(Tr("Текст песни"), Tr("Строки идут вместе с музыкой"), Switch(options.Lyrics, value => ChangeIsland(island => island with { Lyrics = value }))),
            Row(Tr("Таймер и секундомер"), Tr("Запускаются из поиска: «таймер 10 мин», «секундомер»"), Switch(options.Timer, value => ChangeIsland(island => island with { Timer = value }))),
            Row(Tr("Микрофон и камера"), Tr("Какая программа ими пользуется, и кнопка «выключить микрофон для всех»"), Switch(options.Privacy, value => ChangeIsland(island => island with { Privacy = value }))),
            Row(Tr("Загрузки браузера"), Tr("Из папки «Загрузки»: сколько уже скачано и кнопка «Открыть»"), Switch(options.Downloads, value => ChangeIsland(island => island with { Downloads = value }))),
            Row(Tr("Полка для файлов"), Tr("Поднесите файл к верху экрана и отпустите. Забрать можно всё сразу"), Switch(options.Shelf, value => ChangeIsland(island => island with { Shelf = value }))));
        Card(
            Row(Tr("Раскладка и Caps Lock"), Tr("На секунду при переключении"), Switch(options.Layout, value => ChangeIsland(island => island with { Layout = value }))),
            Row(Tr("Громкость"), Tr("Под курсором — ползунки громкости и яркости. Выключено — плашка внизу"), Switch(options.Volume, value => ChangeIsland(island => island with { Volume = value }))),
            Row(Tr("«Скопировано»"), null, Switch(options.Copied, value => ChangeIsland(island => island with { Copied = value }))),
            Row(Tr("Коды входа"), Tr("Код из уведомления и кнопка «Скопировать». Код никуда не отправляется"), Switch(options.Codes, value => ChangeIsland(island => island with { Codes = value }))),
            Row(Tr("Дела и события"), Tr("Напоминание, когда подошло время"), Switch(options.Agenda, value => ChangeIsland(island => island with { Agenda = value }))),
            Row(Tr("Наушники и геймпады"), Tr("Подключились, отключились, заряд 20 % и ниже"), Switch(options.Devices, value => ChangeIsland(island => island with { Devices = value }))),
            Row(Tr("Смена погоды"), Tr("Например, начался дождь"), Switch(options.Weather, value => ChangeIsland(island => island with { Weather = value }))),
            Row(Tr("Уведомления"), Tr("Без кнопок — в острове, с кнопками остаются справа"), Switch(options.Notifications, value => ChangeIsland(island => island with { Notifications = value }))));
        Note(Tr("Тексты песен ищет lrclib.net: туда отправляются название, исполнитель, альбом и длина песни. Видео в браузере не отправляются. Найденный текст остаётся на диске, и второй раз интернет для него не нужен."));
    }

    private void ChangeIsland(Func<IslandSettings, IslandSettings> change) => ChangeShell(shell => shell with { Island = change(shell.Island) });

    /// <summary>Кнопка с выбранным значением: щелчок открывает список.</summary>
    private static Button Choice<T>(IReadOnlyList<(string Title, T Value)> options, T current, Action<T> changed)
    {
        var button = new Button { MinWidth = 160 };
        Select(current);
        button.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = button };
            foreach (var (title, value) in options)
            {
                var item = new MenuItem { Header = title, IsChecked = EqualityComparer<T>.Default.Equals(value, current) };
                item.Click += (_, _) =>
                {
                    Select(value);
                    changed(value);
                };
                menu.Items.Add(item);
            }

            menu.IsOpen = true;
        };
        return button;

        void Select(T value)
        {
            current = value;
            button.Content = options.First(option => EqualityComparer<T>.Default.Equals(option.Value, value)).Title;
        }
    }

    private void ShowWindows()
    {
        var windows = _settings.Windows;
        Card(
            Row(Tr("Оформлять окна программ"), Tr("Скругление, рамка, стеклянный заголовок и тень"), Switch(windows.Enabled, value => ChangeWindows(style => style with { Enabled = value }))),
            Row(Tr("Стеклянный заголовок"), Tr("У программ с системной рамкой"), Switch(windows.GlassTitleBar, value => ChangeWindows(style => style with { GlassTitleBar = value }))),
            Row(Tr("Мягкая тень активного окна"), null, Switch(windows.ActiveShadow, value => ChangeWindows(style => style with { ActiveShadow = value }))));

        var exclude = windows.Mode == ProcessListMode.Exclude;
        var names = exclude ? windows.Excluded : windows.Included;
        List<UIElement> rows =
        [
            Row(Tr("Список программ"), exclude ? Tr("Оформлять все, кроме перечисленных") : Tr("Оформлять только перечисленные"), Segments(
                [(Tr("Исключения"), ProcessListMode.Exclude), (Tr("Только эти"), ProcessListMode.Include)], windows.Mode, value =>
                {
                    ChangeWindows(style => style with { Mode = value });
                    Refresh();
                })),
        ];
        rows.AddRange(names.Select(name => Row(name, null, Button(Tr("Убрать"), () => SetNames(names.Where(item => item != name))))));

        var input = new TextBox { Width = 190, Margin = new Thickness(0, 0, 8, 0) };
        var add = new StackPanel { Orientation = Orientation.Horizontal };
        add.Children.Add(input);
        add.Children.Add(Button(Tr("Добавить"), () => Add(input.Text)));
        add.Children.Add(Button(Tr("Из открытых…"), () => ChooseRunning(add, Add)));
        ((Button)add.Children[2]).Margin = new Thickness(8, 0, 0, 0);
        rows.Add(Row(Tr("Имя файла"), Tr("Можно со знаком *"), add));
        Card([.. rows]);
        Note(Tr("Полноэкранные игры и видео не оформляются никогда, даже если их нет в списке: на это время прячутся и панели."));

        void Add(string name)
        {
            name = name.Trim();
            if (name.Length > 0 && !names.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                SetNames(names.Append(name));
            }
        }

        void SetNames(IEnumerable<string> changed)
        {
            string[] list = [.. changed];
            ChangeWindows(style => exclude ? style with { Excluded = list } : style with { Included = list });
            Refresh();
        }
    }

    private static void ChooseRunning(UIElement owner, Action<string> choose)
    {
        var menu = new ContextMenu { PlacementTarget = owner };
        var names = WindowActions.TaskWindows().Select(window => WindowInspector.ProcessName(window.Handle)).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).Order();
        foreach (var name in names)
        {
            var item = new MenuItem { Header = name.Replace("_", "__", StringComparison.Ordinal) };
            item.Click += (_, _) => choose(name);
            menu.Items.Add(item);
        }

        menu.IsOpen = true;
    }

    private void ShowKeys()
    {
        var options = _settings.Shell;
        Card(
            Row(Tr("Клавиша Windows открывает Launchpad"), Tr("Сочетания с ней работают как раньше"), Switch(options.ReplaceStart, value => ChangeShell(shell => shell with { ReplaceStart = value }))),
            Row(Tr("Win + Shift + C — пипетка"), Tr("Лупа у курсора, щелчок копирует код цвета. Есть и в меню с каплей"), Switch(options.ColorPicker, value => ChangeShell(shell => shell with { ColorPicker = value }))),
            Row(Tr("Win + Shift + R — запись экрана"), Tr("Весь экран, окно или область. То же сочетание заканчивает запись"), Switch(options.Lively.RecordKey, value => ChangeLively(lively => lively with { RecordKey = value }))),
            Row(Tr("Записывать звук компьютера"), Tr("Микрофон не записывается"), Switch(options.Lively.RecordSound, value => ChangeLively(lively => lively with { RecordSound = value }))),
            Row(Tr("Win + Shift + N — заметки"), Tr("В поиске: «заметка купить ёлку»"), Switch(options.Lively.NotesKey, value => ChangeLively(lively => lively with { NotesKey = value }))),
            Row(Tr("Alt + Tab в стиле macOS"), Tr("Цифра открывает программу по номеру, Delete закрывает окно, Q — программу, H сворачивает"), Switch(options.AppSwitcher, value => ChangeShell(shell => shell with { AppSwitcher = value }))),
            Row(Tr("Alt + Tab поверх игр"), Tr("Тот же переключатель в полном экране. Если игре он мешает, выключите: останется стандартный"), Switch(options.SwitcherInGames, value => ChangeShell(shell => shell with { SwitcherInGames = value }))),
            Row(Tr("Win + 1…9 открывает программы из Dock"), Tr("По порядку слева направо, повторное нажатие сворачивает"), Switch(options.DockKeys, value => ChangeShell(shell => shell with { DockKeys = value }))),
            Row(Tr("Win + A открывает Пункт управления"), Tr("Вместо быстрых настроек Windows, в том числе по щелчку в трее"), Switch(options.ReplaceQuickSettings, value => ChangeShell(shell => shell with { ReplaceQuickSettings = value }))));
        Card(
            Row(Tr("Win + V открывает буфер обмена"), Tr("Тексты и картинки на стекле, поиск и закрепление"), Switch(options.ReplaceClipboard, value => ChangeShell(shell => shell with { ReplaceClipboard = value }))),
            Row(Tr("Win + N открывает уведомления"), Tr("Вместе с календарём, то же по щелчку на часах"), Switch(options.ReplaceNotifications, value => ChangeShell(shell => shell with { ReplaceNotifications = value }))),
            Row(Tr("Всплывающие уведомления на стекле"), Tr("Уведомления с полем ответа показывает сама Windows"), Switch(options.GlassToasts, value => ChangeShell(shell => shell with { GlassToasts = value }))),
            Row(Tr("Миниатюра снимка экрана"), Tr("После Win + Shift + S появляется в углу, щелчок открывает разметку"), Switch(options.ScreenshotThumbnail, value => ChangeShell(shell => shell with { ScreenshotThumbnail = value }))),
            Row(Tr("Индикатор громкости"), Tr("Вместо стандартного, когда звук меняют клавишами"), Switch(options.VolumeIndicator, value => ChangeShell(shell => shell with { VolumeIndicator = value }))),
            Row(Tr("Меню рабочего стола"), Tr("По правому щелчку на свободном месте. С Shift — стандартное"), Switch(options.DesktopMenu, value => ChangeShell(shell => shell with { DesktopMenu = value }))));
        Card(
            Row(Tr("«Не беспокоить» по расписанию"), Tr("Уведомления не всплывают и не звучат, но собираются в центре"), Switch(options.QuietByTime, value => ChangeShell(shell => shell with { QuietByTime = value }))),
            Row(Tr("Включать в"), null, Hour(options.QuietFrom, value => ChangeShell(shell => shell with { QuietFrom = value }))),
            Row(Tr("Выключать в"), null, Hour(options.QuietTo, value => ChangeShell(shell => shell with { QuietTo = value }))));
        Card(
            Row(Tr("Длительность фокуса"), Tr("Таймер в острове и «Не беспокоить». Запускается из поиска словом «фокус» и из Пункта управления, «Ещё»"), Choice(
                [.. new[] { 15, 25, 40, 50, 90 }.Append(options.FocusMinutes).Distinct().Order().Select(minutes => (TimerQuery.Describe(TimeSpan.FromMinutes(minutes)), minutes))],
                options.FocusMinutes, value => ChangeShell(shell => shell with { FocusMinutes = value }))),
            Row(Tr("Затемнять остальные окна"), Tr("Пока идёт фокус, ярким остаётся только активное окно"), Switch(options.FocusDim, value => ChangeShell(shell => shell with { FocusDim = value }))));
        Card(
            Row(Tr("Запускать вместе с Windows"), Tr("Сразу при входе, раньше стандартной панели задач"), Switch(Autostart.IsEnabled, SetAutostart)),
            Row(Tr("Запускать снова после ошибки"), Tr("Не больше трёх раз в час. Windows при этом сначала вернётся в обычный вид"), Switch(options.RestartAfterCrash, value => ChangeShell(shell => shell with { RestartAfterCrash = value }))),
            Row(Tr("Проверять себя после обновлений Windows"), Tr("Если какая-то замена перестала работать, вернётся стандартная, и вы увидите сообщение"), Switch(options.SelfCheck, value => ChangeShell(shell => shell with { SelfCheck = value }))));
        Card(
            Row("Ctrl + Alt + Shift + R", Tr("Закрывает программу и возвращает обычный вид Windows, даже если она зависла"), new TextBlock()),
            Row(Tr("Вернуть всё сейчас"), null, Button(Tr("Выйти и вернуть"), _quit)));
    }

    private void ShowAbout()
    {
        Card(
        [
            ProgramRow(),
            .. UpdateRows(),
        ]);
        Card(AuthorsRow());
        Card(
            Row(Tr("Стекло"), Tr("Перенесено из библиотеки @ybouane/liquidglass, лицензия MIT"), new TextBlock()),
            Row(Tr("Файлы программы"), Tr("Настройки и журнал событий"), Button(Tr("Открыть папку"), () =>
            {
                Directory.CreateDirectory(AppPaths.Data);
                Process.Start(new ProcessStartInfo(AppPaths.Data) { UseShellExecute = true })?.Dispose();
            })),
            TransferRow(),
            Row(Tr("Что-то работает не так?"), Tr("Соберёт сведения о компьютере и журнал, личное уберёт"), Button(Tr("Сообщить о проблеме…"), () =>
            {
                _show = ShowProblem;
                Refresh();
                Scroller.ScrollToTop();
                Motion.Enter(Page, 10);
            })));
        Note(Tr("Экран входа, запросы прав администратора и содержимое чужих программ Windows менять не позволяет, поэтому они выглядят как обычно."));
    }

    /// <summary>Значок, название, версия и кнопка обновления.</summary>
    private Grid ProgramRow()
    {
        var version = typeof(SettingsWindow).Assembly.GetName().Version!;
        var (hint, action) = UpdateState();
        var button = Button(Tr("Обновить"), action ?? (() => { }));
        button.IsEnabled = action is not null;
        var row = Row("LiquidShell", Trf($"Версия {version.ToString(3)}\n{hint}"), button);
        AddPicture(row, new Image { Source = Picture("LiquidShell.ico"), Width = 44, Height = 44 }, 44);
        return row;
    }

    private static Grid AuthorsRow()
    {
        var row = new Grid { Margin = new Thickness(14, 10, 14, 10) };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var author = Row("rem458", Tr("Автор"), new TextBlock());
        AddPicture(author, new System.Windows.Shapes.Ellipse
        {
            Width = 40, Height = 40, Fill = new ImageBrush(Picture("Assets/author.png")) { Stretch = Stretch.UniformToFill },
        }, 40);
        var helper = Row("Claude", Tr("Соавтор, ИИ от Anthropic"), new TextBlock());
        AddPicture(helper, new Image { Source = Picture("Assets/claude.png"), Width = 40, Height = 40 }, 40);
        foreach (var (person, column) in new[] { (author, 0), (helper, 1) })
        {
            person.Margin = new Thickness(0);
            Grid.SetColumn(person, column);
            row.Children.Add(person);
        }

        return row;
    }

    /// <summary>Ставит картинку слева от подписи.</summary>
    private static void AddPicture(Grid row, FrameworkElement picture, double size)
    {
        foreach (UIElement child in row.Children)
        {
            Grid.SetColumn(child, Grid.GetColumn(child) + 1);
        }

        row.ColumnDefinitions.Insert(0, new ColumnDefinition { Width = new GridLength(size + 12) });
        picture.HorizontalAlignment = HorizontalAlignment.Left;
        picture.VerticalAlignment = VerticalAlignment.Center;
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        row.Children.Add(picture);
    }

    /// <summary>Картинка из самой программы; из значка берётся самый крупный размер.</summary>
    private static BitmapFrame Picture(string name)
    {
        using var stream = Application.GetResourceStream(new Uri($"/LiquidShell;component/{name}", UriKind.Relative)).Stream;
        return BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.MaxBy(frame => frame.PixelWidth)!;
    }

    /// <summary>Что написать под версией и что делает кнопка «Обновить»; null — сейчас она не нужна.</summary>
    private (string Hint, Action? Click) UpdateState()
    {
        if (_shell.Updates is not { IsEnabled: true } updates)
        {
            return (Tr("Эта копия собрана вручную. Обновляется та, что скачана со страницы проекта на GitHub"), null);
        }

        var state = updates.State;
        return state.Step switch
        {
            UpdateStep.Checking => (Tr("Проверяю…"), null),
            UpdateStep.Latest => (Tr("Это последняя версия"), Update),
            UpdateStep.Downloading => (Trf($"Скачиваю версию {state.Release!.Version}: {state.Progress * 100:0} %"), null),
            UpdateStep.Installing => (Tr("Ставлю. Программа закроется и откроется сама"), null),
            UpdateStep.Failed => (state.Problem, Update),
            UpdateStep.Available => (Trf($"Вышла версия {state.Release!.Version}. Настройки сохранятся, при неудаче вернётся прежняя"), Update),
            _ => (Tr("Проверит GitHub и поставит новую версию, если она вышла"), Update),
        };

        // Одно нажатие делает всё: проверяет, скачивает и ставит
        async void Update()
        {
            if (updates.State is not { Release: not null, Step: UpdateStep.Available or UpdateStep.Failed })
            {
                await updates.CheckAsync(byUser: true);
            }

            if (updates.State is not { Release: not null, Step: UpdateStep.Available or UpdateStep.Failed })
            {
                return;
            }

            if (!string.Equals(Environment.ProcessPath, Autostart.InstalledPath, StringComparison.OrdinalIgnoreCase))
            {
                OpenPage(updates); // программа запущена без установки: заменять нечего
            }
            else if (await updates.DownloadAsync())
            {
                updates.StartInstall();
            }
        }
    }

    private UIElement[] UpdateRows()
    {
        if (_shell.Updates is not { IsEnabled: true } updates)
        {
            return [];
        }

        return
        [
            Row(Tr("Сообщать о новых версиях"), Tr("Раз в сутки программа спрашивает GitHub о последней версии"), Switch(
                _settings.Shell.CheckUpdates, value => ChangeShell(shell => shell with { CheckUpdates = value }))),
            Row(Tr("Проект на GitHub"), Tr("Что нового, исходный код и прошлые версии"), Button(Tr("Открыть"), () => OpenPage(updates))),
        ];
    }

    private static void OpenPage(Updater updates) => OpenAddress(updates.Page);

    private static void OpenAddress(string address) => Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();

    private void OnUpdate() => Dispatcher.BeginInvoke(() =>
    {
        if (_show == ShowAbout)
        {
            Refresh();
        }
    });

    // --- Изменение настроек ---------------------------------------------------

    private GlassPreset Preset => _target switch
    {
        GlassTarget.TopBar => _settings.TopBar,
        GlassTarget.Dock => _settings.Dock,
        _ => _settings.ControlCenter,
    };

    private void Change(Func<AppSettings, AppSettings> change)
    {
        _settings = change(_settings).Normalized();
        _shell.Update(change);
        ApplyTheme();
        MarkStyle();
    }

    private void ChangeLanguage(AppLanguage language)
    {
        Change(settings => settings with { Language = language });
        if (Lang.WouldBeRussian(language) != Lang.IsRussian)
        {
            _shell.Host.Post(_shell.Restart);
        }
    }

    private void ChangeShell(Func<ShellSettings, ShellSettings> change) =>
        Change(settings => settings with { Shell = change(settings.Shell) });

    private void ChangeWindows(Func<WindowStyleSettings, WindowStyleSettings> change) =>
        Change(settings => settings with { Windows = change(settings.Windows) });

    private void ChangeGlass(Func<GlassPreset, GlassPreset> change)
    {
        var target = _target;
        Change(settings => target switch
        {
            GlassTarget.TopBar => settings with { TopBar = change(settings.TopBar) },
            GlassTarget.Dock => settings with { Dock = change(settings.Dock) },
            _ => settings with { ControlCenter = change(settings.ControlCenter) },
        });
    }

    /// <summary>Настройки могла изменить и сама оболочка, например закрепив программу в Dock.</summary>
    private void OnSettingsApplied(AppSettings settings) => Dispatcher.BeginInvoke(() => _settings = settings);

    private void SetAutostart(bool enabled)
    {
        try
        {
            if (enabled)
            {
                Autostart.Enable();
            }
            else
            {
                Autostart.Disable();
            }

            _shell.RecordAutostart(enabled);
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, Tr("Запуск вместе с Windows"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // --- Построение страниц ---------------------------------------------------

    private void AddSection(string title, string glyph, int color, Action show)
    {
        var button = new RadioButton
        {
            Style = (Style)FindResource("Section"), Content = title, Tag = glyph, GroupName = "Разделы", Background = Fill(color),
        };
        button.Checked += (_, _) =>
        {
            Heading.Text = title;
            (_show, _edited) = (show, null);
            Refresh();
            Scroller.ScrollToTop();
            Motion.Enter(Page, 10);
        };
        Sections.Children.Add(button);
    }

    private void Refresh()
    {
        SaveCity(); // уходя из раздела, не теряем набранное
        (_city, _cityState, _event) = (null, null, null);
        _styles.Clear();
        Page.Children.Clear();
        _show();
    }

    private void Card(params UIElement[] rows) => Page.Children.Add(Look.Card(rows));

    private CheckBox Switch(bool value, Action<bool> changed) => Look.Switch(this, value, changed);

    private Border Segments<T>(IReadOnlyList<(string Title, T Value)> options, T current, Action<T> changed) => Look.Segments(this, options, current, changed);

    private static Grid SliderRow(
        string title, string? hint, double min, double max, float value, Func<float, string> format, Action<float> changed)
    {
        var label = new TextBlock { Text = format(value), Width = 52, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Secondary");
        var slider = new SmoothSlider
        {
            Minimum = min, Maximum = max, Value = value, Width = 220, SmallChange = (max - min) / 100, LargeChange = (max - min) / 10,
        };
        System.Windows.Automation.AutomationProperties.SetName(slider, title);
        slider.ValueChanged += (_, e) =>
        {
            label.Text = format((float)e.NewValue);
            changed((float)e.NewValue);
        };
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(slider);
        panel.Children.Add(label);
        return Row(title, hint, panel);
    }

    private static Button Button(string text, Action click)
    {
        var button = new Button { Content = text };
        button.Click += (_, _) => click();
        return button;
    }

    private void Actions(params UIElement[] buttons)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0, 12) };
        foreach (var button in buttons)
        {
            panel.Children.Add(button);
        }

        Page.Children.Add(panel);
    }

    private void Note(string text)
    {
        var note = new TextBlock { Text = text, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14, 0, 14, 14) };
        note.SetResourceReference(TextBlock.ForegroundProperty, "Secondary");
        Page.Children.Add(note);
    }

    private static string Percent(float value) => Lang.Percent(value);

    private static string Pixels(float value) => $"{value:0} px";

    private void ApplyTheme()
    {
        Paint(Resources, Theme.For(_settings.Appearance).IsDark);
        FontFamily = AppFont.Family(_settings.Shell.Look.Font);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnZoomClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
}
