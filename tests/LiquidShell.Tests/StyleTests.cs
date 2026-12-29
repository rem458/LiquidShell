using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiquidShell.App.Settings;
using LiquidShell.App.Shell;
using LiquidShell.Core.Imaging;
using LiquidShell.Core.Safety;
using LiquidShell.Core.Search;
using LiquidShell.Core.Settings;
using LiquidShell.Native.Devices;
using LiquidShell.Native.Shell;
using LiquidShell.Rendering.Composition;
using Xunit;
using MediaState = LiquidShell.Native.Devices.MediaState;

namespace LiquidShell.Tests;

/// <summary>Стили, перенос настроек, папки, свои команды и сообщение о проблеме.</summary>
public sealed class StyleTests
{
    private const string Home = @"C:\Users\Имя Фамилия";

    [Fact]
    public void Стиль_узнаётся_после_выбора_и_теряется_при_своих_настройках()
    {
        Assert.Equal(AppStyle.Regular, AppStyles.Find(new AppSettings()));
        foreach (var from in Enum.GetValues<AppStyle>())
        {
            foreach (var to in Enum.GetValues<AppStyle>())
            {
                var settings = AppStyles.Apply(AppStyles.Apply(new AppSettings(), from), to);
                Assert.Equal(to, AppStyles.Find(settings));
                Assert.Equal(settings, settings.Normalized()); // все значения допустимы
                Assert.Equal(to == AppStyle.Black, settings.Shell.Island.Black);
                Assert.Equal(to == AppStyle.Black ? AppearanceMode.Dark : AppearanceMode.Auto, settings.Appearance);
            }
        }

        var own = AppStyles.Apply(new AppSettings { Appearance = AppearanceMode.Light, Shell = new ShellSettings { DockIconSize = 60f } }, AppStyle.Clear);
        Assert.Equal((AppearanceMode.Light, 60f), (own.Appearance, own.Shell.DockIconSize)); // чужого стиль не трогает
        Assert.Null(AppStyles.Find(own with { Dock = own.Dock with { Blur = 1f } }));
    }

    [Fact]
    public void Настройки_переносятся_без_имени_пользователя()
    {
        var settings = new AppSettings
        {
            GlassTint = 0.3f,
            Shell = new ShellSettings
            {
                Pinned = ["Microsoft.Windows.Explorer", Home + @"\Программа.exe", @"D:\Нет\Такой.exe"],
                DockFolders = [Home + @"\Downloads", @"E:\Пропала"],
                LaunchpadFolders = [new AppFolder("Игры", ["а", "б"])],
                Commands = [new UserCommand("работа", ["https://mail.google.com", Home + @"\План.docx", "Microsoft.Windows.Explorer", @"\\чужой\файл.exe", "file://чужой/а.exe"])],
            },
        }.Normalized();
        var text = SettingsTransfer.Export(settings, new Version(2, 3, 0), Home);
        Assert.DoesNotContain("Users", text);
        Assert.DoesNotContain(Home, System.Text.RegularExpressions.Regex.Unescape(text));

        const string other = @"D:\Люди\Другой";
        var loaded = SettingsTransfer.Import(text, other, path => path.StartsWith(other, StringComparison.Ordinal));
        Assert.Equal(["Microsoft.Windows.Explorer", other + @"\Программа.exe"], loaded.Shell.Pinned);
        Assert.Equal([other + @"\Downloads"], loaded.Shell.DockFolders);
        Assert.Equal(["https://mail.google.com", other + @"\План.docx", "Microsoft.Windows.Explorer"], loaded.Shell.Commands[0].Items);
        Assert.Equal((0.3f, new AppFolder("Игры", ["а", "б"])), (loaded.GlassTint, loaded.Shell.LaunchpadFolders[0]));
        Assert.Equal(settings, SettingsTransfer.Import(text, Home, _ => true) with { Shell = settings.Shell });
    }

