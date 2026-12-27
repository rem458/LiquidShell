using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using LiquidShell.App.Safety;
using LiquidShell.App.WindowStyling;
using LiquidShell.Core.Rules;
using LiquidShell.Core.Safety;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Windows;
using Xunit;

namespace LiquidShell.Tests;

public sealed class ProcessRulesTests
{
    [Theory]
    [InlineData("game.exe", false)]
    [InlineData("GAME", false)]
    [InlineData("Steam_Overlay.exe", false)]
    [InlineData("notepad.exe", true)]
    [InlineData("game2.exe", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    public void Чёрный_список_пропускает_всё_остальное(string? name, bool allowed) =>
        Assert.Equal(allowed, new ProcessRules(new WindowStyleSettings { Excluded = ["Game", "steam*.exe"] }).Allows(name));

    [Theory]
    [InlineData("notepad.exe", true)]
    [InlineData("game.exe", false)]
    [InlineData(null, false)]
    public void Белый_список_пропускает_только_перечисленное(string? name, bool allowed) =>
        Assert.Equal(allowed, new ProcessRules(new WindowStyleSettings
        {
            Mode = ProcessListMode.Include, Included = ["notepad"], Excluded = ["notepad"],
        }).Allows(name));

    [Fact]
    public void Пустой_белый_список_не_пропускает_ничего() =>
        Assert.False(new ProcessRules(new WindowStyleSettings { Mode = ProcessListMode.Include }).Allows("notepad.exe"));

    [Fact]
    public void Списки_сохраняются_в_настройках_а_пустые_строки_убираются()
    {
        var folder = Directory.CreateTempSubdirectory("liquidshell-tests-").FullName;
        try
        {
            var path = Path.Combine(folder, "settings.json");
            var store = new SettingsStore(path);
            var settings = new AppSettings { Windows = new WindowStyleSettings { Excluded = ["a.exe", "b*"], GlassTitleBar = false } };
            store.Save(settings);
            Assert.Equal(settings, store.Load());

            File.WriteAllText(path, """{ "Windows": { "Mode": 7, "Excluded": [" game.exe ", "", null], "Included": null } }""");
            Assert.Equal(new WindowStyleSettings { Excluded = ["game.exe"] }, store.Load().Windows);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}

/// <summary>
/// Оформление настоящего чужого окна. Действует белый список из одной тестовой
/// программы, поэтому остальные окна на компьютере не меняются.
/// </summary>
[Trait("Вид", "Рабочий стол")]
[Collection("Рабочий стол")]
public sealed unsafe partial class WindowStylingTests(ITestOutputHelper output) : IDisposable
{
    private const string Program = "LiquidShell.TestWindow.exe";

    private readonly string _folder = Directory.CreateTempSubdirectory("liquidshell-tests-").FullName;
    private readonly List<string> _log = [];

    private static WindowStyleSettings OnlyTestWindow { get; } = new() { Mode = ProcessListMode.Include, Included = [Program] };

    private string JournalPath => Path.Combine(_folder, "journal.json");

    [Fact]
    public void Окна_оформляются_при_старте_и_при_появлении_а_потом_возвращаются()
    {
        using var early = new TestProgram();
        using (Start(OnlyTestWindow))
        {
            Eventually(() => Corner(early.Window) == 2, "Открытое заранее окно не оформлено");
            using var late = new TestProgram();
            Eventually(() => Corner(late.Window) == 2, "Новое окно не оформлено");
            Assert.Equal(3, Attribute(late.Window, 38));
            Assert.Equal(2, SessionJournal.Read(JournalPath).Windows.Count);

            late.Send("close");
            Eventually(() => SessionJournal.Read(JournalPath).Windows.Count == 1, "Закрытое окно осталось в журнале");
        }

        Assert.Equal(0, Corner(early.Window));
        Assert.Equal(0, Attribute(early.Window, 38));
        Assert.True(SessionJournal.Read(JournalPath).IsEmpty);
    }

    [Fact]
    public void Под_прозрачными_окнами_стекла_нет_а_наложения_не_оформляются()
    {
        const int mica = 2;
        using var overlay = new TestProgram("overlay");
        using var clear = new TestProgram("clear");
        using var usual = new TestProgram();
        Assert.True(Win32.DwmSetWindowAttribute(clear.Window, 38, mica, sizeof(int)) >= 0);
        using var service = Start(OnlyTestWindow);
        Eventually(() => Corner(usual.Window) == 2 && Corner(clear.Window) == 2, "Обычные окна не оформлены");
        Assert.Equal(3, Attribute(usual.Window, 38));
        Assert.Equal(mica, Attribute(clear.Window, 38)); // остаётся то, что выбрала сама программа
        Assert.Equal((0, 0), (Corner(overlay.Window), Attribute(overlay.Window, 38)));
    }

    [Fact]
    public void Окно_ставшее_прозрачным_после_появления_теряет_стекло()
    {
        using var service = Start(OnlyTestWindow);
        using var program = new TestProgram();
        Eventually(() => Attribute(program.Window, 38) == 3, "Окно не оформлено");
        SetWindowLongPtr(program.Window, -20, Win32.GetWindowLongPtr(program.Window, -20) | 0x00080020);
        Eventually(() => Attribute(program.Window, 38) == 0 && Corner(program.Window) == 0, "Наложение осталось со стеклом");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Возвращается_собственный_вид_программы_а_не_стандартный(bool crash)
    {
        const int smallCorner = 3;
        const int mica = 2;
        using var program = new TestProgram();
        Assert.True(Win32.DwmSetWindowAttribute(program.Window, 33, smallCorner, sizeof(int)) >= 0);
        Assert.True(Win32.DwmSetWindowAttribute(program.Window, 38, mica, sizeof(int)) >= 0);

        var saved = JournalPath + ".saved";
        using (var service = Start(OnlyTestWindow))
        {
            Eventually(() => Corner(program.Window) == 2 && Attribute(program.Window, 38) == 3, "Окно не оформлено");
            service.Update(OnlyTestWindow with { GlassTitleBar = false }); // повторное оформление не портит запись
            Eventually(() => Attribute(program.Window, 38) == 0, "Новое оформление не применилось");
            File.Copy(JournalPath, saved);
        }

        if (crash)
        {
            // Как после сбоя: окно оформлено, а исходный вид известен только журналу
            Assert.True(Win32.DwmSetWindowAttribute(program.Window, 33, 2, sizeof(int)) >= 0);
            Assert.True(Win32.DwmSetWindowAttribute(program.Window, 38, 3, sizeof(int)) >= 0);
            File.Copy(saved, JournalPath, overwrite: true);
            Assert.True(SafeRevert.Run(JournalPath));
        }

        Assert.Equal(smallCorner, Corner(program.Window));
        Assert.Equal(mica, Attribute(program.Window, 38));
    }

    [Fact]
    public void Чужие_программы_не_трогаются_и_настройки_меняются_на_ходу()
    {
        using var program = new TestProgram();
        using var service = Start(OnlyTestWindow with { Included = ["другая-программа.exe"] });
        Thread.Sleep(500);
        Assert.Equal(0, Corner(program.Window));
        Assert.True(SessionJournal.Read(JournalPath).IsEmpty);

        service.Update(OnlyTestWindow);
        Eventually(() => Corner(program.Window) == 2, "Окно не оформлено после смены списка");
        service.Update(OnlyTestWindow with { Enabled = false });
        Eventually(() => Corner(program.Window) == 0, "Окно не возвращено после выключения");
    }

    [Fact]
    public void Полноэкранный_режим_снимает_оформление_и_сообщает_монитор()
    {
        using var program = new TestProgram();
        nint monitor = -1;
        using var service = Start(OnlyTestWindow, value => Volatile.Write(ref monitor, value));
        program.Activate();
        Eventually(() => Corner(program.Window) == 2, "Окно не оформлено");
        WaitForShadow(program, "Под активным окном нет тени");

        program.Send("maximize");
        Eventually(() => !ShadowUnder(program.Window), "Тень осталась под развёрнутым окном");
        Assert.Equal(2, Corner(program.Window)); // развёрнутое окно — ещё не полный экран

        program.Send("fullscreen");
        Eventually(() => Corner(program.Window) == 0, "Полноэкранное окно осталось оформленным");
        Eventually(() => Volatile.Read(ref monitor) == Win32.MonitorFromWindow(program.Window, 2), "Монитор не сообщён");

        program.Send("window");
        Eventually(() => Corner(program.Window) == 2, "Оформление не вернулось");
        Eventually(() => Volatile.Read(ref monitor) == 0, "Полноэкранный режим не снят");
        WaitForShadow(program, "Тень не вернулась");
    }

    [Fact]
    public void Тень_следует_за_окном()
    {
        using var program = new TestProgram();
        using var service = Start(OnlyTestWindow);
        program.Activate();
        WaitForShadow(program, "Под активным окном нет тени");
        program.Send("move 420 330");
        Eventually(() => ShadowUnder(program.Window) && Centered(program.Window), "Тень отстала от окна");

        static bool Centered(nint window)
        {
            Win32.GetWindowRect(Win32.FindWindowEx(0, 0, "LiquidShell.Shadow", null), out var shadow);
            return WindowInspector.TryGetFrame(window, out var frame)
                && shadow.Left + shadow.Right == frame.Left + frame.Right
                && shadow.Top + shadow.Bottom == frame.Top + frame.Bottom;
        }
    }

    private WindowStyleService Start(WindowStyleSettings settings, Action<nint>? fullscreenChanged = null)
    {
        var service = new WindowStyleService(settings, new SessionJournal(JournalPath), text =>
        {
            lock (_log)
            {
                _log.Add(text);
            }
        });
        service.FullscreenChanged += fullscreenChanged;
        return service;
    }

    /// <summary>Видимая тень находится сразу под окном.</summary>
    private static bool ShadowUnder(nint window)
    {
        var shadow = Win32.FindWindowEx(0, 0, "LiquidShell.Shadow", null);
        return shadow != 0 && Win32.IsWindowVisible(shadow) && VisibleAbove(shadow) == window;
    }

    /// <summary>Ближайшее видимое окно выше: между ними бывают невидимые служебные окна.</summary>
    private static nint VisibleAbove(nint window)
    {
        do
        {
            window = GetWindow(window, 3);
        }
        while (window != 0 && !Win32.IsWindowVisible(window));
        return window;
    }

    /// <summary>Ждёт тень. Если фокус забрало другое окно, возвращает его тестовому.</summary>
    private static void WaitForShadow(TestProgram program, string message) => Eventually(
        () =>
        {
            if (Win32.GetForegroundWindow() != program.Window)
            {
                program.Activate();
            }

            return ShadowUnder(program.Window);
        },
        message);

    private static void Eventually(Func<bool> condition, string message)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(clock.ElapsedMilliseconds < 5000, $"{message}. {DescribeShadow()}");
            Thread.Sleep(20);
        }
    }

    /// <summary>Окна вокруг тени: помогает понять, почему проверка не прошла.</summary>
    private static string DescribeShadow()
    {
        var shadow = Win32.FindWindowEx(0, 0, "LiquidShell.Shadow", null);
        var above = shadow == 0 ? 0 : VisibleAbove(shadow);
        return $"Тень 0x{shadow:X}, видна: {Win32.IsWindowVisible(shadow)}, над ней 0x{above:X} "
            + $"({WindowInspector.ProcessName(above)}), активно 0x{Win32.GetForegroundWindow():X}";
    }

    private static int Corner(nint window) => Attribute(window, 33);

    private static int Attribute(nint window, uint attribute)
    {
        int value;
        Marshal.ThrowExceptionForHR(Win32.DwmGetWindowAttribute(window, attribute, &value, sizeof(int)));
        return value;
    }

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
        lock (_log)
        {
            _log.ForEach(output.WriteLine);
            Assert.DoesNotContain(_log, line => line.Contains("Ошибка", StringComparison.Ordinal));
        }
    }

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtr(nint window, int index, nint value);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint window, uint relation);

    [LibraryImport("user32.dll")]
    private static partial void keybd_event(byte key, byte scan, uint flags, nuint extra);

    /// <summary>Отдельный процесс с одним обычным окном.</summary>
    private sealed class TestProgram : IDisposable
    {
        private readonly Process _process;

        public TestProgram(string kind = "")
        {
            _process = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, Program), "200 200 500 320 " + kind)
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            })!;
            Window = nint.Parse(_process.StandardOutput.ReadLine()!, CultureInfo.InvariantCulture);
        }

        public nint Window { get; }

        public void Send(string command)
        {
            _process.StandardInput.WriteLine(command);
            _process.StandardOutput.ReadLine();
        }

        public void Activate()
        {
            // Нажатие Alt разрешает фоновой программе вывести окно вперёд
            keybd_event(0x12, 0, 0, 0);
            keybd_event(0x12, 0, 2, 0);
            Win32.SetForegroundWindow(Window);
            Eventually(() => Win32.GetForegroundWindow() == Window, "Windows не сделала тестовое окно активным");
        }

        public void Dispose()
        {
            if (!_process.HasExited)
            {
                _process.Kill();
                _process.WaitForExit(3000);
            }

            _process.Dispose();
        }
    }
}
