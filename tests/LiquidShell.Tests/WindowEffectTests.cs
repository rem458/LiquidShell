using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiquidShell.App.Shell;
using LiquidShell.Core.Animation;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Shell;
using LiquidShell.Native.Windows;
using LiquidShell.Rendering.Capture;
using LiquidShell.Rendering.Composition;
using Xunit;

namespace LiquidShell.Tests;

/// <summary>Втягивание окна в Dock.</summary>
public sealed class GenieTests
{
    [Fact]
    public void Окно_начинает_с_места_и_целиком_уходит_в_значок()
    {
        foreach (var distance in (double[])[0, 0.3, 1])
        {
            Assert.Equal(0, Genie.Sink(distance, 0));
            Assert.Equal(0, Genie.Slide(distance, 0));
            Assert.Equal(1, Genie.Sink(distance, 1), 6);
            Assert.Equal(1, Genie.Slide(distance, 1), 6);
        }

        Assert.Equal((0f, 1f), (Genie.At(0).Squeeze, Genie.At(0).Opacity));
        Assert.Equal((1f, 0f), (Genie.At(1).Squeeze, Genie.At(1).Opacity));
    }

    [Fact]
    public void Середина_проваливается_раньше_краёв_и_всё_движется_только_вперёд()
    {
        Assert.Equal(1, Genie.Sink(0, 0.25), 6); // язычок уже в Dock
        Assert.Equal(0, Genie.Sink(1, 0.25), 6); // а дальний угол ещё на месте
        for (var step = 1; step <= 100; step++)
        {
            var (before, now) = ((step - 1) / 100.0, step / 100.0);
            foreach (var distance in (double[])[0, 0.5, 1])
            {
                Assert.InRange(Genie.Sink(distance, now) - Genie.Sink(distance, before), 0, 0.07);
                Assert.InRange(Genie.Slide(distance, now) - Genie.Slide(distance, before), 0, 0.04);
                Assert.True(Genie.Sink(distance, now) >= Genie.Slide(distance, now)); // верх не обгоняет низ
            }

            Assert.True(Genie.Sink(0, now) >= Genie.Sink(1, now) && Genie.Slide(0, now) >= Genie.Slide(1, now));
            Assert.True(Genie.At(now).Squeeze >= Genie.At(before).Squeeze && Genie.At(now).Neck <= Genie.At(before).Neck && Genie.At(now).Opacity <= Genie.At(before).Opacity);
        }
    }
}

public sealed partial class ShellTests
{
    /// <summary>Рисует окно на разных шагах воронки и возвращает точки экрана.</summary>
    private sealed class Funnel : IDisposable
    {
        public const int Width = 960;
        public const int Height = 540;
        private readonly GraphicsDevice _graphics = new();
        private readonly CompositionSurface _surface;
        private readonly GenieRenderer _genie;
        private readonly WindowPicture _picture;
        private readonly Vector4 _frame;

