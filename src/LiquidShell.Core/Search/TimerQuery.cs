using System.Globalization;
using System.Text.RegularExpressions;

namespace LiquidShell.Core.Search;

/// <summary>Понимает запрос вида «таймер 10 мин», «таймер 1 ч 30 мин», «таймер 1:30» и «таймер полчаса».</summary>
public static partial class TimerQuery
{
    private static readonly TimeSpan Longest = TimeSpan.FromHours(24);

    /// <summary>Запрос начинается со слова «таймер».</summary>
    public static bool IsTimer(string query) => Prefix().IsMatch(query);

    /// <summary>Начало слова «секундомер».</summary>
    public static bool IsStopwatch(string query) =>
        query.Trim() is { Length: >= 4 } text && ("секундомер".StartsWith(text, StringComparison.OrdinalIgnoreCase) || "stopwatch".StartsWith(text, StringComparison.OrdinalIgnoreCase));

    public static bool TryParse(string query, out TimeSpan length)
    {
        length = default;
        var prefix = Prefix().Match(query);
        if (!prefix.Success)
        {
            return false;
        }

        var text = query[prefix.Length..].Trim();
        text = Extra().Replace(text, " ").Trim();
        var seconds = text.ToLowerInvariant() is "полчаса" or "half an hour" or "half hour" ? 1800 : Clock(text) ?? Units(text);
        if (seconds is not { } known || known < 1 || known > Longest.TotalSeconds)
        {
            return false;
        }

        length = TimeSpan.FromSeconds(Math.Round(known));
        return true;
    }

    /// <summary>Длительность словами: «1 ч 30 мин».</summary>
    public static string Describe(TimeSpan length)
    {
        string[] parts =
        [
            .. new[] { ((int)length.TotalHours, Tr("ч")), (length.Minutes, Tr("мин")), (length.Seconds, Tr("сек")) }
                .Where(part => part.Item1 > 0).Select(part => $"{part.Item1} {part.Item2}"),
        ];
        return parts.Length == 0 ? Tr("0 сек") : string.Join(" ", parts);
    }

    private static double? Clock(string text)
    {
        var match = ClockPattern().Match(text);
        if (!match.Success)
        {
            return null;
        }

        var parts = text.Split(':').Select(part => int.Parse(part, CultureInfo.InvariantCulture)).ToArray();
        return parts.Skip(1).Any(part => part > 59) ? null
            : parts.Length == 3 ? (parts[0] * 3600) + (parts[1] * 60) + parts[2]
            : (parts[0] * 60) + parts[1];
    }

    private static double? Units(string text)
    {
        if (!UnitsPattern().IsMatch(text))
        {
            return null;
        }

        var total = 0.0;
        foreach (Match part in UnitPattern().Matches(text))
        {
            if (!double.TryParse(part.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture, out var value))
            {
                return null;
            }

            total += value * (part.Groups[2].Value.ToLowerInvariant() switch
            {
                ['ч' or 'h', ..] => 3600,
                ['с' or 's', ..] => 1,
                _ => 60, // число без единицы — минуты
            });
        }

        return total;
    }

    [GeneratedRegex(@"^\s*(таймер|timer)(?=\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Prefix();

    /// <summary>Слова, которые ничего не меняют: «таймер на 10 минут», «timer for 1 hour and 5 minutes».</summary>
    [GeneratedRegex(@"^(на|for)\s|\s(и|and)\s", RegexOptions.IgnoreCase)]
    private static partial Regex Extra();

    [GeneratedRegex(@"^\d{1,3}(:\d{2}){1,2}$")]
    private static partial Regex ClockPattern();

    private const string Unit = @"(\d{1,5}(?:[.,]\d{1,2})?)\s*(часов|часа|час|ч|минуты|минуту|минут|мин|м|секунды|секунду|секунд|сек|с|hours|hour|h|minutes|minute|min|m|seconds|second|sec|s)?\.?";

    [GeneratedRegex("^(?>" + Unit + @"\s*)+$", RegexOptions.IgnoreCase)]
    private static partial Regex UnitsPattern();

    [GeneratedRegex(Unit, RegexOptions.IgnoreCase)]
    private static partial Regex UnitPattern();
}