using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiquidShell.App.Settings;
using LiquidShell.App.Shell;
using LiquidShell.Core.Safety;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Devices;
using LiquidShell.Native.Shell;
using LiquidShell.Native.Windows;
using LiquidShell.Rendering.Capture;
using LiquidShell.Rendering.Composition;
using Xunit;

namespace LiquidShell.Tests;

/// <summary>
/// Панели оболочки рисуются в память, на экране ничего не появляется и система
/// не меняется. LIQUIDSHELL_SNAPSHOTS — папка для PNG, LIQUIDSHELL_SNAPSHOT_IMAGE — фон.
/// </summary>
public sealed partial class ShellTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("liquidshell-shell-").FullName;

    [Theory]
    [InlineData(AppearanceMode.Light)]
    [InlineData(AppearanceMode.Dark)]
    public void Все_панели_рисуются(AppearanceMode mode) => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings { Appearance = mode });
        var shell = stage.Shell;
        shell.TopBar.Tick();
        shell.TopBar.Open();
        shell.Dock.Open();

        shell.ControlCenter.Open();
        shell.ControlCenter.SetSample(
            new RadioStatus(false, false), new RadioStatus(true, true), new MediaState("Название песни", "Исполнитель", true),
            new LoadState(0.34f, 0.58f, 18.4, 31.8), 0.7f,
            [new("1", "Динамики", true), new("2", "Наушники (USB)", false)],
            [new(1, "Браузер", null, 0.8f, false), new(2, "Музыка", null, 0.4f, false)]);
        stage.Snapshot($"{mode}-пункт", shell.TopBar, shell.Dock, shell.ControlCenter);

        shell.ControlCenter.Close();
        var now = DateTime.Today.AddHours(14);
        var chat = shell.Apps.Installed[0];
        shell.Notifications.Open();
        stage.Snapshot($"{mode}-уведомления-пусто", shell.TopBar, shell.Dock, shell.Notifications);
        shell.SetQuiet(true);
        shell.Agenda.Add(new("Стоматолог", DateTime.Today.AddDays(1).AddHours(15), true));
        shell.Agenda.Add(new("Сдать отчёт", DateTime.Today.AddDays(-1), false));
        shell.Agenda.Add(new("Купить подарок", null, false));
        shell.Notifications.SetSample(
            [
                new(1, chat.Id, chat.Name, "Анна", "Привет! Во сколько сегодня встречаемся? Я освобожусь около семи и могу подъехать к центру.", now),
                new(2, chat.Id, chat.Name, "Рабочая группа", "Олег: отправил новую версию", now.AddMinutes(-12)),
                new(3, chat.Id, chat.Name, "Анна", "Фотография", now.AddMinutes(-20)),
                new(4, "", "Центр обновления Windows", "Требуется перезагрузка", "", now.AddDays(-1)),
                new(5, "", "Снимок экрана", "Снимок скопирован в буфер обмена", "Нажмите, чтобы изменить его и поделиться", now.AddDays(-4)),
            ]);
        stage.Snapshot($"{mode}-уведомления", shell.TopBar, shell.Dock, shell.Notifications);

        shell.Clipboard.Open();
        var picture = new Native.Shell.IconImage(300, 100, [.. Enumerable.Range(0, 300 * 100).SelectMany(i => (byte[])[200, (byte)(i % 300 * 255 / 300), 90, 255])]);
        shell.Clipboard.SetSample(
            [new("з", "Закреплённый адрес: ул. Примерная, 12", null)],
            [
                new("1", "https://learn.microsoft.com/ru-ru/windows/win32/directcomp/directcomposition-portal", null, now),
                new("2", null, picture, now),
                new("3", string.Concat(Enumerable.Repeat("Длинный текст, который не помещается на карточке целиком. ", 12)), null, now.AddDays(-1)),
                new("4", "#34C759", null, now.AddDays(-1)), new("5", "Ещё одна запись", null, now.AddDays(-4)),
            ]);
        shell.Volume.Change(VolumeKey.Up);
        shell.Toasts.Show(new StockToast("1", chat.Name, "Анна", "Привет! Во сколько сегодня встречаемся?", ["Ответить", "Прочитано"], false), chat.Id);
        shell.Toasts.Open();
        stage.Snapshot($"{mode}-буфер", shell.TopBar, shell.Dock, shell.Clipboard, shell.Volume, shell.Toasts);

        shell.DesktopMenu.Show(new Native.NativePoint { X = 700, Y = 300 }, new DesktopState(48, false, true, true));
        stage.Snapshot($"{mode}-рабочий-стол", shell.TopBar, shell.Dock, shell.DesktopMenu.Panel);

        var menu = new MenuPanel(shell.Host, shell.Popups);
        menu.Show(
            [
                new("Новое окно", () => { }) { Shortcut = "Ctrl+N" }, new("Открыть…", () => { }) { Shortcut = "Ctrl+O" },
                MenuEntry.Separator, new("Недоступно"), new("Отмечено", () => { }) { Checked = true },
                new("Вложенное") { Children = () => [] },
            ],
            60f, TopBar.Height + 3f, above: false, "программа");
        shell.Search.Open();
        shell.Search.Type("диск");
        stage.Snapshot($"{mode}-поиск", shell.TopBar, shell.Dock, menu, shell.Search);

        TaskWindow Sample(int handle, string title, bool minimized = false) => new(handle, title, minimized, 0);
        var ids = shell.Apps.Installed.Where(shell.IsInLaunchpad).Take(7).ToList();
        shell.Switcher.Begin(
            [
                .. ids.Select((app, i) => new RunningApp(app, i == 1
                    ? [Sample(20, "Документы"), Sample(21, "Загрузки"), Sample(22, "Музыка", minimized: true)]
                    : [Sample(100 + i, app.Name)])),
            ], foreground: 100, forward: true);
        shell.Switcher.Open();
        stage.Snapshot($"{mode}-alt-tab", shell.TopBar, shell.Dock, shell.Switcher, shell.Switcher.Previews);
        shell.Switcher.Cancel();

        shell.Overview.Show(
        [
            .. ids.Select((app, i) => new RunningApp(app, i == 1
                ? [Sample(20, "Документы"), Sample(21, "Загрузки"), Sample(22, "Музыка", minimized: true)]
                : [Sample(100 + i, app.Name)])),
        ]);
        Assert.Equal(9, shell.Overview.Count);
        stage.Snapshot($"{mode}-обзор", shell.TopBar, shell.Overview, shell.Dock);
        shell.Overview.Close();

        IconImage Dot(byte blue, byte green, byte red) => new(16, 16, [.. Enumerable.Range(0, 256).SelectMany(i =>
            MathF.Sqrt(MathF.Pow((i % 16) - 7.5f, 2f) + MathF.Pow((i / 16) - 7.5f, 2f)) < 7f ? (byte[])[blue, green, red, 255] : [0, 0, 0, 0])]);
        TrayIcon Program(uint id, string tip, IconImage? icon) => new(new TrayKey(1, id, default), 1, id, 1, 0, tip, false, null, icon);
        Assert.True(TrayPanel.IsLight(Dot(255, 255, 255)));
        Assert.False(TrayPanel.IsLight(Dot(40, 200, 90)));
        shell.TrayPanel.Toggle(1615f);
        shell.TrayPanel.SetIcons(
        [
            Program(1, "Мессенджер", Dot(255, 255, 255)), Program(2, "Вентиляторы", Dot(90, 200, 40)), Program(3, "Защита", Dot(240, 140, 30)),
            Program(4, "Музыка", Dot(80, 80, 230)), Program(5, "Облако", Dot(230, 170, 60)), Program(6, "Без картинки", null),
        ]);
        stage.Snapshot($"{mode}-фон", shell.TopBar, shell.Dock, shell.TrayPanel);
        shell.Popups.CloseAll();

        shell.Snap.Preview(new Box(8f, 38f, (shell.Host.ScreenWidth / 2f) - 16f, shell.Host.ScreenHeight - 46f));
        shell.Media.SetSample(
            new MediaTrack("Название песни", "Исполнитель", true, TimeSpan.FromSeconds(72), TimeSpan.FromSeconds(215), DateTimeOffset.Now, true),
            new Pixels(300, 100, picture.Pixels));
        shell.TopBar.SetActive(0, "Рабочий стол");
        shell.Player.Place(1300f);
        shell.Player.Open();
        shell.Notice.Show("Обновление Windows", "Перестало работать: меню рабочего стола. Вернул стандартное, остальное не затронуто. Включить снова можно в настройках.");
        stage.Snapshot($"{mode}-раскладка-плеер", shell.Snap, shell.TopBar, shell.Dock, shell.Player, shell.Notice);

        var files = Directory.CreateDirectory(Path.Combine(_folder, "Загрузки " + mode)).FullName;
        for (var i = 0; i < 12; i++)
        {
            File.WriteAllText(Path.Combine(files, $"Документ с длинным названием {i}.txt"), "текст");
        }

        shell.Stack.Show(files, "Загрузки", FolderStack.Read(files).Entries, null, new DockAnchor(1250f, shell.Host.ScreenHeight - 90f, DockSide.Bottom));
        Assert.Equal(12, shell.Stack.Count);
        stage.Snapshot($"{mode}-папка", shell.TopBar, shell.Dock, shell.Stack);
        shell.Popups.CloseAll();

        var code = Path.Combine(_folder, "Пример.cs");
        File.WriteAllText(code, string.Concat(Enumerable.Range(1, 60).Select(i => $"    var строка{i} = Посчитать({i}); // пояснение\n")));
        shell.Look.Show(code);
        stage.Pump(() => shell.Look.Shown == code);
        stage.Snapshot($"{mode}-просмотр", shell.TopBar, shell.Dock, shell.Look);
        shell.Popups.CloseAll();

        shell.Update(settings => settings with { Shell = settings.Shell with { Widgets = true } });
        stage.Pump(() => shell.Widgets.Panels.Count == 3);
        shell.Widgets.SetSample(new LoadState(0.34f, 0.58f, 18.4, 31.8));
        shell.WeatherNow.SetSample(new WeatherReport("Город", -4f, 71, true,
            [.. Enumerable.Range(0, 5).Select(i => new WeatherDay(new DateOnly(2026, 12, 22).AddDays(i), (int[])[71, 3, 0, 61, 95] is var codes ? codes[i] : 0, i - 3f, i - 9f))]));
        shell.WeatherPanel.Place(1500f);
        shell.WeatherPanel.Open();
        stage.Snapshot($"{mode}-виджеты", [shell.TopBar, shell.Dock, .. shell.Widgets.Panels, shell.WeatherPanel]);
        shell.Update(settings => settings with { Shell = settings.Shell with { Widgets = false } });
        stage.Pump(() => shell.Widgets.Panels.Count == 0);

        shell.Launchpad.Open();
        stage.Snapshot($"{mode}-launchpad", shell.Launchpad, shell.Dock);
        shell.Launchpad.OpenEditor();
        stage.Snapshot($"{mode}-launchpad-изменение", shell.Launchpad, shell.Dock);
    });

    [Fact]
    public void Окно_настроек_открывает_все_разделы() => RunSta(() =>
    {
        foreach (var mode in (AppearanceMode[])[AppearanceMode.Light, AppearanceMode.Dark])
        {
            using var stage = new Stage(this, new AppSettings { Appearance = mode });
            var window = new SettingsWindow(stage.Shell, () => { });
            var content = (FrameworkElement)window.Content;
            for (var section = 0; section < 10; section++)
            {
                window.OpenSection(section);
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
                SavePng($"{mode}-настройки-{section + 1}", bitmap);
                var selected = new byte[4];
                bitmap.CopyPixels(new Int32Rect(200, 70 + (section * 36), 1, 1), selected, 4, 0);
                Assert.True(selected[0] > selected[2] + 80, $"Раздел {section} не отмечен: {string.Join(' ', selected)}");
            }

            window.Close();
        }
    });

    [Fact]
    public void Закрепление_меняет_настройки_и_сохраняется() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var id = stage.Shell.Apps.Installed[0].Id;
        stage.Shell.SetPinned(id, pinned: true);
        stage.Pump(() => stage.Shell.PinnedApps.Contains(id));
        stage.Shell.SetPinned(id, pinned: false);
        stage.Pump(() => !stage.Shell.PinnedApps.Contains(id));
    });

    [Fact]
    public void Поиск_и_закрепление_в_буфере_обмена() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var panel = stage.Shell.Clipboard;
        panel.Open();
        panel.SetSample([new("з", "пароль от почты", null)], [new("1", "пароль от почты", null), new("2", "Второй текст", null), new("3", null, null)]);
        Assert.Equal(3, panel.Count); // закреплённое не повторяется в общем списке

        var pins = new ClipboardPins(Path.Combine(_folder, "clipboard"));
        Assert.Empty(pins.Load());
        pins.Add("текст", null);
        pins.Add(null, [1, 2, 3]);
        var saved = new ClipboardPins(Path.Combine(_folder, "clipboard")).Load();
        Assert.Equal([null, "текст"], saved.Select(pin => pin.Text));
        Assert.Equal([1, 2, 3], pins.ReadImage(saved[0].Id));
        pins.Remove(saved[0].Id);
        Assert.Null(pins.ReadImage(saved[0].Id));
        Assert.Equal("текст", Assert.Single(pins.Load()).Text);
        File.WriteAllText(Path.Combine(_folder, "clipboard", "pins.json"), "{повреждено");
        Assert.Empty(pins.Load());
    });

    [Fact]
    public void Новые_файлы_рабочего_стола_не_заменяют_существующие()
    {
        var first = DesktopView.CreateFolder(_folder);
        var second = DesktopView.CreateFolder(_folder);
        Assert.Equal("Новая папка", Path.GetFileName(first));
        Assert.Equal("Новая папка (2)", Path.GetFileName(second));
        var file = DesktopView.CreateTextFile(_folder);
        File.WriteAllText(file, "важное");
        Assert.Equal("Текстовый документ (2).txt", Path.GetFileName(DesktopView.CreateTextFile(_folder)));
        Assert.Equal("важное", File.ReadAllText(file));
    }

    [Fact]
    public void Программу_можно_убрать_из_Launchpad_вернуть_и_добавить() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var shell = stage.Shell;
        var app = shell.LaunchpadCandidates.First(shell.IsInLaunchpad);
        shell.SetInLaunchpad(app, shown: false);
        stage.Pump(() => !shell.IsInLaunchpad(app));
        Assert.Contains(app, shell.LaunchpadCandidates);
        shell.SetInLaunchpad(app, shown: true);
        stage.Pump(() => shell.IsInLaunchpad(app));

        var clutter = shell.LaunchpadCandidates.First(item => !shell.IsInLaunchpad(item));
        shell.SetInLaunchpad(clutter, shown: true);
        stage.Pump(() => shell.IsInLaunchpad(clutter));

        var file = Path.Combine(_folder, "Моя игра.exe");
        File.WriteAllText(file, "");
        shell.AddToLaunchpad([file]);
        stage.Pump(() => shell.LaunchpadCandidates.Any(item => item.Id == file));
        var added = shell.LaunchpadCandidates.First(item => item.Id == file);
        Assert.Equal("Моя игра", added.Name);
        Assert.True(shell.IsInLaunchpad(added));
        shell.SetInLaunchpad(added, shown: false);
        stage.Pump(() => shell.LaunchpadCandidates.All(item => item.Id != file));

        shell.ResetLaunchpad();
        stage.Pump(() => !shell.IsInLaunchpad(clutter));
        output.WriteLine("В Launchpad: " + string.Join("; ", shell.LaunchpadCandidates.Where(shell.IsInLaunchpad).Select(item => item.Name)));
        output.WriteLine("Скрыто: " + string.Join("; ", shell.LaunchpadCandidates.Where(item => !shell.IsInLaunchpad(item)).Select(item => item.Name)));
    });

    [Fact]
    public void Переключатель_начинает_с_прошлой_программы_и_ходит_по_кругу() => RunSta(() =>
    {
        static RunningApp App(string name, params nint[] windows) =>
            new(new InstalledApp(name, name, null), [.. windows.Select(window => new TaskWindow(window, name, false, 0))]);
        IReadOnlyList<RunningApp> open = [App("А", 1, 2), App("Б", 3), App("В", 4)];

        // Давность важнее порядка перекрытия, неизвестные окна остаются в конце
        var sorted = WindowSwitcher.Arrange(open, recent: [4, 2], foreground: 4);
        Assert.Equal(["В", "А", "Б"], sorted.Select(app => app.App.Name));
        Assert.Equal([2, 1], sorted[1].Windows.Select(window => window.Handle));

        using var stage = new Stage(this, new AppSettings());
        var switcher = stage.Shell.Switcher;
        switcher.Begin(sorted, foreground: 4, forward: true);
        Assert.Equal(2, switcher.Selected);
        switcher.Handle(SwitchCommand.NextWindow);
        Assert.Equal(1, switcher.Selected);
        switcher.Handle(SwitchCommand.Next);
        Assert.Equal(3, switcher.Selected);
        switcher.Handle(SwitchCommand.Next);
        Assert.Equal(4, switcher.Selected);
        switcher.Handle(SwitchCommand.Previous);
        Assert.Equal(3, switcher.Selected);
        switcher.Cancel();
        Assert.False(switcher.IsActive);

        switcher.Begin(sorted, foreground: 0, forward: true); // активного окна нет: возвращаемся к последнему
        Assert.Equal(4, switcher.Selected);
        switcher.Cancel();
        switcher.Begin(sorted, foreground: 4, forward: false);
        Assert.Equal(3, switcher.Selected);
        switcher.Cancel();
        switcher.Begin([App("А", 1, 2)], foreground: 1, forward: true); // одна программа: другое её окно
        Assert.Equal(2, switcher.Selected);
        switcher.Cancel();
        switcher.Begin([], foreground: 0, forward: true);
        switcher.Handle(SwitchCommand.Next);
        switcher.Handle(SwitchCommand.Commit);
        Assert.False(switcher.IsActive);
    });

    [Fact]
    public void Программы_и_значки_находятся() => RunSta(() =>
    {
        var apps = AppCatalog.Load();
        output.WriteLine($"Программ: {apps.Count}");
        Assert.True(apps.Count > 10);
        Assert.Contains(apps, app => app.Id == "Microsoft.Windows.Explorer");
        var icon = AppCatalog.LoadIcon(apps.First(app => app.Id == "Microsoft.Windows.Explorer").Location, 128);
        Assert.NotNull(icon);
        Assert.NotNull(AppRegistry.Prepare(icon));
        Assert.Null(AppCatalog.LoadIcon(@"C:\нет такого файла.exe", 64));
    });

    [Fact]
    public void Состояние_компьютера_читается()
    {
        var audio = AudioService.GetState();
        output.WriteLine($"Звук: {audio.Available}, устройств {AudioService.GetOutputs().Count}, программ {AudioService.GetSessions().Count}");
        Assert.InRange(audio.Volume, 0f, 1f);
        output.WriteLine($"Сеть: {NetworkService.GetState().Kind}, модули {NetworkService.GetRadios()}");
        var monitor = new LoadMonitor();
        monitor.Read();
        Thread.Sleep(200);
        var load = monitor.Read();
        output.WriteLine($"Загрузка: {load}");
        Assert.InRange(load.Memory, 0.01f, 1f);
        Assert.True(load.MemoryTotal > 1);
        output.WriteLine($"Яркость: {BrightnessService.Get()?.ToString() ?? "монитор не отвечает"}");
        _ = MediaService.GetState();
    }

    [Fact]
    public void Миниатюры_не_перекрываются_и_помещаются()
    {
        foreach (var count in (int[])[0, 1, 2, 5, 9, 24, 40])
        {
            var ratios = Enumerable.Range(0, count).Select(i => (float[])[1.8f, 0.5f, 1.2f, 2.2f] is var all ? all[i % 4] : 1f).ToList();
            var (places, size) = WindowGrid.Pack(ratios, 1700f, 800f, 30f, 40f, 400f);
            Assert.Equal(count, places.Count);
            Assert.True(size.X <= 1700.5f && size.Y <= 800.5f, $"{count}: {size}");
            for (var i = 0; i < count; i++)
            {
                Assert.True(places[i].Height is > 20f and <= 400.5f);
                Assert.Equal(ratios[i], places[i].Width / places[i].Height, 0.01);
                Assert.True(places[i].X >= 0f && places[i].Right <= size.X + 0.5f && places[i].Bottom <= size.Y);
                for (var j = 0; j < i; j++)
                {
                    Assert.False(places[i].X < places[j].Right && places[i].Right > places[j].X
                        && places[i].Y < places[j].Bottom && places[i].Bottom > places[j].Y);
                }
            }
        }

        Box[] grid = [new(0, 0, 10, 10), new(20, 0, 10, 10), new(0, 20, 10, 10), new(20, 20, 10, 10)];
        Assert.Equal(1, WindowOverview.Neighbour(grid, 0, horizontal: true, forward: true));
        Assert.Equal(2, WindowOverview.Neighbour(grid, 0, horizontal: false, forward: true));
        Assert.Equal(0, WindowOverview.Neighbour(grid, 0, horizontal: true, forward: false));
        Assert.Equal(1, WindowOverview.Neighbour(grid, 3, horizontal: false, forward: false));
    }

    [Fact]
    public void Края_экрана_дают_нужные_зоны()
    {
        var screen = new NativeRect { Right = 1920, Bottom = 1080 };
        var area = new NativeRect { Top = 30, Right = 1920, Bottom = 1080 };
        SnapZone? At(int x, int y) => WindowSnap.Find(new NativePoint { X = x, Y = y }, screen, 6);
        Assert.Null(At(960, 540));
        Assert.Equal(SnapZone.LeftHalf, At(0, 540));
        Assert.Equal(SnapZone.RightHalf, At(1919, 540));
        Assert.Equal(SnapZone.TopLeft, At(2, 3));
        Assert.Equal(SnapZone.BottomRight, At(1919, 1079));
        Assert.Equal(SnapZone.Fill, At(960, 0));
        Assert.Equal([SnapZone.LeftThird, SnapZone.CenterThird, SnapZone.RightThird], new[] { 100, 960, 1800 }.Select(x => At(x, 1079)!.Value));

        // Соседние зоны стыкуются и вместе закрывают рабочую область
        int Size(SnapZone zone) => WindowSnap.Place(zone, area) is var place ? place.Width * place.Height : 0;
        var whole = area.Width * area.Height;
        Assert.Equal(whole, Size(SnapZone.Fill));
        Assert.Equal(whole, Size(SnapZone.LeftHalf) + Size(SnapZone.RightHalf));
        Assert.Equal(whole, Size(SnapZone.TopLeft) + Size(SnapZone.TopRight) + Size(SnapZone.BottomLeft) + Size(SnapZone.BottomRight));
        Assert.Equal(whole, Size(SnapZone.LeftThird) + Size(SnapZone.CenterThird) + Size(SnapZone.RightThird));
        Assert.Equal(area.Top, WindowSnap.Place(SnapZone.LeftHalf, area).Top);

        var options = new ShellSettings { TopLeftCorner = CornerAction.Launchpad };
        CornerAction Corner(int x, int y) => HotCorners.Find(new NativePoint { X = x, Y = y }, screen, options);
        Assert.Equal(CornerAction.Launchpad, Corner(0, 0));
        Assert.Equal(CornerAction.None, Corner(1919, 0));
        Assert.Equal(CornerAction.Overview, Corner(0, 1079));
        Assert.Equal(CornerAction.Desktop, Corner(1919, 1079));
        Assert.Equal(CornerAction.None, Corner(0, 540));
        Assert.Equal(CornerAction.None, Corner(-1, 1079)); // соседний монитор
    }

    [Fact]
    public void Проверка_отключает_только_сломанное_и_возвращает_заработавшее()
    {
        var attempts = 0;
        HealthProbe Probe(string key, Func<bool> works, bool isOn = true) => new(key, key, works, _ => isOn, (settings, _) => settings);
        var (off, on, disabled) = SelfCheck.Decide(
        [
            Probe("исправное", () => true),
            Probe("сломанное", () => false),
            Probe("ошибка", () => throw new InvalidOperationException()),
            Probe("не сразу", () => ++attempts == 3),
            Probe("выключено пользователем", () => false, isOn: false),
            Probe("починилось", () => true, isOn: false),
            Probe("всё ещё сломано", () => false, isOn: false),
        ], new AppSettings(), ["починилось", "всё ещё сломано"], TimeSpan.Zero);
        Assert.Equal(["сломанное", "ошибка"], off);
        Assert.Equal(["починилось"], on);
        Assert.Equal(["сломанное", "ошибка", "всё ещё сломано"], disabled);
        Assert.Matches(@"^\d+\.\d+$", SelfCheck.CurrentBuild);
    }

    [Fact]
    public void Файлы_читаются_для_просмотра()
    {
        string Make(string name, byte[] data)
        {
            var path = Path.Combine(_folder, name);
            File.WriteAllBytes(path, data);
            return path;
        }

        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        const string text = "Привет, мир";
        foreach (var encoding in (System.Text.Encoding[])[new System.Text.UTF8Encoding(false), System.Text.Encoding.UTF8,
            System.Text.Encoding.Unicode, System.Text.Encoding.BigEndianUnicode, System.Text.Encoding.GetEncoding(1251)])
        {
            Assert.Equal(text, FilePreview.ReadText(Make("текст.txt", [.. encoding.GetPreamble(), .. encoding.GetBytes(text)])));
        }

        // Длинный файл обрезается, но не посреди буквы
        var big = FilePreview.ReadText(Make("большой.txt", System.Text.Encoding.UTF8.GetBytes("я" + new string('ж', 100_000) + "!")[1..^1]));
        var half = FilePreview.ReadText(Make("ровный.txt", System.Text.Encoding.UTF8.GetBytes("a" + new string('ж', 100_000))));
        Assert.EndsWith("ж\n\n…", half);
        Assert.NotEmpty(big);
        Assert.Equal("", FilePreview.ReadText(Make("пустой.txt", [])));

        var bitmap = BitmapSource.Create(400, 200, 96, 96, PixelFormats.Bgr32, null, new byte[400 * 200 * 4], 1600);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var memory = new MemoryStream();
        encoder.Save(memory);
        var image = FilePreview.ReadImage(Make("картинка.png", memory.ToArray()), 100, 100);
        Assert.Equal((100, 50), (image.Width, image.Height));

        // Снимок с телефона, повёрнутый набок, показывается стоя
        var metadata = new BitmapMetadata("jpg");
        metadata.SetQuery("/app1/ifd/{ushort=274}", (ushort)6);
        var jpeg = new JpegBitmapEncoder();
        jpeg.Frames.Add(BitmapFrame.Create(bitmap, null, metadata, null));
        using var photo = new MemoryStream();
        jpeg.Save(photo);
        var turned = FilePreview.ReadImage(Make("снимок.jpg", photo.ToArray()), 100, 100);
        Assert.Equal((50, 100), (turned.Width, turned.Height));

        var (page, pages) = FilePreview.ReadPdf(Make("документ.pdf", SamplePdf()), 0, 300, 300);
        Assert.Equal(1, pages);
        Assert.InRange(page.Height, 295, 301);
        Assert.InRange(page.Width, 145, 151);

        Assert.Equal(PreviewKind.Image, FilePreview.KindOf("Фото.JPG"));
        Assert.Equal(PreviewKind.Media, FilePreview.KindOf("Ролик.mp4"));
        Assert.Equal(PreviewKind.Pdf, FilePreview.KindOf("Книга.PDF"));
        Assert.Equal(PreviewKind.Folder, FilePreview.KindOf(_folder));
        Assert.Equal(PreviewKind.Icon, FilePreview.KindOf("Программа.exe"));
        Assert.Equal("1,5 КБ", QuickLook.SizeText(1536));
        Assert.Equal("1:01:05", QuickLook.TimeText(TimeSpan.FromSeconds(3665)));
    }

    private static byte[] SamplePdf()
    {
        string[] objects = ["<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 400]>>"];
        var body = "%PDF-1.4\n";
        var places = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            places.Add(body.Length);
            body += $"{i + 1} 0 obj{objects[i]}endobj\n";
        }

        var table = body.Length;
        body += "xref\n0 4\n0000000000 65535 f \n" + string.Concat(places.Select(place => $"{place:0000000000} 00000 n \n"));
        return System.Text.Encoding.ASCII.GetBytes(body + $"trailer<</Size 4/Root 1 0 R>>\nstartxref\n{table}\n%%EOF");
    }

    [Fact]
    public void Файл_программы_заменяется_пока_прежний_работает()
    {
        var target = Path.Combine(_folder, "program.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "timeout.exe"), target);
        File.WriteAllText(target + ".new", "новая");
        using var running = Process.Start(new ProcessStartInfo(target, "/t 20 /nobreak") { UseShellExecute = false, CreateNoWindow = true })!;
        try
        {
            App.Safety.Autostart.Replace(target + ".new", target);
            Assert.Equal("новая", File.ReadAllText(target));
        }
        finally
        {
            running.Kill();
            running.WaitForExit();
        }

        File.WriteAllText(target + ".new", "ещё новее");
        App.Safety.Autostart.Replace(target + ".new", target);
        Assert.Equal("ещё новее", File.ReadAllText(target));
        Assert.False(File.Exists(target + ".old"));
        Assert.False(File.Exists(target + ".new"));
    }

    [Fact]
    public void Ответ_сервиса_погоды_разбирается()
    {
        Assert.Null(Weather.ParsePlace("{\"generationtime_ms\":0.5}"));
        Assert.Equal(("Казань", 55.78, 49.12), Weather.ParsePlace("{\"results\":[{\"name\":\"Казань\",\"latitude\":55.78,\"longitude\":49.12}]}"));
        var report = Weather.ParseReport("Казань", """
            {"current":{"temperature_2m":-3.6,"weather_code":71,"is_day":0},
             "daily":{"time":["2026-12-22","2026-12-23"],"weather_code":[71,0],"temperature_2m_max":[-2.1,0.2],"temperature_2m_min":[-8.0,-5.5]}}
            """);
        Assert.Equal((-3.6f, 71, false), (report.Temperature, report.Code, report.IsDay));
        Assert.Equal(new WeatherDay(new DateOnly(2026, 12, 23), 0, 0.2f, -5.5f), report.Days[1]);
        Assert.Equal(["−4°", "0°", "+7°"], new[] { -3.6f, 0.2f, 6.9f }.Select(Weather.Degrees));
        Assert.Equal("Снег", Weather.Describe(71).Text);
    }

    private static void SavePng(string name, BitmapSource image)
    {
        if (Environment.GetEnvironmentVariable("LIQUIDSHELL_SNAPSHOTS") is not { Length: > 0 } folder)
        {
            return;
        }

        Directory.CreateDirectory(folder);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(Path.Combine(folder, name + ".png"));
        encoder.Save(stream);
    }

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception error)
            {
                failure = error;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            ExceptionDispatchInfo.Throw(failure);
        }
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Оболочка без окон на экране и общий снимок, на который ложатся панели.</summary>
    private sealed class Stage : IDisposable
    {
        private readonly List<string> _problems = [];
        private readonly StillBackdrop _backdrop;
        private readonly byte[] _wallpaper;

        public Stage(ShellTests test, AppSettings settings)
        {
            Shell = new ShellController(
                settings, new SessionJournal(Path.Combine(test._folder, "journal.json")), _ => { }, _problems.Add,
                ownsDesktop: false, headless: true)
            {
                Updates = new App.Setup.Updater("example/shell", Path.Combine(test._folder, "update"), new Version(2, 0)),
            };
            Shell.Host.Prepare();
            Shell.Build();
            Pump(() => Shell.Apps.Installed.Count > 0);
            var screen = Shell.Host.Screen;
            var image = Environment.GetEnvironmentVariable("LIQUIDSHELL_SNAPSHOT_IMAGE");
            _wallpaper = Wallpaper.Read(screen.Width, screen.Height, string.IsNullOrEmpty(image) ? null : image);
            _backdrop = new StillBackdrop(Shell.Host.Graphics, _wallpaper, screen);
        }

        public ShellController Shell { get; }

        public void Pump(Func<bool> until)
        {
            var clock = Stopwatch.StartNew();
            while (!until())
            {
                Assert.True(clock.Elapsed.TotalSeconds < 20, "Оболочка не ответила вовремя");
                Shell.Host.Pump();
                Thread.Sleep(5);
            }
        }

        public void Snapshot(string name, params GlassPanel[] panels)
        {
            var screen = Shell.Host.Screen;
            var image = (byte[])_wallpaper.Clone();

            // Первый проход запрашивает значки, второй рисует уже с ними
            foreach (var panel in panels)
            {
                _ = Draw(panel);
            }

            Pump(() => Shell.Apps.PendingIcons == 0);
            foreach (var panel in panels)
            {
                var pixels = Draw(panel);
                var bounds = panel.Window.Bounds;
                Assert.Contains(pixels, value => value != 0);
                for (var y = Math.Max(0, bounds.Top); y < Math.Min(screen.Height, bounds.Bottom); y++)
                {
                    for (var x = Math.Max(0, bounds.Left); x < Math.Min(screen.Width, bounds.Right); x++)
                    {
                        var from = (((y - bounds.Top) * bounds.Width) + x - bounds.Left) * 4;
                        var to = ((y * screen.Width) + x) * 4;
                        var rest = 255 - pixels[from + 3];
                        for (var channel = 0; channel < 3; channel++)
                        {
                            image[to + channel] = (byte)Math.Min(255, pixels[from + channel] + (image[to + channel] * rest / 255));
                        }
                    }
                }
            }

            Assert.DoesNotContain(_problems, problem => problem.Contains("Ошибка", StringComparison.Ordinal));
            SavePng(name, BitmapSource.Create(
                screen.Width, screen.Height, 96, 96, PixelFormats.Bgr32, null, image, screen.Width * 4));
        }

        private byte[] Draw(GlassPanel panel)
        {
            var bounds = panel.Window.Bounds;
            using var surface = new CompositionSurface(Shell.Host.Graphics, 0, (uint)bounds.Width, (uint)bounds.Height);
            panel.Invalidate();
            Assert.True(panel.RenderTo(surface, _backdrop.Backdrop));
            return TexturePixels.Read(Shell.Host.Graphics, surface.Offscreen!);
        }

        public void Dispose()
        {
            _backdrop.Dispose();
            Shell.Dispose();
        }
    }
}
