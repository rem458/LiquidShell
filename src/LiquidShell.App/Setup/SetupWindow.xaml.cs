using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using LiquidShell.App.Settings;
using LiquidShell.App.Shell;
using LiquidShell.Core.Settings;
using static LiquidShell.App.Settings.Look;

namespace LiquidShell.App.Setup;

/// <summary>Для чего открыто окно установки.</summary>
internal enum SetupKind
{
    Fresh,
    Update,
    Repair,
    Remove,
}

/// <summary>Окно установки: слева шаги, справа образец рабочего стола, который сразу показывает выбранное.</summary>
public sealed partial class SetupWindow : Window
{
    private readonly Installer _installer;
    private readonly SetupPreview _preview = new();
    private readonly Action[] _pages;
    private SetupKind _kind;
    private AppSettings _settings;
    private bool _autostart = true;
    private bool _withData;
    private bool _busy;
    private int _page;
    private Action _first = () => { };
    private Action? _second;

    internal SetupWindow(Installer installer, SetupKind kind)
    {
        _installer = installer;
        _kind = kind;
        _settings = new SettingsStore(installer.Place.Settings).Load();
        _pages = [ShowWelcome, ShowLook, ShowFeatures, ShowReady];
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Side.Child = _preview;
        Open(0);
        Closing += (_, e) => e.Cancel = _busy; // бросать на полпути нельзя: останется половина файла
    }

    /// <summary>На первой странице выбрано «Запустить без установки».</summary>
    public bool RunsPortable { get; private set; }

    internal AppSettings Chosen => _settings;

    internal int PageCount => _pages.Length;

    internal bool HasWallpaper => _preview.HasWallpaper;

    /// <summary>Насколько страница не помещается по высоте.</summary>
    internal double Overflow => Scroller.ScrollableHeight;

    /// <summary>Что показать, если запустили скачанный файл.</summary>
    internal static SetupKind KindOf(Installer installer) => installer.Installed is not { } version ? SetupKind.Fresh
        : version == installer.Current ? SetupKind.Repair
        : SetupKind.Update;

    // --- Страницы ---------------------------------------------------------------

    internal void Open(int page)
    {
        _page = page;
        Title = _kind == SetupKind.Remove ? Tr("Удаление LiquidShell") : Tr("Установка LiquidShell");
        ApplyLook();
        Begin(steps: _kind == SetupKind.Fresh);
        if (_kind == SetupKind.Fresh)
        {
            _pages[page]();
        }
        else
        {
            ShowInstalled();
        }

        Reveal();
    }

    private void ShowWelcome()
    {
        Heading(Tr("Windows 11 в\u00A0новом виде"), Tr("Строка меню, Dock, остров и панели на стекле вместо стандартной панели задач."));
        Fact("\uE72E", Tr("Системные файлы не меняются"), Tr("Обычный вид возвращается одним сочетанием клавиш"));
        Fact("\uE77B", Tr("Права администратора не нужны"), Trf($"Ставится только для вас, занимает {_installer.Megabytes} МБ"));
        Fact("\uE7FC", Tr("Игры остаются на весь экран"), Tr("Строка меню и Dock в это время прячутся"));
        Card(Row("Язык · Language", null, Segments(
            [("Русский", AppLanguage.Russian), ("English", AppLanguage.English)], Lang.IsRussian ? AppLanguage.Russian : AppLanguage.English, language =>
            {
                Change(settings => settings with { Language = language });
                Lang.Use(language);
                Open(0);
            })));
        Buttons(Tr("Далее"), () => Open(1), Tr("Запустить без установки"), () =>
        {
            RunsPortable = true;
            Close();
        });
    }

