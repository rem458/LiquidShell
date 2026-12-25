using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiquidShell.App.Shell;
using LiquidShell.Core.Imaging;
using LiquidShell.Core.Localization;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Devices;
using LiquidShell.Native.Shell;
using LiquidShell.Native.Windows;
using Xunit;

namespace LiquidShell.Tests;

/// <summary>
/// Картинки для README: нарисованный фон, программы из состава Windows и выдуманные данные.
/// Включаются переменной LIQUIDSHELL_SHOWCASE — это папка, куда их сложить.
/// </summary>
public sealed partial class ShellTests
{
    private static readonly string[] ShowcaseApps =
    [
        "Microsoft.Windows.Explorer", "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App", "Microsoft.Paint_8wekyb3d8bbwe!App",
        "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "Microsoft.WindowsStore_8wekyb3d8bbwe!App",
        "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel",
    ];

    private static string Say(string russian, string english) => Lang.IsRussian ? russian : english;

    [Fact]
    public void Картинки_для_описания() => RunSta(() =>
    {
        var folder = Environment.GetEnvironmentVariable("LIQUIDSHELL_SHOWCASE");
        Assert.SkipUnless(folder is { Length: > 0 }, "Нужны только при обновлении README");
        var wallpaper = Path.Combine(_folder, "фон.png");
        DrawWallpaper(wallpaper);
        Environment.SetEnvironmentVariable("LIQUIDSHELL_SNAPSHOT_IMAGE", wallpaper);
        Environment.SetEnvironmentVariable("LIQUIDSHELL_SNAPSHOTS", folder);

        foreach (var mode in (AppearanceMode[])[AppearanceMode.Dark, AppearanceMode.Light])
        {
            using var stage = new Stage(this, new AppSettings
            {
                Appearance = mode, Shell = new ShellSettings { Pinned = ShowcaseApps, WallpaperTint = false, WeatherCity = "Город", DockFolders = [] },
            });
            var shell = stage.Shell;
            stage.Pump(() => shell.Apps.Running.Count > 0);
            shell.Apps.SetSample([.. ShowcaseApps.Take(3).Select(shell.Apps.Find).OfType<InstalledApp>().Select((app, i) =>
                new RunningApp(app, [new TaskWindow(100 + i, app.Name, false, 0)]))]);
            shell.WeatherNow.SetSample(new WeatherReport(Say("Город", "City"), -4f, 71, true,
                [.. Enumerable.Range(0, 5).Select(i => new WeatherDay(DateOnly.FromDateTime(DateTime.Today).AddDays(i), 71, i - 3f, i - 9f))]));
            shell.TopBar.Tick();
            shell.TopBar.Open();
            shell.TopBar.SetActive(0, Say("Проводник", "File Explorer"));
            shell.Dock.Open();
            var cover = new Pixels(64, 64, [.. Enumerable.Range(0, 64 * 64).SelectMany(i => (byte[])[(byte)(120 + (i / 64 * 2)), 90, (byte)(i % 64 * 4), 255])]);
            shell.Media.SetSample(Lang.IsRussian ? Track() : Track() with { Title = "Song title", Artist = "Artist" }, cover);
            shell.Island.Settle();

            shell.ControlCenter.Open();
            shell.ControlCenter.SetSample(
                new RadioStatus(true, true), new RadioStatus(true, true), new MediaState(Say("Название песни", "Song title"), Say("Исполнитель", "Artist"), true),
                new LoadState(0.34f, 0.58f, 18.4, 31.8), 0.7f, [new("1", Say("Динамики", "Speakers"), true), new("2", Say("Наушники", "Headphones"), false)], []);
            stage.Snapshot($"{mode}-control-center", shell.TopBar, shell.Island, shell.Dock, shell.ControlCenter);
            shell.ControlCenter.Close();

            shell.Clipboard.Open();
            var now = new DateTimeOffset(DateTime.Today.AddHours(14));
            shell.Clipboard.SetSample(
                [new("з", Say("Адрес доставки: ул. Примерная, 12, кв. 34", "Delivery address: 12 Sample Street, Apt 34"), null)],
                [
                    new("1", Say("Стекло преломляет то, что лежит под панелью: обои, окна и видео.\n\nКопируйте что угодно — тексты, ссылки, цвета и картинки. "
                        + "Нужное закрепите, лишнее удалите, а запись целиком видно ещё до вставки.",
                        "Glass refracts whatever is behind a panel: wallpaper, windows and video.\n\nCopy anything: text, links, colors and pictures. "
                        + "Pin what you need, delete the rest, and see the whole item before you paste it."), null, now),
                    new("2", Say("https://learn.microsoft.com/ru-ru/windows/win32/directcomp/", "https://learn.microsoft.com/en-us/windows/win32/directcomp/"), null, now), new("3", "#34C759", null, now.AddDays(-1)),
                    new("4", null, new IconImage(64, 64, cover.Data), now.AddDays(-1)),
                ]);
            shell.Clipboard.Choose(1);
            stage.Snapshot($"{mode}-clipboard", shell.TopBar, shell.Island, shell.Dock, shell.Clipboard);
            shell.Clipboard.Close();

            shell.Agenda.Add(new(Say("Стоматолог", "Dentist"), DateTime.Today.AddDays(1).AddHours(15), true));
            shell.Agenda.Add(new(Say("Сдать отчёт", "Send the report"), DateTime.Today.AddDays(3), false));
            shell.Agenda.Add(new(Say("Купить подарок", "Buy a gift"), null, false));
            Thread.Sleep(3100); // заметка о добавлении уходит с острова
            shell.Island.Refresh();
            shell.Island.Settle();
            shell.Notifications.Open();
            var notepad = shell.Apps.Find(ShowcaseApps[1])!;
            shell.Notifications.SetSample(
            [
                new(1, notepad.Id, Say("Сообщения", "Messages"), Say("Анна", "Anna"), Say("Привет! Во сколько сегодня встречаемся?", "Hi! What time are we meeting today?"), DateTime.Today.AddHours(14)),
                new(2, notepad.Id, Say("Сообщения", "Messages"), Say("Рабочая группа", "Work group"), Say("Олег: отправил новую версию", "Oleg: sent the new version"), DateTime.Today.AddHours(13)),
            ]);
            stage.Snapshot($"{mode}-agenda", shell.TopBar, shell.Island, shell.Dock, shell.Notifications);
            shell.Notifications.Close();

            shell.Search.Open();
            shell.Search.Type(Say("стоматолог завтра в 15:00", "dentist tomorrow at 3pm"));
            stage.Snapshot($"{mode}-search", shell.TopBar, shell.Island, shell.Dock, shell.Search);
        }
    });

