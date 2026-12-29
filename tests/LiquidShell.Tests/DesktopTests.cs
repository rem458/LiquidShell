using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using LiquidShell.App.Shell;
using LiquidShell.Core.Safety;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Devices;
using LiquidShell.Native.Shell;
using LiquidShell.Native.Windows;
using LiquidShell.Rendering.Capture;
using LiquidShell.Rendering.Composition;
using LiquidShell.Rendering.Glass;
using Vortice.Direct3D11;
using Vortice.Mathematics;
using Xunit;

namespace LiquidShell.Tests;

/// <summary>
/// Проверки на настоящем рабочем столе: ненадолго показывают маленькое окно
/// и запускают процессы. Выполняются по очереди и требуют входа в систему.
/// </summary>
[Trait("Вид", "Рабочий стол")]
[Collection("Рабочий стол")]
public sealed partial class DesktopTests(ITestOutputHelper output) : IDisposable
{
    private const uint CornerPreference = 33;

    private readonly string _folder = Directory.CreateTempSubdirectory("liquidshell-tests-").FullName;

    private string JournalPath => Path.Combine(_folder, "journal.json");

    [Fact]
    public void Микрофон_выключается_и_возвращается()
    {
        if (CapabilityUse.Read().Count > 0)
        {
            Assert.Skip("Микрофоном сейчас пользуются");
        }

        var live = AudioService.LiveMicrophones();
        if (live.Count == 0)
        {
            Assert.Skip("Включённого микрофона нет");
        }

        try
        {
            AudioService.MuteMicrophones(live);
            Assert.True(AudioService.IsMicrophoneMuted());
            Assert.Empty(AudioService.LiveMicrophones());
        }
        finally
        {
            AudioService.UnmuteMicrophones(live);
        }

        Assert.Equal(live.Order(), AudioService.LiveMicrophones().Order());
    }

    [Fact]
    public void Значки_фоновых_программ_приходят_к_нам_и_не_теряются_для_Windows()
    {
        Assert.SkipUnless(TaskbarController.Find() == 0, "На этом рабочем столе есть настоящая панель задач");
        var path = Path.Combine(AppContext.BaseDirectory, "LiquidShell.TestWindow.exe");
        using var taskbar = Run("tray");
        using var program = Run("icon");
        try
        {
            Eventually(() => TaskbarController.Find() != 0, "Панель задач не появилась");
            var changes = 0;
            using var tray = new TrayHost(() => Interlocked.Increment(ref changes), output.WriteLine);
            Eventually(() => tray.Icons.Count == 1, "Значок не пришёл по просьбе");
            var icon = tray.Icons[0];
            Assert.True(tray.IsFirst);
            Assert.True(icon.CanClick);
            Assert.Equal("Проверка", icon.Tip);
            Assert.EndsWith("LiquidShell.TestWindow.exe", icon.Path);
            Assert.True(icon.Image is { Width: >= 16 } image && image.Pixels.Any(value => value != 0));
            Assert.Equal(taskbar.Id, ProcessOf(TaskbarController.Find())); // себя за панель задач не принимаем

            program.StandardInput.WriteLine("Новая подсказка");
            Eventually(() => tray.Icons[0].Tip == "Новая подсказка", "Подсказка не обновилась");
            taskbar.StandardInput.WriteLine();
            Assert.True(int.Parse(Answer(taskbar), CultureInfo.InvariantCulture) >= 2); // Windows узнаёт всё то же самое

            // Опоздавшую программу спрашиваем отдельно, и она показывает свой значок ещё раз
            var before = Volatile.Read(ref changes);
            program.StandardInput.WriteLine("Подсказка до вопроса");
            Eventually(() => tray.Icons[0].Tip == "Подсказка до вопроса", "Подсказка не обновилась");
            tray.Ask([icon with { Callback = 0 }]);
            Eventually(() => Volatile.Read(ref changes) > before + 1 && tray.Icons is [{ CanClick: true }], "На отдельный вопрос программа не ответила");

            // Программа спрашивает, где её значок, чтобы открыть окно рядом
            var place = new NativeRect { Left = 700, Top = 40, Right = 744, Bottom = 84 };
            tray.SetPlaces(new Dictionary<TrayKey, NativeRect> { [icon.Key] = place });
            var answer = TrayHost.PlaceOf(icon.Window, icon.Id, default);
            taskbar.StandardInput.WriteLine("last");
            output.WriteLine($"окно {icon.Window:X}, номер {icon.Id}, до панели дошло: {Answer(taskbar)}");
            output.WriteLine($"ответ {answer?.Left},{answer?.Top},{answer?.Right},{answer?.Bottom}");
            Assert.Equal(place, answer);

            TrayHost.Click(icon, TrayClick.Left, default);
            Assert.Equal("click Left", Answer(program));
            TrayHost.Click(icon, TrayClick.Double, default);
            Assert.Equal("double Left", Answer(program));
            TrayHost.Click(icon, TrayClick.Right, default);
            Assert.Equal("click Right", Answer(program));

            program.Kill();
            Eventually(() => tray.Icons.Count == 0, "Значок завершённой программы остался");
            taskbar.Kill();
            Eventually(() => Win32.FindWindowEx(0, 0, "Shell_TrayWnd", null) == 0, "Без Проводника окно должно исчезнуть");
        }
        finally
        {
            foreach (var process in (Process[])[program, taskbar])
            {
                process.Kill();
                process.WaitForExit(3000);
            }
        }

        Process Run(string role)
        {
            var process = Process.Start(new ProcessStartInfo(path, role)
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                StandardInputEncoding = new System.Text.UTF8Encoding(false),
            })!;
            Assert.Equal("ready", Answer(process));
            return process;
        }

        static string Answer(Process process)
        {
            var line = process.StandardOutput.ReadLineAsync();
            return line.Wait(5000) ? line.Result ?? "" : "нет ответа";
        }

