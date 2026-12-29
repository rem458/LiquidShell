using System.Numerics;
using LiquidShell.Core.Animation;
using LiquidShell.Core.Settings;
using LiquidShell.Native.Devices;
using LiquidShell.Native.Shell;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace LiquidShell.App.Shell;

/// <summary>
/// Пункт управления: сеть, звук, яркость, тема, проигрыватель и загрузка компьютера.
/// Каждая плитка — отдельное стекло, их порядок и набор выбирает человек.
/// </summary>
internal sealed partial class ControlCenter : GlassPanel
{
    private const float PanelWidth = 328f;
    private const float Gap = 10f;
    private const float Inner = 12f;
    private const float CardRadius = 20f;
    private const float TileHeight = 58f;
    private const float MediaHeight = 64f;
    private const float LevelHeight = 56f;
    private const float RowHeight = 32f;
    private const float OutputHeight = 30f;
    private const float SessionHeight = 46f;
    private const float DeviceHeight = 28f;
    private const float LoadHeight = 48f;
    private const string PowerButton = "Питание";
    private const string MoreButton = "Ещё";

    private readonly ShellController _shell;
    private readonly LoadMonitor _loadMonitor = new();
    private readonly List<ShellTimer> _timers = [];
    private readonly ValueSender _brightnessSender;
    private readonly Dictionary<int, ValueSender> _sessionSenders = [];
    private RadioStatus _wifi = new(false, false);
    private RadioStatus _bluetooth = new(false, false);
    private MediaState? _media;
    private LoadState _load = new(0f, 0f, 0, 0);
    private float? _brightness;
    private bool _dark;
    private IReadOnlyList<WirelessDevice> _devices = [];
    private IReadOnlyList<AudioOutput> _outputs = [];
    private IReadOnlyList<AudioSession> _sessions = [];
    private bool _showOutputs;
    private bool _showMixer;
    private bool _sessionDragged;

    public ControlCenter(ShellController shell)
        : base(shell.Host, "LiquidShell.ControlCenter")
    {
        _shell = shell;
        PowerMenu = new MenuPanel(Host, shell.Popups);
        _brightnessSender = new ValueSender(Host, BrightnessService.Set);
        Watch(2, new Poller<(RadioStatus Wifi, RadioStatus Bluetooth)>(Host, NetworkService.GetRadios, state =>
            Set(() => (_wifi, _bluetooth) = state)).Run);
        Watch(1.5, new Poller<MediaState?>(Host, MediaService.GetState, state => Set(() => _media = state)).Run);
        Watch(1.5, new Poller<LoadState>(Host, _loadMonitor.Read, state => Set(() => _load = state)).Run);
        Watch(2, new Poller<IReadOnlyList<AudioOutput>>(Host, AudioService.GetOutputs, state => Set(() => _outputs = state)).Run);
        Watch(1.5, new Poller<IReadOnlyList<AudioSession>>(Host, AudioService.GetSessions, state =>
        {
            if (!_sessionDragged)
            {
                Set(() => _sessions = state);
            }
        }).Run);
        Watch(5, new Poller<IReadOnlyList<WirelessDevice>>(Host, WirelessDevices.Read, SetDevices).Run);
        Watch(1, () => Set(() => _dark = AppearanceService.IsDark));
    }

    protected override GlassPreset Preset => Host.Settings.ControlCenter with
    {
        CornerRadius = Math.Min(Host.Settings.ControlCenter.CornerRadius, CardRadius),
        ShadowOpacity = Host.Settings.ControlCenter.ShadowOpacity * 0.8f,
    };

    protected override IEnumerable<Box> GlassTiles => _places.Select(place => place.Box).Concat(EditorTiles());

    /// <summary>Меню кнопок «Питание» и «Ещё».</summary>
    internal MenuPanel PowerMenu { get; }

    protected override Vector2 EntranceOrigin => new(0.9f, 0f);