    /// <summary>Небо и волны холмов: такой фон можно публиковать.</summary>
    private static void DrawWallpaper(string path)
    {
        const int width = 1920;
        const int height = 1080;
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(new LinearGradientBrush(
                [new(Color.FromRgb(0x1B, 0x2A, 0x6B), 0), new(Color.FromRgb(0x7A, 0x4F, 0xB5), 0.45), new(Color.FromRgb(0xF2, 0x8F, 0x79), 0.8), new(Color.FromRgb(0xFF, 0xD0, 0x9B), 1)],
                90), null, new Rect(0, 0, width, height));
            context.DrawEllipse(new RadialGradientBrush(Color.FromArgb(230, 0xFF, 0xF1, 0xD0), Color.FromArgb(0, 0xFF, 0xC4, 0x9A)), null, new Point(1240, 560), 420, 420);
            (int Color, double Top, double Swing, double Phase)[] hills =
                [(0x8E5AA8, 640, 60, 0.3), (0x6A4597, 720, 80, 1.9), (0x46347F, 810, 70, 3.4), (0x2A2560, 910, 60, 5.2)];
            foreach (var (color, top, swing, phase) in hills)
            {
                var line = Enumerable.Range(0, 97).Select(i => new Point(
                    i * 20, top + (swing * Math.Sin((i * 0.075) + phase)) + (swing * 0.35 * Math.Sin((i * 0.19) + (phase * 2))))).ToList();
                var figure = new PathFigure(new Point(0, height), [new PolyLineSegment(line, false), new LineSegment(new Point(width, height), false)], true);
                context.DrawGeometry(new SolidColorBrush(Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color)), null, new PathGeometry([figure]));
            }
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
