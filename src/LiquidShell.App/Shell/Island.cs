using System.IO;
using System.Numerics;
using LiquidShell.Core.Animation;
using LiquidShell.Core.Media;
using LiquidShell.Core.Search;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Devices;
using LiquidShell.Native.Shell;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace LiquidShell.App.Shell;

/// <summary>Короткое событие в острове.</summary>
/// <param name="Key">Событие с тем же ключом заменяет прежнее без вспышки.</param>
/// <param name="Glyph">Знак шрифта значков, эмодзи или пустая строка.</param>
internal sealed record IslandNote(string Key, string Glyph, string Text, double Seconds = 1.6)
{
    public Color4? Tint { get; init; }

    public InstalledApp? App { get; init; }

    /// <summary>Полоска от 0 до 1 вместо текста.</summary>
    public float? Level { get; init; }

    /// <summary>Надпись на кнопке. Без неё нажимается всё событие.</summary>
    public string? Button { get; init; }

    public Action? Click { get; init; }
}

/// <summary>
/// Остров: стеклянная капсула в центре строки меню. Показывает только то, что происходит сейчас, и не больше двух
/// дел сразу, под курсором раскрывается. Когда ничего не происходит, его нет. Файл, поднесённый к верху экрана,
/// можно положить на полку внутри острова.
/// </summary>
internal sealed class Island : GlassPanel
{
    public const string VolumeKey = "громкость";

    private const float Top = 3f;
    private const float CompactHeight = 24f;
    private const float OpenWidth = 340f;
    private const float Side = 14f;
    private const float LineHeight = 22f;
    private const float LyricSize = 13.5f;

    /// <summary>Сколько рядов текста песни видно сразу.</summary>
    private const int LyricRows = 3;
    private const float TileSize = 52f;
    private const int MaxTiles = 5;
    private const double Tact = 0.1;
    private const double BeatTact = 1 / 30.0; // реже полоски заметно отстают от ударов

    private readonly ShellController _shell;
    private readonly PlayerView _player;
    private readonly ShellTimer _tick;
    private readonly ShellTimer _beat;
    private readonly ShellTimer _enter;
    private readonly ShellTimer _leave;
    private readonly Spring _width = new(120, response: 0.38, damping: 0.8);
    private readonly Spring _height = new(CompactHeight, response: 0.38, damping: 0.82);
    private readonly Spring _fade = new(1, response: 0.3, damping: 1);
    private readonly Spring _line = new(0, response: 0.45, damping: 1);
    private readonly List<(IReadOnlyList<string> Rows, int Top)> _rows = [];
    private (IReadOnlyList<LyricLine>, PanelFont)? _rowsKey;
    private readonly List<(IslandNote Note, DateTime Until)> _notes = [];
    private readonly List<string> _files = [];
    private readonly Dictionary<string, Pixels?> _pictures = [];
    private readonly ValueSender _brightnessSender;
    private IslandNote? _note;
    private View _view = View.None;
    private string _content = "";
    private float _center;
    private float? _brightness;
    private DateTime _offered;
    private bool _expanded;
    private bool _dragging;
    private float? _pressX;
    private PlayerSound? _sound;
    private string _soundSource = "";
    private float[]? _bars;

    public Island(ShellController shell)
        : base(shell.Host, "LiquidShell.Island")
    {
        _shell = shell;
        _player = new PlayerView(shell);
        _brightnessSender = new ValueSender(Host, BrightnessService.Set);
        _tick = Host.Every(Tact, Tick);
        _beat = Host.Every(BeatTact, Beat);
        _enter = Host.Every(0.12, () => Expand(true));
        _leave = Host.Every(0.3, () => Expand(false));
        _tick.Enabled = _beat.Enabled = _enter.Enabled = _leave.Enabled = false;
        Window.WatchDrag();
        Window.FilesDropped += files => Host.Guard(() => Put(files));
        shell.Media.Changed += Refresh;
        shell.Lyrics.Changed += Refresh;
        shell.Timers.Changed += Refresh;
        shell.StateChanged += () =>
        {
            if (_note?.Key == VolumeKey)
            {
                Invalidate();
            }
        };
        Refresh();
    }

    private enum View
    {
        None,
        Compact,
        Note,
        Volume,
        Open,
        Offer,
    }

    private sealed record Part(float Width, Action<Canvas, Box> Draw);

    private IslandSettings Options => Host.Settings.Shell.Island;

    /// <summary>Песню показывает остров, а не строка меню.</summary>
    public bool TakesMusic => Options is { Enabled: true, Music: true };

    public bool TakesTimer => Options is { Enabled: true, Timer: true };

    /// <summary>Кто слушает микрофон и смотрит в камеру.</summary>
    public IReadOnlyList<CapabilityUser> Listeners { get; private set; } = [];

    /// <summary>Микрофон выключен для всех.</summary>
    public bool IsMicrophoneMuted { get; private set; }

    public IReadOnlyList<Download> Downloads { get; private set; } = [];

    /// <summary>Файлы на полке.</summary>
    public IReadOnlyList<string> Files => _files;

    internal string? NoteKey => _view is View.Note or View.Volume ? _note?.Key : null;

    protected override Theme Theme => Options.Black ? Theme.Dark with { Accent = Host.Theme.Accent, Glass = default } : Host.Theme;

    /// <summary>Маленькой капсуле в строке меню хватает лёгкой тени, раскрытой нужна обычная.</summary>
    protected override GlassPreset Preset => Host.Settings.ControlCenter with
    {
        CornerRadius = Math.Min((float)_height.Value / 2f, 24f),
        ShadowOpacity = Host.Settings.ControlCenter.ShadowOpacity * (0.3f + (0.7f * Math.Clamp(((float)_height.Value - CompactHeight) / 60f, 0f, 1f))),
    };

