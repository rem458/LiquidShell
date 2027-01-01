using System.Diagnostics;
using System.IO;
using LiquidShell.App.Shell;
using LiquidShell.Core.Desktop;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Shell;
using Xunit;

namespace LiquidShell.Tests;

/// <summary>Расстановка значков рабочего стола: расчёты без экрана.</summary>
public sealed class IconMemoryTests : IDisposable
{
    private static readonly DesktopPlace Stock = new("экран", 0, 0, 1920, 1032, 76, 103);
    private static readonly DesktopPlace WithBar = Stock with { Top = 30, Height = 1050 };
    private static readonly DesktopPlace WithDock = Stock with { Top = 30, Height = 970 };

    private readonly string _folder = Directory.CreateTempSubdirectory("liquidshell-icons-").FullName;

    private string File => Path.Combine(_folder, "icons.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static IconSpot At(string name, int column, int row, DesktopPlace place) => new(name, place.Left + 11 + (76 * column), place.Top + 2 + (103 * row));

    [Fact]
    public void Сдвиг_вместе_со_свободным_местом_не_считается_перестановкой()
    {
        var memory = new IconMemory(null);
        Assert.Empty(memory.Plan(Stock, [At("а", 0, 0, Stock)])); // ничего ещё не запомнено
        Assert.True(memory.Record(Stock, [At("а", 0, 0, Stock), At("б", 24, 9, Stock)]));
        Assert.Empty(memory.Plan(WithBar, [At("а", 0, 0, WithBar), At("б", 24, 9, WithBar)]));
        Assert.False(memory.Record(WithBar, [At("а", 0, 0, WithBar), At("б", 24, 9, WithBar)]));
    }

    [Fact]
    public void Перемешанные_значки_возвращаются_а_новый_уступает_место()
    {
        var memory = new IconMemory(null);
        memory.Record(Stock, [At("а", 0, 0, Stock), At("б", 24, 3, Stock), At("в", 5, 5, Stock)]);
        var plan = memory.Plan(WithBar, [At("а", 1, 0, WithBar), At("б", 0, 1, WithBar), At("в", 5, 5, WithBar), At("новый", 0, 0, WithBar), At("другой", 9, 9, WithBar)]);
        Assert.Equal(3, plan.Count); // «в» и «другой» никому не мешают
        Assert.Contains(At("а", 0, 0, WithBar), plan);
        Assert.Contains(At("б", 24, 3, WithBar), plan);
        Assert.Contains(plan.Single(spot => spot.Name == "новый"), new[] { At("новый", 1, 0, WithBar), At("новый", 0, 1, WithBar) });
    }

    [Fact]
    public void Значок_которому_не_хватило_места_возвращается_когда_оно_появится()
    {
        var memory = new IconMemory(null);
        memory.Record(Stock, [At("а", 3, 9, Stock), At("б", 3, 8, Stock)]);

        // Dock занял низ экрана: десятого ряда больше нет
        var moved = Assert.Single(memory.Plan(WithDock, [At("а", 3, 9, WithDock), At("б", 3, 8, WithDock)]));
        Assert.Equal("а", moved.Name);
        Assert.Contains(moved, new[] { At("а", 2, 8, WithDock), At("а", 4, 8, WithDock), At("а", 3, 7, WithDock) });
        memory.Accept(WithDock, [moved, At("б", 3, 8, WithDock)]);
        Assert.False(memory.Record(WithDock, [moved, At("б", 3, 8, WithDock)])); // это сделали мы, а не человек

        Assert.Equal(At("а", 3, 9, Stock), Assert.Single(memory.Plan(Stock, [moved with { Y = moved.Y - 30 }, At("б", 3, 8, Stock)])));

        // А если человек передвинул его сам, прежнее место забывается
        memory.Accept(WithDock, [moved, At("б", 3, 8, WithDock)]);
        Assert.True(memory.Record(WithDock, [At("а", 10, 1, WithDock), At("б", 3, 8, WithDock)]));
        Assert.Equal(At("а", 10, 1, Stock), Assert.Single(memory.Plan(Stock, [At("а", 0, 0, Stock), At("б", 3, 8, Stock)])));
    }

    [Fact]
    public void Полный_стол_помещается_без_наложений()
    {
        var all = (from column in Enumerable.Range(0, 25) from row in Enumerable.Range(0, 9) select At($"{column}-{row}", column, row, WithDock)).ToArray();
        var memory = new IconMemory(null);
        memory.Record(WithDock, all);
        Assert.Empty(memory.Plan(WithDock, all));
        var plan = memory.Plan(WithDock, [.. all.Select((spot, i) => all[(i + 7) % all.Length] with { Name = spot.Name })]);
        Assert.Equal(all.ToHashSet(), plan.ToHashSet());

        // Ещё один значок поставить некуда: он остаётся, где был, а остальные не сдвигаются
        Assert.Empty(memory.Plan(WithDock, [.. all, At("лишний", 4, 4, WithDock)]));
    }

    [Fact]
    public void Значки_на_другом_мониторе_не_зависят_от_наших_панелей()
    {
        var memory = new IconMemory(null);
        var away = new IconSpot("а", 2000, 5, Away: true);
        memory.Record(Stock, [away]);
        Assert.Empty(memory.Plan(WithBar, [away]));
        Assert.Equal(away, Assert.Single(memory.Plan(WithBar, [away with { X = 2076 }])));
    }

    [Fact]
    public void Расстановки_разных_экранов_хранятся_отдельно_и_читаются_с_диска()
    {
        var memory = new IconMemory(File);
        memory.Record(Stock, [At("а", 7, 1, Stock)]);
        var small = Stock with { Screen = "игра", Width = 1600, Height = 870 };
        Assert.False(memory.Knows(small));
        memory.Record(small, [At("а", 0, 0, small)]);
        memory.Save();

        var again = new IconMemory(File);
        Assert.False(again.Closed);
        Assert.Equal(At("а", 7, 1, WithBar), Assert.Single(again.Plan(WithBar, [At("а", 0, 0, WithBar)])));
        Assert.Empty(again.Plan(small, [At("а", 0, 0, small)]));
        for (var i = 0; i < 10; i++)
        {
            again.Record(Stock with { Screen = $"{i}" }, [At("а", 0, 0, Stock)]);
        }

        Assert.False(again.Knows(Stock)); // давно забытые экраны не копятся
        again.Save(closed: true);
        Assert.True(new IconMemory(File).Closed);

        System.IO.File.WriteAllText(File, "{ обрывок");
        Assert.True(new IconMemory(File).IsEmpty);
    }
}

/// <summary>Проводник, который при смене свободного места расставляет значки по-своему, как настоящий.</summary>
internal sealed class FakeExplorer
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (int Column, int Row)> _icons = [];
    private NativeRect _work = new() { Right = 1920, Bottom = 1032 };
    private string _screens = "1920x1080";

