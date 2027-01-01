using System.Numerics;
using System.Runtime.InteropServices;
using LiquidShell.Core.Settings;
using LiquidShell.Native.Devices;
using Vortice.DirectWrite;

namespace LiquidShell.App.Shell;

/// <summary>Что сейчас играет: для строки меню и панели проигрывателя.</summary>
internal sealed class MediaModel(ShellHost host) : IDisposable
{
    private const int CoverSize = 160;
    private const int Attempts = 5;
    /// <summary>О части перемен проигрыватели не сообщают, поэтому изредка сверяемся сами.</summary>
    private const double GuardPeriod = 2.5;

    private static readonly TimeSpan PausedVisible = TimeSpan.FromMinutes(3);

    private IMediaSource? _watcher;
    private DateTime _lastPlayed;
    private bool _enabled;
    private bool _reading;
    private bool _again;
    private int _failures;
    private ShellTimer? _retry;
    private ShellTimer? _recheck;
    private ShellTimer? _guard;

    /// <summary>Открывает источник песен; вызывается в фоне.</summary>
    internal Func<Action, IMediaSource> Connect { get; set; } = changed => new MediaWatcher(changed);

    public MediaTrack? Track { get; private set; }

    public Pixels? Cover { get; private set; }

    /// <summary>Показывать ли песню в строке меню: играет или недавно остановлена.</summary>
    public bool IsVisible => _enabled && Track is { } track && (track.IsPlaying || DateTime.UtcNow - _lastPlayed < PausedVisible);

    public event Action? Changed;

    public void Enable(bool enabled)
    {
        if (_enabled == enabled)
        {
            return;
        }

        _enabled = enabled;
        if (!enabled)
        {
            Release();
            Set(null, null);
            return;
        }

        host.Background(() => Connect(() => host.Post(Refresh)), watcher =>
        {
            if (!_enabled || _watcher is not null)
            {
                watcher.Dispose();
                return;
            }

            _watcher = watcher;
            _guard ??= host.Every(GuardPeriod, Refresh);
            _guard.Restart();
            Refresh();
        });
    }

    public void TogglePlay()
    {
        if (Track is { } track)
        {
            // Значок меняется сразу, не дожидаясь ответа проигрывателя
            Set(track with { IsPlaying = !track.IsPlaying, Position = track.CurrentPosition, UpdatedAt = DateTimeOffset.Now }, Cover);
            Run(watcher => watcher.TogglePlay());
        }
    }

    public void Next() => Run(watcher => watcher.Next());

    public void Previous() => Run(watcher => watcher.Previous());

    public void Seek(TimeSpan position)
    {
        if (Track is { } track)
        {
            Set(track with { Position = position, UpdatedAt = DateTimeOffset.Now }, Cover);
            Run(watcher => watcher.Seek(position));
        }
    }

    /// <summary>Подставляет песню без обращения к Windows: нужно для снимков в тестах.</summary>
    internal void SetSample(MediaTrack? track, Pixels? cover)
    {
        _enabled = true;
        Set(track, cover);
    }

    private void Run(Action<IMediaSource> action)
    {
        if (_watcher is { } watcher)
        {
            host.Background(() => action(watcher));
        }
    }

    /// <summary>События приходят пачками, поэтому частые запросы сливаются в один.</summary>
    private void Refresh()
    {
        if (_watcher is not { } watcher)
        {
            return;
        }

        if (_reading)
        {
            _again = true;
            return;
        }

        _reading = true;
        var (known, cover) = (Track, Cover);
        host.Background(
            () =>
            {
                MediaTrack? track;
                try
                {
                    track = watcher.Read();
                }
                catch (Exception error) when (error is COMException or InvalidOperationException && _failures < Attempts)
                {
                    return (Failed: true, null, null); // песня как раз меняется: переспросим чуть позже
                }

                var isSame = track is not null && cover is not null && track.Title == known?.Title && track.Artist == known.Artist;
                var picture = isSame || track is null or { IsFixed: true } ? null : watcher.ReadCover(CoverSize);
                return (Failed: false, track, isSame ? cover : picture is null ? null : new Pixels(picture.Width, picture.Height, picture.Pixels));
            },
            result =>
            {
                Finish();
                if (_watcher != watcher)
                {
                    return;
                }

                if (result.Failed)
                {
                    _failures++;
                    _retry ??= host.Every(0.4, Retry);
                    _retry.Restart();
                    return;
                }

                _failures = 0;
                if (result.track?.IsFixed == true)
                {
                    // Windows ещё не знает новую песню: дожидаемся обложки
                    _recheck ??= host.Every(1.5, Recheck);
                    _recheck.Restart();
                }

                Set(result.track, result.Item3);
            },
            Finish);

        void Finish()
        {
            _reading = false;
            if (_again)
            {
                _again = false;
                Refresh();
            }
        }
    }

    private void Retry()
    {
        _retry!.Enabled = false;
        Refresh();
    }

    private void Recheck()
    {
        _recheck!.Enabled = false;
        Refresh();
    }

    private void Set(MediaTrack? track, Pixels? cover)
    {
        if (track?.IsPlaying == true || Track?.IsPlaying == true)
        {
            _lastPlayed = DateTime.UtcNow;
        }

        if (cover != Cover && Cover is { } old)
        {
            host.Canvas.Forget(old);
        }

        if (track != Track || cover != Cover)
        {
            (Track, Cover) = (track, cover);
            Changed?.Invoke();
        }
    }