    [Theory]
    [InlineData("")]
    [InlineData("не json")]
    [InlineData("[]")]
    [InlineData("{\"GlassTint\": 1}")]
    [InlineData("{\"Program\": \"Другая\", \"Settings\": {}}")]
    [InlineData("{\"Program\": \"LiquidShell\", \"Settings\": {\"GlassTint\": \"много\"}}")]
    public void Чужой_файл_не_принимается(string text) =>
        Assert.Throws<FormatException>(() => SettingsTransfer.Import(text, Home, _ => true));

    [Fact]
    public void Программа_лежит_только_в_одной_папке()
    {
        AppFolder[] folders = [new("Игры", ["а", "б"]), new("Работа", ["в"])];
        Assert.Equal([new("Игры", ["а", "б", "в"])], AppFolder.Move(folders, "В", 0).Select(folder => folder with { Apps = [.. folder.Apps.Select(id => id.ToLowerInvariant())] }));
        Assert.Equal([new("Игры", ["б"]), new("Работа", ["в", "а"])], AppFolder.Move(folders, "а", 1));
        Assert.Equal([folders[0]], AppFolder.Move(folders, "в", null));
        Assert.Equal(folders, AppFolder.Move(folders, "а", 0)); // уже там

        var clean = new ShellSettings { LaunchpadFolders = [new(" Игры ", ["а", "А", ""]), new("Пусто", []), new(null!, ["а", "б"]), null!] }.Normalized().LaunchpadFolders;
        Assert.Equal([new("Игры", ["а"]), new("", ["б"])], clean);
        Assert.NotEqual(new ShellSettings(), new ShellSettings { LaunchpadFolders = folders });
        Assert.Equal(new ShellSettings { LaunchpadFolders = [new("Игры", ["а"])] }, new ShellSettings { LaunchpadFolders = [new("Игры", ["а"])] });
        Assert.NotEqual(new ShellSettings(), new ShellSettings { FocusDim = false });
        Assert.NotEqual(new ShellSettings(), new ShellSettings { Commands = [new("а", ["б"])] });
    }

    [Theory]
    [InlineData("mail.google.com", "https://mail.google.com")]
    [InlineData(" http://example.org/a?b=1 ", "http://example.org/a?b=1")]
    [InlineData("почта", null)]
    [InlineData("не адрес.ru", null)]
    [InlineData("file:///C:/a.exe", null)]
    [InlineData("ms-settings://x.y", null)]
    [InlineData(@"C:\a.exe", null)]
    [InlineData("", null)]
    public void Адрес_сайта_дополняется(string text, string? address) => Assert.Equal(address, UserCommand.AddressOf(text));

    [Theory]
    [InlineData("фокус", 25)]
    [InlineData("Фокус 40 мин", 40)]
    [InlineData("focus 1 h", 60)]
    [InlineData("помодоро 15", 15)]
    [InlineData("фокусник", null)]
    [InlineData("фокус завтра", null)]
    public void Фокус_понимает_запись(string query, int? minutes)
    {
        var found = FocusQuery.TryParse(query, TimeSpan.FromMinutes(25), out var length);
        Assert.Equal(minutes, found ? (int)length.TotalMinutes : (int?)null);
    }

    [Fact]
    public void Из_сообщения_о_проблеме_убрано_личное()
    {
        var text = ProblemReport.Clean(
            """
            Не открыт C:\Users\Имя Фамилия\Документы\а.txt на HOME-PC
            Путь c:\users\Другой\x и "C:\\Users\\Third\\y", общая C:\Users\Public\z
            Почта name.last+tag@mail.example.com, сеть 192.168.0.15, версия 10.0.26100.1
            Пользователь имя вошёл, а имянный список цел
            """, Home, "имя", "HOME-PC");
        Assert.DoesNotContain("Фамилия", text);
        Assert.DoesNotContain("Другой", text);
        Assert.DoesNotContain("Third", text);
        Assert.DoesNotContain("HOME-PC", text);
        Assert.DoesNotContain("example.com", text);
        Assert.DoesNotContain("192.168", text);
        Assert.Contains(@"%USERPROFILE%\Документы\а.txt", text);
        Assert.Contains(@"C:\Users\Public\z", text);
        Assert.Contains("10.0.26100.1", text);
        Assert.Contains("имянный список", text);
        Assert.DoesNotContain("Пользователь имя", text);
    }

