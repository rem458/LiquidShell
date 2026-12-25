namespace LiquidShell.Core.Settings;

/// <summary>Часть суток от одного часа до другого, в том числе через полночь.</summary>
public static class DayPeriod
{
    /// <param name="from">Час начала, входит в промежуток.</param>
    /// <param name="to">Час конца, не входит. Равные часы — пустой промежуток.</param>
    public static bool Contains(DateTime time, int from, int to) =>
        from <= to ? time.Hour >= from && time.Hour < to : time.Hour >= from || time.Hour < to;

    /// <summary>Когда промежуток в последний раз начался или закончился.</summary>
    public static DateTime LastChange(DateTime time, int from, int to)
    {
        var day = time.Date;
        DateTime[] moments = [day.AddHours(from), day.AddHours(to), day.AddDays(-1).AddHours(from), day.AddDays(-1).AddHours(to)];
        return moments.Where(moment => moment <= time).Max();
    }
}