    /// <summary>Подставляет данные без опроса системы: нужно для снимков в тестах.</summary>
    internal void SetSample(
        RadioStatus wifi, RadioStatus bluetooth, MediaState media, LoadState load, float brightness,
        IReadOnlyList<AudioOutput> outputs, IReadOnlyList<AudioSession> sessions)
    {
        (_wifi, _bluetooth, _media, _load, _brightness) = (wifi, bluetooth, media, load, brightness);
        (_outputs, _sessions, _showOutputs, _showMixer) = (outputs, sessions, true, true);
        _dark = Theme.IsDark;
        Refresh();
    }

    /// <summary>Показывает заряд. Устройства, которые его не сообщают, пропускаются.</summary>
    internal void SetDevices(IReadOnlyList<WirelessDevice> devices) => Set(() => _devices = [.. devices.Where(device => device.Battery is not null).Take(5)]);

    public override void Open()
    {
        (_showOutputs, _showMixer) = (false, false);
        _timers.ForEach(timer => timer.Enabled = true);
        if (_brightness is null)
        {
            // Монитор отвечает медленно, поэтому спрашиваем один раз при открытии
            Host.Background(BrightnessService.Get, value => Set(() => _brightness = value));
        }

        EndEditing();
        Place();
        base.Open();
    }

    protected override void OnClosed()
    {
        _timers.ForEach(timer => timer.Enabled = false);
        _brightness = null;
        EndEditing();
    }

    public void Refresh()
    {
        Place();
        Invalidate();
    }

    private void Watch(double seconds, Action action)
    {
        var timer = Host.Every(seconds, action);
        timer.Enabled = false;
        _timers.Add(timer);
    }

    private void Set(Action change)
    {
        change();
        Refresh();
    }

    private float OutputsHeight => _showOutputs ? (_outputs.Count * OutputHeight) + 4f : 0f;

    private float MixerHeight => _showMixer ? (Math.Max(1, VisibleSessions.Count()) * SessionHeight) + 2f : 0f;


    private IEnumerable<AudioSession> VisibleSessions => _sessions.Take(6);

    private void SetRadio(bool bluetooth, bool on)
    {
        if (bluetooth)
        {
            _bluetooth = _bluetooth with { IsOn = on };
        }
        else
        {
            _wifi = _wifi with { IsOn = on };
        }

        Host.Background(() => NetworkService.SetRadio(bluetooth, on));
    }

    private void OpenSettings(string page)
    {
        _shell.Popups.CloseAll();
        _shell.Launch(page);
    }

    private void DrawMedia(Canvas canvas, MediaState media, Box card)
    {
        var icon = new Box(card.X + 10f, card.Y + 10f, 44f, 44f);
        if (_shell.Media.Cover is { } cover)
        {
            canvas.RoundImage(cover, icon, 9f);
        }
        else
        {
            canvas.Fill(icon, 9f, Theme.ControlStrong);
            canvas.Glyph(Glyphs.Music, icon, 19f, Theme.Secondary);
        }

        var x = icon.Right + 11f;
        var text = new Box(x, media.Artist.Length > 0 ? card.Y + 14f : card.CenterY - 9f, card.Right - x - 112f, 18f);
        canvas.Text(media.Title.Length > 0 ? media.Title : Tr("Без названия"), text, 13f, Theme.Text, FontWeight.SemiBold);
        canvas.Text(media.Artist, text with { Y = text.Y + 18f }, 11.5f, Theme.Secondary);

        Button(Glyphs.Previous, card.Right - 90f, 13f, MediaService.Previous);
        Button(media.IsPlaying ? Glyphs.Pause : Glyphs.Play, card.Right - 56f, 17f, () =>
        {
            _media = media with { IsPlaying = !media.IsPlaying };
            MediaService.TogglePlay();
        });
        Button(Glyphs.Next, card.Right - 22f, 13f, MediaService.Next);

        void Button(string glyph, float centerX, float size, Action action)
        {
            var box = Box.Centered(centerX, card.CenterY, 32f, 32f);
            Highlight(canvas, box, glyph, 16f);
            Zone(box, glyph, () => Host.Background(action));
            canvas.Glyph(glyph, box, size, Theme.Text);
        }
    }

