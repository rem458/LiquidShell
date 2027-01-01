using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LiquidShell.Core.Media;
using LiquidShell.Core.Safety;
using LiquidShell.Native.Devices;

namespace LiquidShell.App.Shell;

/// <summary>
/// Тексты песен с метками времени от lrclib.net: без ключа и учётной записи. Отправляются название,
/// исполнитель, альбом и длина песни. Найденное остаётся на диске, и второй раз интернет не нужен.
/// </summary>
/// <param name="get">Читает адрес; null — там ничего нет. Тесты подставляют своё.</param>
internal sealed class LyricsStore(string folder, Func<string, string?> get)
{
    private static readonly HttpClient Client = CreateClient();
    private static readonly TimeSpan AskAgain = TimeSpan.FromDays(7);

    /// <summary>Пометка «такого текста пока нет». До версии 2.5.1 её заменял пустой файл: тогда искали хуже, поэтому он не считается.</summary>
    private const string Nothing = "-";

    /// <summary>Spotify обрезает тишину и переходы, и песня у него бывает короче на несколько секунд.</summary>
    private const double Tolerance = 9;

    /// <returns>Текст с метками; null, если его нет или нет связи.</returns>
    public string? Find(string title, string artist, string album, int seconds) => Look(title, artist, album, seconds).Text;

    /// <returns>Текст с метками и признак того, что спросить не удалось.</returns>
    public (string? Text, bool IsOffline) Look(string title, string artist, string album, int seconds)
    {
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{title}\n{artist}\n{seconds}")))[..32];
        var path = Path.Combine(folder, name + ".lrc");
        if (File.Exists(path) && File.ReadAllText(path) is var known && known.Length > 0
            && (known != Nothing || DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < AskAgain))
        {
            return (known == Nothing ? null : known, false);
        }

        string? text;
        try
        {
            text = Ask(title, artist, album, seconds);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
        {
            return (null, true);
        }

        Directory.CreateDirectory(folder);
        AtomicFile.WriteAllText(path, text ?? Nothing);
        return (text, false);
    }

    private string? Ask(string title, string artist, string album, int seconds)
    {
        var song = $"track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(artist)}";
        var exact = get($"https://lrclib.net/api/get?{song}&album_name={Uri.EscapeDataString(album)}&duration={seconds}");
        if (exact is not null)
        {
            using var document = JsonDocument.Parse(exact);
            if (Synced(document.RootElement) is { } text)
            {
                return text;
            }
        }

        // Альбом часто назван иначе, длина отличается, а в названии бывают приписки
        if (Search(title, artist, seconds) is { } similar)
        {
            return similar;
        }

        var (plain, first) = (SongName.Plain(title), SongName.FirstArtist(artist));
        return plain == title && first == artist ? null : Search(plain, first, seconds);
    }

    /// <summary>Из найденных берёт текст песни, ближайшей по длине.</summary>
    private string? Search(string title, string artist, int seconds)
    {
        if (get($"https://lrclib.net/api/search?track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(artist)}") is not { } found)
        {
            return null;
        }

        using var list = JsonDocument.Parse(found);
        return list.RootElement.EnumerateArray()
            .Select(item => (Text: Synced(item), Gap: Gap(item)))
            .Where(item => item.Text is not null && item.Gap <= Tolerance)
            .OrderBy(item => item.Gap).FirstOrDefault().Text;

        double Gap(JsonElement item) =>
            item.TryGetProperty("duration", out var length) && length.ValueKind == JsonValueKind.Number ? Math.Abs(length.GetDouble() - seconds) : double.MaxValue;
    }

    private static string? Synced(JsonElement song) =>
        song.TryGetProperty("syncedLyrics", out var text) && text.ValueKind == JsonValueKind.String && text.GetString() is { Length: > 0 } lines ? lines : null;

    /// <summary>Читает адрес из интернета.</summary>
    public static string? Download(string address)
    {
        using var response = Client.GetAsync(new Uri(address)).GetAwaiter().GetResult();
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DesktopPlayer/1.0");
        return client;
    }
}

/// <summary>Текст песни, которая сейчас играет.</summary>
internal sealed class SongLyrics
{
    private static readonly string[] Browsers = ["chrome", "msedge", "firefox", "opera", "brave", "browser", "vivaldi", "308046B0AF4A39CB"];

    private readonly ShellController _shell;
    private readonly ShellTimer _delay;
    private ShellTimer? _again;
    private int _tries;
    private (string Title, string Artist, int Seconds)? _song;
    private string _album = "";

    public SongLyrics(ShellController shell)
    {
        _shell = shell;
        _delay = shell.Host.Every(0.8, Load); // песни, которые листают, не запрашиваем
        _delay.Enabled = false;
        shell.Media.Changed += Update;
        if (!shell.Host.IsHeadless)
        {
            Store = new LyricsStore(AppPaths.Lyrics, LyricsStore.Download);
        }
    }

    internal LyricsStore? Store { get; set; }

    /// <summary>Через сколько секунд переспросить: связь могла пропасть на время, например пока подключается VPN.</summary>
    internal double RetryAfter { get; set; } = 12;

    /// <summary>Строки с временем; пусто, если текста нет.</summary>
    public IReadOnlyList<LyricLine> Lines { get; private set; } = [];

    public event Action? Changed;

    /// <summary>Сменилась песня или настройки.</summary>
    public void Update()
    {
        var options = _shell.Host.Settings.Shell.Island;
        (string, string, int)? song = options is { Enabled: true, Music: true, Lyrics: true }
            && _shell.Media.Track is { Artist.Length: > 0, Duration.TotalSeconds: >= 1 and <= 3600 } track && !IsBrowser(track.Source)
                ? (track.Title, track.Artist, (int)Math.Round(track.Duration.TotalSeconds))
                : null;
        if (song == _song)
        {
            return;
        }

        (_song, _album) = (song, _shell.Media.Track?.Album ?? "");
        Set([]);
        _tries = 0;
        StopRetry();
        _delay.Restart();
        _delay.Enabled = song is not null && Store is not null;
    }

    /// <summary>Видео в браузере тоже называет себя песней, но что смотрит пользователь, никому знать не нужно.</summary>
    internal static bool IsBrowser(string source) => Browsers.Any(name => source.Contains(name, StringComparison.OrdinalIgnoreCase));

    internal void SetSample(string text) => Set(Lyrics.Parse(text));

    private void Set(IReadOnlyList<LyricLine> lines)
    {
        if (lines.Count + Lines.Count > 0)
        {
            Lines = lines;
            Changed?.Invoke();
        }
    }

    private void Load()
    {
        _delay.Enabled = false;
        StopRetry();
        if (_song is not { } song || Store is not { } store)
        {
            return;
        }

        var album = _album;
        _shell.Host.Background(() => store.Look(song.Title, song.Artist, album, song.Seconds), found =>
        {
            if (_song != song)
            {
                return;
            }

            Set(Lyrics.Parse(found.Text));
            if (found.IsOffline && ++_tries < 4)
            {
                _again ??= _shell.Host.Every(RetryAfter, Load);
                _again.Restart();
            }
        });
    }

    private void StopRetry()
    {
        if (_again is { } again)
        {
            again.Enabled = false;
        }
    }
}