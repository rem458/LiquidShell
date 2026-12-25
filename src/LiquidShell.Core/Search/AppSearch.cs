namespace LiquidShell.Core.Search;

/// <summary>Поиск по названиям. Понимает запрос, набранный в чужой раскладке: «сргщьу» найдёт Chrome.</summary>
public static class AppSearch
{
    private const string Latin = "qwertyuiop[]asdfghjkl;'zxcvbnm,.`";
    private const string Cyrillic = "йцукенгшщзхъфывапролджэячсмитьбюё";

    private static readonly char[] Separators = [' ', '-', '_', '.', '(', ')', '/', '+'];

    /// <summary>Насколько название подходит запросу: 0 — не подходит, больше — лучше.</summary>
    public static double Score(string query, string name)
    {
        var direct = ScoreExact(query, name);
        return direct > 0 ? direct : ScoreExact(SwapLayout(query), name) * 0.9;
    }

    /// <summary>Подходящие элементы от лучшего к худшему.</summary>
    public static IEnumerable<T> Find<T>(string query, IEnumerable<T> items, Func<T, string> name) => items
        .Select(item => (Item: item, Score: Score(query, name(item))))
        .Where(found => found.Score > 0)
        .OrderByDescending(found => found.Score)
        .ThenBy(found => name(found.Item).Length)
        .Select(found => found.Item);

    /// <summary>Заменяет символы на те, что стоят на тех же клавишах в другой раскладке.</summary>
    public static string SwapLayout(string text) => string.Create(text.Length, text, (result, source) =>
    {
        for (var i = 0; i < source.Length; i++)
        {
            var symbol = char.ToLowerInvariant(source[i]);
            var latin = Latin.IndexOf(symbol);
            var cyrillic = Cyrillic.IndexOf(symbol);
            result[i] = latin >= 0 ? Cyrillic[latin] : cyrillic >= 0 ? Latin[cyrillic] : symbol;
        }
    });

    private static double ScoreExact(string query, string name)
    {
        query = Normalize(query);
        name = Normalize(name);
        if (query.Length == 0)
        {
            return 0;
        }

        if (name.StartsWith(query, StringComparison.Ordinal))
        {
            return name.Length == query.Length ? 120 : 100;
        }

        var words = name.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        var parts = query.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 0 && parts.All(part => words.Any(word => word.StartsWith(part, StringComparison.Ordinal))))
        {
            return 80;
        }

        var initials = string.Concat(words.Select(word => word[0]));
        if (query.Length > 1 && initials.StartsWith(query, StringComparison.Ordinal))
        {
            return 60;
        }

        return query.Length > 1 && name.Contains(query, StringComparison.Ordinal) ? 40 : 0;
    }

    private static string Normalize(string text) => text.Trim().ToLowerInvariant().Replace('ё', 'е');
}
