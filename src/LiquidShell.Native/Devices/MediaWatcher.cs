using LiquidShell.Core.Media;
using LiquidShell.Native.Shell;
using LiquidShell.Native.Windows;
using Windows.Media.Control;

namespace LiquidShell.Native.Devices;

/// <summary>Песня или видео в проигрывателе, который сообщает Windows о себе.</summary>
/// <param name="Position">Место на момент <paramref name="UpdatedAt"/>.</param>
/// <param name="Duration">Ноль, если длина неизвестна, например у прямого эфира.</param>
public sealed record MediaTrack(
    string Title, string Artist, bool IsPlaying, TimeSpan Position, TimeSpan Duration, DateTimeOffset UpdatedAt, bool CanSeek)
{
    public string Album { get; init; } = "";

    /// <summary>Программа, которая играет: имя файла или идентификатор приложения.</summary>
    public string Source { get; init; } = "";

    /// <summary>Название взято из окна программы: Windows пока знает прежнюю песню, и обложка у неё тоже прежняя.</summary>
    public bool IsFixed { get; init; }

    /// <summary>Место прямо сейчас: проигрыватели сообщают его редко.</summary>
    public TimeSpan CurrentPosition
    {
        get
        {
            var position = IsPlaying ? Position + (DateTimeOffset.Now - UpdatedAt) : Position;
            return position < TimeSpan.Zero ? TimeSpan.Zero : position > Duration ? Duration : position;
        }
    }
}

/// <summary>Откуда берётся песня. Тесты подставляют своё.</summary>
public interface IMediaSource : IDisposable
{
    MediaTrack? Read();

    /// <summary>Обложка или null.</summary>
    IconImage? ReadCover(int size);

    void TogglePlay();

    void Next();

    void Previous();

    void Seek(TimeSpan position);
}

/// <summary>
/// Следит за проигрывателями по событиям Windows, без постоянного опроса.
/// Все методы медленные, вызывать в фоне.
/// </summary>
public sealed class MediaWatcher : IMediaSource
{
    private readonly Action _changed;
    private readonly Lock _gate = new();
    private readonly GlobalSystemMediaTransportControlsSessionManager _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private readonly SpotifyTitle _spotify = new();
    private const string Spotify = "Spotify";

    private nint _spotifyWindow;
    private (string Title, DateTimeOffset Since) _windowSong;
    private bool _isWindowOnly;
    private bool _renew;
    private bool _disposed;

    /// <param name="changed">Сменилась песня, проигрыватель или пауза. Вызывается в чужом потоке.</param>
    public MediaWatcher(Action changed)
    {
        _changed = changed;
        _manager = GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().GetAwaiter().GetResult();
        _manager.CurrentSessionChanged += OnSessionChanged;
        _manager.SessionsChanged += OnSessionsChanged;
        Follow(_manager.GetCurrentSession());
    }

    public MediaTrack? Read()
    {
        var window = ReadSpotifyWindow();
        var sings = _spotify.IsPlaying(false, window, DateTime.UtcNow);
        Choose(sings);
        if (_isWindowOnly)
        {
            return ReadWindowSong(window!);
        }

        if (_session is not { } session)
        {
            return null;
        }

        var isSpotify = IsSpotifySession(session);
        var properties = session.TryGetMediaPropertiesAsync().AsTask().GetAwaiter().GetResult();
        if (string.IsNullOrWhiteSpace(properties?.Title) && !(isSpotify && sings))
        {
            return null;
        }

        // Пока меняется песня, проигрыватель может не ответить ни на один из этих вопросов
        if (session.GetPlaybackInfo() is not { Controls: { } controls } playback || session.GetTimelineProperties() is not { } timeline)
        {
            throw new InvalidOperationException("проигрыватель меняет песню");
        }

        var (title, artist, isFixed) = (properties?.Title?.Trim() ?? "", properties?.Artist?.Trim() ?? "", false);
        if (isSpotify)
        {
            (title, artist, isFixed) = _spotify.Check(title, artist, window);
        }

        return new MediaTrack(
            title, artist,
            IsPlaying(playback) || (isSpotify && sings),
            timeline.Position - timeline.StartTime, timeline.EndTime - timeline.StartTime, timeline.LastUpdatedTime,
            controls.IsPlaybackPositionEnabled)
        {
            Album = isFixed ? "" : properties?.AlbumTitle?.Trim() ?? "", IsFixed = isFixed, Source = session.SourceAppUserModelId ?? "",
        };
    }

    private static bool IsPlaying(GlobalSystemMediaTransportControlsSessionPlaybackInfo? playback) =>
        playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

