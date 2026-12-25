using System.Globalization;
using System.Text.RegularExpressions;

namespace LiquidShell.Core.Agenda;

/// <summary>
/// Понимает английские фразы: «dentist tomorrow at 3pm», «remind me in 2 hours to turn off the oven»,
/// «team call every Monday at 10:30».
/// </summary>
internal static partial class AgendaEnglish
{
    private const string Months =
        @"(?<month>jan(uary)?|feb(ruary)?|mar(ch)?|apr(il)?|may|june?|july?|aug(ust)?|sept?(ember)?|oct(ober)?|nov(ember)?|dec(ember)?)";

    private const string Weekdays = "monday|tuesday|wednesday|thursday|friday|saturday|sunday";

    private static readonly string[] MonthStarts = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    /// <summary>Слова task, event и reminder требуют двоеточия: иначе «Task Manager» и «Event Viewer» стали бы делами.</summary>
    public static bool IsRequest(string query) => Prefix().IsMatch(query);

    public static AgendaDraft? Parse(string query, DateTime now)
    {
        var explicitly = IsRequest(query);
        var text = Prefix().Replace(query, "");
        DateTime? day = null;
        TimeSpan? time = null;
        DateTime? exact = null;
        var repeat = AgendaRepeat.None;
        var part = "";

        Take(Later(), match =>
        {
            var count = match.Groups["half"].Success ? 0.5
                : match.Groups["count"].Success ? double.Parse(match.Groups["count"].Value, CultureInfo.InvariantCulture)
                : 1;
            switch (match.Groups["half"].Success ? "hour" : match.Groups["unit"].Value.ToLowerInvariant())
            {
                case ['m', 'o', ..]:
                    day = now.Date.AddMonths((int)count);
                    break;
                case ['m', ..]:
                    exact = now.AddMinutes(count);
                    break;
                case ['h', ..]:
                    exact = now.AddHours(count);
                    break;
                case ['d', ..]:
                    day = now.Date.AddDays(count);
                    break;
                default:
                    day = now.Date.AddDays(7 * count);
                    break;
            }

            return true;
        });

        // Раньше дня: «tomorrow evening» без слова tomorrow уже не узнать
        Take(PartOfDay(), match =>
        {
            part = match.Groups["part"].Value.ToLowerInvariant();
            return true;
        });
        Take(Every(), match =>
        {
            var name = match.Groups["day"].Value.ToLowerInvariant();
            repeat = name == "day" ? AgendaRepeat.Daily : AgendaRepeat.Weekly;
            if (name is not ("day" or "week"))
            {
                day = Next(name, now);
            }

            return true;
        });
        Take(Relative(), match =>
        {
            var word = match.Value.ToLowerInvariant();
            day ??= now.Date.AddDays(word.Contains("after", StringComparison.Ordinal) ? 2 : word == "tomorrow" ? 1 : 0);
            part = word == "tonight" ? "evening" : part;
            return true;
        });
        Take(NamedDate(), match =>
        {
            var month = Array.FindIndex(MonthStarts, start => match.Groups["month"].Value.StartsWith(start, StringComparison.OrdinalIgnoreCase)) + 1;
            return SetDate(match.Groups["day"].Value, month, match.Groups["year"].Value);
        });
        Take(DottedDate(), match => SetDate(match.Groups["day"].Value, int.Parse(match.Groups["month"].Value, CultureInfo.InvariantCulture), match.Groups["year"].Value));
        Take(SlashedDate(), match =>
        {
            var monthFirst = CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern.TrimStart().StartsWith('M');
            var (month, number) = monthFirst ? (match.Groups["first"].Value, match.Groups["second"].Value) : (match.Groups["second"].Value, match.Groups["first"].Value);
            return SetDate(number, int.Parse(month, CultureInfo.InvariantCulture), match.Groups["year"].Value);
        });
        Take(Weekday(), match =>
        {
            day ??= Next(match.Groups["day"].Value, now);
            return true;
        });
        Take(Clock(), match =>
        {
            if (match.Groups["word"].Success)
            {
                time = TimeSpan.FromHours(match.Groups["word"].Value.StartsWith("n", StringComparison.OrdinalIgnoreCase) ? 12 : 0);
                return true;
            }

            var hourText = match.Groups["hour"].Value;
            var hour = int.Parse(hourText, CultureInfo.InvariantCulture);
            var minute = match.Groups["minute"].Success ? int.Parse(match.Groups["minute"].Value, CultureInfo.InvariantCulture) : 0;
            var half = match.Groups["half"].Value.ToLowerInvariant();
            if (hour > (half.Length > 0 ? 12 : 23) || minute > 59 || (half.Length > 0 && hour == 0))
            {
                return false;
            }

            hour = half switch
            {
                "a" => hour % 12,
                "p" => (hour % 12) + 12,
                _ when hour < 12 && part is "afternoon" or "evening" => hour + 12,
                _ when part.Length == 0 && hourText.Length == 1 && hour is >= 1 and <= 6 => hour + 12, // «at 5» — почти всегда вечер, а не пять утра
                _ => hour,
            };
            time = new TimeSpan(hour, minute, 0);
            return true;
        });
        time ??= part switch
        {
            "morning" => TimeSpan.FromHours(9),
            "afternoon" => TimeSpan.FromHours(13),
            "evening" or "night" => TimeSpan.FromHours(19),
            _ => null,
        };

        return AgendaQuery.Finish(Clean(text), explicitly, exact, day, time, repeat, now);

        void Take(Regex pattern, Func<Match, bool> apply)
        {
            if (pattern.Match(text) is { Success: true } match && apply(match))
            {
                text = text[..match.Index] + " " + text[(match.Index + match.Length)..];
            }
        }

        bool SetDate(string dayText, int month, string yearText)
        {
            if (AgendaQuery.DateOf(dayText, month, yearText, now) is not { } date)
            {
                return false;
            }

            day ??= date;
            return true;
        }
    }

