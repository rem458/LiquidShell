using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using LiquidShell.App.Setup;
using LiquidShell.App.Shell;
using LiquidShell.Core.Safety;
using LiquidShell.Core.Search;
using LiquidShell.Core.Settings;
using LiquidShell.Native.Devices;
using LiquidShell.Native.Shell;
using Microsoft.Win32;
using static LiquidShell.App.Settings.Look;

namespace LiquidShell.App.Settings;

/// <summary>Готовые стили, свои команды, перенос настроек и сообщение о проблеме.</summary>
public sealed partial class SettingsWindow
{
    private const int NewCommand = -1;

    private readonly List<RadioButton> _styles = [];
    private int? _edited;
    private string _draftName = "";
    private List<string> _draftItems = [];
    private string _story = "";
    private string? _report;

    // --- Готовые стили ----------------------------------------------------------

    private UniformGrid StyleTiles()
    {
        var grid = new UniformGrid { Columns = 5, Margin = new Thickness(9, 10, 9, 8) };
        _styles.Clear();
        foreach (var (title, style) in new[]
        {
            (Tr("Обычный"), AppStyle.Regular), (Tr("Прозрачный"), AppStyle.Clear), (Tr("Матовый"), AppStyle.Frosted),
            (Tr("Чёрный##стиль"), AppStyle.Black), (Tr("Под обои"), AppStyle.Wallpaper),
        })
        {
            var tile = new RadioButton { Style = (Style)FindResource("Tile"), Tag = title, Content = StylePicture(style), GroupName = "Стили" };
            System.Windows.Automation.AutomationProperties.SetName(tile, title);
            tile.Click += (_, _) =>
            {
                Change(settings => AppStyles.Apply(settings, style));
                Refresh();
            };
            _styles.Add(tile);
            grid.Children.Add(tile);
        }

        MarkStyle();
        return grid;
    }

    /// <summary>Отмечает действующий стиль. Если ползунки стоят иначе, не отмечен ни один.</summary>
    private void MarkStyle()
    {
        var current = AppStyles.Find(_settings);
        for (var i = 0; i < _styles.Count; i++)
        {
            _styles[i].IsChecked = (int?)current == i;
        }
    }

    /// <summary>Маленький рабочий стол: строка меню, панель и Dock в этом стиле.</summary>
    private static Border StylePicture(AppStyle style)
    {
        var (color, opacity, edge) = style switch
        {
            AppStyle.Clear => (0xFFFFFF, 0.2, 0.75),
            AppStyle.Frosted => (0xF4F4F7, 0.86, 0.3),
            AppStyle.Black => (0x101012, 0.93, 0.22),
            AppStyle.Wallpaper => (0xD9C8FF, 0.72, 0.45),
            _ => (0xFFFFFF, 0.5, 0.45),
        };
        var picture = new Grid { Height = 58 };
        picture.Children.Add(Glass(double.NaN, 6, 0, HorizontalAlignment.Stretch, VerticalAlignment.Top, default));
        picture.Children.Add(Glass(30, 26, 5, HorizontalAlignment.Right, VerticalAlignment.Top, new Thickness(0, 10, 5, 0)));
        picture.Children.Add(Glass(46, 11, 4, HorizontalAlignment.Center, VerticalAlignment.Bottom, new Thickness(0, 0, 0, 4)));
        return new Border
        {
            CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = picture,
            Background = new LinearGradientBrush(
                [
                    new GradientStop(Color.FromRgb(0x3A, 0x7B, 0xF7), 0), new GradientStop(Color.FromRgb(0x9B, 0x5C, 0xF6), 0.55),
                    new GradientStop(Color.FromRgb(0xFF, 0x9A, 0x5A), 1),
                ], new Point(0, 0), new Point(1, 1)),
        };

        Border Glass(double width, double height, double radius, HorizontalAlignment x, VerticalAlignment y, Thickness margin) => new()
        {
            Width = width, Height = height, CornerRadius = radius > 0 ? new CornerRadius(radius) : new CornerRadius(8, 8, 0, 0), Margin = margin,
            HorizontalAlignment = x, VerticalAlignment = y,
            Background = Fill(color, opacity), BorderBrush = Fill(0xFFFFFF, edge), BorderThickness = new Thickness(radius > 0 ? 1 : 0),
        };
    }

    // --- Поиск и свои команды -----------------------------------------------------

