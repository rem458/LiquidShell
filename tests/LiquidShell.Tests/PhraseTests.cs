using System.IO;
using LiquidShell.Core.Agenda;
using LiquidShell.Core.Rules;
using LiquidShell.Core.Safety;
using LiquidShell.Core.Search;
using LiquidShell.Core.Updates;
using Xunit;

namespace LiquidShell.Tests;

/// <summary>Разбор фраз, буфера, списка программ и выпусков: всё это не трогает Windows.</summary>
public sealed class PhraseTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 26, 12, 0, 0); // суббота
    private readonly string _folder = Directory.CreateTempSubdirectory("liquidshell-phrase-").FullName;

    [Theory]
    [InlineData("стоматолог завтра в 15:00", "Стоматолог", "27.12.2026 15:00", true)]
    [InlineData("напомни через 2 часа выключить духовку", "Выключить духовку", "26.12.2026 14:00", true)]
    [InlineData("кино через полчаса", "Кино", "26.12.2026 12:30", true)]
    [InlineData("дело купить хлеб", "Купить хлеб", null, false)]
    [InlineData("напомни мне позвонить маме в 9", "Позвонить маме", "27.12.2026 9:00", true)]
    [InlineData("встреча 4 января в 10 утра", "Встреча", "04.01.2027 10:00", true)]
    [InlineData("отпуск 15.01.2027", "Отпуск", "15.01.2027 0:00", false)]
    [InlineData("ужин в пт в 7 вечера", "Ужин", "01.01.2027 19:00", true)]
    [InlineData("в воскресенье утром пробежка", "Пробежка", "27.12.2026 9:00", true)]
    [InlineData("событие: концерт 31.12 в 20:30", "Концерт", "31.12.2026 20:30", true)]
    [InlineData("в 18:30 забрать посылку", "Забрать посылку", "26.12.2026 18:30", true)]
    [InlineData("сдать отчёт через неделю", "Сдать отчёт", "02.01.2027 0:00", false)]
    [InlineData("купить 5 яблок завтра", "Купить 5 яблок", "27.12.2026 0:00", false)]
    [InlineData("подарок до 31 декабря", "Подарок", "31.12.2026 0:00", false)]
    public void Фраза_превращается_в_дело(string phrase, string text, string? when, bool hasTime)
    {
        var draft = AgendaQuery.Parse(phrase, Now);
        Assert.NotNull(draft);
        Assert.Equal(text, draft.Text);
        Assert.Equal(when, draft.When?.ToString("dd.MM.yyyy H:mm"));
        Assert.Equal(hasTime, draft.HasTime);
    }

    [Theory]
    [InlineData("купить 5 яблок")]
    [InlineData("диск")]
    [InlineData("завтра")]
    [InlineData("напомни")]
    [InlineData("напомни завтра в 10")]
    [InlineData("дом 2")]
    [InlineData("встреча 31.02")]
    [InlineData("windows 11")]
    [InlineData("деловой костюм")]
    [InlineData("в 25:70")]
    public void Обычный_запрос_не_становится_делом(string phrase) => Assert.Null(AgendaQuery.Parse(phrase, Now));

    [Fact]
    public void Повторы_и_сроки_словами()
    {
        var weekly = AgendaQuery.Parse("планёрка каждый понедельник в 10", Now)!;
        Assert.Equal(("Планёрка", new DateTime(2026, 12, 28, 10, 0, 0), AgendaRepeat.Weekly), (weekly.Text, weekly.When, weekly.Repeat));
        var daily = AgendaQuery.Parse("зарядка каждый день в 7:30", Now)!;
        Assert.Equal(("Зарядка", new DateTime(2026, 12, 27, 7, 30, 0), AgendaRepeat.Daily), (daily.Text, daily.When, daily.Repeat));

        Assert.Equal("сегодня, 18:30", AgendaQuery.Describe(new DateTime(2026, 12, 26, 18, 30, 0), true, Now));
        Assert.Equal("завтра", AgendaQuery.Describe(new DateTime(2026, 12, 27), false, Now));
        Assert.Equal("понедельник, 10:00", AgendaQuery.Describe(new DateTime(2026, 12, 28, 10, 0, 0), true, Now));
        Assert.Equal("4 января 2027", AgendaQuery.Describe(new DateTime(2027, 1, 4), false, Now));
    }

    [Fact]
    public void Список_дел_хранится_напоминает_один_раз_и_переносит_повторы()
    {
        var path = Path.Combine(_folder, "agenda.json");
        var book = new AgendaBook(path);
        book.Add(new AgendaDraft("Без срока", null, false));
        var once = book.Add(new AgendaDraft("Позвонить", Now.AddMinutes(5), true));
        var daily = book.Add(new AgendaDraft("Зарядка", Now.AddDays(-3), true, AgendaRepeat.Daily));
        Assert.Equal(["Зарядка", "Позвонить", "Без срока"], new AgendaBook(path).Items.Select(item => item.Text));

        Assert.Equal(["Зарядка"], book.TakeDue(Now).Select(item => item.Text));
        Assert.Empty(book.TakeDue(Now));
        Assert.Equal(["Позвонить"], book.TakeDue(Now.AddMinutes(5)).Select(item => item.Text));
        Assert.Empty(new AgendaBook(path).TakeDue(Now.AddMinutes(6))); // перезапуск программы не напоминает снова
        Assert.True(book.Items.Single(item => item.Id == once.Id).IsLate(Now.AddMinutes(6)));

        book.Complete(once.Id, Now);
        book.Complete(daily.Id, Now);
        Assert.Equal(["Зарядка", "Без срока"], book.Items.Select(item => item.Text));
        Assert.True(book.Items[0].When >= Now.Date);
        Assert.False(book.Items[0].Reminded);

        File.WriteAllText(path, "[повреждено");
        Assert.Empty(new AgendaBook(path).Items);
        Assert.Equal("[повреждено", File.ReadAllText(path + ".bad"));
    }

    [Fact]
    public void Поиск_по_сайтам_строит_адрес()
    {
        var site = SiteSearch.Parse("Ютуб котики & кофе", out var text);
        Assert.Equal(("YouTube", "котики & кофе"), (site!.Name, text));
        Assert.Equal("https://www.youtube.com/results?search_query=" + Uri.EscapeDataString("котики & кофе"), SiteSearch.AddressOf(site, text));
        Assert.Equal("https://github.com/", SiteSearch.AddressOf(SiteSearch.Parse("gh", out var empty)!, empty));
        Assert.Null(SiteSearch.Parse("ghost", out _));
        Assert.Equal(SiteSearch.Sites.Sum(item => item.Keys.Length), SiteSearch.Sites.SelectMany(item => item.Keys).Distinct().Count());
    }

    [Theory]
    [InlineData("https://www.example.com/страница?a=1", ClipKind.Link)]
    [InlineData("www.example.com", ClipKind.Link)]
    [InlineData("смотри https://example.com", ClipKind.Text)]
    [InlineData("ftp://example.com", ClipKind.Text)]
    [InlineData("#34C759", ClipKind.Color)]
    [InlineData("#fff", ClipKind.Color)]
    [InlineData("#12", ClipKind.Text)]
    [InlineData("", ClipKind.Text)]
    [InlineData(null, ClipKind.Picture)]
    public void Вид_скопированного_определяется(string? text, ClipKind kind) => Assert.Equal(kind, ClipText.KindOf(text));

    [Theory]
    [InlineData("Банк\nКод: 4821. Никому его не сообщайте", "4821")]
    [InlineData("Your verification code is 482 913", "482913")]
    [InlineData("Мессенджер\n12345 — код для входа", "12345")]
    [InlineData("Код 5531 для оплаты 1200 руб", "5531")]
    [InlineData("Покупка 1200 руб. Баланс 48210 руб", null)]
    [InlineData("Заказ 482913 готов", null)]
    [InlineData("Введите код. Карта *4821", null)]
    [InlineData("Встреча в 2026 году", null)]
    [InlineData("Кодекс 1234", null)]
    public void Код_входа_находится_только_рядом_со_словом_код(string text, string? code) => Assert.Equal(code, ClipText.LoginCode(text));

    [Fact]
    public void Цвет_читается_из_короткой_и_полной_записи()
    {
        Assert.Equal(0x34C759, ClipText.ColorOf(" #34C759 "));
        Assert.Equal(0xFFAA00, ClipText.ColorOf("#fa0"));
        Assert.Null(ClipText.ColorOf("#fag"));
        Assert.Equal("example.com", ClipText.HostOf("https://www.example.com/a"));
    }

    [Fact]
    public void Запись_об_удалении_находится_без_путаницы()
    {
        UninstallEntry[] entries =
        [
            new("Редактор", @"C:\Program Files\Editor\", "", @"C:\Program Files\Editor\unins000.exe /SILENT"),
            new("Набор", @"C:\Program Files\Suite", "", "suite.exe"),
            new("Набор: музыка", @"C:\Program Files\Suite\Music", "", "music.exe"),
            new("Чат", "", @"""C:\Apps\Chat\chat.exe"",0", "MsiExec.exe /I{ABC}"),
            new("Двойник", "", "", "a.exe"), new("Двойник", "", "", "b.exe"),
            new("Диск", @"C:\", "", "disk.exe"), new("Без команды", @"C:\Program Files\Empty", "", " "),
        ];
        string? Find(string name, string target) => UninstallEntry.Find(entries, name, target)?.Name;
        Assert.Equal("Редактор", Find("Что-то", @"c:\program files\editor\bin\editor.exe"));
        Assert.Equal("Набор: музыка", Find("Музыка", @"C:\Program Files\Suite\Music\music.exe"));
        Assert.Equal("Чат", Find("Chat", @"C:\Apps\Chat\chat.exe"));
        Assert.Null(Find("Двойник", @"D:\x.exe"));
        Assert.Null(Find("Неизвестная", @"C:\Other\x.exe"));
        Assert.Null(Find("Без команды", @"C:\Program Files\Empty\x.exe"));

        const string file = @"C:\Program Files\Editor\unins000.exe";
        Assert.Equal((file, "/SILENT"), UninstallEntry.Split(file + " /SILENT", path => path == file));
        Assert.Equal((file, "/S /x"), UninstallEntry.Split($"\"{file}\" /S /x", _ => false));
        Assert.Equal(("MsiExec.exe", "/X{ABC}"), UninstallEntry.Split("MsiExec.exe /I{ABC}", _ => false));
    }

    [Fact]
    public void Перезапуск_только_после_сбоя_и_не_по_кругу()
    {
        Assert.True(RestartPolicy.IsCrash(unchecked((int)0xC0000005)));
        Assert.True(RestartPolicy.IsCrash(unchecked((int)0xE0434352)));
        Assert.True(RestartPolicy.IsCrash(RestartPolicy.FailedCode));
        Assert.All([0, 1, -1, unchecked((int)0xC000013A)], code => Assert.False(RestartPolicy.IsCrash(code)));

        var policy = new RestartPolicy(Path.Combine(_folder, "restarts.txt"));
        const int crash = unchecked((int)0xC0000005);
        var hour = TimeSpan.FromHours(1);
        Assert.False(policy.Allow(crash, TimeSpan.FromSeconds(10), Now)); // упала сразу после запуска
        Assert.False(policy.Allow(0, hour, Now));
        Assert.True(policy.Allow(crash, hour, Now));
        Assert.True(policy.Allow(crash, hour, Now.AddMinutes(5)));
        Assert.True(policy.Allow(crash, hour, Now.AddMinutes(10)));
        Assert.False(policy.Allow(crash, hour, Now.AddMinutes(15)));
        Assert.True(policy.Allow(crash, hour, Now.AddMinutes(61)));
    }

    [Fact]
    public void Выпуск_без_контрольной_суммы_не_годится()
    {
        var hash = new string('a', 64);
        var release = Release.Parse(Json("v2.1", $"sha256:{hash.ToUpperInvariant()}"));
        Assert.Equal((new Version(2, 1, 0), hash, 1000L), (release!.Version, release.Sha256, release.Size));
        Assert.Null(Release.Parse(Json("v2.1", "")));
        Assert.Null(Release.Parse(Json("новое", $"sha256:{hash}")));
        Assert.Null(Release.Parse(Json("v2.1", $"sha256:{hash}", address: "https://example.com/LiquidShell.exe")));
        Assert.Null(Release.Parse(Json("v2.1", $"sha256:{hash}", file: "Другое.exe")));
        Assert.Null(Release.Parse("[]"));
        Assert.Null(Release.Parse("не json"));
        Assert.Equal(new Version(3, 0, 0), Release.VersionOf("3"));
    }

    internal static string Json(string tag, string digest, string address = "https://github.com/example/shell/releases/download/v/LiquidShell.exe",
        string file = Release.FileName, long size = 1000) =>
        $$"""
        {"tag_name":"{{tag}}","draft":false,"prerelease":false,"body":"Что нового","html_url":"https://github.com/example/shell/releases/tag/{{tag}}",
         "assets":[{"name":"SHA256.txt","size":5},{"name":"{{file}}","size":{{size}},"digest":"{{digest}}","browser_download_url":"{{address}}"}]}
        """;

    public void Dispose() => Directory.Delete(_folder, recursive: true);
}
