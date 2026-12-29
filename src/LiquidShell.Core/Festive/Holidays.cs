using LiquidShell.Core.Settings;

namespace LiquidShell.Core.Festive;

/// <summary>Праздничный календарь: когда идёт снег и сколько осталось до полуночи или своего события.</summary>
public static class Holidays
{
    /// <summary>С этого часа 31 декабря виден отсчёт.</summary>
    public const int EveningHour = 18;

    public static bool IsSeason(DateTime now) => now is { Month: 12, Day: >= 25 } or { Month: 1, Day: <= 8 };

    public static bool IsOn(HolidayMode mode, DateTime now) => mode == HolidayMode.On || (mode == HolidayMode.Auto && IsSeason(now));

    public static TimeSpan UntilNewYear(DateTime now) => new DateTime(now.Year + 1, 1, 1) - now;

    /// <summary>Вечер 31 декабря: самое время для отсчёта.</summary>
    public static bool IsEve(DateTime now) => now is { Month: 12, Day: 31, Hour: >= EveningHour };

    /// <summary>Сколько дней до события; null — его нет или оно прошло.</summary>
    public static int? DaysUntil(DateOnly? date, DateTime now) =>
        date is { } day && day.DayNumber - DateOnly.FromDateTime(now).DayNumber is >= 0 and var left ? left : null;

    /// <summary>«сегодня», «завтра», «через 12 дней».</summary>
    public static string Describe(int days) => days switch
    {
        0 => Tr("сегодня"),
        1 => Tr("завтра"),
        _ => Trf($"через {days} {Plural(days, "день", "дня", "дней")}"),
    };

    /// <summary>Спрашивают ли, сколько осталось до Нового года.</summary>
    public static bool IsNewYearQuestion(string query)
    {
        var text = query.Trim().ToUpperInvariant();
        return text.Length >= 6 && (text.Contains("НОВОГО ГОДА", StringComparison.Ordinal) || text.Contains("НОВЫЙ ГОД", StringComparison.Ordinal)
            || text.Contains("NEW YEAR", StringComparison.Ordinal));
    }
}