    protected override float OverlayStrength => Options.Black ? 1f : Math.Min(1f, Host.Settings.GlassTint + 0.15f);

    protected override float EntranceScale => 0.5f;

    protected override float RetreatDistance => -(CompactHeight + Top + 20f);

    protected override Vector2 GlassSize => new((float)_width.Value, (float)_height.Value);

    protected override float GlassOffset => ((float)_height.Value - Area.Height) / 2f;

    // --- Что показать -----------------------------------------------------------

    /// <summary>Показывает событие. Когда оно истечёт, остров вернётся к музыке или таймеру.</summary>
    public void Show(IslandNote note)
    {
        if (!Options.Enabled || Host.IsSuspended)
        {
            return;
        }

        _notes.RemoveAll(item => item.Note.Key == note.Key);
        _notes.Add((note, DateTime.UtcNow.AddSeconds(note.Seconds)));
        if (note.Key == VolumeKey && note != _note && _view == View.Volume)
        {
            _note = note;
        }

        Refresh();
    }

    public void ShowVolume() => Show(new IslandNote(VolumeKey, "", "") { Level = 0f });

    public void SetListeners(IReadOnlyList<CapabilityUser> users, bool muted)
    {
        if (muted != IsMicrophoneMuted || !users.SequenceEqual(Listeners))
        {
            (Listeners, IsMicrophoneMuted) = (users, muted);
            Refresh();
        }
    }

    public void SetDownloads(IReadOnlyList<Download> downloads)
    {
        if (!downloads.SequenceEqual(Downloads))
        {
            Downloads = downloads;
            Refresh();
        }
    }

    /// <summary>К верху экрана поднесли файл: остров раскрывается, чтобы его принять.</summary>
    public void Offer()
    {
        if (Options is { Enabled: true, Shelf: true } && !_dragging)
        {
            _offered = DateTime.UtcNow.AddSeconds(0.7);
            if (_view != View.Offer)
            {
                Refresh();
            }
        }
    }

    /// <summary>Кладёт файлы на полку. Сами файлы остаются на своих местах.</summary>
    public void Put(IEnumerable<string> files)
    {
        _files.AddRange(files.Except(_files, StringComparer.OrdinalIgnoreCase).ToList());
        _offered = default;
        Refresh();
    }

    /// <summary>Раскрывает остров или собирает обратно.</summary>
    internal void Expand(bool expanded)
    {
        _enter.Enabled = _leave.Enabled = false;
        if (_expanded == expanded || (!expanded && (Pressed is not null || _dragging)))
        {
            return;
        }

        _expanded = expanded;
        if (expanded)
        {
            _player.Reset();
            _line.Snap(CurrentLine);
            ForgetMissing();
            if (_brightness is null && _view == View.Note && _note?.Key == VolumeKey && !Host.IsHeadless)
            {
                Host.Background(BrightnessService.Get, value =>
                {
                    _brightness = value;
                    Refresh();
                });
            }
        }
        else
        {
            _brightness = null;
        }

        Refresh();
    }

    private bool HasMusic => TakesMusic && _shell.Media.IsVisible && _shell.Media.Track is not null;

    private bool HasTimer => TakesTimer && _shell.Timers.Any;

    private bool HasListeners => Options.Privacy && (Listeners.Count > 0 || IsMicrophoneMuted);

    private Awaited? Awaited => _shell.Festive.Awaited;

    private bool IsRecording => _shell.Recording is { IsOn: true };

    private bool HasAny => IsRecording || Awaited is not null || HasMusic || HasTimer || HasListeners || Downloads.Count > 0 || _files.Count > 0;

    private int CurrentLine => _shell.Media.Track is { } track ? Math.Max(0, Core.Media.Lyrics.IndexAt(_shell.Lyrics.Lines, track.CurrentPosition + TimeSpan.FromSeconds(0.2))) : 0;

    /// <summary>Решает, что показывать сейчас, и плавно меняет размер капсулы.</summary>
    public void Refresh()
    {
        ListenPlayer();
        if (Host.IsSuspended)
        {
            return; // остров спрятан: разберёмся после игры
        }

        _notes.RemoveAll(item => item.Until < DateTime.UtcNow);
        var note = _notes.Count > 0 ? _notes[^1].Note : null;
        var view = !Options.Enabled || _shell.ClockScreen is { IsOpen: true } ? View.None
            : DateTime.UtcNow < _offered ? View.Offer
            : note?.Key == VolumeKey && _expanded ? View.Volume
            : note is not null && !(_expanded && note.Click is null && HasAny) ? View.Note
            : !HasAny ? View.None
            : _expanded ? View.Open
            : View.Compact;
        _tick.Enabled = !Host.IsHeadless && Options.Enabled
            && (_notes.Count > 0 || view == View.Offer || (HasMusic && _shell.Media.Track!.IsPlaying));
        if (view == View.None)
        {
            _view = view;
            _expanded = false;
            Close();
            return;
        }

        if (view is View.Note or View.Volume)
        {
            _note = note;
        }

        var (width, height, content) = view switch
        {
            View.Offer => (280f, 84f, "полка"),
            View.Volume => (OpenWidth, _brightness is null ? 52f : 92f, VolumeKey),
            View.Note => (NoteWidth(note!), CompactHeight, note!.Key),
            View.Open => (OpenWidth, Sections().Sum(section => section.Height), "раскрыт"),
            _ => (Parts() is var parts ? parts.Sum(part => part.Width) + (10f * (parts.Count - 1)) + 20f : 0f, CompactHeight, "кратко"),
        };
        if (!IsOpen)
        {
            _width.Snap(width);
            _height.Snap(height);
            _fade.Snap(1);
        }
        else if (content != _content)
        {
            _fade.Snap(0);
            _fade.Target = 1;
        }

        (_view, _content) = (view, content);
        (_width.Target, _height.Target) = (MathF.Ceiling(width), height);

        // Длинные меню слева не должны оказаться под островом
        var half = (width / 2f) + 10f;
        _center = Math.Clamp(Host.ScreenWidth / 2f, Math.Min(_shell.TopBar.FreeLeft + half, Host.ScreenWidth / 2f + 400f), Host.ScreenWidth - half);
        Fit();
        Invalidate();
        Open();
    }

