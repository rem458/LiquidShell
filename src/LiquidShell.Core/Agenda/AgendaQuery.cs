using System.Globalization;
using System.Text.RegularExpressions;

namespace LiquidShell.Core.Agenda;

/// <summary>Как часто дело повторяется.</summary>
public enum AgendaRepeat
{
    None,
    Daily,
    Weekly,
}

/// <summary>Разобранная фраза.</summary>
/// <param name="When">Когда; null — дело без срока.</param>
/// <param name="HasTime">Названо ли время, а не только день.</param>
public sealed record AgendaDraft(string Text, DateTime? When, bool HasTime, AgendaRepeat Repeat = AgendaRepeat.None);

/// <summary>
/// Понимает фразы вида «стоматолог завтра в 15:00», «напомни через 2 часа выключить духовку»,
/// «дело купить хлеб», «планёрка каждый понедельник в 10». Английские фразы разбирает <see cref="AgendaEnglish"/>.
/// </summary>
public static partial class AgendaQuery
{
    private static readonly string[] Months =
        ["янв", "фев", "мар", "апр", "ма", "июн", "июл", "авг", "сен", "окт", "ноя", "дек"];

    private static readonly (string Start, DayOfWeek Day)[] Days =
    [
        ("пон", DayOfWeek.Monday), ("пн", DayOfWeek.Monday), ("вт", DayOfWeek.Tuesday), ("ср", DayOfWeek.Wednesday), ("чет", DayOfWeek.Thursday),
        ("чт", DayOfWeek.Thursday), ("пят", DayOfWeek.Friday), ("пт", DayOfWeek.Friday), ("суб", DayOfWeek.Saturday), ("сб", DayOfWeek.Saturday),
        ("вос", DayOfWeek.Sunday), ("вс", DayOfWeek.Sunday),
    ];

    /// <summary>Фраза начинается со слова «напомни», «дело», «задача» или «событие».</summary>
    public static bool IsRequest(string query) => Prefix().IsMatch(query) || AgendaEnglish.IsRequest(query);

    /// <summary>Разбирает фразу. Без вводного слова нужен хотя бы срок, иначе любой запрос стал бы делом.</summary>
    /// <returns>null, если это не дело или не хватает названия.</returns>
    public static AgendaDraft? Parse(string query, DateTime now)
    {
        if (!Cyrillic().IsMatch(query))
        {
            return AgendaEnglish.Parse(query, now);
        }

        var explicitly = IsRequest(query);
        var text = Prefix().Replace(query, "");
        DateTime? day = null;
        TimeSpan? time = null;
        DateTime? exact = null;
        var repeat = AgendaRepeat.None;

        Take(Later(), match =>
        {
            var count = match.Groups["half"].Success ? 0.5 : match.Groups["count"].Success
                ? double.Parse(match.Groups["count"].Value.Replace(',', '.'), CultureInfo.InvariantCulture)
                : 1;
            var unit = match.Groups["half"].Success ? "час" : match.Groups["unit"].Value.ToLowerInvariant();
            if (count > 10000)
            {
                return false;
            }

            switch (unit)
            {
                case ['м', 'и', ..]:
                    exact = now.AddMinutes(count);
                    break;
                case ['ч', ..]:
                    exact = now.AddHours(count);
                    break;
                case ['д', ..]:
                    day = now.Date.AddDays(count);
                    break;
                case ['н', ..]:
                    day = now.Date.AddDays(7 * count);
                    break;
                default:
                    day = now.Date.AddMonths((int)count);
                    break;
            }

            return true;
        });
        Take(Every(), match =>
        {
            var name = match.Groups["day"].Value;
            repeat = name.StartsWith("ден", StringComparison.OrdinalIgnoreCase) || name.StartsWith("дн", StringComparison.OrdinalIgnoreCase) ? AgendaRepeat.Daily : AgendaRepeat.Weekly;
            if (repeat == AgendaRepeat.Weekly && !name.StartsWith("нед", StringComparison.OrdinalIgnoreCase))
            {
                day = Next(name, now);
            }

            return true;
        });
        Take(Relative(), match =>
        {
            day ??= now.Date.AddDays(match.Value.ToLowerInvariant() switch { "сегодня" => 0, "завтра" => 1, _ => 2 });
            return true;
        });
        Take(NamedDate(), match =>
        {
            var month = Array.FindIndex(Months, start => match.Groups["month"].Value.StartsWith(start, StringComparison.OrdinalIgnoreCase)) + 1;
            return SetDate(match.Groups["day"].Value, month, match.Groups["year"].Value);
        });
        Take(NumericDate(), match => SetDate(
            match.Groups["day"].Value, int.Parse(match.Groups["month"].Value, CultureInfo.InvariantCulture), match.Groups["year"].Value));
        Take(Weekday(), match =>
        {
            day ??= Next(match.Groups["day"].Value, now);
            return true;
        });
        Take(Clock(), match =>
        {
            var hour = int.Parse(match.Groups["hour"].Value, CultureInfo.InvariantCulture);
            var minute = match.Groups["minute"].Success ? int.Parse(match.Groups["minute"].Value, CultureInfo.InvariantCulture) : 0;
            var part = match.Groups["part"].Value.ToLowerInvariant();
            if (hour > 23 || minute > 59)
            {
                return false;
            }

            hour = part switch
            {
                ['д', ..] or ['в', ..] when hour < 12 => hour + 12, // «3 часа дня», «7 вечера»
                ['н', ..] when hour == 12 => 0,
                ['н', ..] when hour is > 8 and < 12 => hour + 12,
                _ => hour,
            };
            time = new TimeSpan(hour, minute, 0);
            return true;
        });
        if (time is null)
        {
            Take(PartOfDay(), match =>
            {
                time = TimeSpan.FromHours(match.Value.ToLowerInvariant() switch
                {
                    ['у', ..] => 9,
                    ['д', ..] => 13,
                    ['в', 'е', ..] => 19,
                    _ => 12,
                });
                return true;
            });
        }

        return Finish(Clean(text), explicitly, exact, day, time, repeat, now);

        void Take(Regex pattern, Func<Match, bool> apply)
        {
            if (pattern.Match(text) is { Success: true } match && apply(match))
            {
                text = text[..match.Index] + " " + text[(match.Index + match.Length)..];
            }
        }

        bool SetDate(string dayText, int month, string yearText)
        {
            if (DateOf(dayText, month, yearText, now) is not { } date)
            {
                return false;
            }

            day ??= date;
            return true;
        }
    }