        static int ProcessOf(nint window)
        {
            Win32.GetWindowThreadProcessId(window, out var id);
            return id;
        }
    }

    [Fact]
    public void Курсоры_заменяются_и_возвращаются_откатом()
    {
        var before = CursorPicture();
        var journal = new SessionJournal(JournalPath);
        try
        {
            CursorTheme.Restore();
            var stock = CursorPicture();
            var count = CursorTheme.Apply(Path.Combine(_folder, "cursors"), journal);
            Assert.Equal(Enum.GetValues<LiquidShell.Core.Imaging.CursorShape>().Length, count);
            Assert.True(SessionJournal.Read(JournalPath).CursorsReplaced);
            Assert.NotEqual(stock, CursorPicture());

            Assert.True(App.Safety.SafeRevert.Run(JournalPath));
            Assert.Equal(stock, CursorPicture());
            Assert.True(SessionJournal.Read(JournalPath).IsEmpty);
        }
        finally
        {
            CursorTheme.Restore();
            if (CursorPicture() != before)
            {
                // Курсоры заменила работающая копия программы: возвращаем ей
                CursorTheme.Apply(Path.Combine(_folder, "cursors"), new SessionJournal(Path.Combine(_folder, "other.json")));
            }
        }
    }

    [Fact]
    public void Не_беспокоить_включается_и_выключается_откатом()
    {
        Assert.SkipWhen(LiquidShell.Native.Shell.Notifications.IsDoNotDisturb, "Режим уже включён пользователем");
        try
        {
            new SessionJournal(JournalPath).RecordQuiet();
            Assert.True(LiquidShell.Native.Shell.Notifications.SetDoNotDisturb(true));
            Eventually(() => LiquidShell.Native.Shell.Notifications.IsDoNotDisturb, "Режим не включился");
            Assert.True(App.Safety.SafeRevert.Run(JournalPath));
            Eventually(() => !LiquidShell.Native.Shell.Notifications.IsDoNotDisturb, "Откат не выключил режим");
            Assert.True(SessionJournal.Read(JournalPath).IsEmpty);
        }
        finally
        {
            LiquidShell.Native.Shell.Notifications.SetDoNotDisturb(false);
        }
    }

    [Fact]
    public void Рамка_выделения_рисуется_на_рабочем_столе()
    {
        var began = 0;
        var problems = new List<string>();
        using var selection = new DesktopSelection(() => began++, problems.Add);
        for (var i = 0; i < 20; i++)
        {
            selection.Drag(new NativePoint { X = 1700, Y = 900 }, new NativePoint { X = 1600 - (i * 20), Y = 800 - (i * 10) });
            Thread.Sleep(30);
        }

        selection.End();
        Eventually(() => Win32.FindWindowEx(0, 0, "LiquidShell.Selection", null) is var window && !Win32.IsWindowVisible(window), "Рамка осталась на экране");
        Assert.Equal(1, began);
        Assert.InRange(selection.Shown, 10, 20);
        Assert.Empty(problems);
    }

    /// <summary>Как сейчас выглядит системная стрелка.</summary>
    private static string CursorPicture()
    {
        const int arrow = 32512;
        var image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
            Win32.LoadCursor(0, arrow), System.Windows.Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
        var data = new byte[image.PixelWidth * image.PixelHeight * 4];
        image.CopyPixels(data, image.PixelWidth * 4, 0);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));
    }

    [Fact]
    public void Раскладка_Windows_отключается_и_возвращается_откатом()
    {
        var wasReplaced = WindowSnap.IsReplaced; // её могла отключить работающая копия программы
        try
        {
            WindowSnap.Restore();
            Assert.False(WindowSnap.IsReplaced);
            WindowSnap.Replace(new SessionJournal(JournalPath));
            Assert.True(WindowSnap.IsReplaced);
            Assert.True(SessionJournal.Read(JournalPath).SnapReplaced);
            Assert.True(App.Safety.SafeRevert.Run(JournalPath));
            Assert.False(WindowSnap.IsReplaced);
            Assert.True(SessionJournal.Read(JournalPath).IsEmpty);
        }
        finally
        {
            if (wasReplaced)
            {
                WindowSnap.Replace(new SessionJournal(Path.Combine(_folder, "other.json")));
            }
            else
            {
                WindowSnap.Restore();
            }
        }
    }

    [Fact]
    public void Фон_под_панелью_совпадает_с_экраном_и_не_содержит_самой_панели()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "LiquidShell.TestWindow.exe");
        using var program = Process.Start(new ProcessStartInfo(path, "300 200 500 320 taskbar")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
        })!;
        try
        {
            var below = nint.Parse(program.StandardOutput.ReadLine()!, CultureInfo.InvariantCulture);
            RunSta(() =>
            {
                using var panel = TestWindow();
                using var graphics = new GraphicsDevice();
                using var surface = new CompositionSurface(graphics, panel.View, 120, 120);
                using var arrived = new AutoResetEvent(false);
                using var screen = LiveCapture.OfMonitor(graphics, PrimaryMonitor(), arrived);
                using var scene = CreateScene(graphics, screen, panel, arrived);
                WindowActions.Activate(below);
                Pump(500);
                panel.SetPanel(new NativeRect { Left = 340, Top = 160, Right = 460, Bottom = 280 }, 0);
                panel.Show(activate: false);
                Fill(graphics, surface);

                // Область захватывает угол окна, то, что за ним, и саму панель
                Check("на месте", new NativeRect { Left = 280, Top = 160, Right = 520, Bottom = 340 });

                // Панель переехала, а под ней ничего не менялось: новое место всё равно нужно собрать
                Check("другое место", new NativeRect { Left = 400, Top = 200, Right = 700, Bottom = 460 });
                Win32.SetWindowPos(below, 0, 420, 250, 0, 0, 0x0001 | 0x0004 | 0x0010);
                Check("после сдвига окна", new NativeRect { Left = 300, Top = 170, Right = 560, Bottom = 360 });

                void Check(string name, NativeRect area)
                {
                    var clock = Stopwatch.StartNew();
                    while (clock.ElapsedMilliseconds < 700)
                    {
                        Pump(10);
                        screen.Update();
                        scene.Update([area]);
                    }

                    var real = ReadLatest(graphics, screen);
                    var composed = Read(graphics, scene.Backdrop);
                    Assert.True(WindowInspector.TryGetFrame(below, out var frame));
                    var (same, all, panelOnScreen, panelInScene) = (0, 0, 0, 0);
                    for (var y = area.Top; y < area.Bottom; y++)
                    {
                        for (var x = area.Left; x < area.Right; x++)
                        {
                            var at = ((y * screen.Bounds.Width) + x) * 4;
                            panelOnScreen += IsMagenta(real, at) ? 1 : 0;
                            panelInScene += IsMagenta(composed, at) ? 1 : 0;

                            // Тень окна в отдельный снимок не входит, а сквозь стеклянный заголовок
                            // в нём видно чуть другое, поэтому сравнивается содержимое окна
                            if (x > frame.Left + 10 && y > frame.Top + 40 && !IsMagenta(real, at))
                            {
                                all++;
                                same += Math.Abs(real[at] - composed[at]) + Math.Abs(real[at + 1] - composed[at + 1])
                                    + Math.Abs(real[at + 2] - composed[at + 2]) < 9 ? 1 : 0;
                            }
                        }
                    }

                    output.WriteLine($"{name}: совпало {same} из {all}; пикселей панели на экране {panelOnScreen}, в фоне {panelInScene}; снимается окон {scene.WindowCount}");
                    Assert.True(panelOnScreen > 1000, "Панель не видна в записи экрана");
                    Assert.Equal(0, panelInScene);
                    Assert.True(all > 1000 && same > all * 0.99, "Фон отличается от экрана");
                }
            });
        }
        finally
        {
            program.Kill();
            program.WaitForExit(3000);
        }

        static bool IsMagenta(byte[] pixels, int at) => pixels[at] > 240 && pixels[at + 1] < 15 && pixels[at + 2] > 240;
    }

    private static WindowScene CreateScene(GraphicsDevice graphics, LiveCapture screen, OverlayWindow panel, AutoResetEvent arrived) => new(
        graphics, screen.Bounds, arrived, window => window == panel.View || window == panel.Input,
        () => throw new InvalidOperationException("Рабочий стол не снимается"));

    [Theory]
    [InlineData(0)]
    [InlineData(110)]
    public void Прозрачность_чужого_окна_учитывается_в_фоне(byte alpha)
    {
        // Накладка NVIDIA во весь экран полностью прозрачна, а её снимок — белый лист: из-за неё стекло было серым
        var path = Path.Combine(AppContext.BaseDirectory, "LiquidShell.TestWindow.exe");
        using var program = Process.Start(new ProcessStartInfo(path, "300 200 500 320 taskbar")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
        })!;
        try
        {
            var window = nint.Parse(program.StandardOutput.ReadLine()!, CultureInfo.InvariantCulture);
            RunSta(() =>
            {
                SetWindowLongPtr(window, -20, Win32.GetWindowLongPtr(window, -20) | (nint)Win32.WsExLayered);
                Assert.True(Win32.SetLayeredWindowAttributes(window, 0, alpha, 2));
                using var panel = TestWindow();
                using var graphics = new GraphicsDevice();
                using var arrived = new AutoResetEvent(false);
                using var screen = LiveCapture.OfMonitor(graphics, PrimaryMonitor(), arrived);
                using var scene = CreateScene(graphics, screen, panel, arrived);
                WindowActions.Activate(window);
                Pump(300);
                var area = new NativeRect { Left = 400, Top = 300, Right = 700, Bottom = 480 };
                for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < 700; Pump(10))
                {
                    screen.Update();
                    scene.Update([area]);
                }

                var real = ReadLatest(graphics, screen);
                var composed = Read(graphics, scene.Backdrop);
                var (same, all) = (0, 0);
                for (var y = area.Top; y < area.Bottom; y++)
                {
                    for (var x = area.Left; x < area.Right; x++)
                    {
                        var at = ((y * screen.Bounds.Width) + x) * 4;
                        all++;
                        same += Math.Abs(real[at] - composed[at]) + Math.Abs(real[at + 1] - composed[at + 1])
                            + Math.Abs(real[at + 2] - composed[at + 2]) < 12 ? 1 : 0;
                    }
                }

                output.WriteLine($"непрозрачность {alpha}: совпало {same} из {all}, снимается окон {scene.WindowCount}");
                Assert.True(same > all * 0.99, "Фон отличается от экрана");
            });
        }
        finally
        {
            program.Kill();
            program.WaitForExit(3000);
        }
    }

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtr(nint window, int index, nint value);

    [Fact]
    public void Ни_одно_окно_оболочки_не_запрещает_запись_экрана()
    {
        // Из-за одного такого окна NVIDIA App отказывается записывать рабочий стол
        using var shell = new ShellController(
            new AppSettings(), new SessionJournal(JournalPath), _ => { }, _ => { }, ownsDesktop: false);
        shell.Start();
        Eventually(() => shell.Host.FramesRendered > 0, "Панели не появились");
        shell.Host.Post(shell.ToggleLaunchpad);
        Eventually(() => shell.Launchpad.IsVisible, "Launchpad не открылся");
        shell.Host.BeginSnapshot();
        Check();
        Eventually(() => !shell.Host.IsSnapshot, "Снимок не закончился");
        Check();
        var frames = shell.Host.FramesRendered;
        shell.Host.Post(shell.Dock.Invalidate);
        Eventually(() => shell.Host.FramesRendered > frames, "После снимка стекло не ожило");

        void Check()
        {
            var own = WindowInspector.TopLevelWindows()
                .Where(window => Win32.GetWindowThreadProcessId(window, out var process) != 0 && process == Environment.ProcessId).ToList();
            Assert.Contains(shell.Dock.Window.View, own);
            Assert.All(own, window =>
            {
                Assert.True(Win32.GetWindowDisplayAffinity(window, out var affinity));
                Assert.Equal(Win32.AffinityNone, affinity);
            });
        }
    }
    [Fact]
    public void Панель_над_неподвижным_окном_не_перерисовывает_саму_себя()
    {
        RunSta(() =>
        {
            // Непрозрачная подложка закрывает всё, что может двигаться под панелью
            using var cover = new OverlayWindow(
                "LiquidShell.Tests", new NativeRect { Left = 0, Top = 0, Right = 260, Bottom = 260 }, padding: 0, activatable: false);
            using var window = TestWindow();
            using var graphics = new GraphicsDevice();
            using var coverSurface = new CompositionSurface(graphics, cover.View, 260, 260);
            using var surface = new CompositionSurface(graphics, window.View, 120, 120);
            using var arrived = new AutoResetEvent(false);
            using var capture = LiveCapture.OfMonitor(graphics, PrimaryMonitor(), arrived);
            using var scene = CreateScene(graphics, capture, window, arrived);
            using var glass = new GlassRenderer(graphics);
            Fill(graphics, coverSurface);
            cover.Show(activate: false);
            window.Show(activate: false);
            Pump(700);

            // Вывод каждого кадра подряд: видно, что он сам порождает кадры захвата
            var (forcedFrames, _) = Run(force: true);
            var (frames, rendered) = Run(force: false);
            output.WriteLine($"За 2 с: принудительный вывод — кадров захвата {forcedFrames}; с проверкой фона — кадров {frames}, нарисовано {rendered}");
            Assert.InRange(rendered, 0, 3);

            (long Captured, int Rendered) Run(bool force)
            {
                var before = capture.FrameCount;
                var count = 0;
                var clock = Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 2000)
                {
                    Pump(1);
                    capture.Update();
                    scene.Update([window.Panel]);
                    if ((scene.WasTouched(window.Panel) || force) && glass.Render(
                        surface.Target, 120, 120, scene.Backdrop, new GlassFrame(
                            GlassPresets.Bar, window.Panel.Left, window.Panel.Top, 100, 60, 1f, new Vector2(0f, -1f)), force))
                    {
                        surface.Present();
                        count++;
                    }
                }

                return (capture.FrameCount - before, count);
            }
        });
    }

    [Fact]
    public void Захват_не_пропускает_изменения_под_панелью()
    {
        RunSta(() =>
        {
            using var cover = new OverlayWindow(
                "LiquidShell.Tests", new NativeRect { Left = 0, Top = 0, Right = 500, Bottom = 300 }, padding: 0, activatable: false);
            using var mover = TestWindow();
            using var graphics = new GraphicsDevice();
            using var coverSurface = new CompositionSurface(graphics, cover.View, 500, 300);
            using var surface = new CompositionSurface(graphics, mover.View, 120, 120);
            using var arrived = new AutoResetEvent(false);
            using var capture = LiveCapture.OfMonitor(graphics, PrimaryMonitor(), arrived);
            Fill(graphics, coverSurface);
            cover.Show(activate: false);
            mover.Show(activate: false);

            var area = new NativeRect { Left = 150, Top = 80, Right = 350, Bottom = 220 };
            byte[]? known = null;
            var (skipped, missed, foreign) = (0, 0, 0);

            // Окно движется и меняет цвет, а кадры забираются то сразу, то с пропусками
            for (var i = 0; i < 150; i++)
            {
                if (i < 120)
                {
                    graphics.Context.ClearRenderTargetView(surface.Target, new Color4(i / 120f, 1f - (i / 120f), 0.5f, 1f));
                    surface.Present();
                    var (x, y) = (10 + (i * 3), 10 + (i * 37 % 160));
                    mover.SetPanel(new NativeRect { Left = x, Top = y, Right = x + 120, Bottom = y + 120 }, 0);
                }

                Pump(i % 3 == 0 ? 40 : 5);
                var before = capture.FrameCount;
                var touched = capture.Update(area);
                foreign += i >= 125 && capture.FrameCount != before ? 1 : 0; // окно теста уже стоит: кадр вызван не им
                if (capture.Latest is null)
                {
                    continue;
                }

                var pixels = ReadArea(graphics, capture, area);
                if (touched || known is null)
                {
                    known = pixels;
                }
                else
                {
                    skipped++;
                    missed += pixels.AsSpan().SequenceEqual(known) ? 0 : 1;
                }
            }

            output.WriteLine($"Признано неизменными: {skipped}, из них ошибочно: {missed}; чужих кадров {foreign} из 25");
            Assert.Equal(0, missed);
            Assert.SkipWhen(skipped == 0 && foreign > 20, "Экран непрерывно меняет другая программа, спокойных кадров нет");
            Assert.True(skipped > 0);
        });
    }

    [Fact]
    public void Поток_оболочки_рисует_панели_и_останавливается()
    {
        // Панели показываются поверх экрана на пару секунд, но края экрана и панель задач не трогаются
        var problems = new List<string>();
        using (var shell = new ShellController(
            new AppSettings(), new SessionJournal(JournalPath), _ => { }, problems.Add, ownsDesktop: false))
        {
            shell.Start();
            Thread.Sleep(3000);
            output.WriteLine($"Кадров за 3 с: {shell.Host.FramesRendered}");
            Assert.True(shell.Host.FramesRendered > 0);
        }

        Assert.Equal(["Оболочка запущена"], problems);
        Assert.True(SessionJournal.Read(JournalPath).IsEmpty);
    }

    [Fact]
    public void Панели_плавно_уходят_с_полного_экрана_и_возвращаются()
    {
        using var shell = new ShellController(
            new AppSettings(), new SessionJournal(JournalPath), _ => { }, _ => { }, ownsDesktop: false);
        shell.Start();
        Eventually(() => shell.Host.FramesRendered > 0, "Панели не появились");
        Thread.Sleep(500);
        bool Shown() => Win32.IsWindowVisible(shell.TopBar.Window.View) && Win32.IsWindowVisible(shell.Dock.Window.View);
        bool Hidden() => !Win32.IsWindowVisible(shell.TopBar.Window.View) && !Win32.IsWindowVisible(shell.Dock.Window.View);
        Assert.True(Shown());

        var clock = Stopwatch.StartNew();
        shell.Host.Post(() => shell.SetFullscreen(true));
        Thread.Sleep(80);
        Assert.True(Shown(), "Панели исчезли рывком");
        Eventually(Hidden, "Панели не ушли с полного экрана");
        output.WriteLine($"Панели ушли за {clock.ElapsedMilliseconds} мс");
        Assert.InRange(clock.ElapsedMilliseconds, 150, 1500);

        shell.Host.Post(() => shell.SetFullscreen(false));
        Eventually(Shown, "Панели не вернулись");
    }

    [Fact]
    public void Dock_уезжает_под_окно_до_низа_экрана_и_возвращается()
    {
        using var shell = new ShellController(
            new AppSettings(), new SessionJournal(JournalPath), _ => { }, _ => { }, ownsDesktop: false);
        shell.Start();
        Eventually(() => shell.Host.FramesRendered > 0, "Панели не появились");
        var screen = shell.Host.Screen;

        // Обычные окна других программ могли закрыть Dock ещё до теста
        var start = new ProcessStartInfo(
            Path.Combine(AppContext.BaseDirectory, "LiquidShell.TestWindow.exe"),
            string.Create(CultureInfo.InvariantCulture, $"{screen.Left} {screen.Bottom - 400} {screen.Width} 410 taskbar"))
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
        };
        Thread.Sleep(1500);
        var hadCover = shell.Dock.Window.Panel.Top >= screen.Bottom;
        using (var program = Process.Start(start)!)
        {
            program.StandardOutput.ReadLine();
            shell.Host.Post(shell.Apps.Refresh);
            Eventually(() => shell.Dock.Window.Panel.Top >= screen.Bottom, "Dock не уехал за край экрана");
            program.Kill();
            program.WaitForExit(3000);
        }

        shell.Host.Post(shell.Apps.Refresh);
        if (hadCover)
        {
            Assert.Skip("На рабочем столе уже открыто развёрнутое окно: возвращение Dock не проверить");
        }

        Eventually(() => shell.Dock.Window.Panel.Bottom < screen.Bottom, "Dock не вернулся");
    }

    [Fact]
    public void Щелчки_по_Dock_и_Launchpad_открывают_программы()
    {
        var problems = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var path = Path.Combine(Environment.SystemDirectory, "charmap.exe");
        var settings = new AppSettings { LiveGlass = false, Shell = new ShellSettings { Pinned = [path] } };
        using var shell = new ShellController(settings, new SessionJournal(JournalPath), _ => { }, problems.Enqueue, ownsDesktop: false);
        shell.Start();
        Eventually(() => shell.Apps.Installed.Count > 0, "Список программ не загрузился");
        Thread.Sleep(1000);

        // Программа, закреплённая в Dock
        Launches("charmap", "Dock", () => Click(shell, shell.Dock, path));

        // Та же программа из Launchpad: сразу после открытия, пока значки ещё загружаются
        shell.Host.Post(shell.ToggleLaunchpad);
        Eventually(() => shell.Launchpad.IsVisible && shell.Host.FramesRendered > 0, "Launchpad не открылся");
        var name = shell.Apps.Installed.First(app => path.Equals(app.Target, StringComparison.OrdinalIgnoreCase)).Name;
        shell.Host.Post(() => shell.Launchpad.Type(name));
        Thread.Sleep(300);
        output.WriteLine($"Ждут загрузки значков: {shell.Apps.PendingIcons}");
        Launches("charmap", "Launchpad", () => Click(shell, shell.Launchpad, 0));
        Eventually(() => !shell.Launchpad.IsOpen, "Launchpad не закрылся");
        foreach (var problem in problems)
        {
            output.WriteLine(problem);
        }

        Assert.DoesNotContain(problems, problem => problem.Contains("шибка", StringComparison.Ordinal) || problem.Contains("не удалась", StringComparison.Ordinal));
    }

    [Fact]
    public void Launchpad_листается_зажатой_кнопкой_и_не_принимает_это_за_щелчок()
    {
        var settings = new AppSettings { LiveGlass = false };
        using var shell = new ShellController(settings, new SessionJournal(JournalPath), _ => { }, _ => { }, ownsDesktop: false);
        shell.Start();
        Eventually(() => shell.Apps.Installed.Count > 0, "Список программ не загрузился");
        shell.Host.Post(shell.ToggleLaunchpad);
        NativePoint? icon = null;
        Eventually(() =>
        {
            shell.Host.Post(() => icon = shell.Launchpad.PointOf(3));
            Thread.Sleep(20);
            return icon is not null;
        }, "Launchpad не открылся");
        Assert.SkipWhen(shell.Launchpad.PageCount < 2, "Все программы помещаются на одну страницу");
        var origin = icon!.Value;

        void Drag(int distance, int steps, int pause)
        {
            Send(shell.Launchpad, Win32.WmLButtonDown, origin);
            for (var i = 1; i <= steps; i++)
            {
                Send(shell.Launchpad, Win32.WmMouseMove, origin with { X = origin.X + (distance * i / steps) });
                Thread.Sleep(pause);
            }

            Send(shell.Launchpad, Win32.WmLButtonUp, origin with { X = origin.X + distance });
            Thread.Sleep(700);
        }

        Drag(-60, 5, 60); // медленно и недалеко: страница возвращается
        Assert.Equal(0, shell.Launchpad.Page);
        Drag(-150, 5, 8); // короткий бросок
        Assert.Equal(1, shell.Launchpad.Page);
        Drag(shell.Host.Screen.Width / 2, 12, 30); // медленно через полэкрана обратно
        Assert.Equal(0, shell.Launchpad.Page);
        Drag(shell.Host.Screen.Width / 3, 6, 10); // раньше первой страницы ничего нет
        Assert.Equal(0, shell.Launchpad.Page);
        Assert.True(shell.Launchpad.IsOpen, "Перетаскивание приняли за щелчок");
    }

    [Fact]
    public void Dock_сворачивает_и_возвращает_окно_и_не_ждёт_зависшую_программу()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "LiquidShell.TestWindow.exe");
        using var program = Process.Start(new ProcessStartInfo(path, "300 200 500 320 taskbar")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
        })!;
        try
        {
            var window = nint.Parse(program.StandardOutput.ReadLine()!, CultureInfo.InvariantCulture);
            var settings = new AppSettings { LiveGlass = false };
            using var shell = new ShellController(settings, new SessionJournal(JournalPath), _ => { }, _ => { }, ownsDesktop: false);
            shell.Start();
            Eventually(() => shell.Apps.OwnerOf(window) is not null, "Окно не появилось в списке программ");
            var key = shell.Apps.OwnerOf(window)!.Id;
            WindowActions.Activate(window);
            Eventually(() => Win32.GetForegroundWindow() == window, "Окно не стало активным");
            for (var round = 0; round < 4; round++)
            {
                Click(shell, shell.Dock, key);
                Eventually(() => Win32.IsIconic(window), $"Щелчок {round} не свернул окно");
                Thread.Sleep(round % 2 == 0 ? 50 : 400);
                output.WriteLine($"Свёрнутое окно осталось передним: {Win32.GetForegroundWindow() == window}");
                Click(shell, shell.Dock, key);
                Eventually(() => !Win32.IsIconic(window) && Win32.GetForegroundWindow() == window, $"Щелчок {round} не вернул окно");
                Thread.Sleep(100);
            }

            // Программа не отвечает: оболочка обязана работать дальше
            program.StandardInput.WriteLine("hang 3000");
            program.StandardOutput.ReadLine();
            Thread.Sleep(100);
            Click(shell, shell.Dock, key);
            Thread.Sleep(50);
            var clock = Stopwatch.StartNew();
            using var answered = new ManualResetEventSlim();
            shell.Host.Post(answered.Set);
            answered.Wait(6000);
            output.WriteLine($"Оболочка ответила через {clock.ElapsedMilliseconds} мс при зависшей программе");
            Assert.True(clock.ElapsedMilliseconds < 500, "Оболочка ждала зависшую программу");
        }
        finally
        {
            program.Kill();
            program.WaitForExit(3000);
        }
    }
    [Fact]
    public void Alt_Tab_переключает_окна_и_показывает_живые_миниатюры()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "LiquidShell.TestWindow.exe");
        List<Process> programs = [];
        try
        {
            var windows = new List<nint>();
            for (var i = 0; i < 2; i++)
            {
                programs.Add(Process.Start(new ProcessStartInfo(path, $"{300 + (i * 60)} 200 500 320 taskbar")
                {
                    UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                })!);
                windows.Add(nint.Parse(programs[i].StandardOutput.ReadLine()!, CultureInfo.InvariantCulture));
            }

            using var shell = new ShellController(new AppSettings(), new SessionJournal(JournalPath), _ => { }, _ => { }, ownsDesktop: false);
            shell.Start();
            Eventually(() => windows.All(window => shell.Apps.OwnerOf(window) is not null), "Окна не появились в списке программ");
            WindowActions.Activate(windows[1]);
            Eventually(() => Win32.GetForegroundWindow() == windows[1], "Окно не стало активным");

            // Быстрое нажатие: панель не успевает появиться
            shell.Host.Post(() =>
            {
                shell.Switcher.Handle(SwitchCommand.Next);
                shell.Switcher.Handle(SwitchCommand.Commit);
            });
            Eventually(() => Win32.GetForegroundWindow() != windows[1], "Быстрый Alt+Tab не переключил окно");
            Assert.False(shell.Switcher.IsVisible);

            // Долгое: оба окна принадлежат одной программе, под значком видны их миниатюры
            WindowActions.Activate(windows[1]);
            Eventually(() => Win32.GetForegroundWindow() == windows[1], "Окно не стало активным");
            shell.Host.Post(() => shell.Switcher.Handle(SwitchCommand.Next));
            Eventually(() => shell.Switcher.IsVisible, "Переключатель не появился");
            shell.Host.Post(() =>
            {
                while (shell.Switcher.Selected != windows[1])
                {
                    shell.Switcher.Handle(SwitchCommand.Next);
                }
            });
            Eventually(() => shell.Switcher.Previews is { IsVisible: true, LiveCount: 2 }, "Миниатюры не появились");
            Assert.Equal(windows[1], Win32.GetForegroundWindow()); // панель не забирает фокус
            shell.Host.Post(() => shell.Switcher.Handle(SwitchCommand.NextWindow));
            shell.Host.Post(() => shell.Switcher.Handle(SwitchCommand.Commit));
            Eventually(() => Win32.GetForegroundWindow() == windows[0], "Не открылось выбранное окно");
            Eventually(() => !shell.Switcher.IsVisible && !shell.Switcher.Previews.IsVisible, "Переключатель не исчез");
            Assert.Equal(0, shell.Switcher.Previews.LiveCount);
        }
        finally
        {
            foreach (var program in programs)
            {
                program.Kill();
                program.WaitForExit(3000);
                program.Dispose();
            }
        }
    }

    [Fact]
    public void Перехватчик_забирает_Alt_Tab_и_Win_A_и_не_мешает_остальному()
    {
        var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var hook = new Native.Shell.KeyboardHook(new Native.Shell.KeyboardActions(
            () => log.Enqueue("Windows"), () => { }, () => Add("Win+A"), command => Add(command.ToString()),
            () => Add("Win+V"), () => Add("Win+N"), key => Add(key.ToString()),
            () => Add("Win+Tab"), () => Add("Пробел")));
        var everything = new Native.Shell.KeyboardOptions(true, true, true, true, true, true, true, true);
        hook.Enable(null);
        hook.Enable(everything); // перехват снимается на время игры и ставится заново
        bool Add(string text)
        {
            log.Enqueue(text);
            return true;
        }

        void Expect(params string[] expected)
        {
            Eventually(() => log.Count >= expected.Length, $"Получено: {string.Join(", ", log)}; ожидалось: {string.Join(", ", expected)}");
            Thread.Sleep(60);
            Assert.Equal(expected, log);
            log.Clear();
        }

        const byte alt = 0x12, tab = 0x09, shift = 0x10, windows = 0x5B;
        Key(alt, true); Key(tab, true); Key(tab, false); Key(tab, true); Key(tab, false);
        Key(shift, true); Key(tab, true); Key(tab, false); Key(shift, false);
        Key(0x28, true); Key(0x28, false); Key(alt, false);
        Expect("Next", "Next", "Previous", "NextWindow", "Commit");

        Key(alt, true); Key(tab, true); Key(tab, false); Key(0x1B, true); Key(0x1B, false); Key(alt, false);
        Expect("Next", "Cancel");

        // Закрыть, закрыть программу, свернуть. Удержание не закрывает окна одно за другим
        Key(alt, true); Key(tab, true); Key(tab, false);
        Key(0x2E, true); Key(0x2E, true); Key(0x2E, true); Key(0x2E, false);
        Key((byte)'Q', true); Key((byte)'Q', false); Key((byte)'H', true); Key((byte)'H', false);
        Key(0x1B, true); Key(0x1B, false); Key(alt, false);
        Expect("Next", "Close", "CloseApp", "Minimize", "Cancel");

        // Alt нажат, пока клавиши были у игры: первый Tab достался Windows, и до отпускания Alt мы не вмешиваемся
        hook.Enable(null);
        Thread.Sleep(60);
        Key(alt, true);
        hook.Enable(everything);
        Thread.Sleep(60);
        Key(tab, true); Key(tab, false); Key(0x1B, true); Key(0x1B, false); Key(alt, false);
        Thread.Sleep(100);
        Assert.Empty(log);
        Key(alt, true); Key(tab, true); Key(tab, false); Key(0x1B, true); Key(0x1B, false); Key(alt, false);
        Expect("Next", "Cancel");

        Key(windows, true); Key((byte)'A', true); Key((byte)'A', true); Key((byte)'A', false); Key(windows, false);
        Expect("Win+A"); // удержание не повторяет действие, и «Windows» отдельно не считается

        Key(windows, true); Key((byte)'V', true); Key((byte)'V', false); Key((byte)'N', true); Key((byte)'N', false); Key(windows, false);
        Expect("Win+V", "Win+N");

        Key(0xAF, true); Key(0xAF, true); Key(0xAF, false); Key(0xAE, true); Key(0xAE, false);
        Key(0xAD, true); Key(0xAD, true); Key(0xAD, false);
        Expect("Up", "Up", "Down", "Mute"); // удержание громкости повторяется, выключение звука — нет

        for (var i = 0; i < 2; i++) // дважды: запущенная у пользователя копия откроет Launchpad и тут же закроет
        {
            Key(windows, true); Key(windows, false);
            Expect("Windows");
            Thread.Sleep(250);
        }

        static void Key(byte key, bool isDown)
        {
            keybd_event(key, 0, isDown ? 0u : 2u, 0);
            Thread.Sleep(15);
        }
    }

    /// <summary>Ждёт запуска программы и закрывает только тот её экземпляр, который появился после щелчка.</summary>
    private void Launches(string name, string source, Action click)
    {
        var before = Process.GetProcessesByName(name).Select(process => process.Id).ToHashSet();
        var clock = Stopwatch.StartNew();
        click();
        Process? started = null;
        Eventually(() => (started = Process.GetProcessesByName(name).FirstOrDefault(process => !before.Contains(process.Id))) is not null, $"{source}: программа не открылась");
        output.WriteLine($"{source}: программа открылась через {clock.ElapsedMilliseconds} мс");
        started!.WaitForInputIdle(3000);
        Thread.Sleep(300); // если закрыть программу раньше, Windows сочтёт сам запуск неудачным
        started.Kill();
        started.WaitForExit(3000);
    }

    /// <summary>Щелчок по области панели. Сообщения идут прямо в окно: настоящая мышь остаётся у пользователя.</summary>
    private static void Click(ShellController shell, GlassPanel panel, object key)
    {
        NativePoint? point = null;
        Eventually(() =>
        {
            shell.Host.Post(() => point = panel.PointOf(key));
            Thread.Sleep(20);
            return point is not null;
        }, $"На панели нет области {key}");
        foreach (var message in (uint[])[Win32.WmMouseMove, Win32.WmLButtonDown, Win32.WmLButtonUp])
        {
            Send(panel, message, point!.Value);
        }
    }

    private static void Send(GlassPanel panel, uint message, NativePoint point)
    {
        Assert.True(GetWindowRect(panel.Window.Input, out var bounds));
        Assert.True(Win32.PostMessage(panel.Window.Input, message, 0, ((point.Y - bounds.Top) << 16) | ((point.X - bounds.Left) & 0xFFFF)));
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out NativeRect bounds);

    private static void Eventually(Func<bool> condition, string message)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(clock.ElapsedMilliseconds < 6000, message);
            Thread.Sleep(10);
        }
    }

    [Fact]
    public void Сторож_возвращает_оформление_после_аварийного_завершения()
    {
        RunSta(() =>
        {
            using var window = TestWindow();
            using var victim = StartVictim();
            StyleWindow(window);

            using var watchdog = StartWatchdog(victim, out _);
            victim.Kill();
            Assert.True(watchdog.WaitForExit(15000), "Сторож не завершился");

            Assert.Equal(0, watchdog.ExitCode);
            Assert.Equal(0, Corner(window.Input));
            Assert.True(SessionJournal.Read(JournalPath).IsEmpty);
        });
    }

    [Fact]
    public void Горячая_клавиша_закрывает_зависший_процесс_и_откатывает_изменения()
    {
        RunSta(() =>
        {
            using var window = TestWindow();
            using var victim = StartVictim(); // не знает о просьбе завершиться, то есть «завис»
            StyleWindow(window);

            using var watchdog = StartWatchdog(victim, out var ownsHotkey);
            if (!ownsHotkey)
            {
                // Нажатие закрыло бы ту копию программы, которой пользуется человек
                victim.Kill();
                watchdog.WaitForExit(15000);
                Assert.Skip("Ctrl+Alt+Shift+R занято другой запущенной программой");
            }

            var clock = Stopwatch.StartNew();
            PressRevertHotkey();
            Assert.True(watchdog.WaitForExit(15000), "Сторож не отреагировал на клавишу");
            output.WriteLine($"Откат зависшей программы: {clock.ElapsedMilliseconds} мс");

            Assert.True(victim.HasExited);
            Assert.Equal(0, Corner(window.Input));
            Assert.True(SessionJournal.Read(JournalPath).IsEmpty);
            Assert.True(Win32.IsWindowVisible(Win32.FindWindowEx(0, 0, "Shell_TrayWnd", null)));
        });
    }

    private void StyleWindow(OverlayWindow window)
    {
        Assert.True(DwmStyler.Apply(window.Input, new WindowStyle(0x00FFFFFF, Backdrop: true), new SessionJournal(JournalPath)));
        Assert.Equal(2, Corner(window.Input));
        Assert.Single(SessionJournal.Read(JournalPath).Windows);
    }

    private static Process StartVictim() =>
        Process.Start(new ProcessStartInfo("ping.exe", "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;

    /// <summary>Запускает настоящий сторож из LiquidShell.exe и ждёт его готовности.</summary>
    private Process StartWatchdog(Process target, out bool ownsHotkey)
    {
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, $@"Local\LiquidShell.{target.Id}.Ready");
        using var busy = new EventWaitHandle(false, EventResetMode.ManualReset, $@"Local\LiquidShell.{target.Id}.HotkeyBusy");
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "LiquidShell.exe")) { UseShellExecute = false };
        start.ArgumentList.Add("--watchdog");
        start.ArgumentList.Add(target.Id.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(target.StartTime.Ticks.ToString(CultureInfo.InvariantCulture));
        start.Environment["LIQUIDSHELL_DATA"] = _folder;
        var process = Process.Start(start)!;
        var signal = WaitHandle.WaitAny([ready, busy], 15000);
        Assert.True(signal != WaitHandle.WaitTimeout, "Сторож не подготовился");
        ownsHotkey = signal == 0;
        return process;
    }

    private static void PressRevertHotkey()
    {
        byte[] keys = [0x11, 0x12, 0x10, (byte)'R']; // Ctrl, Alt, Shift, R
        foreach (var key in keys)
        {
            keybd_event(key, 0, 0, 0);
        }

        foreach (var key in keys.Reverse())
        {
            keybd_event(key, 0, 2, 0);
        }
    }

    private static OverlayWindow TestWindow() => new(
        "LiquidShell.Tests", new NativeRect { Left = 40, Top = 40, Right = 160, Bottom = 160 }, padding: 0, activatable: false);

    private static nint PrimaryMonitor() => Win32.MonitorFromPoint(default, Win32.MonitorDefaultToNearest);

    private static void Fill(GraphicsDevice graphics, CompositionSurface surface)
    {
        graphics.Context.ClearRenderTargetView(surface.Target, new Color4(1f, 0f, 1f, 1f));
        surface.Present();
    }

    private static byte[] ReadLatest(GraphicsDevice graphics, LiveCapture capture) => Read(graphics, capture.Latest!.Value);

    private static byte[] Read(GraphicsDevice graphics, in Backdrop backdrop)
    {
        using var resource = backdrop.View.Resource;
        using var texture = resource.QueryInterface<ID3D11Texture2D>();
        return TexturePixels.Read(graphics, texture);
    }

    private static byte[] ReadArea(GraphicsDevice graphics, LiveCapture capture, NativeRect area)
    {
        var pixels = ReadLatest(graphics, capture);
        var result = new byte[area.Width * area.Height * 4];
        for (var y = 0; y < area.Height; y++)
        {
            var from = (((area.Top + y - capture.Bounds.Top) * capture.Bounds.Width) + area.Left - capture.Bounds.Left) * 4;
            pixels.AsSpan(from, area.Width * 4).CopyTo(result.AsSpan(y * area.Width * 4));
        }

        return result;
    }

    private static int Corner(nint window)
    {
        Marshal.ThrowExceptionForHR(DwmGetWindowAttribute(window, CornerPreference, out var value, sizeof(int)));
        return value;
    }

    private static void Pump(int milliseconds)
    {
        var clock = Stopwatch.StartNew();
        do
        {
            while (Win32.PeekMessage(out var message, 0, 0, 0, 1))
            {
                Win32.DispatchMessage(message);
            }

            Thread.Sleep(1);
        }
        while (clock.ElapsedMilliseconds < milliseconds);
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
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }
    }

    public void Dispose()
    {
        if (Path.Combine(_folder, "log.txt") is var log && File.Exists(log))
        {
            output.WriteLine(File.ReadAllText(log));
        }

        Directory.Delete(_folder, recursive: true);
    }

    [LibraryImport("user32.dll")]
    private static partial void keybd_event(byte key, byte scan, uint flags, nuint extra);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint window, uint attribute, out int value, int size);
}
