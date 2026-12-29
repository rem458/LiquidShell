using System.IO;
using System.Numerics;
using LiquidShell.App.Shell;
using LiquidShell.Core.Festive;
using LiquidShell.Core.Localization;
using LiquidShell.Core.Media;
using LiquidShell.Core.Imaging;
using LiquidShell.Core.Notes;
using LiquidShell.Core.Safety;
using LiquidShell.Core.WindowSets;
using LiquidShell.Native.Devices;
using LiquidShell.Native.Shell;
using LiquidShell.Rendering.Capture;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Windows;
using LiquidShell.Rendering.Composition;
using Xunit;

namespace LiquidShell.Tests;

/// <summary>Праздник, отсчёт, звуки: расчёты без экрана.</summary>
public sealed class LivelyCoreTests
{
    [Theory]
    [InlineData("2026-12-24 23:59", false)]
    [InlineData("2026-12-25 00:00", true)]
    [InlineData("2027-01-08 23:59", true)]
    [InlineData("2027-01-09 00:00", false)]
    [InlineData("2026-06-30 12:00", false)]
    public void Праздник_идёт_с_25_декабря_по_8_января(string now, bool season)
    {
        var time = DateTime.Parse(now, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(season, Holidays.IsOn(HolidayMode.Auto, time));
        Assert.True(Holidays.IsOn(HolidayMode.On, time));
        Assert.False(Holidays.IsOn(HolidayMode.Off, time));
    }

    [Fact]
    public void Отсчёт_виден_вечером_31_декабря_а_дни_считаются_по_календарю()
    {
        Assert.False(Holidays.IsEve(new DateTime(2026, 12, 31, 17, 59, 59)));
        Assert.True(Holidays.IsEve(new DateTime(2026, 12, 31, 18, 0, 0)));
        Assert.Equal(TimeSpan.FromSeconds(1), Holidays.UntilNewYear(new DateTime(2026, 12, 31, 23, 59, 59)));

        var exam = new DateOnly(2027, 1, 10);
        Assert.Equal(12, Holidays.DaysUntil(exam, new DateTime(2026, 12, 29, 23, 0, 0)));
        Assert.Equal(0, Holidays.DaysUntil(exam, new DateTime(2027, 1, 10, 23, 0, 0)));
        Assert.Null(Holidays.DaysUntil(exam, new DateTime(2027, 1, 11)));
        Assert.Null(Holidays.DaysUntil(null, new DateTime(2027, 1, 11)));
    }

    [Fact]
    public void Салют_начинается_кончается_и_не_выходит_далеко_за_своё_место()
    {
        var show = new SparkShow(7);
        Assert.True(show.IsOver);
        show.Start(new Vector2(450, 16), new Vector2(900, 560), rockets: 14);
        var (seconds, most) = (0f, 0);
        while (!show.IsOver && seconds < 30f)
        {
            show.Advance(1 / 60f);
            seconds += 1 / 60f;
            most = Math.Max(most, show.Sparks.Count);
            Assert.All(show.Sparks, spark => Assert.InRange(spark.Place.X, -200f, 1100f));
        }

        Assert.InRange(seconds, 4f, 14f);
        Assert.InRange(most, 80, 900); // столько видеокарта рисует не замечая
    }

    [Theory]
    [InlineData(Sound.Shutter)]
    [InlineData(Sound.RecordStart)]
    [InlineData(Sound.RecordStop)]
    [InlineData(Sound.Trash)]
    [InlineData(Sound.Tick)]
    [InlineData(Sound.Bells)]
    public void Звук_это_целый_файл_который_не_щёлкает_в_конце(Sound sound)
    {
        var file = Chime.Create(sound);
        Assert.Equal("RIFF"u8.ToArray(), file[..4]);
        Assert.Equal(file.Length - 8, BitConverter.ToInt32(file, 4));
        Assert.Equal(file.Length - 44, BitConverter.ToInt32(file, 40));
        var samples = Enumerable.Range(0, (file.Length - 44) / 2).Select(i => Math.Abs((int)BitConverter.ToInt16(file, 44 + (i * 2)))).ToList();
        Assert.InRange(samples.Max(), 2000, 26000); // слышно, но не громко
        Assert.True(samples[^1] < 200);
    }
}

/// <summary>Снег настоящим окном: нужен рабочий стол, хотя бы скрытый.</summary>
[Trait("Вид", "Рабочий стол")]
[Collection("Рабочий стол")]
public sealed class SnowTests
{
    [Fact]
    public void Снег_создаётся_и_убирается()
    {
        using var graphics = new GraphicsDevice();
        var screen = new NativeRect { Right = 1920, Bottom = 1080 };
        using var window = new OverlayWindow("LiquidShell.SnowTest", screen, padding: 0, activatable: false);
        window.SendToBack();
        window.Show(activate: false);
        for (var i = 0; i < 3; i++)
        {
            using var snow = new Snowfall(graphics, window.View, 1920, 1080, 1.25f);
            Thread.Sleep(50);
        }
    }
}

/// <summary>Праздник, заметки, запись и обои в панелях оболочки.</summary>
public sealed partial class ShellTests
{
    [Theory]
    [InlineData(AppearanceMode.Light)]
    [InlineData(AppearanceMode.Dark)]
    public void Праздник_рисуется(AppearanceMode mode) => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings { Appearance = mode, Shell = new ShellSettings { Lively = new LivelySettings { EventName = "Экзамен", EventDate = new DateOnly(2027, 1, 12) } } });
        var shell = stage.Shell;
        var now = new DateTime(2026, 12, 30, 12, 0, 0);
        shell.Festive.Clock = () => now;
        shell.Festive.Apply();
        shell.TopBar.Tick();
        shell.TopBar.Open();
        shell.Dock.Open();
        shell.Island.Refresh();
        Assert.True(shell.Festive.HasGarland);
        Show("1-событие");
        shell.Island.Expand(true);
        Show("2-событие-раскрыто");
        shell.Island.Expand(false);

        now = new DateTime(2026, 12, 31, 23, 48, 5);
        shell.Festive.Tick(now);
        Show("3-отсчёт");
        shell.Island.Expand(true);
        Show("4-отсчёт-раскрыт");
        shell.Island.Expand(false);

        now = new DateTime(2026, 12, 31, 23, 59, 59);
        shell.Festive.Tick(now);
        now = new DateTime(2027, 1, 1, 0, 0, 0);
        shell.Festive.Tick(now);
        Assert.Equal("новый год", shell.Island.NoteKey);
        Assert.True(shell.Festive.Fireworks.IsOpen);
        Assert.Contains(Sound.Bells, shell.Sounds.Played);
        for (var i = 0; i < 130; i++)
        {
            shell.Festive.Fireworks.Animate(1 / 60.0);
        }

        shell.Island.Settle();
        stage.Snapshot($"праздник-{mode}-5-салют", shell.TopBar, shell.Dock, shell.Island, shell.Festive.Fireworks);
        for (var i = 0; i < 1200 && shell.Festive.Fireworks.IsOpen; i++)
        {
            shell.Festive.Fireworks.Animate(1 / 60.0);
        }