    /// <summary>
    /// Окно берётся сразу под больший из размеров, а по окончании движения подгоняется под стекло:
    /// менять его на каждом кадре дорого.
    /// </summary>
    private void Fit()
    {
        var settled = _width.IsSettled && _height.IsSettled;
        var width = 2f * MathF.Ceiling(((float)Math.Max(_width.Value, _width.Target) + (settled ? 0f : 24f)) / 2f);
        var height = MathF.Ceiling((float)Math.Max(_height.Value, _height.Target) + (settled ? 0f : 12f));
        var area = new Box(MathF.Round(_center - (width / 2f)), Top, width, height);
        if (area != Area && (settled || area.X != Area.X || area.Width > Area.Width || area.Height > Area.Height))
        {
            SetArea(area);
        }
    }

    /// <summary>Сразу заканчивает движение: нужно для снимков в тестах.</summary>
    internal void Settle()
    {
        _width.Snap(_width.Target);
        _height.Snap(_height.Target);
        _fade.Snap(1);
        _line.Snap(CurrentLine);
        Fit();
    }

    protected override bool Step(double seconds)
    {
        if (_view == View.Open && _shell.Lyrics.Lines.Count > 0)
        {
            _line.Target = CurrentLine;
        }

        var resizing = !_width.IsSettled || !_height.IsSettled;
        var animating = resizing || !_fade.IsSettled || !_line.IsSettled;
        _width.Advance(seconds, 0.2);
        _height.Advance(seconds, 0.2);
        _fade.Advance(seconds, 0.01);
        _line.Advance(seconds, 0.01);
        if (resizing && _width.IsSettled && _height.IsSettled)
        {
            Fit();
        }

        return animating;
    }

    private void Tick()
    {
        if (Host.IsSuspended)
        {
            return;
        }

        if (Hover is not null && (_view is View.Note or View.Volume) && _note is { } note && (note.Click is not null || note.Key == VolumeKey))
        {
            Hold(note); // пока курсор над событием, оно не исчезает
        }

        if (_notes.Exists(item => item.Until < DateTime.UtcNow) || (_view == View.Offer && _offered < DateTime.UtcNow))
        {
            Refresh();
        }
        else if (HasMusic && (_bars is null || _view != View.Compact))
        {
            Invalidate(); // столбики и время песни
        }
    }

    /// <summary>Слушает проигрыватель, только пока он играет и полоски могут быть видны.</summary>
    private void ListenPlayer()
    {
        var wanted = Options.Beat && HasMusic && _shell.Media.Track!.IsPlaying && !Host.IsSuspended && !Host.IsHeadless;
        var source = _shell.Media.Track?.Source ?? "";
        if (!wanted)
        {
            StopSound();
        }
        else if (_sound is null || source != _soundSource)
        {
            StopSound();
            (_sound, _soundSource) = (new PlayerSound(source, _shell.Log), source);
            _beat.Enabled = true;
        }
    }

    /// <summary>Перестаёт слушать проигрыватель.</summary>
    public void StopSound()
    {
        _sound?.Dispose();
        (_sound, _bars, _beat.Enabled) = (null, null, false);
    }

    /// <summary>Перерисовывает полоски, если они сдвинулись хотя бы на полточки.</summary>
    private void Beat()
    {
        var now = _sound?.Levels;
        var moved = now is null != _bars is null || (now is not null && now.Zip(_bars!).Any(pair => Math.Abs(pair.First - pair.Second) > 0.045f));
        if (moved && _view == View.Compact)
        {
            _bars = now;
            Invalidate();
        }
    }

    internal void SetBars(float[] levels) => _bars = levels;

    private void Hold(IslandNote note)
    {
        var index = _notes.FindIndex(item => item.Note.Key == note.Key);
        if (index >= 0 && _notes[index].Until < DateTime.UtcNow.AddSeconds(1))
        {
            _notes[index] = (_notes[index].Note, DateTime.UtcNow.AddSeconds(1));
        }
    }

    // --- Рисование --------------------------------------------------------------

    protected override void Draw(Canvas canvas)
    {
        var (width, height) = ((float)_width.Value, (float)_height.Value);
        var body = new Box((Area.Width - width) / 2f, 0f, width, height);
        var input = new Box(body.X, -Top, width, height + Top); // до самого края экрана: туда курсор попадает не целясь
        SetInputArea(input);
        Zone(input, "остров", _view == View.Compact && HasMusic ? _shell.OpenPlayer : () => Expand(true));
        canvas.PushClip(body);
        var fade = (float)Math.Clamp(_fade.Value, 0, 1);
        if (fade < 1f)
        {
            canvas.PushOpacity(body, fade);
        }

        switch (_view)
        {
            case View.Compact:
                DrawCompact(canvas, body);
                break;
            case View.Note:
                DrawNote(canvas, body, _note!);
                break;
            case View.Volume:
                DrawVolume(canvas, body);
                break;
            case View.Open:
                var y = 0f;
                var sections = Sections();
                for (var i = 0; i < sections.Count; i++)
                {
                    var place = new Box(body.CenterX - (OpenWidth / 2f), y, OpenWidth, sections[i].Height);
                    if (i > 0)
                    {
                        canvas.Fill(new Box(place.X + Side, y, OpenWidth - (2f * Side), 1f), 0f, Theme.Separator);
                    }

                    sections[i].Draw(canvas, place);
                    y = place.Bottom;
                }

                break;
            case View.Offer:
                var tray = Box.Centered(body.CenterX, 42f, 264f, 68f);
                canvas.Fill(tray, 16f, Theme.Control);
                canvas.Stroke(tray, 16f, Theme.Accent, 1.5f);
                canvas.Glyph(Glyphs.Folder, new Box(tray.X, tray.Y + 8f, tray.Width, 28f), 20f, Theme.Accent);
                canvas.Text(Tr("Отпустите, чтобы положить на полку"), new Box(tray.X, tray.Y + 38f, tray.Width, 20f), 12f, Theme.Text, align: Align.Center);
                break;
        }

        if (fade < 1f)
        {
            canvas.PopOpacity();
        }

        canvas.PopClip();
        if (!Options.Black && height < 30f)
        {
            canvas.Stroke(body, height / 2f, Theme.IsDark ? Theme.White(0.2f) : Theme.White(0.55f));
        }
    }

