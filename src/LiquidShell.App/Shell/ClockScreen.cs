using System.Numerics;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Devices;
using Vortice.DirectWrite;

namespace LiquidShell.App.Shell;

/// <summary>
/// Заставка: обои и большие часы. Появляется, когда за компьютером никого нет, и исчезает от любого движения.
/// Поверх игр и видео не показывается. Это не блокировка: пароль она не спрашивает.
/// </summary>
internal sealed class ClockScreen : GlassPanel
{
    private const double Settle = 0.7;

    private readonly ShellController _shell;
    private readonly ShellTimer _watch;
    private long _opened;
    private uint? _input; // последнее нажатие на момент показа
    private string _shown = "";

    public ClockScreen(ShellController shell)
        : base(shell.Host, "LiquidShell.ClockScreen")
    {
        _shell = shell;
        Window.HidesCursor = true;
        _watch = Host.Every(0.1, Watch);
        _watch.Enabled = false;
        Host.Every(5, CheckIdle);
    }

    public override bool ShowsWallpaper => true;

    protected override GlassPreset Preset => GlassPresets.MenuBar with { Blur = 0f, Refraction = 0f, EdgeHighlight = 0f, Brightness = 0f, Saturation = 0f, ShadowOpacity = 0f };

    // Светлая тема только для стекла: у тёмной обои стали бы почти чёрными
    protected override Theme Theme => Theme.Dark with { IsDark = false, Glass = Vector3.Zero };

    protected override float OverlayStrength => 0.3f;

    protected override float EntranceScale => 1.04f;

    protected override Vector2 EntranceOrigin => new(0.5f, 0.5f);

    /// <summary>Часы и простой компьютера: в тестах их подменяют.</summary>
    internal Func<DateTime> Clock { get; set; } = () => DateTime.Now;

    internal Func<TimeSpan> Idle { get; set; } = () => UserActivity.Idle;

    internal Func<uint> LastInput { get; set; } = () => UserActivity.LastInput;

    internal Func<bool> IsDisplayNeeded { get; set; } = () => UserActivity.IsDisplayNeeded;

    /// <summary>Проверяет, не пора ли показать заставку.</summary>
    internal void CheckIdle()
    {
        var minutes = Host.Settings.Shell.Lively.ClockScreenMinutes;
        if (minutes > 0 && !IsOpen && !Host.IsSuspended && Idle() >= TimeSpan.FromMinutes(minutes) && !IsDisplayNeeded())
        {
            Open();
            _input = LastInput(); // появилась сама: любое движение уже значит, что человек вернулся
        }
    }

    public override void Open()
    {
        if (Host.IsSuspended)
        {
            return;
        }

        _shell.ClosePanels();
        SetArea(new Box(0f, 0f, Host.ScreenWidth, Host.ScreenHeight));
        _opened = Environment.TickCount64;
        _input = null;
        _shown = Describe();
        _watch.Enabled = true;
        base.Open();
        _shell.Island.Refresh(); // песня есть и на самой заставке
    }

    protected override void OnClosed()
    {
        _watch.Enabled = false;
        _shell.Island.Refresh();
    }

    /// <summary>Закрывает заставку, как только человек вернулся.</summary>
    internal void Watch()
    {
        if (_input is null)
        {
            // Рука ещё на мыши после щелчка по меню: первые мгновения не в счёт
            if (Environment.TickCount64 - _opened >= Settle * 1000)
            {
                _input = LastInput();
            }
        }
        else if (LastInput() != _input)
        {
            Close();
            return;
        }

        if (Describe() is var text && text != _shown)
        {
            _shown = text;
            Invalidate();
        }
    }

    /// <summary>Всё, что написано на заставке: сменилось — нужно перерисовать.</summary>
    private string Describe() => $"{Clock():HHmm}|{Song()}|{WeatherText()}";

    private string Song() => _shell.Media.Track is { IsPlaying: true, Title.Length: > 0 } track
        ? track.Artist.Length > 0 ? $"{track.Title} — {track.Artist}" : track.Title
        : "";

    private string WeatherText() => _shell.WeatherNow.Report is { } report
        ? $"{Weather.Describe(report.Code, report.IsDay).Symbol} {report.Temperature:+0;−0;0}°  {report.City}"
        : "";

    protected override void Draw(Canvas canvas)
    {
        var now = Clock();

        // Раз в минуту всё чуть сдвигается: на экранах OLED одна и та же картинка оставляет след
        var minute = (now.Hour * 60) + now.Minute;
        var x = MathF.Round(MathF.Sin(minute * 0.7f) * 14f);
        var y = MathF.Round((Area.Height * 0.16f) + (MathF.Cos(minute * 0.9f) * 10f));
        var size = Math.Clamp(Area.Height * 0.17f, 90f, 260f);

        var date = Lang.Format(now, "dddd, d MMMM");
        date = char.ToUpper(date[0], Texts.Culture) + date[1..];
        Line(date, y, size * 0.16f, FontWeight.SemiBold, 0.92f);
        Line(now.ToString("H:mm", Texts.Culture), y + (size * 0.2f), size, FontWeight.SemiBold, 0.96f);

        var bottom = Area.Height * 0.86f;
        if (WeatherText() is { Length: > 0 } weather)
        {
            Line(weather, bottom, 19f, FontWeight.Medium, 0.88f);
            bottom -= 34f;
        }

        if (Song() is { Length: > 0 } song)
        {
            var width = canvas.Measure(song, 16f, FontWeight.Medium);
            canvas.Glyph(Glyphs.Music, new Box(Area.CenterX + x - (width / 2f) - 30f, bottom, 22f, 24f), 15f, Theme.White(0.85f));
            Line(song, bottom, 16f, FontWeight.Medium, 0.85f);
        }

        void Line(string text, float top, float height, FontWeight weight, float opacity)
        {
            var box = new Box(x, top, Area.Width, height * 1.3f);
            canvas.Text(text, box with { Y = top + Math.Max(1f, height * 0.012f) }, height, Theme.Black(0.22f), weight, Align.Center);
            canvas.Text(text, box, height, Theme.White(opacity), weight, Align.Center);
        }
    }
}
