namespace LiquidShell.Core.Search;

/// <summary>Сайт, по которому можно искать прямо из строки поиска.</summary>
/// <param name="Name">Название для показа.</param>
/// <param name="Home">Главная страница.</param>
/// <param name="Address">Адрес поиска; {0} — запрос.</param>
/// <param name="Keys">Слова, с которых начинается запрос.</param>
public sealed record SearchSite(string Name, string Home, string Address, params string[] Keys);

/// <summary>Понимает запросы вида «yt котики», «gh terminal», «вики кофе».</summary>
public static class SiteSearch
{
    public static IReadOnlyList<SearchSite> Sites =>
    [
        new("YouTube", "https://www.youtube.com/", "https://www.youtube.com/results?search_query={0}", "yt", "youtube", "ютуб", "ютьюб"),
        new("GitHub", "https://github.com/", "https://github.com/search?type=repositories&q={0}", "gh", "github", "гитхаб"),
        new(Tr("Википедия"), $"https://{Language}.wikipedia.org/", $"https://{Language}.wikipedia.org/w/index.php?search={{0}}", "wiki", "wikipedia", "вики", "википедия"),
        new(Tr("Яндекс"), "https://ya.ru/", "https://yandex.ru/search/?text={0}", "ya", "yandex", "яндекс"),
        new(Tr("Google Картинки"), "https://images.google.com/", "https://www.google.com/search?udm=2&q={0}", "img", "картинки"),
        new(Tr("Google Карты"), "https://www.google.com/maps", "https://www.google.com/maps/search/{0}", "maps", "карта", "карты"),
        new(Tr("Переводчик"), "https://translate.google.com/", $"https://translate.google.com/?sl=auto&tl={Language}&op=translate&text={{0}}", "tr", "translate", "перевод", "переведи"),
        new("Reddit", "https://www.reddit.com/", "https://www.reddit.com/search/?q={0}", "reddit", "реддит"),
        new("Steam", "https://store.steampowered.com/", "https://store.steampowered.com/search/?term={0}", "steam", "стим"),
        new("Ozon", "https://www.ozon.ru/", "https://www.ozon.ru/search/?text={0}", "ozon", "озон"),
        new("Wildberries", "https://www.wildberries.ru/", "https://www.wildberries.ru/catalog/0/search.aspx?search={0}", "wb", "вб"),
    ];

    private static string Language => Lang.IsRussian ? "ru" : "en";

    /// <summary>Разбирает запрос.</summary>
    /// <param name="text">Что искать; пустая строка — набрано только название сайта.</param>
    /// <returns>Сайт или null, если запрос начинается не с него.</returns>
    public static SearchSite? Parse(string query, out string text)
    {
        query = query.Trim();
        var space = query.IndexOf(' ');
        var key = space < 0 ? query : query[..space];
        text = space < 0 ? "" : query[(space + 1)..].Trim();
        return Sites.FirstOrDefault(site => site.Keys.Contains(key, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Адрес, который нужно открыть.</summary>
    public static string AddressOf(SearchSite site, string text) =>
        text.Length == 0 ? site.Home : site.Address.Replace("{0}", Uri.EscapeDataString(text), StringComparison.Ordinal);
}