    /// <summary>Не больше двух дел: первое подробно, второе коротко. Остальные видны в раскрытом острове.</summary>
    private List<Part> Parts()
    {
        List<Func<bool, Part>> found = [];
        if (IsRecording)
        {
            var time = _shell.Recording.Time;
            found.Add(_ => TextPart(Glyphs.Record, time, Red, new string('0', time.Length)));
        }

        if (HasMusic)
        {
            found.Add(MusicPart);
        }

        if (HasTimer)
        {
            found.Add(_ => TimerPart());
        }

        if (Downloads.Count > 0)
        {
            found.Add(full => TextPart(Glyphs.Download, full ? $"{Downloads[0].Name}  {QuickLook.SizeText(Downloads[0].Size)}" : QuickLook.SizeText(Downloads[0].Size), Theme.Accent));
        }

        var listeners = HasListeners;
        if (listeners && found.Count < 2)
        {
            found.Add(full => ListenerPart(full));
            listeners = false;
        }

        if (_files.Count > 0)
        {
            found.Add(full => TextPart(Glyphs.Folder, full ? FilesText(_files.Count) : $"{_files.Count}", Theme.Text));
        }

        if (Awaited is { } awaited)
        {
            // Цифры отсчёта меняются каждую секунду, а капсула не должна дрожать
            var widest = awaited.Glyph == Glyphs.Snowflake ? string.Concat(awaited.Text.Select(symbol => char.IsDigit(symbol) ? '0' : symbol)) : null;
            found.Add(full => TextPart(awaited.Glyph, full && widest is null ? $"{awaited.Title} {awaited.Text}" : awaited.Text, Theme.Accent, widest));
        }

        List<Part> parts = [.. found.Take(2).Select((create, index) => create(index == 0))];
        if (listeners)
        {
            // Места нет, но то, что микрофон включён, должно быть видно всегда
            parts.Add(new Part(7f, (canvas, box) => canvas.Circle(box.CenterX, box.CenterY, 3.5f, ListenerColor)));
        }

        return parts;
    }

    private void DrawCompact(Canvas canvas, Box body)
    {
        var parts = Parts();
        var x = body.CenterX - ((parts.Sum(part => part.Width) + (10f * (parts.Count - 1))) / 2f);
        foreach (var part in parts)
        {
            part.Draw(canvas, new Box(x, 0f, part.Width, CompactHeight));
            x += part.Width + 10f;
        }
    }

    private Part MusicPart(bool full)
    {
        const float cover = 16f;
        const float bars = 13f;
        var track = _shell.Media.Track!;
        var title = full ? MathF.Ceiling(Math.Min(Host.Canvas.Measure(track.Title, 12.5f, FontWeight.Medium), 190f)) + 1f : 0f;
        return new Part(cover + 7f + (full ? title + 8f : 0f) + bars, (canvas, box) =>
        {
            PlayerView.DrawCover(canvas, Theme, _shell.Media.Cover, new Box(box.X, box.CenterY - (cover / 2f), cover, cover), 4f);
            canvas.Text(
                track.Title, new Box(box.X + cover + 7f, box.Y, title, box.Height), 12.5f, track.IsPlaying ? Theme.Text : Theme.Secondary, FontWeight.Medium);
            DrawBars(canvas, box.Right - bars, box.CenterY, track.IsPlaying);
        });
    }

    private void DrawBars(Canvas canvas, float x, float y, bool playing)
    {
        var time = Environment.TickCount64 / 1000.0;
        for (var i = 0; i < 4; i++)
        {
            // Без звука проигрывателя полоски качаются сами
            var wave = playing && _bars is { } bars ? bars[i] * 1.4 : playing ? 0.5 + (0.5 * Math.Sin((time * (5.1 + (i * 1.3))) + (i * 1.9)) * Math.Cos((time * 2.3) + i)) : 0;
            var height = 3f + ((float)wave * 8f);
            canvas.Fill(Box.Centered(x + 1f + (i * 3.6f), y, 2f, height), 1f, playing ? Theme.Accent : Theme.Tertiary);
        }
    }

    private Color4 Orange => Theme.Rgb(Theme.IsDark ? 0xFF9F0A : 0xB23C00);

    private Color4 Red => Theme.Rgb(Theme.IsDark ? 0xFF453A : 0xD70015);

    private Color4 ListenerColor => Theme.Rgb(IsMicrophoneMuted ? 0xFF453A : Listeners.Any(user => user.IsCamera) ? 0x30D158 : 0xFF9F0A);

