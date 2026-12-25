using LiquidShell.Native.Shell;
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

/// <summary>
/// Следит за проигрывателями по событиям Windows, без постоянного опроса.
/// Все методы медленные, вызывать в фоне.
/// </summary>
public sealed class MediaWatcher : IDisposable
{
    private readonly Action _changed;
    private readonly Lock _gate = new();
    private readonly GlobalSystemMediaTransportControlsSessionManager _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private bool _disposed;

    /// <param name="changed">Сменилась песня, проигрыватель или пауза. Вызывается в чужом потоке.</param>
    public MediaWatcher(Action changed)
    {
        _changed = changed;
        _manager = GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().GetAwaiter().GetResult();
        _manager.CurrentSessionChanged += OnSessionChanged;
        Follow(_manager.GetCurrentSession());
    }

    public MediaTrack? Read()
    {
        if (_session is not { } session)
        {
            return null;
        }

        var properties = session.TryGetMediaPropertiesAsync().AsTask().GetAwaiter().GetResult();
        if (string.IsNullOrWhiteSpace(properties?.Title))
        {
            return null;
        }

        // Пока меняется песня, проигрыватель может не ответить ни на один из этих вопросов
        if (session.GetPlaybackInfo() is not { Controls: { } controls } playback || session.GetTimelineProperties() is not { } timeline)
        {
            throw new InvalidOperationException("проигрыватель меняет песню");
        }

        return new MediaTrack(
            properties.Title.Trim(), properties.Artist?.Trim() ?? "",
            playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
            timeline.Position - timeline.StartTime, timeline.EndTime - timeline.StartTime, timeline.LastUpdatedTime,
            controls.IsPlaybackPositionEnabled)
        {
            Album = properties.AlbumTitle?.Trim() ?? "", Source = session.SourceAppUserModelId ?? "",
        };
    }

    /// <summary>Обложка или null.</summary>
    public IconImage? ReadCover(int size)
    {
        if (_session?.TryGetMediaPropertiesAsync().AsTask().GetAwaiter().GetResult()?.Thumbnail is not { } picture)
        {
            return null;
        }

        using var stream = picture.OpenReadAsync().AsTask().GetAwaiter().GetResult();
        return stream.Size == 0 ? null : ClipboardHistory.Decode(stream, size, size);
    }

    public void TogglePlay() => _session?.TryTogglePlayPauseAsync().AsTask().GetAwaiter().GetResult();

    public void Next() => _session?.TrySkipNextAsync().AsTask().GetAwaiter().GetResult();

    public void Previous() => _session?.TrySkipPreviousAsync().AsTask().GetAwaiter().GetResult();

    public void Seek(TimeSpan position) => _session?.TryChangePlaybackPositionAsync(position.Ticks).AsTask().GetAwaiter().GetResult();

    private void OnSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        Follow(sender.GetCurrentSession());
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
        Follow(null);
    }
}
