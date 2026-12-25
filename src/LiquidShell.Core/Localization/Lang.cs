using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using System.Text.RegularExpressions;

namespace LiquidShell.Core.Localization;

/// <summary>Язык надписей.</summary>
public enum AppLanguage
{
    /// <summary>Как в Windows.</summary>
    Auto,
    Russian,
    English,
}

/// <summary>
/// Язык интерфейса. Надписи в коде написаны по-русски и служат ключами, переводы лежат в en.txt.
/// Часть надписей запоминается при запуске, поэтому после смены языка программа перезапускается.
/// </summary>
public static partial class Lang
{
    private const string Separator = " => ";

    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly ConcurrentDictionary<string, bool> Unknown = [];
    private static volatile FrozenDictionary<string, string>? _words; // null — русский

    public static bool IsRussian => _words is null;

    /// <summary>Правила записи дат и чисел для выбранного языка.</summary>
    public static CultureInfo Culture => IsRussian ? Russian : English;

    /// <summary>Надписи, которых не оказалось в переводе: их проверяют тесты.</summary>
    public static IReadOnlyCollection<string> Missing => [.. Unknown.Keys];

    /// <summary>Все переводы.</summary>
    public static IReadOnlyDictionary<string, string> Words => field ??= Load();

    /// <summary>Выбирает язык. Готовые надписи при этом не меняются, поэтому вызывать нужно до создания окон.</summary>
    public static void Use(AppLanguage language) => _words = WouldBeRussian(language) ? null : (FrozenDictionary<string, string>)Words;

    /// <summary>Станут ли надписи русскими при такой настройке.</summary>
    public static bool WouldBeRussian(AppLanguage language) =>
        language == AppLanguage.Russian || (language == AppLanguage.Auto && IsRussianSystem(CultureInfo.CurrentUICulture));

    /// <summary>Русский подходит и тем, у кого Windows на языке, для которого перевода нет, а русский обычно понятен.</summary>
    internal static bool IsRussianSystem(CultureInfo culture) => culture.TwoLetterISOLanguageName is "ru" or "be" or "uk" or "kk" or "ky" or "tg" or "uz";

    /// <summary>Надпись на выбранном языке.</summary>
    /// <param name="text">Русский текст. После ## — пояснение для перевода, если одно слово переводится по-разному; на экран оно не попадает.</param>
    public static string Tr(string text)
    {
        var words = _words;
        if (words is null)
        {
            return text.IndexOf("##", StringComparison.Ordinal) is > 0 and var at ? text[..at] : text;
        }

        if (words.TryGetValue(text, out var translated))
        {
            return translated;
        }

        Unknown.TryAdd(text, true);
        return text;
    }

    /// <summary>То же для строки с подставленными значениями: ключ — «Версия {0}».</summary>
    public static string Trf(FormattableString text) => string.Format(Culture, Tr(text.Format), text.GetArguments());

    /// <summary>
    /// Дата или время. Образец пишется по-русски («d MMMM, HH:mm»), в английском месяц встаёт перед числом,
    /// а часы идут по 12 или по 24, как выбрано в Windows.
    /// </summary>
    public static string Format(IFormattable value, string pattern)
    {
        if (!IsRussian)
        {
            pattern = pattern.Replace("d MMMM yyyy", "MMMM d, yyyy", StringComparison.Ordinal)
                .Replace("d MMMM", "MMMM d", StringComparison.Ordinal).Replace("d MMM", "MMM d", StringComparison.Ordinal);
            if (CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('h', StringComparison.Ordinal))
            {
                pattern = Hours().Replace(pattern, "h:mm$1 tt");
            }
        }

        return value.ToString(pattern, Culture);
    }

    /// <summary>«70 %», по-английски «70%».</summary>
    /// <param name="share">Доля от 0 до 1.</param>
    public static string Percent(double share) => $"{share * 100:0}" + (IsRussian ? " %" : "%");

    /// <summary>Слово при числе: «1 файл», «3 файла», «12 файлов».</summary>
    public static string Plural(int count, string one, string few, string many) => !IsRussian
        ? Tr(count == 1 ? one : many)
        : (count % 100 is >= 11 and <= 14 ? 0 : count % 10) switch
        {
            1 => one,
            >= 2 and <= 4 => few,
            _ => many,
        };

    private static FrozenDictionary<string, string> Load()
    {
        using var stream = typeof(Lang).Assembly.GetManifestResourceStream("en.txt")!;
        using var reader = new StreamReader(stream);
        var words = new Dictionary<string, string>();
        while (reader.ReadLine() is { } line)
        {
            if (line.IndexOf(Separator, StringComparison.Ordinal) is > 0 and var at && line[0] != '#')
            {
                words.Add(Unescape(line[..at]), Unescape(line[(at + Separator.Length)..]));
            }
        }

        return words.ToFrozenDictionary();
    }

    private static string Unescape(string text) =>
        text.Replace("\\n", "\n", StringComparison.Ordinal).Replace("\\u00A0", "\u00A0", StringComparison.Ordinal);

    [GeneratedRegex("HH?:mm(:ss)?")]
    private static partial Regex Hours();
}