    private Part TimerPart()
    {
        var text = _shell.Timers.Label;
        return TextPart(_shell.Timers.IsPaused ? Glyphs.Pause : _shell.Timers.IsFocusFirst ? Glyphs.Focus : Glyphs.Timer, text, Orange, new string('0', text.Length));
    }

    private Part ListenerPart(bool full)
    {
        var glyph = IsMicrophoneMuted ? Glyphs.MicrophoneOff : Listeners.Any(user => user.IsCamera) ? Glyphs.Video : Glyphs.Microphone;
        return TextPart(glyph, !full ? "" : Listeners.Count > 0 ? NameOf(Listeners[0]) : Tr("Микрофон выключен"), ListenerColor);
    }

    /// <param name="widest">Текст, по которому считается ширина: цифры меняются, а капсула не должна дрожать.</param>
    private Part TextPart(string glyph, string text, Color4 color, string? widest = null)
    {
        var width = text.Length == 0 ? 0f : MathF.Ceiling(Math.Min(Host.Canvas.Measure(widest ?? text, 12.5f, FontWeight.SemiBold), 210f)) + 7f;
        return new Part(15f + width, (canvas, box) =>
        {
            canvas.Glyph(glyph, box with { Width = 15f }, 12.5f, color);
            canvas.Text(text, new Box(box.X + 21f, box.Y, box.Width - 21f + 1f, box.Height), 12.5f, color, FontWeight.SemiBold);
        });
    }

    private float NoteWidth(IslandNote note)
    {
        if (note.Level is not null)
        {
            return 190f;
        }

        var text = Math.Min(Host.Canvas.Measure(note.Text, 12.5f, FontWeight.Medium), 380f);
        var button = note.Button is null ? 0f : Host.Canvas.Measure(note.Button, 11.5f, FontWeight.SemiBold) + 26f;
        return MathF.Ceiling(text + button + (note.Glyph.Length > 0 || note.App is not null ? 46f : 26f));
    }

    private void DrawNote(Canvas canvas, Box body, IslandNote note)
    {
        var width = NoteWidth(note);
        var place = new Box(body.CenterX - (width / 2f), 0f, width, CompactHeight);
        if (note.Level is not null)
        {
            var audio = _shell.Audio;
            var level = audio.Muted || !audio.Available ? 0f : Math.Clamp(audio.Volume, 0f, 1f);
            canvas.Glyph(TopBar.VolumeGlyph(audio), new Box(place.X + 8f, 0f, 20f, CompactHeight), 13f, Theme.Text);
            var track = new Box(place.X + 36f, place.CenterY - 2.5f, 108f, 5f);
            canvas.Fill(track, 2.5f, Theme.ControlStrong);
            if (level > 0f)
            {
                canvas.Fill(track with { Width = Math.Max(5f, track.Width * level) }, 2.5f, Theme.Text);
            }

            canvas.Text(MathF.Round(level * 100f).ToString(Texts.Culture), new Box(track.Right + 4f, 0f, 34f, CompactHeight), 12f, Theme.Secondary, FontWeight.SemiBold, Align.Center);
            return;
        }

        var x = place.X + 12f;
        var icon = new Box(x, place.CenterY - 8f, 16f, 16f);
        if (note.App is { } app)
        {
            _shell.Apps.DrawIcon(canvas, app, icon);
            x += 22f;
        }
        else if (note.Glyph.Length > 0)
        {
            if (note.Glyph[0] is >= '\uE000' and <= '\uF8FF' || note.Glyph == Glyphs.Snowflake)
            {
                canvas.Glyph(note.Glyph, icon, 13f, note.Tint ?? Theme.Text);
            }
            else
            {
                canvas.Text(note.Glyph, icon with { Width = 22f }, 13f, Theme.Text);
            }

            x += 22f;
        }

        var button = note.Button is null ? 0f : canvas.Measure(note.Button, 11.5f, FontWeight.SemiBold) + 18f;
        canvas.Text(note.Text, new Box(x, 0f, place.Right - 11f - x - (button > 0f ? button : 0f), CompactHeight), 12.5f, Theme.Text, FontWeight.Medium);
        if (note.Click is not { } click)
        {
            return;
        }

        var target = place;
        if (note.Button is not null)
        {
            target = new Box(place.Right - button - 3f, 3f, button, CompactHeight - 6f);
            canvas.Fill(target, 9f, Equals(Hover, "событие") ? Theme.Fade(Theme.Accent, 0.85f) : Theme.Accent);
            canvas.Text(note.Button, target, 11.5f, Theme.OnAccent, FontWeight.SemiBold, Align.Center);
        }

        Zone(target, "событие", () =>
        {
            _notes.RemoveAll(item => item.Note.Key == note.Key);
            Refresh();
            click();
        });
    }

    private void DrawVolume(Canvas canvas, Box body)
    {
        var place = new Box(body.CenterX - (OpenWidth / 2f), 6f, OpenWidth, 40f);
        Slider(place, "громкость", TopBar.VolumeGlyph(_shell.Audio), _shell.Audio.Muted ? 0f : _shell.Audio.Volume, _shell.SetVolume, _shell.ToggleMuted);
        if (_brightness is { } brightness)
        {
            Slider(place with { Y = place.Bottom }, "яркость", Glyphs.Brightness, brightness, value =>
            {
                _brightness = value;
                _brightnessSender.Send(value);
            }, null);
        }

        void Slider(Box row, string key, string glyph, float value, Action<float> changed, Action? toggle)
        {
            var icon = new Box(row.X + 10f, row.Y, 32f, row.Height);
            canvas.Glyph(glyph, icon, 16f, Theme.Text);
            var track = new Box(row.X + 50f, row.CenterY - 3f, row.Width - 110f, 6f);
            canvas.Fill(track, 3f, Theme.ControlStrong);
            canvas.Fill(track with { Width = Math.Max(6f, track.Width * Math.Clamp(value, 0f, 1f)) }, 3f, Theme.Text);
            canvas.Text(MathF.Round(value * 100f).ToString(Texts.Culture), new Box(track.Right + 8f, row.Y, 40f, row.Height), 13f, Theme.Secondary, FontWeight.SemiBold, Align.Center);
            Zone(track.Inset(-6f, -14f), key, drag: (x, _) => changed(Math.Clamp((x - track.X) / track.Width, 0f, 1f)),
                wheel: delta => changed(Math.Clamp(value + (delta > 0 ? 0.03f : -0.03f), 0f, 1f)));
            if (toggle is not null)
            {
                Zone(icon, key + "?", toggle);
            }
        }
    }

