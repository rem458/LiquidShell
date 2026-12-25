using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using LiquidShell.App.Setup;
using LiquidShell.App.Shell;
using LiquidShell.Core.Settings;
using LiquidShell.Core.Updates;
using LiquidShell.Native;
using LiquidShell.Native.Shell;
using LiquidShell.Native.Windows;
using Microsoft.Win32;
using Xunit;

namespace LiquidShell.Tests;

/// <summary>Обновление, дела, коды входа и новый буфер. В интернет тесты не выходят.</summary>
public sealed partial class ShellTests
{
    /// <summary>Отвечает вместо GitHub.</summary>
    private sealed class FakeGitHub(string release, byte[] file) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = request.RequestUri!.Host == "api.github.com" ? new StringContent(release) : new ByteArrayContent(file),
            });
    }

    private Updater MakeUpdater(string tag, byte[] file, string? hash = null, long? size = null) => new(
        "example/shell", Path.Combine(_folder, "update"), new Version(2, 0, 0, 0),
        new FakeGitHub(PhraseTests.Json(tag, "sha256:" + (hash ?? Convert.ToHexStringLower(SHA256.HashData(file))), size: size ?? file.Length), file));

    [Fact]
    public async Task Обновление_скачивается_только_целым()
    {
        var file = RandomNumberGenerator.GetBytes(700_000);
        var updater = MakeUpdater("v2.1", file);
        Assert.False(await updater.DownloadAsync()); // сначала нужно узнать, что скачивать
        await updater.CheckAsync(byUser: true);
        Assert.Equal((UpdateStep.Available, new Version(2, 1, 0)), (updater.State.Step, updater.State.Release!.Version));
        Assert.True(await updater.DownloadAsync());
        Assert.Equal(file, File.ReadAllBytes(updater.File));
        updater.DeleteInstalled();

        foreach (var broken in (Updater[])[MakeUpdater("v2.1", file, hash: new string('0', 64)), MakeUpdater("v2.1", file, size: 1000)])
        {
            await broken.CheckAsync(byUser: true);
            Assert.False(await broken.DownloadAsync());
            Assert.Equal(UpdateStep.Failed, broken.State.Step);
            Assert.Empty(Directory.GetFiles(Path.Combine(_folder, "update")));
        }

        foreach (var tag in (string[])["v2.0.0", "v1.9.2"])
        {
            var same = MakeUpdater(tag, file);
            await same.CheckAsync(byUser: true);
            Assert.Equal(UpdateStep.Latest, same.State.Step);
        }

        // Версию, которая не заработала, сами больше не предлагаем
        var failed = MakeUpdater("v2.1", file);
        File.WriteAllText(failed.BadVersionFile, "2.1.0");
        await failed.CheckAsync(byUser: false);
        Assert.Equal(UpdateStep.Latest, failed.State.Step);
        await failed.CheckAsync(byUser: true);
        Assert.Equal(UpdateStep.Available, failed.State.Step);
        Assert.False(new Updater("", _folder, new Version(2, 0)).IsEnabled);
    }

    [Fact]
    public void Неудачное_обновление_возвращает_прежнюю_версию()
    {
        var place = TestPlace();
        var bad = Path.Combine(_folder, "update", "bad-version.txt");
        var patience = TimeSpan.FromSeconds(2);
        var system = Environment.SystemDirectory;
        try
        {
            new Installer(place, OwnFile("LiquidShell.TestWindow.exe")).Install(null, null, _ => { });
            var before = File.ReadAllBytes(place.Program);
            var update = new Installer(place, OwnFile("LiquidShell.exe"));

            // Новая версия сразу закрылась
            Assert.False(Updater.Apply(update, bad, () => Start("cmd.exe", "/c exit 3"), patience));
            Assert.Equal(before, File.ReadAllBytes(place.Program));
            Assert.Equal(update.Current.ToString(), File.ReadAllText(bad));

            // Запустилась, но о готовности не сообщила: её процесс останавливаем
            Process? silent = null;
            Assert.False(Updater.Apply(update, bad, () => silent is null ? Process.GetProcessById((silent = Start("timeout.exe", "/t 30 /nobreak")).Id) : null, patience));
            Assert.True(silent!.HasExited);
            Assert.Equal(before, File.ReadAllBytes(place.Program));

            // Заработала
            Process? good = null;
            Assert.True(Updater.Apply(update, bad, () =>
            {
                Updater.ReportStarted();
                return Process.GetProcessById((good = Start("timeout.exe", "/t 30 /nobreak")).Id);
            }, patience));
            Assert.False(good!.HasExited);
            good.Kill();
            Assert.Equal(File.ReadAllBytes(OwnFile("LiquidShell.exe")), File.ReadAllBytes(place.Program));
            Assert.False(File.Exists(bad));
            Assert.False(File.Exists(place.Program + ".previous"));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(place.Entry, throwOnMissingSubKey: false);
        }

        Process Start(string file, string arguments) =>
            Process.Start(new ProcessStartInfo(Path.Combine(system, file), arguments) { UseShellExecute = false, CreateNoWindow = true })!;
    }

    [Fact]
    public void Дело_добавляется_из_поиска_и_напоминает_о_себе() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var shell = stage.Shell;
        shell.TopBar.Open();
        shell.Search.Open();
        shell.Search.Type("напомни полить цветы завтра в 15:00");
        Assert.Equal("Полить цветы — завтра, 15:00", shell.Search.Titles[0]);
        stage.Snapshot("поиск-дело", shell.TopBar, shell.Search);
        Click(shell.Search, 0);
        var task = Assert.Single(shell.Agenda.Items);
        Assert.Equal((DateTime.Today.AddDays(1).AddHours(15), true), (task.When, task.HasTime));
        Assert.Equal("дело", shell.Island.NoteKey);

        shell.Notifications.Open();
        stage.Snapshot("дела-одно", shell.TopBar, shell.Notifications);
        shell.Agenda.Remind(task.When!.Value.AddSeconds(-1));
        Assert.Equal("дело", shell.Island.NoteKey);
        shell.Agenda.Remind(task.When!.Value);
        Assert.Equal("напоминание", shell.Island.NoteKey);
        shell.Island.Settle();
        stage.Snapshot("напоминание", shell.TopBar, shell.Island);

        Click(shell.Notifications, ("сделано", task.Id));
        Assert.Empty(shell.Agenda.Items);
        shell.Search.Open();
        shell.Search.Type("диск");
        Assert.DoesNotContain(shell.Search.Titles, title => title.Contains('—'));
    });

    [Fact]
    public void Код_входа_показывается_в_острове() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var shell = stage.Shell;
        shell.TopBar.Open();
        shell.Toasts.Show(new StockToast("1", "Банк", "Код подтверждения", "482 913. Никому его не сообщайте", [], false), null);
        Assert.Equal("код", shell.Island.NoteKey);
        shell.Island.Settle();
        stage.Snapshot("код-входа", shell.TopBar, shell.Island);

        shell.Update(settings => settings with { Shell = settings.Shell with { Island = new IslandSettings { Codes = false } } });
        stage.Pump(() => !shell.Host.Settings.Shell.Island.Codes);
        shell.Island.Show(new IslandNote("другое", "", "Другое"));
        shell.Toasts.Show(new StockToast("2", "Банк", "Код подтверждения", "111 222", [], false), null);
        Assert.NotEqual("код", shell.Island.NoteKey);
    });

    [Fact]
    public void Буфер_делится_на_разделы_и_показывает_запись_целиком() => RunSta(() =>
    {
        using var stage = new Stage(this, new AppSettings());
        var panel = stage.Shell.Clipboard;
        panel.Open();
        var now = DateTimeOffset.Now;
        var text = string.Join('\n', Enumerable.Range(1, 200).Select(i => $"строка {i}"));
        panel.SetSample([], [new("1", text, null, now), new("2", "https://example.com/a", null, now), new("3", "#34C759", null, now.AddDays(-1)), new("4", null, null, now.AddDays(-5))]);
        Assert.Equal(4, panel.Count);
        Assert.Equal(text, panel.Preview);
        stage.Snapshot("буфер-текст", panel);
        Click(panel, ("раздел", 2));
        Assert.Equal((1, "https://example.com/a"), (panel.Count, panel.Preview));
        stage.Snapshot("буфер-ссылка", panel);
        Click(panel, ("раздел", 1));
        Assert.Equal(2, panel.Count); // цвет — тоже текст
        Click(panel, ("раздел", 3));
        Assert.Equal((1, ""), (panel.Count, panel.Preview));
        stage.Snapshot("буфер-картинка", panel);
    });

    [Fact]
    public void Перетаскиваемый_текст_собирается() => RunSta(() =>
    {
        var data = FileDrag.CreateText("Привет, мир");
        Assert.NotEqual(0, data);
        var item = (System.Runtime.InteropServices.ComTypes.IDataObject)System.Runtime.InteropServices.Marshal.GetObjectForIUnknown(data);
        try
        {
            Assert.Equal("Привет, мир", new System.Windows.DataObject(item).GetData(System.Windows.DataFormats.UnicodeText));
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.Release(data);
        }
    });

    [Fact]
    public void Цифра_выбирает_программу_в_переключателе() => RunSta(() =>
    {
        RunningApp App(string name, nint window) => new(new InstalledApp(name, name, null), [new TaskWindow(window, name, false, 0)]);
        using var stage = new Stage(this, new AppSettings());
        var switcher = stage.Shell.Switcher;
        switcher.Begin([App("А", 1), App("Б", 2), App("В", 3)], foreground: 1, forward: true);
        switcher.Handle(SwitchCommand.FirstApp + 7); // такой программы нет
        Assert.True(switcher.IsActive);
        Assert.Equal(2, switcher.Selected);
        switcher.Handle(SwitchCommand.FirstApp + 2);
        Assert.False(switcher.IsActive);
        Assert.Equal(3, switcher.Selected);
    });
}