    private static DateTime Next(string name, DateTime now) =>
        AgendaQuery.Next(Enum.GetValues<DayOfWeek>().First(day => day.ToString().StartsWith(name[..3], StringComparison.OrdinalIgnoreCase)), now);

    private static string Clean(string text)
    {
        text = Spaces().Replace(text, " ").Trim(' ', ',', '.', '-', '—', ':');
        for (var before = ""; before != text;)
        {
            before = text;
            text = Loose().Replace(text, "").Trim(' ', ',', '.', '-', '—', ':');
        }

        return text.Length == 0 ? "" : char.ToUpperInvariant(text[0]) + text[1..];
    }

    [GeneratedRegex(@"^\s*((remind(\s+me)?|add\s+(an?\s+)?(task|event|reminder|to-?do)|to-?do)(?!\w)|(task|event|reminder)\s*:)[\s:,—-]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Prefix();

    [GeneratedRegex(@"(?<!\w)in\s+((?<half>half\s+an\s+hour)|((?<count>\d{1,4}(\.\d)?)\s*|an?\s+)(?<unit>minutes?|mins?|m|hours?|hrs?|h|days?|weeks?|months?))(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Later();

    [GeneratedRegex(@"(?<!\w)(every|each)\s+(?<day>day|week|" + Weekdays + @"|mon|tue|wed|thu|fri|sat|sun)(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Every();

    [GeneratedRegex(@"(?<!\w)((the\s+)?day\s+after\s+tomorrow|tomorrow|today|tonight)(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Relative();

    [GeneratedRegex(@"(?<!\w)(on\s+)?((the\s+)?(?<day>\d{1,2})(st|nd|rd|th)?\s+(of\s+)?" + Months + @"|" + Months + @"\s+(the\s+)?(?<day>\d{1,2})(st|nd|rd|th)?)(,?\s+(?<year>20\d{2}))?(?![\w:])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NamedDate();

    [GeneratedRegex(@"(?<![\w.])(on\s+)?(?<day>\d{1,2})\.(?<month>\d{2})(\.(?<year>\d{4}|\d{2}))?(?![\w.]*\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DottedDate();

    [GeneratedRegex(@"(?<![\w/])(on\s+)?(?<first>\d{1,2})/(?<second>\d{1,2})(/(?<year>\d{4}|\d{2}))?(?![\w/])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SlashedDate();

    [GeneratedRegex(@"(?<!\w)((on|next|this)\s+){0,2}(?<day>" + Weekdays + @")(?!\w)|(?<!\w)(on|next|this)\s+(?<day>mon|tues?|wed|thu(rs?)?|fri|sat|sun)(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Weekday();

    /// <summary>Голому числу нужен предлог at: «buy 5 apples» — не пять часов.</summary>
    [GeneratedRegex(@"(?<![\w:])(at\s+)?((?<word>noon|midnight)(?!\w)|(?<hour>\d{1,2})(:(?<minute>\d{2}))?\s*(?<half>[ap])(m(?!\w)|\.m\.?)|(?<hour>\d{1,2}):(?<minute>\d{2})(?![\w:]))|(?<!\w)at\s+(?<hour>\d{1,2})(\s*o['’]?clock)?(?![\w:.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Clock();

    [GeneratedRegex(@"(?<!\w)(in\s+the|this)\s+(?<part>morning|afternoon|evening)(?!\w)|(?<=(tomorrow|today|day)\s+)(?<part>morning|afternoon|evening|night)(?!\w)|(?<!\w)at\s+(?<part>night)(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PartOfDay();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^(to|that|about)(?=\s|$)|(?<=\s)(by|before|until|at)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Loose();
}