    // --- Раскрытый остров ---------------------------------------------------------

    private List<(float Height, Action<Canvas, Box> Draw)> Sections()
    {
        List<(float, Action<Canvas, Box>)> sections = [];
        if (IsRecording)
        {
            sections.Add((52f, DrawRecording));
        }

        if (HasMusic)
        {
            sections.Add((PlayerView.Height + (_shell.Lyrics.Lines.Count > 0 ? (LyricRows * LineHeight) + 16f : 0f), DrawMusic));
        }

        if (HasTimer)
        {
            foreach (var item in _shell.Timers.Items.Take(3))
            {
                sections.Add((52f, (canvas, box) => DrawTime(
                    canvas, box, QuickLook.TimeText(item.Left), item.IsFocus ? Trf($"Фокус на {TimerQuery.Describe(item.Length)}") : Tr("Таймер на ") + TimerQuery.Describe(item.Length), item.Paused is not null, item.Id,
                    () => _shell.Timers.TogglePause(item.Id), () => _shell.Timers.Extend(item.Id, TimeSpan.FromMinutes(1)), () => _shell.Timers.Cancel(item.Id))));
            }

            if (_shell.Timers.Watch is { } watch)
            {
                sections.Add((52f, (canvas, box) => DrawTime(
                    canvas, box, QuickLook.TimeText(watch.Elapsed), Tr("Секундомер"), watch.Paused is not null, "секундомер",
                    _shell.Timers.ToggleWatch, null, _shell.Timers.StopWatch)));
            }
        }

        sections.AddRange(Downloads.Take(3).Select(item => (44f, (Action<Canvas, Box>)((canvas, box) => DrawDownload(canvas, box, item)))));
        if (HasListeners)
        {
            sections.Add(((Listeners.Count * 34f) + 54f, DrawListeners));
        }

        if (_files.Count > 0)
        {
            sections.Add((TileSize + 58f, DrawFiles));
        }

        if (Awaited is { } awaited)
        {
            sections.Add((52f, (canvas, box) => DrawAwaited(canvas, box, awaited)));
        }

        return sections;
    }

    private void DrawMusic(Canvas canvas, Box place)
    {
        // Общий вид рисуется от нуля, а остров на время движения шире самого себя
        canvas.PushShift(place.X, place.Y);
        _player.Draw(canvas, Theme, OpenWidth, Hover, (box, key, click, drag, released) => Zone(
            box with { X = box.X + place.X, Y = box.Y + place.Y }, key, click,
            drag: drag is null ? null : (x, y) => drag(x - place.X, y - place.Y), released: released));
        canvas.PopScale();

        var lines = _shell.Lyrics.Lines;
        if (lines.Count == 0)
        {
            return;
        }

        var text = new Box(place.X + Side, place.Y + PlayerView.Height + 4f, place.Width - (2f * Side), LyricRows * LineHeight);
        LayOut(canvas, lines, text.Width);
        canvas.PushClip(text);
        var now = Math.Clamp((float)_line.Value, 0f, lines.Count - 1);
        var (from, to) = ((int)now, Math.Min((int)now + 1, lines.Count - 1));
        var shift = Start(from) + ((Start(to) - Start(from)) * (now - from));
        for (var i = Math.Max(0, from - LyricRows); i < lines.Count && _rows[i].Top - shift < LyricRows; i++)
        {
            var (rows, top) = _rows[i];
            var near = Math.Clamp(1f - Math.Abs(i - now), 0f, 1f);
            for (var k = 0; k < rows.Count; k++)
            {
                var box = text with { Y = text.Y + ((top + k - shift) * LineHeight), Height = LineHeight };
                if (box.Bottom <= text.Y || box.Y >= text.Bottom)
                {
                    continue;
                }

                canvas.Text(
                    rows[k], box, LyricSize, Theme.Fade(Theme.Text, 0.38f + (0.62f * near)),
                    near > 0.5f ? FontWeight.SemiBold : FontWeight.Normal, Align.Center);
                if (_shell.Media.Track?.CanSeek == true && box.Y > text.Y - 4f && box.Bottom < text.Bottom + 4f)
                {
                    var time = lines[i].Time;
                    Zone(box, ("строка", i, k), () => _shell.Media.Seek(time));
                }
            }
        }

        canvas.PopClip();

        // Короткую строку видно между соседними, длинная занимает их место
        float Start(int line) => _rows[line].Top - (_rows[line].Rows.Count == 1 ? 1f : 0f);
    }

    /// <summary>Раскладывает строки песни по рядам; заново — только для новой песни или шрифта.</summary>
    private void LayOut(Canvas canvas, IReadOnlyList<LyricLine> lines, float width)
    {
        var key = (lines, Host.Settings.Shell.Look.Font);
        if (_rowsKey == key)
        {
            return;
        }

        _rowsKey = key;
        _rows.Clear();
        var top = 0;
        foreach (var line in lines)
        {
            // Ряды общие для обеих толщин, иначе слова прыгали бы, когда строка становится текущей
            var rows = line.Text.Length == 0 ? ["♪"]
                : LineBreaker.Split(line.Text, width, LyricRows, part => canvas.Measure(part, LyricSize, FontWeight.SemiBold));
            _rows.Add((rows, top));
            top += rows.Count;
        }
    }

