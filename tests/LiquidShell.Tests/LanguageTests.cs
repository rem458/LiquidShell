using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using LiquidShell.App.Shell;
using LiquidShell.Core.Agenda;
using LiquidShell.Core.Localization;
using LiquidShell.Core.Safety;
using LiquidShell.Core.Search;
using Xunit;

namespace LiquidShell.Tests;

/// <summary>Язык общий для всей программы, поэтому эти тесты не идут одновременно с другими.</summary>
[CollectionDefinition(nameof(LanguageCollection), DisableParallelization = true)]
public sealed class LanguageCollection;

[Collection(nameof(LanguageCollection))]
public sealed partial class LanguageTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 26, 14, 30, 0); // суббота

    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;

    public LanguageTests()
    {
        Lang.Use(AppLanguage.English);
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
    }

    public void Dispose()
    {
        Lang.Use(AppLanguage.Russian);
        CultureInfo.CurrentCulture = _culture;
    }

    /// <summary>LIQUIDSHELL_LANGUAGE=en: снимки панелей на английском.</summary>
    [ModuleInitializer]
    internal static void ChooseLanguage() =>
        Lang.Use(Environment.GetEnvironmentVariable("LIQUIDSHELL_LANGUAGE") == "en" ? AppLanguage.English : AppLanguage.Russian);

    [Fact]
    public void У_каждой_надписи_есть_перевод_и_лишних_переводов_нет()
    {
        var keys = Keys().ToHashSet();
        Assert.True(keys.Count > 500, $"Найдено надписей: {keys.Count}");
        var missing = keys.Where(key => !Lang.Words.ContainsKey(key)).ToList();
        Assert.True(missing.Count == 0, "Нет перевода:\n" + string.Join('\n', missing));
        Assert.All(Lang.Words.Keys, key => Assert.True(keys.Contains(key) || key == "Ещё", $"Лишний перевод: {key}")); // «Ещё» лежит в константе
    }

    [Fact]
    public void В_переводах_те_же_подстановки_и_нет_русских_букв()
    {
        foreach (var (key, text) in Lang.Words)
        {
            Assert.False(Cyrillic().IsMatch(text), text);
            Assert.Equal(Numbers(key), Numbers(text));
            Assert.DoesNotContain("##", text);
        }

        static string Numbers(string text) => string.Join(' ', Placeholder().Matches(text).Select(match => match.Value[1..2]).Order());
    }

    [Fact]
    public void Надписи_переводятся_а_пояснение_не_видно()
    {
        Assert.Equal("Version 2.2.0 is available. Install it in Settings, About.", Lang.Trf($"Вышла версия {"2.2.0"}. Поставить её можно в настройках, в разделе «О программе»."));
        Assert.Equal(("View", "Style"), (Lang.Tr("Вид"), Lang.Tr("Вид##остров")));
        Assert.Equal(("1 file", "2 files", "21 files"), (Island.FilesText(1), Island.FilesText(2), Island.FilesText(21)));
        Lang.Use(AppLanguage.Russian);
        Assert.Equal(("Вид", "Вид"), (Lang.Tr("Вид"), Lang.Tr("Вид##остров")));
        Assert.Equal(("1 файл", "2 файла", "21 файл"), (Island.FilesText(1), Island.FilesText(2), Island.FilesText(21)));
    }

    [Theory]
    [InlineData("ru-RU", true)]
    [InlineData("uk-UA", true)]
    [InlineData("en-US", false)]
    [InlineData("de-DE", false)]
    public void Язык_берётся_из_Windows(string culture, bool russian) =>
        Assert.Equal(russian, Lang.IsRussianSystem(CultureInfo.GetCultureInfo(culture)));

    [Fact]
    public void Даты_и_время_пишутся_по_английски()
    {
        Assert.Equal("Sat Dec 26  2:30 PM", Lang.Format(Now, "ddd d MMM  HH:mm"));
        Assert.Equal("Saturday, December 26", Lang.Format(Now, "dddd, d MMMM"));
        Assert.Equal("December 26, 2026, 2:30 PM", Lang.Format(Now, "d MMMM yyyy, HH:mm"));
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU"); // часы как выбрано в Windows
        Assert.Equal("14:30", Lang.Format(Now, "H:mm"));
        Lang.Use(AppLanguage.Russian);
        Assert.Equal("26 декабря 2026, 14:30", Lang.Format(Now, "d MMMM yyyy, HH:mm"));
    }

    [Theory]
    [InlineData("dentist tomorrow at 3pm", "Dentist", "2026-12-27 15:00")]
    [InlineData("dentist tomorrow at 3:15 p.m.", "Dentist", "2026-12-27 15:15")]
    [InlineData("remind me in 2 hours to turn off the oven", "Turn off the oven", "2026-12-26 16:30")]
    [InlineData("remind me to call mom in half an hour", "Call mom", "2026-12-26 15:00")]
    [InlineData("remind me in 20 min stretch", "Stretch", "2026-12-26 14:50")]
    [InlineData("call Ann in an hour", "Call Ann", "2026-12-26 15:30")]
    [InlineData("meeting on Monday at 10", "Meeting", "2026-12-28 10:00")]
    [InlineData("lunch next friday at noon", "Lunch", "2027-01-01 12:00")]
    [InlineData("party Dec 31 at 9pm", "Party", "2026-12-31 21:00")]
    [InlineData("exam on January 14th, 2027 at 9:00", "Exam", "2027-01-14 09:00")]
    [InlineData("exam 14 January 09:00", "Exam", "2027-01-14 09:00")]
    [InlineData("tax return 4/15 at 8am", "Tax return", "2027-04-15 08:00")]
    [InlineData("gym at 5", "Gym", "2026-12-26 17:00")]
    [InlineData("gym at 11am", "Gym", "2026-12-27 11:00")]
    [InlineData("movie tonight at 8", "Movie", "2026-12-26 20:00")]
    [InlineData("walk the dog tomorrow morning", "Walk the dog", "2026-12-27 09:00")]
    [InlineData("sync 12am tomorrow", "Sync", "2026-12-27 00:00")]
    [InlineData("standup 18:30", "Standup", "2026-12-26 18:30")]
    public void Английская_фраза_становится_делом(string query, string text, string when)
    {
        var draft = AgendaQuery.Parse(query, Now);
        Assert.NotNull(draft);
        Assert.Equal((text, when, true), (draft.Text, draft.When?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), draft.HasTime));
    }

    [Fact]
    public void Английские_повторы_и_дела_без_срока()
    {
        Assert.Equal(new AgendaDraft("Team call", new DateTime(2026, 12, 28, 10, 30, 0), true, AgendaRepeat.Weekly), AgendaQuery.Parse("team call every Monday at 10:30", Now));
        Assert.Equal(new AgendaDraft("Pills", new DateTime(2026, 12, 27, 9, 0, 0), true, AgendaRepeat.Daily), AgendaQuery.Parse("pills every day at 9am", Now));
        Assert.Equal(new AgendaDraft("Buy milk", null, false), AgendaQuery.Parse("todo buy milk", Now));
        Assert.Equal(new AgendaDraft("Buy 5 apples", null, false), AgendaQuery.Parse("task: buy 5 apples", Now));
        Assert.Equal(new AgendaDraft("Call mom", new DateTime(2026, 12, 28), false), AgendaQuery.Parse("remind me on Dec 28 call mom", Now)); // так начинает фразу кнопка в календаре
    }

    [Theory]
    [InlineData("task manager")]
    [InlineData("event viewer")]
    [InlineData("reminders")]
    [InlineData("todoist")]
    [InlineData("notepad")]
    [InlineData("tomorrow")]
    [InlineData("marvel")]
    [InlineData("sunset")]
    public void Обычный_запрос_не_становится_делом(string query)
    {
        Assert.False(AgendaQuery.IsRequest(query));
        Assert.Null(AgendaQuery.Parse(query, Now));
    }

    [Fact]
    public void Срок_описывается_по_английски()
    {
        Assert.Equal("tomorrow, 3:00 PM", AgendaQuery.Describe(new(2026, 12, 27, 15, 0, 0), true, Now));
        Assert.Equal("Monday", AgendaQuery.Describe(new(2026, 12, 28), false, Now));
        Assert.Equal("January 14, 2027", AgendaQuery.Describe(new(2027, 1, 14), false, Now));
    }

    [Theory]
    [InlineData("timer for 10 minutes", 600)]
    [InlineData("timer 1 hour and 5 min", 3900)]
    [InlineData("timer half an hour", 1800)]
    [InlineData("timer 1:30", 90)]
    public void Английский_таймер_понятен(string query, int seconds)
    {
        Assert.True(TimerQuery.TryParse(query, out var length));
        Assert.Equal(seconds, length.TotalSeconds);
    }

    [Fact]
    public void Таймер_и_сайты_названы_по_английски()
    {
        Assert.Equal("1 h 30 min", TimerQuery.Describe(TimeSpan.FromMinutes(90)));
        var wiki = SiteSearch.Parse("wiki coffee", out var text)!;
        Assert.Equal(("Wikipedia", "https://en.wikipedia.org/w/index.php?search=coffee"), (wiki.Name, SiteSearch.AddressOf(wiki, text)));
    }

    [Fact]
    public void Смена_языка_не_считается_сбоем() => Assert.False(RestartPolicy.IsCrash(RestartPolicy.AgainCode));

    /// <summary>Все надписи из вызовов Tr, Trf и Plural.</summary>
    private static IEnumerable<string> Keys()
    {
        var assembly = typeof(LanguageTests).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith("src/", StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            var source = reader.ReadToEnd();
            foreach (Match match in Markup().Matches(source))
            {
                yield return match.Groups[1].Value.Trim('\'');
            }

            foreach (Match match in Counted().Matches(source))
            {
                yield return match.Groups[1].Value;
                yield return match.Groups[2].Value;
            }

            foreach (Match match in Call().Matches(source))
            {
                yield return ReadKey(source, match.Index + match.Length, match.Value.EndsWith("$\"", StringComparison.Ordinal));
            }
        }
    }

    /// <summary>Читает строку с места после кавычки; подстановки становятся {0}, {1:0}.</summary>
    private static string ReadKey(string source, int at, bool interpolated)
    {
        var key = new StringBuilder();
        for (var number = 0; source[at] != '"'; at++)
        {
            if (source[at] == '\\')
            {
                key.Append(Regex.Unescape(source.Substring(at, source[at + 1] == 'u' ? 6 : 2)));
                at += source[at + 1] == 'u' ? 5 : 1;
            }
            else if (interpolated && source[at] == '{')
            {
                var format = "";
                var depth = 0;
                for (at++; source[at] != '}' || depth > 0; at++)
                {
                    depth += source[at] is '(' or '[' or '{' ? 1 : source[at] is ')' or ']' or '}' ? -1 : 0;
                    if (source[at] == '"')
                    {
                        at = source.IndexOf('"', at + 1);
                    }
                    else if (depth == 0 && source[at] == ':')
                    {
                        var end = source.IndexOf('}', at);
                        format = source[at..end];
                        at = end - 1;
                    }
                }

                key.Append('{').Append(number++).Append(format).Append('}');
            }
            else
            {
                key.Append(source[at]);
            }
        }

        return key.ToString();
    }

    [GeneratedRegex("""(?<!\w)Trf?\(\$?" """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Call();

    [GeneratedRegex("""Plural\(\w+,\s"([^"]+)",\s"[^"]+",\s"([^"]+)"\)""")]
    private static partial Regex Counted();

    [GeneratedRegex(@"\{s:Tr ([^}]+)\}")]
    private static partial Regex Markup();

    [GeneratedRegex(@"\{\d[^}]*\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\p{IsCyrillic}")]
    private static partial Regex Cyrillic();
}