        Assert.False(shell.Festive.Fireworks.IsOpen);
        now = now.AddSeconds(1);
        shell.Festive.Tick(now);
        Assert.False(shell.Festive.Fireworks.IsOpen); // поздравление одно

        now = new DateTime(2027, 1, 9);
        Assert.False(shell.Festive.HasGarland);

        void Show(string state)
        {
            shell.Island.Settle();
            stage.Snapshot($"праздник-{mode}-{state}", shell.TopBar, shell.Dock, shell.Island);
        }
    });

    [Fact]
    public void Поздравление_ждёт_выхода_из_игры_а_своё_событие_можно_убрать() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings { Shell = new ShellSettings { Lively = new LivelySettings { EventName = "Отпуск", EventDate = new DateOnly(2027, 2, 1) } } });
        var shell = stage.Shell;
        var now = new DateTime(2026, 12, 31, 23, 59, 59);
        shell.Festive.Clock = () => now;
        shell.Festive.Tick(now);
        shell.SetFullscreen(true);
        now = new DateTime(2027, 1, 1, 0, 0, 5);
        shell.Festive.Tick(now);
        Assert.False(shell.Festive.Fireworks.IsOpen);
        shell.SetFullscreen(false);
        now = new DateTime(2027, 1, 1, 0, 40, 0);
        shell.Festive.Tick(now);
        Assert.True(shell.Festive.Fireworks.IsOpen);

        Assert.Equal("Отпуск", shell.Festive.Awaited?.Title);
        shell.Festive.SetEvent("", null);
        stage.Pump(() => shell.Festive.Awaited is null);
    });
}

/// <summary>Заметки: файл, правка текста, лист.</summary>
public sealed class NoteTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 29, 12, 0, 0);

    private readonly string _folder = Directory.CreateTempSubdirectory("liquidshell-notes-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Заметки_переживают_перезапуск_а_удалённую_можно_вернуть()
    {
        var path = Path.Combine(_folder, "notes.json");
        var book = new NoteBook(path);
        var first = book.Add("\n  Список покупок \n\nмолоко\nхлеб", Now);
        var second = book.Add("Идея", Now.AddMinutes(1));
        Assert.Equal(("Список покупок", "молоко"), (first.Title, first.Details));
        book.Change(first.Id, first.Text + "\nсыр", Now.AddMinutes(2));

        book = new NoteBook(path);
        Assert.Equal([second.Id, first.Id], book.Items.Select(note => note.Id));
        book.Sort();
        Assert.Equal([first.Id, second.Id], book.Items.Select(note => note.Id)); // свежая вперёд
        Assert.Equal(first.Id, Assert.Single(book.Search("сыр МОЛОКО")).Id);
        Assert.Empty(book.Search("сыр идея"));
        Assert.Empty(book.Search(" "));

        book.Remove(first.Id);
        Assert.Single(new NoteBook(path).Items);
        Assert.Equal(first.Id, book.Restore()!.Id);
        Assert.False(book.CanRestore);
        Assert.Equal(2, new NoteBook(path).Items.Count);
    }

    [Fact]
    public void Испорченный_файл_заметок_сохраняется_рядом()
    {
        var path = Path.Combine(_folder, "notes.json");
        File.WriteAllText(path, "[{ не json");
        Assert.Empty(new NoteBook(path).Items);
        Assert.Equal("[{ не json", File.ReadAllText(path + ".bad"));
    }

    [Theory]
    [InlineData("заметка купить молоко", "Купить молоко")]
    [InlineData("Записать: код от двери 45", "Код от двери 45")]
    [InlineData("note call Ann", "Call Ann")]
    [InlineData("заметка", null)]
    [InlineData("notepad", null)]
    [InlineData("заметки о поездке", null)]
    public void Фраза_из_поиска_становится_заметкой(string query, string? text) => Assert.Equal(text, NoteQuery.Parse(query));

    [Fact]
    public void Правка_текста()
    {
        var editor = new TextEditor();
        editor.Load("один два");
        editor.Insert("!");
        editor.Move(-1, word: true, extend: true);
        Assert.Equal("два!", editor.SelectedText);
        editor.Insert("три");
        Assert.Equal(("один три", 8), (editor.Text, editor.Caret));
        editor.Backspace(word: true);
        Assert.Equal("один ", editor.Text);
        Assert.True(editor.Undo());
        Assert.Equal("один три", editor.Text);
        Assert.True(editor.Redo());
        Assert.Equal("один ", editor.Text);

        editor.Load("");
        foreach (var symbol in "слово ещё")
        {
            editor.Insert(symbol.ToString());
        }

        editor.Undo();
        Assert.Equal("слово", editor.Text); // отменяется слово, а не буква
        editor.SelectAll();
        Assert.Equal("слово", editor.Cut());
        Assert.False(editor.Selection.Length > 0);
        editor.Undo();
        editor.SelectWord(2);
        Assert.Equal((0, 5), editor.Selection);
    }

    [Fact]
    public void Эмодзи_не_разрывается_а_переводы_строк_одинаковые()
    {
        var editor = new TextEditor();
        editor.Insert("а🎄б\r\nв\u0007");
        Assert.Equal("а🎄б\nв", editor.Text);
        editor.MoveTo(1);
        editor.Move(1);
        Assert.Equal(3, editor.Caret);
        editor.Move(-1);
        Assert.Equal(1, editor.Caret);
        editor.Delete();
        Assert.Equal("аб\nв", editor.Text);
        editor.Insert(new string('ж', TextEditor.Limit + 5));
        Assert.Equal(TextEditor.Limit, editor.Text.Length);
    }
}

public sealed partial class ShellTests
{
    [Theory]
    [InlineData(AppearanceMode.Light)]
    [InlineData(AppearanceMode.Dark)]
    public void Заметки_рисуются_и_сохраняются(AppearanceMode mode) => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings { Appearance = mode });
        var shell = stage.Shell;
        var notes = shell.Notes;
        shell.TopBar.Tick();
        shell.TopBar.Open();
        notes.Open();
        stage.Snapshot($"заметки-{mode}-1-пусто", shell.TopBar, notes);
        Type("Подарки\rМаме — книга\rПапе — термос, который держит тепло двенадцать часов и не протекает в рюкзаке\r\rДимке 🎁 машинка");
        stage.Snapshot($"заметки-{mode}-2-набор", shell.TopBar, notes);
        notes.ActKey(0x26); // вверх
        notes.ActKey(0x26);
        notes.ActKey(0x23); // конец строки
        Type("!");
        Assert.Contains("рюкзаке!\n", notes.Text);
        notes.Create();
        Assert.Equal("", notes.Text);
        Type("Рецепт глинтвейна\rкорица, гвоздика");
        notes.Act('\x01');
        stage.Snapshot($"заметки-{mode}-3-выделение", shell.TopBar, notes);
        Assert.Equal(2, notes.Book.Items.Count);

        Click(notes, "удалить");
        Assert.StartsWith("Подарки", notes.Text);
        stage.Snapshot($"заметки-{mode}-4-удалена", shell.TopBar, notes);
        Click(notes, "вернуть");
        Assert.EndsWith("гвоздика", notes.Text);
        Type("\x1B"); // печатный код Esc ничего не вписывает
        notes.ActKey(0x1B);
        Assert.False(notes.IsOpen);

        shell.Search.Open();
        shell.Search.Type("термос");
        Assert.Equal("Подарки", shell.Search.Titles[0]);
        shell.Search.Open();
        shell.Search.Close();
        notes.Add("Код от двери 45");
        Assert.Equal("заметка", shell.Island.NoteKey);
        Assert.Equal(3, notes.Book.Items.Count);

        void Type(string text)
        {
            foreach (var symbol in text)
            {
                notes.Act(symbol);
            }
        }
    });
}