    /// <summary>Подпись, значение и ползунок.</summary>
    private void DrawLevel(
        Canvas canvas, Box card, string title, string state, string key, float value, string glyph, Action<float> changed, Action? glyphClick = null)
    {
        var line = new Box(card.X + Inner, card.Y + 10f, card.Width - (2 * Inner), 18f);
        canvas.Text(title, line, 12f, Theme.Text, FontWeight.SemiBold);
        canvas.Text(state, line, 11.5f, Theme.Secondary, align: Align.Right);
        Slider(canvas, line with { Y = card.Y + 32f, Height = 22f }, key, value, glyph, changed, glyphClick);
    }

    private void DrawDisplay(Canvas canvas, Box card)
    {
        var brightness = _brightness ?? 0f;
        DrawLevel(canvas, card, Tr("Дисплей"), Lang.Percent(brightness), "яркость", brightness, Glyphs.Brightness, value =>
        {
            _brightness = value;
            _brightnessSender.Send(value);
        });
    }

    /// <summary>Громкость. Устройство вывода и громкость программ раскрываются здесь же.</summary>
    private void DrawSound(Canvas canvas, Box card)
    {
        var audio = _shell.Audio;
        DrawLevel(
            canvas, card, Tr("Звук"), audio.Muted ? Tr("выключен") : Lang.Percent(audio.Volume), "громкость", audio.Muted ? 0f : audio.Volume,
            TopBar.VolumeGlyph(audio), _shell.SetVolume, _shell.ToggleMuted);

        var y = card.Y + LevelHeight + 11f;
        canvas.Fill(new Box(card.X + Inner, y, card.Width - (2 * Inner), 1f), 0f, Theme.Separator);
        y += 3f;
        Expander("выход", Tr("Вывод"), audio.DeviceName, _showOutputs, () => _showOutputs = !_showOutputs);
        if (_showOutputs)
        {
            DrawOutputs(canvas, card, y);
            y += OutputsHeight;
        }

        Expander("микшер", Tr("Громкость программ"), "", _showMixer, () => _showMixer = !_showMixer);
        if (_showMixer)
        {
            DrawMixer(canvas, card, y);
        }

        void Expander(string key, string title, string value, bool open, Action toggle)
        {
            var row = new Box(card.X + 6f, y, card.Width - 12f, RowHeight);
            Highlight(canvas, row, key, 10f);
            var label = canvas.Measure(title, 12f, FontWeight.Medium) + 10f;
            canvas.Text(title, new Box(row.X + 6f, row.Y, label, row.Height), 12f, Theme.Text, FontWeight.Medium);
            canvas.Text(value, new Box(row.X + 6f + label, row.Y, row.Width - label - 34f, row.Height), 12f, Theme.Secondary, align: Align.Right);
            canvas.Glyph(open ? Glyphs.ChevronDown : Glyphs.ChevronRight, new Box(row.Right - 22f, row.Y, 18f, row.Height), 9f, Theme.Secondary);
            Zone(row, key, () => Set(toggle));
            y += RowHeight;
        }
    }

    private void DrawOutputs(Canvas canvas, Box card, float y)
    {
        foreach (var output in _outputs)
        {
            var line = new Box(card.X + 6f, y, card.Width - 12f, OutputHeight);
            Highlight(canvas, line, output.Id, 8f);
            canvas.Circle(line.X + 18f, line.CenterY, 11f, output.IsDefault ? Theme.Accent : Theme.ControlStrong);
            canvas.Glyph(
                OutputGlyph(output.Name), Box.Centered(line.X + 18f, line.CenterY, 22f, 22f), 11f,
                output.IsDefault ? Theme.OnAccent : Theme.Text);
            canvas.Text(output.Name, new Box(line.X + 36f, line.Y, line.Width - 42f, line.Height), 12f, Theme.Text);
            Zone(line, output.Id, () =>
            {
                _outputs = [.. _outputs.Select(item => item with { IsDefault = item.Id == output.Id })];
                Host.Background(() => AudioService.SetOutput(output.Id));
            });
            y += OutputHeight;
        }
    }