    private static bool IsSpotifySession(GlobalSystemMediaTransportControlsSession session) =>
        session.SourceAppUserModelId?.Contains(Spotify, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// Выбирает проигрыватель, который звучит. Windows считает главным последний, с которым что-то делали:
    /// после голосового сообщения им остаётся мессенджер, хотя музыка уже играет дальше.
    /// </summary>
    private void Choose(bool spotifySings)
    {
        var sessions = _manager.GetSessions();
        var current = _manager.GetCurrentSession()?.SourceAppUserModelId;
        var players = sessions.Select(item => new PlayerState(
            item.SourceAppUserModelId ?? "", IsPlaying(item.GetPlaybackInfo()) || (spotifySings && IsSpotifySession(item)))).ToList();
        _isWindowOnly = spotifySings && !sessions.Any(IsSpotifySession) && !players.Exists(player => player.IsPlaying);
        var place = PlayerState.Choose(players, current, _session?.SourceAppUserModelId);
        var next = place < 0 ? null : sessions[place];
        if (_renew || next?.SourceAppUserModelId != _session?.SourceAppUserModelId)
        {
            _renew = false;
            Follow(next);
        }
    }

    /// <summary>Spotify играет, но в Windows его нет совсем: знаем только название.</summary>
    private MediaTrack ReadWindowSong(string window)
    {
        if (_windowSong.Title != window)
        {
            _windowSong = (window, DateTimeOffset.Now);
        }

        var (title, artist, _) = _spotify.Check("", "", window);
        return new MediaTrack(title, artist, true, TimeSpan.Zero, TimeSpan.Zero, _windowSong.Since, false) { IsFixed = true, Source = Spotify };
    }

    /// <summary>Заголовок окна с песней; у свёрнутого и спрятанного в трей Spotify он тоже меняется.</summary>
    private string? ReadSpotifyWindow()
    {
        if (_spotifyWindow != 0 && IsSpotify(_spotifyWindow) && WindowActions.Title(_spotifyWindow) is var known && SpotifyTitle.IsSong(known))
        {
            return known;
        }

        foreach (var window in WindowInspector.TopLevelWindows())
        {
            if (WindowActions.Title(window) is var title && SpotifyTitle.IsSong(title) && IsSpotify(window))
            {
                _spotifyWindow = window;
                return title;
            }
        }

        return null;

        static bool IsSpotify(nint window) => string.Equals(WindowInspector.ProcessName(window), "Spotify.exe", StringComparison.OrdinalIgnoreCase);
    }

    public IconImage? ReadCover(int size)
    {
        if (_session?.TryGetMediaPropertiesAsync().AsTask().GetAwaiter().GetResult()?.Thumbnail is not { } picture)
        {
            return null;
        }

        using var stream = picture.OpenReadAsync().AsTask().GetAwaiter().GetResult();
        return stream.Size == 0 ? null : ClipboardHistory.Decode(stream, size, size);
    }

    public void TogglePlay() => Command(0xB3, session => session.TryTogglePlayPauseAsync().AsTask().GetAwaiter().GetResult());

    public void Next() => Command(0xB0, session => session.TrySkipNextAsync().AsTask().GetAwaiter().GetResult());

    public void Previous() => Command(0xB1, session => session.TrySkipPreviousAsync().AsTask().GetAwaiter().GetResult());

    /// <param name="key">Клавиша проигрывателя: она работает и тогда, когда Windows о нём не знает.</param>
    private void Command(byte key, Action<GlobalSystemMediaTransportControlsSession> action)
    {
        if (_isWindowOnly)
        {
            Keyboard.Press(key);
        }
        else if (_session is { } session)
        {
            action(session);
        }
    }

    public void Seek(TimeSpan position) => _session?.TryChangePlaybackPositionAsync(position.Ticks).AsTask().GetAwaiter().GetResult();

    private void OnSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args) => _changed();

    /// <summary>Проигрыватель могли перезапустить: прежняя связь с ним уже не работает.</summary>
    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        _renew = true;
        _changed();
    }

    private void Follow(GlobalSystemMediaTransportControlsSession? session)
    {
        lock (_gate)
        {
            if (_session is { } previous)
            {
                previous.MediaPropertiesChanged -= OnPropertiesChanged;
                previous.PlaybackInfoChanged -= OnPlaybackChanged;
                previous.TimelinePropertiesChanged -= OnTimelineChanged;
            }

            _session = _disposed ? null : session;
            if (_session is { } next)
            {
                next.MediaPropertiesChanged += OnPropertiesChanged;
                next.PlaybackInfoChanged += OnPlaybackChanged;
                next.TimelinePropertiesChanged += OnTimelineChanged;
            }
        }
    }

    private void OnPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) => _changed();

    private void OnPlaybackChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) => _changed();

    private void OnTimelineChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args) => _changed();

    public void Dispose()
    {
        _disposed = true;
        _manager.CurrentSessionChanged -= OnSessionChanged;
        _manager.SessionsChanged -= OnSessionsChanged;
        Follow(null);
    }
}
