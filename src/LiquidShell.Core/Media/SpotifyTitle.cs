namespace LiquidShell.Core.Media;

/// <summary>
/// Сверяет песню Spotify с заголовком его окна. Длину новой песни он сообщает Windows сразу, а название — только
/// вместе с обложкой: при плохой связи прежнее название висит минутами. Заголовок «Исполнитель - Песня» меняется сразу.
/// </summary>
public sealed class SpotifyTitle
{
    private const string Dash = " - ";

    /// <summary>Сколько заголовок и Windows должны расходиться: сразу после паузы один из них всегда отстаёт.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);

    private DateTime? _differs;
    private (string Title, string Artist)? _stale;
    private (string Title, string Artist) _real;

    /// <summary>
    /// Звучит ли музыка. Бывает, что Spotify забывает сообщить об этом Windows, но название песни
    /// стоит в заголовке, только пока она играет.
    /// </summary>
    /// <param name="playing">Что знает Windows.</param>
    public bool IsPlaying(bool playing, string? window, DateTime now)
    {
        if (playing || !IsSong(window?.Trim() ?? ""))
        {
            _differs = null;
            return playing;
        }

        _differs ??= now;
        return now - _differs >= Patience;
    }

    /// <param name="title">Название, которое знает Windows.</param>
    /// <param name="artist">Исполнитель, которого знает Windows.</param>
    /// <param name="window">Заголовок окна; на паузе там только имя программы.</param>
    /// <returns>Песня и признак того, что Windows пока знает прежнюю.</returns>
    public (string Title, string Artist, bool IsFixed) Check(string title, string artist, string? window)
    {
        window = window?.Trim() ?? "";
        if (!IsSong(window))
        {
            // На паузе верим тому, что узнали раньше, пока Windows повторяет то же старое название
            return _stale == (title, artist) ? (_real.Title, _real.Artist, true) : Same();
        }

        if (window.EndsWith(Dash + title, StringComparison.OrdinalIgnoreCase))
        {
            return Same();
        }

        var place = window.IndexOf(Dash, StringComparison.Ordinal);
        _stale = (title, artist);
        _real = (window[(place + Dash.Length)..].Trim(), window[..place].Trim());
        return (_real.Title, _real.Artist, true);

        (string, string, bool) Same()
        {
            _stale = null;
            return (title, artist, false);
        }
    }

    /// <summary>Похож ли заголовок на «Исполнитель - Песня».</summary>
    public static bool IsSong(string window) =>
        window.IndexOf(Dash, StringComparison.Ordinal) is > 0 and var place && place + Dash.Length < window.Length;
}