    private void ShowSearch()
    {
        var options = _settings.Shell;
        Card(
            Row(Tr("Alt + Пробел открывает поиск"), _shell.IsSearchHotkeyBusy ? Tr("Сочетание занято другой программой") : Tr("Программы, файлы, вычисления, «таймер 10 мин», «стоматолог завтра в 15:00», «yt котики»"), Switch(options.SearchHotkey, value => ChangeShell(shell => shell with { SearchHotkey = value }))),
            Row(Tr("Win + S открывает поиск"), Tr("Вместо поиска Windows. То же с Win + Q"), Switch(options.ReplaceSearch, value => ChangeShell(shell => shell with { ReplaceSearch = value }))),
            Row(Tr("Искать файлы"), Tr("По именам и внутри документов, если они есть в поиске Windows"), Switch(options.SearchFiles, value => ChangeShell(shell => shell with { SearchFiles = value }))));

        List<UIElement> rows = [];
        for (var i = 0; i < options.Commands.Count; i++)
        {
            var (index, command) = (i, options.Commands[i]);
            rows.Add(Row(command.Name, string.Join(", ", command.Items.Select(ItemName)), Buttons(
                Button(Tr("Изменить"), () => Edit(index, command)),
                Button(Tr("Убрать"), () => SetCommands(options.Commands.Where((_, place) => place != index))))));
        }

        rows.Add(Row(Tr("Свои команды"), Tr("Например, «работа» в поиске откроет почту, редактор и сайт сразу"), Button(Tr("Добавить…"), () => Edit(NewCommand, new UserCommand("", [])))));
        Card([.. rows]);
        if (_edited is not null)
        {
            CommandEditor();
        }

        Note(Tr("Наберите в поиске название команды или его начало и нажмите Enter."));
    }

    internal void Edit(int index, UserCommand command)
    {
        (_edited, _draftName, _draftItems) = (index, command.Name, [.. command.Items]);
        Refresh();
    }

