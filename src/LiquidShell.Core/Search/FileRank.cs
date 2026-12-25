namespace LiquidShell.Core.Search;

/// <summary>Порядок найденных файлов: сначала точнее совпавшие по имени, среди равных — недавние.</summary>
public static class FileRank
{
    /// <summary>Слова запроса, безопасные для условия поиска: служебные знаки заменяют любой символ.</summary>
    public static IReadOnlyList<string> Words(string query) =>
    [
        .. query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(6)
            .Select(word => new string([.. word.Select(symbol => symbol is '\'' or '"' or '%' or '[' or ']' or '*' or '?' ? '_' : symbol)])),
    ];

    /// <summary>0 — имя начинается с запроса, 1 — с него начинается слово, 2 — запрос внутри, 3 — в имени его нет.</summary>
    public static int Score(string query, string name)
    {
        var at = name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase);
        return at == 0 ? 0 : at < 0 ? 3 : char.IsLetterOrDigit(name[at - 1]) ? 2 : 1;
    }

    public static IReadOnlyList<T> Order<T>(string query, IEnumerable<T> files, Func<T, string> name, Func<T, DateTime> modified) =>
        [.. files.OrderBy(file => Score(query, name(file))).ThenByDescending(modified)];
}