using System.IO;
using LiquidShell.App.Shell;
using LiquidShell.Core.Animation;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Shell;
using LiquidShell.Native.Windows;
using LiquidShell.Rendering.Composition;
using Xunit;

namespace LiquidShell.Tests;

/// <summary>Втягивание окна в Dock.</summary>
public sealed class GenieTests
{
    [Fact]
    public void Окно_начинает_с_места_и_целиком_уходит_в_значок()
    {
        var start = Genie.At(100, 700, 1040, 0);
        Assert.Equal(new Genie(0, 700, 0, 1), start);
        var end = Genie.At(100, 700, 1040, 1);
        Assert.Equal(1f, end.Bend);
        Assert.Equal(1040f, end.Bottom, 0.01f);
        Assert.Equal(940f, end.Shift, 0.01f); // верх окна дошёл до значка
        Assert.Equal(0f, end.Opacity);
    }

    [Theory]
    [InlineData(700)]
    [InlineData(1080)] // развёрнутое окно заходит ниже значка
    public void Движение_идёт_только_вперёд_и_без_скачков(float bottom)
    {
        var last = Genie.At(30, bottom, 1040, 0);
        for (var step = 1; step <= 100; step++)
        {
            var next = Genie.At(30, bottom, 1040, step / 100.0);
            Assert.True(next.Shift >= last.Shift && next.Bend >= last.Bend && next.Opacity <= last.Opacity);
            Assert.InRange(next.Shift - last.Shift, 0f, 30f);
            Assert.InRange(Math.Abs(next.Bottom - last.Bottom), 0f, 30f);
            last = next;
        }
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