    public FakeExplorer(int count)
    {
        for (var i = 0; i < count; i++)
        {
            _icons[$"значок {i}"] = (24 - (i / 8), i % 8); // у правого края
        }
    }

    public int Moves { get; private set; }

    public (int Column, int Row) this[string name]
    {
        get
        {
            lock (_gate)
            {
                return _icons[name];
            }
        }
        set
        {
            lock (_gate)
            {
                _icons[name] = value;
            }
        }
    }

    public Dictionary<string, (int Column, int Row)> Copy()
    {
        lock (_gate)
        {
            return new(_icons);
        }
    }

    public void Resize(int top, int height, string screens = "1920x1080", bool shuffle = true)
    {
        lock (_gate)
        {
            (_work, _screens) = (new NativeRect { Top = top, Right = 1920, Bottom = top + height }, screens);
        }

        if (shuffle)
        {
            Shuffle();
        }
    }

    public void Shuffle()
    {
        lock (_gate)
        {
            var i = 0;
            foreach (var name in _icons.Keys.ToArray())
            {
                _icons[name] = (i / 8, i++ % 8);
            }
        }
    }

    public DesktopSetting Look()
    {
        lock (_gate)
        {
            return new DesktopSetting(1, _screens, _work);
        }
    }

    public IconSnapshot? Read()
    {
        lock (_gate)
        {
            return new IconSnapshot(
                new DesktopSetting(1, _screens, _work), new DesktopPlace(_screens, _work.Left, _work.Top, _work.Width, _work.Height, 76, 103), false,
                [.. _icons.Select(item => new IconSpot(item.Key, 11 + (76 * item.Value.Column), _work.Top + 2 + (103 * item.Value.Row)))]);
        }
    }

    public void Place(IReadOnlyList<IconSpot> spots)
    {
        lock (_gate)
        {
            Moves++;
            foreach (var spot in spots)
            {
                _icons[spot.Name] = ((spot.X - 11) / 76, (spot.Y - _work.Top - 2) / 103);
            }
        }
    }
}

