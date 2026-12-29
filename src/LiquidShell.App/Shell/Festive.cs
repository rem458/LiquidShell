using System.Numerics;
using LiquidShell.Core.Festive;
using LiquidShell.Core.Imaging;
using LiquidShell.Core.Media;
using LiquidShell.Core.Settings;
using LiquidShell.Native;
using LiquidShell.Native.Windows;
using LiquidShell.Rendering.Composition;
using Vortice.Mathematics;

namespace LiquidShell.App.Shell;

/// <summary>Отсчёт, который показывает остров.</summary>
internal sealed record Awaited(string Glyph, string Title, string Text);

/// <summary>
/// Праздник: снег под окнами, гирлянда на Dock, отсчёт до полуночи 31 декабря или до своего события и салют.
/// В игре, без зарядки и за развёрнутым окном снега нет.
/// </summary>
internal sealed class Festive : IDisposable
{
    private readonly ShellController _shell;
    private readonly ShellTimer _tick;
    private readonly ShellTimer _look;
    private OverlayWindow? _window;
    private Snowfall? _snow;
    private bool _isShown;
    private bool _isRaised;
    private DateTime? _seen;
    private int? _wished;

    public Festive(ShellController shell)
    {
        _shell = shell;
        Fireworks = new Fireworks(shell);
        Clock = shell.Host.IsHeadless ? () => new DateTime(2026, 6, 15, 12, 0, 0) : () => DateTime.Now; // снимки в тестах не должны зависеть от времени года
        shell.Host.GraphicsReleasing += ReleaseSnow;
        _tick = shell.Host.Every(1, () => Tick(Clock()));
        _look = shell.Host.Every(0.5, ShowSnow);
        _tick.Enabled = _look.Enabled = false;
    }

    public Fireworks Fireworks { get; }

    private LivelySettings Options => _shell.Host.Settings.Shell.Lively;

    /// <summary>Который час: тесты подставляют свой.</summary>
    internal Func<DateTime> Clock { get; set; }

    /// <summary>Идёт ли праздник. Вне сезона его можно включить вручную.</summary>
    public bool IsOn => Holidays.IsOn(Options.Holiday, Clock());

    public bool HasGarland => IsOn && Options.Garland;

    /// <summary>Что считает остров: полночь 31 декабря важнее своего события.</summary>
    public Awaited? Awaited
    {
        get
        {
            var now = Clock();
            if (Options.NewYear && Holidays.IsEve(now))
            {
                return new Awaited(Glyphs.Snowflake, Tr("До Нового года"), QuickLook.TimeText(TimeSpan.FromSeconds(Math.Ceiling(Holidays.UntilNewYear(now).TotalSeconds))));
            }

            return Options.EventName.Length > 0 && Holidays.DaysUntil(Options.EventDate, now) is { } days
                ? new Awaited(Glyphs.Calendar, Options.EventName, Holidays.Describe(days))
                : null;
        }
    }

    /// <summary>Вызывается при запуске, смене настроек, заряда и входе в игру.</summary>
    public void Apply()
    {
        _tick.Enabled = !_shell.Host.IsHeadless;
        _look.Enabled = _shell.OwnsDesktop && !_shell.Host.IsHeadless && IsOn && Options.Snow;
        if (!_look.Enabled)
        {
            HideSnow();
        }
        else
        {
            ShowSnow();
        }

        _shell.Dock.LightGarland();
        _shell.Dock.Invalidate();
    }

    /// <summary>Включает и выключает оформление одной кнопкой.</summary>
    public void Toggle()
    {
        var wasOn = IsOn;
        _shell.Update(settings => settings with
        {
            Shell = settings.Shell with
            {
                Lively = settings.Shell.Lively with
                {
                    Holiday = wasOn ? HolidayMode.Off : Holidays.IsSeason(DateTime.Now) ? HolidayMode.Auto : HolidayMode.On,
                },
            },
        });
    }

    /// <summary>Назначает событие, до которого остров считает дни; пустое название убирает его.</summary>
    public void SetEvent(string name, DateOnly? date) => _shell.Update(settings => settings with
    {
        Shell = settings.Shell with { Lively = settings.Shell.Lively with { EventName = name, EventDate = date } },
    });

    internal void Tick(DateTime now)
    {
        var before = _seen ?? now;
        _seen = now;
        if (before.Date != now.Date)
        {
            Apply(); // праздник мог начаться или кончиться
        }

        if (_shell.Host.IsSuspended)
        {
            _seen = before.Year != now.Year ? before : now; // поздравим после игры
            return;
        }

        if (before.Year != now.Year && now - new DateTime(now.Year, 1, 1) < TimeSpan.FromHours(6) && _wished != now.Year)
        {
            _wished = now.Year;
            Wish(now.Year);
        }

        if (before.Date != now.Date || (Options.NewYear && Holidays.IsEve(now)))
        {
            _shell.Island.Refresh();
        }
    }