/// <summary>Наборы окон: файл, подбор окон, другой экран.</summary>
public sealed class WindowSetTests : IDisposable
{
    private static readonly WindowPlace Screen = new(0, 0, 1920, 1080);

    private readonly string _folder = Directory.CreateTempSubdirectory("liquidshell-sets-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Набор_записывается_заменяется_и_удаляется()
    {
        var path = Path.Combine(_folder, "sets.json");
        var book = new WindowSetBook(path);
        book.Set(new WindowSet("Учёба", Screen, [Saved("word"), Saved("explorer", @"C:\Лекции")]));
        book.Set(new WindowSet("Игры", Screen, [Saved("steam")]));
        book.Set(new WindowSet("учёба", Screen, [Saved("word")]));
        book = new WindowSetBook(path);
        Assert.Equal(["учёба", "Игры"], book.Items.Select(set => set.Name));
        Assert.Equal("word", Assert.Single(book.Find("УЧЁБА")!.Windows).App);
        book.Remove("игры");
        Assert.Single(new WindowSetBook(path).Items);

        File.WriteAllText(path, "{");
        Assert.Empty(new WindowSetBook(path).Items);
        Assert.True(File.Exists(path + ".bad"));
    }

    [Fact]
    public void Окна_подбираются_по_программе_а_папки_по_пути()
    {
        var plan = WindowPlan.Create(
            [Saved("explorer", @"C:\Лекции"), Saved("word"), Saved("word"), Saved("steam")],
            [new(1, "word"), new(2, "explorer", @"D:\Кино"), new(3, "explorer", @"c:\лекции"), new(4, "chrome")]);
        Assert.Equal([(nint)3, 1], plan.Found.Select(item => item.Handle));
        Assert.Equal(["word", "steam"], plan.Missing.Select(window => window.App));

        // Word уже запущен: второй раз запускать не надо. Папка открывается всегда
        var launches = WindowPlan.Launches([Saved("word"), Saved("steam"), Saved("steam"), Saved("explorer", @"C:\А")], [new(1, "WORD"), new(2, "explorer")]);
        Assert.Equal(["steam", "explorer"], launches.Select(window => window.App));
    }

    [Fact]
    public void На_другом_экране_окно_остаётся_видимым()
    {
        Assert.Equal(new WindowPlace(960, 30, 960, 1050), WindowPlan.Fit(new(960, 30, 960, 1050), Screen, Screen));
        Assert.Equal(new WindowPlace(640, 20, 640, 700), WindowPlan.Fit(new(960, 30, 960, 1050), Screen, new(0, 0, 1280, 720)));
        Assert.Equal(new WindowPlace(1024, 0, 256, 240), WindowPlan.Fit(new(1800, -200, 384, 360), Screen, new(0, 0, 1280, 720)));
    }

    [Theory]
    [InlineData("запомнить окна как учёба", "Учёба")]
    [InlineData("Запомни окна «монтаж видео»", "Монтаж видео")]
    [InlineData("save windows as games", "Games")]
    [InlineData("запомнить окна как ", "")]
    [InlineData("запомнить пароль", null)]
    public void Фраза_из_поиска_называет_набор(string query, string? name) => Assert.Equal(name, WindowSetQuery.Parse(query));

    private static SavedWindow Saved(string app, string? folder = null) => new(app, app, new WindowPlace(0, 0, 800, 600), Folder: folder);
}

public sealed partial class ShellTests
{
    [Fact]
    public void Набор_окон_запускает_недостающее_и_расставляет() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var shell = stage.Shell;
        var sets = shell.WindowSets;
        List<OpenWindow> open = [new(1, "word")];
        List<(nint Window, NativeRect Place, bool Maximized)> moved = [];
        List<string> started = [];
        sets.ReadOpen = () => [.. open];
        sets.Move = (window, place, maximized, _) => moved.Add((window, place, maximized));
        sets.Start = (location, _) => started.Add(location);
        var screen = shell.Host.Screen;
        sets.Remember(new WindowSet("Учёба", new(screen.Left, screen.Top, screen.Width, screen.Height),
        [
            new("word", "Word", new(0, 30, 900, 900)), new("chrome", "Chrome", new(900, 30, 900, 900), Maximized: true), new("chrome", "Chrome", new(10, 10, 500, 500)),
        ]));
        Assert.Equal("набор", shell.Island.NoteKey);

        shell.Search.Open();
        shell.Search.Type("учёб");
        Assert.Equal("Учёба", shell.Search.Titles[0]);
        shell.Search.Close();

        sets.Restore(sets.Book.Items[0]);
        Assert.EndsWith("Chrome", Assert.Single(started)); // одна программа запускается один раз
        Assert.Equal((nint)1, Assert.Single(moved).Window);
        Assert.Equal(2, sets.Waiting);
        sets.Watch();
        Assert.Single(moved); // уже поставленное окно больше не двигается
        open.Add(new(2, "chrome"));
        sets.Watch();
        Assert.Equal((2, true), (moved[1].Window, moved[1].Maximized));
        Assert.Equal(1, sets.Waiting);
        open.Add(new(3, "chrome"));
        sets.Watch();
        Assert.Equal((3, 10), (moved[2].Window, moved[2].Place.Left));
        Assert.Equal(0, sets.Waiting);
        sets.Watch();
        sets.Remove("учёба");
        Assert.Empty(sets.Book.Items);
    });
}

public sealed partial class ShellTests
{
    private sealed class FakeRecorder(string path) : IScreenRecorder
    {
        private readonly TaskCompletionSource<string?> _finished = new();

        public string Path => path;

        public TimeSpan Elapsed { get; set; } = TimeSpan.FromSeconds(83);

        public Task<string?> Finished => _finished.Task;

        public void Stop() => _finished.TrySetResult(null);

        public void Dispose() => Stop();
    }