    private void Release()
    {
        if (_guard is { } guard)
        {
            guard.Enabled = false;
        }

        if (_watcher is { } watcher)
        {
            _watcher = null;
            Task.Run(watcher.Dispose);
        }
    }

    public void Dispose() => Release();
}

/// <summary>Проигрыватель под строкой меню: обложка, название, перемотка и кнопки.</summary>
internal sealed class PlayerPanel : GlassPanel
{
    private const float PanelWidth = 320f;

    private readonly PlayerView _view;
    private readonly ShellTimer _tick;

    public PlayerPanel(ShellController shell)
        : base(shell.Host, "LiquidShell.Player")
    {
        _view = new PlayerView(shell);
        _tick = Host.Every(0.5, Invalidate);
        _tick.Enabled = false;
        shell.Media.Changed += () =>
        {
            if (IsOpen)
            {
                Invalidate();
            }
        };
    }

    protected override GlassPreset Preset => Host.Settings.ControlCenter;

    protected override float OverlayStrength => Math.Min(1f, Host.Settings.GlassTint + 0.1f);

    protected override Vector2 EntranceOrigin => new(0.5f, 0f);

    /// <param name="center">Под чем стоит панель.</param>
    public void Place(float center) => SetArea(new Box(
        MathF.Round(Math.Clamp(center - (PanelWidth / 2f), 10f, Host.ScreenWidth - PanelWidth - 10f)), TopBar.Height + 8f, PanelWidth, PlayerView.Height));

    public override void Open()
    {
        _view.Reset();
        _tick.Enabled = !Host.IsHeadless;
        base.Open();
    }

    protected override void OnClosed() => _tick.Enabled = false;

    protected override void Draw(Canvas canvas) => _view.Draw(
        canvas, Theme, PanelWidth, Hover, (box, key, click, drag, released) => Zone(box, key, click, drag: drag, released: released));
}

/// <summary>Объявляет область, которая реагирует на мышь.</summary>
internal delegate void ZoneSink(Box box, object key, Action? click = null, Action<float, float>? drag = null, Action? released = null);

/// <summary>Содержимое проигрывателя: одно и то же в панели и в острове.</summary>
internal sealed class PlayerView(ShellController shell)
{
    public const float Height = 164f;
    private const float Side = 14f;
    private const float CoverSide = 72f;

    private float? _seek;

    public void Reset() => _seek = null;

    public void Draw(Canvas canvas, Theme theme, float width, object? hover, ZoneSink zone)
    {
        var track = shell.Media.Track;
        var cover = new Box(Side, Side, CoverSide, CoverSide);
        if (track is not null)
        {
            zone(new Box(0f, 0f, width, cover.Bottom), "проигрыватель", shell.OpenPlayer);
        }

        DrawCover(canvas, theme, shell.Media.Cover, cover, 10f);
        var text = new Box(cover.Right + 14f, cover.Y + 12f, width - cover.Right - 14f - Side, 22f);
        canvas.Text(track?.Title ?? Tr("Ничего не играет"), text, 14.5f, theme.Text, FontWeight.SemiBold);
        canvas.Text(track?.Artist ?? "", text with { Y = text.Bottom + 2f, Height = 20f }, 12.5f, theme.Secondary);

        var line = new Box(Side, cover.Bottom + 10f, width - (2f * Side), 14f);
        if (track is { Duration.TotalSeconds: > 0 })
        {
            var share = _seek ?? (float)(track.CurrentPosition / track.Duration);
            var bar = new Box(line.X + 40f, line.CenterY - 2f, line.Width - 80f, 4f);
            QuickLook.DrawTrack(canvas, theme, bar, share);
            canvas.Text(QuickLook.TimeText(track.Duration * share), line, 11f, theme.Secondary);
            canvas.Text(QuickLook.TimeText(track.Duration), line, 11f, theme.Secondary, align: Align.Right);
            if (track.CanSeek)
            {
                zone(bar.Inset(0f, -8f), "время",
                    drag: (x, _) => _seek = Math.Clamp((x - bar.X) / bar.Width, 0f, 1f),
                    released: () =>
                    {
                        shell.Media.Seek(track.Duration * (_seek ?? 0f));
                        _seek = null;
                    });
            }
        }

        var y = line.Bottom + 20f;
        Button(Glyphs.Previous, (width / 2f) - 60f, 17f, shell.Media.Previous);
        Button(track?.IsPlaying == true ? Glyphs.Pause : Glyphs.Play, width / 2f, 23f, shell.Media.TogglePlay);
        Button(Glyphs.Next, (width / 2f) + 60f, 17f, shell.Media.Next);

        void Button(string glyph, float x, float size, Action click)
        {
            var box = Box.Centered(x, y, 44f, 34f);
            if (track is not null && Equals(hover, glyph))
            {
                canvas.Fill(box, 10f, theme.Hover);
            }

            canvas.Glyph(glyph, box, size, track is null ? theme.Tertiary : theme.Text);
            if (track is not null)
            {
                zone(box, glyph, click);
            }
        }
    }

    /// <summary>Обложка в квадрате: широкие картинки обрезаются по бокам.</summary>
    internal static void DrawCover(Canvas canvas, Theme theme, Pixels? cover, Box box, float radius)
    {
        canvas.Fill(box, radius, theme.Control);
        if (cover is null)
        {
            canvas.Glyph(Glyphs.Music, box, box.Height * 0.42f, theme.Secondary);
            return;
        }

        canvas.RoundImage(cover, box, radius);
    }
}
