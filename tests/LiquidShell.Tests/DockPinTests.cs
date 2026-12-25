using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using LiquidShell.App.Shell;
using LiquidShell.Core.Safety;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Shell;
using LiquidShell.Native.Windows;
using Xunit;

namespace LiquidShell.Tests;

/// <summary>Добавление программ в Dock переносом, тема по расписанию после перезапуска и невидимость чужих окон.</summary>
public sealed partial class ShellTests
{
    [Fact]
    public void Программа_ярлык_и_папка_перенесённые_в_Dock_остаются_в_нём() => RunSta(() =>
    {
        var program = Path.Combine(_folder, "Своя программа.exe");
        File.Copy(OwnFile("LiquidShell.TestWindow.exe"), program);
        var link = Path.Combine(_folder, "Ярлык.lnk");
        Shortcut.Create(link, program, "Проверка");
        var work = Directory.CreateDirectory(Path.Combine(_folder, "Работа")).FullName;
        var note = Path.Combine(_folder, "заметка.txt");
        File.WriteAllText(note, "текст");

        using var stage = new Stage(this, new AppSettings { Shell = new ShellSettings { DockFolders = [_folder] } });
        var shell = stage.Shell;
        var dock = shell.Dock;
        foreach (var app in shell.Apps.Installed.Take(3))
        {
            shell.SetPinned(app.Id, pinned: true); // закреплённые есть и на чистой системе
            stage.Pump(() => shell.PinnedApps.Contains(app.Id));
        }

        var pins = shell.PinnedApps.ToList();
        dock.Open();
        stage.Snapshot("добавление-в-dock-1", dock); // места значков известны только после рисования

        // Обычный файл над значком программы в Dock не добавляется
        Carry([note], pins[1], 0);
        Assert.Null(dock.Window.DropPath);
        dock.Window.Drag(null);

        // Ярлык над левой половиной значка встаёт перед ним
        Carry([link], pins[1], -12);
        Assert.Equal(DropTarget.Own, dock.Window.DropPath);
        stage.Snapshot("добавление-в-dock-2", dock); // черта и подпись
        dock.AcceptFiles([link]);
        dock.Window.Drag(null);
        stage.Pump(() => shell.PinnedApps.Contains(program));
        Assert.Equal([pins[0], program, .. pins[1..]], shell.PinnedApps);
        stage.Snapshot("добавление-в-dock-3", dock);

        // Та же программа над правой половиной последнего значка переезжает в конец, а не добавляется второй раз
        Carry([program], pins[^1], 12);
        Assert.Equal(DropTarget.Own, dock.Window.DropPath);
        dock.AcceptFiles([program]);
        dock.Window.Drag(null);
        stage.Pump(() => shell.PinnedApps[^1] == program);
        Assert.Equal([.. pins, program], shell.PinnedApps);

        // Папка встаёт к папкам, а закреплённые программы не меняются
        stage.Snapshot("добавление-в-dock-4", dock);
        Carry([work], pins[0], 0);
        Assert.Equal(DropTarget.Own, dock.Window.DropPath);
        stage.Snapshot("добавление-в-dock-5", dock);
        dock.AcceptFiles([work, note]);
        dock.Window.Drag(null);
        stage.Pump(() => shell.DockFolders.Contains(work));
        Assert.Equal([_folder, work], shell.DockFolders);
        Assert.Equal([.. pins, program], shell.PinnedApps);
        stage.Snapshot("добавление-в-dock-6", dock);

        void Carry(string[] files, string over, int shift)
        {
            var point = dock.PointOf(over)!.Value;
            dock.Window.DraggedFiles = files;
            dock.Window.Drag(new NativePoint { X = point.X + shift, Y = point.Y });
        }
    });

    [Fact]
    public void Ярлык_известной_программы_встаёт_в_Dock_под_её_именем() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var apps = stage.Shell.Apps;
        var program = Path.Combine(_folder, "Своя программа.exe");
        File.Copy(OwnFile("LiquidShell.TestWindow.exe"), program);

        var plain = Path.Combine(_folder, "Простой.lnk");
        Shortcut.Create(plain, program, "Проверка");
        Assert.Equal((program, ""), Shortcut.Read(plain));
        Assert.Equal(program, apps.IdOf(plain));
        Assert.Equal(program, apps.IdOf(program));

        // Ярлык с параметрами запускает программу по-своему и остаётся собой
        var special = Path.Combine(_folder, "С параметрами.lnk");
        Shortcut.Create(special, program, "Проверка", "--особый режим");
        Assert.Equal((program, "--особый режим"), Shortcut.Read(special));
        Assert.Equal(special, apps.IdOf(special));

        var script = Path.Combine(_folder, "запуск.cmd");
        File.WriteAllText(script, "rem");
        Assert.Equal(script, apps.IdOf(script));
        Assert.Null(Shortcut.Read(script));