    private void CommandEditor()
    {
        var name = new TextBox { Width = 220, Text = _draftName };
        name.TextChanged += (_, _) => _draftName = name.Text;
        List<UIElement> rows = [Row(Tr("Название команды"), Tr("Слово, которое вы будете набирать в поиске"), name)];
        rows.AddRange(_draftItems.Select(item => Row(ItemName(item), item.Contains("://", StringComparison.Ordinal) || Path.IsPathFullyQualified(item) ? item : null, Button(Tr("Убрать"), () =>
        {
            _draftItems.Remove(item);
            Refresh();
        }))));

        var programs = new Button { Content = Tr("Программа…") };
        programs.Click += (_, _) => ChooseProgram(programs);
        rows.Add(Row(Tr("Что открывать"), null, Buttons(
            programs,
            Button(Tr("Файл…"), () =>
            {
                var dialog = new OpenFileDialog { Title = Tr("Файлы для команды"), Multiselect = true, DereferenceLinks = false };
                if (dialog.ShowDialog(this) == true)
                {
                    AddItems(dialog.FileNames);
                }
            }),
            Button(Tr("Папка…"), () =>
            {
                var dialog = new OpenFolderDialog { Title = Tr("Папки для команды"), Multiselect = true };
                if (dialog.ShowDialog(this) == true)
                {
                    AddItems(dialog.FolderNames);
                }
            }))));
        var site = new TextBox { Width = 220 };
        site.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                AddSite();
            }
        };
        rows.Add(Row(Tr("Сайт"), Tr("Например, mail.google.com"), Buttons(site, Button(Tr("Добавить"), AddSite))));
        Card([.. rows]);
        var save = Button(Tr("Сохранить команду"), () =>
        {
            AddSite(); // набранный, но не добавленный адрес тоже не теряем
            SaveCommand();
        });
        Actions(Buttons(Button(Tr("Отмена"), () =>
        {
            _edited = null;
            Refresh();
        }), save));

        void AddSite()
        {
            if (UserCommand.AddressOf(site.Text) is { } address)
            {
                AddItems([address]);
            }
        }
    }

    internal void AddItems(IEnumerable<string> items)
    {
        _draftItems = [.. _draftItems.Concat(items).Distinct(StringComparer.OrdinalIgnoreCase)];
        Refresh();
    }

    internal void SaveCommand()
    {
        if (_edited is not { } index)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_draftName) || _draftItems.Count == 0)
        {
            MessageBox.Show(this, Tr("Назовите команду и добавьте хотя бы одну программу, файл или сайт."), Tr("Свои команды"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var command = new UserCommand(_draftName.Trim(), [.. _draftItems]);
        var commands = _settings.Shell.Commands.ToList();
        if (index >= 0 && index < commands.Count)
        {
            commands[index] = command;
        }
        else
        {
            commands.Add(command);
        }

        _edited = null;
        SetCommands(commands);
    }

    private void SetCommands(IEnumerable<UserCommand> commands)
    {
        UserCommand[] list = [.. commands];
        _edited = null;
        ChangeShell(shell => shell with { Commands = list });
        Refresh();
    }

    /// <summary>Список программ из Launchpad: другие можно выбрать файлом.</summary>
    private void ChooseProgram(Button owner) => _shell.Host.Post(() =>
    {
        var apps = _shell.LaunchpadCandidates.Where(_shell.IsInLaunchpad).ToList();
        Dispatcher.BeginInvoke(() =>
        {
            var menu = new ContextMenu { PlacementTarget = owner, MaxHeight = 420 };
            foreach (var app in apps)
            {
                var item = new MenuItem { Header = app.Name.Replace("_", "__", StringComparison.Ordinal) };
                item.Click += (_, _) => AddItems([app.Id]);
                menu.Items.Add(item);
            }

            menu.IsOpen = true;
        });
    });

    private string ItemName(string item) => _shell.Apps.Installed.FirstOrDefault(app => string.Equals(app.Id, item, StringComparison.OrdinalIgnoreCase))?.Name
        ?? (Uri.TryCreate(item, UriKind.Absolute, out var address) && !address.IsFile ? address.Host : Path.GetFileNameWithoutExtension(item) is { Length: > 0 } name ? name : item);

    private static StackPanel Buttons(params FrameworkElement[] items)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var item in items)
        {
            item.Margin = new Thickness(panel.Children.Count > 0 ? 8 : 0, 0, 0, 0);
            panel.Children.Add(item);
        }

        return panel;
    }

    // --- Перенос настроек -----------------------------------------------------------

    private static string Profile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static Version ProgramVersion => typeof(SettingsWindow).Assembly.GetName().Version!;

    private Grid TransferRow() => Row(Tr("Перенос настроек"), Tr("Все настройки в одном файле: его можно загрузить на другом компьютере"), Buttons(
        Button(Tr("Сохранить…"), () =>
        {
            var dialog = new SaveFileDialog { Filter = Tr("Настройки LiquidShell|*.json"), FileName = "LiquidShell.json", Title = Tr("Перенос настроек") };
            if (dialog.ShowDialog(this) == true)
            {
                Try(() => ExportTo(dialog.FileName));
            }
        }),
        Button(Tr("Загрузить…"), () =>
        {
            var dialog = new OpenFileDialog { Filter = Tr("Настройки LiquidShell|*.json"), Title = Tr("Перенос настроек") };
            if (dialog.ShowDialog(this) == true)
            {
                Try(() => ImportFrom(dialog.FileName, () => MessageBox.Show(
                    this, Tr("Нынешние настройки заменятся настройками из файла. Их копия останется в папке программы: settings-before.json."),
                    Tr("Перенос настроек"), MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK));
            }
        })));

    private void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException)
        {
            MessageBox.Show(this, error.Message, Tr("Перенос настроек"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal void ExportTo(string file) => File.WriteAllText(file, SettingsTransfer.Export(_settings, ProgramVersion, Profile));

    internal void ImportFrom(string file, Func<bool> confirm, string? backup = null)
    {
        const long limit = 8 * 1024 * 1024; // настройки весят килобайты: больше может быть только чужой файл
        if (new FileInfo(file).Length > limit)
        {
            throw new FormatException(Tr("Это не файл настроек LiquidShell или он повреждён."));
        }

        var loaded = SettingsTransfer.Import(File.ReadAllText(file), Profile, path => File.Exists(path) || Directory.Exists(path));
        if (!confirm())
        {
            return;
        }

        new SettingsStore(backup ?? Path.Combine(AppPaths.Data, "settings-before.json")).Save(_settings);
        Change(_ => loaded);
        Refresh();
        if (Lang.WouldBeRussian(loaded.Language) != Lang.IsRussian)
        {
            _shell.Host.Post(_shell.Restart);
        }
    }

    // --- Сообщение о проблеме -----------------------------------------------------------

    /// <summary>Открывает страницу с готовым текстом: нужно для снимков в тестах.</summary>
    internal void OpenProblem(string story, string report)
    {
        (_story, _report) = (story, report);
        _show = ShowProblem;
        Refresh();
    }

    private void ShowProblem()
    {
        Heading.Text = Tr("Сообщить о проблеме");
        var story = new TextBox
        {
            Text = _story, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 74, MaxHeight = 160,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(14, 0, 14, 14),
        };
        story.TextChanged += (_, _) => _story = story.Text;
        System.Windows.Automation.AutomationProperties.SetName(story, Tr("Что случилось"));
        Card(Header(Tr("Что случилось"), Tr("Что вы делали, что ожидали увидеть и что вышло")), story);

        var journal = new TextBox
        {
            Text = _report ?? ReportText(), AcceptsReturn = true, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 11, Height = 210,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(14, 0, 14, 14),
        };
        System.Windows.Automation.AutomationProperties.SetName(journal, Tr("Что будет отправлено"));
        Card(Header(Tr("Что будет отправлено"), Tr("Имя пользователя, имя компьютера и адреса почты убраны. Лишнее можно стереть прямо здесь")), journal);

        var project = _shell.Updates?.Project ?? "";
        List<FrameworkElement> buttons = [Button(Tr("Назад"), () =>
        {
            Heading.Text = Tr("О программе");
            _show = ShowAbout;
            Refresh();
        }), Button(Tr("Скопировать"), () => Copy(journal.Text))];
        if (project.Length > 0)
        {
            buttons.Add(Button(Tr("Скопировать и открыть GitHub"), () =>
            {
                var title = _story.Trim().ReplaceLineEndings("\n").Split('\n')[0];
                var address = ProblemReport.AddressOf(
                    project, title.Length > 80 ? title[..80] : title, _story,
                    Tr("Журнал уже скопирован: вставьте его под этой строкой (Ctrl + V).") + "\n", out var isCut);
                Copy(isCut ? $"{_story.Trim()}\n\n{journal.Text}" : journal.Text); // длинный рассказ целиком есть в скопированном
                OpenAddress(address);
            }));
        }

        Actions(Buttons([.. buttons]));
        Note(Tr("Сама программа ничего не отправляет: откроется страница GitHub, где вы вставите скопированное и нажмёте кнопку. Сообщение там увидят все, и для него нужна учётная запись GitHub."));

        static Grid Header(string title, string hint)
        {
            var row = Row(title, hint, new TextBlock());
            row.Margin = new Thickness(14, 6, 14, 2);
            return row;
        }

        static void Copy(string text)
        {
            try
            {
                Clipboard.SetText(text);
            }
            catch (System.Runtime.InteropServices.ExternalException error)
            {
                Log.Write($"Буфер обмена занят: {error.Message}");
            }
        }
    }

    /// <summary>Сведения о компьютере и конец журнала без личных данных.</summary>
    internal string ReportText(string? log = null)
    {
        const int lines = 80;
        var host = _shell.Host;
        var battery = PowerService.GetBattery();
        var release = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion", null);
        var revision = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR", null);
        string[] facts =
        [
            $"LiquidShell {ProgramVersion.ToString(3)}",
            $"Windows 11 {release} ({Environment.OSVersion.Version.Build}.{revision}), {CultureInfo.CurrentUICulture.Name}",
            Trf($"Видеокарта: {host.AdapterName}"),
            Trf($"Экран: {host.Screen.Width} × {host.Screen.Height}, масштаб {MathF.Round(host.Scale * 100f)} %"),
            Trf($"Живое стекло: {(_settings.LiveGlass ? Tr("да") : Tr("нет##ответ"))}, аккумулятор: {(battery is null ? Tr("нет##ответ") : Tr("да"))}"),
        ];
        var text = $"```\n{string.Join('\n', facts)}\n\n{string.Join('\n', ReadLog(log ?? AppPaths.Log).TakeLast(lines))}\n```";
        return ProblemReport.Clean(text, Profile, Environment.UserName, Environment.MachineName);
    }

    private static string[] ReadLog(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().TrimEnd().ReplaceLineEndings("\n").Split('\n');
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [Tr("Журнала нет")];
        }
    }
}