    [Theory]
    [InlineData(AppearanceMode.Light)]
    [InlineData(AppearanceMode.Dark)]
    public void Запись_экрана_выбирается_идёт_и_заканчивается(AppearanceMode mode) => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings { Appearance = mode });
        var shell = stage.Shell;
        var recording = shell.Recording;
        var folder = Directory.CreateTempSubdirectory("liquidshell-record-");
        try
        {
            recording.Folder = folder.FullName;
            List<(nint Window, NativeRect Area, FakeRecorder Recorder)> started = [];
            recording.Create = (window, area, path) =>
            {
                var recorder = new FakeRecorder(path);
                started.Add((window, area, recorder));
                return recorder;
            };
            shell.TopBar.Tick();
            shell.TopBar.Open();
            recording.Toggle();
            var picker = recording.Picker;
            Assert.True(picker.IsOpen);
            picker.SetSample((700f, 500f), (11, new Box(420f, 240f, 760f, 520f), "Лекция 5 — Word"), (12, new Box(300f, 100f, 1200f, 800f), "Браузер"));
            stage.Snapshot($"запись-{mode}-1-окно", shell.TopBar, picker);
            Send(PointerAction.Down, 300f, 200f);
            Send(PointerAction.Move, 1100f, 650f);
            stage.Snapshot($"запись-{mode}-2-область", shell.TopBar, picker);
            Send(PointerAction.Up, 1100f, 650f);
            Assert.True(recording.IsOn);
            var area = Assert.Single(started);
            Assert.Equal((nint)0, area.Window);
            Assert.Equal((int)(300 * shell.Host.Scale), area.Area.Left - shell.Host.Screen.Left);
            Assert.Equal((int)(800 * shell.Host.Scale), area.Area.Width);
            Assert.Contains(Sound.RecordStart, shell.Sounds.Played);
            Assert.EndsWith(".mp4", area.Recorder.Path);

            shell.Island.Refresh();
            shell.Island.Settle();
            stage.Snapshot($"запись-{mode}-3-остров", shell.TopBar, shell.Island);
            shell.Island.Expand(true);
            shell.Island.Settle();
            stage.Snapshot($"запись-{mode}-4-раскрыт", shell.TopBar, shell.Island);
            Click(shell.Island, "запись стоп");
            stage.Pump(() => !recording.IsOn);
            Assert.Contains(Sound.RecordStop, shell.Sounds.Played);

            shell.Shots.Thumbnail.Show(SamplePicture(), area.Recorder.Path, "1:23");
            stage.Snapshot($"запись-{mode}-5-готово", shell.TopBar, shell.Shots.Thumbnail);

            // Enter записывает весь экран, Esc ничего не начинает
            recording.Toggle();
            picker.ActKey(0x1B);
            Assert.False(recording.IsOn);
            recording.Toggle();
            picker.ActKey(0x0D);
            Assert.Equal(shell.Host.Screen, started[1].Area);
            recording.Toggle(); // те же клавиши заканчивают
            stage.Pump(() => !recording.IsOn);

            void Send(PointerAction action, float x, float y)
            {
                var (window, scale) = (picker.Window, shell.Host.Scale);
                picker.Act(new PointerEvent(
                    action, window.Panel.Left - window.Bounds.Left + (int)(x * scale), window.Panel.Top - window.Bounds.Top + (int)(y * scale), 0));
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    });

    private static Pixels SamplePicture()
    {
        var data = new byte[640 * 360 * 4];
        for (var i = 0; i < data.Length; i += 4)
        {
            (data[i], data[i + 1], data[i + 2], data[i + 3]) = ((byte)(120 + (i / 4 % 640 / 6)), 90, (byte)(i / 2560 / 2), 255);
        }

        return new Pixels(640, 360, data);
    }
}

public sealed class BarToneTests
{
    [Fact]
    public void Цвет_текста_выбирается_по_обоям_под_строкой()
    {
        var light = BarTone.Read(Row(230, 235, 240, 228), 4, 1, 0f, 1f);
        Assert.True(light.IsLight);
        Assert.Equal(0f, light.Scrim); // ровный фон подложки не требует
        Assert.False(BarTone.Read(Row(20, 30, 25, 20), 4, 1, 0f, 1f).IsLight);
        Assert.True(BarTone.Read(Row(10, 250, 20, 240), 4, 1, 0f, 1f).Scrim > 0.2f);
        Assert.False(BarTone.Read(Row(20, 20, 255, 255), 2, 1, 0f, 1f).IsLight); // ниже строки меню не смотрим
        Assert.False(BarTone.Read(Row(20, 20, 255, 255), 4, 1, 0f, 0.5f).IsLight); // края считаются отдельно
        Assert.True(BarTone.Read(Row(20, 20, 255, 255), 4, 1, 0.5f, 1f).IsLight);
        Assert.Equal(default, BarTone.Read([], 0, 1, 0f, 1f));

        static byte[] Row(params byte[] values) => [.. values.SelectMany(value => (byte[])[value, value, value, 255])];
    }
}

public sealed partial class ShellTests
{
    [Fact]
    public void Прозрачная_строка_меню_рисуется_без_стекла() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings { Appearance = AppearanceMode.Light });
        var shell = stage.Shell;
        var image = Environment.GetEnvironmentVariable("LIQUIDSHELL_SNAPSHOT_IMAGE");
        var pixels = Wallpaper.Read(96, 54, string.IsNullOrEmpty(image) ? null : image);
        shell.Host.SetBarTones((BarTone.Read(pixels, 96, 2, 0f, 0.25f), BarTone.Read(pixels, 96, 2, 0.7f, 1f)));
        shell.TopBar.Tick();
        shell.TopBar.Open();
        Assert.Null(shell.TopBar.SceneArea);
        stage.Snapshot("строка-прозрачная", shell.TopBar);
    });
}

public sealed class ComputerInfoTests
{
    [Theory]
    [InlineData("12th Gen Intel(R) Core(TM) i5-12400F", "Intel Core i5-12400F")]
    [InlineData("Intel(R) Core(TM) i7-9700K CPU @ 3.60GHz", "Intel Core i7-9700K")]
    [InlineData("AMD Ryzen 5 5600X 6-Core Processor", "AMD Ryzen 5 5600X")]
    public void Название_процессора_сокращается(string full, string name) => Assert.Equal(name, ComputerInfo.Shorten(full));

    [Theory]
    [InlineData("HUAWEI", "MRG-XX", "HUAWEI MRG-XX")]
    [InlineData("LENOVO", "Lenovo Legion 5", "Lenovo Legion 5")]
    [InlineData("System manufacturer", "System Product Name", "")]
    [InlineData("Micro-Star International Co., Ltd.", "MS-7D48", "Micro-Star MS-7D48")]
    public void Заглушки_вместо_модели_не_показываются(string maker, string model, string text) => Assert.Equal(text, ComputerInfo.Describe(maker, model));

    [Fact]
    public void Сведения_читаются()
    {
        var info = ComputerInfo.Read();
        Assert.StartsWith("Windows 1", info.Windows);
        Assert.NotEmpty(info.Processor);
        Assert.True(info.Memory > 1 && info.DiskSize > info.DiskFree && info.DiskFree > 0);
    }