        public Funnel(Vector4 frame)
        {
            _frame = frame;
            _surface = new CompositionSurface(_graphics, 0, Width, Height);
            _genie = new GenieRenderer(_graphics);
            var (width, height) = ((int)(frame.Z - frame.X) * 2, (int)(frame.W - frame.Y) * 2);
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
                context.DrawRectangle(Brushes.MidnightBlue, null, new Rect(0, 0, width, 64));
                for (var row = 0; row < height / 100; row++)
                {
                    for (var column = 0; column < width / 160; column++)
                    {
                        context.DrawRectangle(new SolidColorBrush(Color.FromRgb((byte)(40 + (column * 18)), (byte)(190 - (row * 20)), 170)), null, new Rect(10 + (column * 160), 76 + (row * 100), 140, 56));
                        context.DrawText(new FormattedText($"строка {row + 1}-{column + 1}", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 24, Brushes.Black, 1), new Point(12 + (column * 160), 134 + (row * 100)));
                    }
                }
            }

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);
            _picture = WindowPicture.FromPixels(_graphics, width, height, pixels);
        }

        public byte[] Draw(Vector3 spot, double progress, int side = 0)
        {
            _genie.Draw(_surface, _picture, _frame, spot, progress, side);
            return TexturePixels.Read(_graphics, _surface.Offscreen!);
        }

        public static int Alpha(byte[] pixels, int x, int y) => pixels[(((y * Width) + x) * 4) + 3];

        public void Dispose()
        {
            _picture.Dispose();
            _genie.Dispose();
            _surface.Dispose();
            _graphics.Dispose();
        }
    }

    [Fact]
    public void Воронка_начинается_над_значком_а_углы_остаются_на_месте() => RunSta(() =>
    {
        using var funnel = new Funnel(new Vector4(14, 14, 860, 462));
        var spot = new Vector3(548, 564, 512);
        var start = funnel.Draw(spot, 0);
        for (var y = 0; y < Funnel.Height; y += 3)
        {
            for (var x = 0; x < Funnel.Width; x += 3)
            {
                Assert.InRange(Funnel.Alpha(start, x, y) - (x is >= 14 and < 860 && y is >= 14 and < 462 ? 255 : 0), -1, 0); // точно поверх настоящего окна
            }
        }

        var tongue = funnel.Draw(spot, 0.22);
        Assert.InRange(Funnel.Alpha(tongue, 556, 490), 250, 255); // язычок вытянулся к значку
        Assert.Equal(0, Funnel.Alpha(tongue, 120, 490));
        Assert.Equal(0, Funnel.Alpha(tongue, 780, 490));
        Assert.InRange(Funnel.Alpha(tongue, 60, 200), 250, 255); // края ещё на месте
        Assert.InRange(Funnel.Alpha(tongue, 820, 200), 250, 255);
        var end = funnel.Draw(spot, 1);
        Assert.DoesNotContain(Enumerable.Range(0, Funnel.Width * Funnel.Height), i => end[(i * 4) + 3] != 0);
        Sheet("воронка", [.. new[] { 0.08, 0.16, 0.24, 0.32, 0.4, 0.5, 0.6, 0.7, 0.82 }.Select(step => funnel.Draw(spot, step))]);
    });

    [Fact]
    public void Воронка_работает_у_любого_края_и_для_развёрнутого_окна() => RunSta(() =>
    {
        using var window = new Funnel(new Vector4(300, 90, 700, 400));
        using var full = new Funnel(new Vector4(0, 15, 960, 540));
        double[] steps = [0.15, 0.3, 0.5];
        var left = steps.Select(step => window.Draw(new Vector3(260, 276, 28), step, side: 2)).ToArray();
        var right = steps.Select(step => window.Draw(new Vector3(260, 276, 932), step, side: 1)).ToArray();
        var away = steps.Select(step => window.Draw(new Vector3(120, 136, 512), step)).ToArray(); // значок в стороне от окна
        var whole = steps.Select(step => full.Draw(new Vector3(548, 564, 512), step)).ToArray();
        Sheet("воронка-края", [.. left, .. right, .. away, .. whole]);
        Assert.InRange(Funnel.Alpha(left[1], 60, 268), 250, 255);
        Assert.InRange(Funnel.Alpha(right[1], 900, 268), 250, 255);
        Assert.Equal(0, Funnel.Alpha(left[1], 900, 268));

        // Ничего не рвётся: в каждой строке картинка — один сплошной кусок
        foreach (var picture in (byte[][])[.. away, .. whole])
        {
            for (var y = 0; y < Funnel.Height; y += 7)
            {
                var starts = Enumerable.Range(1, Funnel.Width - 1).Count(x => Funnel.Alpha(picture, x, y) > 128 && Funnel.Alpha(picture, x - 1, y) <= 128);
                Assert.InRange(starts, 0, 2); // два, когда середина верха уже провалилась
            }
        }
    });

    private static void Sheet(string name, byte[][] pictures)
    {
        const int columns = 3;
        var rows = (pictures.Length + columns - 1) / columns;
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.DimGray, null, new Rect(0, 0, columns * 640, rows * 360));
            for (var i = 0; i < pictures.Length; i++)
            {
                var place = new Rect((i % columns) * 640, (i / columns) * 360, 636, 356);
                context.DrawRectangle(Brushes.SteelBlue, null, place);
                context.DrawImage(BitmapSource.Create(Funnel.Width, Funnel.Height, 96, 96, PixelFormats.Pbgra32, null, pictures[i], Funnel.Width * 4), place);
            }
        }

        var bitmap = new RenderTargetBitmap(columns * 640, rows * 360, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        SavePng(name, bitmap);
    }
}

/// <summary>Закрытие окон из Alt+Tab, миниатюры и файлы в Dock.</summary>
public sealed partial class ShellTests
{
    [Fact]
    public void Из_Alt_Tab_окна_закрываются_и_сворачиваются_без_перехода() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var shell = stage.Shell;
        List<string> done = [];
        HashSet<nint> open = [1, 2, 3, 4, 5];
        shell.RunClose = window => done.Add($"закрыть {window}");
        shell.RunMinimize = window => done.Add($"свернуть {window}");
        shell.RunActivate = window => done.Add($"открыть {window}");
        var switcher = shell.Switcher;
        switcher.IsAlive = open.Contains;
        RunningApp App(string name, params nint[] windows) =>
            new(new InstalledApp(name, name, null), [.. windows.Select(window => new TaskWindow(window, name, false, 0))]);
        RunningApp[] apps = [App("А", 1), App("Б", 2, 3), App("В", 4), App("Г", 5)];