    [Fact]
    public void Адрес_сообщения_не_длиннее_разрешённого()
    {
        var story = string.Concat(Enumerable.Repeat("описание 🙂 ", 500)); // одна длинная строка тоже должна дойти
        var address = ProblemReport.AddressOf("example/shell", "Не работает & всё", story, "Журнал", out var isCut);
        Assert.True(isCut);
        Assert.InRange(address.Length, 6900, 7000);
        Assert.StartsWith("https://github.com/example/shell/issues/new?title=%D0%9D%D0%B5%20", address);
        var body = Uri.UnescapeDataString(address[(address.IndexOf("&body=", StringComparison.Ordinal) + 6)..]);
        Assert.StartsWith("описание 🙂 описание", body);
        Assert.EndsWith("…\n\nЖурнал", body);
        Assert.DoesNotContain('\uFFFD', body);
        Assert.EndsWith("&body=" + Uri.EscapeDataString("Коротко\n\nЖурнал"), ProblemReport.AddressOf("example/shell", "а", " Коротко\r\n", "Журнал", out isCut));
        Assert.False(isCut);
    }
}

public sealed partial class ShellTests
{
    /// <summary>Нажимает на область и ведёт её к другой точке. С задержкой значок поднимается, без неё страница листается.</summary>
    private static void Carry(Launchpad panel, object key, Native.NativePoint to)
    {
        var from = panel.PointOf(key) ?? throw new InvalidOperationException($"Нет области {key}");
        var bounds = panel.Window.Bounds;
        void Act(PointerAction action, int x, int y) => panel.Act(new PointerEvent(action, x - bounds.Left, y - bounds.Top, 0));
        Act(PointerAction.Move, from.X, from.Y);
        Act(PointerAction.Down, from.X, from.Y);
        Thread.Sleep(380);
        panel.WatchHold();
        Assert.True(panel.IsLifted);
        Act(PointerAction.Move, (from.X + to.X) / 2, (from.Y + to.Y) / 2);
        Act(PointerAction.Move, to.X, to.Y);
        Act(PointerAction.Up, to.X, to.Y);
        Assert.False(panel.IsLifted);
    }