    private void ShowLook()
    {
        Heading(Tr("Внешний вид"), Tr("Образец справа меняется сразу. Потом всё это есть в настройках."));
        Card(
            Row(Tr("Оформление"), null, Segments(
                [(Tr("Как в Windows"), AppearanceMode.Auto), (Tr("Светлое"), AppearanceMode.Light), (Tr("Тёмное"), AppearanceMode.Dark)],
                _settings.Appearance, value => Change(settings => settings with { Appearance = value }))),
            Row(Tr("Остров"), Tr("Музыка, таймер и файлы в центре строки меню"), Segments(
                [(Tr("Стекло"), false), (Tr("Чёрный"), true)], _settings.Shell.Island.Black,
                value => ChangeShell(shell => shell with { Island = shell.Island with { Black = value } }))));
        Card(
            Row(Tr("Цвет от обоев"), Tr("Стекло слегка перенимает их главный цвет"), Switch(
                _settings.Shell.WallpaperTint, value => ChangeShell(shell => shell with { WallpaperTint = value }))),
            Row(Tr("Курсор в стиле macOS"), Tr("При выходе из программы вернётся ваш"), Switch(
                _settings.Shell.MacCursor, value => ChangeShell(shell => shell with { MacCursor = value }))),
            Row(Tr("Виджеты на рабочем столе"), null, Switch(
                _settings.Shell.Widgets, value => ChangeShell(shell => shell with { Widgets = value }))));
        Buttons(Tr("Далее"), () => Open(2), Tr("Назад"), () => Open(0));
    }

    private void ShowFeatures()
    {
        Heading(Tr("Что включить"), null);
        var shell = _settings.Shell;
        var city = new TextBox { Width = 170, Text = shell.WeatherCity };
        city.TextChanged += (_, _) => ChangeShell(options => options with { WeatherCity = city.Text });
        Card(
            Row(Tr("Запускать вместе с Windows"), null, Switch(_autostart, value => _autostart = value)),
            Row(Tr("Скрывать панель задач"), Tr("Вместо неё Dock. При выходе панель вернётся"), Switch(
                shell.HideTaskbar, value => ChangeShell(options => options with { HideTaskbar = value }))),
            Row(Tr("Launchpad по клавише Windows"), Tr("Вместо меню «Пуск»"), Switch(
                shell.ReplaceStart, value => ChangeShell(options => options with { ReplaceStart = value }))),
            Row(Tr("Стеклянный Alt + Tab"), Tr("С живыми миниатюрами окон"), Switch(
                shell.AppSwitcher, value => ChangeShell(options => options with { AppSwitcher = value }))),
            Row(Tr("Оформлять окна программ"), Tr("Скругление, стеклянный заголовок и тень"), Switch(
                _settings.Windows.Enabled, value => Change(settings => settings with { Windows = settings.Windows with { Enabled = value } }))));
        Card(
            Row(Tr("Тексты песен"), Tr("Данные о песне отправляются на lrclib.net"), Switch(
                shell.Island.Lyrics, value => ChangeShell(options => options with { Island = options.Island with { Lyrics = value } }))),
            Row(Tr("Город для погоды"), Tr("Отправляется на open-meteo.com"), city));
        Buttons(Tr("Далее"), () => Open(3), Tr("Назад"), () => Open(1));
    }

    private void ShowReady()
    {
        Heading(Tr("Как вернуть обычный вид"), Tr("Запомните это сочетание. Оно закрывает программу и возвращает вид Windows, даже если программа зависла."));
        Keys("Ctrl", "Alt", "Shift", "R");
        Card(
            Row(Tr("Настройки"), Tr("Значок капли слева вверху → «Настройки LiquidShell…»"), new TextBlock()),
            Row(Tr("Удаление"), Tr("Параметры → Приложения → Установленные приложения"), new TextBlock()),
            Row(Tr("Папка программы"), Path.GetDirectoryName(_installer.Place.Program), new TextBlock()));
        Buttons(Tr("Установить"), () => Install(_settings, _autostart), Tr("Назад"), () => Open(2));
    }