    [Fact]
    public void Недавние_файлы_читаются_из_ярлыков_без_повторов_и_пропавших()
    {
        var folder = Directory.CreateTempSubdirectory("liquidshell-recent-").FullName;
        try
        {
            var file = Path.Combine(folder, "отчёт.txt");
            File.WriteAllText(file, "");
            Shortcut.Create(Path.Combine(folder, "отчёт.lnk"), file, "");
            Shortcut.Create(Path.Combine(folder, "отчёт (2).lnk"), file, "");
            Shortcut.Create(Path.Combine(folder, "нет.lnk"), Path.Combine(folder, "удалён.txt"), "");
            Assert.Equal([file], RecentFiles.Read(folder));
            Assert.Empty(RecentFiles.Read(Path.Combine(folder, "нет")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}

public sealed partial class ShellTests
{
    [Theory]
    [InlineData(AppearanceMode.Light)]
    [InlineData(AppearanceMode.Dark)]
    public void Меню_капли_показывает_компьютер_файлы_и_завершает_программу(AppearanceMode mode) => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings { Appearance = mode });
        var shell = stage.Shell;
        shell.TopBar.Tick();
        shell.TopBar.Open();
        stage.Snapshot($"капля-{mode}-0", shell.TopBar);
        Click(shell.TopBar, "система");
        var menu = shell.Popups.Panels[^1];
        stage.Snapshot($"капля-{mode}-1-меню", shell.TopBar, menu);
        shell.About.Show();
        shell.About.SetSample(new ComputerInfo("Laptop 14", "Intel Core Ultra 5 125H", 15.8, 210L << 30, 953L << 30, "Windows 11 25H2 (26300)"));
        stage.Snapshot($"капля-{mode}-2-компьютер", shell.TopBar, shell.About);
        shell.Popups.CloseAll();

        shell.SystemMenu.Recent.SetSample([@"C:\Учёба\Отчёт по практике.docx", @"C:\Фото\море.jpg"]);
        Assert.Equal(["Отчёт по практике.docx", "море.jpg"], shell.SystemMenu.RecentEntries().Take(2).Select(entry => entry.Text));

        var app = new InstalledApp("word", "Word", null);
        shell.Apps.SetSample([new RunningApp(app, [new(5, "Отчёт", false, 77), new(6, "План", false, 77)]), new RunningApp(new("Microsoft.Windows.Explorer", "Проводник", null), [new(7, "Папка", false, 1)])]);
        IReadOnlyList<int> killed = [];
        shell.SystemMenu.ProcessOf = _ => 77;
        shell.SystemMenu.Kill = processes =>
        {
            killed = processes;
            return true;
        };
        var entries = shell.SystemMenu.QuitEntries();
        Assert.Equal("Word", entries[0].Text);
        Assert.DoesNotContain(entries, entry => entry.Text == "Проводник"); // это сам рабочий стол
        Assert.Null(entries[0].Click); // первый щелчок только спрашивает
        entries[0].Children!()[1].Click!();
        stage.Pump(() => killed.Count > 0);
        Assert.Equal([77], killed);
    });
}

public sealed class DayPartTests
{
    [Theory]
    [InlineData(5, DayPart.Night)]
    [InlineData(6, DayPart.Morning)]
    [InlineData(11, DayPart.Day)]
    [InlineData(17, DayPart.Evening)]
    [InlineData(22, DayPart.Night)]
    public void Часть_суток_зависит_от_часа(int hour, DayPart part) => Assert.Equal(part, DayParts.At(new DateTime(2026, 12, 29, hour, 0, 0)));

    [Fact]
    public void Нарисованные_обои_темнеют_к_ночи()
    {
        var light = Enum.GetValues<DayPart>().ToDictionary(part => part, part => WallpaperArt.Draw(part, 192, 108).Average(value => (double)value));
        Assert.True(light[DayPart.Night] < light[DayPart.Evening] && light[DayPart.Evening] < light[DayPart.Morning] && light[DayPart.Evening] < light[DayPart.Day]);
        if (Environment.GetEnvironmentVariable("LIQUIDSHELL_SNAPSHOTS") is { Length: > 0 } folder)
        {
            foreach (var part in Enum.GetValues<DayPart>())
            {
                TimedWallpaper.Save(part, 1920, 1080, Path.Combine(folder, $"обои-{part}.jpg"));
            }
        }
    }

    [Fact]
    public void Одинаковые_имена_недавних_файлов_различаются_папкой() => Assert.Equal(
        ["отчёт.docx — Учёба", "отчёт.docx — D:\\", "план.txt"],
        AppRecents.Names([@"C:\Учёба\отчёт.docx", @"D:\отчёт.docx", @"C:\Учёба\план.txt"]).Select(file => file.Name));

    [Fact]
    public void Общие_обои_возвращаются_на_все_мониторы_разом()
    {
        MonitorWallpaper[] same = [new("1", @"C:\свои.jpg"), new("2", @"c:\СВОИ.jpg")];
        MonitorWallpaper[] different = [new("1", @"C:\свои.jpg"), new("2", @"C:\другие.jpg")];
        const string Ours = @"C:\вечер.jpg";
        Assert.Equal([new("", @"C:\свои.jpg")], DesktopWallpaper.PlanRestore(new(same, Ours), _ => Ours));
        Assert.Equal([new("", @"C:\свои.jpg")], DesktopWallpaper.PlanRestore(new(same, Ours), monitor => monitor == "1" ? Ours : null)); // второй отключён
        Assert.Equal(different, DesktopWallpaper.PlanRestore(new(different, Ours), _ => Ours));
        Assert.Equal([same[0]], DesktopWallpaper.PlanRestore(new(same, Ours), monitor => monitor == "1" ? Ours : @"C:\новые.jpg")); // на втором выбрали новые
        Assert.Empty(DesktopWallpaper.PlanRestore(new(same, Ours), _ => @"C:\новые.jpg"));
    }

