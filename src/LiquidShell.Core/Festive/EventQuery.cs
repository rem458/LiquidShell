using LiquidShell.Core.Agenda;

namespace LiquidShell.Core.Festive;

/// <summary>Своё событие для отсчёта: «экзамен 12 января».</summary>
public static class EventQuery
{
    private static readonly string[] Words = ["отсчёт до", "отсчет до", "отсчёт", "отсчет", "countdown to", "countdown"];

    /// <summary>Разбирает запрос поиска, который начинается со слова «отсчёт».</summary>
    /// <returns>То, что написано после этого слова, или null, если запрос о другом.</returns>
    public static string? Rest(string query)
    {
        var text = query.Trim();
        foreach (var word in Words)
        {
            if (text.StartsWith(word, StringComparison.OrdinalIgnoreCase) && (text.Length == word.Length || text[word.Length] == ' '))
            {
                return text[word.Length..].Trim();
            }
        }

        return null;
    }

    /// <summary>Название и день события. Прошедший день не подходит.</summary>
    public static (string Name, DateOnly Date)? Parse(string text, DateTime now)
    {
        if (AgendaQuery.Parse(text, now) is not { When: { } when, Text: { Length: > 0 } name } || when.Date < now.Date)
        {
            return null;
        }

        return (char.ToUpper(name[0], Lang.Culture) + name[1..], DateOnly.FromDateTime(when));
    }
}