    /// <summary>Собирает дело из того, что удалось понять.</summary>
    internal static AgendaDraft? Finish(string name, bool explicitly, DateTime? exact, DateTime? day, TimeSpan? time, AgendaRepeat repeat, DateTime now)
    {
        if (name.Length == 0 || (!explicitly && exact is null && day is null && time is null))
        {
            return null;
        }

        if (exact is { } moment)
        {
            return new AgendaDraft(name, new DateTime(moment.Year, moment.Month, moment.Day, moment.Hour, moment.Minute, 0), true);
        }

        if (day is null && time is null && repeat == AgendaRepeat.None)
        {
            return new AgendaDraft(name, null, false);
        }

        var date = day ?? now.Date;
        if (time is { } known && date + known <= now && date == now.Date)
        {
            // Это время сегодня уже прошло. Если день назвали прямо, это ошибка в фразе, но завтра всё равно полезнее, чем вчера
            date = date.AddDays(repeat == AgendaRepeat.Weekly ? 7 : 1);
        }

        return new AgendaDraft(name, date + (time ?? TimeSpan.Zero), time is not null, repeat);
    }

    /// <summary>Дата из чисел. Без года — ближайшая; null, если такой не бывает.</summary>
    internal static DateTime? DateOf(string dayText, int month, string yearText, DateTime now)
    {
        var number = int.Parse(dayText, CultureInfo.InvariantCulture);
        var year = yearText.Length > 0 ? int.Parse(yearText, CultureInfo.InvariantCulture) : now.Year;
        year = year < 100 ? year + 2000 : year;
        if (month is < 1 or > 12 || number < 1 || year is < 2000 or > 2100 || number > DateTime.DaysInMonth(year, month))
        {
            return null;
        }

        var date = new DateTime(year, month, number);
        return yearText.Length == 0 && date < now.Date ? date.AddYears(1) : date;
    }

    /// <summary>Срок словами: «завтра, 15:00», «сегодня», «пн, 4 января, 10:00».</summary>
    public static string Describe(DateTime when, bool hasTime, DateTime now)
    {
        var days = (when.Date - now.Date).Days;
        var day = days switch
        {
            0 => Tr("сегодня"),
            1 => Tr("завтра"),
            -1 => Tr("вчера"),
            > 1 and < 7 => when.ToString("dddd", Lang.Culture),
            _ => Lang.Format(when, when.Year == now.Year ? "d MMMM" : "d MMMM yyyy"),
        };
        return hasTime ? $"{day}, {Lang.Format(when, "H:mm")}" : day;
    }