public sealed partial class ShellTests
{
    private sealed class IconDesk(Stage stage, FakeExplorer explorer, string path, bool fresh = true)
    {
        private DateTime _now = new(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        private uint _input;

        public IconKeeper Keeper { get; } = new(stage.Shell, path, fresh, _ => { });

        public void Begin()
        {
            (Keeper.Look, Keeper.Read, Keeper.Place, Keeper.Now, Keeper.LastInput) = (explorer.Look, explorer.Read, explorer.Place, () => _now, () => _input);
            Keeper.Begin();
        }

        public void Touch() => _input++;

        public void Wait(int seconds)
        {
            for (var i = 0; i < seconds; i++)
            {
                _now = _now.AddSeconds(1);
                Keeper.Check();
                stage.Pump(() => !Keeper.IsBusy);
            }
        }

        public void Exit() => IconKeeper.ReturnAfterExit(path, _ => { }, explorer.Look, explorer.Read, explorer.Place);
    }

    [Fact]
    public void Значки_остаются_на_местах_когда_Windows_их_переставляет() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var explorer = new FakeExplorer(40);
        var path = Path.Combine(_folder, "icons.json");
        var desk = new IconDesk(stage, explorer, path);
        var home = explorer.Copy();
        desk.Begin();
        explorer.Resize(30, 1050); // появилась строка меню
        desk.Wait(4);
        Assert.Equal(home, explorer.Copy());

        // Проводник передумал через пару секунд
        explorer.Shuffle();
        desk.Touch();
        desk.Wait(4);
        Assert.Equal(home, explorer.Copy());

        // Человек подвинул значок и даже перемешал весь стол: это его дело
        desk.Wait(10);
        explorer["значок 3"] = (12, 4);
        desk.Touch();
        desk.Wait(4);
        home["значок 3"] = (12, 4);
        Assert.Equal(home, explorer.Copy());
        var moves = explorer.Moves;
        desk.Wait(70);
        Assert.Equal(moves, explorer.Moves);

        // Игра сменила разрешение и вернула его
        explorer.Resize(30, 870, "1600x900");
        desk.Wait(6);
        Assert.NotEqual(home, explorer.Copy());
        explorer.Resize(30, 1050);
        desk.Wait(4);
        Assert.Equal(home, explorer.Copy());

        // Только что подвинутый значок не теряется при выходе
        explorer["значок 5"] = (13, 4);
        home["значок 5"] = (13, 4);
        desk.Keeper.Finish();
        explorer.Resize(0, 1032);
        desk.Exit();
        Assert.Equal(home, explorer.Copy());
        Assert.True(new Core.Desktop.IconMemory(path).Closed);
        moves = explorer.Moves;
        desk.Exit();
        Assert.Equal(moves, explorer.Moves); // сторож второй раз ничего не делает

        // Пока программа была закрыта, человек всё переставил: верим ему
        explorer.Shuffle();
        home = explorer.Copy();
        var next = new IconDesk(stage, explorer, path);
        next.Begin();
        explorer.Resize(30, 1050, shuffle: false);
        next.Wait(4);
        Assert.Equal(home, explorer.Copy());
    });

    [Fact]
    public void Значки_возвращаются_после_перезагрузки_но_не_против_воли_человека() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var explorer = new FakeExplorer(40);
        var path = Path.Combine(_folder, "icons.json");
        var home = explorer.Copy();
        new IconDesk(stage, explorer, path).Begin();

        // Компьютер выключили, программа не закрывалась. Windows вспомнила чужую расстановку
        explorer.Shuffle();
        var desk = new IconDesk(stage, explorer, path, fresh: false);
        desk.Begin();
        desk.Wait(4);
        Assert.Equal(home, explorer.Copy());

        // До запуска программы успели подвинуть один значок
        explorer["значок 1"] = home["значок 1"] = (2, 2);
        desk = new IconDesk(stage, explorer, path);
        desk.Begin();
        explorer.Resize(30, 1050);
        desk.Wait(4);
        Assert.Equal(home, explorer.Copy());

        // Функцию выключили: стол больше не наш, и при выходе его не трогают
        stage.Shell.Host.Apply(stage.Shell.Host.Settings with { Shell = stage.Shell.Host.Settings.Shell with { Look = new LookSettings { KeepIcons = false } } });
        desk.Keeper.Apply();
        explorer.Shuffle();
        var moves = explorer.Moves;
        explorer.Resize(0, 1032);
        desk.Wait(5);
        desk.Keeper.Finish();
        desk.Exit();
        Assert.Equal(moves, explorer.Moves);
    });
}

