using System.Text.RegularExpressions;

namespace LiquidShell.Core.Media;

/// <summary>Приводит название песни к тому виду, в каком её знают сайты с текстами.</summary>
public static partial class SongName
{
    /// <summary>Без «(feat. …)», «- Remastered 2011» и подобных приписок.</summary>
    public static string Plain(string title) => Tail().Replace(Brackets().Replace(title, ""), "").Trim() is { Length: > 0 } plain ? plain : title.Trim();

    /// <summary>Первый из перечисленных исполнителей.</summary>
    public static string FirstArtist(string artist) => Others().Split(artist)[0].Trim() is { Length: > 0 } first ? first : artist.Trim();

    [GeneratedRegex(@"\s*[\(\[][^\)\]]*\b(feat|ft|with|при уч|remaster|ost|саундтрек|from|из фильма|из сериала|version|edit|explicit|bonus)\b[^\)\]]*[\)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex Brackets();

    [GeneratedRegex(@"\s+-\s+[^-]*\b(remaster(ed)?|single version|album version|radio edit|bonus track|from .+)\b.*$|\s+(feat|ft)\.?\s.+$", RegexOptions.IgnoreCase)]
    private static partial Regex Tail();

    [GeneratedRegex(@"\s*[,;]\s*|\s+(?:feat|ft)\.?\s+", RegexOptions.IgnoreCase)]
    private static partial Regex Others();
}
