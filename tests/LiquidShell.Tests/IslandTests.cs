using System.IO;
using LiquidShell.App.Shell;
using LiquidShell.Core.Imaging;
using LiquidShell.Core.Media;
using LiquidShell.Core.Search;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Devices;
using LiquidShell.Native.Shell;
using Xunit;

namespace LiquidShell.Tests;

/// <summary>Остров, тексты песен, погода, цифры на значках и пипетка.</summary>
public sealed partial class ShellTests
{
    private const string Song = "[00:10.00]Первая строка песни\n[00:20.00]Вторая строка, она немного длиннее\n[00:30.00]\n[00:40.00]Последняя строка";

    private static MediaTrack Track(double position = 21, bool playing = true) =>
        new("Название песни", "Исполнитель", playing, TimeSpan.FromSeconds(position), TimeSpan.FromSeconds(215), DateTimeOffset.Now, true) { Source = "Player.exe" };

    [Theory]
    [InlineData(AppearanceMode.Light, false)]
    [InlineData(AppearanceMode.Dark, false)]
    [InlineData(AppearanceMode.Light, true)]
    public void Остров_рисуется_во_всех_видах(AppearanceMode mode, bool black) => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings { Appearance = mode, Shell = new ShellSettings { Island = new IslandSettings { Black = black } } });
        var shell = stage.Shell;
        var island = shell.Island;
        var name = $"остров-{mode}{(black ? "-чёрный" : "")}";
        shell.TopBar.Tick();
        shell.TopBar.Open();
        Assert.False(island.IsOpen); // ничего не происходит — строка меню чистая

        var cover = new Pixels(64, 64, [.. Enumerable.Range(0, 64 * 64).SelectMany(i => (byte[])[(byte)(i % 64 * 4), 90, 220, 255])]);
        shell.Media.SetSample(Track(), cover);
        shell.Lyrics.SetSample(Song);
        Assert.True(island.IsOpen);
        Show("1-музыка");
        shell.Timers.Start(TimeSpan.FromMinutes(10));
        Show("2-музыка-таймер");
        island.SetListeners([new CapabilityUser(false, @"C:\Program Files\Chat\Chat.exe", null)], muted: false);
        Show("3-и-микрофон");
        island.Expand(true);
        Show("4-раскрыт");

        var files = Enumerable.Range(1, 7).Select(i => Path.Combine(_folder, $"Файл {i}.txt")).ToList();
        files.ForEach(path => File.WriteAllText(path, "текст"));
        shell.Media.SetSample(null, null);
        island.Put(files);
        island.SetDownloads([new Download(@"C:\Загрузки\Фильм.mkv", "Фильм.mkv", 734_003_200, false)]);
        shell.Timers.StartWatch();
        Show("5-без-музыки");
        island.Expand(false);
        Show("6-кратко");

        shell.Sources.ShowLayout(0x0419);
        Assert.Equal("раскладка", island.NoteKey);
        Show("7-раскладка");
        island.Show(new IslandNote("буфер", Glyphs.Check, "Скопировано"));
        Show("8-скопировано");
        shell.Sources.Finish(new Download(@"C:\Загрузки\Отчёт.pdf", "Отчёт.pdf", 1000, true));
        Show("9-загружено");
        island.ShowVolume();
        Show("10-громкость");
        island.Expand(true);
        Show("11-ползунки");
        island.Expand(false);
        island.Offer();
        Show("12-приём-файла");

        void Show(string state)
        {
            island.Settle();
            stage.Snapshot($"{name}-{state}", shell.TopBar, island);
        }
    });

    [Fact]
    public void Остров_возвращается_к_делу_и_пропадает_без_дел() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var (shell, island) = (stage.Shell, stage.Shell.Island);
        island.Show(new IslandNote("проба", "", "Проба", 0.05));
        Assert.Equal("проба", island.NoteKey);
        Thread.Sleep(80);
        island.Refresh();
        Assert.False(island.IsOpen);

        shell.Timers.Start(TimeSpan.FromMinutes(5));
        Assert.True(island.IsOpen);
        island.Show(new IslandNote("проба", "", "Проба", 0.05));
        Thread.Sleep(80);
        island.Refresh();
        Assert.True(island.IsOpen);
        Assert.Null(island.NoteKey);

        shell.Update(settings => settings with { Shell = settings.Shell with { Island = new IslandSettings { Timer = false } } });
        stage.Pump(() => !island.IsOpen);
        Assert.False(island.TakesTimer); // таймер вернулся в строку меню
        stage.Snapshot("остров-таймер-в-строке", shell.TopBar);
        Assert.NotNull(shell.TopBar.PointOf("таймер"));
        shell.Update(settings => settings with { Shell = settings.Shell with { Island = new IslandSettings { Enabled = false } } });
        stage.Pump(() => !shell.Host.Settings.Shell.Island.Enabled);
        island.Show(new IslandNote("проба", "", "Проба"));
        Assert.False(island.IsOpen);
    });

    [Fact]
    public void Кнопки_острова_управляют_таймером_и_полкой() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var (shell, island) = (stage.Shell, stage.Shell.Island);
        shell.Timers.Start(TimeSpan.FromMinutes(10));
        shell.Timers.StartWatch();
        var id = shell.Timers.Items[0].Id;
        var file = Path.Combine(_folder, "файл.txt");
        File.WriteAllText(file, "текст");
        island.Put([file, file.ToUpperInvariant()]); // один и тот же файл дважды не кладётся
        Assert.Single(island.Files);
        Draw();

        Click(island, ((object)id, "минута"));
        Assert.InRange(shell.Timers.Items[0].Left.TotalMinutes, 10.9, 11.01);
        Click(island, ((object)id, "пауза"));
        var left = shell.Timers.Items[0].Left;
        Thread.Sleep(1100);
        Assert.Equal(left, shell.Timers.Items[0].Left);
        Assert.NotNull(shell.Timers.Items[0].Paused);
        Click(island, ((object)id, "пауза"));
        Assert.Null(shell.Timers.Items[0].Paused);
        Assert.InRange((left - shell.Timers.Items[0].Left).TotalSeconds, 0, 1);
        Draw();
        Click(island, ((object)id, "стоп"));
        Assert.Empty(shell.Timers.Items);
        Draw();
        Click(island, ((object)"секундомер", "пауза"));
        var elapsed = shell.Timers.Watch!.Elapsed;
        Assert.True(elapsed.TotalSeconds >= 1);
        Thread.Sleep(50);
        Assert.Equal(elapsed, shell.Timers.Watch!.Elapsed);
        Click(island, ((object)"секундомер", "стоп"));
        Assert.Null(shell.Timers.Watch);
        Draw();
        Click(island, "очистить");
        Assert.Empty(island.Files);
        Assert.True(File.Exists(file)); // с полки убрали, сам файл цел
        Assert.False(island.IsOpen);

        void Draw()
        {
            island.Expand(true);
            island.Settle();
            stage.Snapshot("остров-кнопки", island);
        }
    });

    [Theory]
    [InlineData(1, "1 файл")]
    [InlineData(3, "3 файла")]
    [InlineData(5, "5 файлов")]
    [InlineData(12, "12 файлов")]
    [InlineData(21, "21 файл")]
    public void Число_файлов_склоняется(int count, string text) => Assert.Equal(text, Island.FilesText(count));

    [Fact]
    public void Устройства_сообщают_о_подключении_и_низком_заряде() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var (sources, island) = (stage.Shell.Sources, stage.Shell.Island);
        WirelessDevice Buds(int battery) => new("1", "Наушники", WirelessKind.Headphones, battery, false);
        var keyboard = new WirelessDevice("2", "Клавиатура", WirelessKind.Keyboard, 90, false);

        sources.Compare([Buds(80)]);
        Assert.Null(island.NoteKey); // уже было подключено при запуске
        sources.Compare([Buds(80), keyboard]);
        Assert.Null(island.NoteKey);
        sources.Compare([keyboard]);
        Assert.Equal("устройство", island.NoteKey);
        sources.Compare([keyboard, Buds(18)]);
        Assert.Equal("заряд", island.NoteKey);
        island.Show(new IslandNote("другое", "", "Другое", 30));
        sources.Compare([keyboard, Buds(17)]);
        Assert.Equal("другое", island.NoteKey); // второй раз о том же не напоминаем
        sources.Compare([keyboard, Buds(60)]);
        sources.Compare([keyboard, Buds(19)]);
        Assert.Equal("заряд", island.NoteKey);
    });

    [Fact]
    public void Тексты_песен_ищутся_один_раз_и_хранятся_на_диске()
    {
        var folder = Path.Combine(_folder, "тексты");
        var asked = new List<string>();
        var exact = new LyricsStore(folder, address =>
        {
            asked.Add(address);
            return """{"duration":215,"syncedLyrics":"[00:01.00]Да","plainLyrics":"Да"}""";
        });
        Assert.Equal("[00:01.00]Да", exact.Find("Имя & знак", "Кто", "Альбом", 215));
        Assert.Contains("track_name=%D0%98%D0%BC%D1%8F%20%26%20", Assert.Single(asked));
        Assert.Contains("duration=215", asked[0]);
        Assert.Equal("[00:01.00]Да", exact.Find("Имя & знак", "Кто", "Другой альбом", 215));
        Assert.Single(asked);

        // Точного совпадения нет: из найденных годится то, что совпало по длине
        var search = new LyricsStore(folder, address => address.Contains("/get?", StringComparison.Ordinal) ? null
            : """[{"duration":300,"syncedLyrics":"[00:01.00]Не то"},{"duration":217.4,"syncedLyrics":null},{"duration":213.2,"syncedLyrics":"[00:02.00]То"}]""");
        Assert.Equal("[00:02.00]То", search.Find("Вторая", "Кто", "", 215));

        var count = 0;
        var nothing = new LyricsStore(folder, _ =>
        {
            count++;
            return null;
        });
        Assert.Null(nothing.Find("Третья", "Кто", "", 100));
        Assert.Null(nothing.Find("Третья", "Кто", "", 100));
        Assert.Equal(2, count); // «нет такого текста» тоже запоминается

        var offline = new LyricsStore(folder, _ => throw new System.Net.Http.HttpRequestException("нет сети"));
        Assert.Null(offline.Find("Четвёртая", "Кто", "", 100));
        Assert.Equal("[00:01.00]Да", offline.Find("Имя & знак", "Кто", "", 215)); // найденное работает без сети
        Assert.Equal("[00:01.00]Да", exact.Find("Четвёртая", "Кто", "", 100)); // а неудача без сети не запоминается
    }

    [Fact]
    public void Текст_находится_у_песни_другой_длины_и_с_приписками()
    {
        var folder = Path.Combine(_folder, "тексты-2");
        // Spotify называет 109 секунд, а на сайте 115; из нескольких берётся ближайшая
        var longer = new LyricsStore(folder, address => address.Contains("/get?", StringComparison.Ordinal) ? null
            : """[{"duration":101,"syncedLyrics":"[00:01.00]Дальше"},{"duration":115,"syncedLyrics":"[00:02.00]Она"},{"duration":142,"syncedLyrics":"[00:03.00]Акустика"}]""");
        Assert.Equal("[00:02.00]Она", longer.Find("NIGHTLIFE", "Дора", "", 109));
        Assert.Null(longer.Find("NIGHTLIFE", "Дора", "", 125));

        var asked = new List<string>();
        var tail = new LyricsStore(folder, address =>
        {
            asked.Add(Uri.UnescapeDataString(address));
            return address.Contains("/get?", StringComparison.Ordinal) ? null
                : asked[^1].Contains("track_name=Папик&artist_name=Дора", StringComparison.Ordinal) && !asked[^1].Contains("Yanix", StringComparison.Ordinal)
                    ? """[{"duration":171,"syncedLyrics":"[00:02.00]Он"}]""" : "[]";
        });
        Assert.Equal("[00:02.00]Он", tail.Find("Папик (feat. Yanix)", "Дора, Yanix", "", 166));
        Assert.Equal(3, asked.Count);

        // Пустой файл остался от прежней версии, которая искала хуже: спрашиваем заново
        var known = Directory.GetFiles(folder).ToHashSet();
        new LyricsStore(folder, _ => null).Find("Старая", "Кто", "", 100);
        File.WriteAllText(Directory.GetFiles(folder).Single(path => !known.Contains(path)), "");
        Assert.Equal("[00:02.00]Она", longer.Find("Старая", "Кто", "", 110));
    }

    [Theory]
    [InlineData("я не могу тебя найти (OST “Майор Гром: Игра”)", "я не могу тебя найти")]
    [InlineData("Song - Remastered 2011", "Song")]
    [InlineData("Song - 2011 Remaster", "Song")]
    [InlineData("Song (feat. Someone) [Radio Edit]", "Song")]
    [InlineData("Песня (Часть 2)", "Песня (Часть 2)")]
    [InlineData("Up - Down", "Up - Down")]
    [InlineData("(feat.)", "(feat.)")]
    public void Приписки_к_названию_песни_убираются(string title, string plain) => Assert.Equal(plain, SongName.Plain(title));

    [Theory]
    [InlineData("Дора, Yanix", "Дора")]
    [InlineData("Artist feat. Other", "Artist")]
    [InlineData("кис-кис", "кис-кис")]
    [InlineData("Simon & Garfunkel", "Simon & Garfunkel")]
    public void Из_исполнителей_берётся_первый(string artist, string first) => Assert.Equal(first, SongName.FirstArtist(artist));

    [Fact]
    public void Песня_Spotify_сверяется_с_заголовком_окна()
    {
        var spotify = new SpotifyTitle();
        Assert.Equal(("лбтд", "кис-кис", false), spotify.Check("лбтд", "кис-кис", "кис-кис - лбтд"));
        Assert.Equal(("NIGHTLIFE", "Дора", true), spotify.Check("лбтд", "кис-кис", "Дора - NIGHTLIFE")); // Windows отстала
        Assert.Equal(("NIGHTLIFE", "Дора", true), spotify.Check("лбтд", "кис-кис", "Spotify Premium")); // пауза
        Assert.Equal(("NIGHTLIFE", "Дора", false), spotify.Check("NIGHTLIFE", "Дора", "Дора - NIGHTLIFE"));
        Assert.Equal(("лбтд", "кис-кис", false), spotify.Check("лбтд", "кис-кис", "Spotify Premium")); // старая ошибка забыта
        Assert.Equal(("Папик", "Дора", false), spotify.Check("Папик", "Дора", "Дора, Yanix - Папик")); // исполнители записаны полнее
        Assert.Equal(("Up - Down", "Кто", false), spotify.Check("Up - Down", "Кто", "Кто - Up - Down"));
        Assert.Equal(("лбтд", "кис-кис", false), spotify.Check("лбтд", "кис-кис", null)); // окна нет
    }

    [Fact]
    public void Spotify_играет_если_песня_стоит_в_заголовке()
    {
        var spotify = new SpotifyTitle();
        var now = new DateTime(2027, 1, 1, 15, 40, 0);
        Assert.True(spotify.IsPlaying(true, "Spotify Premium", now));
        Assert.False(spotify.IsPlaying(false, "Дора - Засыпать", now)); // сразу после паузы заголовок мог отстать
        Assert.False(spotify.IsPlaying(false, "Дора - Засыпать", now.AddSeconds(1)));
        Assert.True(spotify.IsPlaying(false, "Дора - Засыпать", now.AddSeconds(2.5)));
        Assert.False(spotify.IsPlaying(false, "Spotify Premium", now.AddSeconds(3)));
        Assert.False(spotify.IsPlaying(false, "Дора - Засыпать", now.AddSeconds(4))); // отсчёт начался заново
        Assert.False(spotify.IsPlaying(false, null, now.AddSeconds(9)));
    }

    [Fact]
    public void Показывается_тот_проигрыватель_который_звучит()
    {
        PlayerState music = new("Spotify.exe", true), silent = new("Spotify.exe", false), voice = new("Telegram", true), old = new("Telegram", false);
        Assert.Equal(0, PlayerState.Choose([music, old], "Telegram", "Telegram")); // голосовое кончилось, а главным остался мессенджер
        Assert.Equal(1, PlayerState.Choose([silent, voice], "Telegram", "Spotify.exe"));
        Assert.Equal(0, PlayerState.Choose([silent, old], "Telegram", "Spotify.exe")); // все молчат: остаётся прежний
        Assert.Equal(1, PlayerState.Choose([silent, old], "Telegram", null));
        Assert.Equal(1, PlayerState.Choose([music, voice], "Telegram", "Spotify.exe"));
        Assert.Equal(-1, PlayerState.Choose([], "Telegram", null));
    }

    [Fact]
    public void Длинная_строка_песни_делится_на_ровные_ряды()
    {
        static float Measure(string text) => text.Length;
        Assert.Equal(["Короткая"], LineBreaker.Split("Короткая", 20, 3, Measure));
        Assert.Equal([""], LineBreaker.Split("", 20, 3, Measure));
        Assert.Equal(["Даже когда я просила", "тебя, я просила остаться"], LineBreaker.Split("Даже когда я просила тебя, я просила остаться", 42, 3, Measure));
        var rows = LineBreaker.Split("раз два три четыре пять шесть семь восемь девять десять", 12, 3, Measure);
        Assert.Equal(3, rows.Count);
        Assert.Equal("раз два три четыре пять шесть семь восемь девять десять", string.Join(" ", rows));
        Assert.Equal(["ОченьДлинноеСловоБезПробелов"], LineBreaker.Split("ОченьДлинноеСловоБезПробелов", 10, 3, Measure));
    }

    [Fact]
    public void Длинные_строки_песни_видно_целиком() => RunSta(() =>
    {
        const string song = "[00:10.00]Спасибо, что был всегда рядом\n[00:20.00]Даже когда я просила тебя, я просила оставить меня\n[00:30.00]Спасибо, что был всегда рядом\n"
            + "[00:40.00]Эта строка ещё длиннее: в ней столько слов, что двух рядов ей не хватает и приходится занимать все три сразу\n[00:50.00]Конец";
        using var stage = new Stage(this, new AppSettings { Appearance = AppearanceMode.Dark });
        var shell = stage.Shell;
        foreach (var (second, name) in (ReadOnlySpan<(double, string)>)[(11, "короткая"), (21, "длинная"), (31, "после-длинной"), (41, "три-ряда"), (51, "конец")])
        {
            shell.Media.SetSample(Track(second), null);
            shell.Lyrics.SetSample(song);
            shell.Island.Expand(true);
            shell.Island.Settle();
            Assert.True(shell.Island.IsOpen);
            stage.Snapshot($"строки-песни-{name}", shell.Island);
        }
    });

    /// <summary>Источник песен, который отвечает тем, что ему велели.</summary>
    private sealed class FakePlayer : IMediaSource
    {
        public volatile MediaTrack? Now;
        public int Covers;

        public MediaTrack? Read() => Now;

        public IconImage? ReadCover(int size)
        {
            Interlocked.Increment(ref Covers);
            return new IconImage(1, 1, [1, 2, 3, 255]);
        }

        public void TogglePlay() { }

        public void Next() { }

        public void Previous() { }

        public void Seek(TimeSpan position) { }

        public void Dispose() { }
    }

    [Fact]
    public void Пока_Windows_отстаёт_чужой_обложки_у_песни_нет() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var player = new FakePlayer { Now = Track() with { Title = "Первая" } };
        Action? tell = null;
        using var media = new MediaModel(stage.Shell.Host) { Connect = changed => { tell = changed; return player; } };
        media.Enable(true);
        Wait(() => media is { Track.Title: "Первая", Cover: not null });

        player.Now = Track() with { Title = "Вторая", IsFixed = true };
        tell!();
        Wait(() => media is { Track.Title: "Вторая", Cover: null });
        Assert.Equal(1, player.Covers);

        player.Now = Track() with { Title = "Вторая" }; // событие не пришло: программа переспрашивает сама
        Wait(() => media is { Track.IsFixed: false, Cover: not null });
        Assert.Equal(2, player.Covers);

        void Wait(Func<bool> ready) => stage.Pump(() =>
        {
            stage.Shell.Host.RunTimers();
            return ready();
        });
    });

    [Fact]
    public void Песня_появляется_и_без_события_от_Windows() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var player = new FakePlayer { Now = Track(playing: false) };
        using var media = new MediaModel(stage.Shell.Host) { Connect = _ => player };
        media.Enable(true);
        Wait(() => media.Track is not null);
        Assert.False(media.IsVisible); // программу только что запустили, а музыка стоит

        player.Now = Track();
        Wait(() => media.IsVisible);

        void Wait(Func<bool> ready) => stage.Pump(() =>
        {
            stage.Shell.Host.RunTimers();
            return ready();
        });
    });

    [Fact]
    public void Если_связь_пропала_текст_спрашивают_ещё_раз() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var asked = 0;
        stage.Shell.Lyrics.RetryAfter = 0.3;
        stage.Shell.Lyrics.Store = new LyricsStore(Path.Combine(_folder, "связь"), _ => Interlocked.Increment(ref asked) == 1
            ? throw new System.Net.Http.HttpRequestException("нет сети") : """{"syncedLyrics":"[00:01.00]Да"}""");
        stage.Shell.Media.SetSample(Track(), null);
        stage.Pump(() =>
        {
            stage.Shell.Host.RunTimers();
            return stage.Shell.Lyrics.Lines.Count == 1;
        });
        Assert.Equal(2, asked);
    });

    [Fact]
    public void Видео_из_браузера_в_поиск_текста_не_уходит() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var shell = stage.Shell;
        var asked = 0;
        shell.Lyrics.Store = new LyricsStore(Path.Combine(_folder, "браузер"), _ =>
        {
            Interlocked.Increment(ref asked);
            return """{"syncedLyrics":"[00:01.00]Да"}""";
        });
        foreach (var source in (string[])["Chrome", "MSEdge", "308046B0AF4A39CB", "Yandex.Browser"])
        {
            shell.Media.SetSample(Track() with { Source = source, Title = source }, null);
            Wait(1000);
        }

        Assert.Equal(0, asked);
        shell.Media.SetSample(Track(), null);
        stage.Pump(() =>
        {
            shell.Host.RunTimers();
            return shell.Lyrics.Lines.Count == 1;
        });
        Assert.Equal(1, asked);

        void Wait(int milliseconds)
        {
            var passed = System.Diagnostics.Stopwatch.StartNew();
            stage.Pump(() =>
            {
                shell.Host.RunTimers();
                return passed.ElapsedMilliseconds > milliseconds;
            });
        }
    });

    [Fact]
    public void Метки_времени_в_тексте_песни_читаются()
    {
        var lines = Lyrics.Parse("[ar:Кто]\r\n[00:12.50]Вторая\r\n[00:01.5][01:00.00] Припев\r\nбез метки\r\n[00:20]");
        Assert.Equal(["Припев", "Вторая", "", "Припев"], lines.Select(line => line.Text));
        Assert.Equal(TimeSpan.FromSeconds(1.5), lines[0].Time);
        Assert.Equal(-1, Lyrics.IndexAt(lines, TimeSpan.Zero));
        Assert.Equal(1, Lyrics.IndexAt(lines, TimeSpan.FromSeconds(12.5)));
        Assert.Equal(3, Lyrics.IndexAt(lines, TimeSpan.FromHours(1)));
        Assert.Empty(Lyrics.Parse(null));
    }

    [Fact]
    public void Город_погоды_запоминается_без_кнопки() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var shell = stage.Shell;
        Assert.False(shell.WeatherNow.HasCity);
        stage.Snapshot("погода-без-города", shell.TopBar);
        Assert.NotNull(shell.TopBar.PointOf("погода")); // место, где вводят город, видно сразу

        var window = new App.Settings.SettingsWindow(shell, () => { });
        window.OpenSection(FindCity(window));
        CityBox(window)!.Text = " Казань ";
        window.OpenSection(0); // ушли в другой раздел, ничего не нажав
        stage.Pump(() => shell.Host.Settings.Shell.WeatherCity == "Казань" && shell.WeatherNow.HasCity);
        window.OpenSection(FindCity(window));
        Assert.Equal("Казань", CityBox(window)!.Text);
        window.Close();

        int FindCity(App.Settings.SettingsWindow settings)
        {
            for (var i = 0; i < 10; i++)
            {
                settings.OpenSection(i);
                if (CityBox(settings) is not null)
                {
                    return i;
                }
            }

            throw new InvalidOperationException("Поля для города нет");
        }

        System.Windows.Controls.TextBox? CityBox(App.Settings.SettingsWindow settings) => settings.CityField;
    });

    [Fact]
    public void Цифры_на_значках_пропадают_когда_программу_открыли() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var shell = stage.Shell;
        var apps = shell.Apps.Installed.Take(3).ToList();
        foreach (var app in apps)
        {
            shell.SetPinned(app.Id, pinned: true);
        }

        stage.Pump(() => shell.PinnedApps.Contains(apps[2].Id));
        var now = DateTime.Now.AddSeconds(-5);
        SystemNotification Item(uint id, InstalledApp app, DateTime time) => new(id, app.Id, app.Name, "Тема", "Текст", time);
        SystemNotification[] items =
        [
            Item(1, apps[0], now), Item(2, apps[0], now), Item(3, apps[1], now), .. Enumerable.Range(10, 120).Select(i => Item((uint)i, apps[2], now)),
        ];
        shell.Badges.Show(items);
        Assert.Equal([2, 1, 120], apps.Select(app => shell.Badges.CountOf(app.Id)));
        shell.TopBar.Open();
        shell.Dock.Open();
        stage.Snapshot("цифры-в-dock", shell.TopBar, shell.Dock);

        shell.Badges.Open(apps[0].Id);
        shell.Badges.Show([.. items, Item(200, apps[0], DateTime.Now.AddSeconds(5))]);
        Assert.Equal(1, shell.Badges.CountOf(apps[0].Id)); // считается только пришедшее после
        shell.Update(settings => settings with { Shell = settings.Shell with { DockBadges = false } });
        stage.Pump(() => shell.Badges.CountOf(apps[2].Id) == 0);
    });

    [Fact]
    public void Пипетка_и_заряд_рисуются() => RunSta(() =>
    {
        foreach (var mode in (AppearanceMode[])[AppearanceMode.Light, AppearanceMode.Dark])
        {
            using var stage = new Stage(this, new AppSettings { Appearance = mode });
            var shell = stage.Shell;
            shell.TopBar.Open();
            shell.Dock.Open();
            shell.Picker.Open();
            shell.Picker.SetSample(
                new NativePoint { X = 900, Y = 500 }, [.. Enumerable.Range(0, 169).SelectMany(i => i == 84 ? (byte[])[0x33, 0x99, 0xFF, 255] : [(byte)i, 120, 90, 255])]);
            Assert.Equal("#FF9933", shell.Picker.Code);
            shell.ControlCenter.Open();
            shell.ControlCenter.SetDevices(
            [
                new("1", "Наушники", WirelessKind.Headphones, 80, false), new("2", "Клавиатура с длинным названием", WirelessKind.Keyboard, 15, false),
                new("3", "Геймпад", WirelessKind.Gamepad, 50, true), new("4", "Без заряда", WirelessKind.Mouse, null, false),
            ]);
            stage.Snapshot($"{mode}-пипетка-заряд", shell.TopBar, shell.Dock, shell.ControlCenter, shell.Picker);
        }
    });

    [Fact]
    public void Цвет_обоев_находится_и_не_мешает_читать()
    {
        byte[] Fill(byte red, byte green, byte blue) => [.. Enumerable.Range(0, 400).SelectMany(i => i % 4 == 0 ? (byte[])[255, 255, 255, 255] : [blue, green, red, 255])];
        Assert.InRange(WallpaperColor.Find(Fill(210, 60, 40))!.Value.Hue, 0f, 0.05f);
        Assert.InRange(WallpaperColor.Find(Fill(40, 170, 70))!.Value.Hue, 0.3f, 0.42f);
        Assert.Null(WallpaperColor.Find(Fill(120, 120, 120)));
        Assert.Null(WallpaperColor.Find([]));
        for (var hue = 0f; hue < 1f; hue += 0.05f)
        {
            Assert.True(WallpaperColor.Contrast(WallpaperColor.Accent(new Hsl(hue, 1f, 0.5f))) >= 3.6f);
        }
    }

    [Fact]
    public void Полоски_различают_басы_и_верха()
    {
        const int rate = 44100;
        Assert.Equal([0f, 0f, 0f, 0f], new SoundBands(rate).Read(0.033f));
        Assert.Equal(0, Loudest(80));
        Assert.Equal(1, Loudest(400));
        Assert.Equal(2, Loudest(1500));
        Assert.Equal(3, Loudest(8000));

        // Тихая песня двигает полоски так же, как громкая, а в тишине всё опускается
        var bands = new SoundBands(rate);
        bands.Add(Tone(80, 0.02));
        Assert.True(bands.Read(0.033f)[0] > 0.5f);
        bands.AddSilence(rate);
        var last = bands.Read(0.033f);
        Assert.InRange(last[0], 0.1f, 0.95f); // не обрывается сразу
        for (var i = 0; i < 40; i++)
        {
            last = bands.Read(0.033f);
        }

        Assert.Equal([0f, 0f, 0f, 0f], last);

        static int Loudest(double frequency)
        {
            var bands = new SoundBands(rate);
            bands.Add(Tone(frequency, 0.5));
            var levels = bands.Read(0.033f);
            Assert.True(levels.Max() > 0.9f);
            Assert.Single(levels, level => level > 0.5f);
            return Array.IndexOf(levels, levels.Max());
        }

        static short[] Tone(double frequency, double volume) =>
            [.. Enumerable.Range(0, 4096).SelectMany(i => (short)(Math.Sin(Math.Tau * frequency * i / rate) * volume * 32000) is var value ? (short[])[value, value] : [])];
    }

    [Fact]
    public void Загрузка_замечается_и_завершается()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "загрузки")).FullName;
        using var started = new ManualResetEventSlim();
        using var finished = new ManualResetEventSlim();
        Download? result = null;
        using var watcher = new DownloadWatcher(folder, started.Set, done =>
        {
            result = done;
            finished.Set();
        });
        var partial = Path.Combine(folder, "Книга.pdf.crdownload");
        File.WriteAllBytes(partial, new byte[5000]);
        Assert.True(started.Wait(5000));
        var item = Assert.Single(watcher.Read(out var any));
        Assert.True(any);
        Assert.Equal(5000, item.Size);
        File.Move(partial, Path.Combine(folder, "Книга.pdf"));
        Assert.True(finished.Wait(5000));
        Assert.Equal("Книга.pdf", result!.Name);
        Assert.Empty(watcher.Read(out _));
    }

    [Theory]
    [InlineData("секундомер", true)]
    [InlineData(" Секундомер ", true)]
    [InlineData("секунда", false)]
    public void Секундомер_находится_поиском(string query, bool found) => Assert.Equal(found, TimerQuery.IsStopwatch(query));
}