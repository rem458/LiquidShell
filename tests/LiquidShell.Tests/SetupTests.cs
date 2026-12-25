using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LiquidShell.App.Setup;
using LiquidShell.Core.Settings;
using Microsoft.Win32;
using Xunit;

namespace LiquidShell.Tests;

/// <summary>Установка идёт в свою временную папку и свой раздел реестра: программа пользователя не затрагивается.</summary>
public sealed partial class ShellTests
{
    private static string OwnFile(string name) => Path.Combine(AppContext.BaseDirectory, name);

    private SetupPlace TestPlace() => new(
        Path.Combine(_folder, "Программы", "LiquidShell", "LiquidShell.exe"), Path.Combine(_folder, "данные"),
        Path.Combine(_folder, "Пуск", "LiquidShell.lnk"), $@"Software\LiquidShell.Tests\{Guid.NewGuid():N}", IsReal: false);

    [Fact]
    public void Установка_обновление_и_удаление_работают()
    {
        var place = TestPlace();
        try
        {
            var first = new Installer(place, OwnFile("LiquidShell.TestWindow.exe"));
            Assert.Null(first.Installed);
            Assert.Equal(SetupKind.Fresh, SetupWindow.KindOf(first));

            var steps = new List<double>();
            first.Install(new AppSettings { Appearance = AppearanceMode.Dark }, autostart: true, steps.Add);
            Assert.Equal(File.ReadAllBytes(OwnFile("LiquidShell.TestWindow.exe")), File.ReadAllBytes(place.Program));
            Assert.Equal(steps.Order(), steps);
            Assert.Equal(1, steps[^1]);
            Assert.Equal(SetupKind.Repair, SetupWindow.KindOf(first));
            Assert.Equal(AppearanceMode.Dark, new SettingsStore(place.Settings).Load().Appearance);
            Assert.Equal(place.Program, TargetOf(place.Shortcut), ignoreCase: true);
            using (var key = Registry.CurrentUser.OpenSubKey(place.Entry)!)
            {
                Assert.Equal("LiquidShell", key.GetValue("DisplayName"));
                Assert.Equal(first.Current.ToString(3), key.GetValue("DisplayVersion"));
                Assert.Equal($"\"{place.Program}\" --uninstall", key.GetValue("UninstallString"));
            }

            // Обновление из другого файла: программа новая, настройки прежние
            var second = new Installer(place, OwnFile("LiquidShell.exe"));
            Assert.Equal(SetupKind.Update, SetupWindow.KindOf(second));
            second.Install(settings: null, autostart: null, _ => { });
            Assert.Equal(File.ReadAllBytes(OwnFile("LiquidShell.exe")), File.ReadAllBytes(place.Program));
            Assert.Equal(AppearanceMode.Dark, new SettingsStore(place.Settings).Load().Appearance);
            Assert.False(File.Exists(place.Program + ".new"));

            second.Remove(withData: false);
            Assert.False(Directory.Exists(Path.GetDirectoryName(place.Program)));
            Assert.False(File.Exists(place.Shortcut));
            Assert.Null(Registry.CurrentUser.OpenSubKey(place.Entry));
            Assert.True(File.Exists(place.Settings));

            second.Install(settings: null, autostart: null, _ => { });
            second.Remove(withData: true);
            Assert.False(Directory.Exists(place.Data));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(place.Entry, throwOnMissingSubKey: false);
        }

        static string TargetOf(string shortcut)
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            return shell.CreateShortcut(shortcut).TargetPath;
        }
    }

    [Fact]
    public void Удаление_не_трогает_чужие_файлы_в_папке_программы()
    {
        var place = TestPlace();
        try
        {
            var installer = new Installer(place, OwnFile("LiquidShell.TestWindow.exe"));
            installer.Install(settings: null, autostart: null, _ => { });
            var other = Path.Combine(Path.GetDirectoryName(place.Program)!, "моё.txt");
            File.WriteAllText(other, "важное");
            installer.Remove(withData: true);
            Assert.False(File.Exists(place.Program));
            Assert.Equal("важное", File.ReadAllText(other));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(place.Entry, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void Окно_установки_рисуется_на_всех_страницах() => RunSta(() =>
    {
        var place = TestPlace();
        foreach (var mode in (AppearanceMode[])[AppearanceMode.Light, AppearanceMode.Dark])
        {
            var window = new SetupWindow(new Installer(place, Environment.ProcessPath!), SetupKind.Fresh);
            window.Change(settings => settings with { Appearance = mode });
            for (var page = 0; page < window.PageCount; page++)
            {
                window.Open(page);
                Assert.Equal(mode, window.Chosen.Appearance); // выбор не теряется между страницами
                Draw(window, $"{mode}-установка-{page + 1}");
            }

            window.Change(settings => settings with { Shell = settings.Shell with { HideTaskbar = false, Island = settings.Shell.Island with { Black = true } } });
            window.Open(1);
            Draw(window, $"{mode}-установка-чёрный-остров");
            window.Close();
        }

        try
        {
            new Installer(place, OwnFile("LiquidShell.TestWindow.exe")).Install(settings: null, autostart: null, _ => { });
            foreach (var kind in (SetupKind[])[SetupKind.Update, SetupKind.Repair, SetupKind.Remove])
            {
                var window = new SetupWindow(new Installer(place, Environment.ProcessPath!), kind);
                Draw(window, $"установка-{kind}");
                window.Close();
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(place.Entry, throwOnMissingSubKey: false);
        }
    });

    /// <summary>Снимает настоящее окно, открытое за краем экрана.</summary>
    private static void Draw(SetupWindow window, string name)
    {
        if (!window.IsVisible)
        {
            (window.WindowStartupLocation, window.Left, window.Top) = (WindowStartupLocation.Manual, -5000, 0);
            (window.ShowActivated, window.ShowInTaskbar) = (false, false);
            window.Show();
        }

        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 350 || (!window.HasWallpaper && clock.ElapsedMilliseconds < 5000)) // 350 мс — появление страницы
        {
            var frame = new DispatcherFrame();
            window.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
        }

        Assert.True(window.HasWallpaper, "Обои на образце не появились");
        Assert.True(window.Overflow <= 0, $"{name}: страница не помещается, не хватает {window.Overflow:0} пикс.");
        var size = window.RenderSize;
        var background = new DrawingVisual();
        using (var context = background.RenderOpen())
        {
            context.DrawRectangle(window.Background, null, new Rect(size));
        }

        var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(background);
        bitmap.Render((Visual)window.Content);
        SavePng(name, bitmap);
    }
}