    [Theory]
    [InlineData(AppearanceMode.Light)]
    [InlineData(AppearanceMode.Dark)]
    public void Папки_Launchpad_рисуются_и_собираются_мышью(AppearanceMode mode) => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings { Appearance = mode });
        var shell = stage.Shell;
        var pad = shell.Launchpad;
        IReadOnlyList<AppFolder> Folders() => shell.Host.Settings.Shell.LaunchpadFolders;
        var launched = new List<string>();
        pad.Open();
        stage.Snapshot("временный", pad);
        var ids = shell.LaunchpadCandidates.Where(shell.IsInLaunchpad).Select(app => app.Id).ToList();

        // Значок на значок: появляется папка, и её сразу можно назвать
        Carry(pad, 1, pad.PointOf(0)!.Value);
        stage.Pump(() => Folders().Count == 1);
        Assert.Equal([ids[0], ids[1]], Folders()[0].Apps);
        Assert.NotNull(pad.OpenedFolder);
        foreach (var symbol in "Игры\r")
        {
            if (symbol == '\r')
            {
                Press(pad, 0x0D);
            }
            else
            {
                pad.Act(symbol);
            }
        }

        stage.Pump(() => Folders()[0].Name == "Игры");
        Press(pad, 0x1B);
        Assert.Null(pad.OpenedFolder);
        Assert.True(pad.IsOpen);

        // Значок на папку: она теперь первая на странице
        for (var count = 3; count <= 6; count++)
        {
            stage.Snapshot("временный", pad);
            Carry(pad, 1, pad.PointOf(0)!.Value);
            stage.Pump(() => Folders()[0].Apps.Count == count);
        }

        stage.Snapshot($"{mode}-launchpad-папки", shell.TopBar, pad, shell.Dock);
        Click(pad, 0);
        Settle(pad);
        stage.Snapshot($"{mode}-launchpad-папка", pad, shell.Dock);

        // Вытащили за край папки: программа снова на странице
        var bounds = pad.Window.Bounds;
        Carry(pad, ("в папке", ids[0]), new Native.NativePoint { X = bounds.Left + (bounds.Width / 2), Y = bounds.Top + 30 });
        stage.Pump(() => Folders()[0].Apps.Count == 5);
        Assert.False(Folders()[0].Has(ids[0]));

        // Поиск находит и то, что лежит в папках
        pad.Type(shell.Apps.Find(ids[1])!.Name);
        Assert.Null(pad.OpenedFolder);
        stage.Snapshot("временный", pad);
        Assert.NotNull(pad.PointOf(0));
        Assert.Empty(launched);
    });

    private static void Settle(GlassPanel panel)
    {
        for (var i = 0; i < 80; i++)
        {
            panel.Animate(0.02);
        }
    }

    private static void Press(GlassPanel panel, int key) => panel.ActKey(key);

    [Fact]
    public void Быстрое_движение_по_значку_листает_страницы() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var pad = stage.Shell.Launchpad;
        foreach (var hidden in stage.Shell.LaunchpadCandidates.Where(app => !stage.Shell.IsInLaunchpad(app)).ToList())
        {
            stage.Shell.SetInLaunchpad(hidden, shown: true); // чтобы страниц точно было больше одной
        }

        stage.Pump(() => stage.Shell.LaunchpadCandidates.All(stage.Shell.IsInLaunchpad));
        pad.Open();
        Assert.True(pad.PageCount > 1, "Программ меньше страницы");
        stage.Snapshot("временный", pad);
        var from = pad.PointOf(3)!.Value;
        var bounds = pad.Window.Bounds;
        void Act(PointerAction action, int x) => pad.Act(new PointerEvent(action, x - bounds.Left, from.Y - bounds.Top, 0));
        Act(PointerAction.Move, from.X);
        Act(PointerAction.Down, from.X);
        for (var i = 1; i <= 6; i++)
        {
            Act(PointerAction.Move, from.X - (i * bounds.Width / 12));
        }

        Assert.False(pad.IsLifted);
        Act(PointerAction.Up, from.X - (bounds.Width / 2));
        Assert.Equal(1, pad.Page);
        Assert.True(pad.IsOpen);
        Assert.Empty(stage.Shell.Host.Settings.Shell.LaunchpadFolders);
    });

    [Fact]
    public void Фокус_включает_тишину_и_возвращает_как_было() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var shell = stage.Shell;
        shell.Focus.Start(TimeSpan.FromMinutes(25));
        Assert.True(shell.Focus.IsOn);
        Assert.True(shell.IsQuiet);
        Assert.True(shell.Timers.IsFocusFirst);
        shell.Focus.Start(TimeSpan.FromMinutes(5)); // новый заменяет прежний
        Assert.Equal(TimeSpan.FromMinutes(5), Assert.Single(shell.Timers.Items).Length);
        shell.Focus.Stop();
        Assert.False(shell.IsQuiet);

        shell.SetQuiet(true);
        shell.Focus.Start(TimeSpan.FromMinutes(5));
        shell.Focus.Stop();
        Assert.True(shell.IsQuiet); // тишину включил пользователь, она остаётся
        shell.SetQuiet(false);

        shell.Focus.Start(TimeSpan.FromMilliseconds(1));
        Thread.Sleep(20);
        shell.Timers.Tick();
        Assert.False(shell.Focus.IsOn);
        Assert.False(shell.IsQuiet);
        Assert.Equal("фокус", shell.Island.NoteKey);
    });

    /// <summary>Накладка остаётся совсем прозрачной: на экране ничего не меняется.</summary>
    [Fact]
    public void Затемнение_стоит_сразу_под_активным_окном_и_не_ловит_мышь() => RunSta(() =>
    {
        const uint next = 2;
        var window = Native.Win32.CreateWindowEx(
            Native.Win32.WsExToolWindow | Native.Win32.WsExNoActivate, "Static", null, Native.Win32.WsPopup, -9000, -9000, 40, 40, 0, 0, 0, 0);
        Native.Win32.ShowWindow(window, Native.Win32.SwShowNa);
        try
        {
            using var dimmer = new Native.Windows.WindowDimmer();
            Assert.False(Native.Win32.IsWindowVisible(dimmer.Handle));
            dimmer.PlaceUnder(window);
            Assert.True(Native.Win32.IsWindowVisible(dimmer.Handle));
            var below = Native.Win32.GetWindow(window, next);
            while (below != 0 && below != dimmer.Handle)
            {
                Assert.False(Native.Win32.IsWindowVisible(below), "Между окном и накладкой есть видимое окно"); // служебные окна ввода не видны
                below = Native.Win32.GetWindow(below, next);
            }

            Assert.Equal(dimmer.Handle, below);
            var extended = (uint)Native.Win32.GetWindowLongPtr(dimmer.Handle, -20);
            Assert.Equal(Native.Win32.WsExTransparent, extended & (Native.Win32.WsExTransparent | Native.Win32.WsExTopmost));
            Assert.True(Native.Windows.WindowInspector.IsShellOrOwn(dimmer.Handle)); // в Dock и Alt + Tab его нет
            dimmer.Hide();
            Assert.False(Native.Win32.IsWindowVisible(dimmer.Handle));
        }
        finally
        {
            Native.Win32.DestroyWindow(window);
        }
    });

    [Fact]
    public void Без_зарядки_живое_стекло_тратит_меньше() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var shell = stage.Shell;
        foreach (var (battery, expected) in new (BatteryState?, PowerEconomy)[]
        {
            (null, PowerEconomy.None), (new(80, true), PowerEconomy.None), (new(10, true), PowerEconomy.None), (new(80, false), PowerEconomy.Slow),
            (new(20, false), PowerEconomy.Still), (new(80, false, IsSaving: true), PowerEconomy.Still),
        })
        {
            shell.ReadBattery = () => battery;
            shell.CheckPower();
            Assert.Equal(expected, shell.Host.Economy);
        }

        shell.Update(settings => settings with { Shell = settings.Shell with { BatterySaver = false } });
        stage.Pump(() => shell.Host.Economy == PowerEconomy.None);
    });

    [Fact]
    public void Своя_команда_открывает_всё_из_списка() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var shell = stage.Shell;
        var app = shell.Apps.Installed[0];
        var opened = new List<string>();
        shell.RunItem = opened.Add;
        shell.Update(settings => settings with { Shell = settings.Shell with { Commands = [new("Работа", [app.Id, "https://example.org", @"C:\Папка"])] } });
        stage.Pump(() => shell.Host.Settings.Shell.Commands.Count == 1);
        shell.Search.Open();
        shell.Search.Type("раб");
        Assert.Equal("Работа", shell.Search.Titles[0]);
        stage.Snapshot("Light-поиск-команда", shell.Search);
        Press(shell.Search, 0x0D);
        Assert.Equal([app.Location, "https://example.org", @"C:\Папка"], opened);

        shell.Search.Open();
        shell.Search.Type("фокус 40 мин");
        Assert.Equal("Фокус на 40 мин", shell.Search.Titles[0]);
        Press(shell.Search, 0x0D);
        Assert.True(shell.Focus.IsOn);
        shell.Search.Open();
        shell.Search.Type("фок");
        Assert.Equal("Закончить фокус", shell.Search.Titles[0]);
    });

    [Theory]
    [InlineData(AppStyle.Clear)]
    [InlineData(AppStyle.Frosted)]
    [InlineData(AppStyle.Black)]
    [InlineData(AppStyle.Wallpaper)]
    public void Стили_рисуются(AppStyle style) => RunSta(() =>
    {
        using var stage = new Stage(this, AppStyles.Apply(new AppSettings { Appearance = AppearanceMode.Light }, style));
        var shell = stage.Shell;
        shell.Host.SetTint(new Hsl(0.62f, 0.7f, 0.5f));
        shell.TopBar.Tick();
        shell.TopBar.Open();
        shell.Dock.Open();
        shell.ControlCenter.Open();
        shell.ControlCenter.SetSample(
            new RadioStatus(true, true), new RadioStatus(true, true), new MediaState("", "", false),
            new LoadState(0.34f, 0.58f, 18.4, 31.8), 0.7f, [new("1", "Динамики", true)], []);
        shell.Focus.Start(TimeSpan.FromMinutes(25));
        shell.Island.Settle();
        stage.Snapshot($"стиль-{style}", shell.TopBar, shell.Dock, shell.ControlCenter, shell.Island);
    });

    [Fact]
    public void Настройки_сохраняются_в_файл_и_загружаются_обратно() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings { GlassTint = 0.31f });
        var window = new SettingsWindow(stage.Shell, () => { });
        var (file, backup) = (Path.Combine(_folder, "перенос.json"), Path.Combine(_folder, "прежние.json"));
        window.ExportTo(file);
        stage.Shell.Update(settings => settings with { GlassTint = 0.9f });
        stage.Pump(() => stage.Shell.Host.Settings.GlassTint == 0.9f);
        window.ImportFrom(file, () => false, backup);
        Assert.False(File.Exists(backup));
        window.ImportFrom(file, () => true, backup);
        stage.Pump(() => stage.Shell.Host.Settings.GlassTint == 0.31f);
        Assert.True(File.Exists(backup));
        File.WriteAllText(file, "чужое");
        Assert.Throws<FormatException>(() => window.ImportFrom(file, () => true, backup));
        window.Close();
    });

    [Fact]
    public void Новые_страницы_настроек_рисуются() => RunSta(() =>
    {
        foreach (var mode in (AppearanceMode[])[AppearanceMode.Light, AppearanceMode.Dark])
        {
            using var stage = new Stage(this, new AppSettings
            {
                Appearance = mode, Shell = new ShellSettings { Commands = [new("Работа", ["https://mail.google.com", @"C:\Windows\notepad.exe"])] },
            });
            var log = Path.Combine(_folder, "журнал.txt");
            File.WriteAllLines(log, Enumerable.Range(1, 200).Select(i => $@"Строка {i} из {Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)}\файл"));
            var window = new SettingsWindow(stage.Shell, () => { });
            var report = window.ReportText(log);
            Assert.DoesNotContain(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), report);
            Assert.Contains(@"Строка 200 из %USERPROFILE%\файл", report);
            Assert.DoesNotContain("Строка 100 ", report);
            Assert.Contains(stage.Shell.Host.AdapterName, report);

            window.OpenSection(7);
            window.Edit(-1, new UserCommand("Игра", ["https://store.steampowered.com"]));
            window.AddItems([@"C:\Windows\explorer.exe"]);
            Save(window, $"{mode}-настройки-команда");
            window.SaveCommand();
            stage.Pump(() => stage.Shell.Host.Settings.Shell.Commands.Count == 2);
            Assert.Equal(new UserCommand("Игра", ["https://store.steampowered.com", @"C:\Windows\explorer.exe"]), stage.Shell.Host.Settings.Shell.Commands[1]);

            window.OpenProblem("Dock не появляется\nпосле сна", "```\nLiquidShell 2.3.0\nWindows 11\n```");
            Save(window, $"{mode}-настройки-проблема");
            window.Close();
        }

        static void Save(SettingsWindow window, string name)
        {
            var content = (FrameworkElement)window.Content;
            content.Measure(new Size(820, 640));
            content.Arrange(new Rect(0, 0, 820, 640));
            content.UpdateLayout();
            var bitmap = new RenderTargetBitmap(820, 640, 96, 96, PixelFormats.Pbgra32);
            var background = new DrawingVisual();
            using (var context = background.RenderOpen())
            {
                context.DrawRectangle(window.Background, null, new Rect(0, 0, 820, 640));
            }

            bitmap.Render(background);
            bitmap.Render(content);
            SavePng(name, bitmap);
        }
    });
}
