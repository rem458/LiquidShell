using System.Text.RegularExpressions;

namespace LiquidShell.Core.Search;

/// <summary>Понимает запросы «фокус», «фокус 40 мин» и «focus 1 h».</summary>
public static partial class FocusQuery
{
    /// <param name="usual">Длительность, если она не названа.</param>
    public static bool TryParse(string query, TimeSpan usual, out TimeSpan length)
    {
        length = usual;
        var prefix = Prefix().Match(query);
        return prefix.Success && (query[prefix.Length..].Trim() is not { Length: > 0 } rest || TimerQuery.TryParse("timer " + rest, out length));
    }

    [GeneratedRegex(@"^\s*(фокус|focus|помодоро|pomodoro)(?=\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Prefix();
}