    /// <summary>Единственная страница обновления, переустановки и удаления.</summary>
    private void ShowInstalled()
    {
        var old = _installer.Installed?.ToString(3);
        var fresh = _installer.Current.ToString(3);
        switch (_kind)
        {
            case SetupKind.Update when _installer.Installed > _installer.Current:
                Heading(Tr("Установлена более новая версия"), Trf($"На компьютере {old}, а в этом файле {fresh}. Настройки сохранятся."));
                Buttons(Tr("Поставить старую"), () => Install(null, null), Tr("Отмена"), Close);
                break;

            case SetupKind.Update:
                Heading(Trf($"Обновление до {fresh}"), Trf($"Сейчас установлена {old}. Настройки, закреплённые программы и тексты песен сохранятся."));
                Fact("\uE72C", Tr("Программа закроется на несколько секунд"), Tr("Ненадолго появится обычная панель задач, это нормально"));
                Buttons(Tr("Обновить"), () => Install(null, null), Tr("Отмена"), Close);
                break;

            case SetupKind.Repair:
                Heading(Tr("LiquidShell уже установлена"), Trf($"Версия {old}. Можно поставить её заново, если что-то сломалось, или удалить."));
                Fact("\uE72C", Tr("Переустановка сохраняет настройки"), Tr("Заменяется только файл программы"));
                Buttons(Tr("Переустановить"), () => Install(null, null), Tr("Удалить…"), () =>
                {
                    _kind = SetupKind.Remove;
                    Open(0);
                });
                break;

            default:
                Heading(Tr("Удалить LiquidShell?"), Tr("Вернутся стандартная панель задач, меню «Пуск», курсор и вид окон."));
                Card(Row(Tr("Удалить и мои настройки"), Tr("Вместе с закреплённым в буфере обмена и текстами песен. Вернуть их будет нельзя"), Switch(
                    _withData, value => _withData = value)));
                Buttons(Tr("Удалить"), Remove, Tr("Отмена"), Close);
                break;
        }
    }

    // --- Работа -------------------------------------------------------------------

    private void Install(AppSettings? settings, bool? autostart) => Run(
        Tr("Устанавливаю"), progress => _installer.Install(settings, autostart, progress), () =>
        {
            Heading(Tr("Готово"), Tr("LiquidShell установлена."));
            Fact("\uE765", "Ctrl + Alt + Shift + R", Tr("Это сочетание в любой момент вернёт обычный вид Windows"));
            Buttons(Tr("Запустить"), () =>
            {
                _installer.Launch();
                Close();
            }, Tr("Закрыть"), Close);
        });

    private void Remove() => Run(Tr("Удаляю"), _ => _installer.Remove(_withData), () =>
    {
        Heading(Tr("LiquidShell удалена"), _withData ? Tr("Windows снова выглядит как раньше.") : Tr("Windows снова выглядит как раньше. Настройки сохранены на случай, если захотите вернуться."));
        Buttons(Tr("Закрыть"), Close, null, null);
    });