        switcher.Begin(apps, foreground: 1, forward: true);
        Assert.Equal(2, switcher.Selected);
        switcher.Handle(SwitchCommand.Close);
        switcher.Handle(SwitchCommand.Close); // повторное нажатие не шлёт вторую просьбу
        Assert.Equal(["закрыть 2"], done);
        switcher.Sweep();
        Assert.Equal(2, switcher.Selected); // программа ещё думает
        open.Remove(2);
        switcher.Sweep();
        Assert.Equal(3, switcher.Selected); // осталось второе окно той же программы
        switcher.Handle(SwitchCommand.CloseApp);
        open.Remove(3);
        switcher.Sweep();
        Assert.Equal(4, switcher.Selected); // программы больше нет, выбрана соседняя
        Assert.Equal(3, switcher.Items.Count);

        done.Clear();
        switcher.Handle(SwitchCommand.Minimize);
        switcher.Handle(SwitchCommand.Commit);
        Assert.Equal(["свернуть 4"], done); // отпускание Alt не разворачивает её обратно

        done.Clear();
        switcher.Begin([App("Г", 5)], foreground: 1, forward: true);
        switcher.Handle(SwitchCommand.Close);
        open.Remove(5);
        switcher.Sweep();
        Assert.False(switcher.IsActive); // закрыли последнее: выбирать не из чего
        Assert.Equal(["закрыть 5"], done);
    });

    [Theory]
    [InlineData(AppearanceMode.Light)]
    [InlineData(AppearanceMode.Dark)]
    public void Миниатюры_закрываются_крестиком_и_колёсиком(AppearanceMode mode) => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings { Appearance = mode });
        var shell = stage.Shell;
        List<nint> closed = [];
        List<nint> opened = [];
        shell.RunClose = closed.Add;
        shell.RunActivate = opened.Add;
        shell.TopBar.Open();
        shell.Dock.Open();
        shell.Switcher.IsAlive = _ => true;
        var apps = shell.Apps.Installed.Where(shell.IsInLaunchpad).Take(5).ToList();
        shell.Switcher.Begin(
            [.. apps.Select((app, i) => new RunningApp(app, i == 1
                ? [new TaskWindow(20, "Документы", false, 0), new TaskWindow(21, "Загрузки с длинным названием папки, которое не помещается", false, 0)]
                : [new TaskWindow(100 + i, app.Name, false, 0)]))], foreground: 100, forward: true);
        shell.Switcher.Open();
        var previews = shell.Switcher.Previews;
        stage.Snapshot($"{mode}-закрытие", shell.TopBar, shell.Dock, shell.Switcher, previews);
        Click(previews, ("закрыть", 0));
        Assert.Equal([20], closed);
        Assert.True(shell.Switcher.IsActive); // можно закрывать дальше
        var (x, y) = PlaceOf(previews, 1);
        previews.Act(new PointerEvent(PointerAction.MiddleUp, x, y, 0));
        Assert.Equal([20, 21], closed);
        Assert.Empty(opened);
        stage.Snapshot($"{mode}-закрытие-идёт", shell.TopBar, shell.Dock, shell.Switcher, previews);
        shell.Switcher.Cancel();
    });

    [Fact]
    public void Папка_и_корзина_принимают_файл_через_Dock() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings { Shell = new ShellSettings { DockFolders = [_folder] } });
        var dock = stage.Shell.Dock;
        dock.Open();
        stage.Snapshot("перенос-в-dock", dock);
        dock.Window.Drag(dock.PointOf(_folder)!.Value);
        Assert.Equal(_folder, dock.Window.DropPath);
        stage.Snapshot("перенос-в-dock", dock); // значки раздвинулись под курсором
        dock.Window.Drag(dock.PointOf("Bin")!.Value);
        Assert.Equal(DropTarget.RecycleBin, dock.Window.DropPath);
        dock.Window.Drag(dock.PointOf("Launchpad")!.Value);
        Assert.Null(dock.Window.DropPath);
        dock.Window.Drag(null);
        Assert.Null(dock.Window.DropPath);
    });

    [Fact]
    public void Windows_даёт_приёмник_файлов_для_папки_и_корзины() => RunSta(() =>
    {
        Assert.NotNull(DropTarget.Bind(_folder));
        Assert.NotNull(DropTarget.Bind(DropTarget.RecycleBin));
        Assert.Null(DropTarget.Bind(Path.Combine(_folder, "нет такой папки")));
    });

    [Fact]
    public void Без_рабочего_стола_окна_двигаются_без_анимации() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        List<nint> done = [];
        stage.Shell.RunMinimize = done.Add;
        stage.Shell.RunActivate = done.Add;
        stage.Shell.RunClose = done.Add;
        stage.Shell.MinimizeWindow(7);
        stage.Shell.ActivateWindow(8);
        stage.Shell.SwitchTo(9);
        stage.Shell.CloseWindow(10);
        Assert.Equal([7, 8, 9, 10], done);
        Assert.Equal(0, stage.Shell.Effects.Count);
    });
}