    private void Wish(int year)
    {
        if (!Options.NewYear)
        {
            return;
        }

        _shell.Island.Show(new IslandNote("новый год", Glyphs.Snowflake, Trf($"С Новым годом! {year}"), 20) { Tint = _shell.Host.Theme.Accent });
        Fireworks.Play();
        _shell.Sounds.Play(Sound.Bells);
    }

    // --- Снег ---------------------------------------------------------------------

    private void ShowSnow()
    {
        var active = Win32.GetForegroundWindow();
        var isSeen = _shell.Host is { IsSuspended: false, Economy: PowerEconomy.None } && (!Win32.IsZoomed(active) || WindowInspector.IsShellOrOwn(active));
        if (!isSeen)
        {
            HideSnow();
            return;
        }

        var screen = _shell.Host.Screen;
        if (_window is null)
        {
            _window = new OverlayWindow("LiquidShell.Snow", screen, padding: 0, activatable: false);
            _window.SetInputArea(new NativeRect { Left = screen.Left, Top = screen.Top, Right = screen.Left, Bottom = screen.Top });
            _shell.Host.Scenery = _window;
        }

        if (!Equals(_window.Panel, screen))
        {
            _window.SetPanel(screen, 0);
            ReleaseSnow();
        }

        _snow ??= new Snowfall(_shell.Host.Graphics, _window.View, screen.Width, screen.Height, _shell.Host.Scale);
        if (!_isShown)
        {
            _window.SendToBack();
            _window.Show(activate: false);
            (_isShown, _isRaised) = (true, false);
        }

        KeepLayer(active);
    }

    /// <summary>«Показать рабочий стол» поднимает его над всеми окнами: снег поднимается следом, а потом возвращается.</summary>
    private void KeepLayer(nint active)
    {
        if (!_isRaised && Widgets.IsDesktopAbove(_window!.Input))
        {
            _isRaised = true;
            _window.RaiseFromDesktop();
        }
        else if (_isRaised && active != 0 && !WindowInspector.IsShellOrOwn(active))
        {
            _isRaised = false;
            _window!.SendToBack();
        }
    }

    private void HideSnow()
    {
        if (_isShown)
        {
            _window!.Hide();
            _isShown = false;
        }

        ReleaseSnow(); // скрытому окну видеопамять не нужна
    }

    private void ReleaseSnow()
    {
        var snow = _snow;
        _snow = null;
        snow?.Dispose();
    }

    public void Dispose()
    {
        ReleaseSnow();
        _shell.Host.Scenery = null;
        _window?.Dispose();
        _window = null;
    }
}

/// <summary>Салют под островом. Щелчки проходят сквозь него.</summary>
internal sealed class Fireworks : GlassPanel
{
    private const float ShowWidth = 900f;
    private const float ShowHeight = 560f;

    private readonly SparkShow _show = new(Environment.TickCount);

    public Fireworks(ShellController shell)
        : base(shell.Host, "LiquidShell.Fireworks")
    {
    }

    protected override bool HasGlass => false;

    protected override GlassPreset Preset => Host.Settings.ControlCenter with { ShadowOpacity = 0f };

    protected override float EntranceScale => 1f;

    public void Play(int rockets = 14)
    {
        if (Host.IsSuspended)
        {
            return;
        }

        var width = Math.Min(ShowWidth, Host.ScreenWidth);
        SetArea(new Box((Host.ScreenWidth - width) / 2f, 0f, width, Math.Min(ShowHeight, Host.ScreenHeight)));
        SetInputArea(new Box(0f, 0f, 0f, 0f));
        _show.Start(new Vector2(width / 2f, 16f), new Vector2(width, Area.Height), rockets);
        Open();
    }

    protected override bool Step(double seconds)
    {
        if (!IsOpen)
        {
            return false;
        }

        _show.Advance((float)seconds);
        if (_show.IsOver)
        {
            Close();
        }

        return true;
    }

    protected override void Draw(Canvas canvas)
    {
        foreach (var spark in _show.Sparks)
        {
            var (red, green, blue) = new Hsl(spark.Hue, 0.95f, spark.IsRocket ? 0.8f : 0.62f).ToRgb();
            var strength = spark.IsRocket ? 0.9f : Math.Clamp(spark.Life / spark.Span * 1.6f, 0f, 1f);
            var color = new Color4(red, green, blue, strength);
            var tail = spark.Place - (spark.Speed * (spark.IsRocket ? 0.07f : 0.1f));
            canvas.Line(tail.X, tail.Y, spark.Place.X, spark.Place.Y, Theme.Fade(color, 0.5f), 2f);
            canvas.Circle(spark.Place.X, spark.Place.Y, 7f, Theme.Fade(color, 0.2f));
            canvas.Circle(spark.Place.X, spark.Place.Y, spark.IsRocket ? 2.6f : 2.4f, color);
            canvas.Circle(spark.Place.X, spark.Place.Y, 1.1f, Theme.White(strength));
        }
    }
}