    private static string OutputGlyph(string name)
    {
        string[] headphones = ["head", "наушник", "гарнитур", "buds", "airpods"];
        string[] monitors = ["hdmi", "display", "nvidia", "монитор"];
        return headphones.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase)) ? Glyphs.Headphones
            : monitors.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase)) ? Glyphs.Monitor
            : Glyphs.Speaker;
    }

    private void DrawMixer(Canvas canvas, Box card, float y)
    {
        if (_sessions.Count == 0)
        {
            canvas.Text(Tr("Сейчас ни одна программа не играет звук"), new Box(card.X + Inner, y, card.Width - (2 * Inner), 30f), 12f, Theme.Secondary);
            return;
        }

        foreach (var session in VisibleSessions)
        {
            var icon = new Box(card.X + Inner, y + 8f, 28f, 28f);
            _shell.Apps.DrawIcon(canvas, session.Path is null ? null : _shell.Apps.Icon(session.Path), session.Name, icon);
            var x = icon.Right + 10f;
            canvas.Text(session.Name, new Box(x, y + 2f, card.Right - x - Inner, 16f), 11.5f, Theme.Text);
            ThinSlider(canvas, new Box(x, y + 20f, card.Right - x - Inner, 18f), session.ProcessId, session.Muted ? 0f : session.Volume, value =>
            {
                _sessionDragged = true;
                _sessions = [.. _sessions.Select(item => item.ProcessId == session.ProcessId ? item with { Volume = value, Muted = false } : item)];
                if (!_sessionSenders.TryGetValue(session.ProcessId, out var sender))
                {
                    sender = new ValueSender(Host, level => AudioService.SetSessionVolume(session.ProcessId, level));
                    _sessionSenders[session.ProcessId] = sender;
                }

                sender.Send(value);
            });
            y += SessionHeight;
        }
    }

    private void DrawDevices(Canvas canvas, Box card)
    {
        Header(canvas, card, Tr("Заряд устройств"));
        Zone(card, "устройства", () => OpenSettings("ms-settings:bluetooth"));
        for (var i = 0; i < _devices.Count; i++)
        {
            var device = _devices[i];
            var level = device.Battery ?? 0;
            var row = new Box(card.X + Inner, card.Y + 28f + (i * DeviceHeight), card.Width - (2 * Inner), DeviceHeight);
            canvas.Glyph(IslandSources.GlyphOf(device.Kind), row with { Width = 18f }, 14f, Theme.Text);
            canvas.Text(device.Name, new Box(row.X + 28f, row.Y, row.Width - 160f, row.Height), 12f, Theme.Text);
            var bar = new Box(row.Right - 122f, row.CenterY - 2.5f, 74f, 5f);
            canvas.Fill(bar, 2.5f, Theme.ControlStrong);
            canvas.Fill(bar with { Width = Math.Max(5f, bar.Width * level / 100f) }, 2.5f, level <= 20 ? Theme.Rgb(0xFF453A) : Theme.Rgb(0x30D158));
            canvas.Text(device.IsRough ? level > 65 ? Tr("полный") : level > 20 ? Tr("средний") : Tr("низкий") : Lang.Percent(level / 100.0), row, 11.5f, Theme.Secondary, align: Align.Right);
        }
    }

    private void DrawLoad(Canvas canvas, Box card)
    {
        var half = (card.Width - (3 * Inner)) / 2f;
        Meter(Tr("Процессор"), Lang.Percent(_load.Processor), _load.Processor, card.X + Inner);
        Meter(Tr("Память"), Trf($"{_load.MemoryUsed:0.0} из {_load.MemoryTotal:0} ГБ"), _load.Memory, card.X + (2 * Inner) + half);
        Zone(card, "загрузка", () =>
        {
            _shell.Popups.CloseAll();
            _shell.Launch("taskmgr.exe");
        });

        void Meter(string title, string value, float part, float x)
        {
            var line = new Box(x, card.Y + 9f, half, 16f);
            canvas.Text(title, line, 11.5f, Theme.Text, FontWeight.Medium);
            canvas.Text(value, line, 11f, Theme.Secondary, align: Align.Right);
            var track = new Box(x, card.Y + 32f, half, 5f);
            canvas.Fill(track, 2.5f, Theme.ControlStrong);
            canvas.Fill(track with { Width = Math.Max(5f, half * part) }, 2.5f, part > 0.9f ? Theme.Rgb(0xFF453A) : Theme.Accent);
        }
    }

    /// <summary>Всё в этом меню срабатывает сразу; окно параметров открывают только пункты с многоточием.</summary>
    internal MenuEntry[] MoreEntries()
    {
        var night = NightLight.IsOn;
        return
        [
            _shell.Focus.Entry(),
            new(Tr("Калькулятор"), () => _shell.Launch("calc.exe")),
            night is { } on
                ? new(Tr("Ночной свет"), () => Host.Background(() => NightLight.Set(!on), done =>
                {
                    if (!done)
                    {
                        _shell.Launch("ms-settings:nightlight");
                    }
                })) { Checked = on }
                : new(Tr("Настроить ночной свет…"), () => _shell.Launch("ms-settings:nightlight")),
            .. Helper(SystemHelper.Captions),
            new(Tr("Специальные возможности"))
            {
                Children = () =>
                [
                    .. Helper(SystemHelper.Magnifier), .. Helper(SystemHelper.Narrator), .. Helper(SystemHelper.ScreenKeyboard),
                    MenuEntry.Separator, new(Tr("Все параметры…"), () => _shell.Launch("ms-settings:easeofaccess")),
                ],
            },
            MenuEntry.Separator,
            new(Tr("Изменить плитки…"), Edit),
            new(Tr("Настройки LiquidShell…"), _shell.OpenSettings),
        ];

        MenuEntry[] Helper(SystemHelper helper) =>
            helper.Exists ? [new(helper.Title, () => Host.Background(helper.Toggle)) { Checked = helper.IsRunning }] : [];
    }

    private void Highlight(Canvas canvas, Box box, object key, float radius)
    {
        if (Equals(Hover, key))
        {
            canvas.Fill(box, radius, Theme.Hover);
        }
    }

    /// <summary>Широкий ползунок со значком внутри, как в macOS.</summary>
    private void Slider(
        Canvas canvas, Box track, object key, float value, string glyph, Action<float> changed, Action? glyphClick = null)
    {
        value = Math.Clamp(value, 0f, 1f);
        canvas.Fill(track, 11f, Theme.ControlStrong);
        var knob = track.X + 11f + ((track.Width - 22f) * value);
        canvas.Fill(track with { Width = knob + 11f - track.X }, 11f, new Color4(1f, 1f, 1f, 0.95f));
        canvas.Circle(knob, track.CenterY, 10.5f, new Color4(1f, 1f, 1f, 1f));
        canvas.Stroke(Box.Centered(knob, track.CenterY, 21f, 21f), 10.5f, Theme.Black(0.12f));
        var icon = new Box(track.X + 1f, track.Y, 24f, track.Height);
        canvas.Glyph(glyph, icon, 12f, Theme.Rgb(0x6E6E73)); // под знаком всегда белая часть ползунка
        Zone(
            track.Inset(0f, -4f), key, drag: (x, _) => changed(Math.Clamp((x - track.X - 11f) / (track.Width - 22f), 0f, 1f)),
            wheel: delta => changed(Math.Clamp(value + (delta > 0 ? 0.03f : -0.03f), 0f, 1f)));
        if (glyphClick is not null)
        {
            Zone(icon, key + "?", glyphClick);
        }
    }

    private void ThinSlider(Canvas canvas, Box area, object key, float value, Action<float> changed)
    {
        var track = Box.Centered(area.CenterX, area.CenterY, area.Width, 4f);
        var knob = track.X + 7f + ((track.Width - 14f) * Math.Clamp(value, 0f, 1f));
        canvas.Fill(track, 2f, Theme.ControlStrong);
        canvas.Fill(track with { Width = knob - track.X }, 2f, Theme.Accent);
        canvas.Circle(knob, area.CenterY, 7f, new Color4(1f, 1f, 1f, 1f));
        canvas.Stroke(Box.Centered(knob, area.CenterY, 14f, 14f), 7f, Theme.Black(0.15f));
        Zone(
            area, key, drag: (x, _) => changed(Math.Clamp((x - track.X - 7f) / (track.Width - 14f), 0f, 1f)),
            released: () => _sessionDragged = false);
    }
}