    [Fact]
    public void Настоящие_обои_читаются()
    {
        Assert.NotEmpty(DesktopWallpaper.Read());
        _ = DesktopWallpaper.IsPicture;
    }
}

public sealed partial class ShellTests
{
    [Fact]
    public void Обои_меняются_по_времени_и_возвращаются() => RunSta(() =>
    {
        var journalPath = Path.Combine(_folder, "journal.json");
        using var stage = new Stage(this, new AppSettings());
        var shell = stage.Shell;
        var wallpapers = shell.Wallpapers;
        var mine = Path.Combine(_folder, "моя.jpg");
        File.WriteAllText(mine, "");
        var current = mine;
        List<string> set = [];
        var now = new DateTime(2026, 12, 29, 12, 0, 0);
        wallpapers.Folder = Path.Combine(_folder, "wallpapers");
        wallpapers.Clock = () => now;
        wallpapers.Read = () => (true, [new MonitorWallpaper("первый", current)]);
        wallpapers.Set = path =>
        {
            set.Add(path);
            current = path;
            return true;
        };
        wallpapers.Restore = backup =>
        {
            current = backup.Original[0].Path;
            return true;
        };
        Switch(true);
        stage.Pump(() => set.Count == 1);
        Assert.Contains("day-", set[0]);
        Assert.True(File.Exists(set[0]));
        Assert.Equal((mine, set[0]), (SessionJournal.Read(journalPath).Wallpaper!.Original[0].Path, SessionJournal.Read(journalPath).Wallpaper!.Current));
        stage.Pump(Idle);
        Assert.Single(set); // та же часть суток: ничего не трогаем

        now = now.AddHours(6);
        stage.Pump(() =>
        {
            wallpapers.Apply();
            return set.Count == 2;
        });
        Assert.Contains("evening-", set[1]);
        Assert.Equal(mine, SessionJournal.Read(journalPath).Wallpaper!.Original[0].Path); // помним настоящие, а не свои
        Switch(false);
        stage.Pump(() => SessionJournal.Read(journalPath).Wallpaper is null);
        Assert.Equal(mine, current);

        // Пользователь поставил свою картинку: программа уступает
        Switch(true);
        stage.Pump(() => set.Count == 3);
        stage.Pump(Idle);
        current = @"C:\новая.jpg";
        now = now.AddHours(6);
        stage.Pump(() =>
        {
            wallpapers.Apply();
            return !shell.Host.Settings.Shell.Lively.WallpaperByTime;
        });
        Assert.Equal((3, @"C:\новая.jpg"), (set.Count, current));
        Assert.Null(SessionJournal.Read(journalPath).Wallpaper);

        // Слайд-шоу вернуть не получилось бы
        wallpapers.Read = () => (false, [new MonitorWallpaper("первый", current)]);
        Switch(true);
        stage.Pump(() => !shell.Host.Settings.Shell.Lively.WallpaperByTime);
        Assert.Equal(3, set.Count);

        void Switch(bool on) => shell.Update(settings => settings with { Shell = settings.Shell with { Lively = settings.Shell.Lively with { WallpaperByTime = on } } });

        bool Idle()
        {
            for (var i = 0; i < 20; i++)
            {
                shell.Host.Pump();
                wallpapers.Apply();
                Thread.Sleep(5);
            }

            return true;
        }
    });
}

public sealed class EventQueryTests
{
    private static readonly DateTime Now = new(2026, 12, 29, 14, 0, 0);

    [Theory]
    [InlineData("отсчёт экзамен 12 января", "экзамен 12 января")]
    [InlineData("Отсчет до отпуска 1 июля", "отпуска 1 июля")]
    [InlineData("countdown trip July 1", "trip July 1")]
    [InlineData("отсчёт", "")]
    [InlineData("отсчётность", null)]
    [InlineData("экзамен 12 января", null)] // это дело, а не отсчёт
    public void Отсчёт_узнаётся_по_первому_слову(string query, string? rest) => Assert.Equal(rest, EventQuery.Rest(query));

    [Fact]
    public void Событие_разбирается_на_название_и_день()
    {
        Assert.Equal(("Экзамен", new DateOnly(2027, 1, 12)), EventQuery.Parse("экзамен 12 января", Now));
        Assert.Null(EventQuery.Parse("экзамен", Now));
    }
}

public sealed partial class ShellTests
{
    [Fact]
    public void Значок_подпрыгивает_пока_программу_не_открыли() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var shell = stage.Shell;
        RunningApp[] sample = [new(new InstalledApp("письма", "Письма", null), [new(4242, "Входящие", false, 77)])];
        shell.Apps.SetSample(sample);
        shell.Dock.ApplySettings();
        shell.Dock.Call(1); // чужое окно никого не зовёт
        Assert.False(shell.Dock.IsCalling("письма"));
        shell.Dock.Call(4242);
        Assert.True(shell.Dock.IsCalling("письма"));
        stage.Snapshot("зовёт-1", shell.Dock);
        Assert.True(shell.Dock.IsCalling("письма"));
        shell.Apps.SetSample(sample); // пока рисовали, список сменился настоящим
        for (var i = 0; i < 80; i++)
        {
            shell.Dock.Animate(0.03);
        }

        Assert.False(shell.Dock.IsCalling("письма")); // три прыжка и тишина
        shell.Dock.Call(4242);
        Assert.False(shell.Dock.IsCalling("письма")); // пока не открыли, не надоедает
        shell.Dock.Answer(4242);
        shell.Dock.Call(4242);
        Assert.True(shell.Dock.IsCalling("письма"));
    });

    [Fact]
    public void Отсчёт_до_события_ставится_из_поиска_и_настроек() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var shell = stage.Shell;
        var date = DateOnly.FromDateTime(DateTime.Now.AddDays(1));
        shell.Search.Open();
        shell.Search.Type("отсчёт экзамен завтра");
        Assert.Equal("Экзамен — завтра", shell.Search.Titles[0]);
        Assert.DoesNotContain(shell.Search.Titles, title => title.Contains("отсчёт экзамен", StringComparison.OrdinalIgnoreCase) && !title.StartsWith("Найти", StringComparison.Ordinal));
        shell.Search.ActKey(0x0D);
        stage.Pump(() => shell.Host.Settings.Shell.Lively.EventName == "Экзамен" && shell.Host.Settings.Shell.Lively.EventDate == date);
        shell.Search.Open();
        shell.Search.Type("отсчёт");
        Assert.Equal("Экзамен", shell.Search.Titles[0]); // Enter уберёт его
        shell.Search.ActKey(0x0D);
        stage.Pump(() => shell.Host.Settings.Shell.Lively.EventName.Length == 0);

        var window = new App.Settings.SettingsWindow(shell, () => { });
        window.OpenSection(5);
        window.EventField!.Text = "отпуск завтра";
        window.SaveEvent();
        stage.Pump(() => shell.Host.Settings.Shell.Lively.EventName == "Отпуск" && shell.Host.Settings.Shell.Lively.EventDate == date);
        window.Close();
    });
}

public sealed class AppDocumentTests
{
    [Fact]
    public void Недавние_файлы_программ_читаются()
    {
        var apps = AppCatalog.Load();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var found = apps.Select(app => (app, Files: AppDocuments.Read(app.Id, 8))).Where(item => item.Files.Count > 0).ToList();
        TestContext.Current.SendDiagnosticMessage($"программ {apps.Count}, со списком {found.Count}, {clock.ElapsedMilliseconds} мс");
        if (Environment.GetEnvironmentVariable("LIQUIDSHELL_PROBE") is { Length: > 0 } path)
        {
            File.WriteAllLines(path, [$"программ {apps.Count}, со списком {found.Count}, {clock.ElapsedMilliseconds} мс", .. found.Select(item => $"{item.app.Id}: {item.Files.Count} {string.Join(',', item.Files.Select(Path.GetExtension))}")]);
        }

        Assert.All(found, item => Assert.All(item.Files, file => Assert.True(Path.IsPathRooted(file), file)));
        Assert.Empty(AppDocuments.Read("нет.такой.программы", 8));
    }
}