    /// <summary>Ближайший такой день недели, кроме сегодняшнего.</summary>
    private static DateTime Next(string name, DateTime now)
    {
        return Next(Days.First(item => name.StartsWith(item.Start, StringComparison.OrdinalIgnoreCase)).Day, now);
    }

    internal static DateTime Next(DayOfWeek day, DateTime now)
    {
        var ahead = ((int)day - (int)now.DayOfWeek + 7) % 7;
        return now.Date.AddDays(ahead == 0 ? 7 : ahead);
    }

    /// <summary>Убирает то, что осталось от срока: предлоги по краям и лишние пробелы.</summary>
    private static string Clean(string text)
    {
        text = Spaces().Replace(text, " ").Trim(' ', ',', '.', '-', '—', ':');
        for (var before = ""; before != text;)
        {
            before = text;
            text = LoosePreposition().Replace(text, "").Trim(' ', ',', '.', '-', '—', ':');
        }

        return text.Length == 0 ? "" : char.ToUpper(text[0], CultureInfo.GetCultureInfo("ru-RU")) + text[1..];
    }

    [GeneratedRegex(@"^\s*(напомни(ть)?(\s+мне)?|добавь\s+(дело|задачу|событие)|дело|задача|событие)(?!\w)[\s:,—-]*", RegexOptions.IgnoreCase)]
    private static partial Regex Prefix();

    [GeneratedRegex(@"(?<!\w)через\s+((?<half>полчаса|пол\s+часа)|((?<count>\d{1,4}([.,]\d)?)\s*)?(?<unit>минут\w?|мин|час\w{0,2}|ч|дн\w{1,2}|день|недел\w{1,2}|месяц\w{0,2}))(?!\w)", RegexOptions.IgnoreCase)]
    private static partial Regex Later();

    [GeneratedRegex(@"(?<!\w)(кажд\w{2,3}|раз\s+в)\s+(?<day>день|дня|неделю|понедельник|вторник|среду|четверг|пятницу|субботу|воскресенье)(?!\w)", RegexOptions.IgnoreCase)]
    private static partial Regex Every();

    [GeneratedRegex(@"(?<!\w)(сегодня|послезавтра|завтра)(?!\w)", RegexOptions.IgnoreCase)]
    private static partial Regex Relative();

    [GeneratedRegex(@"(?<!\w)(?<day>\d{1,2})\s+(?<month>январ\w|феврал\w|марта?|апрел\w|ма[йя]|июн\w|июл\w|августа?|сентябр\w|октябр\w|ноябр\w|декабр\w)(\s+(?<year>20\d{2})(\s*г(ода|\.)?)?)?(?!\w)", RegexOptions.IgnoreCase)]
    private static partial Regex NamedDate();

    [GeneratedRegex(@"(?<![\w.])(?<day>\d{1,2})\.(?<month>\d{2})(\.(?<year>\d{4}|\d{2}))?(?![\w.]*\d)")]
    private static partial Regex NumericDate();

    [GeneratedRegex(@"(?<!\w)(во?\s+)?((следующ\w+|ближайш\w+)\s+)?(?<day>понедельник|вторник|сред[ау]|четверг|пятниц[ау]|суббот[ау]|воскресенье|(?<=(^|\W)в\s)(пн|вт|ср|чт|пт|сб|вс))(?!\w)", RegexOptions.IgnoreCase)]
    private static partial Regex Weekday();

    /// <summary>Время с двоеточием понятно само, а голому числу нужен предлог: «купить 5 яблок» — не пять часов.</summary>
    [GeneratedRegex(@"(?<![\w:])((в|к|на)\s+)?(?<hour>\d{1,2}):(?<minute>\d{2})(\s*(?<part>утра|дня|вечера|ночи))?(?![\w:])|(?<!\w)(в|к)\s+(?<hour>\d{1,2})(\s*(часа|часов|час|ч))?(\s*(?<part>утра|дня|вечера|ночи))?(?![\w:.]|\s*(минут|дн|руб|шт))", RegexOptions.IgnoreCase)]
    private static partial Regex Clock();

    [GeneratedRegex(@"(?<!\w)(утром|дн[её]м|вечером|в\s+полдень)(?!\w)", RegexOptions.IgnoreCase)]
    private static partial Regex PartOfDay();

    [GeneratedRegex(@"\p{IsCyrillic}")]
    private static partial Regex Cyrillic();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^(в|на|к|о|что|чтобы)(?=\s|$)|(?<=\s)(в|на|к|до)$", RegexOptions.IgnoreCase)]
    private static partial Regex LoosePreposition();
}