public sealed partial class DesktopTests
{
    [Fact]
    public void Места_значков_читаются_с_настоящего_рабочего_стола()
    {
        var clock = Stopwatch.StartNew();
        var snapshot = DesktopView.ReadSpots();
        output.WriteLine($"{clock.ElapsedMilliseconds} мс, {snapshot?.Place}");
        Assert.SkipWhen(snapshot is null, "На этом рабочем столе нет значков");
        clock.Restart();
        for (var i = 0; i < 100; i++)
        {
            Assert.Equal(snapshot!.Setting, DesktopView.Setting());
        }

        output.WriteLine($"проверка {clock.Elapsed.TotalMilliseconds / 100:0.000} мс, значков {snapshot!.Icons.Count}");
        Assert.Equal(snapshot.Icons.Count, snapshot.Icons.Select(icon => icon.Name).Distinct().Count());
        var place = snapshot.Place;
        Assert.All(snapshot.Icons.Where(icon => !icon.Away), icon => Assert.True(icon.X >= place.Left && icon.Y >= place.Top, icon.Name));
        var memory = new Core.Desktop.IconMemory(null);
        memory.Record(place, snapshot.Icons);
        Assert.Empty(memory.Plan(place, snapshot.Icons));
    }
}

public sealed partial class ShellTests
{
    /// <summary>Двигает настоящие значки и сужает место для окон, поэтому выполняется только по просьбе.</summary>
    [Fact]
    public void Настоящий_Проводник_получает_значки_обратно() => RunSta(() =>
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("LIQUIDSHELL_LIVE_ICONS") == "1", "Проверка на настоящем рабочем столе выключена");
        var before = DesktopView.ReadSpots();
        Assert.SkipWhen(before is null || before.AutoArrange, "Значки двигать нельзя");
        var home = Spots(before!);
        using var stage = new Stage(this, new AppSettings());
        var path = Path.Combine(_folder, "icons.json");
        var keeper = new IconKeeper(stage.Shell, path, fresh: true, output.WriteLine);
        using var owner = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Край") { WindowStyle = 0, Width = 1, Height = 1 });
        var screen = stage.Shell.Host.Screen;
        try
        {
            keeper.Begin();
            var edge = new ReservedEdge(owner.Handle, ScreenEdge.Right);
            edge.Reserve(screen, 400);
            Work(5);
            var narrow = DesktopView.ReadSpots()!;
            output.WriteLine($"узко: {narrow.Place.Width}, сдвинуто {Spots(narrow).Count(item => home[item.Key] != item.Value)}");
            Assert.Equal(screen.Width - 400, narrow.Place.Width);
            Assert.Equal(narrow.Icons.Count, narrow.Icons.Select(icon => (icon.X, icon.Y)).Distinct().Count());
            edge.Dispose();
            Thread.Sleep(700);
            output.WriteLine($"сам Проводник оставил не на месте: {Spots(DesktopView.ReadSpots()!).Count(item => home[item.Key] != item.Value)}");
            Work(5);
            Assert.Equal(home, Spots(DesktopView.ReadSpots()!));

            // То же при выходе: край освобождается, когда программы уже нет
            edge.Reserve(screen, 400);
            Work(5);
            keeper.Finish();
            edge.Dispose();
            var clock = Stopwatch.StartNew();
            IconKeeper.ReturnAfterExit(path, output.WriteLine);
            output.WriteLine($"выход {clock.ElapsedMilliseconds} мс");
            Assert.Equal(home, Spots(DesktopView.ReadSpots()!));
        }
        finally
        {
            Thread.Sleep(300);
            DesktopView.Place(before!.Icons);
            Thread.Sleep(300);
            DesktopView.Place(before.Icons);
        }

        void Work(int seconds)
        {
            for (var i = 0; i < seconds * 10; i++)
            {
                if (i % 10 == 0)
                {
                    keeper.Check();
                }

                stage.Shell.Host.Pump();
                Thread.Sleep(100);
            }

            stage.Pump(() => !keeper.IsBusy);
        }

        static Dictionary<string, (int, int)> Spots(IconSnapshot snapshot) => snapshot.Icons.ToDictionary(icon => icon.Name, icon => (icon.X, icon.Y));
    });
}