public sealed partial class ShellTests
{
    [Theory]
    [InlineData(DockSide.Bottom, AppearanceMode.Light)]
    [InlineData(DockSide.Left, AppearanceMode.Dark)]
    [InlineData(DockSide.Right, AppearanceMode.Light)]
    public void Dock_стоит_у_любого_края_и_держит_свёрнутые_окна(DockSide side, AppearanceMode mode) => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings
        {
            Appearance = mode, Shell = new ShellSettings { Look = new LookSettings { DockSide = side }, DockFolders = [_folder] },
        });
        var shell = stage.Shell;
        shell.Dock.Open();
        stage.Snapshot($"dock-{side}-0", shell.Dock);
        RunningApp[] sample =
        [
            new(new InstalledApp("письма", "Письма", null), [new(41, "Входящие", false, 77), new(42, "Черновик письма бабушке", true, 77)]),
            new(new InstalledApp("текст", "Тексты", null), [new(43, "Отчёт", true, 78)]),
        ];
        var picture = Dock.Shrink(1600, 900, TestPicture(1600, 900), 320);
        Show(1);
        Move("окно:42");
        Show(2);
        shell.Apps.SetSample(sample);
        shell.Dock.SetPicture(42, picture);

        var area = shell.Dock.Area;
        var (width, height) = (shell.Host.ScreenWidth, shell.Host.ScreenHeight);
        Assert.True(side switch
        {
            DockSide.Left => area.X < 20 && area.Height > area.Width,
            DockSide.Right => area.Right > width - 20 && area.Height > area.Width,
            _ => area.Bottom > height - 20 && area.Width > area.Height,
        });

        // Окно втягивается к своей картинке, а новое — к месту перед корзиной
        var screen = shell.Host.Screen;
        var spot = shell.Dock.SpotOf(42);
        var next = shell.Dock.SpotOf(41, minimizes: true);
        Assert.Equal(side, spot.Side);
        Assert.True(next.From > spot.From);
        Assert.True(side switch
        {
            DockSide.Left => spot.Depth < screen.Left + 100, DockSide.Right => spot.Depth > screen.Right - 100, _ => spot.Depth > screen.Bottom - 100,
        });

        // Меню стоит рядом с панелью и целиком на экране
        var place = PlaceOf(shell.Dock, "окно:42");
        shell.Dock.Act(new PointerEvent(PointerAction.SecondaryUp, place.X, place.Y, 0));
        var menu = shell.Popups.Panels[^1].Area;
        Assert.True(menu.X >= 0 && menu.Y >= 0 && menu.Right <= width && menu.Bottom <= height);
        Assert.True(side switch { DockSide.Left => menu.X >= area.Right, DockSide.Right => menu.Right <= area.X, _ => menu.Bottom <= area.Y });
        stage.Snapshot($"dock-{side}-3-меню", shell.TopBar, shell.Dock, shell.Popups.Panels[^1]);
        shell.Popups.CloseAll();

        shell.Update(settings => settings with { Shell = settings.Shell with { Look = settings.Shell.Look with { DockWindows = false } } });
        stage.Pump(() => shell.Dock.PointOf("окно:42") is null || !Redraw());

        bool Redraw()
        {
            stage.Snapshot($"dock-{side}-4-без-окон", shell.Dock);
            return shell.Dock.PointOf("окно:42") is not null;
        }

        // Настоящий список программ приходит из фона когда угодно и заменяет подставленный: тогда повторяем
        void Show(int number)
        {
            for (var i = 0; i < 20; i++)
            {
                shell.Apps.SetSample(sample);
                shell.Dock.SetPicture(42, picture);
                stage.Snapshot($"dock-{side}-{number}", shell.TopBar, shell.Dock);
                if (shell.Dock.PointOf("окно:42") is not null)
                {
                    return;
                }
            }
        }

        void Move(string key)
        {
            var (x, y) = PlaceOf(shell.Dock, key);
            shell.Dock.Act(new PointerEvent(PointerAction.Move, x, y, 0));
            for (var i = 0; i < 40; i++)
            {
                shell.Dock.Animate(0.03);
            }
        }
    });

    private static byte[] TestPicture(int width, int height)
    {
        var data = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            var (x, y) = (i % width, i / width);
            var isText = y > 120 && y % 60 < 18 && x > 80 && x < 900 + (y * 7 % 500);
            (data[i * 4], data[(i * 4) + 1], data[(i * 4) + 2], data[(i * 4) + 3]) = y < 70 ? ((byte)230, (byte)120, (byte)60, (byte)255) : isText ? ((byte)120, (byte)120, (byte)120, (byte)255) : ((byte)250, (byte)250, (byte)250, (byte)255);
        }

        return data;
    }
}

public sealed class ControlTileTests
{
    [Fact]
    public void Порядок_плиток_читается_и_дополняется()
    {
        var all = ControlTiles.Parse("");
        Assert.Equal(Enum.GetValues<ControlTile>(), all.Select(item => item.Tile));
        Assert.All(all, item => Assert.True(item.Shown));

        var tiles = ControlTiles.Parse("Sound, -Theme,Чепуха,Sound,-More,42");
        Assert.Equal([ControlTile.Sound, ControlTile.Theme, ControlTile.More], tiles.Take(3).Select(item => item.Tile));
        Assert.False(tiles[1].Shown);
        Assert.True(tiles[2].Shown); // без «Ещё» перестановку не открыть
        Assert.Equal(all.Count, tiles.Count);
        Assert.Equal(tiles, ControlTiles.Parse(ControlTiles.Format(tiles)));
    }

    [Theory]
    [InlineData(ControlTile.Network, ControlTile.Theme, "Bluetooth,Theme,Network,Quiet")]
    [InlineData(ControlTile.Quiet, ControlTile.Network, "Quiet,Network,Bluetooth,Theme")]
    public void Плитка_встаёт_на_место_другой(ControlTile tile, ControlTile place, string expected) =>
        Assert.StartsWith(expected, ControlTiles.Format(ControlTiles.Move(ControlTiles.Parse(""), tile, place)), StringComparison.Ordinal);
}