    private async void Run(string title, Action<Action<double>> work, Action finished)
    {
        _busy = true;
        Begin(steps: false);
        Heading(title + "…", Tr("Это займёт несколько секунд."));
        var bar = new Border { Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        bar.SetResourceReference(Border.BackgroundProperty, "Accent");
        var track = new Border { Height = 4, CornerRadius = new CornerRadius(2), Child = bar, Margin = new Thickness(0, 8, 0, 0) };
        track.SetResourceReference(Border.BackgroundProperty, "Control");
        Body.Children.Add(track);
        (First.Visibility, Second.Visibility) = (Visibility.Hidden, Visibility.Hidden);
        Reveal();
        try
        {
            await Task.Run(() => work(done => Dispatcher.BeginInvoke(() => bar.Width = track.ActualWidth * done)));
            Begin(steps: false);
            finished();
        }
        catch (Exception error)
        {
            Log.Write($"Установка: {error}");
            Begin(steps: false);
            Heading(Tr("Не получилось"), error.Message);
            Fact("\uE946", Tr("Можно попробовать ещё раз"), Tr("Если не помогает, перезагрузите компьютер и повторите"));
            Buttons(Tr("Повторить##ещё раз"), () => Run(title, work, finished), Tr("Закрыть"), Close);
        }
        finally
        {
            _busy = false;
        }

        Reveal();
    }

    // --- Части страницы --------------------------------------------------------------

    private void Begin(bool steps)
    {
        Body.Children.Clear();
        Steps.Children.Clear();
        Scroller.ScrollToTop();
        for (var i = 0; steps && i < _pages.Length; i++)
        {
            var mark = new Border { Width = i == _page ? 22 : 8, Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(5, 0, 0, 0) };
            mark.SetResourceReference(Border.BackgroundProperty, i <= _page ? "Accent" : "Track");
            Steps.Children.Add(mark);
        }
    }

    private void Heading(string title, string? text)
    {
        Body.Children.Add(new TextBlock
        {
            Text = title, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), FontSize = 30, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, LineHeight = 38, Margin = new Thickness(0, 0, 0, text is null ? 14 : 8),
        });
        if (text is not null)
        {
            var note = new TextBlock { Text = text, FontSize = 14, LineHeight = 21, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 22) };
            note.SetResourceReference(TextBlock.ForegroundProperty, "Secondary");
            Body.Children.Add(note);
        }
    }

    private void Fact(string glyph, string title, string text)
    {
        var sign = new TextBlock
        {
            Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var tile = new Border { Width = 42, Height = 42, CornerRadius = new CornerRadius(10), Child = sign, BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Top };
        tile.SetResourceReference(Border.BackgroundProperty, "Card");
        tile.SetResourceReference(Border.BorderBrushProperty, "Line");
        var note = new TextBlock { Text = text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        note.SetResourceReference(TextBlock.ForegroundProperty, "Secondary");
        var words = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        words.Children.Add(note);
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 18) };
        row.Children.Add(tile);
        row.Children.Add(words);
        Body.Children.Add(row);
    }

    private void Keys(params string[] names)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 24) };
        foreach (var name in names)
        {
            var key = new Border
            {
                Height = 52, MinWidth = 52, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 10, 0), CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1, 1, 1, 3),
                Child = new TextBlock { Text = name, FontSize = 16, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            key.SetResourceReference(Border.BackgroundProperty, "Card");
            key.SetResourceReference(Border.BorderBrushProperty, "Track");
            row.Children.Add(key);
        }

        Body.Children.Add(row);
    }

    private void Card(params UIElement[] rows) => Body.Children.Add(Look.Card(rows));

    private CheckBox Switch(bool value, Action<bool> changed) => Look.Switch(this, value, changed);

    private Border Segments<T>(IReadOnlyList<(string Title, T Value)> options, T current, Action<T> changed) => Look.Segments(this, options, current, changed);

    private void Buttons(string first, Action firstClick, string? second, Action? secondClick)
    {
        (First.Content, _first, First.Visibility) = (first, firstClick, Visibility.Visible);
        (Second.Content, _second, Second.Visibility) = (second, secondClick, second is null ? Visibility.Hidden : Visibility.Visible);
    }

    /// <summary>Новая страница мягко выезжает снизу.</summary>
    private void Reveal()
    {
        if (!IsLoaded || !SystemParameters.ClientAreaAnimation)
        {
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var length = TimeSpan.FromMilliseconds(260);
        var shift = new TranslateTransform();
        Body.RenderTransform = shift;
        Body.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, length) { EasingFunction = ease });
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, length) { EasingFunction = ease });
    }

    // --- Выбор ------------------------------------------------------------------------

    internal void Change(Func<AppSettings, AppSettings> change)
    {
        _settings = change(_settings);
        ApplyLook();
    }

    private void ChangeShell(Func<ShellSettings, ShellSettings> change) => Change(settings => settings with { Shell = change(settings.Shell) });

    /// <summary>Строгий вид: только чёрное, белое и серое. Цвет остаётся обоям на образце.</summary>
    private void ApplyLook()
    {
        var dark = Theme.For(_settings.Appearance).IsDark;
        Paint(Resources, dark);
        Resources["Page"] = Fill(dark ? 0x161617 : 0xFBFBFD);
        Resources["Card"] = Fill(dark ? 0x212123 : 0xFFFFFF);
        Resources["Accent"] = Fill(dark ? 0xF5F5F7 : 0x1D1D1F);
        Resources["OnAccent"] = Fill(dark ? 0x161617 : 0xFFFFFF);
        _preview.Update(dark, _settings.Shell, plain: _kind == SetupKind.Remove);
    }

    private void OnFirstClick(object sender, RoutedEventArgs e) => _first();

    private void OnSecondClick(object sender, RoutedEventArgs e) => _second?.Invoke();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
}