    private void DrawTime(Canvas canvas, Box box, string time, string title, bool paused, object key, Action toggle, Action? extend, Action stop)
    {
        canvas.Text(time, new Box(box.X + Side, box.Y + 4f, 140f, 28f), 22f, Orange, FontWeight.SemiBold);
        canvas.Text(paused ? title + Tr(" — пауза") : title, new Box(box.X + Side, box.Y + 30f, 190f, 16f), 11f, Theme.Secondary);
        var x = box.Right - Side - 15f;
        Round(canvas, x, box.CenterY, Glyphs.Stop, (key, "стоп"), stop);
        Round(canvas, x - 38f, box.CenterY, paused ? Glyphs.Play : Glyphs.Pause, (key, "пауза"), toggle);
        if (extend is not null)
        {
            var more = new Box(x - 38f - 15f - 8f - 58f, box.CenterY - 15f, 58f, 30f);
            canvas.Fill(more, 15f, Equals(Hover, (key, "минута")) ? Theme.ControlStrong : Theme.Control);
            canvas.Text(Tr("+1 мин"), more, 12f, Theme.Text, FontWeight.Medium, Align.Center);
            Zone(more, (key, "минута"), extend);
        }
    }

    private void DrawRecording(Canvas canvas, Box box)
    {
        canvas.Text(_shell.Recording.Time, new Box(box.X + Side, box.Y + 4f, 140f, 28f), 22f, Red, FontWeight.SemiBold);
        canvas.Text(Tr("Запись экрана"), new Box(box.X + Side, box.Y + 30f, 190f, 16f), 11f, Theme.Secondary);
        var stop = new Box(box.Right - Side - 92f, box.CenterY - 15f, 92f, 30f);
        canvas.Fill(stop, 15f, Equals(Hover, "запись стоп") ? Theme.Fade(Red, 0.85f) : Red);
        canvas.Glyph(Glyphs.Stop, new Box(stop.X + 12f, stop.Y, 16f, stop.Height), 11f, Theme.White(1f));
        canvas.Text(Tr("Стоп"), new Box(stop.X + 30f, stop.Y, stop.Width - 40f, stop.Height), 12.5f, Theme.White(1f), FontWeight.SemiBold, Align.Center);
        Zone(stop, "запись стоп", _shell.Recording.Stop);
    }

    private void DrawAwaited(Canvas canvas, Box box, Awaited awaited)
    {
        canvas.Glyph(awaited.Glyph, new Box(box.X + Side, box.Y, 24f, box.Height), 19f, Theme.Accent);
        var text = new Box(box.X + Side + 36f, box.Y + 5f, box.Width - (2f * Side) - 76f, 25f);
        canvas.Text(awaited.Text, text, 18f, Theme.Text, FontWeight.SemiBold);
        canvas.Text(awaited.Title, text with { Y = box.Y + 30f, Height = 16f }, 11f, Theme.Secondary);
        if (awaited.Glyph != Glyphs.Snowflake)
        {
            Round(canvas, box.Right - Side - 15f, box.CenterY, Glyphs.Close, "событие убрать", () => _shell.Festive.SetEvent("", null));
        }
    }

    private void Round(Canvas canvas, float x, float y, string glyph, object key, Action click)
    {
        canvas.Circle(x, y, 15f, Equals(Hover, key) ? Theme.ControlStrong : Theme.Control);
        var box = Box.Centered(x, y, 30f, 30f);
        canvas.Glyph(glyph, box, 12f, Theme.Text);
        Zone(box, key, click);
    }

    private void DrawDownload(Canvas canvas, Box box, Download item)
    {
        canvas.Glyph(Glyphs.Download, new Box(box.X + Side, box.Y, 22f, box.Height), 15f, Theme.Accent);
        canvas.Text(item.Name, new Box(box.X + 46f, box.Y, box.Width - 46f - 96f, box.Height), 12.5f, Theme.Text, FontWeight.Medium);
        canvas.Text(QuickLook.SizeText(item.Size), new Box(box.Right - 94f, box.Y, 80f, box.Height), 12f, Theme.Secondary, align: Align.Right);
        Zone(box, (item.Path, "загрузка"), () => _shell.Launch(Path.GetDirectoryName(item.Path)!));
    }

    private void DrawListeners(Canvas canvas, Box box)
    {
        var y = box.Y + 6f;
        foreach (var user in Listeners)
        {
            var row = new Box(box.X + Side, y, box.Width - (2f * Side), 34f);
            var name = NameOf(user);
            _shell.Apps.DrawIcon(canvas, user.Path is null ? null : _shell.Apps.Icon(user.Path), name, new Box(row.X, row.Y + 6f, 22f, 22f));
            canvas.Text(name, new Box(row.X + 32f, row.Y, row.Width - 130f, row.Height), 12.5f, Theme.Text, FontWeight.Medium);
            canvas.Text(user.IsCamera ? Tr("Камера") : Tr("Микрофон"), row, 12f, Theme.Rgb(user.IsCamera ? 0x30D158 : Theme.IsDark ? 0xFF9F0A : 0xB23C00), align: Align.Right);
            y = row.Bottom;
        }

        var button = new Box(box.X + Side, y + 4f, box.Width - (2f * Side), 32f);
        var active = IsMicrophoneMuted;
        canvas.Fill(button, 16f, active ? Theme.Rgb(0xD93A30) : Equals(Hover, "микрофон") ? Theme.ControlStrong : Theme.Control);
        canvas.Text(active ? Tr("Микрофон выключен — включить") : Tr("Выключить микрофон для всех"), button, 12.5f, active ? Theme.White(1f) : Theme.Text, FontWeight.Medium, Align.Center);
        Zone(button, "микрофон", _shell.ToggleMicrophones);
    }