public sealed partial class ShellTests
{
    [Theory]
    [InlineData(AppearanceMode.Light)]
    [InlineData(AppearanceMode.Dark)]
    public void Плитки_Пункта_управления_можно_убрать_и_переставить(AppearanceMode mode) => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings { Appearance = mode });
        var center = stage.Shell.ControlCenter;
        center.Open();
        center.SetSample(
            new RadioStatus(true, true), new RadioStatus(true, false), new MediaState("Песня", "Исполнитель", true),
            new LoadState(0.34f, 0.58f, 18.4, 31.8), 0.7f, [new("1", "Динамики", true)], []);
        stage.Snapshot($"плитки-{mode}-1", stage.Shell.TopBar, stage.Shell.Dock, center);
        center.Edit();
        Show(2);
        Assert.Contains(ControlTile.Load, center.VisibleTiles);
        Click(center, $"убрать {ControlTile.Load}");
        Click(center, $"убрать {ControlTile.Theme}");
        Show(3);
        Assert.DoesNotContain(ControlTile.Load, center.VisibleTiles);
        Click(center, $"вернуть {ControlTile.Theme}");
        Show(3);

        // Звук переезжает наверх: взяли за край плитки и отпустили над сетью
        var (fromX, fromY) = PlaceOf(center, ControlTile.Sound);
        var (toX, toY) = PlaceOf(center, ControlTile.Network);
        center.Act(new PointerEvent(PointerAction.Move, fromX, fromY, 0));
        center.Act(new PointerEvent(PointerAction.Down, fromX, fromY, 0));
        center.Act(new PointerEvent(PointerAction.Move, (fromX + toX) / 2, (fromY + toY) / 2, 0));
        Show(4);
        center.Act(new PointerEvent(PointerAction.Move, toX, toY, 0));
        center.Act(new PointerEvent(PointerAction.Move, toX + 1, toY, 0));
        center.Act(new PointerEvent(PointerAction.Up, toX + 1, toY, 0));
        Show(5);
        Assert.Equal(ControlTile.Sound, center.VisibleTiles[0]);
        Click(center, "готово");
        Assert.False(center.IsEditing);
        stage.Snapshot($"плитки-{mode}-6", stage.Shell.TopBar, stage.Shell.Dock, center);
        stage.Pump(() => stage.Shell.Host.Settings.Shell.Look.ControlTiles.StartsWith("Sound,", StringComparison.Ordinal));
        Assert.Contains("-Load", stage.Shell.Host.Settings.Shell.Look.ControlTiles, StringComparison.Ordinal);

        void Show(int number)
        {
            for (var i = 0; i < 60; i++)
            {
                center.Animate(0.02);
            }

            stage.Snapshot($"плитки-{mode}-{number}", stage.Shell.TopBar, stage.Shell.Dock, center);
        }
    });
}

public sealed partial class ShellTests
{
    [Theory]
    [InlineData(IconStyle.Color, AppearanceMode.Light)]
    [InlineData(IconStyle.Color, AppearanceMode.Dark)]
    [InlineData(IconStyle.Dark, AppearanceMode.Dark)]
    [InlineData(IconStyle.Clear, AppearanceMode.Light)]
    [InlineData(IconStyle.Clear, AppearanceMode.Dark)]
    [InlineData(IconStyle.Tinted, AppearanceMode.Dark)]
    public void Значки_одного_стиля(IconStyle style, AppearanceMode mode) => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings
        {
            Appearance = mode,
            Shell = new ShellSettings { DockIconSize = 64, Look = new LookSettings { IconStyle = style }, DockFolders = [_folder, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)] },
        });
        var shell = stage.Shell;
        shell.Dock.Open();
        stage.Snapshot($"значки-{style}-{mode}-0", shell.Dock);
        string[] apps =
        [
            "Microsoft.Windows.Explorer", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App", "Microsoft.WindowsAlarms_8wekyb3d8bbwe!App",
            "Microsoft.BingWeather_8wekyb3d8bbwe!App", "Microsoft.Paint_8wekyb3d8bbwe!App", "Microsoft.Windows.Photos_8wekyb3d8bbwe!App", "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App",
            "Microsoft.WindowsCamera_8wekyb3d8bbwe!App", "Microsoft.ScreenSketch_8wekyb3d8bbwe!App", "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "Microsoft.WindowsStore_8wekyb3d8bbwe!App",
            "Microsoft.MicrosoftStickyNotes_8wekyb3d8bbwe!App", "Microsoft.WindowsSoundRecorder_8wekyb3d8bbwe!App", "Microsoft.SecHealthUI_8wekyb3d8bbwe!SecHealthUI", "Microsoft.Windows.ControlPanel",
        ];
        Assert.All(apps, id => Assert.True(IconArt.Has(new InstalledApp(id, id, null))));
        Assert.False(IconArt.Has(new InstalledApp(@"C:\Игры\cmd.exe", "Чужая программа", @"C:\Игры\cmd.exe")));
        shell.Apps.SetSample([.. apps.Select((id, i) => new RunningApp(new InstalledApp(id, id, null), [new(100 + i, id, false, 5)]))]);
        stage.Snapshot($"значки-{style}-{mode}", shell.TopBar, shell.Dock);
        shell.Launchpad.Open();
        stage.Snapshot($"значки-{style}-{mode}-launchpad", shell.TopBar, shell.Dock, shell.Launchpad);
    });
}

public sealed partial class ShellTests
{
    [Theory]
    [InlineData(AppearanceMode.Light)]
    [InlineData(AppearanceMode.Dark)]
    public void Заставка_ждёт_простоя_и_уходит_от_движения(AppearanceMode mode) => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings { Appearance = mode, Shell = new ShellSettings { Lively = new LivelySettings { ClockScreenMinutes = 5 } } });
        var screen = stage.Shell.ClockScreen;
        var (idle, input, video) = (TimeSpan.FromMinutes(4), 100u, true);
        screen.Clock = () => new DateTime(2026, 12, 30, 9, 41, 0);
        screen.Idle = () => idle;
        screen.LastInput = () => input;
        screen.IsDisplayNeeded = () => video;
        screen.CheckIdle();
        Assert.False(screen.IsOpen);
        stage.Shell.Island.Show(new IslandNote("проба", Glyphs.Check, "Проба", 60));
        Assert.True(stage.Shell.Island.IsOpen);

        idle = TimeSpan.FromMinutes(6);
        screen.CheckIdle();
        Assert.False(screen.IsOpen); // идёт видео

        video = false;
        screen.CheckIdle();
        Assert.True(screen.IsOpen);
        Assert.False(stage.Shell.Island.IsOpen); // остров не остаётся поверх часов
        stage.Snapshot($"заставка-{mode}", stage.Shell.TopBar, stage.Shell.Dock, screen);

        input++;
        screen.Watch();
        Assert.False(screen.IsOpen); // появилась сама: уходит от первого же движения

        screen.Open();
        input++; // мышь ещё движется после щелчка по меню
        screen.Watch();
        Assert.True(screen.IsOpen);
        Thread.Sleep(750);
        screen.Watch();
        screen.Watch();
        Assert.True(screen.IsOpen);
        input++;
        screen.Watch();
        Assert.False(screen.IsOpen);
        stage.Pump(() => stage.Shell.Island.IsOpen);
    });
}

public sealed partial class ShellTests
{
    [Fact]
    public void Шрифт_переключается_и_цифры_часов_не_прыгают() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var canvas = stage.Shell.Host.Canvas;
        var inter = canvas.Measure("Пункт управления", 40f);
        Assert.Equal(canvas.Measure("11:11", 40f), canvas.Measure("20:48", 40f), 0.01);
        Assert.True(canvas.Measure("Пункт управления", 40f, Vortice.DirectWrite.FontWeight.Bold) > inter); // толщины настоящие
        Assert.True(canvas.UseFont(PanelFont.Windows));
        var windows = canvas.Measure("Пункт управления", 40f);
        Assert.NotEqual(inter, windows);
        Assert.True(canvas.UseFont(PanelFont.Inter));
        Assert.Equal(inter, canvas.Measure("Пункт управления", 40f));
        Assert.InRange(inter / windows, 0.9f, 1.12f); // надписи не должны перестать помещаться
    });
}
