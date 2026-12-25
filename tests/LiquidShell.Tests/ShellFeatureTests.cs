using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiquidShell.App.Shell;
using LiquidShell.Core.Localization;
using LiquidShell.Core.Imaging;
using LiquidShell.Core.Safety;
using LiquidShell.Core.Search;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Devices;
using LiquidShell.Native.Shell;
using LiquidShell.Native.Windows;
using LiquidShell.Rendering.Composition;
using Xunit;

namespace LiquidShell.Tests;

/// <summary>Питание, поиск файлов, таймеры, тихий режим, снимки, курсоры.</summary>
public sealed partial class ShellTests
{
    [Theory]
    [InlineData(AppearanceMode.Light)]
    [InlineData(AppearanceMode.Dark)]
    public void Новые_панели_рисуются(AppearanceMode mode) => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings { Appearance = mode });
        var shell = stage.Shell;
        shell.TopBar.Tick();
        shell.TopBar.Open();
        shell.Dock.Open();
        shell.Timers.Start(TimeSpan.FromMinutes(10));
        shell.SetQuiet(true);
        shell.ControlCenter.Open();
        shell.ControlCenter.SetSample(
            new RadioStatus(true, true), new RadioStatus(true, true), new MediaState("", "", false),
            new LoadState(0.34f, 0.58f, 18.4, 31.8), 0.7f, [new("1", "Динамики", true)], []);
        stage.Snapshot($"{mode}-питание", shell.TopBar, shell.Dock, shell.ControlCenter);
        Click(shell.ControlCenter, Lang.Tr("Не беспокоить") + "…"); // переключает вся строка, а не только кружок
        Assert.False(shell.IsQuiet);
        shell.SetQuiet(true);
        Click(shell.ControlCenter, Lang.Tr("Питание"));
        Assert.True(shell.ControlCenter.IsOpen);
        stage.Snapshot($"{mode}-питание", shell.TopBar, shell.Dock, shell.ControlCenter, shell.ControlCenter.PowerMenu);
        Click(shell.ControlCenter, Lang.Tr("Ещё")); // открытое меню питания заменяется, а не закрывается
        Assert.True(shell.ControlCenter.PowerMenu.IsOpen);
        stage.Snapshot($"{mode}-ещё", shell.TopBar, shell.Dock, shell.ControlCenter, shell.ControlCenter.PowerMenu);
        shell.Popups.CloseAll();

        shell.Search.Open();
        shell.Search.Type("отчёт");
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        shell.Search.SetFiles(
        [
            new(Path.Combine(documents, "Работа", "Отчёт за год.docx"), "Отчёт за год.docx", false, DateTime.Now),
            new(Path.Combine(documents, "Отчёты"), "Отчёты", true, DateTime.Now),
            new(Path.Combine(documents, "Старое", "Черновик отчёта с очень длинным названием, которое не помещается в строку.txt"),
                "Черновик отчёта с очень длинным названием, которое не помещается в строку.txt", false, DateTime.Now),
        ]);
        stage.Snapshot($"{mode}-поиск-файлов", shell.TopBar, shell.Dock, shell.Search);
        shell.Search.Open();
        shell.Search.Type("таймер 1 ч 30 мин");
        Assert.Equal(Lang.IsRussian ? "Таймер на 1 ч 30 мин" : "Timer for 1 h 30 min", shell.Search.Titles[0]);
        shell.Search.Close();

        var shot = Text("Проверка снимка\nCall me at 555-0134", 740, 420);
        shell.Shots.Thumbnail.Show(shot, keep: false);
        shell.Notice.Show("Таймер", "Прошло 10 мин.");
        stage.Snapshot($"{mode}-миниатюра", shell.TopBar, shell.Dock, shell.Shots.Thumbnail, shell.Notice);
        shell.Notice.Close();
        Click(shell.Shots.Thumbnail, "снимок");
        Assert.True(shell.Shots.Editor.IsOpen);
        var editor = shell.Shots.Editor;
        stage.Snapshot($"{mode}-разметка", shell.TopBar, shell.Dock, editor);
        Drag(editor, "снимок", (-300, 150), (-150, 60));
        Click(editor, ShotTool.Frame);
        Click(editor, ("цвет", 0x34C759));
        Drag(editor, "снимок", (-350, -190), (40, -70));
        Click(editor, ShotTool.Hide);
        Drag(editor, "снимок", (-350, -122), (20, -76));
        Assert.Equal(3, editor.Marks);
        stage.Snapshot($"{mode}-разметка", shell.TopBar, shell.Dock, editor);
        Assert.True(editor.PointOf("отменить")!.Value.X + 20 < editor.PointOf(Lang.Tr("Скопировать текст"))!.Value.X - 60);
        Click(editor, "отменить");
        Assert.Equal(2, editor.Marks);
        Click(editor, "закрыть");
        Assert.False(editor.IsOpen);
    });

    [Fact]
    public void Меню_питания_выполняет_выбранное_и_ничего_до_выбора() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var done = new List<PowerAction>();
        stage.Shell.RunPower = action =>
        {
            lock (done)
            {
                done.Add(action);
            }
        };
        var entries = stage.Shell.PowerEntries();
        Assert.Empty(done);
        Assert.Contains(entries, entry => entry.Text == "Выключить");
        foreach (var entry in entries.Where(entry => entry.Text is "Сон" or "Перезагрузить" or "Выключить" or "Выйти из учётной записи"))
        {
            var before = done.Count;
            entry.Click!();
            stage.Pump(() => done.Count > before);
        }

        Assert.Equal(PowerActions.CanSleep ? [PowerAction.Sleep, PowerAction.Restart, PowerAction.ShutDown, PowerAction.SignOut]
            : [PowerAction.Restart, PowerAction.ShutDown, PowerAction.SignOut], done);
    });

    [Fact]
    public void Файл_задержанный_над_углом_экрана_открывает_рабочий_стол() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var bar = stage.Shell.TopBar;
        var toggles = 0;
        stage.Shell.RunToggleDesktop = () => toggles++;
        stage.Snapshot("перенос-файла", bar); // места кнопок известны только после рисования
        var corner = bar.PointOf("рабочий стол")!.Value;
        var clock = bar.PointOf("часы")!.Value;

        bar.Window.Drag(corner);
        Wait(100);
        bar.Window.Drag(clock); // пролёт над углом окна не прячет
        Wait(600);
        Assert.Equal(0, toggles);

        bar.Window.Drag(corner);
        Wait(200);
        Assert.Equal(0, toggles);
        Wait(500);
        bar.Window.Drag(corner);
        Wait(600);
        Assert.Equal(1, toggles); // пока файл держат на месте, окна не мигают туда-сюда

        bar.Window.Drag(null);
        Assert.False(bar.Window.IsDragOver);
        bar.Window.Drag(corner);
        bar.Window.Drag(null); // файл отпустили раньше срока
        Wait(600);
        Assert.Equal(1, toggles);

        bar.Window.Drag(corner);
        Wait(600);
        Assert.Equal(2, toggles); // повторное наведение возвращает окна

        void Wait(int milliseconds)
        {
            var passed = System.Diagnostics.Stopwatch.StartNew();
            stage.Pump(() =>
            {
                stage.Shell.Host.RunTimers(); // в тестах основного цикла оболочки нет
                return passed.ElapsedMilliseconds > milliseconds;
            });
        }
    });

    [Fact]
    public void Таймер_отсчитывает_продлевается_и_звонит_один_раз() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var timers = stage.Shell.Timers;
        timers.Start(TimeSpan.FromMinutes(10));
        timers.Start(TimeSpan.FromMilliseconds(300));
        Assert.Equal(TimeSpan.FromSeconds(1), timers.Items[0].Left); // ближайший первым
        Assert.Equal(2, timers.Entries().Count);
        stage.Pump(() =>
        {
            timers.Tick();
            return timers.Items.Count == 1;
        });
        Assert.True(stage.Shell.Notice.IsOpen);
        stage.Shell.Notice.Close();
        timers.Tick();
        Assert.False(stage.Shell.Notice.IsOpen);

        timers.Extend(timers.Items[0].Id, TimeSpan.FromMinutes(5));
        Assert.InRange(timers.Items[0].Left.TotalMinutes, 14.9, 15.01);
        timers.Entries()[^1].Click!();
        Assert.Empty(timers.Items);
    });

    [Fact]
    public void Найденные_файлы_не_сбивают_выбор() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var search = stage.Shell.Search;
        search.Open();
        search.Type("диск");
        search.SetFiles([new(@"C:\Папка\Диск.txt", "Диск.txt", false, DateTime.Now)]);
        Assert.Contains("Диск.txt", search.Titles);
        Assert.Equal(0, search.Selected);

        search.Move(search.Titles.Count - 1);
        Assert.Equal("Найти «диск»", search.Titles[search.Selected]);
        search.SetFiles([]);
        Assert.Equal("Найти «диск»", search.Titles[search.Selected]);

        search.SetFiles([new(@"C:\Папка\Диск.txt", "Диск.txt", false, DateTime.Now)]);
        search.Type("и"); // файл больше не подходит
        Assert.DoesNotContain("Диск.txt", search.Titles);
    });

    [Fact]
    public void Расписание_вмешивается_только_на_границах()
    {
        var calls = new List<(bool On, bool First)>();
        var schedule = new DaySchedule((on, first) => calls.Add((on, first)));
        var day = new DateTime(2026, 12, 22);
        schedule.Check(true, 22, 8, day.AddHours(12));
        schedule.Check(true, 22, 8, day.AddHours(21.9));
        Assert.Equal([(false, true)], calls);
        schedule.Check(true, 22, 8, day.AddHours(22));
        schedule.Check(true, 22, 8, day.AddHours(27));
        schedule.Check(true, 22, 8, day.AddHours(32));
        Assert.Equal([(false, true), (true, false), (false, false)], calls);

        calls.Clear();
        schedule.Check(true, 11, 13, day.AddHours(12)); // часы поменяли
        schedule.Check(false, 11, 13, day.AddHours(12));
        schedule.Check(false, 11, 13, day.AddHours(12));
        Assert.Equal([(true, false), (false, false)], calls);
    }

    [Fact]
    public void Снимок_сохраняется_не_заменяя_прежние()
    {
        var picture = new Pixels(40, 20, [.. Enumerable.Range(0, 800).SelectMany(i => (byte[])[(byte)i, 40, 200, 255])]);
        var paths = Enumerable.Range(0, 3).Select(_ => Screenshots.Save(picture, Path.Combine(_folder, "Снимки"))).ToList();
        Assert.Equal(3, paths.Distinct().Count());
        foreach (var path in paths)
        {
            var saved = Screenshots.FromBitmap(BitmapFrame.Create(new MemoryStream(File.ReadAllBytes(path))));
            Assert.Equal(picture.Data, saved.Data);
        }
    }

    [Fact]
    public void Текст_читается_с_картинки_на_двух_языках() => RunSta(() =>
    {
        var russian = Text("Проверка снимка экрана", 700, 120);
        var english = Text("Meeting at the station", 700, 120);
        Assert.Contains("снимка", TextRecognition.Read(russian.Data, russian.Width, russian.Height), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("station", TextRecognition.Read(english.Data, english.Width, english.Height), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("", TextRecognition.Read(new byte[200 * 100 * 4], 200, 100));
        Assert.Equal("Привет, John", TextRecognition.Choose("Привет, John", "llpuBeT, John"));
        Assert.Equal("Hello", TextRecognition.Choose("НеІІо Hello Hello Hello", "Hello"));
    });

    [Fact]
    public void Файлы_находятся_через_поиск_Windows()
    {
        Assert.SkipUnless(FileIndex.IsAvailable, "Поиск Windows отключён");
        var hostile = FileIndex.Find("'; DROP % [a] \" *", 5); // служебные знаки не ломают запрос
        Assert.NotNull(hostile);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var files = FileIndex.Find(".txt", 6);
        output.WriteLine($"найдено: {files.Count}");
        Assert.InRange(files.Count, 0, 6);
        Assert.All(files, file =>
        {
            Assert.True(File.Exists(file.Path) || Directory.Exists(file.Path));
            Assert.DoesNotContain(@"\AppData\", file.Path);
        });
        Assert.Equal(files.Count, files.Select(file => file.Path).Distinct().Count());
        Assert.Equal(@"C:\Папка\Файл.txt", FileIndex.ToPath("file:C:/Папка/Файл.txt"));
        Assert.Equal(@"\\сервер\папка", FileIndex.ToPath("file://сервер/папка"));
        Assert.Null(FileIndex.ToPath("mapi:/почта"));
    }

    [Fact]
    public void Курсоры_загружаются_в_Windows()
    {
        const int large = 96;
        const int columns = 6;
        var shapes = Enum.GetValues<CursorShape>();
        var rows = (shapes.Length + columns - 1) / columns;
        var (width, height) = (columns * 160, rows * 130);
        var sheet = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            var shade = (byte)(i % width % 160 < 104 ? 0x8C : 0xF4);
            (sheet[i * 4], sheet[(i * 4) + 1], sheet[(i * 4) + 2], sheet[(i * 4) + 3]) = (shade, shade, shade, 255);
        }

        for (var i = 0; i < shapes.Length; i++)
        {
            var path = Path.Combine(_folder, shapes[i] + (CursorArt.IsAnimated(shapes[i]) ? ".ani" : ".cur"));
            File.WriteAllBytes(path, CursorArt.CreateFile(shapes[i]));
            foreach (var size in (int[])[32, 48, 64])
            {
                Assert.NotEqual(0, CursorTheme.Load(path, size));
            }

            var spot = CursorArt.HotSpot(shapes[i]);
            Assert.InRange(spot.X, 0f, 32f);
            Assert.InRange(spot.Y, 0f, 32f);
            Put(CursorArt.Draw(shapes[i], large), large, (i % columns * 160) + 4, (i / columns * 130) + 16);
            Put(CursorArt.Draw(shapes[i], 32), 32, (i % columns * 160) + 116, (i / columns * 130) + 48);
        }

        SavePng("курсоры", BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, sheet, width * 4));

        void Put(byte[] image, int size, int left, int top)
        {
            Assert.Contains(image, value => value != 0);
            for (var i = 0; i < size * size; i++)
            {
                var at = (((top + (i / size)) * width) + left + (i % size)) * 4;
                for (var channel = 0; channel < 3; channel++)
                {
                    var alpha = image[(i * 4) + 3];
                    sheet[at + channel] = (byte)(((image[(i * 4) + channel] * alpha) + (sheet[at + channel] * (255 - alpha))) / 255);
                }
            }
        }
    }

    [Fact]
    public void Рамка_и_значки_считаются_верно()
    {
        var frame = DesktopSelection.Between(new NativePoint { X = 50, Y = 90 }, new NativePoint { X = 10, Y = 20 });
        Assert.Equal((10, 20, 41, 71), (frame.Left, frame.Top, frame.Width, frame.Height));
        var place = DesktopView.IconPlace(
            new NativePoint { X = 11, Y = 32 }, default, new NativePoint { X = 76, Y = 103 }, 48, 1f);
        Assert.Equal((1, 32, 69, 114), (place.Left, place.Top, place.Right, place.Bottom));
        var bits = new uint[8 * 6];
        unsafe
        {
            fixed (uint* start = bits)
            {
                DesktopSelection.Paint(start, 8, 6, 5);
                DesktopSelection.Paint(start + 40, 8, 1, 1); // рамка в одну точку не выходит за свои границы
            }
        }

        Assert.Equal(bits[0], bits[5]);
        Assert.NotEqual(bits[(2 * 8) + 2], bits[(2 * 8) + 1]); // заливка и линия
        Assert.Equal(0u, bits[6]);
        Assert.Equal(0u, bits[41]);
    }

    [Fact]
    public void Журнал_помнит_курсоры_и_тихий_режим()
    {
        var path = Path.Combine(_folder, "additions.json");
        var journal = new SessionJournal(path);
        journal.RecordCursors();
        journal.RecordQuiet();
        var state = SessionJournal.Read(path);
        Assert.True(state is { CursorsReplaced: true, QuietStarted: true, IsEmpty: false });
        journal.ForgetCursors();
        journal.ForgetQuiet();
        Assert.True(SessionJournal.Read(path).IsEmpty);
    }

    private static void Click(GlassPanel panel, object key)
    {
        var (x, y) = PlaceOf(panel, key);
        panel.Act(new PointerEvent(PointerAction.Move, x, y, 0));
        panel.Act(new PointerEvent(PointerAction.Down, x, y, 0));
        panel.Act(new PointerEvent(PointerAction.Up, x, y, 0));
    }

    private static void Drag(GlassPanel panel, object key, (int X, int Y) from, (int X, int Y) to)
    {
        var (x, y) = PlaceOf(panel, key);
        panel.Act(new PointerEvent(PointerAction.Down, x + from.X, y + from.Y, 0));
        panel.Act(new PointerEvent(PointerAction.Move, x + to.X, y + to.Y, 0));
        panel.Act(new PointerEvent(PointerAction.Up, x + to.X, y + to.Y, 0));
    }

    private static (int X, int Y) PlaceOf(GlassPanel panel, object key)
    {
        var point = panel.PointOf(key);
        Assert.NotNull(point);
        return (point.Value.X - panel.Window.Bounds.Left, point.Value.Y - panel.Window.Bounds.Top);
    }

    private static Pixels Text(string text, int width, int height)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            context.DrawText(
                new FormattedText(text, Texts.Culture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 40, Brushes.Black, 1.0), new Point(30, 30));
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return Screenshots.FromBitmap(bitmap);
    }
}