    private string NameOf(CapabilityUser user) => user.Path is { } path
        ? _shell.Apps.Installed.FirstOrDefault(app => string.Equals(app.Target, path, StringComparison.OrdinalIgnoreCase))?.Name ?? Path.GetFileNameWithoutExtension(path)
        : _shell.Apps.Installed.FirstOrDefault(app => app.Id.StartsWith(user.Package + "!", StringComparison.OrdinalIgnoreCase))?.Name ?? user.Package!.Split('_')[0];

    // --- Полка ------------------------------------------------------------------

    /// <summary>«1 файл», «3 файла», «12 файлов».</summary>
    internal static string FilesText(int count) => $"{count} {Plural(count, "файл", "файла", "файлов")}";

    private void DrawFiles(Canvas canvas, Box box)
    {
        var header = new Box(box.X + Side, box.Y + 6f, box.Width - (2f * Side), 24f);
        canvas.Text(Trf($"Полка: {FilesText(_files.Count)}"), header, 12.5f, Theme.Text, FontWeight.SemiBold);
        var clear = header with { X = header.Right - 64f, Width = 64f };
        canvas.Text(Tr("Очистить"), clear, 12f, Equals(Hover, "очистить") ? Theme.Accent : Theme.Secondary, align: Align.Right);

        var shown = _files.Count > MaxTiles ? MaxTiles - 1 : _files.Count;
        for (var i = 0; i < shown; i++)
        {
            var path = _files[i];
            var tile = new Box(header.X + (i * (TileSize + 13f)), header.Bottom + 4f, TileSize, TileSize);
            if (Picture(path) is { } picture)
            {
                canvas.Image(picture, WindowGrid.Fit(tile.Inset(4f, 4f), (picture.Width, picture.Height)));
            }
            else
            {
                canvas.Glyph(Glyphs.Document, tile, 24f, Theme.Secondary);
            }

            canvas.Text(Path.GetFileName(path), new Box(tile.X - 5f, tile.Bottom, TileSize + 10f, 14f), 9.5f, Theme.Secondary, align: Align.Center);
        }

        if (shown < _files.Count)
        {
            var rest = new Box(header.X + (shown * (TileSize + 13f)), header.Bottom + 4f, TileSize, TileSize);
            canvas.Fill(rest, 12f, Theme.Control);
            canvas.Text($"+{_files.Count - shown}", rest, 15f, Theme.Secondary, FontWeight.SemiBold, Align.Center);
        }

        // За любое место уносят сразу всё, как стопку
        Zone(box, "файлы", () =>
        {
            if (_files.Count > 0)
            {
                _shell.ShowInFolder(_files[0]);
            }
        }, drag: Pull, released: () => _pressX = null);
        Zone(clear, "очистить", () =>
        {
            _files.Clear();
            ReleasePictures();
            Refresh();
        });
    }

    private void Pull(float x, float y)
    {
        _pressX ??= x + y;
        if (_dragging || Math.Abs(x + y - _pressX.Value) < 7f)
        {
            return;
        }

        (_dragging, _pressX) = (true, null);
        string[] files = [.. _files];
        Host.Post(() =>
        {
            var taken = false;
            try
            {
                Host.RunModal(() => taken = FileDrag.Drag(Window.Input, files));
            }
            finally
            {
                _dragging = false;
                if (taken)
                {
                    _files.RemoveAll(files.Contains);
                }

                Expand(false);
                Refresh();
            }
        });
    }

    /// <summary>Файлы с полки могли тем временем удалить или перенести. Сетевая папка отвечает медленно, поэтому в фоне.</summary>
    private void ForgetMissing()
    {
        if (_files.Count == 0)
        {
            return;
        }

        string[] files = [.. _files];
        Host.Background(() => files.Where(path => !File.Exists(path) && !Directory.Exists(path)).ToList(), missing =>
        {
            if (_files.RemoveAll(missing.Contains) > 0)
            {
                Refresh();
            }
        });
    }

    private Pixels? Picture(string path)
    {
        if (_pictures.TryGetValue(path, out var known) || Host.IsHeadless)
        {
            return known;
        }

        _pictures[path] = null;
        Host.Background(() => AppCatalog.LoadThumbnail(path, (int)MathF.Ceiling(TileSize * Host.Scale)), image =>
        {
            if (image is not null && _pictures.ContainsKey(path))
            {
                _pictures[path] = new Pixels(image.Width, image.Height, image.Pixels);
                Invalidate();
            }
        });
        return null;
    }

    private void ReleasePictures()
    {
        foreach (var picture in _pictures.Values.OfType<Pixels>())
        {
            Host.Canvas.Forget(picture);
        }

        _pictures.Clear();
    }

    // --- Мышь -------------------------------------------------------------------

    protected override void OnHover(float x, float y, bool inside)
    {
        if (Window.IsDragOver)
        {
            var takes = inside && !_dragging && Window.IsFileOver && Options.Shelf;
            Window.DropPath = takes ? DropTarget.Own : null;
            if (takes)
            {
                Offer();
            }

            return;
        }

        if (inside)
        {
            _leave.Enabled = false;
            if (!_expanded && !_enter.Enabled)
            {
                _enter.Restart();
            }
        }
        else
        {
            _enter.Enabled = false;
            if (_expanded)
            {
                _leave.Restart();
            }
        }
    }

    protected override void OnClosed() => _enter.Enabled = _leave.Enabled = false;

    protected override void OnHidden()
    {
        if (_files.Count == 0)
        {
            ReleasePictures();
        }
    }
}