        // Ярлык на установленную программу — это она сама: её окна соберутся под одним значком
        if (apps.Installed.FirstOrDefault(app => app.Target is { } target && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && File.Exists(target) && apps.IdOf(target) == app.Id) is { } known)
        {
            var same = Path.Combine(_folder, "Известная.lnk");
            Shortcut.Create(same, known.Target!, "Проверка");
            Assert.Equal(known.Id, apps.IdOf(same));
            output.WriteLine($"Известная программа: {known.Name}");
        }
    });

    [Fact]
    public void Расписание_темы_после_перезапуска_не_отменяет_выбор_пользователя()
    {
        var memory = Path.Combine(_folder, "память", "тема.txt");
        var calls = new List<bool>();
        var day = new DateTime(2026, 12, 22);
        DaySchedule Start() => new((on, _) => calls.Add(on)) { Memory = memory };

        Start().Check(true, 20, 7, day.AddHours(12)); // прежняя версия записей не вела: считаем, что тема уже выставлена
        Assert.Empty(calls);
        Start().Check(true, 20, 7, day.AddHours(13)); // перезапуск между границами
        Assert.Empty(calls);
        Start().Check(true, 20, 7, day.AddHours(21)); // граница прошла, пока программа не работала
        Assert.Equal([true], calls);
        Start().Check(true, 20, 7, day.AddHours(23)); // пользователь выбрал светлую и перезапустил программу
        Assert.Equal([true], calls);

        var running = Start();
        running.Check(true, 20, 7, day.AddHours(30));
        Assert.Equal([true], calls);
        running.Check(true, 20, 7, day.AddHours(31.5)); // граница при работающей программе
        Assert.Equal([true, false], calls);
        Start().Check(true, 20, 7, day.AddHours(33));
        Assert.Equal([true, false], calls);

        // Расписание выключили и включили: оно срабатывает сразу, даже после перезапуска
        var switched = Start();
        switched.Forget();
        switched.Forget();
        Start().Check(true, 20, 7, day.AddHours(34));
        Assert.Equal([true, false, false], calls);

        // Часы поменяли при работающей программе
        var changed = Start();
        changed.Check(true, 20, 7, day.AddHours(35));
        changed.Check(true, 10, 7, day.AddHours(35));
        Assert.Equal([true, false, false, true], calls);

        File.WriteAllText(memory, "не число"); // испорченная запись ничего не ломает
        Start().Check(true, 20, 7, day.AddHours(36));
        Assert.Equal(4, calls.Count);
    }

    [Theory]
    [InlineData(12, 7)]
    [InlineData(20, 20)]
    [InlineData(23, 20)]
    [InlineData(3, -4)]
    [InlineData(7, 7)]
    public void Последняя_граница_промежутка_находится(int hour, int expected) =>
        Assert.Equal(new DateTime(2026, 12, 22).AddHours(expected), DayPeriod.LastChange(new DateTime(2026, 12, 22).AddHours(hour).AddMinutes(30), 20, 7));

    [Fact]
    public void Чужое_окно_становится_невидимым_и_возвращается()
    {
        // Окно за краем экрана в другом процессе: так же программа обходится с панелью задач и уведомлением
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(OwnFile("LiquidShell.TestWindow.exe"), "-5000 0 300 200")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
        })!;
        try
        {
            var handle = nint.Parse(process.StandardOutput.ReadLine()!, System.Globalization.CultureInfo.InvariantCulture);
            Assert.False(WindowFade.IsLayered(handle));
            WindowFade.Hide(handle);
            WindowFade.Hide(handle); // повтор, пока стиль ещё меняется
            Until(() => WindowFade.IsHidden(handle));

            // Вернуть без ожидания: стиль остаётся, окно видно
            WindowFade.Show(handle, removeStyle: false);
            Assert.False(WindowFade.IsHidden(handle));
            Assert.True(WindowFade.IsLayered(handle));

            WindowFade.Hide(handle);
            Assert.True(WindowFade.IsHidden(handle));
            WindowFade.ShowAll(new string(ClassOf(handle)), removeStyle: true);
            Assert.False(WindowFade.IsHidden(handle));
            Assert.False(WindowFade.IsLayered(handle)); // окно в точности прежнее

            // Попросили вернуть раньше, чем стиль успел смениться: окно остаётся видимым
            WindowFade.Hide(handle);
            WindowFade.Show(handle, removeStyle: true);
            Thread.Sleep(100);
            Assert.False(WindowFade.IsHidden(handle));
            WindowFade.Show(handle, removeStyle: true);
            Assert.False(WindowFade.IsLayered(handle));

            // Окно, которое программа не трогала, остаётся как было
            WindowFade.Show(handle, removeStyle: true);
            Assert.False(WindowFade.IsHidden(handle));
        }
        finally
        {
            process.Kill();
            process.WaitForExit(3000);
        }

        static void Until(Func<bool> done)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!done())
            {
                Assert.True(clock.Elapsed.TotalSeconds < 10, "Окно не ответило вовремя");
                Thread.Sleep(2);
            }
        }
    }

    [Fact]
    public void Запись_о_невидимых_уведомлениях_снимается_откатом()
    {
        var path = Path.Combine(_folder, "уведомления.json");
        var journal = new SessionJournal(path);
        Assert.True(SessionJournal.Read(path).IsEmpty);
        journal.RecordToasts();
        journal.RecordToasts();
        Assert.True(SessionJournal.Read(path).ToastsHidden);
        Assert.False(SessionJournal.Read(path).IsEmpty);
        journal.ForgetToasts();
        Assert.True(SessionJournal.Read(path).IsEmpty);
    }

    private static unsafe char[] ClassOf(nint window)
    {
        const int capacity = 256;
        var name = stackalloc char[capacity];
        return new Span<char>(name, Win32.GetClassName(window, name, capacity)).ToArray();
    }
}
